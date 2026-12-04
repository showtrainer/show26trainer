using System.Globalization;
using ShowTrainer.Core;
using ShowTrainer.Core.Infra;
using ShowTrainer.Core.Native;
using ShowTrainer.Core.Scan;
using ShowTrainer.Core.Session;
using ShowTrainer.Core.Resolve;
using PT = ShowTrainer.Core.Resolve.PlayerTable;
using PS = ShowTrainer.Core.Resolve.PlayerSnapshot;

// Headless front-end for the scanner core. Each invocation re-attaches and persists scan state
// to a session file, so scans can be driven step by step while playing.
Log.EchoToConsole = args.Contains("-v");
var argv = args.Where(a => a != "-v").ToList();
string sessionPath = Opt("--session") ?? Path.Combine(AppContext.BaseDirectory, "sessions", "cli.json");
string? Opt(string name) { int i = argv.IndexOf(name); if (i < 0 || i + 1 >= argv.Count) return null; var v = argv[i + 1]; argv.RemoveRange(i, 2); return v; }
string? scopeOpt = Opt("--scope"), alignOpt = Opt("--align"), pidOpt = Opt("--pid"), tolOpt = Opt("--tol"), confirmTokensOpt = Opt("--confirm-tokens");

if (argv.Count == 0) { Usage(); return 1; }
var cmd = argv[0].ToLowerInvariant();
if (cmd == "list")
{
    foreach (var c in HostProcess.FindCandidates()) Console.WriteLine($"{c.Pid,6} {c.Name,-12} \"{c.WindowTitle}\" {c.Path}");
    return 0;
}
if (cmd == "sigtest") return SigTest.Run(argv.Skip(1).ToList()); // offline: needs no running game

using var ctx = new TrainerContext();
try { ctx.Attach(pidOpt != null ? int.Parse(pidOpt) : null, s => { if (cmd == "detect") Console.WriteLine("  " + s); }); }
catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 2; }
var layout = ctx.Layout;
if (layout == null) { Console.Error.WriteLine("Guest memory not found (is a game running?). Run 'detect' for details."); return 3; }

var session = File.Exists(sessionPath) ? TrainerSession.Load(sessionPath) : new TrainerSession();
// Every write backs up the save first (once per run); --backed-up says you already did and skips it.
if (argv.Contains("--backed-up")) ctx.Backup?.Skip("--backed-up given on the command line");
else if (ctx.Backup != null) ctx.Backup.BackedUp += dir => Console.WriteLine($"Save backed up automatically before the first write: {dir}");
var warn = session.CheckBuild(layout);
var roots = RootResolver.For(layout);
if (warn != null && roots.Trust == RootTrust.Unverified)
{
    // Another game build, but every root signature matched once: move the session's chains onto them (in memory only).
    // The session's own build ID is then expected to differ; every write still passes RootResolver.WriteGate.
    if (cmd is "check" or "set") RootResolver.Rebase(session, roots);
    Console.WriteLine($"Unverified game version {layout.BuildId?[..16]}: using signature roots. Writes need the RTTS player and stats owner checks to pass.");
    warn = null;
}
if (warn != null) Console.WriteLine("WARNING: " + warn);
if (roots.Trust == RootTrust.Refused && cmd != "sigcheck") Console.WriteLine("WARNING: game version not recognised: " + roots.Reason);

