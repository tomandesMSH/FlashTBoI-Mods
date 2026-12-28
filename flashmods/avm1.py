"""Bytecode changes a payload can ask for ("patches"), e.g. for the Seeds mod.

ActionScript 2 compiles random(n) to an instruction of its own (ActionRandomNumber), so a mod can't replace it with a
function. A payload may therefore carry "patches": a list of {"type": "random", "sprite": id, "count": n,
"function": name, "math_function": name, "calls": [[index, site], ...]}. In the scripts of that sprite, the random
numbers with these indices (counting every random(n) and Math.random() in the order of the bytecode) become calls:

    random(n)      ->  <function>(site, n)
    Math.random()  ->  <math_function>(site)

Nothing of the game is in the payload, only the indices. "count" must match, so another game version is refused.
The same code is in the Seeds patcher (FlashTBoI-Seeds, flash/patcher/seeds_patcher.py), with its tests.
"""
import struct

ACT_POP, ACT_RANDOM, ACT_CALL, ACT_METHOD = 0x17, 0x30, 0x3D, 0x52
ACT_POOL, ACT_FUNCTION2, ACT_PUSH, ACT_JUMP, ACT_FUNCTION, ACT_IF = 0x88, 0x8E, 0x96, 0x99, 0x9B, 0x9D
ACT_REFUSED = {0x8A: "WaitForFrame", 0x8D: "WaitForFrame2", 0x8F: "Try", 0x94: "With"}  # not in the game; not relocated here
PUSH_SIZES = {1: 4, 2: 0, 3: 0, 4: 1, 5: 1, 6: 8, 7: 4, 8: 1, 9: 2}


class PatchError(ValueError):
    pass


def actions(code):
    """Yields (code, start, body start, end) of every action, function bodies included."""
    p = 0
    while p < len(code):
        body = p + 3 if code[p] >= 0x80 else p + 1
        end = body + (struct.unpack("<H", code[p + 1:p + 3])[0] if code[p] >= 0x80 else 0)
        yield code[p], p, body, end
        p = end


def last_pushed_string(body, pool):
    """The last value of a Push action if it is a string, else None."""
    p, value = 0, None
    while p < len(body):
        kind, p = body[p], p + 1
        if kind == 0:
            end = body.index(b"\0", p)
            value, p = body[p:end], end + 1
            continue
        size = PUSH_SIZES[kind]
        value = pool[int.from_bytes(body[p:p + size], "little")] if kind in (8, 9) else None
        p += size
    return value


def call_function(name, site, args):
    """Push site, args, name; CallFunction. (n is on the stack already when args is 2, and is the second argument.)"""
    body = b"\x07" + struct.pack("<i", site) + b"\x07" + struct.pack("<i", args) + b"\0" + name.encode("ascii") + b"\0"
    return bytes([ACT_PUSH]) + struct.pack("<H", len(body)) + body + bytes([ACT_CALL])


def patch_random(code, patch, seen):
    """Replaces the random numbers of one script. seen: how many the sprite's scripts before it had. Returns (code, seen)."""
    sites = dict((i, s) for i, s in patch["calls"])
    pool, pushed, edits, relocate = [], None, {}, []
    for op, start, body, end in actions(code):
        if op == ACT_POOL:
            pool = code[body + 2:end].split(b"\0")
        elif op == ACT_RANDOM or op == ACT_METHOD and pushed == b"random":
            if seen in sites:
                if op == ACT_RANDOM:
                    edits[start] = call_function(patch["function"], sites[seen], 2)
                else:  # the stack has: argument count (0), Math, "random"
                    edits[start] = bytes([ACT_POP]) * 3 + call_function(patch["math_function"], sites[seen], 1)
            seen += 1
        elif op in (ACT_JUMP, ACT_IF):
            relocate.append((body, end, "<h"))
        elif op in (ACT_FUNCTION, ACT_FUNCTION2):
            relocate.append((end - 2, end, "<H"))
        elif op in ACT_REFUSED:
            raise PatchError("this script has an action that can't be moved: " + ACT_REFUSED[op])
        pushed = last_pushed_string(code[body:end], pool) if op == ACT_PUSH else None
    if not edits:
        return code, seen

    out, moved, p = bytearray(), {}, 0  # moved: old offset of every action -> new offset
    for op, start, body, end in actions(code):
        moved[start] = len(out)
        out += edits.get(start, code[start:end])
    moved[len(code)] = len(out)
    for field, end, fmt in relocate:  # jump distances and function lengths, both counted from the end of the action
        old = struct.unpack(fmt, code[field:field + 2])[0]
        if end + old not in moved:
            raise PatchError("a jump doesn't lead to an action")
        new_end = moved[end]
        try:
            out[new_end - 2:new_end] = struct.pack(fmt, moved[end + old] - new_end)
        except struct.error:
            raise PatchError("a script got too long")
    return bytes(out), seen
