#!/usr/bin/env node
// Offline generator for the original, neutral geometric test mannequin:
//   <out>/<basename>.vrm            VRM 1.0 (VRMC_vrm 1.0) binary glTF
//   <out>/<basename>-check.vrma     VRM Animation 1.0 clip (humanoid + expressions + lookAt)
//   <out>/<basename>.manifest.json  expected values + checksums (protocol: fufuvrm.assetcheck.doll/1)
//
// No downloads, no third-party characters, no textures: every vertex is generated from
// primitives below, every color is a material baseColorFactor, and all metadata is neutral.
// Deterministic: rebuilding produces byte-identical files.

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { GltfBuilder, writeGlb, sha256Hex } from './lib/glb.mjs';
import * as G from './lib/geometry.mjs';
import * as Spec from './lib/spec.mjs';

const SCRIPT_DIR = path.dirname(fileURLToPath(import.meta.url));
const SCRIPT_REL = 'tools/assetcheck/scripts/generate-doll.mjs';
const SCHEMA_DOLL = 'fufuvrm.assetcheck.doll/1';
const SCHEMA_CAPTURE = 'fufuvrm.assetcheck.capture/1';

// ---------------------------------------------------------------------------
// CLI
// ---------------------------------------------------------------------------

function usage() {
  return [
    'usage: node tools/assetcheck/scripts/generate-doll.mjs --out <dir> [--basename mannequin]',
    '',
    'Writes <basename>.vrm (VRM 1.0 mannequin), <basename>-check.vrma (sampling clip) and',
    '<basename>.manifest.json into --out. The output directory must not be a tracked source folder;',
    'generated binaries are never committed (see tools/assetcheck/.gitignore).',
  ].join('\n');
}

function parseArgs(argv) {
  const opts = { out: null, basename: 'mannequin' };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--help' || a === '-h') {
      console.log(usage());
      process.exit(0);
    } else if (a === '--out' || a === '--out-dir' || a === '--output') {
      opts.out = argv[++i];
    } else if (a === '--basename' || a === '--name') {
      opts.basename = argv[++i];
    } else if (!opts.out && !a.startsWith('--')) {
      opts.out = a;
    } else {
      console.error(`generate-doll: unknown argument '${a}'\n${usage()}`);
      process.exit(2);
    }
  }
  if (!opts.out) {
    console.error(`generate-doll: --out <dir> is required\n${usage()}`);
    process.exit(2);
  }
  if (!/^[A-Za-z0-9._-]+$/.test(opts.basename)) {
    console.error('generate-doll: --basename may only contain [A-Za-z0-9._-]');
    process.exit(2);
  }
  return opts;
}

// ---------------------------------------------------------------------------
// Skeleton definition (T-pose, meters, glTF: +Y up, +Z forward, left = +X)
// ---------------------------------------------------------------------------

const LEFT_FINGER_CHAINS = [
  {
    bones: ['ThumbMetacarpal', 'ThumbProximal', 'ThumbDistal'],
    pts: [[0.625, 1.410, 0.022], [0.648, 1.408, 0.048], [0.668, 1.406, 0.072]],
    tip: [0.686, 1.404, 0.092],
    radii: [0.011, 0.010, 0.009, 0.0065],
  },
  {
    bones: ['IndexProximal', 'IndexIntermediate', 'IndexDistal'],
    pts: [[0.655, 1.435, 0.024], [0.688, 1.435, 0.024], [0.716, 1.435, 0.024]],
    tip: [0.742, 1.435, 0.024],
    radii: [0.008, 0.0075, 0.007, 0.0055],
  },
  {
    bones: ['MiddleProximal', 'MiddleIntermediate', 'MiddleDistal'],
    pts: [[0.658, 1.422, 0.004], [0.694, 1.422, 0.004], [0.724, 1.422, 0.004]],
    tip: [0.752, 1.422, 0.004],
    radii: [0.0082, 0.0077, 0.0072, 0.0057],
  },
  {
    bones: ['RingProximal', 'RingIntermediate', 'RingDistal'],
    pts: [[0.654, 1.409, -0.016], [0.687, 1.409, -0.016], [0.715, 1.409, -0.016]],
    tip: [0.741, 1.409, -0.016],
    radii: [0.0078, 0.0073, 0.0068, 0.0053],
  },
  {
    bones: ['LittleProximal', 'LittleIntermediate', 'LittleDistal'],
    pts: [[0.646, 1.396, -0.034], [0.673, 1.396, -0.034], [0.697, 1.396, -0.034]],
    tip: [0.720, 1.396, -0.034],
    radii: [0.007, 0.0066, 0.0062, 0.005],
  },
];

function mirrorName(name) {
  return name.startsWith('left') ? `right${name.slice(4)}` : name;
}

function mirrorPos(pos) {
  return [-pos[0], pos[1], pos[2]];
}

