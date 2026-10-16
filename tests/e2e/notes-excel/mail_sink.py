"""Local HTTP mail-API sink for the ISOLATED instance.

Records every POST (JSON) the app sends to its mail API to a JSONL file, so tests can assert on outgoing mail
without any real mail server. ``run_isolated.ps1 -Mail`` starts this process and points ``Email__ApiUrl`` at it.

    python mail_sink.py --out <file.jsonl> [--port 5299]

* ``GET /health`` answers 200 (the runner waits for it).
* Any ``POST`` is appended as ``{t, path, has_apikey, body}`` and answered ``{"status":"ok"}``. The API key
  value itself is never stored, only whether the header was present.
* Tests read the recorded mail with ``read_mail(path, since=None)`` (importable, no side effects).
"""
import argparse
import json
import os
import sys
import time
from http.server import BaseHTTPRequestHandler, HTTPServer


def read_mail(path, since=None):
    """All recorded mails (dicts) from the JSONL file; ``since`` is an ``"%Y-%m-%dT%H:%M:%S"`` lower bound."""
    if not os.path.exists(path):
        return []
    out = []
    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            rec = json.loads(line)
            if since is None or rec["t"] >= since:
                out.append(rec)
    return out


def make_handler(out_path):
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path.split("?")[0] == "/health":
                self.send_response(200)
                self.send_header("Content-Type", "text/plain")
                self.end_headers()
                self.wfile.write(b"ok")
            else:
                self.send_response(404)
                self.end_headers()

        def do_POST(self):
            n = int(self.headers.get("Content-Length") or 0)
            raw = self.rfile.read(n).decode("utf-8", "replace")
            try:
                body = json.loads(raw)
            except ValueError:
                body = raw
            rec = {"t": time.strftime("%Y-%m-%dT%H:%M:%S"), "path": self.path,
                   "has_apikey": bool(self.headers.get("Apikey") or self.headers.get("X-Api-Key")), "body": body}
            with open(out_path, "a", encoding="utf-8") as f:
                f.write(json.dumps(rec, ensure_ascii=False) + "\n")
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.end_headers()
            self.wfile.write(b'{"status":"ok"}')

        def log_message(self, *args):  # keep the console quiet
            pass

    return Handler


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", required=True, help="JSONL file that receives one line per POST")
    ap.add_argument("--port", type=int, default=5299)
    args = ap.parse_args(argv)
    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    server = HTTPServer(("127.0.0.1", args.port), make_handler(args.out))
    print(f"mail sink on 127.0.0.1:{args.port} -> {args.out}", flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
