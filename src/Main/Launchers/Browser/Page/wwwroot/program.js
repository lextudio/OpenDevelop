// The page of a WPF program of the user, in a tab of its own: the page's runtime once more, with ProgramLauncher.cs in place of the IDE. The IDE's
// page has the other side (program-tab.js). Both use a channel whose name is in the address, after #.
import { takeChanges, within } from './changes.js';
import { writeFile } from './filesystem.js';
import { resourceLoader } from './parts.js';

/** As in Port/RunMessage.cs. */
const Ready = 0, Output = 1, ErrorText = 2, Exit = 3;
const Patience = 30000;

const status = document.querySelector('#loading p');
const channel = new BroadcastChannel(location.hash.slice(1));
/** What the program got: path -> stamp */
const known = new Map();
let run = null, hasEnded = false;

/** The IDE does not answer a second time, such as after a reload. */
const timer = setTimeout(showEnd, Patience);
const first = new Promise(resolve => {
	channel.onmessage = ({ data }) => {
		if (data.stop) {
			hasEnded = true;
			leave();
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
			for (const [path, bytes, time] of run.files.splice(0)) {
				if (bytes)
					known.set(path, writeFile(path, bytes, time));
			}
			return run.args;
		},
		environment: () => run.env,
		folder: () => run.folder,
		print: (isError, text) => channel.postMessage({ kind: isError ? ErrorText : Output, text }),
		end,
	},
};

const failed = reason => {
	if (hasEnded)
		return;
	channel.postMessage({ kind: ErrorText, text: `The runtime ended: ${reason?.stack ?? reason}\n` });
	end(134);
};
addEventListener('error', e => e.error instanceof WebAssembly.RuntimeError && failed(e.error));
addEventListener('unhandledrejection', e => e.reason instanceof WebAssembly.RuntimeError && failed(e.reason));
addEventListener('pagehide', () => end(0)); // The user closes the tab, which is the program's window.

const { dotnet } = await import('./_framework/dotnet.js');
dotnet
	.withResourceLoader(resourceLoader)
	.withEnvironmentVariable('MONO_INTERPRETER_OPTIONS', '-precise') // See start.js.
	.withModuleConfig({ onAbort: failed, onExit: code => end(code) });
import('./main.js').catch(failed);
