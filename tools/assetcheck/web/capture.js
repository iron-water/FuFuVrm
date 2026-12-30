// In-page capture module for the pinned three-vrm reference capture.
// Runs inside a local headless browser served by capture-three-vrm.mjs:
//   - every dependency is served from local node_modules (no CDN, no remote assets)
//   - all input bytes arrive from the local /input/vrm and /input/vrma routes
//   - results (state JSON + PNG bytes as base64) are returned to Node, which writes files.
//
// Protocol: fufuvrm.assetcheck.capture/1 (see tools/assetcheck/PROTOCOL.md).

import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { VRMLoaderPlugin, VRMUtils } from '@pixiv/three-vrm';
import { VRMAnimationLoaderPlugin, VRMLookAtQuaternionProxy, createVRMAnimationClip } from '@pixiv/three-vrm-animation';
import * as Spec from '/app/spec.mjs';

const r6 = (v) => Math.round(v * 1e6) / 1e6;
const r6arr = (arr) => Array.from(arr, r6);

const VIEW_DIRECTIONS = {
  front: [0, 0, 1],
  side: [1, 0, 0], // camera on +X, looking toward -X: shows the model's left side
  back: [0, 0, -1],
  quarter: [0.6489, 0.1497, 0.7462], // normalized (0.65, 0.15, 0.75)
};

const FOV_DEG = 30;
const FRAMING_MARGIN = 1.12;
const NEAR = 0.05;
const FAR = 100;

function makeError(code, message, hint) {
  const err = new Error(message);
  err.assetcheckCode = code;
  if (hint) err.assetcheckHint = hint;
  return err;
}

function sanitizeName(value, fallback = 'item') {
  const s = String(value ?? '').replace(/[^A-Za-z0-9._-]+/g, '_').replace(/^[._]+|[._]+$/g, '');
  return s.length > 0 ? s.slice(0, 48) : fallback;
}

function probeWebGL() {
  const canvas = document.createElement('canvas');
  const gl = canvas.getContext('webgl2') || canvas.getContext('webgl');
  if (!gl) return null;
  const dbg = gl.getExtension('WEBGL_debug_renderer_info');
  const info = {
    api: typeof WebGL2RenderingContext !== 'undefined' && gl instanceof WebGL2RenderingContext ? 'webgl2' : 'webgl',
    vendor: dbg ? gl.getParameter(dbg.UNMASKED_VENDOR_WEBGL) : gl.getParameter(gl.VENDOR),
    renderer: dbg ? gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER),
    version: gl.getParameter(gl.VERSION),
    shadingLanguageVersion: gl.getParameter(gl.SHADING_LANGUAGE_VERSION),
  };
  const lose = gl.getExtension('WEBGL_lose_context');
  if (lose) lose.loseContext();
  return info;
}

function arrayBufferToBase64(bytes) {
  let binary = '';
  const chunk = 0x8000;
  for (let i = 0; i < bytes.length; i += chunk) {
    binary += String.fromCharCode.apply(null, bytes.subarray(i, i + chunk));
  }
  return btoa(binary);
}

class AssetsCapture {
  constructor(config) {
    this.config = config;
    this.width = config.width;
    this.height = config.height;
    this.images = [];
    this.consoleLog = [];
    this.renderer = null;
    this.canvas = null;
    this.scene = null;
    this.camera = null;
    this.views = {};
    this.cameraInfo = null;
  }

  log(kind, text) {
    if (this.consoleLog.length < 300) this.consoleLog.push({ kind, text: String(text).slice(0, 2000) });
  }

