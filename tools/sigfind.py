"""Find or check ARM64 code signatures for ShowTrainer's static roots (read-only, works on a dump file).

First dump main from the running game (read-only):
  showtrainer-cli dumpmain main.bin          -> main.bin + main.bin.json (VA, MOD0 offset, size, build)

usage:
  python tools/sigfind.py check main.bin profiles/<profile>.json
        run every pattern in the profile's "Roots" table against this dump: matches, decoded root, and whether
        it equals the profile offset. Run this first after a game update: roots whose old signature still matches
        exactly once are found for free.
  python tools/sigfind.py find main.bin name=hexoffset [name=hexoffset ...] [--min 6] [--max 16] [--hits 80]
        for each root (offset from main), find every ADRP + ADD/LDR/STR pair in .text that decodes to it, then the
        shortest masked window (at least --min instructions, inside one function) that matches exactly once.
        Prints a JSON list in the profile's "Roots" format, plus the disassembly (if capstone is installed).
        e.g. find main.bin tokens=2C5C9D8 rtts=3A88798 stats=3A88600 perkslots=2C53E50 perkrecs=2280EF8

.text is main's start up to the page holding the MOD0 header. Masks (bits set = must match): ADRP/ADR immediates
9F00001F, the lo12 of an ADD/LDR/STR paired with an ADRP FFC003FF, B/BL FC000000, B.cond/CBZ/CBNZ FF00001F,
TBZ/TBNZ FFF8001F, LDR literal FF00001F. Decoding matches SignatureResolver.Decode in ShowTrainer.Core.
`check` also runs "field" signatures (Kind "field": an LDRH at index Load and an STRH at index Store, unsigned offset,
same base register and offset; field offset = imm12 << 1), matching SignatureResolver.DecodeField. `find` only makes root
patterns; field patterns are cut by hand (see DISCOVERIES.md 2.8).
Needs numpy; capstone is optional (disassembly only). Do not run with `python -I` (capstone is in user site-packages).
"""
import json, sys, argparse
import numpy as np

try:
    import capstone
    CS = capstone.Cs(capstone.CS_ARCH_ARM64, capstone.CS_MODE_ARM)
except Exception:
    CS = None

RET = 0xD65F03C0


def load(dump):
    b = open(dump, "rb").read()
    meta = json.load(open(dump + ".json"))
    text_end = int(meta["Mod0"], 16) & ~0xFFF
    W = np.frombuffer(b[:text_end], dtype="<u4")
    return b, W, meta


def is_adrp(w): return (w & 0x9F000000) == 0x90000000
def is_ldst_imm(w): return (w & 0x3F000000) == 0x39000000   # LDR/STR (GPR, unsigned offset)
def is_add_imm(w): return (w & 0x7F800000) == 0x11000000    # ADD (immediate), 32 or 64-bit


def mask_one(w, adrp_regs):
    w = int(w)
    if is_adrp(w) or (w & 0x9F000000) == 0x10000000:
        adrp_regs.add(w & 31); return 0x9F00001F
    if (w & 0x7C000000) == 0x14000000: return 0xFC000000          # B / BL
    if (w & 0xFF000010) == 0x54000000: return 0xFF00001F          # B.cond
    if (w & 0x7E000000) == 0x34000000: return 0xFF00001F          # CBZ / CBNZ
    if (w & 0x7E000000) == 0x36000000: return 0xFFF8001F          # TBZ / TBNZ
    if (w & 0x3B000000) == 0x18000000: return 0xFF00001F          # LDR literal
    m = 0xFFFFFFFF
    if (is_ldst_imm(w) or is_add_imm(w)) and ((w >> 5) & 31) in adrp_regs:
        m = 0xFFC003FF                                           # the :lo12: half of an ADRP pair
    store = is_ldst_imm(w) and ((w >> 22) & 3) == 0
    if not store: adrp_regs.discard(w & 31)                      # a register write ends its ADRP pairing
    return m


def mask_window(ws):
    regs = set()
    return [(int(w) & m, m) for w in ws for m in [mask_one(w, regs)]]


