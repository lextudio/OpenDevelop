// The page and each build worker have a file system of their own. `known` (path -> stamp) is what the other side has; only changes go across,
// as [path, bytes or null, time].
import { deleteFile, find, fs, isPlain, modified, stampOf, walk, writeFile } from './filesystem.js';

/** Whether a path is one of these files or in one of these folders. */
export const within = roots => path => isPlain(path) && roots.some(root => path === root || path.startsWith(root + '/'));

/** Notes every file there is as known. */
export function remember(known, isWanted = () => true) {
	walk((path, node) => {
		if (isWanted(path))
			known.set(path, stampOf(node));
	});
}

/** Gives what changed since, and brings `known` up to date. */
export function takeChanges(known, isWanted = () => true) {
	const changes = [], seen = new Set();
	walk((path, node) => {
		if (!isWanted(path))
			return;
		seen.add(path);
		const stamp = stampOf(node);
		if (known.get(path) === stamp)
			return;
		known.set(path, stamp);
		changes.push([path, fs().readFile(path), modified(node)]);
	});
	for (const path of [...known.keys()]) {
		if (!seen.has(path)) {
			known.delete(path);
			changes.push([path, null]);
		}
	}
	return changes;
}

/** The same for some files only. */
export function takeNamed(paths, known) {
	const changes = [];
	for (const path of paths) {
		const node = find(path);
		if (!node) {
			if (known.delete(path))
				changes.push([path, null]);
			continue;
		}
		const stamp = stampOf(node);
		if (known.get(path) === stamp)
			continue;
		known.set(path, stamp);
		changes.push([path, fs().readFile(path), modified(node)]);
	}
	return changes;
}

/** Gives the paths that are not wanted: this side keeps them as they are. */
export function applyChanges(changes, known, isWanted = () => true) {
	const refused = [];
	for (const [path, bytes, time] of changes) {
		if (!isWanted(path)) {
			known.delete(path); // The other side has something else now.
			refused.push(path);
		} else if (bytes) {
			known.set(path, writeFile(path, bytes, time));
		} else {
			deleteFile(path);
			known.delete(path);
		}
	}
	return refused;
}
