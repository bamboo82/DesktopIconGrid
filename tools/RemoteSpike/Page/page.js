'use strict';
const $ = id => document.getElementById(id);
let socket = null;
let open = false;
let installPrompt = false;
let pongs = new Map();

addEventListener('beforeinstallprompt', () => { installPrompt = true; });

const status = text => { $('status').textContent = text; };
const send = message => { if (socket && socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message)); };
const wait = ms => new Promise(done => setTimeout(done, ms));

function connect() {
  open = false;
  socket = new WebSocket(`wss://${location.host}/ws`);
  socket.onopen = () => { $('enter').hidden = false; $('tools').hidden = true; status('已連上電腦，請輸入數字'); };
  socket.onclose = () => { $('tools').hidden = true; $('enter').hidden = true; status('沒有連線。重新整理這一頁再試一次'); };
  socket.onmessage = event => {
    const message = JSON.parse(event.data);
    switch (message.type) {
      case 'ok': open = true; $('enter').hidden = true; $('tools').hidden = false; status('可以用了。從 1 開始，一次一個'); stayAwake(); break;
      case 'wrong': $('code').value = ''; status('數字不對，請看電腦上現在的數字'); break;
      case 'shut': status('錯太多次，請在電腦上重新開啟程式'); break;
      case 'busy': status('已經有另一支手機連著'); break;
      case 'say': $('say').textContent = message.text; $('ask').hidden = true; break;
      case 'ask': $('say').textContent = message.text; $('ask').hidden = false; break;
      case 'result': { const line = document.createElement('li'); line.textContent = message.text; $('results').append(line); break; }
      case 'pong': { const done = pongs.get(message.n); pongs.delete(message.n); if (done) done(performance.now()); break; }
    }
  };
}

$('enter').onsubmit = event => { event.preventDefault(); send({ type: 'code', code: $('code').value.trim() }); };
$('type').onsubmit = event => { event.preventDefault(); if ($('text').value) send({ type: 'text', text: $('text').value }); $('text').value = ''; };

// The pad: distances summed and sent once a frame; a touch that hardly moved is a click.
let last = null, moved = 0, dx = 0, dy = 0, began = 0, queued = false;
const flush = () => { queued = false; if (dx || dy) { send({ type: 'move', x: dx, y: dy }); dx = dy = 0; } };
$('pad').onpointerdown = event => { $('pad').setPointerCapture(event.pointerId); last = event; moved = 0; began = event.timeStamp; };
$('pad').onpointermove = event => {
  if (!last || last.pointerId !== event.pointerId) return;
  dx += event.clientX - last.clientX; dy += event.clientY - last.clientY;
  moved += Math.abs(event.clientX - last.clientX) + Math.abs(event.clientY - last.clientY);
  last = event;
  if (!queued) { queued = true; requestAnimationFrame(flush); }
};
$('pad').onpointerup = event => { if (last && moved < 8 && event.timeStamp - began < 300) send({ type: 'tap' }); last = null; };
$('pad').onpointercancel = () => { last = null; };

for (const [id, yes] of [['yes', true], ['no', false]]) {
  $(id).onclick = () => { $('ask').hidden = true; send({ type: 'answer', yes }); };
}

// The PC's tests take minutes; a phone that turns its screen off drops the connection.
async function stayAwake() {
  try { await navigator.wakeLock.request('screen'); } catch { /* test 1 tells */ }
}

async function tried(action) {
  try { return await action(); } catch (error) { return error && error.name ? error.name : 'failed'; }
}

// 1: what works on the phone under this certificate, then the round trip.
$('t1').onclick = async () => {
  $('say').textContent = '檢查中；手機若問剪貼簿的權限，請允許';
  const facts = { type: 'facts', secure: isSecureContext, standalone: matchMedia('(display-mode: standalone)').matches };
  facts.clipboardWrite = await tried(async () => { await navigator.clipboard.writeText('RemoteSpike'); return 'ok'; });
  facts.clipboardRead = await tried(async () => (await navigator.clipboard.readText()) === 'RemoteSpike' ? 'ok' : 'other');
  facts.wakeLock = await tried(async () => { const lock = await navigator.wakeLock.request('screen'); await lock.release(); return 'ok'; });
  facts.gyroscope = await tried(async () => {
    let events = 0;
    const seen = event => { if (event.beta !== null) events++; };
    addEventListener('deviceorientation', seen);
    await wait(1500);
    removeEventListener('deviceorientation', seen);
    return events > 0 ? 'ok' : 'no-events';
  });
  facts.serviceWorker = await tried(async () => { await navigator.serviceWorker.register('/sw.js'); return 'ok'; });
  facts.install = installPrompt ? 'offered' : 'not-offered';
  const chrome = /Chrome\/(\d+)/.exec(navigator.userAgent);
  const android = /Android (\d+)/.exec(navigator.userAgent);
  facts.chrome = chrome ? Number(chrome[1]) : 0;
  facts.android = android ? Number(android[1]) : 0;
  send(facts);

  const times = [];
  for (let n = 0; n < 200 && open && socket.readyState === WebSocket.OPEN; n++) {
    const start = performance.now();
    const end = await Promise.race([new Promise(done => { pongs.set(n, done); send({ type: 'ping', n }); }), wait(5000).then(() => null)]);
    times.push(end === null ? 5000 : end - start);
    await wait(20);
  }
  times.sort((a, b) => a - b);
  if (times.length === 200) send({ type: 'rtt', median: times[100], p95: times[190], worst: times[199] });
};

for (const [id, name] of [['t2', 'input'], ['t3', 'windows'], ['t4', 'youtube']]) {
  $(id).onclick = () => send({ type: 'run', test: name });
}

connect();
