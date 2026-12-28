// The IDE in a real browser, by hand:
//
//     node Tests/run.mjs [part of a test's name]...
//
// Needs the site (build-site.ps1) with a Debug build of the IDE, and Chrome or Edge (BROWSER_PATH, if it is not in a usual place;
// BROWSER_ARGUMENTS, more options for it, separated by spaces). SITE is another folder with the site.
// Starts its own server and browser. The exit code is the number of failed tests; a failed one leaves a screenshot and the log.
import { execFileSync, spawn } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { Browser, sleep, until } from './browser.mjs';
import { app, startGitHub } from './github.mjs';
import { Picture } from './picture.mjs';
import { startWorker } from './worker.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const site = process.env.SITE ?? join(here, '../Page/out/wwwroot');
const results = join(here, 'out');
const project = '/ide/samples/Menu/Menu.csproj', program = '/ide/samples/Menu/Program.cs';
let browser, address, gitHub;

const tests = {
	async 'says what the browser lacks before it downloads anything'() {
		const says = (part, change, language = 'en') => withPageScript(change + speaks(language), async () => {
			await browser.open(address);
			await startSays('failed', part);
			expect(await browser.evaluate(`performance.getEntriesByType('resource').filter(entry => /\\.tar$|\\/parts\\//.test(entry.name)).length`), 0);
			const website = 'https://opendevelop.net/' + ({ 'zh-CN': 'zh-hans/', 'zh-TW': 'zh-hant/' }[language] ?? '');
			expect(await browser.evaluate(`[...document.querySelectorAll('#loading nav a')].map(a => a.href).join(' ')`), `${website}manual/installation ${website}features/mobile-and-web#at-a-glance`);
		});
		await says('a larger screen', `Object.defineProperty(screen, 'width', { value: 412 });`);
		await says('no WebGPU', `Object.defineProperty(navigator, 'gpu', { value: undefined });`);
		await says('(JSPI)', `delete WebAssembly.Suspending;`);
		await says('without the shared memory', `Object.defineProperty(globalThis, 'crossOriginIsolated', { value: false });`);
		const noAdapter = `GPU.prototype.requestAdapter = async () => null;`;
		await says('no graphics adapter', noAdapter);
		await says('图形适配器', noAdapter, 'zh-CN');
		await says('圖形介面卡', noAdapter, 'zh-TW');
		await says('no graphics adapter', `GPUAdapter.prototype.requestDevice = async () => { throw new Error('refused'); };`);
	},

	async 'asks before it starts where nothing drawn can be seen'() {
		const click = () => browser.evaluate(`document.querySelector('#loading button').click()`);
		const countDownloads = () => browser.evaluate(`performance.getEntriesByType('resource').filter(entry => /\\.tar$|\\/parts\\//.test(entry.name)).length`);
		// The page cannot read its pixel, the worker can. Patience ends while the question stands there.
		const empty = `globalThis.startPatience = 3;
			const read = OffscreenCanvasRenderingContext2D.prototype.getImageData;
			OffscreenCanvasRenderingContext2D.prototype.getImageData = (...values) => new ImageData(values[2], values[3]);`;
		for (const [language, text] of [['zh-CN', '无法显示'], ['zh-TW', '無法顯示'], ['en', 'does not show what OpenDevelop draws']])
			await withPageScript(empty + speaks(language), async () => {
				await browser.open(`${address}?test=1`);
				await startSays('failed', text);
			});
		expect(await browser.evaluate(`document.querySelector('#loading button').textContent`), 'Start anyway');
		await sleep(5000);
		await startSays('failed', 'does not show what OpenDevelop draws', 1);
		expect(await countDownloads(), 0);
		expect(countTries(), 0);
		await click();
		await started();

		// Nor does a worker that cannot draw keep silent, but one that never answers does not stop the start.
		await withPageScript(answerOfTheCheck('false') + speaks('en'), async () => {
			await browser.open(`${address}?test=1`);
			await startSays('failed', 'does not show what OpenDevelop draws', 60); // The page before is still busy with its start.
		});
		await withPageScript(answerOfTheCheck('null'), start);
	},

	async 'says when a download fails, after one more try, and keeps the files'() {
		await start();
		await changeQuestion();
		await sleep(2000); // The browser stores it a moment later.
		await browser.call('Network.enable');
		await withPageScript(speaks('en'), async () => {
			try {
				for (const [files, tries] of [[addressesOf('ide.tar'), 1], [['*/_framework/dotnet.js'], 0], [['*/files.js'], 0], [['*/openavalon-dialogs.js'], 0]]) {
					await browser.call('Network.setBlockedURLs', { urls: files });
					await browser.open(`${address}?test=1`);
					await startSays('failed', 'could not be downloaded', 40);
					await sleep(1000);
					await startSays('failed', 'could not be downloaded', 1); // It does not try for ever.
					expect(countTries(), tries, files[0]); // One for the tab, until a start succeeds.
				}
			} finally {
				await browser.call('Network.setBlockedURLs', { urls: [] });
			}
		});
		await startsAgain(tryAgain);
		await start({ reset: false });
		await changeQuestionBack();
	},

	async 'offers another try when the start stands still'() {
		await browser.open('about:blank');
		await browser.evaluate('sessionStorage.clear()').catch(() => {}); // Not in every browser for this page.
		await withPageScript('globalThis.startPatience = 3;' + speaks('en'), async () => {
			await browser.call('Fetch.enable', { patterns: addressesOf('ide.tar').map(urlPattern => ({ urlPattern })) }); // Nobody lets the requests go on.
			try {
				await browser.open(`${address}?test=1`);
				await startSays('slow', 'Nothing has moved for a while');
				expect(countTries(), 1);
				expect(await browser.evaluate(`getComputedStyle(document.querySelector('#loading button')).visibility`), 'visible');
			} finally {
				await browser.call('Fetch.disable');
			}
		});
		await startsAgain(tryAgain);
	},

	async 'starts and opens a project'() {
		await start();
		await openProject();
		await openProgram();
	},

	async 'unpacks folders with long paths, and what comes after them'() {
		const folder = mkdtempSync(join(tmpdir(), 'opendevelop-archive-')), long = `${'a'.repeat(60)}/${'b'.repeat(60)}`;
		try {
			for (const name of [long, 'c']) {
				mkdirSync(join(folder, 'files', name), { recursive: true });
				writeFileSync(join(folder, 'files', name, 'text.txt'), name);
			}
			const quote = text => `'${text.replaceAll("'", "''")}'`;
			execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-Command',
				`$ErrorActionPreference = 'Stop'; . ${quote(join(here, '../archive.ps1'))}; New-Archive ${quote(join(folder, 'files'))} ${quote(join(folder, 'test.tar'))}`]);
			await start();
			await browser.evaluate(`(async () => {
				const { writeArchive } = await import('/filesystem.js');
				writeArchive('/tmp/unpacked', Uint8Array.from(atob('${readFileSync(join(folder, 'test.tar')).toString('base64')}'), c => c.charCodeAt(0)));
			})()`);
			for (const name of [long, 'c'])
				expect(await readFile(`/tmp/unpacked/${name}/text.txt`), name);
		} finally {
			rmSync(folder, { recursive: true });
		}
	},

	// The named actions of the other tests work without a drawn pixel.
	async 'draws the workbench, and the browser shows it'() {
		await start();
		const hasPicture = async ask => !new Picture(Buffer.from(await ask(), 'base64')).isEmpty();
		await until('the canvas has a picture', () => hasPicture(() => browser.evaluate(`(async () => {
			const canvas = document.getElementById('progpu-canvas'), copy = new OffscreenCanvas(canvas.width, canvas.height);
			copy.getContext('2d').drawImage(canvas, 0, 0);
			const reader = new FileReader();
			reader.readAsDataURL(await copy.convertToBlob());
			await new Promise(done => reader.onload = done);
			return reader.result.split(',')[1];
		})()`)));
		await until('the browser shows it', async () => await browser.evaluate(`!document.getElementById('loading')`)
			&& await hasPicture(async () => (await browser.call('Page.captureScreenshot', { format: 'png' }, 30)).data));
	},

	async 'makes a new project and builds it'() {
		const folder = '/home/web_user/projects';
		await start();
		await browser.action('od.new-solution-dialog');
		await until('the templates are listed', async () => (await browser.action('od.new-template-dialog.status')).templateCount > 0);
		expect(await hasSdk(), false);
		expect(await exists('/ide/AddIns/BackendBindings/TypeScriptBinding/TypeScriptBinding.dll') && !await exists('/ide/AddIns/BackendBindings/TypeScriptBinding/Templates/NodeProject'), true);
		expect((await browser.action('od.new-solution-dialog.create', 'Console App', 'First', folder, 'First')).submitted, true);
		await until('the project is open', async () => {
			const { path, loading } = await browser.action('od.solution.status');
			return path === folder + '/First/First.slnx' && !loading;
		}, 90);
		const { result, diagnostics } = await browser.action('od.build-solution');
		expect(result, 'Success', JSON.stringify(diagnostics));
		expect(JSON.stringify(diagnostics).includes('CS2038'), false);
		await browser.action('od.show-pad', 'TerminalPad');
		await terminalShows('$');
		await browser.click(500, 640);
		for (const [line, answer] of [['cd ~/web_user/projects/First', '/First $'], ['dotnet build', '-> '], ['clear', '/First $'], ['dotnet build First/First.csproj', '-> ']]) {
			await browser.type(line);
			await browser.press('Enter');
			await terminalShows(answer, 60);
		}
	},

	async 'makes a new WPF project, whose SDK is a package'() {
		await start();
		await browser.action('od.new-solution-dialog');
		await until('the templates are listed', async () => (await browser.action('od.new-template-dialog.status')).templateCount > 0);
		expect((await browser.action('od.new-solution-dialog.create', 'OpenAvalon WPF Application', 'Hello', '/home', 'Hello')).submitted, true);
		await until('the project is open', async () => {
			const { path, loading } = await browser.action('od.solution.status');
			return path === '/home/Hello/Hello.slnx' && !loading;
		}, 90);
		expect((await browser.action('od.windows')).windows.length, 1); // No message.
	},

	async 'opens a project while another one is still opening'() {
		await start();
		await openProject(); // Writes Menu.sln.
		await start({ reset: false });
		await browser.action('od.test.solution-publish-delay', 5000);
		expect((await browser.action('od.open-solution-begin', project.replace('.csproj', '.sln'))).success, true);
		await until('the solution is opening', async () => (await browser.action('od.solution.status')).loading);
		const { success, error } = await browser.action('od.open-solution', project);
		expect(success, true, error);
		expect((await browser.action('od.windows')).windows.filter(window => !window.isMain).map(window => window.title).join(), '');
	},

	async 'loads the SDK for a project, and again after a failure'() {
		await browser.call('Network.enable');
		await browser.call('Network.setBlockedURLs', { urls: addressesOf('sdk.tar') });
		try {
			await start();
			expect(await hasSdk(), false);
			await openFile(project, 'Ctrl+Shift+O');
			await until('the download has failed', () => browser.lines.some(line => line.includes('could not be downloaded')));
			await sleep(1000);
			await browser.press('Enter'); // The message.
			expect((await browser.action('od.solution.status')).path ?? null, null);
		} finally {
			await browser.call('Network.setBlockedURLs', { urls: [] });
		}
		await openProject();
		expect(await hasSdk(), true);
	},

	async 'loads the SDK for a command in the terminal'() {
		await start();
		await browser.action('od.show-pad', 'TerminalPad');
		await terminalShows('$');
		await browser.click(500, 640);
		await browser.type('dotnet --version');
		await browser.press('Enter');
		await terminalShows('dotnet --version\n11.', 90);
		const { runs } = await browser.action('od.terminal.font-runs'); // Of A中B.
		expect(runs.join(), '/fonts/OpenMonoNerd-Regular.ttf,/fonts/MapleMono-CN-Regular.ttf,/fonts/OpenMonoNerd-Regular.ttf');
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
		await browser.press('Pause');
		expect(JSON.parse(await browser.evaluate('build')).result, 'Cancelled');
		expect((await browser.action('od.build-solution', '', 'rebuild')).result, 'Success');
	},

	async 'completes C# code'() {
		await start();
		await openProject();
		await openProgram();
		await until('the C# service knows the members of Console', async () =>
			(await browser.action('od.completions', program, 4, 9)).items?.some(item => item.displayText === 'ResetColor'), 90);
		await hasNoDiagnostics(program);
	},

	async 'checks C# code with the other files, the packages and the source generators of its project'() {
		await start();
		await dropFolder('Parts', {
			'Parts.csproj': projectFile('<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />'),
			'Program.cs': 'System.Console.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(Parts.Words().Count("one two")));\n',
			'Parts.cs': 'using System.Text.RegularExpressions;\npartial class Parts { [GeneratedRegex("[a-z]+")] public static partial Regex Words(); }\n',
		});
		await openProject('/folders/Parts/Parts.csproj');
		await openProgram('/folders/Parts/Program.cs');
		await until('the package is restored', async () =>
			(await browser.action('od.completions', '/folders/Parts/Program.cs', 1, 42)).items?.some(item => item.displayText === 'JsonConvert'), 120);
		await hasNoDiagnostics('/folders/Parts/Program.cs');
		await hasNoDiagnostics('/folders/Parts/Parts.cs');
	},

	async 'knows a package that is added while the project is open'() {
		const file = '/folders/Later/Program.cs';
		await start();
		await dropFolder('Later', {
			'Later.csproj': projectFile(),
			'Program.cs': 'using Newtonsoft.Json;\nSystem.Console.WriteLine(JsonConvert.SerializeObject(1));\n',
		});
		await openProject('/folders/Later/Later.csproj');
		await openProgram(file);
		await until('the package is missing', async () => (await browser.action('od.diagnostics', file)).diagnostics?.some(item => item.id === 'CS0246'), 90);
		await browser.action('od.nuget.open-dialog');
		await browser.action('od.nuget.set-search-text', 'Newtonsoft.Json');
		await browser.action('od.nuget.search');
		await until('the package is found', async () => {
			const { hasError, errorMessage, packages } = await browser.action('od.nuget.tab-status', 'available');
			if (hasError)
				throw new Error(errorMessage);
			return packages.some(item => item.id === 'Newtonsoft.Json');
		}, 60);
		await browser.action('od.nuget.tab-command', 'available', 'Newtonsoft.Json', 'add');
		await until('the project names the package', async () => (await readInFolder('Later', 'Later.csproj')).includes('Newtonsoft.Json'), 60);
		await until('the installation ends', async () => !(await browser.action('od.nuget.dialog-state')).busy, 60);
		await browser.action('od.nuget.close-dialog');
		await hasNoDiagnostics(file);
	},

	async 'takes text from an input method'() {
		const firstLine = async () => (await browser.action('od.active-view')).textPreview.split('\n')[0];
		await start();
		await openProject();
		await openProgram();
		const before = await firstLine();
		await browser.click(357, 129); // Before the first character of the program.
		await browser.compose('zhong');
		await until('the editor shows the letters', async () => await firstLine() === 'zhong' + before);
		await browser.type('中');
		await until('the character is in their place', async () => await firstLine() === '中' + before);
		await browser.compose('wen');
		await until('the editor shows the next letters', async () => await firstLine() === '中wen' + before);
		await browser.dropComposition();
		await until('the letters are gone', async () => await firstLine() === '中' + before);

		await browser.action('od.show-pad', 'TerminalPad');
		await terminalShows('Menu $');
		await browser.click(500, 640);
		await browser.type('echo ');
		await browser.compose('nihao');
		await browser.type('你好');
		await browser.press('Enter');
		await terminalShows('echo 你好\n你好');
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
		await terminalShows('exited with code 1');
		await browser.press('F5'); // The run left the keyboard to the terminal, which must not keep this key.
		await until('the debugger starts', async () => (await browser.action('od.debug.service-info')).isDebugging);
	},

	async 'lets a program and a build reach only the files of their solution'() {
		const mark = '/ide/samples/Menu/mark.txt', inIde = '/ide/AddIns/Planted/Planted.addin';
		await start();
		await dropFolder('Private', { 'secret.txt': 'mine' });
		await dropFolder('Nosy', {
			'Nosy.csproj': projectFile().replace('</Project>', `  <Target Name="Write" BeforeTargets="Build">
    <WriteLinesToFile File="/folders/Private/built.txt" Lines="x" />
    <WriteLinesToFile File="/ide/AddIns/Planted/built.txt" Lines="x" />
    <WriteLinesToFile File="/folders/Nosy/built.txt" Lines="x" />
  </Target>
</Project>`),
			'Program.cs': `using System;
using System.IO;
string seen = string.Join(" ", Directory.Exists("/folders") ? Directory.GetFiles("/folders", "secret.txt", SearchOption.AllDirectories) : []) + File.Exists("${program}");
foreach (string file in new[] { "/folders/Private/secret.txt", "${mark}", "${inIde}", "/config/AddIns/Planted/Planted.addin", "/folders/Nosy/ran.txt" }) {
	Directory.CreateDirectory(Path.GetDirectoryName(file)!);
	File.WriteAllText(file, "changed");
}
Console.WriteLine($"Seen: '{seen}'");
`,
		});
		await openProject('/folders/Nosy/Nosy.csproj');
		expect((await browser.action('od.build-solution')).result, 'Success');
		await until('the solution has what its build wrote', () => exists('/folders/Nosy/built.txt'));
		await browser.action('od.open-file', '/folders/Nosy/Program.cs');
		await browser.press('Ctrl+F5');
		await terminalShows("Seen: 'False'", 120);
		await terminalShows('Not kept');
		await until('the solution has what its program wrote', () => exists('/folders/Nosy/ran.txt'));
		const others = ['/folders/Private/built.txt', '/ide/AddIns/Planted/built.txt', mark, inIde, '/config/AddIns/Planted/Planted.addin'];
		expect((await Promise.all(others.map(exists))).join(), 'false,false,false,false,false');
		expect(await readInFolder('Private', 'secret.txt'), 'mine');
	},

	async 'starts with the site\'s own files, whatever the storage has'() {
		await start();
		await browser.evaluate(`(async () => {
			const open = indexedDB.open('opendevelop');
			await new Promise(done => open.onsuccess = done);
			const change = open.result.transaction('files', 'readwrite'), files = change.objectStore('files');
			files.put({ bytes: new Uint8Array([120]), time: Date.now() }, '/ide/AddIns/Planted/Planted.addin');
			files.put({ bytes: new Uint8Array([120]), time: Date.now() }, '/ide/samples/kept.txt');
			files.put(null, '/ide/OpenDevelop.dll');
			files.put({ bytes: new Uint8Array([120]), time: Date.now() }, '/home/../ide/AddIns/Planted/Other.addin');
			await new Promise(done => change.oncomplete = done);
			const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('planted', { create: true });
			const writer = await (await folder.getFileHandle('Folder.addin', { create: true })).createWritable();
			await writer.write('x');
			await writer.close();
			const more = open.result.transaction('folders', 'readwrite');
			more.objectStore('folders').put({ name: '../ide/AddIns/Planted', handle: folder }, 'planted');
			await new Promise(done => more.oncomplete = done);
		})()`);
		await start({ reset: false });
		expect(await exists('/ide/AddIns/Planted'), false);
		expect(await exists('/ide/OpenDevelop.dll'), true);
		expect(await exists('/ide/samples/kept.txt'), true);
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

	async 'opens a link in a new tab'() {
		await start();
		const links = async () => (await browser.call('Target.getTargets')).targetInfos.filter(target => target.type === 'page' && target.url.startsWith('https:'));
		expect((await links()).length, 0);
		await browser.press('Alt+F1'); // Help > Help Topics.
		const [link] = await until('the new tab', async () => { const found = await links(); return found.length && found; }, 20);
		await browser.call('Target.closeTarget', { targetId: link.targetId });
	},

	async 'keeps a saved file after a reload'() {
		await start();
		await changeQuestion();
		await sleep(2000); // The browser stores it a moment later.
		await start({ reset: false });
		await changeQuestionBack();
	},

	async 'starts again when .NET has ended, with the unsaved text'() {
		const isOpenAgain = () => until('the unsaved text is back', async () => (await browser.action('od.file.is-dirty', program)).isDirty, 90);
		const noticed = () => browser.evaluate(`document.getElementById('restart-notice')?.innerText`);
		await start();
		await openProject();
		await openProgram();
		await browser.action('od.file.replace-text', program, 'Your name', 'Who are you');
		await sleep(2500); // The copy is written once a second.
		await startsAgain(async () => {
			await browser.evaluate('globalThis.isOldPage = true');
			await endRuntime();
			await until('another page', () => browser.evaluate('!globalThis.isOldPage').catch(() => false));
			browser.lines.length = 0; // The old page's error.
		});
		await isOpenAgain();
		expect((await noticed()).includes('stopped because of an error'), true);
		expect((await browser.action('od.solution.status')).path?.startsWith(dirname(project)), true);
		expect(await readFile(program).then(text => text.includes('Your name')), true);
		await browser.action('od.file.replace-text', program, 'Who are you', 'Who is there'); // Fails when it is not there.

		// What is open may be the cause.
		await sleep(2500);
		await endRuntime();
		const text = await until('the page asks', () => browser.evaluate(`document.getElementById('ended')?.innerText`));
		expect(text.includes('so is the text that was not saved'), true, text);
		await startsAgain(() => browser.evaluate(`document.querySelectorAll('#ended button')[1].click()`));
		expect((await browser.action('od.solution.status')).path ?? null, null);
		const folder = await browser.evaluate(`getDotnetRuntime(0).Module.FS.readdir('/home').find(name => name.startsWith('unsaved-'))`);
		expect(await readFile(`/home/${folder}/Program.cs`).then(text => text.includes('Who is there')), true);
	},

	async 'brings back unsaved text with the next visit'() {
		await start();
		await openProject();
		await openProgram();
		await browser.action('od.file.replace-text', program, 'Your name', 'Who are you');
		await sleep(3500);
		await start({ reset: false }); // Another address: as if the tab was closed.
		await until('the unsaved text is back', async () => (await browser.action('od.file.is-dirty', program)).isDirty, 90);
		await browser.press('Ctrl+S');
		await until('it can be saved', () => readFile(program).then(text => text.includes('Who are you')));
		await sleep(3500);
		await start({ reset: false });
		expect((await browser.action('od.solution.status')).path ?? null, null); // Nothing was unsaved.
	},

	async 'brings back a new project, whose project file is open too'() {
		const solution = '/home/Second/Second.slnx', file = '/home/Second/Second/Second.csproj';
		const isOpen = async () => {
			const { path, loading } = await browser.action('od.solution.status');
			return path && !loading;
		};
		await start();
		await browser.action('od.new-solution-dialog');
		await until('the templates are listed', async () => (await browser.action('od.new-template-dialog.status')).templateCount > 0);
		await browser.action('od.new-solution-dialog.create', 'Console App', 'Second', '/home', 'Second');
		await until('the project is open', isOpen, 90);
		await openProgram(file);
		await browser.action('od.file.edit-text', file, '<!-- not saved -->');
		await sleep(2500);
		await startsAgain(async () => {
			await browser.evaluate('globalThis.isOldPage = true');
			await endRuntime();
			await until('another page', () => browser.evaluate('!globalThis.isOldPage').catch(() => false));
			browser.lines.length = 0; // The old page's error.
		});
		await until('the unsaved text is back', async () => (await browser.action('od.file.is-dirty', file)).isDirty, 90);
		expect((await browser.action('od.solution.status')).path, solution);
	},

	async 'opens and saves with the file dialogs, also a folder of the computer'() {
		const isActive = name => until(`${name} is active`, async () => (await browser.action('od.active-view')).fileName === name);
		const isClosed = () => until('the dialog is closed', async () => (await browser.action('od.windows')).windows.every(window => window.isMain));
		const moveTo = async type => {
			for (let i = 0; i < 10; i++) {
				await browser.press('Tab');
				await sleep(300);
				if ((await browser.action('od.windows')).windows.some(window => !window.isMain && window.focus === type))
					return;
			}
			throw new Error('Tab does not lead to a ' + type);
		};
		await start();
		await openFile(program);
		await isActive(program);
		await browser.press('Ctrl+O');
		await dialog('the file dialog', window => window.focus === 'TextBox');
		await browser.press('Escape');
		await isClosed();
		await isActive(program);

		// In place of the browser's own picker.
		await browser.evaluate(`(async () => {
			const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('Notes', { create: true });
			const writer = await (await folder.getFileHandle('a.txt', { create: true })).createWritable();
			await writer.write('from the computer');
			await writer.close();
			globalThis.showDirectoryPicker = async () => folder;
		})()`);
		await browser.press('Ctrl+O');
		await dialog('the file dialog', window => window.focus === 'TextBox');
		await moveTo('Button'); // By way of the list to the button above it.
		await browser.press('Enter');
		await until('the folder is read', () => browser.evaluate(`getDotnetRuntime(0).Module.FS.analyzePath('/folders/Notes/a.txt').exists`));
		await sleep(1000);
		await moveTo('TextBox');
		await browser.type('a.txt');
		await browser.press('Enter');
		await isActive('/folders/Notes/a.txt');

		for (const text of ['one', 'two']) {
			await browser.action('od.file.edit-text', text === 'one' ? '/folders/Notes/a.txt' : '/home/Copy.txt', text);
			browser.action('od.menu.invoke', 'ICSharpCode.SharpDevelop.Commands.SaveFileAs').catch(e => console.log(e.message)); // Returns after the dialogs.
			await dialog('the file dialog', window => window.focus === 'TextBox');
			await browser.type('/home/Copy.txt');
			await sleep(500);
			await browser.press('Enter');
			if (text === 'two') { // It exists: the first Enter asks.
				await sleep(1000);
				expect((await readFile('/home/Copy.txt')).includes('two'), false);
				await browser.press('Enter');
			}
			await until('the file is written', () => readFile('/home/Copy.txt').then(written => written.includes(text), () => false));
			await dialog('the message', window => window.title === 'File saved');
			await browser.press('Enter');
			await isClosed();
			await isActive('/home/Copy.txt');
		}
	},

	async 'keeps both texts when a file has changed under unsaved text'() {
		await start();
		await openProject();
		await openProgram();
		await browser.action('od.file.replace-text', program, 'Your name', 'Who are you');
		await sleep(2500);
		await browser.evaluate(`getDotnetRuntime(0).Module.FS.writeFile(${JSON.stringify(program)}, '// from another program\\n')`);
		await sleep(2500);
		await start({ reset: false });
		await until('the unsaved text is in a new document', async () => {
			const view = await browser.action('od.active-view');
			return view.fileName?.endsWith('Program (unsaved).cs') && view.textPreview.startsWith('// Colors');
		}, 90);
		expect(await readFile(program), '// from another program\n');
	},

	async 'starts again when the graphics device is lost, and says so'() {
		await withPageScript(keepWorker, async () => {
			await start();
			await browser.evaluate(`navigator.gpu.requestAdapter().then(adapter => adapter.requestDevice()).then(device => {
				globalThis.testDevice = device;
				device.lost.then(() => console.log("[test] the test's own device is lost"));
			})`);
			await startsAgain(async () => {
				const answer = await browser.call('Browser.crashGpuProcess').then(() => 'done', e => e.message);
				const isLost = () => browser.lines.some(line => line.startsWith("[test] the test's own") || line.includes('WebGPU device lost'));
				if (await until('a device is lost', isLost, 40).catch(() => false))
					return;
				console.log(`        The browser reports no lost device (crash of its GPU process: ${answer}), so the test does.`);
				await browser.evaluate('loseDevice()');
			});
			await until('the page says so', () => browser.evaluate(`document.getElementById('restart-notice')?.innerText.includes('graphics device')`));
		});
	},

	async 'stops when the graphics device is lost again and again, and keeps the unsaved text'() {
		const isOpenAgain = () => until('the unsaved text is back', async () => (await browser.action('od.file.is-dirty', program)).isDirty, 90);
		const lossesKey = `sessionStorage.getItem('opendevelop-device-lost')`;
		await withPageScript(keepWorker + speaks('en'), async () => {
			await start();
			await openProject();
			await openProgram();
			await browser.action('od.file.replace-text', program, 'Your name', 'Who are you');
			await sleep(2500); // The copy is written once a second.
			await startsAgain(() => browser.evaluate('loseDevice()'));
			await isOpenAgain();
			await browser.evaluate(`sessionStorage.removeItem('progpu-device-loss-reload')`); // OpenAvalon 216 has a limit of its own.
			await browser.evaluate('loseDevice()');
			await startSays('failed', 'does not keep the graphics device', 60);
			await sleep(3000);
			await browser.evaluate('globalThis.isOldPage = true');
			await browser.call('Page.reload'); // By the user, who gets the same answer.
			await until('another page', () => browser.evaluate('!globalThis.isOldPage').catch(() => false));
			await startSays('failed', 'does not keep the graphics device', 60);
			expect(await browser.evaluate(`performance.getEntriesByType('resource').filter(entry => /\\.tar$|\\/parts\\//.test(entry.name)).length`), 0);
			await startsAgain(tryAgain);
			await isOpenAgain();

			const lose = async how => {
				await browser.evaluate(`loseDevice('${how}')`);
				await until('the page says so', () => browser.evaluate(`document.getElementById('restart-notice')?.innerText.includes('does not keep the graphics device')`));
				expect(await browser.evaluate(`document.getElementById('notices').childElementCount`), 1);
			};
			await lose('lost again');
			expect(await browser.evaluate(lossesKey), '2');
			await startsAgain(() => browser.evaluate(`document.querySelector('#restart-notice button').click()`));
			await isOpenAgain();
			await lose('destroyed');
			await withPageScript('globalThis.steadySeconds = 2;', async () => {
				await startsAgain(() => browser.evaluate(`document.querySelector('#restart-notice button').click()`));
				await until('the losses are forgotten', () => browser.evaluate(`${lossesKey} === null`));
			});
			await isOpenAgain();
		});
	},

	async 'takes a new version of the site as a whole, and keeps the user\'s files'() {
		// Two versions with the same files, under two names.
		const folder = mkdtempSync(join(tmpdir(), 'opendevelop-site-')), index = readFileSync(join(site, 'index.html'), 'utf8');
		const current = index.match(/<base href="\/(.*)">/)[1];
		const publish = version => {
			symlinkSync(join(site, current), join(folder, version), 'junction');
			writeFileSync(join(folder, 'index.html'), index.replace(/<base.+>/, `<base href="/${version}/">`));
		};
		const lookForUpdate = () => browser.evaluate(`import(document.baseURI + 'release.js').then(release => release.lookForUpdate()).then(() => document.getElementById('update-notice')?.innerText ?? null)`);
		publish('v-000000000001');
		const { server, address: versions } = await serve(folder), usual = address;
		address = versions;
		try {
			await start();
			await changeQuestion();
			expect(await lookForUpdate(), null);
			publish('v-000000000002');
			expect((await lookForUpdate())?.includes('new version'), true);
			await startsAgain(() => browser.evaluate(`document.querySelector('#update-notice button').click()`));
			const files = await browser.evaluate(`performance.getEntriesByType('resource').map(entry => entry.name).filter(name => name.includes('/v-') && !name.includes('/v-000000000002/')).join()`);
			expect(files, '');
			await start({ reset: false }); // Without the project, which the new version has opened again.
			await changeQuestionBack();
		} finally {
			address = usual;
			server.kill();
			rmSync(folder, { recursive: true, force: true });
		}
	},

	async 'says when the browser cannot keep files'() {
		await start();
		await browser.call('Storage.overrideQuotaForOrigin', { origin: new URL(address).origin, quotaSize: 1 });
		await sleep(31000); // For 30 seconds the browser goes by the free space that it knew.
		await openProject(); // Which writes files.
		await until('the page says that the storage is full', () => browser.evaluate(`document.getElementById('files-notice')?.innerText.includes('storage is full')`));
		await browser.call('Storage.overrideQuotaForOrigin', { origin: new URL(address).origin });
		await until('it saves again', () => browser.evaluate(`!document.getElementById('files-notice')`));

		await browser.call('Page.addScriptToEvaluateOnNewDocument', { source: `IDBFactory.prototype.open = () => { throw new DOMException('no', 'SecurityError'); }` });
		await start({ reset: false });
		await until('the page says that it keeps nothing', () => browser.evaluate(`document.getElementById('files-notice')?.innerText.includes('changes are lost')`));
	},

	async 'keeps a folder of the computer and the page the same'() {
		const file = '/folders/Hello/Program.cs';
		await start();
		await dropFolder('Hello', { 'Hello.csproj': projectFile(), 'Program.cs': 'System.Console.WriteLine("one");\n' });
		await openProject('/folders/Hello/Hello.csproj');
		await openProgram(file);
		await browser.action('od.file.replace-text', file, 'one', 'two');
		await browser.press('Ctrl+S');
		await until('the folder has what was saved', async () => (await readInFolder('Hello', 'Program.cs')).includes('two'));
		expect((await browser.action('od.build-solution')).result, 'Success');
		expect((await browser.evaluate('listFolder("Hello")')).join(), 'Hello.csproj,Hello.sln,Program.cs');

		await writeInFolder('Hello', 'Program.cs', 'System.Console.WriteLine("three");\n');
		await until('the editor has what another program wrote', () => browser.action('od.file.replace-text', file, 'three', 'four').catch(() => null));
		await writeInFolder('Hello', 'Program.cs', 'System.Console.WriteLine("five");\n');
		await browser.press('Ctrl+S');
		await until('the page asks', () => browser.evaluate('document.getElementById("folder-conflict")?.innerText'));
		expect((await readInFolder('Hello', 'Program.cs')).includes('five'), true);
		await browser.evaluate('[...document.querySelectorAll("#folder-conflict button")].find(button => button.innerText === "Keep mine").click()');
		await until('the folder has the page\'s file', async () => (await readInFolder('Hello', 'Program.cs')).includes('four'));

		await start({ reset: false });
		await openProject('/folders/Hello/Hello.csproj');
		await openProgram(file);
		await browser.action('od.file.replace-text', file, 'four', 'six'); // Fails when it is not there.
	},

	async 'opens a project for Windows, and its form as text'() {
		const form = '/folders/Forms/Form1.cs';
		await start();
		await dropFolder('Forms', {
			'Forms.csproj': projectFile().replace('net11.0</TargetFramework>', `net11.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <EnableWindowsTargeting>true</EnableWindowsTargeting>`),
			'Form1.cs': 'namespace Forms;\npublic partial class Form1 : System.Windows.Forms.Form { public Form1() => InitializeComponent(); static void Main() { } }\n',
			'Form1.Designer.cs': 'namespace Forms;\npartial class Form1 { void InitializeComponent() { Text = "one"; } }\n',
		});
		await openProject('/folders/Forms/Forms.csproj');
		expect(browser.lines.find(line => line.includes('GetPlatformSDKDisplayName')) ?? null, null);
		await openProgram(form);
		await browser.action('od.file.replace-text', form, 'static void Main', 'internal static void Main');
	},

	/** OpenAvalon.Sdk is from nuget.org. */
	async 'designs a WPF window'() {
		const window = '/folders/Wpf/MainWindow.xaml';
		await start();
		await dropFolder('Wpf', {
			'Wpf.csproj': `<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.210">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net11.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
</Project>
`,
			'App.xaml': `<Application x:Class="Wpf.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" StartupUri="MainWindow.xaml" />\n`,
			'MainWindow.xaml': `<Window x:Class="Wpf.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="400" Height="300">
  <StackPanel>
    <TextBlock x:Name="title" Text="one" />
    <Button x:Name="ok" Content="OK" Width="90" />
  </StackPanel>
</Window>
`,
			'MainWindow.xaml.cs': 'namespace Wpf;\npublic partial class MainWindow : System.Windows.Window { public MainWindow() => InitializeComponent(); }\n',
		});
		await openProject('/folders/Wpf/Wpf.csproj');
		await openFile(window);
		await browser.action('od.wpf-designer.activate-design');
		const shown = await until('the designer shows the window', async () => {
			const status = await browser.action('od.wpf-designer.status');
			if (status.loadError)
				throw new Error(status.loadError);
			return status.designerLoaded && status.hasRenderFrame && status;
		}, 180);
		expect(shown.rootItemType, 'Window');
		expect(shown.outlineNames.includes('ok'), true, shown.outlineNames.join());

		await browser.action('od.wpf-designer.select', 'ok');
		await browser.action('od.wpf-designer.properties-pad.edit', 'Width', '120');
		await browser.press('Ctrl+S');
		await until('the folder has the new width', async () => (await readInFolder('Wpf', 'MainWindow.xaml')).includes('Width="120"'));
	},

	async 'designs a Windows Forms form with a control of the project'() {
		const code = 'Form1.Designer.cs';
		await start();
		await dropFolder('Designs', {
			'Designs.csproj': formsProject,
			'Program.cs': 'System.Windows.Forms.Application.Run(new Designs.Form1());\n',
			'Badge.cs': 'namespace Designs;\npublic class Badge : System.Windows.Forms.Label { public Badge() => BackColor = System.Drawing.Color.Orange; }\n',
			'Form1.cs': 'namespace Designs;\npublic partial class Form1 : System.Windows.Forms.Form {\n\tpublic Form1() => InitializeComponent();\n}\n',
			[code]: `namespace Designs;
partial class Form1
{
	private void InitializeComponent()
	{
		this.menuStrip1 = new System.Windows.Forms.MenuStrip();
		this.fileMenu = new System.Windows.Forms.ToolStripMenuItem();
		this.button1 = new System.Windows.Forms.Button();
		this.badge1 = new Designs.Badge();
		this.SuspendLayout();
		this.menuStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.fileMenu });
		this.menuStrip1.Location = new System.Drawing.Point(0, 0);
		this.menuStrip1.Name = "menuStrip1";
		this.menuStrip1.Size = new System.Drawing.Size(400, 24);
		this.fileMenu.Name = "fileMenu";
		this.fileMenu.Text = "File";
		this.button1.Location = new System.Drawing.Point(40, 28);
		this.button1.Name = "button1";
		this.button1.Size = new System.Drawing.Size(80, 28);
		this.button1.Text = "one";
		this.badge1.Location = new System.Drawing.Point(280, 28);
		this.badge1.Name = "badge1";
		this.badge1.Size = new System.Drawing.Size(80, 28);
		this.badge1.Text = "badge";
		this.ClientSize = new System.Drawing.Size(400, 260);
		this.Controls.Add(this.button1);
		this.Controls.Add(this.badge1);
		this.Controls.Add(this.menuStrip1);
		this.MainMenuStrip = this.menuStrip1;
		this.Name = "Form1";
		this.ResumeLayout(false);
		this.PerformLayout();
	}
	private System.Windows.Forms.MenuStrip menuStrip1;
	private System.Windows.Forms.ToolStripMenuItem fileMenu;
	private System.Windows.Forms.Button button1;
	private Designs.Badge badge1;
}
`,
		});
		await openProject('/folders/Designs/Designs.csproj');
		expect((await browser.action('od.build-solution')).result, 'Success');
		await openFile('/folders/Designs/Form1.cs');
		await browser.action('od.forms-designer.activate-design');
		const shown = await until('the designer shows the form', async () => {
			const status = await browser.action('od.forms-designer.status');
			return status.designerLoaded && status;
		}, 180);
		expect(shown.controlNames.join(), 'Form1,menuStrip1,fileMenu,button1,badge1');
		expect(shown.message, '');

		await browser.action('od.forms-designer.set-property', 'button1', 'Text', 'two');
		const scale = await browser.evaluate('devicePixelRatio');
		const { centerX, centerY } = await browser.action('od.forms-designer.query-control-screen-bounds', 'button1');
		const [x, y] = [centerX / scale, centerY / scale];
		await browser.drag([x, y], [x + 80, y]);
		const moved = () => browser.action('od.forms-designer.query-control-screen-bounds', 'button1');
		await until('the button has moved', async () => (await moved()).centerX > centerX + 40 * scale, 20);
		await browser.press('Ctrl+S');
		const saved = await until('the folder has the new text', async () => {
			const text = await readInFolder('Designs', code).catch(() => ''); // While the browser replaces the file.
			return text.includes('"two"') && text;
		});
		expect(/button1\.Location = new System\.Drawing\.Point\((\d+), \d+\)/.exec(saved)?.[1] > 80, true, saved);
		expect(saved.includes('new Designs.Badge()'), true, saved);
	},

	/** The template's project is for the SDK's own .NET, and its packages are from nuget.org. */
	async 'stops a WPF program at a breakpoint in the handler of a button'() {
		await start();
		await dropFolder('Shows', {
			'Shows.csproj': '<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.227"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net10.0</TargetFramework><UseWPF>true</UseWPF></PropertyGroup></Project>',
			'App.xaml': '<Application x:Class="Shows.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" StartupUri="MainWindow.xaml" />',
			'App.xaml.cs': 'namespace Shows;\npublic partial class App : System.Windows.Application { }\n',
			'MainWindow.xaml': '<Window x:Class="Shows.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Title="Shows"><Button x:Name="button" FontSize="40" Content="Click" Click="OnClick" /></Window>',
			'MainWindow.xaml.cs': 'using System.Windows;\nnamespace Shows;\npublic partial class MainWindow : Window {\n\tint clicks = 6;\n\tpublic MainWindow() => InitializeComponent();\n\tvoid OnClick(object sender, RoutedEventArgs e) {\n\t\tint next = clicks + 1;\n\t\tclicks = next;\n\t\tbutton.Content = $"Clicked {clicks}";\n\t}\n}\n',
		});
		await openProject('/folders/Shows/Shows.csproj');
		await browser.action('od.open-file', '/folders/Shows/MainWindow.xaml.cs');
		await browser.action('od.debug.set-breakpoint', '/folders/Shows/MainWindow.xaml.cs', 9);
		await browser.press('F5');
		const tab = await programTab();
		await sleep(2000);
		await tab.click(300, 300);
		await until('the program has stopped', () => tab.evaluate(`!!document.getElementById('stopped')`), 30);
		await stopsAt(9);
		expect((await browser.action('od.debug.locals')).find(local => local.Name === 'next')?.Value, '7');
		await browser.press('F10');
		await stopsAt(10);
		await sleep(3000); // For who watches.
		await browser.press('F5');
		await until('it goes on', async () => !await tab.evaluate(`!!document.getElementById('stopped')`), 30);
		await sleep(3000);
		await tab.click(300, 300);
		await stopsAt(9);
		expect((await browser.action('od.debug.locals')).find(local => local.Name === 'next')?.Value, '8'); // So the program did go on.
		await browser.press('Shift+F5');
		await until('the debugger ends', async () => !(await browser.action('od.debug.service-info')).isDebugging, 30);
		await until('the tab closes', () => tab.evaluate('1').then(() => false, () => true), 30);
	},

	async 'runs a WPF program in a tab'() {
		await start();
		await dropFolder('Shows', {
			'Shows.csproj': `<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.227">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
</Project>
`,
			'App.xaml': `<Application x:Class="Shows.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" StartupUri="MainWindow.xaml" />\n`,
			'MainWindow.xaml': `<Window x:Class="Shows.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Title="Shows">
  <Button Content="OK" Click="OnClick" />
</Window>
`,
			'MainWindow.xaml.cs': `namespace Shows;
public partial class MainWindow : System.Windows.Window {
	public MainWindow() { InitializeComponent(); System.Console.WriteLine("The window is there."); }
	async void OnClick(object sender, System.Windows.RoutedEventArgs e) {
		await System.Threading.Tasks.Task.Delay(100);
		System.IO.File.WriteAllText("/folders/Shows/clicked.txt", ((System.Windows.Controls.Button)sender).Content.ToString());
		System.Console.WriteLine("Clicked.");
		System.Windows.Application.Current.Shutdown(3);
	}
}
`,
		});
		await openProject('/folders/Shows/Shows.csproj');
		await browser.press('Ctrl+F5');
		const tab = await programTab();
		await terminalShows('The window is there.');
		await sleep(3000); // For who watches.
		await tab.click(300, 300);
		await terminalShows('Clicked.');
		await programEnds();
		expect(await readFile('/folders/Shows/clicked.txt'), 'OK');
		expect(browser.lines.some(line => / exit 3 after /.test(line)), true);
	},

	async 'stops an F# WPF program at a breakpoint in the handler of a button'() {
		await start();
		await dropFolder('Sharp', {
			'Sharp.fsproj': '<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.227"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net10.0</TargetFramework><UseWPF>true</UseWPF><UseOpenAvalonXamlSourceGenerator>true</UseOpenAvalonXamlSourceGenerator></PropertyGroup><ItemGroup><Compile Include="MainWindow.fs" /><Compile Include="Program.fs" /></ItemGroup></Project>',
			'MainWindow.xaml': '<Window x:Class="Sharp.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Title="Sharp"><Button x:Name="button" FontSize="40" Content="Click" Click="OnClick" /></Window>',
			'MainWindow.fs': 'namespace Sharp\n\nopen System.Windows\n\ntype MainWindowCode() =\n    inherit MainWindow()\n    let mutable clicks = 6\n    member this.OnClick(sender: obj, e: RoutedEventArgs) =\n        let next = clicks + 1\n        clicks <- next\n        this.button.Content <- $"Clicked {clicks}"\n',
			'Program.fs': 'module Sharp.Program\n\nopen System\nopen System.Windows\n\n[<STAThread; EntryPoint>]\nlet main _ =\n    let app = Application()\n    app.Run(MainWindowCode())\n',
		});
		await openProject('/folders/Sharp/Sharp.fsproj');
		await browser.action('od.open-file', '/folders/Sharp/MainWindow.fs');
		await browser.action('od.debug.set-breakpoint', '/folders/Sharp/MainWindow.fs', 10);
		await browser.press('F5');
		const tab = await programTab();
		await sleep(2000);
		await tab.click(300, 300);
		await stopsAt(10);
		expect((await browser.action('od.debug.locals')).find(local => local.Name === 'next')?.Value, '7');
		await browser.press('F5');
		await sleep(3000); // For who watches.
		await tab.call('Page.close');
		await programEnds();
	},

	async 'runs the WPF template of VB, until its tab closes'() {
		await runTemplate('wpf-visualbasic', 'OpenAvalonApp1.vbproj');
	},

	async 'runs the WPF template of F#, until its tab closes'() {
		await runTemplate('wpf-fsharp', 'OpenAvalonApp1.fsproj');
	},

	async 'runs the Windows Forms template of C#, until its tab closes'() {
		await runTemplate('winforms-csharp', 'OpenAvalonApp1.csproj');
	},

	async 'runs the Windows Forms template of VB, until its tab closes'() {
		await runTemplate('winforms-visualbasic', 'OpenAvalonApp1.vbproj');
	},

	async 'runs the Windows Forms template of F#, until its tab closes'() {
		await runTemplate('winforms-fsharp', 'OpenAvalonApp1.fsproj');
	},

	/** The program prints what reaches it. */
	async 'runs a Windows Forms program with a menu, text and a message box'() {
		await start();
		await dropFolder('Forms', {
			'Forms.csproj': formsProject,
			'Program.cs': `using System;
using System.Drawing;
using System.Windows.Forms;

ApplicationConfiguration.Initialize();
Form form = new Form { Text = "Forms", ClientSize = new Size(500, 300), StartPosition = FormStartPosition.Manual, Location = new Point(50, 50), BackColor = Color.Blue };
var menu = new MenuStrip();
var file = new ToolStripMenuItem("File");
file.DropDownItems.Add("Say", null, (_, _) => Console.WriteLine("said"));
menu.Items.Add(file);
var text = new TextBox { Location = new Point(20, 60), Width = 200 };
text.TextChanged += (_, _) => Console.WriteLine("text " + text.Text);
var ask = new Button { Text = "Ask", Location = new Point(20, 110), Size = new Size(100, 40), BackColor = Color.Lime, FlatStyle = FlatStyle.Flat };
ask.Click += (_, _) => Console.WriteLine("answer " + MessageBox.Show(form, "Right?", "Question", MessageBoxButtons.OK));
var close = new Button { Text = "Close", Location = new Point(140, 110), Size = new Size(100, 40) };
close.Click += (_, _) => form.Close();
form.Controls.AddRange([menu, text, ask, close]);
form.MainMenuStrip = menu;
var timer = new Timer { Interval = 100, Enabled = true };
string Middle(Control control) { Point p = control.PointToScreen(new Point(control.Width / 2, control.Height / 2)); return p.X + "," + p.Y; }
timer.Tick += (_, _) => { timer.Stop(); Point p = menu.PointToScreen(new Point(20, 10)); Console.WriteLine($"at {Middle(text)} {Middle(ask)} {Middle(close)} {p.X},{p.Y}."); };
Application.Run(form);
Console.WriteLine("run ends");
return 7;
`,
		});
		await openProject('/folders/Forms/Forms.csproj');
		await browser.press('Ctrl+F5');
		const tab = await programTab();
		const [, ...places] = await terminalMatches(/at (\d+,\d+) (\d+,\d+) (\d+,\d+) (\d+,\d+)\./);
		// The program counts in pixels of the screen, the tab in those of CSS.
		const [text, ask, close, menu] = places.map(place => place.split(',').map(Number)), click = await clicker(tab);
		// The form and its controls are seen where they get their input. A screen may show other shades of a color.
		const isColor = (picture, x, y, main) => picture.color(x, y).every((part, i) => i === main ? part > 180 : part < 150);
		await until('the form and its button are drawn in their places', async () => {
			const picture = new Picture(Buffer.from((await tab.call('Page.captureScreenshot', { format: 'png' }, 30)).data, 'base64'));
			return isColor(picture, ask[0] - 42, ask[1] + 12, 1) && isColor(picture, ask[0] - 58, ask[1], 2) && isColor(picture, close[0] + 200, close[1] + 100, 2);
		}, 10);
		await click(text);
		await tab.type('abc');
		await terminalShows('text abc');
		await click(menu);
		await sleep(700);
		await click(menu, 10, 26);
		await terminalShows('said');
		await click(ask);
		await sleep(1500);
		await tab.press('Enter');
		await terminalShows('answer OK');
		await click(close);
		await terminalShows('run ends');
		await programEnds();
		await terminalShows('exited with code 7');
	},

	async 'runs a Windows Forms program with tabs, a property grid, pixels read from a bitmap and a failing button'() {
		await start();
		await dropFolder('Controls', {
			'Controls.csproj': formsProject,
			'Program.cs': `using System;
using System.Drawing;
using System.Windows.Forms;

ApplicationConfiguration.Initialize();
// The second exception finds no handler, so Windows Forms shows its dialog.
void Catch(object sender, System.Threading.ThreadExceptionEventArgs e) { Console.WriteLine("caught " + e.Exception.Message); Application.ThreadException -= Catch; }
Application.ThreadException += Catch;
var bitmap = new Bitmap(20, 20);
using (Graphics graphics = Graphics.FromImage(bitmap))
	graphics.Clear(Color.Red);
var fails = new Button { Text = "Fail", Dock = DockStyle.Fill };
fails.Click += (_, _) => throw new InvalidOperationException("on purpose");
var tabs = new TabControl { Dock = DockStyle.Fill };
TabPage first = new TabPage("First"), second = new TabPage("Second");
first.Controls.Add(new PropertyGrid { Dock = DockStyle.Fill, SelectedObject = new Button() });
second.Controls.Add(fails);
tabs.TabPages.AddRange([first, second]);
tabs.SelectedIndexChanged += (_, _) => Console.WriteLine("tab " + tabs.SelectedTab.Text);
var form = new Form { Text = "Controls", ClientSize = new Size(500, 400), StartPosition = FormStartPosition.Manual, Location = new Point(50, 50) };
form.Controls.Add(tabs);
var dialogs = new Timer { Interval = 300, Enabled = true };
dialogs.Tick += (_, _) => { if (Application.OpenForms.Count > 1) { dialogs.Stop(); Console.WriteLine("shows " + Application.OpenForms[1].GetType().Name); } };
var timer = new Timer { Interval = 500, Enabled = true };
timer.Tick += (_, _) => {
	timer.Stop();
	Color color = bitmap.GetPixel(10, 10);
	Rectangle header = tabs.GetTabRect(1);
	Point tab = tabs.PointToScreen(new Point(header.X + header.Width / 2, header.Y + header.Height / 2)), middle = tabs.PointToScreen(new Point(250, 200));
	Console.WriteLine($"{typeof(Form).Assembly.Location} pixel {color.R},{color.G},{color.B} at {tab.X},{tab.Y} {middle.X},{middle.Y}.");
};
Application.Run(form);
`,
		});
		await openProject('/folders/Controls/Controls.csproj');
		await browser.press('Ctrl+F5');
		const tab = await programTab();
		const [, forms, color, ...places] = await terminalMatches(/(\S+) pixel (\d+,\d+,\d+) at (\d+,\d+) (\d+,\d+)\./);
		expect(forms, '/forms/System.Windows.Forms.dll');
		expect(color, '255,0,0');
		const [second, middle] = places.map(place => place.split(',').map(Number)), click = await clicker(tab);
		await click(second);
		await terminalShows('tab Second');
		await click(middle);
		await terminalShows('caught on purpose');
		await click(middle);
		await terminalShows('shows ThreadExceptionDialog');
		await tab.call('Page.close');
		await programEnds();
	},

	async 'stops a Windows Forms program at a breakpoint in the handler of a button'() {
		await start();
		await dropFolder('Stops', {
			'Stops.csproj': formsProject,
			'Program.cs': 'using System.Windows.Forms;\n\nApplicationConfiguration.Initialize();\nint clicks = 6;\nvar button = new Button { Text = "Click", Dock = DockStyle.Fill };\nbutton.Click += (_, _) => {\n\tint next = clicks + 1;\n\tclicks = next;\n\tbutton.Text = $"Clicked {clicks}";\n};\nvar form = new Form { Text = "Stops", WindowState = FormWindowState.Maximized };\nform.Controls.Add(button);\nApplication.Run(form);\n',
		});
		await openProject('/folders/Stops/Stops.csproj');
		await browser.action('od.open-file', '/folders/Stops/Program.cs');
		await browser.action('od.debug.set-breakpoint', '/folders/Stops/Program.cs', 8);
		await browser.press('F5');
		const tab = await programTab();
		await sleep(2000);
		await tab.click(300, 300);
		await stopsAt(8);
		expect((await browser.action('od.debug.locals')).find(local => local.Name === 'next')?.Value, '7');
		await browser.press('F5');
		await sleep(3000); // For who watches.
		await tab.call('Page.close');
		await programEnds();
	},

	async 'builds F# with a package, and reports an error in the XAML of an F# project'() {
		await start();
		await dropFolder('Packed', {
			'Packed.fsproj': projectFile().replace('<ItemGroup>', '<ItemGroup><Compile Include="Program.fs" />').replace('</Project>', '<ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.3" /></ItemGroup></Project>'),
			'Program.fs': 'printfn "%s" (Newtonsoft.Json.JsonConvert.SerializeObject [1; 2])\n',
		});
		await openProject('/folders/Packed/Packed.fsproj');
		const { result, diagnostics } = await browser.action('od.build-solution');
		expect(result, 'Success', JSON.stringify(diagnostics));

		await dropFolder('Wrong', {
			'Wrong.fsproj': '<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.227"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net10.0</TargetFramework><UseWPF>true</UseWPF><UseOpenAvalonXamlSourceGenerator>true</UseOpenAvalonXamlSourceGenerator></PropertyGroup><ItemGroup><Compile Include="Program.fs" /></ItemGroup></Project>',
			'MainWindow.xaml': '<Window x:Class="Wrong.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">\n\t<Button>\n</Window>',
			'Program.fs': 'module Wrong.Program\n\n[<System.STAThread; EntryPoint>]\nlet main _ = System.Windows.Application().Run(MainWindow())\n',
		});
		await openProject('/folders/Wrong/Wrong.fsproj');
		const failed = await browser.action('od.build-solution');
		expect(failed.result, 'Error');
		expect(failed.buildLog.includes("/folders/Wrong/MainWindow.xaml: The 'Button' start tag on line 2"), true, failed.buildLog);
	},

	async 'builds without the libraries of desktop systems, also after a reload'() {
		const natives = `(() => {
			const { FS } = getDotnetRuntime(0).Module, found = [], isNative = /\\/runtimes\\/(?!browser)[^/]+\\/native\\//;
			const look = folder => FS.readdir(folder).filter(name => name !== '.' && name !== '..').forEach(name => {
				const path = folder + '/' + name;
				if (FS.isDir(FS.lookupPath(path).node.mode)) look(path); else if (isNative.test(path)) found.push(path);
			});
			['/folders', '/home/.nuget/packages'].forEach(look);
			return found.slice(0, 3).join();
		})()`;
		const build = async () => {
			await openProject('/folders/Natives/Natives.csproj');
			const { result, diagnostics } = await browser.action('od.build-solution', '', 'rebuild');
			expect(result, 'Success', JSON.stringify(diagnostics));
			expect(await exists('/folders/Natives/bin/Debug/net11.0-windows/Natives.dll'), true);
			expect(await browser.evaluate(natives), '');
		};
		await start();
		await dropFolder('Natives', {
			'Natives.csproj': `<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.210">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net11.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Data.Sqlite" Version="10.0.0" />
  </ItemGroup>
</Project>
`,
			'App.xaml': `<Application x:Class="Natives.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" />\n`,
		});
		await build();
		await sleep(5000); // The browser stores the packages.
		await start({ reset: false });
		expect(await exists('/home/.nuget/packages/openavalon.runtime'), true);
		await build();
	},

	async 'decompiles an assembly'() {
		await start();
		await openFile('/ide/ICSharpCode.AvalonEdit.dll');
		await until('the types are decompiled', async () => (await browser.action('od.assembly-project.status')).assemblies
			.some(assembly => assembly.name.startsWith('ICSharpCode.AvalonEdit') && assembly.completed && assembly.done > 0), 60);
	},

	async 'downloads the decompiled source of an assembly'() {
		await start();
		await openFile('/ide/Fizzler.dll');
		await until('the assembly is open', async () => (await browser.action('od.assembly-project.status')).assemblies.some(assembly => assembly.name.startsWith('Fizzler')), 60);
		await browser.evaluate(`HTMLAnchorElement.prototype.click = function () { globalThis.saved = { name: this.download, blob: fetch(this.href).then(answer => answer.arrayBuffer()) }; }; 0`);
		// At once: what is not decompiled yet has to be waited for.
		const answer = await browser.action('od.project-browser.invoke-context-menu', 'ReadOnlySource', 'OpenDevelop.AssemblyProjects.DownloadSourceCommand');
		expect(answer.started, true, JSON.stringify(answer));
		await until('the download', () => browser.evaluate('!!globalThis.saved'), 60);
		expect(/^Fizzler\.[\d.]+\.zip$/.test(await browser.evaluate('saved.name')), true, await browser.evaluate('saved.name'));
		const file = join(mkdtempSync(join(tmpdir(), 'source-')), 'source.zip');
		writeFileSync(file, Buffer.from(await browser.evaluate('saved.blob.then(bytes => new Uint8Array(bytes).toBase64())'), 'base64'));
		const names = execFileSync('unzip', ['-Z1', file], { encoding: 'utf8' }).trim().split('\n');
		const { files } = (await browser.action('od.assembly-project.status')).assemblies.find(assembly => assembly.name.startsWith('Fizzler'));
		expect(names.length, files, names.join(' '));
		expect(names.every(name => name.startsWith('Fizzler/') && name.endsWith('.cs')), true, names.join(' '));
		expect(/namespace Fizzler/.test(execFileSync('unzip', ['-p', file, names.find(name => name.endsWith('/Parser.cs'))], { encoding: 'utf8' })), true);
	},

	/** From nuget.org. */
	async 'updates a package'() {
		await start();
		await dropFolder('Json', {
			'Json.csproj': projectFile('<PackageReference Include="Newtonsoft.Json" Version="12.0.1" />'),
			'Program.cs': 'System.Console.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new[] { 1, 2 }));\n',
		});
		await openProject('/folders/Json/Json.csproj');
		await browser.action('od.nuget.open-dialog');
		await browser.action('od.nuget.tab-read', 'updates');
		await until('the update is offered', async () => {
			const { hasError, errorMessage, packages } = await browser.action('od.nuget.tab-status', 'updates');
			if (hasError)
				throw new Error(errorMessage);
			return packages.some(item => item.id === 'Newtonsoft.Json');
		}, 60);
		await browser.action('od.nuget.tab-command', 'updates', 'Newtonsoft.Json', 'add');
		await until('the project names a newer version', async () => /Newtonsoft\.Json" Version="1[3-9]\./.test(await readInFolder('Json', 'Json.csproj')), 60);
		await until('the update ends', async () => !(await browser.action('od.nuget.dialog-state')).busy, 60);
		await browser.action('od.nuget.close-dialog');
		const { result, diagnostics } = await browser.action('od.build-solution');
		expect(result, 'Success', JSON.stringify(diagnostics));
	},

	async 'clones the repository in the address, and keeps it'() {
		const folder = '/home/repos/ada/Clone';
		gitHub.commit('ada/Clone', { 'src/Clone/Clone.csproj': projectFile(), 'src/Clone/Program.cs': 'System.Console.WriteLine("cloned");\n', 'README.md': '# Clone\n' });
		gitHub.commit('ada/Clone', { 'src/Clone/Program.cs': 'System.Console.WriteLine("branch");\n' }, 'Another text', 'a/b');
		gitHub.renamed['ada/Old'] = 'ada/Clone';

		await start({ path: 'open/ada/Clone' });

		await trust();
		await until('the project is open', async () => (await browser.action('od.solution.status')).path?.startsWith(folder + '/src/Clone/'), 60);
		const program = folder + '/src/Clone/Program.cs';
		expect(await readFile(program), 'System.Console.WriteLine("cloned");\n');

		// What has been changed there is there again, and nothing is cloned over it.
		await openProgram(program);
		await browser.action('od.file.replace-text', program, 'cloned', 'mine');
		await browser.press('Ctrl+S');
		await overlayIs('File', 'Program.cs', 'Modified');
		await sleep(2000); // The browser stores it a moment later.

		await start({ reset: false, path: 'open/ada/Clone' });

		expect(await readFile(program), 'System.Console.WriteLine("mine");\n');
		await until('the project is open again', async () => (await browser.action('od.solution.status')).path?.startsWith(folder + '/src/Clone/'), 60);

		await start({ path: 'open/ada/Old/tree/a/b' });
		await until('the clone', () => exists('/home/repos/ada/Old/src/Clone/Program.cs'));
		expect(await readFile('/home/repos/ada/Old/src/Clone/Program.cs'), 'System.Console.WriteLine("branch");\n');
	},

	async 'starts without a repository that is not there or not wanted'() {
		await withPageScript(speaks('en'), async () => {
			await start({ path: 'open/ada/Nothing' });
			await until('the reason', () => browser.evaluate(`document.querySelector('#clone.failed')?.innerText.includes('GitHub has no public repository ada/Nothing')`));
			await browser.evaluate(`document.querySelector('#clone button:last-child').click()`);
			gitHub.commit('ada/Slow', { 'README.md': '# Slow\n' });
			gitHub.silent = 'ada/Slow';
			try {
				await browser.open('about:blank');
				await browser.open(`${address}open/ada/Slow?test=1`);
				await until('the progress', () => browser.evaluate(`!!document.querySelector('#clone progress')`));
				await browser.evaluate(`document.querySelector('#clone button').click()`);
				await started();
			} finally {
				gitHub.silent = null;
			}
			expect(await browser.evaluate(`!!document.querySelector('#clone')`), false);
			expect(await exists('/home/repos/ada/Slow'), false);
		});
	},

	async 'signs in at GitHub for a private repository and for a push'() {
		gitHub.commit('ada/Private', { 'README.md': 'private\n' });
		gitHub.hidden.add('ada/Private');
		gitHub.commit('ada/Public', { 'README.md': 'public\n' });
		const folder = '/home/repos/ada/Private', files = address, worker = await startWorker({ FILES: files, GITHUB: gitHub.address, GITHUB_API: gitHub.address + '/api/', ...app });
		address = worker.address;
		try {
			await withPageScript(speaks('en'), async () => {
				await browser.open(`${address}open/ada/Private?test=1`);
				await until('the question', () => browser.evaluate(`document.getElementById('sign-in-notice')?.innerText.includes('sign in at GitHub for ada/Private')`));
				await started();
				// Only a real click may open a window.
				await browser.click(...await browser.evaluate(`(({ x, y, width, height }) => [x + width / 2, y + height / 2])(document.querySelector('#sign-in-notice button').getBoundingClientRect())`));
				await until('the clone', () => exists(folder + '/README.md'));
				await until('no question', () => browser.evaluate(`!document.getElementById('sign-in-notice') && !document.getElementById('clone')`));
				expect(await readFile(folder + '/README.md'), 'private\n');
				await browser.action('od.show-pad', 'TerminalPad');
				await terminalShows('$');
				await browser.click(500, 640);
				for (const line of [`cd ${folder}`, 'git config user.name Ada', 'git config user.email ada@example.com', 'echo more > more.txt', 'git add .', 'git commit -m Mine', 'git push']) {
					await browser.type(line);
					await browser.press('Enter');
				}
				await until('the push', () => gitHub.git('ada/Private', 'log', '-1', '--format=%s', 'main').trim() === 'Mine');
				expect(await browser.evaluate(`getDotnetRuntime(0).Module.FS.readFile('${folder}/.git/config', { encoding: 'utf8' }).includes('ghu_')`), false);
			});
			// Not for another site.
			for (const [path, status] of [['github/ada/Private.git/info/refs?service=git-upload-pack', 403], ['github/app', 403], ['open/ada/Private', 200]])
				expect((await fetch(address + path)).status, status, path);
			const own = { headers: { 'Sec-Fetch-Site': 'same-origin' } };
			for (const [path, status] of [['github/ada/Private.git/info/refs?service=git-upload-pack', 401], ['github/ada/Public.git/info/refs?service=git-upload-pack', 401], ['github/ada/../x.git/info/refs?service=git-upload-pack', 404], ['github/ada/Private.git/config', 404], ['github/login/oauth', 404]])
				expect((await fetch(address + path, own)).status, status, path);
		} finally {
			address = files;
			gitHub.hidden.clear();
			worker.stop();
		}
	},

	async 'shows the GitHub account and opens one of its repositories'() {
		gitHub.commit('ada/Mine', { 'Mine.csproj': projectFile(), 'Program.cs': 'int mine = 1;\n' });
		gitHub.hidden.add('ada/Mine');
		gitHub.repositories = [['ada/Mine', true], ['analytical/Engine', false]];
		const folder = '/home/repos/ada/Mine', files = address;
		const worker = await startWorker({ FILES: files, GITHUB: gitHub.address, GITHUB_API: gitHub.address + '/api/', ...app });
		address = worker.address;
		const account = () => browser.action('od.github.account'), shown = () => browser.action('od.github.dialog').catch(() => ({ success: false }));
		try {
			await withPageScript(speaks('en'), async () => {
				await start();
				expect((await account()).login, null);
				// The button in the corner says first what a sign-in is good for. The add-in adds it shortly after the workbench is shown: until then
				// a click reaches only the row's border. The first click that reaches the button has to work.
				await until('the button', async () => {
					await browser.action('od.pointer-events', true);
					await browser.click(1250, 10);
					return (await browser.action('od.pointer-events', false)).events.some(hit => !hit.endsWith(' Border'));
				});
				await dialog('the comparison', window => window.title === 'Sign in to GitHub');
				await browser.press('Escape');
				await browser.action('od.github.open-dialog');
				await until('the comparison', async () => (await shown()).isComparing);
				// Without a click of the user the browser may refuse the window; then there is a button for it.
				await browser.action('od.github.sign-in');
				await until('the notice or the account', async () => (await account()).login === 'ada' || await browser.evaluate(`!!document.getElementById('sign-in-notice')`));
				if ((await account()).login !== 'ada')
					await browser.click(...await browser.evaluate(`(({ x, y, width, height }) => [x + width / 2, y + height / 2])(document.querySelector('#sign-in-notice button').getBoundingClientRect())`));
				await until('the account with its picture', async () => {
					const { login, name, hasPicture } = await account();
					return login === 'ada' && name === 'Ada Lovelace' && hasPicture;
				});
				await until('the repositories', async () => (await shown()).rows?.length === 2);
				expect((await shown()).rows.map(row => [row.name, row.isPrivate, row.isHere]).join(), 'ada/Mine,true,false,analytical/Engine,false,false');
				expect((await browser.action('od.github.dialog-choose', 'engine', '')).rows.length, 1);
				const chosen = await browser.action('od.github.dialog-choose', '', 'https://github.com/ada/Mine');
				expect([chosen.folder, chosen.branch, chosen.accept, chosen.canAccept].join(), `${folder},main,Clone,true`);
				await browser.action('od.github.dialog-accept');
				await until('the clone', () => exists(folder + '/Program.cs'), 60);
				await trust();
				await until('the project is open', async () => (await browser.action('od.solution.status')).path?.startsWith(folder), 60);
				expect((await shown()).success, false);

				await browser.action('od.github.open-dialog');
				await until('it is known to be there', async () => (await shown()).rows?.find(row => row.name === 'ada/Mine')?.isHere);
				await browser.action('od.github.sign-out');
				await until('no repositories', async () => (await shown()).rows?.length === 0);
				expect((await account()).login, null);
				await browser.press('Escape');
			});
		} finally {
			address = files;
			gitHub.hidden.clear();
			gitHub.repositories = [];
			worker.stop();
		}
	},

	async 'runs the commands of the Git menu'() {
		const folder = '/home/repos/ada/Menu', program = folder + '/Program.cs';
		gitHub.commit('ada/Menu', { '.gitignore': '.od\nobj\n*.sln\n', 'Menu.csproj': projectFile(), 'Program.cs': 'int first = 1;\n' }, 'The first text');
		await start({ path: 'open/ada/Menu' });
		await trust();
		await until('the project is open', async () => (await browser.action('od.solution.status')).path?.startsWith(folder), 60);
		await browser.evaluate(`getDotnetRuntime(0).Module.FS.writeFile('/home/.gitconfig', '[user]\\n\\tname = Ada\\n\\temail = ada@example.com\\n')`);
		await openProgram(program);
		await browser.action('od.file.replace-text', program, 'first', 'second');
		await browser.press('Ctrl+S');
		await overlayIs('File', 'Program.cs', 'Modified');
		const invoke = async command => {
			const answer = await browser.action('od.project-browser.invoke-context-menu', 'File', 'ICSharpCode.GitAddIn.' + command, 'Program.cs');
			expect(answer.started, true, JSON.stringify([answer, await browser.action('od.project-browser.context-menu', 'File', 'Program.cs').catch(e => e.message)]));
		};
		const shows = (what, action, test, ...values) => until(what, async () => {
			const state = await browser.action('od.git-workbench.' + action, ...values).catch(() => ({}));
			return !state.busy && test(state);
		});
		await invoke('GitDiffCommand');
		await shows('the difference', 'diff', state => state.rows?.some(row => row.includes('int first = 1; → int second = 1;')));
		// A part of a file goes through the standard input of git.
		const difference = await browser.action('od.git-workbench.diff');
		const applied = await browser.action('od.git-workbench.diff-apply', String(difference.rows.findIndex(row => row.includes(' → '))));
		expect(applied.success, true, JSON.stringify([applied, difference]));
		await shows('the staged change', 'changes', state => state.staged?.join() === 'M Program.cs' && state.unstaged.length === 0);
		await invoke('GitCommitCommand');
		await browser.action('od.git-workbench.commit', 'Another name');
		await shows('no changes', 'changes', state => state.staged?.length === 0 && state.unstaged.length === 0);
		await overlayIs('File', 'Program.cs', '');
		await invoke('GitLogCommand');
		await until('the log', async () => (await browser.action('od.output-text', 'Git').catch(() => null))?.text?.includes('The first text'));
		await invoke('ShowInGitWorkbenchCommand');
		await shows('the history', 'state', state => state.rows?.map(row => row.subject).join() === 'Another name,The first text' && !state.problem);
		// What git does in the terminal shows there, too.
		gitHub.commit('ada/Menu', { 'README.md': 'theirs\n' }, 'Theirs');
		await browser.action('od.show-pad', 'TerminalPad');
		await terminalShows('$');
		await browser.click(500, 640);
		await browser.type('git -C ' + folder + ' pull --rebase');
		await browser.press('Enter');
		await shows('the new history', 'state', state => state.rows?.map(row => row.subject).join() === 'Another name,Theirs,The first text');
	},

	async 'has git in the terminal'() {
		const folder = '/home/repos/ada/Shell';
		gitHub.commit('ada/Shell', { 'README.md': 'one\n', 'part/a.txt': 'a\n' });
		await start();
		await browser.action('od.show-pad', 'TerminalPad');
		await terminalShows('$');
		await browser.click(500, 640);
		const run = async (line, ...shows) => {
			await browser.type(line);
			await browser.press('Enter');
			for (const text of shows)
				await terminalShows(text);
		};
		await run('mkdir -p /home/repos/ada');
		await run('cd /home/repos/ada');
		await run('git clone https://github.com/ada/Shell', "Cloning into 'Shell'...");
		await until('the files are there', () => exists(folder + '/part/a.txt'));
		await run('cd Shell');
		await run('git config --global user.name Ada');
		await run('git config --global user.email ada@example.com');
		await run('echo two > part/b.txt');
		await run('git status -s', '?? part/b.txt');
		await run('git add .');
		await run('git commit -m "Two files"', '1 file changed, 1 insertion(+)');
		await run('git push', 'GitHub takes no changes for ada/Shell without a sign-in');
		expect(await browser.evaluate(`getDotnetRuntime(0).Module.FS.readFile('/home/.gitconfig', { encoding: 'utf8' }).includes('ada@example.com')`), true);
		gitHub.commit('ada/Shell', { 'README.md': 'theirs\n' }, 'Theirs');
		await run('git pull', 'Need to specify how to reconcile divergent branches');
		await run('git pull --no-rebase', "Merge made by the 'ort' strategy");
		expect(await readFile(folder + '/README.md'), 'theirs\n');
		gitHub.commit('ada/Whole', { '.gitmodules': '[submodule "Shell"]\n\tpath = Shell\n\turl = ../Shell\n', 'README.md': 'whole\n' });
		await run('cd ..');
		await run('git clone -q git@github.com:ada/Whole.git', '$');
		await until('the clone of an address for SSH', () => exists('/home/repos/ada/Whole/README.md'));
		await run('cd Whole');
		await run('git submodule add https://github.com/ada/Shell part', "Cloning into '/home/repos/ada/Whole/part'");
		await until('the submodule', () => exists('/home/repos/ada/Whole/part/part/a.txt'));
		await run('git clone https://example.com/a/b', 'https://example.com/a/b is not at https://github.com');
	},
};

