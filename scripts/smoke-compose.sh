#!/usr/bin/env bash
# Runs one command in a session of the server that docker-compose.yml starts: only that shows that the server
# reaches the Docker host and gets a runtime image. The server has to be up already.
set -euo pipefail
url="${1:-ws://127.0.0.1:5000/ws/jsonrpc}"

node - "$url" <<'JS'
const url = process.argv[2];
const connect = async () => {
  for (let i = 0; ; i++) {
    try {
      return await new Promise((resolve, reject) => {
        const ws = new WebSocket(url);
        ws.onopen = () => resolve(ws);
        ws.onerror = () => reject(new Error(`no connection to ${url}`));
      });
    } catch (e) {
      if (i === 30) throw e;
      await new Promise(r => setTimeout(r, 1000));
    }
  }
};
const ws = await connect();
let id = 0;
const waiting = new Map();
ws.onmessage = m => { const r = JSON.parse(m.data); waiting.get(r.id)?.(r); };
const call = async (method, params) => {
  const answer = new Promise(resolve => waiting.set(++id, resolve));
  ws.send(JSON.stringify({ jsonrpc: '2.0', id, method, params }));
  const { result, error } = await answer;
  if (error) throw new Error(`${method}: ${JSON.stringify(error)}`);
  return result;
};
const session = await call('session.create', { language: 'python', runtimeType: 'Docker' });
console.log(JSON.stringify(session));
const ran = await call('session.execute', {
  sessionId: session.sessionId,
  command: { type: 'shell', command: 'python3', args: ['-c', 'print(6 * 7)'] },
});
console.log(JSON.stringify(ran));
await call('session.close', { sessionId: session.sessionId });
ws.close();
if (!JSON.stringify(ran).includes('42')) throw new Error('the command did not print 42');
JS
