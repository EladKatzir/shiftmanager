"""Pretty-print (part of) a JSON result file. usage: python show.py <file> [maxchars] [key.path]"""
import json
import sys

sys.stdout.reconfigure(encoding="utf-8")
d = json.load(open(sys.argv[1], encoding="utf-8"))
mx = int(sys.argv[2]) if len(sys.argv) > 2 else 8000
if len(sys.argv) > 3:
    for k in sys.argv[3].split("."):
        d = d[k]
print(json.dumps(d, ensure_ascii=False, indent=1)[:mx])
