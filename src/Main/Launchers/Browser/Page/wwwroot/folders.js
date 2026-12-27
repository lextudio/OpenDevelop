// Real folders of the computer (File System Access API) as /folders/<name>. A folder is read into the page's file system; after that,
// changes go both ways. The files are the user's own: nothing on the disk is replaced or deleted in a state that this page has not seen.
import { deleteFile, find, fs, isPlain, nameOf, parentOf, stampOf, walk, writeFile } from './filesystem.js';
import { hideNotice, showNotice } from './notices.js';

const Root = '/folders';
const ignoredNames = new Set(['.git', '.od', '.vs', '.idea', 'node_modules', '.DS_Store']);
const MaximumFileSize = 100 * 1024 * 1024, MaximumTotalSize = 1024 * 1024 * 1024, MaximumFiles = 20000;
/** More deletions at once than this need the user's yes. */
const DeletionsWithoutQuestion = 10;
/** WatcherChangeTypes, for FolderWatchers.cs. */
const Created = 1, Deleted = 2, Changed = 4;

/**
 * An open folder: { name, path, handle, known, isObserved, lastLook, lookTime, hasFailed, askedDeletions, mayDelete }.
 * `known` holds what the page and the disk last agreed on: path -> { stamp: of the page's file, mark: of the disk's }.
 */
const mounts = [];
/** Files that changed on both sides: path -> mount. They stay as they are until the user decides. */
const conflicts = new Map();
let shownConflicts = '';
/** Read before .NET starts, with their files. */
const waiting = [];
/** Gives the object store of the opened folders; null where the browser keeps nothing. */
let openStore = null;
let reportChanges = null;
let isBusy = false, isLookWanted = false;

const log = text => console.log('[folders] ' + text);
const markOf = file => `${file.lastModified} ${file.size}`;
const isProject = name => /\.\w+proj$/.test(name);
const isOutput = name => name === 'bin' || name === 'obj';
const isEqual = (a, b) => a.length === b.length && a.every((value, i) => value === b[i]);
const readBytes = async file => new Uint8Array(await file.arrayBuffer());
const resultOf = request => new Promise((resolve, reject) => {
	request.onsuccess = () => resolve(request.result);
	request.onerror = () => reject(request.error);
});

function showProblem(name, error) {
	console.error(`[folders] ${name}: ${error.stack ?? error}`);
	const reason = error.name === 'NotFoundError' ? 'the folder cannot be reached. Changes stay in the browser until it is back.' : error.message ?? error;
	showNotice('folder-problem', `${name}: ${reason}`, ['Close']);
}

// ---- Which files belong to the disk

/** The others are kept in the browser (files.js): bin and obj of a project, as those of another machine name its paths, and ignored names. */
function owns(path) {
	const mount = mounts.find(candidate => path.startsWith(candidate.path + '/'));
	if (!mount)
		return false;
	let folder = mount.path;
	for (const name of path.slice(folder.length + 1).split('/')) {
		if (ignoredNames.has(name) || isOutput(name) && Object.keys(find(folder)?.contents ?? {}).some(isProject))
			return false;
		folder += '/' + name;
	}
	return true;
}

/** Every file below a folder of the disk: { path, handle }. */
async function listDisk(folder, path, result = []) {
	const entries = [];
	for await (const entry of folder.values()) {
		if (!ignoredNames.has(entry.name))
			entries.push(entry);
	}
	const hasProject = entries.some(entry => entry.kind === 'file' && isProject(entry.name));
	for (const entry of entries) {
		if (entry.kind === 'file')
			result.push({ path: `${path}/${entry.name}`, handle: entry });
	}
	if (result.length > MaximumFiles)
		throw new Error(`more than ${MaximumFiles} files. Choose a smaller folder.`);
	await Promise.all(entries
		.filter(entry => entry.kind === 'directory' && !(hasProject && isOutput(entry.name)))
		.map(entry => listDisk(entry, `${path}/${entry.name}`, result)));
	return result;
}

