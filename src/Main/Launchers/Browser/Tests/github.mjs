// Stands for https://github.com in the tests: the bare repositories <folder>/<owner>/<name>.git, by the installed git.
import { execFileSync, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';

/** Of the GitHub App. */
export const app = { GITHUB_APP_ID: 'Iv1.test', GITHUB_APP_SECRET: 'a secret', GITHUB_APP_NAME: 'opendevelop-test' };
const Token = 'ghu_test';

const settings = ['-c', 'user.name=Ada', '-c', 'user.email=ada@example.com', '-c', 'init.defaultBranch=main'];

export async function startGitHub() {
	const root = mkdtempSync(join(tmpdir(), 'opendevelop-github-'));
	const git = (folder, ...args) => execFileSync('git', [...settings, ...args], { cwd: folder, encoding: 'utf8' });
	const hub = {
		/** Old name -> new name. */
		renamed: {},
		/** Requests for this repository get no answer. */
		silent: null,
		/** The repositories that need a sign-in to be read. All need one for changes. */
		hidden: new Set(),

		/** Makes the repository "owner/name", or adds a commit to a branch of it. */
		commit(name, files, message = 'A commit', branch = 'main') {
			const bare = join(root, name + '.git'), work = mkdtempSync(join(root, 'work-'));
			mkdirSync(dirname(bare), { recursive: true });
			try {
				git(root, 'clone', '-q', bare, work);
				if (git(work, 'branch', '-a').includes('/' + branch))
					git(work, 'checkout', '-q', branch);
				else
					git(work, 'checkout', '-q', '-b', branch);
			} catch {
				git(root, 'init', '-q', '--bare', bare);
				git(root, 'init', '-q', work);
				git(work, 'remote', 'add', 'origin', bare);
			}
			for (const [file, text] of Object.entries(files)) {
				mkdirSync(dirname(join(work, file)), { recursive: true });
				writeFileSync(join(work, file), text);
			}
			git(work, 'add', '.');
			git(work, 'commit', '-q', '-m', message);
			git(work, 'push', '-q', 'origin', `HEAD:${branch}`);
			rmSync(work, { recursive: true });
		},
		/** What the signed-in user finds: [name, whether it is private] of each. */
		repositories: [],
		git: (name, ...args) => git(join(root, name + '.git'), ...args),
		stop() {
			server.closeAllConnections();
			server.close();
			rmSync(root, { recursive: true });
		},
	};

	/** What the last page has asked for. */
	let challenge = '';
	const server = createServer((request, response) => {
		const { pathname, search } = new URL(request.url, 'http://localhost'), [, name, rest] = pathname.match(/^\/([^/]+\/[^/]+)\.git(\/.+)$/) ?? [];
		if (pathname === '/login/oauth/authorize') { // The user agrees at once.
			const query = new URLSearchParams(search);
			challenge = query.get('code_challenge');
			response.writeHead(302, { Location: `${query.get('redirect_uri')}?code=the-code&state=${query.get('state')}` }).end();
			return;
		}
		if (pathname === '/login/oauth/access_token') {
			let body = '';
			request.on('data', part => body += part).on('end', () => {
				const values = Object.fromEntries(new URLSearchParams(body));
				const isRight = values.client_id === app.GITHUB_APP_ID && values.client_secret === app.GITHUB_APP_SECRET && values.code === 'the-code'
					&& createHash('sha256').update(values.code_verifier).digest('base64url') === challenge;
				response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(isRight ? { access_token: Token, expires_in: 28800 } : { error: 'bad_verification_code' }));
			});
			return;
		}
		if (pathname.startsWith('/api/')) { // Stands for https://api.github.com, which answers pages of all sites.
			response.setHeader('Access-Control-Allow-Origin', '*');
			response.setHeader('Access-Control-Allow-Headers', 'Authorization, X-GitHub-Api-Version');
			response.setHeader('Cross-Origin-Resource-Policy', 'cross-origin');
			const json = (status, value) => response.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(value));
			const all = hub.repositories.map(([full, isPrivate]) => ({
				name: full.split('/')[1], full_name: full, owner: { login: full.split('/')[0] }, description: `About ${full}`, private: isPrivate, archived: false,
				default_branch: 'main', language: 'C#', pushed_at: '2026-12-01T00:00:00Z', html_url: `https://github.com/${full}`,
			}));
			if (request.method === 'OPTIONS')
				response.writeHead(204).end();
			else if (pathname === '/api/picture')
				response.writeHead(200, { 'Content-Type': 'image/png' }).end(Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64'));
			else if (request.headers.authorization !== 'Bearer ' + Token)
				json(401, { message: 'Requires authentication' });
			else if (pathname === '/api/user')
				json(200, { login: 'ada', name: 'Ada Lovelace', avatar_url: hub.address + '/api/picture', html_url: 'https://github.com/ada' });
			else if (pathname === '/api/user/repos')
				json(200, all.filter(repository => repository.owner.login === 'ada'));
			else if (pathname === '/api/users/ada/repos')
				json(200, all.filter(repository => repository.owner.login === 'ada' && !repository.private));
			else if (pathname === '/api/user/installations')
				json(200, { total_count: 1, installations: [{ id: 7 }] });
			else if (pathname === '/api/user/installations/7/repositories')
				json(200, { total_count: all.length, repositories: all });
			else
				json(404, { message: 'Not Found' });
			return;
		}
		if (name === hub.silent)
			return;
		if (hub.renamed[name]) {
			response.writeHead(301, { Location: `/${hub.renamed[name]}.git${rest}${search}` }).end();
			return;
		}
		const isSignedIn = request.headers.authorization === 'Basic ' + Buffer.from('x-access-token:' + Token).toString('base64');
		if (!isSignedIn && (hub.hidden.has(name) || (pathname + search).includes('git-receive-pack'))) {
			response.writeHead(401, { 'WWW-Authenticate': 'Basic realm="GitHub"' }).end();
			return;
		}
		const program = spawn('git', ['http-backend'], {
			env: {
				...process.env, GIT_PROJECT_ROOT: root, GIT_HTTP_EXPORT_ALL: '1', PATH_INFO: pathname, QUERY_STRING: search.slice(1), REQUEST_METHOD: request.method,
				CONTENT_TYPE: request.headers['content-type'] ?? '', CONTENT_LENGTH: request.headers['content-length'] ?? '',
				...(isSignedIn ? { REMOTE_USER: 'ada' } : {}), ...(request.headers['git-protocol'] ? { GIT_PROTOCOL: request.headers['git-protocol'] } : {}),
			}, stdio: ['pipe', 'pipe', 'inherit'],
		});
		request.pipe(program.stdin);
		const parts = [];
		program.stdout.on('data', part => parts.push(part));
		program.on('close', () => {
			const all = Buffer.concat(parts), end = all.indexOf('\r\n\r\n'), headers = {};
			let status = 200;
			for (const line of all.subarray(0, end).toString().split('\r\n')) {
				const [key, value] = line.split(/: (.*)/);
				if (key === 'Status')
					status = parseInt(value);
				else
					headers[key] = value;
			}
			response.writeHead(status, headers).end(all.subarray(end + 4));
		});
	});
	await new Promise(done => server.listen(0, '127.0.0.1', done));
	hub.address = `http://127.0.0.1:${server.address().port}`;
	return hub;
}
