#!/usr/bin/env node
// Independent structural verifier for VRM 1.0 (.vrm) and VRM Animation 1.0 (.vrma) files.
// Pure Node built-ins; no dependency on the generator and no third-party libraries.
//
// usage: node tools/assetcheck/scripts/verify-vrm.mjs <file.vrm|file.vrma> [--json]

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseGlb, readAccessor, mat4FromTRS, mat4Multiply, TYPE_COMPONENTS, sha256Hex } from './lib/glb.mjs';
import * as Spec from './lib/spec.mjs';

const REQUIRED_KEYS = new Set(Spec.VRM1_REQUIRED_BONES);

function usage() {
  return 'usage: node tools/assetcheck/scripts/verify-vrm.mjs <file.vrm|file.vrma> [--json]';
}

function isFiniteNumberArray(arr, len) {
  return Array.isArray(arr) && arr.length === len && arr.every((v) => typeof v === 'number' && Number.isFinite(v));
}

function isValidBone(name) {
  return Spec.VRM1_ALL_BONES.includes(name);
}

class IssueBag {
  constructor() {
    this.errors = [];
    this.warnings = [];
  }
  error(code, message) { this.errors.push({ code, message }); }
  warn(code, message) { this.warnings.push({ code, message }); }
}

function buildParentMaps(gltf, bag) {
  const nodes = gltf.nodes || [];
  const parent = new Array(nodes.length).fill(-1);
  for (let i = 0; i < nodes.length; i++) {
    const children = nodes[i].children || [];
    for (const c of children) {
      if (!Number.isInteger(c) || c < 0 || c >= nodes.length) {
        bag.error('node.child.outOfRange', `node ${i} child ${c} out of range`);
        continue;
      }
      if (parent[c] !== -1) bag.error('node.child.multiParent', `node ${c} has multiple parents (${parent[c]}, ${i})`);
      parent[c] = i;
    }
  }
  return parent;
}

function computeWorldMatrices(gltf, parent, bag) {
  const nodes = gltf.nodes || [];
  const cache = new Array(nodes.length).fill(null);
  const visiting = new Set();
  const worldOf = (i) => {
    if (cache[i]) return cache[i];
    if (visiting.has(i)) {
      bag.error('node.cycle', `node hierarchy cycle at ${i}`);
      return mat4FromTRS();
    }
    visiting.add(i);
    const n = nodes[i];
    let local;
    if (Array.isArray(n.matrix) && n.matrix.length === 16) {
      local = Float64Array.from(n.matrix);
    } else {
      const t = isFiniteNumberArray(n.translation, 3) ? n.translation : [0, 0, 0];
      const q = isFiniteNumberArray(n.rotation, 4) ? n.rotation : [0, 0, 0, 1];
      const s = isFiniteNumberArray(n.scale, 3) ? n.scale : [1, 1, 1];
      if (n.translation !== undefined && !isFiniteNumberArray(n.translation, 3)) bag.error('node.translation', `node ${i} has malformed translation`);
      if (n.rotation !== undefined && !isFiniteNumberArray(n.rotation, 4)) bag.error('node.rotation', `node ${i} has malformed rotation`);
      local = mat4FromTRS(t, q, s);
    }
    const p = parent[i];
    const world = p >= 0 ? mat4Multiply(worldOf(p), local) : local;
    visiting.delete(i);
    cache[i] = world;
    return world;
  };
  for (let i = 0; i < nodes.length; i++) worldOf(i);
  return cache;
}