export function buildBoneSpecs() {
  const bones = [];
  const add = (name, parent, pos) => bones.push({ name, parent, pos });
  add('hips', null, [0, 0.95, 0]);
  add('spine', 'hips', [0, 1.06, 0]);
  add('chest', 'spine', [0, 1.20, 0]);
  add('upperChest', 'chest', [0, 1.34, 0]);
  add('neck', 'upperChest', [0, 1.48, 0]);
  add('head', 'neck', [0, 1.56, 0]);
  add('jaw', 'head', [0, 1.595, 0.045]);
  add('leftEye', 'head', [0.036, 1.675, 0.092]);
  add('rightEye', 'head', [-0.036, 1.675, 0.092]);

  for (const side of [1, -1]) {
    const prefix = side > 0 ? 'left' : 'right';
    const fix = side > 0 ? (p) => p : mirrorPos;
    add(`${prefix}Shoulder`, 'upperChest', fix([0.03, 1.42, 0]));
    add(`${prefix}UpperArm`, `${prefix}Shoulder`, fix([0.11, 1.42, 0]));
    add(`${prefix}LowerArm`, `${prefix}UpperArm`, fix([0.37, 1.42, 0]));
    add(`${prefix}Hand`, `${prefix}LowerArm`, fix([0.61, 1.42, 0]));
    for (const chain of LEFT_FINGER_CHAINS) {
      let parent = `${prefix}Hand`;
      for (let i = 0; i < chain.bones.length; i++) {
        const name = `${prefix}${chain.bones[i]}`;
        add(name, parent, fix(chain.pts[i]));
        parent = name;
      }
    }
  }

  for (const side of [1, -1]) {
    const prefix = side > 0 ? 'left' : 'right';
    const fix = side > 0 ? (p) => p : mirrorPos;
    add(`${prefix}UpperLeg`, 'hips', fix([0.085, 0.92, 0]));
    add(`${prefix}LowerLeg`, `${prefix}UpperLeg`, fix([0.085, 0.50, 0]));
    add(`${prefix}Foot`, `${prefix}LowerLeg`, fix([0.085, 0.08, 0]));
    add(`${prefix}Toes`, `${prefix}Foot`, fix([0.085, 0.025, 0.105]));
  }

  // Sanity: the set must be exactly the 55 VRM 1.0 humanoid bones, parents per spec.
  const names = bones.map((b) => b.name);
  if (names.length !== Spec.VRM1_ALL_BONES.length) {
    throw new Error(`internal: generated ${names.length} bones, expected ${Spec.VRM1_ALL_BONES.length}`);
  }
  const sortedNames = [...names].sort();
  const sortedSpec = [...Spec.VRM1_ALL_BONES].sort();
  for (let i = 0; i < sortedNames.length; i++) {
    if (sortedNames[i] !== sortedSpec[i]) throw new Error(`internal: bone set mismatch at ${i}: ${sortedNames[i]} vs ${sortedSpec[i]}`);
  }
  for (const bone of bones) {
    const expectedParent = Spec.VRM1_HUMANOID_PARENT[bone.name];
    if ((bone.parent ?? null) !== expectedParent) {
      throw new Error(`internal: bone ${bone.name} parent ${bone.parent} != ${expectedParent}`);
    }
  }
  return bones;
}

// ---------------------------------------------------------------------------
// Materials
// ---------------------------------------------------------------------------

const MATERIALS = [
  { name: 'MannequinTorso', rgba: [0.29, 0.42, 0.62, 1.0] },
  { name: 'MannequinSkin', rgba: [0.87, 0.80, 0.72, 1.0] },
  { name: 'MannequinLeftArm', rgba: [0.20, 0.72, 0.78, 1.0] },
  { name: 'MannequinRightArm', rgba: [0.82, 0.32, 0.72, 1.0] },
  { name: 'MannequinLeftLeg', rgba: [0.92, 0.68, 0.22, 1.0] },
  { name: 'MannequinRightLeg', rgba: [0.42, 0.74, 0.36, 1.0] },
  { name: 'MannequinDark', rgba: [0.12, 0.13, 0.16, 1.0] },
];

// ---------------------------------------------------------------------------
// Morph targets (only on the head mesh; index order = MANNEQUIN_MORPH_NAMES)
// ---------------------------------------------------------------------------

function headMorphDelta(morphName, p, tag) {
  if (!tag) return [0, 0, 0];
  const c = tag.center;
  const h = tag.half;
  const nx = (p[0] - c[0]) / h[0];
  const ny = (p[1] - c[1]) / h[1];
  let dx = 0;
  let dy = 0;

  if (tag.group === 'eyeL' || tag.group === 'eyeR') {
    const isLeft = tag.group === 'eyeL';
    let sY = 1;
    let sX = 1;
    switch (morphName) {
      case 'happy': sY = 0.55; break;
      case 'angry': sY = 0.72; break;
      case 'sad': sY = 0.85; break;
      case 'relaxed': sY = 0.62; break;
      case 'surprised': sY = 1.25; sX = 1.18; break;
      case 'blink': sY = 0.05; break;
      case 'blinkLeft': if (isLeft) sY = 0.05; break;
      case 'blinkRight': if (!isLeft) sY = 0.05; break;
      default: break;
    }
    dx += (sX - 1) * (p[0] - c[0]);
    dy += (sY - 1) * (p[1] - c[1]);
  } else if (tag.group === 'browL' || tag.group === 'browR') {
    const side = tag.group === 'browL' ? -1 : 1; // inner end points toward x = 0
    const inner = side * (p[0] - c[0]) / h[0];
    const innerPos = Math.max(0, inner);
    const outerPos = Math.max(0, -inner);
    switch (morphName) {
      case 'angry': dy += -0.012 * innerPos + 0.005 * outerPos; break;
      case 'sad': dy += 0.011 * innerPos - 0.005 * outerPos; break;
      case 'surprised': dy += 0.014; break;
      default: break;
    }
  } else if (tag.group === 'mouth') {
    const corner = nx * nx;
    let open = 0;
    let widen = 0;
    let cornerLift = 0;
    switch (morphName) {
      case 'happy': open = 0.008; widen = 0.18; cornerLift = 0.013; break;
      case 'angry': open = 0.004; widen = 0.04; cornerLift = -0.010; break;
      case 'sad': open = 0.003; widen = -0.10; cornerLift = -0.014; break;
      case 'relaxed': open = 0.0; widen = 0.10; cornerLift = 0.006; break;
      case 'surprised': open = 0.026; widen = -0.28; cornerLift = 0.0; break;
      case 'aa': open = 0.030; widen = 0.14; break;
      case 'ih': open = 0.010; widen = 0.30; break;
      case 'ou': open = 0.016; widen = -0.36; break;
      case 'ee': open = 0.014; widen = 0.34; break;
      case 'oh': open = 0.034; widen = -0.10; break;
      default: break;
    }
    dx += nx * h[0] * widen;
    dy += (ny >= 0 ? 0.22 : 0.80) * open * ny;
    dy += cornerLift * corner;
  }
  return [dx, dy, 0];
}