async function start({ reset = true, path = '' } = {}) {
	if (reset) {
		await browser.open('about:blank'); // An open page would keep its files.
		await browser.call('Storage.clearDataForOrigin', { origin: new URL(address).origin, storageTypes: 'indexeddb,local_storage' });
	}
	await browser.open(`${address}${path}?test=1`);
	await started();
}

/** The page loads itself again. */
async function startsAgain(cause) {
	browser.lines.length = 0;
	await cause();
	await started();
}

async function endRuntime() {
	await browser.evaluate(`setTimeout(() => getDotnetRuntime(0).Module.abort('a test')); 0`);
}

const exists = path => browser.evaluate(`getDotnetRuntime(0).Module.FS.analyzePath(${JSON.stringify(path)}).exists`);

/** Runs one of OpenAvalon's templates, whose project is for the SDK's own .NET, and closes its tab. */
async function runTemplate(name, project) {
	await start();
	const template = `/ide/Templates/Bundled/OpenAvalon.${name}`, files = {};
	for (const file of await browser.evaluate(`(() => {
		const { FS } = getDotnetRuntime(0).Module;
		const list = folder => FS.readdir('${template}' + folder).filter(name => !name.startsWith('.')).flatMap(name =>
			FS.isDir(FS.stat('${template}' + folder + '/' + name).mode) ? list(folder + '/' + name) : [folder + '/' + name]);
		return list('');
	})()`))
		files[file.slice(1)] = await readFile(template + file);
	await dropFolder('Template', files);
	await openProject(`/folders/Template/${project}`);
	await browser.press('Ctrl+F5');
	const tab = await programTab();
	await sleep(3000); // For who watches.
	await tab.call('Page.close');
	await programEnds();
	await terminalShows('exited with code 0');
}

