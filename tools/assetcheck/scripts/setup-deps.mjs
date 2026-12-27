#!/usr/bin/env node
// Installs the pinned npm dependencies of tools/assetcheck into the untracked artifacts tree:
//   artifacts/assetcheck/deps/node_modules
// It copies tools/assetcheck/package.json + package-lock.json into that directory and runs
// `npm ci` there with a local cache, --ignore-scripts, and no global config changes.
// No browser is downloaded (playwright-core only); the capture script uses a locally installed Edge/Chrome.
//
// usage: node tools/assetcheck/scripts/setup-deps.mjs [--force]

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const SCRIPT_DIR = path.dirname(fileURLToPath(import.meta.url));
const TOOL_DIR = path.resolve(SCRIPT_DIR, '..');
const REPO_ROOT = path.resolve(TOOL_DIR, '..', '..');
const DEPS_DIR = path.join(REPO_ROOT, 'artifacts', 'assetcheck', 'deps');
const NODE_MODULES = path.join(DEPS_DIR, 'node_modules');

function npmCliPath() {
  const candidate = path.join(path.dirname(process.execPath), 'node_modules', 'npm', 'bin', 'npm-cli.js');
  if (fs.existsSync(candidate)) return candidate;
  return null;
}

function runNpm(args, cwd) {
  const cli = npmCliPath();
  const env = { ...process.env };
  if (cli) {
    const result = spawnSync(process.execPath, [cli, ...args], { cwd, stdio: 'inherit', env });
    return result.status ?? 1;
  }
  const result = spawnSync(process.platform === 'win32' ? 'npm.cmd' : 'npm', args, { cwd, stdio: 'inherit', env, shell: process.platform === 'win32' });
  return result.status ?? 1;
}

function main() {
  const force = process.argv.includes('--force');
  if (!fs.existsSync(path.join(TOOL_DIR, 'package.json')) || !fs.existsSync(path.join(TOOL_DIR, 'package-lock.json'))) {
    console.error('setup-deps: tools/assetcheck/package.json or package-lock.json is missing');
    process.exit(2);
  }
  fs.mkdirSync(DEPS_DIR, { recursive: true });
  const srcLock = fs.readFileSync(path.join(TOOL_DIR, 'package-lock.json'));
  const dstLockPath = path.join(DEPS_DIR, 'package-lock.json');
  const dstLock = fs.existsSync(dstLockPath) ? fs.readFileSync(dstLockPath) : null;
  const lockInSync = dstLock !== null && Buffer.compare(srcLock, dstLock) === 0;
  fs.copyFileSync(path.join(TOOL_DIR, 'package.json'), path.join(DEPS_DIR, 'package.json'));
  fs.writeFileSync(dstLockPath, srcLock);

  const already = fs.existsSync(NODE_MODULES) && lockInSync && !force;
  if (already) {
    console.log(JSON.stringify({ ok: true, skipped: true, reason: 'artifacts/assetcheck/deps/node_modules already exists and matches package-lock.json (use --force to reinstall)', depsDir: DEPS_DIR }, null, 2));
    return;
  }

  const cacheDir = path.join(DEPS_DIR, '.npm-cache');
  fs.mkdirSync(cacheDir, { recursive: true });
  console.log(`setup-deps: npm ci --prefix ${DEPS_DIR} (local cache: ${cacheDir})`);
  const status = runNpm(
    ['ci', '--ignore-scripts', '--no-audit', '--no-fund', '--loglevel=warn', '--cache', cacheDir],
    DEPS_DIR,
  );
  if (status !== 0) {
    console.error(`setup-deps: npm ci failed with exit code ${status}`);
    console.error('setup-deps: check network access to the npm registry, or run with an existing npm cache');
    process.exit(status || 1);
  }
  if (!fs.existsSync(NODE_MODULES)) {
    console.error('setup-deps: npm ci reported success but node_modules is missing');
    process.exit(1);
  }
  console.log(JSON.stringify({ ok: true, skipped: false, depsDir: DEPS_DIR, nodeModules: NODE_MODULES }, null, 2));
}

main();