// ---------------------------------------------------------------------------
// Geometry assembly
// ---------------------------------------------------------------------------

function buildGeometry(bones) {
  const jointIndex = new Map(bones.map((b, i) => [b.name, i]));
  const J = (name) => {
    if (!jointIndex.has(name)) throw new Error(`internal: unknown bone ${name}`);
    return jointIndex.get(name);
  };
  const one = (bone) => () => [[J(bone), 1]];

  const bodyBuilders = {
    torso: new G.PrimitiveBuilder('torso', 0),
    skin: new G.PrimitiveBuilder('skin', 1),
    leftArm: new G.PrimitiveBuilder('leftArm', 2),
    rightArm: new G.PrimitiveBuilder('rightArm', 3),
    leftLeg: new G.PrimitiveBuilder('leftLeg', 4),
    rightLeg: new G.PrimitiveBuilder('rightLeg', 5),
    dark: new G.PrimitiveBuilder('dark', 6),
  };

  // --- torso (boxes) --------------------------------------------------------
  const torsoWeights = (p) => G.chainWeights(
    [J('hips'), J('spine'), J('chest'), J('upperChest')],
    p[1],
    [{ at: 1.00, band: 0.10 }, { at: 1.13, band: 0.12 }, { at: 1.30, band: 0.10 }],
  );
  bodyBuilders.torso.addGeometry(G.makeBox([0, 0.98, 0], [0.29, 0.16, 0.19]), torsoWeights);
  bodyBuilders.torso.addGeometry(G.makeBox([0, 1.11, 0], [0.25, 0.13, 0.17]), torsoWeights);
  bodyBuilders.torso.addGeometry(G.makeBox([0, 1.26, 0], [0.31, 0.20, 0.195]), torsoWeights);
  bodyBuilders.torso.addGeometry(G.makeBox([0, 1.40, 0], [0.29, 0.10, 0.18]), torsoWeights);

  // --- neck -----------------------------------------------------------------
  const neckWeights = (p) => G.chainWeights(
    [J('upperChest'), J('neck'), J('head')],
    p[1],
    [{ at: 1.47, band: 0.05 }, { at: 1.54, band: 0.05 }],
  );
  bodyBuilders.skin.addGeometry(
    G.makeCapsule([0, 1.435, 0], [0, 1.575, 0], 0.043, 0.040, { segs: 12, capRings: 3, cylRings: 4 }),
    neckWeights,
  );

  // --- arms + hands + fingers ------------------------------------------------
  for (const side of [1, -1]) {
    const prefix = side > 0 ? 'left' : 'right';
    const builder = side > 0 ? bodyBuilders.leftArm : bodyBuilders.rightArm;
    const fix = side > 0 ? (p) => p : mirrorPos;
    const coord = (p) => side * p[0];

    const shoulderWeights = (p) => G.chainWeights(
      [J('upperChest'), J(`${prefix}Shoulder`), J(`${prefix}UpperArm`)],
      coord(p),
      [{ at: 0.055, band: 0.04 }, { at: 0.14, band: 0.05 }],
    );
    const upperArmWeights = (p) => G.chainWeights(
      [J(`${prefix}UpperArm`), J(`${prefix}LowerArm`)],
      coord(p),
      [{ at: 0.37, band: 0.06 }],
    );
    const lowerArmWeights = (p) => G.chainWeights(
      [J(`${prefix}LowerArm`), J(`${prefix}Hand`)],
      coord(p),
      [{ at: 0.60, band: 0.05 }],
    );

    builder.addGeometry(G.makeEllipsoid(fix([0.125, 1.42, 0]), [0.052, 0.050, 0.050], 14, 8), shoulderWeights);
    builder.addGeometry(
      G.makeCapsule(fix([0.125, 1.42, 0]), fix([0.37, 1.42, 0]), 0.045, 0.037, { segs: 12, capRings: 3, cylRings: 2 }),
      upperArmWeights,
    );
    builder.addGeometry(
      G.makeCapsule(fix([0.37, 1.42, 0]), fix([0.595, 1.42, 0]), 0.037, 0.031, { segs: 12, capRings: 3, cylRings: 2 }),
      lowerArmWeights,
    );

    // palm (skin material, separate primitive)
    bodyBuilders.skin.addGeometry(G.makeBox(fix([0.641, 1.42, 0]), [0.062, 0.036, 0.082]), one(`${prefix}Hand`));

    // fingers: three capsules per chain, each rigid to its own phalanx bone
    for (const chain of LEFT_FINGER_CHAINS) {
      for (let i = 0; i < chain.bones.length; i++) {
        const bone = `${prefix}${chain.bones[i]}`;
        const from = fix(chain.pts[i]);
        const to = i + 1 < chain.bones.length ? fix(chain.pts[i + 1]) : fix(chain.tip);
        bodyBuilders.skin.addGeometry(
          G.makeCapsule(from, to, chain.radii[i], chain.radii[i + 1], { segs: 8, capRings: 2, cylRings: 1 }),
          one(bone),
        );
      }
    }
  }

  // --- legs + shoes -----------------------------------------------------------
  for (const side of [1, -1]) {
    const prefix = side > 0 ? 'left' : 'right';
    const builder = side > 0 ? bodyBuilders.leftLeg : bodyBuilders.rightLeg;
    const fix = side > 0 ? (p) => p : mirrorPos;

    const legWeights = (p) => G.chainWeights(
      [J('hips'), J(`${prefix}UpperLeg`), J(`${prefix}LowerLeg`), J(`${prefix}Foot`)],
      -p[1],
      [{ at: -0.895, band: 0.06 }, { at: -0.50, band: 0.07 }, { at: -0.11, band: 0.05 }],
    );

    builder.addGeometry(
      G.makeCapsule(fix([0.085, 0.915, 0]), fix([0.085, 0.505, 0]), 0.072, 0.055, { segs: 12, capRings: 3, cylRings: 2 }),
      legWeights,
    );
    builder.addGeometry(
      G.makeCapsule(fix([0.085, 0.505, 0]), fix([0.085, 0.095, 0]), 0.055, 0.042, { segs: 12, capRings: 3, cylRings: 2 }),
      legWeights,
    );

    const shoeWeights = (p) => G.chainWeights(
      [J(`${prefix}Foot`), J(`${prefix}Toes`)],
      p[2],
      [{ at: 0.085, band: 0.05 }],
    );
    bodyBuilders.dark.addGeometry(G.makeBox(fix([0.085, 0.045, 0.05]), [0.10, 0.09, 0.24]), shoeWeights);
  }

  // --- head (separate mesh so it can carry the morph targets) -------------------
  const headBuilders = {
    headSkin: new G.PrimitiveBuilder('headSkin', 1),
    headDark: new G.PrimitiveBuilder('headDark', 6),
  };

  headBuilders.headSkin.addGeometry(
    G.makeEllipsoid([0, 1.665, 0.005], [0.105, 0.122, 0.112], 16, 10),
    one('head'),
  );
  headBuilders.headSkin.addGeometry(G.makeBox([0, 1.648, 0.116], [0.022, 0.036, 0.026]), one('head')); // nose
  headBuilders.headSkin.addGeometry(
    G.makeEllipsoid([0.108, 1.66, 0.004], [0.020, 0.038, 0.028], 10, 6),
    one('head'),
  );
  headBuilders.headSkin.addGeometry(
    G.makeEllipsoid([-0.108, 1.66, 0.004], [0.020, 0.038, 0.028], 10, 6),
    one('head'),
  );

  const eyeLTag = { group: 'eyeL', center: [0.036, 1.675, 0.104], half: [0.024, 0.028, 0.012] };
  const eyeRTag = { group: 'eyeR', center: [-0.036, 1.675, 0.104], half: [0.024, 0.028, 0.012] };
  const browLTag = { group: 'browL', center: [0.038, 1.716, 0.101], half: [0.021, 0.0045, 0.007] };
  const browRTag = { group: 'browR', center: [-0.038, 1.716, 0.101], half: [0.021, 0.0045, 0.007] };
  const mouthTag = { group: 'mouth', center: [0, 1.604, 0.102], half: [0.024, 0.006, 0.006] };

  headBuilders.headDark.addGeometry(G.makeEllipsoid(eyeLTag.center, eyeLTag.half, 12, 8), one('leftEye'), eyeLTag);
  headBuilders.headDark.addGeometry(G.makeEllipsoid(eyeRTag.center, eyeRTag.half, 12, 8), one('rightEye'), eyeRTag);
  headBuilders.headDark.addGeometry(G.makeBox(browLTag.center, [0.042, 0.009, 0.014], [3, 1, 1]), one('head'), browLTag);
  headBuilders.headDark.addGeometry(G.makeBox(browRTag.center, [0.042, 0.009, 0.014], [3, 1, 1]), one('head'), browRTag);
  headBuilders.headDark.addGeometry(G.makeBox(mouthTag.center, [0.048, 0.012, 0.012], [4, 1, 1]), one('head'), mouthTag);

  const body = Object.values(bodyBuilders).filter((b) => b.vertexCount > 0);
  const head = Object.values(headBuilders).filter((b) => b.vertexCount > 0);
  return { body, head };
}