function verifyGeneric(gltf, bin, bag, stats) {
  const asset = gltf.asset || {};
  if (asset.version !== '2.0') bag.error('asset.version', `asset.version is '${asset.version}', expected '2.0'`);

  // buffers / bufferViews
  const buffers = gltf.buffers || [];
  if (buffers.length === 0) bag.error('buffers.empty', 'no buffers declared');
  buffers.forEach((b, i) => {
    if (i === 0) {
      if (!(b.byteLength <= bin.length)) bag.error('buffer.byteLength', `buffer 0 byteLength ${b.byteLength} > BIN chunk ${bin.length}`);
      if (b.byteLength > bin.length + 3) bag.error('buffer.byteLength', 'buffer 0 exceeds BIN chunk');
    } else if (b.uri === undefined) {
      bag.error('buffer.multiple', `buffer ${i} has no uri`);
    }
  });
  (gltf.bufferViews || []).forEach((bv, i) => {
    if (!Number.isInteger(bv.buffer) || bv.buffer < 0 || bv.buffer >= Math.max(1, buffers.length)) bag.error('bufferView.buffer', `bufferView ${i} bad buffer ${bv.buffer}`);
    if (!Number.isInteger(bv.byteLength) || bv.byteLength <= 0) bag.error('bufferView.byteLength', `bufferView ${i} byteLength ${bv.byteLength}`);
    const off = bv.byteOffset || 0;
    if (off < 0 || off + bv.byteLength > bin.length) bag.error('bufferView.bounds', `bufferView ${i} [${off}, ${off + bv.byteLength}) exceeds BIN (${bin.length})`);
    if (bv.byteStride !== undefined && (bv.byteStride < 4 || bv.byteStride > 252 || bv.byteStride % 4 !== 0)) {
      bag.error('bufferView.byteStride', `bufferView ${i} byteStride ${bv.byteStride} not in 4..252 multiple of 4`);
    }
  });

  // accessors
  const accessors = gltf.accessors || [];
  accessors.forEach((acc, i) => {
    const comps = TYPE_COMPONENTS[acc.type];
    if (!comps) { bag.error('accessor.type', `accessor ${i} unknown type ${acc.type}`); return; }
    const ct = { 5120: 1, 5121: 1, 5122: 2, 5123: 2, 5125: 4, 5126: 4 }[acc.componentType];
    if (!ct) { bag.error('accessor.componentType', `accessor ${i} unknown componentType ${acc.componentType}`); return; }
    if (!Number.isInteger(acc.count) || acc.count < 0) bag.error('accessor.count', `accessor ${i} bad count ${acc.count}`);
    if (acc.bufferView !== undefined) {
      const bv = (gltf.bufferViews || [])[acc.bufferView];
      if (!bv) { bag.error('accessor.bufferView', `accessor ${i} missing bufferView ${acc.bufferView}`); return; }
      const abs = (bv.byteOffset || 0) + (acc.byteOffset || 0);
      if (abs % ct !== 0) bag.error('accessor.alignment', `accessor ${i} byte offset ${abs} not aligned to component size ${ct}`);
    }
  });

  // nodes
  const nodes = gltf.nodes || [];
  const parent = buildParentMaps(gltf, bag);
  for (let i = 0; i < nodes.length; i++) {
    const n = nodes[i];
    if (n.rotation !== undefined) {
      const q = n.rotation;
      if (!isFiniteNumberArray(q, 4)) bag.error('node.rotation', `node ${i} rotation malformed`);
      else {
        const len = Math.hypot(q[0], q[1], q[2], q[3]);
        if (Math.abs(len - 1) > 1e-3) bag.warn('node.rotation.normalized', `node ${i} rotation length ${len.toFixed(5)} not unit`);
      }
    }
    if (n.mesh !== undefined && (!Number.isInteger(n.mesh) || n.mesh < 0 || n.mesh >= (gltf.meshes || []).length)) {
      bag.error('node.mesh', `node ${i} mesh ${n.mesh} out of range`);
    }
    if (n.skin !== undefined && (!Number.isInteger(n.skin) || n.skin < 0 || n.skin >= (gltf.skins || []).length)) {
      bag.error('node.skin', `node ${i} skin ${n.skin} out of range`);
    }
  }

  // scene roots
  const scenes = gltf.scenes || [];
  const sceneIndex = gltf.scene ?? 0;
  if (scenes.length === 0) bag.error('scene.missing', 'no scenes declared');
  else if (!scenes[sceneIndex]) bag.error('scene.index', `scene ${sceneIndex} missing`);
  else {
    for (const r of scenes[sceneIndex].nodes || []) {
      if (!Number.isInteger(r) || r < 0 || r >= nodes.length) bag.error('scene.node', `scene root ${r} out of range`);
    }
  }

  // materials
  (gltf.materials || []).forEach((m, i) => {
    const f = m.pbrMetallicRoughness?.baseColorFactor;
    if (f !== undefined && (!isFiniteNumberArray(f, 4) || f.some((v) => v < 0 || v > 1))) {
      bag.error('material.baseColorFactor', `material ${i} baseColorFactor must be 4 numbers in [0,1]`);
    }
  });

  // meshes
  let totalVertices = 0;
  let totalTriangles = 0;
  let primitiveCount = 0;
  const meshMorphCount = [];
  (gltf.meshes || []).forEach((mesh, mIdx) => {
    const primitives = mesh.primitives || [];
    if (primitives.length === 0) bag.error('mesh.primitives', `mesh ${mIdx} has no primitives`);
    let targetCount = null;
    primitives.forEach((prim, pIdx) => {
      primitiveCount++;
      const where = `mesh ${mIdx} primitive ${pIdx}`;
      const attrs = prim.attributes || {};
      if (attrs.POSITION === undefined) { bag.error('primitive.POSITION', `${where} missing POSITION`); return; }
      let pos;
      try {
        pos = readAccessor(gltf, bin, attrs.POSITION);
      } catch (e) {
        bag.error('primitive.POSITION.read', `${where}: ${e.message}`);
        return;
      }
      if (pos.type !== 'VEC3' || pos.componentType !== 5126) bag.error('primitive.POSITION.type', `${where} POSITION must be VEC3 FLOAT`);
      const vertexCount = pos.count;
      totalVertices += vertexCount;
      const posAcc = accessors[attrs.POSITION];
      if (!Array.isArray(posAcc.min) || !Array.isArray(posAcc.max)) bag.error('accessor.minMax', `${where} POSITION accessor missing min/max`);
      else {
        const mn = new Array(3).fill(Infinity);
        const mx = new Array(3).fill(-Infinity);
        for (let i = 0; i < vertexCount; i++) {
          for (let c = 0; c < 3; c++) {
            const v = pos.values[i * 3 + c];
            if (!Number.isFinite(v)) bag.error('primitive.POSITION.nan', `${where} POSITION has non-finite value`);
            if (v < mn[c]) mn[c] = v;
            if (v > mx[c]) mx[c] = v;
          }
        }
        for (let c = 0; c < 3; c++) {
          if (Math.abs(mn[c] - posAcc.min[c]) > 1e-4 || Math.abs(mx[c] - posAcc.max[c]) > 1e-4) {
            bag.error('accessor.minMax.mismatch', `${where} POSITION min/max mismatch on axis ${c}: declared [${posAcc.min[c]}, ${posAcc.max[c]}] actual [${mn[c]}, ${mx[c]}]`);
          }
        }
      }

      if (attrs.NORMAL !== undefined) {
        try {
          const normals = readAccessor(gltf, bin, attrs.NORMAL);
          if (normals.type !== 'VEC3' || normals.componentType !== 5126 || normals.count !== vertexCount) {
            bag.error('primitive.NORMAL', `${where} NORMAL must be VEC3 FLOAT with vertexCount`);
          } else {
            let bad = 0;
            for (let i = 0; i < vertexCount; i++) {
              const x = normals.values[i * 3], y = normals.values[i * 3 + 1], z = normals.values[i * 3 + 2];
              const len = Math.hypot(x, y, z);
              if (!Number.isFinite(len) || Math.abs(len - 1) > 1e-3) bad++;
            }
            if (bad > 0) bag.error('primitive.NORMAL.unit', `${where} ${bad} normals are not unit length`);
          }
        } catch (e) {
          bag.error('primitive.NORMAL.read', `${where}: ${e.message}`);
        }
      }

      if (prim.material !== undefined && (!Number.isInteger(prim.material) || prim.material < 0 || prim.material >= (gltf.materials || []).length)) {
        bag.error('primitive.material', `${where} material ${prim.material} out of range`);
      }
      if (prim.mode !== undefined && prim.mode !== 4) bag.error('primitive.mode', `${where} mode ${prim.mode} (expected TRIANGLES=4)`);

      let indexCount = 0;
      if (prim.indices !== undefined) {
        try {
          const idx = readAccessor(gltf, bin, prim.indices);
          if (idx.type !== 'SCALAR') bag.error('primitive.indices.type', `${where} indices accessor must be SCALAR`);
          if (![5121, 5123, 5125].includes(idx.componentType)) bag.error('primitive.indices.componentType', `${where} indices componentType ${idx.componentType}`);
          indexCount = idx.count;
          if (indexCount % 3 !== 0) bag.error('primitive.indices.count', `${where} index count ${indexCount} not divisible by 3`);
          let badIndex = 0;
          for (let i = 0; i < indexCount; i++) {
            const v = idx.values[i];
            if (!Number.isInteger(v) || v < 0 || v >= vertexCount) badIndex++;
          }
          if (badIndex > 0) bag.error('primitive.indices.range', `${where} ${badIndex} indices out of vertex range ${vertexCount}`);
        } catch (e) {
          bag.error('primitive.indices.read', `${where}: ${e.message}`);
        }
      } else {
        indexCount = vertexCount;
        if (vertexCount % 3 !== 0) bag.error('primitive.indices.missing', `${where} non-indexed vertex count ${vertexCount} not divisible by 3`);
      }
      totalTriangles += Math.floor(indexCount / 3);

      // skin attributes
      if (attrs.JOINTS_0 !== undefined || attrs.WEIGHTS_0 !== undefined) {
        if (attrs.JOINTS_0 === undefined || attrs.WEIGHTS_0 === undefined) {
          bag.error('primitive.skinAttributes', `${where} has only one of JOINTS_0 / WEIGHTS_0`);
        } else {
          try {
            const joints = readAccessor(gltf, bin, attrs.JOINTS_0);
            const weights = readAccessor(gltf, bin, attrs.WEIGHTS_0);
            if (joints.type !== 'VEC4' || joints.count !== vertexCount) bag.error('primitive.JOINTS_0', `${where} JOINTS_0 must be VEC4 with vertexCount`);
            if (weights.type !== 'VEC4' || weights.count !== vertexCount) bag.error('primitive.WEIGHTS_0', `${where} WEIGHTS_0 must be VEC4 with vertexCount`);
            if (![5121, 5123].includes(joints.componentType)) bag.error('primitive.JOINTS_0.componentType', `${where} JOINTS_0 componentType should be UNSIGNED_BYTE/UNSIGNED_SHORT`);
            let offUnity = 0;
            let badWeight = 0;
            let badSum = 0;
            let maxDev = 0;
            const maxJoint = joints.count > 0 ? Math.max(...Array.from({ length: joints.count * 4 }, (_, i) => joints.values[i])) : 0;
            for (let i = 0; i < vertexCount; i++) {
              let sum = 0;
              let used = 0;
              for (let c = 0; c < 4; c++) {
                const w = weights.values[i * 4 + c];
                if (!Number.isFinite(w) || w < -1e-6 || w > 1 + 1e-6) badWeight++;
                if (w > 1e-6) used++;
                sum += w;
                if (w > 1e-6 && (!Number.isInteger(joints.values[i * 4 + c]) || joints.values[i * 4 + c] < 0)) badWeight++;
              }
              if (used === 0) bag.warn('primitive.weights.zero', `${where} vertex ${i} has all-zero weights`);
              const dev = Math.abs(sum - 1);
              if (dev > maxDev) maxDev = dev;
              if (dev > 1e-3) badSum++;
              if (dev > 1e-3) offUnity++;
            }
            if (badWeight > 0) bag.error('primitive.weights.value', `${where} ${badWeight} malformed weight/joint entries`);
            if (badSum > 0) bag.error('primitive.weights.sum', `${where} ${badSum} vertices have weights far from 1 (max deviation ${maxDev})`);
            if (stats) {
              stats.maxWeightSumDeviation = Math.max(stats.maxWeightSumDeviation, maxDev);
              stats.verticesOffUnity += offUnity;
              stats.maxJointIndex = Math.max(stats.maxJointIndex, maxJoint);
            }
          } catch (e) {
            bag.error('primitive.skinAttributes.read', `${where}: ${e.message}`);
          }
        }
      }

      // morph targets
      const targets = prim.targets || [];
      if (targetCount === null) targetCount = targets.length;
      else if (targets.length !== targetCount) bag.error('mesh.targets.count', `mesh ${mIdx} primitive ${pIdx} has ${targets.length} morph targets, expected ${targetCount}`);
      targets.forEach((target, tIdx) => {
        if (target.POSITION === undefined) { bag.error('target.POSITION', `${where} target ${tIdx} missing POSITION`); return; }
        try {
          const deltas = readAccessor(gltf, bin, target.POSITION);
          if (deltas.type !== 'VEC3' || deltas.count !== vertexCount) bag.error('target.POSITION.shape', `${where} target ${tIdx} POSITION must be VEC3 x vertexCount`);
          let nonZero = 0;
          for (let i = 0; i < deltas.count * 3; i++) if (Math.abs(deltas.values[i]) > 1e-7) nonZero++;
          if (stats) stats.morphNonZeroDeltas += nonZero;
        } catch (e) {
          bag.error('target.POSITION.read', `${where} target ${tIdx}: ${e.message}`);
        }
      });
      if (stats) stats.morphTargets = Math.max(stats.morphTargets, targets.length);
    });
    meshMorphCount[mIdx] = targetCount ?? 0;
    const extras = mesh.extras || {};
    if (extras.targetNames !== undefined) {
      if (!Array.isArray(extras.targetNames) || extras.targetNames.some((s) => typeof s !== 'string')) {
        bag.error('mesh.extras.targetNames', `mesh ${mIdx} extras.targetNames malformed`);
      } else if (extras.targetNames.length !== (targetCount ?? 0)) {
        bag.error('mesh.extras.targetNames.count', `mesh ${mIdx} targetNames ${extras.targetNames.length} != targets ${targetCount}`);
      }
    }
    if (mesh.weights !== undefined) {
      if (!Array.isArray(mesh.weights) || mesh.weights.length !== (targetCount ?? 0) || mesh.weights.some((w) => typeof w !== 'number' || w < 0 || w > 1)) {
        bag.error('mesh.weights', `mesh ${mIdx} weights malformed (len ${Array.isArray(mesh.weights) ? mesh.weights.length : '?'}, targets ${targetCount})`);
      }
    }
  });
  stats.meshes = (gltf.meshes || []).length;
  stats.primitives = primitiveCount;
  stats.vertices = totalVertices;
  stats.triangles = totalTriangles;
  stats.meshMorphCounts = meshMorphCount;

  // skins
  const worlds = computeWorldMatrices(gltf, parent, bag);
  (gltf.skins || []).forEach((skin, sIdx) => {
    const joints = skin.joints || [];
    if (joints.length === 0) bag.error('skin.joints', `skin ${sIdx} has no joints`);
    const seen = new Set();
    joints.forEach((j, i) => {
      if (!Number.isInteger(j) || j < 0 || j >= nodes.length) bag.error('skin.joint', `skin ${sIdx} joint ${i} node ${j} out of range`);
      if (seen.has(j)) bag.error('skin.joint.duplicate', `skin ${sIdx} duplicate joint node ${j}`);
      seen.add(j);
    });
    if (skin.skeleton !== undefined && (!Number.isInteger(skin.skeleton) || skin.skeleton < 0 || skin.skeleton >= nodes.length)) {
      bag.error('skin.skeleton', `skin ${sIdx} skeleton ${skin.skeleton} out of range`);
    }
    if (skin.inverseBindMatrices === undefined) {
      bag.warn('skin.ibm.missing', `skin ${sIdx} has no inverseBindMatrices (identity bind assumed)`);
    } else {
      try {
        const ibm = readAccessor(gltf, bin, skin.inverseBindMatrices);
        if (ibm.type !== 'MAT4' || ibm.componentType !== 5126) bag.error('skin.ibm.type', `skin ${sIdx} inverseBindMatrices must be MAT4 FLOAT`);
        if (ibm.count !== joints.length) bag.error('skin.ibm.count', `skin ${sIdx} inverseBindMatrices count ${ibm.count} != joints ${joints.length}`);
        let maxErr = 0;
        const n = Math.min(ibm.count, joints.length);
        for (let i = 0; i < n; i++) {
          if (joints[i] < 0 || joints[i] >= nodes.length) continue;
          const m = Float64Array.from(ibm.values.subarray(i * 16, i * 16 + 16));
          const prod = mat4Multiply(worlds[joints[i]], m);
          const identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
          for (let k = 0; k < 16; k++) maxErr = Math.max(maxErr, Math.abs(prod[k] - identity[k]));
        }
        if (maxErr > 1e-3) bag.error('skin.ibm.bindMismatch', `skin ${sIdx} IBM * bindWorld deviates from identity by ${maxErr}`);
        if (stats) stats.maxIbmError = Math.max(stats.maxIbmError, maxErr);
      } catch (e) {
        bag.error('skin.ibm.read', `skin ${sIdx}: ${e.message}`);
      }
    }
  });
  stats.skins = (gltf.skins || []).length;
  return { parent, worlds };
}

