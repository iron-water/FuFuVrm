#!/usr/bin/env node
// Pinned, local-only three-vrm reference capture for a user-specified VRM.
//
//  * Dependencies come from artifacts/assetcheck/deps/node_modules (pinned by
//    tools/assetcheck/package-lock.json, installed by setup-deps.mjs).
//  * The page is served from a loopback HTTP server; every request to any other host is
//    aborted and recorded. No CDN, no remote assets, no uploads, no browser download.
//  * The browser is the locally installed Microsoft Edge (or Chrome) driven by
//    playwright-core in headless mode.
//
// Outputs (into --out, default artifacts/assetcheck/three-vrm/<label>):
//   three-vrm-capture.json   protocol fufuvrm.assetcheck.capture/1 (see PROTOCOL.md)
//   three-vrm-*.png          transparent-background PNG renders (RGBA)
//
// usage: node tools/assetcheck/scripts/capture-three-vrm.mjs --vrm <file.vrm>
//          [--vrma <file.vrma>] [--out <dir>] [--views front,side] [--times 0.25,0.5,0.75]
//          [--expressions happy,aa] [--width 640] [--height 960] [--browser <exe>] [--label <name>]

import fs from 'node:fs';
import path from 'node:path';
import http from 'node:http';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { sha256Hex } from './lib/glb.mjs';

const SCRIPT_DIR = path.dirname(fileURLToPath(import.meta.url));
const TOOL_DIR = path.resolve(SCRIPT_DIR, '..');
const REPO_ROOT = path.resolve(TOOL_DIR, '..', '..');
const WEB_DIR = path.join(TOOL_DIR, 'web');
const DEPS_DIR = path.join(REPO_ROOT, 'artifacts', 'assetcheck', 'deps');
const NODE_MODULES = path.join(DEPS_DIR, 'node_modules');
const SCHEMA = 'fufuvrm.assetcheck.capture/1';

const MAIN_FILES = {
  'three': 'build/three.module.js',
  '@pixiv/three-vrm': 'lib/three-vrm.module.js',
  '@pixiv/three-vrm-animation': 'lib/three-vrm-animation.module.js',
  'playwright-core': 'index.js',
  'pngjs': 'lib/png.js',
};

const ALLOWED_VIEWS = ['front', 'side', 'back', 'quarter'];

function usage() {
  return [
    'usage: node tools/assetcheck/scripts/capture-three-vrm.mjs --vrm <file.vrm> [options]',
    '  --vrma <file.vrma>        sample a VRM Animation clip (humanoid rotations, expression weights, lookAt)',
    '  --out <dir>               output directory (default artifacts/assetcheck/three-vrm/<label>)',
    '  --views front,side        views: front | side | back | quarter (default front)',
    '  --times 0.25,0.5,0.75     VRMA sample times in seconds (default 0.25,0.5,0.75 when --vrma is given)',
    '  --expressions happy,aa    extra still renders with one expression at weight 1',
    '  --width 640 --height 960  canvas size (default 640x960)',
    '  --browser <exe>           explicit Edge/Chrome executable (default: locate local Edge, then Chrome)',
    '  --label <name>            output sub-directory name (default: vrm basename)',
    '  --timeout <seconds>       in-page capture timeout (default 180)',
  ].join('\n');
}