// ---------------------------------------------------------------------------
// glTF / VRM assembly
// ---------------------------------------------------------------------------

function r6(x) {
  return Math.round(x * 1e6) / 1e6;
}

function emitPrimitive(gb, builder, morphTargets) {
  const g = gb;
  const vertexCount = builder.vertexCount;
  const positions = new Float32Array(builder.positions);
  const normals = new Float32Array(builder.normals);
  const joints = new Uint8Array(builder.joints);
  const weights = new Float32Array(builder.weights);
  const indices = new Uint16Array(builder.indices);
  if (vertexCount > 65535) throw new Error('internal: primitive exceeds Uint16 index range');

  const attributes = {
    POSITION: g.addFloatAccessor(positions, 'VEC3', { target: Spec.ARRAY_BUFFER, minMax: true, name: `${builder.name}_POSITION` }),
    NORMAL: g.addFloatAccessor(normals, 'VEC3', { target: Spec.ARRAY_BUFFER, name: `${builder.name}_NORMAL` }),
    JOINTS_0: g.addAccessor(joints, 'VEC4', Spec.UNSIGNED_BYTE, { target: Spec.ARRAY_BUFFER, name: `${builder.name}_JOINTS_0` }),
    WEIGHTS_0: g.addFloatAccessor(weights, 'VEC4', { target: Spec.ARRAY_BUFFER, name: `${builder.name}_WEIGHTS_0` }),
  };
  const primitive = {
    attributes,
    indices: g.addIndexAccessor(indices, { name: `${builder.name}_indices` }),
    material: builder.materialIndex,
    mode: 4,
  };

  if (morphTargets && morphTargets.length > 0) {
    const targetCount = morphTargets.length;
    primitive.targets = [];
    for (let t = 0; t < targetCount; t++) {
      const deltas = new Float32Array(vertexCount * 3);
      for (let v = 0; v < vertexCount; v++) {
        const p = [idPos(positions, v, 0), idPos(positions, v, 1), idPos(positions, v, 2)];
        const d = morphTargets[t](p, builder.tags[v]);
        deltas[v * 3] = d[0];
        deltas[v * 3 + 1] = d[1];
        deltas[v * 3 + 2] = d[2];
      }
      primitive.targets.push({
        POSITION: g.addFloatAccessor(deltas, 'VEC3', { target: Spec.ARRAY_BUFFER, minMax: true, name: `${builder.name}_morph_${t}` }),
      });
    }
  }
  return primitive;
}

