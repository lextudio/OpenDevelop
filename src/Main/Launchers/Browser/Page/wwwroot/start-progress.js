// What the visitor sees until the first frame: the step that runs, and what helps when nothing moves or the start has failed. Its look is
// index.html's and page.css's. The console gets the steps too.
import { documentation, language, texts } from './start-texts.js';

/** For one new try without a question, in this tab, until a start succeeds. */
const TriedKey = 'opendevelop-start-tried';
/** Tests set startPatience. */
const PatienceInSeconds = globalThis.startPatience ?? 60;
const SecondsWithoutClock = 10, SecondsAfterAnError = 15, LongPauseInSeconds = 2;

const element = document.getElementById('loading'), text = element.querySelector('p'), button = element.querySelector('button');
let begin = performance.now();
let current = 'page', amount = '', tryAgain = () => location.reload();
/** Seconds in which this page could have shown something, but nothing came. */
let quiet = 0;
let lastTick = begin, shown = '', lastError = null, secondsSinceError = 0;
let isOver = false, isAsking = false;

clearTimeout(globalThis.startTimer);
if (globalThis.isScriptMissing)
	throw new Error('A script of the page is missing'); // index.html has said so.
element.lang = language;
element.classList.remove('failed'); // index.html may have lost patience.
offerNewTry();
const timer = setInterval(tick, 250);
show();
addEventListener('error', e => noteError(e.error ?? e.message));
addEventListener('unhandledrejection', e => noteError(e.reason));
// Without a visible page there is no first frame.
document.addEventListener('visibilitychange', () => quiet = 0);

export const progress = {
	/** Something has moved: the step has begun, or has come as far as `state` says. */
	step(name, state = '') {
		if (name !== current)
			console.log(`[page] start: ${name}, ${Math.round(performance.now() - begin)} ms`);
		[current, amount, quiet, lastError] = [name, state, 0, null];
		show();
	},

	/** How to load the page again, instead of only doing it. */
	useToTryAgain(action) {
		tryAgain = action;
	},

	/** Trying again would not help, but there is the desktop version. */
	unsupported(reason) {
		console.error('[page] ' + reason);
		end(reason);
		button.hidden = true;
		const links = document.createElement('nav');
		links.append(texts.desktop.about, document.createElement('br'), link(texts.desktop.install, 'manual/installation'), link(texts.desktop.compare, 'features/mobile-and-web#at-a-glance'));
		element.append(links);
	},

	/** Waits until the user presses the button. */
	async ask(question, answer) {
		console.warn('[page] ' + question);
		const asked = performance.now();
		isAsking = true;
		element.classList.remove('slow');
		element.classList.add('failed');
		text.innerText = shown = question;
		button.textContent = answer;
		await new Promise(done => button.onclick = done);
		element.classList.remove('failed');
		offerNewTry();
		begin += performance.now() - asked;
		[quiet, lastTick, isAsking] = [0, performance.now(), false];
		show();
	},

	failed(error) {
		if (isOver)
			return;
		const isDownload = current === 'page' || current === 'ide' || current === 'runtime';
		console.error(`[page] start failed at ${current}: ${error?.stack ?? error}`);
		if (!tryOnce())
			end(isDownload ? texts.notDownloaded : texts.notStarted, String(error?.message ?? error));
	},
};

function link(name, page) {
	const a = document.createElement('a');
	a.textContent = name;
	a.href = documentation + page;
	return a;
}

function offerNewTry() {
	button.textContent = texts.again;
	button.onclick = () => {
		stop();
		tryAgain();
	};
}

/** Until .NET runs, an error is the end of start.js. Later it may not matter: the start has failed only if nothing follows. */
function noteError(error) {
	if (error instanceof WebAssembly.RuntimeError)
		return; // release.js
	if (current !== 'start')
		progress.failed(error);
	else if (!lastError)
		[lastError, secondsSinceError] = [error ?? 'unknown error', 0];
}

function tick() {
	if (!element.isConnected || !element.id) { // start.js lets it leave slowly.
		stop();
		sessionStorage.removeItem(TriedKey);
		return;
	}
	if (isAsking)
		return;
	const now = performance.now();
	let seconds = (now - lastTick) / 1000;
	lastTick = now;
	if (seconds > LongPauseInSeconds) // .NET held the thread, so it works, or the computer slept.
		seconds = quiet = 0;
	if (lastError && (secondsSinceError += seconds) > Math.min(SecondsAfterAnError, PatienceInSeconds)) {
		progress.failed(lastError);
		return;
	}
	if (!document.hidden)
		quiet += seconds;
	// Not while the files are read: the page may have asked the user for a folder.
	if (quiet > PatienceInSeconds && current !== 'files' && tryOnce())
		return;
	show();
}

function show() {
	if (isOver)
		return;
	const passed = Math.round((performance.now() - begin) / 1000);
	const line = [texts.steps[current], amount, passed >= SecondsWithoutClock && texts.seconds(passed)].filter(Boolean).join(' · ');
	const isSlow = quiet > PatienceInSeconds;
	element.classList.toggle('slow', isSlow);
	const all = isSlow ? `${line}\n${texts.stalled}` : line;
	if (all !== shown)
		text.innerText = shown = all;
}

/** Nothing of the user's files is written: a new try only loads the page again. */
function tryOnce() {
	if (sessionStorage.getItem(TriedKey))
		return false;
	stop();
	sessionStorage.setItem(TriedKey, current);
	console.warn(`[page] start: nothing after ${current}, one new try`);
	tryAgain();
	return true;
}

function stop() {
	isOver = true;
	clearInterval(timer);
}

function end(message, detail = '') {
	stop();
	element.classList.remove('slow');
	element.classList.add('failed');
	text.textContent = message;
	if (detail) {
		const small = document.createElement('small');
		small.textContent = detail;
		text.append(document.createElement('br'), small);
	}
}
