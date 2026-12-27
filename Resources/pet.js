// Custom skin renderer: one horizontal filmstrip PNG per action, with fallbacks.
window.PetSprite = (() => {
    const FALLBACK = {
        run: ['run', 'walk', 'idle'],
        walk: ['walk', 'run', 'idle'],
        swipe: ['swipe', 'push', 'run', 'walk', 'idle'],
        push: ['push', 'swipe', 'walk', 'run', 'idle'],
        sleep: ['sleep', 'idle'],
        idle: ['idle', 'walk', 'run', 'sleep']
    };
    const STATE_ACTION = {
        run: 'run', walk: 'walk',
        sit: 'sleep', lieDown: 'sleep', sleep: 'sleep', wake: 'sleep', loading: 'idle',
        stretch: 'push',
        pawLeft: 'swipe', pawRight: 'swipe', pawBoth: 'swipe', meow: 'swipe',
        spinFall: 'swipe', purr360: 'swipe', roll: 'swipe'
    };
    let actions = null, skinName = '', current = null, started = 0, facing = 1, lastX = null;
    const stats = { loaded: 0, failed: 0, drawn: 0, action: '', state: '' };

    function init(skin) {
        if (!skin || !skin.actions) return;
        skinName = skin.name || '';
        actions = {};
        for (const id of Object.keys(skin.actions)) {
            const def = skin.actions[id];
            if (!def || !def.url) continue;
            const img = new Image();
            const entry = { img: img, frames: Math.max(1, def.frames | 0), fps: +def.fps || 0, ready: false };
            img.onload = () => {
                if (img.naturalWidth < entry.frames || img.naturalHeight < 1) { stats.failed++; return; }
                entry.ready = true;
                stats.loaded++;
            };
            img.onerror = () => { stats.failed++; };
            img.src = def.url;
            actions[id] = entry;
        }
    }
    function resolve(want) {
        for (const id of (FALLBACK[want] || [want])) {
            const entry = actions[id];
            if (entry && entry.ready) return { id: id, entry: entry };
        }
        return null;
    }
    function draw(ctx, p, dt, now, held) {
        if (!actions) return false;
        const want = held ? 'push' : (STATE_ACTION[p.state] || 'idle');
        const res = resolve(want);
        if (!res) return false;
        if (!current || current.id !== res.id) { current = { id: res.id }; started = now; }
        const entry = res.entry, img = entry.img, frames = entry.frames;
        const fw = img.naturalWidth / frames, fh = img.naturalHeight;
        const H = 140 * p.scale;
        let W = H * fw / fh, h = H;
        const maxW = 240 * p.scale;
        if (W > maxW) { h = H * maxW / W; W = maxW; }
        if (lastX === null) lastX = p.x;
        const dx = p.x - lastX;
        lastX = p.x;
        if (Math.abs(dx) > 0.01) facing = dx > 0 ? 1 : -1;
        let idx = 0;
        if (frames > 1 && entry.fps > 0) idx = Math.floor((now - started) / 1000 * entry.fps) % frames;
        ctx.save();
        ctx.translate(p.x, p.y + 0.15 * H);
        if (facing < 0) ctx.scale(-1, 1);
        ctx.drawImage(img, idx * fw, 0, fw, fh, -W / 2, -h, W, h);
        ctx.restore();
        stats.drawn++;
        stats.action = res.id;
        stats.state = p.state;
        return true;
    }
    function view() {
        return {
            name: skinName, loaded: stats.loaded, failed: stats.failed, drawn: stats.drawn,
            action: stats.action, state: stats.state, bound: actions ? Object.keys(actions) : []
        };
    }
    return { init: init, draw: draw, stats: view };
})();
if (window.CAT_SKIN) PetSprite.init(window.CAT_SKIN);
