// Files of the site that are too large for its server: split-site.ps1 replaces them with parts and names them here.
const parts = {/* split-site.ps1 */};

/**
 * Fetches a file of the site, in one piece or in parts.
 * @param name relative to this file
 * @param signal ends the download
 */
export async function fetchFile(name, signal) {
	const file = parts[name];
	if (!file)
		return fetch(new URL(name, import.meta.url), { signal });
	const responses = await Promise.all(file.parts.map(part => fetch(new URL(part, import.meta.url), { signal })));
	const failed = responses.find(response => !response.ok);
	if (failed)
		return failed;
	const { readable, writable } = new TransformStream();
	join(responses, writable).catch(() => {}); // Who reads gets the error.
	return new Response(readable, { headers: { 'Content-Type': file.type } });
}

async function join(responses, writable) {
	for (const response of responses)
		await response.body.pipeTo(writable, { preventClose: true });
	await writable.close();
}

/** For dotnet.withResourceLoader: nothing for a file that is in one piece, which .NET then fetches itself. */
export function resourceLoader(type, name, address) {
	const file = Object.keys(parts).find(file => new URL(file, import.meta.url).href === address);
	return file && fetchFile(file);
}
