"""Replaces the files of a site that are too large for its server with compressed parts. It comes after build_site.py and before stamp_site.py.

    split_site.py <site>

Cloudflare takes files of up to 25 MiB. Each part is a zstd file of its own, in the folder parts, which the server sends with
`Content-Encoding: zstd`, so the browser unpacks it. Page/wwwroot/parts.js gets the list and puts the parts together again.
It needs the program zstd.
"""
import concurrent.futures
import hashlib
import json
import os
import subprocess
import sys

LIMIT = 25 * 1024 * 1024
PART = 48 * 1024 * 1024  # Before the compression.
PLACE = "{/* split_site.py */}"
TYPES = {".wasm": "application/wasm"}


def compress(content):
    # Browsers refuse a window of more than 8 MB.
    return subprocess.run(["zstd", "-19", "--zstd=wlog=23", "-q", "-c"], input=content, stdout=subprocess.PIPE, check=True).stdout


def split(site):
    script = os.path.join(site, "parts.js")
    with open(script, encoding="utf-8", newline="") as file:
        text = file.read()
    if text.count(PLACE) != 1:
        sys.exit(f"{script} has its list already, or no place for it")
    folder = os.path.join(site, "parts")
    os.mkdir(folder)
    large = [os.path.join(path, name) for path, _, names in os.walk(site) for name in names]
    large = sorted(path for path in large if os.path.getsize(path) > LIMIT)
    files = {}
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        for path in large:
            with open(path, "rb") as file:
                pieces = list(iter(lambda: file.read(PART), b""))
            names = []
            for content in pool.map(compress, pieces):
                if len(content) > LIMIT:
                    sys.exit(f"A part of {path} is still {len(content)} bytes")
                name = "parts/" + hashlib.sha256(content).hexdigest()[:16]
                with open(os.path.join(site, name), "wb") as file:
                    file.write(content)
                names.append(name)
            relative = os.path.relpath(path, site).replace(os.sep, "/")
            files[relative] = {"type": TYPES.get(os.path.splitext(path)[1], "application/octet-stream"), "parts": names}
            sent = sum(os.path.getsize(os.path.join(site, name)) for name in names)
            print(f"{relative}: {os.path.getsize(path) / 1e6:.0f} MB, {len(names)} parts of together {sent / 1e6:.0f} MB")
            os.remove(path)
    with open(script, "w", encoding="utf-8", newline="") as file:
        file.write(text.replace(PLACE, json.dumps(files, indent="\t")))


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    split(sys.argv[1])
