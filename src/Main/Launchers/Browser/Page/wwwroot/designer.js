// The designers' workers, for DesignHostStarter.cs. One of each kind serves all its documents.
import { takeChanges, takeNamed, within } from './changes.js';
import { find, fs } from './filesystem.js';
import { hasRuntimeEnded } from './release.js';

/** Where the add-ins' hosts are, among the IDE's files. A folder's shared.txt names what the host takes from the IDE's own (pack-ide.ps1). */
const kinds = {
	wpf: { name: 'WPF designer', script: 'design-worker.js', folder: '/ide/AddIns/DisplayBindings/WpfDesign/Host', host: 'OpenDevelop.Launchers.Browser.DesignHost' },
	forms: { name: 'Windows Forms designer', script: 'forms-worker.js', folder: '/ide/AddIns/DisplayBindings/FormsDesigner/Host', host: 'OpenDevelop.Launchers.Browser.FormsHost' },
};
const sharedOf = folder => find(folder + '/shared.txt') ? fs().readFile(folder + '/shared.txt', { encoding: 'utf8' }).split('\n').filter(name => name).map(name => '/ide/' + name) : [];
/** The open solution's folders and the packages, without what a build keeps for itself and symbols. */
const wanted = roots => {
	const isInside = within(roots);
	return path => isInside(path) && !path.includes('/obj/') && !path.endsWith('.pdb');
};

/** kind -> { worker, known }, where `known` are the user's files that the worker has. */
const running = new Map();

const send = (worker, message, files) => worker.postMessage({ ...message, files }, files.filter(([, bytes]) => bytes).map(([, bytes]) => bytes.buffer));

export const designer = {
	/**
	 * @param kind one of `kinds`
	 * @param roots the folders that the host may see
	 * @param receive gets { data: bytes } for each message
	 * @param ended gets the reason when the worker's .NET ended
	 */
	start(kind, token, roots, receive, ended) {
		const { name, script, folder, host } = kinds[kind];
		const worker = new Worker(new URL(script, import.meta.url), { type: 'module', name });
		const known = new Map();
		running.set(kind, { worker, known });
		const isRunning = () => running.get(kind)?.worker === worker && !hasRuntimeEnded();
		worker.onmessage = ({ data }) => {
			if (typeof data === 'string')
				console.log(`[${name}] ${data}`);
			else if (!isRunning())
				return;
			else if (data.ended)
				ended(data.ended);
			else
				receive({ data });
		};
		worker.onerror = e => {
			if (isRunning())
				ended(e.message ?? 'The worker did not load.');
		};
		const own = takeChanges(new Map(), path => path.startsWith(folder + '/')), shared = takeNamed(sharedOf(folder), new Map());
		send(worker, { token, folders: [folder, '/ide'], host, fonts: 'fonts/' }, [...own, ...shared, ...takeChanges(known, wanted(roots))]);
	},

	/** The host reads the project's files when a document opens or changes, so they go before each request. */
	post(kind, bytes, roots) {
		if (!running.has(kind))
			return;
		const { worker, known } = running.get(kind);
		const files = takeChanges(known, wanted(roots));
		if (files.length > 0)
			send(worker, {}, files);
		worker.postMessage(bytes);
	},

	stop(kind) {
		running.get(kind)?.worker.terminate();
		running.delete(kind);
	},
};
