// `git` (LeXtudio.WebGit) with a file system of its own: one command after the other, for ../git.js.
import { createGit } from './git.js';
import { applyChanges, takeChanges } from '../changes.js';
import { find, writeFile } from '../filesystem.js';

/** Shared with network.js: how the answer began, how much of it has come and been read, and whether that was all. */
const Status = 0, Written = 1, Taken = 2, End = 3;
/** For each request new ones: git may make the next one before it has read the end of an answer. */
let state, buffer;
const network = new Worker(new URL('network.js', import.meta.url), { type: 'module', name: 'Git network' });
/** A worker does not load while the one that has made it is blocked, as `open` does. */
const networkReady = new Promise((resolve, reject) => {
	network.onmessage = resolve;
	network.onerror = () => reject(new Error('git/network.js did not load'));
});

let reason = '';
/** What git asks a server with. It blocks this thread, which has nothing else to do. */
const request = {
	open({ method, address, protocol, body }) {
		state = new Int32Array(new SharedArrayBuffer(16));
		buffer = new Uint8Array(new SharedArrayBuffer(1 << 20));
		network.postMessage({ method, address: address.replace(/(\.git)?\/(info\/refs\?|git-)/, '.git/$2'), protocol, body, state, buffer });
		Atomics.wait(state, Status, 0);
		const status = Atomics.load(state, Status);
		if (status !== 200) { // The answer says why.
			while (!Atomics.load(state, End))
				Atomics.wait(state, End, 0);
			reason = new TextDecoder().decode(buffer.slice(0, Atomics.load(state, Written)));
		}
		return status;
	},
	reason: () => reason,

	/** Gives the number of bytes, 0 at the end, and -1 when the connection broke off. */
	read(into) {
		const taken = Atomics.load(state, Taken);
		while (true) {
			const end = Atomics.load(state, End), written = Atomics.load(state, Written); // In this order: the last part comes before the end.
			if (written !== taken) {
				const at = taken % buffer.length, count = Math.min(written - taken, into.length, buffer.length - at);
				into.set(buffer.subarray(at, at + count));
				Atomics.store(state, Taken, taken + count);
				Atomics.notify(state, Taken);
				return count;
			}
			if (end)
				return end === 1 ? 0 : -1;
			Atomics.wait(state, Written, written, 100);
		}
	},
};

const [program] = await Promise.all([WebAssembly.compileStreaming(fetch(new URL('program.wasm', import.meta.url))), networkReady]);
const git = createGit(program, request), { FS } = git;
globalThis.getDotnetRuntime = () => ({ Module: { FS } }); // For filesystem.js.

/** What the page has, too: path -> stamp. */
const known = new Map();
/** The page does not get this one. */
const SystemSettings = '/etc/gitconfig';
known.set(SystemSettings, writeFile(SystemSettings, new TextEncoder().encode(`
[safe]
	directory = *
[url "https://github.com/"]
	insteadOf = git@github.com:
	insteadOf = ssh://git@github.com/
`), 0));
const environment = { HOME: '/home', GIT_CONFIG_SYSTEM: SystemSettings, TERM: 'xterm-256color' };

// Only plain files get to the page. When Git makes a repository, it finds out here that there are no links and no modes, and notes it there.
FS.symlink = () => { throw new FS.ErrnoError(63 /* EPERM */); };
FS.chmod = () => { };
// Git takes a file for changed when these differ, and a file that came from the page is a new one each time.
writeFile('/tmp/any', new Uint8Array(), 0);
const operations = find('/tmp/any').node_ops, { getattr } = operations;
operations.getattr = node => {
	const attributes = getattr(node);
	return { ...attributes, ino: 0, ctime: attributes.mtime };
};
FS.unlink('/tmp/any');

onmessage = ({ data }) => {
	if (data.signIn) { // The port to ../sign-in.js.
		network.postMessage({ signIn: data.signIn }, [data.signIn]);
		return;
	}
	applyChanges(data.files, known);
	FS.mkdirTree(data.folder);
	const code = git.run({ // An error here ends the worker, for git.js.
		args: data.args, folder: data.folder, environment: { ...environment, ...data.environment }, input: data.input, columns: data.isTerminal ? 80 : null,
		write: (isError, bytes) => postMessage({ kind: 'text', isError, bytes }, [bytes.buffer]),
	});
	const files = takeChanges(known, path => !path.startsWith('/tmp/'));
	postMessage({ kind: 'ended', code, files }, files.filter(([, bytes]) => bytes).map(([, bytes]) => bytes.buffer));
};
postMessage({ kind: 'ready' });