  async renderPng(fileBase) {
    const { renderer, scene, camera, canvas, width, height } = this;
    renderer.render(scene, camera);
    // Pixel statistics are read from a 2D copy of the WebGL canvas (alpha preserved).
    const tmp = document.createElement('canvas');
    tmp.width = width;
    tmp.height = height;
    const ctx = tmp.getContext('2d', { willReadFrequently: true });
    ctx.drawImage(canvas, 0, 0);
    const data = ctx.getImageData(0, 0, width, height).data;
    let nonTransparent = 0;
    let alphaSum = 0;
    let minX = width;
    let minY = height;
    let maxX = -1;
    let maxY = -1;
    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const a = data[(y * width + x) * 4 + 3];
        if (a >= 8) {
          nonTransparent++;
          alphaSum += a;
          if (x < minX) minX = x;
          if (x > maxX) maxX = x;
          if (y < minY) minY = y;
          if (y > maxY) maxY = y;
        }
      }
    }
    const blob = await new Promise((resolve, reject) => {
      canvas.toBlob((b) => (b ? resolve(b) : reject(makeError('png-encode-failed', 'canvas.toBlob returned null', 'WebGL canvas may have lost its drawing buffer'))), 'image/png');
    });
    const bytes = new Uint8Array(await blob.arrayBuffer());
    const imageIndex = this.images.length;
    const file = `${fileBase}.png`;
    this.images.push({
      file,
      base64: arrayBufferToBase64(bytes),
      width,
      height,
      nonTransparentPixels: nonTransparent,
      meanAlpha: nonTransparent > 0 ? Math.round((alphaSum / nonTransparent / 255) * 1e4) / 1e4 : 0,
      alphaBBox: maxX >= 0 ? [minX, minY, maxX, maxY] : null,
    });
    return {
      file,
      width,
      height,
      nonTransparentPixels: nonTransparent,
      meanAlpha: nonTransparent > 0 ? Math.round((alphaSum / nonTransparent / 255) * 1e4) / 1e4 : 0,
      alphaBBox: maxX >= 0 ? [minX, minY, maxX, maxY] : null,
      imageIndex,
    };
  }

  async captureViews(prefix, views) {
    const results = [];
    for (const viewName of views) {
      const view = this.views[viewName];
      if (!view) continue;
      this.camera.position.set(view.position[0], view.position[1], view.position[2]);
      this.camera.up.set(0, 1, 0);
      this.camera.lookAt(view.target[0], view.target[1], view.target[2]);
      this.camera.updateMatrixWorld(true);
      const fileBase = `${prefix}-${viewName}`;
      const render = await this.renderPng(fileBase);
      render.view = viewName;
      results.push(render);
    }
    return results;
  }
}

function collectModelInfo(gltf, vrm) {
  const raw = gltf.parser.json || {};
  const ext = raw.extensions || {};
  const specVersion = ext.VRMC_vrm ? 'VRM1' : ext.VRM ? 'VRM0' : 'unknown';
  const meta = vrm.meta || {};
  const metaSummary = {
    metaVersion: meta.metaVersion ?? null,
    name: meta.name ?? meta.title ?? null,
    version: meta.version ?? null,
    authors: Array.isArray(meta.authors) ? meta.authors : meta.author ? [meta.author] : [],
    licenseUrl: meta.licenseUrl ?? meta.licenseName ?? meta.otherLicenseUrl ?? null,
    commercialUsage: meta.commercialUsage ?? null,
    avatarPermission: meta.avatarPermission ?? null,
    allowRedistribution: meta.allowRedistribution ?? null,
    modification: meta.modification ?? null,
    creditNotation: meta.creditNotation ?? null,
    allowExcessivelyViolentUsage: meta.allowExcessivelyViolentUsage ?? null,
    allowExcessivelySexualUsage: meta.allowExcessivelySexualUsage ?? null,
    allowPoliticalOrReligiousUsage: meta.allowPoliticalOrReligiousUsage ?? null,
    allowAntisocialOrHateUsage: meta.allowAntisocialOrHateUsage ?? null,
  };
  const rawVrm1 = ext.VRMC_vrm || null;
  return {
    specVersion,
    metaVersion: meta.metaVersion ?? null,
    meta: metaSummary,
    gltf: {
      generator: raw.asset?.generator ?? null,
      version: raw.asset?.version ?? null,
      extensionsUsed: raw.extensionsUsed ?? [],
      extensionKeys: Object.keys(ext),
      nodeCount: (raw.nodes || []).length,
      meshCount: (raw.meshes || []).length,
      skinCount: (raw.skins || []).length,
      animationCount: (raw.animations || []).length,
      materialCount: (raw.materials || []).length,
      textureCount: (raw.textures || []).length,
      imageCount: (raw.images || []).length,
    },
    rawVrm1: rawVrm1
      ? {
          specVersion: rawVrm1.specVersion ?? null,
          lookAtType: rawVrm1.lookAt?.type ?? null,
          humanBoneCount: rawVrm1.humanoid?.humanBones ? Object.keys(rawVrm1.humanoid.humanBones).length : 0,
          expressionPresetKeys: Object.keys(rawVrm1.expressions?.preset ?? {}),
          expressionCustomKeys: Object.keys(rawVrm1.expressions?.custom ?? {}),
          firstPersonAnnotationCount: rawVrm1.firstPerson?.meshAnnotations?.length ?? 0,
          hasSpringBoneExtension: !!ext.VRMC_springBone,
          hasNodeConstraintExtension:
            !!ext.VRMC_node_constraint ||
            (raw.nodes || []).some((n) => !!n?.extensions?.VRMC_node_constraint),
        }
      : null,
  };
}

