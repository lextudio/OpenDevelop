// The site's large files.
import { fetchFile } from './parts.js';
import { lookForUpdate } from './release.js';

const Attempts = 4, FirstPauseInMilliseconds = 500;

/**
 * Downloads a file of the site, again from its start when the connection breaks.
 * @param onProgress gets the number of bytes so far, unpacked
 * @param Buffer SharedArrayBuffer for memory that workers can read too
 */
export async function download(name, options) {
	for (let attempt = 1; ; attempt++)
		try {
			return await downloadOnce(name, options);
		} catch (e) {
			if (attempt === Attempts || e.isAnswer)
				throw e instanceof TypeError ? new Error(`${name}: ${e.message}`) : e;
			console.warn(`[page] ${name}: ${e.message}, attempt ${attempt} of ${Attempts}`);
			await new Promise(resolve => setTimeout(resolve, FirstPauseInMilliseconds * 2 ** attempt));
		}
}

async function downloadOnce(name, { onProgress, Buffer = ArrayBuffer } = {}) {
	const response = await fetchFile(name);
	if (response.status === 404)
		lookForUpdate(); // This tab may be older than the site.
	if (!response.ok)
		throw Object.assign(new Error(`${name}: ${response.status}`), { isAnswer: response.status < 500 }); // The server says no.
	const pieces = [];
	let size = 0;
	for await (const piece of response.body) {
		pieces.push(piece);
		size += piece.length;
		onProgress?.(size);
	}
	const bytes = new Uint8Array(new Buffer(size));
	let position = 0;
	for (const piece of pieces) {
		bytes.set(piece, position);
		position += piece.length;
	}
	return bytes;
}

export const megabytes = size => `${(size / 1048576).toFixed(0)} MB`;
