// The page's file system, which is in memory (Emscripten's MEMFS).
export const SdkFolder = '/usr/local/share/dotnet';

/** Neither a build nor the browser's storage needs these. */
const skipped = new Set(['/dev', '/proc', SdkFolder, '/tmp/NuGetScratch']);

export const fs = () => globalThis.getDotnetRuntime(0).Module.FS;
export const parentOf = path => path.slice(0, path.lastIndexOf('/'));
/** A full path without ".." and the like, which would lead somewhere else than it seems: for paths that others have written. */
export const isPlain = path => path.startsWith('/') && !/\/\.{0,2}(\/|$)/.test(path);
export const nameOf = path => path.slice(path.lastIndexOf('/') + 1);

export const modified = node => +(node.mtime ?? node.timestamp);
/** Changes with every write. */
export const stampOf = node => `${modified(node)} ${node.usedBytes}`;

/** The file or folder, or null. */
export function find(path) {
	try {
		return fs().lookupPath(path).node;
	} catch {
		return null;
	}
}

/** Calls visit(path, node) for every file. */
export function walk(visit, folder = '') {
	const top = folder === '' ? fs().lookupPath('/').node : find(folder);
	if (top)
		walkInto(top, folder, visit);
}

function walkInto(folder, folderPath, visit) {
	for (const name in folder.contents) {
		const node = folder.contents[name], path = `${folderPath}/${name}`;
		if (skipped.has(path))
			continue;
		if (fs().isDir(node.mode))
			walkInto(node, path, visit);
		else if (fs().isFile(node.mode))
			visit(path, node);
	}
}

/** Writes a file with its time and gives its stamp. The file takes the bytes as they are, without a copy: the caller leaves them alone. */
export function writeFile(path, bytes, time) {
	fs().mkdirTree(parentOf(path) || '/');
	fs().writeFile(path, bytes, { canOwn: true });
	fs().utime(path, time, time);
	return stampOf(find(path));
}

export function deleteFile(path) {
	if (find(path))
		fs().unlink(path);
}

/** Unpacks a tar archive (ustar, with hard links to files before them). The files share the archive's memory until one is written. */
export function writeArchive(folder, archive) {
	const decoder = new TextDecoder();
	const readText = (start, length) => {
		let end = start;
		while (end < start + length && archive[end])
			end++;
		return decoder.decode(archive.slice(start, end)); // A copy: a decoder takes no shared memory.
	};
	const pathOf = name => `${folder}/${name.replace(/^\.\//, '').replace(/\/$/, '')}`;
	fs().mkdirTree(folder);
	// A folder's path of more than 100 characters can be in the prefix alone.
	for (let header = 0; archive[header] || archive[header + 345];) {
		const prefix = readText(header + 345, 155), name = readText(header, 100);
		const path = pathOf(prefix ? `${prefix}/${name}` : name);
		const size = parseInt(readText(header + 124, 12), 8), type = readText(header + 156, 1);
		const content = header + 512;
		if (type === '5')
			fs().mkdirTree(path);
		else if (type === '1')
			fs().writeFile(path, find(pathOf(readText(header + 157, 100))).contents, { canOwn: true });
		else
			fs().writeFile(path, archive.subarray(content, content + size), { canOwn: true });
		header = content + Math.ceil(size / 512) * 512;
	}
}