function idPos(arr, vertex, comp) {
  return arr[vertex * 3 + comp];
}

export function buildVrm(bones, geometry) {
  const gb = new GltfBuilder();
  const gltf = gb.json;

  // --- nodes: Root(0), 55 bones, body mesh node, head mesh node ---
  const nodes = [{ name: 'Root', children: [] }];
  const boneNodeIndex = new Map();
  for (const bone of bones) {
    const node = {
      name: bone.name[0].toUpperCase() + bone.name.slice(1),
      translation: [0, 0, 0],
    };
    boneNodeIndex.set(bone.name, nodes.length);
    nodes.push(node);
  }
  for (const bone of bones) {
    const node = nodes[boneNodeIndex.get(bone.name)];
    const parentPos = bone.parent ? bones.find((b) => b.name === bone.parent).pos : [0, 0, 0];
    node.translation = [r6(bone.pos[0] - parentPos[0]), r6(bone.pos[1] - parentPos[1]), r6(bone.pos[2] - parentPos[2])];
    const parentNode = bone.parent ? nodes[boneNodeIndex.get(bone.parent)] : nodes[0];
    (parentNode.children ??= []).push(boneNodeIndex.get(bone.name));
  }

  const bodyNodeIndex = nodes.length;
  nodes.push({ name: 'MannequinBodyMesh', mesh: 0, skin: 0 });
  const headNodeIndex = nodes.length;
  nodes.push({ name: 'MannequinHeadMesh', mesh: 1, skin: 0 });
  nodes[0].children = [boneNodeIndex.get('hips'), bodyNodeIndex, headNodeIndex];

  // --- materials ---
  gltf.materials = MATERIALS.map((m) => ({
    name: m.name,
    pbrMetallicRoughness: {
      baseColorFactor: m.rgba,
      metallicFactor: 0.0,
      roughnessFactor: 0.85,
    },
    doubleSided: false,
  }));

  // --- meshes ---
  const bodyPrimitives = geometry.body.map((b) => emitPrimitive(gb, b, null));
  const headMorphFns = Spec.MANNEQUIN_MORPH_NAMES.map((name) => (p, tag) => headMorphDelta(name, p, tag));
  const headPrimitives = geometry.head.map((b) => emitPrimitive(gb, b, headMorphFns));

  gltf.meshes = [
    { name: 'MannequinBody', primitives: bodyPrimitives },
    {
      name: 'MannequinHead',
      primitives: headPrimitives,
      weights: new Array(Spec.MANNEQUIN_MORPH_NAMES.length).fill(0),
      extras: { targetNames: [...Spec.MANNEQUIN_MORPH_NAMES] },
    },
  ];

  // --- skin: joints = all 55 humanoid bone nodes; IBM = inverse bind world (translation-only rest) ---
  const jointNodes = bones.map((b) => boneNodeIndex.get(b.name));
  const ibm = new Float32Array(bones.length * 16);
  for (let i = 0; i < bones.length; i++) {
    const p = bones[i].pos;
    const m = [
      1, 0, 0, 0,
      0, 1, 0, 0,
      0, 0, 1, 0,
      -p[0], -p[1], -p[2], 1,
    ];
    ibm.set(m, i * 16);
  }
  const ibmAccessor = gb.addFloatAccessor(ibm, 'MAT4', { count: bones.length, name: 'inverseBindMatrices' });
  gltf.skins = [{
    name: 'MannequinSkin',
    skeleton: boneNodeIndex.get('hips'),
    joints: jointNodes,
    inverseBindMatrices: ibmAccessor,
  }];

  gltf.nodes = nodes;
  gltf.scenes = [{ name: 'MannequinScene', nodes: [0] }];
  gltf.scene = 0;
  gltf.extensionsUsed = ['VRMC_vrm'];

  const headNode = headNodeIndex;
  const bind = (index, weight = 1) => ({ node: headNode, index, weight });
  const humanBones = {};
  for (const bone of bones) humanBones[bone.name] = { node: boneNodeIndex.get(bone.name) };

  gltf.extensions = {
    VRMC_vrm: {
      specVersion: '1.0',
      meta: {
        name: 'FuFuVrm AssetCheck Mannequin',
        version: '1.0.0',
        authors: ['FuFuVrm'],
        copyrightInformation: 'Original geometric test mannequin generated offline by tools/assetcheck. No third-party characters, textures, or data.',
        references: [],
        thirdPartyLicenses: 'None. Contains no third-party assets, textures, or downloaded character data.',
        licenseUrl: Spec.VRM1_LICENSE_URL,
        avatarPermission: 'onlyAuthor',
        allowExcessivelyViolentUsage: false,
        allowExcessivelySexualUsage: false,
        commercialUsage: 'personalNonProfit',
        allowPoliticalOrReligiousUsage: false,
        allowAntisocialOrHateUsage: false,
        creditNotation: 'unnecessary',
        allowRedistribution: false,
        modification: 'allowModification',
      },
      humanoid: { humanBones },
      firstPerson: {
        meshAnnotations: [
          { node: bodyNodeIndex, type: 'both' },
          { node: headNode, type: 'both' },
        ],
      },
      lookAt: {
        type: 'bone',
        offsetFromHeadBone: [0, 0.115, 0.092],
        rangeMapHorizontalInner: { inputMaxValue: 90, outputScale: 10 },
        rangeMapHorizontalOuter: { inputMaxValue: 90, outputScale: 10 },
        rangeMapVerticalDown: { inputMaxValue: 90, outputScale: 10 },
        rangeMapVerticalUp: { inputMaxValue: 90, outputScale: 10 },
      },
      expressions: {
        preset: {
          happy: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.happy)] },
          angry: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.angry)] },
          sad: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.sad)] },
          relaxed: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.relaxed)] },
          surprised: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.surprised)] },
          blink: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.blink)] },
          blinkLeft: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.blinkLeft)] },
          blinkRight: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.blinkRight)] },
          aa: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.aa)] },
          ih: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.ih)] },
          ou: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.ou)] },
          ee: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.ee)] },
          oh: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.oh)] },
        },
        custom: {
          checkSmile: { morphTargetBinds: [bind(Spec.MANNEQUIN_MORPH_INDEX.happy, 0.6)] },
        },
      },
    },
  };

  const { json, bin } = gb.finish();
  const glb = writeGlb(json, bin);
  return {
    glb,
    json,
    counts: {
      nodes: nodes.length,
      meshes: 2,
      primitives: bodyPrimitives.length + headPrimitives.length,
      vertices: geometry.body.concat(geometry.head).reduce((s, b) => s + b.vertexCount, 0),
      triangles: geometry.body.concat(geometry.head).reduce((s, b) => s + b.indices.length / 3, 0),
    },
    boneNodeIndex,
    bodyNodeIndex,
    headNodeIndex,
  };
}

