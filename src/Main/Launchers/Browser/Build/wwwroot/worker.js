// The web worker of builds and programs, which Page/wwwroot/build.js starts. It gets { sdk } once, the shared memory of sdk.tar (not with
// ?program, as a program needs none), and then runs, { id, folder, args, env, files }; also { input }, the line or key that a program asked for,
// and { debug }, a message for the debug adapter. It sends lines for the log (text) and { id, kind, text, files }: kind is a RunMessage, and files
// come with the exit code.
import { applyChanges, remember, takeChanges } from '../changes.js';
import { SdkFolder, writeArchive } from '../filesystem.js';

for (const kind of ['log', 'info', 'warn', 'error', 'debug'])
	console[kind] = (...values) => postMessage('[MSBuild] ' + values.join(' '));
addEventListener('unhandledrejection', e => console.error('ended: ' + (e.reason?.stack ?? e.reason)));
addEventListener('error', e => console.error('error: ' + e.message));

/** RunMessage */
const Ready = 0, Exit = 3;

// Messages that come before .NET runs wait.
const early = [];
let receive = message => early.push(message);
const sdk = Promise.withResolvers();
addEventListener('message', e => {
	if (e.data?.sdk)
		sdk.resolve(e.data.sdk);
	else
		receive(e.data);
});

// .NET takes a worker for one of its own threads, and its switch for this case (dotnetSidecar) fails: tell it that this is a window.
globalThis.importScripts = globalThis.WorkerGlobalScope = undefined;
globalThis.window = globalThis;
// Each thread of .NET 11.0.1 loads the runtime by a message that it sends to itself (cmd 1), and gets the same message from here, too. That one
// mostly comes before anybody listens. On a busy computer it comes later, and the thread loads the runtime twice: "Argument 0 must be a WebAssembly.Module".
globalThis.Worker = class extends globalThis.Worker {
	postMessage(message, ...rest) {
		if (message?.cmd !== 1)
			super.postMessage(message, ...rest);
	}
};
const { dotnet } = await import('./_framework/dotnet.js');
const { getAssemblyExports, setModuleImports, runMain } = await dotnet
	// All threads are there from the start: a thread that waits for another one would keep the browser from starting it.
	.withConfig({ pthreadPoolInitialSize: 64, pthreadPoolUnusedSize: 0, exitOnUnhandledError: true })
	// .NET 11.0.1 compiles hot interpreted code to WebAssembly and patches it while other threads run it ("Failed to patch opcode"), and some
	// builds die of that.
	.withRuntimeOptions(['--no-jiterpreter-traces-enabled'])
	.withModuleConfig({
		onAbort: reason => postMessage({ kind: 'ended', text: String(reason) }),
		onExit: code => postMessage({ kind: 'ended', text: 'exit ' + code }),
	})
	.create();

if (!new URLSearchParams(location.search).has('program'))
	writeArchive(SdkFolder, new Uint8Array(await sdk.promise));

const known = new Map();
// NuGet's cache of downloads stays here, and so does what nobody reads again in the packages: their archives, once they are unpacked, and
// the libraries of desktop systems (Sdk/Browser.props).
const isOfNoUse = path => path.startsWith('/home/.nuget/packages/') && (path.endsWith('.nupkg') || /\/runtimes\/(?!browser)[^/]+\/native\//.test(path));
const isForPage = path => !path.startsWith('/home/.local/') && !isOfNoUse(path);
setModuleImports('worker', {
	answer(id, kind, text) {
		if (kind === Ready)
			remember(known, isForPage);
		postMessage({ id, kind, text, files: kind === Exit ? takeChanges(known, isForPage) : undefined });
	},
});
const { Worker } = await getAssemblyExports('BuildWorker.dll');
receive = async message => {
	if ('input' in message) {
		await Worker.Input(message.input);
		return;
	}
	if ('debug' in message) {
		await Worker.Debug(message.debug);
		return;
	}
	const { id, folder, args, env, files } = message;
	applyChanges(files, known);
	await Worker.Run(id, folder, args, env);
};
const running = runMain();
for (const message of early.splice(0))
	receive(message);
await running;
