#!/usr/bin/env node
// Transparent-foreground image difference between two RGBA PNG renders.
//
// IMPORTANT: this tool is INFORMATIONAL ONLY. Two different renderers (three-vrm vs the formal
// FuFuVrm pipeline) use different shading, lighting, outlines and antialiasing; pixel differences
// are NOT a hard pass/fail verdict. The numbers and images exist to localize structural, pose,
// silhouette and framing mismatches for human review.
//
// usage: node tools/assetcheck/scripts/diff-foreground.mjs --a <a.png> --b <b.png>
//          [--out <dir>] [--threshold 12] [--alpha-threshold 8] [--json <file>] [--label <name>]

import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { sha256Hex } from './lib/glb.mjs';

const SCRIPT_DIR = path.dirname(fileURLToPath(import.meta.url));
const TOOL_DIR = path.resolve(SCRIPT_DIR, '..');
const REPO_ROOT = path.resolve(TOOL_DIR, '..', '..');
const DEPS_DIR = path.join(REPO_ROOT, 'artifacts', 'assetcheck', 'deps');
const SCHEMA = 'fufuvrm.assetcheck.imageDiff/1';

const VERDICT_POLICY =
  'informational only: renderers differ in shading, lighting, outlines and antialiasing; ' +
  'pixel differences between two implementations MUST NOT be used as an automatic pass/fail gate. ' +
  'Use silhouette overlap, pose/skeleton coordinates and per-part color placement as evidence, and have a human review flagged areas.';

function usage() {
  return [
    'usage: node tools/assetcheck/scripts/diff-foreground.mjs --a <a.png> --b <b.png> [options]',
    '  --out <dir>               output directory (default artifacts/assetcheck/diff/<label>-<utc>)',
    '  --threshold <0..255>      per-pixel difference threshold for masks/heat (default 12)',
    '  --alpha-threshold <0..255> alpha at or above this value counts as foreground (default 8)',
    '  --json <file>             write the diff JSON to an explicit path (default <out>/image-diff.json)',
    '  --label <name>            label used in the default output directory name',
  ].join('\n');
}

function parseArgs(argv) {
  const opts = { a: null, b: null, out: null, threshold: 12, alphaThreshold: 8, json: null, label: null };
  const need = (i, name) => {
    if (i + 1 >= argv.length) { console.error(`diff-foreground: ${name} needs a value\n${usage()}`); process.exit(2); }
    return argv[i + 1];
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--help' || arg === '-h') { console.log(usage()); process.exit(0); }
    else if (arg === '--a') { opts.a = need(i, arg); i++; }
    else if (arg === '--b') { opts.b = need(i, arg); i++; }
    else if (arg === '--out') { opts.out = need(i, arg); i++; }
    else if (arg === '--threshold') { opts.threshold = Number(need(i, arg)); i++; }
    else if (arg === '--alpha-threshold') { opts.alphaThreshold = Number(need(i, arg)); i++; }
    else if (arg === '--json') { opts.json = need(i, arg); i++; }
    else if (arg === '--label') { opts.label = need(i, arg); i++; }
    else { console.error(`diff-foreground: unknown argument '${arg}'\n${usage()}`); process.exit(2); }
  }
  if (!opts.a || !opts.b) { console.error(`diff-foreground: --a and --b are required\n${usage()}`); process.exit(2); }
  for (const f of [opts.a, opts.b]) {
    if (!fs.existsSync(f)) { console.error(`diff-foreground: PNG not found: ${f}`); process.exit(2); }
  }
  if (!Number.isFinite(opts.threshold) || opts.threshold < 0 || opts.threshold > 255) { console.error('diff-foreground: --threshold must be 0..255'); process.exit(2); }
  if (!Number.isFinite(opts.alphaThreshold) || opts.alphaThreshold < 0 || opts.alphaThreshold > 255) { console.error('diff-foreground: --alpha-threshold must be 0..255'); process.exit(2); }
  return opts;
}