def fmt(pat):
    return " ".join(f"{v:08X}" + ("" if m == 0xFFFFFFFF else f"/{m:08X}") for v, m in pat)


def parse(pattern):
    out = []
    for p in pattern.split():
        v, _, m = p.partition("/")
        m = int(m, 16) if m else 0xFFFFFFFF
        out.append((int(v, 16) & m, m))
    return out


def matches(W, pat, anchor=0, cands=None):
    """Positions (pattern start) where the masked pattern matches. anchor = index used to seed candidates."""
    v, m = pat[anchor]
    c = np.flatnonzero((W & np.uint32(m)) == np.uint32(v)) - anchor if cands is None else cands
    c = c[(c >= 0) & (c <= len(W) - len(pat))]
    for q, (v, m) in enumerate(pat):
        if q == anchor and cands is None: continue
        c = c[(W[c + q] & np.uint32(m)) == np.uint32(v)]
    return c


def decode(pc, adrp, lo):
    adrp, lo = int(adrp), int(lo)
    if not is_adrp(adrp): return None
    rd = adrp & 31
    imm = (((adrp >> 5) & 0x7FFFF) << 2) | ((adrp >> 29) & 3)
    if imm & (1 << 20): imm -= 1 << 21
    page = (pc & ~0xFFF) + (imm << 12)
    if ((lo >> 5) & 31) != rd: return None
    imm12 = (lo >> 10) & 0xFFF
    if (lo & 0xFF800000) == 0x91000000: return page + (imm12 << (12 * ((lo >> 22) & 1)))
    if is_ldst_imm(lo): return page + (imm12 << (lo >> 30))
    return None


def decode_halfword(w):
    """(is_load, rn, offset) for LDRH/STRH Wt, [Xn, #imm] (unsigned offset), else None."""
    w = int(w); op = w & 0xFFC00000
    if op not in (0x79000000, 0x79400000): return None
    return op == 0x79400000, (w >> 5) & 31, ((w >> 10) & 0xFFF) << 1


def decode_field(ldrh, strh):
    """The field offset an LDRH and STRH share, or an error string."""
    a, b = decode_halfword(ldrh), decode_halfword(strh)
    if not a or not a[0]: return "the load word is not an LDRH (unsigned offset)"
    if not b or b[0]: return "the store word is not an STRH (unsigned offset)"
    if a[1] != b[1]: return f"different base registers (x{a[1]}, x{b[1]})"
    if a[2] != b[2]: return f"different offsets (+{a[2]:X}, +{b[2]:X})"
    return a[2]


def xrefs(W, targets):
    """{target offset: [(adrp index, lo distance)]} for ADRP + ADD/LDR/STR pairs within 8 instructions."""
    idx = np.flatnonzero((W & np.uint32(0x9F000000)) == np.uint32(0x90000000))
    a = W[idx].astype(np.int64)
    imm = (((a >> 5) & 0x7FFFF) << 2) | ((a >> 29) & 3)
    imm = np.where(imm & (1 << 20), imm - (1 << 21), imm)
    page = ((idx.astype(np.int64) * 4) & ~0xFFF) + (imm << 12)
    rd = a & 31
    want = np.array(sorted(targets), dtype=np.int64)
    hits = {t: [] for t in targets}
    for j in range(1, 9):
        ok = idx + j < len(W)
        i2, lo, pg, r = idx[ok], W[idx[ok] + j].astype(np.int64), page[ok], rd[ok]
        same = ((lo >> 5) & 31) == r
        imm12 = (lo >> 10) & 0xFFF
        add = (lo & 0xFF800000) == 0x91000000
        ldst = (lo & 0x3F000000) == 0x39000000
        t = np.where(add, pg + (imm12 << (12 * ((lo >> 22) & 1))), np.where(ldst, pg + (imm12 << (lo >> 30)), -1))
        sel = same & (add | ldst) & np.isin(t, want)
        for k in np.flatnonzero(sel):
            hits[int(t[k])].append((int(i2[k]), j))
    return hits


