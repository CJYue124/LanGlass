'use strict';

const byId = id => document.getElementById(id);
const code = byId('code');
const pairing = byId('pairing');
const viewer = byId('viewer');
const stage = byId('stage');
const canvas = byId('screen');
const context = canvas.getContext('2d', { alpha:false });
const tools = byId('tools');
const pinnedTools = window.LanGlassLink?.fixedTools() === true;
if (pinnedTools) viewer.classList.add('fixedTools');
const theme = document.querySelector('meta[name="theme-color"]');
let mode = 'control', controlling = false, waiting = false;
let hideTimer, toastTimer;
function notify(message) {
  clearTimeout(toastTimer);
  byId('toast').textContent = message;
  byId('toast').hidden = false;
  toastTimer = setTimeout(() => byId('toast').hidden = true, 2600);
}
function send(data) {
  if (socket?.readyState === WebSocket.OPEN) socket.send(data);
}
function input(data) {
  if (controlling) send('input ' + data);
}
function showTools() {
  clearTimeout(hideTimer);
  if (viewer.hidden || !byId('typing').hidden || !byId('files').hidden || !byId('settings').hidden) return;
  tools.hidden = false;
  byId('handle').hidden = true;
  if (!pinnedTools && viewport.covered()) hideTimer = setTimeout(() => {
    tools.hidden = true;
    byId('handle').hidden = false;
  }, 4000);
}
const viewport = desktopViewport(stage, canvas, {enabled:() => controlling, input, tools:showTools});
byId('fit').onclick = () => viewport.resize(true);
byId('handle').onclick = showTools;
function markQuality(value) {
  for (const b of byId('qualities').children)
    b.setAttribute('aria-pressed', String(b.dataset.quality === value));
}
byId('quality').onclick = () => {
  clearTimeout(hideTimer);
  tools.hidden = true;
  byId('settings').hidden = false;
  byId('qualityInfo').textContent = canvas.width + ' × ' + canvas.height + ' · 静止画面自动减少传输';
};
byId('closeSettings').onclick = () => {byId('settings').hidden = true;showTools();};
for (const b of byId('qualities').children) b.onclick = () => {
  send('quality '+b.dataset.quality);
  byId('closeSettings').click();
};
function closeTyping() {
  byId('text').value = '';
  byId('text').blur();
  byId('typing').hidden = true;
  showTools();
}
function updateControl(on, pending = false) {
  viewport.cancel();
  controlling = on;
  waiting = pending;
  const button = byId('control');
  button.querySelector('span').textContent = pending ? '等待同意' : on ? '停止控制' : '申请控制';
  button.classList.toggle('active', on);
  button.disabled = pending;
  byId('keyboard').hidden = !on;
  if (!on) closeTyping();
  showTools();
}
byId('control').onclick = () => {
  if (controlling) {
    send('release-control');
    updateControl(false);
  } else if (!waiting) send('request-control');
  showTools();
};
byId('keyboard').onclick = () => {
  clearTimeout(hideTimer);
  tools.hidden = true;
  byId('typing').hidden = false;
  byId('text').focus();
};
byId('closeTyping').onclick = closeTyping;
byId('typingForm').onsubmit = e => {
  e.preventDefault();
  const field = byId('text');
  if (field.value && controlling) {
    input('text ' + field.value);
    field.value = '';
    field.focus();
  }
};
for (const key of byId('typing').querySelectorAll('[data-key]')) {
  key.onmousedown = e => e.preventDefault();
  key.onclick = () => input('key ' + key.dataset.key);
}
const files = filePanel({send, notify, open:() => {
  byId('settings').hidden = true;
  viewport.cancel();
  closeTyping();
  clearTimeout(hideTimer);
  tools.hidden = true;
  byId('handle').hidden = true;
}, close:showTools});
byId('fileButton').onclick = () => files.show(false);
byId('leaveFiles').onclick = () => finish('已断开，请重新扫码');
const buttons = {control:'请求控制',view:'请求观看',files:'仅连接文件传输'};
function selectMode(value) {
  mode = value;
  for (const b of byId('modes').children) b.setAttribute('aria-pressed', String(b.dataset.mode === value));
  byId('connect').textContent = buttons[value];
}
for (const b of byId('modes').children) b.onclick = () => selectMode(b.dataset.mode);

