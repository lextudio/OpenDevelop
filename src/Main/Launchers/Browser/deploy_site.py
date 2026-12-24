"""Prepares the folders that web-deploy.yml gives to Cloudflare, and checks what its server sends.

    deploy_site.py guarded <address>                 Fails when anybody can open the address.
    deploy_site.py prepare <address> <site> <work>   The site is one that stamp_site.py has finished. Makes <work>/first and <work>/second.
    deploy_site.py check <address> <folder>          Waits until the server sends the new version's files as they are in the folder.
    deploy_site.py back <address> <work> [<version>] Makes <work>/second with the page of the version before, or of this one.

A deployment replaces all files, and it does not reach every place at once. So there are two:

1. first has the page as it is now, and beside it the folder of the new version.
2. second has the new page. Everything that the page asks for is there already.

Both keep the folders of earlier versions, for the tabs that are still open and for the way back. The files come from the server itself, as
versions.json there names them with their hashes. roots/<version>/ has a copy of what each version has outside its folder.

An address with Cloudflare Access wants CLOUDFLARE_ACCESS_CLIENT_ID and CLOUDFLARE_ACCESS_CLIENT_SECRET in the environment. No message has
the address in it.
"""
import concurrent.futures
import datetime
import hashlib
import json
import os
import re
import shutil
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

# A tab asks for a newer version when it is shown again after an hour, and when a file is missing. One that still wants files after this time
# was asleep all the while, and gets the offer to load the newer version.
DAYS = 14
MOST_FILES = 19000  # Cloudflare's free plan takes 20,000.
HEADERS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "Site/_headers")
LIST = "versions.json"
ROOTS = "roots"
FOREVER = "public, max-age=31536000, immutable"
ISOLATION = {"Cross-Origin-Opener-Policy": "same-origin", "Cross-Origin-Embedder-Policy": "require-corp"}
VERSION = re.compile(r'<base href="(v-[0-9a-f]+)/">')
MINUTES = float(os.environ.get("DEPLOY_MINUTES", 15))


class SameOrigin(urllib.request.HTTPRedirectHandler):
    """Another server must not get the headers, and what it sends is not ours."""

    def redirect_request(self, request, file, code, message, headers, address):
        if urllib.parse.urlsplit(address)[:2] != urllib.parse.urlsplit(request.full_url)[:2]:
            return None
        return super().redirect_request(request, file, code, message, headers, address)


opener = urllib.request.build_opener(SameOrigin)


def ask(address, path, with_access=True):
    """The status, the headers and the bytes as they were sent."""
    headers = {
        "User-Agent": "opendevelop-web-deploy/1.0",  # Cloudflare refuses Python's own.
        "Accept-Encoding": "gzip, deflate, br, zstd" if "/parts/" in path else "identity",  # A part has to arrive as a browser gets it.
        "Cache-Control": "no-cache",
    }
    if with_access and os.environ.get("CLOUDFLARE_ACCESS_CLIENT_ID"):
        headers["CF-Access-Client-Id"] = os.environ["CLOUDFLARE_ACCESS_CLIENT_ID"]
        headers["CF-Access-Client-Secret"] = os.environ["CLOUDFLARE_ACCESS_CLIENT_SECRET"]
    request = urllib.request.Request(address.rstrip("/") + "/" + urllib.parse.quote(path), headers=headers)
    for attempt in range(4):
        try:
            with opener.open(request, timeout=60) as response:
                return response.status, response.headers, response.read()
        except urllib.error.HTTPError as e:
            e.close()
            if e.code < 500 or attempt == 3:
                return e.code, e.headers, b""
        except OSError as e:
            if attempt == 3:
                sys.exit(f"/{path}: no answer ({type(e).__name__})")
        time.sleep(2 ** attempt)


def hash_of(content):
    return hashlib.sha256(content).hexdigest()


def read(path):
    with open(path, "rb") as file:
        return file.read()


def write(path, content):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as file:
        file.write(content)


