"""Windows, Python 3.9+, standard library only. Run after build.cmd."""
import base64
import json
import os
import shutil
import struct
import subprocess
import tempfile
import threading
import unittest
from email.parser import BytesParser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PLUGIN = ROOT / "plugins/image-channels"
PNG = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")
OK = {"data": [{"b64_json": base64.b64encode(PNG).decode()}]}


class Provider(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        name = self.path.split("/")[1]
        body = self.rfile.read(int(self.headers["Content-Length"]))
        if self.path.endswith("/edits"):
            mime = BytesParser().parsebytes(b"Content-Type: " + self.headers["Content-Type"].encode() + b"\r\n\r\n" + body)
            fields = {p.get_param("name", header="content-disposition"): p.get_payload(decode=True)
                      for p in mime.get_payload()}
        else:
            fields = json.loads(body)
        self.server.calls.append((self.path, fields, self.headers["Authorization"]))
        status, payload = self.server.plan.get(name, (200, OK))
        if status == "hold":
            self.server.entered.set()
            self.server.release.wait(8)
            return
        if isinstance(payload, str):
            payload = {"error": {"message": payload}}
        data = json.dumps(payload).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=bad-charset")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)


class Fallback(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        cls.root = Path(tmp.name)
        (cls.root / "ref.png").write_bytes(PNG)
        (cls.root / "fallback-order.txt").write_text("C\nD\nD\nA\nE\n", encoding="utf-8")
        shutil.copy(PLUGIN / "bin/ImageChannels.exe", cls.root)
        compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework/v4.0.30319/csc.exe"
        subprocess.run([compiler, "/nologo", "/r:ImageChannels.exe", ROOT / "tests/TestHost.cs"],
                       cwd=cls.root, check=True)
        cls.http = ThreadingHTTPServer(("127.0.0.1", 0), Provider)
        cls.addClassCleanup(cls.http.server_close)
        threading.Thread(target=cls.http.serve_forever, daemon=True).start()
        cls.addClassCleanup(cls.http.shutdown)
        cls.proc = subprocess.Popen([cls.root / "TestHost.exe", str(cls.http.server_port)],
                                    stdin=subprocess.PIPE, stdout=subprocess.PIPE, cwd=cls.root, encoding="utf-8")
        cls.addClassCleanup(cls.close_host)
        cls.send(method="initialize", id=0, params={"capabilities": {"elicitation": {"form": {}}}})
        version = cls.read()["result"]["serverInfo"]["version"]
        assert version == json.loads((PLUGIN / ".codex-plugin/plugin.json").read_text(encoding="utf-8"))["version"]
        cls.original = (cls.root / "channels.json").read_bytes()

    @classmethod
    def close_host(cls):
        cls.proc.stdin.close()
        cls.proc.wait(timeout=10)
        cls.proc.stdout.close()

    @classmethod
    def send(cls, **msg):
        cls.proc.stdin.write(json.dumps(dict(jsonrpc="2.0", **msg)) + "\n")
        cls.proc.stdin.flush()

    @classmethod
    def read(cls):
        return json.loads(cls.proc.stdout.readline())

    def setUp(self):
        self.http.calls = []
        self.http.plan = {"A": (503, "temporarily unavailable")}
        self.path = self.root / (self._testMethodName + ".png")

    def tearDown(self):
        self.assertEqual((self.root / "channels.json").read_bytes(), self.original)

    def start(self, **params):
        args = dict(prompt="test 圆", output_path=str(self.path))
        args.update(params)
        self.send(method="tools/call", id=1, params={"name": "generate_image", "arguments": args})

    def finish(self, error=False):
        reply = self.read()["result"]
        text = reply["content"][0]["text"]
        self.assertEqual(reply["isError"], error, text)
        if error:
            self.assertFalse(self.path.exists())
            self.assertNotIn("fixture-", text)
            return text
        data = json.loads(text)
        self.assertTrue(self.path.samefile(data["path"]))
        self.assertEqual(data["attempts"], [c[0].split("/")[1] for c in self.http.calls])
        self.assertEqual(data["channel"], data["attempts"][-1])
        return data

    def test_reference(self):
        self.http.plan.update(A=(400, "requires a JSON body; use HTTPS URLs"), D=(429, "limit"))
        self.start(reference_path=str(self.root / "ref.png"), size="32x16")
        data = self.finish()
        self.assertEqual(data["attempts"], ["A", "D", "B"])
        for (path, fields, auth), name in zip(self.http.calls, data["attempts"]):
            self.assertEqual(path, "/" + name + "/images/edits")
            self.assertEqual(auth, "Bearer fixture-" + name)
            self.assertEqual(fields, dict(image=PNG, prompt="test 圆".encode(), size=b"32x16",
                                          model=b"other" if name == "D" else b"test"))
        self.assertEqual(data["source_size"], "1x1")
        self.assertEqual(data["size"], "32x16")
        self.assertEqual(struct.unpack(">II", self.path.read_bytes()[16:24]), (32, 16))

    def test_text(self):
        self.start()
        self.assertEqual(self.finish()["attempts"], ["A", "C"])
        self.assertEqual(self.http.calls[1][:2], ("/C/images/generations", {"model": "test", "prompt": "test 圆"}))

    def test_first_success(self):
        self.http.plan.clear()
        self.start()
        self.assertEqual(self.finish()["attempts"], ["A"])

    def test_model_pin(self):
        self.start(model="test", reference_path=str(self.root / "ref.png"))
        self.assertEqual(self.finish()["attempts"], ["A", "B"])

    def test_no_retry(self):
        for opts in (dict(channel="A"), dict(allow_fallback=False)):
            self.http.calls.clear()
            self.start(**opts)
            self.finish(error=True)
            self.assertEqual(len(self.http.calls), 1)

    def test_rejected_request(self):
        for status, reason in [(400, "bad size"), (400, "content_policy_violation"), (202, "pending")]:
            self.http.calls.clear()
            self.http.plan["A"] = status, reason
            self.start()
            self.finish(error=True)
            self.assertEqual(len(self.http.calls), 1)

    def test_local_errors(self):
        for opts in (dict(prompt=" "), dict(reference_path=str(self.root / "missing.png")),
                     dict(size="0x2"), dict(output_path=str(self.root / "ref.png")), dict(model="absent")):
            self.start(**opts)
            self.finish(error=True)
        self.assertFalse(self.http.calls)
        self.assertEqual((self.root / "ref.png").read_bytes(), PNG)

    def test_exhausted(self):
        self.http.plan.update(A=(401, "invalid fixture-A"), C=(200, {"data": []}),
                              D=(502, "down"), B=(200, {"data": [{"b64_json": "!"}]}))
        self.start()
        message = self.finish(error=True)
        self.assertEqual([c[0].split("/")[1] for c in self.http.calls], list("ACDB"))
        for name in "ACDB":
            self.assertIn(name + "：", message)

    def test_picker_cancel(self):
        self.start(choose_model=True)
        question = self.read()
        self.send(id=question["id"], result={"action": "cancel"})
        self.assertIn("取消", self.read()["result"]["content"][0]["text"])
        self.assertFalse(self.http.calls)
        self.assertFalse(self.path.exists())

    def test_cancel_inflight(self):
        self.http.entered, self.http.release = threading.Event(), threading.Event()
        self.http.plan["A"] = "hold", None
        self.start()
        try:
            self.assertTrue(self.http.entered.wait(5))
            self.send(method="notifications/cancelled", params={"requestId": 1})
            self.finish(error=True)
            self.assertEqual(len(self.http.calls), 1)
        finally:
            self.http.release.set()


if __name__ == "__main__":
    unittest.main(verbosity=2)
