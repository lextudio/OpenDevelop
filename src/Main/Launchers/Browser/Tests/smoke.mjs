// Drives a site only as a user does: keys, mouse and pictures. For the site to publish, whose Release build has no named actions (run.mjs).
//     node Tests/smoke.mjs        SITE is the folder of the site, BROWSER_PATH the browser
// It opens the sample, looks for red lines, changes and saves the program, runs it, and loads the page again.
import { spawn } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { Browser, sleep, until } from './browser.mjs';
import { Picture } from './picture.mjs';

const here = dirname(fileURLToPath(import.meta.url)), results = join(here, 'out');
const site = process.env.SITE ?? join(here, '../Page/out/wwwroot');
const folder = '/ide/samples/Menu/', sample = readFileSync(join(here, '../Samples/Menu/Program.cs'), 'utf8').replaceAll('\r\n', '\n');
const remark = '// Kept by the smoke test.';
/** Where the text of the open file is: in the page's 1280 x 717 pixels, between the pads, without the margin with its marks. */
const editor = { x: 340, y: 110, width: 600, height: 330, scale: 1 }, everything = { x: 0, y: 0, width: 1280, height: 717, scale: 1 };
const began = Date.now();
let browser;

/** What the page gives away to anyone: the text that it copies, and what the program in its worker writes. */
const listen = `
	globalThis.seen = { copied: null, output: '' };
	Object.defineProperty(navigator, 'clipboard', { value: { writeText: async text => { seen.copied = text; } } });
	globalThis.Worker = class extends Worker {
		constructor(address, options) {
			super(address, options);
			if (String(address).includes('?program'))
				this.addEventListener('message', ({ data }) => seen.output += typeof data?.text === 'string' ? data.text : '');
		}
	};`;

const say = text => console.log(`${String(Math.round((Date.now() - began) / 1000)).padStart(4)} s  ${text}`);

async function look(clip = everything) {
	const { data } = await browser.call('Page.captureScreenshot', { format: 'png', clip });
	return new Picture(Buffer.from(data, 'base64'));
}

/** Does something, and waits until the page looks different and then stays as it is (but for a caret). */
async function andWatch(what, act, { part = 0.02, seconds = 60 } = {}) {
	const before = await look();
	await act();
	let last = before;
	await until(what, async () => {
		await sleep(700);
		const now = await look(), rests = now.difference(last) < 0.002, isNew = now.difference(before) > part;
		last = now;
		return rests && isNew;
	}, seconds);
}

async function start() {
	browser.lines.length = 0;
	await browser.open(address);
	await until('the workbench', () => {
		const failure = browser.lines.find(line => line.includes('start failed') || line.startsWith('[uncaught]'));
		if (failure)
			throw new Error(failure);
		return browser.lines.some(line => line.includes('workbench shown'));
	}, 180);
	await sleep(5000); // The Start Page comes and takes the focus once.
}

async function openWith(keys, path) {
	await andWatch('the file dialog', () => browser.press(keys));
	await browser.type(path);
	await sleep(500);
	await andWatch(path, () => browser.press('Enter'));
}

async function copyAll() {
	await browser.click(editor.x + 200, editor.y + 100);
	await browser.evaluate('seen.copied = null');
	return until('a copy of the text', async () => {
		await browser.press('Ctrl+A');
		await browser.press('Ctrl+C');
		await sleep(500);
		return (await browser.evaluate('seen.copied'))?.replaceAll('\r\n', '\n');
	});
}

async function openProgram(expected) {
	await openWith('Ctrl+O', folder + 'Program.cs');
	const text = await copyAll();
	if (text !== expected)
		throw new Error(`Program.cs has another text: ${JSON.stringify(text.slice(0, 200))}`);
	await browser.press('Ctrl+Home');
}

/** The lines under errors are the only thing in pure red in the text. */
const redLines = async () => (await look(editor)).count((red, green, blue) => red > 200 && green < 90 && blue < 90);

async function outputs(text, seconds = 60) {
	await until(`the program writes "${text}"`, async () => (await browser.evaluate('seen.output')).includes(text), seconds);
}

async function test() {
	await browser.call('Page.addScriptToEvaluateOnNewDocument', { source: listen });
	await start();
	say('started');

	await openWith('Ctrl+Shift+O', folder + 'Menu.csproj');
	await andWatch('the project after the question of trust', async () => {
		await browser.press('Tab'); // From Restricted Mode, the default, to Trust Folder.
		await browser.press('Enter');
	});
	await openProgram(sample);
	say('the sample and its program are open');

	// The service has the project when it finds an error and later none.
	await browser.type('x'); // One character: one step to undo.
	await until('a red line under an error', async () => await redLines() > 10, 180);
	await browser.press('Ctrl+Z');
	await until('no red line in the program', async () => await redLines() === 0, 60);
	await sleep(5000);
	const red = await redLines();
	if (red > 0)
		throw new Error(`Red lines in a program without errors: ${red} pixels`);
	say('a red line under an error, and none without it');

	await browser.press('Ctrl+Home');
	await browser.type(remark);
	await browser.press('Enter');
	await browser.press('Ctrl+S');
	await sleep(2000);

	const before = await look();
	await browser.press('Ctrl+F5');
	await outputs('Your name: ', 300);
	await sleep(1000);
	if ((await look()).difference(before) < 0.01)
		throw new Error('The program runs, but nothing on the screen has changed.');
	await browser.type('Ada');
	await browser.press('Enter');
	await outputs('Hello, Ada! 你好！');
	await browser.press('ArrowDown');
	await outputs('> WebAssembly');
	await browser.press('Enter');
	await outputs('You chose WebAssembly.');
	say('the program was built and has run, with input');

	await start();
	await openProgram(`${remark}\n${sample}`);
	say('the page was loaded again and has the changed file');
}

const python = process.env.PYTHON ?? (process.platform === 'win32' ? 'python' : 'python3');
const server = spawn(python, [join(here, '../serve.py'), '--port', '0', '--site', site], { stdio: ['ignore', 'pipe', 'inherit'] });
const address = await new Promise((done, fail) => {
	server.stdout.once('data', text => done(String(text).trim()));
	server.once('error', fail);
	server.once('exit', () => fail(new Error('The server ended.')));
});
try {
	browser = await Browser.start();
	await test();
	console.log('passed');
} catch (e) {
	process.exitCode = 1;
	console.log(`FAILED  ${e.message}\n        see ${results}`);
	mkdirSync(results, { recursive: true });
	if (browser) {
		writeFileSync(join(results, 'smoke.log'), browser.lines.join('\n'));
		await browser.screenshot(join(results, 'smoke.png')).catch(() => { });
	}
} finally {
	await browser?.stop();
	server.kill();
}
