const readline = require('readline');
let buffer = Buffer.alloc(0);
let text = '';
// Started with "incremental", the fixture declares TextDocumentSyncKind.Incremental and applies
// ranged changes itself, splitting lines the way the protocol defines them.
const incremental = process.argv.includes('incremental');
let rangedChanges = 0;
// "edits": a server that prepares renames, resolves code actions and runs a command which sends workspace/applyEdit.
// "rename": a server that renames without textDocument/prepareRename.
const edits = process.argv.includes('edits'), renameOnly = process.argv.includes('rename');
// "inactive": like clangd, a server with semantic tokens that reports the lines the preprocessor leaves out as
// textDocument/inactiveRegions, to a client that declares inactiveRegionsCapabilities.
const inactive = process.argv.includes('inactive');
let inactiveRegions = false;
// "pull": like Roslyn's server, diagnostics only when asked (textDocument/diagnostic), and refresh requests after didOpen
// to a client that declares it supports them.
const pull = process.argv.includes('pull');
let refreshes = null, lastPull = null, pullTags = false;
let uri = '', applied = null, executeId = 0;
const word = { start: { line: 0, character: 5 }, end: { line: 0, character: 14 } };
const change = newText => ({ changes: { [uri]: [{ range: word, newText }] } });
function onEdits(message) {
  const reply = result => send({ jsonrpc: '2.0', id: message.id, result });
  if (message.method === 'textDocument/didOpen') {
    uri = message.params.textDocument.uri;
    const diagnostic = (line, data) => ({ range: { start: { line, character: 5 }, end: { line, character: 14 } }, message: 'bad', code: 7, data });
    send({ jsonrpc: '2.0', method: 'textDocument/publishDiagnostics', params: { uri, diagnostics: [diagnostic(0, 'first'), diagnostic(1, 'second')] } });
  }
  if (message.method === 'textDocument/prepareRename') reply(message.params.position.line === 0 ? { range: word } : null);
  if (message.method === 'textDocument/rename') reply(change(message.params.newName));
  if (message.method === 'textDocument/codeAction') reply([
    { title: 'literal ' + message.params.context.diagnostics.map(d => d.data).join(), kind: 'quickfix', isPreferred: true, edit: change('literal') },
    { title: 'lazy', kind: 'quickfix', data: 'lazy' },
    { title: 'command', command: { title: 'command', command: 'test.fix', arguments: ['fixed'] } },
    { title: 'bare', command: 'test.fix', arguments: ['bare'] },
    { title: 'client only', command: { title: 'x', command: 'editor.extension.command' } },
    { title: 'disabled', disabled: { reason: 'no' }, edit: change('no') },
  ]);
  if (message.method === 'codeAction/resolve') reply({ ...message.params, edit: change('resolved ' + message.params.data) });
  if (message.method === 'workspace/executeCommand') {
    executeId = message.id;
    send({ jsonrpc: '2.0', id: 902, method: 'workspace/applyEdit', params: { edit: change(message.params.arguments[0]) } });
  }
  if (message.id === 902 && message.result) { applied = message.result.applied; send({ jsonrpc: '2.0', id: executeId, result: applied }); }
}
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
    if (message.method === 'initialize' && pull) {
      refreshes = message.params.capabilities.workspace || {};
      // Like TypeScript's server: tags only for a client that declares them for pulled diagnostics.
      const pulled = (message.params.capabilities.textDocument || {}).diagnostic || {};
      pullTags = !!(pulled.tagSupport && pulled.tagSupport.valueSet.includes(1));
      send({ jsonrpc: '2.0', id: message.id, result: { capabilities: { diagnosticProvider: { identifier: 'fixture', interFileDependencies: false, workspaceDiagnostics: false } } } });
      continue;
    }
    if (pull && message.method === 'textDocument/didOpen') {
      if (refreshes.diagnostics && refreshes.diagnostics.refreshSupport) send({ jsonrpc: '2.0', id: 903, method: 'workspace/diagnostic/refresh' });
      if (refreshes.semanticTokens && refreshes.semanticTokens.refreshSupport) send({ jsonrpc: '2.0', id: 904, method: 'workspace/semanticTokens/refresh' });
    }
    if (pull && message.method === 'textDocument/diagnostic') {
      lastPull = message.params;
      const unused = { range: { start: { line: 0, character: 0 }, end: { line: 0, character: 5 } }, message: 'unused', severity: 4, tags: pullTags ? [1, 2147483642] : undefined };
      send({ jsonrpc: '2.0', id: message.id, result: message.params.previousResultId === 'r1' ? { kind: 'unchanged', resultId: 'r1' } : { kind: 'full', resultId: 'r1', items: [unused] } });
    }
    if (message.method === 'initialize' && inactive) {
      const capabilities = message.params.capabilities.textDocument || {};
      inactiveRegions = !!(capabilities.inactiveRegionsCapabilities && capabilities.inactiveRegionsCapabilities.inactiveRegions);
      send({ jsonrpc: '2.0', id: message.id, result: { capabilities: { semanticTokensProvider: { legend: { tokenTypes: ['keyword'], tokenModifiers: [] }, full: true } } } });
      continue;
    }
    if (inactive && message.method === 'textDocument/didOpen' && inactiveRegions) {
      // Line 1 whole, its end given past the end of the line, as servers do.
      const region = { start: { line: 1, character: 0 }, end: { line: 1, character: 999 } };
      send({ jsonrpc: '2.0', method: 'textDocument/inactiveRegions', params: { textDocument: { uri: message.params.textDocument.uri }, regions: [region] } });
    }
    // A keyword token inside the inactive line: line 1, characters 0-3.
    if (inactive && message.method === 'textDocument/semanticTokens/full') send({ jsonrpc: '2.0', id: message.id, result: { data: [1, 0, 3, 0, 0] } });
    if (message.method === 'initialize') {
      send({ jsonrpc: '2.0', id: message.id, result: { capabilities: edits ? { renameProvider: { prepareProvider: true }, codeActionProvider: { resolveProvider: true }, executeCommandProvider: { commands: ['test.fix'] } } : renameOnly ? { renameProvider: true } : incremental ? { textDocumentSync: { openClose: true, change: 2 } } : {} } });
      send({ jsonrpc: '2.0', id: 901, method: 'razor/updateHtml', params: { textDocument: { uri: 'file:///Counter.razor' }, checksum: 'abc', text: '<p>test</p>' } });
      send({ jsonrpc: '2.0', method: 'textDocument/publishDiagnostics', params: { uri: 'file:///Counter.razor', diagnostics: [] } });
    }
    if (edits) onEdits(message);
    if (message.id === 901 && message.result) send({ jsonrpc: '2.0', method: 'window/logMessage', params: { type: 3, message: 'callback received' } });
    if (message.method === 'textDocument/didOpen') text = message.params.textDocument.text;
    if (message.method === 'textDocument/didChange') message.params.contentChanges.forEach(applyChange);
    if (message.method === 'textDocument/documentSymbol') send({ jsonrpc: '2.0', id: message.id, result: Array.from({ length: 17 }, (_, index) => ({ name: `Widget${index}`, kind: 5, range: { start: { line: 1, character: 2 }, end: { line: 1, character: 8 } }, selectionRange: { start: { line: 1, character: 2 }, end: { line: 1, character: 8 } } })) });
    if (message.method === 'textDocument/references') send({ jsonrpc: '2.0', id: message.id, result: message.params.position.line === 1 && message.params.position.character === 2 ? [{ line: 0, character: 6 }, message.params.position].map(start => ({ uri: message.params.textDocument.uri, range: { start, end: start } })) : [] });
    // Like the Razor server: no items without a completion context.
    if (message.method === 'textDocument/completion') send({ jsonrpc: '2.0', id: message.id, result: message.params.context && message.params.context.triggerKind === 1 ? [{ label: 'currentCount' }] : null });
    if (message.method === 'test/echo') send({ jsonrpc: '2.0', id: message.id, result: { text, rangedChanges, request: message.params, pid: process.pid, lastPull, environment: { added: process.env.OD_LSP_ADDED, removed: process.env.OD_LSP_REMOVED, replaced: process.env.OD_LSP_REPLACED } } });
    if (message.method === 'shutdown') send({ jsonrpc: '2.0', id: message.id, result: null });
    if (message.method === 'exit') process.exit(0);
  }
});