function parseArgs(argv) {
  const opts = {
    vrm: null, vrma: null, out: null, views: ['front'], times: null, expressions: [],
    width: 640, height: 960, browser: null, label: null, timeoutSeconds: 180,
  };
  const need = (i, name) => {
    if (i + 1 >= argv.length) {
      console.error(`capture-three-vrm: ${name} needs a value\n${usage()}`);
      process.exit(2);
    }
    return argv[i + 1];
  };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--help' || a === '-h') { console.log(usage()); process.exit(0); }
    else if (a === '--vrm') { opts.vrm = need(i, a); i++; }
    else if (a === '--vrma') { opts.vrma = need(i, a); i++; }
    else if (a === '--out' || a === '--out-dir') { opts.out = need(i, a); i++; }
    else if (a === '--views') { opts.views = need(i, a).split(',').map((s) => s.trim()).filter(Boolean); i++; }
    else if (a === '--times') { opts.times = need(i, a).split(',').map((s) => Number(s.trim())).filter((n) => Number.isFinite(n)); i++; }
    else if (a === '--expressions') { opts.expressions = need(i, a).split(',').map((s) => s.trim()).filter(Boolean); i++; }
    else if (a === '--width') { opts.width = parseInt(need(i, a), 10); i++; }
    else if (a === '--height') { opts.height = parseInt(need(i, a), 10); i++; }
    else if (a === '--browser') { opts.browser = need(i, a); i++; }
    else if (a === '--label') { opts.label = need(i, a); i++; }
    else if (a === '--timeout') { opts.timeoutSeconds = Number(need(i, a)); i++; }
    else { console.error(`capture-three-vrm: unknown argument '${a}'\n${usage()}`); process.exit(2); }
  }
  if (!opts.vrm) { console.error(`capture-three-vrm: --vrm is required\n${usage()}`); process.exit(2); }
  if (!fs.existsSync(opts.vrm)) { console.error(`capture-three-vrm: VRM file not found: ${opts.vrm}`); process.exit(2); }
  if (opts.vrma && !fs.existsSync(opts.vrma)) { console.error(`capture-three-vrm: VRMA file not found: ${opts.vrma}`); process.exit(2); }
  if (opts.views.length === 0) opts.views = ['front'];
  for (const v of opts.views) {
    if (!ALLOWED_VIEWS.includes(v)) { console.error(`capture-three-vrm: unknown view '${v}' (allowed: ${ALLOWED_VIEWS.join(', ')})`); process.exit(2); }
  }
  if (!Number.isInteger(opts.width) || opts.width < 64 || opts.width > 4096 || !Number.isInteger(opts.height) || opts.height < 64 || opts.height > 4096) {
    console.error('capture-three-vrm: --width/--height must be integers in 64..4096');
    process.exit(2);
  }
  if (opts.vrma && (!opts.times || opts.times.length === 0)) opts.times = [0.25, 0.5, 0.75];
  if (!Number.isFinite(opts.timeoutSeconds) || opts.timeoutSeconds <= 0) opts.timeoutSeconds = 180;
  return opts;
}

function displayPath(absPath) {
  const rel = path.relative(REPO_ROOT, absPath);
  return rel && !rel.startsWith('..') && !path.isAbsolute(rel) ? rel.replaceAll('\\', '/') : absPath;
}

function loadAndVerifyDeps() {
  const pinsPath = path.join(TOOL_DIR, 'package.json');
  const lockPath = path.join(TOOL_DIR, 'package-lock.json');
  const pins = JSON.parse(fs.readFileSync(pinsPath, 'utf8')).dependencies || {};
  const problems = [];
  const packages = {};
  let lockSha256 = null;
  if (fs.existsSync(lockPath)) lockSha256 = sha256Hex(fs.readFileSync(lockPath));
  else problems.push('tools/assetcheck/package-lock.json is missing');

  for (const [name, pin] of Object.entries(pins)) {
    const pkgDir = path.join(NODE_MODULES, ...name.split('/'));
    const pkgJsonPath = path.join(pkgDir, 'package.json');
    if (!fs.existsSync(pkgJsonPath)) {
      problems.push(`installed package missing: ${name}`);
      continue;
    }
    const pkg = JSON.parse(fs.readFileSync(pkgJsonPath, 'utf8'));
    const mainRel = MAIN_FILES[name] ?? null;
    let mainSha256 = null;
    if (mainRel) {
      const mainPath = path.join(pkgDir, ...mainRel.split('/'));
      if (fs.existsSync(mainPath)) mainSha256 = sha256Hex(fs.readFileSync(mainPath));
      else problems.push(`main file missing for ${name}: ${mainRel}`);
    }
    packages[name] = { pin, installed: pkg.version, versionMatch: pkg.version === pin, mainFile: mainRel, mainSha256 };
    if (pkg.version !== pin) problems.push(`version mismatch for ${name}: pinned ${pin}, installed ${pkg.version}`);
  }
  if (problems.some((p) => p.includes('missing'))) {
    problems.push('run: node tools/assetcheck/scripts/setup-deps.mjs');
  }
  return { lockSha256, packages, problems, ok: problems.length === 0 };
}