/** Looks at every file on the disk: { path, file, mark, bytes }. It reads those that needsBytes asks for, except very large ones (isTooLarge). */
async function scanDisk(mount, needsBytes, showProgress) {
	const all = await listDisk(mount.handle, mount.path);
	let next = 0, total = 0;
	async function work() {
		while (next < all.length) {
			const entry = all[next++];
			try {
				entry.file = await entry.handle.getFile();
			} catch (e) {
				if (e.name === 'NotFoundError')
					continue; // Gone since it was listed.
				throw e;
			}
			entry.mark = markOf(entry.file);
			entry.isTooLarge = entry.file.size > MaximumFileSize;
			if (!entry.isTooLarge && needsBytes(entry)) {
				total += entry.file.size;
				if (total > MaximumTotalSize)
					throw new Error('more than 1 GB of files. Choose a smaller folder.');
				entry.bytes = await readBytes(entry.file);
			}
			showProgress?.(next, all.length);
		}
	}
	await Promise.all(Array.from({ length: 128 }, work));
	return all.filter(entry => entry.file);
}

async function diskFolderOf(mount, path, create = false) {
	let folder = mount.handle;
	for (const name of path.slice(mount.path.length + 1).split('/').slice(0, -1))
		folder = await folder.getDirectoryHandle(name, { create });
	return folder;
}

/** The file on the disk as it is now, or null. */
async function findOnDisk(mount, path) {
	try {
		const handle = await (await diskFolderOf(mount, path)).getFileHandle(nameOf(path));
		return { handle, file: await handle.getFile() };
	} catch (e) {
		if (e.name === 'NotFoundError')
			return null;
		throw e;
	}
}

function takeFromDisk(mount, { path, file, mark, bytes }) {
	mount.known.set(path, { stamp: writeFile(path, bytes, file.lastModified), mark });
}

// ---- From the page to the disk

/** What the page changed and the disk does not have yet. */
function unwrittenOf(mount) {
	const changed = [], seen = new Set();
	if (!find(mount.path))
		return { changed, deleted: [] };
	walk((path, node) => {
		if (!owns(path))
			return;
		seen.add(path);
		if (mount.known.get(path)?.stamp !== stampOf(node) && !conflicts.has(path))
			changed.push(path);
	}, mount.path);
	return { changed, deleted: [...mount.known.keys()].filter(path => !seen.has(path) && !conflicts.has(path)) };
}

async function writeToDisk(mount) {
	const { changed, deleted } = unwrittenOf(mount);
	for (const path of changed)
		await writeFileToDisk(mount, path);
	if (deleted.length > DeletionsWithoutQuestion && !mount.mayDelete) {
		askAboutDeletions(mount, deleted);
		return;
	}
	if (mount.askedDeletions) {
		mount.askedDeletions = 0;
		hideNotice('folder-delete');
	}
	mount.mayDelete = false;
	for (const path of deleted)
		await deleteFromDisk(mount, path);
}

async function writeFileToDisk(mount, path) {
	const node = find(path);
	if (!node)
		return;
	const stamp = stampOf(node), bytes = fs().readFile(path);
	const onDisk = await findOnDisk(mount, path);
	if (onDisk && markOf(onDisk.file) !== mount.known.get(path)?.mark) {
		if (isEqual(await readBytes(onDisk.file), bytes))
			mount.known.set(path, { stamp, mark: markOf(onDisk.file) });
		else
			conflicts.set(path, mount);
		return;
	}
	const handle = onDisk?.handle ?? await (await diskFolderOf(mount, path, true)).getFileHandle(nameOf(path), { create: true });
	const writer = await handle.createWritable(); // A file beside it, which takes its place when it is closed.
	try {
		await writer.write(bytes);
		await writer.close();
	} catch (e) {
		await writer.abort().catch(() => { });
		throw e;
	}
	mount.known.set(path, { stamp, mark: markOf(await handle.getFile()) });
	log('wrote ' + path);
}