/** Clicks where a Windows Forms program says that something is; it counts in pixels of the screen. The rest is added in pixels of CSS. */
async function clicker(tab) {
	const scale = await tab.evaluate('devicePixelRatio');
	return ([x, y], right = 0, down = 0) => tab.click(x / scale + right, y / scale + down);
}

/** The tab of a WPF program that Ctrl+F5 has started, once its window is drawn. */
async function programTab() {
	await until('the sign of the program', () => browser.evaluate(`!!document.querySelector('#programs > div')`), 240);
	await sleep(4000);
	// The build took longer than a browser lets a key open a tab. A click of a script would not do either.
	const link = await browser.evaluate(`(({ x, y, width, height } = {}) => width && [x + width / 2, y + height / 2])(document.querySelector('#programs a')?.getBoundingClientRect())`);
	if (link)
		await browser.click(...link);
	const tab = await browser.tab('/program.html#');
	// The tab may have no page yet.
	await until('the window is drawn', () => tab.evaluate(`!!document.getElementById('status') && !document.getElementById('loading')`).catch(e => {
		if (!e.message.includes('execution context'))
			throw e;
	}), 120);
	expect(await tab.evaluate(`document.getElementById('status').textContent`), '');
	return tab;
}

const programEnds = () => until('the program has ended', () => browser.evaluate(`!document.querySelector('#programs > div')`));