// ---------------------------------------------------------------------------
// VRMA (VRM Animation 1.0) sampling clip
// ---------------------------------------------------------------------------

export const VRMA_CLIP_NAME = 'MannequinWave';
export const VRMA_KEY_TIMES = [0, 0.25, 0.5, 0.75, 1.0];

// Single-axis local rotations (degrees) of normalized humanoid bones.
export const VRMA_ROTATION_KEYS = [
  { bone: 'hips', axis: 'y', deg: [0, 8, 0, -8, 0] },
  { bone: 'spine', axis: 'x', deg: [0, 6, 0, -4, 0] },
  { bone: 'chest', axis: 'x', deg: [0, 3, 0, -2, 0] },
  { bone: 'neck', axis: 'y', deg: [0, 10, 0, -10, 0] },
  { bone: 'head', axis: 'x', deg: [0, -8, 0, 6, 0] },
  { bone: 'leftShoulder', axis: 'z', deg: [0, 4, 6, 2, 0] },
  { bone: 'leftUpperArm', axis: 'z', deg: [0, 45, 70, 30, 0] },
  { bone: 'leftLowerArm', axis: 'y', deg: [0, -50, -70, -30, 0] },
  { bone: 'leftHand', axis: 'z', deg: [0, 15, 25, 10, 0] },
  { bone: 'rightShoulder', axis: 'z', deg: [0, -4, -6, -2, 0] },
  { bone: 'rightUpperArm', axis: 'z', deg: [0, -35, -60, -25, 0] },
  { bone: 'rightLowerArm', axis: 'y', deg: [0, 40, 65, 25, 0] },
  { bone: 'rightHand', axis: 'z', deg: [0, -12, -20, -8, 0] },
  { bone: 'leftUpperLeg', axis: 'x', deg: [0, -25, -35, -15, 0] },
  { bone: 'leftLowerLeg', axis: 'x', deg: [0, 35, 55, 20, 0] },
  { bone: 'leftFoot', axis: 'x', deg: [0, -10, -15, -8, 0] },
  { bone: 'rightUpperLeg', axis: 'x', deg: [0, 20, 28, 12, 0] },
  { bone: 'rightLowerLeg', axis: 'x', deg: [0, 10, 30, 15, 0] },
  { bone: 'rightFoot', axis: 'x', deg: [0, -5, -10, -5, 0] },
];

// hips translation keys (absolute local position of the normalized hips bone, meters)
export const VRMA_HIPS_TRANSLATION = [
  [0, 0.95, 0], [0, 0.935, 0], [0, 0.95, 0], [0, 0.965, 0], [0, 0.95, 0],
];

// Expression weights carried by translation.x channels on dedicated VRMA nodes.
export const VRMA_EXPRESSION_KEYS = {
  preset: {
    happy: [0, 0.5, 1.0, 0.5, 0],
    aa: [0, 1.0, 0.25, 0, 0],
    blink: [0, 0, 0, 1, 0],
  },
  custom: {
    checkSmile: [0, 0.6, 0, 0, 0],
  },
};

export const VRMA_LOOKAT_YAW_DEG = [0, 15, 0, -15, 0];

const VRMA_HUMAN_BONES = [
  'hips', 'spine', 'chest', 'upperChest', 'neck', 'head',
  'leftShoulder', 'leftUpperArm', 'leftLowerArm', 'leftHand',
  'rightShoulder', 'rightUpperArm', 'rightLowerArm', 'rightHand',
  'leftUpperLeg', 'leftLowerLeg', 'leftFoot', 'leftToes',
  'rightUpperLeg', 'rightLowerLeg', 'rightFoot', 'rightToes',
];

function quatFromAxisDeg(axis, deg) {
  const half = (deg * Math.PI) / 360;
  const s = Math.sin(half);
  const c = Math.cos(half);
  if (axis === 'x') return [s, 0, 0, c];
  if (axis === 'y') return [0, s, 0, c];
  return [0, 0, s, c];
}

