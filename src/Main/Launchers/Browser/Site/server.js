// The Cloudflare Worker of the published site, for what static files cannot do: Git's requests, which GitHub does not take from a page of
// another site, the sign-in, and the address /open/<owner>/<repository>, which is the page itself. It keeps nothing and logs nothing.
//
// With the variables GITHUB_APP_ID (the "Client ID" of a GitHub App) and GITHUB_APP_SECRET it works only for users who have signed in, also for public
// repositories. Without them there is no sign-in, and everybody can read public ones. GITHUB_APP_NAME, the last part of the app's address at GitHub, lets the page say where to install it. GITHUB and GITHUB_API are other servers, for tests.
const git = /^\/github\/((?!\.{1,2}\/)[\w.-]+\/(?!\.{1,2}\.git\/)[\w.-]+)\.git\/(info\/refs\?service=git-(upload|receive)-pack|git-(upload|receive)-pack)$/;
const isolated = { 'Cross-Origin-Opener-Policy': 'same-origin', 'Cross-Origin-Embedder-Policy': 'require-corp', 'X-Content-Type-Options': 'nosniff', 'Referrer-Policy': 'no-referrer' };

/** GitHub sends the user back to it, in the window that sign-in.js has opened. */
const signedIn = `<!DOCTYPE html><meta charset="utf-8"><title>OpenDevelop</title><p>You can close this window.</p><script>
new BroadcastChannel('opendevelop-sign-in').postMessage(Object.fromEntries(new URLSearchParams(location.search)));
history.replaceState(null, '', location.pathname);
close();
</script>`;

const json = (value, status = 200) => Response.json(value, { status, headers: { ...isolated, 'Cache-Control': 'no-store' } });

export default {
	async fetch(request, env) {
		const { origin, pathname, search } = new URL(request.url);
		if (pathname.startsWith('/open/')) {
			const page = await env.ASSETS.fetch(new Request(origin + '/', { headers: request.headers }));
			const headers = new Headers(page.headers);
			for (const [name, value] of Object.entries(isolated))
				headers.set(name, value);
			return new Response(page.body, { status: page.status, headers });
		}
		if (!pathname.startsWith('/github/'))
			return env.ASSETS.fetch(request);

		const gitHub = env.GITHUB ?? 'https://github.com', hasApp = !!(env.GITHUB_APP_ID && env.GITHUB_APP_SECRET);
		if (pathname === '/github/signed-in' && request.method === 'GET')
			return new Response(signedIn, { headers: { ...isolated, 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' } });
		// Nobody else may use this server, and no other page the user's sign-in.
		if (request.headers.get('Sec-Fetch-Site') !== 'same-origin')
			return new Response('Only for the pages of this site', { status: 403, headers: isolated });
		if (pathname === '/github/app' && request.method === 'GET') {
			return hasApp ? json({ id: env.GITHUB_APP_ID, authorize: gitHub + '/login/oauth/authorize', install: env.GITHUB_APP_NAME ? `${gitHub}/apps/${env.GITHUB_APP_NAME}/installations/new` : null, api: env.GITHUB_API ?? 'https://api.github.com/' })
				: json(null, 404);
		}
		if (pathname === '/github/token' && request.method === 'POST' && hasApp)
			return exchange(await request.json().catch(() => ({})), env, gitHub, origin);

		const [, name, rest] = (pathname + search).match(git) ?? [];
		if (!name || request.method !== (rest.startsWith('info/') ? 'GET' : 'POST'))
			return new Response('Not a request of Git', { status: 404, headers: isolated });
		// GitHub itself refuses a token that is not good, also for a public repository.
		if (hasApp && !request.headers.has('Authorization'))
			return new Response('Needs a sign-in', { status: 401, headers: { ...isolated, 'Cache-Control': 'no-store' } });
		return pass(request, gitHub, name, rest);
	},
};

async function pass(request, gitHub, name, rest) {
	const headers = new Headers({ 'User-Agent': 'git/2.0 (OpenDevelop for the web)' }); // GitHub answers other programs with a page.
	for (const key of ['Accept', 'Authorization', 'Content-Type', 'Git-Protocol']) {
		if (request.headers.has(key))
			headers.set(key, request.headers.get(key));
	}
	const isFirst = request.method === 'GET';
	const answer = await fetch(`${gitHub}/${name}.git/${rest}`, { method: request.method, headers, body: request.body, redirect: isFirst ? 'follow' : 'manual', ...(isFirst ? {} : { duplex: 'half' }) });
	const passed = new Headers({ ...isolated, 'Content-Type': answer.headers.get('Content-Type') ?? 'application/octet-stream', 'Cache-Control': 'no-store' });
	// Where a renamed repository is now: git/network.js asks there from then on, as only this first request follows to it.
	const last = isFirst && answer.url.startsWith(gitHub + '/') && answer.url.slice(gitHub.length).match(/^\/([^/]+\/[^/]+)\.git\/info\/refs\?/);
	if (last)
		passed.set('X-Repository', last[1]);
	return new Response(answer.body, { status: answer.status, headers: passed });
}

/** The code that GitHub gave the user for a token of eight hours. Only the page that has asked for the code knows the verifier. */
async function exchange({ code, verifier }, env, gitHub, origin) {
	if (typeof code !== 'string' || typeof verifier !== 'string')
		return json({ error: 'no code' }, 400);
	const answer = await fetch(gitHub + '/login/oauth/access_token', {
		method: 'POST', headers: { Accept: 'application/json', 'User-Agent': 'OpenDevelop for the web' },
		body: new URLSearchParams({ client_id: env.GITHUB_APP_ID, client_secret: env.GITHUB_APP_SECRET, code, code_verifier: verifier, redirect_uri: origin + '/github/signed-in' }),
	});
	const { access_token: token, expires_in: seconds, error } = await answer.json().catch(() => ({}));
	return token ? json({ token, seconds: seconds ?? null }) : json({ error: error ?? `GitHub answered with status ${answer.status}` }, 502);
}
