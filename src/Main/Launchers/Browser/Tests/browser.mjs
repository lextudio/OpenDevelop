// A Chrome, Edge or Ardia with a profile of its own, driven over the DevTools protocol. Needs nothing but Node. Ardia always has a
// window, the others if BROWSER_VISIBLE is set.
import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';

const usualPlaces = [
	'/Applications/Ardia.app/Contents/MacOS/Ardia',
	'/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
	'/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge',
	'/usr/bin/google-chrome', '/usr/bin/microsoft-edge', '/usr/bin/chromium',
	'C:/Program Files/Google/Chrome/Application/chrome.exe',
	'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
];

const keyCodes = { Backspace: 8, Tab: 9, Enter: 13, Pause: 19, Escape: 27, Home: 36, ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40, F1: 112, F5: 116, F10: 121 };
const modifiers = { Alt: 1, Ctrl: 2, Meta: 4, Shift: 8 };

/** A window that something covers would otherwise draw nothing and slow its timers. */
const evenWhenCovered = ['--disable-backgrounding-occluded-windows', '--disable-renderer-backgrounding', '--disable-background-timer-throttling'];

export const sleep = milliseconds => new Promise(done => setTimeout(done, milliseconds));

/** Asks until the answer is truthy, and gives it. */
export async function until(what, ask, seconds = 30) {
	const end = Date.now() + seconds * 1000;
	while (true) {
		const answer = await ask();
		if (answer)
			return answer;
		if (Date.now() > end)
			throw new Error(`Not within ${seconds} s: ${what}`);
		await sleep(200);
	}
}

function freePort() {
	return new Promise((done, fail) => {
		const server = createServer().once('error', fail).listen(0, '127.0.0.1', () => {
			const { port } = server.address();
			server.close(() => done(port));
		});
	});
}

export class Browser {
	/** What the page and .NET wrote to the console. */
	lines = [];
	/** The end of what the browser itself wrote, and how it ended. */
	#output = '';
	#end = null;
	#calls = new Map();
	#lastId = 0;

