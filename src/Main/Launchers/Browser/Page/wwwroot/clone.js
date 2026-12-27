// The address /open/<owner>/<repository> copies that repository from GitHub into the page while the IDE loads, and OpenRepository.cs opens it
// there. A branch may follow, also as at GitHub: /open/<owner>/<repository>/tree/<branch>. A copy that is there already stays as it is.
import { files } from './files.js';
import { runGit } from './git.js';
import { showNotice } from './notices.js';
import { texts } from './start-texts.js';

const address = /^\/open\/(?!\.{1,2}\/)([\w.-]+)\/(?!\.{1,2}(?:\/|$))([\w.-]+?)(?:\.git)?(?:\/(?:tree\/)?(.+?))?\/?$/;
/** How much of the bar each phase of the main repository and of a submodule takes. */
const parts = { receive: [0, 0.7], resolve: [0.7, 0.15], files: [0.85, 0.15] };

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
	let said = '';
	const run = runGit({
		folder: `/home/repos/${owner}`, isNew: true,
		args: ['clone', '--recurse-submodules', ...(branch ? ['-b', decodeURIComponent(branch)] : []), '--', `https://github.com/${owner}/${name}`, name],
		write: (_, text) => said += text,
		showProgress({ name: what, phase, done, total, size }) {
			const [from, share] = parts[phase];
			bar.value = from + share * (total > 0 ? done / total : 0);
			const amount = phase === 'receive' ? ` · ${(size / 1048576).toFixed(1)} MB` : '';
			line.textContent = `${what}: ${texts.clone[phase]} ${done} / ${total}${amount}`;
		},
	});
	const code = await Promise.race([run.exitCode, cancelled.promise]);
	const errors = said.split('\n').filter(text => /^(error|fatal):/.test(text)).map(text => text.replace(/^\w+: /, ''));
	if (code === 0 || code === null) {
		if (code === null)
			run.kill();
		box.remove();
		if (errors.length > 0)
			showNotice('clone-notice', errors.join('\n'), ['Close']); // A submodule. The rest is there.
		return code === 0;
	}
	console.error('[git] ' + said);
	box.className = 'failed';
	box.firstChild.textContent = texts.clone.failed(`${owner}/${name}`);
	line.textContent = errors.at(-1) ?? said;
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
