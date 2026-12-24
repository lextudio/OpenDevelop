// Downloads the IDE and starts .NET. `globalThis.shell` is what IdeLauncher.cs and Services call.
import { writeArchive, SdkFolder } from './filesystem.js';
import { download, megabytes } from './download.js';
import { loadSdk } from './sdk.js';
import { build } from './build.js';
import { resourceLoader } from './parts.js';
import { files } from './files.js';
import { folders } from './folders.js';
import { csharpService } from './csharp-service.js';
import { designer } from './designer.js';
import { testActions } from './test-actions.js';
import { sessionToRestore, watchRuntime } from './release.js';
import { missingRequirement } from './requirements.js';

const option = name => new URLSearchParams(location.search).get(name) ?? '';

const missing = await missingRequirement();
if (missing) {
	const element = document.getElementById('loading');
	element.classList.add('failed');
	element.textContent = missing;
	throw new Error(missing); // Nothing is downloaded.
}

let state = 'Downloading OpenDevelop…';
showProgress();
const kept = files.load(); // Asks for the user's folders, which can take as long as the downloads.
const [ide, sdkOutline] = await Promise.all([
	download('ide.tar', { onProgress: size => state = `Downloading OpenDevelop… ${megabytes(size)}` }),
	download('sdk-outline.tar'),
]);
await kept;
state = 'Starting OpenDevelop…';

globalThis.shell = {
	option,
	unpack(folder) {
		writeArchive(folder, ide);
		writeArchive(SdkFolder, sdkOutline);
		build.prepare(folder, loadSdk);
		files.restore();
	},
	loadSdk,
	build,
	files,
	folders,
	roslyn: csharpService,
	designer,
	testActions,
	release: { sessionToRestore },
};
// OpenAvalon's file dialogs ask here for folders, and for files that are in one of them.
globalThis.openAvalonFolders = folders;

// The IDE runs on the SDK in the page. main.js uses the same builder. This SDK has no workloads.
const { dotnet } = await import('./_framework/dotnet.js');
dotnet
	.withResourceLoader(resourceLoader)
	.withEnvironmentVariable('DOTNET_ROOT', SdkFolder)
	.withEnvironmentVariable('MSBuildEnableWorkloadResolver', 'false')
	// .NET 11.0.1's garbage collector follows the interpreter's frames to learn which values are references, and now and then the chain
	// has a loop: the page stops for good, mostly in the first build. Without this it takes every value for a possible reference.
	.withEnvironmentVariable('MONO_INTERPRETER_OPTIONS', '-precise');
watchRuntime(dotnet);
await import('./main.js');

/** Until the first frame: the IDE's files come first, then those of .NET, which take seconds more to start. */
function showProgress() {
	const start = performance.now();
	let failure = null;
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
			: `${state} · ${Math.round((performance.now() - start) / 1000)} s`;
	}, 250);
}