function findBrowser(explicit) {
  const candidates = [];
  if (explicit) candidates.push({ source: 'arg', name: path.basename(explicit).toLowerCase(), executable: explicit });
  if (process.env.ASSETCHECK_BROWSER) candidates.push({ source: 'env:ASSETCHECK_BROWSER', name: path.basename(process.env.ASSETCHECK_BROWSER).toLowerCase(), executable: process.env.ASSETCHECK_BROWSER });
  const pf86 = process.env['ProgramFiles(x86)'] || 'C:\\Program Files (x86)';
  const pf = process.env.ProgramFiles || 'C:\\Program Files';
  const lad = process.env.LOCALAPPDATA || '';
  const edgeDirs = [pf86, pf, lad].filter(Boolean).map((base) => path.join(base, 'Microsoft', 'Edge', 'Application', 'msedge.exe'));
  for (const p of edgeDirs) candidates.push({ source: 'auto', name: 'msedge', executable: p });
  const chromeDirs = [pf, pf86, lad].filter(Boolean).map((base) => path.join(base, 'Google', 'Chrome', 'Application', 'chrome.exe'));
  for (const p of chromeDirs) candidates.push({ source: 'auto', name: 'chrome', executable: p });
  for (const c of candidates) {
    if (c.executable && fs.existsSync(c.executable)) return c;
  }
  return null;
}

const MIME = {
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.wasm': 'application/wasm',
  '.png': 'image/png',
};

function startServer({ html, vrmBytes, vrmaBytes }) {
  const requestLog = [];
  const server = http.createServer((req, res) => {
    try {
      const send = (code, headers, body) => {
        res.writeHead(code, { 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff', ...headers });
        res.end(body);
      };
      if (req.method !== 'GET') return send(405, { 'Content-Type': 'text/plain' }, 'method not allowed');
      const url = new URL(req.url, 'http://127.0.0.1');
      const p = decodeURIComponent(url.pathname);
      if (requestLog.length < 500) requestLog.push(`${req.method} ${p}`);
      const sendFile = (absPath) => {
        if (!fs.existsSync(absPath) || !fs.statSync(absPath).isFile()) return send(404, { 'Content-Type': 'text/plain' }, 'not found');
        const type = MIME[path.extname(absPath).toLowerCase()] || 'application/octet-stream';
        return send(200, { 'Content-Type': type }, fs.readFileSync(absPath));
      };
      if (p === '/') return send(200, { 'Content-Type': 'text/html; charset=utf-8' }, html);
      if (p === '/app/capture.js') return sendFile(path.join(WEB_DIR, 'capture.js'));
      if (p === '/app/spec.mjs') return sendFile(path.join(SCRIPT_DIR, 'lib', 'spec.mjs'));
      if (p === '/input/vrm') return vrmBytes ? send(200, { 'Content-Type': 'application/octet-stream' }, vrmBytes) : send(404, { 'Content-Type': 'text/plain' }, 'no vrm');
      if (p === '/input/vrma') return vrmaBytes ? send(200, { 'Content-Type': 'application/octet-stream' }, vrmaBytes) : send(404, { 'Content-Type': 'text/plain' }, 'no vrma');
      if (p === '/favicon.ico') return send(204, {}, '');
      if (p.startsWith('/deps/')) {
        const rel = p.slice('/deps/'.length);
        const abs = path.resolve(NODE_MODULES, rel);
        const root = path.resolve(NODE_MODULES) + path.sep;
        if (!abs.startsWith(root)) return send(403, { 'Content-Type': 'text/plain' }, 'forbidden');
        return sendFile(abs);
      }
      return send(404, { 'Content-Type': 'text/plain' }, 'not found');
    } catch (err) {
      try { res.writeHead(500, { 'Content-Type': 'text/plain' }); res.end('server error'); } catch { /* ignore */ }
    }
  });
  return new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => resolve({ server, port: server.address().port, requestLog }));
  });
}

function buildHtml() {
  const template = fs.readFileSync(path.join(WEB_DIR, 'capture.html'), 'utf8');
  const importMap = {
    imports: {
      'three': '/deps/three/build/three.module.js',
      'three/addons/': '/deps/three/examples/jsm/',
      '@pixiv/three-vrm': '/deps/@pixiv/three-vrm/lib/three-vrm.module.js',
      '@pixiv/three-vrm-animation': '/deps/@pixiv/three-vrm-animation/lib/three-vrm-animation.module.js',
    },
  };
  return template.replace('<!--IMPORTMAP-->', `<script type="importmap">${JSON.stringify(importMap)}</script>`);
}

function withTimeout(promise, ms, code, message) {
  let timer;
  const timeout = new Promise((_, reject) => {
    timer = setTimeout(() => {
      const err = new Error(message);
      err.assetcheckCode = code;
      reject(err);
    }, ms);
  });
  return Promise.race([promise, timeout]).finally(() => clearTimeout(timer));
}