def files_in(folder):
    """Paths with slashes, relative to the folder."""
    return sorted(os.path.relpath(os.path.join(path, name), folder).replace(os.sep, "/") for path, _, names in os.walk(folder) for name in names)


def link(source, target):
    """The same files in another folder, without their bytes once more."""
    shutil.copytree(source, target, copy_function=os.link, dirs_exist_ok=True)


def guarded(address):
    status, headers, _ = ask(address, "", with_access=False)
    target = urllib.parse.urlsplit(headers.get("Location") or "").hostname or ""
    if status not in (401, 403) and not (status in (302, 303, 307) and target.endswith(".cloudflareaccess.com")):
        sys.exit(f"Without a sign-in the private address answers {status} instead of asking for one. Protect it with Cloudflare Access first.")


def live(address):
    """What the server has: versions.json, or an empty one when nobody has deployed there."""
    status, _, content = ask(address, LIST)
    if status == 200:
        try:
            state = json.loads(content)
            if state["current"] in state["versions"]:
                return state
        except (ValueError, KeyError, TypeError):
            pass  # A new Worker may send the same text for each address.
    elif status != 404:
        sys.exit(f"/{LIST}: {status}")
    status, _, content = ask(address, "")
    if status not in (200, 404) or VERSION.search(content.decode("utf-8", "replace")):
        sys.exit(f"The server has a page ({status}) but no usable {LIST}, so its files cannot be kept. Nothing is changed.")
    return {"current": None, "versions": {}}


def fetch(address, folder, files):
    """Gets files that the server has, and makes sure that they are the ones that were deployed."""
    def one(item):
        path, expected = item
        status, _, content = ask(address, path)
        if status != 200 or hash_of(content) != expected:
            sys.exit(f"/{path}: {status}, and not the file that was deployed. Nothing is changed.")
        write(os.path.join(folder, path), content)
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        list(pool.map(one, files.items()))


def forget_old(state, now):
    """Keeps the version of the page, the one before it, and what was replaced lately."""
    versions, current = state["versions"], state["current"]
    others = sorted((name for name in versions if name != current), key=lambda name: versions[name]["replaced"], reverse=True)
    count = len(versions[current]["files"]) if current else 0
    for index, name in enumerate(others):
        count += len(versions[name]["files"])
        age = now - datetime.datetime.fromisoformat(versions[name]["replaced"])
        if index > 0 and (age.days >= DAYS or count > MOST_FILES / 2):  # The new version needs its place, too.
            del versions[name]


def headers_for(text, versions):
    """The rule for the folders of versions, once for each: a file that is missing must not be kept, which a rule for /v-* would allow."""
    rule = re.compile(r"^/v-\*\n((?:[ \t].*\n)+)", re.MULTILINE)
    if len(rule.findall(text)) != 1:
        sys.exit("_headers has no rule for /v-*, or more than one")
    return rule.sub(lambda match: "".join(f"/{name}/*\n{match[1]}" for name in sorted(versions)), text)


def compose(folder, kept, state, headers):
    """The files of all versions, and the page of the current one."""
    link(kept, folder)
    if state["current"]:
        link(os.path.join(kept, ROOTS, state["current"]), folder)
    write(os.path.join(folder, "_headers"), headers_for(headers, state["versions"]).encode())
    write(os.path.join(folder, LIST), json.dumps(state, indent="\t").encode())
    count = len(files_in(folder))
    if count > MOST_FILES:
        sys.exit(f"{count} files are too many")
    print(f"{os.path.basename(folder)}: page of {state['current'] or 'no version yet'}, folders of {', '.join(sorted(state['versions']))}, {count} files")


