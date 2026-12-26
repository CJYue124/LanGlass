'use strict';

const byId = id => document.getElementById(id);
const code = byId('code');
const pairing = byId('pairing');
const viewer = byId('viewer');
const stage = byId('stage');
const canvas = byId('screen');
const context = canvas.getContext('2d', { alpha: false });
const tools = byId('tools');
const theme = document.querySelector('meta[name="theme-color"]');

// x 和 y 是画布左上角在观看区中的坐标，所有手势都只改变本地视野。
let width, height, scale, x, y, zoom;
let gesture, mouse, hideTimer;
const clamp = (v, min, max) => Math.max(min, Math.min(max, v));
const bound = (offset, gap) => gap >= 0 ? gap / 2 : clamp(offset, gap, 0);

function position() {
  x = bound(x, width - canvas.width * scale);
  y = bound(y, height - canvas.height * scale);
  canvas.style.transform = 'translate(' + x + 'px,' + y + 'px) scale(' + scale + ')';
}

// 工具栏落在留白中时常驻，遮挡桌面时自动收起，轻点画面可唤回。
function showTools() {
  clearTimeout(hideTimer);
  tools.classList.remove('quiet');
  if (height - y - canvas.height * scale < tools.offsetHeight + 20) {
    hideTimer = setTimeout(() => tools.classList.add('quiet'), 3500);
  }
}

function resize(reset = false) {
  if (viewer.hidden || !canvas.width) return;
  if (!scale) reset = true;
  const w = stage.clientWidth, h = stage.clientHeight;
  if (!w || !h || (!reset && w === width && h === height)) return;
  // 旋转时保留相对放大倍数和视野中心。
  const centerX = reset ? canvas.width / 2 : (width / 2 - x) / scale;
  const centerY = reset ? canvas.height / 2 : (height / 2 - y) / scale;
  if (reset) zoom = 1;
  width = w;
  height = h;
  scale = Math.min(w / canvas.width, h / canvas.height) * zoom;
  x = w / 2 - centerX * scale;
  y = h / 2 - centerY * scale;
  gesture = mouse = null;
  position();
  showTools();
}

function move(from, to, factor) {
  const next = clamp(zoom * factor, 1, 12);
  const ratio = next / zoom;
  x = to.x - (from.x - x) * ratio;
  y = to.y - (from.y - y) * ratio;
  scale *= ratio;
  zoom = next;
  position();
}

function point(a, b = a) {
  const rect = stage.getBoundingClientRect();
  return {
    x: (a.clientX + b.clientX) / 2 - rect.left,
    y: (a.clientY + b.clientY) / 2 - rect.top,
    distance: Math.max(1, Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY))
  };
}

function touch(event) {
  event.preventDefault();
  const fingers = event.touches;
  if (!fingers.length) {
    if (event.type === 'touchend') showTools();
    gesture = null;
    return;
  }
  const next = point(fingers[0], fingers[1]);
  if (event.type !== 'touchmove' || !gesture || fingers.length !== gesture.count) {
    gesture = { ...next, count: fingers.length, zoom, scale, x0: x, y0: y };
    return;
  }
  // 两个触点可能分两次更新。始终用本次手势的起点计算比例，
  // 避免中间一次更新碰到缩放上限后，平移也会不断缩小画面。
  zoom = clamp(gesture.zoom * next.distance / gesture.distance, 1, 12);
  const ratio = zoom / gesture.zoom;
  scale = gesture.scale * ratio;
  x = next.x - (gesture.x - gesture.x0) * ratio;
  y = next.y - (gesture.y - gesture.y0) * ratio;
  position();
}
for (const name of ['touchstart', 'touchmove', 'touchend', 'touchcancel']) {
  stage.addEventListener(name, touch, { passive: false });
}
stage.addEventListener('wheel', event => {
  event.preventDefault();
  const p = point(event);
  move(p, p, Math.exp(-event.deltaY / 500));
  showTools();
}, { passive: false });
stage.addEventListener('mousedown', event => {
  mouse = point(event);
  showTools();
});
stage.addEventListener('mousemove', event => {
  if (!mouse || !(event.buttons & 1)) return;
  const p = point(event);
  move(mouse, p, 1);
  mouse = p;
});
window.addEventListener('mouseup', () => { mouse = null; });
window.addEventListener('resize', () => resize());
if (window.ResizeObserver) new ResizeObserver(() => resize()).observe(stage);
byId('fit').onclick = event => {
  if (event.detail) event.currentTarget.blur();
  resize(true);
};

const messages = {
  denied: '电脑已拒绝请求，请使用新的配对码',
  ended: '电脑已结束共享，请使用新的配对码',
  invalid: '配对码无效，请核对电脑上的新配对码',
  busy: '电脑正忙，请稍后再试',
  expired: '请求已过期，请重新扫码',
  error: '无法显示桌面，请检查电脑端后重试',
  limited: '尝试过于频繁，请稍后再试'
};
let socket, lastReceived, watchdog;