def best_pattern(W, hits, lo_min, hi_max, max_hits):
    best = None
    for i, j in hits[:max_hits]:
        for before in range(0, 8):
            s = i - before
            if s < 0: break
            # candidates for this window's ADRP word, computed once per (hit, before)
            av, am = mask_window(W[s:i + 1])[before]
            seed = np.flatnonzero((W & np.uint32(am)) == np.uint32(av)) - before
            for after in range(max(j + 1, lo_min - before), hi_max + 1):
                e = i + after
                ws = W[s:e]
                if any(int(x) == RET or (int(x) & 0xFC000000) == 0x14000000 for x in ws[:-1]): break  # stay in one function
                pat = mask_window(ws)
                c = matches(W, pat, anchor=before, cands=seed)
                if len(c) == 1:
                    fixed = sum(bin(m).count("1") for _, m in pat)
                    key = (before > 0, e - s, -fixed, i)
                    if best is None or key < best[0]: best = (key, s, before, before + j, pat)
                    break
    return best


def cmd_find(a):
    b, W, meta = load(a.dump)
    roots = {}
    for r in a.roots:
        n, _, off = r.partition("=")
        roots[n] = int(off, 16)
    hits = xrefs(W, set(roots.values()))
    out = []
    for name, off in roots.items():
        h = hits[off]
        print(f"# {name} main+{off:X}: {len(h)} ADRP pair(s) in .text", file=sys.stderr)
        best = best_pattern(W, h, a.min, a.max, a.hits) if h else None
        if not best:
            print(f"#   no unique window of {a.min}-{a.max} instructions", file=sys.stderr); continue
        _, s, ai, li, pat = best
        assert decode(s * 4 + ai * 4, W[s + ai], W[s + li]) == off
        out.append({"Name": name, "Offset": off, "Pattern": fmt(pat), "Adrp": ai, "Lo": li,
                    "Notes": f"Pattern found at main+{s * 4:X} on build {meta.get('Build', '?')[:16]}."})
        if CS:
            for ins in CS.disasm(b[s * 4:(s + len(pat)) * 4], s * 4): print(f"#   {ins.address:8X}  {ins.mnemonic} {ins.op_str}", file=sys.stderr)
    print(json.dumps(out, indent=2))


def cmd_check(a):
    _, W, meta = load(a.dump)
    prof = json.load(open(a.profile, encoding="utf-8-sig"))
    print(f"dump build {meta.get('Build', '?')[:16]}, profile build {prof.get('BuildId', '?')[:16]}")
    bad = 0
    for r in prof.get("Roots") or []:
        pat = parse(r["Pattern"])
        c = matches(W, pat)
        if len(c) != 1:
            print(f"{r['Name']:10} FAILED: matched {len(c)} times"); bad += 1; continue
        s = int(c[0])
        if (r.get("Kind") or "root").lower() == "field":
            f = decode_field(W[s + r["Load"]], W[s + r["Store"]])
            if isinstance(f, str):
                print(f"{r['Name']:10} FAILED: {f}"); bad += 1; continue
            same = "same as profile" if f == r["Offset"] else f"DIFFERS from profile +{r['Offset']:X}"
            print(f"{r['Name']:10} field +{f:X}  (code at main+{s * 4:X}; {same})")
            continue
        t = decode((s + r["Adrp"]) * 4, W[s + r["Adrp"]], W[s + r["Lo"]])
        same = "same as profile" if t == r["Offset"] else f"profile says main+{r['Offset']:X}"
        print(f"{r['Name']:10} main+{t:X}  (code at main+{s * 4:X}; {same})" if t is not None else f"{r['Name']:10} FAILED: does not decode")
        bad += t is None
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sp = p.add_subparsers(dest="cmd", required=True)
    f = sp.add_parser("find"); f.add_argument("dump"); f.add_argument("roots", nargs="+")
    f.add_argument("--min", type=int, default=6); f.add_argument("--max", type=int, default=16); f.add_argument("--hits", type=int, default=80)
    c = sp.add_parser("check"); c.add_argument("dump"); c.add_argument("profile")
    a = p.parse_args()
    (cmd_find if a.cmd == "find" else cmd_check)(a)
