const readline = require('readline');
let buffer = Buffer.alloc(0);
let text = '';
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
      send({ jsonrpc: '2.0', id: message.id, result: { capabilities: {} } });
      send({ jsonrpc: '2.0', id: 901, method: 'razor/updateHtml', params: { textDocument: { uri: 'file:///Counter.razor' }, checksum: 'abc', text: '<p>test</p>' } });
      send({ jsonrpc: '2.0', method: 'textDocument/publishDiagnostics', params: { uri: 'file:///Counter.razor', diagnostics: [] } });
    }
    if (message.id === 901 && message.result) send({ jsonrpc: '2.0', method: 'window/logMessage', params: { type: 3, message: 'callback received' } });
    if (message.method === 'textDocument/didOpen') text = message.params.textDocument.text;
    if (message.method === 'textDocument/didChange') text = message.params.contentChanges[0].text;
    if (message.method === 'test/echo') send({ jsonrpc: '2.0', id: message.id, result: { text, request: message.params } });
    if (message.method === 'shutdown') send({ jsonrpc: '2.0', id: message.id, result: null });
    if (message.method === 'exit') process.exit(0);
  }
});
