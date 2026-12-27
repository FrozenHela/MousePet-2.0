'use strict';
// The overlay only draws the cat (or the custom skin); the animated fish pointer lives in its own
// native layered window, so no selection thread or yarn layer is allocated here anymore.
const canvas = document.querySelector('#cat');
const ctx = canvas.getContext('2d');
const ratio = devicePixelRatio;
canvas.width = canvas.height = 300 * ratio;
ctx.scale(ratio, ratio);
let cat, last, lastMove, frame = 0, reported, lastP, lastTickAt = 0;
let frameCount = 0, started = 0, worst = 0, drawnFrames = 0, lastState = '';
// Fastest chase speed in screen pixels per second, measured for the speed metric.
let maxSpeed = 0;
let pointerX = 0, pointerY = 0;
// When the pointer is over a higher-band shell surface (Start menu, taskbar, flyouts) the animal
// is drawn into the system cursor by the host instead of the overlay window.
let cursorOnly = false, lastDt = 0, lastNow = 0, snapCanvas = null;
// 0 = unlimited; otherwise the overlay only draws that many frames per second.
let fpsCap = 0;
// Adaptive target frame rate, copied from the native build: 0 = active full refresh,
// 1 = gentle transition (60Hz), 2 = calm sit/sleep/idle (30Hz).
let renderAvgMs = 4, monitorHz = 60, lastPointerMoveMs = 0, nextDue = 0;
// Display refresh rate is read from raw requestAnimationFrame callbacks, never from the capped draw count.
let rafLast = 0, rafStart = 0, rafTicks = 0;
const REFRESH_RATES = [60, 75, 90, 100, 120, 144, 165, 180, 200, 240];
// Yarn ball (native build port): a second layer behind and in front of the cat.
const yarnBack = document.querySelector('#yarnBack'), yarnFront = document.querySelector('#yarnFront');
const yarnBackCtx = yarnBack ? yarnBack.getContext('2d') : null;
const yarnFrontCtx = yarnFront ? yarnFront.getContext('2d') : null;
const yarn = (typeof createYarn === 'function') ? createYarn() : null;
const YSE = Math.sin(CatRig.ELEVATION), YCE = Math.cos(CatRig.ELEVATION);
let yarnHeld = false, yarnActive = false, yarnGrabbed = false, yarnGripTime = 0, yarnReleasedMs = 0;
// Dirty rectangle of the last yarn frame on each layer, so only that area is erased.
let yarnDirtyBack = null, yarnDirtyFront = null;
let yarnMode = 'hideFile', yarnLayer = '';
let fleeUntil = 0, fleeMoveUntil = 0, fleeHeld = false, fleePoint = null, realPtr = { x: 0, y: 0 }, lastSpeed = 0, fleeSpeed = 110, lastGap = 0;
// Virtual working-area coordinates (the overlay covers the whole working area).
let originX = 0, originY = 0, viewW = 0, viewH = 0, atX = 0, atY = 0;
// Read-only diagnostics for the self-test.
window.__catDiag = () => ({ state: lastState, frames: drawnFrames, maxSpeed: Math.round(maxSpeed),
    resting: lastState === 'sit' || lastState === 'lieDown' || lastState === 'sleep',
    pointer: { x: pointerX, y: pointerY },
    ox: originX, oy: originY, vw: viewW, vh: viewH, at: { x: atX, y: atY } });
