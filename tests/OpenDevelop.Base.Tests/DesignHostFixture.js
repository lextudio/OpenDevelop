// A design host that is not a .NET program: the smallest one that opens a document.
const net = require('net');
const argument = name => process.argv[process.argv.indexOf(name) + 1];
const token = argument('--token');
let buffer = Buffer.alloc(0), sessionId = '';
const socket = net.connect(Number(argument('--port')), '127.0.0.1');
function send(message) {
  const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...message }));
  socket.write(`Content-Length: ${body.length}\r\n\r\n`);
  socket.write(body);
}
function answer(method, params) {
  if (method === 'initialize') {
    if (params.token !== token) throw new Error('wrong token');
    sessionId = params.sessionId;
    return { ProtocolVersion: params.protocolVersion, Runtime: 'fixture', ProcessId: process.pid, SessionId: sessionId,
      Capabilities: { Runtime: 'fixture', Toolbox: [{ Name: 'TButton', TypeName: 'TButton', Category: 'Standard' }] } };
  }
  if (method === 'session/open') {
    const snapshot = params.request.Snapshot;
    return { SessionId: sessionId, DocumentId: snapshot.DocumentId, Version: snapshot.Version, Accepted: true,
      RootType: snapshot.Files[0].Text, Tree: { Id: 'Form1', Type: 'TForm1', Width: 320.5, Height: 240 } };
  }
  return null;
}
socket.on('data', data => {
  buffer = Buffer.concat([buffer, data]);
  while (true) {
    const end = buffer.indexOf('\r\n\r\n');
    if (end < 0) return;
    const length = Number(/Content-Length: *(\d+)/i.exec(buffer.toString('ascii', 0, end))[1]);
    if (buffer.length < end + 4 + length) return;
    const message = JSON.parse(buffer.toString('utf8', end + 4, end + 4 + length));
    buffer = buffer.subarray(end + 4 + length);
    if (message.id === undefined) continue;
    try { send({ id: message.id, result: answer(message.method, message.params) }); }
    catch (error) { send({ id: message.id, error: { code: -32000, message: error.message } }); }
    if (message.method === 'shutdown') socket.end();
  }
});
socket.on('close', () => process.exit(0));