function statusText(title, text, error = false) {
  byId('heading').textContent = title;
  byId('status').textContent = text;
  byId('status').classList.toggle('error', error);
}

function finish(text, error = false) {
  const ws = socket;
  socket = null;
  clearInterval(watchdog);
  clearTimeout(hideTimer);
  viewer.hidden = true;
  canvas.width = canvas.height = 0;
  scale = 0;
  pairing.hidden = false;
  theme.content = '#f1f7f7';
  byId('form').hidden = false;
  byId('cancel').hidden = true;
  statusText('查看电脑桌面', text, error);
  if (ws) {
    if (ws.readyState === WebSocket.OPEN) ws.send('bye');
    ws.close();
  }
}

function checkTimeout() {
  if (socket && Date.now() - lastReceived >= 12000) {
    finish('连接超时，请检查局域网后重新扫码', true);
  }
}

async function decode(blob) {
  // A WebSocket Blob has no MIME type. Some mobile decoders need an explicit type.
  const jpeg = blob.slice(0, blob.size, 'image/jpeg');
  if (window.createImageBitmap) {
    try { return await createImageBitmap(jpeg); }
    catch { /* Fall through to the browser's image decoder. */ }
  }
  const url = URL.createObjectURL(jpeg);
  try {
    const image = new Image();
    image.src = url;
    await image.decode();
    return image;
  } finally {
    URL.revokeObjectURL(url);
  }
}

async function draw(ws, blob) {
  const image = await decode(blob);
  try {
    // 解码期间可能已经断开或换了会话，旧帧不能重新点亮画布。
    if (ws !== socket || ws.readyState !== WebSocket.OPEN) return;
    const changed = canvas.width !== image.width || canvas.height !== image.height;
    if (changed) {
      canvas.width = image.width;
      canvas.height = image.height;
    }
    context.drawImage(image, 0, 0);
    if (viewer.hidden) {
      pairing.hidden = true;
      viewer.hidden = false;
      theme.content = '#08121b';
    }
    if (changed) resize(true);
    ws.send('ack');
  } finally {
    if (image.close) image.close();
  }
}

function connect(pin) {
  if (socket || !/^\d{6}$/.test(pin)) return;
  code.value = '';
  byId('connect').disabled = true;
  byId('form').hidden = true;
  byId('cancel').hidden = false;
  statusText('正在连接', '正在向电脑发送查看请求…');
  try {
    socket = new WebSocket('ws://' + location.host + '/view');
  } catch {
    finish('连接失败，请使用电脑上显示的局域网地址', true);
    return;
  }
  const ws = socket;
  let approved = false;
  let frames = Promise.resolve();
  lastReceived = Date.now();
  watchdog = setInterval(checkTimeout, 1000);
  ws.onopen = () => {
    if (ws === socket) ws.send('pair ' + pin);
    pin = '';
  };
  ws.onclose = () => {
    if (ws === socket) finish('连接已中断，请检查网络后重新扫码', true);
  };
  ws.onmessage = ({ data }) => {
    if (ws !== socket) return;
    lastReceived = Date.now();
    if (data === 'ping') ws.send('pong');
    else if (data === 'pending') statusText('等待电脑确认', '请在电脑上同意本次查看请求');
    else if (data === 'approved') {
      approved = true;
      statusText('已获授权', '正在接收桌面画面…');
    } else if (approved && data instanceof Blob) {
      // 服务端可连续发两帧。按到达顺序解码，避免慢帧覆盖更新的画面。
      frames = frames.then(() => {
        if (ws === socket) return draw(ws, data);
      }).catch(() => {
        if (ws === socket) finish(messages.error, true);
      });
    } else {
      finish(typeof data === 'string' && messages[data] || messages.error, data !== 'ended');
    }
  };
}

byId('host').textContent = location.host;
code.oninput = () => {
  code.value = code.value.replace(/\D/g, '').slice(0, 6);
  byId('connect').disabled = code.value.length !== 6;
};
byId('form').onsubmit = event => {
  event.preventDefault();
  connect(code.value);
};
byId('cancel').onclick = () => finish('已取消请求，可重新扫码或输入配对码');
byId('disconnect').onclick = () => finish('已断开连接，可重新扫码或输入配对码');
window.addEventListener('pagehide', () => {
  if (socket) finish('已断开连接，请重新扫码');
});
document.addEventListener('visibilitychange', checkTimeout);

function readLink() {
  const match = /^#code=(\d{6})$/.exec(location.hash);
  if (!match) return;
  history.replaceState(null, '', location.pathname);
  connect(match[1]);
}
window.addEventListener('hashchange', readLink);
readLink();
