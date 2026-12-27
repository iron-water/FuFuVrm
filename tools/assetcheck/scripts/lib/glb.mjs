// Minimal GLB (glTF 2.0 binary) reader/writer helpers used by the assetcheck tools.
// Zero third-party dependencies: only Node built-ins.

import { createHash } from 'node:crypto';

export const GLB_MAGIC = 0x46546c67; // 'glTF'
export const CHUNK_JSON = 0x4e4f534a;
export const CHUNK_BIN = 0x004e4942;

export function parseGlb(bytes) {
  const buf = Buffer.isBuffer(bytes) ? bytes : Buffer.from(bytes);
  if (buf.length < 12) throw new Error('GLB: file shorter than 12-byte header');
  const magic = buf.readUInt32LE(0);
  if (magic !== GLB_MAGIC) throw new Error(`GLB: bad magic 0x${magic.toString(16)}`);
  const version = buf.readUInt32LE(4);
  if (version !== 2) throw new Error(`GLB: unsupported container version ${version}`);
  const declaredLength = buf.readUInt32LE(8);
  if (declaredLength !== buf.length) throw new Error(`GLB: header length ${declaredLength} != file length ${buf.length}`);

  let json = null;
  let jsonText = '';
  let bin = null;
  let offset = 12;
  let chunkIndex = 0;
  while (offset < buf.length) {
    if (offset + 8 > buf.length) throw new Error(`GLB: truncated chunk header at ${offset}`);
    const chunkLength = buf.readUInt32LE(offset);
    const chunkType = buf.readUInt32LE(offset + 4);
    const start = offset + 8;
    const end = start + chunkLength;
    if (end > buf.length) throw new Error(`GLB: chunk at ${offset} overruns file`);
    if (chunkIndex === 0) {
      if (chunkType !== CHUNK_JSON) throw new Error(`GLB: first chunk is not JSON (0x${chunkType.toString(16)})`);
      jsonText = buf.subarray(start, end).toString('utf8').replace(/\u0000+$/g, '').trimEnd();
      try {
        json = JSON.parse(jsonText);
      } catch (err) {
        throw new Error(`GLB: JSON chunk does not parse: ${err.message}`);
      }
    } else if (chunkType === CHUNK_BIN) {
      if (bin !== null) throw new Error('GLB: multiple BIN chunks');
      bin = buf.subarray(start, end);
    }
    offset = end;
    chunkIndex++;
  }
  if (!json) throw new Error('GLB: missing JSON chunk');
  if ((offset & 3) !== 0) throw new Error('GLB: total length is not 4-byte aligned');
  return { json, jsonText, bin: bin ?? Buffer.alloc(0), version, length: buf.length };
}

function padLength(length, align, padByte) {
  const rem = length % align;
  return rem === 0 ? null : Buffer.alloc(align - rem, padByte);
}

export function writeGlb(json, bin) {
  const jsonBytes = Buffer.from(JSON.stringify(json), 'utf8');
  const jsonPad = padLength(jsonBytes.length, 4, 0x20);
  const jsonChunkLength = jsonBytes.length + (jsonPad ? jsonPad.length : 0);
  const binBytes = Buffer.isBuffer(bin) ? bin : Buffer.from(bin);
  const binPad = padLength(binBytes.length, 4, 0x00);
  const binChunkLength = binBytes.length + (binPad ? binPad.length : 0);
  const hasBin = binChunkLength > 0;

  const total = 12 + 8 + jsonChunkLength + (hasBin ? 8 + binChunkLength : 0);
  const out = Buffer.alloc(total);
  out.writeUInt32LE(GLB_MAGIC, 0);
  out.writeUInt32LE(2, 4);
  out.writeUInt32LE(total, 8);
  let cursor = 12;
  out.writeUInt32LE(jsonChunkLength, cursor);
  out.writeUInt32LE(CHUNK_JSON, cursor + 4);
  jsonBytes.copy(out, cursor + 8);
  if (jsonPad) jsonPad.copy(out, cursor + 8 + jsonBytes.length);
  cursor += 8 + jsonChunkLength;
  if (hasBin) {
    out.writeUInt32LE(binChunkLength, cursor);
    out.writeUInt32LE(CHUNK_BIN, cursor + 4);
    binBytes.copy(out, cursor + 8);
    if (binPad) binPad.copy(out, cursor + 8 + binBytes.length);
  }
  return out;
}

// ---------------------------------------------------------------------------
// Accessor reading (for verification; supports the component types we emit
// plus the common glTF scalar/vector/matrix types).
// ---------------------------------------------------------------------------

