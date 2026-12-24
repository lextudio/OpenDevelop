// What a visitor sees when .NET ends, when the browser loses the graphics device, and when the site has a newer version.
import { files } from './files.js';
import { showNotice } from './notices.js';
import { version } from './version.js';

const DeviceLostKey = 'opendevelop-device-lost';
const HourInMilliseconds = 3600000;

let hasEnded = false;

/** Before .NET starts. `dotnet` is its builder. */
export function watchRuntime(dotnet) {
	dotnet.withModuleConfig({
		onAbort: reason => showEnd(reason),
		onExit: code => showEnd(`exit code ${code}`),
	});
	// After a trap the state of .NET is unknown, also when nothing has called abort.
	addEventListener('error', e => e.error instanceof WebAssembly.RuntimeError && showEnd(e.error));
	addEventListener('unhandledrejection', e => e.reason instanceof WebAssembly.RuntimeError && showEnd(e.reason));
	watchGraphics();
}

/** The files that the IDE wrote are the page's, not .NET's. Text that was only typed is lost. */
function showEnd(reason) {
	if (hasEnded)
		return;
	hasEnded = true;
	console.error('[page] .NET ended: ' + (reason?.stack ?? reason));
	const areKept = files.runtimeEnded();
	const page = document.createElement('div'), text = document.createElement('p'), button = document.createElement('button'), details = document.createElement('small');
	page.id = 'ended';
	text.textContent = 'OpenDevelop has stopped because of an error. ' + (areKept
		? 'Saved files are kept; changes that were not saved are lost.'
		: 'This page could not keep files, so all changes are lost.');
	button.textContent = 'Start again';
	button.onclick = () => location.reload();
	details.textContent = String(reason?.message ?? reason);
	page.append(text, button, details);
	document.body.append(page);
	button.focus();
}

/** OpenAvalon writes to the page's status that the device is lost, and loads the page again. The next page says why. */
function watchGraphics() {
	const title = document.getElementById('status-title');
	new MutationObserver(() => title.textContent.includes('device lost') && sessionStorage.setItem(DeviceLostKey, '1')).observe(title, { childList: true });
	if (sessionStorage.getItem(DeviceLostKey)) {
		sessionStorage.removeItem(DeviceLostKey);
		showNotice('device-notice', 'The browser lost the graphics device, so OpenDevelop started again.', ['Close']);
	}
}

/** Asks the site for its version: now and then, and whenever a file of this version is gone. */
export async function lookForUpdate() {
	if (!version)
		return;
	let latest;
	try {
		const response = await fetch(location.pathname, { cache: 'no-cache' });
		latest = response.ok && (await response.text()).match(/<base href="(v-[0-9a-f]+)\/">/)?.[1];
	} catch {
		return; // Offline.
	}
	if (latest && latest !== version)
		showNotice('update-notice', 'There is a new version of OpenDevelop. It loads with the next start and keeps your files.',
			['Load it now', () => location.reload()], ['Later']);
}

let lastLook = Date.now();
document.addEventListener('visibilitychange', () => {
	if (document.hidden || Date.now() - lastLook < HourInMilliseconds)
		return;
	lastLook = Date.now();
	lookForUpdate();
});