function verifyVrm1(gltf, bag, stats, ctx) {
  const vrm = gltf.extensions?.VRMC_vrm;
  if (!vrm) { bag.error('vrm.extension.missing', 'extensions.VRMC_vrm missing'); return; }
  if (!(gltf.extensionsUsed || []).includes('VRMC_vrm')) bag.error('vrm.extensionsUsed', 'extensionsUsed does not list VRMC_vrm');
  if (vrm.specVersion !== '1.0') bag.error('vrm.specVersion', `VRMC_vrm.specVersion is '${vrm.specVersion}'`);

  // meta
  const meta = vrm.meta || {};
  if (typeof meta.name !== 'string' || meta.name.length === 0) bag.error('vrm.meta.name', 'meta.name missing');
  if (!Array.isArray(meta.authors) || meta.authors.length === 0 || meta.authors.some((a) => typeof a !== 'string' || a.length === 0)) bag.error('vrm.meta.authors', 'meta.authors must be a non-empty string array');
  if (meta.licenseUrl !== Spec.VRM1_LICENSE_URL) bag.error('vrm.meta.licenseUrl', `meta.licenseUrl '${meta.licenseUrl}' != '${Spec.VRM1_LICENSE_URL}'`);
  for (const [key, allowed] of Object.entries(Spec.VRM1_META_ENUMS)) {
    if (meta[key] !== undefined && !allowed.includes(meta[key])) bag.error(`vrm.meta.${key}`, `meta.${key} '${meta[key]}' not in ${allowed.join('|')}`);
  }
  for (const key of ['allowExcessivelyViolentUsage', 'allowExcessivelySexualUsage', 'allowPoliticalOrReligiousUsage', 'allowAntisocialOrHateUsage', 'allowRedistribution']) {
    if (meta[key] !== undefined && typeof meta[key] !== 'boolean') bag.error(`vrm.meta.${key}`, `meta.${key} must be boolean`);
  }
  stats.meta = { name: meta.name, version: meta.version, authors: meta.authors, licenseUrl: meta.licenseUrl, commercialUsage: meta.commercialUsage, allowRedistribution: meta.allowRedistribution };

  // humanoid
  const nodes = gltf.nodes || [];
  const humanBones = vrm.humanoid?.humanBones;
  if (!humanBones || typeof humanBones !== 'object') { bag.error('vrm.humanoid.humanBones', 'humanoid.humanBones missing'); return; }
  const boneToNode = {};
  const nodeToBone = new Map();
  for (const [name, entry] of Object.entries(humanBones)) {
    const node = entry?.node;
    if (!isValidBone(name)) bag.warn('vrm.humanoid.name', `unknown humanoid bone name '${name}'`);
    if (!Number.isInteger(node) || node < 0 || node >= nodes.length) { bag.error('vrm.humanoid.node', `humanoid.${name}.node ${node} out of range`); continue; }
    boneToNode[name] = node;
    if (nodeToBone.has(node)) bag.error('vrm.humanoid.duplicateNode', `humanoid bones ${nodeToBone.get(node)} and ${name} share node ${node}`);
    nodeToBone.set(node, name);
  }
  for (const req of Spec.VRM1_REQUIRED_BONES) {
    if (boneToNode[req] === undefined) bag.error('vrm.humanoid.required', `required humanoid bone '${req}' is missing`);
  }
  // hierarchy: nearest humanoid ancestor must be the spec parent; non-hips must descend from hips
  const ancestryOk = (bone) => {
    const nodeIdx = boneToNode[bone];
    if (nodeIdx === undefined) return true;
    let p = ctx.parent[nodeIdx];
    while (p >= 0 && nodeToBone.get(p) === undefined) p = ctx.parent[p];
    const actual = p >= 0 ? nodeToBone.get(p) : null;
    const expected = Spec.VRM1_HUMANOID_PARENT[bone] ?? null;
    if ((bone === 'hips' && actual !== null) || (bone !== 'hips' && actual !== expected)) {
      bag.error('vrm.humanoid.hierarchy', `bone '${bone}' has humanoid parent '${actual}', expected '${expected}'`);
    }
    return true;
  };
  for (const name of Object.keys(boneToNode)) ancestryOk(name);
  stats.humanoid = { declared: Object.keys(boneToNode).length, requiredPresent: Spec.VRM1_REQUIRED_BONES.filter((b) => boneToNode[b] !== undefined).length };

  // lookAt
  const lookAt = vrm.lookAt;
  if (lookAt) {
    if (!['bone', 'expression'].includes(lookAt.type)) bag.error('vrm.lookAt.type', `lookAt.type '${lookAt.type}' invalid`);
    if (lookAt.type === 'bone') {
      if (boneToNode.leftEye === undefined || boneToNode.rightEye === undefined) bag.warn('vrm.lookAt.eyes', 'lookAt.type=bone without both eye bones');
      for (const key of ['rangeMapHorizontalInner', 'rangeMapHorizontalOuter', 'rangeMapVerticalDown', 'rangeMapVerticalUp']) {
        const rm = lookAt[key];
        if (!rm || typeof rm !== 'object') bag.warn('vrm.lookAt.rangeMap', `lookAt.${key} missing`);
        else {
          if (typeof rm.inputMaxValue !== 'number' || rm.inputMaxValue <= 0) bag.error('vrm.lookAt.rangeMap.input', `lookAt.${key}.inputMaxValue invalid`);
          if (typeof rm.outputScale !== 'number' || rm.outputScale < 0) bag.error('vrm.lookAt.rangeMap.output', `lookAt.${key}.outputScale invalid`);
        }
      }
    }
    stats.lookAt = { type: lookAt.type, offsetFromHeadBone: lookAt.offsetFromHeadBone };
  }

  // expressions
  const expr = vrm.expressions || {};
  const expressionSummary = { preset: [], custom: [] };
  for (const [bucketName, bucket] of [['preset', expr.preset], ['custom', expr.custom]]) {
    if (!bucket || typeof bucket !== 'object') continue;
    for (const [name, def] of Object.entries(bucket)) {
      if (bucketName === 'preset' && !Spec.VRM1_EXPRESSION_PRESETS.includes(name)) bag.error('vrm.expressions.presetName', `unknown preset expression '${name}'`);
      expressionSummary[bucketName].push(name);
      if (def.overrideBlink !== undefined && !['none', 'block', 'blend'].includes(def.overrideBlink)) bag.error('vrm.expressions.override', `${name}.overrideBlink '${def.overrideBlink}'`);
      if (def.overrideLookAt !== undefined && !['none', 'block', 'blend'].includes(def.overrideLookAt)) bag.error('vrm.expressions.override', `${name}.overrideLookAt '${def.overrideLookAt}'`);
      if (def.overrideMouth !== undefined && !['none', 'block', 'blend'].includes(def.overrideMouth)) bag.error('vrm.expressions.override', `${name}.overrideMouth '${def.overrideMouth}'`);
      for (const bind of def.morphTargetBinds || []) {
        const nodeIdx = bind.node;
        if (!Number.isInteger(nodeIdx) || nodeIdx < 0 || nodeIdx >= nodes.length) { bag.error('vrm.expressions.bind.node', `${name}: bind node ${nodeIdx} out of range`); continue; }
        const meshIdx = nodes[nodeIdx].mesh;
        if (!Number.isInteger(meshIdx)) { bag.error('vrm.expressions.bind.mesh', `${name}: bind node ${nodeIdx} has no mesh`); continue; }
        const targetCount = stats.meshMorphCounts?.[meshIdx] ?? 0;
        if (!Number.isInteger(bind.index) || bind.index < 0 || bind.index >= targetCount) bag.error('vrm.expressions.bind.index', `${name}: bind index ${bind.index} out of range for mesh ${meshIdx} (${targetCount} targets)`);
        if (typeof bind.weight !== 'number' || bind.weight < 0 || bind.weight > 1) bag.error('vrm.expressions.bind.weight', `${name}: bind weight ${bind.weight} outside [0,1]`);
      }
    }
  }
  stats.expressions = expressionSummary;

  // firstPerson
  const annotations = vrm.firstPerson?.meshAnnotations;
  if (annotations !== undefined) {
    if (!Array.isArray(annotations)) bag.error('vrm.firstPerson', 'firstPerson.meshAnnotations must be an array');
    else annotations.forEach((a, i) => {
      if (!Number.isInteger(a.node) || a.node < 0 || a.node >= nodes.length) bag.error('vrm.firstPerson.node', `meshAnnotations[${i}].node ${a.node} out of range`);
      if (a.type !== undefined && !['auto', 'both', 'thirdPersonOnly', 'firstPersonOnly'].includes(a.type)) bag.error('vrm.firstPerson.type', `meshAnnotations[${i}].type '${a.type}' invalid`);
    });
  }
}