export const COMPONENT_TYPES = {
  5120: { size: 1, read: (dv, o) => dv.getInt8(o), normalized: (v) => Math.max(v / 127, -1), name: 'BYTE' },
  5121: { size: 1, read: (dv, o) => dv.getUint8(o), normalized: (v) => v / 255, name: 'UNSIGNED_BYTE' },
  5122: { size: 2, read: (dv, o) => dv.getInt16(o, true), normalized: (v) => Math.max(v / 32767, -1), name: 'SHORT' },
  5123: { size: 2, read: (dv, o) => dv.getUint16(o, true), normalized: (v) => v / 65535, name: 'UNSIGNED_SHORT' },
  5125: { size: 4, read: (dv, o) => dv.getUint32(o, true), normalized: (v) => v, name: 'UNSIGNED_INT' },
  5126: { size: 4, read: (dv, o) => dv.getFloat32(o, true), normalized: (v) => v, name: 'FLOAT' },
};

export const TYPE_COMPONENTS = {
  SCALAR: 1,
  VEC2: 2,
  VEC3: 3,
  VEC4: 4,
  MAT2: 4,
  MAT3: 9,
  MAT4: 16,
};

export function readAccessor(gltf, bin, accessorIndex) {
  const accessors = gltf.accessors || [];
  if (!Number.isInteger(accessorIndex) || accessorIndex < 0 || accessorIndex >= accessors.length) {
    throw new Error(`accessor index ${accessorIndex} out of range (count ${accessors.length})`);
  }
  const acc = accessors[accessorIndex];
  if (acc.sparse) throw new Error(`accessor ${accessorIndex}: sparse accessors are not supported by the checker`);
  const comps = TYPE_COMPONENTS[acc.type];
  if (!comps) throw new Error(`accessor ${accessorIndex}: unknown type ${acc.type}`);
  const ct = COMPONENT_TYPES[acc.componentType];
  if (!ct) throw new Error(`accessor ${accessorIndex}: unknown componentType ${acc.componentType}`);
  const count = acc.count;
  if (!Number.isInteger(count) || count < 0) throw new Error(`accessor ${accessorIndex}: invalid count ${acc.count}`);
  const values = new Float64Array(count * comps);
  const viewIndex = acc.bufferView ?? -1;
  if (viewIndex >= 0) {
    const views = gltf.bufferViews || [];
    const bv = views[viewIndex];
    if (!bv) throw new Error(`accessor ${accessorIndex}: bufferView ${viewIndex} missing`);
    const bufferIndex = bv.buffer ?? 0;
    if (bufferIndex !== 0) throw new Error(`accessor ${accessorIndex}: only buffer 0 is supported in GLB checks`);
    const viewOffset = bv.byteOffset || 0;
    const viewLength = bv.byteLength;
    if (viewOffset + viewLength > bin.length) {
      throw new Error(`accessor ${accessorIndex}: bufferView ${viewIndex} exceeds BIN chunk (${viewOffset + viewLength} > ${bin.length})`);
    }
    const elemSize = comps * ct.size;
    const stride = bv.byteStride && bv.byteStride > 0 ? bv.byteStride : elemSize;
    if (stride < elemSize) throw new Error(`accessor ${accessorIndex}: byteStride ${stride} smaller than element size ${elemSize}`);
    const base = viewOffset + (acc.byteOffset || 0);
    const needed = count === 0 ? 0 : base + (count - 1) * stride + elemSize;
    if (needed > viewOffset + viewLength || needed > bin.length) {
      throw new Error(`accessor ${accessorIndex}: data needs ${needed - viewOffset} bytes but bufferView has ${viewLength}`);
    }
    const dv = new DataView(bin.buffer, bin.byteOffset, bin.byteLength);
    for (let i = 0; i < count; i++) {
      for (let c = 0; c < comps; c++) {
        const raw = ct.read(dv, base + i * stride + c * ct.size);
        values[i * comps + c] = acc.normalized ? ct.normalized(raw) : raw;
      }
    }
  }
  return { values, count, comps, type: acc.type, componentType: acc.componentType, accessor: acc };
}

// ---------------------------------------------------------------------------
// Small matrix helpers (column-major 16-float matrices like glTF).
// ---------------------------------------------------------------------------

