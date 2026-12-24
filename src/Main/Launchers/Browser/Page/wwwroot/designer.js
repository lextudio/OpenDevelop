// The WPF designer's worker (design-worker.js), for DesignHostStarter.cs. One serves all documents.
import { takeChanges, within } from './changes.js';
import { hasRuntimeEnded } from './release.js';

/** Where the add-in's host is, among the IDE's files. */
const HostFolder = '/ide/AddIns/DisplayBindings/WpfDesign/Host';
/** The open solution's folders and the packages, without what a build keeps for itself and symbols. */
const wanted = roots => {
	const isInside = within(roots);
	return path => isInside(path) && !path.includes('/obj/') && !path.endsWith('.pdb');
};

let worker = null;
/** The user's files that the worker has. */
let known = null;

const send = (message, files) => worker.postMessage({ ...message, files }, files.filter(([, bytes]) => bytes).map(([, bytes]) => bytes.buffer));

export const designer = {
	/**
	 * @param roots the folders that the host may see
	 * @param receive gets { data: bytes } for each message
	 * @param ended gets the reason when the worker's .NET ended
	 */
	start(token, roots, receive, ended) {
		const started = worker = new Worker(new URL('design-worker.js', import.meta.url), { type: 'module', name: 'WPF designer' });
		known = new Map();
		started.onmessage = ({ data }) => {
			if (typeof data === 'string')
				console.log('[WPF designer] ' + data);
			else if (worker !== started || hasRuntimeEnded())
				return;
			else if (data.ended)
				ended(data.ended);
			else
				receive({ data });
		};
		started.onerror = e => {
			if (worker === started && !hasRuntimeEnded())
				ended(e.message ?? 'The worker did not load.');
		};
		const host = takeChanges(new Map(), path => path.startsWith(HostFolder + '/'));
		send({ token, folder: HostFolder, fonts: 'fonts/' }, [...host, ...takeChanges(known, wanted(roots))]);
	},

	/** The host reads the project's files when a document opens or changes, so they go before each request. */
	post(bytes, roots) {
		if (!worker)
			return;
		const files = takeChanges(known, wanted(roots));
		if (files.length > 0)
			send({}, files);
		worker.postMessage(bytes);
	},

	stop() {
		worker?.terminate();
		worker = null;
	},
};