switch (cmd)
{
    case "detect":
        Console.WriteLine();
        Console.WriteLine($"Mode:      {layout.Memory.Describe()}");
        Console.WriteLine($"Game:      {layout.GameTitle ?? "?"}  title id {layout.TitleId ?? "?"}");
        Console.WriteLine($"Main:      {(layout.Main != null ? $"{layout.Main.Va:X}" : "not found")}  build id {layout.BuildId ?? "?"}");
        Console.WriteLine($"Heap:      {layout.HeapBase:X} ({layout.HeapSize >> 20} MB)");
        foreach (var m in layout.Modules) Console.WriteLine($"  {m}");
        break;

    case "first":
    {
        var kind = Enum.Parse<ValueKind>(argv[1], true);
        var cmp = Enum.Parse<ScanCompare>(argv[2], true);
        var scope = scopeOpt == null ? ScanScope.AllGuest : scopeOpt.ToLowerInvariant() switch { "heap" => ScanScope.HeapOnly, "main" => ScanScope.MainModule, _ => ScanScope.AllGuest };
        var res = ctx.Scanner!.FirstScan(kind, new ScanRequest(cmp, argv.ElementAtOrDefault(3), argv.ElementAtOrDefault(4), Tol()), alignOpt != null ? int.Parse(alignOpt) : 0, scope, Progress());
        Console.WriteLine();
        session.SetScan(res, sessionPath);
        session.Save(sessionPath, layout);
        PrintResults(res, 20);
        break;
    }
    case "next":
    {
        if (session.Scan == null) { Console.Error.WriteLine("No previous scan in session."); return 4; }
        var cmp = Enum.Parse<ScanCompare>(argv[1], true);
        var res = ctx.Scanner!.NextScan(session.Scan.ToResults(), new ScanRequest(cmp, argv.ElementAtOrDefault(2), argv.ElementAtOrDefault(3), Tol()), Progress());
        Console.WriteLine();
        session.SetScan(res, sessionPath);
        session.Save(sessionPath, layout);
        PrintResults(res, 30);
        break;
    }
    case "results":
        if (session.Scan == null) { Console.Error.WriteLine("No scan in session."); return 4; }
        PrintResults(session.Scan.ToResults(), argv.Count > 1 ? int.Parse(argv[1]) : 50);
        break;

    case "read":
    {
        ulong va = Hex(argv[1]); var kind = Enum.Parse<ValueKind>(argv[2], true);
        var b = layout.Memory.ReadBytes(va, ValueCodec.SizeOf(kind));
        Console.WriteLine(b == null ? "unmapped" : $"{layout.FormatAddress(va)} = {ValueCodec.Format(kind, b)}");
        break;
    }
    case "hexdump":
    {
        ulong va = Hex(argv[1]); int len = argv.Count > 2 ? int.Parse(argv[2]) : 256;
        var b = layout.Memory.ReadBytes(va, len);
        if (b == null) { Console.WriteLine("unmapped"); break; }
        for (int i = 0; i < b.Length; i += 16)
            Console.WriteLine($"{va + (ulong)i:X10}  {BitConverter.ToString(b, i, Math.Min(16, b.Length - i)).Replace('-', ' ')}");
        break;
    }
    case "sigcheck": // sigcheck: each static root by profile offset and by code signature, and whether they agree (read-only)
    {
        Console.WriteLine($"Build:     {layout.BuildId?[..16] ?? "?"}   profile: {roots.ProfilePath ?? "none"}");
        Console.WriteLine($"Roots:     {roots.Trust} - {roots.Reason}");
        Console.WriteLine();
        Console.WriteLine($"{"Root",-10} {"By offset",-14} {"By signature",-14} {"Code at",-14} Result");
        var names = roots.ProfileOffsets.Keys.Concat(roots.Signatures.Select(h => h.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int bad = 0;
        foreach (var n in names)
        {
            long? po = roots.ProfileOffsets.TryGetValue(n, out var x) ? x : null;
            var h = roots.Signatures.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            string at = h?.MatchVa is ulong m && layout.Main != null ? $"main+{m - layout.Main.Va:X}" : "-";
            if (h?.Field == true)
            {
                // A field signature: the offset inside a root's record, e.g. tokenfield = "field +12C0 (profile +12C0)".
                string fr = h.Error != null ? "FAILED: " + h.Error + (roots.Trust == RootTrust.Unverified ? " (only this field is off)" : "")
                    : roots.Trust == RootTrust.Known ? (h.Offset == po ? "agree" : "DISAGREE") : "signature used (unverified build)";
                if (h.Error != null || (roots.Trust == RootTrust.Known && h.Offset != po)) bad++;
                Console.WriteLine($"{n,-10} {(h.Offset is long fo ? $"field +{fo:X}" : "field ?")} (profile {(po is long p2 ? $"+{p2:X}" : "?")})   code at {at}   {fr}");
                continue;
            }
            string Fmt(long? o) => o is long v ? $"main+{v:X}" : "-";
            string result = h == null ? "no signature" : h.Error != null ? "FAILED: " + h.Error
                : roots.Trust == RootTrust.Known ? (h.Offset == po ? "agree" : "DISAGREE") : "signature used (unverified build)";
            if (h == null || h.Error != null || (roots.Trust == RootTrust.Known && h.Offset != po)) bad++;
            Console.WriteLine($"{n,-10} {(roots.Trust == RootTrust.Known ? Fmt(po) : "-"),-14} {Fmt(h?.Offset),-14} {at,-14} {result}");
        }
        Console.WriteLine();
        Console.WriteLine(roots.Usable ? "In use: " + string.Join("  ", roots.Offsets.Select(kv => $"{kv.Key}=main+{kv.Value:X}").Concat(roots.Fields.Select(kv => $"{kv.Key}=+{kv.Value:X}"))) : "No roots in use: every pointer stays unresolved and writes are refused.");
        if (roots.Usable)
        {
            var ps = TokenGuard.PerkScreen(layout);
            Console.WriteLine(!ps.Detectable ? "Perks screen: not detectable on this build (token writes can't update its copy; leave that screen first)"
                : ps.Problem ?? (ps.Copy is ulong pc ? $"Perks screen: open; its token copy at {pc:X} = {ValueCodec.Format(ValueKind.Int16, layout.Memory.ReadBytes(pc, 2) ?? new byte[2])} (token writes update it too)" : "Perks screen: closed"));
        }
        if (bad > 0) return 6;
        break;
    }
    case "check": // would each saved entry be writable right now? (no writes)
        foreach (var e in session.Entries)
        {
            var at = ShowTrainer.Core.Resolve.PointerResolver.CheckForWrite(layout, e, out var why);
            var b = at is ulong a ? layout.Memory.ReadBytes(a, ValueCodec.SizeOf(e.Kind)) : null;
            Console.WriteLine($"{e.Name,-28} {(at is ulong x ? $"OK {x:X10} = {(b == null ? "?" : ValueCodec.Format(e.Kind, e.Own(b)))}" : "REFUSED: " + why)}");
        }
        break;
    case "set": // set <entry name> <value> --backed-up
    {
        if (warn != null) { Console.Error.WriteLine("Refused: wrong game build."); return 5; }
        var e = session.Entries.Single(x => x.Name.Equals(argv[1], StringComparison.OrdinalIgnoreCase));
        double v = ValueCodec.ParseDouble(argv[2]);
        if (v < (e.Min ?? v) || v > (e.Max ?? v)) { Console.Error.WriteLine($"Refused: outside {e.Min}..{e.Max}."); return 5; }
        if (TokenGuard.IsTokens(layout, e) && TokenGuard.NeedsConfirm(layout))
        {
            // Unverified build: the token count read now must be the one the user sees in-game (--confirm-tokens N).
            if (TokenGuard.Current(layout, e, out var tw) is not int now) { Console.WriteLine("REFUSED: " + tw); return 5; }
            if (confirmTokensOpt == null)
            {
                Console.Error.WriteLine($"Refused: unverified game version. The trainer reads {now} tokens. Check the token count in-game; if it is {now}, run again with --confirm-tokens {now}.");
                Console.Error.WriteLine("Leave the Perks screen first: on this version the trainer can't see that screen's own copy of the tokens.");
                return 5;
            }
            if (!int.TryParse(confirmTokensOpt, out var shown)) { Console.Error.WriteLine("Refused: --confirm-tokens needs a number."); return 5; }
            if (TokenGuard.Confirm(layout, e, shown) is string bad) { Console.WriteLine("REFUSED: " + bad); return 5; }
            Console.WriteLine($"Token count {now} confirmed for this run.");
        }
        var why = ctx.Freezer.Write(e, argv[2]);
        Console.WriteLine(why == null ? "written" : "REFUSED: " + why);
        if (why != null) return 5;
        break;
    }
    case "ptrscan": // ptrscan <va> <out.json> [depth] [firstMaxHex] [nextMaxHex]
    {
        var chains = ShowTrainer.Core.Resolve.PointerScanner.Scan(layout, Hex(argv[1]), argv.Count > 3 ? int.Parse(argv[3]) : 4,
            argv.Count > 4 ? (long)Hex(argv[4]) : 0x2000, argv.Count > 5 ? (long)Hex(argv[5]) : 0x1000);
        File.WriteAllText(argv[2], System.Text.Json.JsonSerializer.Serialize(chains, TrainerSession.Json));
        Console.WriteLine($"{chains.Count} chains -> {argv[2]}");
        foreach (var c in chains.Take(20)) Console.WriteLine("  " + c);
        break;
    }
    case "ptrcheck": // ptrcheck <chains.json>: group chains by the address they resolve to now
    {
        var chains = System.Text.Json.JsonSerializer.Deserialize<List<PointerChain>>(File.ReadAllText(argv[1]), TrainerSession.Json)!;
        foreach (var g in chains.GroupBy(c => ShowTrainer.Core.Resolve.PointerResolver.Resolve(layout, c)).OrderByDescending(g => g.Count()).Take(15))
            Console.WriteLine($"{(g.Key is ulong a ? $"{a:X10} {BitConverter.ToString(layout.Memory.ReadBytes(a, 16) ?? Array.Empty<byte>())}" : "unresolved")}  {g.Count()} chains, e.g. {g.First()}");
        break;
    }
    case "group": // group <kind> <window> <required,csv> [optional,csv]
    {
        static int[] Csv(string? t) => string.IsNullOrEmpty(t) ? Array.Empty<int>() : t.Split(',').Select(int.Parse).ToArray();
        var hits = GroupScanner.Scan(layout, Enum.Parse<ValueKind>(argv[1], true), int.Parse(argv[2]), Csv(argv[3]), Csv(argv.ElementAtOrDefault(4)), 12);
        Console.WriteLine($"{hits.Count} groups shown");
        foreach (var h in hits) Console.WriteLine($"  {layout.FormatAddress(h.Va)} score={h.Score}: {h.Values}");
        break;
    }
    case "export": // export <file>: proven entries at their current values
    {
        var items = new List<(AddressEntry, string, long)>();
        foreach (var e in session.Entries.Where(x => x.VerifiedPersists && x.Pointer != null && x.Mask == null))
        {
            if (ShowTrainer.Core.Resolve.PointerResolver.CheckForWrite(layout, e, out var why) is not ulong at) { Console.Error.WriteLine($"{e.Name}: {why}"); return 6; }
            items.Add((e, ValueCodec.Format(e.Kind, layout.Memory.ReadBytes(at, ValueCodec.SizeOf(e.Kind))!), ShowTrainer.Core.Resolve.PointerResolver.RowShift(layout, e) ?? 0));
        }
        File.WriteAllText(argv[1], ShowTrainer.Core.Export.AtmosphereCheats.Export(layout.BuildId!, items, out var words));
        Console.WriteLine($"{items.Count} cheats, {words} words -> {argv[1]}");
        break;
    }
    case "cheatsim": // cheatsim <file>: run each cheat read-only, compare its write with the guarded address and live value
        foreach (var (name, code) in ShowTrainer.Core.Export.AtmosphereCheats.Parse(File.ReadAllText(argv[1])))
        {
            var e = session.Entries.Single(x => name.StartsWith($"{x.Category}: {x.Name} = "));
            var want = ShowTrainer.Core.Resolve.PointerResolver.CheckForWrite(layout, e, out _);
            var r = ShowTrainer.Core.Export.AtmosphereCheats.Simulate(layout, code);
            var now = want is ulong w ? ValueCodec.ToDouble(e.Kind, layout.Memory.ReadBytes(w, ValueCodec.SizeOf(e.Kind))!) : -1;
            bool ok = r is { } x2 && x2.Va == want && x2.Size == ValueCodec.SizeOf(e.Kind) && x2.Value == (ulong)now;
            Console.WriteLine($"{(ok ? "MATCH " : "DIFFER")} {name} -> {(r is { } q ? $"{q.Va:X10} size {q.Size} value {q.Value}" : "no write")}");
        }
        break;
    case "players": // players <name part>: find players and show their ratings (no writes)
    {
        var found = ShowTrainer.Core.Resolve.PlayerTable.Find(layout, argv[1]);
        Console.WriteLine($"{found.Count} match(es)");
        foreach (var p in found.Take(10))
        {
            Console.WriteLine($"{p.Name} ({p.Position})  entry {p.Entry:X10}  ratings {p.Ratings:X10}");
            Console.WriteLine("  " + string.Join("  ", ShowTrainer.Core.Resolve.PlayerTable.Fields.Select(f => $"{f.Name}={ShowTrainer.Core.Resolve.PlayerTable.Read(layout, p, f)}")));
        }
        break;
    }
    case "pinfo": // pinfo <name part>: positions, role, two-way and quirks (no writes)
    {
        var found = PT.Find(layout, argv[1]);
        Console.WriteLine($"{found.Count} match(es)");
        foreach (var p in found.Take(10))
        {
            Console.WriteLine($"{p.Name} ({p.Position}, overall {PT.Read(layout, p, PT.Fields[0])}){(PT.IsUser(layout, p) ? "  [your RTTS player]" : "")}  entry {p.Entry:X10}");
            if (PT.ReadInfo(layout, p) is { } info) Console.WriteLine("  " + string.Join("  ", info.Select(x => $"{x.Name} {x.Value}")));
            Console.WriteLine("  Pitches: " + Pitches.Describe(layout, p));
            foreach (var g in PT.EntryFields.GroupBy(f => f.Group))
                Console.WriteLine($"  {g.Key}: " + (g.All(f => f.IsFlag)
                    ? string.Join(", ", g.Where(f => PT.Read(layout, p, f) == 1).Select(f => f.Name)) is { Length: > 0 } on ? on : "none"
                    : string.Join("  ", g.Select(f => $"{f.Name}={(PT.Read(layout, p, f) is int v ? f.Describe(v) : "?")}"))));
        }
        break;
    }
    case "pset": // pset "<full name>" "<rating or setting>" <value> --backed-up
    {
        if (warn != null) { Console.Error.WriteLine("Refused: wrong game build."); return 5; }
        if (OnePlayer(argv[1]) is not { } p) return 5;
        string? why;
        if (PT.Fields.SingleOrDefault(x => x.Name.Equals(argv[2], StringComparison.OrdinalIgnoreCase)) is { } f)
        {
            if (!int.TryParse(argv[3], out var v)) { Console.Error.WriteLine("Refused: ratings are 0..99."); return 5; }
            why = PT.Write(layout, p, f, v, Remembering());
            if (why == null) Console.WriteLine($"written; {f.Name} now {PT.Read(layout, p, f)}");
        }
        else if (PT.EntryFields.SingleOrDefault(x => x.Label.Equals(argv[2], StringComparison.OrdinalIgnoreCase)) is { } ef)
        {
            // value: a number, on/off for flags, or a choice name (SP/RP/CP, P..RF)
            var t = argv[3];
            int v = int.TryParse(t, out var n) ? n : t.ToLowerInvariant() switch { "on" or "yes" => 1, "off" or "no" => 0, _ => ef.Choices is { } c ? Array.FindIndex(c, x => x.Equals(t, StringComparison.OrdinalIgnoreCase)) : -1 };
            why = PT.Write(layout, p, ef, v, Remembering());
            if (why == null) Console.WriteLine($"written; {ef.Label} now {(PT.Read(layout, p, ef) is int r ? ef.Describe(r) : "?")}");
        }
        else
        {
            Console.Error.WriteLine($"Unknown field '{argv[2]}'. Ratings: {string.Join(", ", PT.Fields.Select(x => x.Name))}");
            Console.Error.WriteLine($"Settings: {string.Join(", ", PT.EntryFields.Select(x => x.Label))}");
            return 5;
        }
        if (why != null) { Console.WriteLine("REFUSED: " + why); return 5; }
        break;
    }
    case "psnap": // psnap "<full name>" [file]: save a player's ratings and settings
    {
        if (OnePlayer(argv[1]) is not { } p) return 5;
        var file = argv.ElementAtOrDefault(2) ?? Path.Combine(AppContext.BaseDirectory, "snapshots", $"{PS.SafeFileName(p.Name)}_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        if (PS.Take(layout, p) is not { } snap) { Console.Error.WriteLine("Could not read the player."); return 6; }
        snap.Save(file);
        Console.WriteLine($"snapshot -> {file}");
        break;
    }
    case "pdiff": // pdiff "<full name>" <file>: live values vs a snapshot (no writes)
    case "prestore": // prestore "<full name>" <file> --backed-up: write the snapshot's values back
    {
        if (OnePlayer(argv[1]) is not { } p) return 5;
        var snap = PS.Load(argv[2]);
        if (!snap.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine($"Refused: snapshot is for {snap.Name}."); return 5; }
        var diff = snap.Compare(layout, p);
        Console.WriteLine($"{diff.Count} difference(s) from {snap.Taken:g}");
        foreach (var d in diff) Console.WriteLine($"  {d.Field,-28} now {d.NowText,-10} snapshot {d.ThenText}");
        if (cmd == "pdiff" || diff.Count == 0) break;
        if (warn != null) { Console.Error.WriteLine("Refused: wrong game build."); return 5; }
        var err = snap.Restore(layout, p, Remembering(), out var written);
        Console.WriteLine(err == null ? $"restored {written} value(s)" : $"STOPPED after {written}: {err}");
        if (err != null) return 5;
        break;
    }
    case "leaguesnap": // leaguesnap <file>: every player's ratings and settings
    {
        var all = PS.TakeAll(layout);
        PS.SaveAll(argv[1], all);
        Console.WriteLine($"{all.Count} players -> {argv[1]}");
        break;
    }
    case "leaguediff": // leaguediff <file> [max]: which players changed since a league snapshot (no writes)
    {
        var then = PS.LoadAll(argv[1]);
        var now = PT.All(layout);
        int max = argv.Count > 2 ? int.Parse(argv[2]) : 200, changed = 0, missing = 0;
        foreach (var g in then.GroupBy(x => x.Name))
        {
            var live = now.Where(p => p.Name == g.Key).ToList();
            if (live.Count != 1 || g.Count() != 1) { missing++; continue; } // gone, or a shared name: can't pair safely
            var diff = g.First().Compare(layout, live[0]);
            if (diff.Count == 0) continue;
            if (++changed <= max) Console.WriteLine($"{g.Key}: " + string.Join(", ", diff.Select(d => $"{d.Field} {d.ThenText}->{d.NowText}")));
        }
        Console.WriteLine($"{changed} of {then.Count} players changed since {then.FirstOrDefault()?.Taken:g}; {missing} not compared (missing or shared name)");
        break;
    }
    case "pdump": // pdump <file.json> "<full name>"...: raw bytes of each player's entry and the records it points to (read-only)
    {
        var res = new Dictionary<string, Dictionary<string, string>>();
        foreach (var n in argv.Skip(2))
        {
            if (OnePlayer(n) is not { } p) continue;
            var ent = layout.Memory.ReadBytes(p.Entry, PT.Stride)!;
            var d = new Dictionary<string, string> { ["entry"] = Convert.ToHexString(ent), ["entry_va"] = p.Entry.ToString("X") };
            foreach (var off in new[] { 0x00, 0x08, 0x10, 0x18, 0x30, 0x38, 0x40, 0x48, 0x70, 0x78, 0x88, 0x90, 0xA8 })
            {
                ulong ptr = BitConverter.ToUInt64(ent, off);
                if (ptr - layout.HeapBase < layout.HeapSize && layout.Memory.ReadBytes(ptr, 0x200) is { } rec) d[$"p{off:X2}"] = Convert.ToHexString(rec);
            }
            res[p.Name] = d;
        }
        File.WriteAllText(argv[1], System.Text.Json.JsonSerializer.Serialize(res));
        Console.WriteLine($"{res.Count} players -> {argv[1]}");
        break;
    }
    case "near": // near <int16|int32> <window bytes> <v1,v2,...> [max]: places in the heap where all values occur within the window (read-only)
    {
        var kind = Enum.Parse<ValueKind>(argv[1], true); int win = int.Parse(argv[2]), size = ValueCodec.SizeOf(kind);
        var vals = argv[3].Split(',').Select(long.Parse).ToArray(); int max = argv.Count > 4 ? int.Parse(argv[4]) : 30, found = 0;
        layout.Memory.Refresh();
        foreach (var seg in layout.Memory.Segments.Where(x => x.Va >= layout.HeapBase && x.Va < layout.HeapBase + layout.HeapSize))
            for (ulong off = 0; off < seg.Size && found < max; off += 1 << 20)
            {
                int len = (int)Math.Min((1UL << 20) + (ulong)win, seg.Size - off);
                var buf = new byte[len];
                if (!layout.Memory.Process.Read(seg.Host + off, buf)) continue;
                long V(int i) => size == 2 ? BitConverter.ToUInt16(buf, i) : BitConverter.ToUInt32(buf, i);
                for (int i = 0; i + size <= Math.Min(len, 1 << 20) && found < max; i += size)
                {
                    if (V(i) != vals[0]) continue;
                    int lo = Math.Max(0, i - win), hi = Math.Min(len - size, i + win);
                    bool all = vals.Skip(1).All(v => { for (int j = lo - lo % size; j <= hi; j += size) if (V(j) == v) return true; return false; });
                    if (!all) continue;
                    found++;
                    ulong va = seg.Va + off + (ulong)i;
                    Console.WriteLine($"{layout.FormatAddress(va)}  " + string.Join(" ", Enumerable.Range(-8, 24).Select(k => i + k * size).Where(j => j >= 0 && j + size <= len).Select(j => V(j).ToString())));
                }
            }
        Console.WriteLine($"{found} hit(s)");
        break;
    }
    case "sparse": // sparse <max per 4 KB page> [max lines]: scan results that sit alone in quiet pages, with the bytes around them (read-only)
    {
        if (session.Scan == null) { Console.Error.WriteLine("No scan in session."); return 4; }
        var r = session.Scan.ToResults(); int per = int.Parse(argv[1]), maxLines = argv.Count > 2 ? int.Parse(argv[2]) : 200, lines = 0;
        var pages = Enumerable.Range(0, r.Addresses.Length).GroupBy(i => r.Addresses[i] >> 12).Where(g => g.Count() <= per).ToList();
        Console.WriteLine($"{r.Addresses.Length:N0} results in {r.Addresses.Select(a => a >> 12).Distinct().Count():N0} pages; {pages.Count:N0} pages with <= {per}");
        foreach (var g in pages)
            foreach (var i in g)
            {
                if (lines++ >= maxLines) goto sparseDone;
                ulong va = r.Addresses[i];
                var ctxb = layout.Memory.ReadBytes(va - 8, 24);
                Console.WriteLine($"{layout.FormatAddress(va),-28} now {ctxb?[8].ToString() ?? "?",3}  [{g.Count()} in page]  " + (ctxb == null ? "" : BitConverter.ToString(ctxb).Replace('-', ' ')));
            }
        sparseDone:
        break;
    }
    case "around": // around <radius> <v1,v2,...> [max]: scan results with every value present as a byte within radius (not at the result itself) (read-only)
    {
        if (session.Scan == null) { Console.Error.WriteLine("No scan in session."); return 4; }
        var r = session.Scan.ToResults(); int rad = int.Parse(argv[1]), max = argv.Count > 3 ? int.Parse(argv[3]) : 100, found = 0;
        var need = argv[2].Split(',').Select(byte.Parse).ToArray();
        foreach (var va in r.Addresses)
        {
            var b = layout.Memory.ReadBytes(va - (ulong)rad, rad * 2 + 1);
            if (b == null) continue;
            var used = new HashSet<int> { rad };
            bool ok = need.All(v => { for (int k = 0; k < b.Length; k++) if (!used.Contains(k) && b[k] == v) { used.Add(k); return true; } return false; });
            if (!ok) continue;
            Console.WriteLine($"{layout.FormatAddress(va),-28} " + BitConverter.ToString(b).Replace('-', ' '));
            if (++found >= max) break;
        }
        Console.WriteLine($"{found} hit(s)");
        break;
    }
    case "seq": // seq <stride> <v1,v2,?,...> [max]: heap places holding these values in a row, elements <stride> bytes apart (2/4: u16/u32, other: one byte), ? = any (read-only)
    {
        int st = int.Parse(argv[1]);
        var pat = argv[2].Split(',').Select(t => t.Trim() == "?" ? (long?)null : long.Parse(t)).ToArray();
        int max = argv.Count > 3 ? int.Parse(argv[3]) : 30, found = 0, span = pat.Length * st;
        int first = Array.FindIndex(pat, v => v != null);
        layout.Memory.Refresh();
        foreach (var seg in layout.Memory.Segments.Where(x => x.Va >= layout.HeapBase && x.Va < layout.HeapBase + layout.HeapSize))
            for (ulong off = 0; off < seg.Size && found < max; off += 1 << 20)
            {
                int len = (int)Math.Min((1UL << 20) + (ulong)span, seg.Size - off);
                var buf = new byte[len];
                if (!layout.Memory.Process.Read(seg.Host + off, buf)) continue;
                long V(int i) => st == 2 ? BitConverter.ToUInt16(buf, i) : st == 4 ? BitConverter.ToUInt32(buf, i) : buf[i]; // stride 1 or > 4: one byte per element
                for (int i = 0; i + span <= len && i < (1 << 20) && found < max; i += st is 2 or 4 ? st : 1)
                {
                    if (V(i + first * st) != pat[first]) continue;
                    bool ok = true;
                    for (int k = 0; k < pat.Length && ok; k++) if (pat[k] is long w && V(i + k * st) != w) ok = false;
                    if (!ok) continue;
                    found++;
                    ulong va = seg.Va + off + (ulong)i;
                    Console.WriteLine($"{layout.FormatAddress(va)}  " + string.Join(" ", Enumerable.Range(-4, pat.Length + 8).Select(k => i + k * st).Where(j => j >= 0 && j + st <= len).Select(j => V(j).ToString())));
                }
            }
        Console.WriteLine($"{found} hit(s)");
        break;
    }
    case "bitpack": // bitpack <bits per value> <index of first value> <v1,v2,?,...> [max]: heap arrays of packed little-endian bit fields,
                    // starting on a byte boundary, where element <index>+k holds vk (read-only)
    {
        int w = int.Parse(argv[1]), first = int.Parse(argv[2]);
        var pat = argv[3].Split(',').Select(t => t.Trim() == "?" ? (int?)null : int.Parse(t)).ToArray();
        int max = argv.Count > 4 ? int.Parse(argv[4]) : 30, found = 0;
        int span = ((first + pat.Length) * w + 7) / 8 + 8;
        ulong mask = (1UL << w) - 1;
        int anchor = Enumerable.Range(0, pat.Length).Where(k => pat[k] != null).OrderByDescending(k => pat[k]).First();
        layout.Memory.Refresh();
        foreach (var seg in layout.Memory.Segments.Where(x => x.Va >= layout.HeapBase && x.Va < layout.HeapBase + layout.HeapSize))
            for (ulong off = 0; off < seg.Size && found < max; off += 1 << 20)
            {
                int len = (int)Math.Min((1UL << 20) + (ulong)span, seg.Size - off);
                var buf = new byte[len];
                if (!layout.Memory.Process.Read(seg.Host + off, buf)) continue;
                int Get(int s, int idx) { int bit = idx * w; return (int)((BitConverter.ToUInt64(buf, s + (bit >> 3)) >> (bit & 7)) & mask); }
                for (int s = 0; s + span <= len && s < (1 << 20) && found < max; s++)
                {
                    if (Get(s, first + anchor) != pat[anchor]) continue;
                    bool ok = true;
                    for (int k = 0; k < pat.Length && ok; k++) if (pat[k] is int v && Get(s, first + k) != v) ok = false;
                    if (!ok) continue;
                    found++;
                    Console.WriteLine($"{layout.FormatAddress(seg.Va + off + (ulong)s),-28} " + string.Join(" ", Enumerable.Range(0, Math.Min(first + pat.Length + 4, 70)).Select(i => Get(s, i).ToString())));
                }
            }
        Console.WriteLine($"{found} hit(s)");
        break;
    }
    case "perks": // perks: every RTTS perk's level and upgrade slots (read-only)
    {
        if (PerkTable.Read(layout, out var why) is not byte[] t) { Console.Error.WriteLine($"Perk table not readable: {why}"); return 6; }
        Console.WriteLine($"Perk table at {layout.FormatAddress(PerkTable.Locate(layout, out _)!.Value)}");
        for (int i = 0; i < PerkTable.Count; i++)
        {
            int lv = PerkTable.Level(t, i);
            Console.WriteLine($"{i,2} {PerkTable.Category(i),-11} {PerkTable.Names[i],-24} {(lv == 5 ? "Mastered" : $"Level {lv}"),-9} {BitConverter.ToString(t, i * 4, 4).Replace('-', ' ')}");
        }
        break;
    }
    case "perkset": // perkset "<perk name or id>" <s1,s2,s3,s4 hex, ff = empty> --backed-up: set one perk's upgrade slots (guarded write)
    {
        if (warn != null) { Console.Error.WriteLine("Refused: wrong game build."); return 5; }
        if (PerkTable.Find(argv[1]) is not int id) { Console.Error.WriteLine($"No perk named {argv[1]}"); return 6; }
        var slots = argv[2].Split(',').Select(x => Convert.ToByte(x.Trim(), 16)).ToArray();
        if (PerkTable.Read(layout, out var why) is not byte[] t) { Console.Error.WriteLine($"Refused: {why}"); return 6; }
        Console.WriteLine($"{PerkTable.Names[id]}: {BitConverter.ToString(t, id * 4, 4).Replace('-', ' ')} (Level {PerkTable.Level(t, id)})");
        if (PerkTable.WriteSlots(layout, id, slots) is string err) { Console.Error.WriteLine($"Refused: {err}"); return 6; }
        var now = PerkTable.Read(layout, out _)!;
        var diff = Enumerable.Range(0, now.Length).Where(k => now[k] != t[k]).ToList();
        Console.WriteLine($"{PerkTable.Names[id]}: {BitConverter.ToString(now, id * 4, 4).Replace('-', ' ')} (Level {PerkTable.Level(now, id)}); bytes changed in the table: {diff.Count} (all within this perk: {diff.All(k => k / 4 == id)})");
        break;
    }
    case "peek": // peek <file>: each line "VA LEN" (hex VA, decimal length) -> "VA hex bytes" (read-only)
    {
        layout.Memory.Refresh();
        foreach (var line in File.ReadAllLines(argv[1]))
        {
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries); if (p.Length < 2) continue;
            var b = layout.Memory.ReadBytes(Hex(p[0]), int.Parse(p[1]));
            Console.WriteLine($"{p[0]} " + (b == null ? "unmapped" : BitConverter.ToString(b).Replace('-', ' ')));
        }
        break;
    }
    case "seqany": // seqany <max stride> <v1,v2,?,...> [max]: like seq with one byte per element, trying every stride 1..max in one pass (read-only)
    {
        int maxSt = int.Parse(argv[1]);
        var pat = argv[2].Split(',').Select(t => t.Trim() == "?" ? (int?)null : int.Parse(t)).ToArray();
        int max = argv.Count > 3 ? int.Parse(argv[3]) : 50, found = 0, span = pat.Length * maxSt;
        // Anchor on the known element whose value is rarest in a sample (values 0/1 are everywhere).
        int anchor = Enumerable.Range(0, pat.Length).Where(k => pat[k] != null).OrderByDescending(k => pat[k]).First();
        layout.Memory.Refresh();
        foreach (var seg in layout.Memory.Segments.Where(x => x.Va >= layout.HeapBase && x.Va < layout.HeapBase + layout.HeapSize))
            for (ulong off = 0; off < seg.Size && found < max; off += 1 << 20)
            {
                int pre = (int)Math.Min(off, (ulong)span);
                int len = (int)Math.Min((1UL << 20) + (ulong)(pre + span), seg.Size - off + (ulong)pre);
                var buf = new byte[len];
                if (!layout.Memory.Process.Read(seg.Host + off - (ulong)pre, buf)) continue;
                byte av = (byte)pat[anchor]!.Value;
                for (int i = pre; i < pre + (1 << 20) && i < len && found < max; i++)
                {
                    if (buf[i] != av) continue;
                    for (int st = 1; st <= maxSt && found < max; st++)
                    {
                        int b0 = i - anchor * st;
                        if (b0 < 0 || b0 + (pat.Length - 1) * st >= len) continue;
                        bool ok = true;
                        for (int k = 0; k < pat.Length && ok; k++) if (pat[k] is int w && buf[b0 + k * st] != w) ok = false;
                        if (!ok) continue;
                        found++;
                        ulong va = seg.Va + off - (ulong)pre + (ulong)b0;
                        Console.WriteLine($"{layout.FormatAddress(va),-28} stride {st,3}  " + string.Join(" ", Enumerable.Range(0, pat.Length).Select(k => buf[b0 + k * st].ToString())));
                    }
                }
            }
        Console.WriteLine($"{found} hit(s)");
        break;
    }
    case "myedits": // myedits [--reapply --backed-up]: remembered player edits for this career, and which the game changed
    {
        if (PT.UserName(layout) is not string career) { Console.Error.WriteLine("Career not readable (loading?)."); return 6; }
        var mem = EditMemory.Open(MemoryDir_(), career, layout.BuildId);
        var st = mem.Status(layout, PT.All(layout));
        Console.WriteLine($"{career}: {st.Count} remembered edit(s) ({mem.Path})");
        foreach (var x in st) Console.WriteLine($"  {x.Edit.Player,-22} {x.Edit.Field,-26} yours {PT.DescribeField(x.Edit.Field, x.Edit.Value),-6} original {PT.DescribeField(x.Edit.Field, x.Edit.Original),-6} {x.State}");
        if (!argv.Contains("--reapply")) break;
        if (warn != null) { Console.Error.WriteLine("Refused: wrong game build."); return 5; }
        var (n, err) = mem.Reapply(layout, st, Remembering());
        Console.WriteLine(err == null ? $"re-applied {n}" : $"STOPPED after {n}: {err}");
        if (err != null) return 5;
        break;
    }
    case "leaguecsv": // leaguecsv <file.csv>: every player's ratings and settings (read-only)
    {
        var all = PS.TakeAll(layout);
        File.WriteAllText(argv[1], PS.ToCsv(all), new System.Text.UTF8Encoding(true));
        Console.WriteLine($"{all.Count} players -> {argv[1]}");
        break;
    }
    case "segments":
        foreach (var s in layout.Memory.Segments) Console.WriteLine(s);
        break;
    case "dumpmain": // dumpmain <file.bin>: main's module image, plus <file.bin>.json with its VA, MOD0 offset, size and build (read-only; input for tools/sigfind.py)
    {
        var m = layout.Main ?? throw new InvalidOperationException("Main module not found.");
        var img = new byte[m.Size];
        int missing = 0;
        for (ulong o = 0; o < m.Size; o += 0x1000)
            if (!layout.Memory.Read(m.Va + o, img.AsSpan((int)o, (int)Math.Min(0x1000UL, m.Size - o)))) missing++;
        File.WriteAllBytes(argv[1], img);
        File.WriteAllText(argv[1] + ".json", System.Text.Json.JsonSerializer.Serialize(new
        {
            Va = $"{m.Va:X}", Mod0 = $"{m.Mod0Va - m.Va:X}", Size = $"{m.Size:X}", Build = m.BuildId, TitleId = layout.TitleId,
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"main {m.Va:X} size {m.Size:X} MOD0 +{m.Mod0Va - m.Va:X} build {m.BuildId?[..16]} -> {argv[1]}" + (missing > 0 ? $" ({missing} unreadable pages left as zeros)" : ""));
        break;
    }
    default:
        Usage(); return 1;
}
return 0;

// Player writes from the CLI go into the same per-career edit memory as the app's.
EditHistory? Remembering()
{
    if (PT.UserName(layout!) is not string career) { Console.Error.WriteLine("Note: career not readable; this edit will not be remembered."); return null; }
    var mem = EditMemory.Open(MemoryDir_(), career, layout!.BuildId);
    var h = new EditHistory();
    h.Recorded += (r, undone) => { if (r.Player != null && r.OldValue is int o && r.NewValue is int n) mem.Remember(r.Player, r.Field, undone ? n : o, undone ? o : n); };
    return h;
}

PlayerRef? OnePlayer(string name)
{
    var ps = PT.All(layout!).Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
    if (ps.Count == 1) return ps[0];
    Console.Error.WriteLine($"Refused: {ps.Count} players named {name}.");
    return null;
}

static string MemoryDir_() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShowTrainer", "edit-memory");

double? Tol() => tolOpt != null ? double.Parse(tolOpt, CultureInfo.InvariantCulture) : null;

void PrintResults(ScanResults r, int max)
{
    Console.WriteLine($"Scan #{r.ScanNumber} ({r.Description}): {r.Count:N0} results{(r.Truncated ? " (truncated)" : "")}");
    if (r.IsSnapshot) return;
    for (int i = 0; i < Math.Min(max, r.Addresses.Length); i++)
    {
        var va = r.Addresses[i];
        var cur = layout!.Memory.ReadBytes(va, r.ValueSize);
        Console.WriteLine($"  {layout.FormatAddress(va),-48} at-scan={ValueCodec.Format(r.Kind, r.ValueAt(i)),-12} now={(cur != null ? ValueCodec.Format(r.Kind, cur) : "?")}");
    }
}

IProgress<double> Progress()
{
    int last = -1;
    return new Progress<double>(p => { int pc = (int)(p * 100); if (pc / 10 != last / 10) { last = pc; Console.Write($"\r  {pc}%  "); } });
}

static ulong Hex(string s) => ulong.Parse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s, NumberStyles.HexNumber);

static void Usage() => Console.WriteLine("""
usage: showtrainer-cli <command> [args] [--session file] [--pid n] [-v]
  list                                       list emulator processes
  detect                                     find guest memory, modules, heap, build id
  first <kind> exact <value> [--scope heap|main|all] [--align n] [--tol t]
  first <kind> between <lo> <hi>
  first <kind> unknown                       snapshot for changed/unchanged scans
  next  <exact|changed|unchanged|increased|decreased|increasedby|decreasedby|between> [v1] [v2]
  results [n]                                show results with live values
  read <va> <kind>
  sigcheck                                   static roots by profile offset and by code signature (no writes)
  sigtest [main.bin] [profile.json]          offline: decoder self-test, then every profile signature on a dumpmain file
  dumpmain <file.bin>                        main's image + <file>.json (for tools/sigfind.py; no writes)
  check                                      test every saved entry (no writes)
  set <entry name> <value> [--backed-up]     guarded write to a saved entry
      [--confirm-tokens N]                   unverified build: N = the token count shown in-game (must equal the value read)
  hexdump <va> [len] | segments
  players <name part>                        find players, show ratings
  pinfo <name part>                          positions, role, two-way, quirks
  pset "<full name>" "<field>" <value> [--backed-up] guarded write: a rating (0-99) or a setting
                                             e.g. "Quirk: Dead Red" on, "Pitching role" CP, "Secondary RF" 1
  psnap "<full name>" [file]                 save a player's ratings and settings
  pdiff "<full name>" <file>                 compare with a snapshot (no writes)
  prestore "<full name>" <file> [--backed-up] write a snapshot's values back
  leaguesnap <file> | leaguediff <file> [n]  snapshot every player / list who changed since
  leaguecsv <file.csv>                       every player's ratings and settings as CSV
  myedits [--reapply [--backed-up]]          remembered player edits (shared with the app); re-apply ones the game changed
kinds: byte int16 int32 int64 float double
writes back up the save automatically (once per run) and are refused if that fails; --backed-up skips the backup
""");