export function mat4Identity() {
  return new Float64Array([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
}

export function mat4FromTRS(t = [0, 0, 0], q = [0, 0, 0, 1], s = [1, 1, 1]) {
  const [x, y, z, w] = q;
  const x2 = x + x, y2 = y + y, z2 = z + z;
  const xx = x * x2, xy = x * y2, xz = x * z2;
  const yy = y * y2, yz = y * z2, zz = z * z2;
  const wx = w * x2, wy = w * y2, wz = w * z2;
  const [sx, sy, sz] = s;
  return new Float64Array([
    (1 - (yy + zz)) * sx, (xy + wz) * sx, (xz - wy) * sx, 0,
    (xy - wz) * sy, (1 - (xx + zz)) * sy, (yz + wx) * sy, 0,
    (xz + wy) * sz, (yz - wx) * sz, (1 - (xx + yy)) * sz, 0,
    t[0], t[1], t[2], 1,
  ]);
}

export function mat4Multiply(a, b) {
  const out = new Float64Array(16);
  for (let col = 0; col < 4; col++) {
    for (let row = 0; row < 4; row++) {
      let sum = 0;
      for (let k = 0; k < 4; k++) sum += a[k * 4 + row] * b[col * 4 + k];
      out[col * 4 + row] = sum;
    }
  }
  return out;
}

export function mat4Invert(m) {
  // General 4x4 inverse (column-major layout).
  const inv = new Float64Array(16);
  inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
  inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
  inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
  inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
  inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
  inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
  inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
  inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
  inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
  inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
  inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
  inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
  inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
  inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
  inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
  inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
  let det = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
  if (Math.abs(det) < 1e-12) throw new Error('mat4Invert: singular matrix');
  det = 1 / det;
  for (let i = 0; i < 16; i++) inv[i] *= det;
  return inv;
}

// ---------------------------------------------------------------------------
// Binary buffer/accessor builder (used by the generator).
// ---------------------------------------------------------------------------

export class GltfBuilder {
  constructor() {
    this.chunks = [];
    this.byteLength = 0;
    this.json = {
      asset: { version: '2.0', generator: 'FuFuVrm tools/assetcheck generate-doll.mjs' },
      scene: 0,
      scenes: [{ name: 'Scene', nodes: [] }],
      nodes: [],
      meshes: [],
      materials: [],
      accessors: [],
      bufferViews: [],
      buffers: [{ byteLength: 0 }],
    };
  }

  addView(bytes, options = {}) {
    const pad = (4 - (this.byteLength & 3)) & 3;
    if (pad > 0) {
      this.chunks.push(Buffer.alloc(pad));
      this.byteLength += pad;
    }
    const view = { buffer: 0, byteOffset: this.byteLength, byteLength: bytes.length };
    if (options.target !== undefined) view.target = options.target;
    if (options.byteStride !== undefined) view.byteStride = options.byteStride;
    if (options.name !== undefined) view.name = options.name;
    this.json.bufferViews.push(view);
    this.chunks.push(bytes);
    this.byteLength += bytes.length;
    return this.json.bufferViews.length - 1;
  }

  addAccessor(typed, type, componentType, options = {}) {
    const viewIndex = this.addView(Buffer.from(typed.buffer, typed.byteOffset, typed.byteLength), {
      target: options.target,
      byteStride: options.byteStride,
      name: options.name,
    });
    const accessor = { bufferView: viewIndex, componentType, count: options.count ?? Math.floor(typed.length / (TYPE_COMPONENTS[type])), type };
    if (options.normalized) accessor.normalized = true;
    if (options.byteOffset) accessor.byteOffset = options.byteOffset;
    if (options.min !== undefined) accessor.min = options.min;
    if (options.max !== undefined) accessor.max = options.max;
    if (options.name !== undefined) accessor.name = options.name;
    this.json.accessors.push(accessor);
    return this.json.accessors.length - 1;
  }

  addFloatAccessor(values, type, options = {}) {
    const arr = values instanceof Float32Array ? values : new Float32Array(values);
    const accessorOptions = { ...options, target: options.target, name: options.name };
    if (options.minMax) {
      const comps = TYPE_COMPONENTS[type];
      const count = arr.length / comps;
      const min = new Array(comps).fill(Infinity);
      const max = new Array(comps).fill(-Infinity);
      for (let i = 0; i < count; i++) {
        for (let c = 0; c < comps; c++) {
          const v = arr[i * comps + c];
          if (v < min[c]) min[c] = v;
          if (v > max[c]) max[c] = v;
        }
      }
      accessorOptions.min = min;
      accessorOptions.max = max;
      delete accessorOptions.minMax;
    }
    return this.addAccessor(arr, type, 5126, accessorOptions);
  }

  addIndexAccessor(values, options = {}) {
    let arr;
    let componentType;
    if (options.indices32) {
      arr = values instanceof Uint32Array ? values : new Uint32Array(values);
      componentType = 5125;
    } else {
      arr = values instanceof Uint16Array ? values : new Uint16Array(values);
      componentType = 5123;
    }
    return this.addAccessor(arr, 'SCALAR', componentType, { target: 34963, name: options.name });
  }

  finish() {
    const pad = (4 - (this.byteLength & 3)) & 3;
    let bin = Buffer.concat(this.chunks);
    if (pad > 0) bin = Buffer.concat([bin, Buffer.alloc(pad)]);
    this.json.buffers[0].byteLength = bin.length;
    return { json: this.json, bin };
  }
}

export function sha256Hex(bytes) {
  return createHash('sha256').update(bytes).digest('hex');
}
