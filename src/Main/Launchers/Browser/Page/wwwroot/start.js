// Downloads the IDE and starts .NET. `globalThis.shell` is what IdeLauncher.cs and Services call.
import { writeArchive, SdkFolder } from './filesystem.js';
import { download, megabytes } from './download.js';
import { loadSdk } from './sdk.js';
import { build } from './build.js';
import { resourceLoader } from './parts.js';
import { files } from './files.js';
import { git } from './git.js';
import { clone } from './clone.js';
import { gitHub } from './sign-in.js';
import { folders } from './folders.js';
import { saveFile } from './save-file.js';
import { csharpService } from './csharp-service.js';
import { designer } from './designer.js';
import { testActions } from './test-actions.js';
import { ask, isLosingDevice, isRestart, sessionToRestore, startOver, watchRuntime } from './release.js';
import { missingRequirement } from './requirements.js';
import { isDrawingVisible } from './drawing-check.js';
import { texts } from './start-texts.js';
import { progress } from './start-progress.js';
import { drawAlsoWhenHidden } from './frames.js';

const option = name => new URLSearchParams(location.search).get(name) ?? '';

uncoverSlowly();
progress.useToTryAgain(startOver);
progress.step('checks');
drawAlsoWhenHidden(() => build.hasTabs());
const missing = await missingRequirement();
if (missing) {
	progress.unsupported(missing);
	throw new Error(missing); // Nothing is downloaded.
}
// The check may be wrong, so the user decides. When the IDE has to start again by itself, the answer still holds.
const AnywayKey = 'opendevelop-start-anyway';
if (isLosingDevice)
	await ask(texts.deviceLost, texts.again);
else if (!(isRestart && sessionStorage.getItem(AnywayKey)) && !await isDrawingVisible()) {
	await ask(texts.drawing, texts.anyway);
	sessionStorage.setItem(AnywayKey, 'yes');
}

progress.step('ide');
const kept = files.load(); // Asks for the user's folders, which can take as long as the downloads.
kept.then(clone.begin);
const [ide, sdkOutline] = await Promise.all([
	download('ide.tar', { onProgress: size => progress.step('ide', megabytes(size)) }),
	download('sdk-outline.tar'),
]);
progress.step('files');
await kept;
progress.step('runtime');

globalThis.shell = {
	option,
	isProgram: () => false, // program.js
	unpack(folder) {
		writeArchive(folder, ide);
		writeArchive(SdkFolder, sdkOutline);
		build.prepare(folder, loadSdk);
		files.restore();
		git.prepare();
	},
	loadSdk,
	build,
	git,
	clone,
	gitHub,
	files,
	folders,
	saveFile,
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
dotnet.withModuleConfig({
	onDownloadResourceProgress: (loaded, all) => loaded < all ? progress.step('runtime', `${loaded} / ${all}`) : progress.step('start'),
});
watchRuntime(dotnet);
await import('./main.js');

/** OpenAvalon removes the element with the first frame, which it then uncovers slowly. */
function uncoverSlowly() {
	const element = document.getElementById('loading');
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