export function buildVrma(bones) {
  const gb = new GltfBuilder();
  const gltf = gb.json;
  delete gltf.meshes;
  delete gltf.materials;

  const restPos = new Map(bones.map((b) => [b.name, b.pos]));
  const nodes = [];
  const nodeOf = new Map();
  const pushNode = (name, translation) => {
    nodeOf.set(name, nodes.length);
    nodes.push({ name, translation: translation.map(r6) });
    return nodes.length - 1;
  };
  for (const name of VRMA_HUMAN_BONES) {
    if (!restPos.has(name)) throw new Error(`internal: missing rest position for ${name}`);
    pushNode(name, restPos.get(name));
  }
  const exprNodes = {};
  for (const [kind, table] of Object.entries(VRMA_EXPRESSION_KEYS)) {
    exprNodes[kind] = {};
    for (const key of Object.keys(table)) {
      exprNodes[kind][key] = pushNode(kind === 'preset' ? `expr_${key}` : `expr_custom_${key}`, [0, 0, 0]);
    }
  }
  const lookAtNode = pushNode('lookAt', [0, 0, 0]);

  const times = new Float32Array(VRMA_KEY_TIMES);
  const timeAccessor = gb.addFloatAccessor(times, 'SCALAR', { minMax: true, name: 'MannequinWave_times' });

  const samplers = [];
  const channels = [];
  const addChannel = (nodeIndex, path, values, comps) => {
    const out = gb.addFloatAccessor(new Float32Array(values), comps === 4 ? 'VEC4' : 'VEC3', { name: `ch_${nodeIndex}_${path}_${channels.length}` });
    samplers.push({ input: timeAccessor, output: out, interpolation: 'LINEAR' });
    channels.push({ sampler: samplers.length - 1, target: { node: nodeIndex, path } });
  };

  // hips translation (absolute normalized-hips local position)
  addChannel(nodeOf.get('hips'), 'translation', VRMA_HIPS_TRANSLATION.flat(), 3);

  // bone rotations
  for (const entry of VRMA_ROTATION_KEYS) {
    const nodeIndex = nodeOf.get(entry.bone);
    if (nodeIndex === undefined) throw new Error(`internal: VRMA bone ${entry.bone} has no node`);
    const values = [];
    for (const deg of entry.deg) values.push(...quatFromAxisDeg(entry.axis, deg));
    addChannel(nodeIndex, 'rotation', values, 4);
  }

  // expression weights through translation.x
  for (const [kind, table] of Object.entries(VRMA_EXPRESSION_KEYS)) {
    for (const [key, weights] of Object.entries(table)) {
      const nodeIndex = exprNodes[kind][key];
      const values = [];
      for (const w of weights) values.push(w, 0, 0);
      addChannel(nodeIndex, 'translation', values, 3);
    }
  }

  // lookAt rotation (yaw around Y; VRMLookAtQuaternionProxy reads Euler YXZ yaw/pitch)
  {
    const values = [];
    for (const deg of VRMA_LOOKAT_YAW_DEG) values.push(...quatFromAxisDeg('y', deg));
    addChannel(lookAtNode, 'rotation', values, 4);
  }

  gltf.nodes = nodes;
  gltf.scenes = [{ name: 'MannequinWaveScene', nodes: nodes.map((_, i) => i) }];
  gltf.scene = 0;
  gltf.animations = [{ name: VRMA_CLIP_NAME, samplers, channels }];
  gltf.extensionsUsed = ['VRMC_vrm_animation'];

  const humanBones = {};
  for (const name of VRMA_HUMAN_BONES) humanBones[name] = { node: nodeOf.get(name) };
  const expressionsExt = { preset: {}, custom: {} };
  for (const key of Object.keys(VRMA_EXPRESSION_KEYS.preset)) expressionsExt.preset[key] = { node: exprNodes.preset[key] };
  for (const key of Object.keys(VRMA_EXPRESSION_KEYS.custom)) expressionsExt.custom[key] = { node: exprNodes.custom[key] };

  gltf.extensions = {
    VRMC_vrm_animation: {
      specVersion: '1.0',
      humanoid: { humanBones },
      expressions: expressionsExt,
      lookAt: { node: lookAtNode, offsetFromHeadBone: [0, 0.115, 0.092] },
    },
  };

  const { json, bin } = gb.finish();
  const glb = writeGlb(json, bin);
  return { glb, json, nodeOf, counts: { nodes: nodes.length, channels: channels.length, samplers: samplers.length } };
}

// ---------------------------------------------------------------------------
// Manifest
// ---------------------------------------------------------------------------

function roundDeep(value) {
  if (typeof value === 'number') return Math.round(value * 1e6) / 1e6;
  if (Array.isArray(value)) return value.map(roundDeep);
  if (value && typeof value === 'object') {
    const out = {};
    for (const [k, v] of Object.entries(value)) out[k] = roundDeep(v);
    return out;
  }
  return value;
}

function weightedJointSet(geometry) {
  const used = new Set();
  for (const builder of [...geometry.body, ...geometry.head]) {
    for (let i = 0; i < builder.joints.length; i += 4) {
      for (let c = 0; c < 4; c++) {
        if (builder.weights[i + c] > 1e-4) used.add(builder.joints[i + c]);
      }
    }
  }
  return used;
}

