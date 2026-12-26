'use strict';

// All coordinates in the view model are CSS pixels, independent of devicePixelRatio.
// Only points inside the scaled desktop may become remote input.
function desktopViewport(stage, canvas, { enabled, input, tools }) {
  let width = 0, height = 0, fit = 1, zoom = 1, x = 0, y = 0;
  let one, two, suppress = false, mouse;
  const clamp = (n, min, max) => Math.min(max, Math.max(min, n));
  const bound = (n, spare) => spare >= 0 ? spare / 2 : clamp(n, spare, 0);
  const scale = () => fit * zoom;
  const inside = p => p.x >= x && p.y >= y && p.x < x + canvas.width * scale() && p.y < y + canvas.height * scale();
  const encode = (n, extent) => Math.round(clamp(n / extent, 0, 1) * 65535);

  function send(action, point, value) {
    if (!enabled() || !canvas.width) return;
    const u = encode(point.x - x, canvas.width * scale());
    const v = encode(point.y - y, canvas.height * scale());
    input(action + ' ' + u + ' ' + v + (value == null ? '' : ' ' + value));
  }
  function paint() {
    x = bound(x, width - canvas.width * scale());
    y = bound(y, height - canvas.height * scale());
    canvas.style.transform = 'translate(' + x + 'px,' + y + 'px) scale(' + scale() + ')';
  }
  function cancel() {
    if (one?.drag || mouse?.drag) input('release');
    one = two = mouse = null;
    suppress = true;
  }
  function resize(reset = false) {
    const w = stage.clientWidth, h = stage.clientHeight;
    if (!canvas.width || !w || !h || (!reset && width === w && height === h)) return;
    cancel();
    const cx = reset ? canvas.width / 2 : (width / 2 - x) / scale();
    const cy = reset ? canvas.height / 2 : (height / 2 - y) / scale();
    if (reset) zoom = 1;
    width = w;
    height = h;
    fit = Math.min(w / canvas.width, h / canvas.height);
    x = w / 2 - cx * scale();
    y = h / 2 - cy * scale();
    paint();
    tools();
  }
  function point(a, b = a) {
    const rect = stage.getBoundingClientRect();
    return { x:(a.clientX+b.clientX)/2 - rect.left, y:(a.clientY+b.clientY)/2 - rect.top,
      distance:Math.max(1, Math.hypot(a.clientX-b.clientX,a.clientY-b.clientY)) };
  }
  function start(p) {
    return { ...p, x0:x, y0:y, time:performance.now(), remote:enabled() && inside(p) };
  }
  function moveSingle(s, p) {
    if (!s) return;
    const dx = p.x-s.x, dy = p.y-s.y;
    if (!s.moved && Math.hypot(dx,dy) < 6) return;
    s.moved = true;
    if (s.remote) {
      if (!s.drag) { send('start', s); s.drag = true; }
      send('drag', p);
    } else if (!enabled()) {
      x = s.x0+dx; y = s.y0+dy; paint();
    }
  }
  function finishSingle(s, p) {
    if (!s) return;
    if (s.drag) send('drop', p);
    else if (!s.moved && s.remote) send(performance.now()-s.time >= 490 ? 'right' : 'tap', s);
    else if (!s.moved) tools();
  }
  function wheel(p, delta) {
    if (!inside(p)) p = {x:width/2,y:height/2};
    if (inside(p) && delta) send('wheel', p, 120 * clamp(delta, -10, 10));
  }
  function movePair(p) {
    const ratio = p.distance / two.distance;
    const dy = p.y - two.y;
    if (!two.kind) {
      if (Math.abs(ratio - 1) >= .07) two.kind = 'zoom';
      else if (enabled() && two.zoom === 1 && Math.abs(dy) >= 10 && Math.abs(dy) > Math.abs(p.x - two.x)) two.kind = 'scroll';
      else if (two.zoom > 1 || !enabled()) two.kind = 'zoom';
      else return;
    }
    if (two.kind === 'scroll') {
      const steps = Math.trunc((dy - two.scrolled) / 32);
      if (steps) { wheel(two, steps); two.scrolled += steps * 32; }
      return;
    }
    // Anchor the entire gesture at its original midpoint, including at the zoom limit.
    zoom = clamp(two.zoom * ratio, 1, 12);
    x = p.x - (two.x - two.x0) * zoom / two.zoom;
    y = p.y - (two.y - two.y0) * zoom / two.zoom;
    paint();
  }
  function touch(e) {
    e.preventDefault();
    const t = e.touches;
    if (e.type === 'touchcancel' || t.length > 2) { cancel(); return; }
    if (e.type === 'touchstart' && t.length === 1) {
      suppress = false;
      one = start(point(t[0]));
      return;
    }
    if (t.length === 2) {
      if (one?.drag) input('release');
      one = null;
      suppress = true;
      const p = point(t[0],t[1]);
      if (!two || e.type === 'touchstart') two = { ...start(p), zoom, scrolled:0 };
      else movePair(p);
      return;
    }
    if (suppress) {
      two = null;
      if (!t.length) tools();
      return;
    }
    if (t.length === 1 && e.type === 'touchmove') moveSingle(one, point(t[0]));
    if (!t.length) {
      finishSingle(one, point(e.changedTouches[0]));
      one = null;
    }
  }
  for (const type of ['touchstart','touchmove','touchend','touchcancel'])
    stage.addEventListener(type, touch, {passive:false});

  stage.addEventListener('contextmenu', e => e.preventDefault());
  stage.addEventListener('wheel', e => {
    e.preventDefault();
    const p = point(e);
    if (enabled() && !e.ctrlKey) { wheel(p, -Math.sign(e.deltaY)); return; }
    const next = clamp(zoom * Math.exp(-e.deltaY / 500), 1, 12);
    x = p.x - (p.x-x)*next/zoom; y = p.y - (p.y-y)*next/zoom;
    zoom = next; paint(); tools();
  }, {passive:false});
  stage.addEventListener('mousedown', e => {
    if (e.button === 2 && inside(point(e))) { send('right',point(e)); return; }
    if (e.button === 0) mouse = start(point(e));
  });
  window.addEventListener('mousemove', e => { if (mouse && e.buttons & 1) moveSingle(mouse,point(e)); });
  window.addEventListener('mouseup', e => { if (mouse) finishSingle(mouse,point(e)); mouse = null; });
  window.addEventListener('blur', cancel);
  window.addEventListener('resize', () => resize());
  if (window.ResizeObserver) new ResizeObserver(() => resize()).observe(stage);
  return { resize, cancel, covered: () => height - y - canvas.height * scale() < 94 };
}
