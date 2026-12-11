const readline = require('readline');
let buffer = Buffer.alloc(0);
let text = '';
// Started with "incremental", the fixture declares TextDocumentSyncKind.Incremental and applies
// ranged changes itself, splitting lines the way the protocol defines them.
const incremental = process.argv.includes('incremental');
let rangedChanges = 0;
function offsetAt(position) {
  let line = 0, index = 0;
  while (line < position.line && index < text.length) {
    const c = text[index++];
    if (c === '\n') line++;
    else if (c === '\r') { if (text[index] === '\n') index++; line++; }
  }
  return index + position.character;
}
function applyChange(change) {
  if (!change.range) { text = change.text; return; }
  rangedChanges++;
  const start = offsetAt(change.range.start), end = offsetAt(change.range.end);
  text = text.slice(0, start) + change.text + text.slice(end);
}
function send(value) {
  const body = Buffer.from(JSON.stringify(value));
  process.stdout.write(`Content-Length: ${body.length}\r\n\r\n`);
  process.stdout.write(body);
}
process.stdin.on('data', chunk => {
  buffer = Buffer.concat([buffer, chunk]);
  while (true) {
    const end = buffer.indexOf('\r\n\r\n');
    if (end < 0) return;
    const match = /Content-Length:\s*(\d+)/i.exec(buffer.subarray(0, end).toString());
    if (!match || buffer.length < end + 4 + Number(match[1])) return;
    const length = Number(match[1]);
    const message = JSON.parse(buffer.subarray(end + 4, end + 4 + length));
    buffer = buffer.subarray(end + 4 + length);
    if (message.method === 'initialize') {
      send({ jsonrpc: '2.0', id: message.id, result: { capabilities: incremental ? { textDocumentSync: { openClose: true, change: 2 } } : {} } });
      send({ jsonrpc: '2.0', id: 901, method: 'razor/updateHtml', params: { textDocument: { uri: 'file:///Counter.razor' }, checksum: 'abc', text: '<p>test</p>' } });
      send({ jsonrpc: '2.0', method: 'textDocument/publishDiagnostics', params: { uri: 'file:///Counter.razor', diagnostics: [] } });
    }
    if (message.id === 901 && message.result) send({ jsonrpc: '2.0', method: 'window/logMessage', params: { type: 3, message: 'callback received' } });
    if (message.method === 'textDocument/didOpen') text = message.params.textDocument.text;
    if (message.method === 'textDocument/didChange') message.params.contentChanges.forEach(applyChange);
    if (message.method === 'textDocument/documentSymbol') send({ jsonrpc: '2.0', id: message.id, result: Array.from({ length: 17 }, (_, index) => ({ name: `Widget${index}`, kind: 5, range: { start: { line: 1, character: 2 }, end: { line: 1, character: 8 } }, selectionRange: { start: { line: 1, character: 2 }, end: { line: 1, character: 8 } } })) });
    if (message.method === 'textDocument/references') send({ jsonrpc: '2.0', id: message.id, result: message.params.position.line === 1 && message.params.position.character === 2 ? [{ uri: message.params.textDocument.uri, range: { start: message.params.position, end: message.params.position } }] : [] });
    // Like the Razor server: no items without a completion context.
    if (message.method === 'textDocument/completion') send({ jsonrpc: '2.0', id: message.id, result: message.params.context && message.params.context.triggerKind === 1 ? [{ label: 'currentCount' }] : null });
    if (message.method === 'test/echo') send({ jsonrpc: '2.0', id: message.id, result: { text, rangedChanges, request: message.params, pid: process.pid } });
    if (message.method === 'shutdown') send({ jsonrpc: '2.0', id: message.id, result: null });
    if (message.method === 'exit') process.exit(0);
  }
});