def prepare(address, site, work):
    now = datetime.datetime.now(datetime.timezone.utc)
    new = VERSION.search(read(os.path.join(site, "index.html")).decode())
    if not new or not os.path.isdir(os.path.join(site, new[1])):
        sys.exit("stamp_site.py has not finished this site")
    new = new[1]
    headers = read(os.path.join(site, "_headers")).decode()
    state = live(address)
    if state["current"] == new:
        sys.exit(f"{new} is the version of the page already")
    state["versions"].pop(new, None)  # After a way back it may be there.
    forget_old(state, now)
    kept = os.path.join(work, "kept")
    os.makedirs(kept)
    for version in state["versions"].values():
        fetch(address, kept, version["files"])

    for path in files_in(site):
        if path != "_headers":
            target = path if path.startswith(new + "/") else f"{ROOTS}/{new}/{path}"
            write(os.path.join(kept, target), read(os.path.join(site, path)))
    names = [path for path in files_in(kept) if path.startswith((new + "/", f"{ROOTS}/{new}/"))]
    # Until the second deployment it counts as one that was replaced.
    state["versions"][new] = {"since": now.isoformat(), "replaced": now.isoformat(), "files": {path: hash_of(read(os.path.join(kept, path))) for path in names}}
    compose(os.path.join(work, "first"), kept, state, headers)
    turn_to(state, new, now)
    compose(os.path.join(work, "second"), kept, state, headers)


def turn_to(state, name, now):
    if state["current"]:
        state["versions"][state["current"]]["replaced"] = now.isoformat()
    state["versions"][name]["replaced"] = None
    state["current"] = name


def back(address, work, name=None):
    state = live(address)
    versions, current = state["versions"], state["current"]
    if name is None:
        earlier = [other for other in versions if versions[other]["since"] < versions[current]["since"]] if current else []
        if not earlier:
            sys.exit("The server has no earlier version")
        name = max(earlier, key=lambda other: versions[other]["since"])
    if name not in versions or name == current:
        sys.exit(f"The server has {', '.join(sorted(versions))}, and the page is of {current}")
    kept = os.path.join(work, "kept")
    os.makedirs(kept)
    for version in versions.values():
        fetch(address, kept, version["files"])
    turn_to(state, name, datetime.datetime.now(datetime.timezone.utc))
    compose(os.path.join(work, "second"), kept, state, read(HEADERS).decode())


def problem(address, folder, path):
    """What is wrong with a file on the server, or None."""
    status, headers, content = ask(address, "" if path == "index.html" else path)
    if status != 200:
        return f"{status}"
    if content != read(os.path.join(folder, path)):
        return "other bytes" + (f", with Content-Encoding {headers.get('Content-Encoding')}" if "/parts/" in path else "")
    wanted = dict(ISOLATION)
    if path.startswith("v-"):
        wanted["Cache-Control"] = FOREVER
    if "/parts/" in path:
        wanted["Content-Encoding"] = "zstd"
    return next((f"{name} is {headers.get(name)}" for name, value in wanted.items() if headers.get(name) != value), None)


def check(address, folder):
    state = json.loads(read(os.path.join(folder, LIST)))
    newest = max(state["versions"], key=lambda name: state["versions"][name]["since"])
    left = [path for path in state["versions"][newest]["files"] if path.startswith("v-")] + [LIST]
    if state["current"]:
        left.append("index.html")
    end = time.monotonic() + MINUTES * 60
    while True:
        with concurrent.futures.ThreadPoolExecutor(8) as pool:
            problems = {path: text for path, text in zip(left, pool.map(lambda path: problem(address, folder, path), left)) if text}
        if not problems:
            print(f"The server sends the files of {newest} and the page of {state['current'] or 'no version yet'}")
            return
        if time.monotonic() > end:
            for path, text in list(problems.items())[:20]:
                print(f"/{path}: {text}")
            sys.exit(f"{len(problems)} files are not right after {MINUTES:g} minutes")
        left = list(problems)
        time.sleep(min(10, MINUTES * 6))


if __name__ == "__main__":
    commands = {"guarded": (guarded, 1, 1), "prepare": (prepare, 3, 3), "check": (check, 2, 2), "back": (back, 2, 3)}
    command, least, most = commands.get(sys.argv[1] if len(sys.argv) > 1 else "", (None, 0, 0))
    if not command or not least <= len(sys.argv) - 2 <= most:
        sys.exit(__doc__)
    command(*sys.argv[2:])