const messages = {
  denied: '电脑已拒绝请求，请使用新的配对码',
  'control-disabled': '电脑已关闭控制请求，请选择仅观看',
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
  if (ws?.video) ws.video.close();
  clearInterval(watchdog);
  clearTimeout(hideTimer);
  viewer.hidden = true;
  byId('settings').hidden = true;
  markQuality('clear');
  files.reset();
  canvas.width = canvas.height = 0;
  pairing.hidden = false;
  theme.content = '#f1f7f7';
  byId('form').hidden = false;
  byId('cancel').hidden = true;
  statusText('连接电脑', text, error);
  if (window.LanGlassLink) {
    byId('form').hidden = true;
    const result=text.replace('请重新扫码或输入配对码','请重新输入配对码')
      .replace('可重新扫码或输入配对码','可重新输入配对码').replace('请重新扫码','请重新连接');
    window.LanGlassLink.leave(result);
  }
  updateControl(false);
  byId('toast').hidden = true;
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
  if (window.createImageBitmap) {
    try { return await createImageBitmap(blob); }
    catch { /* Fall through to the browser's image decoder. */ }
  }
  const url = URL.createObjectURL(blob);
  try {
    const image = new Image();
    image.src = url;
    await image.decode();
    return image;
  } finally {
    URL.revokeObjectURL(url);
  }
}

// The sender keeps one JPEG baseline for sharp desktop text. Only advertise
// video after checking this browser's actual low-latency AVC support.
const avcConfig = {codec:'avc1.42C028',optimizeForLatency:true};
async function offerVideo(ws) {
  if (!window.VideoDecoder || !window.EncodedVideoChunk) return;
  try {
    const support = await VideoDecoder.isConfigSupported(avcConfig);
    if (support.supported && socket === ws && ws.readyState === 1) ws.send('video avc');
  } catch { /* Use ordered JPEG updates on browsers without WebCodecs. */ }
}

function videoStream(ws) {
  let decoder, timer, loaded = 0, closed = false;
  function acknowledge() {
    if (loaded > 0 && socket===ws && ws.readyState===1) ws.send('ack');
    loaded--;
  }
  function close() {
    if (closed) return;
    closed = true;
    clearTimeout(timer);
    if (decoder && decoder.state !== 'closed') decoder.close();
    while (loaded > 0) acknowledge();
  }
  function failed() {
    if (closed) return;
    ws.videoFailed = true;
    if (socket===ws && ws.readyState===1) ws.send('video jpeg');
    close();
  }
  function output(frame) {
    try {
      if (closed || socket!==ws || ws.readyState!==1) return;
      if (frame.displayWidth!==canvas.width || frame.displayHeight!==canvas.height) return failed();
      context.drawImage(frame,0,0);
      acknowledge();
      clearTimeout(timer);
      if (loaded) timer=setTimeout(failed,350);
    } catch {failed();}
    finally {frame.close();}
  }
  let timestamp=0;
  function next(data) {
    loaded++;
    const key = new Uint8Array(data)[1]===1;
    try {
      if (!decoder) {
        if (!key) return failed();
        decoder=new VideoDecoder({output,error:failed});
        decoder.configure(avcConfig);
      }
      if (loaded===1) timer=setTimeout(failed,450);
      decoder.decode(new EncodedVideoChunk({type:key?'key':'delta',timestamp:timestamp+=33333,
        data:new Uint8Array(data,6)}));
    } catch {failed();}
  }
  return {next,close};
}