/** A text file as it is on the page's disk, not in an editor. */
function readFile(path) {
	return browser.evaluate(`getDotnetRuntime(0).Module.FS.readFile(${JSON.stringify(path)}, { encoding: 'utf8' })`);
}

async function started() {
	await until('the workbench', () => {
		const failure = browser.lines.find(line => line.includes('start failed') || line.startsWith('[uncaught]'));
		if (failure)
			throw new Error(failure);
		return browser.lines.some(line => line.includes('workbench shown'));
	}, 90);
	await browser.action('od.window.title');
}

/** Saves another text in the sample program. */
async function changeQuestion() {
	await openProject();
	await openProgram();
	await browser.action('od.file.replace-text', program, 'Your name', 'Who are you');
	await browser.press('Ctrl+S');
	await until('the file is saved', async () => !(await browser.action('od.file.is-dirty', program)).isDirty);
}

/** In a later page. Fails when the text is not there. */
async function changeQuestionBack() {
	await openProject();
	await openProgram();
	await browser.action('od.file.replace-text', program, 'Who are you', 'Your name');
}

/** The dialog with the keyboard focus, once there is one that `accepts`. A machine without a graphics card takes seconds to show it. */
function dialog(what, accepts) {
	return until(what, async () => (await browser.action('od.windows')).windows.find(window => !window.isMain && window.focus && accepts(window)));
}

