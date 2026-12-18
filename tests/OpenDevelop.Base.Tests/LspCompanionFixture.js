// A language server named by its first argument ("main" or "lint"): it publishes one diagnostic for each document it has,
// formats by inserting its name at the start, and offers one code action that does the same.
const name = process.argv[2] || 'server';
let buffer = Buffer.alloc(0);
const range = (l1, c1, l2, c2) => ({ start: { line: l1, character: c1 }, end: { line: l2, character: c2 } });
const texts = {};
function send(value) {
  const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...value }));
  process.stdout.write(`Content-Length: ${body.length}\r\n\r\n`);
  process.stdout.write(body);
}
function publish(uri, version) {
  send({ method: 'textDocument/publishDiagnostics', params: { uri, version,
    diagnostics: [{ range: range(0, 0, 0, 1), severity: 2, source: name, message: `${name} sees ${texts[uri].length} characters` }] } });
}
const edit = uri => [{ range: range(0, 0, 0, 0), newText: name + ':' }];
const answers = {
  initialize: () => ({ capabilities: { textDocumentSync: { openClose: true, change: 1 }, documentFormattingProvider: true, codeActionProvider: true } }),
  'textDocument/formatting': p => edit(p.textDocument.uri),
  'textDocument/codeAction': p => [{ title: `${name} fix`, kind: 'quickfix', edit: { changes: { [p.textDocument.uri]: edit(p.textDocument.uri) } } }],
  shutdown: () => null,
};
function receive(message) {
  if (message.method === 'exit') process.exit(0);
  if (message.method === 'textDocument/didOpen') {
    const d = message.params.textDocument;
    texts[d.uri] = d.text;
    publish(d.uri, d.version);
  }
  if (message.method === 'textDocument/didChange') {
    const d = message.params.textDocument;
    texts[d.uri] = message.params.contentChanges[message.params.contentChanges.length - 1].text;
    publish(d.uri, d.version);
  }
  if (message.method === 'textDocument/didClose') delete texts[message.params.textDocument.uri];
  if (message.id !== undefined && message.method) send({ id: message.id, result: answers[message.method] ? answers[message.method](message.params) : null });
}
process.stdin.on('data', chunk => {
  buffer = Buffer.concat([buffer, chunk]);
  while (true) {
    const end = buffer.indexOf('\r\n\r\n');
    if (end < 0) return;
    const length = Number(/Content-Length:\s*(\d+)/i.exec(buffer.subarray(0, end).toString())[1]);
    if (buffer.length < end + 4 + length) return;
    const message = JSON.parse(buffer.subarray(end + 4, end + 4 + length));
    buffer = buffer.subarray(end + 4 + length);
    receive(message);
  }
});