async function deleteFromDisk(mount, path) {
	if (find(path))
		return; // It is back.
	const onDisk = await findOnDisk(mount, path);
	const { mark } = mount.known.get(path);
	mount.known.delete(path);
	if (!onDisk || markOf(onDisk.file) !== mark)
		return; // Changed outside: the next look brings it back.
	await (await diskFolderOf(mount, path)).removeEntry(nameOf(path));
	log('deleted ' + path);
	// Also the folders that are gone here. Without `recursive` the browser removes only empty ones.
	for (let folder = parentOf(path); folder !== mount.path && !find(folder); folder = parentOf(folder)) {
		try {
			await (await diskFolderOf(mount, folder)).removeEntry(nameOf(folder));
		} catch {
			break;
		}
	}
}

function askAboutDeletions(mount, deleted) {
	if (mount.askedDeletions === deleted.length)
		return;
	mount.askedDeletions = deleted.length;
	showNotice('folder-delete', `${deleted.length} files were deleted here. Delete them in ${mount.name} on this computer too?`,
		['Delete', () => {
			mount.askedDeletions = 0;
			mount.mayDelete = true;
		}],
		['Bring them back', () => {
			mount.askedDeletions = 0;
			for (const path of deleted) {
				if (!find(path))
					mount.known.delete(path); // The next look takes it for a new file.
			}
		}]);
}

// ---- From the disk to the page

async function readFromDisk(mount) {
	const isNews = entry => mount.known.get(entry.path)?.mark !== entry.mark && !conflicts.has(entry.path);
	const entries = await scanDisk(mount, isNews), changes = [];
	for (const entry of entries) {
		// Again, as the page went on while the disk was read.
		if (!entry.bytes || !isNews(entry))
			continue;
		const known = mount.known.get(entry.path), node = find(entry.path);
		if (known && !node)
			continue; // Deleted here just now: writeToDisk decides.
		if (node && isEqual(fs().readFile(entry.path), entry.bytes))
			mount.known.set(entry.path, { stamp: stampOf(node), mark: entry.mark });
		else if (node && stampOf(node) !== known?.stamp)
			conflicts.set(entry.path, mount);
		else {
			takeFromDisk(mount, entry);
			changes.push([node ? Changed : Created, entry.path]);
		}
	}
	const onDisk = new Set(entries.map(entry => entry.path));
	for (const [path, { stamp }] of [...mount.known]) {
		if (onDisk.has(path) || conflicts.has(path))
			continue;
		mount.known.delete(path);
		const node = find(path);
		if (node && stampOf(node) === stamp) { // One that was changed here is written again.
			deleteFile(path);
			changes.push([Deleted, path]);
		}
	}
	if (changes.length > 0) {
		log(`${changes.length} changes from ${mount.name}`);
		reportChanges?.(changes.map(change => change.join('\t')).join('\n'));
	}
}

// ---- Conflicts

function askAboutConflicts() {
	const paths = [...conflicts.keys()], text = paths.join('\n');
	if (text === shownConflicts)
		return;
	shownConflicts = text;
	if (paths.length === 0) {
		hideNotice('folder-conflict');
		return;
	}
	const names = paths.slice(0, 3).map(path => path.slice(Root.length + 1)).join(', ') + (paths.length > 3 ? ` and ${paths.length - 3} more` : '');
	showNotice('folder-conflict', `Changed here and outside: ${names}. The file on the disk was left alone.`,
		['Keep mine', () => settleConflicts(paths, true)],
		['Take the one on the disk', () => settleConflicts(paths, false)]);
}

async function settleConflicts(paths, keepsMine) {
	shownConflicts = '';
	for (const path of paths) {
		const mount = conflicts.get(path);
		if (!mount)
			continue;
		try {
			const onDisk = await findOnDisk(mount, path);
			if (!onDisk) {
				mount.known.delete(path);
			} else if (keepsMine) {
				mount.known.set(path, { stamp: '', mark: markOf(onDisk.file) }); // The next round writes it.
			} else {
				takeFromDisk(mount, { path, file: onDisk.file, mark: markOf(onDisk.file), bytes: await readBytes(onDisk.file) });
				reportChanges?.(`${Changed}\t${path}`);
			}
			conflicts.delete(path);
		} catch (e) {
			showProblem(mount.name, e); // It stays a conflict, and the question comes again.
		}
	}
}

