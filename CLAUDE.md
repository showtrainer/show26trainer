# CLAUDE.md: ShowTrainer (MLB The Show 26 memory trainer for Eden)

An offline, single-player memory trainer for **MLB The Show 26 (Switch)** running in the **Eden emulator** on Windows. Built with C# / .NET 8, WPF app plus CLI. README.md has the user-facing overview; this file is the working context for Claude.

## Ground rules (from the user, always apply)
- **Offline and single-player only.**
- **Work incrementally and ask the user for in-game values.** Ask for concrete numbers or screenshots. Don't jump ahead to features they haven't chosen.
- **Every game write:**
  1. Get the user's explicit OK for that write.
  2. Back up the save first: copy the save folder to `backups/<yyyyMMdd_HHmmss>_<label>`, then check the copy with `diff -r`.
  3. Read the current value through the guards.
  4. Write, then re-read, and diff the player entry or record.
  5. The user checks the screen and saves in-game. **Verify that the SAVE_000 file time actually changed**, because one save didn't reach disk.
  6. Full Eden restart, then verify again. "Proven" / `VerifiedPersists` means the value survived that save and restart.
- Write only while the user is **on the hub**. During loading or in games, the pointers can read zeros or disagree; the guards refuse, which is correct.
- The folder is a local git repo (set up 2026-11-27 at the user's request). Commit only when the user asks, and never push without their OK. Keep the user's email and personal info out of anything external, including commits and pushed files.
- The user said **not** to fix the token-freeze display lag (the spend screen refills only after you leave and re-enter it).
- If ShowTrainer.exe is running it blocks the build; ask the user to close it. To compile-check meanwhile: `dotnet build src/ShowTrainer.App/ShowTrainer.App.csproj -c Release -o <scratch dir>` (the CLI project builds fine while the app runs).
- Python on this machine needs `export PYTHONIOENCODING=utf-8` to print player names (cp1252 errors otherwise). Don't run capstone scripts with `python -I`: capstone is in the user site-packages and `-I` hides it.
- Claude's shell does not see the app's current log: `%LOCALAPPDATA%\ShowTrainer\logs\trainer.log` showed only lines up to 2026-12-01 while the app was logging on 12-02 (sandbox view, or the file write failing; not investigated). Ask the user for a Log tab screenshot instead.
- Read-only live checks are quickest with a throwaway console project in the scratchpad that references `ShowTrainer.Core` (attach with `TrainerContext`, set `ProfileDir` to the repo's `profiles`).
- **Root signatures after a game update:**
  1. `showtrainer-cli dumpmain <file.bin>` (read-only; writes the image plus `<file>.bin.json` with the MOD0 offset).
  2. `python tools/sigfind.py check <file.bin> profiles/<profile>.json` shows which old patterns still match exactly once.
  3. `python tools/sigfind.py find <file.bin> tokens=<hex> rtts=<hex> ...` makes new patterns in the profile `Roots` format once the roots are known.
     A root that no signature finds must first be found again (pointer scan or GDB watch).
  `find` reproduced all 5 current patterns exactly (about 10 s). Format and patterns: DISCOVERIES.md 2.8.
  4. The sixth signature, `tokenfield` (Kind "field", Store/Load indexes), finds the token field offset (+12C0) from the token setter at main+440904. `find` doesn't make field patterns; `sigfind.py check` and `showtrainer-cli sigtest main.bin` do check them. If it fails on a new build, only tokens go unresolved.

## Build / run
```powershell
dotnet build ShowTrainer.sln -c Release
src\ShowTrainer.App\bin\Release\net8.0-windows\ShowTrainer.exe
src\ShowTrainer.Cli\bin\Release\net8.0-windows\showtrainer-cli.exe detect
```
- The CLI commands are `detect`, `sigcheck` (roots by offset vs code signature), `check`, `set`, `export`, `cheatsim`, `players`, `pinfo`, `pset`, `perks`, `perkset "<perk>" s1,s2,s3,s4 --backed-up`, `psnap`, `pdiff`, `prestore`, `leaguesnap`, `leaguediff`, `leaguecsv`, `myedits`, `pdump`, and the scan commands `near`, `seq` (value run, `?` = any), `sparse` (results alone in quiet 4 KB pages), `around` (results with given byte values nearby), `seqany` (every stride 1..N in one pass), `bitpack` (packed bit fields), `peek` (read a list of addresses), `first`, `next`, `results`, `group`, `ptrscan`, `ptrcheck` and `hexdump`.
- CLI writes back up the save automatically (once per run) and are refused if that fails; `--backed-up` now means "skip the automatic backup".
- `pset "<full name>" "<field>" <value> --backed-up` needs exactly one name match. The field is a rating (0-99) or a setting label (`"Quirk: Dead Red" on`, `"Pitching role" CP`, `"Secondary RF" 1`, `"Two-way player" 1`, `"Primary position" RF`).
- After editing the profile, copy `profiles/*.json` to the app's `bin/.../profiles`.
- **GitHub:** `showtrainer/show26trainer` (remote `origin`, branch `main`; the repo uses Git Credential Manager). Release v1.0 published 2026-11-27.
  To build a release: `dotnet publish src/ShowTrainer.App/ShowTrainer.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o release/ShowTrainer`.
  Then add `release/ShowTrainer/README.txt` and zip with `C:\Windows\System32\tar.exe -a -c -f ShowTrainer-vX.Y-win-x64.zip ShowTrainer`. PowerShell 5.1 zips use backslash paths, so don't use them. `release/` is gitignored.
- App data (logs, sessions, `snapshots/`, `save-backups/`, `edit-memory/`, `league/`) lives in `%LOCALAPPDATA%\ShowTrainer`. Documents is OneDrive-redirected, and old logs and one backup remain in `Documents\ShowTrainer` on OneDrive.

## Environment and ids
- **Eden build:** 467ab6441a. **Game:** v1.0.20. **Title ID:** `0100AA7024094000`. **Main build ID:** `AEE20BBC6F47C0D8`.
- Main and heap move on every launch (ASLR). Chains starting from main survive this.
- **Save file:** `%APPDATA%/eden/nand/user/save/0000000000000000/37C05B2D6B76AC1944AB5DC5D0FAA6D5/0100AA7024094000/CARR00000000A74E327E/SAVE_000`
- **Guest memory discovery** (see README):
  - A software page table is the primary path; the fastmem arena is the fallback.
  - Modules are found through MOD0 headers.
  - The heap is the largest VA run without modules.
  - The title ID is read from `eden_log.txt`.

## Code map
| File | What it does |
|---|---|
| `src/ShowTrainer.Core/Guest/*` | GuestLocator, GuestMemory (Read/Write/Refresh) and TitleInfo |
| `src/ShowTrainer.Core/Scan/*` | ScanEngine, GroupScanner and FreezeService. `TryWrite` applies `Mask`: it keeps the other bits and refuses values that don't fit. |
| `src/ShowTrainer.Core/Session/AddressEntry.cs` | Entry model: Pointer chain, `Mask` (byte?), `Own(raw)` to pull the masked value out, `Row` (SeasonRow: Year, YearOffset, Stride, MaxRows 24), Copy type and guards. `Owner` (OwnerCheck): count only chains whose record has the RTTS player's ID |
| `src/ShowTrainer.Core/Resolve/PointerScanner.cs` | PointerResolver. `CheckForWrite` resolves the chain, checks how many pointers agree, finds the season row by year (exactly one match) and then runs the guards. `RowShift` gives the offset used for export. |
| `src/ShowTrainer.Core/Resolve/PlayerTable.cs` | League player table: `All`, `Find`, `Recheck`, `Read`, `Write`, `IsUser`. `Fields` = ratings record bytes (incl. +00 overall); `EntryFields` = masked settings in the 0xB0 entry (primary, role, two-way, secondaries, 19 quirks) with `Label` and `ProvenOnUser`. Writes re-read and record to an `EditHistory`. |
| `src/ShowTrainer.Core/Resolve/PerkTable.cs` | RTTS perk upgrade slots: `Locate`/`Read`/`Validate`, `Conditions` (per-perk records), `SlotLabel`, `WriteSlots` (guarded, re-read, adds an EditRecord for undo). `MaxBenefit` = 07 07 07 08; perks 52/53 are disabled. |
| `src/ShowTrainer.App/MainWindow.Perks.cs` | Perks tab: 59 perks with 4 upgrade dropdowns, filter, Max benefit (selected / all shown), Apply (re-read, confirm list, backup prompt, History) and Discard. Loads on attach. |
| `tools/gdbwatch.py` | Read-only GDB-RSP client for Eden's stub: `status`, `resume`, `watch <VA>`. Eden doesn't support `D` (detach): always continue, then close the socket. |
| `src/ShowTrainer.Core/Resolve/PlayerSnapshot.cs` | Per-player snapshot by field name (ratings + settings, never pointers): `Take`, `Compare`, `Restore`; league `TakeAll` / `SaveAll` / `LoadAll` |
| `src/ShowTrainer.Core/Session/EditMemory.cs` | Persistent per-career edit memory (`edit-memory/<RTTS player name>.json`): every player write/undo from the app or CLI updates it via `EditHistory.Recorded`; `Status` shows kept / changed by the game; `Reapply` writes changed ones back. Editing back to the game's original value forgets the edit. |
| `src/ShowTrainer.Core/Session/EditHistory.cs` | Per-launch write history with guarded undo: revalidates the target, refuses if the bytes changed since or a later edit overlaps. `FreezeService.History` holds it; Targets writes record there too. |
| `src/ShowTrainer.Core/Export/AtmosphereCheats.cs` | Atmosphere cheat export. Masked entries are skipped; row entries are shifted by RowShift. |
| `src/ShowTrainer.Core/Session/SaveBackup.cs` | Save backup |
| `src/ShowTrainer.Core/Session/AutoBackup.cs` | One per attach (`TrainerContext.Backup`, static `Current`). Every write path calls `AutoBackup.Gate()` before changing memory: the first write backs up, a failed backup blocks. Manual backup = `MarkDone`, CLI `--backed-up` = `Skip`. |
| `src/ShowTrainer.Core/Session/WriteLock.cs` | One write at a time across tabs, jobs, freezes and undo. Lock order: WriteLock, EditHistory, EditMemory. |
| `src/ShowTrainer.Core/Resolve/SignatureResolver.cs` | Root signatures: `SignatureResolver` (scan .text = main..MOD0 page, decode ADRP+ADD/LDR), `RootResolver` (Known / Unverified / Refused; `For(l)`, `Root(l, name)`, `WriteGate`, `CheckPlayerAndStats`, `Rebase`). Profile `Roots` table + `Pointer.Root` names. |
| `src/ShowTrainer.Core/Resolve/EditSafety.cs` | `Probe`: the checks a write runs (player name/ID, stats owner +130, tokens at `RootResolver.TokenField`), for the status-bar dot |
| `src/ShowTrainer.Core/Resolve/TokenGuard.cs` | Tokens entry: current value must be 0..9999 before any write/freeze tick (in `CheckForWrite`); `PerkScreen` finds the Perks screen's token copy (+9E) so `FreezeService` writes it too; on an unverified build the first token write per attach needs `Confirm` (app dialog in `ConfirmWrite`, CLI `--confirm-tokens N`), remembered in `GameRoots.TokensConfirmed` |
| `src/ShowTrainer.Cli/SigTest.cs` | `sigtest [main.bin] [profile]`: offline decoder self-test (STRH/LDRH words, Find, Rebase, TokenGuard) and every profile signature on a dump |
| `src/ShowTrainer.Core/Resolve/Pitches.cs` | Pitch arsenal from the ratings record (+36 velo, +3C break, +42 usage, +48 type IDs ended by FF), `CheckSlot` guard for `AddressEntry.PitchSlot` entries |
| `src/ShowTrainer.App/MainWindow.Jobs.cs` / `MainWindow.Safety.cs` | `RunJob` (background job, one at a time, Cancel, logs "Job X: N ms; longest UI stall M ms"), `BuildWarning`; the safe-to-edit dot (`EditAllowed` binds the six Apply buttons) |
| `src/ShowTrainer.Cli/Program.cs` | CLI |
| `src/ShowTrainer.App/MainWindow*.cs/.xaml` | Tabs: Targets (`MainWindow.Targets.cs`), Players (`MainWindow.Players.cs`: ratings grid with fill and `+5`/`-5` values, settings panel, snapshots, auto-snapshot before the first edit to each player), My edits and League (`MainWindow.League.cs`: edit memory, league snapshot/compare, CSV), History (`MainWindow.History.cs`: undo) and Scanner. Players tab also has a position filter, sort by overall, and Copy ratings from (types another player's values, writes nothing). The timer ticks `Tick()` and `RefreshRatings()`. |
| `profiles/0100AA7024094000_AEE20BBC6F47C0D8.json` | The live profile, 222 entries (tokens, pitching, pitches, positions, quirks, pitching and batting stats 2026-2031 plus career). It loads only for this exact build ID. |
| `sessions/` | Scan results and test sessions: `rtts_candidates.json`, `positions_test.json`, `twoway_test.json`, `quirk_test.json` |
| `exports/AEE20BBC6F47C0D8.txt` | Atmosphere cheats, 11 entries. `cheatsim` matched all 11. |
| `backups/` | One timestamped copy of the save folder before each write |

## Proven memory map (build AEE20BBC6F47C0D8)
### Tokens
- `[main+2C5C9D8]+12C0`, Int16, Stored.
- The Int32 copy found by `TokenAllocation` is display only.

### RTTS player entry
The entry is at `[main+3A88798]->[+1E98]`. It is one row of the league player table, which has **0xB0 bytes per entry**. The table starts about 3,150 entries before the user (Judge −3134, Rice −3131) and holds about 3,300 named players.

| Offset | Field |
|---|---|
| +18 / +1C | Probably contract money; not tested |
| +25 bit 7 | **Two-way setting**: Stored, proven, confirmed in games. +8B bit 0 is a calculated copy that the game resets. |
| +28 u32 | **Quirk bitmask**: see the next table. 14 quirks displayed fine; the card has 15 slots. |
| +38 / +40 | Pointers to other records. +38 holds small values (maybe hot zones); +40 looks like appearance data. |
| +48 | Pointer to the ratings record |
| +50 / +60 | First and last name |
| +72 bits 5–7 | Pitching role: 0 SP, 1 RP, 2 CP. Proven: user set to SP, and RTTS starts them. |
| +73 bit 6 | Throws: 0 R, 1 L (read-only; 22 players matched) |
| +74 u16 | Bits 0–8 weight (lb), bits 9–15 height (inches) (read-only) |
| +76 u16 | Bits 0–6 age (game year 2030), bits 7–8 bats: 0 R, 1 L, 2 S (read-only) |
| +84 u32 bits 7–13 | Jersey number (read-only; Trout #27 matches his card) |
| +84 u32 bits 21–28 | Secondary positions C, 1B, 2B, 3B, SS, LF, CF, RF (byte +86 bits 5–7, byte +87 bits 0–4). RF is proven; the others aren't write-tested. |
| +98 | Player ID (user: 06 0D = 3334). Equals the player's row in the league table. |
| +A2 | Primary position: 0 P, 1 C, 2 1B, 3 2B, 4 3B, 5 SS, 6 LF, 7 CF, 8 RF |

**Team is not in the entry or its +38/+40/+48 records.** Searches for roster lists of player IDs (u16/u32, and by row) found only game lineups: heap+9AD7315C holds the user's 10-man lineup next to the token record, and a 16-byte lineup table has 9 records per game. The real-life Yankees IDs sit at 186–225, but IDs follow the original rosters (Trout 1038 is on the Yankees now). Next idea: follow pointers one level deeper, or do a changed-value scan around a roster move. `pdump` and `near` (CLI) help.

Packed fields must be written with a mask, never as the whole byte or word (+A2 is the only exception). Profile guards: name letters, ID 06/0D, primary 0.

**Quirk bits (+28)**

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

- The user has 12 quirks: bits 0, 1, 2, 3, 5, 6, 10, 14, 15, 16, 17, 18. They survived a save and restart and are `VerifiedPersists`.
- The other 7 quirk entries aren't save-tested.

### Ratings record (entry +48)
The same layout holds for every player.

| Offset | Field |
|---|---|
| +00 | Stored overall at the primary position. The game doesn't recalculate it live. |
| +01 / +02 | Contact L / R |
| +03 / +04 | Power L / R |
| +05 | Clutch |
| +06 | Sac Bunt |
| +07 | Drag Bunt |
| +08 | Vision |
| +09 | Discipline |
| +0A | Unknown |
| +0B | Durability |
| +0C | Speed |
| +0D | Steal |
| +0E | BR Agg |
| +0F | Arm Str |
| +10 | Arm Acc |
| +11 | Fielding |
| +12..+15 | The four Reaction parts. The card's Reaction is their average, rounded down. |
| +16 | Blocking |
| +17 | Pop Time |
| +28..+2F | Pitching: Stamina, Clutch, H/9 L, H/9 R, HR/9, K/9 L, K/9 R, Control |
| +36.. / +3C.. / +42.. | Per pitch slot: velocity rating (guess), break, usage % (sums to 100) |
| +48.. | Pitch-type IDs, 3-5, ended by FF (game `PitchType` enum: 00 4S, 01 SI, 02 CU, 03 SL, 04 Slurve, 05 SPL, 06 CH, 07 KN, 08 2S, 09 CUT, 0A Circle CH, 0B Palm, 0C Fork, 0D KC, 0E Screw, 0F 12-6, 10 Sweeping CU, 11 Sweeper, 12 Vulcan). User: 00 03 0D 08 0A, confirmed on screen 2026-12-02. |

- The user's pitching block is reached through `[main+3A88798]->[+1E98]->[+48]->+28`. All attributes are 99.
- **Judge Speed 38→60** is proven Stored.

### Stats
- **Stats object** `[[main+3A88600]+0]`: per player. Its **player ID (u16) is at +130**; the user's is 3334, the same as entry +98.
  - Only `[main+3A88600]+0` and `[main+3A885F8]+4E0` reach the user's object. The other alt chains (main+3A24xxx / 3A23xxx) reach other players' stats objects. That is why the old "3 chains agree" rule refused every stats write on the hub.
  - Since 2026-12-02, stats entries use `Owner` (`OwnerCheck`: Depth 2, IdOffset 0x130). Only chains whose object carries the RTTS player's ID count, and MinAgree is 1. Year guards still apply. It worked again after an Eden restart.
  - The object also holds the team name (e.g. "Baltimore Orioles" / "BAL" around +150). This is not checked yet.
- **Season rows:** 0x3C bytes per row, year word at row+0x18, newest year in row 0. The trainer finds the row by year.
  - Base chain: `[main+3A88600]->[+0]->[+38]->+10`
  - Pitching fields (bytes unless marked u16): +10 outs, +14 H, +16 SO (u16), +2C ER, +2D G, +2E GS, +30 HLD, +31 HR, +32 L, +34 R, +35 SV, +37 BB, +39 W. G/GS/HR were matched against the career pitching screen (2026-12-02); +2D G was the old "G candidate b".
  - **Batting fields (2026-12-02; matched exactly against the batting screen for 2026-2031):**
    - u16: +04 AB, +06 SO, +08 H
    - bytes: +1C CS, +1D 2B, +1E G, +21 HR, +23 R, +24 RBI, +27 SB, +28 3B, +29 BB
    - +1E G is the old "G candidate a".
  - Proven: 2029 SV 37; **2031 Batting HR 52->53** (survived save + Eden restart, 2026-12-02). The other entries aren't tested.
- **Career table:** `[main+3A88600]->[+0]->[+120]`
  - Pitching fields (u16): +0 outs, +30 W, +32 L, +34 GS, +3A SV, +3C H, +3E R, +40 ER, +42 HR, +44 BB, +46 SO, +4E BF, +54 G
  - **Batting fields (u16):** +08 AB, +0A G, +0C H, +0E 2B, +12 3B, +14 HR, +16 R, +18 RBI, +1A BB, +1E SB, +20 CS, +28 SO
  - Proven: Career SV 178; **Career Batting HR 113->114** (save + restart, 2026-12-02).
  - Season edits can move the career total by the same amount (checkbox in the Targets tab). Season and career entries are matched by name: "2031 Batting HR" -> "Career Batting HR".
  - Profile categories: "Batting stats" / "Career batting".
  - Pitching entries cover 2026-2031. 2031 was added on 2026-12-02 and matched the screen; it is not write-tested. A new season needs new year entries.
- **Not found:** BS (0 everywhere so far), HBP/SF (batting) and per-pitch control. Breaks match by value only. Velocity is a guess.

### Perks (RTTS, not found yet; 2026-11-27)
- The perks screen has four tabs: Batting 15, Pitching 14, Fielding 9 and Baserunning 9. Grey = Level 1, padlock = locked. Max level varies by perk: Quick and Easy maxes at Level 4, after costs of 5, 10 and 15 tokens. The coin shown on the perks screen is the RTTS tokens value (`[main+2C5C9D8]+12C0`).
- Ruled out:
  - one byte per perk in grid order, at stride 1, 2 or 4, counted from 0 or from 1;
  - anywhere within 12 KB of the token record;
  - a level byte that rises by 1 next to another perk's level byte;
  - a tokens-spent value (+5, near 30 and 5).
- Every purchase rewrites millions of heap bytes, including what looks like compressed data. Perks are probably in a serialized or packed block, or are stored by perk ID.
- **Retried with the game's perk IDs (2026-12-01).** GOALS.XML lists the perk IDs, which follow PERKS.XML order (Baserunning = 39..47). The user's Baserunning levels were 1,5,3,2,4,2,2,1,4. Nothing was found:
  - bytes at every stride from 1 to 512, as levels or as upgrades, with QE as a wildcard or as 16/20/255. There were 1,359 chance hits, and none changed after a Fleet-footed upgrade;
  - per-level u64 bitmasks;
  - packed 2-7 bit fields from a byte-aligned start (3-bit hits were random: the pitching perks weren't mastered).
  The only exact stride-1 hit was the 12-byte lineup-style table next to the token record.
- **FOUND via Eden's GDB stub (2026-12-01).** `tools/gdbwatch.py` is a read-only Python GDB-RSP client using capstone. It put a write watchpoint on the token value during a perk purchase.
  - **Perk slot table:** `[main+2C53E50] + 0x63BBC + 0x2C4`, i.e. `[main+2C53E50]+63E80`. It holds 59 perks × 4 bytes, indexed by perk ID (PERKS.XML order).
    - One byte per upgrade slot; 0xFF = empty.
    - **Level = 1 + number of filled slots.** Mastered = 4 filled.
    - Matched every Baserunning perk on screen.
  - Slot values are 0x00-0x0A; the 4th slot is often 08/09. They are probably the gem or boost type of each upgrade, and their meaning is unknown.
  - Purchase routine at main+BD3140 (0x81591140 with main at 0x809BE000):
    - perk = w21;
    - `80DD1A6C` returns the filled-slot count (must be ≤ 3 to buy);
    - `80DD2040` returns the cost;
    - tokens -= cost, via `80DFE904` (strh to +12C0);
    - `80DD2308` → `80E15F84` writes slot[count] = perkObj[1 + choice];
    - `80DD17B4` increments perkObj[6 + choice].
  - **Slot values = what each upgrade improved** (proven 2026-12-01 on Base Commander):
    - 00-06 = one of the perk's conditions (TriggerParameter index). The record lists the shown conditions and counts picks per condition (derived from the slots).
    - **07 = the "Then my" benefit.** An in-game boost upgrade wrote 07, and 45% -> 60%.
    - **08 = the first "+" extra benefit (AddEffect[0]).**
    - 09 / 0A = probably AddEffect[1] / an extra-benefit upgrade (not tested).
  - Perk record (static per perk): `[main+2280EF8] + perk*0x24`. Byte 0 = number of conditions; bytes 1-4 = condition indexes; bytes 6-10 = pick count per condition. Writing slots alone is enough: the game derives the rest.
  - **Write test (memory only, 2026-12-01):** `perkset "Base Commander" 07,07,07,08` (CLI `perks` / `perkset`, `PerkTable.cs`) showed Mastered, Stealing speed boost 90%, plus "Opposing fielders may make more errors: 20%". Only that perk's bytes changed. Backup: `backups/20261201_172717_before_perkset_basecommander`. **VerifiedPersists:** it survived an in-game save (SAVE_000 17:09 -> 17:41:29) and a full Eden restart (main 809BE000 -> 803AE000). The user's screen showed 90% and the extra benefit, and only Base Commander differs from the pre-test table (`sessions/perks_before_basecommander.txt` vs `perks_after_restart.txt`).
  - **App Perks tab (2026-12-01):** the user confirmed it matches the game, and that Apply + History Undo work (Fleet-footed Max benefit, then undo). Eden's GDB stub is still enabled: every boot waits on a black screen until `python tools/gdbwatch.py resume` (or the user turns the stub off in Configure > Debug).
- **Perk definitions are in RomFS** `FRONTEND/RTTS/PERKS.XML`, plain XML. There are 59 perks, and each has:
  - Cost (one entry per upgrade, so max level = costs + 1);
  - 4 Desc entries and 4-column TriggerParameter;
  - Effect strength per upgrade, plus AddEffect;
  - UnlockCriteria with a value.
  25 perks have 3 upgrades, 33 have 4 (Pulse Pounder has 4 costs but only 3 effects), and Brick Wall and Hose Piece are disabled.
- **Perk mod (2026-11-30):** `tools/perkmod.py` builds it from the user's RomFS dump (`%APPDATA%/eden/dump/0100AA7024094000/romfs`) into Eden's mod folder (`%APPDATA%/eden/load/0100AA7024094000/ShowTrainer Perks/romfs/FRONTEND/RTTS/PERKS.XML`). Never commit game files.
  - Defaults:
    - a 4th upgrade for 3-upgrade perks (Level 4 effect = Level 3 + 10, Level 3's description, trigger column copied);
    - Effect strength ×1.5, rounded to 5, capped at 100;
    - every UnlockCriteria replaced by one "Speed >= 1" rule (type 5, option 12, value 1), because lowering values can't help record, award or minors-only unlocks (`--keep-unlock-type` only lowers values instead);
    - every cost set to 1.
  - Disabled perks are unchanged.
  - Save backup: `backups/20261130_220205_before_perkmod`.
  - **Proven in game (2026-11-30):**
    - Quick and Easy showed a 1-token upgrade at Level 4, then went to mastered with 4 gems.
    - It survived an in-game save (SAVE_000 Nov 29 18:29 -> Nov 30 22:10) and a full Eden restart.
    - Padlocked perks unlocked after playing or simming one game. They don't unlock right away.
  - Eden keeps the mod file open while the game runs, so close Eden before reinstalling.
  - **Conditions = TriggerParameter rows** (8 per perk, 4 columns). The column used is the number of upgrades spent on that condition. 0 = any/no restriction. On Your Mark: param2 3,0 = score tied -> any; param3 5,2,0 = 0 outs -> 0-1 out -> any; param7 8,7,6 = 'this inning and later'.
  - **`--loose-conditions` (installed 2026-12-01):** every row is set to its last column.
    - Confirmed in game: Base Commander shows no conditions (90% + extra benefit); On Your Mark only 'This inning and later: 6'.
    - Upgrade slots spent on conditions (00-06) are now wasted; re-spend them with Max benefit.
    - Backups: `backups/20261201_183309_before_loose_conditions` and `_192441_..._b` (save 19:12). The previous mod was kept as `%TEMP%/perkmod/PERKS_before_loose.XML`.
    - Option B (all rows 0 = no conditions anywhere) is not done yet.
  - **The 4-upgrade max is hard-coded (tested 2026-11-30).** Agile Reflexes was given 15 Cost/Effect entries; the game stopped at mastery after 4 upgrades. Extra entries are ignored, and mastery uses the 4th Effect value. So more strength has to come from higher Effect values, not more levels. The experiment was removed from the script. Save backups: `backups/20261130_230414_before_perk15_test` and `_230633_..._b`.

## Open state / next steps
- **2026-12-03: Perks screen token copy.** The perk manager (`[[main+3ACE160]+10]`, vtable main+21BA098) keeps tokens at +9E and charges perks against it, so an edit made on the open Perks screen was lost on the next perk purchase (proven: 9800 -> 9625). Token writes and freeze ticks now write +9E too while it's open (profile `TokenCache`, `TokenGuard.PerkScreen`); proven 9800 -> buy -> 9797. Undo of a token write is refused while the screen is open. Attribute upgrades read the record live. Main moved during the test (805CF000 -> 805E9000) and tokens went back to 9592, so the game seems to have restarted from the save; nothing from the test was saved.
- **2026-12-02 (late): tokenfield signature + token guard.** `sigcheck` live on v1.0.20: all 6 agree; `sigtest` on the 20:51 dump passes. There is no LDRH/SUB/STRH on the token record in .text (the purchase routine subtracts on a cached copy at +9E, then calls the setter), so the pattern is the setter's STRH ... LDRH pair. App changes compiled to scratch only (ShowTrainer.exe was running); the confirmation dialog can only appear on an unverified build, so in-game it's untested.
- **2026-12-02 (evening), four-phase request done, all uncommitted:**
  - Phase 1 AOB root signatures (patterns in DISCOVERIES.md 2.8; `sigcheck` all agree on v1.0.20; unknown-build path tested offline only). The rtts root is an array of player pointers, so unverified builds also need the stats owner ID to match.
  - Phase 2 background jobs + WriteLock (Snapshot league: about 80-100 ms on the UI thread before, 86 ms in the background with a 36 ms max UI stall after; Compare 322 ms background).
  - Phase 3 safe-to-edit dot (confirmed by the user). Pitch arsenal decoding and live "Pitch N" labels (confirmed by the user). Profile pitch entries renamed to "Pitch N velocity rating/break" with `PitchSlot`.
  - Phase 4 AutoBackup confirmed by the user in the app (first write backs up, label updates). The season/career rollback in `ApplyRows` is code-reviewed only (needs a refused career write to trigger).
  - The user wrote Mike Trout's ratings (Overall 88->99 etc.) at 19:41 via the app; auto snapshot `snapshots/Mike_Trout_20261202_194147_auto.json`. Unknown whether they saved.
  - The 500 ms timer's `RefreshEntries` (Targets, 222 guard checks) still runs on the UI thread; offered to move it, not asked for.
- **As of 2026-12-02 (end of the perks and batting-stats session):**
  - **Uncommitted** (the user said "Not now" to a commit; commit only when asked):
    - Perks: `PerkTable.cs`, `MainWindow.Perks.cs`, the Perks tab in `MainWindow.xaml(.cs)`, and the CLI `perks` / `perkset` / scan commands;
    - `tools/gdbwatch.py`, `tools/perkmod.py --loose-conditions`;
    - batting stats: profile entries, `OwnerCheck` in `AddressEntry.cs` / `PointerScanner.cs`, the career link in `MainWindow.Targets.cs`;
    - `DISCOVERIES.md`, README and CLAUDE.md.
  - `src/ShowTrainer.Core/Camera/` comes from a **separate freecam session** that shares this checkout. Leave it alone here.
  - **Eden's GDB stub is probably still on.** If a boot sits on a black screen, run `python tools/gdbwatch.py resume`, or have the user untick it in Configure > Debug.
  - The installed perk mod uses `--loose-conditions` plus the defaults. Upgrades the user spent on conditions are now wasted; Perks tab > Max benefit can re-spend them (the user hasn't done this yet).
  - Option B (all condition rows 0) was offered but not done.
  - `DISCOVERIES.md` is a hand-off summary of every finding. The user gave a project zip (`release/ShowTrainer-project.zip`) to another Claude for ideas; they may come back with suggestions.
  - Batting: only 2031 HR and Career Batting HR are proven. The other batting fields, 2031 pitching, and G/GS/HR (pitching) are matched but not write-tested.
- **Trout:** the old unsaved Reaction edit is gone (Eden restarted without saving). No open action.
- **Built 2026-11-26** (the user asked to "find useful things to add and implement them"). Offline-tested only, with a fake guest-memory harness (38 checks; scratchpad, not in the repo):
  - Players tab: settings panel for any player (primary, role, two-way, secondaries, 19 quirks), overall (+00) row, fill by group and `+5`/`-5` relative values, snapshots (manual, plus automatic before the first edit to each player) with compare / restore.
  - History tab: every Targets/Players write this launch, with guarded undo. Cleared when main moves (relaunch).
  - CLI: `pinfo`, extended `pset`, `psnap` / `pdiff` / `prestore`, `leaguesnap` / `leaguediff` (spot what progression or sims change).
  - PointerResolver now treats a null link as unresolved.
  - **Read-only checks in Eden passed 2026-11-26:** `pinfo` shows the user's SP, two-way, 12 quirks; Ohtani two-way; Rice's 6 quirks. `leaguesnap` 3,309 players saved to `sessions/league_20261126_before.json`.
  - Found on 2026-11-26: user's secondary is now **3B, not RF** (+87 = 01); the user changed it in-game themselves, so the decoder is right. +25 now 0x84 (game set bit 2), so the two-way profile guard `+0 <= 0x80` was dropped. Trout's unsaved Reaction 85s are gone (75-76). His card shows CF 97 / RF 99, and +00 reads 97, which confirms +00 = overall at the primary position. The secondary-position overall (RF 99) is not in the ratings record; where it lives is unknown (probably calculated). Stats/career entries refused on the hub because only 2 of 3 chains agreed. Fixed 2026-12-02 by the owner (player ID) check; see Stats.
  - **First live write 2026-11-26:** `pset "Ben Rice" "Quirk: Rally Monkey" on` changed only +29 (20 -> 21) and showed on his card; `prestore` from `sessions/snap_ben_rice_before_rallymonkey.json` put the entry back byte for byte (backup `backups/20261126_181940_before_rice_rallymonkey`). Memory only, nothing saved. So quirk writes work on other players' cards; **Persistence proven 2026-11-26:** Rice's Rally Monkey (written again via `pset`) survived in-game save (SAVE_000 17:33:03 -> 18:52:52) and a full Eden restart (main 8053B000 -> 80762000); `leaguediff` against `sessions/league_20261126_before.json` showed only Rice changed (backup `backups/20261126_184125_before_rice_persist`). Rice still has Rally Monkey unless the user asks to remove it.
  - **History-tab undo proven live 2026-11-26:** the same quirk applied from the Players-tab settings panel (auto snapshot written first) showed on the card; History > Undo last put the entry back byte for byte, and the card cleared. Memory only (backup `backups/20261126_183641_before_history_undo`).
  - **Not yet tried in Eden (other writes).** Live checks needed: the settings panel shows the user's known values; a quirk write on another player shows on the card; undo; snapshot restore; leaguediff across a simmed day. Other players' settings writes are not save-tested.
- **Built 2026-11-26 (round 2, user asked to "find more useful things to add"):** My edits tab + `myedits` (persistent edit memory, re-apply what progression changed), League tab + `leaguecsv` (league compare in the UI, CSV export), Players position filter / sort / Copy ratings from. Offline harness 54/54. Live: `myedits` (0 edits; Rice's Rally Monkey predates the memory), `leaguecsv` (3,309 rows) and `leaguediff` checked read-only. The app UI for these tabs is not yet checked by the user; no write has gone through re-apply yet.
- **Round 3 (2026-11-26, user asked for team and other non-rating info):** read-only Info box in the Players tab, `pinfo` and CSV columns: jersey, age, bats, throws, height, weight, player ID (`PlayerTable.InfoFields`). Harness 56/56; live `pinfo` matches real players; the user confirmed the app Info box looks right. Team not found yet (see the memory map).
- Further ideas, not started: write tests of the other stat fields; BS/HBP/SF (unexplained season-row bytes); pitch repertoire; zones and contracts; other players' stats; rosters; progression locks (e.g. leaguediff, then re-apply); per-career edit memory.
  - Reliability work: test the loading-screen freeze pause, test the cheat file inside Eden, and add AOB signatures for game updates.
- **Not yet tested in real use:** the loading-screen freeze pause and the cheat file inside Eden.
- Progress notes also live in Claude's memory file: `memory/project-showtrainer-status.md`.