function loadPngJs() {
  const pkgDir = path.join(DEPS_DIR, 'node_modules', 'pngjs', 'package.json');
  if (!fs.existsSync(pkgDir)) {
    console.error('diff-foreground: pngjs is not installed under artifacts/assetcheck/deps — run: node tools/assetcheck/scripts/setup-deps.mjs');
    process.exit(3);
  }
  const requireDeps = createRequire(path.join(DEPS_DIR, 'package.json'));
  const { PNG } = requireDeps('pngjs');
  return PNG;
}

function sanitizeLabel(value) {
  const s = String(value || 'diff').replace(/[^A-Za-z0-9._-]+/g, '_').replace(/^_+|_+$/g, '');
  return (s.length > 80 ? s.slice(0, 80) : s) || 'diff';
}

function percentile(sorted, p) {
  if (sorted.length === 0) return 0;
  const idx = Math.min(sorted.length - 1, Math.max(0, Math.ceil((p / 100) * sorted.length) - 1));
  return sorted[idx];
}

function round(v, digits = 4) {
  const f = 10 ** digits;
  return Math.round(v * f) / f;
}

function writePng(PNG, width, height, rgba) {
  const png = new PNG({ width, height, colorType: 6, inputColorType: 6, inputHasAlpha: true });
  png.data = Buffer.from(rgba.buffer, rgba.byteOffset, rgba.byteLength);
  return PNG.sync.write(png);
}

