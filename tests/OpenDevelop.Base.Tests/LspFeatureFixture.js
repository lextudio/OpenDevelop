// A language server with one fixed answer for each editor feature. Its document is "call(one, two)\nsecond line\nthird\n".
let buffer = Buffer.alloc(0), uri = '', asked = {}, next = 900;
const waiting = new Map();
const range = (l1, c1, l2, c2) => ({ start: { line: l1, character: c1 }, end: { line: l2, character: c2 } });
const typed = p => range(p.position.line, 0, p.position.line, p.position.character);
const markdown = value => ({ kind: 'markdown', value });
function send(value) {
  const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...value }));
  process.stdout.write(`Content-Length: ${body.length}\r\n\r\n`);
  process.stdout.write(body);
}
const ask = (method, params) => new Promise(resolve => { waiting.set(++next, resolve); send({ id: next, method, params }); });
const item = name => ({ name, kind: 12, uri, range: range(1, 0, 1, 6), selectionRange: range(1, 0, 1, 6), detail: 'detail' });
const answers = {
  initialize: p => (asked.folders = p.workspaceFolders.map(f => f.uri), asked.client = p.clientInfo, { capabilities: {
    textDocumentSync: { openClose: true, change: 1, save: { includeText: true } },
    completionProvider: { triggerCharacters: ['$', 'ab'], resolveProvider: true, allCommitCharacters: ['(', ';'] },
    signatureHelpProvider: { triggerCharacters: ['('], retriggerCharacters: [','] },
    documentHighlightProvider: true, foldingRangeProvider: true, inlayHintProvider: {},
    documentLinkProvider: { resolveProvider: true }, implementationProvider: true, typeDefinitionProvider: true,
    callHierarchyProvider: true, typeHierarchyProvider: true, workspaceSymbolProvider: true,
    documentOnTypeFormattingProvider: { firstTriggerCharacter: '}', moreTriggerCharacter: [';', '\n'] }, renameProvider: true } }),
  'textDocument/completion': p => ({ isIncomplete: true, items: [
    { label: 'second', sortText: '2', kind: 3, labelDetails: { detail: '(x)', description: 'mod' }, tags: [1], detail: 'whole\ntext', commitCharacters: ['.'],
      textEdit: { insert: typed(p), replace: range(0, 0, 0, 9), newText: 'second-item' } },
    { label: 'first', sortText: '1', filterText: '$call', kind: 14, detail: 'kind ' + p.context.triggerKind, documentation: 'a*b', preselect: true,
      insertTextFormat: 2, textEdit: { range: typed(p), newText: 'first(${1:x})$0' } } ] }),
  'completionItem/resolve': p => ({ ...p, documentation: markdown('**resolved**'), additionalTextEdits: [{ range: range(0, 0, 0, 0), newText: 'import\n' }] }),
  'textDocument/signatureHelp': () => ({ activeSignature: 1, activeParameter: 1, signatures: [
    { label: 'call()' },
    { label: 'call(o, one)', documentation: markdown('Calls.'), parameters: [{ label: 'o' }, { label: 'one', documentation: 'The one.' }] },
    { label: 'call(x, yy)', activeParameter: 0, parameters: [{ label: [5, 6] }, { label: [8, 10] }] } ] }),
  'textDocument/documentHighlight': () => [{ range: range(0, 0, 0, 4) }, { range: range(1, 0, 1, 6), kind: 2 }],
  'textDocument/foldingRange': () => [{ startLine: 0, endLine: 2 }, { startLine: 1, startCharacter: 3, endLine: 2, endCharacter: 2 }],
  'textDocument/inlayHint': () => [{ position: { line: 0, character: 5 }, label: 'first:', paddingRight: true }, { position: { line: 0, character: 10 }, label: [{ value: 'sec' }, { value: 'ond:' }] }],
  'textDocument/documentLink': () => [{ range: range(1, 0, 1, 6), target: 'https://example.com/' }, { range: range(2, 0, 2, 5), data: 1 }],
  'documentLink/resolve': p => ({ ...p, target: uri }),
  // Only the second line names something with a definition.
  'textDocument/definition': p => p.position.line === 1 ? [{ uri, range: range(1, 0, 1, 6) }] : null,
  'textDocument/implementation': () => [{ targetUri: uri, targetRange: range(1, 0, 2, 0), targetSelectionRange: range(1, 0, 1, 6) }],
  'textDocument/typeDefinition': () => ({ uri, range: range(2, 0, 2, 5) }),
  'textDocument/prepareCallHierarchy': () => [item('call')],
  'callHierarchy/incomingCalls': p => [{ from: item('caller of ' + p.item.name), fromRanges: [range(1, 2, 1, 4), range(2, 0, 2, 1)] }],
  'callHierarchy/outgoingCalls': () => [{ to: item('callee'), fromRanges: [range(0, 0, 0, 1)] }],
  'textDocument/prepareTypeHierarchy': () => [item('Type')],
  'typeHierarchy/supertypes': () => [item('Base')], 'typeHierarchy/subtypes': () => [item('Derived')],
  'workspace/symbol': p => [{ name: p.query + 'Symbol', kind: 12, containerName: 'box', location: { uri, range: range(1, 0, 1, 6) } }],
  'textDocument/onTypeFormatting': p => [{ range: range(0, 0, 0, 0), newText: p.ch + p.options.tabSize }],
  'textDocument/rename': p => ({ documentChanges: p.newName === 'move'
    ? [{ textDocument: { uri, version: 1 }, edits: [{ range: range(0, 0, 0, 4), newText: 'x' }] }, { kind: 'rename', oldUri: uri, newUri: uri + '2' }]
    : [{ textDocument: { uri, version: 1 }, edits: [{ range: range(0, 0, 0, 4), newText: p.newName }] }, { textDocument: { uri, version: 1 }, edits: [{ range: range(1, 0, 1, 6), newText: p.newName }] }] }),
  'textDocument/hover': p => ({ contents: p.position.line === 0 ? { kind: 'plaintext', value: 'a*b*' } : [{ language: 'js', value: 'let a' }, 'text'] }),
  'test/asked': () => asked,
  shutdown: () => null,
};
async function receive(message) {
  if (message.id !== undefined && !message.method) { waiting.get(message.id)?.(message.error ? { error: message.error.message } : message.result); return; }
  if (message.method === 'exit') process.exit(0);
  if (message.method === 'textDocument/didOpen') {
    uri = message.params.textDocument.uri;
    send({ method: 'window/showMessage', params: { type: 1, message: 'broken' } });
    asked.create = await ask('window/workDoneProgress/create', { token: 7 });
    send({ method: '$/progress', params: { token: 7, value: { kind: 'begin', title: 'Loading', percentage: 10 } } });
    send({ method: '$/progress', params: { token: 7, value: { kind: 'report', message: 'half', percentage: 50 } } });
    send({ method: '$/progress', params: { token: 7, value: { kind: 'end' } } });
    asked.configuration = await ask('workspace/configuration', { items: [{ section: 'a' }, { section: 'a.x' }, { section: 'b' }, {}] });
    // Section 'a' for each workspace folder, then for a file in the last one.
    const scopes = [...asked.folders, asked.folders[asked.folders.length - 1] + '/file.py'];
    asked.scoped = await ask('workspace/configuration', { items: scopes.map(scopeUri => ({ section: 'a', scopeUri })) });
    asked.choice = await ask('window/showMessageRequest', { type: 3, message: 'Which?', actions: [{ title: 'One' }, { title: 'Two' }] });
    asked.shown = await ask('window/showDocument', { uri, selection: range(1, 2, 1, 3) });
    asked.done = true;
  }
  if (message.method === 'textDocument/didSave') asked.saved = message.params.text;
  if (message.method === 'workspace/didChangeConfiguration') asked.settings = message.params.settings;
  // As fsautocomplete refuses to format without Fantomas.
  if (message.method === 'textDocument/formatting') { send({ id: message.id, error: { code: -32602, message: 'refused' } }); return; }
  if (message.id !== undefined) send({ id: message.id, result: answers[message.method] ? answers[message.method](message.params) : null });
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
