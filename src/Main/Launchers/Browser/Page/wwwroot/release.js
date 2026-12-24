// The page starts again when .NET ends, when the browser loses the graphics device, and for a newer version of the site. What was open is
// open again then (Shared/LastSession.cs).
import { files } from './files.js';
import { showNotice } from './notices.js';
import { version } from './version.js';
import { progress } from './start-progress.js';
import { texts } from './start-texts.js';

/** Why the page starts again; when .NET ended last. Both are this tab's. */
const RestartKey = 'opendevelop-restart', EndedKey = 'opendevelop-ended';
const HourInMilliseconds = 3600000, ShortTime = 180000;

let hasEnded = false;
/** Workers still send then, and .NET takes nothing any more. */
export const hasRuntimeEnded = () => hasEnded;
const reasonOfStart = sessionStorage.getItem(RestartKey);
sessionStorage.removeItem(RestartKey);
/** Nobody has asked for this start. */
export const isRestart = !!reasonOfStart;

/** How often this tab has lost the graphics device without drawing for a minute in between. Tests set steadySeconds. */
const LossesKey = 'opendevelop-device-lost', LossesToStop = 2, SteadySeconds = globalThis.steadySeconds ?? 60;
/** OpenAvalon loads the page again after each loss. Then the start waits for the user, or it would never end. */
export const isLosingDevice = Number(sessionStorage.getItem(LossesKey)) >= LossesToStop;

/** A question before the start. When the user loads the page again instead, it still knows why it started. */
export async function ask(question, answer) {
	if (reasonOfStart)
		sessionStorage.setItem(RestartKey, reasonOfStart);
	await progress.ask(question, answer);
	sessionStorage.removeItem(RestartKey);
}

/** For BrowserStartup.cs. A second tab leaves alone what the first one has open. */
export function sessionToRestore() {
	if (!files.canSave() || reasonOfStart === 'nothing')
		return 'nothing';
	return reasonOfStart ? 'all' : 'unsaved';
}

/** Another try after a start that did not succeed, which brings back the same as this one. */
export function startOver() {
	if (reasonOfStart)
		sessionStorage.setItem(RestartKey, reasonOfStart);
	location.reload();
}

function startAgain(reason) {
	sessionStorage.setItem(RestartKey, reason);
	location.reload();
}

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
	showReason();
}

/** Starts again by itself, but not again and again: what is open may be the cause. The files that the IDE wrote are the page's, not .NET's. */
async function showEnd(reason) {
	if (hasEnded)
		return;
	hasEnded = true;
	console.error('[page] .NET ended: ' + (reason?.stack ?? reason));
	const areKept = await Promise.race([files.prepareRestart({ hasRuntimeEnded: true }), new Promise(resolve => setTimeout(resolve, 10000, false))]);
	const isFirst = Date.now() - Number(sessionStorage.getItem(EndedKey)) > ShortTime;
	sessionStorage.setItem(EndedKey, Date.now());
	if (areKept && isFirst) {
		startAgain('ended');
		return;
	}
	const page = document.createElement('div'), text = document.createElement('p'), buttons = document.createElement('div'), details = document.createElement('small');
	page.id = 'ended';
	text.textContent = 'OpenDevelop has stopped because of an error. ' + (areKept
		? 'Your files are kept, and so is the text that was not saved.'
		: 'This page could not keep files, so all changes are lost.');
	for (const [name, part] of [['Start again', 'ended'], ['Start with nothing open', 'nothing']]) {
		const button = document.createElement('button');
		button.textContent = name;
		button.onclick = () => startAgain(part);
		buttons.append(button);
	}
	details.textContent = String(reason?.message ?? reason);
	page.append(text, buttons, details);
	document.body.append(page);
	buttons.firstChild.focus();
}

/**
 * OpenAvalon writes to the page's status that the device is lost, and loads the page again; or that it is lost again or destroyed, and does
 * nothing more. Its status is behind the canvas.
 */
function watchGraphics() {
	const title = document.getElementById('status-title');
	let drawnSeconds = 0;
	const timer = setInterval(() => {
		if (document.getElementById('loading') || ++drawnSeconds < SteadySeconds)
			return;
		clearInterval(timer);
		sessionStorage.removeItem(LossesKey);
	}, 1000);
	new MutationObserver(() => {
		if (/device (lost again|destroyed)/.test(title.textContent)) {
			clearInterval(timer);
			showNotice('restart-notice', texts.deviceLost, [texts.again, async () => {
				await files.prepareRestart();
				sessionStorage.setItem(LossesKey, LossesToStop - 1); // The user has answered; the next loss asks again.
				startAgain('device');
			}]);
			return;
		}
		if (!title.textContent.includes('device lost') || sessionStorage.getItem(RestartKey))
			return;
		clearInterval(timer);
		sessionStorage.setItem(RestartKey, 'device');
		sessionStorage.setItem(LossesKey, Number(sessionStorage.getItem(LossesKey)) + 1);
		files.prepareRestart();
	}).observe(title, { childList: true });
}

function showReason() {
	const text = {
		ended: 'OpenDevelop stopped because of an error and started again. What was open is open again, also text that was not saved.',
		device: 'The browser lost the graphics device, so OpenDevelop started again. What was open is open again, also text that was not saved.',
		nothing: 'Text that was not saved is in a folder "unsaved-…" in /home.',
	}[reasonOfStart];
	if (text)
		showNotice('restart-notice', text, ['Close']);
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
			['Load it now', async () => await files.prepareRestart() ? startAgain('update') : location.reload()], ['Later']);
}

let lastLook = Date.now();
document.addEventListener('visibilitychange', () => {
	if (document.hidden || Date.now() - lastLook < HourInMilliseconds)
		return;
	lastLook = Date.now();
	lookForUpdate();
});
