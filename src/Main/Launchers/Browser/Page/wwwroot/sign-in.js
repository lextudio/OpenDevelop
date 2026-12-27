// The sign-in at GitHub, with a GitHub App whose secret only the site's server has (Site/server.js). The token stays in the memory of this page
// and goes along with Git's requests and those of the IDE's GitHub add-in; the next visit signs in again.
import { hideNotice, showNotice } from './notices.js';
import { texts } from './start-texts.js';

const NoticeId = 'sign-in-notice';
const channel = new BroadcastChannel('opendevelop-sign-in');

/** { id, authorize, install, api }, or null where the site has no app. */
let app;
let token = null, ends = 0;
/** The question that stands there: everybody who asks meanwhile gets its answer. */
let question = null;
/** Ends it. */
let giveUp = () => {};
let isForGit = false;
/** Of the IDE. */
let changed = () => {};
/** To git/network.js. */
let gitPort = null;

const encode = bytes => btoa(String.fromCharCode(...bytes)).replaceAll('+', '-').replaceAll('/', '_').replaceAll('=', '');
const random = () => encode(crypto.getRandomValues(new Uint8Array(32)));

async function findApp() {
	if (app === undefined) {
		const answer = await fetch('/github/app', { cache: 'no-store' });
		if (!answer.ok && answer.status !== 404)
			throw new Error(`the server answered with status ${answer.status}`);
		app = answer.ok ? await answer.json() : null;
	}
	return app;
}

/**
 * Asks the user. Gives the code of GitHub and what goes with it, or null when they do not want to.
 * @param repository for which Git asks; without one the user has just clicked on a button of the IDE
 */
async function askForCode(repository, cancelled) {
	const verifier = random(), state = random();
	const challenge = encode(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))));
	const address = `${app.authorize}?${new URLSearchParams({ client_id: app.id, redirect_uri: location.origin + '/github/signed-in', state, code_challenge: challenge, code_challenge_method: 'S256' })}`;
	const { promise, resolve } = Promise.withResolvers();
	const refuse = [texts.signIn.cancel, () => resolve(null)];
	const open = () => {
		// GitHub's page may not know this one, so there is no way to see that its window was closed. Null: the browser wants another click.
		const isOpen = window.open(address, '_blank', 'popup,width=600,height=760') !== null;
		showNotice(NoticeId, isOpen ? texts.signIn.waiting : texts.signIn.blocked, [isOpen ? texts.signIn.again : texts.signIn.start, open], refuse);
	};
	if (repository)
		showNotice(NoticeId, texts.signIn.question(repository), [texts.signIn.start, open], refuse);
	channel.onmessage = ({ data }) => {
		if (data.state === state)
			resolve(data.code ? { code: data.code, verifier } : null);
	};
	if (!repository)
		open();
	try {
		return await Promise.race([promise, cancelled]);
	} finally {
		channel.onmessage = null;
		hideNotice(NoticeId);
	}
}

const goodToken = () => token && Date.now() < ends ? token : null;

function signIn(repository) {
	if (!question) {
		isForGit = !!repository;
		question = askForToken(repository).finally(() => question = null);
	}
	return question;
}

async function askForToken(repository) {
	const cancelled = Promise.withResolvers();
	giveUp = () => cancelled.resolve(null);
	const code = await askForCode(repository, cancelled.promise);
	if (!code)
		return null;
	const answer = await fetch('/github/token', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(code) });
	const { token: text, seconds, error } = await answer.json();
	if (!text)
		throw new Error(`GitHub did not sign you in: ${error}`);
	token = text;
	ends = seconds ? Date.now() + (seconds - 60) * 1000 : Infinity;
	changed();
	return token;
}

/**
 * Answers git/network.js on this port. It says { repository, refused }, refused is a token that did not do, and gets
 * { token, install, hasSignIn, error }.
 * There is a token at once if the user has signed in.
 */
export function answerOn(port) {
	gitPort = port;
	port.onmessage = async ({ data: { repository, refused } }) => {
		try {
			if (token && token === refused) {
				token = null;
				changed();
			}
			const { install } = await findApp() ?? {};
			port.postMessage({ token: app && (goodToken() ?? await signIn(repository)), install, hasSignIn: !!app });
		} catch (e) {
			port.postMessage({ token: null, error: e.message });
		}
	};
}

/** For a command that has ended. */
export function cancelSignIn() {
	if (isForGit)
		giveUp();
}

/** For PageSignIn.cs. */
export const gitHub = {
	/** @param listener called after somebody has signed in or out */
	listen(listener) {
		changed = listener;
	},
	/** Two lines, empty without an app: the address of GitHub's programming interface and that of the page where the app is installed. */
	async addresses() {
		const { api = '', install } = await findApp() ?? {};
		return `${api}\n${install ?? ''}`;
	},
	token: () => goodToken() ?? '',
	async signIn() {
		if (!await findApp())
			throw new Error('This site has no sign-in at GitHub.');
		return !!(goodToken() ?? await signIn(null));
	},
	signOut() {
		token = null;
		gitPort?.postMessage({ hasSignedOut: true });
	},
};
