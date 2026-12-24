// `dotnet` in workers, for Dotnet.cs. One worker runs MSBuild, one command after the other; every program and the debugger get a worker of
// their own. A worker has a file system of its own, so what changed goes along with each run and comes back at its end.
import { applyChanges, remember, takeChanges } from './changes.js';

/** What a worker sends, and what the IDE gets; Port/RunMessage.cs has the others. */
const Ready = 0, ErrorText = 2, Exit = 3;
/** Every build leaves a thread or two behind, and a worker has 64. */
const RunsOfAWorker = 20;
const MostStarts = 5;

/** The memory of sdk.tar, once it is there, and the function that asks for it. */
let sdk = null, loadSdk = null;
/** The IDE's own files, which no build needs: path -> stamp. */
const baseline = new Map();
let listen = null;

/** Sends a run with the files it needs. The copies move to the worker. */
function postRun(worker, run, known) {
	const files = takeChanges(known);
	worker.postMessage({ ...run, files }, files.filter(([, bytes]) => bytes).map(([, bytes]) => bytes.buffer));
}

// ---- MSBuild

const queue = [];
/** The worker, what it knows, and its number of runs. */
let msbuild = null;
/** The run that the worker does now. */
let current = null;
/** Workers in a row that ended before they were ready. */
let failedStarts = 0;

function startMSBuild() {
	const started = msbuild = { worker: new Worker('build/worker.js', { type: 'module', name: 'MSBuild' }), known: new Map(baseline), isReady: false, runs: 0 };
	started.worker.postMessage({ sdk });
	started.worker.onerror = e => {
		if (msbuild === started)
			restartMSBuild(e.message ?? 'it did not load');
	};
	started.worker.onmessage = ({ data }) => {
		if (msbuild === started)
			receiveFromMSBuild(data);
	};
}

function receiveFromMSBuild(message) {
	if (typeof message === 'string') {
		console.log(message);
	} else if (message.kind === 'ended') {
		restartMSBuild(message.text);
	} else if (message.kind === Ready) {
		msbuild.isReady = true;
		failedStarts = 0;
		startNext();
	} else if (message.kind === Exit) {
		let code = +message.text;
		try {
			applyChanges(message.files, msbuild.known);
		} catch (e) {
			console.error('[MSBuild] ' + e);
			listen(message.id, ErrorText, `The files of the build could not be taken over: ${e.message}\n`);
			code = 1;
			stopMSBuild(); // It takes the page to have them all. The next run starts another one.
		}
		endCurrent(code);
	} else {
		listen(message.id, message.kind, message.text);
	}
}

/** The worker's .NET itself failed, which the interpreter does now and then, mostly in the build that a worker does for itself at its start
 * (WarmUp in Build/Worker.cs). No file of the run has reached the page, so it can run again, once. */
function restartMSBuild(reason) {
	console.error('[MSBuild] the runtime ended: ' + reason);
	const wasReady = msbuild.isReady;
	stopMSBuild();
	if (!wasReady && ++failedStarts < MostStarts) {
		startMSBuild();
	} else if (!wasReady) {
		failedStarts = 0;
		current = queue.shift() ?? null;
		if (current)
			listen(current.id, ErrorText, `MSBuild's worker does not start: ${reason}\n`);
		endCurrent(1);
	} else if (current && !current.isSecondTry) {
		listen(current.id, 1, "(MSBuild's worker ended, and the build starts again.)\n");
		queue.unshift({ ...current, isSecondTry: true });
		current = null;
		startNext();
	} else {
		if (current)
			listen(current.id, ErrorText, `MSBuild's worker ended: ${reason}\n`);
		endCurrent(1);
	}
}

function endCurrent(code) {
	const ended = current;
	current = null;
	if (msbuild && ++msbuild.runs >= RunsOfAWorker) {
		stopMSBuild();
		startMSBuild(); // Ready when the next build comes.
	}
	if (ended)
		listen(ended.id, Exit, String(code));
	startNext();
}

function stopMSBuild() {
	msbuild?.worker.terminate();
	msbuild = null;
}

function startNext() {
	if (current || queue.length === 0)
		return;
	if (!sdk) {
		loadSdk().catch(failQueue); // It calls `start`.
		return;
	}
	if (!msbuild)
		startMSBuild();
	if (!msbuild.isReady)
		return; // It asks again when it is.
	current = queue.shift();
	postRun(msbuild.worker, current, msbuild.known);
}