function describeHumanoid(vrm) {
  const humanoid = vrm.humanoid;
  const present = [];
  const missingRequired = [];
  const bones = {};
  for (const name of Spec.VRM1_ALL_BONES) {
    const rawBone = humanoid?.humanBones?.[name];
    const rawNode = humanoid?.getRawBoneNode(name) ?? null;
    const normNode = humanoid?.getNormalizedBoneNode(name) ?? null;
    if (!rawBone && !rawNode && !normNode) continue;
    present.push(name);
    bones[name] = {
      rawNodeName: rawNode?.name ?? null,
      normalizedNodeName: normNode?.name ?? null,
      rawNodeType: rawNode?.type ?? null,
    };
  }
  for (const name of Spec.VRM1_REQUIRED_BONES) {
    if (!present.includes(name)) missingRequired.push(name);
  }
  return {
    boneOrder: present,
    requiredMissing: missingRequired,
    optionalMissing: Spec.VRM1_ALL_BONES.filter((b) => !Spec.VRM1_REQUIRED_BONES.includes(b) && !present.includes(b)),
    bones,
  };
}

function collectMorphTargets(vrm) {
  const out = [];
  vrm.scene.traverse((o) => {
    if (!o.isMesh) return;
    const dict = o.morphTargetDictionary || null;
    const influences = o.morphTargetInfluences || null;
    const morphCount = o.geometry?.morphAttributes?.position?.length ?? 0;
    if (!dict && morphCount === 0) return;
    const namesByIndex = [];
    if (dict) {
      for (const [name, index] of Object.entries(dict)) namesByIndex[index] = name;
    }
    out.push({
      objectName: o.name || null,
      parentName: o.parent?.name ?? null,
      materialName: o.material?.name ?? null,
      targetCount: morphCount,
      targetNames: namesByIndex,
      defaultInfluences: r6arr(influences ?? []),
    });
  });
  return out;
}

function describeExpressions(vrm) {
  const out = { preset: {}, custom: {} };
  const presetSet = new Set(Spec.VRM1_EXPRESSION_PRESETS);
  const mgr = vrm.expressionManager;
  if (!mgr) return out;
  for (const e of mgr.expressions) {
    const binds = [];
    for (const b of e.binds || []) {
      if (Array.isArray(b.primitives)) {
        for (const mesh of b.primitives) {
          binds.push({
            type: 'morphTarget',
            objectName: mesh.name || null,
            parentName: mesh.parent?.name ?? null,
            materialName: mesh.material?.name ?? null,
            index: b.index,
            weight: b.weight,
          });
        }
      } else if (b.material) {
        binds.push({
          type: 'materialColor',
          materialName: b.material.name ?? null,
          property: b.type ?? null,
          targetValue: b.targetValue ? r6arr(b.targetValue.toArray ? b.targetValue.toArray() : []) : null,
        });
      } else if (b.materialName !== undefined) {
        binds.push({ type: 'textureTransform', materialName: b.materialName ?? null });
      }
    }
    const def = {
      isBinary: !!e.isBinary,
      overrideBlink: e.overrideBlink ?? 'none',
      overrideLookAt: e.overrideLookAt ?? 'none',
      overrideMouth: e.overrideMouth ?? 'none',
      binds,
    };
    if (presetSet.has(e.expressionName)) out.preset[e.expressionName] = def;
    else out.custom[e.expressionName] = def;
  }
  return out;
}

