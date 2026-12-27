// 翻翻鹅（Fanfan Goose）—— 参考图血肉 + 3D 骨架（融合版）
// 肉：参考图切出的正/侧/背三视图部件（头、颈1/2/3、身、尾），全部由同一套 3D 骨架摆位。
// 骨：身体、颈三段、头、双翅、尾、大腿、踝关节、脚蹼各自绑骨，骨长全部由参考图反推。
// 描边与阴影沿用软件里猫猫那套做法：白贴纸光晕 + 深色轮廓线 + 剪影压扁投影的地面阴影。
// 任意朝向都是同一只鹅：只改视图权重、不换图、不整体缩放 → 尺寸恒定、转身连续、动作之间只有骨骼插值。
(function () {
  'use strict';
  var TAU = Math.PI * 2, D = Math.PI / 180;
  function clamp(v, a, b) { return v < a ? a : v > b ? b : v; }
  function smooth(v, a, b) { var t = clamp((v - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
  function eLerp(c, t, r, dt) { return c + (t - c) * (1 - Math.exp(-r * dt)); }
  function add(a, b) { return [a[0] + b[0], a[1] + b[1], a[2] + b[2]]; }
  function sub(a, b) { return [a[0] - b[0], a[1] - b[1], a[2] - b[2]]; }
  function mul(a, s) { return [a[0] * s, a[1] * s, a[2] * s]; }
  function rotY(v, a) { var c = Math.cos(a), s = Math.sin(a); return [v[0] * c + v[2] * s, v[1], -v[0] * s + v[2] * c]; }
  function rotZ(v, a) { var c = Math.cos(a), s = Math.sin(a); return [v[0] * c - v[1] * s, v[0] * s + v[1] * c, v[2]]; }
  function rotX(v, a) { var c = Math.cos(a), s = Math.sin(a); return [v[0], v[1] * c - v[2] * s, v[1] * s + v[2] * c]; }
  function crs(a, b) { return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]; }
  function nrm3(v) { var l = Math.hypot(v[0], v[1], v[2]) || 1; return [v[0] / l, v[1] / l, v[2] / l]; }
  function rgb(c, a) { return a === undefined ? 'rgb(' + c[0] + ',' + c[1] + ',' + c[2] + ')' : 'rgba(' + c[0] + ',' + c[1] + ',' + c[2] + ',' + a + ')'; }

  var ART = window.GooseArt || {}, META = window.GooseArtMeta || {};
  var RIG = META.rig || {}, VM = META.views || {};

  // ---- 描边/阴影：与猫猫同一套配色 ----
  var PAD = 13;              // 描边+光晕的留白（美术像素）
  var HALO_R = 7;            // 白贴纸光晕半径
  var RIM_R = 3;             // 深色轮廓半径
  var STICKER = '#F6F6F3';   // 贴纸白（同猫）
  var RIMCOL = '#414141';    // 轮廓色（同猫）
  var STY = {}, SIL = {}, nReady = 0, nTotal = 0;

  function makeSil(im) {
    var s = document.createElement('canvas');
    s.width = im.naturalWidth; s.height = im.naturalHeight;
    var c = s.getContext('2d');
    c.drawImage(im, 0, 0);
    c.globalCompositeOperation = 'source-in';
    c.fillStyle = '#000000';
    c.fillRect(0, 0, s.width, s.height);
    return s;
  }
  // 把剪影膨胀 r 像素：沿一圈偏移采样填充
  // mode: all=四周描边, side=只描两侧(颈段用，避免接缝出现横线), head=除底部外都描
  function dilate(sil, r, color, mode) {
    var cv = document.createElement('canvas');
    cv.width = sil.width + PAD * 2; cv.height = sil.height + PAD * 2;
    var c = cv.getContext('2d');
    c.fillStyle = color;
    if (mode === 'side') {
      var sd = [[-1, 0], [1, 0], [-0.72, 0.35], [0.72, 0.35], [-0.72, -0.35], [0.72, -0.35], [-0.4, 0.8], [0.4, 0.8], [-0.4, -0.8], [0.4, -0.8]];
      for (var si = 0; si < sd.length; si++) {
        c.drawImage(sil, PAD + sd[si][0] * r, PAD + sd[si][1] * r * 0.8);
      }
    } else {
      var n = 56;
      for (var i = 0; i < n; i++) {
        var a = (i / n) * TAU;
        var rr = r * (0.42 + 0.58 * (((i * 5) % 13) / 12));
        var dx = Math.cos(a), dy = Math.sin(a);
        if (mode === 'head' && dy > 0.35) continue;   // 头底部与颈相接，不描线
        c.drawImage(sil, PAD + dx * rr, PAD + dy * rr);
      }
    }
    c.drawImage(sil, PAD, PAD);
    return cv;
  }
  // 上光晕、下轮廓线、再压原图 —— 白鹅在浅色桌面上也有清晰的二次元轮廓
  function buildStyled(im, mode) {
    var sil = makeSil(im);
    var halo = dilate(sil, HALO_R, STICKER, 'all');
    var rim = dilate(sil, RIM_R, RIMCOL, mode || 'all');
    var cv = document.createElement('canvas');
    cv.width = halo.width; cv.height = halo.height;
    var c = cv.getContext('2d');
    c.drawImage(halo, 0, 0);
    c.drawImage(rim, 0, 0);
    c.drawImage(im, PAD, PAD);
    return cv;
  }
  (function loadAll() {
    for (var v in ART) {
      STY[v] = {}; SIL[v] = {};
      for (var key in ART[v]) {
        (function (view, name) {
          var im = new Image();
          im.onload = function () {
            nReady++;
            var mode = 'all';
            if (name === 'neck1' || name === 'neck2' || name === 'neck3') mode = 'side';
            else if (name === 'head') mode = 'head';
            STY[view][name] = buildStyled(im, mode);
            SIL[view][name] = makeSil(im);
          };
          im.src = ART[view][name];
          nTotal++;
        })(v, key);
      }
    }
  })();

  // ---- 骨架常量：全部由参考图反推（模型单位：地面 0，头顶 100）----
  var K = RIG.k || 0.25641;
  var BODY = RIG.body || { x: 0, y: 35.4, len: 51.8, h: 46.2, depth: 43.1, belly: 12.6 };
  var NJ = RIG.neck || [[13.97, 85.9], [11.92, 76.7], [13.21, 67.7], [14.36, 58.5]];
  var HEAD = RIG.head || { x: 22.3, y: 92.8 };
  var TL = RIG.tail || { x: -25.9, y: 35.6, tx: -17.6, ty: 31.8 };
  var HIP = RIG.hip || { x: -2, y: 17.6 };
  var THIGH = RIG.thigh || 7.7, SHANK = RIG.shank || 9.8;
  var FOOTLEN = RIG.footLen || 8.5, FOOTW = RIG.footW || 7;
  var ELEV = (RIG.elev || 12) * D, E = Math.sin(ELEV), C = Math.cos(ELEV);
  var PX = RIG.px || 1.38;
  var LEG_Z = 7;

  var NECK_LEN = [
    Math.hypot(NJ[2][0] - NJ[3][0], NJ[2][1] - NJ[3][1]),
    Math.hypot(NJ[1][0] - NJ[2][0], NJ[1][1] - NJ[2][1]),
    Math.hypot(NJ[0][0] - NJ[1][0], NJ[0][1] - NJ[1][1])
  ];
  var HEAD_LEN = Math.hypot(HEAD.x - NJ[0][0], HEAD.y - NJ[0][1]);
  var HEAD_ANG = Math.atan2(HEAD.y - NJ[0][1], HEAD.x - NJ[0][0]);
  function angUp(a, b) { return Math.atan2(a[1] - b[1], a[0] - b[0]); }
  var BASE_NECK = [angUp(NJ[2], NJ[3]), angUp(NJ[1], NJ[2]), angUp(NJ[0], NJ[1])];

  var COL = { leg: [237, 138, 78], sticker: [246, 246, 243], rim: [65, 65, 65], zzz: [139, 137, 133] };
  var RATE = { rootY: 8, pitch: 9, roll: 10, neck1: 7, neck2: 7, neck3: 7, headPitch: 9, headYaw: 9,
               tailPitch: 9, tailSide: 15, hop: 10, crouch: 8 };

  function targets(st) {
    var T = { rootY: 0, pitch: 0, roll: 0,
      neck1: BASE_NECK[0] * 180 / Math.PI, neck2: BASE_NECK[1] * 180 / Math.PI, neck3: BASE_NECK[2] * 180 / Math.PI,
      headPitch: 0, headYaw: 0, tailPitch: 0, tailSide: 0, hop: 0, crouch: 0 };
    switch (st) {
      case 'walk': T.pitch = 6; break;
      case 'run': T.pitch = 14; T.neck1 = 82; T.neck2 = 86; T.neck3 = 64; break;
      case 'sit': T.rootY = -4; T.crouch = 1; T.neck1 = 93; T.neck2 = 97; T.neck3 = 82; T.headPitch = 6; T.tailPitch = 8; break;
      case 'lieDown': T.rootY = -7; T.crouch = 1; T.neck1 = 62; T.neck2 = 58; T.neck3 = 48; T.headPitch = 14; T.tailPitch = 10; break;
      case 'sleep': T.rootY = -8; T.crouch = 1; T.neck1 = 46; T.neck2 = 36; T.neck3 = 30; T.headPitch = 18; T.tailPitch = 10; break;
      case 'meow': T.neck1 = 104; T.neck2 = 108; T.neck3 = 92; T.headPitch = -12; break;
      case 'pawLeft': case 'pawRight': case 'pawBoth': T.hop = 1; T.pitch = 8; T.neck1 = 100; T.neck2 = 103; T.neck3 = 88; break;
      case 'purr360': T.hop = 0.6; break;
      case 'stretch': T.neck1 = 98; T.neck2 = 102; T.neck3 = 94; T.headPitch = -8; T.rootY = 2; break;
      case 'spinFall': T.pitch = 20; T.hop = 0.8; break;
      case 'roll': T.rootY = -9; T.crouch = 0.6; break;
      default: break;
    }
    return T;
  }

  var cur = null, clock = 0, gait = 0, hopP = 0, tailT = 9, tailIdle = 1.6;
  var lastState = 'idle', feet = null, lastX = null, lastY = null, vx = 0, vy = 0, spdM = 0, prevSpd = 0, accel = 0;
  var zzzCur = 0;

  function bodyToWorld(v, psi, pitch, roll) {
    var x = v[0], y = v[1], z = v[2];
    var cp = Math.cos(pitch * D), sp = Math.sin(pitch * D);
    var x2 = x * cp + y * sp, y2 = -x * sp + y * cp;
    var cr = Math.cos(roll * D), sr = Math.sin(roll * D);
    var y3 = y2 * cr - z * sr, z3 = y2 * sr + z * cr;
    var sn = Math.sin(psi), cs = Math.cos(psi);
    return [x2 * sn + z3 * cs, y3, -x2 * cs + z3 * sn];
  }
  function proj(v) { return [v[0], v[2] * E - v[1] * C]; }
  function dirOf(deg, yawRad) {
    var a = deg * D;
    return rotY([Math.cos(a), Math.sin(a), 0], yawRad);
  }

  function buildPose(psi, pitch, roll, rootY, ny1, ny2, ny3, headYaw, headPitch, tailPitch, tailSide) {
    var W = function (v) {
      var w = bodyToWorld(v, psi, pitch, roll);
      w[1] += rootY;
      return w;
    };
    var p3 = [NJ[3][0], NJ[3][1], 0];
    var p2 = add(p3, mul(dirOf(cur.neck1, ny1), NECK_LEN[0]));
    var p1 = add(p2, mul(dirOf(cur.neck2, ny2), NECK_LEN[1]));
    var p0 = add(p1, mul(dirOf(cur.neck3, ny3), NECK_LEN[2]));
    var ha = HEAD_ANG - headPitch * D;
    var hd = rotY([Math.cos(ha), Math.sin(ha), 0], headYaw * D);
    var headC = add(p0, mul(hd, HEAD_LEN));
    var td = sub([TL.tx, TL.ty, 0], [TL.x, TL.y, 0]);
    td = rotZ(td, -tailPitch * D);
    td = rotY(td, tailSide * D);
    var tailEnd = add([TL.x, TL.y, 0], td);
    var up = sub(bodyToWorld([0, 1, 0], psi, pitch, roll), bodyToWorld([0, 0, 0], psi, pitch, roll));
    var fwd = sub(bodyToWorld([1, 0, 0], psi, pitch, roll), bodyToWorld([0, 0, 0], psi, pitch, roll));
    var lat = sub(bodyToWorld([0, 0, 1], psi, pitch, roll), bodyToWorld([0, 0, 0], psi, pitch, roll));
    return {
      W: W, J0: W(p0), J1: W(p1), J2: W(p2), J3: W(p3), headC: W(headC),
      bodyC: W([BODY.x, BODY.y, 0]), up: up, fwd: fwd, lat: lat,
      tailRoot: W([TL.x, TL.y, 0]), tailEnd: W(tailEnd)
    };
  }

  function stepFeet(dt, st, speed, hips, vmx, vmz, crouch) {
    var loco = st === 'walk' || st === 'run' || st === 'idle' || st === 'loading';
    if (!feet) {
      feet = [{ x: hips[0][0], z: hips[0][2], u: -1, lift: 0, sx: 0, sz: 0, tx: 0, tz: 0, dur: 0.1, h: 1 },
              { x: hips[1][0], z: hips[1][2], u: -1, lift: 0, sx: 0, sz: 0, tx: 0, tz: 0, dur: 0.1, h: 1 }];
    }
    var dur = clamp(13 / Math.max(1, speed), 0.05, 0.24);
    var stepAt = 7 + Math.min(6, speed * 0.06), stepMax = stepAt + 6;
    for (var i = 0; i < 2; i++) {
      var f = feet[i], hip = hips[i];
      var restX = hip[0] + (i === 0 ? -4 : 4), restZ = hip[2];
      if (!loco || crouch > 0.35) {
        f.tx = restX - crouch * 7; f.tz = restZ; f.u = -1; f.lift = crouch * 4.5;
        f.x = eLerp(f.x, f.tx, 10, dt); f.z = eLerp(f.z, f.tz, 10, dt);
        continue;
      }
      if (f.u >= 0) {
        f.u += dt / f.dur;
        var lead = 1 - smooth(f.u, 0.35, 0.72);
        var ttx = restX + vmx * f.dur, ttz = restZ + vmz * f.dur;
        if (lead >= 1) { f.tx = ttx; f.tz = ttz; } else { f.tx += (ttx - f.tx) * lead; f.tz += (ttz - f.tz) * lead; }
        var e = smooth(f.u, 0, 1);
        f.x = f.sx + (f.tx - f.sx) * e; f.z = f.sz + (f.tz - f.sz) * e;
        f.lift = f.h * Math.sin(Math.PI * Math.min(1, f.u));
        if (f.u >= 1) { f.u = -1; f.lift = 0; }
      } else {
        var dx = f.x - restX, dz = f.z - restZ, d = Math.hypot(dx, dz);
        var other = feet[1 - i], idle = speed < 4;
        var thr = other.u >= 0 ? stepMax : stepAt;
        if (d > thr || (idle && d > 1.2)) {
          f.u = 0; f.sx = f.x; f.sz = f.z;
          f.dur = idle ? 0.16 : dur;
          f.h = idle ? 1.2 : clamp(1.4 + d * 0.22, 1.4, 5);
          f.tx = restX + vmx * f.dur; f.tz = restZ + vmz * f.dur;
          if (!idle && tailT > 0.5) tailT = 0;
        }
      }
    }
  }

  function solveLeg(hip, ankle) {
    var L1 = THIGH, L2 = SHANK;
    var d = sub(ankle, hip), len = Math.hypot(d[0], d[1], d[2]);
    var mn = Math.abs(L1 - L2) + 0.4, mx = L1 + L2 - 0.4;
    if (len < 1e-4) { d = [0, -1, 0]; len = 1; }
    if (len > mx) { d = mul(d, mx / len); len = mx; }
    if (len < mn) { d = mul(d, mn / len); len = mn; }
    var u = mul(d, 1 / len);
    var a = (L1 * L1 - L2 * L2 + len * len) / (2 * len);
    var h = Math.sqrt(Math.max(0, L1 * L1 - a * a));
    var pole = [-u[0], 0, -u[2]];
    if (Math.hypot(pole[0], pole[2]) < 1e-3) pole = [0, 0, 1];
    var perp = nrm3(crs(u, pole));
    return add(add(hip, mul(u, a)), mul(perp, h));
  }

  // ---------- 零件绘制 ----------
  function pieceMeta(view, name) { return (VM[view] && VM[view][name]) || null; }
  function pieceImg(set, view, name) { return (set[view] && set[view][name]) || null; }

  // 沿骨摆位：把美术件的骨向量对齐到骨架骨在屏幕上的投影
  function drawBonePiece(ctx, set, view, name, A, B, mirror, alpha) {
    var im = pieceImg(set, view, name), m = pieceMeta(view, name);
    if (!im || !m) return;
    var u0 = [m.bx - m.ax, m.by - m.ay];
    var u = mirror ? [-u0[0], u0[1]] : u0;
    var L = Math.hypot(u[0], u[1]);
    if (L < 1e-6) return;
    var PA = proj(A), PB = proj(B);
    var d = [PB[0] - PA[0], PB[1] - PA[1]];
    var dl = Math.hypot(d[0], d[1]);
    if (dl < 1e-6) return;
    var theta = Math.atan2(d[1], d[0]) - Math.atan2(u[1], u[0]);
    var s1 = clamp(dl / L, K * 0.72, K * 1.30);   // 极端角度不让零件忽大忽小
    ctx.save();
    ctx.translate(PA[0], PA[1]);
    ctx.rotate(theta);
    ctx.scale(s1, K);
    if (mirror) ctx.scale(-1, 1);
    ctx.translate(-(m.ax + PAD), -(m.ay + PAD));
    if (alpha < 1) ctx.globalAlpha = alpha;
    ctx.drawImage(im, 0, 0);
    ctx.restore();
  }

  // 身体：仿射摆位（横向按真实投影宽度归一，纵向按身高归一）
  function drawBodyPiece(ctx, set, view, name, P0, colX, colY, wScale, hScale, alpha) {
    var im = pieceImg(set, view, name), m = pieceMeta(view, name);
    if (!im || !m || !m.aw) return;
    ctx.save();
    ctx.translate(P0[0], P0[1]);
    ctx.transform(colX[0], colX[1], colY[0], colY[1], 0, 0);
    ctx.translate(-(m.ax + PAD), -(m.ay + PAD));
    if (alpha < 1) ctx.globalAlpha = alpha;
    ctx.drawImage(im, 0, 0);
    ctx.restore();
  }

  function drawLimb(ctx, a, b, r, col) {
    var pa = proj(a), pb = proj(b);
    ctx.save();
    ctx.lineCap = 'round'; ctx.lineJoin = 'round';
    ctx.beginPath(); ctx.moveTo(pa[0], pa[1]); ctx.lineTo(pb[0], pb[1]);
    ctx.strokeStyle = COL.sticker[0] === 246 ? rgb(COL.sticker) : rgb(COL.sticker);
    ctx.lineWidth = (r + 2.1) * 2; ctx.stroke();
    ctx.strokeStyle = rgb(COL.rim); ctx.lineWidth = (r + 0.8) * 2; ctx.stroke();
    ctx.strokeStyle = rgb(col); ctx.lineWidth = r * 2; ctx.stroke();
    ctx.restore();
  }
  function drawPoly(ctx, pts, col, halo) {
    if (pts.length < 3) return;
    ctx.save();
    ctx.beginPath();
    for (var i = 0; i < pts.length; i++) {
      var p = proj(pts[i]);
      if (i === 0) ctx.moveTo(p[0], p[1]); else ctx.lineTo(p[0], p[1]);
    }
    ctx.closePath();
    ctx.lineJoin = 'round';
    ctx.strokeStyle = rgb(COL.sticker); ctx.lineWidth = (halo + 2.1) * 2; ctx.stroke();
    ctx.strokeStyle = rgb(COL.rim); ctx.lineWidth = (halo + 0.8) * 2; ctx.stroke();
    ctx.fillStyle = rgb(col); ctx.fill();
    ctx.restore();
  }

  function rotAxis3(v, ax, a) {
    var c = Math.cos(a), s = Math.sin(a);
    var d = v[0] * ax[0] + v[1] * ax[1] + v[2] * ax[2];
    var cr = crs(ax, v);
    return [v[0] * c + cr[0] * s + ax[0] * d * (1 - c), v[1] * c + cr[1] * s + ax[1] * d * (1 - c), v[2] * c + cr[2] * s + ax[2] * d * (1 - c)];
  }

  // ---------- 主绘制 ----------
  function draw(ctx, p, dt) {
    if (!p) return;
    dt = clamp(+dt || 0.016, 0.001, 0.05);
    if (nReady < nTotal) return;
    clock += dt;
    var st = p.state || 'idle';
    lastState = st;
    var S = (p.scale || 1) * PX;
    if (lastX !== null) { vx = (p.x - lastX) / dt; vy = (p.y - lastY) / dt; } else { vx = 0; vy = 0; }
    lastX = p.x; lastY = p.y;
    var rawSpd = Math.hypot(vx, vy);
    spdM = rawSpd / S;
    accel = eLerp(accel, (spdM - prevSpd) / dt, 5, dt);
    prevSpd = spdM;

    var psi = (p.pose && p.pose.root && typeof p.pose.root.yaw === 'number') ? p.pose.root.yaw : (vx >= 0 ? Math.PI / 2 : -Math.PI / 2);

    var T = targets(st);
    if (!cur) cur = Object.assign({}, T);
    for (var k in T) cur[k] = eLerp(cur[k], T[k], RATE[k] || 8, dt);

    var moving = st === 'walk' || st === 'run';
    gait += (moving ? spdM * 0.17 : 0) * dt;
    if (cur.hop > 0.02) hopP += TAU * 3.2 * dt;

    if (tailT > 0.5 && st === 'idle') { tailIdle -= dt; if (tailIdle <= 0) { tailT = 0; tailIdle = 2.4 + 1.3 * Math.abs(Math.sin(clock * 7.3)); } }
    tailT += dt;
    var tailWag = tailT < 0.42 ? 26 * Math.sin(TAU * 2 * tailT / 0.42) * (1 - tailT / 0.42) : 0;

    var bob = 0, roll = cur.roll, pitch = cur.pitch;
    if (moving) {
      bob = 1.2 * Math.abs(Math.sin(gait)) - 0.6;
      roll += 5.5 * Math.sin(gait);
      pitch += clamp(-accel * 0.9, -5, 5);
    } else bob = 0.8 * Math.sin(clock * 1.9);
    if (cur.hop > 0.02) bob += cur.hop * 5 * Math.abs(Math.sin(hopP));
    var rootY = cur.rootY + bob;

    var ny1 = 0, ny2 = 0, ny3 = 0, headYaw = cur.headYaw, headPitch = cur.headPitch;
    if (moving) {
      ny1 += 2.6 * Math.sin(gait) * D;
      ny2 += 3.4 * Math.sin(gait + 0.6) * D;
      ny3 += 3.8 * Math.sin(gait + 1.1) * D;
    }
    if (p.hotspot && (st === 'idle' || st === 'loading' || st === 'walk')) {
      var hx = (p.hotspot.x - p.x) / S;
      var hz = (p.hotspot.y - p.y) / (S * E);
      var sn = Math.sin(psi), cs = Math.cos(psi);
      var lx = hx * sn - hz * cs, lz = hx * cs + hz * sn;
      var ang = Math.atan2(lz, lx) * 180 / Math.PI;
      var want = clamp(ang, -34, 34);
      ny1 += want * 0.20 * D; ny2 += want * 0.28 * D; ny3 += want * 0.32 * D;
      headYaw += want * 0.45;
      var upv = (p.y - p.hotspot.y) / S * 0.34;
      cur.neck1 += upv * 0.10; cur.neck2 += upv * 0.13; cur.neck3 += upv * 0.15;
      headPitch = clamp(headPitch + upv * 0.20, -18, 18);
    }

    var pose = buildPose(psi, pitch, roll, rootY, ny1, ny2, ny3, headYaw * D, headPitch, cur.tailPitch + tailWag, cur.tailSide);

    var wFront = Math.pow(Math.max(0, Math.cos(psi)), 4);
    var wBack = Math.pow(Math.max(0, -Math.cos(psi)), 4);
    var wSide = Math.pow(Math.abs(Math.sin(psi)), 1);
    var wSum = wFront + wBack + wSide;
    if (wSum > 1e-6) { wFront /= wSum; wBack /= wSum; wSide /= wSum; }
    var mirror = Math.sin(psi) < 0;
    var views = [];
    if (wSide > 0.002) views.push({ v: 'side', w: wSide, mirror: mirror });
    if (wFront > 0.002) views.push({ v: 'front', w: wFront, mirror: false });
    if (wBack > 0.002) views.push({ v: 'back', w: wBack, mirror: false });
    if (!views.length) views.push({ v: 'front', w: 1, mirror: false });

    ctx.save();
    ctx.translate(p.x, p.y);
    ctx.scale(S, S);

    var Wproj = Math.sqrt(Math.pow(BODY.len * Math.sin(psi), 2) + Math.pow(BODY.depth * Math.cos(psi), 2));
    var P0 = proj(pose.bodyC);
    var upS = proj(pose.up);

    // ---- 地面阴影：剪影按相机仰角压扁后投到地面（和猫同一套做法）----
    var shA = 0.17 * clamp(1 + cur.rootY / 26, 0.3, 1);
    var layers = 5;
    ctx.save();
    ctx.globalAlpha = (1 - Math.pow(1 - shA, 1 / layers)).toFixed(4);
    for (var li = 0; li < layers; li++) {
      ctx.save();
      ctx.translate((li - (layers - 1) / 2) * 1.6, 0);
      ctx.scale(1, E);
      for (var sv = 0; sv < views.length; sv++) {
        var svw = views[sv].w;
        var sm = pieceMeta(svw.v, 'body');
        if (sm && sm.aw) {
          var scx = [(Wproj / sm.aw) * (svw.mirror ? -1 : 1), 0];
          var scy = [-upS[0] * (BODY.h / sm.ah), -upS[1] * (BODY.h / sm.ah)];
          drawBodyPiece(ctx, SIL, svw.v, 'body', P0, scx, scy, Wproj / sm.aw, BODY.h / sm.ah, svw.w);
        }
        drawBonePiece(ctx, SIL, svw.v, 'neck3', pose.J2, pose.J3, svw.mirror, svw.w);
        drawBonePiece(ctx, SIL, svw.v, 'neck2', pose.J1, pose.J2, svw.mirror, svw.w);
        drawBonePiece(ctx, SIL, svw.v, 'neck1', pose.J0, pose.J1, svw.mirror, svw.w);
        drawBonePiece(ctx, SIL, svw.v, 'head', pose.J0, pose.headC, svw.mirror, svw.w);
      }
      ctx.restore();
    }
    ctx.restore();

    // ---- 尾（身后）：只在侧视权重高时用独立尾件 ----
    if (wSide > 0.25) {
      for (var ti = 0; ti < views.length; ti++) {
        if (views[ti].v !== 'side') continue;
        drawBonePiece(ctx, STY, 'side', 'tail', pose.tailRoot, pose.tailEnd, views[ti].mirror, views[ti].w);
      }
    }

    // ---- 腿：远腿先画（身后），近腿后画（身前）----
    var hips = [];
    for (var li2 = 0; li2 < 2; li2++) {
      var ls = li2 === 0 ? -1 : 1;
      hips.push(pose.W([HIP.x, HIP.y, ls * LEG_Z]));
    }
    var vmx = vx / S, vmz = vy / (S * E);
    stepFeet(dt, st, spdM, hips, vmx, vmz, cur.crouch);
    var legs = [];
    for (var fi = 0; fi < 2; fi++) {
      var f = feet[fi], hip = hips[fi];
      var ankle = [f.x, f.lift, f.z];
      var reach = (THIGH + SHANK) * 0.97;
      var dv = sub(ankle, hip), dl = Math.hypot(dv[0], dv[1], dv[2]);
      if (dl > reach) ankle = add(hip, mul(dv, reach / dl));
      legs.push({ hip: hip, knee: solveLeg(hip, ankle), ankle: ankle, z: ankle[2],
                  swing: f.u >= 0 ? Math.sin(Math.PI * Math.min(1, f.u)) : 0, fwd: pose.fwd, lat: pose.lat });
    }
    legs.sort(function (a, b) { return b.z - a.z; });

    function drawLegs(list) {
      for (var i2 = 0; i2 < list.length; i2++) {
        var L = list[i2];
        drawLimb(ctx, L.hip, L.knee, 2.6, COL.leg);
        drawLimb(ctx, L.knee, L.ankle, 2.1, COL.leg);
        var half = FOOTW / 2;
        var fwd = rotAxis3(L.fwd, L.lat, -L.swing * 0.45);
        var toe = add(L.ankle, mul(fwd, FOOTLEN));
        var mid = add(L.ankle, mul(fwd, FOOTLEN * 0.55));
        drawPoly(ctx, [
          add(L.ankle, mul(L.lat, half * 0.6)),
          add(mid, mul(L.lat, half * 0.85)),
          add(toe, mul(L.lat, half * 0.8)),
          add(toe, mul(fwd, -1.8)),
          add(mid, mul(L.lat, -half * 0.85)),
          add(L.ankle, mul(L.lat, -half * 0.6))
        ], COL.leg, 0.5);
      }
    }

    drawLegs([legs[0]]);

    // ---- 身体：正/侧/背三视图按权重叠加，宽度统一归一到真实投影宽度 ----
    for (var vi = 0; vi < views.length; vi++) {
      var vw = views[vi];
      var m = pieceMeta(vw.v, 'body');
      if (!m || !m.aw) continue;
      var colX = [(Wproj / m.aw) * (vw.mirror ? -1 : 1), 0];
      var colY = [-upS[0] * (BODY.h / m.ah), -upS[1] * (BODY.h / m.ah)];
      drawBodyPiece(ctx, STY, vw.v, 'body', P0, colX, colY, Wproj / m.aw, BODY.h / m.ah, vw.w);
    }

    drawLegs([legs[1]]);

    // ---- 颈三段：下段 → 中段 → 上段 ----
    for (var vi2 = 0; vi2 < views.length; vi2++) {
      drawBonePiece(ctx, STY, views[vi2].v, 'neck3', pose.J2, pose.J3, views[vi2].mirror, views[vi2].w);
    }
    for (var vi3 = 0; vi3 < views.length; vi3++) {
      drawBonePiece(ctx, STY, views[vi3].v, 'neck2', pose.J1, pose.J2, views[vi3].mirror, views[vi3].w);
    }
    for (var vi4 = 0; vi4 < views.length; vi4++) {
      drawBonePiece(ctx, STY, views[vi4].v, 'neck1', pose.J0, pose.J1, views[vi4].mirror, views[vi4].w);
    }
    // ---- 头：锚点在颈顶、指向头心，和颈一样沿骨对齐 ----
    for (var vi5 = 0; vi5 < views.length; vi5++) {
      drawBonePiece(ctx, STY, views[vi5].v, 'head', pose.J0, pose.headC, views[vi5].mirror, views[vi5].w);
    }

    // ---- zzz ----
    var zzzT = st === 'sleep' ? 1 : st === 'lieDown' ? 0.8 : st === 'sit' ? 0.45 : 0;
    zzzCur = eLerp(zzzCur, zzzT, 3.5, dt);
    if (zzzCur > 0.03) {
      var hp = proj(pose.headC);
      ctx.save();
      ctx.scale(1 / S, 1 / S);
      ctx.font = '900 20px "Segoe UI", Arial, sans-serif';
      ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
      ctx.lineJoin = 'round';
      for (var zi = 0; zi < 3; zi++) {
        var q = (clock * 0.34 + zi / 3) % 1;
        var al = zzzCur * clamp(q * 4, 0, 1) * clamp((1 - q) * 2.4, 0, 1);
        if (al < 0.04) continue;
        var size = 20 + 9 * q + zi * 3;
        var zx = hp[0] / S + 8 + zi * 9 + q * 16;
        var zy = hp[1] / S - 12 - zi * 7 - q * 34;
        ctx.globalAlpha = al;
        ctx.lineWidth = 4;
        ctx.strokeStyle = rgb(COL.sticker);
        ctx.strokeText('z', zx, zy);
        ctx.fillStyle = rgb(COL.zzz);
        ctx.fillText('z', zx, zy);
      }
      ctx.restore();
    }

    ctx.restore();
  }

  window.GooseRig = {
    draw: draw,
    active: false,
    _dbg: function () { return { feet: feet, cur: cur, state: lastState, art: nReady + '/' + nTotal }; }
  };
})();