function failQueue(error) {
	for (const { id } of queue.splice(0)) {
		listen(id, ErrorText, error.message + '\n');
		listen(id, Exit, '1');
	}
}

// ---- Programs and the debugger

/** id -> the program */
const programs = new Map();

function startProgram(id, name, folder, args, env) {
	const isDebugger = args[0].endsWith('/SharpDbg.Cli.dll'); // It is part of the worker.
	if (baseline.has(args[0]) && !isDebugger)
		return false; // A tool of the IDE's own.
	const program = {
		worker: new Worker('build/worker.js?program', { type: 'module', name }),
		known: new Map(baseline),
		isReady: false,
		/** Messages of the debugger that came before it was ready. */
		early: [],
		/** The IDE's own buttons stop the debugger. */
		sign: isDebugger ? null : showRunning(name, () => {
			listen(id, ErrorText, '\nStopped.\n');
			endProgram(id, 137);
		}),
	};
	programs.set(id, program);
	program.worker.onerror = e => {
		listen(id, ErrorText, (e.message ?? 'The worker did not load') + '\n');
		endProgram(id, 1);
	};
	program.worker.onmessage = ({ data }) => {
		if (!programs.has(id))
			return;
		if (typeof data === 'string') {
			console.log(data.replace('[MSBuild]', `[${name}]`));
		} else if (data.kind === 'ended') {
			listen(id, ErrorText, `The runtime ended: ${data.text}\n`);
			endProgram(id, 134);
		} else if (data.kind === Ready) {
			postRun(program.worker, { id, folder, args, env }, program.known);
			program.isReady = true;
			for (const message of program.early.splice(0))
				program.worker.postMessage({ debug: message });
		} else if (data.kind === Exit) {
			applyChanges(data.files, program.known);
			endProgram(id, data.text);
		} else {
			listen(id, data.kind, data.text);
		}
	};
	return true;
}

/** Without a code the IDE learns nothing. */
function endProgram(id, code) {
	const program = programs.get(id);
	if (!program)
		return;
	programs.delete(id);
	program.worker.terminate();
	program.sign?.remove();
	if (code !== undefined)
		listen(id, Exit, String(code));
}

/** A program has no window that could be closed: a small sign offers to stop it. */
function showRunning(name, stop) {
	let list = document.getElementById('programs');
	if (!list) {
		list = document.createElement('div');
		list.id = 'programs';
		document.body.append(list);
	}
	const sign = document.createElement('div'), button = document.createElement('button');
	button.textContent = 'Stop';
	button.onclick = stop;
	sign.append(`${name} is running `, button);
	list.append(sign);
	return sign;
}

export const build = {
	/** Once, when the IDE's files are unpacked and nothing else. */
	prepare(ideFolder, askForSdk) {
		loadSdk = askForSdk;
		remember(baseline, path => !path.startsWith(ideFolder + '/samples/'));
	},

	/** Once, when the SDK is there. The worker starts now, so that the first build finds it ready. */
	start(sharedSdk) {
		sdk = sharedSdk;
		startMSBuild();
	},

	listen(receive) {
		listen = receive;
	},

	run(id, folder, args, env) {
		if (args[0] === 'tool') {
			// Asked for with every request of an F# editor: not worth waking the worker.
			setTimeout(() => {
				listen(id, ErrorText, 'dotnet tool: not available in a browser\n');
				listen(id, Exit, '1');
			});
			return;
		}
		queue.push({ id, folder, args, env });
		startNext();
	},

	program: startProgram,

	/** A line or a key that the program asked for; null is the end of its input. */
	input(id, text) {
		programs.get(id)?.worker.postMessage({ input: text });
	},

	/** A message for the debugger. */
	debug(id, message) {
		const program = programs.get(id);
		if (program?.isReady)
			program.worker.postMessage({ debug: message });
		else
			program?.early.push(message);
	},

	kill(id) {
		if (programs.has(id)) {
			endProgram(id);
			return;
		}
		const position = queue.findIndex(run => run.id === id);
		if (position >= 0) {
			queue.splice(position, 1);
		} else if (current?.id === id) {
			current = null;
			stopMSBuild();
			startMSBuild();
		}
	},
};
