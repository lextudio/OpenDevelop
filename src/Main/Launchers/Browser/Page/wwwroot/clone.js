// The address /open/<owner>/<repository> copies that repository from GitHub into the page while the IDE loads, and OpenRepository.cs opens it
// there. A branch may follow, also as at GitHub: /open/<owner>/<repository>/tree/<branch>. A copy that is there already stays as it is.
import { files } from './files.js';
import { find } from './filesystem.js';
import { runGit } from './git.js';
import { showNotice } from './notices.js';
import { texts } from './start-texts.js';

const address = /^\/open\/(?!\.{1,2}\/)([\w.-]+)\/(?!\.{1,2}(?:\/|$))([\w.-]+?)(?:\.git)?(?:\/(?:tree\/)?(.+?))?\/?$/;
/** What git says while it does something, and how much of the bar that takes for the main repository and for a submodule. */
const phases = { 'Receiving objects': ['receive', 0, 0.7], 'Resolving deltas': ['resolve', 0.7, 0.15], 'Updating files': ['files', 0.85, 0.15] };
const progress = /^(Receiving objects|Resolving deltas|Updating files): +\d+% \((\d+)\/(\d+)\)(?:, ([\d.]+ \w+))?/;

const [, owner, name, branch] = location.pathname.match(address) ?? [];
/** The folder of the copy; empty when there is nothing to open. */
let folder = Promise.resolve('');

function add(parent, kind, text = '') {
	const element = document.createElement(kind);
	element.textContent = text;
	parent.append(element);
	return element;
}

/** Gives false when the user has had enough. */
async function copy(place) {
	const box = add(document.body, 'div');
	box.id = 'clone';
	add(box, 'b', texts.clone.title(`${owner}/${name}`));
	const line = add(box, 'p', texts.clone.connecting), bar = add(box, 'progress'), buttons = add(box, 'div');
	bar.value = 0;
	const cancelled = Promise.withResolvers();
	add(buttons, 'button', texts.clone.cancel).onclick = () => cancelled.resolve(null);
	let said = '', what = name, rest = '';
	function show(text) {
		const lines = (rest + text).split(/[\r\n]/);
		rest = lines.pop();
		for (const one of lines) {
			what = one.match(/^Cloning into '(?:.*\/)?(.+)'\.\.\.$/)?.[1] ?? what;
			const [, title, done, total, size] = one.match(progress) ?? [];
			if (!title)
				continue;
			const [phase, from, share] = phases[title];
			bar.value = from + share * done / Math.max(total, 1);
			line.textContent = `${what}: ${texts.clone[phase]} ${done} / ${total}${size ? ` · ${size}` : ''}`;
		}
	}
	const run = runGit({
		folder: `/home/repos/${owner}`, isNew: true,
		args: ['clone', '--progress', '--recurse-submodules', ...(branch ? ['-b', decodeURIComponent(branch)] : []), '--', `https://github.com/${owner}/${name}`, name],
		write(_, text) {
			said += text;
			show(text);
		},
	});
	const code = await Promise.race([run.exitCode, cancelled.promise]);
	const errors = said.split(/[\r\n]+/).filter(text => /^(error|fatal):/.test(text)).map(text => text.replace(/^\w+: /, ''));
	const isThere = code !== null && !!find(place + '/.git');
	if (isThere || code === null) {
		if (code === null)
			run.kill();
		box.remove();
		if (errors.length > 0)
			showNotice('clone-notice', errors.join('\n'), ['Close']); // A submodule. The rest is there.
		return isThere;
	}
	console.error('[git] ' + said);
	box.className = 'failed';
	box.firstChild.textContent = texts.clone.failed(`${owner}/${name}`);
	line.textContent = errors[0] ?? said;
	bar.remove();
	buttons.replaceChildren();
	const isAgain = await new Promise(answer => {
		add(buttons, 'button', texts.again).onclick = () => answer(true);
		add(buttons, 'button', texts.clone.close).onclick = () => answer(false);
	});
	box.remove();
	return isAgain && copy(place);
}

export const clone = {
	/** Once the page knows which files it keeps. */
	begin() {
		if (!owner)
			return;
		const place = `/home/repos/${owner}/${name}`;
		folder = files.holds(place) ? Promise.resolve(place) : copy(place).then(isThere => isThere ? place : '');
	},
	/** For OpenRepository.cs. */
	folder: () => folder,
};