function tick(now) {
    frame = 0;
    lastTickAt = performance.now();
    const step = last ? now - last : 16;
    // Measure the real display refresh from raw rAF callbacks before any frame cap is applied.
    if (!rafLast) { rafLast = rafStart = now; rafTicks = 0; }
    else {
        if (now - rafLast > 100) { rafStart = now; rafTicks = 0; }
        else {
            rafTicks++;
            if (now - rafStart >= 1200) {
                monitorHz = snapRefresh(rafTicks * 1000 / (now - rafStart));
                rafStart = now; rafTicks = 0;
            }
        }
        rafLast = now;
    }
    const hz = targetHz(now);
    if (hz > 0 && last) {
        // Pace by a scheduled due time instead of the previous frame gap, so a 60Hz vsync
        // only skips a frame occasionally for targets between 30 and 60 instead of halving to 30.
        if (!nextDue) nextDue = now;
        if (now < nextDue - 2) {
            if (cat) frame = requestAnimationFrame(tick);
            return;
        }
        nextDue += 1000 / hz;
        if (nextDue < now - 100) nextDue = now;
    } else nextDue = 0;
    if (!started) started = now;
    if (now > started + 500) {
        frameCount++;
        worst = Math.max(worst, step);
        if (now > started + 3500) {
            const fps = 1000 * frameCount / (now - started - 500);
            webkit.messageHandlers.status.postMessage("fps "+fps.toFixed(1)+" worstMs "+worst.toFixed(1));
            started = frameCount = worst = 0;
        }
    }
    const dt = Math.min(.05, Math.max(.001, step / 1000));
    last = now;
    if (fleeUntil && now >= fleeUntil) {
        fleeUntil = 0; fleeMoveUntil = 0; fleeHeld = false; fleePoint = null;
        if (cat) { CatController.TUNE.freeze = 0; CatController.TUNE.follow = lastSpeed; CatController.TUNE.gapPx = lastGap; cat.pointerMove(realPtr.x, realPtr.y, now); lastMove = { x: realPtr.x, y: realPtr.y }; }
    } else if (fleeMoveUntil && now >= fleeMoveUntil) {
        // 移动 2 秒后停在原地，后续转圈/叫/生蛋期间冻结位置（不跟随真实鼠标）
        fleeMoveUntil = 0; fleeHeld = true;
        if (cat) CatController.TUNE.freeze = 1;
    }
    const p = cat.update(dt, now);
    if (lastP) {
        const v = Math.hypot(p.x - lastP.x, p.y - lastP.y) / Math.max(dt, .001);
        if (v > maxSpeed) maxSpeed = v;
    }
    lastP = p;
    lastState = p.state;
    lastDt = dt;
    lastNow = now;
    atX = p.x; atY = p.y;
    drawnFrames++;
    // World coordinates stay virtual; the canvas is placed relative to the current window origin.
    const x = Math.round(p.x-originX)-150, y = Math.round(p.y-originY)-190;
    canvas.style.transform = 'translate3d('+x+'px,'+y+'px,0)';
    ctx.clearRect(0,0,300,300);
    if (!cursorOnly) {
        ctx.save();
        ctx.translate(-x-originX,-y-originY);
        paintAnimal(ctx, p, dt, now);
        ctx.restore();
    }
    if (!reported) {
        reported = true;
        webkit.messageHandlers.status.postMessage('drawn');
    }
    updateYarn(dt, now);
    renderAvgMs = renderAvgMs * .9 + (performance.now() - lastTickAt) * .1;
    if (cat) frame = requestAnimationFrame(tick);
}
function snapRefresh(hz) {
    let best = 60, diff = 1e9;
    for (const r of REFRESH_RATES) { const d = Math.abs(hz - r); if (d < diff) { diff = d; best = r; } }
    return diff <= Math.max(3, best * 0.06) ? best : Math.max(60, Math.min(240, Math.round(hz)));
}
// The three gears are real caps the user can see: 30, 60, or the display's own refresh rate.
// Auto only backs off when a frame costs enough that full-rate drawing would stutter.
function targetHz(now) {
    const monitorCap = Math.max(60, Math.min(240, monitorHz));
    if (fpsCap > 0) return fpsCap;
    const budgetHz = Math.floor(1000 / Math.max(renderAvgMs * 1.25, 1000 / monitorCap));
    return Math.max(30, Math.min(monitorCap, budgetHz));
}
// ---- yarn ball (native 1.1.5 port) ----------------------------------------------------
function beginYarn(px, py) {
    if (!yarn || yarnMode === 'off') return;
    const scale = lastP ? lastP.scale : 1;
    yarn.beginAt(px, py, viewW || innerWidth, viewH || innerHeight, scale);
    yarnActive = true;
    yarnHeld = true;
    yarnGrabbed = false;
    yarnGripTime = 0;
    yarnReleasedMs = 0;
}
function releaseYarn(now) {
    if (!yarnHeld) { if (cat && yarnMode === 'off') cat.drop(); return; }
    if (cat) cat.drop();
    yarnHeld = false;
    yarnReleasedMs = now;
    if (yarn) yarn.releaseVelocity();
}
function clearYarnLayer(ctx, canvas) {
    if (!ctx || !canvas) return;
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.clearRect(0, 0, canvas.width, canvas.height);
}
// Erases the previous frame's dirty rectangle (CSS pixels) so the ball never leaves a trail.
function clearYarnRect(ctx, rect) {
    if (!ctx || !rect) return;
    ctx.save();
    ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
    ctx.clearRect(rect[0], rect[1], rect[2], rect[3]);
    ctx.restore();
}
function updateYarn(dt, now) {
    if (!yarn) return;
    if (yarnMode === 'off') {
        yarnActive = false;
        if (yarnLayer) { clearYarnLayer(yarnBackCtx, yarnBack); clearYarnLayer(yarnFrontCtx, yarnFront); yarnLayer = ''; }
        yarnDirtyBack = yarnDirtyFront = null;
        return;
    }
    const p = lastP;
    if (yarnActive && yarnHeld) {
        if (!yarnGrabbed && cat) yarnGrabbed = cat.grab(yarn.a.r * 1.45 / (p ? p.scale : 1), yarn.a.r * YCE);
        yarnGripTime += dt;
        if (p) {
            const grip = p.grip, g = grip ? grip.g : 0, angle = p.pose.root.yaw;
            const hx = p.hotspot.x, hy = p.hotspot.y + yarn.a.r * YCE;
            const gx = grip ? grip.x : 0, gy = grip ? grip.y : 0;
            const tx = hx + g * (gx + Math.sin(angle) * yarn.a.r * .85 - hx);
            const ty = hy + g * (gy + Math.cos(angle) * yarn.a.r * .85 * YSE - hy);
            const blend = Math.max(1 - Math.exp(-dt / .035), Math.min(1, yarnGripTime / .3));
            yarn.carry(yarn.a.x + (tx - yarn.a.x) * blend, yarn.a.z + (ty / YSE - yarn.a.z) * blend, dt);
        }
    }
    else if (yarnActive && now - yarnReleasedMs >= 900) {
        yarnActive = false;
        yarnGrabbed = false;
    }
    if (!yarnActive) {
        if (yarnLayer) { clearYarnLayer(yarnBackCtx, yarnBack); clearYarnLayer(yarnFrontCtx, yarnFront); yarnLayer = ''; }
        yarnDirtyBack = yarnDirtyFront = null;
        return;
    }
    yarn.step(dt, yarnHeld);
    // The yarn sits behind the cat unless it is clearly in front of it (native depth rule).
    const groundY = yarn.a.z * YSE;
    const splitY = p ? p.y + yarn.a.r * .35 : 0;
    const inFront = p ? groundY > splitY + 2.5 : false;
    const ctx = inFront ? yarnFrontCtx : yarnBackCtx;
    const canvas = inFront ? yarnFront : yarnBack;
    if (!ctx || !canvas) return;
    const w = Math.max(1, Math.ceil(innerWidth * ratio)), h = Math.max(1, Math.ceil(innerHeight * ratio));
    if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; yarnDirtyBack = yarnDirtyFront = null; }
    if (yarnLayer !== (inFront ? 'front' : 'back')) {
        clearYarnLayer(yarnBackCtx, yarnBack);
        clearYarnLayer(yarnFrontCtx, yarnFront);
        yarnDirtyBack = yarnDirtyFront = null;
        yarnLayer = inFront ? 'front' : 'back';
    }
    clearYarnRect(ctx, inFront ? yarnDirtyFront : yarnDirtyBack);
    ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
    ctx.save();
    ctx.translate(-originX, -originY);
    yarn.draw(ctx);
    ctx.restore();
    const b = yarn.box2();
    const dirty = [b[0] - originX - 2, b[1] - originY - 2, b[2] - b[0] + 4, b[3] - b[1] + 4];
    if (inFront) yarnDirtyFront = dirty; else yarnDirtyBack = dirty;
}
// If requestAnimationFrame stalls while the overlay is occluded or hidden after a shell surface,
// this timer keeps the simulation advancing so the animal resumes immediately on return.
setInterval(() => {
    if (!cat) return;
    const now = performance.now();
    if (now - lastTickAt > 120) {
        if (frame) cancelAnimationFrame(frame);
        tick(now);
    }
}, 30);
function paintAnimal(g, p, dt, now) {
    if (!(window.PetSprite && PetSprite.draw(g,p,dt,now,false))) { if (window.GooseRig && GooseRig.active) GooseRig.draw(g,p,dt); else CatRig.draw(g,p.pose,{x:p.x,y:p.y,scale:p.scale,view:[0,0,viewW,viewH]}); }
}
// Renders a fixed portrait of the current coat. The live loop would overwrite the canvas, so
// the frame is drawn and read back inside one script call. Used by the self-test to check every
// skin from the same angle.
window.__catPortrait = function (yaw) {
    if (!window.CatRig || !window.CatPose) return '';
    const c = document.querySelector('#cat'), g = c.getContext('2d');
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.clearRect(0, 0, c.width, c.height);
    g.setTransform(ratio, 0, 0, ratio, 0, 0);
    const pose = CatPose.make({ root: { yaw: yaw == null ? 0.34 : yaw } });
    CatRig.draw(g, pose, { x: 150, y: 196, scale: 1 });
    return c.toDataURL('image/png');
};
// Read-only diagnostics for the self-test.
window.__resetSpeed = () => { maxSpeed = 0; };
function yarnPixels(ctx, canvas) {
    if (!ctx || !canvas || !canvas.width) return 0;
    try {
        const data = ctx.getImageData(0, 0, canvas.width, canvas.height).data;
        let n = 0;
        for (let i = 3; i < data.length; i += 4) if (data[i] > 8) n++;
        return n;
    } catch { return -1; }
}
window.__yarnDiag = () => ({ active: yarnActive, held: yarnHeld, grabbed: yarnGrabbed,
    x: yarn ? Math.round(yarn.a.x) : 0, z: yarn ? Math.round(yarn.a.z) : 0,
    r: yarn ? Math.round(yarn.a.r) : 0, mode: yarnMode, layer: yarnLayer,
    backPx: yarnPixels(yarnBackCtx, yarnBack), frontPx: yarnPixels(yarnFrontCtx, yarnFront) });