async function draw(ws, data, kind) {
  if (kind===86) {
    if (ws.videoFailed) {ws.send('ack');return;}
    if (!ws.video) ws.video=videoStream(ws);
    ws.video.next(data);
    return;
  }
  if (ws.video) {ws.video.close();ws.video=null;}
  const patch = kind===68;
  const offset = patch ? new DataView(data) : null;
  const x = patch ? offset.getUint16(1) : 0, y = patch ? offset.getUint16(3) : 0;
  const pixels = new Uint8Array(data, patch?5:0);
  const blob = new Blob([pixels], {type:pixels[0]===137?'image/png':'image/jpeg'});
  const image = await decode(blob);
  try {
    // 解码期间可能已经断开或换了会话，旧帧不能重新点亮画布。
    if (ws !== socket || ws.readyState !== WebSocket.OPEN) return;
    if (patch && (x+image.width>canvas.width || y+image.height>canvas.height)) {
      send('ack');send('refresh');return;
    }
    const first = !canvas.width;
    const width = image.width, height = image.height;
    const changed = !patch && (canvas.width !== width || canvas.height !== height);
    if (changed) {
      canvas.width = width;
      canvas.height = height;
    }
    context.drawImage(image, x, y);
    if (viewer.hidden) {
      pairing.hidden = true;
      viewer.hidden = false;
      theme.content = '#08121b';
    }
    if (changed) {
      viewport.resize(true);
      if (first) notify(controlling ? '已获控制权 · 点按左键，长按右键，双指缩放' : '当前仅观看 · 双指缩放和平移');
      else notify('画面尺寸 · '+canvas.width+' × '+canvas.height);
    }
    ws.send('ack');
  } finally {
    if (image.close) image.close();
  }
}

// In the Android app a pinned native TLS socket serves the packaged page.
// Binary chunks keep their network order even when reading a selected file is async.
let linkId = 0;
function appSocket() {
  const link = window.LanGlassLink, id = ++linkId;
  let uploads = Promise.resolve(), port;
  const ws = {
    readyState:0,
    send(data) {
      if (typeof data === 'string') return link.send(id,data,false);
      uploads = uploads.then(async () => {
        const bytes = new Uint8Array(await data.arrayBuffer());
        if (ws.readyState === 1) link.send(id,btoa(String.fromCharCode(...bytes)),true);
      }).catch(() => { if (ws === socket) finish('无法读取文件，连接已结束',true); });
    },
    close() {
      if (ws.readyState === 3) return;
      ws.readyState = 3;
      window.removeEventListener('message', bindChannel);
      if (port) port.close();
      link.close(id);
    }
  };
  function bindChannel(event) {
    if (event.data !== 'LanGlass:'+id || event.ports.length!==1 || socket!==ws) return;
    window.removeEventListener('message',bindChannel);
    port=event.ports[0];
    port.onmessage=({data})=>{
      if(ws!==socket || ws.readyState===3)return;
      const type=data[0];
      if(type==='O'){ws.readyState=1;ws.onopen();}
      else if(type==='C'){ws.close();ws.onclose();}
      else if(type==='T')ws.onmessage({data:data.slice(1)});
      else if(type==='B') {
        const frame=new Uint8Array(data.length-1);
        for(let i=0;i<frame.length;i++)frame[i]=data.charCodeAt(i+1);
        ws.onmessage({data:frame.buffer});
      }
    };
  }
  window.addEventListener('message',bindChannel);
  Promise.resolve().then(()=>{ if (ws===socket) link.open(id); });
  return ws;
}

