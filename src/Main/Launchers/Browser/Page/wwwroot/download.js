// The site's large files.
import { fetchFile } from './parts.js';
import { lookForUpdate } from './release.js';

const Attempts = 4, FirstPauseInMilliseconds = 500, LongestSilenceInMilliseconds = 30000;

/**
 * Downloads a file of the site, again from its start when the connection breaks or brings nothing for a while.
 * @param onProgress gets the number of bytes so far, unpacked
 * @param Buffer SharedArrayBuffer for memory that workers can read too
 */
export async function download(name, options) {
	for (let attempt = 1; ; attempt++)
		try {
			return await downloadOnce(name, options);
		} catch (e) {
			if (attempt === Attempts || e.isAnswer)
				throw e.message.startsWith(name) ? e : new Error(`${name}: ${e.message}`);
			console.warn(`[page] ${name}: ${e.message}, attempt ${attempt} of ${Attempts}`);
			await new Promise(resolve => setTimeout(resolve, FirstPauseInMilliseconds * 2 ** attempt));
		}
}

async function downloadOnce(name, options) {
	const silence = watchSilence();
	try {
		return await read(name, silence, options);
	} finally {
		silence.end();
	}
}

/** Aborts its signal when nobody has called `heard` for a while. The time in which the page's thread was blocked does not count. */
function watchSilence() {
	const Interval = 1000, abort = new AbortController();
	let silent = 0;
	const timer = setInterval(() => {
		silent += Interval;
		if (silent >= LongestSilenceInMilliseconds)
			abort.abort(new Error('no data for ' + LongestSilenceInMilliseconds / 1000 + ' s'));
	}, Interval);
	return { signal: abort.signal, heard: () => silent = 0, end: () => clearInterval(timer) };
}

async function read(name, { signal, heard }, { onProgress, Buffer = ArrayBuffer } = {}) {
	const response = await fetchFile(name, signal);
	if (response.status === 404)
		lookForUpdate(); // This tab may be older than the site.
	if (!response.ok)
		throw Object.assign(new Error(`${name}: ${response.status}`), { isAnswer: response.status < 500 }); // The server says no.
	const pieces = [];
	let size = 0;
	for await (const piece of response.body) {
		heard();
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