// ---- Rounds

/** Every half second: writes at once, but looks at the whole disk only now and then. */
async function synchronize() {
	if (isBusy || mounts.length === 0)
		return;
	isBusy = true;
	const isLookWantedNow = isLookWanted;
	isLookWanted = false;
	for (const mount of mounts) {
		try {
			await writeToDisk(mount);
			// Where the browser reports changes, a look is only a precaution.
			const pause = mount.isObserved ? 60000 : Math.min(15000, Math.max(5000, mount.lookTime * 20));
			if (isLookWantedNow || performance.now() - mount.lastLook > pause) {
				const start = performance.now();
				await readFromDisk(mount);
				mount.lastLook = performance.now();
				mount.lookTime = mount.lastLook - start;
			}
			if (mount.hasFailed) {
				mount.hasFailed = false;
				hideNotice('folder-problem');
			}
		} catch (e) {
			// The disk is away, or the permission. Nothing is taken for deleted.
			if (!mount.hasFailed)
				showProblem(mount.name, e);
			mount.hasFailed = true;
		}
	}
	askAboutConflicts();
	isBusy = false;
}

setInterval(synchronize, 500);
const lookSoon = () => { isLookWanted = true; };
addEventListener('focus', lookSoon);
document.addEventListener('visibilitychange', lookSoon);

async function observe(mount) {
	if (!('FileSystemObserver' in window))
		return;
	// .crswap is the file that createWritable uses.
	const isUninteresting = name => ignoredNames.has(name) || isOutput(name) || name.endsWith('.crswap');
	try {
		const observer = new FileSystemObserver(records => {
			if (records.some(record => !record.relativePathComponents.some(isUninteresting)))
				lookSoon();
		});
		await observer.observe(mount.handle, { recursive: true });
		mount.isObserved = true;
	} catch (e) {
		log(`${mount.name} is not observed: ${e.message}`);
	}
}

// ---- Opening

async function readFolder(handle, name) {
	const mount = { name, path: `${Root}/${name}`, handle, known: new Map(), isObserved: false, lastLook: performance.now(), lookTime: 0, hasFailed: false, askedDeletions: 0, mayDelete: false };
	let shownAt = 0;
	showNotice('folder-reading', `Reading ${name}…`);
	try {
		const entries = await scanDisk(mount, () => true, (count, all) => {
			if (performance.now() - shownAt < 200)
				return;
			shownAt = performance.now();
			showNotice('folder-reading', `Reading ${name}: ${count} of ${all} files`);
		});
		return { mount, entries };
	} finally {
		hideNotice('folder-reading');
	}
}

function addMount({ mount, entries }) {
	fs().mkdirTree(mount.path);
	for (const entry of entries) {
		if (entry.bytes)
			takeFromDisk(mount, entry);
	}
	const large = entries.filter(entry => entry.isTooLarge).length;
	if (large > 0)
		showNotice('folder-large', `${mount.name}: ${large} ${large > 1 ? 'files' : 'file'} larger than 100 MB left out.`, ['Close']);
	log(`${mount.name}: ${entries.length} files`);
	mounts.push(mount);
	observe(mount);
}

/** The folder's path in the page, or null when the user does not allow it. */
async function open(handle) {
	for (const mount of mounts) {
		if (await mount.handle.isSameEntry(handle))
			return mount.path;
	}
	if (await handle.requestPermission({ mode: 'readwrite' }) !== 'granted')
		return null;
	const name = await nameFor(handle);
	const folder = await readFolder(handle, name);
	addMount(folder);
	if (openStore)
		await resultOf(openStore('readwrite').put({ name, handle }, name));
	return folder.mount.path;
}

