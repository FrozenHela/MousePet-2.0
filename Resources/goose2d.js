// 翻翻鹅·build134 立绘版（参考图原画 8 张立绘）+ 当前状态机驱动
(function () {
  'use strict';
  var TAU = Math.PI * 2, D = Math.PI / 180;
  var IM = {}, nTotal = 0, nReady = 0;
  (function load() {
    var A = window.Goose2D || {};
    for (var k in A) {
      if (!Object.prototype.hasOwnProperty.call(A, k)) continue;
      (function (key, src) {
        var im = new Image();
        im.onload = function () { nReady++; };
        im.src = src;
        IM[key] = im;
      })(k, A[k]);
      nTotal++;
    }
  })();
  var clock = 0, gait = 0, psi = null, lastX = null, zzz = 0, cur = null;
  var lastState = 'idle';
  function clamp(v, a, b) { return v < a ? a : v > b ? b : v; }
  function eLerp(c, t, r, dt) { return c + (t - c) * (1 - Math.exp(-r * dt)); }
  function pick(st, view, chase) {
    if (view === 'front') return IM['front'];
    if (view === 'back') return IM['back'];
    if (chase || st === 'run') return IM['run'];
    switch (st) {
      case 'walk': return IM['walk'];
      case 'pawLeft': case 'pawRight': case 'pawBoth':
      case 'spinFall': case 'purr360': return IM['flap'];
      case 'stretch': return IM['stand'];
      default: return IM['side'];
    }
  }
  function draw(ctx, p, dt) {
    if (!p || !nReady) return;
    dt = clamp(+dt || 0.016, 0.001, 0.05);
    clock += dt;
    var st = p.state || 'idle';
    lastState = st;
    var S = (p.scale || 1) * 1.38;
    var vx = lastX === null ? 0 : p.x - lastX;
    lastX = p.x;
    var chase = !!p.chase;
    var yawT = (p.pose && p.pose.root && typeof p.pose.root.yaw === 'number') ? p.pose.root.yaw : (vx >= 0 ? Math.PI / 2 : -Math.PI / 2);
    if (typeof window.__gooseForceYaw === 'number') yawT = window.__gooseForceYaw;
    if (psi === null) psi = yawT;
    var dy = yawT - psi; while (dy > Math.PI) dy -= TAU; while (dy < -Math.PI) dy += TAU;
    psi += dy * (1 - Math.exp(-9 * dt));
    var face = Math.cos(psi), sideSign = Math.sin(psi);
    var view = face > 0.58 ? 'front' : (face < -0.58 ? 'back' : 'side');
    var img = pick(st, view, chase);
    if (!img || !img.complete || !img.naturalWidth) return;
    if (cur === null) cur = { sy: 1, bob: 0, rot: 0 };
    var moving = st === 'walk' || st === 'run';
    gait += moving ? dt * (st === 'run' ? 3.6 : 2.4) : dt * 0.4;
    var g2 = gait * TAU;
    var syT = 1, bobT = 0, rotT = 0, hop = 0;
    if (st === 'walk') { bobT = 2.0 * Math.cos(g2 * 2); rotT = 3.2 * Math.sin(g2) * D; }
    else if (st === 'run') { bobT = 3.0 * Math.cos(g2 * 2); rotT = 4.5 * Math.sin(g2) * D; }
    else if (st === 'meow') { syT = 1 + 0.035 * Math.sin(clock * 14); }
    else if (st === 'pawLeft' || st === 'pawRight' || st === 'pawBoth' || st === 'spinFall' || st === 'purr360') {
      hop = Math.abs(Math.sin(clock * 9)) * 5 * S; syT = 1 + 0.03 * Math.sin(clock * 18);
    }
    else if (st === 'sit') syT = 0.86;
    else if (st === 'lieDown') syT = 0.78;
    else if (st === 'sleep') syT = 0.72;
    else syT = 1 + 0.012 * Math.sin(clock * 1.8);
    cur.sy = eLerp(cur.sy, syT, 8, dt);
    cur.bob = eLerp(cur.bob, bobT, 12, dt);
    cur.rot = eLerp(cur.rot, rotT, 10, dt);
    var K = S * 106 / 394;
    var w = img.naturalWidth * K, h = img.naturalHeight * K;
    var mirror = view === 'side' && sideSign < 0;
    var sx = view === 'side' ? (0.55 + 0.45 * Math.abs(sideSign)) : Math.max(0.6, Math.abs(face));
    ctx.save();
    ctx.fillStyle = 'rgba(40,36,30,0.13)';
    ctx.beginPath();
    ctx.ellipse(p.x, p.y + 1.5 * S, 24 * S, 5.2 * S, 0, 0, TAU);
    ctx.fill();
    ctx.restore();
    ctx.save();
    ctx.translate(p.x, p.y - cur.bob * S - hop);
    ctx.rotate(cur.rot);
    ctx.scale((mirror ? -1 : 1) * sx, cur.sy);
    ctx.drawImage(img, -w / 2, -h, w, h);
    ctx.restore();
    zzz = eLerp(zzz, st === 'sleep' ? 1 : (st === 'sit' || st === 'lieDown' ? 0.5 : 0), 4, dt);
    if (zzz > 0.03) {
      ctx.save();
      ctx.font = '900 20px "Segoe UI", Arial, sans-serif';
      ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
      for (var zi = 0; zi < 3; zi++) {
        var q = (clock * 0.34 + zi / 3) % 1;
        var al = zzz * clamp(q * 4, 0, 1) * clamp((1 - q) * 2.4, 0, 1);
        if (al < 0.04) continue;
        var zx = p.x + 6 * S + zi * 8 + q * 14, zy = p.y - 46 * S - zi * 6 - q * 30 * S;
        ctx.globalAlpha = al;
        ctx.lineWidth = 4; ctx.strokeStyle = '#F6F6F3'; ctx.strokeText('z', zx, zy);
        ctx.fillStyle = '#8B8985'; ctx.fillText('z', zx, zy);
      }
      ctx.restore();
      ctx.globalAlpha = 1;
    }
  }
  window.GooseRig = {
    draw: draw,
    active: false,
    _dbg: function () { return { state: lastState, psi: psi, sprites: nReady + '/' + nTotal }; },
    _reset: function () { clock = 0; gait = 0; psi = null; lastX = null; zzz = 0; cur = null; }
  };
})();