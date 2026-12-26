const WebSocket = require('ws');

const appId = process.argv[2] || 'wx7643d5f831302ab0';
const url = `ws://127.0.0.1:62000/${appId}`;
const ws = new WebSocket(url);
const contexts = new Map();
let seq = 0;

function send(method, params) {
  const id = ++seq;
  console.log('->', id, method, JSON.stringify(params));
  ws.send(JSON.stringify({ id, method, params }));
}

function inspectContexts() {
  for (const [id, info] of contexts) {
    send('Runtime.evaluate', {
      contextId: id,
      expression: `JSON.stringify({
        wx: typeof wx,
        getLocation: typeof wx === 'object' ? typeof wx.getLocation : null,
        getFuzzyLocation: typeof wx === 'object' ? typeof wx.getFuzzyLocation : null,
        locFns: typeof wx === 'object' ? Object.keys(wx).filter(k => /location|Location/i.test(k)) : null,
        selfKeys: Object.keys(globalThis).length,
        firstKeys: Object.keys(globalThis).slice(0, 30)
      })`,
      returnByValue: true
    });
  }
}

ws.on('open', () => {
  console.log('connected', url);
  send('Runtime.enable', {});
  setTimeout(inspectContexts, 1200);
});

ws.on('message', (data) => {
  let msg;
  try { msg = JSON.parse(data.toString()); } catch { return; }

  if (msg.method === 'Runtime.executionContextCreated') {
    const c = msg.params.context;
    contexts.set(c.id, c);
    console.log('CONTEXT', c.id, 'origin=' + c.origin, 'name=' + c.name, JSON.stringify(c.auxData));
    return;
  }
  if (msg.method === 'Runtime.executionContextsCleared') {
    contexts.clear();
    console.log('CONTEXTS CLEARED');
    return;
  }
  if (msg.method === 'Runtime.consoleAPICalled' || msg.method === 'Log.entryAdded') return;
  if (msg.method) {
    return;
  }
  if (msg.id && msg.result && msg.result.result && msg.result.result.value !== undefined) {
    console.log('RESULT', msg.id, msg.result.result.value);
  } else if (msg.error) {
    console.log('ERROR', msg.id, JSON.stringify(msg.error));
  }
});

ws.on('error', (e) => console.error('ERR', e.message));
ws.on('close', (c) => console.log('closed', c));

setTimeout(() => process.exit(0), Number(process.argv[3] || 5000));
