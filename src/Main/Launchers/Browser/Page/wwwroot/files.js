// Keeps the page's files in the browser's storage (IndexedDB): what differs from the archives, deletions too. Read before .NET starts,
// written once a second.
import { deleteFile, fs, modified, stampOf, walk, writeFile } from './filesystem.js';
import { hideNotice, showNotice } from './notices.js';
import { folders } from './folders.js';
import { version } from './version.js';

const FileStore = 'files', FolderStore = 'folders', NoticeId = 'files-notice', VersionKey = 'opendevelop-version';
const isTemporary = path => /^\/(tmp|dev|proc)\/|^\/home\/\.local\//.test(path);
/** The IDE and the SDK. A change there belongs to one version of the site; the samples are the user's. */
const isOfVersion = path => /^\/(usr|ide(?!\/samples))\//.test(path);
const isKeptHere = path => !isTemporary(path) && !folders.owns(path);

let database = null;
/** False in a second page and where the browser allows no storage. */
let canSave = false;
let isStorageMissing = false;
/** [path, { bytes, time } or null for a deleted file], from the last visit. */
let stored = [];
/** path -> stamp: as the archives have it, and as it is in the storage. */
let shipped = null;
const saved = new Map();
let isSaving = false, hasFailed = false;
let hasUnsavedFiles = null, saveSettings = null;

const resultOf = request => new Promise((resolve, reject) => {
	request.onsuccess = () => resolve(request.result);
	request.onerror = () => reject(request.error);
});

/** One page writes. After a reload the old page may need a moment to let go. */
const becomeWriter = () => new Promise(resolve => {
	navigator.locks.request('opendevelop-files', { signal: AbortSignal.timeout(2000) }, () => {
		resolve(true);
		return new Promise(() => { }); // Held until the page closes.
	}).catch(() => resolve(false));
});

async function openDatabase() {
	const request = indexedDB.open('opendevelop', 2);
	request.onupgradeneeded = () => {
		for (const name of [FileStore, FolderStore]) {
			if (!request.result.objectStoreNames.contains(name))
				request.result.createObjectStore(name);
		}
	};
	return await resultOf(request);
}

/** Before .NET starts. */
async function load({ discard }) {
	try {
		canSave = await becomeWriter();
		database = await openDatabase();
		if (canSave && discard) {
			for (const name of [FileStore, FolderStore])
				await resultOf(database.transaction(name, 'readwrite').objectStore(name).clear());
		}
		const store = database.transaction(FileStore).objectStore(FileStore);
		const reading = Promise.all([resultOf(store.getAllKeys()), resultOf(store.getAll())]);
		await folders.load(mode => database.transaction(FolderStore, mode).objectStore(FolderStore));
		const [paths, contents] = await reading;
		stored = paths.map((path, i) => [path, contents[i]]);
		if (localStorage.getItem(VersionKey) !== version)
			await forgetOldVersion();
		if (canSave)
			navigator.storage?.persist?.(); // Asks the browser not to drop them when the disk is full.
	} catch (e) {
		canSave = false;
		isStorageMissing = true;
		console.error('[files] not kept: ' + e);
	}
}

/** The site has another version than on the last visit. Its own files replace what was changed in the old ones. */
async function forgetOldVersion() {
	const old = stored.filter(([path]) => isOfVersion(path));
	stored = stored.filter(([path]) => !isOfVersion(path));
	if (!canSave)
		return; // The tab that saves may still have the old version.
	try {
		const transaction = database.transaction(FileStore, 'readwrite');
		for (const [path] of old)
			transaction.objectStore(FileStore).delete(path);
		await new Promise((resolve, reject) => {
			transaction.oncomplete = resolve;
			transaction.onabort = () => reject(transaction.error);
		});
		localStorage.setItem(VersionKey, version);
		console.log(`[files] ${version}, ${old.length} files of the last version dropped`);
	} catch (e) {
		console.error('[files] the last version is dropped with the next visit: ' + e); // This page has its own files all the same.
	}
}

/** After the archives are unpacked. */
function restore() {
	shipped = new Map();
	walk((path, node) => shipped.set(path, stampOf(node)));
	for (const [path, stamp] of shipped)
		saved.set(path, stamp);
	for (const [path, file] of stored) {
		if (file) {
			saved.set(path, writeFile(path, file.bytes, file.time));
		} else {
			deleteFile(path);
			saved.delete(path);
		}
	}
	console.log(`[files] ${stored.length} files from the last visit`);
	stored = [];
	folders.restore();
	if (!canSave) {
		showNotice(NoticeId, isStorageMissing
			? 'The browser does not let this page keep files: changes are lost when it closes.'
			: 'OpenDevelop is open in another tab: changes made here are not kept.');
		return;
	}
	setInterval(save, 1000);
	setInterval(() => saveSettings?.(false), 30000);
	document.addEventListener('visibilitychange', () => {
		if (document.hidden)
			saveAll();
	});
	addEventListener('pagehide', save);
}

function save() {
	if (isSaving)
		return;
	const changes = [], seen = new Set();
	walk((path, node) => {
		if (!isKeptHere(path))
			return;
		seen.add(path);
		const stamp = stampOf(node);
		if (saved.get(path) !== stamp)
			changes.push({ path, stamp, file: { bytes: fs().readFile(path), time: modified(node) } });
	});
	for (const path of saved.keys()) {
		if (!seen.has(path) && isKeptHere(path))
			changes.push({ path, stamp: null, file: null });
	}
	if (changes.length === 0)
		return;

	isSaving = true;
	let transaction;
	try {
		transaction = database.transaction(FileStore, 'readwrite');
		const store = transaction.objectStore(FileStore);
		for (const { path, file } of changes) {
			if (file || shipped.has(path))
				store.put(file, path);
			else
				store.delete(path);
		}
	} catch (e) {
		transaction?.abort();
		showFailure(e);
		return;
	}
	transaction.oncomplete = () => {
		isSaving = false;
		if (hasFailed) {
			hasFailed = false;
			hideNotice(NoticeId);
		}
		for (const { path, stamp } of changes) {
			if (stamp)
				saved.set(path, stamp);
			else
				saved.delete(path);
		}
	};
	transaction.onabort = () => showFailure(transaction.error);
	transaction.commit();
}

/** The next second tries again. */
function showFailure(error) {
	isSaving = false;
	hasFailed = true;
	console.error('[files] ' + error);
	showNotice(NoticeId, 'The files could not be saved in the browser: ' + (error?.name === 'QuotaExceededError' ? 'its storage is full.' : error));
}

function saveAll() {
	saveSettings?.(true);
	save();
}

// The browser asks before it leaves text that was typed into an editor and not saved.
addEventListener('beforeunload', e => {
	if (canSave)
		saveAll();
	if (hasUnsavedFiles?.() || folders.hasUnwritten())
		e.preventDefault();
});

export const files = {
	load,
	restore,
	/** For PageEvents.cs. */
	watch(askUnsaved, writeSettings) {
		hasUnsavedFiles = askUnsaved;
		saveSettings = writeSettings;
	},
	/** .NET cannot be asked any more. Saves what it has written; false if this page keeps no files. */
	runtimeEnded() {
		hasUnsavedFiles = saveSettings = null;
		if (canSave && shipped)
			save();
		return canSave && !hasFailed;
	},
};
