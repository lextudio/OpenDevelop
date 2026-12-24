// Works for a long time in one page: edits, builds, runs and debugs the sample again and again, and writes every minute how the page does.
//     node Tests/soak.mjs [minutes, 30]        SITE and BROWSER_PATH as for run.mjs; needs a site of the Debug build, for its named actions
// Tests/out/soak.csv gets the numbers, soak.log the page's console. Fails when the page stops answering, starts again, or a step does not end.
import { execFileSync, spawn } from 'node:child_process';
import { appendFileSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { Browser, sleep, until } from './browser.mjs';

const here = dirname(fileURLToPath(import.meta.url)), results = join(here, 'out');
const site = process.env.SITE ?? join(here, '../Page/out/wwwroot'), minutes = Number(process.argv[2] ?? 30);
const project = '/ide/samples/Menu/Menu.csproj', program = '/ide/samples/Menu/Program.cs', QuestionLine = 6;
const counts = { edits: 0, runs: 0, debugs: 0 };
let browser, address, question = 'Your name', step = 'start', began;

const watch = `
	globalThis.soak = { frames: 0, longestGap: 0, workers: 0, last: performance.now() };
	requestAnimationFrame(function frame(now) {
		soak.frames++;
		soak.longestGap = Math.max(soak.longestGap, now - soak.last);
		soak.last = now;
		requestAnimationFrame(frame);
	});
	globalThis.Worker = class extends Worker {
		constructor(...values) { super(...values); soak.workers++; }
		terminate() { soak.workers--; super.terminate(); }
	};`;

/** What the browser's largest page process uses, with all workers. Not on Windows, which has no ps. */
function memoryOfPage() {
	if (process.platform === 'win32')
		return null;
	const all = execFileSync('ps', ['-axww', '-o', 'pid=,ppid=,rss=,command='], { encoding: 'utf8', maxBuffer: 1 << 26 }).split('\n')
		.map(line => line.match(/^\s*(\d+)\s+(\d+)\s+(\d+)\s+(.*)/)).filter(Boolean).map(([, id, parent, size, command]) => ({ id: +id, parent: +parent, size: +size, command }));
	const family = new Set([browser.process.pid]);
	for (let before = 0; before !== family.size;) {
		before = family.size;
		all.filter(({ parent }) => family.has(parent)).forEach(({ id }) => family.add(id));
	}
	return Math.max(0, ...all.filter(({ id, command }) => family.has(id) && command.includes('--type=renderer')).map(({ size }) => size)) * 1024;
}

/** One line of numbers; those of frames and errors are since the last line. */
async function measure() {
	const page = JSON.parse(await browser.evaluate(`(() => {
		const { frames, longestGap, workers } = soak;
		Object.assign(soak, { frames: 0, longestGap: 0 });
		return JSON.stringify({ frames, longestGap, workers, dotnet: getDotnetRuntime(0).Module.HEAPU8.length });
	})()`));
	const lines = browser.lines.splice(0);
	appendFileSync(join(results, 'soak.log'), lines.join('\n') + '\n');
	const errors = lines.filter(line => /\bERROR\b|\bFATAL\b|\[uncaught\]|runtime ended|\.NET ended/.test(line));
	const megabytes = size => size ? Math.round(size / 1048576) : '';
	const row = [Math.round((Date.now() - began) / 60000), counts.edits, counts.runs, counts.debugs, megabytes(page.dotnet), megabytes(memoryOfPage()),
		page.workers, page.frames, Math.round(page.longestGap), errors.length];
	appendFileSync(join(results, 'soak.csv'), row.join(',') + '\n');
	console.log(row.map((value, at) => String(value).padStart(columns[at].length)).join('  ') + (errors.length ? `  ${errors[0].slice(0, 160)}` : ''));
	if (lines.some(line => line.includes('browser started')))
		throw new Error('The page has started again.');
}
const columns = ['minute', 'edits', 'runs', 'debugs', '.NET MB', 'page MB', 'workers', 'frames', 'longest gap ms', 'errors'];

async function change() {
	const next = `Name ${++counts.edits}`;
	await browser.action('od.file.replace-text', program, question, next);
	question = next;
	await browser.press('Ctrl+S');
	await until('the file is saved', async () => !(await browser.action('od.file.is-dirty', program)).isDirty);
}

const shows = (text, seconds = 60) => until(`the terminal shows "${text}"`, async () =>
	(await browser.action('od.terminal.text').catch(() => null))?.text.includes(text), seconds); // None is open at first.

const stopsAt = line => until(`the program stops at line ${line}`, async () => (await browser.action('od.debug.location')).currentLine === line, 60);

async function run() {
	await browser.press('Ctrl+F5');
	await shows(question + ':', 180);
	await browser.type(`Ada ${counts.edits}`);
	await browser.press('Enter');
	await shows(`Hello, Ada ${counts.edits}!`);
	await browser.press('Enter');
	await until('the program ends', async () => !await browser.evaluate(`!!document.querySelector('#programs > div')`));
	counts.runs++;
}

async function debug() {
	await browser.action('od.debug.set-breakpoint', program, QuestionLine);
	await browser.press('F5');
	await until('the debugger stops', async () => (await browser.action('od.debug.location')).currentLine === QuestionLine, 180);
	await browser.press('F10');
	await stopsAt(QuestionLine + 1);
	await browser.action('od.debug.stop');
	await until('the debugger ends', async () => !(await browser.action('od.debug.service-info')).isDebugging);
	await browser.action('od.debug.clear-breakpoints', program);
	counts.debugs++;
}

async function openSample() {
	await browser.open(`${address}?test=1`);
	await until('the workbench', () => browser.lines.some(line => line.includes('workbench shown')), 180);
	await sleep(4000); // The Start Page takes the focus once.
	await browser.press('Ctrl+Shift+O');
	await until('the file dialog', async () => (await browser.action('od.windows')).windows.some(window => !window.isMain && window.focus === 'TextBox'));
	await browser.type(project);
	await sleep(500);
	await browser.press('Enter');
	await until('the question of trust', async () => (await browser.action('od.windows')).windows.some(window => window.focus && window.title.includes('trust')));
	await browser.press('Tab');
	await browser.press('Enter');
	await until('the project', async () => { const status = await browser.action('od.solution.status'); return status.path && !status.loading; });
	await browser.action('od.open-file', program);
}

async function work() {
	await browser.call('Page.addScriptToEvaluateOnNewDocument', { source: watch });
	await openSample();
	browser.lines.length = 0;
	console.log(columns.join('  '));
	began = Date.now();
	let nextMeasure = began;
	for (let round = 1; Date.now() - began < minutes * 60000; round++) {
		for (const [name, act] of [['edit', change], ['run', run], ...(round % 3 === 0 ? [['edit', change], ['debug', debug]] : [])]) {
			step = `${name} in round ${round}`;
			await act();
			if (Date.now() >= nextMeasure) {
				await measure();
				nextMeasure += 60000;
			}
		}
	}
	await measure();
}

mkdirSync(results, { recursive: true });
writeFileSync(join(results, 'soak.csv'), columns.join(',') + '\n');
writeFileSync(join(results, 'soak.log'), '');
const python = process.env.PYTHON ?? (process.platform === 'win32' ? 'python' : 'python3');
const server = spawn(python, [join(here, '../serve.py'), '--port', '0', '--site', site], { stdio: ['ignore', 'pipe', 'inherit'] });
address = await new Promise((done, fail) => {
	server.stdout.once('data', text => done(String(text).trim()));
	server.once('error', fail);
	server.once('exit', () => fail(new Error('The server ended.')));
});
try {
	browser = await Browser.start();
	await work();
	console.log(`passed: ${counts.edits} edits, ${counts.runs} runs, ${counts.debugs} debug sessions in ${minutes} minutes`);
} catch (e) {
	process.exitCode = 1;
	console.log(`FAILED  after ${began ? Math.round((Date.now() - began) / 60000) : 0} minutes, ${step}: ${e.message}\n        see ${results}`);
	appendFileSync(join(results, 'soak.log'), browser?.lines.join('\n') ?? '');
	await browser?.screenshot(join(results, 'soak.png')).catch(() => { });
} finally {
	await browser?.stop();
	server.kill();
}
