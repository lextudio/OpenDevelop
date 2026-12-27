// Asks GitHub for worker.js, which waits for each part. GitHub does not answer pages of other sites, so the site's own server passes the
// requests on (Site/server.js).
const Status = 0, Written = 1, Taken = 2, End = 3;
const allowed = /^https:\/\/github\.com\/((?!\.{1,2}\/)[\w.-]+\/(?!\.{1,2}\.git\/)[\w.-]+\.git\/(info\/refs\?service=git-(upload|receive)-pack|git-(upload|receive)-pack))$/;
/** Ends the request before. */
let current = new AbortController();
/** To ../sign-in.js. */
let signIn;
/** Renamed repositories, and where they are. */
const moved = new Map();

onmessage = ({ data }) => {
	if (data.signIn) {
		signIn = data.signIn;
		signIn.onmessage = ({ data }) => data.hasSignedOut ? token = null : takeSignIn(data);
		return;
	}
	current.abort();
	current = new AbortController();
	answer(data, current.signal);
};

async function answer({ method, address, protocol, body, state, buffer }, signal) {
	const { begin, write, end } = writerTo(state, buffer);
	try {
		const [, path] = address.match(allowed) ?? [];
		if (!path) {
			begin(599);
			await write(new TextEncoder().encode(`${address.replace(/\.git\/.*/, '')} is not at https://github.com, the only place that a page can reach`));
			end(2);
			return;
		}
		const { response, signedIn } = await requestWithSignIn(method, path, protocol, body, signal), name = response.headers.get('X-Repository');
		if (name)
			moved.set(path.slice(0, path.indexOf('.git/')), name);
		begin(response.status);
		if (response.status === 200) {
			for await (const part of response.body)
				await write(part);
		} else {
			await write(new TextEncoder().encode(reasonOf(response, path, signedIn)));
		}
		end(1);
	} catch (e) {
		if (Atomics.load(state, Status) === 0) {
			begin(599);
			await write(new TextEncoder().encode(`GitHub cannot be reached: ${e.message}`));
		}
		end(2);
	}
}

/** The token that did last. */
let token = null;
/** Gets the answer to the question for one. */
let takeSignIn = () => {};

/** 401 asks for a sign-in: from the site's server for everything if it has one, from GitHub for private repositories and changes. */
async function requestWithSignIn(method, path, protocol, body, signal) {
	let response = await request(method, path, protocol, body, signal), signedIn = { token };
	if (response.status === 401) {
		signedIn = await new Promise(answer => {
			takeSignIn = answer;
			signIn.postMessage({ repository: path.slice(0, path.indexOf('.git/')), refused: token });
		});
		token = signedIn.token;
		if (token)
			response = await request(method, path, protocol, body, signal);
	}
	return { response, signedIn };
}

function request(method, path, protocol, body, signal) {
	const service = path.match(/git-\w+-pack$/)[0], end = path.indexOf('.git/'), name = path.slice(0, end);
	const own = { ...(token ? { Authorization: 'Basic ' + btoa('x-access-token:' + token) } : {}), ...(protocol ? { 'Git-Protocol': protocol } : {}) };
	return fetch(`/github/${moved.get(name) ?? name}${path.slice(end)}`, method === 'POST'
		? { signal, method, body, headers: { ...own, 'Content-Type': `application/x-${service}-request`, Accept: `application/x-${service}-result` } }
		: { signal, headers: own, cache: 'no-store' });
}

function reasonOf({ status }, path, { token, install, hasSignIn, error }) {
	const name = path.slice(0, path.indexOf('.git/'));
	const changes = path.includes('receive-pack');
	if (token && (status === 403 || status === 404))
		return (changes ? `you may not change ${name}` : `GitHub shows you no repository ${name}`) + (install ? `. If it is yours, OpenDevelop has to be installed for it: ${install}` : '');
	if (status === 401 && hasSignIn && !error)
		return `Git needs a sign-in at GitHub for ${name}`;
	if (status === 401 || status === 403 || status === 404)
		return (error ?? (changes ? `GitHub takes no changes for ${name} without a sign-in` : `GitHub has no public repository ${name}`));
	return status === 429 ? 'GitHub gets too many requests at the moment. Try again later' : `GitHub answered with status ${status}`;
}

/** The other side of worker.js's `open` and `read`. */
function writerTo(state, buffer) {
	function begin(status) {
		Atomics.store(state, Status, status);
		Atomics.notify(state, Status);
	}

	async function write(part) {
		while (part.length > 0) {
			const written = Atomics.load(state, Written);
			let taken;
			while (written - (taken = Atomics.load(state, Taken)) === buffer.length)
				await Atomics.waitAsync(state, Taken, taken).value;
			const at = written % buffer.length, count = Math.min(part.length, buffer.length - (written - taken), buffer.length - at);
			buffer.set(part.subarray(0, count), at);
			part = part.subarray(count);
			Atomics.store(state, Written, written + count);
			Atomics.notify(state, Written);
		}
	}

	function end(how) {
		Atomics.store(state, End, how);
		Atomics.notify(state, End);
		Atomics.notify(state, Written);
	}

	return { begin, write, end };
}

postMessage('ready');
