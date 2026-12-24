// Downloads the IDE and the .NET SDK, and starts .NET. `globalThis.shell` is what IdeLauncher.cs and Services call.
import { writeArchive, SdkFolder } from './filesystem.js';
import { build } from './build.js';
import { files } from './files.js';
import { folders } from './folders.js';
import { csharpService } from './csharp-service.js';
import { testActions } from './test-actions.js';
import { missingRequirement } from './requirements.js';

const option = name => new URLSearchParams(location.search).get(name) ?? '';

const missing = await missingRequirement();
if (missing) {
	const element = document.getElementById('loading');
	element.classList.add('failed');
	element.textContent = missing;
	throw new Error(missing); // Nothing is downloaded.
}

showProgress();
const kept = files.load({ discard: option('reset') !== '' }); // Asks for the user's folders, which can take as long as the downloads.
const [ide, sdk] = await Promise.all([download('ide.tar'), download('sdk.tar')]);
// The page and the build workers read the same memory.
const sharedSdk = new Uint8Array(new SharedArrayBuffer(sdk.length));
sharedSdk.set(sdk);
await kept;

globalThis.shell = {
	option,
	unpack(folder) {
		writeArchive(folder, ide);
		writeArchive(SdkFolder, sharedSdk);
		build.prepare(sharedSdk.buffer, folder);
		files.restore();
	},
	build,
	files,
	folders,
	roslyn: csharpService,
	testActions,
};
// OpenAvalon's file dialogs ask here for folders, and for files that are in one of them.
globalThis.openAvalonFolders = folders;

// The IDE runs on the SDK in the page. main.js uses the same builder. This SDK has no workloads.
const { dotnet } = await import('./_framework/dotnet.js');
dotnet
	.withEnvironmentVariable('DOTNET_ROOT', SdkFolder)
	.withEnvironmentVariable('MSBuildEnableWorkloadResolver', 'false')
	// .NET 11.0.1's garbage collector follows the interpreter's frames to learn which values are references, and now and then the chain
	// has a loop: the page stops for good, mostly in the first build. Without this it takes every value for a possible reference.
	.withEnvironmentVariable('MONO_INTERPRETER_OPTIONS', '-precise');
await import('./main.js');

async function download(name) {
	const response = await fetch(name);
	if (!response.ok)
		throw new Error(`${name}: ${response.status}`);
	return new Uint8Array(await response.arrayBuffer());
}

/** Until the first frame: downloads come first, and starting .NET takes seconds more. */
function showProgress() {
	const start = performance.now();
	let count = 0, bytes = 0, failure = null;
	new PerformanceObserver(list => {
		for (const entry of list.getEntries()) {
			count++;
			bytes += entry.transferSize || entry.encodedBodySize || 0;
		}
	}).observe({ type: 'resource', buffered: true });
	addEventListener('error', e => failure ??= e.message);
	addEventListener('unhandledrejection', e => failure ??= String(e.reason));
	const timer = setInterval(() => {
		const element = document.getElementById('loading');
		if (!element || failure)
			clearInterval(timer);
		if (!element)
			return;
		element.classList.toggle('failed', failure !== null);
		element.textContent = failure !== null
			? 'Failed to load: ' + failure
			: `Loading… ${Math.round((performance.now() - start) / 1000)} s · ${count} files · ${(bytes / 1048576).toFixed(1)} MB`;
	}, 250);
}