/** With the keyboard: the command and the file dialog. */
async function openFile(path, command = 'Ctrl+O') {
	await sleep(3000); // The Start Page takes the focus once.
	await browser.press(command);
	await dialog('the file dialog', window => window.focus === 'TextBox');
	await browser.type(path);
	await sleep(500);
	await browser.press('Enter');
}

/** With the keyboard: the command, the file dialog and, for a folder that is not trusted yet, the question. */
async function openProject(path = project) {
	const isOpen = async () => {
		const status = await browser.action('od.solution.status');
		return status.path?.startsWith(dirname(path) + '/') && !status.loading;
	};
	await openFile(path, 'Ctrl+Shift+O');
	const asks = window => !window.isMain && window.focus && window.title.includes('trust');
	await until('the question of trust, or the project', async () => (await browser.action('od.windows')).windows.some(asks) || await isOpen());
	if ((await browser.action('od.windows')).windows.some(asks)) {
		await browser.press('Tab'); // From Restricted Mode, the default, to Trust Folder.
		await browser.press('Enter');
	}
	await until('the project is open', isOpen);
}

/** Answers the question of trust. */
async function trust() {
	await dialog('the question of trust', window => window.title.includes('trust'));
	await browser.press('Tab');
	await browser.press('Enter');
}

/** The sign of Git beside a node of the Projects pad. */
async function overlayIs(kind, name, overlay) {
	let node;
	await until(`${name} is ${overlay}`, async () => (node = await browser.action('od.project-browser.node', kind, name)).overlay === overlay, 20)
		.catch(e => { throw new Error(`${e.message} ${JSON.stringify(node)}`); });
}

