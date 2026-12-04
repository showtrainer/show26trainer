"""Minimal GDB remote-protocol client for Eden's GDB stub (AArch64 guests). Read-only research tool:
it never writes guest memory or registers. Only one debugger can be connected to Eden at a time.

usage:
  python tools/gdbwatch.py status                  connect, report the stop state, resume, detach
  python tools/gdbwatch.py resume                  resume the game if the stub is holding it, then detach
  python tools/gdbwatch.py watch <hex VA> [len] [--steps N] [--log FILE]
        set a write watchpoint, resume, wait for the game to write there, then log registers,
        the code around PC and the caller, single-step N instructions (default 400) logging every
        store with its target address and value, remove the watchpoint, resume, detach.
"""
import socket, sys, time, struct, argparse

try:
    import capstone
    CS = capstone.Cs(capstone.CS_ARCH_ARM64, capstone.CS_MODE_ARM)
    CS.detail = True
except Exception:
    CS = None


class Gdb:
    def __init__(self, port=6543, host="127.0.0.1", timeout=10):
        self.s = socket.create_connection((host, port), timeout=timeout)
        self.s.settimeout(timeout)
        self.buf = b""
        self.noack = False

    def _raw_recv(self):
        d = self.s.recv(65536)
        if not d: raise ConnectionError("stub closed the connection")
        self.buf += d

    def send(self, data, expect_reply=True):
        pkt = b"$" + data.encode() + b"#" + b"%02x" % (sum(data.encode()) & 0xFF)
        for _ in range(3):
            self.s.sendall(pkt)
            if self.noack: break
            while not self.buf: self._raw_recv()
            c, self.buf = self.buf[:1], self.buf[1:]
            if c == b"+": break
            if c != b"-": self.buf = c + self.buf; break
        return self.recv() if expect_reply else None

    def recv(self, timeout=None):
        old = self.s.gettimeout()
        if timeout is not None: self.s.settimeout(timeout)
        try:
            while True:
                i = self.buf.find(b"$")
                if i >= 0:
                    j = self.buf.find(b"#", i)
                    if j >= 0 and len(self.buf) >= j + 3:
                        body = self.buf[i + 1:j]; self.buf = self.buf[j + 3:]
                        if not self.noack: self.s.sendall(b"+")
                        return self._unescape(body).decode(errors="replace")
                self._raw_recv()
        finally:
            self.s.settimeout(old)

    @staticmethod
    def _unescape(b):
        out = bytearray(); i = 0
        while i < len(b):
            c = b[i]
            if c == 0x7D: out.append(b[i + 1] ^ 0x20); i += 2
            elif c == 0x2A and out:  # run-length encoding
                n = b[i + 1] - 29; out += bytes([out[-1]]) * n; i += 2
            else: out.append(c); i += 1
        return bytes(out)

    def interrupt(self):
        self.s.sendall(b"\x03")
        return self.recv()

    def regs(self):
        r = self.send("g")
        b = bytes.fromhex(r[:33 * 16 + 8])
        x = list(struct.unpack("<33Q", b[:33 * 8]))
        return {"x": x[:31], "sp": x[31], "pc": x[32], "cpsr": struct.unpack("<I", b[33 * 8:33 * 8 + 4])[0]}

    def mem(self, addr, n):
        out = b""
        while n > 0:
            k = min(n, 0x800)
            r = self.send(f"m{addr:x},{k:x}")
            if not r or r.startswith("E"): return None
            out += bytes.fromhex(r); addr += k; n -= k
        return out


def dis(g, addr, n_insn, mark=None):
    code = g.mem(addr, n_insn * 4)
    if code is None: return [f"  {addr:016X}  <unreadable>"]
    if CS is None: return [f"  {addr + i:016X}  {code[i:i+4].hex()}" for i in range(0, len(code), 4)]
    lines = []
    for ins in CS.disasm(code, addr):
        lines.append(f"{'=>' if ins.address == mark else '  '}{ins.address:016X}  {ins.mnemonic:8} {ins.op_str}")
    return lines