	static async start() {
		const program = process.env.BROWSER_PATH ?? usualPlaces.find(existsSync);
		if (!program)
			throw new Error('No Chrome, Edge or Ardia found. Set BROWSER_PATH to the program.');
		const browser = new Browser(), isArdia = basename(program) === 'Ardia', visible = isArdia || !!process.env.BROWSER_VISIBLE;
		browser.profile = mkdtempSync(join(tmpdir(), 'opendevelop-browser-'));
		const options = [...(process.platform === 'darwin' ? ['--use-angle=metal'] : []), '--enable-gpu', ...(process.env.BROWSER_ARGUMENTS?.split(' ') ?? [])];
		if (isArdia) { // For who wants to watch: with --background it would show no window.
			browser.port = await freePort();
			options.push(`--remote-debugging-port=${browser.port}`, `--data-dir=${browser.profile}`, '--no-onboarding', '--no-ipc', ...evenWhenCovered);
		} else
			options.push('--remote-debugging-port=0', `--user-data-dir=${browser.profile}`, '--no-first-run',
				...(visible ? ['--window-size=1500,950', ...evenWhenCovered] : ['--headless=new', '--window-size=1280,860']));
		browser.process = spawn(program, [...options, 'about:blank'], { stdio: ['ignore', 'pipe', 'pipe'] });
		for (const stream of [browser.process.stdout, browser.process.stderr])
			stream.on('data', text => browser.#output = (browser.#output + text).slice(-4000));
		browser.exited = new Promise(done => browser.process
			.on('exit', (code, signal) => done(browser.#end ??= { text: `It ended with ${signal ?? `exit code ${code}`}.`, hasFailed: code !== 0 }))
			.on('error', e => done(browser.#end ??= { text: `It could not be run: ${e.message}.`, hasFailed: true })));
		try {
			await browser.#connect(visible);
		} catch (e) {
			const end = browser.#end?.text ?? 'It is still running.'; // Before stop() ends it.
			await browser.stop();
			throw new Error(`${program} did not start. ${e.message}. ${end} Its last lines:\n${browser.#output.trim().split('\n').slice(-20).join('\n') || '(none)'}`);
		}
		return browser;
	}

	async #connect(visible) {
		const portFile = join(this.profile, 'DevToolsActivePort');
		const isAlive = () => {
			if (this.#end?.hasFailed) // A program that only starts the browser may end without a failure.
				throw new Error('It has ended');
		};
		const port = this.port ??= await until('the browser starts', () => isAlive() ?? (existsSync(portFile) && readFileSync(portFile, 'utf8').split('\n')[0]));
		const page = await until('the browser has a page', async () => {
			isAlive();
			const list = await fetch(`http://127.0.0.1:${port}/json`).then(response => response.json()).catch(() => null); // Not listening yet.
			return list?.find(target => target.type === 'page' && target.url === 'about:blank'); // Some browsers open pages of their own.
		});
		this.socket = new WebSocket(page.webSocketDebuggerUrl);
		await new Promise((done, fail) => { this.socket.onopen = done; this.socket.onerror = fail; });
		this.socket.onmessage = event => this.#receive(JSON.parse(event.data));
		await this.call('Page.enable');
		await this.call('Runtime.enable');
		// The page has the same size everywhere. Without a window also a usual screen, as that one has only 800 x 600, less with a scale;
		// 0 keeps the browser's scale. With a window it is the window that gets the right size, so that the page fills it.
		const isFitting = visible && await this.#fitWindow(1280, 717);
		if (!isFitting)
			await this.call('Emulation.setDeviceMetricsOverride', { width: 1280, height: 717, deviceScaleFactor: 0, mobile: false, screenWidth: 1920, screenHeight: 1080 });
		if (visible) // The focus also while the user works elsewhere.
			await this.call('Emulation.setFocusEmulationEnabled', { enabled: true });
	}

	/** False when the browser or the screen does not allow it. */
	async #fitWindow(width, height) {
		try {
			const { windowId, bounds } = await this.call('Browser.getWindowForTarget');
			const pageSize = () => this.evaluate('({ width: innerWidth, height: innerHeight })');
			const now = await pageSize();
			await this.call('Browser.setWindowBounds', { windowId, bounds: { width: bounds.width + width - now.width, height: bounds.height + height - now.height } });
			await until('the page has its size', async () => {
				const size = await pageSize();
				return size.width === width && size.height === height;
			}, 3);
			return true;
		} catch (e) {
			console.log(`The page keeps its size, whatever the window has: ${e.message}`);
			return false;
		}
	}

	#receive(message) {
		if (message.id) {
			this.#calls.get(message.id)(message);
			this.#calls.delete(message.id);
		} else if (message.method === 'Runtime.consoleAPICalled')
			this.lines.push(message.params.args.map(value => value.value ?? value.description).join(' '));
		else if (message.method === 'Runtime.exceptionThrown')
			this.lines.push('[uncaught] ' + (message.params.exceptionDetails.exception?.description ?? message.params.exceptionDetails.text));
		else if (message.method === 'Page.javascriptDialogOpening') // Leaving a page with unsaved files.
			this.call('Page.handleJavaScriptDialog', { accept: true });
	}

	/** A page that hangs does not answer. */
	call(method, parameters = {}, seconds = 120) {
		return new Promise((done, fail) => {
			const timer = setTimeout(() => fail(new Error(`${method}: the page has not answered for ${seconds} s`)), seconds * 1000);
			this.#calls.set(++this.#lastId, message => {
				clearTimeout(timer);
				if (message.error)
					fail(new Error(`${method}: ${message.error.message}`));
				else
					done(message.result);
			});
			this.socket.send(JSON.stringify({ id: this.#lastId, method, params: parameters }));
		});
	}

	async evaluate(expression) {
		const { result, exceptionDetails } = await this.call('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
		if (exceptionDetails)
			throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
		return result.value;
	}

	/** Another tab, whose address has this part, once it is there. It ends with this browser, and its lines are among this page's. */
	async tab(part, seconds) {
		const page = await until(`a tab with ${part}`, async () => (await (await fetch(`http://127.0.0.1:${this.port}/json`)).json())
			.find(target => target.type === 'page' && target.url.includes(part)), seconds);
		const tab = new Browser();
		tab.lines = this.lines;
		tab.socket = new WebSocket(page.webSocketDebuggerUrl);
		await new Promise((done, fail) => { tab.socket.onopen = done; tab.socket.onerror = fail; });
		tab.socket.onmessage = event => tab.#receive(JSON.parse(event.data));
		tab.socket.onclose = () => {
			tab.call = async method => { throw new Error(`${method}: the tab has closed`); };
			tab.#calls.forEach(answer => answer({ error: { message: 'the tab has closed' } }));
		};
		await tab.call('Page.enable');
		await tab.call('Runtime.enable');
		return tab;
	}

	async open(address) {
		this.lines.length = 0;
		await this.call('Page.navigate', { url: address });
	}

	/** One of the IDE's named actions (od.*), see Page/wwwroot/test-actions.js. */
	async action(name, ...values) {
		const text = await this.evaluate(`shell.testActions.run(${[name, ...values].map(value => JSON.stringify(value)).join(', ')})`);
		const result = text ? JSON.parse(text) : null;
		if (result?.success === false)
			throw new Error(`${name}: ${result.error ?? text}`);
		return result;
	}

	/** A key by its name, such as F5, Ctrl+S or Enter. */
	async press(keys) {
		const parts = keys.split('+'), key = parts.pop();
		const held = parts.reduce((sum, name) => sum | modifiers[name], 0);
		const letter = key.length === 1;
		const parameters = {
			key: letter && !(held & modifiers.Shift) ? key.toLowerCase() : key, code: letter ? 'Key' + key : key,
			windowsVirtualKeyCode: keyCodes[key] ?? key.charCodeAt(0), modifiers: held,
		};
		await this.call('Input.dispatchKeyEvent', { type: 'keyDown', ...parameters, ...(key === 'Enter' ? { text: '\r' } : {}) });
		await this.call('Input.dispatchKeyEvent', { type: 'keyUp', ...parameters });
	}

	/** Text as an input method commits it. */
	async type(text) {
		await this.call('Input.insertText', { text });
	}

	/** Lowercase letters that an input method takes and shows until `type` commits something in their place. */
	async compose(letters) {
		for (let length = 1; length <= letters.length; length++) {
			const letter = letters[length - 1], code = 'Key' + letter.toUpperCase();
			await this.call('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'Process', code, windowsVirtualKeyCode: 229 });
			await this.call('Input.imeSetComposition', { text: letters.slice(0, length), selectionStart: length, selectionEnd: length });
			await this.call('Input.dispatchKeyEvent', { type: 'keyUp', key: letter, code, windowsVirtualKeyCode: letter.toUpperCase().charCodeAt(0) });
		}
	}

	/** The input method drops what it has composed. */
	async dropComposition() {
		await this.call('Input.imeSetComposition', { text: '', selectionStart: 0, selectionEnd: 0 });
	}

	async click(x, y) {
		for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased'])
			await this.call('Input.dispatchMouseEvent', { type, x, y, button: type === 'mouseMoved' ? 'none' : 'left', clickCount: 1 });
	}

	async drag([fromX, fromY], [toX, toY], steps = 8) {
		const send = (type, x, y, buttons) => this.call('Input.dispatchMouseEvent', { type, x, y, button: 'left', buttons, clickCount: type === 'mouseMoved' ? 0 : 1 });
		await this.call('Input.dispatchMouseEvent', { type: 'mouseMoved', x: fromX, y: fromY, button: 'none' });
		await send('mousePressed', fromX, fromY, 1);
		for (let step = 1; step <= steps; step++)
			await send('mouseMoved', fromX + (toX - fromX) * step / steps, fromY + (toY - fromY) * step / steps, 1);
		await send('mouseReleased', toX, toY, 0);
	}

	async screenshot(file) {
		const { data } = await this.call('Page.captureScreenshot', { format: 'png' }, 10);
		writeFileSync(file, Buffer.from(data, 'base64'));
	}

	async stop() {
		this.socket?.close();
		this.process.kill();
		await this.exited;
		this.process.stdout.destroy(); // A process that the browser has left behind may hold them, and Node would wait.
		this.process.stderr.destroy();
		for (let tries = 20; tries > 0; tries--) // Its other processes may still write for a moment.
			try {
				rmSync(this.profile, { recursive: true, force: true });
				return;
			} catch {
				await sleep(200);
			}
		console.log(`Not deleted: ${this.profile}`);
	}
}
