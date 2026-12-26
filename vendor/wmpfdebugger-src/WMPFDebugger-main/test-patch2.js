const WebSocket = require('ws');

const appId = process.argv[2] || 'wx7643d5f831302ab0';
const ws = new WebSocket(`ws://127.0.0.1:62000/${appId}`);
let seq = 0;
const pending = new Map();
const contexts = new Map();

function call(method, params, meta = {}) {
  const id = ++seq;
  pending.set(id, { method, ...meta });
  ws.send(JSON.stringify({ id, method, params }));
  return id;
}

function evalExpr(contextId, expression, meta = {}, awaitPromise = false) {
  return call('Runtime.evaluate', {
    contextId,
    expression,
    returnByValue: true,
    awaitPromise
  }, { kind: 'eval', contextId, ...meta });
}

const probeExpr = `JSON.stringify({
  wx: typeof wx,
  page: typeof Page,
  getApp: typeof getApp,
  getLocation: typeof wx === 'object' ? typeof wx.getLocation : null,
  getFuzzyLocation: typeof wx === 'object' ? typeof wx.getFuzzyLocation : null,
  keys: typeof wx === 'object' ? Object.keys(wx).filter(k => /location/i.test(k)) : null
})`;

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
  return JSON.stringify({ patched: wx.getLocation !== prev, type: typeof wx.getLocation, str: String(wx.getLocation).slice(0, 160) });
})()`;

const testExpr = `new Promise(resolve => {
  try {
    const t = setTimeout(() => resolve(JSON.stringify({ timeout: true })), 1500);
    wx.getLocation({
      type: 'wgs84',
      success: r => { clearTimeout(t); resolve(JSON.stringify({ ok: true, r })); },
      fail: e => { clearTimeout(t); resolve(JSON.stringify({ ok: false, e })); },
    });
  } catch (e) { resolve(JSON.stringify({ thrown: String(e) })); }
})`;

const candidates = [];
let tested = 0;

ws.on('open', () => {
  call('Runtime.enable', {});
});

ws.on('message', (data) => {
  let msg;
  try { msg = JSON.parse(data.toString()); } catch { return; }
  if (msg.method === 'Runtime.executionContextCreated') {
    const c = msg.params.context;
    contexts.set(c.id, c);
    evalExpr(c.id, probeExpr, { kind: 'probe' });
    return;
  }
  if (msg.method === 'Runtime.executionContextsCleared') {
    contexts.clear();
    return;
  }
  if (!msg.id || !pending.has(msg.id)) return;
  const info = pending.get(msg.id);
  pending.delete(msg.id);
  const value = msg.result && msg.result.result && msg.result.result.value;

  if (info.kind === 'probe') {
    let parsed = null;
    try { parsed = JSON.parse(value); } catch {}
    console.log('PROBE ctx', info.contextId, value);
    if (parsed && parsed.wx === 'object' && parsed.getLocation === 'function' && parsed.page === 'function') {
      candidates.push(info.contextId);
      setTimeout(() => {
        evalExpr(info.contextId, patchExpr, { kind: 'patch-apply', contextId: info.contextId });
      }, 100);
    }
  } else if (info.kind === 'eval' && info.contextId === undefined) {
    // patch apply result comes through with contextId preserved below
  } else if (info.kind === 'patch-apply' || info.kind === 'patch') {
    console.log('PATCH ctx', info.contextId, value);
    evalExpr(info.contextId, testExpr, { kind: 'test' }, true);
  } else if (info.kind === 'test') {
    console.log('TEST ctx', info.contextId, value);
    tested++;
    if (tested >= candidates.length) setTimeout(() => process.exit(0), 200);
  } else if (msg.error) {
    console.log('CDP ERROR', info.kind, info.contextId, JSON.stringify(msg.error));
  }
});

ws.on('error', (e) => { console.error('ERR', e.message); process.exit(1); });
setTimeout(() => process.exit(0), 7000);
