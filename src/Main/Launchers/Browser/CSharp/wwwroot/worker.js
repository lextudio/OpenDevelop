// The web worker of the C# service. A message is a piece of its JSON-RPC stream (bytes) or a line for the page's log (text).
// The first, empty one says that the service listens.
import { resourceLoader } from '../parts.js';
import { dotnet } from './_framework/dotnet.js';

for (const kind of ['log', 'info', 'warn', 'error', 'debug'])
	console[kind] = (...values) => postMessage('[C# service] ' + values.join(' '));
addEventListener('unhandledrejection', e => console.error('ended: ' + (e.reason?.stack ?? e.reason)));

// Messages that come before .NET runs wait.
const early = [];
let receive = message => early.push(message);
addEventListener('message', e => receive(e.data));

const reference = fetch(new URL('reference.zip', import.meta.url)).then(response => response.arrayBuffer());
const { getAssemblyExports, setModuleImports, Module, runMain } = await dotnet
	.withResourceLoader(resourceLoader)
	.withEnvironmentVariable('MONO_GC_PARAMS', 'nursery-size=64m')
	.create();
Module.FS.writeFile('/reference.zip', new Uint8Array(await reference));
setModuleImports('worker', { post: bytes => postMessage(bytes) });
const { Worker } = await getAssemblyExports('CSharpWorker.dll');
receive = message => Worker.Receive(message);
const running = runMain();
for (const message of early.splice(0))
	receive(message);
await running;
