// Procedural geometry primitives for the offline test mannequin (no external assets).
// All generators return { positions: number[], normals: number[], indices: number[] } in model space
// (glTF: right-handed, +Y up, +Z forward, left side = +X, meters).

export function clamp01(t) {
  return t < 0 ? 0 : t > 1 ? 1 : t;
}

export function smooth01(t) {
  const c = clamp01(t);
  return c * c * (3 - 2 * c);
}

export function add(a, b) { return [a[0] + b[0], a[1] + b[1], a[2] + b[2]]; }
export function sub(a, b) { return [a[0] - b[0], a[1] - b[1], a[2] - b[2]]; }
export function scale(a, s) { return [a[0] * s, a[1] * s, a[2] * s]; }
export function dot(a, b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
export function cross(a, b) {
  return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}
export function length(a) { return Math.hypot(a[0], a[1], a[2]); }
export function normalize(a) {
  const l = length(a);
  if (l < 1e-12) return [0, 1, 0];
  return [a[0] / l, a[1] / l, a[2] / l];
}
export function lerp(a, b, t) { return a + (b - a) * t; }

// ---------------------------------------------------------------------------
// Box with flat normals. `segments` = [nx, ny, nz] subdivides edges; useful for
// morph targets that need middle vertices (mouth, brows).
// ---------------------------------------------------------------------------

export function makeBox(center, size, segments = [1, 1, 1]) {
  const half = [size[0] / 2, size[1] / 2, size[2] / 2];
  const seg = [Math.max(1, segments[0] | 0), Math.max(1, segments[1] | 0), Math.max(1, segments[2] | 0)];
  // Each face: normal n, tangent u, tangent v with u x v = n. Axis indices: 0=x, 1=y, 2=z.
  const faces = [
    { n: [1, 0, 0], u: [0, 0, -1], v: [0, 1, 0] },
    { n: [-1, 0, 0], u: [0, 0, 1], v: [0, 1, 0] },
    { n: [0, 1, 0], u: [1, 0, 0], v: [0, 0, -1] },
    { n: [0, -1, 0], u: [1, 0, 0], v: [0, 0, 1] },
    { n: [0, 0, 1], u: [1, 0, 0], v: [0, 1, 0] },
    { n: [0, 0, -1], u: [-1, 0, 0], v: [0, 1, 0] },
  ];
  const axisOf = (vec) => (vec[0] !== 0 ? 0 : vec[1] !== 0 ? 1 : 2);
  const positions = [];
  const normals = [];
  const indices = [];
  for (const face of faces) {
    const nAxis = axisOf(face.n);
    const uAxis = axisOf(face.u);
    const vAxis = axisOf(face.v);
    const hn = Math.abs(face.n[nAxis]) * half[nAxis];
    const hu = Math.abs(face.u[uAxis]) * half[uAxis];
    const hv = Math.abs(face.v[vAxis]) * half[vAxis];
    const nu = seg[uAxis];
    const nv = seg[vAxis];
    const base = positions.length / 3;
    for (let j = 0; j <= nv; j++) {
      for (let i = 0; i <= nu; i++) {
        const su = nu === 0 ? 0 : -hu + (2 * hu * i) / nu;
        const sv = nv === 0 ? 0 : -hv + (2 * hv * j) / nv;
        const p = [
          center[0] + face.n[0] * hn + face.u[0] * su + face.v[0] * sv,
          center[1] + face.n[1] * hn + face.u[1] * su + face.v[1] * sv,
          center[2] + face.n[2] * hn + face.u[2] * su + face.v[2] * sv,
        ];
        positions.push(p[0], p[1], p[2]);
        normals.push(face.n[0], face.n[1], face.n[2]);
      }
    }
    for (let j = 0; j < nv; j++) {
      for (let i = 0; i < nu; i++) {
        const a = base + j * (nu + 1) + i;
        const b = a + 1;
        const d = a + (nu + 1);
        const c = d + 1;
        indices.push(a, b, c, a, c, d);
      }
    }
  }
  return { positions, normals, indices };
}

// ---------------------------------------------------------------------------
// Ellipsoid with analytic smooth normals.
// ---------------------------------------------------------------------------

export function makeEllipsoid(center, radii, uSegs = 16, vSegs = 10) {
  const [rx, ry, rz] = radii;
  const positions = [];
  const normals = [];
  const indices = [];
  const pushVert = (x, y, z) => {
    positions.push(center[0] + rx * x, center[1] + ry * y, center[2] + rz * z);
    const n = normalize([x / rx, y / ry, z / rz]);
    normals.push(n[0], n[1], n[2]);
    return positions.length / 3 - 1;
  };
  const top = pushVert(0, 1, 0);
  const ringStart = [];
  for (let j = 1; j < vSegs; j++) {
    const phi = (Math.PI * j) / vSegs;
    const cp = Math.cos(phi);
    const sp = Math.sin(phi);
    ringStart.push(positions.length / 3);
    for (let i = 0; i < uSegs; i++) {
      const theta = (2 * Math.PI * i) / uSegs;
      pushVert(sp * Math.cos(theta), cp, sp * Math.sin(theta));
    }
  }
  const bottom = pushVert(0, -1, 0);

  const ring = (j, i) => ringStart[j] + (i % uSegs);
  // top fan: (top, ring[i+1], ring[i])
  for (let i = 0; i < uSegs; i++) indices.push(top, ring(0, i + 1), ring(0, i));
  // quads between rings
  for (let j = 0; j + 1 < ringStart.length; j++) {
    for (let i = 0; i < uSegs; i++) {
      const a = ring(j, i);
      const b = ring(j, i + 1);
      const c = ring(j + 1, i);
      const d = ring(j + 1, i + 1);
      indices.push(a, b, c, b, d, c);
    }
  }
  // bottom fan: (bottom, ring[i], ring[i+1])
  const last = ringStart.length - 1;
  for (let i = 0; i < uSegs; i++) indices.push(bottom, ring(last, i), ring(last, i + 1));
  return { positions, normals, indices };
}

// ---------------------------------------------------------------------------
// Tapered capsule between two points with hemispherical caps.
// Normals are computed by area-weighted accumulation over the generated triangles.
// ---------------------------------------------------------------------------

export function makeCapsule(p0, p1, r0, r1, options = {}) {
  const segs = options.segs ?? 12;
  const capRings = options.capRings ?? 3;
  const cylRings = options.cylRings ?? (Math.abs(r0 - r1) < 1e-6 ? 1 : 2);
  const axis = sub(p1, p0);
  const len = length(axis);
  if (len < 1e-9) throw new Error('makeCapsule: zero-length segment');
  const d = normalize(axis);
  const helper = Math.abs(d[1]) < 0.9 ? [0, 1, 0] : [1, 0, 0];
  const u = normalize(cross(helper, d));
  const v = cross(d, u); // u x v = d

  const positions = [];
  const indices = [];
  const pushVert = (p) => {
    positions.push(p[0], p[1], p[2]);
    return positions.length / 3 - 1;
  };
  const pushRing = (center, radius) => {
    const start = positions.length / 3;
    for (let i = 0; i < segs; i++) {
      const theta = (2 * Math.PI * i) / segs;
      const ct = Math.cos(theta);
      const st = Math.sin(theta);
      pushVert([
        center[0] + (u[0] * ct + v[0] * st) * radius,
        center[1] + (u[1] * ct + v[1] * st) * radius,
        center[2] + (u[2] * ct + v[2] * st) * radius,
      ]);
    }
    return start;
  };
  const ringIdx = (start, i) => start + (i % segs);

  // profile: start pole -> start cap rings -> cylinder rings -> end cap rings -> end pole
  const rings = [];
  const pole0 = pushVert(add(p0, scale(d, -r0)));
  for (let k = 1; k <= capRings; k++) {
    const alpha = -Math.PI / 2 + (Math.PI / 2) * (k / capRings);
    rings.push(pushRing(add(p0, scale(d, r0 * Math.sin(alpha))), r0 * Math.cos(alpha)));
  }
  for (let k = 1; k <= cylRings; k++) {
    const t = k / cylRings;
    const r = lerp(r0, r1, t);
    rings.push(pushRing(add(p0, scale(d, len * t)), r));
  }
  for (let k = 1; k < capRings; k++) {
    const alpha = (Math.PI / 2) * (k / capRings);
    rings.push(pushRing(add(p1, scale(d, r1 * Math.sin(alpha))), r1 * Math.cos(alpha)));
  }
  const pole1 = pushVert(add(p1, scale(d, r1)));

  // fans and quads (orientation: cross(dTheta, dT) points outward)
  for (let i = 0; i < segs; i++) indices.push(pole0, ringIdx(rings[0], i + 1), ringIdx(rings[0], i));
  for (let j = 0; j + 1 < rings.length; j++) {
    for (let i = 0; i < segs; i++) {
      const a = ringIdx(rings[j], i);
      const b = ringIdx(rings[j], i + 1);
      const c = ringIdx(rings[j + 1], i);
      const dd = ringIdx(rings[j + 1], i + 1);
      indices.push(a, b, c, b, dd, c);
    }
  }
  const lastStart = rings[rings.length - 1];
  for (let i = 0; i < segs; i++) indices.push(ringIdx(lastStart, i), ringIdx(lastStart, i + 1), pole1);

  const normals = computeSmoothNormals(positions, indices);
  return { positions, normals, indices };
}

export function computeSmoothNormals(positions, indices) {
  const normals = new Array(positions.length).fill(0);
  for (let i = 0; i < indices.length; i += 3) {
    const ia = indices[i] * 3;
    const ib = indices[i + 1] * 3;
    const ic = indices[i + 2] * 3;
    const ax = positions[ia], ay = positions[ia + 1], az = positions[ia + 2];
    const bx = positions[ib], by = positions[ib + 1], bz = positions[ib + 2];
    const cx = positions[ic], cy = positions[ic + 1], cz = positions[ic + 2];
    const e1x = bx - ax, e1y = by - ay, e1z = bz - az;
    const e2x = cx - ax, e2y = cy - ay, e2z = cz - az;
    const nx = e1y * e2z - e1z * e2y;
    const ny = e1z * e2x - e1x * e2z;
    const nz = e1x * e2y - e1y * e2x;
    normals[ia] += nx; normals[ia + 1] += ny; normals[ia + 2] += nz;
    normals[ib] += nx; normals[ib + 1] += ny; normals[ib + 2] += nz;
    normals[ic] += nx; normals[ic + 1] += ny; normals[ic + 2] += nz;
  }
  for (let i = 0; i < normals.length; i += 3) {
    const n = normalize([normals[i], normals[i + 1], normals[i + 2]]);
    normals[i] = n[0]; normals[i + 1] = n[1]; normals[i + 2] = n[2];
  }
  return normals;
}

// ---------------------------------------------------------------------------
// Weight helpers
// ---------------------------------------------------------------------------

// Chain partition along `coord`: joints.length === boundaries.length + 1.
// boundaries are ascending in coord: {at, band}.
export function chainWeights(joints, coord, boundaries) {
  const pairs = [];
  let remain = 1;
  for (let i = 0; i < boundaries.length; i++) {
    const b = boundaries[i];
    const s = smooth01((coord - (b.at - b.band / 2)) / b.band);
    const w = remain * (1 - s);
    if (w > 1e-6) pairs.push([joints[i], w]);
    remain *= s;
    if (remain <= 1e-6) break;
  }
  if (remain > 1e-6) pairs.push([joints[boundaries.length], remain]);
  if (pairs.length === 0) pairs.push([joints[0], 1]);
  return pairs;
}

export function normalizeWeightPairs(pairs) {
  const clean = pairs.filter((p) => Number.isFinite(p[1]) && p[1] > 1e-6);
  clean.sort((a, b) => b[1] - a[1]);
  const top = clean.slice(0, 4);
  let sum = 0;
  for (const p of top) sum += p[1];
  if (sum <= 1e-9) return [[0, 1], [0, 0], [0, 0], [0, 0]];
  const out = top.map(([j, w]) => [j, w / sum]);
  while (out.length < 4) out.push([0, 0]);
  return out;
}

// ---------------------------------------------------------------------------
// Primitive accumulator: one glTF primitive (one material) with per-vertex
// morph tags so the generator can compute morph target deltas afterwards.
// ---------------------------------------------------------------------------

export class PrimitiveBuilder {
  constructor(name, materialIndex) {
    this.name = name;
    this.materialIndex = materialIndex;
    this.positions = [];
    this.normals = [];
    this.joints = [];
    this.weights = [];
    this.indices = [];
    this.tags = [];
  }

  get vertexCount() {
    return this.positions.length / 3;
  }

  addGeometry(geo, weightFn, morphTag = null) {
    const base = this.vertexCount;
    for (let i = 0; i < geo.positions.length; i += 3) {
      const p = [geo.positions[i], geo.positions[i + 1], geo.positions[i + 2]];
      this.positions.push(p[0], p[1], p[2]);
      this.normals.push(geo.normals[i], geo.normals[i + 1], geo.normals[i + 2]);
      const w = normalizeWeightPairs(weightFn ? weightFn(p) : [[0, 1]]);
      this.joints.push(w[0][0], w[1][0], w[2][0], w[3][0]);
      this.weights.push(w[0][1], w[1][1], w[2][1], w[3][1]);
      this.tags.push(morphTag);
    }
    for (let i = 0; i < geo.indices.length; i++) this.indices.push(base + geo.indices[i]);
    return this;
  }
}