function setCursorOnly(on) {
    cursorOnly = !!on;
    if (!cursorOnly && cat) ctx.clearRect(0,0,300,300);
}
// Renders the current animal frame off-screen, crops it to its visible bounds and sends its pixel offset
// relative to the pointer to the host, which composites it with the fish into the system cursor.
function snapshotCursor() {
    if (!cat || !lastP) return;
    const p = lastP, r = ratio;
    const c = snapCanvas || (snapCanvas = document.createElement('canvas'));
    if (c.width !== canvas.width || c.height !== canvas.height) { c.width = canvas.width; c.height = canvas.height; }
    let g = c.getContext('2d', { willReadFrequently: true });
    const x = Math.round(p.x-originX)-150, y = Math.round(p.y-originY)-190;
    g.setTransform(1,0,0,1,0,0);
    g.clearRect(0,0,c.width,c.height);
    g.setTransform(r,0,0,r,0,0);
    g.save();
    g.translate(-x-originX,-y-originY);
    paintAnimal(g, p, lastDt, lastNow);
    g.restore();
    const w = c.width, h = c.height;
    const data = g.getImageData(0,0,w,h).data;
    let minX = w, minY = h, maxX = -1, maxY = -1;
    for (let yy = 0; yy < h; yy++) {
        const row = yy * w * 4;
        for (let xx = 0; xx < w; xx++) {
            if (data[row + xx * 4 + 3] !== 0) {
                if (xx < minX) minX = xx;
                if (xx > maxX) maxX = xx;
                if (yy < minY) minY = yy;
                if (yy > maxY) maxY = yy;
            }
        }
    }
    if (maxX < 0) { webkit.messageHandlers.status.postMessage('cursnap {"empty":true}'); return; }
    const cw = maxX - minX + 1, ch = maxY - minY + 1;
    if (c.width !== cw || c.height !== ch) { c.width = cw; c.height = ch; }
    g = c.getContext('2d', { willReadFrequently: true });
    const img = g.createImageData(cw, ch);
    for (let yy = 0; yy < ch; yy++) {
        const src = ((yy + minY) * w + minX) * 4;
        img.data.set(data.subarray(src, src + cw * 4), yy * cw * 4);
    }
    g.putImageData(img, 0, 0);
    const relX = (Math.round(p.x-originX)-150) - (pointerX - originX);
    const relY = (Math.round(p.y-originY)-190) - (pointerY - originY);
    webkit.messageHandlers.status.postMessage('cursnap ' + JSON.stringify({ w: cw, h: ch, x: Math.round(relX * r) + minX, y: Math.round(relY * r) + minY, png: c.toDataURL('image/png') }));
}
function startFlee(now, mx, my) {
    const p = lastP || { x: mx, y: my, scale: 1 };
    const W = viewW || innerWidth, H = viewH || innerHeight, m = 40;
    const sc = p.scale || 1;
    let dx = p.x - mx, dy = p.y - my;
    let d = Math.hypot(dx, dy);
    if (d < 1) { dx = p.x > W / 2 ? -1 : 1; dy = 0; d = 1; }
    dx /= d; dy /= d;
    // 彩蛋：从当前位置朝屏幕正中心方向，以「慢」跟随速度(110)移动 2 秒（不要求到达中心）；
    // 2 秒后冻结位置，原地完成转圈/叫两声/生蛋，整段 11.1 秒内不跟随真实鼠标。
    const cx = W / 2 - p.x, cy = H / 2 - p.y, cd = Math.hypot(cx, cy);
    let ux = cx, uy = cy;
    if (cd < 1) { ux = -dx; uy = -dy; } else { ux /= cd; uy /= cd; }
    const tx = p.x + ux * 4000, ty = p.y + uy * 4000;
    fleePoint = { x: tx, y: ty };
    fleeUntil = now + 11100;
    fleeMoveUntil = now + 2000;
    fleeHeld = false;
    lastSpeed = CatController.TUNE.follow;
    fleeSpeed = 110;
    CatController.TUNE.freeze = 0;
    CatController.TUNE.follow = fleeSpeed;
    CatController.TUNE.gapPx = 0;
    cat.pointerMove(tx, ty, now);
    lastMove = { x: tx, y: ty };
    realPtr = { x: mx, y: my };
}
function input(x,y,coat,scale,action,dx,dy,follow,dist,ax,ay,ox,oy,vw,vh,fps,yarnModeIn) {
    const now = performance.now();
    const cap = +fps;
    fpsCap = cap > 0 ? Math.min(240, cap) : 0;
    if (yarnModeIn) yarnMode = yarnModeIn;
    lastPointerMoveMs = now;
    realPtr = { x, y };
    if (fleeUntil && now >= fleeUntil) {
        fleeUntil = 0; fleeMoveUntil = 0; fleeHeld = false; fleePoint = null;
        if (cat) { CatController.TUNE.freeze = 0; CatController.TUNE.follow = lastSpeed; CatController.TUNE.gapPx = lastGap; cat.pointerMove(x, y, now); lastMove = { x, y }; }
    }
    originX = +ox || 0;
    originY = +oy || 0;
    if (+vw > 0 && +vh > 0) { viewW = +vw; viewH = +vh; }
    else if (!viewW) { viewW = innerWidth; viewH = innerHeight; }
    pointerX = x;
    pointerY = y;
    CatRig.coat = coat; if (window.CatClips && CatRig.animal) CatClips.animal = CatRig.animal; if (window.GooseRig) GooseRig.active = coat === 'goose' && !window.Goose3D;
    lastSpeed = +follow > 0 ? +follow : 0;
    CatController.TUNE.follow = lastSpeed;
    lastGap = [0, 0, 50, 110, 185, 275, 385][+dist | 0] || 0;
    CatController.TUNE.gapPx = lastGap;
    if (now < fleeUntil && fleePoint) {
        CatController.TUNE.follow = fleeSpeed; CatController.TUNE.gapPx = 0;
        if (fleeHeld || (fleeMoveUntil && now >= fleeMoveUntil)) CatController.TUNE.freeze = 1;
    }
    if (!cat) {
        cat = CatController.create({x,y,scale});
        cat.setBounds(viewW,viewH);
        last = now-16;
        frame = requestAnimationFrame(tick);
    }
    cat.setBounds(viewW,viewH);
    cat.setScale(scale);
    const fx = (now < fleeUntil && fleePoint) ? fleePoint.x : x;
    const fy = (now < fleeUntil && fleePoint) ? fleePoint.y : y;
    if (!lastMove || fx!==lastMove.x || fy!==lastMove.y) {
        cat.pointerMove(fx,fy,now);
        lastMove = {x:fx,y:fy};
    }
    if (now < fleeUntil) return;
    // Dragging spawns the yarn ball of the native build; the cat grabs it with both paws.
    if (action === 'drag') {
        if (yarnMode === 'off') { if (cat) cat.grab(0, 0); }
        else beginYarn(x, y);
        return;
    }
    if (action === 'drop') { releaseYarn(now); return; }
    // A real file drag: no yarn ball, the cat pushes with the front paw instead.
    if (action === 'filepush') { releaseYarn(now); if (cat) cat.grab(0, 0); return; }
    if (action==='scroll') { if (coat === 'goose') { if (window.GooseRig && GooseRig.scrollRoll) GooseRig.scrollRoll(); } else cat.scroll(dx,dy,now); }
    else if (action) {
        let laid = false;
        if (coat === 'goose' && (+dist | 0) === 1 && window.GooseRig && GooseRig.press) laid = GooseRig.press(action, x, y, now, scale);
        if (!laid) cat.press(action,x,y,now);
        else startFlee(now, x, y);
    }
}
function stopCat() {
    if (frame) cancelAnimationFrame(frame);
    frame = 0; lastTickAt = 0;
    cat = lastMove = null;
    lastState = '';
    originX = originY = 0;
    ctx.clearRect(0,0,300,300);
    yarnActive = yarnHeld = yarnGrabbed = false;
    clearYarnLayer(yarnBackCtx, yarnBack);
    clearYarnLayer(yarnFrontCtx, yarnFront);
    yarnDirtyBack = yarnDirtyFront = null; yarnLayer = '';
}
window.onerror = (message, src, ln, col, err) => webkit.messageHandlers.status.postMessage('ERR ' + message + ' @' + ln + ':' + col + ' ' + (err && err.stack || '').split('\n').slice(0,4).join(' | '));
webkit.messageHandlers.status.postMessage('ready ' + ratio);
