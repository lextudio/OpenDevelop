"""Serves the site on this computer: http://localhost:<port>/

    serve.py [--port 5320] [--site <folder>]

The page shares memory with its workers, for which the browser wants the two Cross-Origin headers.
"""
import argparse
import functools
import http.server
import os

BROWSER = os.path.dirname(os.path.abspath(__file__))


class Handler(http.server.SimpleHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    extensions_map = http.server.SimpleHTTPRequestHandler.extensions_map | {".js": "text/javascript", ".wasm": "application/wasm"}

    def end_headers(self):
        self.send_header("Cross-Origin-Opener-Policy", "same-origin")
        self.send_header("Cross-Origin-Embedder-Policy", "require-corp")
        self.send_header("Cache-Control", "no-cache")  # It asks whether a file has changed.
        if "/parts/" in self.path:  # split_site.py
            self.send_header("Content-Encoding", "zstd")
        super().end_headers()

    def log_message(self, format, *arguments):
        pass


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=5320)
    parser.add_argument("--site", default=os.path.join(BROWSER, "Page/out/wwwroot"))
    options = parser.parse_args()
    with http.server.ThreadingHTTPServer(("127.0.0.1", options.port), functools.partial(Handler, directory=options.site)) as server:
        print(f"http://localhost:{server.server_port}/", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