/** The name of an earlier visit, so that recent projects stay valid, or a free one. */
async function nameFor(handle) {
	const rows = openStore ? await resultOf(openStore('readonly').getAll()) : [];
	for (const row of rows) {
		if (await row.handle.isSameEntry(handle))
			return row.name;
	}
	const used = new Set([...rows, ...mounts].map(({ name }) => name));
	let name = handle.name;
	for (let number = 2; used.has(name); number++)
		name = `${handle.name}-${number}`;
	return name;
}

/** The browser may want a click for each folder of the last visit. */
function askToOpenAgain(name, handle) {
	return new Promise(resolve => showNotice('folder-again', `Open the folder ${name} of this computer again?`,
		['Open', () => handle.requestPermission({ mode: 'readwrite' }).then(resolve, () => resolve('denied'))],
		['Not now', () => resolve('denied')],
		['Forget it', async () => {
			await resultOf(openStore('readwrite').delete(name));
			resolve('denied');
		}]));
}

/** Before .NET starts, so that recent projects are there. */
async function load(store) {
	openStore = store;
	for (const { name, handle } of await resultOf(openStore('readonly').getAll())) {
		if (name.includes('/') || !isPlain(`${Root}/${name}`))
			continue; // Not from this page: a program can write there, and must not get its files into the IDE.
		try {
			let permission = await handle.queryPermission({ mode: 'readwrite' });
			if (permission !== 'granted')
				permission = await askToOpenAgain(name, handle);
			if (permission === 'granted')
				waiting.push(await readFolder(handle, name));
		} catch (e) {
			showProblem(name, e);
		}
	}
}

// A folder dropped on the page.
const hasFiles = e => [...e.dataTransfer?.items ?? []].some(item => item.kind === 'file');
addEventListener('dragover', e => {
	if (!hasFiles(e))
		return;
	e.preventDefault();
	e.stopImmediatePropagation();
}, true);
addEventListener('drop', async e => {
	if (!hasFiles(e))
		return;
	e.preventDefault();
	e.stopImmediatePropagation();
	const handles = await Promise.all([...e.dataTransfer.items].filter(item => item.kind === 'file').map(item => item.getAsFileSystemHandle()));
	for (const handle of handles.filter(candidate => candidate?.kind === 'directory')) {
		try {
			const path = await open(handle);
			if (path)
				showNotice('folder-dropped', `${handle.name} is open as ${path}. File > Open finds it there.`, ['OK']);
		} catch (error) {
			showProblem(handle.name, error);
		}
	}
}, true);

export const folders = {
	owns,
	load,
	restore() {
		for (const folder of waiting.splice(0))
			addMount(folder);
	},
	/** Whether something is not on the disk yet. */
	hasUnwritten: () => conflicts.size > 0 || mounts.some(mount => {
		const { changed, deleted } = unwrittenOf(mount);
		return changed.length + deleted.length > 0;
	}),
	/** For PageEvents.cs. */
	watch(receive) {
		reportChanges = receive;
	},
	/** What something else than the IDE has changed in the page: pairs of a WatcherChangeTypes and a path. */
	report(changes) {
		if (changes.length > 0)
			reportChanges?.(changes.map(change => change.join('\t')).join('\n'));
	},
	/** The path in the page of a file on the disk, or null when it is in none of the folders. */
	async find(handle) {
		for (const mount of mounts) {
			const names = await mount.handle.resolve(handle);
			const path = names && [mount.path, ...names].join('/');
			if (path && find(path))
				return path;
		}
		return null;
	},
	available: () => 'showDirectoryPicker' in window,
	/** Needs a click. The folder's path in the page, or null. */
	async pick() {
		try {
			return await open(await showDirectoryPicker({ mode: 'readwrite', id: 'opendevelop' }));
		} catch (e) {
			if (e.name !== 'AbortError')
				showProblem('The folder was not opened', e);
			return null;
		}
	},
};
