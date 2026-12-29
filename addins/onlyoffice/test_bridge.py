"""Integration tests with the built WordGit CLI and a disposable home."""
from http.client import HTTPConnection
import json
import os
from pathlib import Path
from subprocess import CompletedProcess, TimeoutExpired
from tempfile import TemporaryDirectory
from threading import Thread
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import bridge


class PanelTest(unittest.TestCase):
    def setUp(self):
        work = TemporaryDirectory()
        self.addCleanup(work.cleanup)
        home = Path(work.name).resolve()
        env = patch.dict(os.environ, WORDGIT_HOME=str(home / "data"))
        env.start()
        self.addCleanup(env.stop)
        self.doc = home / "测试 & sample.docx"
        with ZipFile(self.doc, "w") as archive:
            archive.writestr("[Content_Types].xml", "<Types/>")
            archive.writestr("word/document.xml", "<w:document><w:body/></w:document>")
        self.server = bridge.start(self.doc, os.environ.get("WORDGIT_BIN", "target/debug/wordgit"))
        self.addCleanup(self.server.server_close)
        Thread(target=self.server.serve_forever, daemon=True).start()
        self.addCleanup(self.server.shutdown)

    def send(self, path, status, body=None, origin="null", pair=None, method="POST"):
        conn = HTTPConnection("127.0.0.1", self.server.server_port, timeout=15)
        try:
            headers = {"Origin": origin, "Content-Type": "application/json",
                       "X-WordGit-Pair": self.server.pair if pair is None else pair}
            conn.request(method, path, json.dumps(body or {}), headers)
            reply = conn.getresponse()
            data = json.loads(reply.read())
            self.assertEqual(reply.status, status, data)
            return data
        finally:
            conn.close()

    def test_scope(self):
        self.send("/status", 200, method="OPTIONS", origin="file://", pair="")
        self.send("/status", 403, origin="https://example.org")
        self.send("/status", 403, pair="")
        self.send("/status", 403, pair="wrong")
        self.send("/other", 403)
        self.send("/status", 409, {"path": "other.docx"})

    def test_refresh_timeout_preserves_commit(self):
        state = dict(head=None, branch="main", history=[])
        committed = dict(commit="abc123", message="已提交 abc123")
        responses = [CompletedProcess([], 0, json.dumps(value)) for value in (state, committed)]
        responses.append(TimeoutExpired("status", 60))
        request = dict(path=str(self.doc), title="初稿", head=None, branch="main")
        with patch("bridge.subprocess.run", side_effect=responses) as run:
            result = self.send("/commit", 200, request)
            self.assertEqual([c.args[0][2] for c in run.call_args_list], ["status", "commit", "status"])
        self.assertEqual(result, dict(committed, path=str(self.doc), refreshFailed=True))

    def test_commit(self):
        before = self.doc.read_bytes()
        state = self.send("/status", 200)
        self.assertEqual(state["path"], str(self.doc))
        self.send("/commit", 400, dict(state, title=" "))
        request = dict(state, title="初稿")
        self.send("/commit", 409, dict(request, branch="other"))
        self.send("/commit", 409, dict(request, path="other.docx"))
        result = self.send("/commit", 200, request)
        self.assertIn("初稿", result["labels"][0])
        self.assertEqual(self.send("/status", 200)["head"], result["head"])
        self.send("/commit", 409, request)
        self.assertEqual(self.doc.read_bytes(), before)


if __name__ == "__main__":
    unittest.main()
