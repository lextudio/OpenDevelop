"""Tests deploy_site.py with small sites and a server on this computer.

    python3 Tests/deploy_site_test.py

With WRANGLER, the path of an installed wrangler's bin/wrangler.js, that is Cloudflare's own server for local use, else a small copy of what matters.
"""
import http.server
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import urllib.parse

BROWSER = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, BROWSER)
import deploy_site  # noqa: E402
import stamp_site  # noqa: E402

ZSTD = bytes.fromhex("28b52ffd0401110000") + b"xx"  # The start of a zstd file; nobody unpacks it here.


class Handler(http.server.BaseHTTPRequestHandler):
    """Static assets as Cloudflare sends them: /x.html is at /x, rules of _headers also for a missing file."""

    def do_GET(self):
        path = urllib.parse.unquote(self.path.lstrip("/"))
        if self.server.closed and "CF-Access-Client-Id" not in self.headers:
            self.send_response(302)
            self.send_header("Location", "https://example.cloudflareaccess.com/cdn-cgi/access/login")
            self.send_header("Content-Length", "0")
            return self.end_headers()
        if path.endswith(".html"):
            self.send_response(307)
            self.send_header("Location", "/" + re.sub(r"(index)?\.html$", "", path))
            self.send_header("Content-Length", "0")
            return self.end_headers()
        files = [os.path.join(self.server.folder, name) for name in (path, path + ".html", path + "index.html")]
        file = next((name for name in files if os.path.isfile(name)), None)
        content = deploy_site.read(file) if file and path != "_headers" else b""
        self.send_response(200 if content else 404)
        headers = {"Cache-Control": "public, max-age=0, must-revalidate"} if content else {}
        rules = os.path.join(self.server.folder, "_headers")
        for rule, lines in re.findall(r"^(/.*)\n((?:[ \t].*\n)+)", deploy_site.read(rules).decode() if os.path.exists(rules) else "", re.MULTILINE):
            if re.fullmatch(re.sub(r":\w+", "[^/]+", rule.replace("*", ".*")), self.path):
                for line in lines.splitlines():
                    if line.strip().startswith("!"):
                        headers.pop(line.strip()[1:].strip(), None)
                    else:
                        name, value = line.strip().split(": ", 1)
                        headers[name] = value
        for name, value in headers.items():
            self.send_header(name, value)
        self.send_header("Content-Length", str(len(content)))
        self.end_headers()
        self.wfile.write(content)

    def log_message(self, format, *arguments):
        pass


