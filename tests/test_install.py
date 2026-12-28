"""Install every mod alone, all of them together, and all without Seeds, and check the resulting SWFs.

Usage: python tests/test_install.py --source <folder with release zips> --swf <isaac.swf> [--out DIR]

--swf is the game's SWF (an installation keeps it in "TBoI Flash Mods/cache"). The SWFs are written to DIR (default: a
temporary folder that is deleted), e.g. to play them.
"""
import argparse
import hashlib
import os
import sys
import tempfile

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from flashmods import releases, swf  # noqa: E402
from flashmods.mods import MODS  # noqa: E402


def sprites(d):
    """id -> bytes of every sprite."""
    return {d[b:b + 2]: d[b:b + n] for c, s, b, n in swf.walk_tags(d, swf.first_tag_offset(d), len(d)) if c == swf.TAG_SPRITE}


def check(game, mods, payloads, out):
    d = game
    for m in mods:
        d = swf.apply_payload(d, payloads[m["id"]])
    name = "+".join(m["id"] for m in mods)
    assert swf.tags_ok(d), "damaged SWF"
    assert {m["export"] for m in MODS} & swf.exported_names(d) == {m["export"] for m in mods}
    before, after = sprites(game), sprites(d)
    changed = sorted(int.from_bytes(i, "little") for i in before if before[i] != after[i])
    wanted = sorted({p["sprite"] for m in mods for p in payloads[m["id"]].get("patches", [])})
    assert changed == wanted, f"changed sprites: {changed}"
    path = os.path.join(out, name + ".swf")
    open(path, "wb").write(d)
    print(f"ok  {name}: {len(d)} bytes, changed sprites {changed}, sha256 {hashlib.sha256(d).hexdigest()[:12]}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--source", help="folder with the release zips (default: the newest releases on GitHub)")
    ap.add_argument("--swf", required=True)
    ap.add_argument("--out")
    a = ap.parse_args()
    game = swf.decompress(open(a.swf, "rb").read())
    with tempfile.TemporaryDirectory() as tmp:
        out = a.out or tmp
        os.makedirs(out, exist_ok=True)
        payloads = {}
        for m in MODS:
            rel = releases.latest(m, a.source)
            payloads[m["id"]] = releases.payload(m, rel, tmp)
            print(m["name"], rel["version"])
        for m in MODS:
            check(game, [m], payloads, out)
        check(game, MODS, payloads, out)
        check(game, [m for m in MODS if m["id"] != "seeds"], payloads, out)
    print("OK")


if __name__ == "__main__":
    main()