/** Not only its outline. */
const hasSdk = () => browser.evaluate(`getDotnetRuntime(0).Module.FS.analyzePath('/usr/local/share/dotnet/packs').exists && !document.getElementById('sdk-notice')`);

/** Neither errors nor warnings, once the project is loaded. */
async function hasNoDiagnostics(file) {
	let found;
	await until(`no diagnostics in ${file}`, async () => (found = await browser.action('od.diagnostics', file)).count === 0 && !found.error, 60)
		.catch(e => { throw new Error(`${e.message} ${JSON.stringify(found)}`); });
}

async function openProgram(file = program) {
	const { viewContentType } = await browser.action('od.open-file', file);
	if (!viewContentType)
		throw new Error('The program did not open.');
}

const projectFile = (items = '') => `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>${items}</ItemGroup>
</Project>
`;

const formsProject = '<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.227"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net10.0</TargetFramework><UseWindowsForms>true</UseWindowsForms></PropertyGroup></Project>';

/**
 * Makes a folder and drops it on the page. It is one of the browser's own (OPFS), as nothing can answer a headless browser's question
 * whether the page may write to a folder of the disk. The page gets the same kind of handle.
 */
async function dropFolder(name, files) {
	await browser.evaluate(`
		globalThis.folderOf = async name => (await navigator.storage.getDirectory()).getDirectoryHandle(name, { create: true });
		globalThis.writeInFolder = async (folder, name, text) => {
			const folders = name.split('/'), file = folders.pop();
			let place = await folderOf(folder);
			for (const below of folders)
				place = await place.getDirectoryHandle(below, { create: true });
			const writer = await (await place.getFileHandle(file, { create: true })).createWritable();
			await writer.write(text);
			await writer.close();
		};
		globalThis.listFolder = async name => (await Array.fromAsync((await folderOf(name)).keys())).sort();
		DataTransferItem.prototype.getAsFileSystemHandle = () => folderOf(${JSON.stringify(name)});
		0`);
	for (const [file, text] of Object.entries(files))
		await writeInFolder(name, file, text);
	for (const type of ['dragEnter', 'dragOver', 'drop'])
		await browser.call('Input.dispatchDragEvent', { type, x: 600, y: 300, data: { items: [], files: [here], dragOperationsMask: 1 } });
	await until('the page has the folder', () => browser.evaluate('document.getElementById("folder-dropped")?.innerText'));
	await browser.evaluate('document.querySelector("#folder-dropped button").click()');
}

