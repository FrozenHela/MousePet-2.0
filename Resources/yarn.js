// Yarn ball: exact port of the native build's src/yarn.h - a 3D rotating golden yarn ball
// with a 15-segment trailing string. Same maths, same colours, same layout.
function createYarn() {
    var SE = Math.sin(CatRig.ELEVATION), CE = Math.cos(CatRig.ELEVATION), TAU = 2 * Math.PI;
    var A = { x: 0, z: 0, y: 0, vx: 0, vz: 0, vy: 0, r: 20, tail: [], m: [.8, .36, .48, -.6, .48, .64, 0, -.8, .6] };
    var box = { x0: 0, x1: 1, z0: 0, z1: 1 }, inited = false;
    var strands = [];
    // Precompute the 3-axis wrapped yarn strand arcs on the unit sphere.
    for (var E = 0; E < 3; E++) for (var S of [1, -1]) for (var U = -2; U <= 2; U++) {
        var mAxis = (E + 1) % 3, oAxis = 3 - E - mAxis;
        var D = U * .27, u = Math.sqrt(1 - D * D), curve = [];
        for (var f = -9; f <= 9; f++) {
            var v = (f / 9) * .86, pt = [0, 0, 0];
            pt[mAxis] = D; pt[E] = S * u * Math.cos(v); pt[oAxis] = u * Math.sin(v);
            if (Math.abs(pt[E]) >= Math.max(Math.abs(pt[mAxis]), Math.abs(pt[oAxis])) - .03) curve.push(pt);
        }
        if (curve.length > 1) strands.push(curve);
    }
    function rollMatrix(dx, dz) {
        var dist = Math.hypot(dx, dz);
        if (dist < 1e-4) return;
        var ang = dist / A.r, ax = dz / dist, az = -dx / dist;
        var cs = Math.cos(ang), sn = Math.sin(ang), oc = 1 - cs;
        var rot = [oc * ax * ax + cs, -sn * az, oc * ax * az,
                   sn * az, cs, -sn * ax,
                   oc * ax * az, sn * ax, oc * az * az + cs];
        var res = new Array(9);
        for (var row = 0; row < 3; row++) for (var col = 0; col < 3; col++)
            res[row * 3 + col] = rot[row * 3 + 0] * A.m[0 + col] + rot[row * 3 + 1] * A.m[3 + col] + rot[row * 3 + 2] * A.m[6 + col];
        A.m = res;
    }
    function bounds(x0, w, y0, h, scale, reset) {
        A.r = 17 * scale;
        if (reset) {
            inited = false;
            A.tail = [];
            A.vx = A.vz = A.vy = A.y = 0;
            A.m = [.8, .36, .48, -.6, .48, .64, 0, -.8, .6];
        }
        var k = A.r + 8;
        box.x0 = x0 + k;
        box.x1 = x0 + w - k - A.r * .4;
        box.z0 = (y0 + k * 1.2) / SE;
        box.z1 = (h - A.r * .6) / SE;
        if (!inited) {
            inited = true;
            A.x = x0 + w * (w < 560 ? .8 : .74);
            A.z = (y0 + (h - y0) * (w < 560 ? .88 : .78)) / SE;
            A.tail = [];
            for (var f = 0; f < 15; f++)
                A.tail.push({ x: A.x + A.r * .2 + f * A.r * .2, z: A.z + A.r * .5 + Math.sin(f * .62) * A.r * .42 });
        }
        A.x = Math.min(Math.max(A.x, box.x0), box.x1);
        A.z = Math.min(Math.max(A.z, box.z0), box.z1);
    }
    // The native build spawns the ball at the pointer and hands it to the cat.
    function beginAt(px, py, viewW, viewH, scale) {
        bounds(0, viewW, 0, viewH, scale, true);
        A.x = px;
        A.z = (py + A.r * CE) / SE;
        for (var i = 0; i < A.tail.length; i++) {
            A.tail[i].x = px + i * A.r * .2;
            A.tail[i].z = A.z + Math.sin(i * .62) * A.r * .42;
        }
    }
    function carry(nx, nz, dt) {
        var dx = nx - A.x, dz = nz - A.z;
        var u = 1 - Math.exp(-dt / .06), inv = 1 / Math.max(dt, .004);
        A.x = nx; A.z = nz; A.y = A.vy = 0;
        rollMatrix(dx, dz);
        A.vx += (dx * inv - A.vx) * u;
        A.vz += (dz * inv - A.vz) * u;
    }
    function releaseVelocity() {
        var spd = Math.hypot(A.vx, A.vz);
        var factor = spd < 60 ? 0 : Math.min(1, 1100 / spd);
        A.vx *= factor; A.vz *= factor;
    }
    function push(dvx, dvz, dvy) {
        A.vx += dvx; A.vz += dvz; A.vy = Math.max(A.vy, dvy || 0);
        var m = Math.hypot(A.vx, A.vz), D = 1500;
        if (m > D) { A.vx *= D / m; A.vz *= D / m; }
    }
    function step(dt, held) {
        var spd = held ? 0 : Math.hypot(A.vx, A.vz);
        var pull = 1 - Math.exp(-dt / .09);
        if (!held) {
            var ox = A.x < box.x0 ? box.x0 - A.x : A.x > box.x1 ? box.x1 - A.x : 0;
            if (ox !== 0) { A.x += Math.abs(ox) < .5 ? ox : ox * pull; A.vx = 0; }
            var oz = A.z < box.z0 ? box.z0 - A.z : A.z > box.z1 ? box.z1 - A.z : 0;
            if (oz !== 0) { A.z += Math.abs(oz) < .5 ? oz : oz * pull; A.vz = 0; }
        }
        if (spd > 0) {
            var nf = Math.max(0, spd * Math.exp(-1.05 * dt) - 46 * dt), sc = nf / spd;
            A.vx *= sc; A.vz *= sc;
            var dx = A.vx * dt, dz = A.vz * dt;
            A.x += dx; A.z += dz;
            rollMatrix(dx, dz);
            if (A.x < box.x0 && A.vx < 0) { A.x = box.x0; A.vx = Math.abs(A.vx) * .72; }
            if (A.x > box.x1 && A.vx > 0) { A.x = box.x1; A.vx = -Math.abs(A.vx) * .72; }
            if (A.z < box.z0 && A.vz < 0) { A.z = box.z0; A.vz = Math.abs(A.vz) * .72; }
            if (A.z > box.z1 && A.vz > 0) { A.z = box.z1; A.vz = -Math.abs(A.vz) * .72; }
        }
        if (A.y > 0 || A.vy > 0) {
            A.vy -= 1500 * dt;
            A.y += A.vy * dt;
            if (A.y <= 0) { A.y = 0; A.vy = A.vy < -90 ? -A.vy * .42 : 0; }
        }
        var px = A.x, pz = A.z, seg = A.r * .55;
        for (var f = 0; f < A.tail.length; f++) {
            var tx = A.tail[f].x - px, tz = A.tail[f].z - pz;
            var dist = Math.hypot(tx, tz);
            if (dist < 1e-6) dist = 1;
            if (dist > seg) {
                var nx = tx / dist, nz = tz / dist;
                var wobble = Math.min(dist - seg, seg) * .5 * Math.sin(f * .75);
                A.tail[f].x = px + nx * seg - nz * wobble;
                A.tail[f].z = pz + nz * seg + nx * wobble;
            }
            px = A.tail[f].x; pz = A.tail[f].z;
            seg = A.r * .24;
        }
    }
    function center() { return { x: A.x, y: A.z * SE - (A.y + A.r) * CE }; }
    function draw(ctx) {
        var cx = A.x, cy = A.z * SE - (A.y + A.r) * CE;
        ctx.save();
        // Soft ground shadow (6 concentric alpha-0.03 ellipses).
        var shX = A.x + A.r * .5 + A.y * .34, shY = A.z * SE + A.r * .1 + A.y * .08;
        ctx.fillStyle = "rgba(0,0,0,.03)";
        for (var d = 0; d < 6; d++) {
            var rad = A.r * (1.22 - d * .12);
            ctx.beginPath();
            ctx.ellipse(shX, shY, rad, rad * SE, 0, 0, TAU);
            ctx.fill();
        }
        var pts = [{ x: A.x, y: A.z * SE - 2 }];
        for (var t = 0; t < A.tail.length; t++) pts.push({ x: A.tail[t].x, y: A.tail[t].z * SE - 1.5 });
        function traceTail() {
            ctx.beginPath();
            ctx.moveTo(pts[0].x, pts[0].y);
            for (var i = 1; i + 1 < pts.length; i++)
                ctx.quadraticCurveTo(pts[i].x, pts[i].y, (pts[i].x + pts[i + 1].x) / 2, (pts[i].y + pts[i + 1].y) / 2);
            ctx.lineTo(pts[pts.length - 1].x, pts[pts.length - 1].y);
        }
        // White sticker outline for the tail and the ball.
        traceTail();
        ctx.strokeStyle = "#F6F6F3";
        ctx.lineWidth = A.r * .135 + 5;
        ctx.stroke();
        ctx.beginPath();
        ctx.arc(cx, cy, A.r + 3.4, 0, TAU);
        ctx.fillStyle = "#F6F6F3";
        ctx.fill();
        // Golden tail and ball.
        traceTail();
        ctx.strokeStyle = "#E9B53A";
        ctx.lineWidth = A.r * .135;
        ctx.stroke();
        ctx.beginPath();
        ctx.arc(cx, cy, A.r, 0, TAU);
        ctx.fillStyle = "#E9B53A";
        ctx.fill();
        ctx.clip();
        // 3D rotated yarn strand lines.
        ctx.strokeStyle = "#B98717";
        ctx.lineWidth = Math.max(1.3, A.r * .085);
        ctx.beginPath();
        for (var s = 0; s < strands.length; s++) {
            var curve = strands[s], pen = false;
            for (var i = 0; i < curve.length; i++) {
                var pt = curve[i];
                var rx = A.m[0] * pt[0] + A.m[1] * pt[1] + A.m[2] * pt[2];
                var ry = A.m[3] * pt[0] + A.m[4] * pt[1] + A.m[5] * pt[2];
                var rz = A.m[6] * pt[0] + A.m[7] * pt[1] + A.m[8] * pt[2];
                if (rz * CE + ry * SE < 0) { pen = false; continue; }
                var sx = cx + rx * A.r, sy = cy + (rz * SE - ry * CE) * A.r;
                if (pen) ctx.lineTo(sx, sy); else ctx.moveTo(sx, sy);
                pen = true;
            }
        }
        ctx.stroke();
        ctx.restore();
    }
    function box2() {
        var minX = A.x - A.r * 1.5, maxX = A.x + A.r * 2 + A.y * .4;
        var minY = A.z * SE - (A.y + A.r * 2) * CE - 8, maxY = A.z * SE + A.r * 1.3;
        for (var i = 0; i < A.tail.length; i++) {
            minX = Math.min(minX, A.tail[i].x); maxX = Math.max(maxX, A.tail[i].x);
            minY = Math.min(minY, A.tail[i].z * SE); maxY = Math.max(maxY, A.tail[i].z * SE);
        }
        return [minX - 8, minY - 8, maxX + 8, maxY + 8];
    }
    return { a: A, box: box, bounds: bounds, beginAt: beginAt, carry: carry, releaseVelocity: releaseVelocity,
             push: push, step: step, center: center, draw: draw, box2: box2 };
}
