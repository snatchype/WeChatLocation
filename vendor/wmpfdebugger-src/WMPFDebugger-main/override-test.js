const WebSocket = require('ws');

const appId = process.argv[2] || 'wx7643d5f831302ab0';
const ws = new WebSocket(`ws://127.0.0.1:62000/${appId}`);
let seq = 0;
const pending = new Map();

function call(method, params) {
  const id = ++seq;
  pending.set(id, method);
  ws.send(JSON.stringify({ id, method, params }));
}

const patchExpr = `(() => {
  if (typeof wx !== 'object') return 'no wx';
  const fake = { latitude: 39.9042, longitude: 116.4074, speed: 0, accuracy: 10, altitude: 50, verticalAccuracy: 10, horizontalAccuracy: 10 };
  const loc = Object.assign({ errMsg: 'getLocation:ok' }, fake);
  const prev = wx.getLocation;
  wx.getLocation = function(opts = {}) {
    setTimeout(() => {
      if (typeof opts.success === 'function') opts.success(loc);
      if (typeof opts.complete === 'function') opts.complete(loc);
    }, 0);
  };
  globalThis.__wxLocOverride = fake;
  return JSON.stringify({ patched: wx.getLocation !== prev, type: typeof wx.getLocation, fns: Object.keys(wx).filter(k => /location/i.test(k)) });
})()`;

const testExpr = `new Promise(resolve => {
  try {
    wx.getLocation({
      type: 'wgs84',
      success: r => resolve(JSON.stringify({ ok: true, r })),
      fail: e => resolve(JSON.stringify({ ok: false, e })),
    });
  } catch (e) { resolve(JSON.stringify({ thrown: String(e) })); }
})`;

ws.on('open', () => {
  call('Runtime.enable', {});
  setTimeout(() => {
    call('Runtime.evaluate', { contextId: 3, expression: patchExpr, returnByValue: true });
    call('Runtime.evaluate', { contextId: 3, expression: testExpr, awaitPromise: true, returnByValue: true });
    call('Runtime.evaluate', { contextId: 5, expression: patchExpr, returnByValue: true });
    call('Runtime.evaluate', { contextId: 5, expression: testExpr, awaitPromise: true, returnByValue: true });
  }, 800);
});

ws.on('message', (data) => {
  let msg;
  try { msg = JSON.parse(data.toString()); } catch { return; }
  if (msg.id && pending.has(msg.id)) {
    const method = pending.get(msg.id);
    console.log(method, msg.id, JSON.stringify(msg.result || msg.error).slice(0, 2000));
    pending.delete(msg.id);
  }
});

ws.on('error', (e) => console.error('ERR', e.message));

setTimeout(() => process.exit(0), 4000);