function main() {
  const opts = parseArgs(process.argv.slice(2));
  const PNG = loadPngJs();
  const aBytes = fs.readFileSync(opts.a);
  const bBytes = fs.readFileSync(opts.b);
  const aPng = PNG.sync.read(aBytes);
  const bPng = PNG.sync.read(bBytes);

  const label = sanitizeLabel(opts.label || `${path.basename(opts.a, '.png')}--vs--${path.basename(opts.b, '.png')}`);
  const stamp = new Date().toISOString().replace(/[-:]/g, '').replace(/\..*$/, '').replace('T', '-');
  const outDir = path.resolve(opts.out || path.join(REPO_ROOT, 'artifacts', 'assetcheck', 'diff', `${label}-${stamp}`));
  fs.mkdirSync(outDir, { recursive: true });
  const jsonPath = path.resolve(opts.json || path.join(outDir, 'image-diff.json'));

  const inputs = {
    a: { path: path.resolve(opts.a), fileName: path.basename(opts.a), bytes: aBytes.length, sha256: sha256Hex(aBytes) },
    b: { path: path.resolve(opts.b), fileName: path.basename(opts.b), bytes: bBytes.length, sha256: sha256Hex(bBytes) },
  };
  const base = {
    schema: SCHEMA,
    generatedUtc: new Date().toISOString(),
    isHardVerdict: false,
    verdict: 'informational',
    verdictPolicy: VERDICT_POLICY,
    inputs,
    parameters: {
      alphaThreshold: opts.alphaThreshold,
      differenceThreshold: opts.threshold,
      foregroundDefinition: `alpha >= ${opts.alphaThreshold} in either image`,
      colorDifferenceDefinition: 'per-pixel max(|R,G,B,a|) after alpha compositing each pixel over opaque white (255)',
    },
  };

  if (aPng.width !== bPng.width || aPng.height !== bPng.height) {
    const result = {
      ...base,
      ok: false,
      compatible: false,
      size: { a: [aPng.width, aPng.height], b: [bPng.width, bPng.height], compatible: false },
      error: { code: 'size-mismatch', message: `image sizes differ: a=${aPng.width}x${aPng.height}, b=${bPng.width}x${bPng.height}; render both at the same canvas size and camera before diffing` },
    };
    fs.writeFileSync(jsonPath, `${JSON.stringify(result, null, 2)}\n`);
    console.log(JSON.stringify(result, null, 2));
    process.exit(1);
  }

  const width = aPng.width;
  const height = aPng.height;
  const n = width * height;
  const da = aPng.data;
  const db = bPng.data;
  const alphaT = opts.alphaThreshold;
  const diffT = opts.threshold;

  let fgA = 0;
  let fgB = 0;
  let inter = 0;
  let aOnly = 0;
  let bOnly = 0;
  let overThreshold = 0;
  let sumColorDiff = 0;
  let sumColorDiffInter = 0;
  let sumAlphaDiff = 0;
  let maxDiff = 0;
  let bboxDiff = [width, height, -1, -1];
  let bboxA = [width, height, -1, -1];
  let bboxB = [width, height, -1, -1];
  let cxA = 0, cyA = 0, cxB = 0, cyB = 0;
  const diffsUnion = [];
  const diffsInter = [];
  const heat = new Uint8Array(n * 4);
  const mask = new Uint8Array(n * 4);
  const overlay = new Uint8Array(n * 4);

  const updateBBox = (bbox, x, y) => {
    if (x < bbox[0]) bbox[0] = x;
    if (y < bbox[1]) bbox[1] = y;
    if (x > bbox[2]) bbox[2] = x;
    if (y > bbox[3]) bbox[3] = y;
  };
  const heatColor = (d) => {
    const t = Math.min(1, d / Math.max(1, diffT * 3));
    return [255, Math.round(255 * (1 - t)), Math.round(80 * (1 - t))];
  };

  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const i = (y * width + x) * 4;
      const aA = da[i + 3];
      const aB = db[i + 3];
      const isA = aA >= alphaT;
      const isB = aB >= alphaT;
      if (isA) { fgA++; updateBBox(bboxA, x, y); cxA += x; cyA += y; }
      if (isB) { fgB++; updateBBox(bboxB, x, y); cxB += x; cyB += y; }
      let colorDiff = 0;
      let alphaDiff = Math.abs(aA - aB);
      if (isA || isB) {
        // composite over white
        const crA = (da[i] * aA) / 255 + 255 * (1 - aA / 255);
        const cgA = (da[i + 1] * aA) / 255 + 255 * (1 - aA / 255);
        const cbA = (da[i + 2] * aA) / 255 + 255 * (1 - aA / 255);
        const crB = (db[i] * aB) / 255 + 255 * (1 - aB / 255);
        const cgB = (db[i + 1] * aB) / 255 + 255 * (1 - aB / 255);
        const cbB = (db[i + 2] * aB) / 255 + 255 * (1 - aB / 255);
        colorDiff = Math.max(Math.abs(crA - crB), Math.abs(cgA - cgB), Math.abs(cbA - cbB));
      }
      const d = Math.max(colorDiff, alphaDiff);
      if (isA && isB) {
        inter++;
        diffsInter.push(d);
        diffsUnion.push(d);
        sumColorDiff += colorDiff;
        sumColorDiffInter += colorDiff;
        sumAlphaDiff += alphaDiff;
        if (d > maxDiff) maxDiff = d;
        if (d > diffT) overThreshold++;
      } else if (isA) {
        aOnly++;
        diffsUnion.push(d);
        sumColorDiff += colorDiff;
        sumAlphaDiff += alphaDiff;
        if (d > maxDiff) maxDiff = d;
        if (d > diffT) overThreshold++;
      } else if (isB) {
        bOnly++;
        diffsUnion.push(d);
        sumColorDiff += colorDiff;
        sumAlphaDiff += alphaDiff;
        if (d > maxDiff) maxDiff = d;
        if (d > diffT) overThreshold++;
      }
      if ((isA || isB) && d > diffT) updateBBox(bboxDiff, x, y);

      if (d > 0) {
        const [r, g, b] = heatColor(d);
        heat[i] = r; heat[i + 1] = g; heat[i + 2] = b;
        heat[i + 3] = Math.min(255, 32 + Math.round(d * 3));
      }
      if (d > diffT) {
        mask[i] = 255; mask[i + 1] = 255; mask[i + 2] = 255; mask[i + 3] = 255;
      }
      if (isA || isB) {
        if (d > diffT) {
          overlay[i] = 255; overlay[i + 1] = 0; overlay[i + 2] = 96; overlay[i + 3] = 220;
        } else if (isA !== isB) {
          overlay[i] = 0; overlay[i + 1] = 170; overlay[i + 2] = 255; overlay[i + 3] = 200;
        } else {
          overlay[i] = 90; overlay[i + 1] = 90; overlay[i + 2] = 90; overlay[i + 3] = 100;
        }
      }
    }
  }

  const union = inter + aOnly + bOnly;
  const maskIoU = union > 0 ? inter / union : 1;
  diffsUnion.sort((p, q) => p - q);
  diffsInter.sort((p, q) => p - q);
  const statBlock = (arr, sum) => ({
    mean: arr.length > 0 ? round(sum / arr.length, 4) : 0,
    p50: round(percentile(arr, 50), 4),
    p90: round(percentile(arr, 90), 4),
    p95: round(percentile(arr, 95), 4),
    p99: round(percentile(arr, 99), 4),
    max: arr.length > 0 ? round(arr[arr.length - 1], 4) : 0,
  });

  const heatPath = path.join(outDir, 'diff-heatmap.png');
  const maskPath = path.join(outDir, 'diff-mask.png');
  const overlayPath = path.join(outDir, 'diff-overlay.png');
  const heatBytes = writePng(PNG, width, height, heat);
  const maskBytes = writePng(PNG, width, height, mask);
  const overlayBytes = writePng(PNG, width, height, overlay);
  fs.writeFileSync(heatPath, heatBytes);
  fs.writeFileSync(maskPath, maskBytes);
  fs.writeFileSync(overlayPath, overlayBytes);

  const noFg = union === 0;
  const result = {
    ...base,
    ok: true,
    compatible: true,
    size: { a: [width, height], b: [width, height], compatible: true },
    metrics: {
      foregroundA: fgA,
      foregroundB: fgB,
      foregroundIntersection: inter,
      foregroundUnion: union,
      aOnlyPixels: aOnly,
      bOnlyPixels: bOnly,
      silhouetteXorPixels: aOnly + bOnly,
      maskIoU: round(maskIoU, 6),
      coverageA: round(fgA / n, 6),
      coverageB: round(fgB / n, 6),
      diffOverThresholdPixels: overThreshold,
      diffOverThresholdFractionOfUnion: union > 0 ? round(overThreshold / union, 6) : 0,
      diffOverThresholdFractionOfImage: round(overThreshold / n, 6),
      bboxA: bboxA[2] >= 0 ? bboxA : null,
      bboxB: bboxB[2] >= 0 ? bboxB : null,
      bboxDiffOverThreshold: bboxDiff[2] >= 0 ? bboxDiff : null,
      centroidA: fgA > 0 ? [round(cxA / fgA, 3), round(cyA / fgA, 3)] : null,
      centroidB: fgB > 0 ? [round(cxB / fgB, 3), round(cyB / fgB, 3)] : null,
      colorDiffUnion: { ...statBlock(diffsUnion, sumColorDiff), count: diffsUnion.length, overThreshold, overThresholdFraction: union > 0 ? round(overThreshold / union, 6) : 0 },
      colorDiffIntersection: { ...statBlock(diffsInter, sumColorDiffInter), count: diffsInter.length },
      alphaDiffMeanOverUnion: union > 0 ? round(sumAlphaDiff / union, 4) : 0,
      maxCompositeDiff: round(maxDiff, 4),
    },
    outputs: {
      heatmap: { path: heatPath, sha256: sha256Hex(heatBytes) },
      mask: { path: maskPath, sha256: sha256Hex(maskBytes) },
      overlay: { path: overlayPath, sha256: sha256Hex(overlayBytes) },
    },
    notes: [
      'NOT A HARD VERDICT: different renderers produce different pixels; compare silhouettes, poses and per-part colors, and review diff-overlay/diff-heatmap manually.',
      'diff-overlay: red = composite difference above threshold, cyan = silhouette-only mismatch, gray = matching foreground.',
      'diff-mask: white where composite difference exceeds threshold.',
      'diff-heatmap: brightness follows the composite difference magnitude.',
    ],
    warnings: noFg ? ['both images have no foreground pixels at this alpha threshold'] : [],
  };

  fs.writeFileSync(jsonPath, `${JSON.stringify(result, null, 2)}\n`);
  console.log(JSON.stringify({
    ok: true,
    schema: SCHEMA,
    isHardVerdict: false,
    jsonPath,
    metrics: result.metrics,
    outputs: result.outputs,
    warnings: result.warnings,
  }, null, 2));
}

try {
  main();
} catch (err) {
  console.error(`diff-foreground: ${err && err.stack ? err.stack : err}`);
  process.exit(2);
}
