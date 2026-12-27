// 翻翻鹅 3D —— 体素雕刻模型 + 自制软光栅（Canvas 2D）
(function () {
  'use strict';
  var TAU = Math.PI * 2, D = Math.PI / 180;
  var ELEV = 14 * D, SE = Math.sin(ELEV), CE = Math.cos(ELEV);
  var PX = 1.38;
  var LX = 0.2, LY = 0.86, LZ = 0.47;
  function clamp(v, a, b) { return v < a ? a : v > b ? b : v; }
  function eLerp(c, t, r, dt) { return c + (t - c) * (1 - Math.exp(-r * dt)); }
  function mul(a, b) {
    var o = new Float32Array(12);
    for (var r = 0; r < 3; r++) {
      var a0 = a[r * 4], a1 = a[r * 4 + 1], a2 = a[r * 4 + 2], a3 = a[r * 4 + 3];
      o[r * 4] = a0 * b[0] + a1 * b[4] + a2 * b[8];
      o[r * 4 + 1] = a0 * b[1] + a1 * b[5] + a2 * b[9];
      o[r * 4 + 2] = a0 * b[2] + a1 * b[6] + a2 * b[10];
      o[r * 4 + 3] = a0 * b[3] + a1 * b[7] + a2 * b[11] + a3;
    }
    return o;
  }
  var IDENT = new Float32Array([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0]);
  function rotM(rx, ry, rz) {
    var cx = Math.cos(rx), sx = Math.sin(rx), cy = Math.cos(ry), sy = Math.sin(ry), cz = Math.cos(rz), sz = Math.sin(rz);
    return new Float32Array([
      cz * cy, cz * sy * sx - sz * cx, cz * sy * cx + sz * sx,
      sz * cy, sz * sy * sx + cz * cx, sz * sy * cx - cz * sx,
      -sy, cy * sx, cy * cx]);
  }
  function makeM(h, R, t) {
    var m = new Float32Array(12);
    for (var r = 0; r < 3; r++) {
      m[r * 4] = R[r * 3]; m[r * 4 + 1] = R[r * 3 + 1]; m[r * 4 + 2] = R[r * 3 + 2];
      m[r * 4 + 3] = h[r] + t[r] - (R[r * 3] * h[0] + R[r * 3 + 1] * h[1] + R[r * 3 + 2] * h[2]);
    }
    return m;
  }
  function nodeMat(n) {
    var t = n.translation || [0, 0, 0], q = n.rotation || [0, 0, 0, 1], s = n.scale || [1, 1, 1];
    var x = q[0], y = q[1], z = q[2], w = q[3];
    var R = new Float32Array([
      1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w),
      2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w),
      2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y)]);
    return makeM([0, 0, 0], R, t);
  }
  // ---------- glb ----------
  var G = null;
  function initGLB() {
    if (G) return G;
    var s = window.GooseGLB || '';
    if (!s) return null;
    var bin = atob(s);
    var u8 = new Uint8Array(bin.length);
    for (var i = 0; i < bin.length; i++) u8[i] = bin.charCodeAt(i);
    var dv = new DataView(u8.buffer);
    var jl = dv.getUint32(12, true);
    var j = JSON.parse(new TextDecoder().decode(u8.subarray(20, 20 + jl)));
    var bo = 20 + jl;
    var binOff = bo + 8;
    function acc(idx) {
      var a = j.accessors[idx], bv = j.bufferViews[a.bufferView];
      var o = binOff + (bv.byteOffset || 0) + (a.byteOffset || 0);
      var T = a.componentType;
      var n = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4, MAT4: 16 }[a.type];
      var cnt = a.count * n;
      if (T === 5126) return new Float32Array(u8.buffer, o, cnt);
      if (T === 5123) return new Uint16Array(u8.buffer, o, cnt);
      if (T === 5121) return new Uint8Array(u8.buffer, o, cnt);
      if (T === 5125) return new Uint32Array(u8.buffer, o, cnt);
      return null;
    }
    var pr = j.meshes[0].primitives[0];
    var pos = acc(pr.attributes.POSITION);
    var nrm = acc(pr.attributes.NORMAL);
    var col = acc(pr.attributes.COLOR_0);
    var jnt = acc(pr.attributes.JOINTS_0);
    var wgt = acc(pr.attributes.WEIGHTS_0);
    var idx = acc(pr.indices);
    var nV = pos.length / 3;
    var jn = j.skins[0].joints;
    var nn = j.nodes.length;
    var par = new Array(nn).fill(-1);
    for (var i = 0; i < nn; i++) {
      var ch = j.nodes[i].children || [];
      for (var c = 0; c < ch.length; c++) par[ch[c]] = i;
    }
    var wm = new Array(nn);
    function W(i) {
      if (wm[i]) return wm[i];
      var m = nodeMat(j.nodes[i]);
      if (par[i] >= 0) m = mul(W(par[i]), m);
      wm[i] = m;
      return m;
    }
    for (var i = 0; i < nn; i++) W(i);
    var bmap = {};
    for (var k = 0; k < jn.length; k++) bmap[jn[k]] = k;
    var bones = [];
    for (var k = 0; k < jn.length; k++) {
      var ni = jn[k];
      var w = W(ni);
      var p = par[ni];
      while (p >= 0 && bmap[p] === undefined) p = par[p];
      bones.push({ name: j.nodes[ni].name || ('b' + k), head: [w[3], w[7], w[11]], parent: p >= 0 ? bmap[p] : -1 });
    }
    var depth = bones.map(function (b) { var d = 0, q = b.parent; while (q >= 0) { d++; q = bones[q].parent; } return d; });
    var order = bones.map(function (_, i) { return i; }).sort(function (a, b) { return depth[a] - depth[b]; });
    var idxB = {};
    bones.forEach(function (b, i) { idxB[b.name] = i; });
    G = {
      pos: pos, nrm: nrm, col: col, jnt: jnt, wgt: wgt, idx: idx, nV: nV, nTri: idx.length / 3,
      bones: bones, order: order, bi: idxB, M: bones.map(function () { return IDENT; }),
      sx: new Float32Array(nV), sy: new Float32Array(nV), dz: new Float32Array(nV),
      sh: new Float32Array(nV), nx: new Float32Array(nV), ny: new Float32Array(nV), nz: new Float32Array(nV),
      cr: new Float32Array(nV), cg: new Float32Array(nV), cb: new Float32Array(nV),
      triD: new Float32Array(idx.length / 3), triI: new Array(idx.length / 3), vis: new Uint8Array(idx.length / 3),
      wingTri: new Uint8Array(idx.length / 3)
    };
    var wl = idxB['flapL'] !== undefined ? idxB['flapL'] : idxB['wingL'];
    var wr = idxB['flapR'] !== undefined ? idxB['flapR'] : idxB['wingR'];
    var wb = new Uint8Array(bones.length);
    if (wl !== undefined) wb[wl] = 1;
    if (wr !== undefined) wb[wr] = 1;
    for (var tw = 0; tw < G.nTri; tw++) {
      var cw = 0;
      for (var vw = 0; vw < 3; vw++) {
        var viw = idx[tw * 3 + vw], wsw = 0;
        for (var kw = 0; kw < 4; kw++) if (wb[jnt[viw * 4 + kw]]) wsw += wgt[viw * 4 + kw];
        if (wsw > 0.5) cw++;
      }
      G.wingTri[tw] = cw >= 2 ? 1 : 0;
    }
    var grp = new Uint8Array(G.nTri);
    for (var tg = 0; tg < G.nTri; tg++) {
      var ga = idx[tg * 3], gb = idx[tg * 3 + 1], gc = idx[tg * 3 + 2];
      var gr = (col[ga * 3] + col[gb * 3] + col[gc * 3]) / 3;
      var gg = (col[ga * 3 + 1] + col[gb * 3 + 1] + col[gc * 3 + 1]) / 3;
      var gbl = (col[ga * 3 + 2] + col[gb * 3 + 2] + col[gc * 3 + 2]) / 3;
      var glum = 0.2126 * gr + 0.7152 * gg + 0.0722 * gbl;
      if (glum < 0.45) grp[tg] = 2;
      else if (gbl < 0.55 && gr > 0.6) grp[tg] = 1;
      else if (gbl > 0.93) grp[tg] = 3;
      else grp[tg] = 0;
    }
    G.grp = grp;
    G.bk = [[], [], [], [], []];
    var eyeSide = new Uint8Array(G.nTri);
    var eyeN = [0, 0], eyeAvg = [[0, 0, 0], [0, 0, 0]];
    for (var te = 0; te < G.nTri; te++) {
      if (grp[te] !== 2 && grp[te] !== 3) continue;
      var i0 = idx[te * 3], i1 = idx[te * 3 + 1], i2 = idx[te * 3 + 2];
      var exc = (pos[i0 * 3] + pos[i1 * 3] + pos[i2 * 3]) / 3;
      var eyc = (pos[i0 * 3 + 1] + pos[i1 * 3 + 1] + pos[i2 * 3 + 1]) / 3;
      var ezc = (pos[i0 * 3 + 2] + pos[i1 * 3 + 2] + pos[i2 * 3 + 2]) / 3;
      var esd = ezc >= 0 ? 1 : 2;
      eyeSide[te] = esd;
      eyeN[esd - 1]++;
      eyeAvg[esd - 1][0] += exc; eyeAvg[esd - 1][1] += eyc; eyeAvg[esd - 1][2] += ezc;
    }
    for (var es = 0; es < 2; es++) if (eyeN[es]) { eyeAvg[es][0] /= eyeN[es]; eyeAvg[es][1] /= eyeN[es]; eyeAvg[es][2] /= eyeN[es]; }
    G.eyeSide = eyeSide; G.eyeN = eyeN; G.eyeAvg = eyeAvg;
    for (var t = 0; t < G.nTri; t++) G.triI[t] = t;
    return G;
  }
  function computePose(P) {
    var g = G;
    for (var oi = 0; oi < g.order.length; oi++) {
      var i = g.order[oi], b = g.bones[i];
      var q = P[b.name];
      var m = q ? makeM(b.head, rotM(q.rx || 0, q.ry || 0, q.rz || 0), [q.tx || 0, q.ty || 0, q.tz || 0]) : IDENT;
      g.M[i] = b.parent >= 0 ? mul(g.M[b.parent], m) : m;
    }
  }
  // ---------- 动作 ----------
  var clock = 0, gait = 0, flapP = 0, hopP = 0, psi = null, lastX = null, lastY = null, vx = 0, vy = 0, spd = 0;
  var cur = null, lastState = 'idle', zzz = 0;
  var P = {};
  function zero() { return { rootY: 0, n1: 0, n2: 0, n3: 0, head: 0, beak: 0, wing: 0, hop: 0, pitch: 0, roll: 0, tail: 0, fold: 0, spread: 0 }; }
  function targets(st, chase) {
    var T = zero();
    switch (st) {
      case 'run': T.pitch = 9; break;
      case 'meow': T.n1 = 12; T.n2 = 14; T.n3 = 10; T.beak = 30; T.rootY = 0.8; break;
      case 'stretch': T.n1 = 8; T.n2 = 10; T.n3 = 8; T.tail = 10; break;
      case 'pawLeft': case 'pawRight': T.wing = 1; T.spread = 1; break;
      case 'pawBoth': T.wing = 1; T.spread = 1; T.hop = 1; break;
      case 'spinFall': T.wing = 1; T.hop = 0.8; T.pitch = 6; break;
      case 'purr360': T.wing = 0.8; T.hop = 0.5; break;
      case 'sit': T.rootY = -4; T.n1 = -4; T.n2 = -6; T.n3 = -4; T.head = 8; T.fold = 1; T.tail = 4; break;
      case 'lieDown': T.rootY = -6; T.n1 = -7; T.n2 = -10; T.n3 = -8; T.head = 10; T.fold = 1; T.tail = 5; break;
      case 'sleep': T.rootY = -7; T.n1 = -9; T.n2 = -12; T.n3 = -10; T.head = 6; T.fold = 1; T.tail = 5; break;
      case 'roll': T.rootY = -7; T.fold = 1; T.roll = 12; break;
      default: break;
    }
    if (chase) { T.pitch = 15; T.n1 = -16; T.n2 = -20; T.n3 = -22; T.head = 12; T.beak = 14; }
    return T;
  }
  function draw(ctx, p, dt) {
    if (!p) return;
    var g = initGLB();
    if (!g) return;
    dt = clamp(+dt || 0.016, 0.001, 0.05);
    clock += dt;
    var st = p.state || 'idle';
    lastState = st;
    var S = (p.scale || 1) * PX;
    if (lastX !== null) { vx = (p.x - lastX) / dt; vy = (p.y - lastY) / dt; } else { vx = 0; vy = 0; }
    lastX = p.x; lastY = p.y;
    spd = Math.hypot(vx, vy);
    var moving = st === 'walk' || st === 'run';
    var chase = !!p.chase || (st === 'run' && p.hotspot && Math.hypot(p.hotspot.x - p.x, p.hotspot.y - p.y) > 170);
    var yawT = (window.__gooseForceYaw != null) ? window.__gooseForceYaw : ((p.pose && p.pose.root && typeof p.pose.root.yaw === 'number') ? p.pose.root.yaw : (vx >= 0 ? Math.PI / 2 : -Math.PI / 2));
    if (psi === null) psi = yawT;
    var dy = yawT - psi; while (dy > Math.PI) dy -= TAU; while (dy < -Math.PI) dy += TAU;
    psi += dy * (1 - Math.exp(-9 * dt));
    var T = targets(st, chase);
    if (!cur) cur = Object.assign({}, T);
    for (var k in T) cur[k] = eLerp(cur[k], T[k], 8, dt);
    var stride = clamp(18 + spd / S * 0.3, 20, 40);
    var stepSpd = Math.max(spd / S, moving ? 32 : 0) + (moving ? Math.abs(dy) * 40 : 0);
    if (moving) gait += stepSpd * dt / stride; else gait += dt * 0.2;
    var g2 = gait * TAU;
    if (cur.wing > 0.02) flapP += dt * TAU * (st === 'run' ? 7 : 6.5);
    if (cur.hop > 0.02) hopP += dt * TAU * 2.6;
    zzz = eLerp(zzz, st === 'sleep' ? 1 : 0, 5, dt);
    // ---- 参数 ----
    var r = 0, bob = 0, roll = cur.roll, pitch = cur.pitch;
    if (moving) {
      bob = 1.8 * Math.cos(g2 * 2) - 0.6;
      roll += 6.5 * Math.sin(g2);
      pitch += 2.0 * Math.sin(g2 * 2 + 0.8);
    } else {
      bob = 0.7 * Math.sin(clock * 1.9);
    }
    if (cur.hop > 0.02) bob += cur.hop * 5 * Math.abs(Math.sin(hopP));
    var rootY = cur.rootY + bob;
    var n1 = cur.n1 + (moving ? -5.5 * Math.sin(g2 * 2 + 0.3) : 1.2 * Math.sin(clock * 0.9));
    var n2 = cur.n2 + (moving ? -6.0 * Math.sin(g2 * 2 + 0.7) : 1.6 * Math.sin(clock * 0.9 + 0.4));
    var n3 = cur.n3 + (moving ? -4.5 * Math.sin(g2 * 2 + 1.1) : 1.8 * Math.sin(clock * 0.9 + 0.8));
    var head = cur.head - (moving ? 5.0 * Math.sin(g2 * 2 + 0.4) : 0);
    if (st === 'meow') { n1 += 2 * Math.sin(clock * 18); n3 += 3 * Math.sin(clock * 14); }
    // ---- 腿 ----
    var A = st === 'run' ? 36 : 26;
    var sw = Math.sin(g2);
    var thL = 0, thR = 0, shL = 0, shR = 0, ftL = 0, ftR = 0;
    if (moving) {
      thL = A * sw; thR = -A * sw;
      shL = -20 * (0.5 - 0.5 * Math.cos(g2)) - 4; shR = -20 * (0.5 - 0.5 * Math.cos(g2 + Math.PI)) - 4;
      ftL = 16 * Math.sin(g2 + 0.9); ftR = 16 * Math.sin(g2 + Math.PI + 0.9);
    }
    if (cur.fold > 0.02) {
      thL = eLerpNum(thL, 46, cur.fold); thR = eLerpNum(thR, 46, cur.fold);
      shL = eLerpNum(shL, -78, cur.fold); shR = eLerpNum(shR, -78, cur.fold);
      ftL = eLerpNum(ftL, 26, cur.fold); ftR = eLerpNum(ftR, 26, cur.fold);
    }
    // ---- 翅膀：wing=0 贴身不动（翼尖隐藏），wing→1 抬起拍动 ----
    var wingA = cur.wing * (22 + cur.spread * 22 + 36 * Math.sin(flapP));
    // ---- 写入骨骼 ----
    KEYS.forEach(function (k) { P[k] = null; });
    P.root = { ty: rootY };
    P.hip = { rx: roll * D, rz: 0 };
    P.spine = { rz: (pitch - roll * 0.2) * D, rx: roll * 0.4 * D };
    P.neck1 = { rz: n1 * D };
    P.neck2 = { rz: n2 * D };
    P.neck3 = { rz: n3 * D };
    var headRy = (!moving && st !== 'sleep') ? 0.10 * Math.sin(clock * 0.4) + 0.05 * Math.sin(clock * 1.1) : 0;
    P.head = { rz: head * D, ry: headRy };
    P.beakLow = { rz: -(cur.beak + (moving ? 0 : 0)) * D };
    P.wingL = { rx: wingA * D };
    P.wingR = { rx: -wingA * D };
    P.thighL = { rz: thL * D };
    P.thighR = { rz: thR * D };
    P.shankL = { rz: shL * D };
    P.shankR = { rz: shR * D };
    P.footL = { rz: ftL * D };
    P.footR = { rz: ftR * D };
    P.tail = { rz: (cur.tail + (moving ? 3 * Math.sin(g2 * 2) : 2 * Math.sin(clock * 1.3))) * D };
    computePose(P);
    // ---- 蒙皮 + 投影 ----
    var nV = g.nV, pos = g.pos, nrm = g.nrm, col = g.col, jnt = g.jnt, wgt = g.wgt;
    var sx = g.sx, sy = g.sy, dz = g.dz, sh = g.sh, nx = g.nx, ny = g.ny, nz = g.nz, cr = g.cr, cg = g.cg, cb = g.cb;
    var sp = Math.sin(psi), cp = Math.cos(psi);
    var M = g.M;
    for (var i = 0; i < nV; i++) {
      var x = pos[i * 3], y = pos[i * 3 + 1], z = pos[i * 3 + 2];
      var ix = nrm[i * 3], iy = nrm[i * 3 + 1], iz = nrm[i * 3 + 2];
      var ox = 0, oy = 0, oz = 0, onx = 0, ony = 0, onz = 0;
      for (var kk = 0; kk < 4; kk++) {
        var w = wgt[i * 4 + kk];
        if (w <= 0) continue;
        var m = M[jnt[i * 4 + kk]];
        ox += w * (m[0] * x + m[1] * y + m[2] * z + m[3]);
        oy += w * (m[4] * x + m[5] * y + m[6] * z + m[7]);
        oz += w * (m[8] * x + m[9] * y + m[10] * z + m[11]);
        onx += w * (m[0] * ix + m[1] * iy + m[2] * iz);
        ony += w * (m[4] * ix + m[5] * iy + m[6] * iz);
        onz += w * (m[8] * ix + m[9] * iy + m[10] * iz);
      }
      var wx = ox * sp + oz * cp;
      var wz = ox * cp - oz * sp;
      sx[i] = p.x + wx * S;
      sy[i] = p.y + (wz * SE - oy * CE) * S;
      dz[i] = wz;
      var wnx = onx * sp + onz * cp;
      var wnz = onx * cp - onz * sp;
      var wny = ony;
      var ll = Math.hypot(wnx, wny, wnz) || 1;
      nz[i] = wnz / ll;
      sh[i] = (wnx * LX + wny * LY + wnz * LZ) / ll;
      var a2x = wnx, a2y = wnz * SE - wny * CE, l2 = Math.hypot(a2x, a2y) || 1;
      nx[i] = a2x / l2; ny[i] = a2y / l2;
    }
    // ---- 眼睛可见性：只画朝向相机的那只眼，避免远侧眼置顶穿透 ----
    var eyeVis = [true, true];
    var hidx = g.bi['head'];
    if (hidx !== undefined && g.eyeN[0] + g.eyeN[1] > 0) {
      var HM = g.M[hidx], eX0 = [], eZ0 = [];
      for (var s3 = 0; s3 < 2; s3++) {
        var ep = g.eyeAvg[s3];
        eX0[s3] = HM[0] * ep[0] + HM[1] * ep[1] + HM[2] * ep[2] + HM[3];
        eZ0[s3] = HM[8] * ep[0] + HM[9] * ep[1] + HM[10] * ep[2] + HM[11];
      }
      var emx = (eX0[0] + eX0[1]) * 0.5, emz = (eZ0[0] + eZ0[1]) * 0.5;
      for (var s4 = 0; s4 < 2; s4++) eyeVis[s4] = ((eX0[s4] - emx) * cp - (eZ0[s4] - emz) * sp) > -1.2;
    }
    // ---- 可见三角形按色分组（同色可合并，无需逐三角形排序） ----
    var idx = g.idx, nTri = g.nTri, grp = g.grp, bk = g.bk;
    for (var bi2 = 0; bi2 < 5; bi2++) bk[bi2].length = 0;
    for (var t = 0; t < nTri; t++) {
      var ta = idx[t * 3], tb = idx[t * 3 + 1], tc = idx[t * 3 + 2];
      if (nz[ta] + nz[tb] + nz[tc] <= 0.02 || (g.wingTri[t] && cur.wing < 0.35)) continue;
      var tg2 = grp[t];
      if (tg2 === 0) tg2 = (sh[ta] + sh[tb] + sh[tc] > 0.24) ? 4 : 0;
      if ((tg2 === 2 || tg2 === 3) && g.eyeSide[t] && !eyeVis[g.eyeSide[t] - 1]) continue;
      bk[tg2].push(t);
    }
    // ---- 阴影 ----
    ctx.save();
    ctx.fillStyle = 'rgba(40,36,30,0.13)';
    ctx.beginPath();
    ctx.ellipse(p.x, p.y + 1.5 * S, 24 * S, 5.2 * S, 0, 0, TAU);
    ctx.fill();
    ctx.restore();
    // ---- 描边（整体外扩 1.7px） ----
    var OW = 1.7;
    ctx.beginPath();
    for (var bi3 = 0; bi3 < 5; bi3++) {
      var arr0 = bk[bi3];
      for (var q2 = 0; q2 < arr0.length; q2++) {
        var t2 = arr0[q2];
        var e0 = idx[t2 * 3], e1 = idx[t2 * 3 + 1], e2 = idx[t2 * 3 + 2];
        ctx.moveTo(sx[e0] + nx[e0] * OW, sy[e0] + ny[e0] * OW);
        ctx.lineTo(sx[e1] + nx[e1] * OW, sy[e1] + ny[e1] * OW);
        ctx.lineTo(sx[e2] + nx[e2] * OW, sy[e2] + ny[e2] * OW);
        ctx.closePath();
      }
    }
    ctx.fillStyle = 'rgb(96,90,82)';
    ctx.fill();
    // ---- 色块填充：橙(腿喙) → 暗白 → 亮白 → 黑眼 → 眼睛高光 ----
    var ORDER = [1, 0, 4, 2, 3];
    var COLS = [[233, 228, 218], [242, 122, 51], [28, 28, 32], [247, 247, 247], [249, 246, 238]];
    ctx.lineWidth = 0.8;
    ctx.lineJoin = 'round';
    for (var oi2 = 0; oi2 < 5; oi2++) {
      var gi2 = ORDER[oi2], arr1 = bk[gi2];
      if (!arr1.length) continue;
      var cc = COLS[gi2];
      var fill = 'rgb(' + cc[0] + ',' + cc[1] + ',' + cc[2] + ')';
      ctx.beginPath();
      for (var q3 = 0; q3 < arr1.length; q3++) {
        var t3 = arr1[q3];
        var f0 = idx[t3 * 3], f1 = idx[t3 * 3 + 1], f2 = idx[t3 * 3 + 2];
        ctx.moveTo(sx[f0], sy[f0]);
        ctx.lineTo(sx[f1], sy[f1]);
        ctx.lineTo(sx[f2], sy[f2]);
        ctx.closePath();
      }
      ctx.fillStyle = fill; ctx.strokeStyle = fill;
      ctx.fill(); ctx.stroke();
    }
    // ---- 睡觉 zzz ----
    if (zzz > 0.05) {
      ctx.save();
      ctx.font = '900 20px "Segoe UI", Arial, sans-serif';
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      for (var zi = 0; zi < 3; zi++) {
        var qq = (clock * 0.34 + zi / 3) % 1;
        var al = zzz * clamp(qq * 4, 0, 1) * clamp((1 - qq) * 2.4, 0, 1);
        if (al < 0.04) continue;
        var zx = p.x + 6 * S + zi * 8 + qq * 14, zy = p.y - 46 * S - zi * 6 - qq * 30 * S;
        ctx.globalAlpha = al;
        ctx.lineWidth = 4; ctx.strokeStyle = '#F6F6F3'; ctx.strokeText('z', zx, zy);
        ctx.fillStyle = '#8B8985'; ctx.fillText('z', zx, zy);
      }
      ctx.restore();
      ctx.globalAlpha = 1;
    }
  }
  function eLerpNum(c, t, k) { return c + (t - c) * k; }
  var KEYS = ['root', 'hip', 'spine', 'neck1', 'neck2', 'neck3', 'head', 'beakUp', 'beakLow', 'wingL', 'wingR', 'tail', 'thighL', 'shankL', 'footL', 'thighR', 'shankR', 'footR'];
  window.GooseRig = {
    draw: draw,
    active: false,
    _dbg: function () { return { state: lastState, cur: cur, gait: gait, psi: psi, verts: G ? G.nV : 0, tris: G ? G.nTri : 0 }; },
    _reset: function () { cur = null; psi = null; lastX = null; lastY = null; gait = 0; clock = 0; zzz = 0; }
  };
})();