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
	element.querySelector('p').textContent = missing;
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

/** Until the first frame: the IDE's files come first, then those of .NET, which take seconds more to start. Offers another try when nothing moves. */
function showProgress() {
	const element = document.getElementById('loading'), text = element.querySelector('p');
	const start = performance.now(), LongTime = 60000, TimeWithoutSeconds = 10000;
	let failure = null, lastState = state, lastChange = start;
	addEventListener('error', e => failure ??= e.error?.message ?? e.message);
	addEventListener('unhandledrejection', e => failure ??= String(e.reason?.message ?? e.reason));
	const timer = setInterval(() => {
		if (!element.isConnected || failure)
			clearInterval(timer);
		const now = performance.now();
		if (state !== lastState)
			[lastState, lastChange] = [state, now];
		element.classList.toggle('failed', failure !== null);
		element.classList.toggle('slow', now - lastChange > LongTime);
		text.textContent = failure !== null ? 'OpenDevelop could not start: ' + failure
			: now - start < TimeWithoutSeconds ? state : `${state} · ${Math.round((now - start) / 1000)} s`;
	}, 250);

	// OpenAvalon removes the element with the first frame, which it then uncovers slowly.
	new MutationObserver((_, observer) => {
		if (element.isConnected)
			return;
		observer.disconnect();
		element.removeAttribute('id');
		element.className = 'leaving';
		element.onanimationend = () => element.remove();
		document.body.append(element);
	}).observe(document.body, { childList: true });
}