function collectSkinWeights(vrm) {
  const humanBoneByNode = new Map();
  for (const [name, b] of Object.entries(vrm.humanoid?.humanBones ?? {})) {
    if (b?.node) humanBoneByNode.set(b.node, name);
  }
  const meshes = [];
  const perJoint = new Map(); // bone object -> stats
  let vertexTotal = 0;
  let verticesOffUnity = 0;
  let maxDeviation = 0;
  let zeroWeightVertices = 0;
  let maxInfluences = 0;
  let influenceTotal = 0;

  vrm.scene.traverse((o) => {
    if (!o.isSkinnedMesh) return;
    const geom = o.geometry;
    const pos = geom.attributes.position;
    const si = geom.attributes.skinIndex;
    const sw = geom.attributes.skinWeight;
    const entry = {
      objectName: o.name || null,
      parentName: o.parent?.name ?? null,
      materialName: o.material?.name ?? null,
      vertexCount: pos ? pos.count : 0,
      triangleCount: geom.index ? geom.index.count / 3 : pos ? pos.count / 3 : 0,
      hasSkinAttributes: !!(si && sw),
      skeletonBoneCount: o.skeleton?.bones?.length ?? 0,
      skeletonBones: (o.skeleton?.bones ?? []).map((bone) => ({
        name: bone.name || null,
        humanoidBone: humanBoneByNode.get(bone) ?? null,
      })),
      morphTargetCount: geom.morphAttributes?.position?.length ?? 0,
    };
    meshes.push(entry);
    if (!si || !sw || !pos) return;
    const bones = o.skeleton?.bones ?? [];
    vertexTotal += pos.count;
    for (let v = 0; v < pos.count; v++) {
      const idx = [si.getX(v), si.getY(v), si.getZ(v), si.getW(v)];
      const w = [sw.getX(v), sw.getY(v), sw.getZ(v), sw.getW(v)];
      let sum = 0;
      let used = 0;
      for (let c = 0; c < 4; c++) {
        const weight = w[c];
        if (!Number.isFinite(weight)) continue;
        sum += weight;
        if (weight > 1e-5) {
          used++;
          const j = idx[c];
          const bone = bones[j] ?? null;
          let st = perJoint.get(bone) || {
            boneName: bone?.name ?? null,
            humanoidBone: bone ? humanBoneByNode.get(bone) ?? null : null,
            jointIndexInThisMesh: j,
            totalWeight: 0,
            weightedVertexCount: 0,
            maxVertexWeight: 0,
          };
          st.totalWeight += weight;
          st.weightedVertexCount += 1;
          if (weight > st.maxVertexWeight) st.maxVertexWeight = weight;
          perJoint.set(bone, st);
        }
      }
      if (used === 0) zeroWeightVertices++;
      if (used > maxInfluences) maxInfluences = used;
      influenceTotal += used;
      const dev = Math.abs(sum - 1);
      if (dev > maxDeviation) maxDeviation = dev;
      if (dev > 1e-3) verticesOffUnity++;
    }
  });

  const jointBindings = [...perJoint.values()].map((st) => ({
    boneName: st.boneName,
    humanoidBone: st.humanoidBone,
    totalWeight: r6(st.totalWeight),
    weightedVertexCount: st.weightedVertexCount,
    maxVertexWeight: r6(st.maxVertexWeight),
  }));
  jointBindings.sort((a, b) => (b.totalWeight - a.totalWeight) || String(a.boneName).localeCompare(String(b.boneName)));

  return {
    skinnedMeshCount: meshes.length,
    meshes,
    jointBindings,
    summary: {
      vertexCount: vertexTotal,
      verticesOffUnity,
      maxWeightSumDeviation: r6(maxDeviation),
      zeroWeightVertices,
      maxInfluences,
      meanInfluences: vertexTotal > 0 ? Math.round((influenceTotal / vertexTotal) * 1e4) / 1e4 : 0,
    },
  };
}