def store_target(ins, r):
    """For a store instruction, the effective address and the value stored (before it executes)."""
    if not ins.mnemonic.startswith(("str", "stp", "stur", "stlr", "stxr")): return None
    ops = ins.operands
    mem = next((o for o in ops if o.type == capstone.arm64.ARM64_OP_MEM), None)
    if mem is None: return None
    def reg(rid):
        name = ins.reg_name(rid)
        if name in ("sp", "wsp"): return r["sp"]
        if name in ("xzr", "wzr"): return 0
        if name and name[0] in "xw" and name[1:].isdigit(): return r["x"][int(name[1:])]
        return None
    base = reg(mem.mem.base)
    if base is None: return None
    ea = base + mem.mem.disp
    if mem.mem.index: ea += reg(mem.mem.index) or 0
    vals = [reg(o.reg) for o in ops if o.type == capstone.arm64.ARM64_OP_REG]
    return ea & 0xFFFFFFFFFFFFFFFF, vals


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cmd", choices=["status", "resume", "watch"])
    ap.add_argument("addr", nargs="?")
    ap.add_argument("length", nargs="?", type=int, default=2)
    ap.add_argument("--steps", type=int, default=400)
    ap.add_argument("--wait", type=int, default=600, help="seconds to wait for the watchpoint")
    ap.add_argument("--log", default="gdbwatch.log")
    ap.add_argument("--port", type=int, default=6543)
    a = ap.parse_args()
    log = open(a.log, "w", encoding="utf-8")
    def out(s=""): print(s); log.write(s + "\n"); log.flush()

    g = Gdb(a.port)
    sup = g.send("qSupported:swbreak+;hwbreak+")
    out(f"stub: {sup}")
    st = g.send("?")
    out(f"stop state: {st}")

    if a.cmd == "status":
        pass
    elif a.cmd == "watch":
        va = int(a.addr, 16)
        if not st.startswith(("T", "S")): out(f"interrupt: {g.interrupt()}")
        r = g.send(f"Z2,{va:x},{a.length:x}")
        out(f"set write watchpoint at {va:X} len {a.length}: {r!r}")
        if r != "OK":
            out("The stub refused the watchpoint; nothing else was changed.")
            resume_and_close(g); return
        before = g.mem(va, a.length)
        out(f"value before: {before.hex() if before else '?'}  -- now buy one perk upgrade in the game")
        g.send("c", expect_reply=False)
        stop = g.recv(timeout=a.wait)
        out(f"stopped: {stop}")
        r = g.regs()
        out("registers: " + " ".join(f"x{i}={v:X}" for i, v in enumerate(r["x"])) + f" sp={r['sp']:X} pc={r['pc']:X}")
        after = g.mem(va, a.length)
        out(f"value now: {after.hex() if after else '?'}")
        pc, lr = r["pc"], r["x"][30]
        out(f"\ncode around PC {pc:X}:"); [out(l) for l in dis(g, pc - 0x100, 0x60, mark=pc)]
        out(f"\ncaller around LR {lr:X}:"); [out(l) for l in dis(g, lr - 0x80, 0x40, mark=lr)]
        g.send(f"z2,{va:x},{a.length:x}")
        out(f"\nsingle-stepping {a.steps} instructions; stores are listed with their target:")
        for n in range(a.steps):
            r = g.regs(); pc = r["pc"]
            code = g.mem(pc, 4)
            ins = next(CS.disasm(code, pc), None) if CS and code else None
            text = f"{ins.mnemonic} {ins.op_str}" if ins else (code.hex() if code else "?")
            st_ = store_target(ins, r) if ins else None
            out(f"{n:4} {pc:016X}  {text}" + (f"    STORE -> {st_[0]:X}  values {[hex(v) for v in st_[1] if v is not None]}" if st_ else ""))
            rep = g.send("s")
            if not rep.startswith(("T", "S")): out(f"step stopped: {rep}"); break
        out("\nresuming the game")
    resume_and_close(g)
    out("resumed and disconnected")


def resume_and_close(g):
    # Eden's stub doesn't support 'D' (detach): it answers empty and leaves the game paused.
    # Continue, then close the socket; the game keeps running.
    g.send("c", expect_reply=False)
    time.sleep(1.0)
    g.s.close()


if __name__ == "__main__":
    main()
