// The sign-in at GitHub, with a GitHub App whose secret only the site's server has (Site/server.js). The token stays in the memory of this page
// and goes along with Git's requests; the next visit signs in again.
import { hideNotice, showNotice } from './notices.js';
import { texts } from './start-texts.js';

const NoticeId = 'sign-in-notice';
const channel = new BroadcastChannel('opendevelop-sign-in');

/** { id, authorize, install }, or null where the site has no app. */
let app;
let token = null, ends = 0;
/** Ends the question that stands there. */
let giveUp = () => {};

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

/** Asks the user. Gives the code of GitHub and what goes with it, or null when they do not want to. */
async function askForCode(repository, cancelled) {
	const verifier = random(), state = random();
	const challenge = encode(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))));
	const address = `${app.authorize}?${new URLSearchParams({ client_id: app.id, redirect_uri: location.origin + '/github/signed-in', state, code_challenge: challenge, code_challenge_method: 'S256' })}`;
	const { promise, resolve } = Promise.withResolvers();
	const refuse = [texts.signIn.cancel, () => resolve(null)];
	const open = () => {
		// GitHub's page may not know this one, so there is no way to see that its window was closed.
		window.open(address, '_blank', 'popup,width=600,height=760');
		showNotice(NoticeId, texts.signIn.waiting, [texts.signIn.again, open], refuse);
	};
	showNotice(NoticeId, texts.signIn.question(repository), [texts.signIn.start, open], refuse);
	channel.onmessage = ({ data }) => {
		if (data.state === state)
			resolve(data.code ? { code: data.code, verifier } : null);
	};
	try {
		return await Promise.race([promise, cancelled]);
	} finally {
		channel.onmessage = null;
		hideNotice(NoticeId);
	}
}

async function signIn(repository) {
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
	return token;
}

/**
 * Answers git/network.js on this port. It says { repository, refused }, refused is a token that did not do, and gets
 * { token, install, hasSignIn, error }.
 * There is a token at once if the user has signed in.
 */
export function answerOn(port) {
	port.onmessage = async ({ data: { repository, refused } }) => {
		try {
			if (token === refused || Date.now() > ends)
				token = null;
			const { install } = await findApp() ?? {};
			port.postMessage({ token: app && (token ?? await signIn(repository)), install, hasSignIn: !!app });
		} catch (e) {
			port.postMessage({ token: null, error: e.message });
		}
	};
}

/** For a command that has ended. */
export function cancelSignIn() {
	giveUp();
}
