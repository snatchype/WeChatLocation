const WebSocket = require('ws');

const appId = process.argv[2] || 'wx7643d5f831302ab0';
const url = `ws://127.0.0.1:62000/${appId}`;
const ws = new WebSocket(url);
let seq = 0;

function send(method, params) {
  const id = ++seq;
  console.log('->', id, method, JSON.stringify(params));
  ws.send(JSON.stringify({ id, method, params }));
}

ws.on('open', () => {
  console.log('connected', url);
  send('Runtime.enable', {});
  send('Runtime.evaluate', {
    expression: `JSON.stringify({
      wxType: typeof wx,
      wxKeys: typeof wx === 'object' ? Object.keys(wx).slice(0, 40) : null,
      getLocationType: typeof wx === 'object' ? typeof wx.getLocation : null,
      getLocationStr: typeof wx === 'object' && wx.getLocation ? String(wx.getLocation).slice(0, 500) : null,
      getUserInfo: typeof wx === 'object' ? Object.keys(wx).filter(k=>/location|Location/i.test(k)) : null,
      globalKeys: Object.keys(globalThis).slice(0, 80)
    })`,
    returnByValue: true
  });
});

ws.on('message', (data) => {
  const s = data.toString();
  console.log('<-', s.slice(0, 4000));
});

ws.on('error', (e) => console.error('ERR', e));
ws.on('close', (c, r) => console.log('closed', c, r.toString()));

setTimeout(() => process.exit(0), Number(process.argv[3] || 5000));
