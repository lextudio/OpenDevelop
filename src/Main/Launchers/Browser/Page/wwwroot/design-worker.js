// The web worker of a designer: the page's runtime a second time, with the design host (DesignHost/ or FormsHost/) in place of the IDE.
// The first message is { token, folders, host, fonts, files }. A later one is { files } or a piece of the JSON-RPC stream (bytes), as is each one to
// the page, where the first, empty one says that the host listens and a text is a line for the log.
import { resourceLoader } from './parts.js';
import { deleteFile, writeFile } from './filesystem.js';
import { dotnet } from './_framework/dotnet.js';

/** The runtime's last words, which its exit code does not repeat. */
let lastError = '';
for (const kind of ['log', 'info', 'warn', 'error', 'debug']) {
	console[kind] = (...values) => {
		const text = values.join(' ');
		if (kind === 'error')
			lastError = text;
		postMessage(text);
	};
}
const end = reason => postMessage({ ended: String(reason?.stack ?? reason) });
addEventListener('unhandledrejection', e => end(e.reason));

const early = [];
let receive = message => early.push(message);
const first = new Promise(resolve => {
	addEventListener('message', e => resolve(e.data), { once: true });
});
addEventListener('message', ({ data }) => {
	if (!data.token)
		receive(data);
});

const canvas = new OffscreenCanvas(1, 1);
let reader = null;
globalThis.designHost = {
	connect(toHost) {
		receive = message => message instanceof Uint8Array ? toHost({ data: message }) : takeFiles(message.files);
		postMessage(new Uint8Array());
		for (const message of early.splice(0))
			receive(message);
	},
	post: bytes => postMessage(bytes),
	/** For a host that waits, see forms-worker.js. A worker gets no animation frames while nobody sees the page. */
	takeTurns(run) {
		globalThis.requestAnimationFrame = done => setTimeout(() => done(performance.now()));
		this.run = run;
	},
	takeTurn() {
		setTimeout(this.run);
	},
	/** The names of the assemblies that the runtime has itself. */
	assemblies() {
		const { coreAssembly = [], assembly = [] } = runtime.getConfig().resources;
		return [...coreAssembly, ...assembly].map(({ virtualPath }) => virtualPath.replace(/\.(dll|wasm)$/, ''));
	},
	beginFrame(width, height) {
		canvas.width = width;
		canvas.height = height;
	},
	/** In the task that drew it, a WebGPU canvas can still be copied. */
	endFrame() {
		const { width, height } = canvas;
		if (reader?.canvas.width !== width || reader.canvas.height !== height)
			reader = new OffscreenCanvas(width, height).getContext('2d', { willReadFrequently: true });
		reader.clearRect(0, 0, width, height);
		reader.drawImage(canvas, 0, 0);
		return new Uint8Array(reader.getImageData(0, 0, width, height).data.buffer);
	},
};

function takeFiles(files) {
	for (const [path, bytes, time] of files) {
		if (bytes)
			writeFile(path, bytes, time);
		else
			deleteFile(path);
	}
}

const runtime = await createRuntime();
const { token, folders, host, fonts, files } = await first;
takeFiles(files);
const { OpenDevelop } = await runtime.getAssemblyExports('OpenDevelop.Launchers.Browser.dll');
const launcher = OpenDevelop.Launchers.Browser.DesignLauncher;
const fontFiles = await Promise.all(launcher.Fonts().map(async name => {
	const path = `/fonts/${name}`;
	writeFile(path, new Uint8Array(await (await fetch(new URL(`${fonts}${encodeURIComponent(name)}`, import.meta.url))).arrayBuffer()), Date.now());
	return path;
}));
await launcher.Run(folders, host, token, fontFiles);
close();

/** main.js, ProGPU's script, starts .NET and gives it the GPU. It is made for a page, and in a worker it would only draw for one: so it gets as
 * much of a page as it asks for, and the runtime stops before the page's program. */
async function createRuntime() {
	const create = dotnet.create.bind(dotnet), workerScope = globalThis.WorkerGlobalScope;
	const created = new Promise((resolve, reject) => {
		dotnet.create = async () => {
			globalThis.WorkerGlobalScope = workerScope;
			const runtime = await create();
			return { ...runtime, runMain: async () => resolve(runtime) };
		};
		imitatePage();
		globalThis.WorkerGlobalScope = undefined;
		dotnet
			.withResourceLoader(resourceLoader)
			.withModuleConfig({
				onAbort: end,
				onExit: code => end(`exit code ${code}, ${lastError}`),
			})
			.withEnvironmentVariable('MONO_INTERPRETER_OPTIONS', '-precise'); // See start.js.
		import('./main.js').catch(reject);
	});
	return created;
}

function imitatePage() {
	/** Takes everything and has everything. */
	const element = () => new Proxy(function () {}, {
		get: (target, name) => name === Symbol.toPrimitive ? () => '' : target[name] ??= element(),
		set: () => true,
		apply: () => undefined,
	});
	const anything = element();
	canvas.style = {};
	canvas.getBoundingClientRect = () => ({ left: 0, top: 0, width: canvas.width, height: canvas.height });
	globalThis.HTMLCanvasElement = OffscreenCanvas;
	globalThis.ResizeObserver = class { observe() {} };
	globalThis.document = {
		documentElement: anything,
		body: anything,
		querySelector: selector => selector.includes('canvas') ? canvas : anything,
		getElementById: () => anything,
		createElement: () => anything,
		addEventListener() {},
	};
}
