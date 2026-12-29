"""One local DOCX per ONLYOFFICE session. Stop with Ctrl+C."""
import argparse
import getpass
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess


class Panel(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def allowed(self):
        return (self.headers.get("Host") == "127.0.0.1:%d" % self.server.server_port
                and self.headers.get("Origin") in ("file://", "null")
                and self.path in ("/status", "/commit"))

    def reply(self, status, **body):
        data = json.dumps(body).encode()
        self.send_response(status)
        if self.allowed():
            self.send_header("Access-Control-Allow-Origin", self.headers["Origin"])
            self.send_header("Access-Control-Allow-Methods", "POST")
            self.send_header("Access-Control-Allow-Headers", "Content-Type, X-WordGit-Pair")
            self.send_header("Access-Control-Allow-Private-Network", "true")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_OPTIONS(self):
        self.reply(200 if self.allowed() else 403)

    def do_POST(self):
        if not self.allowed() or not secrets.compare_digest(
                self.headers.get("X-WordGit-Pair", "").encode(), self.server.pair.encode()):
            return self.reply(403)
        try:
            length = int(self.headers.get("Content-Length", 0))
            if not 0 < length <= 16384:
                return self.reply(400)
            request = json.loads(self.rfile.read(length))
            if not isinstance(request, dict):
                return self.reply(400)
            path = self.server.document
            if request.get("path", str(path)) != str(path) or path.resolve(strict=True) != path:
                return self.reply(409)

            def call(action, **fields):
                result = subprocess.run([self.server.kernel, "call", action,
                                         json.dumps(dict(document=str(path), **fields))],
                                        capture_output=True, text=True, timeout=60, check=True)
                return json.loads(result.stdout)

            state = call("status")
            if state.get("session") or state.get("review") or state.get("project"):
                return self.reply(409)
            result = None
            if self.path == "/commit":
                title = request.get("title")
                if request.get("path") != str(path):
                    return self.reply(409)
                if not isinstance(title, str) or not 0 < len(title.strip()) <= 240:
                    return self.reply(400)
                if any(k not in request or state[k] != request[k] for k in ("head", "branch")):
                    return self.reply(409)
                result = call("commit", message=title.strip(), author=getpass.getuser(),
                              expectedBranch=state["branch"], expectedHead=state["head"])
            try:
                if result is not None:
                    state = call("status")
                view = dict(head=state["head"], branch=state["branch"],
                            labels=[r["label"] for r in state["history"][:100]])
            except (KeyError, TypeError, ValueError, OSError, subprocess.SubprocessError):
                if result is None:
                    raise
                # The commit already finished. Do not invite a retry with a stale panel.
                return self.reply(200, path=str(path), message=result["message"],
                                  commit=result["commit"], refreshFailed=True)
            self.reply(200, path=str(path), message=result["message"] if result else "", **view)
        except subprocess.CalledProcessError as error:
            self.reply(422, error=error.stderr.strip())
        except (KeyError, TypeError, ValueError, OSError, subprocess.TimeoutExpired):
            self.reply(400)


def start(document, kernel):
    path = document.resolve(strict=True)
    if not path.is_file() or path.suffix.lower() != ".docx":
        raise ValueError("Expected a local DOCX / 请选择本地 DOCX")
    server = ThreadingHTTPServer(("127.0.0.1", 0), Panel)
    server.document = path
    server.kernel = kernel
    server.pair = secrets.token_urlsafe(24)
    return server


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("document", type=Path)
    args = parser.parse_args()
    home = Path(os.getenv("WORDGIT_HOME") or Path.home() / ".local/share/WordGit")
    kernel = os.getenv("WORDGIT_BIN") or shutil.which("wordgit") or home / "app/wordgit"
    with start(args.document, kernel) as server:
        print(server.document, flush=True)
        print(f"Pair / 配对码  {server.server_port}:{server.pair}", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
