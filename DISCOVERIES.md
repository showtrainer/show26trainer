# ShowTrainer discoveries: MLB The Show 26 (Switch) in Eden

This is everything found while building **ShowTrainer**, an offline, single-player memory trainer for MLB The Show 26 running in the Eden emulator on Windows (C# / .NET 8: WPF app plus CLI).
It is meant as a briefing for someone (or another AI) deciding what to add next. Status labels:

- **Proven:** a value was written, survived an in-game save and a full Eden restart, and showed correctly in the game.
- **Matched:** the value read from memory matched the game's screen exactly, but nobody has written to it yet.
- **Guess:** plausible but unconfirmed.

All offsets are hexadecimal. `[x]` means "read the 64-bit pointer at x". `main` is the game's main module base, which moves every launch (ASLR), so every chain starts from `main`.

---

## 1. Environment

| Item | Value |
|---|---|
| Emulator | Eden, build 467ab6441a |
| Game | MLB The Show 26 v1.0.20 |
| Title ID | `0100AA7024094000` |
| Main module build ID | `AEE20BBC6F47C0D8...` (every address below is for this build only) |
| Save file | `%APPDATA%\eden\nand\user\save\0000000000000000\<user id>\0100AA7024094000\CARR<career id>\SAVE_000` (about 3.8 MB, plus `SAVEINFO`) |
| RomFS dump | `%APPDATA%\eden\dump\0100AA7024094000\romfs` (Eden: right-click the game, then Dump RomFS) |
| Mod folder (LayeredFS) | `%APPDATA%\eden\load\0100AA7024094000\<mod name>\romfs\...` |

### How the trainer reads Eden's guest memory
1. **DRAM backing:** the largest committed `MEM_MAPPED` read/write view in Eden's process (4 GB).
2. **Software page table (primary path):** a private 1 GB allocation with 2^27 entries, covering a 39-bit address space. Each entry is `(hostPtr - VA) | typeBits`, so `host = (entry & ~0xFFF) + VA`. The right table is the one where 100% of non-zero entries decode into the DRAM backing.
3. **Fastmem arena (fallback):** a 512 GB reservation right after the backing. Its base is the reservation start aligned up to 2 MB, and `host = arena + VA`.
4. **Modules:** look for page starts whose word at +4 points to a `MOD0` header. The order is rtld, main, sdk. The build ID comes from the GNU build-id note.
5. **Heap:** the largest mapped VA run that contains no module (about 3.2 GB).
6. **Title ID:** read from `%APPDATA%\eden\log\eden_log.txt`.

---

## 2. Proven and matched memory map

### 2.1 RTTS tokens (training points)
- `[main+2C5C9D8]+12C0`, Int16, **proven**. This is the coin shown on the perks screen.
- **The Perks screen keeps its own copy of the tokens** (proven 2026-12-02). Its manager object (the perk purchase routine's x19, vtable main+21BA098)
  copies the token count to its +9E when the screen opens (main+BD3F1C), and every perk purchase writes `copy - cost` to +9E and to the record.
  So an edit made while the screen is open was lost on the next perk purchase: tokens set to 9800, the copy still said 9626, one perk bought -> record 9625.
  Attribute upgrades (e.g. Power) read the record live and are not affected (9700 - 72 = 9628).
  - The manager is `[[main+3ACE160]+10]`: that slot holds the current screen's controller (another object type on the hub), so the vtable check tells
    whether the Perks screen is open. Found by ptrscan (13 of 142 chains, all ending `[P+10]`); it held after leaving and reopening the screen and after main moved.
  - The trainer now writes the copy too while the Perks screen is open (writes and freeze ticks; profile `TokenCache`). Proven: 9800 written, a perk downgraded
    and bought back on the same screen -> 9797 in both places. Undo of a token write is refused while the screen is open.
    On an unverified build the screen can't be detected (no signature for it), so the token confirmation asks the user to leave that screen.
- The +12C0 field offset is read from code on other builds (`tokenfield` signature, 2.8). The game only reaches the record through two accessors
  (main+45C754 for reads, main+45C724 for writes) that return it through a stack slot, so every load and store reloads the base first.
- An Int32 copy exists, but it is only a display copy.
- Freezing works. The spend screen only refreshes after you leave and re-enter it; this is a known lag, deliberately left alone.

### 2.2 League player table (every player, including the RTTS player)
- **RTTS player entry:** `[main+3A88798]->[+1E98]`.
- The entry is one row of the league player table, **0xB0 bytes per player**, with about 3,300 named players. The table starts about 3,150 entries before the user (Judge is at -3134).
- **Player ID** (entry +98, u16) equals the player's row index in the table.

| Entry offset | Field | Status |
|---|---|---|
| +18 / +1C | Probably contract money | Guess |
| +25 bit 7 | Two-way player (adds the second rating badge) | **Proven**. +8B bit 0 is a derived copy that the game resets. |
| +28 u32 | Quirk bitmask (table below) | **Proven** for 12 bits; the other 7 are matched |
| +38 | Pointer to a record of small values (maybe hot zones) | Guess |
| +40 | Pointer to a record that looks like appearance data | Guess |
| +48 | Pointer to the ratings record (2.3) | Proven |
| +50 / +60 | First and last name (ASCII) | Matched |
| +72 bits 5-7 | Pitching role: 0 SP, 1 RP, 2 CP | **Proven** (RTTS then starts the player) |
| +73 bit 6 | Throws: 0 R, 1 L | Matched (22 players) |
| +74 u16 | Bits 0-8 weight (lb), bits 9-15 height (inches) | Matched |
| +76 u16 | Bits 0-6 age, bits 7-8 bats (0 R, 1 L, 2 S) | Matched |
| +84 u32 bits 7-13 | Jersey number | Matched |
| +86 bits 5-7, +87 bits 0-4 | Secondary positions C, 1B, 2B, 3B, SS, LF, CF, RF | RF **proven**; the others are decoded but not write-tested |
| +98 u16 | Player ID | Matched |
| +A2 byte | Primary position: 0 P, 1 C, 2 1B, 3 2B, 4 3B, 5 SS, 6 LF, 7 CF, 8 RF | Matched |

Write packed fields with a bit mask, never as the whole byte or word.

**Quirk bits (entry +28):**

| Bit | Quirk | Bit | Quirk |
|---|---|---|---|
| 0 | Homebody | 10 | Bad Ball Hitter |
| 1 | Road Warrior | 11 | Situational Hitter (by elimination) |
| 2 | First-Pitch Hitter | 12 | Pinch Hitter |
| 3 | Dead Red | 13 | Day Player |
| 4 | Breaking Ball Hitter | 14 | Night Player |
| 5 | Unfazed | 15 | Outlier I |
| 6 | Fighter | 16 | Outlier II |
| 7 | Pickoff Artist | 17 | Break Outlier |
| 8 | Rally Monkey (by elimination) | 18 | Table Setter |
| 9 | Stopper | | |

Proven on the RTTS player: bits 0, 1, 2, 3, 5, 6, 10, 14, 15, 16, 17 and 18. Also proven on another player's card (Rally Monkey on Ben Rice).
The card has 15 quirk slots; 14 displayed fine.

### 2.3 Ratings record (`entry+48`); same layout for every player

| Offset | Field |
|---|---|
| +00 | Stored overall at the primary position. The game doesn't recalculate it live. Secondary-position overalls are not stored here (probably calculated). |
| +01 / +02 | Contact L / R |
| +03 / +04 | Power L / R |
| +05 | Clutch |
| +06 | Sac Bunt |
| +07 | Drag Bunt |
| +08 | Vision |
| +09 | Discipline |
| +0A | Unknown |
| +0B | Durability |
| +0C | Speed (Judge 38 -> 60 **proven**) |
| +0D | Steal |
| +0E | BR Aggressiveness |
| +0F | Arm Strength |
| +10 | Arm Accuracy |
| +11 | Fielding |
| +12..+15 | Four Reaction parts. The card's Reaction is their average, rounded down. |
| +16 | Blocking |
| +17 | Pop Time |
| +28..+2F | Pitching: Stamina, Clutch, H/9 L, H/9 R, HR/9, K/9 L, K/9 R, Control (all **proven** on the RTTS player) |
| +36..+3A | Per-slot pitch "velocity rating" (Guess: never written, and it is not mph) |
| +3C..+40 | Per-slot break (Matched before and after purchases; not write-tested) |
| +42..+46 | Per-slot usage %, adds up to 100 (**Matched** league-wide, e.g. Mason Miller 52/46/2; hitters 34/33/33; the RTTS player reads 0) |
| +48.. | **Pitch-type IDs**, 3 to 5 of them, ended by FF (**Matched** on the user's in-game pitch screen, 2026-12-02). Hitters carry placeholders 00 01 02. |

**Pitch-type IDs** are the game's `PitchType` enum (RomFS `FRONTEND/RTTS/ATTRIBUTECOSTS.XML`): 00 4-Seam, 01 Sinker, 02 Curveball, 03 Slider, 04 Slurve,
05 Splitter, 06 Changeup, 07 Knuckleball, 08 2-Seam, 09 Cutter, 0A Circle Change, 0B Palmball, 0C Forkball, 0D Knuckle Curve, 0E Screwball,
0F Overhand (12-6) Curve, 10 Sweeping Curve, 11 Sweeper, 12 Vulcan Change. Checked against real arsenals (Devin Williams 0E, Hader 08, Yamamoto 00 05 02 09 01)
and the user's RTTS screen (00 03 0D 08 0A = 4-Seam, Slider, Knuckle-Curve, 2-Seam, Circle Change). A pitcher is primary P or has the two-way bit (entry +25 bit 7).

### 2.4 Stats (RTTS player)
- **Stats object:** `[[main+3A88600]+0]`, one per player.
  - **+130 u16 = the owning player's ID**. Check it against the RTTS entry +98.
  - Only `[main+3A88600]+0` and `[main+3A885F8]+4E0` lead to the user's object. Other static pointers in main (main+3A24xxx / 3A23xxx) lead to *other players'* stats objects, maybe lineup or opponents.
  - Because of that, "N pointer chains agree" is the wrong safety check here. The trainer now checks the owner player ID instead, and that held after an Eden restart.
  - The object also contains team name strings around +15A ("Baltimore" / "Orioles" / "BAL"), but the player is on NYY on screen. Meaning unknown: draft team? hometown?
  - +38..+F8 holds 24 row pointers; +118 is another pointer (unknown).
- **Season rows:** `[obj+38]`. 0x3C bytes per season, newest year first, **year u16 at row +18**.
  - A new season inserts a row at the top, so find the row by year, not by index.

| Row offset | Batting (Matched for 2026-2031) | Row offset | Pitching (Matched) |
|---|---|---|---|
| +04 u16 | AB | +10 u16 | Outs pitched (IP x 3) |
| +06 u16 | SO | +14 | H |
| +08 u16 | H | +16 u16 | SO |
| +1C | CS | +2C | ER |
| +1D | 2B | +2D | G |
| +1E | G | +2E | GS |
| +21 | HR (**proven** 52 -> 53) | +30 | HLD |
| +23 | R | +31 | HR allowed |
| +24 | RBI | +32 | L |
| +27 | SB | +34 | R |
| +28 | 3B | +35 | SV (**proven** 2029 SV) |
| +29 | BB | +37 | BB |
| | | +39 | W |

  Unexplained row bytes: +00..+03, +0A..+0F, +12, +1A, +1B, +1F, +20, +22, +25, +26, +2A, +2B, +2F, +33, +36, +38, +3A, +3B. These are candidates for HBP, SF, IBB, GIDP, BS, BF, pitch counts and so on.

- **Career table:** `[obj+120]`, all u16.

| Offset | Batting | Offset | Pitching |
|---|---|---|---|
| +08 | AB | +00 | Outs pitched |
| +0A | G | +30 | W |
| +0C | H | +32 | L |
| +0E | 2B | +34 | GS |
| +12 | 3B | +3A | SV (**proven**) |
| +14 | HR (**proven** 113 -> 114) | +3C | H |
| +16 | R | +3E | R |
| +18 | RBI | +40 | ER |
| +1A | BB | +42 | HR allowed |
| +1E | SB | +44 | BB |
| +20 | CS | +46 | SO |
| +28 | SO | +4E | BF (batters faced) |
| | | +54 | G |

  Career totals are stored separately from the season rows. Edit both, or the career screen won't match the season sums.
- **Not found:** BS (it's 0 in every season, so there is nothing to search for), batting HBP/SF/OBP inputs, and per-pitch control.

### 2.5 RTTS perks
- **Upgrade slot table:** `[main+2C53E50]+63E80`. It holds 59 perks x 4 bytes, indexed by perk ID (the order of `FRONTEND/RTTS/PERKS.XML` and `GOALS.XML`).
  - One byte per upgrade slot; `FF` = empty. Filled slots come first.
  - **Level = 1 + number of filled slots**; 4 filled = Mastered.
  - **Slot values = what that upgrade improved:**
    - `00`-`06` = one of the perk's conditions (TriggerParameter index);
    - **`07` = the main "Then my..." benefit** (proven: each `07` raises it one step, e.g. 45% -> 60% -> ... -> 90%);
    - **`08` = the first extra "+" benefit** (proven);
    - `09` = probably the second extra benefit (untested); `0A` is unknown.
  - Writing only these slot bytes is enough: the game rebuilds everything else. Base Commander set to `07 07 07 08` showed Mastered, 90% and the extra benefit. **Proven**: it survived a save and a restart.
- **Static perk records:** `[main+2280EF8] + id*0x24`. Byte 0 = number of conditions shown; bytes 1-4 = condition indexes; bytes 6-10 = pick count per condition (derived from the slots).
- **Purchase routine** at main+BD3140:
  - a filled-count getter (purchase allowed only if count ≤ 3);
  - a cost lookup;
  - tokens -= cost: `ldrh w8,[x19,#0x9e]; subs w0,w8,w9; strh w0,[x19,#0x9e]` on the perk manager's own cached copy (+9E, see 2.1), then `bl` main+440904,
    the token setter, which does `strh w20,[x8,#0x12c0]` into the token record (it then re-reads the field with `ldrh` for an achievement check);
  - `slot[count] = choice`;
  - a counter increment.
- **The 4-upgrade cap is hard-coded.** Extra Cost/Effect entries in PERKS.XML are ignored, and the storage is fixed at 4 bytes per perk.
- Perks 52 and 53 (Brick Wall, Hose Piece) are disabled by the game.

### 2.6 RomFS files (read from your own dump; never redistribute them)
- **`FRONTEND/RTTS/PERKS.XML`** is plain XML. Each of its 59 perks has:
  - Cost per upgrade, where max level = number of costs + 1;
  - 4 Desc entries;
  - TriggerParameter: 8 rows x 4 Level columns, where the column used = number of upgrades spent on that condition and value 0 = "any";
  - Effect strength per level, plus AddEffect (extra benefits);
  - UnlockCriteria (type / option / value).
- A LayeredFS mod of PERKS.XML works (`tools/perkmod.py`). **Proven:**
  - 1-token costs;
  - a 4th upgrade added to 3-upgrade perks;
  - effect strength x1.5;
  - every unlock rule replaced with "Speed >= 1". Padlocks open after the next played or simmed game.
  - `--loose-conditions` sets every condition row to its final column, so conditions start at their loosest; some perks end up with none.
- `FRONTEND/RTTS/GOALS.XML` lists perk IDs in the same order as PERKS.XML.
- Eden locks the mod file while the game runs, so close Eden before rebuilding the mod.

### 2.7 Other bits
- The user's 10-man game lineup (player IDs) sits next to the token record (token value +0x20C). There is also a 16-byte lineup table with 9 records per game.
- Real-life Yankees player IDs are 186-225, but IDs follow the original rosters (Trout = 1038, now on the Yankees).

---

### 2.8 Code signatures for the static roots (build AEE20BBC6F47C0D8, v1.0.20)

Every feature hangs off five static roots in main. The ARM64 code in main's .text that loads each one was found with capstone (every ADRP + ADD/LDR pair that decodes to the root),
then cut down to the shortest window of at least 6 instructions that stays inside one function and matches exactly once in .text.
.text is taken as main's start up to the page holding the MOD0 header (main+1C23000 here); a decoded root must land in main's .data/.bss.

Pattern format: 32-bit instruction words in hex, `word/mask` where a mask is given (mask bits set = must match). Wildcarded: ADRP immediates (`/9F00001F`),
the low-12 immediate of the ADD/LDR paired with an ADRP (`/FFC003FF`), B/BL targets (`/FC000000`), CBZ/CBNZ/B.cond offsets (`/FF00001F`).
Decode: page = (PC of the ADRP & ~0xFFF) + sign-extended imm21 << 12; root = page + the paired instruction's imm12 (ADD: << 12 if shifted; LDR/STR: << size).

| Root | Offset | Code at | ADRP / lo index | Pattern |
|---|---|---|---|---|
| tokens (`[root]+12C0`) | main+2C5C9D8 | main+43B33C | 2 / 3 | `910AE108 F900011F 90000008/9F00001F 91000108/FFC003FF F900011F 90000008/9F00001F` |
| rtts (`[[root]+1E98]`) | main+3A88798 | main+6CB004 | 0 / 1 | `90000008/9F00001F 91000108/FFC003FF F8605908 F100011F F9000028 1A9F07E0` |
| stats (`[[root]+0]`) | main+3A88600 | main+465F78 | 0 / 1 | `90000008/9F00001F 91000108/FFC003FF F9400108 B4000008/FF00001F BD413100 5E21D808` |
| perkslots (`[root]+63E80`) | main+2C53E50 | main+43B410 | 0 / 1 | `90000014/9F00001F 91000294/FFC003FF F9400288 B5000008/FF00001F AA0003F3 94000000/FC000000` |
| perkrecs (`[root]+id*24`) | main+2280EF8 | main+41693C | 0 / 2 | `90000008/9F00001F 92401E69 F9400108/FFC003FF 5280048A F841C3EB 9BAA2128` |

**Field signature** (`"Kind": "field"`): finds a field offset inside a root's record instead of a root. `Store` / `Load` are the pattern indexes of an STRH and an
LDRH (unsigned offset); both imm12 fields are wildcarded (`/FFC003FF`), and the match fails unless both use the same base register and decode to the same offset
(offset = imm12 << 1). `Root` names the record's root; on an unverified build `Rebase` swaps the last chain offset of every entry under that root whose last offset
equals the profile's `Offset`.

| Field | Offset | Code at | Store / Load index | Pattern |
|---|---|---|---|---|
| tokenfield (`[tokens]+field`, Int16) | +12C0 | main+44092C | 1 / 12 | `F94003E8 79000114/FFC003FF 36000013/FFF8001F 90000008/9F00001F F9400108/FFC003FF 39400108 34000008/FF00001F 910023E0 F90007FF 94000000/FC000000 36000000/FFF8001F F94007E8 79400108/FFC003FF` |

- The window is the token setter main+440904 (called by the perk purchase routine and by the other spend paths): `ldr x8,[sp]` (write accessor result),
  `strh w20,[x8,#0x12c0]`, ..., `ldr x8,[sp,#8]` (read accessor result), `ldrh w8,[x8,#0x12c0]`. 13 words, exactly one match in .text.
- There is **no LDRH / SUB / STRH on the record itself** anywhere in .text: all 16 LDRH and 5 STRH at +12C0 reload the base from an accessor's stack slot,
  and only two STRH/LDRH pairs within 12 instructions share a base register: the setter (main+440930 / +44095C) and a similar routine that also
  writes +12C2 (main+441024 / +44104C), each reloading x8 from a different accessor. The SUB in the purchase routine works on the cached copy at +9E;
  the add paths (main+443F18 `tokens += n`, main+443DE8, main+4448D8) load with x8 and store with x9.
- If `tokenfield` fails on an unknown build, only the tokens entry stays unresolved (the safe-to-edit dot says tokens are off); the roots are not refused.
- Token writes and freeze ticks also refuse a current value outside 0..9999 (all builds). On an unverified build the first token write of an attach asks the user
  to confirm the value read matches the screen (app dialog; CLI `--confirm-tokens N`).

- On v1.0.20 all five roots and the token field agree with the hard-coded offsets (`sigcheck`; the scan of 28.8 MB of .text takes about 35-50 ms at attach).
  `showtrainer-cli sigtest main.bin` runs the trainer's own decoder offline (hand-built words, synthetic Find/Rebase cases, then every profile signature on the dump).
- Tools: `showtrainer-cli dumpmain <file.bin>` (main's image, read-only), then `python tools/sigfind.py check <file.bin> <profile.json>`
  (do the old patterns still match?) or `find <file.bin> name=hexoffset ...` (new patterns; it reproduces the five above exactly).
- The perkrecs pattern contains `mov w10,#0x24; umaddl` (record size 0x24). The rtts code indexes the root as an **array of player pointers**:
  elements 1, 2, 3 are other real players. So a valid-looking player is not proof of the RTTS player; on an unverified build the trainer also requires the
  stats object `[[stats]+0]` to carry the same player ID at +130 (two independent signatures agreeing).
- Struct offsets after the root: +12C0 is covered by `tokenfield`. +1E98 and +63E80 are not; if a patch moves them, the guards refuse
  (player name/ID and stats owner; perk-table shape check).
- On another build the newest profile is used with the signature roots only if all five root signatures match exactly once (alternate chains are dropped, MinAgree 1).
  A broken pattern or one that matches more than once (a 2-instruction version of tokens matched 27,785 times) refuses everything.

## 3. Techniques that worked

- **Value scans** (first/next, changed/unchanged) on the hub, with the user reading numbers off the screen. This found tokens, ratings, the quirk bits and the season rows.
- **Pointer scan** from main's static data to a heap address, then checking the chains across an Eden restart.
- **Searching for values from a screenshot:** for example, a whole season's batting line searched as fixed byte offsets in the known 0x3C rows. Multiple seasons plus the career total remove coincidences.
- **Eden's GDB stub** (Configure > Debug > Enable GDB stub, port 6543): `tools/gdbwatch.py` is a small GDB remote-protocol client with capstone disassembly.
  - A write watchpoint (`Z2`) on the token value during a perk purchase led straight to the purchase routine and the perk table, after value and bit-pattern searches had all failed.
  - Eden quirks:
    - `D` (detach) is unsupported and leaves the game paused, so always continue (`c`) and close the socket.
    - With the stub on, every boot waits on a black screen until a debugger connects and continues.
- **Diffing whole regions before and after an in-game action**, such as buying an upgrade, to find what changed.
- **Persistence testing:** write, check the screen, save in-game, confirm the `SAVE_000` file time changed, fully restart Eden, then read it again.
  - **One in-game save never reached disk**, so always check the file time.

## 4. Dead ends (so nobody repeats them)

- **Perks as one byte per perk in grid order** (strides 1-512, levels or upgrade counts, from 0 or 1), as u64 per-level bitmasks, or as packed 2-7 bit fields: nothing was found. The answer was per-slot "what was upgraded" bytes, found only with the debugger.
- **The team is not in the player entry** or its +38/+40/+48 records. Searches for roster lists of player IDs only found game lineups.
- A purchase rewrites millions of heap bytes, including what looks like compressed data. Whole-heap diffs are too noisy unless you narrow them first.
- Equipment boosts need online packs, so they were dropped.

## 5. Safety rules the trainer follows

- Offline and single-player only.
- Before a write: back up the save folder and check the copy (automatic before the first write of each session; a failed backup blocks the write), re-resolve the chain, and check guards (the year word for season rows, the owner player ID for stats, name and ID for the player entry, a filled pitch slot for pitch entries).
- One write at a time: a lock shared by every write path (tabs, background jobs, freezes, undo).
- A season stat and its linked career total are written together; if the total is refused, the season value is written back.
- Write only on the RTTS hub. During loading or games, pointers can read zero or point at the wrong record, so the guards refuse.
- Write packed fields with masks. Every write is re-read, logged, and can be undone (History tab).
- Never redistribute game files (PERKS.XML or any other RomFS content).

## 6. Not found yet / open ideas

- **Team / rosters:** where a player's team lives (not the entry). Try a changed-value scan around a trade or roster move, or follow the stats object's team strings.
- **Contracts and money:** entry +18 / +1C are suspects.
- **Hot/cold zones:** maybe the entry +38 record.
- **Pitch repertoire:** pitch types, usage % and break are matched (2.3). Still open: velocity in mph, control per pitch, and whether writing the type IDs changes a player's arsenal.
- **Secondary-position overalls:** probably calculated.
- **BS (blown saves), HBP, SF, IBB:** probably among the unexplained season-row bytes. They need a season where they are non-zero.
- **Other players' stats:** each player has a stats object, carrying its player ID at +130. Map player ID -> stats object, for example via the main+3A24xxx chains or a search for the ID at +130.
- **Progression locks:** stop the game from lowering edited ratings. The trainer can already re-apply remembered edits.
- **Game updates:** the five static roots now have code signatures (2.8). Untested on a real patch; struct offsets after the roots are not covered.
- **Atmosphere cheat export:** written, but never tested inside Eden. The token freeze's loading-screen pause is also untested in real use.
