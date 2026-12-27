// BipRig —— 通用两足 3D 生物渲染引擎（CatRig 式：椭球链 → 屏幕高度场光栅化 → 统一轮廓 → 贴纸描边 / 整体毛色 / 折痕明暗）
// 用法：var rig = BipRig.create({ 物种参数 def }); rig.draw(ctx, p, dt)；动作由 p.state 驱动
(function () {
  'use strict';
  var TAU = Math.PI * 2;
  var ELEV = 22 * Math.PI / 180, SB = Math.sin(ELEV), CB = Math.cos(ELEV);
  var EMPTY = -1e9;
  function clamp(v, a, b) { return v < a ? a : v > b ? b : v; }
  function eLerp(c, t, r, dt) { return c + (t - c) * (1 - Math.exp(-r * dt)); }
  function mix(a, b, t) { return a + (b - a) * t; }
  function smooth(e0, e1, x) { var t = clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); }
  function cross(a, b) { return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]; }
  function norm(v) { var l = Math.sqrt(v[0]*v[0]+v[1]*v[1]+v[2]*v[2]) || 1; return [v[0]/l, v[1]/l, v[2]/l]; }
  function vadd(a, b, s) { s = s == null ? 1 : s; return [a[0] + b[0] * s, a[1] + b[1] * s, a[2] + b[2] * s]; }
  function vscale(a, s) { return [a[0] * s, a[1] * s, a[2] * s]; }
  function bez2(p0, p1, p2, t) {
    var u = 1 - t;
    return [u * u * p0[0] + 2 * u * t * p1[0] + t * t * p2[0],
            u * u * p0[1] + 2 * u * t * p1[1] + t * t * p2[1],
            u * u * p0[2] + 2 * u * t * p1[2] + t * t * p2[2]];
  }
  function rotX(v, a) { var c = Math.cos(a), s = Math.sin(a); return [v[0], v[1] * c - v[2] * s, v[1] * s + v[2] * c]; }
  function rotY(v, a) { var c = Math.cos(a), s = Math.sin(a); return [v[0] * c + v[2] * s, v[1], -v[0] * s + v[2] * c]; }
  function rotZ(v, a) { var c = Math.cos(a), s = Math.sin(a); return [v[0] * c - v[1] * s, v[0] * s + v[1] * c, v[2]]; }
  function makeProj(yaw) {
    var cy = Math.cos(yaw), sy = Math.sin(yaw);
    return {
      cy: cy, sy: sy,
      vec: function (v) {
        var x1 = v[0] * cy + v[2] * sy;
        var z1 = -v[0] * sy + v[2] * cy;
        return [x1, z1 * SB - v[1] * CB, z1 * CB + v[1] * SB];
      },
      pt: function (p) { return this.vec(p); }
    };
  }
  // 椭球投影轮廓（支撑函数采样）—— 仍用于眼睛等小细节
  function ellPath(ctx, P, c, axes, r, n) {
    var cs = P.pt(c), cols = [];
    for (var j = 0; j < 3; j++) cols.push(P.vec(vscale(axes[j], r[j])));
    var qxx = 0, qxy = 0, qyy = 0;
    for (var k = 0; k < 3; k++) { qxx += cols[k][0] * cols[k][0]; qxy += cols[k][0] * cols[k][1]; qyy += cols[k][1] * cols[k][1]; }
    n = n || 16;
    ctx.beginPath();
    for (var i = 0; i < n; i++) {
      var a = i / n * TAU, nx = Math.cos(a), ny = Math.sin(a);
      var h = Math.sqrt(Math.max(0, qxx * nx * nx + 2 * qxy * nx * ny + qyy * ny * ny));
      var x = cs[0] + nx * h, y = cs[1] + ny * h;
      if (i) ctx.lineTo(x, y); else ctx.moveTo(x, y);
    }
    ctx.closePath();
    return cs;
  }
  // ---- CatRig 式高度场光栅化工具 ----
  function inList(list, grp) { return !list || list.indexOf(grp) >= 0; }
  function rasterQ(qs, sel, excl, fld, GX) {
    var x0 = GX.x0, y0 = GX.y0, u = GX.u, nx = GX.nx, ny = GX.ny;
    for (var qi = 0; qi < qs.length; qi++) {
      var q = qs[qi];
      if (!inList(sel, q.grp) || (excl && inList(excl, q.grp))) continue;
      var i0 = Math.floor((q.cx - q.rad - x0) / u), i1 = Math.ceil((q.cx + q.rad - x0) / u);
      var j0 = Math.floor((q.cy - q.rad - y0) / u), j1 = Math.ceil((q.cy + q.rad - y0) / u);
      if (i0 < 0) i0 = 0; if (j0 < 0) j0 = 0; if (i1 > nx - 1) i1 = nx - 1; if (j1 > ny - 1) j1 = ny - 1;
      for (var j = j0; j <= j1; j++) {
        var uy = y0 + j * u - q.cy;
        for (var i = i0; i <= i1; i++) {
          var ux = x0 + i * u - q.cx;
          var qv = q.inv00 * ux * ux + 2 * q.inv01 * ux * uy + q.inv11 * uy * uy;
          if (qv >= 1) continue;
          var k = j * nx + i, s = 1 - Math.sqrt(qv);
          if (s > fld.g[k]) fld.g[k] = s;
          var dep = q.cz + q.gx * ux + q.gy * uy + Math.sqrt((1 - qv) * q.res2);
          if (dep > fld.d[k]) fld.d[k] = dep;
        }
      }
    }
  }
  function makeContours(fld, GX, level) {
    var g = fld.g, nx = GX.nx, ny = GX.ny, x0 = GX.x0, y0 = GX.y0, u = GX.u;
    var segs = [], adj = {};
    function add(a, b) {
      var ord = segs.length >> 1; segs.push(a, b);
      (adj[a] = adj[a] || []).push(ord); (adj[b] = adj[b] || []).push(ord);
    }
    for (var j = 0; j < ny - 1; j++) {
      for (var i = 0; i < nx - 1; i++) {
        var v0 = g[j * nx + i], v1 = g[j * nx + i + 1], v2 = g[(j + 1) * nx + i + 1], v3 = g[(j + 1) * nx + i];
        var id = (v0 > level ? 1 : 0) | (v1 > level ? 2 : 0) | (v2 > level ? 4 : 0) | (v3 > level ? 8 : 0);
        if (!id || id === 15) continue;
        var e0 = (j * nx + i) * 2, e1 = (j * nx + i + 1) * 2 + 1, e2 = ((j + 1) * nx + i) * 2, e3 = (j * nx + i) * 2 + 1;
        switch (id) {
          case 1: add(e3, e0); break;
          case 2: add(e0, e1); break;
          case 3: add(e3, e1); break;
          case 4: add(e1, e2); break;
          case 5: add(e3, e0); add(e1, e2); break;
          case 6: add(e0, e2); break;
          case 7: add(e3, e2); break;
          case 8: add(e2, e3); break;
          case 9: add(e0, e2); break;
          case 10: add(e0, e1); add(e2, e3); break;
          case 11: add(e1, e2); break;
          case 12: add(e1, e3); break;
          case 13: add(e0, e1); break;
          case 14: add(e0, e3); break;
        }
      }
    }
    function ptOf(e) {
      var cell = e >> 1, ci = cell % nx, cj = (cell - ci) / nx;
      if ((e & 1) === 0) {
        var a = g[cj * nx + ci], b = g[cj * nx + ci + 1];
        var f = clamp((level - a) / ((b - a) || 1e-12), 0, 1);
        return [x0 + (ci + f) * u, y0 + cj * u];
      }
      var a2 = g[cj * nx + ci], b2 = g[(cj + 1) * nx + ci];
      var f2 = clamp((level - a2) / ((b2 - a2) || 1e-12), 0, 1);
      return [x0 + ci * u, y0 + (cj + f2) * u];
    }
    var nseg = segs.length >> 1, used = new Uint8Array(nseg), loops = [];
    for (var s0 = 0; s0 < nseg; s0++) {
      if (used[s0]) continue;
      var startEdge = segs[s0 * 2], entry = startEdge, cur = s0, loop = [], closed = false;
      while (cur >= 0 && !used[cur]) {
        used[cur] = 1;
        var a3 = segs[cur * 2], b3 = segs[cur * 2 + 1];
        var exit = (entry === a3) ? b3 : a3;
        loop.push(ptOf(entry));
        entry = exit;
        if (entry === startEdge) { closed = true; break; }
        var cand = adj[entry], nxt = -1;
        if (cand) for (var ci2 = 0; ci2 < cand.length; ci2++) if (!used[cand[ci2]]) { nxt = cand[ci2]; break; }
        if (nxt < 0) break;
        cur = nxt;
      }
      if (closed && loop.length >= 3) loops.push(loop);
    }
    return loops;
  }
  function traceLoops(ctx, loops) {
    for (var li = 0; li < loops.length; li++) {
      var lp = loops[li], n = lp.length;
      ctx.moveTo((lp[n - 1][0] + lp[0][0]) * 0.5, (lp[n - 1][1] + lp[0][1]) * 0.5);
      for (var i = 0; i < n; i++) {
        var b = lp[(i + 1) % n];
        ctx.quadraticCurveTo(lp[i][0], lp[i][1], (lp[i][0] + b[0]) * 0.5, (lp[i][1] + b[1]) * 0.5);
      }
      ctx.closePath();
    }
  }
  function sampleArr(fld, GX, x, y, useD) {
    var fx = (x - GX.x0) / GX.u, fy = (y - GX.y0) / GX.u;
    var i = Math.floor(fx), j = Math.floor(fy), nx = GX.nx;
    if (i < 0 || j < 0 || i >= nx - 1 || j >= GX.ny - 1) return EMPTY;
    var a = useD ? fld.d : fld.g, k = j * nx + i;
    if (useD) {
      var m = a[k]; if (a[k + 1] > m) m = a[k + 1]; if (a[k + nx] > m) m = a[k + nx]; if (a[k + nx + 1] > m) m = a[k + nx + 1];
      return m;
    }
    var tx = fx - i, ty = fy - j;
    return (a[k] * (1 - tx) + a[k + 1] * tx) * (1 - ty) + (a[k + nx] * (1 - tx) + a[k + nx + 1] * tx) * ty;
  }
  var ID = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
  var FLAP_STATES = { pawLeft: 1, pawRight: 1, pawBoth: 1, spinFall: 1, purr360: 1, roll: 1 };
  var HONK_STATES = { pawLeft: 1, pawRight: 1, pawBoth: 1 };

  function create(def) {
    var C = def.colors, OUTLINE = def.outline || 4.6;
    if (!C.hi) C.hi = '#FFFFFF';
    var A = null, psi = null, lastX = null, gait = 0, prevState = 'idle', stT = 0, clock = 0, blinkT = 0, nextBlink = 2.4, chaseFar = false;
    var eggT = -1, eggSeqT = -1, rollT = -1, rollQuiet = 0, rollSpinA = 0, rollOut = 0, clickTs = [], headScr = null, chaseAmt = 0;
    var pool = [], usedPool = 0;
    function getBuf(n) {
      var b = pool[usedPool];
      if (!b || b.g.length < n) { b = { g: new Float32Array(n), d: new Float32Array(n) }; pool[usedPool] = b; }
      usedPool++;
      b.g.fill(EMPTY, 0, n); b.d.fill(EMPTY, 0, n);
      return b;
    }
    function resetAnim() {
      A = { drop: 0, neckY: def.head.y, neckZ: def.head.z, headPitch: 0, wing: 0, lean: 0, eyeOpen: 1, neckCurve: 0, open: 0 };
      psi = null; lastX = null; gait = 0; clock = 0; stT = 0; prevState = 'idle'; chaseFar = false;
      eggT = -1; eggSeqT = -1; rollT = -1; rollQuiet = 0; rollSpinA = 0; rollOut = 0; clickTs.length = 0; headScr = null; chaseAmt = 0;
    }
    function draw(ctx, p, dt) {
      if (!p) return;
      dt = clamp(+dt || 0.016, 0.001, 0.05);
      clock += dt;
      if (!A) resetAnim();
      var st = p.state || 'idle';
      if (st !== prevState) { prevState = st; stT = 0; } else stT += dt;
      var S = (p.scale || 1);
      var vx = lastX === null ? 0 : (p.x - lastX);
      lastX = p.x;
      // 朝向
      var yawT = (p.pose && p.pose.root && typeof p.pose.root.yaw === 'number') ? p.pose.root.yaw : (vx >= 0 ? Math.PI / 2 : -Math.PI / 2);
      if (window.__gooseForceYaw != null) yawT = window.__gooseForceYaw;
      if (eggSeqT >= 2.0) yawT = Math.PI / 2; // 彩蛋转圈后固定头朝右、屁股朝左
      if (psi === null) psi = yawT;
      var dyaw = yawT - psi; while (dyaw > Math.PI) dyaw -= TAU; while (dyaw < -Math.PI) dyaw += TAU;
      psi += dyaw * (1 - Math.exp(-8 * dt));

      // 彩蛋序列：0–2 朝屏幕中心方向慢跑（桌面控制移动）；2.0–4.2 慢吞吞转一圈；4.4–5.05 / 5.25–5.9 抬头叫两声；6.0 起蹲下下蛋，蛋从屁股向左滚出；~11.1s 结束
      var seqHonkF = -1, seqSpinA = 0, fleeing = false;
      if (eggSeqT >= 0) {
        var seqPrev = eggSeqT;
        eggSeqT += dt;
        if (seqPrev < 6.0 && eggSeqT >= 6.0) eggT = 0;
        if (eggSeqT > 11.1) eggSeqT = -1;
      }
      if (eggSeqT >= 0) {
        fleeing = eggSeqT < 2.0;
        if (eggSeqT >= 2.0 && eggSeqT < 4.2) seqSpinA = smooth(0, 1, (eggSeqT - 2.0) / 2.2) * TAU;
        var ha = eggSeqT - 4.4, hb = eggSeqT - 5.25;
        if (ha >= 0 && ha < 0.65) seqHonkF = ha / 0.65;
        else if (hb >= 0 && hb < 0.65) seqHonkF = hb / 0.65;
      }
      var fleeMoving = fleeing && Math.abs(vx) > 0.12;

      // 滚轮（参考猫猫滚轮）：缩成球形毛绒团后持续滚；连续滚轮时一直保持球状滚下去，
      // 停手超过 0.38s 并滚完当前整圈后才展开回鹅。
      var rollAct = rollT >= 0, rollCurl = 0, rollSpin = 0;
      if (rollAct) {
        rollT += dt; rollQuiet += dt;
        var curlIn = smooth(0, 0.14, rollT);
        if (rollQuiet >= 0.38 && rollSpinA >= TAU - 1e-3) rollOut += dt / 0.24;
        else rollOut = 0;
        var curlOut = smooth(0, 1, rollOut);
        rollCurl = curlIn * (1 - curlOut);
        if (rollOut >= 1) {
          rollT = -1; rollQuiet = 0; rollSpinA = 0; rollOut = 0; rollAct = false; rollCurl = 0;
        } else {
          rollSpinA += dt * (TAU / 0.62) * smooth(0, 0.10, rollT) * (1 - curlOut);
          rollSpin = rollSpinA;
        }
      }

      // ---- 状态目标 ----
      var seqAction = eggSeqT >= 2.0;
      var moving = !seqAction && !rollAct && (st === 'walk' || st === 'run' || fleeMoving);
      // 两档追指针：指针近（走/小跑）不伸脖子；拉远（>330px 才伸长脖子追，回到 <250px 恢复）
      var pd = (p.hotspot && isFinite(p.hotspot.x) && isFinite(p.hotspot.y)) ? Math.hypot(p.hotspot.x - p.x, p.hotspot.y - p.y) : 0;
      if (p.chase) chaseFar = true;
      else if (!moving) chaseFar = false;
      else if (pd > 330) chaseFar = true;
      else if (pd < 250) chaseFar = false;
      if (window.__gooseForceChase) chaseFar = true;
      var chase = !fleeing && (!!p.chase || chaseFar);
      var chaseRun = chase && def.loft;
      var sitLike = st === 'sit' || st === 'lieDown' || st === 'sleep';
      var idleDef = def.states.idle || {};
      var stDef = (seqAction || rollAct) ? idleDef : (def.states[st] || idleDef);
      if (FLAP_STATES[st]) stDef = Object.assign({}, stDef, { wing: 1 });
      if (chase) stDef = Object.assign({}, def.states.run || stDef, { neckY: 134, neckZ: 42, pitch: -0.64, curve: 0.25, drop: 8, wing: 0 });
      var tDrop = stDef.drop || 0;
      var tNeckY = stDef.neckY != null ? stDef.neckY : def.head.y;
      var tNeckZ = stDef.neckZ != null ? stDef.neckZ : def.head.z;
      var tPitch = stDef.pitch || 0;
      var tWing = stDef.wing || 0;
      if (def.loft) tWing = 0; // 放样鹅（翻翻鹅）无翅膀动作
      var tCurve = stDef.curve || 0;
      var tOpen = 0;
      if (st === 'meow') tOpen = clamp(Math.sin(clamp(stT / (def.meowDur || 0.75), 0, 1) * Math.PI) * 1.5, 0, 1);
      else if (st === 'stretch') tOpen = 0.55;
      if (chase && def.loft) tOpen = Math.max(tOpen, 0.45);
      if (def.loft && HONK_STATES[st]) {
        var hk = Math.sin(clamp(stT / 0.55, 0, 1) * Math.PI);
        tOpen = clamp(hk * 1.6, 0, 1);
        tNeckY = (def.head.y || 137.5) + 8;
        tNeckZ = (def.head.z || 29.5) + 4;
        tPitch = -0.22;
      }
      if (seqHonkF >= 0 && def.loft) {
        tOpen = clamp(Math.sin(seqHonkF * Math.PI) * 1.6, 0, 1);
        tNeckY = (def.head.y || 137.5) + 8;
        tNeckZ = (def.head.z || 29.5) + 4;
        tPitch = -0.22;
      }
      if (rollAct && def.loft) {
        // 滚轮：缩成圆球——脖子折叠、头埋进胸口下方、身体蹲低，腿在绘制里收进肚子
        tDrop = 18 * rollCurl;
        tNeckY = mix(def.head.y, 64, rollCurl);
        tNeckZ = mix(def.head.z, 50, rollCurl);
        tPitch = 0.52 * rollCurl;
        tCurve = 0.9 * rollCurl;
        tOpen = 0;
      }
      A.drop = eLerp(A.drop, tDrop, 7, dt);
      A.neckY = eLerp(A.neckY, tNeckY, 7, dt);
      A.neckZ = eLerp(A.neckZ, tNeckZ, 7, dt);
      A.headPitch = eLerp(A.headPitch, tPitch, 7, dt);
      A.wing = eLerp(A.wing, tWing, 8, dt);
      A.neckCurve = eLerp(A.neckCurve, tCurve, 6, dt);
      A.open = eLerp(A.open, tOpen, 14, dt);
      chaseAmt = eLerp(chaseAmt, chaseRun ? 1 : 0, 7, dt);
      if (eggT >= 0) { eggT += dt; if (eggT > 5.05) eggT = -1; }
      // 步态
      var flapStep = !!(FLAP_STATES[st] && !HONK_STATES[st] && st !== 'spinFall' && st !== 'roll' && st !== 'purr360');
      var stepping = moving || flapStep || st === 'meow';
      if (rollAct) stepping = false;
      var runLike = st === 'run' || fleeMoving;
      var g = def.gait;
      var stepRate = (runLike ? g.run.rate : g.walk.rate) * (chaseRun ? 1.15 : 1);
      var stride = (runLike ? g.run.stride : g.walk.stride) * (chaseRun ? 1.25 : 1);
      var lift = (runLike ? g.run.lift : g.walk.lift) * (chaseRun ? 1.08 : 1);
      stepping = stepping || fleeMoving;
      if (stepping) gait += dt * stepRate; else gait += dt * 0.2;
      var gp = gait * TAU;
      var bob = 0, hop = 0;
      if (st === 'walk' && !fleeMoving) bob = 1.6 * Math.cos(gp * 2);
      else if (runLike) { bob = 2.8 * Math.cos(gp * 2); hop = Math.max(0, Math.sin(gp)) * 3.5; }
      else if (FLAP_STATES[st] && !HONK_STATES[st]) hop = Math.abs(Math.sin(clock * 9)) * 5;
      else bob = 0.9 * Math.sin(clock * 1.7);
      if (seqAction || rollAct) { bob = 0; hop = 0; }
      // 眨眼
      nextBlink -= dt;
      if (nextBlink <= 0) { blinkT = 0.13; nextBlink = 2.2 + Math.random() * 2.2; }
      if (blinkT > 0) blinkT -= dt;
      var eyeT = (st === 'sleep' || blinkT > 0) ? 0 : 1;
      A.eyeOpen = eLerp(A.eyeOpen, eyeT, 24, dt);
      if (def.loft) {
        drawLoft(ctx, p, S, psi + seqSpinA, A, { st: st, stT: stT, moving: moving, stepping: stepping, sitLike: sitLike, gp: gp, bob: bob, hop: hop, stride: stride, lift: lift, seqHonk: seqHonkF >= 0, rollA: rollSpin, rollCurl: rollCurl, chaseRun: chaseRun, chaseAmt: chaseAmt }, clock);
        return;
      }

      var P = makeProj(psi);
      var bodyY = def.bodyY - A.drop + hop + bob * 0.5;
      var headY = A.neckY - A.drop + bob + hop;
      var headZ = A.neckZ;
      if (moving) {
        var amp = st === 'run' ? 7 : 4.5;
        headZ += amp * Math.sin(gp + 0.6);
        headY += 2.0 * Math.sin(gp * 2 + 0.3);
      }
      var lean = A.neckCurve;

      ctx.save();
      ctx.translate(p.x, p.y);
      ctx.scale(S, S);
      ctx.lineJoin = 'round'; ctx.lineCap = 'round';

      // 地面阴影
      ctx.fillStyle = C.shadow;
      ctx.beginPath();
      ctx.ellipse(0, -1, def.shadow[0], def.shadow[1], 0, 0, TAU);
      ctx.fill();

      // ---- 组装椭球（世界坐标）----
      var EL = [];
      function addEll(c, axes, r, grp, col) { EL.push({ c: c, axes: axes, r: r, grp: grp, col: col || C.fur }); }
      // 身体
      for (var bi = 0; bi < def.body.length; bi++) {
        var bp = def.body[bi];
        var ax = bp.rot ? [rotX([1, 0, 0], bp.rot), rotX([0, 1, 0], bp.rot), rotX([0, 0, 1], bp.rot)] : ID;
        addEll([bp.c[0], bodyY + bp.c[1], bp.c[2]], ax, bp.r, 'body', bp.color || C.fur);
      }
      // 尾
      if (def.tail) {
        var ta = def.tail.rot || 0;
        addEll([def.tail.c[0], bodyY + def.tail.c[1], def.tail.c[2]], [rotX([1, 0, 0], ta), rotX([0, 1, 0], ta), rotX([0, 0, 1], ta)], def.tail.r, 'body', def.tail.color || C.fur);
      }
      // 翅膀
      var W = def.wings;
      function wingSide(side, w) {
        if (w < 0.35) {
          var f = W.fold, ph = side * f.phi;
          addEll([side * f.c[0], bodyY + f.c[1], f.c[2]], [rotZ([1, 0, 0], ph), rotZ([0, 1, 0], ph), [0, 0, 1]], f.r, 'wing', C.fur);
        } else {
          var sh = [side * W.shoulder[0], bodyY + W.shoulder[1], W.shoulder[2]];
          var osc = Math.sin(clock * (W.fanHz || 13)) * 0.14 * w;
          for (var fi = 0; fi < W.fan.length; fi++) {
            var fe = W.fan[fi];
            var a = fe.a + osc;
            // 方向：上 + 后(-z) + 少量外侧
            var ay = norm([side * (fe.lat != null ? fe.lat : 0.28) * Math.sin(a), Math.cos(a), -Math.sin(a) * (fe.back != null ? fe.back : 0.82)]);
            var ax2 = norm(cross(ay, [0, 0, 1]));
            var az = norm(cross(ax2, ay));
            var cen = vadd(sh, ay, fe.len * 0.5);
            addEll(cen, [ax2, ay, az], [fe.t, fe.len * 0.5, fe.w], 'fan', C.wingOpen);
          }
        }
      }
      wingSide(1, A.wing); wingSide(-1, A.wing);
      // 脖子
      var N = def.neck;
      var neckBase = [0, bodyY + N.base[1], N.base[2]];
      var ctrl = [0, mix(neckBase[1], headY, 0.5) - 3 + lean * 4, mix(neckBase[2], headZ, 0.5) + lean * 5];
      var headPos = [0, headY, headZ];
      for (var ni = 0; ni <= N.seg; ni++) {
        var t = ni / N.seg;
        var pos = bez2(neckBase, ctrl, headPos, t);
        var rad = mix(N.r[0], N.r[1], Math.pow(t, 0.8));
        addEll(pos, ID, [rad, rad, rad], 'neck', C.fur);
      }
      // 头
      var HD = def.head;
      var hyaw = (p.pose && p.pose.head && p.pose.head.yaw) ? clamp(p.pose.head.yaw, -0.7, 0.7) * 0.6 : 0;
      var hpitch = A.headPitch;
      function HR(v) { return rotX(rotY(v, hyaw), hpitch); }
      var headAxes = [HR([1, 0, 0]), HR([0, 1, 0]), HR([0, 0, 1])];
      addEll(headPos, headAxes, HD.r, 'head', C.fur);
      // 喙
      var open = A.open;
      var B = def.beak;
      var beakAxes = [HR([1, 0, 0]), HR([0, 1, 0]), HR([0, 0, 1])];
      addEll(vadd(headPos, HR(B.up.c)), beakAxes, B.up.r, 'beak', C.orange);
      var jawAng = open * B.openAng;
      var jawPivot = vadd(headPos, HR(B.pivot));
      var jawC = vadd(jawPivot, HR(rotX(B.low.c, -jawAng)));
      var jr = -jawAng * 0.4;
      var jawAxes = [HR(rotX([1, 0, 0], jr)), HR(rotX([0, 1, 0], jr)), HR(rotX([0, 0, 1], jr))];
      addEll(jawC, jawAxes, B.low.r, 'beak', C.orange);
      // 眼睛（细节，不进轮廓）
      var eyeOpen = A.eyeOpen, eyePos = [];
      for (var es = -1; es <= 1; es += 2) eyePos.push(vadd(headPos, HR([es * HD.eyes.x, HD.eyes.y, HD.eyes.z])));
      // 腿脚（两足）
      var L = def.legs;
      if (!sitLike || st === 'sit') {
        for (var li = 0; li < 2; li++) {
          var lside = li ? -1 : 1;
          var ph2 = gp + (li ? Math.PI : 0);
          var lz = 0, ly = 0;
          if (moving) { lz = Math.sin(ph2) * stride; ly = Math.max(0, Math.cos(ph2)) * lift; }
          var hip = [lside * L.hipX, bodyY + L.hipY, L.hipZ];
          var foot = [lside * L.footX, L.footY + ly, L.footZ + lz];
          for (var sk = 0; sk <= 9; sk++) {
            var stt = sk / 9;
            addEll([mix(hip[0], foot[0], stt), mix(hip[1], foot[1], stt), mix(hip[2], foot[2], stt)], ID, [L.r, L.r, L.r], 'leg', C.orange);
          }
          addEll([foot[0], L.footPaw[1] + ly, foot[2] + L.footPaw[3]],
            [rotY([1, 0, 0], lside * (L.footYaw || 0)), [0, 1, 0], rotY([0, 0, 1], lside * (L.footYaw || 0))],
            [L.footPaw[0], L.footPaw[1], L.footPaw[2]], 'leg', C.orange);
        }
      }

      // ---- 投影为屏幕二次曲面 ----
      var G = S * (window.devicePixelRatio || 1);
      var QEL = [], minX = 1e9, maxX = -1e9, minY = 1e9, maxY = -1e9;
      for (var q0 = 0; q0 < EL.length; q0++) {
        var e0 = EL[q0], axes0 = e0.axes, r0 = e0.r;
        var cs = P.pt(e0.c);
        var qxx = 0, qxy = 0, qyy = 0, sx = 0, sy = 0, dd = 0;
        for (var ai = 0; ai < 3; ai++) {
          var av = axes0[ai], rr = r0[ai] || 0;
          var bv = P.vec([av[0] * rr, av[1] * rr, av[2] * rr]);
          qxx += bv[0] * bv[0]; qxy += bv[0] * bv[1]; qyy += bv[1] * bv[1];
          sx += bv[2] * bv[0]; sy += bv[2] * bv[1]; dd += bv[2] * bv[2];
        }
        var det = qxx * qyy - qxy * qxy;
        if (det < 1e-6) continue;
        var inv00 = qyy / det, inv01 = -qxy / det, inv11 = qxx / det;
        var ggx = inv00 * sx + inv01 * sy, ggy = inv01 * sx + inv11 * sy;
        var res2 = dd - (sx * ggx + sy * ggy); if (res2 < 0) res2 = 0;
        var lam = (qxx + qyy) * 0.5, del = Math.sqrt(((qxx - qyy) * 0.5) * ((qxx - qyy) * 0.5) + qxy * qxy);
        var rad = Math.sqrt(lam + del);
        QEL.push({ cx: cs[0], cy: cs[1], cz: cs[2], inv00: inv00, inv01: inv01, inv11: inv11, gx: ggx, gy: ggy, res2: res2, rad: rad, grp: e0.grp });
        if (cs[0] - rad < minX) minX = cs[0] - rad; if (cs[0] + rad > maxX) maxX = cs[0] + rad;
        if (cs[1] - rad < minY) minY = cs[1] - rad; if (cs[1] + rad > maxY) maxY = cs[1] + rad;
      }

      // ---- 高度场光栅化（CatRig 式统一轮廓）----
      usedPool = 0;
      var uu = clamp(2.2 / G, 0.85, 1.2);
      var pd = OUTLINE + 2.5;
      var GX = { x0: Math.floor((minX - pd) / uu) * uu, y0: Math.floor((minY - pd) / uu) * uu, u: uu, nx: 0, ny: 0 };
      GX.nx = Math.ceil((maxX + pd - GX.x0) / uu) + 2;
      GX.ny = Math.ceil((maxY + pd - GX.y0) / uu) + 2;
      var nn = GX.nx * GX.ny;
      function fldOf(sel, excl) { var f = getBuf(nn); rasterQ(QEL, sel, excl, f, GX); return f; }
      function rim(sel, color, wMax) {
        var fG = fldOf(sel, null);
        var fO = fldOf(null, sel);
        var loops = makeContours(fG, GX, 0);
        ctx.fillStyle = color;
        for (var rl = 0; rl < loops.length; rl++) {
          var lp = loops[rl], n = lp.length;
          if (n > 6) {
            for (var sm = 0; sm < 3; sm++) {
              var nlp = new Array(n);
              for (var si = 0; si < n; si++) {
                var a0 = lp[(si - 1 + n) % n], a1 = lp[si], a2 = lp[(si + 1) % n];
                nlp[si] = [(a0[0] + 2 * a1[0] + a2[0]) * 0.25, (a0[1] + 2 * a1[1] + a2[1]) * 0.25];
              }
              lp = nlp;
            }
          }
          var Ts = new Float32Array(n), Nx = new Float32Array(n), Ny = new Float32Array(n), any = false;
          for (var pi = 0; pi < n; pi++) {
            var px = lp[pi][0], py = lp[pi][1];
            var dO = sampleArr(fO, GX, px, py, true);
            if (dO <= EMPTY * 0.5) continue;
            var gx = sampleArr(fG, GX, px + uu * 0.8, py, false) - sampleArr(fG, GX, px - uu * 0.8, py, false);
            var gy = sampleArr(fG, GX, px, py + uu * 0.8, false) - sampleArr(fG, GX, px, py - uu * 0.8, false);
            var gl = Math.sqrt(gx * gx + gy * gy) || 1; gx /= gl; gy /= gl;
            Nx[pi] = gx; Ny[pi] = gy;
            var dS = sampleArr(fG, GX, px + gx * uu * 0.9, py + gy * uu * 0.9, true);
            var tv = smooth(0.6, 3.6, dS - dO);
            if (tv > 0.02) { Ts[pi] = tv; any = true; }
          }
          if (!any) continue;
          for (var pass = 0; pass < 2; pass++) {
            var tmp = new Float32Array(n);
            for (var pj = 0; pj < n; pj++) tmp[pj] = (Ts[(pj - 1 + n) % n] + 2 * Ts[pj] + Ts[(pj + 1) % n]) * 0.25;
            Ts = tmp;
          }
          var i3 = 0;
          while (i3 < n) {
            if (Ts[i3] <= 0.04) { i3++; continue; }
            var j3 = i3; while (j3 < n && Ts[j3] > 0.04) j3++;
            ctx.beginPath();
            for (var k3 = i3; k3 < j3; k3++) { if (k3 === i3) ctx.moveTo(lp[k3][0], lp[k3][1]); else ctx.lineTo(lp[k3][0], lp[k3][1]); }
            for (var k4 = j3 - 1; k4 >= i3; k4--) { var w4 = Ts[k4] * wMax; ctx.lineTo(lp[k4][0] + Nx[k4] * w4, lp[k4][1] + Ny[k4] * w4); }
            ctx.closePath(); ctx.fill();
            i3 = j3;
          }
        }
      }

      var fAll = fldOf(null, null);
      var loopsAll = makeContours(fAll, GX, 0);
      // 1) 贴纸外框（统一轮廓）
      ctx.strokeStyle = C.sticker; ctx.fillStyle = C.sticker; ctx.lineWidth = OUTLINE;
      ctx.beginPath(); traceLoops(ctx, loopsAll); ctx.fill(); ctx.stroke();
      // 2) 腿脚（橘）
      var lLeg = makeContours(fldOf(['leg'], null), GX, 0);
      if (lLeg.length) { ctx.beginPath(); traceLoops(ctx, lLeg); ctx.fillStyle = C.orange; ctx.fill(); }
      // 3) 奶白主体
      var lCream = makeContours(fldOf(['body', 'neck', 'head', 'wing'], null), GX, 0);
      if (lCream.length) { ctx.beginPath(); traceLoops(ctx, lCream); ctx.fillStyle = C.fur; ctx.fill(); }
      // 4) 展开的飞羽
      var lFan = makeContours(fldOf(['fan'], null), GX, 0);
      if (lFan.length) { ctx.beginPath(); traceLoops(ctx, lFan); ctx.fillStyle = C.wingOpen; ctx.fill(); }
      // 5) 喙
      var lBeak = makeContours(fldOf(['beak'], null), GX, 0);
      if (lBeak.length) { ctx.beginPath(); traceLoops(ctx, lBeak); ctx.fillStyle = C.orange; ctx.fill(); }
      // 6) 折痕明暗（部件压住后方部件处的内侧暗带 → 3D 层次）
      rim(['neck'], C.shade, 2.0);
      rim(['head'], C.shade, 2.0);
      rim(['fan'], C.shade, 1.6);

      // 翅膀折叠线（参考图的翅线）
      if (A.wing < 0.35 && def.wingLine) {
        ctx.strokeStyle = C.shade; ctx.lineWidth = def.wingLine.width || 2.0;
        var nearSide = P.pt([def.wingLine.pts[0][0], bodyY + def.wingLine.pts[0][1], def.wingLine.pts[0][2]])[2] >= P.pt([-def.wingLine.pts[0][0], bodyY + def.wingLine.pts[0][1], def.wingLine.pts[0][2]])[2] ? 1 : -1;
        for (var ws = nearSide; ws <= nearSide; ws += 2) {
          var wl = def.wingLine.pts;
          var qa = P.pt([ws * wl[0][0], bodyY + wl[0][1], wl[0][2]]);
          var qb = P.pt([ws * wl[1][0], bodyY + wl[1][1], wl[1][2]]);
          var qc = P.pt([ws * wl[2][0], bodyY + wl[2][1], wl[2][2]]);
          ctx.beginPath(); ctx.moveTo(qa[0], qa[1]); ctx.quadraticCurveTo(qb[0], qb[1], qc[0], qc[1]); ctx.stroke();
        }
      }

      // 细节（裁在整体轮廓内）：眼睛 / 高光 / 口腔 / 鼻孔
      ctx.save();
      ctx.beginPath(); traceLoops(ctx, loopsAll); ctx.clip();
      var hcz = P.pt(headPos)[2];
      for (var ei = 0; ei < eyePos.length; ei++) {
        var ec = P.pt(eyePos[ei]);
        if (ec[2] < hcz - 0.5) continue;
        ellPath(ctx, P, eyePos[ei], ID, [HD.eyes.r, Math.max(0.3, HD.eyes.r * eyeOpen), HD.eyes.r], 12);
        ctx.fillStyle = C.eye; ctx.fill();
        if (eyeOpen > 0.4) {
          ctx.fillStyle = C.hi;
          ctx.beginPath(); ctx.arc(ec[0] - 0.7, ec[1] - 0.9, HD.eyes.glint || 0.85, 0, TAU); ctx.fill();
        }
      }
      if (open > 0.05) {
        ctx.fillStyle = C.dark;
        ellPath(ctx, P, vadd(jawPivot, HR(rotX([0, -1.2, B.low.c[2] * 0.5], -jawAng))), beakAxes, [B.low.r[0] * 0.7, B.low.r[1] * 0.9, B.low.r[2] * 0.55], 10);
        ctx.fill();
      }
      ctx.fillStyle = C.deep;
      if (open > 0.05) ellPath(ctx, P, vadd(vadd(headPos, HR(B.up.c)), HR([0, 0.4, 2])), beakAxes, [2.0, 1.3, 3.0], 10);
      else ellPath(ctx, P, vadd(headPos, HR(B.nostril)), beakAxes, [1.3, 1.0, 1.2], 8);
      ctx.fill();
      ctx.restore();
      ctx.restore();

      // zzz
      if (st === 'sleep' || (st === 'lieDown' && stT > 0.6)) {
        ctx.save();
        ctx.font = '900 20px "Segoe UI", Arial, sans-serif';
        ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
        var hx = p.x + 10 * S, hy0 = p.y - (headY + 26) * S;
        for (var zi = 0; zi < 3; zi++) {
          var qz = (clock * 0.34 + zi / 3) % 1;
          var al = clamp(qz * 4, 0, 1) * clamp((1 - qz) * 2.4, 0, 1);
          if (al < 0.04) continue;
          var zx = hx + zi * 8 + qz * 16, zy = hy0 - zi * 6 - qz * 30;
          ctx.globalAlpha = al;
          ctx.lineWidth = 4; ctx.strokeStyle = '#F6F6F3'; ctx.strokeText('z', zx, zy);
          ctx.fillStyle = '#8B8985'; ctx.fillText('z', zx, zy);
        }
        ctx.restore(); ctx.globalAlpha = 1;
      }
    }
    // ================= 放样模式（翻翻鹅）：参考图逐层截面放样 + 深度场两色明暗 =================
    function drawLoft(ctx, p, S, psi, A, T, clock) {
      var LF = def.loft, C = def.colors, OUTLINE = def.outline || 4.6;
      var st = T.st, moving = T.moving, gp = T.gp;
      // 放样模型按参考图正交视拟合：本分支用 0 俯仰正交投影（与离线预览一致）
      var cyP = Math.cos(psi), syP = Math.sin(psi);
      var P = {
        cy: cyP, sy: syP,
        vec: function (v) { var x1 = v[0] * cyP + v[2] * syP, z1 = -v[0] * syP + v[2] * cyP; return [x1, -v[1], z1]; },
        pt: function (q) { return this.vec(q); }
      };
      var GS = 0.75; // 鹅整体尺寸：1 → 0.75（脚蹼锚点不动）
      ctx.save();
      ctx.translate(p.x, p.y); ctx.scale(S * GS, S * GS);
      ctx.lineJoin = 'round'; ctx.lineCap = 'round';
      if (T.rollCurl && T.rollCurl > 0.001) {
        // 滚轮：完整球形毛绒团（正圆轮廓 + 球体体积阴影 + 随球翻滚的闭眼/小喙/绒毛）
        var bc = T.rollCurl, bR = 35 * (0.58 + 0.42 * bc);
        ctx.fillStyle = C.shadow;
        ctx.beginPath(); ctx.ellipse(0, -1, 40 * (0.72 + 0.28 * bc), 11.5, 0, 0, TAU); ctx.fill();
        ctx.save();
        ctx.translate(0, -bR);
        // 贴纸白边（正圆）
        ctx.beginPath(); ctx.arc(0, 0, bR, 0, TAU);
        ctx.fillStyle = C.sticker; ctx.fill();
        ctx.lineWidth = OUTLINE; ctx.strokeStyle = C.sticker; ctx.stroke();
        var br = bR - OUTLINE * 0.42;
        ctx.save();
        ctx.beginPath(); ctx.arc(0, 0, br, 0, TAU); ctx.clip();
        var bg = ctx.createRadialGradient(-br * 0.34, -br * 0.40, br * 0.12, 0, 0, br * 1.18);
        bg.addColorStop(0, '#FDFCFA'); bg.addColorStop(0.55, C.fur); bg.addColorStop(1, C.shade);
        ctx.fillStyle = bg; ctx.fillRect(-br, -br, br * 2, br * 2);
        // 随球一起翻滚的部分：绒毛纹 + 缩进球里的闭眼和小橙喙
        ctx.save();
        ctx.rotate(T.rollA || 0);
        ctx.strokeStyle = C.shade; ctx.lineWidth = 2.1; ctx.lineCap = 'round';
        for (var ft = 0; ft < 4; ft++) {
          var fa = ft * TAU / 4 + 0.6, fr = br * 0.62;
          ctx.beginPath();
          ctx.arc(Math.cos(fa) * fr * 0.55, Math.sin(fa) * fr * 0.55, br * 0.30, fa - 1.1, fa + 0.5);
          ctx.stroke();
        }
        ctx.fillStyle = C.orange;
        ctx.beginPath(); ctx.ellipse(br * 0.30, -br * 0.02, br * 0.22, br * 0.14, 0.18, 0, TAU); ctx.fill();
        ctx.fillStyle = C.deep;
        ctx.beginPath(); ctx.ellipse(br * 0.40, 0.0, br * 0.07, br * 0.06, 0.18, 0, TAU); ctx.fill();
        ctx.strokeStyle = '#3B3532'; ctx.lineWidth = 1.9;
        ctx.beginPath(); ctx.arc(br * 0.12, -br * 0.28, br * 0.11, 0.15 * Math.PI, 0.85 * Math.PI); ctx.stroke();
        ctx.strokeStyle = C.shade; ctx.lineWidth = 1.8;
        ctx.beginPath(); ctx.moveTo(-br * 0.02, -br * 0.42); ctx.quadraticCurveTo(br * 0.12, -br * 0.56, br * 0.24, -br * 0.44); ctx.stroke();
        ctx.restore();
        // 固定光源的高光（不随球转，球体感更强）
        ctx.fillStyle = 'rgba(255,255,255,0.55)';
        ctx.beginPath(); ctx.ellipse(-br * 0.34, -br * 0.40, br * 0.24, br * 0.13, -0.62, 0, TAU); ctx.fill();
        ctx.restore();
        ctx.restore();
        ctx.restore(); // 外层 save
        return;
      }
      // 地面阴影
      ctx.fillStyle = C.shadow;
      ctx.beginPath(); ctx.ellipse(0, -1, def.shadow[0], def.shadow[1], 0, 0, TAU); ctx.fill();
      if (T.chaseAmt && T.chaseAmt > 0.001) {
        // 飞奔：身体下压；前倾下弯在下面用躯干几何绕髋部倾斜实现（脖子不再折叠）
        ctx.scale(1 + 0.03 * T.chaseAmt, 1 - 0.05 * T.chaseAmt);
      }
      // 追指针前倾角：躯干+脖子+头整体绕髋部（世界 YZ 平面）前倾，腿脚保持踩地
      var chaseLean = 0.46 * (T.chaseAmt || 0);
      var LPy = 26, LPz = -6, Lc = Math.cos(chaseLean), Ls = Math.sin(chaseLean);
      function leanYz(y, z) {
        if (chaseLean < 0.0005) return [y, z];
        var ry = y - LPy, rz = z - LPz;
        return [LPy + ry * Lc - rz * Ls, LPz + ry * Ls + rz * Lc];
      }
      function leanAx(v) { return chaseLean < 0.0005 ? v : rotX(v, chaseLean); }


      // 白蛋彩蛋：蹲下翘尾，蛋从屁股（画面左侧）滚出来，向左滚一段后停住，最后继续滚走淡出
      if (eggT >= 0) {
        var eDir = P.pt([0, 0, -1])[0] < 0 ? -1 : 1; // 身后方向（头朝右时为左）
        var outK = smooth(0.42, 1.80, eggT);         // 从屁股滚出 0→1
        var outE = 1 - (1 - outK) * (1 - outK);      // 缓出：越滚越慢
        var eBack = mix(38, 90, outE);
        var dropK = smooth(0.42, 0.78, eggT);        // 先从尾根高度落到地面
        var eSc = mix(0.58, 1, smooth(0.42, 0.80, eggT));
        var exitK = smooth(4.15, 5.0, eggT);         // 停留后继续向左滚走并淡出
        eBack += 75 * exitK * exitK;
        var ebx = P.pt([0, 0, -eBack])[0];
        var ey = mix(-27, -15.1, dropK);
        var rollAngle = eDir * ((eBack - 38) / 11.4);
        var eAlpha = 1 - smooth(4.55, 5.0, eggT);
        ctx.save();
        ctx.globalAlpha = eAlpha;
        if (dropK > 0.15) {
          var shK = clamp((dropK - 0.15) / 0.7, 0, 1);
          ctx.fillStyle = C.shadow;
          ctx.beginPath(); ctx.ellipse(ebx, -1.2, 11.3 * eSc * shK, 3.6 * eSc * shK, 0, 0, TAU); ctx.fill();
        }
        ctx.translate(ebx, ey);
        ctx.rotate(rollAngle + 0.04);
        ctx.scale(eSc, eSc);
        ctx.beginPath(); ctx.ellipse(0, 0, 11.4, 14.9, 0, 0, TAU);
        ctx.lineWidth = 4.2; ctx.strokeStyle = C.sticker; ctx.stroke();
        ctx.fillStyle = '#FCFBF7'; ctx.fill();
        ctx.lineWidth = 1.5; ctx.strokeStyle = '#D9D0C5'; ctx.stroke();
        ctx.save();
        ctx.beginPath(); ctx.ellipse(0, 0, 10.9, 14.3, 0, 0, TAU); ctx.clip();
        ctx.fillStyle = C.shade;
        ctx.beginPath(); ctx.ellipse(3.4, 8.4, 11.2, 8.2, -0.25, 0, TAU); ctx.fill();
        // 蛋壳刻字：沿蛋轮廓内圈排字 "@哪里有翻翻鹅"（裁在蛋形内，不超出轮廓）
        ctx.font = '700 5.4px "Microsoft YaHei", "Segoe UI", sans-serif';
        ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
        ctx.fillStyle = '#F2C6A8';
        var eggTxt = '@哪里有翻翻鹅', eca = 7.3, ecb = 10.5;
        for (var ci = 0; ci < eggTxt.length; ci++) {
          var ang = -Math.PI / 2 + ci * TAU / eggTxt.length;
          ctx.save();
          ctx.translate(eca * Math.cos(ang), ecb * Math.sin(ang));
          ctx.rotate(ang + Math.PI / 2);
          ctx.fillText(eggTxt.charAt(ci), 0, 0);
          ctx.restore();
        }
        ctx.restore();
        ctx.restore();
        ctx.globalAlpha = 1;
      }
      // 下蛋动作：先蹲下翘尾，蛋从尾根下推出，再起身
      var laySquat = (eggT >= 0 && eggT < 2.7) ? smooth(0, 0.45, eggT) * (1 - smooth(2.1, 2.6, eggT)) : 0;
      var layStrain = (eggT >= 0 && eggT < 0.6) ? laySquat * Math.sin(eggT * 46) : 0;
      var dy = -A.drop + T.hop + T.bob * 0.5 - 9 * laySquat;
      // ---- 颈/头弯曲参数（绕颈根枢轴弯曲，头段刚性跟随）----
      var Yp = 86, Zp = 18, Yh = 126;
      var HcR = [137.5, 29.5];
      var ty = A.neckY, tz = A.neckZ;
      if (moving) { tz += (st === 'run' ? 7 : 4.5) * Math.sin(gp + 0.6); ty += 2.0 * Math.sin(gp * 2 + 0.3); }
      var v0y = HcR[0] - Yp, v0z = HcR[1] - Zp;
      var v1y = ty - Yp, v1z = tz - Zp;
      var th = Math.atan2(v1z, v1y) - Math.atan2(v0z, v0y);
      var scl = clamp(Math.sqrt(v1y * v1y + v1z * v1z) / Math.sqrt(v0y * v0y + v0z * v0z), 0.72, 1.22);
      var hyaw = (p.pose && p.pose.head && p.pose.head.yaw) ? clamp(p.pose.head.yaw, -0.7, 0.7) * 0.6 : 0;
      var hpitch = A.headPitch;
      function HR(v) { return rotX(rotY(v, hyaw), hpitch); }
      function bendYz(y, z) {
        var ry = y - Yp, rz = z - Zp, c = Math.cos(th), s = Math.sin(th);
        return [Yp + (ry * c - rz * s) * scl, Zp + (ry * s + rz * c) * scl];
      }
      var Hrig = bendYz(HcR[0], HcR[1]);
      function headPt0(v) {
        var rg = bendYz(v[1], v[2]);
        var hr = HR([v[0], rg[0] - Hrig[0], rg[1] - Hrig[1]]);
        var lq = leanYz(Hrig[0] + hr[1], Hrig[1] + hr[2]);
        return [hr[0], lq[0], lq[1]];
      }
      function headAxes0() {
        var a0 = [ID[0], rotX([0, 1, 0], th), rotX([0, 0, 1], th)];
        return [HR(a0[0]), HR(a0[1]), HR(a0[2])];
      }
      var HX = headAxes0();
      var HXl = [leanAx(HX[0]), leanAx(HX[1]), leanAx(HX[2])];
      var HrigL = leanYz(Hrig[0], Hrig[1]);
      var HcNow = [0, HrigL[0] + dy, HrigL[1]];
      var hsp0 = P.pt(HcNow);
      headScr = { x: p.x + hsp0[0] * S * GS, y: p.y + hsp0[1] * S * GS, r: 34 * S * GS };

      // ---- 椭球列表 ----
      var EL = [];
      function add(c, axes, r, grp) { EL.push({ c: c, axes: axes, r: r, grp: grp }); }
      // 放样链：躯干 + 肩 + 颈 + 头（y 由参考图逐层截面得到）
      var bodyAx = [leanAx([1, 0, 0]), leanAx([0, 1, 0]), leanAx([0, 0, 1])];
      for (var i = 0; i < LF.slices.length; i++) {
        var sl = LF.slices[i], cy, cz, axs;
        if (sl.y <= Yp) {
          var bl = leanYz(sl.y, sl.zc); cy = bl[0]; cz = bl[1]; axs = bodyAx;
        }
        else if (sl.y >= Yh) {
          var pt = headPt0([0, sl.y, sl.zc]); cy = pt[1]; cz = pt[2]; axs = HXl;
        } else {
          var f = smooth(0, 1, (sl.y - Yp) / (Yh - Yp)), a = th * f, sc = 1 + (scl - 1) * f;
          var ry = sl.y - Yp, rz = sl.zc - Zp, c = Math.cos(a), s = Math.sin(a);
          cy = Yp + (ry * c - rz * s) * sc; cz = Zp + (ry * s + rz * c) * sc;
          var bl2 = leanYz(cy, cz); cy = bl2[0]; cz = bl2[1];
          axs = [HXl[0], leanAx(rotX([0, 1, 0], a)), leanAx(rotX([0, 0, 1], a))];
        }
        add([0, cy + dy, cz], axs, [sl.rx, 1.7, sl.rz], 'cream');
      }
      // 头顶圆拱
      var CR = LF.crown, cp = headPt0([0, CR.cy, CR.cz]);
      add([0, cp[1] + dy, cp[2]], HXl, [CR.rx, CR.ry, CR.rz], 'cream');
      // 尾楔（沿 z 切片的放样）：蹲下后尾巴抖两下（绕尾根左右摆）
      var twA = 0;
      if (st === 'lieDown' && T.stT < 0.62) twA = 0.34 * Math.sin(T.stT * TAU * 3.2) * Math.max(0, 1 - T.stT / 0.62);
      if (laySquat > 0) twA += 0.42 * laySquat + 0.05 * layStrain;
      if (T.chaseRun) twA += 0.24; // 飞奔时尾巴略抬
      var twPy = 50 + dy, twPz = -44, twC = Math.cos(twA), twS = Math.sin(twA);
      for (var ti = 0; ti < LF.tail.length; ti++) {
        var ts = LF.tail[ti];
        var twRy = ts.cy - 50, twRz = ts.z - (-44);
        var twY0 = 50 + twRy * twC - twRz * twS, twZ0 = -44 + twRy * twS + twRz * twC;
        var twL = leanYz(twY0, twZ0);
        add([0, twL[0] + dy, twL[1]], bodyAx, [ts.rx, ts.ry, ts.rz], 'cream');
      }
      // 喙（上喙 / 下喙两条锥链，张嘴绕下喙根旋转）
      var B = LF.beak, jawAng = A.open * 0.5;
      for (var bk = 0; bk <= 8; bk++) {
        var bt = bk / 8, bq = headPt0([0, mix(B.buBy, B.buTy, bt), mix(B.buBz, B.buTz, bt)]);
        var br0 = mix(B.buR0, B.buR1, bt), brx = mix(B.buRx, B.buR1, bt);
        add([bq[0], bq[1] + dy, bq[2]], HXl, [brx, br0, br0], 'beakU');
      }
      for (var lk = 0; lk <= 7; lk++) {
        var lt = lk / 7, lc = [0, mix(B.luBy, B.luTy, lt), mix(B.luBz, B.luTz, lt)];
        if (jawAng) {
          var rv = rotX([0, lc[1] - B.luBy, lc[2] - B.luBz], jawAng);
          lc = [0, B.luBy + rv[1], B.luBz + rv[2]];
        }
        var lq = headPt0(lc), lr0 = mix(B.luR0, B.luR1, lt), lrx = mix(B.luRx, B.luR1, lt);
        add([lq[0], lq[1] + dy, lq[2]], HXl, [lrx, lr0, lr0], 'beakL');
      }
      // 眼睛（头侧椭球斑，按参考图固定位置）
      var E = LF.eye, eyePos = [];
      for (var es = -1; es <= 1; es += 2) {
        var ep = headPt0([es * E.x, E.y, E.z]);
        eyePos.push([ep[0], ep[1] + dy, ep[2]]);
      }
      // 腿 + 蹼（胶囊链 + 旋转椭球，步态抬脚）
      var L = LF.legs;
      {
        for (var li = 0; li < 2; li++) {
          var lside = li ? -1 : 1, ph2 = gp + (li ? Math.PI : 0);
          var lz = 0, ly = 0;
          if (moving || T.stepping) { lz = Math.sin(ph2) * T.stride; ly = Math.max(0, Math.cos(ph2)) * T.lift; }
          var hip = [lside * L.hipX, L.hipY + dy, L.hipZ];
          var foot = [lside * L.footX, L.pawRy + ly, L.footZ + lz];
          var pawC = [lside * L.footX, L.pawRy + ly, L.footZ + L.pawZoff + lz];
          var rtk = T.rollCurl || 0, lscale = 1 - 0.98 * rtk;
          if (T.rollCurl) {
            // 滚轮缩团：腿和蹼收进肚子并缩没，被身体完全盖住
            foot = [mix(foot[0], hip[0], rtk), mix(foot[1], hip[1], rtk), mix(foot[2], hip[2], rtk)];
            pawC = [mix(pawC[0], hip[0], rtk), mix(pawC[1], hip[1], rtk), mix(pawC[2], hip[2], rtk)];
          }
          if (lscale > 0.02) {
            for (var sk = 0; sk <= 6; sk++) {
              var stt = sk / 6;
              add([mix(hip[0], foot[0], stt), mix(hip[1], foot[1], stt), mix(hip[2], foot[2], stt)], ID, [L.legRx * lscale, L.legR * lscale, L.legRz * lscale], 'leg');
            }
            var yw = lside * L.footYaw;
            add(pawC,
              [rotY([1, 0, 0], yw), [0, 1, 0], rotY([0, 0, 1], yw)],
              [L.pawRx * lscale, L.pawRy * lscale, L.pawRz * lscale], 'leg');
          }
        }
      }


      // ---- 投影为屏幕二次曲面 ----
      var G = S * (window.devicePixelRatio || 1);
      var QEL = [], minX = 1e9, maxX = -1e9, minY = 1e9, maxY = -1e9;
      for (var q0 = 0; q0 < EL.length; q0++) {
        var e0 = EL[q0], axes0 = e0.axes, r0 = e0.r;
        var cs = P.pt(e0.c);
        var qxx = 0, qxy = 0, qyy = 0, sx = 0, sy = 0, dd = 0;
        for (var ai = 0; ai < 3; ai++) {
          var av = axes0[ai], rr = r0[ai] || 0;
          var bv = P.vec([av[0] * rr, av[1] * rr, av[2] * rr]);
          qxx += bv[0] * bv[0]; qxy += bv[0] * bv[1]; qyy += bv[1] * bv[1];
          sx += bv[2] * bv[0]; sy += bv[2] * bv[1]; dd += bv[2] * bv[2];
        }
        var det = qxx * qyy - qxy * qxy;
        if (det < 1e-6) continue;
        var inv00 = qyy / det, inv01 = -qxy / det, inv11 = qxx / det;
        var ggx = inv00 * sx + inv01 * sy, ggy = inv01 * sx + inv11 * sy;
        var res2 = dd - (sx * ggx + sy * ggy); if (res2 < 0) res2 = 0;
        var lam = (qxx + qyy) * 0.5, del = Math.sqrt(((qxx - qyy) * 0.5) * ((qxx - qyy) * 0.5) + qxy * qxy);
        var rad = Math.sqrt(lam + del);
        QEL.push({ cx: cs[0], cy: cs[1], cz: cs[2], inv00: inv00, inv01: inv01, inv11: inv11, gx: ggx, gy: ggy, res2: res2, rad: rad, grp: e0.grp });
        if (cs[0] - rad < minX) minX = cs[0] - rad; if (cs[0] + rad > maxX) maxX = cs[0] + rad;
        if (cs[1] - rad < minY) minY = cs[1] - rad; if (cs[1] + rad > maxY) maxY = cs[1] + rad;
      }
      // ---- 高度场光栅化 ----
      usedPool = 0;
      var uu = clamp(1.35 / G, 0.55, 0.78);
      var pd = OUTLINE + 2.5;
      var GX = { x0: Math.floor((minX - pd) / uu) * uu, y0: Math.floor((minY - pd) / uu) * uu, u: uu, nx: 0, ny: 0 };
      GX.nx = Math.ceil((maxX + pd - GX.x0) / uu) + 2;
      GX.ny = Math.ceil((maxY + pd - GX.y0) / uu) + 2;
      var nn = GX.nx * GX.ny;
      function fldOf(sel) { var f = getBuf(nn); rasterQ(QEL, sel, null, f, GX); return f; }

      var fAll = fldOf(null);
      var loopsAll = makeContours(fAll, GX, 0);
      // 1) 贴纸外框
      ctx.strokeStyle = C.sticker; ctx.fillStyle = C.sticker; ctx.lineWidth = OUTLINE;
      ctx.beginPath(); traceLoops(ctx, loopsAll); ctx.fill(); ctx.stroke();
      // （build200：鹅默认无翅膀动作，不做翼面绘制）
      // 2) 腿脚（橘）
      var lLeg = makeContours(fldOf(['leg']), GX, 0);
      if (lLeg.length) { ctx.beginPath(); traceLoops(ctx, lLeg); ctx.fillStyle = C.leg || C.orange; ctx.fill(); }
      // 4) 奶白主体
      var fCr = fldOf(['cream']);
      var lCream = makeContours(fCr, GX, 0);
      if (lCream.length) { ctx.beginPath(); traceLoops(ctx, lCream); ctx.fillStyle = C.fur; ctx.fill(); }
      // 5) 深度场法线两色明暗（暗部填在主体内部）
      (function () {
        var nx = GX.nx, ny = GX.ny, u = GX.u, g = fCr.g, d0 = fCr.d, n = nx * ny;
        var D = new Float32Array(n);
        for (var k = 0; k < n; k++) D[k] = g[k] > 0 ? d0[k] : EMPTY;
        for (var pass = 0; pass < 10; pass++) {
          var D2 = new Float32Array(D);
          for (var j = 1; j < ny - 1; j++) for (var ii = 1; ii < nx - 1; ii++) {
            var kk = j * nx + ii; if (D[kk] < -1e8) continue;
            var sum = 0, cnt = 0;
            for (var dj = -1; dj <= 1; dj++) for (var di = -1; di <= 1; di++) {
              var v = D[kk + dj * nx + di]; if (v > -1e8) { sum += v; cnt++; }
            }
            D2[kk] = sum / cnt;
          }
          D = D2;
        }
        var H = new Float32Array(n); for (var h0 = 0; h0 < n; h0++) H[h0] = -9;
        var LEN = Math.sqrt(0.72 * 0.72 + 0.69 * 0.69);
        var du = 2 * u;
        for (var j2 = 1; j2 < ny - 1; j2++) for (var i2 = 1; i2 < nx - 1; i2++) {
          var k2 = j2 * nx + i2; if (g[k2] <= 0) continue;
          var gx = (D[k2 + 1] - D[k2 - 1]) / du;
          var gy = -(D[k2 + nx] - D[k2 - nx]) / du; // 网格 j 向下 → 世界向上取负
          if (!isFinite(gx) || !isFinite(gy)) continue;
          if (gx > 3) gx = 3; else if (gx < -3) gx = -3;
          if (gy > 3) gy = 3; else if (gy < -3) gy = -3;
          var nxv = -gx, nyv = -gy, nl = Math.sqrt(nxv * nxv + nyv * nyv + 1);
          var ndl = (nyv * 0.72 + 0.69) / (nl * LEN);
          H[k2] = 0.52 - ndl;
        }
        var lSh = makeContours({ g: H }, GX, 0);
        if (lSh.length) {
          ctx.save();
          ctx.beginPath(); traceLoops(ctx, lCream); ctx.clip();
          ctx.fillStyle = C.shade;
          ctx.beginPath(); traceLoops(ctx, lSh); ctx.fill();
          ctx.restore();
        }
      })();
      // 6) 喙：上喙橘、下喙深橘（与整体深度比较，被头挡住的部分不画，背身时喙不可见）
      function visField(sel) {
        var fk = fldOf(sel);
        var fm = { g: new Float32Array(nn), d: fk.d };
        for (var vk = 0; vk < nn; vk++) fm.g[vk] = (fk.g[vk] > 0 && fk.d[vk] >= fAll.d[vk] - 0.06) ? fk.g[vk] : 0;
        return fm;
      }
      var lBu = makeContours(visField(['beakU']), GX, 0);
      if (lBu.length) { ctx.beginPath(); traceLoops(ctx, lBu); ctx.fillStyle = C.orange; ctx.fill(); }
      var lBl = makeContours(visField(['beakL']), GX, 0);
      if (lBl.length) { ctx.beginPath(); traceLoops(ctx, lBl); ctx.fillStyle = C.deep; ctx.fill(); }
      // 7) 眼睛（纯黑，裁在整体轮廓内；眨/睡时压扁）
      ctx.save();
      ctx.beginPath(); traceLoops(ctx, loopsAll); ctx.clip();
      var hd = P.pt(HcNow)[2];
      var eOpen = Math.max(0.14, A.eyeOpen);
      for (var ei = 0; ei < eyePos.length; ei++) {
        var ec = P.pt(eyePos[ei]);
        if (ec[2] - hd < 0.8) continue;
        ellPath(ctx, P, eyePos[ei], ID, [E.ax, E.ay * eOpen, E.az], 18);
        ctx.fillStyle = C.eye; ctx.fill();
      }
      ctx.restore(); // 眼睛裁切结束
      // 点击抬头张嘴叫：喙前三个灰色三角形小图标（不进身体裁切，参考图）
      if ((HONK_STATES[st] || T.seqHonk) && A.open > 0.12) {
        var bt = headPt0([0, LF.beak.buTy, LF.beak.buTz]);
        var bq = P.pt([bt[0], bt[1] + dy, bt[2]]);
        var hc = P.pt(HcNow);
        var ddx = bq[0] - hc[0], ddy = bq[1] - hc[1], ddl = Math.sqrt(ddx * ddx + ddy * ddy) || 1;
        var baseAng = Math.atan2(ddy / ddl, ddx / ddl);
        var bcx = Math.cos(baseAng), bcy = Math.sin(baseAng);
        ctx.globalAlpha = clamp(A.open * 1.6, 0, 1);
        ctx.fillStyle = '#C8C6C3'; ctx.strokeStyle = '#C8C6C3'; ctx.lineWidth = 1.6;
        for (var sl = -1; sl <= 1; sl++) {
          var a = baseAng + sl * 0.26, ca = Math.cos(a), sa = Math.sin(a);
          var ox = bq[0] + bcx * 5.4 - bcy * sl * 6.0, oy = bq[1] + bcy * 5.4 + bcx * sl * 6.0;
          var w1 = 3.8, len = 12.8, nx1 = -sa, ny1 = ca;
          ctx.beginPath();
          ctx.moveTo(ox, oy);
          ctx.lineTo(ox + ca * len + nx1 * w1, oy + sa * len + ny1 * w1);
          ctx.lineTo(ox + ca * len - nx1 * w1, oy + sa * len - ny1 * w1);
          ctx.closePath(); ctx.fill(); ctx.stroke();
        }
        ctx.globalAlpha = 1;
      }
      ctx.restore();

      // zzz
      if (st === 'sleep' || (st === 'lieDown' && T.stT > 0.66)) {
        ctx.save();
        ctx.font = '900 20px "Segoe UI", Arial, sans-serif';
        ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
        var hx = p.x + 10 * S * 0.75, hy0 = p.y - (HcNow[1] + 22) * S * 0.75;
        for (var zi = 0; zi < 3; zi++) {
          var qz = (clock * 0.34 + zi / 3) % 1;
          var al = clamp(qz * 4, 0, 1) * clamp((1 - qz) * 2.4, 0, 1);
          if (al < 0.04) continue;
          var zx = hx + zi * 8 + qz * 16, zy = hy0 - zi * 6 - qz * 30;
          ctx.globalAlpha = al;
          ctx.lineWidth = 4; ctx.strokeStyle = '#F6F6F3'; ctx.strokeText('z', zx, zy);
          ctx.fillStyle = '#8B8985'; ctx.fillText('z', zx, zy);
        }
        ctx.restore(); ctx.globalAlpha = 1;
      }
    }
    // 点击彩蛋：翻翻鹅 + 尺寸「大」+ 连续 5 次点中鹅头/喙（人为节奏 0.16–0.7s，游戏式狂点清零）
    function press(act, x, y, now, scale) {
      if (!def.loft) return false;
      if (act !== 'left' && act !== 'right' && act !== 'both') return false;
      if (eggT >= 0 || eggSeqT >= 0) return false;
      if (!scale || Math.abs(scale - 1.16) > 0.02) { clickTs.length = 0; return false; }
      if (!headScr) return false;
      var hx = x - headScr.x, hy = y - headScr.y;
      if (hx * hx + hy * hy > headScr.r * headScr.r) { clickTs.length = 0; return false; }
      var t = (+now || 0) / 1000;
      if (clickTs.length) {
        var gap = t - clickTs[clickTs.length - 1];
        if (gap < 0.16) { clickTs.length = 0; clickTs.push(t); return false; }
        if (gap > 0.7) clickTs.length = 0;
      }
      clickTs.push(t);
      if (clickTs.length >= 5) {
        if (t - clickTs[0] <= 3.2) { eggSeqT = 0; eggT = -1; clickTs.length = 0; return true; }
        clickTs.shift();
      }
      return false;
    }
    function scrollRoll() {
      if (!def.loft || eggT >= 0 || eggSeqT >= 0) return;
      if (rollT < 0) { rollT = 0; rollQuiet = 0; rollSpinA = 0; rollOut = 0; }
      else rollQuiet = 0; // 连续滚轮：保持球形并继续滚，不展开
    }
    return { draw: draw, press: press, scrollRoll: scrollRoll, active: false, _dbg: function () { return { psi: psi, st: prevState, headScr: headScr, rollT: rollT }; }, _layEgg: function () { if (def.loft) { eggSeqT = 0; eggT = -1; } }, _seq: function (t) { if (def.loft) { eggSeqT = t; eggT = t >= 6.0 ? Math.min(t -6.0, 4.9) : -1; } }, _rollAt: function (t) { if (def.loft) { eggT = -1; eggSeqT = -1; rollT = t; rollQuiet = 0; rollOut = 0; rollSpinA = t > 0.14 ? (t - 0.14) * TAU / 0.62 : 0; } }, _reset: resetAnim };
  }
  window.BipRig = { create: create, _makeContours: makeContours, _rasterQ: rasterQ };
})();
