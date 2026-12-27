// `git` in a worker (git/worker.js), for ProgramStarter.cs and clone.js. The worker has a file system of its own: a command gets the files of
// its repository that have changed, and what it changes comes back.
import { applyChanges, takeChanges, within } from './changes.js';
import { find, fs, parentOf } from './filesystem.js';
import { folders } from './folders.js';
import { hasRuntimeEnded } from './release.js';
import { answerOn, cancelSignIn } from './sign-in.js';

/** What the IDE gets; Port/RunMessage.cs. */
const Output = 1, ErrorText = 2, Exit = 3;
const Settings = '/home/.gitconfig';

/** The worker, what it knows, and the command that it does now. */
let program = null;
const queue = [];
let areFilesReady = false;
const filesReady = Promise.withResolvers();

function startWorker() {
	const started = { worker: new Worker('git/worker.js', { type: 'module', name: 'Git' }), known: new Map(), isReady: false, current: null };
	started.worker.onerror = e => {
		e.preventDefault?.();
		if (program === started)
			fail(e.message ?? 'its worker did not load');
	};
	started.worker.onmessage = ({ data }) => {
		if (program === started)
			receive(data);
	};
	return started;
}

function stopWorker() {
	cancelSignIn();
	program?.worker.terminate();
	program = null;
}

function fail(reason) {
	const task = program.current ?? queue.shift();
	stopWorker();
	task?.write(true, `git ended: ${reason}\n`);
	task?.end(1);
	startNext();
}

/** The outermost repository: that of a submodule is in the one around it. */
function repositoryOf(folder) {
	let found = null;
	for (let at = folder; at; at = parentOf(at)) {
		if (find(at + '/.git'))
			found = at;
	}
	return found;
}

function startNext() {
	if (program?.current || queue.length === 0 || !(areFilesReady || queue[0].isNew))
		return;
	program ??= startWorker();
	if (!program.isReady)
		return; // It asks again when it is.
	const task = program.current = queue.shift(), { args, folder, environment, input, isTerminal, isNew } = task;
	const place = args[0] === '-C' && args[1] ? new URL(args[1], `file://${folder}/`).pathname.replace(/\/$/, '') : folder;
	task.repository = isNew ? null : repositoryOf(place);
	// Without a repository there is nothing that a command could look at.
	const isInside = task.repository ? within([task.repository]) : () => false;
	const files = isNew ? [] : takeChanges(program.known, path => path === Settings || isInside(path));
	program.worker.postMessage({ folder, args, environment, input, isTerminal, files }, files.filter(([, bytes]) => bytes).map(([, bytes]) => bytes.buffer));
}

function receive(message) {
	const task = program.current;
	switch (message.kind) {
		case 'ready': {
			program.isReady = true;
			const { port1, port2 } = new MessageChannel();
			answerOn(port1);
			program.worker.postMessage({ signIn: port2 }, [port2]);
			startNext();
			break;
		}
		case 'text':
			task.write(message.isError, (message.isError ? task.errors : task.output).decode(message.bytes, { stream: true }));
			break;
		case 'ended':
			finish(program, task, message);
			break;
	}
}

async function finish(own, task, { code, files }) {
	if (!areFilesReady)
		await filesReady.promise; // A clone may be faster than the download of .NET.
	if (program !== own)
		return; // Stopped meanwhile.
	try {
		takeOver(task, files);
	} catch (e) {
		console.error('[git] ' + (e.stack ?? e));
		task.write(true, e.message + '\n');
		code = 1;
		stopWorker(); // It takes the page to have its files.
	}
	if (program)
		program.current = null;
	task.end(code);
	startNext();
}

function takeOver({ folder, repository }, files) {
	const isInside = within([repository ?? folder]);
	const taken = !repository && files.find(([path]) => path !== Settings && find(path));
	if (taken)
		throw new Error(`fatal: ${taken[0]} exists already.`);
	const changes = files.map(([path, bytes]) => [!bytes ? 2 : find(path) ? 4 : 1, path]); // WatcherChangeTypes
	const refused = applyChanges(files, program.known, path => path === Settings || isInside(path));
	if (refused.length > 0)
		throw new Error(`Not kept, as it is outside of the repository: ${refused[0]}`);
	for (const [path, bytes] of files) {
		if (!bytes && !path.includes('/.git/'))
			deleteEmptyFolders(parentOf(path), repository);
	}
	folders.report(changes.filter(([, path]) => !/\/\.git\/(.+\/)?objects\//.test(path)));
}

/** Git has no folders without files. */
function deleteEmptyFolders(folder, end) {
	for (let at = folder; at !== end && at.startsWith(end + '/'); at = parentOf(at)) {
		const node = find(at);
		if (!node || Object.keys(node.contents).length > 0)
			return;
		fs().rmdir(at);
	}
}

/**
 * @param command `args` in `folder`, with colors if isTerminal, more variables in `environment` and the bytes `input` if it reads them. `write` gets isError and a text.
 * With isNew it makes a new folder and needs no files, so it may begin before .NET does.
 * @returns the exit code to wait for, and `kill`, after which there is none
 */
export function runGit(command) {
	const { promise, resolve } = Promise.withResolvers();
	// The mark at the beginning of a file is a part of it.
	const task = { ...command, end: resolve, output: new TextDecoder('utf-8', { ignoreBOM: true }), errors: new TextDecoder() };
	queue.push(task);
	startNext();
	return {
		exitCode: promise,
		kill() {
			const place = queue.indexOf(task);
			if (place >= 0)
				queue.splice(place, 1);
			else if (program?.current === task) {
				stopWorker(); // The page has got nothing of what it did.
				startNext();
			}
		},
	};
}

// ---- For the IDE

const runs = new Map();
let listen = null;

export const git = {
	/** Once, when the page has its files. */
	prepare() {
		areFilesReady = true;
		filesReady.resolve();
		startNext();
	},

	listen(receiveText) {
		listen = (id, kind, text) => hasRuntimeEnded() || receiveText(id, kind, text);
	},

	/** environment: NAME=value */
	run(id, folder, args, isTerminal, environment, input) {
		const run = runGit({
			folder, args, isTerminal, input: new TextEncoder().encode(input),
			environment: Object.fromEntries(environment.map(text => [text.slice(0, text.indexOf('=')), text.slice(text.indexOf('=') + 1)])),
			write: (isError, text) => listen(id, isError ? ErrorText : Output, text),
		});
		runs.set(id, run);
		run.exitCode.then(code => {
			if (runs.delete(id))
				listen(id, Exit, String(code));
		});
	},

	kill(id) {
		runs.get(id)?.kill();
		runs.delete(id);
	},
};
