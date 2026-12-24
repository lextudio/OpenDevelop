// The site's large files.
import { fetchFile } from './parts.js';
import { lookForUpdate } from './release.js';

/**
 * Downloads a file of the site.
 * @param onProgress gets the number of bytes so far, unpacked
 * @param Buffer SharedArrayBuffer for memory that workers can read too
 */
export async function download(name, { onProgress, Buffer = ArrayBuffer } = {}) {
	const response = await fetchFile(name);
	if (response.status === 404)
		lookForUpdate(); // This tab may be older than the site.
	if (!response.ok)
		throw new Error(`${name}: ${response.status}`);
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
