// Runs Site/server.js in Node, as Cloudflare does for the published site. The files come from another server.
import { createServer } from 'node:http';
import { Readable } from 'node:stream';
import worker from '../Site/server.js';

/** @param env the variables of the Worker, and FILES, the address of serve.ps1 */
export async function startWorker({ FILES, ...env }) {
	const ASSETS = { fetch: request => fetch(FILES + new URL(request.url).pathname.slice(1), { method: request.method, headers: request.headers }) };
	const server = createServer(async (request, response) => {
		try {
			const hasBody = request.method === 'POST', { host, connection, ...headers } = request.headers;
			const answer = await worker.fetch(new Request(`http://${host}${request.url}`, {
				method: request.method, headers, ...(hasBody ? { body: Readable.toWeb(request), duplex: 'half' } : {}),
			}), { ASSETS, ...env });
			response.writeHead(answer.status, Object.fromEntries(answer.headers));
			if (answer.body)
				Readable.fromWeb(answer.body).on('error', () => response.destroy()).pipe(response);
			else
				response.end();
		} catch (e) {
			console.error(e);
			response.writeHead(500).end();
		}
	});
	await new Promise(done => server.listen(0, '127.0.0.1', done));
	return {
		address: `http://localhost:${server.address().port}/`,
		stop() {
			server.closeAllConnections();
			server.close();
		},
	};
}
