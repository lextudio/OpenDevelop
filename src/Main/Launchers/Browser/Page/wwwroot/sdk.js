// The .NET SDK. It comes when a project opens or `dotnet` runs, as it is larger than the rest of the page and nothing else needs it. Until then
// its folder has an outline (pack-sdk.ps1): what the IDE asks for when it starts.
import { build } from './build.js';
import { download, megabytes } from './download.js';
import { SdkFolder, writeArchive } from './filesystem.js';
import { hideNotice, showNotice } from './notices.js';

const NoticeId = 'sdk-notice';
let loading = null;

/** Ends when the SDK is in its folder. After a failure the next call tries again. */
export function loadSdk() {
	return loading ??= load().catch(e => {
		loading = null;
		throw new Error(`The .NET SDK could not be downloaded (${e.message}). Check the connection and try again.`);
	}).finally(() => hideNotice(NoticeId));
}

async function load() {
	showNotice(NoticeId, 'Loading the .NET SDK…');
	const text = document.getElementById(NoticeId).firstChild;
	// The page and the build workers read the same memory.
	const sdk = await download('sdk.tar', { Buffer: SharedArrayBuffer, onProgress: size => text.data = `Loading the .NET SDK… ${megabytes(size)}` });
	writeArchive(SdkFolder, sdk);
	build.start(sdk.buffer);
}