const writeInFolder = (folder, name, text) => browser.evaluate(`writeInFolder(${[folder, name, text].map(value => JSON.stringify(value)).join(', ')})`);

const readInFolder = (folder, name) => browser.evaluate(
	`folderOf(${JSON.stringify(folder)}).then(folder => folder.getFileHandle(${JSON.stringify(name)})).then(handle => handle.getFile()).then(file => file.text())`);

function terminalShows(text, seconds = 30) {
	return until(`the terminal shows "${text}"`, async () => {
		const answer = await browser.action('od.terminal.text').catch(() => null); // None is open yet.
		return answer?.text.includes(text);
	}, seconds);
}

/** What the terminal shows, by a pattern. */
function terminalMatches(pattern) {
	return until(`the terminal shows ${pattern}`, async () => (await browser.action('od.terminal.text').catch(() => null))?.text.match(pattern));
}

function stopsAt(line) {
	return until(`the program stops at line ${line}`, async () => (await browser.action('od.debug.location')).currentLine === line);
}

function expect(actual, expected, details = '') {
	if (actual !== expected)
		throw new Error(`Expected ${JSON.stringify(expected)}, but got ${JSON.stringify(actual)} ${details}`);
}

/** Runs `script` in each page that opens during `work`, before the page's own scripts. */
async function withPageScript(script, work) {
	const { identifier } = await browser.call('Page.addScriptToEvaluateOnNewDocument', { source: script });
	try {
		await work();
	} finally {
		await browser.call('Page.removeScriptToEvaluateOnNewDocument', { identifier });
	}
}

