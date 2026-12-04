"""Builds an Eden (LayeredFS) mod of RTTS PERKS.XML from your own RomFS dump.

The game file is never committed: this script reads it from your dump and writes the modded copy
into Eden's mod folder. Everything outside the edited values is kept byte for byte.

usage: python tools/perkmod.py <dump PERKS.XML> <output PERKS.XML> [--no-extra] [--boost 1.5] [--no-unlock] [--cost 1]
"""
import argparse, re, sys, xml.etree.ElementTree as ET

ap = argparse.ArgumentParser()
ap.add_argument("src"); ap.add_argument("dst")
ap.add_argument("--no-extra", action="store_true", help="don't add a 4th upgrade to 3-upgrade perks")
ap.add_argument("--boost", type=float, default=1.5, help="multiply Effect strengths (1 = unchanged)")
ap.add_argument("--cap", type=int, default=100, help="highest Effect strength after boosting")
ap.add_argument("--no-unlock", action="store_true", help="keep unlock requirements")
ap.add_argument("--cost", type=int, default=1, help="token cost of every upgrade (0 = unchanged)")
ap.add_argument("--keep-unlock-type", action="store_true",
                help="only lower unlock values; by default every requirement becomes 'Speed attribute >= 1' (type 5, option 12), "
                     "because records, awards and minors-only events can't be made easier by lowering their value")
ap.add_argument("--loose-conditions", action="store_true",
                help="every condition starts at the last step of its own row (as if fully upgraded), e.g. '0 outs' -> 'any out', "
                     "'this inning and later: 8' -> 6. Uses only values the game already lists for that condition")
a = ap.parse_args()

raw = open(a.src, "rb").read()
text = raw.decode("utf-8")
nl = "\r\n" if "\r\n" in text else "\n"
changes = []

def fix_perk(m):
    blk = m.group(0)
    name = re.search(r'<Perk name="([^"]*)"', blk).group(1)
    if 'disabled="1"' in blk.split(">", 1)[0]:
        return blk
    costs = re.findall(r'<Cost upgrade="(\d+)" respec="(\d+)"/>', blk)
    effects = re.findall(r'(\t*)<Effect id="(\d+)" strength="(\d+)"/>', blk)

    if not a.no_extra and len(costs) == 3:
        # 4th upgrade: cost line, effect line, description, and the 4th column of every trigger parameter.
        last_cost = re.findall(r'(\t*)<Cost upgrade="(\d+)" respec="(\d+)"/>', blk)[-1]
        ind, up, rs = last_cost
        blk = blk.replace(f'{ind}<Cost upgrade="{up}" respec="{rs}"/>{nl}\t\t<TriggerParameter>',
                          f'{ind}<Cost upgrade="{up}" respec="{rs}"/>{nl}{ind}<Cost upgrade="{int(up) + 5}" respec="{rs}"/>{nl}\t\t<TriggerParameter>', 1)
        descs = re.findall(r'<Desc text="([^"]*)"/>', blk)
        if len(descs) == 4 and descs[3] == "":
            i = blk.rfind('<Desc text=""/>')
            blk = blk[:i] + f'<Desc text="{descs[2]}"/>' + blk[i + len('<Desc text=""/>'):]
        def fill(tp):
            lv = re.findall(r'<Level id="(\d+)"/>', tp.group(0))
            if len(lv) != 4: return tp.group(0)
            s = tp.group(0); i = s.rfind(f'<Level id="{lv[3]}"/>')
            return s[:i] + f'<Level id="{lv[2]}"/>' + s[i + len(f'<Level id="{lv[3]}"/>'):]
        blk = re.sub(r'<TriggerParameter>.*?</TriggerParameter>', fill, blk, flags=re.S)
        changes.append(f"{name}: 4th upgrade added")
    effects = re.findall(r'(\t*)<Effect id="(\d+)" strength="(\d+)"/>', blk)
    ncost = len(re.findall(r'<Cost ', blk))
    if not a.no_extra and len(effects) < ncost and effects:
        ind, eid, st = effects[-1]
        old = f'{ind}<Effect id="{eid}" strength="{st}"/>'
        i = blk.rfind(old)
        blk = blk[:i + len(old)] + f'{nl}{ind}<Effect id="{eid}" strength="{int(st) + 10}"/>' + blk[i + len(old):]
        changes.append(f"{name}: effect level {len(effects) + 1} added ({int(st) + 10})")

    if a.loose_conditions:
        # TriggerParameter rows hold one value per upgrade count of that condition; give every count the final value.
        def loosen(tp):
            s = tp.group(0); lv = re.findall(r'<Level id="(\d+)"/>', s)
            return re.sub(r'<Level id="\d+"/>', f'<Level id="{lv[-1]}"/>', s) if lv else s
        before = blk
        blk = re.sub(r'<TriggerParameter>.*?</TriggerParameter>', loosen, blk, flags=re.S)
        if blk != before: changes.append(f"{name}: conditions start loosest")
    if a.boost != 1:
        def boost(e):
            v = min(a.cap, int(round(int(e.group(2)) * a.boost / 5.0)) * 5)
            return f'<Effect id="{e.group(1)}" strength="{v}"/>'
        blk = re.sub(r'<Effect id="(\d+)" strength="(\d+)"/>', boost, blk)
    if not a.no_unlock and a.keep_unlock_type:
        blk = re.sub(r'(<UnlockCriteria [^>]*value=")[0-9.]+(")', r'\g<1>1.000000\g<2>', blk)
    elif not a.no_unlock:
        crit = list(re.finditer(r'(\t*)<UnlockCriteria [^>]*/>(\r?\n)?', blk))
        if crit:
            ind = crit[0].group(1)
            easy = f'{ind}<UnlockCriteria type="5" option="12" value="1.000000" text="Raise your Speed attribute to 1 (ShowTrainer Perks mod)"/>{nl}'
            blk = blk[:crit[0].start()] + easy + blk[crit[-1].end():]
    if a.cost > 0:
        blk = re.sub(r'(<Cost upgrade=")\d+(")', rf'\g<1>{a.cost}\g<2>', blk)
    return blk

out = re.sub(r'<Perk .*?</Perk>', fix_perk, text, flags=re.S)
ET.fromstring(out)  # must still parse
import os
os.makedirs(os.path.dirname(os.path.abspath(a.dst)), exist_ok=True)
open(a.dst, "wb").write(out.encode("utf-8"))
print(f"{len(changes)} structural changes; boost x{a.boost} (cap {a.cap}); unlock -> 1: {not a.no_unlock}; cost -> {a.cost or 'unchanged'}")
for c in changes: print("  " + c)