class Server:
    def __init__(self, folder):
        self.wrangler = os.environ.get("WRANGLER")
        self.process = None
        if self.wrangler:
            with socket.socket() as free:
                free.bind(("127.0.0.1", 0))
                self.port = free.getsockname()[1]
        else:
            self.http = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
            self.http.closed = False
            self.port = self.http.server_port
            threading.Thread(target=self.http.serve_forever, daemon=True).start()
        self.address = f"http://127.0.0.1:{self.port}"
        self.publish(folder)

    def publish(self, folder):
        if not self.wrangler:
            self.http.folder = folder
            return
        self.end()
        place = tempfile.mkdtemp()
        environment = os.environ | {"WRANGLER_SEND_METRICS": "false", "WRANGLER_LOG_PATH": place, "CI": "1"}
        self.process = subprocess.Popen(["node", self.wrangler, "dev", "--ip", "127.0.0.1", "--port", str(self.port), "--assets", folder,
            "--compatibility-date", "2026-12-01"], cwd=place, env=environment, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(150):
            time.sleep(0.2)
            with socket.socket() as probe:
                if probe.connect_ex(("127.0.0.1", self.port)) == 0:
                    return
        raise RuntimeError("wrangler does not listen")

    def end(self):
        if self.process:
            self.process.terminate()
            self.process.wait()
        elif not self.wrangler:
            self.http.shutdown()
            self.http.server_close()


class DeploySiteTest(unittest.TestCase):
    def setUp(self):
        self.work = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.work)
        self.count = 0
        deploy_site.MINUTES = 0.02
        self.server = Server(self.folder())
        self.addCleanup(self.server.end)

    def folder(self):
        self.count += 1
        path = os.path.join(self.work, str(self.count))
        os.mkdir(path)
        return path

    def site(self, text):
        """A finished site, and the name of its version."""
        site = self.folder()
        for path, content in {
            "index.html": b'<!doctype html>\n<link rel="stylesheet" href="page.css">\n<p>' + text.encode(), "page.css": b"p {}", "start.js": text.encode(),
            "parts/0123": ZSTD + text.encode(), "_framework/a b+c.wasm": b"wasm", "licenses/index.html": b"<p>Licenses of " + text.encode(), "licenses/MIT.txt": b"MIT",
        }.items():
            deploy_site.write(os.path.join(site, path), content)
        stamp_site.stamp(site)
        return site, deploy_site.VERSION.search(deploy_site.read(os.path.join(site, "index.html")).decode())[1]

    def deploy(self, text):
        site, version = self.site(text)
        work = self.folder()
        deploy_site.prepare(self.server.address, site, work)
        for step in ("first", "second"):
            self.server.publish(os.path.join(work, step))
            deploy_site.check(self.server.address, os.path.join(work, step))
        return version

    def get(self, path):
        status, headers, content = deploy_site.ask(self.server.address, path)
        return status, headers, content.decode("utf-8", "replace")

    def page(self):
        return self.get("")[2].rsplit("<p>", 1)[-1]

    def test_no_visitor_gets_files_of_two_versions(self):
        old = self.deploy("one")
        site, new = self.site("two")
        work = self.folder()
        deploy_site.prepare(self.server.address, site, work)
        self.server.publish(os.path.join(work, "first"))
        self.assertEqual("one", self.page())
        self.assertIn("one", self.get("licenses/")[2])
        self.assertEqual("one", self.get(old + "/start.js")[2])
        self.assertEqual("two", self.get(new + "/start.js")[2])
        self.server.publish(os.path.join(work, "second"))
        self.assertEqual("two", self.page())
        self.assertIn("two", self.get("licenses/")[2])
        self.assertEqual("one", self.get(old + "/start.js")[2])
        self.assertEqual("wasm", self.get(new + "/_framework/a b+c.wasm")[2])

    def test_a_missing_file_is_not_kept(self):
        version = self.deploy("one")
        self.assertEqual(deploy_site.FOREVER, self.get(version + "/start.js")[1]["Cache-Control"])
        status, headers, _ = self.get("v-0123456789ab/start.js")
        self.assertEqual(404, status)
        self.assertNotIn("immutable", headers.get("Cache-Control") or "")

    def test_goes_back_and_forward_again(self):
        old, new = self.deploy("one"), self.deploy("two")
        for name, text in ((None, "one"), (new, "two")):
            work = self.folder()
            deploy_site.back(self.server.address, work, name)
            self.server.publish(os.path.join(work, "second"))
            deploy_site.check(self.server.address, os.path.join(work, "second"))
            self.assertEqual(text, self.page())
            for version in (old, new):
                self.assertEqual(200, self.get(version + "/start.js")[0])
        self.deploy("three")
        self.assertEqual("three", self.page())

    def test_forgets_what_nobody_needs(self):
        first, second, third = (self.deploy(text) for text in ("one", "two", "three"))
        self.assertEqual({first, second, third}, set(json.loads(self.get("versions.json")[2])["versions"]))
        folder = self.folder()
        shutil.copytree(os.path.join(self.work, str(self.count - 1), "second"), folder, dirs_exist_ok=True)
        state = json.loads(deploy_site.read(os.path.join(folder, "versions.json")))
        for version in (first, second):
            state["versions"][version]["replaced"] = f"2020-01-0{1 if version == first else 2}T00:00:00+00:00"
        deploy_site.write(os.path.join(folder, "versions.json"), json.dumps(state).encode())
        self.server.publish(folder)
        fourth = self.deploy("four")
        self.assertEqual({second, third, fourth}, set(json.loads(self.get("versions.json")[2])["versions"]))

    def test_stops_before_it_loses_files(self):
        self.deploy("one")
        folder = self.folder()
        shutil.copytree(os.path.join(self.work, str(self.count - 1), "second"), folder, dirs_exist_ok=True)
        os.remove(os.path.join(folder, "versions.json"))
        self.server.publish(folder)
        with self.assertRaisesRegex(SystemExit, "no usable versions.json"):
            deploy_site.prepare(self.server.address, self.site("two")[0], self.folder())

    def test_sees_a_part_with_other_bytes(self):
        self.deploy("one")
        site, version = self.site("two")
        work = self.folder()
        deploy_site.prepare(self.server.address, site, work)
        broken = self.folder()
        shutil.copytree(os.path.join(work, "first"), broken, dirs_exist_ok=True)
        deploy_site.write(os.path.join(broken, version, "parts/0123"), b"unpacked")
        self.server.publish(broken)
        with self.assertRaisesRegex(SystemExit, "1 files are not right"):
            deploy_site.check(self.server.address, os.path.join(work, "first"))

    def test_wants_a_sign_in_for_the_private_address(self):
        with self.assertRaisesRegex(SystemExit, "Protect it"):
            deploy_site.guarded(self.server.address)
        if not self.server.wrangler:
            self.server.http.closed = True
            deploy_site.guarded(self.server.address)


if __name__ == "__main__":
    unittest.main()