function buildManifest({ bones, geometry, vrm, vrma, files, vrmMeta }) {
  const weighted = weightedJointSet(geometry);
  const boneInfo = {};
  for (let i = 0; i < bones.length; i++) {
    boneInfo[bones[i].name] = {
      jointIndex: i,
      nodeIndex: vrm.boneNodeIndex.get(bones[i].name),
      nodeName: bones[i].name[0].toUpperCase() + bones[i].name.slice(1),
      parent: bones[i].parent,
      worldRest: bones[i].pos.map(r6),
      weighted: weighted.has(i),
    };
  }
  const expectedAt = {};
  for (let k = 0; k < VRMA_KEY_TIMES.length; k++) {
    const t = VRMA_KEY_TIMES[k];
    const exprs = {};
    for (const [kind, table] of Object.entries(VRMA_EXPRESSION_KEYS)) {
      for (const [key, weights] of Object.entries(table)) exprs[key] = weights[k];
    }
    const rotations = {};
    for (const entry of VRMA_ROTATION_KEYS) rotations[entry.bone] = { axis: entry.axis, deg: entry.deg[k] };
    expectedAt[`t=${t}`] = { expressions: exprs, rotations, hipsTranslation: VRMA_HIPS_TRANSLATION[k], lookAtYawDeg: VRMA_LOOKAT_YAW_DEG[k] };
  }

  return {
    schema: SCHEMA_DOLL,
    generator: { script: SCRIPT_REL, deterministic: true, downloads: 'none', textures: 0 },
    files,
    vrm: {
      format: 'VRM 1.0 (VRMC_vrm 1.0) binary glTF',
      coordinateSystem: 'glTF right-handed, +Y up, +Z forward, left side = +X, meters',
      restPose: 'T-pose',
      meta: vrmMeta,
      counts: vrm.counts,
      textures: 0,
      images: 0,
      materials: MATERIALS.map((m, index) => ({ index, name: m.name, baseColorFactor: m.rgba })),
      humanoid: {
        requiredBonesPresent: Spec.VRM1_REQUIRED_BONES.every((n) => boneInfo[n]),
        declaredBoneCount: bones.length,
        weightedJointCount: weighted.size,
        unweightedBones: bones.filter((_, i) => !weighted.has(i)).map((b) => b.name),
        bones: boneInfo,
      },
      morphTargets: { MannequinHead: [...Spec.MANNEQUIN_MORPH_NAMES] },
      expressions: {
        preset: Object.fromEntries(
          Object.keys({
            happy: 0, angry: 0, sad: 0, relaxed: 0, surprised: 0, blink: 0, blinkLeft: 0, blinkRight: 0,
            aa: 0, ih: 0, ou: 0, ee: 0, oh: 0,
          }).map((key) => [key, [{ nodeName: 'MannequinHeadMesh', morphTargetIndex: Spec.MANNEQUIN_MORPH_INDEX[key], weight: 1 }]]),
        ),
        custom: { checkSmile: [{ nodeName: 'MannequinHeadMesh', morphTargetIndex: Spec.MANNEQUIN_MORPH_INDEX.happy, weight: 0.6 }] },
      },
    },
    vrma: {
      format: 'VRM Animation 1.0 (VRMC_vrm_animation 1.0) binary glTF',
      clipName: VRMA_CLIP_NAME,
      durationSeconds: VRMA_KEY_TIMES[VRMA_KEY_TIMES.length - 1],
      keyTimes: VRMA_KEY_TIMES,
      humanoidBones: VRMA_HUMAN_BONES,
      expressionTracks: {
        preset: Object.keys(VRMA_EXPRESSION_KEYS.preset),
        custom: Object.keys(VRMA_EXPRESSION_KEYS.custom),
      },
      lookAtNode: 'lookAt',
      counts: vrma.counts,
      expectedAtKeyTimes: expectedAt,
      notes: [
        'Expression weights are carried by translation.x on dedicated VRMA nodes (VRM Animation 1.0 convention).',
        'Only the hips may carry a translation track; every other humanoid channel is rotation only.',
        'VRMA humanoid nodes are flat (no hierarchy) with rest translations equal to the model T-pose world positions.',
      ],
    },
    checks: {
      requiredHumanoidBones: Spec.VRM1_REQUIRED_BONES,
      expectedSkeleton: bones.map((b) => ({ name: b.name, parent: b.parent, worldRest: b.pos.map(r6) })),
    },
  };
}

// ---------------------------------------------------------------------------
// Main
// ---------------------------------------------------------------------------

function main() {
  const opts = parseArgs(process.argv.slice(2));
  const outDir = path.resolve(opts.out);
  fs.mkdirSync(outDir, { recursive: true });

  const bones = buildBoneSpecs();
  const geometry = buildGeometry(bones);
  const vrm = buildVrm(bones, geometry);
  const vrma = buildVrma(bones);

  const meta = vrm.json.extensions.VRMC_vrm.meta;
  const vrmPath = path.join(outDir, `${opts.basename}.vrm`);
  const vrmaPath = path.join(outDir, `${opts.basename}-check.vrma`);
  const manifestPath = path.join(outDir, `${opts.basename}.manifest.json`);

  fs.writeFileSync(vrmPath, vrm.glb);
  fs.writeFileSync(vrmaPath, vrma.glb);

  const files = {
    vrm: { fileName: path.basename(vrmPath), path: vrmPath, bytes: vrm.glb.length, sha256: sha256Hex(vrm.glb) },
    vrma: { fileName: path.basename(vrmaPath), path: vrmaPath, bytes: vrma.glb.length, sha256: sha256Hex(vrma.glb) },
    manifest: { fileName: path.basename(manifestPath), path: manifestPath, schema: SCHEMA_DOLL },
  };
  const manifest = buildManifest({ bones, geometry, vrm, vrma, files, vrmMeta: roundDeep(meta) });
  fs.writeFileSync(manifestPath, `${JSON.stringify(manifest, null, 2)}\n`);

  const summary = {
    ok: true,
    schema: SCHEMA_DOLL,
    captureSchema: SCHEMA_CAPTURE,
    outDir,
    files: {
      vrm: { path: vrmPath, bytes: files.vrm.bytes, sha256: files.vrm.sha256 },
      vrma: { path: vrmaPath, bytes: files.vrma.bytes, sha256: files.vrma.sha256 },
      manifest: { path: manifestPath },
    },
    counts: {
      nodes: vrm.counts.nodes,
      bones: bones.length,
      vertices: vrm.counts.vertices,
      triangles: vrm.counts.triangles,
      primitives: vrm.counts.primitives,
      morphTargets: Spec.MANNEQUIN_MORPH_NAMES.length,
      vrmaChannels: vrma.counts.channels,
    },
    notes: [
      'Original geometric mannequin: no downloaded characters, no textures, no third-party data.',
      'Not a commercial asset: avatarPermission=onlyAuthor, commercialUsage=personalNonProfit, allowRedistribution=false.',
      'Generated files are local artifacts; never commit them (tools/assetcheck/.gitignore excludes *.vrm/*.vrma).',
    ],
  };
  console.log(JSON.stringify(summary, null, 2));
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    main();
  } catch (err) {
    console.error(`generate-doll: ${err && err.stack ? err.stack : err}`);
    process.exit(1);
  }
}

export { SCRIPT_DIR, SCHEMA_DOLL, SCHEMA_CAPTURE, MATERIALS, headMorphDelta };