function captureHumanoid(vrm) {
  const out = { normalized: {}, raw: {} };
  const wp = new THREE.Vector3();
  const wq = new THREE.Quaternion();
  const ws = new THREE.Vector3();
  for (const name of Spec.VRM1_ALL_BONES) {
    const norm = vrm.humanoid.getNormalizedBoneNode(name);
    if (norm) {
      norm.updateWorldMatrix(true, false);
      norm.matrixWorld.decompose(wp, wq, ws);
      out.normalized[name] = {
        nodeName: norm.name || null,
        worldPosition: r6arr(wp.toArray()),
        worldQuaternion: r6arr(wq.toArray()),
        localPosition: r6arr(norm.position.toArray()),
        localQuaternion: r6arr(norm.quaternion.toArray()),
      };
    }
    const raw = vrm.humanoid.getRawBoneNode(name);
    if (raw) {
      raw.updateWorldMatrix(true, false);
      raw.matrixWorld.decompose(wp, wq, ws);
      out.raw[name] = {
        nodeName: raw.name || null,
        worldPosition: r6arr(wp.toArray()),
        worldQuaternion: r6arr(wq.toArray()),
        localPosition: r6arr(raw.position.toArray()),
        localQuaternion: r6arr(raw.quaternion.toArray()),
      };
    }
  }
  return out;
}

function captureExpressionsState(vrm) {
  const values = {};
  const mgr = vrm.expressionManager;
  if (mgr) {
    for (const e of mgr.expressions) {
      values[e.expressionName] = { weight: r6(e.weight), outputWeight: r6(e.outputWeight) };
    }
  }
  return values;
}

function captureMorphInfluences(vrm) {
  const list = [];
  vrm.scene.traverse((o) => {
    if (!o.isMesh) return;
    const influences = o.morphTargetInfluences;
    const dict = o.morphTargetDictionary;
    if (!influences || !dict) return;
    const names = [];
    for (const [name, index] of Object.entries(dict)) names[index] = name;
    list.push({
      objectName: o.name || null,
      parentName: o.parent?.name ?? null,
      materialName: o.material?.name ?? null,
      targetNames: names,
      influences: r6arr(influences),
    });
  });
  return list;
}

function captureLookAt(vrm) {
  if (!vrm.lookAt) return null;
  const applierName = vrm.lookAt.applier?.constructor?.name ?? null;
  return {
    applier: applierName,
    type: applierName && applierName.toLowerCase().includes('expression') ? 'expression' : 'bone',
    yawDeg: r6(vrm.lookAt.yaw),
    pitchDeg: r6(vrm.lookAt.pitch),
    offsetFromHeadBone: r6arr(vrm.lookAt.offsetFromHeadBone?.toArray?.() ?? []),
    autoUpdate: !!vrm.lookAt.autoUpdate,
  };
}

function computeFraming(vrm) {
  const box = new THREE.Box3();
  const p = new THREE.Vector3();
  let count = 0;
  for (const name of Spec.VRM1_ALL_BONES) {
    const node = vrm.humanoid.getNormalizedBoneNode(name);
    if (!node) continue;
    node.getWorldPosition(p);
    if (Number.isFinite(p.x) && Number.isFinite(p.y) && Number.isFinite(p.z)) {
      box.expandByPoint(p);
      count++;
    }
  }
  if (count === 0 || box.isEmpty()) {
    box.setFromObject(vrm.scene);
  }
  return box;
}