function verifyVrma(gltf, bin, bag, stats) {
  const ext = gltf.extensions?.VRMC_vrm_animation;
  if (!ext) { bag.error('vrma.extension.missing', 'extensions.VRMC_vrm_animation missing'); return; }
  if (!(gltf.extensionsUsed || []).includes('VRMC_vrm_animation')) bag.error('vrma.extensionsUsed', 'extensionsUsed does not list VRMC_vrm_animation');
  if (ext.specVersion !== '1.0') bag.error('vrma.specVersion', `specVersion '${ext.specVersion}'`);

  const nodes = gltf.nodes || [];
  const nodeVal = (v) => Number.isInteger(v) && v >= 0 && v < nodes.length;
  const humanNodeToName = new Map();
  const humanBones = ext.humanoid?.humanBones;
  if (!humanBones || typeof humanBones !== 'object') bag.error('vrma.humanoid', 'humanoid.humanBones missing');
  else {
    for (const [name, entry] of Object.entries(humanBones)) {
      if (!isValidBone(name)) bag.warn('vrma.humanoid.name', `unknown humanoid bone '${name}'`);
      if (!nodeVal(entry?.node)) bag.error('vrma.humanoid.node', `${name}.node ${entry?.node} out of range`);
      else humanNodeToName.set(entry.node, name);
    }
    if (!humanBones.hips) bag.warn('vrma.humanoid.hips', 'VRMA humanoid.humanBones has no hips');
    stats.humanoidBones = Object.keys(humanBones).length;
  }

  const exprNodeToName = new Map();
  const exprNodeKind = new Map();
  for (const bucketName of ['preset', 'custom']) {
    const bucket = ext.expressions?.[bucketName];
    if (!bucket || typeof bucket !== 'object') continue;
    for (const [name, entry] of Object.entries(bucket)) {
      if (bucketName === 'preset' && !Spec.VRM1_EXPRESSION_PRESETS.includes(name)) bag.warn('vrma.expressions.presetName', `unknown preset expression '${name}'`);
      if (!nodeVal(entry?.node)) bag.error('vrma.expressions.node', `${name}.node ${entry?.node} out of range`);
      else {
        exprNodeToName.set(entry.node, name);
        exprNodeKind.set(entry.node, bucketName);
      }
    }
  }
  let lookAtNode = null;
  if (ext.lookAt !== undefined) {
    if (!nodeVal(ext.lookAt?.node)) bag.error('vrma.lookAt.node', `lookAt.node ${ext.lookAt?.node} out of range`);
    else lookAtNode = ext.lookAt.node;
  }

  const animations = gltf.animations || [];
  if (animations.length === 0) bag.error('vrma.animations', 'no animations declared');
  stats.animations = animations.length;
  animations.forEach((anim, aIdx) => {
    const where = `animation ${aIdx} (${anim.name ?? 'unnamed'})`;
    const samplers = anim.samplers || [];
    const channels = anim.channels || [];
    if (samplers.length === 0) bag.error('vrma.samplers', `${where} has no samplers`);
    if (channels.length === 0) bag.error('vrma.channels', `${where} has no channels`);
    let maxTime = 0;
    const samplerInfo = samplers.map((s, sIdx) => {
      try {
        const input = readAccessor(gltf, bin, s.input);
        const output = readAccessor(gltf, bin, s.output);
        if (input.type !== 'SCALAR' || input.componentType !== 5126) bag.error('vrma.sampler.input', `${where} sampler ${sIdx} input must be SCALAR FLOAT`);
        if (input.count === 0) bag.error('vrma.sampler.input.count', `${where} sampler ${sIdx} input has no keys`);
        const inAcc = gltf.accessors[s.input];
        if (input.count > 0 && (!Array.isArray(inAcc.min) || !Array.isArray(inAcc.max) || Math.abs(inAcc.min[0] - input.values[0]) > 1e-5 || Math.abs(inAcc.max[0] - input.values[input.count - 1]) > 1e-5)) {
          bag.error('vrma.sampler.input.minMax', `${where} sampler ${sIdx} input accessor min/max missing or wrong`);
        }
        for (let i = 0; i < input.count; i++) {
          if (!Number.isFinite(input.values[i]) || input.values[i] < 0) bag.error('vrma.sampler.input.time', `${where} sampler ${sIdx} key ${i} time ${input.values[i]}`);
          if (i > 0 && input.values[i] <= input.values[i - 1]) bag.error('vrma.sampler.input.order', `${where} sampler ${sIdx} times not strictly ascending at key ${i}`);
        }
        const interp = s.interpolation ?? 'LINEAR';
        if (!['LINEAR', 'STEP', 'CUBICSPLINE'].includes(interp)) bag.error('vrma.sampler.interpolation', `${where} sampler ${sIdx} interpolation '${interp}'`);
        if (input.count > 0) maxTime = Math.max(maxTime, input.values[input.count - 1]);
        return { inputCount: input.count, outputCount: output.count, outputType: output.type, interp };
      } catch (e) {
        bag.error('vrma.sampler.read', `${where} sampler ${sIdx}: ${e.message}`);
        return null;
      }
    });

    channels.forEach((ch, cIdx) => {
      const sIdx = ch.sampler;
      const info = Number.isInteger(sIdx) && sIdx >= 0 && sIdx < samplers.length ? samplerInfo[sIdx] : null;
      const target = ch.target || {};
      const nodeIdx = target.node;
      const pathName = target.path;
      if (!info) { bag.error('vrma.channel.sampler', `${where} channel ${cIdx} sampler ${sIdx} invalid`); return; }
      if (!nodeVal(nodeIdx)) { bag.error('vrma.channel.node', `${where} channel ${cIdx} node ${nodeIdx} out of range`); return; }
      if (!['translation', 'rotation', 'scale', 'weights'].includes(pathName)) { bag.error('vrma.channel.path', `${where} channel ${cIdx} path '${pathName}' invalid`); return; }
      const factor = info.interp === 'CUBICSPLINE' ? 3 : 1;
      const keys = info.inputCount;
      if (pathName === 'rotation') {
        if (info.outputType !== 'VEC4' || info.outputCount !== keys * factor) bag.error('vrma.channel.output', `${where} channel ${cIdx} rotation output must be VEC4 x ${keys * factor}`);
        else {
          try {
            const out = readAccessor(gltf, bin, samplers[sIdx].output);
            const count = keys * factor;
            for (let i = 0; i < count; i++) {
              const x = out.values[i * 4], y = out.values[i * 4 + 1], z = out.values[i * 4 + 2], w = out.values[i * 4 + 3];
              const len = Math.hypot(x, y, z, w);
              if (!Number.isFinite(len) || Math.abs(len - 1) > 1e-2) bag.error('vrma.channel.quaternion', `${where} channel ${cIdx} key ${i} quaternion length ${len}`);
            }
          } catch (e) {
            bag.error('vrma.channel.read', `${where} channel ${cIdx}: ${e.message}`);
          }
        }
      } else if (pathName === 'translation' || pathName === 'scale') {
        if (info.outputType !== 'VEC3' || info.outputCount !== keys * factor) bag.error('vrma.channel.output', `${where} channel ${cIdx} ${pathName} output must be VEC3 x ${keys * factor}`);
      } else if (info.outputType !== 'SCALAR') {
        bag.error('vrma.channel.output', `${where} channel ${cIdx} weights output must be SCALAR`);
      }

      const humanName = humanNodeToName.get(nodeIdx);
      const exprName = exprNodeToName.get(nodeIdx);
      if (humanName !== undefined) {
        if (pathName === 'translation' && humanName !== 'hips') bag.error('vrma.channel.humanTranslation', `${where} channel ${cIdx} has a translation track for '${humanName}' (only hips is permitted)`);
      } else if (exprName !== undefined) {
        if (pathName !== 'translation') bag.error('vrma.channel.expressionPath', `${where} channel ${cIdx} expression '${exprName}' must use a translation track`);
      } else if (lookAtNode !== null && nodeIdx === lookAtNode) {
        if (pathName !== 'rotation') bag.error('vrma.channel.lookAtPath', `${where} channel ${cIdx} lookAt node must use a rotation track`);
      } else {
        bag.warn('vrma.channel.unknownNode', `${where} channel ${cIdx} targets node ${nodeIdx} that is not humanoid/expression/lookAt`);
      }
    });
    stats.duration = Math.max(stats.duration ?? 0, maxTime);
    stats.channels = (stats.channels ?? 0) + channels.length;
  });
}

