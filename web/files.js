'use strict';

function filePanel({send, notify, open, close}) {
  const el = id => document.getElementById(id);
  const panel = el('files'), picker = el('picker'), save = el('saveFile');
  const maxUpload = 2 * 1024 ** 3, maxDownload = 128 * 1024 ** 2;
  const chunkSize = 32768, prefix = 17;
  const saved = new Set();
  // Only the Android app's bundled local HTML has this optional system save picker.
  const native = window.LanGlassSave;
  let job = null, queue = [], total = 0, only = false, note = '', lastDraw = 0;
  const label = n => n < 1024 ? n + ' B' : n < 1048576 ? (n/1024).toFixed(1) + ' KB' : (n/1048576).toFixed(1) + ' MB';
  const idForJob = () => [...crypto.getRandomValues(new Uint8Array(8))].map(b=>b.toString(16).padStart(2,'0')).join('');
  const reply = msg => { if (job) send('file ' + job.id + ' ' + msg); };

  function update() {
    const receiving = job?.incoming;
    const ready = job?.ready;
    el('chooseFiles').hidden = !!job;
    el('cancelFile').hidden = !job;
    el('receiveFile').hidden = !receiving || job.accepted || job.picking;
    save.hidden = !ready;
    el('progress').hidden = !job?.accepted;
    el('progress').value = job ? (job.size === 0 ? 1 : job.bytes / job.size) : 0;
    el('fileTitle').textContent = job?.name || '与电脑互传文件';
    let text = note || '可多选，发送前需对方确认';
    if (job) {
      let where = receiving ? '接收' : '发送 ' + (total-queue.length) + '/' + total;
      text = where + ' · ' + label(job.size) + (receiving ? ' · 等待接收' : ' · 等待电脑保存');
      if (job.accepted) text = where + ' · ' + label(job.bytes) + ' / ' + label(job.size);
      if (ready) text = '已收到 ' + label(job.size) + '，点保存后继续';
    }
    el('fileHint').textContent = text;
    lastDraw = performance.now();
  }

  function show(standalone) {
    only = standalone;
    open();
    el('viewer').classList.toggle('filesOnly',only);
    el('closeFiles').hidden = only;
    el('leaveFiles').hidden = !only;
    el('filePeer').textContent = location.host + (only ? ' · 未共享屏幕' : '');
    panel.hidden = false;
    update();
  }
  function clearJob(delay = false) {
    if (job?.url) {
      const url = job.url;
      if (delay) setTimeout(()=>URL.revokeObjectURL(url), 30000);
      else URL.revokeObjectURL(url);
    }
    if (job?.incoming && native) native.abort(job.id);
    save.removeAttribute('href');
    job = null;
  }
  function complete(text, more = false, delay = false) {
    clearJob(delay);
    if (!more) queue = [];
    note = text;
    if (queue.length) next();
    else {
      update();
      if (panel.hidden) notify(text);
    }
  }
  function cancel(reason = '已取消传输') {
    reply('cancel');
    complete(reason);
  }
  function next() {
    const file = queue.shift();
    if (file.size > maxUpload || file.name.length > 230) return complete('文件超过 2 GB 或文件名过长');
    job = { file, id:idForJob(), name:file.name, size:file.size, bytes:0, sent:0 };
    reply('offer ' + file.size + ' ' + encodeURIComponent(file.name));
    update();
  }
  function pump() {
    if (!job || job.incoming || !job.accepted || job.ending) return;
    // Limit unacknowledged data so a slow receiver can cancel promptly.
    while (job.sent < job.size && job.sent - job.bytes < 6 * chunkSize) {
      const end = Math.min(job.sent+chunkSize,job.size);
      send(new Blob(['F'+job.id,job.file.slice(job.sent,end)]));
      job.sent = end;
    }
    if (job.sent === job.size && job.bytes === job.size) { job.ending = true; reply('end'); }
  }
  function message(data) {
    const [,id,action,value,encoded] = data.split(' ');
    if (!/^[0-9a-f]{16}$/.test(id)) return;
    if (action === 'offer') {
      if (job) { send('file '+id+' busy'); return; }
      const size = Number(value);
      let name;
      try { name = decodeURIComponent(encoded || ''); } catch { name = ''; }
      if (!Number.isSafeInteger(size) || size < 0 || size > maxDownload || !name || name.length > 230 ||
          /[\\/\x00-\x1f\u202a-\u202e]/.test(name)) { send('file '+id+' error'); return; }
      job = {id, name, size, bytes:0, incoming:true, parts:[]};
      show(only);
      return;
    }
    if (!job || job.id !== id) return;
    if (action === 'cancel') return complete('电脑已取消传输');
    if (action === 'error' || action === 'busy') return complete('电脑未能接收，请检查文件名或稍后重试');
    if (action === 'accept' && !job.incoming) { job.accepted = true; update(); pump(); return; }
    if (action === 'ack' && !job.incoming) {
      const n = Number(value);
      if (!Number.isSafeInteger(n) || n < job.bytes || n > job.sent) return cancel('进度异常，已停止传输');
      job.bytes = n;
      if (performance.now() - lastDraw > 100 || n === job.size) update();
      pump();
      return;
    }
    if (action === 'done' && !job.incoming && job.ending) return complete('已发送 ' + total + ' 个文件',true);
    if (action === 'end' && job.incoming && job.accepted && !job.ready) {
      if (job.bytes !== job.size) return cancel('文件不完整，已取消');
      if (native) {
        if (!native.finish(id)) return cancel('手机保存失败');
        saved.add(job.name);
        reply('done');
        complete('已保存 · ' + job.name);
        return;
      }
      job.ready = true;
      job.url = URL.createObjectURL(new Blob(job.parts,{type:'application/octet-stream'}));
      job.parts = [];
      save.href = job.url;
      save.download = job.name;
      update();
    }
  }
  function chunk(data) {
    const b = new Uint8Array(data);
    if (!job?.incoming || !job.accepted || job.ready || b.length <= prefix ||
        String.fromCharCode(...b.subarray(1,prefix)) !== job.id) return;
    const bytes = b.subarray(prefix);
    if (bytes.length > chunkSize || job.bytes + bytes.length > job.size) return cancel('超出文件大小，已停止传输');
    if (native) {
      if (!native.write(job.id, btoa(String.fromCharCode(...bytes)))) return cancel('写入手机失败');
    } else job.parts.push(bytes);
    job.bytes += bytes.length;
    reply('ack '+job.bytes);
    if (performance.now() - lastDraw > 100 || job.bytes === job.size) update();
  }
  el('closeFiles').onclick = () => { panel.hidden = true; close(); };
  el('chooseFiles').onclick = () => picker.click();
  picker.onchange = () => {
    if (job || !picker.files.length) return;
    queue = Array.from(picker.files);
    total = queue.length;
    picker.value = '';
    next();
  };
  el('receiveFile').onclick = () => {
    if (!job?.incoming || job.accepted || job.picking) return;
    if (saved.has(job.name) && !confirm('本次已接收过同名文件，仍要再保存一份吗？')) return cancel();
    if (native) {
      job.picking = true;
      update();
      native.choose(job.id,job.name);
    } else { job.accepted = true; reply('accept'); update(); }
  };
  if (native) window.onSaveLocation = (id, ok) => {
    if (!job?.picking || job.id !== id) { native.abort(id); return; }
    if (!ok) return cancel();
    job.picking = false;
    job.accepted = true;
    reply('accept');
    update();
  };
  save.onclick = () => {
    if (!job?.ready) return;
    saved.add(job.name);
    const done = job;
    setTimeout(() => {
      if (job !== done) return;
      reply('done');
      complete('已交给浏览器保存 · ' + done.name, false, true);
    }, 0);
  };
  el('cancelFile').onclick = () => cancel();
  function reset() {
    clearJob();
    queue = [];
    only = false;
    note = '';
    panel.hidden = true;
    el('viewer').classList.remove('filesOnly');
    picker.value = '';
  }
  return {show,reset,chunk,message};
}
