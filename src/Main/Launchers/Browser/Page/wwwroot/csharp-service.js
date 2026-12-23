// The C# service's worker (CSharp/), for CSharpServiceStarter.cs.
let worker = null;

export const csharpService = {
	/** receive gets { data: bytes } for each message. */
	start(receive) {
		const started = worker = new Worker('csharp/worker.js', { type: 'module', name: 'C# service' });
		started.onmessage = ({ data }) => {
			if (typeof data === 'string')
				console.log(data);
			else if (worker === started)
				receive({ data });
		};
		started.onerror = e => console.error('[C# service] ' + (e.message ?? 'did not load'));
	},
	post(bytes) {
		worker?.postMessage(bytes);
	},
	stop() {
		worker?.terminate();
		worker = null;
	},
};
