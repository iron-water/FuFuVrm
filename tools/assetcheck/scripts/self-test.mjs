#!/usr/bin/env node
// Second-level self test for tools/assetcheck (fast, local, no full-repo build):
//   generate-doll → verify-vrm (vrm + vrma) → capture-three-vrm (Edge headless, front view, t=0.25)
//   → compare capture JSON with the generator manifest → diff-foreground self/cross sanity.
//
// usage: node tools/assetcheck/scripts/self-test.mjs [--out new-directory]

import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { sha256Hex } from './lib/glb.mjs';

const SCRIPT_DIR = path.dirname(fileURLToPath(import.meta.url));
const TOOL_DIR = path.resolve(SCRIPT_DIR, '..');
const REPO_ROOT = path.resolve(TOOL_DIR, '..', '..');

function arg(name, fallback) {
  const i = process.argv.indexOf(name);
  return i >= 0 && i + 1 < process.argv.length ? process.argv[i + 1] : fallback;
}

function runNode(script, args) {
  const result = spawnSync(process.execPath, [path.join(SCRIPT_DIR, script), ...args], {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    maxBuffer: 64 * 1024 * 1024,
  });
  return { status: result.status, stdout: result.stdout || '', stderr: result.stderr || '' };
}

function approxEqual(a, b, eps = 1e-4) {
  return typeof a === 'number' && typeof b === 'number' && Number.isFinite(a) && Number.isFinite(b) && Math.abs(a - b) <= eps;
}