const BASE_ARGS = [
  '--no-first-run',
  '--no-default-browser-check',
  '--disable-extensions',
  '--disable-background-networking',
  '--disable-component-update',
  '--disable-sync',
  '--disable-default-apps',
  '--disable-client-side-phishing-detection',
  '--metrics-recording-only',
  '--mute-audio',
  '--hide-scrollbars',
  '--enable-unsafe-swiftshader',
];
const SOFTWARE_ARGS = ['--use-angle=swiftshader', '--use-gl=angle', '--ignore-gpu-blocklist', '--enable-unsafe-swiftshader'];

async function runAttempt({ chromium, executablePath, args, origin, config, timeoutMs, tmpDir, consoleSink, blockedSink }) {
  const browser = await chromium.launch({
    executablePath,
    headless: true,
    args,
    timeout: 60000,
    env: { ...process.env, TMP: tmpDir, TEMP: tmpDir },
  });
  try {
    const browserVersion = browser.version();
    const context = await browser.newContext({
      viewport: { width: config.width, height: config.height },
      deviceScaleFactor: 1,
      serviceWorkers: 'block',
    });
    await context.route('**/*', (route) => {
      const url = route.request().url();
      if (url.startsWith(`${origin}/`) || url.startsWith('data:') || url.startsWith('blob:')) return route.continue();
      blockedSink.push(url);
      return route.abort();
    });
    const page = await context.newPage();
    page.on('console', (msg) => {
      if (consoleSink.length < 400) consoleSink.push({ type: msg.type(), text: msg.text().slice(0, 2000) });
    });
    page.on('pageerror', (err) => {
      if (consoleSink.length < 400) consoleSink.push({ type: 'pageerror', text: String((err && err.stack) || err).slice(0, 4000) });
    });
    await page.goto(`${origin}/`, { waitUntil: 'load', timeout: 30000 });
    try {
      await page.waitForFunction(() => !!(window.__assetcheck && window.__assetcheck.ready), null, { timeout: 30000 });
    } catch (err) {
      const err2 = new Error('capture module did not initialise (window.__assetcheck missing). See diagnostics.console for module load errors.');
      err2.assetcheckCode = 'page-module-unavailable';
      throw err2;
    }
    const userAgent = await page.evaluate(() => navigator.userAgent);
    const result = await withTimeout(
      page.evaluate((cfg) => window.__assetcheck.run(cfg), config),
      timeoutMs,
      'capture-timeout',
      `in-page capture exceeded ${Math.round(timeoutMs / 1000)}s`,
    );
    return { result, browserVersion, userAgent };
  } finally {
    await browser.close().catch(() => {});
  }
}