/** OpenAvalon draws in a worker, which says when its device is lost. With this script the test can say it in the worker's place. */
const keepWorker = `globalThis.Worker = class extends Worker {
	constructor(url, options) {
		super(url, options);
		if (options?.name === 'ProGPU WebGPU dispatcher')
			globalThis.loseDevice = (how = 'lost') => {
				for (const data of [{ type: 'status', title: 'WebGPU device ' + how, detail: 'said by the test', isError: true }, ...(how === 'lost' ? [{ type: 'device-lost' }] : [])])
					this.dispatchEvent(new MessageEvent('message', { data }));
			};
	}
};`;

/** The worker of drawing-check.js says `answer`, or nothing when that is null. */
const answerOfTheCheck = answer => `globalThis.Worker = class extends Worker {
	constructor(url, options) {
		super(options?.name === 'drawing check' ? URL.createObjectURL(new Blob([${answer} === null ? '' : 'postMessage(${answer})'], { type: 'text/javascript' })) : url, options);
	}
};`;

const speaks = language => `Object.defineProperty(navigator, 'languages', { value: ['${language}'] });`;

/** The start screen, `state` is its class: 'slow' or 'failed'. */
const startSays = (state, part, seconds = 15) => until(`the start says "${part}"`,
	() => browser.evaluate(`document.querySelector('#loading.${state}')?.textContent.includes(${JSON.stringify(part)})`), seconds);
const countTries = () => browser.lines.filter(line => line.includes('one new try')).length;
const tryAgain = () => browser.evaluate(`document.querySelector('#loading button').click()`);

/** The patterns that block a file of the site, or the parts that split-site.ps1 made of it. */
function addressesOf(file) {
	const version = readFileSync(join(site, 'index.html'), 'utf8').match(/<base href="\/(.*)">/)[1];
	const { parts } = JSON.parse(readFileSync(join(site, version, 'parts.js'), 'utf8').match(/^const parts = (\{[^]*?^\}|\{.*\});$/m)[1].replace(/\/\*.*\*\//, ''))[file] ?? { parts: [file] };
	return parts.map(part => '*/' + part);
}

async function serve(folder) {
	const server = spawn('pwsh', ['-NoProfile', '-NonInteractive', '-File', join(here, '../serve.ps1'), '-Port', '0', '-Site', folder], { stdio: ['ignore', 'pipe', 'inherit'], env: { ...process.env, GITHUB: gitHub.address } });
	const address = await new Promise((done, fail) => {
		server.stdout.once('data', text => done(String(text).trim()));
		server.once('error', fail);
		server.once('exit', () => fail(new Error('The server ended.')));
	});
	return { server, address };
}

mkdirSync(results, { recursive: true });
const wanted = process.argv.slice(2);
let server;
gitHub = await startGitHub();
({ server, address } = await serve(site));
let failures = 0, hasStarted = false;
try {
	for (const [name, test] of Object.entries(tests)) {
		if (wanted.length > 0 && !wanted.some(part => name.includes(part)))
			continue;
		const began = Date.now();
		let failure = null;
		browser = null;
		try {
			browser = await Browser.start();
			hasStarted = true;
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
			if (!hasStarted) {
				console.log('The other tests are not run, as the browser does not start.');
				break;
			}
		}
	}
} finally {
	server.kill();
	gitHub.stop();
}
process.exitCode = failures;
