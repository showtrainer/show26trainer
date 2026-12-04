# ShowTrainer: offline memory trainer for MLB The Show 26 on Eden

## What is this?

ShowTrainer is a Windows program that lets you change things in **MLB The Show 26** while it runs in the
**Eden** Switch emulator. It is built mainly for **Road to the Show** (your own career player), but it can edit any player in the league.

It works by reading and changing the game's memory while you play, the same way classic "trainers" and cheat tools do.
Changes you make show up in the game right away, and they stay once you save in-game.

**It is for offline, single-player use only.** It does not touch online modes, and it does not change any game files.

### What can you do with it?

- **Training points / tokens:** set how many you have, or freeze the number so it never goes down.
- **Your player's ratings:** contact, power, speed, fielding, every pitching rating, and so on.
- **Any player's ratings:** look up anyone in the league (Judge, Ohtani, a minor leaguer) and change their ratings.
- **Player settings:** change primary and secondary positions, pitching role (starter, reliever, closer), two-way player, and quirks (Dead Red, Rally Monkey and others).
- **Player info:** see each player's jersey number, age, bats/throws, height and weight, and their pitch arsenal (pitch types with velocity, break and usage), or "not a pitcher".
- **Your pitches:** the Targets tab labels each of your 5 pitch slots with the pitch you have in it right now, and follows changes you make in RTTS.
- **Stats:** edit your season and career stats, both pitching (saves, wins, strikeouts, and more) and batting (G, AB, R, H, 2B, 3B, HR, RBI, BB, SO, SB, CS).
- **Track your edits:** the game sometimes changes ratings on its own (progression, slumps). ShowTrainer remembers what you set and can put it back with one click.
- **Compare the league:** take a "snapshot" of every player, sim some games, and see exactly what changed. You can also export all ratings to a spreadsheet.
- **Undo:** every change is logged, and you can undo it.
- **Perks:** see every Road to the Show perk's level, and choose each of its 4 upgrades yourself: the main benefit, an extra benefit, or a condition. One click gives a perk its strongest mastered setup (main benefit at max plus an extra benefit). Every change can be undone.
- **Perk mod (optional):** an extra upgrade level for every perk, stronger boosts, 1-token upgrades, and every perk unlocked. See [Perk mod](#perk-mod) below.

### Is it safe for my save?

It tries hard to be:
- It **backs up your save automatically** before the first change of each session and checks the copy byte for byte. If the backup fails, nothing is written. You can also press **Back up save now** any time.
- A **coloured dot** in the status bar shows whether it's safe to edit right now: green on the hub, amber during loading screens and games (the Apply buttons are greyed out), red for a game version it doesn't recognise.
- Before every change it **checks that it's pointing at the right thing** (the right player, the right record). If anything looks off, for example during a loading screen, it refuses instead of guessing.
- If a season stat is written but its career total can't be, it **puts the season value back** so the two never disagree.
- It only changes the exact bits it needs, so nearby values are left alone.

Still, it's a memory editor: **keep your own backups**, and make changes while you're on the RTTS hub, not during a game or loading screen.

### What you need

- Windows 10 or 11
- The Eden emulator, running MLB The Show 26 **v1.0.20**. After a game update it tries to find its way by code signatures (see [Game updates](#game-updates)); that version shows as "Unverified game version" until a profile is made for it.
- (Optional, only for building from source) The [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) to build it (or the .NET 8 Desktop Runtime if someone gives you a built copy)

### Basic use

1. Start Eden, boot the game and load your career. Wait until you're on the hub.
2. Run `ShowTrainer.exe` and press **Attach**. It finds the game on its own.
3. Pick a tab (**Targets** for your own player, **Players** for anyone), type the new value, and press **Apply**.
4. Check it in the game, then **save in-game** so it sticks.

### Perk mod

Road to the Show perks are defined in a game file, `FRONTEND\RTTS\PERKS.XML`. A small script builds a changed copy of it as an
**Eden mod**. The game and your dump stay untouched, and you can switch the mod off at any time.

**What it changes:**
- **One more upgrade level:** perks that stopped at Level 4 (like Quick and Easy) can now be mastered at Level 5, like the rest.
- **Stronger boosts:** every perk's boost is 50% higher (capped at 100).
- **Cheaper upgrades:** every upgrade costs 1 token.
- **Everything unlocked:** every perk's unlock requirement becomes "Speed attribute at least 1". Padlocks open after your next played or simmed game.
  The two perks the game has switched off stay off.

**How to install it:**
1. In Eden, right-click the game and choose **Dump RomFS**. This copies the game's files to
   `%APPDATA%\eden\dump\0100AA7024094000\romfs`. Use your own copy of the game.
2. Install [Python 3](https://www.python.org/downloads/) if you don't have it.
3. **Close Eden** (it keeps the mod file locked while the game runs), then run this from the ShowTrainer folder:
   ```powershell
   python tools\perkmod.py "$env:APPDATA\eden\dump\0100AA7024094000\romfs\FRONTEND\RTTS\PERKS.XML" "$env:APPDATA\eden\load\0100AA7024094000\ShowTrainer Perks\romfs\FRONTEND\RTTS\PERKS.XML"
   ```
   The script creates the mod folder if it doesn't exist yet.
4. **Back up your save**, start Eden, load your career and open **Perks**.

**Options:** add any of these to the end of the command.

| Option | Effect |
|---|---|
| `--no-extra` | Keep the original max levels. |
| `--boost 1` | Keep the original boost strengths (or pick another multiplier). |
| `--cost 0` | Keep the original token costs. |
| `--no-unlock` | Keep the original unlock requirements. |
| `--loose-conditions` | Every condition starts at its loosest step, as if fully upgraded ("0 outs" becomes "any out", "this inning and later: 8" becomes 6). Some perks end up with no conditions at all. |
| `--keep-unlock-type` | Only lower the requirement numbers (40 steals becomes 1). Record, award and minors-only unlocks stay as they are. |

**To turn it off:** in Eden, right-click the game, choose **Properties** → **Add-ons**, and untick **ShowTrainer Perks**.
If you upgraded a perk past its normal max, the game may act oddly with that perk once the mod is off, so keep your backup.

The mod was tested on game version 1.0.20: the extra level, 1-token costs and unlocks all survived a save and an Eden restart.
Never share the generated `PERKS.XML`: it's the game's own file. Everyone builds the mod from their own dump.

ShowTrainer is a fan-made tool. It isn't made by, or connected to, Sony San Diego Studio, MLB, Nintendo or the Eden team.
It's released under the [MIT License](LICENSE).

---

# Technical details

Single-player, offline use only. C# / .NET 8, WPF.

## Build / run

```powershell
dotnet build ShowTrainer.sln -c Release
src\ShowTrainer.App\bin\Release\net8.0-windows\ShowTrainer.exe        # UI
src\ShowTrainer.Cli\bin\Release\net8.0-windows\showtrainer-cli.exe detect   # headless check
```

Logs, sessions, snapshots, save backups and edit memory: `%LOCALAPPDATA%\ShowTrainer\`.

## How guest memory is found (Eden build 467ab6441a)

1. **DRAM backing**: the largest committed `MEM_MAPPED` read/write view (4 GB here).
2. **Software page table** (primary): a private 1 GB allocation (2^27 entries for a 39-bit address space).
   Each entry is `(hostPtr - VA) | typeBits`, so `host = (entry & ~0xFFF) + VA`. It is picked when 100% of its
   non-zero entries decode into the DRAM backing.
3. **Fastmem arena** (fallback, cross-checked): a 512 GB reservation right after the backing. Its base is the
   reservation start **aligned up to 2 MB**, and `host = arena + VA`.
4. **Modules**: page starts whose word at +4 points at a `MOD0` header (the offset can be tens of MB).
   The order is rtld, main, [subsdk*], sdk. Main's build ID comes from its GNU build-id ELF note.
5. **Heap**: the largest mapped VA run that contains no modules.
6. **Title ID**: read from Eden's log (`%APPDATA%\eden\log\eden_log.txt`).

Detected for MLB The Show 26 v1.0.20: title `0100AA7024094000`, main build `AEE20BBC6F47C0D8`, main at `0x80489000`.

## Using the trainer

Boot the game, load your career, then start the app. The profile in `profiles/` loads only for its exact build ID.
**Targets** tab: wait for the green dot, type a value, **Apply**, check in-game, then save. "Proven" means an edit survived a save and an Eden restart.
The save is backed up automatically before the first write of each session (any tab or the CLI); a failed backup blocks the write. **Back up save now** makes one by hand, and it counts.
Season stat edits move the matching career total by the same amount (checkbox). If the career write is refused, the season value is written back (both steps are in History); a message appears only if that also fails.
Every write re-resolves pointers and checks the record first, and only one write runs at a time (a lock shared by every tab, background job and freeze).
Slow reads (league snapshot/compare/CSV, Find, player snapshot/compare/copy, perk refresh, edit checks and re-apply) run in the background with a Cancel button; the window stays responsive.

### Safe-to-edit indicator
Every 500 ms a background check runs what a write would: the RTTS player entry (name, ID = row), the stats object's owner ID at +130, and the token pointer.
Green "On hub – safe to edit" needs two passes in a row; amber "Loading / in game – edits blocked" greys out the Apply buttons on Targets, Players and Perks (the tooltip says why); grey "Not attached"; red "Unverified game version".
It is only a hint: every write still runs its own guards.

### Pitch slots
A player's arsenal lives in the ratings record: +36.. velocity rating, +3C.. break, +42.. usage %, +48.. pitch-type IDs (3 to 5, ended by FF). The type names are the game's own list.
The Targets tab's "Pitch N" rows show the live pitch; writes to an empty slot, or when your player isn't a pitcher, are refused.

### Game updates
Every feature hangs off five static roots in main (tokens, RTTS player, stats object, perk slots, perk records). The profile stores the ARM64 code that loads each one as a signature (`Roots` in the profile JSON; patterns in DISCOVERIES.md).
- Same build as the profile: the profile's offsets are used, and the signatures are checked too (a warning in the log if they disagree).
- Another build: the newest profile for the title is used with the signature results, but only if every root signature matches exactly once; otherwise nothing resolves and the log says which signature failed. The status bar shows "Unverified game version", and every write also needs the RTTS player check plus the stats object belonging to that same player.
- **Token field:** a sixth signature, `tokenfield`, finds where the token count sits inside the token record (+12C0 on v1.0.20), from the game's own token code. The other fields have record guards (player name/ID, stats owner, season year, perk table shape); tokens had none, so on another build:
  - the tokens entry uses the offset that signature finds. If it fails, only tokens are switched off (the log says why); everything else keeps working;
  - the first token write or freeze of a session shows the value the trainer reads and asks **"Is this the token count shown in-game?"**. Answer No if it differs, and nothing is written. In the CLI, add `--confirm-tokens N`, where N is the count on screen (it must equal the value read).
- On every build, a token write or freeze tick is refused when the current value is outside 0..9999 ("token value looks wrong").
- **Perks screen:** while it is open, the game keeps its own copy of the tokens and a perk purchase is charged against that copy. Token writes and freezes
  update both, so an edit survives buying perks on the same screen. On a game version the trainer wasn't made for it can't see that copy, so change tokens
  with the Perks screen closed. `sigcheck` shows whether the screen is open.
- `showtrainer-cli sigcheck` prints each root by offset and by signature, and the token field as `field +12C0 (profile +12C0)`.
- After an update: `showtrainer-cli dumpmain main.bin`, then `python tools/sigfind.py check main.bin profiles/<profile>.json` (which old signatures still match, the token field included) and `find` to make new root patterns (needs numpy; capstone optional). `showtrainer-cli sigtest main.bin` runs the trainer's own decoder on the dump (no game needed).

## CLI

```
showtrainer-cli check  --session profiles\<file>.json          # test every entry, no writes
showtrainer-cli sigcheck                                        # roots by profile offset and by code signature
showtrainer-cli sigtest [main.bin]                              # offline decoder self-test (+ every signature on a dump)
showtrainer-cli set "Stamina" 80 --session <file>               # guarded write (backs up the save first)
                                                                # --backed-up skips the automatic backup
                                                                # --confirm-tokens N: unverified build, token count on screen
showtrainer-cli export <out.txt> --session <file>              # proven entries as Atmosphere cheats
showtrainer-cli cheatsim <out.txt> --session <file>            # simulate the cheats, no writes
showtrainer-cli first|next|results|group|ptrscan|ptrcheck|hexdump ...
```

## Status

- [x] Phase 1: scanner
- [x] Phase 2: pointer chains, build check, write guard, AOB signatures for the five static roots (2026-12-02)
- [ ] Phase 3: tokens, eight pitching attributes, 2029/career saves proven. Batting season/career stats mapped (2031 and career HR proven). Stats chains are checked by the stats object's player ID. Other stats and breaks located, not write-tested. Pitching role, secondary RF, two-way (+25 bit 7) and quirks (+28 bitmask, 12 bits) proven; other secondary positions decoded, not write-tested. Season rows are found by year (a new season adds a row on top). Velocity is a guess. GS/BS/HR and per-pitch control not found
- [x] Phase 4: Targets tab, backup, Atmosphere export. Token freeze works in-game. Not yet tested: the loading-screen freeze pause, the cheat file inside Eden
- [x] 2026-12-02: AOB root signatures (all 5 agree on v1.0.20; the unknown-build path is tested offline only), background jobs with Cancel and a shared write lock, the live safe-to-edit dot, pitch arsenal decoding (matched on the user's screen), automatic save backup, season/career rollback.
  Still to test in-game: the rollback (needs a career write to fail), the automatic backup on the first write of a session (app and CLI), History undo and re-apply as background writes, and a real game update.

## Other players (Players tab, `players` / `pset` in the CLI)

Every player in the league table (0xB0 per entry; found from the RTTS player entry) has a ratings record at entry +48.
Offsets in that record: +01 Contact L, +02 Contact R, +03 Power L, +04 Power R, +05 Clutch, +06 Sac Bunt, +07 Drag Bunt, +08 Vision, +09 Discipline,
+0B Durability, +0C Speed, +0D Steal, +0E BR Agg, +0F Arm Str, +10 Arm Acc, +11 Fielding, +12..+15 Reaction parts (card Reaction = their average, rounded down), +16 Blocking, +17 Pop Time,
+28..+2F pitching (Stamina, Clutch, H/9 L, H/9 R, HR/9, K/9 L, K/9 R, Control). Matched against Judge, Rice and Skubal cards. Judge Speed 38 -> 60 showed on his card and survived save + Eden restart (2026-11-25).
+00 is the stored overall at the primary position (editable; the game does not recalculate it right away).

Info (read-only, from the player entry): jersey (+84 bits 7-13), age (+76 bits 0-6), bats (+76 bits 7-8: R/L/S), throws (+73 bit 6), height and weight (+74: bits 9-15 inches, bits 0-8 lb), player ID (+98).
Shown in the Players tab, `pinfo` and the CSV export. The team is not found yet.

The Players tab also has:
- **Player settings** panel. These are entry fields, written with a mask so only their bits change: primary position (+A2), pitching role (+72 bits 5-7),
  two-way (+25 bit 7), secondary positions (+86/+87) and the 19 quirks (+28 bitmask). Proven on the RTTS player: role, two-way, RF and 12 quirks. Not save-tested on other players.
- **Fill**: type one value (or `+5` / `-5`) into a whole group of ratings, then Apply.
- **Snapshots**: `Snapshot player` saves ratings and settings by name to `%LOCALAPPDATA%\ShowTrainer\snapshots`. One is also taken automatically before the first edit
  to each player. `Compare / restore...` shows the differences and can write them back.

**My edits** tab: every player edit (from the app or CLI) is remembered per career, across launches, in `%LOCALAPPDATA%\ShowTrainer\edit-memory`.
Check now shows which ones the game has changed since (progression, streaks, slumps), and Re-apply writes them back through the usual guards.

**League** tab: snapshot every player, play or sim, then compare to list every rating and setting that changed. Export ratings CSV writes all players to a spreadsheet.
The Players tab can also filter by position, sort by overall, and copy another player's ratings into the New value column.

**History** tab: every value written this launch (Targets and Players). Undo writes the old value back only if the target still checks out and nothing has changed it since.

CLI: `pinfo <name>` (includes the pitch arsenal); `pset "<full name>" "<rating or setting>" <value>` (e.g. `"Quirk: Dead Red" on`, `"Pitching role" CP`; writes back up the save first, `--backed-up` skips that);
`psnap` / `pdiff` / `prestore`; `myedits [--reapply]`; `leaguecsv <file>`; and `leaguesnap <file>` + `leaguediff <file>` to list every player whose ratings or settings changed (for example across a simmed day).