function summarizeError(err) {
  return { code: err?.assetcheckCode || 'launch-failed', message: String(err?.message || err), hint: null };
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  const startedUtc = new Date().toISOString();
  const deps = loadAndVerifyDeps();
  if (!deps.ok) {
    const diag = { schema: SCHEMA, ok: false, generatedUtc: startedUtc, error: { code: 'dependencies-invalid', message: 'pinned dependencies are not installed or do not match tools/assetcheck/package-lock.json', hint: 'run: node tools/assetcheck/scripts/setup-deps.mjs', details: deps.problems }, dependencies: { lockSha256: deps.lockSha256, packages: deps.packages } };
    console.error(JSON.stringify(diag, null, 2));
    process.exit(3);
  }

  const browserInfo = findBrowser(opts.browser);
  const label = (opts.label || path.basename(opts.vrm, path.extname(opts.vrm))).replace(/[^A-Za-z0-9._-]+/g, '_');
  const outDir = path.resolve(opts.out || path.join(REPO_ROOT, 'artifacts', 'assetcheck', 'three-vrm', label));
  fs.mkdirSync(outDir, { recursive: true });
  const jsonPath = path.join(outDir, 'three-vrm-capture.json');
  const vrmBytes = fs.readFileSync(opts.vrm);
  const vrmaBytes = opts.vrma ? fs.readFileSync(opts.vrma) : null;
  const input = {
    vrm: { path: displayPath(path.resolve(opts.vrm)), fileName: path.basename(opts.vrm), bytes: vrmBytes.length, sha256: sha256Hex(vrmBytes) },
    vrma: opts.vrma ? { path: displayPath(path.resolve(opts.vrma)), fileName: path.basename(opts.vrma), bytes: vrmaBytes.length, sha256: sha256Hex(vrmaBytes) } : null,
  };
  const tool = {
    name: 'assetcheck-capture-three-vrm',
    version: '1.0.0',
    script: displayPath(fileURLToPath(import.meta.url)),
    node: process.version,
    platform: `${process.platform} ${process.arch}`,
    repoRoot: REPO_ROOT,
    executedAtUtc: startedUtc,
  };
  const dependencies = { lockFile: 'tools/assetcheck/package-lock.json', lockSha256: deps.lockSha256, packages: deps.packages, verifiedPins: true };

  if (!browserInfo) {
    const diag = {
      schema: SCHEMA, ok: false, generatedUtc: startedUtc, tool, dependencies, input,
      error: {
        code: 'browser-not-found',
        message: 'no local Microsoft Edge or Google Chrome executable was found',
        hint: 'install Edge, or pass --browser <path to msedge.exe/chrome.exe>, or set ASSETCHECK_BROWSER',
        searched: ['ProgramFiles(x86)/Microsoft/Edge/Application/msedge.exe', 'ProgramFiles/Microsoft/Edge/Application/msedge.exe', 'LOCALAPPDATA/Microsoft/Edge/Application/msedge.exe', 'Chrome equivalents'],
      },
    };
    fs.writeFileSync(jsonPath, `${JSON.stringify(diag, null, 2)}\n`);
    console.error(JSON.stringify({ ok: false, error: diag.error, diagnostics: jsonPath }, null, 2));
    process.exit(4);
  }

  const { chromium } = createRequire(path.join(DEPS_DIR, 'package.json'))('playwright-core');
  const html = buildHtml();
  const { server, port, requestLog } = await startServer({ html, vrmBytes, vrmaBytes });
  const origin = `http://127.0.0.1:${port}`;
  const tmpDir = path.join(DEPS_DIR, 'tmp');
  fs.mkdirSync(tmpDir, { recursive: true });
  // Keep Playwright's temporary browser profiles inside the untracked artifacts tree.
  process.env.TMP = tmpDir;
  process.env.TEMP = tmpDir;

  const config = {
    width: opts.width,
    height: opts.height,
    views: opts.views,
    times: opts.times || [],
    expressions: opts.expressions,
    hasVrma: !!opts.vrma,
  };

  const attempts = [];
  let final = null;
  let lastLaunchError = null;
  try {
    for (let i = 0; i < 2 && !final; i++) {
      const args = i === 0 ? [...BASE_ARGS] : [...BASE_ARGS, ...SOFTWARE_ARGS];
      const consoleSink = [];
      const blockedSink = [];
      try {
        const out = await runAttempt({
          chromium, executablePath: browserInfo.executable, args, origin, config,
          timeoutMs: opts.timeoutSeconds * 1000, tmpDir, consoleSink, blockedSink,
        });
        attempts.push({ attempt: i + 1, args, ok: out.result.ok, errorCode: out.result.error?.code ?? null, browserVersion: out.browserVersion });
        if (out.result.ok || i === 1 || out.result.error?.code !== 'webgl-unavailable') {
          final = { ...out, args, consoleSink, blockedSink };
        }
      } catch (err) {
        attempts.push({ attempt: i + 1, args, error: summarizeError(err) });
        lastLaunchError = err;
        if (i === 1) final = null;
      }
    }
  } finally {
    await new Promise((resolve) => server.close(resolve));
  }

  const browserSection = {
    engine: 'playwright-core',
    requestedName: browserInfo.name,
    executable: browserInfo.executable,
    source: browserInfo.source,
    headless: true,
    version: final?.browserVersion ?? null,
    userAgent: final?.userAgent ?? null,
    launchArgs: final?.args ?? [...BASE_ARGS],
    attempts,
    webgl: final?.result?.capture?.webgl ?? final?.result?.diagnostics?.webgl ?? null,
  };
  const network = {
    server: origin,
    loopbackOnly: true,
    externalRequestsAllowed: false,
    blockedExternalRequests: final?.blockedSink ?? [],
    requests: requestLog.slice(0, 200),
  };
  const notes = [
    'Independent reference capture using pinned @pixiv/three-vrm and three from local node_modules; no CDN or remote asset was used.',
    'PNG renders have a transparent background (alpha = 0 outside the model); pixel differences between implementations are NOT a hard pass/fail verdict.',
    'Scene setup (camera, lights, color space, clear alpha) is recorded so the formal library capture can mirror it; see PROTOCOL.md.',
  ];

  if (final && final.result && final.result.ok) {
    const res = final.result;
    const capture = res.capture;
    const written = [];
    const shaByFile = new Map();
    for (const img of res.images) {
      const fileName = path.basename(img.file);
      const bytes = Buffer.from(img.base64, 'base64');
      const filePath = path.join(outDir, fileName);
      fs.writeFileSync(filePath, bytes);
      const sha256 = sha256Hex(bytes);
      shaByFile.set(fileName, sha256);
      written.push({
        file: fileName, bytes: bytes.length, sha256, width: img.width, height: img.height,
        nonTransparentPixels: img.nonTransparentPixels, meanAlpha: img.meanAlpha, alphaBBox: img.alphaBBox,
      });
    }
    for (const pose of capture.poses) {
      for (const render of pose.renders || []) render.sha256 = shaByFile.get(render.file) ?? null;
    }
    const full = {
      schema: SCHEMA,
      ok: true,
      generatedUtc: new Date().toISOString(),
      tool,
      dependencies,
      browser: browserSection,
      network,
      input,
      scene: capture.scene,
      threeRevision: capture.threeRevision,
      model: capture.model,
      humanoid: capture.humanoid,
      skinWeights: capture.skinWeights,
      morphTargets: capture.morphTargets,
      expressions: capture.expressions,
      lookAt: capture.lookAt,
      vrma: capture.vrma ?? null,
      poses: capture.poses,
      images: written,
      diagnostics: {
        warnings: capture.diagnostics?.warnings ?? [],
        inPageConsole: capture.diagnostics?.console ?? [],
        pageConsole: final.consoleSink.slice(0, 200),
      },
      notes,
    };
    fs.writeFileSync(jsonPath, `${JSON.stringify(full, null, 2)}\n`);
    const summary = {
      ok: true,
      schema: SCHEMA,
      outDir,
      jsonPath,
      jsonBytes: fs.statSync(jsonPath).size,
      images: written.map((w) => ({ file: w.file, sha256: w.sha256, nonTransparentPixels: w.nonTransparentPixels })),
      poses: full.poses.map((p) => ({ id: p.id, kind: p.kind, time: p.time ?? null, renders: (p.renders || []).map((r) => r.file) })),
      model: { specVersion: full.model?.specVersion, metaVersion: full.model?.metaVersion, name: full.model?.meta?.name ?? null },
      humanoid: { present: full.humanoid?.boneOrder?.length ?? 0, requiredMissing: full.humanoid?.requiredMissing ?? [] },
      skinWeights: full.skinWeights?.summary ?? null,
      browser: { name: browserInfo.name, version: final.browserVersion, executable: browserInfo.executable, webglRenderer: browserSection.webgl?.renderer ?? null },
      versions: Object.fromEntries(Object.entries(deps.packages).map(([k, v]) => [k, v.installed])),
      blockedExternalRequests: network.blockedExternalRequests.length,
    };
    console.log(JSON.stringify(summary, null, 2));
    process.exit(0);
  }

  // ---- failure path ----------------------------------------------------------
  const res = final?.result ?? null;
  const error = res?.error ?? summarizeError(lastLaunchError ?? new Error('capture did not run'));
  const failed = {
    schema: SCHEMA,
    ok: false,
    generatedUtc: new Date().toISOString(),
    tool,
    dependencies,
    browser: browserSection,
    network,
    input,
    error,
    diagnostics: {
      inPageConsole: res?.diagnostics?.console ?? [],
      pageConsole: (final?.consoleSink ?? []).slice(0, 200),
    },
    notes,
  };
  fs.writeFileSync(jsonPath, `${JSON.stringify(failed, null, 2)}\n`);
  const isLaunchProblem = !res || error.code === 'browser-not-found' || error.code === 'launch-failed';
  console.error(JSON.stringify({ ok: false, error, diagnostics: jsonPath, attempts, pageConsole: failed.diagnostics.pageConsole.slice(0, 8) }, null, 2));
  process.exit(isLaunchProblem ? 4 : 5);
}

main().catch((err) => {
  console.error(`capture-three-vrm: unexpected failure: ${err && err.stack ? err.stack : err}`);
  process.exit(1);
});