function verifyFile(filePath) {
  const bytes = fs.readFileSync(filePath);
  const sha256 = sha256Hex(bytes);
  const bag = new IssueBag();
  const stats = { maxWeightSumDeviation: 0, verticesOffUnity: 0, maxJointIndex: 0, morphTargets: 0, morphNonZeroDeltas: 0, maxIbmError: 0 };
  let kind = 'unknown';
  let parsed;
  try {
    parsed = parseGlb(bytes);
  } catch (err) {
    return { ok: false, file: filePath, bytes: bytes.length, sha256, kind, errors: [{ code: 'glb.parse', message: err.message }], warnings: [], stats };
  }
  const { json: gltf, bin } = parsed;
  const ext = gltf.extensions || {};
  if (ext.VRMC_vrm || filePath.toLowerCase().endsWith('.vrm')) kind = 'vrm1';
  else if (ext.VRMC_vrm_animation || filePath.toLowerCase().endsWith('.vrma')) kind = 'vrma';
  else kind = 'gltf';

  try {
    const ctx = verifyGeneric(gltf, bin, bag, stats);
    if (ext.VRMC_vrm) {
      kind = 'vrm1';
      verifyVrm1(gltf, bag, stats, ctx);
    } else if (kind === 'vrm1') {
      bag.error('vrm.extension.missing', 'file has .vrm extension but no VRMC_vrm extension');
    }
    if (ext.VRMC_vrm_animation) {
      kind = 'vrma';
      verifyVrma(gltf, bin, bag, stats);
    } else if (kind === 'vrma') {
      bag.error('vrma.extension.missing', 'file has .vrma extension but no VRMC_vrm_animation extension');
    }
  } catch (err) {
    bag.error('verify.exception', `verification aborted: ${err.message}`);
  }

  delete stats.meshMorphCounts;
  return {
    ok: bag.errors.length === 0,
    file: filePath,
    bytes: bytes.length,
    sha256,
    kind,
    generator: gltf.asset?.generator,
    errors: bag.errors,
    warnings: bag.warnings,
    stats,
  };
}

