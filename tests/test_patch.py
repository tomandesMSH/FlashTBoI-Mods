"""Tests of flashmods/avm1.py on small scripts made here, without the game. The same tests are in FlashTBoI-Seeds.

Usage: python tests/test_patch.py
"""
import os
import struct
import sys

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from flashmods import swf as p  # noqa: E402


def push(*values):
    body = b""
    for v in values:
        body += b"\0" + v.encode() + b"\0" if isinstance(v, str) else b"\x07" + struct.pack("<i", v)
    return b"\x96" + struct.pack("<H", len(body)) + body


def jump(op, distance):
    return bytes([op]) + struct.pack("<Hh", 2, distance)


def function(code):
    header = b"f\0" + struct.pack("<H", 0) + struct.pack("<H", len(code))
    return b"\x9b" + struct.pack("<H", len(header)) + header + code


def sprite_swf(script, sprite=9):
    tags = p.tag_header(12, len(script)) + script + p.tag_header(1, 0) + p.tag_header(0, 0)
    body = struct.pack("<HH", sprite, 1) + tags
    d = b"\x08\x00" + struct.pack("<HH", 30 << 8, 1) + p.tag_header(39, len(body)) + body + p.tag_header(1, 0) + p.tag_header(0, 0)
    return b"FWS\x08" + struct.pack("<I", 8 + len(d)) + d


def patch(count, *calls):
    return {"type": "random", "sprite": 9, "count": count, "function": "F", "math_function": "M", "calls": list(calls)}


def script_of(swf):
    for code, start, body, length in p.walk_tags(swf, p.first_tag_offset(swf), len(swf)):
        if code == 39:
            for c, s, b, n in p.walk_tags(swf, body + 4, body + length):
                if c == 12:
                    return swf[b:b + n]


def run(script, *args):
    return script_of(p.apply_patches(sprite_swf(script), [patch(*args)]))


def refused(call):
    try:
        call()
    except p.PatchError:
        return True
    return False


RANDOM, END = b"\x30", b"\0"
MATH = push(0, "Math") + b"\x1c" + push("random") + b"\x52"


def main():
    new = push(5) + push(77, 2, "F") + b"\x3d"
    assert run(push(5) + RANDOM + END, 1, [0, 77]) == new + END
    # only the listed ones, counted together with Math.random()
    assert run(push(5) + RANDOM + MATH + END, 2, [1, 8]) == push(5) + RANDOM + MATH[:-1] + b"\x17" * 3 + push(8, 1, "M") + b"\x3d" + END
    # jumps over a changed place, forwards and backwards, and one that isn't touched
    grown = len(push(77, 2, "F")) + 1
    block = push(5) + RANDOM
    out = run(jump(0x9d, len(block)) + block + jump(0x99, -len(block) - 5) + END, 1, [0, 77])
    assert out == jump(0x9d, len(new)) + new + jump(0x99, -len(new) - 5) + END, out.hex()
    assert len(new) == len(block) + grown - 1
    # functions, also in each other
    assert run(function(function(block)) + END, 1, [0, 77]) == function(function(new)) + END
    # a constant pool names "random"
    pool = b"Math\0random\0"
    pool = b"\x88" + struct.pack("<H", 2 + len(pool)) + struct.pack("<H", 2) + pool
    call = push(0) + b"\x96\x02\x00\x08\x00" + b"\x1c" + b"\x96\x02\x00\x08\x01" + b"\x52"
    assert run(pool + call + END, 1, [0, 3]).endswith(b"\x17" * 3 + push(3, 1, "M") + b"\x3d" + END)
    # refused: another number of places, another sprite, patched twice, too long, a jump into an action, unknown type
    swf = sprite_swf(block + END)
    assert refused(lambda: p.apply_patches(swf, [patch(2, [0, 1])]))
    assert refused(lambda: p.apply_patches(swf, [dict(patch(1, [0, 1]), sprite=10)]))
    assert refused(lambda: p.apply_patches(p.apply_patches(swf, [patch(1, [0, 1])]), [patch(1, [0, 1])]))
    assert refused(lambda: run(jump(0x99, 32761) + push(1) * 4095 + RANDOM + END, 1, [0, 1]))
    assert run(jump(0x99, 32737) + push(1) * 4092 + RANDOM + END, 1, [0, 1])[3:5] == struct.pack("<h", 32737 + grown - 1)
    assert refused(lambda: run(jump(0x99, 2) + block + END, 1, [0, 1]))
    assert refused(lambda: p.apply_patches(swf, [{"type": "other"}]))
    # nothing to do
    assert p.apply_patches(swf, []) == swf
    print("OK")


if __name__ == "__main__":
    main()