function main() {
  const outRoot = path.resolve(arg('--out', path.join(REPO_ROOT, 'artifacts', 'assetcheck', `selftest-${Date.now()}`)));
  fs.mkdirSync(path.dirname(outRoot), { recursive: true });
  fs.mkdirSync(outRoot); // A verification run must not erase a previous result or a user-supplied tree.
  const dollDir = path.join(outRoot, 'doll');
  const capDir = path.join(outRoot, 'three-vrm');
  const diffDir = path.join(outRoot, 'diff');

  const checks = [];
  const check = (name, ok, detail) => {
    checks.push({ name, ok: !!ok, detail });
    return !!ok;
  };

  // 1) generate ---------------------------------------------------------------
  const gen = runNode('generate-doll.mjs', ['--out', dollDir]);
  if (gen.status !== 0) {
    console.error(gen.stderr || gen.stdout);
    process.exit(1);
  }
  const genJson = JSON.parse(gen.stdout);
  const manifest = JSON.parse(fs.readFileSync(genJson.files.manifest.path, 'utf8'));
  check('generate.ok', genJson.ok === true, { vrmSha256: genJson.files.vrm.sha256, vrmaSha256: genJson.files.vrma.sha256 });
  check('generate.deterministicApi', manifest.generator.deterministic === true, manifest.generator);

  // 2) verify -----------------------------------------------------------------
  const v1 = runNode('verify-vrm.mjs', [manifest.files.vrm.path, '--json']);
  const v1j = JSON.parse(v1.stdout);
  check('verify.vrm', v1.status === 0 && v1j.ok === true && v1j.errors.length === 0, { errors: v1j.errors.length, warnings: v1j.warnings.length, stats: v1j.stats?.vertices });
  const v2 = runNode('verify-vrm.mjs', [manifest.files.vrma.path, '--json']);
  const v2j = JSON.parse(v2.stdout);
  check('verify.vrma', v2.status === 0 && v2j.ok === true && v2j.errors.length === 0, { errors: v2j.errors.length, warnings: v2j.warnings.length, channels: v2j.stats?.channels });

  // 3) capture ----------------------------------------------------------------
  const cap = runNode('capture-three-vrm.mjs', [
    '--vrm', manifest.files.vrm.path,
    '--vrma', manifest.files.vrma.path,
    '--out', capDir,
    '--views', 'front',
    '--times', '0.25',
  ]);
  if (cap.status !== 0) {
    check('capture.ok', false, { status: cap.status, stderr: cap.stderr.slice(0, 2000) });
    finish(checks, outRoot);
    return;
  }
  const capJson = JSON.parse(fs.readFileSync(path.join(capDir, 'three-vrm-capture.json'), 'utf8'));
  check('capture.ok', capJson.ok === true, { browser: capJson.browser?.version, webgl: capJson.browser?.webgl?.renderer ?? null });
  check('capture.pins', capJson.dependencies?.verifiedPins === true
    && Object.values(capJson.dependencies.packages).every((p) => p.versionMatch === true), Object.fromEntries(Object.entries(capJson.dependencies.packages).map(([k, v]) => [k, v.installed])));
  check('capture.noExternalRequests', (capJson.network?.blockedExternalRequests ?? []).length === 0, { blocked: capJson.network?.blockedExternalRequests });
  check('capture.inputHashes', capJson.input.vrm.sha256 === manifest.files.vrm.sha256 && capJson.input.vrma.sha256 === manifest.files.vrma.sha256, { vrm: capJson.input.vrm.sha256 });
  check('capture.humanoid', capJson.humanoid.requiredMissing.length === 0 && capJson.humanoid.boneOrder.length === 55, { present: capJson.humanoid.boneOrder.length });

  const rest = capJson.poses.find((p) => p.id === 'rest');
  let maxRestErr = 0;
  for (const [name, bone] of Object.entries(manifest.vrm.humanoid.bones)) {
    const node = rest?.humanoid?.normalized?.[name];
    if (!node) { maxRestErr = Infinity; continue; }
    for (let i = 0; i < 3; i++) maxRestErr = Math.max(maxRestErr, Math.abs(node.worldPosition[i] - bone.worldRest[i]));
  }
  check('capture.restSkeletonMatchesManifest', maxRestErr <= 1e-4, { maxAbsError: maxRestErr });

  const t25 = capJson.poses.find((p) => p.id === 't0.25');
  const expect25 = manifest.vrma.expectedAtKeyTimes['t=0.25'];
  let exprOk = true;
  const exprDetail = {};
  for (const [key, value] of Object.entries(expect25.expressions)) {
    const actual = t25?.expressionValues?.[key]?.weight;
    if (!approxEqual(actual, value)) exprOk = false;
    exprDetail[key] = { expected: value, actual: actual ?? null };
  }
  check('capture.t0.25.expressionWeights', exprOk, exprDetail);

  let rotOk = true;
  const rotDetail = {};
  for (const [bone, spec] of Object.entries(expect25.rotations)) {
    const q = t25?.humanoid?.normalized?.[bone]?.localQuaternion;
    if (!q) { rotOk = false; continue; }
    const half = (spec.deg * Math.PI) / 360;
    const s = Math.sin(half);
    const c = Math.cos(half);
    const expected = spec.axis === 'x' ? [s, 0, 0, c] : spec.axis === 'y' ? [0, s, 0, c] : [0, 0, s, c];
    // q and -q are the same rotation
    const dot = Math.abs(q[0] * expected[0] + q[1] * expected[1] + q[2] * expected[2] + q[3] * expected[3]);
    const err = Math.abs(1 - dot);
    if (err > 1e-4) { rotOk = false; rotDetail[bone] = { expected, actual: q }; }
  }
  check('capture.t0.25.boneRotations', rotOk, Object.keys(rotDetail).length === 0 ? { bonesChecked: Object.keys(expect25.rotations).length } : rotDetail);

  const hips = t25?.humanoid?.normalized?.hips?.localPosition;
  check('capture.t0.25.hipsTranslation',
    !!hips && hips.every((v, i) => approxEqual(v, expect25.hipsTranslation[i])),
    { expected: expect25.hipsTranslation, actual: hips ?? null });
  check('capture.t0.25.lookAtYaw', approxEqual(t25?.lookAt?.yawDeg, expect25.lookAtYawDeg), { expected: expect25.lookAtYawDeg, actual: t25?.lookAt?.yawDeg ?? null });

  const renders = capJson.poses.flatMap((p) => p.renders || []);
  check('capture.renders.visible', renders.length >= 2 && renders.every((r) => r.nonTransparentPixels > 1000 && r.sha256), renders.map((r) => ({ file: r.file, px: r.nonTransparentPixels })));
  check('capture.skinWeights', capJson.skinWeights.summary.verticesOffUnity === 0 && capJson.skinWeights.summary.zeroWeightVertices === 0,
    capJson.skinWeights.summary);
  const imagesOnDisk = capJson.images.every((img) => {
    const p = path.join(capDir, img.file);
    return fs.existsSync(p) && sha256Hex(fs.readFileSync(p)) === img.sha256;
  });
  check('capture.imageHashesOnDisk', imagesOnDisk, { images: capJson.images.length });

  // 4) diff ---------------------------------------------------------------------
  const restFront = renders.find((r) => r.view === 'front' && r.file.includes('rest'));
  const poseFront = renders.find((r) => r.view === 'front' && r.file.includes('t0.25'));
  const dSelf = runNode('diff-foreground.mjs', ['--a', path.join(capDir, restFront.file), '--b', path.join(capDir, restFront.file), '--out', path.join(diffDir, 'self')]);
  const dSelfJson = JSON.parse(dSelf.stdout);
  check('diff.selfIsZero', dSelf.status === 0 && dSelfJson.metrics.maskIoU === 1 && dSelfJson.metrics.diffOverThresholdPixels === 0 && dSelfJson.isHardVerdict === false,
    { maskIoU: dSelfJson.metrics.maskIoU, over: dSelfJson.metrics.diffOverThresholdPixels, isHardVerdict: dSelfJson.isHardVerdict });
  const dCross = runNode('diff-foreground.mjs', ['--a', path.join(capDir, restFront.file), '--b', path.join(capDir, poseFront.file), '--out', path.join(diffDir, 'rest-vs-t0.25')]);
  const dCrossJson = JSON.parse(dCross.stdout);
  check('diff.crossPoseDetectsChange', dCross.status === 0 && dCrossJson.metrics.maskIoU < 1 && dCrossJson.metrics.diffOverThresholdPixels > 0 && dCrossJson.isHardVerdict === false,
    { maskIoU: dCrossJson.metrics.maskIoU, over: dCrossJson.metrics.diffOverThresholdPixels, isHardVerdict: dCrossJson.isHardVerdict });

  finish(checks, outRoot);
}

function finish(checks, outRoot) {
  const failed = checks.filter((c) => !c.ok);
  const summary = { ok: failed.length === 0, total: checks.length, failed: failed.length, outRoot, checks };
  console.log(JSON.stringify(summary, null, 2));
  process.exit(failed.length === 0 ? 0 : 1);
}

main();
