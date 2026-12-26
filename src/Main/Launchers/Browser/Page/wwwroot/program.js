// The page of a WPF or Windows Forms program of the user, in a tab of its own: the page's runtime once more, with ProgramLauncher.cs in place of the IDE. The IDE's
// page has the other side (program-tab.js). Both use a channel whose name is in the address, after #.
import { takeChanges, within } from './changes.js';
import { writeFile } from './filesystem.js';
import { drawAlsoWhenHidden } from './frames.js';
import { resourceLoader } from './parts.js';

/** As in Port/RunMessage.cs. */
const Ready = 0, Output = 1, ErrorText = 2, Exit = 3;
/** As in Port/ProgramWindows.cs. */
const WindowsForms = 2;
const Patience = 30000;

const status = document.querySelector('#loading p');
const channel = new BroadcastChannel(location.hash.slice(1));
/** Of the debugger and of Windows Forms: [path, bytes] */
const parts = [];
/** What the program got: path -> stamp */
const known = new Map();
let run = null, hasEnded = false;

/** For the debugger, while it stops the program. */
const requests = [];
let isWaiting = false, hasStarted = false, takeRequests = null;
const frames = drawAlsoWhenHidden(() => run?.isDebugged);

/** The IDE does not answer a second time, such as after a reload. */
const timer = setTimeout(showEnd, Patience);
const first = new Promise(resolve => {
	channel.onmessage = ({ data }) => {
		if (data.stop) {
			hasEnded = true;
			leave();
		} else if (data.debug) {
			requests.push(data.debug);
			isWaiting ? frames.goOn() : setTimeout(() => isWaiting || takeRequests?.());
		} else if (!run) {
			clearTimeout(timer);
			resolve(run = data);
		}
	};
});
if (location.search === '?ended' || !location.hash)
	showEnd();
else
	channel.postMessage({ kind: Ready });
await first;
document.title = run.name;
status.textContent = `${run.name} is starting…`;

function end(code) {
	if (hasEnded)
		return;
	hasEnded = true;
	let files = [];
	try {
		files = takeChanges(known, within(run.roots));
	} catch (e) {
		console.error(e); // .NET is not there yet, or has ended.
	}
	channel.postMessage({ kind: Exit, text: String(code), files });
	leave();
}

/** A browser lets a script close only a tab that a script has opened. */
function leave() {
	close();
	setTimeout(() => location.replace('program.html?ended'), 300);
}

function showEnd() {
	clearTimeout(timer);
	document.querySelector('#loading .bar').remove();
	status.textContent = 'The program has ended. You can close this tab.';
}

globalThis.shell = {
	isProgram: () => true,
	program: {
		prepare() {
			for (const [path, bytes] of parts.splice(0))
				writeFile(path, bytes, Date.now());
			for (const [path, bytes, time] of run.files.splice(0)) {
				if (bytes)
					known.set(path, writeFile(path, bytes, time));
			}
			return run.args;
		},
		environment: () => run.env,
		folder: () => run.folder,
		isDebugged: () => !!run.isDebugged,
		nextRequest: () => requests.shift() ?? null,
		listen: receive => takeRequests = receive,
		send: (kind, text) => channel.postMessage({ kind, text }),
		setWaiting(value) {
			isWaiting = value;
			frames.hold(value);
			if (value && hasStarted)
				showStopped();
			else
				document.getElementById('stopped')?.remove();
			if (!value) {
				hasStarted = true;
				if (requests.length > 0)
					setTimeout(() => isWaiting || takeRequests?.());
			}
		},
		print(isError, text) {
			if (isError)
				console.log(text); // Also for who looks here.
			channel.postMessage({ kind: isError ? ErrorText : Output, text });
		},
		end,
	},
};

/** Covers the window, whose controls do not answer now. */
function showStopped() {
	const cover = document.createElement('div');
	cover.id = 'stopped';
	cover.innerHTML = '<p>The debugger has stopped the program. It goes on from the IDE.</p>';
	document.body.append(cover);
}
for (const type of ['keydown', 'keyup', 'keypress', 'beforeinput', 'input', 'paste', 'pointermove', 'pointerdown', 'pointerup', 'wheel', 'mousemove', 'mousedown', 'mouseup', 'contextmenu'])
	addEventListener(type, e => {
		if (isWaiting) {
			e.stopImmediatePropagation();
			e.preventDefault();
		}
	}, { capture: true, passive: false });

const failed = reason => {
	if (hasEnded)
		return;
	console.error(reason);
	channel.postMessage({ kind: ErrorText, text: `The runtime ended: ${reason?.stack ?? reason}\n` });
	end(134);
};
addEventListener('error', e => e.error instanceof WebAssembly.RuntimeError && failed(e.error));
addEventListener('unhandledrejection', e => e.reason instanceof WebAssembly.RuntimeError && failed(e.reason));
addEventListener('pagehide', () => end(0)); // The user closes the tab, which is the program's window.

async function fetchPart(name) {
	const response = await fetch(name);
	if (!response.ok)
		throw new Error(`${name}: ${response.status}`);
	return response;
}
async function load(folder, names) {
	parts.push(...await Promise.all(names.map(async name => [`/${folder}/${name}`, new Uint8Array(await (await fetchPart(`${folder}/${name}`)).arrayBuffer())])));
}
try {
	await Promise.all([
		run.isDebugged && load('debugger', ['Mono.Cecil.dll', 'Mono.Cecil.Rocks.dll', 'OpenDevelop.Launchers.Browser.TabDebugger.dll']),
		run.windows === WindowsForms && fetchPart('forms/files.json').then(list => list.json()).then(names => load('forms', names)),
	]);
} catch (e) {
	failed(e);
	throw e;
}
const { dotnet } = await import('./_framework/dotnet.js');
dotnet
	.withResourceLoader(resourceLoader)
	.withEnvironmentVariable('MONO_INTERPRETER_OPTIONS', '-precise') // See start.js.
	.withModuleConfig({ onAbort: failed, onExit: code => end(code) });
import('./main.js').catch(failed);