function main() {
  const args = process.argv.slice(2);
  let json = false;
  let file = null;
  for (const a of args) {
    if (a === '--json') json = true;
    else if (a === '--help' || a === '-h') { console.log(usage()); process.exit(0); }
    else if (!a.startsWith('--') && !file) file = a;
    else { console.error(`verify-vrm: unknown argument '${a}'\n${usage()}`); process.exit(2); }
  }
  if (!file) { console.error(usage()); process.exit(2); }
  if (!fs.existsSync(file)) { console.error(`verify-vrm: file not found: ${file}`); process.exit(2); }

  const result = verifyFile(path.resolve(file));
  if (json) {
    console.log(JSON.stringify(result, null, 2));
  } else {
    const s = result.stats;
    const tag = result.ok ? 'OK  ' : 'FAIL';
    console.log(`${tag} ${path.basename(result.file)}  kind=${result.kind}  bytes=${result.bytes}  sha256=${result.sha256}`);
    console.log(`     errors=${result.errors.length} warnings=${result.warnings.length} vertices=${s.vertices ?? '-'} triangles=${s.triangles ?? '-'} meshes=${s.meshes ?? '-'} skins=${s.skins ?? '-'} morphTargets=${s.morphTargets ?? 0}`);
    for (const e of result.errors) console.log(`  ERROR ${e.code}: ${e.message}`);
    for (const w of result.warnings) console.log(`  WARN  ${w.code}: ${w.message}`);
  }
  process.exit(result.ok ? 0 : 1);
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main();
}
