"""Puts the files of a site into a folder that is named after their content, all but index.html, which names the folder, and licenses/,
which has an address that stays. It is the last step for a site to publish, and adds Site/_headers for its server.

    stamp_site.py <site>

A page then never mixes files of two versions, and a server may let browsers keep everything in the folder for good. index.html must
be asked for each time. A tab with an earlier version goes on working while the server still has that version's folder.
"""
import hashlib
import os
import shutil
import sys

BROWSER = os.path.dirname(os.path.abspath(__file__))
STAY = ("index.html", "licenses")


def stamp(site):
    content = hashlib.sha256()
    for folder, folders, names in os.walk(site):
        folders.sort()
        for name in sorted(names):
            path = os.path.join(folder, name)
            content.update(os.path.relpath(path, site).replace(os.sep, "/").encode() + b"\0")
            with open(path, "rb") as file:
                content.update(hashlib.file_digest(file, "sha256").digest())
    version = "v-" + content.hexdigest()[:12]

    index = os.path.join(site, "index.html")
    with open(index, encoding="utf-8", newline="") as file:
        text = file.read()
    first = '<link rel="stylesheet"'  # A base address counts from where it stands.
    if text.count(first) != 1 or "<base" in text:
        sys.exit(f"{index} is stamped already, or has no place for the version")
    entries = [name for name in os.listdir(site) if name not in STAY]
    os.mkdir(os.path.join(site, version))
    for name in entries:
        os.rename(os.path.join(site, name), os.path.join(site, version, name))
    with open(index, "w", encoding="utf-8", newline="") as file:
        file.write(text.replace(first, f'<base href="{version}/">\n\t{first}'))
    shutil.copy(os.path.join(BROWSER, "Site/_headers"), site)
    print(version)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    stamp(sys.argv[1])
