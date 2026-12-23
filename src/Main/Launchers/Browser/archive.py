"""Packs a folder for the page: a ustar archive, in which a file with the content of an earlier one is a hard link to it. Page/wwwroot/filesystem.js
unpacks it."""
import hashlib
import os
import shutil
import sys
import tarfile

LONGEST_LINK = 100  # characters of a link's target
MARKER = ".staged"  # in a folder that a script filled and may replace


def clear(folder):
    """Makes an empty folder. One that no script made is left alone."""
    marker = os.path.join(folder, MARKER)
    if os.path.isdir(folder) and os.listdir(folder) and not os.path.exists(marker):
        sys.exit(f"{folder} is not a folder of this script; it is not replaced.")
    shutil.rmtree(folder, ignore_errors=True)
    os.makedirs(folder)
    open(marker, "w").close()


def pack(folder, archive):
    """Returns the size of the archive and the bytes that links have saved."""
    folders, files = [], []
    for root, names, contents in os.walk(folder):
        relative = os.path.relpath(root, folder)
        folders += [os.path.normpath(os.path.join(relative, name)) for name in names]
        files += [os.path.normpath(os.path.join(relative, name)) for name in contents]
    files = [name for name in files if name != MARKER]
    first, saved = {}, 0
    new = archive + ".new"  # never half an archive
    with tarfile.open(new, "w", format=tarfile.USTAR_FORMAT) as tar:
        for name in sorted(folders):
            entry = tarfile.TarInfo(name.replace(os.sep, "/"))
            entry.type, entry.mode = tarfile.DIRTYPE, 0o755
            tar.addfile(entry)
        # Files of one kind and name beside each other compress better.
        for path in sorted(files, key=lambda file: (os.path.splitext(file)[1], os.path.basename(file), file)):
            name = path.replace(os.sep, "/")
            source = os.path.join(folder, path)
            with open(source, "rb") as file:
                content = hashlib.file_digest(file, "sha256").digest()
                entry = tarfile.TarInfo(name)
                entry.mode = 0o644
                size = os.path.getsize(source)
                if content in first:
                    entry.type, entry.linkname = tarfile.LNKTYPE, first[content]
                    saved += size
                    tar.addfile(entry)
                    continue
                entry.size = size
                file.seek(0)
                tar.addfile(entry, file)
            if size > 1024 and len(name) <= LONGEST_LINK:
                first[content] = name
    os.replace(new, archive)
    return os.path.getsize(archive), saved
