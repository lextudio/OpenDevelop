// The IDE in a real browser, by hand:
//
//     node Tests/run.mjs [part of a test's name]...
//
// Needs the site (build_site.py) with a Debug build of the IDE, and Chrome or Edge (BROWSER_PATH, if it is not in a usual place).
// Starts its own server and browser. The exit code is the number of failed tests; a failed one leaves a screenshot and the log.
import { spawn } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { Browser, sleep, until } from './browser.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const results = join(here, 'out');
const project = '/ide/samples/Menu/Menu.csproj', program = '/ide/samples/Menu/Program.cs';
let browser, address;

const tests = {
	async 'starts and opens a project'() {
		await start();
		await openProject();
		await openProgram();
	},

	async 'reports a build error, and builds again without it'() {
		await start();
		await openProject();
		await openProgram();
		await browser.action('od.file.replace-text', program, 'int chosen = 0;', 'int chosen = "";');
		await browser.press('Ctrl+S');
		const failed = await browser.action('od.build-solution');
		const [error] = failed.diagnostics.filter(item => !item.isWarning && !item.isMessage);
		expect(error?.errorCode, 'CS0029');
		expect(error.fileName, program);
		expect(error.line, 11);
		await until('the Error List shows it', async () => (await browser.action('od.error-list')).tasks.some(task => task.description.includes('string')));
		await browser.action('od.file.replace-text', program, 'int chosen = "";', 'int chosen = 0;');
		await browser.press('Ctrl+S');
		const built = await browser.action('od.build-solution');
		expect(built.diagnostics.filter(item => !item.isWarning && !item.isMessage).map(item => `${item.fileName}(${item.line}): ${item.errorText}`).join('\n'), '');
		expect(built.result, 'Success');
	},

	async 'cancels a build, and builds again'() {
		await start();
		await openProject();
		await browser.evaluate(`globalThis.build = shell.testActions.run('od.build-solution', '', 'rebuild'); 0`);
		await until('the build runs', async () => (await browser.action('od.output-text')).text.includes('Build started'));
		await browser.click(127, 9); // Build
		await sleep(500);
		await browser.click(183, 110); // Abort build
		expect(JSON.parse(await browser.evaluate('build')).result, 'Cancelled');
		expect((await browser.action('od.build-solution', '', 'rebuild')).result, 'Success');
	},

	async 'runs a program with input in the terminal'() {
		await start();
		await openProject();
		await browser.press('Ctrl+F5');
		await terminalShows('Your name:', 120);
		await browser.type('Ada');
		await browser.press('Enter');
		await terminalShows('Hello, Ada! 你好！');
		await terminalShows('> WPF');
		await browser.press('ArrowDown');
		await terminalShows('> WebAssembly');
		await browser.press('Enter');
		await terminalShows('You chose WebAssembly.');
	},

	async 'stops at a breakpoint, steps and shows variables'() {
		await start();
		await openProject();
		await openProgram();
		await browser.action('od.debug.set-breakpoint', program, 10);
		await browser.press('F5');
		await terminalShows('Your name:', 120);
		await browser.type('Ada');
		await browser.press('Enter');
		await stopsAt(10);
		await browser.press('F10');
		await stopsAt(11);
		const locals = await browser.action('od.debug.locals');
		const name = locals.find(local => local.Name === 'name');
		expect(name?.Value, '"Ada"');
		await browser.press('F5');
		await terminalShows('> WPF');
		await browser.click(500, 640); // Into the terminal: the stop took the keyboard to the editor.
		await browser.press('Enter');
		await until('the debugger ends', async () => !(await browser.action('od.debug.service-info')).isDebugging);
	},

	async 'keeps a saved file after a reload'() {
		await start();
		await openProject();
		await openProgram();
		await browser.action('od.file.replace-text', program, 'Your name', 'Who are you');
		await browser.press('Ctrl+S');
		await until('the file is saved', async () => !(await browser.action('od.file.is-dirty', program)).isDirty);
		await sleep(2000); // The browser stores it a moment later.
		await start({ reset: false });
		await openProject();
		await openProgram();
		await browser.action('od.file.replace-text', program, 'Who are you', 'Your name'); // Fails when it is not there.
	},
};

async function start({ reset = true } = {}) {
	await browser.open(`${address}?test=1${reset ? '&reset=1' : ''}`);
	await until('the workbench', () => {
		const failure = browser.lines.find(line => line.includes('start failed') || line.startsWith('[uncaught]'));
		if (failure)
			throw new Error(failure);
		return browser.lines.some(line => line.includes('workbench shown'));
	}, 90);
	await browser.action('od.window.title');
}

/** With the keyboard: the command, the file dialog and the question whether to trust the folder. */
async function openProject() {
	await sleep(3000); // The Start Page takes the focus once.
	await browser.press('Ctrl+Shift+O');
	await sleep(1500);
	await browser.type(project);
	await sleep(500);
	await browser.press('Enter');
	await sleep(2500);
	await browser.press('Tab'); // From Restricted Mode, the default, to Trust Folder.
	await browser.press('Enter');
	await until('the project is open', async () => {
		const { path, loading } = await browser.action('od.solution.status');
		return path?.startsWith('/ide/samples/Menu/') && !loading;
	});
}

async function openProgram() {
	const { viewContentType } = await browser.action('od.open-file', program);
	if (!viewContentType)
		throw new Error('The program did not open.');
}

function terminalShows(text, seconds = 30) {
	return until(`the terminal shows "${text}"`, async () => {
		const answer = await browser.action('od.terminal.text').catch(() => null); // None is open yet.
		return answer?.text.includes(text);
	}, seconds);
}

function stopsAt(line) {
	return until(`the program stops at line ${line}`, async () => (await browser.action('od.debug.location')).currentLine === line);
}

function expect(actual, expected) {
	if (actual !== expected)
		throw new Error(`Expected ${JSON.stringify(expected)}, but got ${JSON.stringify(actual)}`);
}

async function serve() {
	const python = process.platform === 'win32' ? 'python' : 'python3';
	const server = spawn(python, [join(here, '../serve.py'), '--port', '0'], { stdio: ['ignore', 'pipe', 'inherit'] });
	address = await new Promise((done, fail) => {
		server.stdout.once('data', text => done(String(text).trim()));
		server.once('error', fail);
		server.once('exit', () => fail(new Error('The server ended.')));
	});
	return server;
}

mkdirSync(results, { recursive: true });
const wanted = process.argv.slice(2);
const server = await serve();
let failures = 0;
try {
	for (const [name, test] of Object.entries(tests)) {
		if (wanted.length > 0 && !wanted.some(part => name.includes(part)))
			continue;
		const began = Date.now();
		let failure = null;
		browser = null;
		try {
			browser = await Browser.start();
			await test();
		} catch (e) {
			failure = e;
			const file = join(results, name.replaceAll(/\W+/g, '-'));
			if (browser) {
				writeFileSync(file + '.log', browser.lines.join('\n'));
				await browser.screenshot(file + '.png').catch(() => { });
			}
		} finally {
			await browser?.stop();
		}
		console.log(`${failure ? 'FAILED' : 'passed'}  ${name} (${Math.round((Date.now() - began) / 1000)} s)`);
		if (failure) {
			failures++;
			console.log(`        ${failure.message}\n        see ${results}`);
		}
	}
} finally {
	server.kill();
}
process.exitCode = failures;
