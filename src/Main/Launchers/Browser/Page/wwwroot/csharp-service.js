// The C# service's worker (CSharp/), for CSharpServiceStarter.cs.
import { takeNamed } from './changes.js';
import { hasRuntimeEnded } from './release.js';

let worker = null;
/** The files that the worker has. */
let known = null;

export const csharpService = {
	/** receive gets { data: bytes } for each message. */
	start(receive) {
		const started = worker = new Worker('csharp/worker.js', { type: 'module', name: 'C# service' });
		known = new Map();
		started.onmessage = ({ data }) => {
			if (typeof data === 'string')
				console.log(data);
			else if (worker === started && !hasRuntimeEnded())
				receive({ data });
		};
		started.onerror = e => console.error('[C# service] ' + (e.message ?? 'did not load'));
	},
	post(bytes) {
		worker?.postMessage(bytes);
	},
	/** The worker writes them before it reads the next message. */
	sendFiles(paths) {
		const files = takeNamed(paths, known);
		if (files.length > 0)
			worker?.postMessage({ files }, files.filter(([, bytes]) => bytes).map(([, bytes]) => bytes.buffer));
	},
	stop() {
		worker?.terminate();
		worker = null;
	},
};