function connect(pin) {
  if (socket || !/^\d{6}$/.test(pin)) return;
  code.value = '';
  byId('connect').disabled = true;
  byId('form').hidden = true;
  byId('cancel').hidden = false;
  statusText('正在连接', '正在向电脑发送请求…');
  try {
    if (location.protocol !== 'https:') throw new Error('HTTPS required');
    socket = window.LanGlassLink ? appSocket() : new WebSocket('wss://' + location.host + '/view');
  } catch {
    finish('连接失败，请使用电脑上显示的局域网地址', true);
    return;
  }
  const ws = socket;
  ws.binaryType = 'arraybuffer';
  let approved = false;
  let frames = Promise.resolve();
  lastReceived = Date.now();
  watchdog = setInterval(checkTimeout, 1000);
  ws.onopen = () => {
    if (ws === socket) ws.send('pair ' + pin + ' ' + mode);
    pin = '';
  };
  ws.onclose = () => {
    if (ws === socket) finish('连接已中断，请检查网络后重新扫码', true);
  };
  ws.onmessage = ({ data }) => {
    if (ws !== socket) return;
    lastReceived = Date.now();
    if (data === 'ping') ws.send('pong');
    else if (data === 'files-only') {
      approved = true;
      window.LanGlassLink?.approved();
      pairing.hidden = true;
      viewer.hidden = false;
      files.show(true);
    }
    else if (approved && typeof data === 'string' && data.startsWith('file ')) files.message(data);
    else if (approved && typeof data === 'string' && data.startsWith('quality ')) markQuality(data.slice(8));
    else if (data === 'pending') statusText('等待电脑确认', '请在电脑上确认本次请求');
    else if (approved && data === 'control-disabled') notify('电脑已关闭控制请求');
    else if (approved && data === 'control-pending') {
      updateControl(false,true);
      notify('请在电脑上允许控制');
    } else if (approved && (data === 'control-on' || data === 'control-off')) {
      updateControl(data === 'control-on');
      notify(controlling ? '已允许鼠标和键盘操作' : '已切换为仅观看');
    } else if (approved && data === 'input-blocked') notify('无法操作此窗口，请检查电脑端权限');
    else if (data === 'approved') {
      approved = true;
      if (window.LanGlassLink) {
        window.LanGlassLink.approved();
        const preferred = window.LanGlassLink.quality();
        if (['smooth','clear','native'].includes(preferred)) ws.send('quality '+preferred);
      }
      offerVideo(ws);
      statusText('已获授权', '正在接收桌面画面…');
    } else if (approved && data instanceof ArrayBuffer) {
      const kind = new Uint8Array(data)[0];
      if (kind === 70) return files.chunk(data);
      if ((kind !== 255 && kind !== 68 && kind !== 86) || mode === 'files') return finish(messages.error, true);
      // Preserve frame order across changes of codec. File data and acknowledgements never wait for a video frame.
      frames = frames.then(() => {
        if (ws === socket) return draw(ws, data, kind);
      }).catch(() => {
        if (ws === socket) finish(messages.error, true);
      });
    } else {
      finish(typeof data === 'string' && messages[data] || messages.error, data !== 'ended');
    }
  };
}

byId('host').textContent = location.host;
if (/Android/i.test(navigator.userAgent) && !window.LanGlassSave) {
  byId('openApp').hidden = false;
  byId('openApp').onclick = () => {
    if (!/^\d{6}$/.test(code.value)) { code.focus(); return; }
    const query = 'host=' + encodeURIComponent(location.host) + '&code=' + code.value;
    location.href = 'intent://connect?' + query + '#Intent;scheme=langlass;package=io.github.cjyue124.langlass;end';
  };
}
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
document.addEventListener('visibilitychange', () => {
  checkTimeout();
  viewport.cancel();
  if (!document.hidden && !viewer.hidden && mode !== 'files') send('refresh');
});

function readLink() {
  const match = /^#code=(\d{6})$/.exec(location.hash);
  if (!match) return;
  history.replaceState(null, '', location.pathname);
  code.value = match[1];
  code.oninput();
  statusText('连接电脑', '已填入配对码，请选择连接方式');
}
window.addEventListener('hashchange', readLink);
readLink();
if (window.LanGlassLink && code.value.length === 6) {
  selectMode(window.LanGlassLink.mode());
  connect(code.value);
}
