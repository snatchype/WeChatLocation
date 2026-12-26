// 通过 WMPFDebugger 的 CDP 代理读取苍霞乐跑小程序的 wx storage。
// 输出一行 JSON: {"ok":true,"data":...} 或 {"ok":false,"err":"..."}
const APPID = process.argv[2] || 'wx1b7a84c10639ca51';
const PORT = process.argv[3] || '62000';
let ws;
let nextId = 1;
const pending = new Map();
const contexts = new Map();
let done = false;

function finish(obj, code) {
  if (done) return;
  done = true;
  process.stdout.write(JSON.stringify(obj) + '\n');
  try { if (ws) ws.close(); } catch (e) {}
  setTimeout(() => process.exit(code || 0), 150);
}

function send(method, params, timeoutMs) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    const timer = setTimeout(() => {
      pending.delete(id);
      reject(new Error('CDP 超时: ' + method));
    }, timeoutMs || 5000);
    pending.set(id, { resolve, reject, timer });
    try {
      ws.send(JSON.stringify({ id, method, params: params || {} }));
    } catch (e) {
      clearTimeout(timer);
      pending.delete(id);
      reject(e);
    }
  });
}

async function evaluate(contextId, expression, awaitPromise) {
  const r = await send('Runtime.evaluate', {
    contextId,
    expression,
    returnByValue: true,
    awaitPromise: !!awaitPromise,
    silent: true,
  }, 8000);
  if (r && r.exceptionDetails) {
    const desc = (r.exceptionDetails.exception && r.exceptionDetails.exception.description) ||
      r.exceptionDetails.text || 'JS 异常';
    throw new Error(desc);
  }
  return r && r.result ? r.result.value : undefined;
}

async function findAppContext() {
  for (const id of contexts.keys()) {
    try {
      const v = await evaluate(id, 'JSON.stringify({wx:typeof wx,page:typeof Page})', false);
      if (v && v.indexOf('"wx":"object"') >= 0 && v.indexOf('"page":"function"') >= 0) return id;
    } catch (e) {}
  }
  return null;
}

async function grabFrom(contextId) {
  const expr = `(async () => {
    const get = (key) => new Promise((resolve) => {
      try {
        if (typeof wx !== 'undefined' && wx.getStorage) {
          wx.getStorage({
            key,
            success: (r) => resolve({ ok: true, data: r.data }),
            fail: (e) => resolve({ ok: false, err: (e && (e.errMsg || e.message)) || String(e) }),
          });
          return;
        }
        resolve({ ok: false, err: 'no wx.getStorage' });
      } catch (e) { resolve({ ok: false, err: String(e) }); }
    });
    try {
      const user = await get('user');
      if (user.ok && user.data) return JSON.stringify(user);
      const login = await get('loginData');
      if (login.ok && login.data) return JSON.stringify(login);
      const keys = await new Promise((resolve) => {
        try {
          wx.getStorageInfo({
            success: (r) => resolve(r.keys || []),
            fail: () => resolve([]),
          });
        } catch (e) { resolve([]); }
      });
      return JSON.stringify({ ok: false, err: '未找到 user/loginData', keys });
    } catch (e) { return JSON.stringify({ ok: false, err: String(e) }); }
  })()`;
  const v = await evaluate(contextId, expr, true);
  if (typeof v === 'string') {
    try { return JSON.parse(v); } catch (e) { return { ok: false, err: '返回不是 JSON' }; }
  }
  return { ok: false, err: '没有返回值' };
}

async function run() {
  const deadline = Date.now() + 12000;
  let ctx = null;
  while (!ctx && Date.now() < deadline && !done) {
    ctx = await findAppContext();
    if (!ctx) await new Promise(r => setTimeout(r, 350));
  }
  if (!ctx) {
    finish({ ok: false, err: '没有找到小程序页面上下文，请确认苍霞乐跑已打开、服务已连接。' }, 1);
    return;
  }
  try {
    const result = await grabFrom(ctx);
    finish(result, result.ok ? 0 : 1);
  } catch (e) {
    finish({ ok: false, err: String(e) }, 1);
  }
}

try {
  ws = new WebSocket(`ws://127.0.0.1:${PORT}/${APPID}`);
  ws.onopen = () => {
    send('Runtime.enable', {}).catch(() => {});
    setTimeout(run, 500);
  };
  ws.onmessage = (ev) => {
    let m;
    try { m = JSON.parse(ev.data); } catch (e) { return; }
    if (m.id && pending.has(m.id)) {
      const p = pending.get(m.id);
      pending.delete(m.id);
      clearTimeout(p.timer);
      if (m.error) p.reject(new Error(JSON.stringify(m.error)));
      else p.resolve(m.result || {});
    } else if (m.method === 'Runtime.executionContextCreated' && m.params && m.params.context) {
      contexts.set(m.params.context.id, m.params.context);
    } else if (m.method === 'Runtime.executionContextDestroyed' && m.params) {
      contexts.delete(m.params.executionContextId);
    } else if (m.method === 'Runtime.executionContextsCleared') {
      contexts.clear();
    }
  };
  ws.onerror = () => {
    finish({ ok: false, err: '无法连接定位服务，请先在主窗口启动服务。' }, 1);
  };
  ws.onclose = () => {
    if (!done) finish({ ok: false, err: '定位服务连接已关闭。' }, 1);
  };
} catch (e) {
  finish({ ok: false, err: String(e) }, 1);
}
setTimeout(() => finish({ ok: false, err: '读取超时，请重新打开苍霞乐跑小程序后再试。' }, 1), 20000);