async function run(config) {
  const cap = new AssetsCapture(config);
  const diagnostics = { console: [], warnings: [] };
  const originalWarn = console.warn;
  const originalError = console.error;
  console.warn = (...args) => {
    cap.log('warn', args.map((a) => (a && a.stack) || String(a)).join(' '));
    originalWarn.apply(console, args);
  };
  console.error = (...args) => {
    cap.log('error', args.map((a) => (a && a.stack) || String(a)).join(' '));
    originalError.apply(console, args);
  };

  try {
    const webgl = probeWebGL();
    if (!webgl) {
      throw makeError('webgl-unavailable', 'no WebGL context available in this browser launch', 'retry with software WebGL flags (--use-angle=swiftshader) or check GPU policy');
    }

    // --- renderer -----------------------------------------------------------
    const canvas = document.createElement('canvas');
    canvas.id = 'assetcheck-canvas';
    canvas.width = cap.width;
    canvas.height = cap.height;
    document.body.appendChild(canvas);
    cap.canvas = canvas;

    const renderer = new THREE.WebGLRenderer({
      canvas,
      alpha: true,
      antialias: true,
      preserveDrawingBuffer: true,
      powerPreference: 'high-performance',
    });
    renderer.setPixelRatio(1);
    renderer.setSize(cap.width, cap.height, false);
    renderer.outputColorSpace = THREE.SRGBColorSpace;
    renderer.toneMapping = THREE.NoToneMapping;
    renderer.setClearColor(0x000000, 0);
    cap.renderer = renderer;

    const scene = new THREE.Scene();
    scene.background = null;
    cap.scene = scene;

    const hemi = new THREE.HemisphereLight(0xffffff, 0x555566, 1.8);
    const key = new THREE.DirectionalLight(0xffffff, 2.2);
    key.position.set(0.6, 1.2, 1.6);
    const fill = new THREE.DirectionalLight(0xffffff, 0.6);
    fill.position.set(-0.8, 0.6, 1.0);
    scene.add(hemi, key, fill);

    // --- load VRM -------------------------------------------------------------
    const loader = new GLTFLoader();
    loader.register((parser) => new VRMLoaderPlugin(parser));
    loader.register((parser) => new VRMAnimationLoaderPlugin(parser));
    const gltf = await loader.loadAsync('/input/vrm');
    const vrm = gltf.userData.vrm;
    if (!vrm) {
      throw makeError('not-vrm', 'GLTFLoader did not produce userData.vrm; the file is not a VRM 0.x/1.0 model or the extension failed to load', 'verify the file with tools/assetcheck/scripts/verify-vrm.mjs');
    }
    const metaVersion = vrm.meta?.metaVersion ?? null;
    let rotatedVrm0 = false;
    if (metaVersion === '0') {
      VRMUtils.rotateVRM0(vrm);
      rotatedVrm0 = true;
    }
    scene.add(vrm.scene);
    vrm.update(0);
    scene.updateMatrixWorld(true);

    // Record warnings emitted by three-vrm while loading (e.g. schema validation).
    const modelInfo = collectModelInfo(gltf, vrm);
    modelInfo.rotatedVrm0 = rotatedVrm0;

    // --- camera framing from rest-pose humanoid bone bounds -------------------
    const framingBox = computeFraming(vrm);
    const center = framingBox.getCenter(new THREE.Vector3());
    const size = framingBox.getSize(new THREE.Vector3());
    const tanHalfV = Math.tan(THREE.MathUtils.degToRad(FOV_DEG / 2));
    const tanHalfH = tanHalfV * (cap.width / cap.height);
    const halfWidth = Math.hypot(size.x, size.z) / 2;
    const distance = Math.max(
      (size.y / 2) * FRAMING_MARGIN / tanHalfV,
      halfWidth * FRAMING_MARGIN / tanHalfH,
      0.5,
    );
    const camera = new THREE.PerspectiveCamera(FOV_DEG, cap.width / cap.height, NEAR, FAR);
    camera.up.set(0, 1, 0);
    cap.camera = camera;

    const requestedViews = (config.views || ['front']).filter((v) => VIEW_DIRECTIONS[v]);
    if (requestedViews.length === 0) requestedViews.push('front');
    for (const viewName of ['front', 'side', 'back', 'quarter']) {
      const dir = new THREE.Vector3(...VIEW_DIRECTIONS[viewName]).normalize();
      const pos = center.clone().addScaledVector(dir, distance);
      cap.views[viewName] = {
        position: r6arr(pos.toArray()),
        target: r6arr(center.toArray()),
        up: [0, 1, 0],
      };
    }
    cap.cameraInfo = {
      type: 'PerspectiveCamera',
      fovDeg: FOV_DEG,
      aspect: Math.round((cap.width / cap.height) * 1e6) / 1e6,
      near: NEAR,
      far: FAR,
      framing: 'rest-humanoid-normalized-bone-bounds',
      framingMargin: FRAMING_MARGIN,
      framingBounds: { min: r6arr(framingBox.min.toArray()), max: r6arr(framingBox.max.toArray()) },
      distance: r6(Math.max(distance, 0)),
      views: { ...cap.views },
    };

    const capture = {
      schema: 'fufuvrm.assetcheck.capture/1',
      ok: true,
      threeRevision: THREE.REVISION,
      webgl,
      scene: {
        units: 'meters',
        coordinateSystem: 'glTF right-handed, +Y up, +Z forward, left = +X',
        outputColorSpace: renderer.outputColorSpace === 'srgb' ? 'srgb' : String(renderer.outputColorSpace),
        toneMapping: 'none',
        background: 'transparent',
        clearAlpha: 0,
        antialias: true,
        pixelRatio: 1,
        width: cap.width,
        height: cap.height,
        lights: [
          { type: 'HemisphereLight', skyColor: [1, 1, 1], groundColor: r6arr(hemi.groundColor.toArray()), intensity: hemi.intensity },
          { type: 'DirectionalLight', color: r6arr(key.color.toArray()), intensity: key.intensity, position: r6arr(key.position.toArray()) },
          { type: 'DirectionalLight', color: r6arr(fill.color.toArray()), intensity: fill.intensity, position: r6arr(fill.position.toArray()) },
        ],
        camera: cap.cameraInfo,
      },
      model: modelInfo,
      humanoid: describeHumanoid(vrm),
      skinWeights: collectSkinWeights(vrm),
      morphTargets: { meshes: collectMorphTargets(vrm) },
      expressions: describeExpressions(vrm),
      lookAt: captureLookAt(vrm),
      poses: [],
      diagnostics: { console: [], warnings: [] },
    };

    // --- rest pose ------------------------------------------------------------
    {
      vrm.update(0);
      scene.updateMatrixWorld(true);
      const renders = await cap.captureViews('three-vrm-rest', requestedViews);
      capture.poses.push({
        id: 'rest',
        kind: 'rest',
        time: null,
        humanoid: captureHumanoid(vrm),
        expressionValues: captureExpressionsState(vrm),
        morphInfluences: captureMorphInfluences(vrm),
        lookAt: captureLookAt(vrm),
        renders,
      });
    }

    // --- VRMA animation sampling -----------------------------------------------
    if (config.hasVrma) {
      const vrmaGltf = await loader.loadAsync('/input/vrma');
      const vrmaAnims = vrmaGltf.userData.vrmAnimations || [];
      if (vrmaAnims.length === 0) {
        throw makeError('vrma-not-parsed', 'VRMAnimationLoaderPlugin produced no vrmAnimations for the supplied .vrma', 'verify the file with tools/assetcheck/scripts/verify-vrm.mjs');
      }
      const vrmAnim = vrmaAnims[0];
      // Official workflow: attach the look-at quaternion proxy before building the clip so the
      // lookAt rotation track has a target (same class instance the plugin bundle checks with instanceof).
      if (vrm.lookAt && !vrm.scene.children.some((o) => o.name === 'VRMLookAtQuaternionProxy')) {
        const proxy = new VRMLookAtQuaternionProxy(vrm.lookAt);
        proxy.name = 'VRMLookAtQuaternionProxy';
        vrm.scene.add(proxy);
      }
      const clip = createVRMAnimationClip(vrmAnim, vrm);
      const mixer = new THREE.AnimationMixer(vrm.scene);
      const action = mixer.clipAction(clip);
      action.play();
      action.setLoop(THREE.LoopOnce, 1);
      action.clampWhenFinished = true;
      const vrmaExt = vrmaGltf.parser.json?.extensions?.VRMC_vrm_animation ?? null;
      capture.vrma = {
        clipName: clip.name,
        duration: r6(clip.duration),
        tracks: clip.tracks.map((t) => ({
          name: t.name,
          valueSize: t.getValueSize(),
          keyCount: t.times.length,
          times: r6arr(t.times),
        })),
        animationCount: vrmaAnims.length,
        parsedHumanoidRotationTracks: [...vrmAnim.humanoidTracks.rotation.keys()],
        parsedHumanoidTranslationTracks: [...vrmAnim.humanoidTracks.translation.keys()],
        parsedExpressionPresetTracks: [...vrmAnim.expressionTracks.preset.keys()],
        parsedExpressionCustomTracks: [...vrmAnim.expressionTracks.custom.keys()],
        hasLookAtTrack: !!vrmAnim.lookAtTrack,
        restHipsPosition: r6arr(vrmAnim.restHipsPosition.toArray()),
        extension: vrmaExt
          ? {
              specVersion: vrmaExt.specVersion ?? null,
              humanoidBones: Object.keys(vrmaExt.humanoid?.humanBones ?? {}),
              expressionPresetKeys: Object.keys(vrmaExt.expressions?.preset ?? {}),
              expressionCustomKeys: Object.keys(vrmaExt.expressions?.custom ?? {}),
              lookAtNode: vrmaExt.lookAt?.node ?? null,
              lookAtOffsetFromHeadBone: vrmaExt.lookAt?.offsetFromHeadBone ?? null,
            }
          : null,
      };

      for (const t of config.times || []) {
        action.reset();
        action.play();
        action.setLoop(THREE.LoopOnce, 1);
        action.clampWhenFinished = true;
        mixer.setTime(t);
        vrm.update(0);
        scene.updateMatrixWorld(true);
        const timeLabel = String(t).replace(/[^0-9a-zA-Z.-]/g, '_');
        const renders = await cap.captureViews(`three-vrm-pose-t${timeLabel}`, requestedViews);
        capture.poses.push({
          id: `t${timeLabel}`,
          kind: 'vrma',
          animationClip: clip.name,
          time: t,
          actionTime: r6(action.time),
          humanoid: captureHumanoid(vrm),
          expressionValues: captureExpressionsState(vrm),
          morphInfluences: captureMorphInfluences(vrm),
          lookAt: captureLookAt(vrm),
          renders,
        });
      }
      mixer.stopAllAction();
      vrm.humanoid.resetNormalizedPose();
      vrm.expressionManager?.resetValues();
      vrm.update(0);
      scene.updateMatrixWorld(true);
    }

    // --- expression stills --------------------------------------------------------
    for (const exprName of config.expressions || []) {
      if (!vrm.expressionManager) break;
      const exists = vrm.expressionManager.getExpression(exprName);
      if (!exists) {
        capture.diagnostics.warnings.push(`expression '${exprName}' is not defined on this VRM; skipped`);
        continue;
      }
      vrm.expressionManager.resetValues();
      vrm.expressionManager.setValue(exprName, 1.0);
      vrm.update(0);
      scene.updateMatrixWorld(true);
      const safe = sanitizeName(exprName, 'expr');
      const views = requestedViews.includes('front') ? ['front'] : [requestedViews[0]];
      const renders = await cap.captureViews(`three-vrm-expr-${safe}`, views);
      capture.poses.push({
        id: `expr-${exprName}`,
        kind: 'expression',
        expression: exprName,
        weight: 1,
        humanoid: captureHumanoid(vrm),
        expressionValues: captureExpressionsState(vrm),
        morphInfluences: captureMorphInfluences(vrm),
        lookAt: captureLookAt(vrm),
        renders,
      });
    }

    capture.diagnostics.console = cap.consoleLog;
    return { ok: true, capture, images: cap.images, error: null };
  } catch (err) {
    const code = err?.assetcheckCode || 'capture-failed';
    const error = {
      code,
      message: String(err?.message ?? err),
      hint: err?.assetcheckHint ?? null,
      stack: err?.stack ? String(err.stack).split('\n').slice(0, 12).join('\n') : null,
    };
    return {
      ok: false,
      capture: null,
      images: cap.images,
      error,
      diagnostics: { console: cap.consoleLog, webgl: (() => { try { return probeWebGL(); } catch { return null; } })() },
    };
  } finally {
    console.warn = originalWarn;
    console.error = originalError;
  }
}

window.__assetcheck = {
  version: '1.0.0',
  ready: true,
  run,
  threeRevision: THREE.REVISION,
  probeWebGL,
};
