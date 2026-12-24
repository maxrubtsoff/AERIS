// Read-only snapshot of the top-level viewport. No caller-supplied script,
// selectors, user request, field values, links, storage or event dispatch.
(() => {
    'use strict';
    if (document.visibilityState !== 'visible' || !document.body || window !== window.top ||
        document.querySelector('iframe, frame, object, embed, input, textarea, select, [contenteditable], [role="textbox"]'))
        return null;

    // Avoid intermediate positions. Ignore repeating indicators and animations
    // of unrelated decorations that do not move or resize controls.
    let wait = 0;
    for (const animation of document.getAnimations()) {
        const effect = animation.effect;
        if (!effect || animation.playState !== 'running') continue;
        const remaining = effect.getComputedTiming().endTime - animation.currentTime;
        if (!(remaining > 0 && remaining < 3000)) continue;
        const frames = effect.getKeyframes();
        const entering = Number(frames[0]?.opacity) < Number(frames.at(-1)?.opacity);
        if (entering || frames.some(k =>
            'transform' in k || 'translate' in k || 'scale' in k || 'width' in k || 'height' in k))
            wait = Math.max(wait, Math.ceil(remaining));
    }
    if (wait) return {wait};

    const items = [];
    let scanned = 0, characters = 0;
    for (const node of document.body.getElementsByTagName('*')) {
        if (++scanned > 4096) return null;
        if (!(node instanceof HTMLElement)) continue;
        const r = node.getBoundingClientRect();
        if (r.width < 5 || r.height < 5 || r.left < 0 || r.top < 0 ||
            r.right > innerWidth || r.bottom > innerHeight) continue;
        if (!node.checkVisibility({ opacityProperty: true, visibilityProperty: true })) continue;
        const covered = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
        if (!covered || !node.contains(covered)) continue;
        const style = getComputedStyle(node);
        if (style.opacity < .95 || style.color === 'rgba(0, 0, 0, 0)' ||
            style.webkitTextSecurity !== 'none') continue;
        let text = '';
        for (const child of node.childNodes) {
            if (child.nodeType !== Node.TEXT_NODE || !child.nodeValue.trim() || parseFloat(style.fontSize) < 5) continue;
            const range = document.createRange();
            range.selectNodeContents(child);
            const boxes = Array.from(range.getClientRects());
            if (boxes.length && boxes.every(b => b.width > 0 && b.height > 0 &&
                b.left >= 0 && b.top >= 0 && b.right <= innerWidth && b.bottom <= innerHeight &&
                document.elementFromPoint(b.left + b.width / 2, b.top + b.height / 2) === node))
                text += child.nodeValue;
        }
        text = text.trim().replace(/\s+/g, ' ');
        if (!text && (node.childElementCount || style.backgroundColor === 'rgba(0, 0, 0, 0)')) continue;
        characters += text.length;
        if (text.length > 500 || characters > 6000 || items.length >= 180) return null;
        items.push({
            text, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2),
            w: Math.round(r.width), h: Math.round(r.height)
        });
    }
    const active = document.activeElement;
    const plain = !active || active === document.body || active === document.documentElement;
    return { width: innerWidth, height: innerHeight, focused: document.hasFocus(), plain, items };
})()
