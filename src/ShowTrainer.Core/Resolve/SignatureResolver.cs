using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using ShowTrainer.Core.Guest;
using ShowTrainer.Core.Infra;
using ShowTrainer.Core.Session;

namespace ShowTrainer.Core.Resolve;

/// <summary>How far the static roots for this launch can be trusted.</summary>
public enum RootTrust
{
    /// <summary>Not attached, or main not found.</summary>
    None,
    /// <summary>The build ID matches the profile: the profile's offsets are used (signatures are only a cross-check).</summary>
    Known,
    /// <summary>A different build: every signature matched exactly once and its result is used. Writes also need the RTTS player check.</summary>
    Unverified,
    /// <summary>A different build and at least one signature failed: nothing resolves.</summary>
    Refused,
}

/// <summary>The names of the roots that features hang off (profile <see cref="RootSignature.Name"/>).</summary>
public static class RootNames
{
    public const string Tokens = "tokens", Rtts = "rtts", Stats = "stats", PerkSlots = "perkslots", PerkRecords = "perkrecs";
    /// <summary>Field signature: the token count's offset in the [main+tokens] record (+12C0 on v1.0.20).</summary>
    public const string TokenField = "tokenfield";
}

/// <summary>One signature's result: where it matched and what it decodes to (a root's offset from main, or for a field
/// signature the field offset in its record), or why it failed.</summary>
public sealed record SignatureHit(string Name, int Matches, long? Offset, ulong? MatchVa, string? Error, bool Field = false);

/// <summary>The roots in main for this launch.</summary>
public sealed class GameRoots
{
    public RootTrust Trust { get; init; }
    /// <summary>The root offsets in use (empty when refused).</summary>
    public Dictionary<string, long> Offsets { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The field offsets in use (field signatures). A field missing here is unknown for this launch.</summary>
    public Dictionary<string, long> Fields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Why a field is missing from <see cref="Fields"/> (its signature failed on an unverified build).</summary>
    public Dictionary<string, string> FieldErrors { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The offsets the profile records for its own build (roots and fields, by signature name).</summary>
    public Dictionary<string, long> ProfileOffsets { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SignatureHit> Signatures { get; init; } = new();
    public string Reason { get; init; } = "";
    public string? ProfilePath { get; init; }

    /// <summary>The Perks screen's copy of the token count (known build only: it has no signature). Null = can't be detected.</summary>
    public TokenCacheInfo? TokenCache { get; init; }
    /// <summary>On an unverified build: the user said the token count the trainer read matches the screen (once per attach).</summary>
    public bool TokensConfirmed { get; set; }

    public long? Get(string name) => Offsets.TryGetValue(name, out var v) ? v : null;
    public long? GetField(string name) => Fields.TryGetValue(name, out var v) ? v : null;
    public bool Usable => Trust is RootTrust.Known or RootTrust.Unverified;
}

/// <summary>Finds static roots from the ARM64 code in main's .text that loads them (ADRP + ADD/LDR), so the trainer can
/// follow a game update without new hard-coded offsets.</summary>
public static class SignatureResolver
{
    /// <summary>main's .text: from the module start to the page holding the MOD0 header (the start of .rodata in this toolchain).</summary>
    public static (ulong Start, ulong End)? TextRange(GuestLayout l)
    {
        var m = l.Main;
        if (m == null) return null;
        ulong end = m.Mod0Va & ~0xFFFUL;
        return end > m.Va && end <= m.End ? (m.Va, end) : null;
    }

    /// <summary>main's .text as instruction words, or null if it can't be read.</summary>
    public static uint[]? ReadText(GuestLayout l)
    {
        if (TextRange(l) is not var (start, end)) return null;
        var b = l.Memory.ReadBytes(start, (int)(end - start));
        return b == null ? null : MemoryMarshal.Cast<byte, uint>(b).ToArray();
    }

    /// <summary>Parses "90000008/9F00001F 91000108/FFC003FF F9400108 ..." (word or word/mask).</summary>
    public static bool TryParse(string pattern, out uint[] values, out uint[] masks, out string? error)
    {
        var parts = pattern.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        values = new uint[parts.Length]; masks = new uint[parts.Length]; error = null;
        for (int i = 0; i < parts.Length; i++)
        {
            var vm = parts[i].Split('/');
            if (vm.Length > 2 || !uint.TryParse(vm[0], NumberStyles.HexNumber, null, out values[i])) { error = $"bad word '{parts[i]}'"; return false; }
            masks[i] = 0xFFFFFFFF;
            if (vm.Length == 2 && !uint.TryParse(vm[1], NumberStyles.HexNumber, null, out masks[i])) { error = $"bad mask '{parts[i]}'"; return false; }
            values[i] &= masks[i];
        }
        if (parts.Length == 0) error = "empty pattern";
        return error == null;
    }

    /// <summary>Scans .text for the pattern; it must match exactly once. A root signature must decode to an address in
    /// main's .data/.bss; a field signature to an LDRH/STRH pair with the same base register and offset.</summary>
    public static SignatureHit Find(GuestLayout l, uint[] text, RootSignature s)
    {
        var (start, end) = TextRange(l)!.Value;
        return Find(text, start, end, l.Main!.Va, l.Main.End, s);
    }

    /// <summary><see cref="Find(GuestLayout, uint[], RootSignature)"/> on .text words from anywhere (a live game or a dump file):
    /// <paramref name="text"/> starts at <paramref name="textStart"/> and .rodata starts at <paramref name="textEnd"/>.</summary>
    public static SignatureHit Find(uint[] text, ulong textStart, ulong textEnd, ulong mainVa, ulong mainEnd, RootSignature s)
    {
        bool field = s.IsField;
        if (!TryParse(s.Pattern, out var v, out var m, out var err)) return new(s.Name, 0, null, null, err, field);
        if (field)
        {
            if (s.Load < 0 || s.Load >= v.Length || s.Store < 0 || s.Store >= v.Length || s.Load == s.Store)
                return new(s.Name, 0, null, null, "LDRH/STRH index outside the pattern", true);
        }
        else if (s.Adrp < 0 || s.Adrp >= v.Length || s.Lo <= s.Adrp || s.Lo >= v.Length) return new(s.Name, 0, null, null, "ADRP/low-12 index outside the pattern");
        var matches = Matches(text, v, m);
        if (matches.Count != 1)
            return new(s.Name, matches.Count, null, matches.Count > 0 ? textStart + (ulong)matches[0] * 4 : null,
                matches.Count == 0 ? "pattern not found in main's code" : $"pattern matched {matches.Count} times (needs exactly 1)", field);
        int at = matches[0];
        ulong va = textStart + (ulong)at * 4;
        if (field)
            return DecodeField(text[at + s.Load], text[at + s.Store], out err) is long fo ? new(s.Name, 1, fo, va, null, true) : new(s.Name, 1, null, va, err, true);
        ulong pc = textStart + (ulong)(at + s.Adrp) * 4;
        if (Decode(pc, text[at + s.Adrp], text[at + s.Lo], out err) is not ulong target) return new(s.Name, 1, null, va, err);
        if (target < textEnd || target >= mainEnd) return new(s.Name, 1, null, va, $"decodes to {target:X}, outside main's data");
        return new(s.Name, 1, (long)(target - mainVa), va, null);
    }

    /// <summary>Every index where the masked pattern matches.</summary>
    public static List<int> Matches(uint[] text, uint[] v, uint[] m)
    {
        var matches = new List<int>();
        int last = text.Length - v.Length;
        uint v0 = v[0], m0 = m[0];
        for (int i = 0; i <= last; i++)
        {
            if ((text[i] & m0) != v0) continue;
            int k = 1;
            while (k < v.Length && (text[i + k] & m[k]) == v[k]) k++;
            if (k == v.Length) matches.Add(i);
        }
        return matches;
    }

    /// <summary>LDRH Wt, [Xn, #imm] (0x79400000 class) or STRH Wt, [Xn, #imm] (0x79000000 class), unsigned offset:
    /// offset = imm12 &lt;&lt; 1. False for any other instruction.</summary>
    public static bool DecodeHalfword(uint w, out bool load, out int rn, out int rt, out long offset)
    {
        uint op = w & 0xFFC00000;
        load = op == 0x79400000; rn = (int)((w >> 5) & 31); rt = (int)(w & 31);
        offset = (long)((w >> 10) & 0xFFF) << 1;
        return load || op == 0x79000000;
    }

    /// <summary>The field offset that an LDRH and an STRH share, or null (with why) unless both are what they claim to be and
    /// use the same base register and offset.</summary>
    public static long? DecodeField(uint ldrh, uint strh, out string? error)
    {
        error = null;
        if (!DecodeHalfword(ldrh, out var isLoad, out var ln, out _, out var lo) || !isLoad) { error = "the load word is not an LDRH (unsigned offset)"; return null; }
        if (!DecodeHalfword(strh, out var isLoad2, out var sn, out _, out var so) || isLoad2) { error = "the store word is not an STRH (unsigned offset)"; return null; }
        if (ln != sn) { error = $"the LDRH and STRH use different base registers (x{ln}, x{sn})"; return null; }
        if (lo != so) { error = $"the LDRH and STRH use different offsets (+{lo:X}, +{so:X})"; return null; }
        return lo;
    }

    /// <summary>ADRP Xd, page at <paramref name="pc"/> plus the ADD Xd', Xd, #lo12 or LDR/STR Rt, [Xd, #lo12] that uses it.</summary>
    public static ulong? Decode(ulong pc, uint adrp, uint lo, out string? error)
    {
        error = null;
        if ((adrp & 0x9F000000) != 0x90000000) { error = "the ADRP word is not an ADRP"; return null; }
        int rd = (int)(adrp & 31);
        long imm = ((long)((adrp >> 5) & 0x7FFFF) << 2) | ((adrp >> 29) & 3);
        imm = (imm << 43) >> 43; // sign-extend 21 bits
        ulong page = (ulong)((long)(pc & ~0xFFFUL) + (imm << 12));
        if ((int)((lo >> 5) & 31) != rd) { error = "the low-12 instruction does not use the ADRP register"; return null; }
        uint imm12 = (lo >> 10) & 0xFFF;
        if ((lo & 0xFF800000) == 0x91000000) return page + ((ulong)imm12 << (int)(((lo >> 22) & 1) * 12)); // ADD Xd, Xn, #imm
        if ((lo & 0x3F000000) == 0x39000000) return page + ((ulong)imm12 << (int)(lo >> 30));             // LDR/STR (GPR, unsigned offset)
        error = "the low-12 instruction is not an ADD or LDR/STR immediate";
        return null;
    }
}

/// <summary>Decides which root offsets to use for this launch, and gates writes on builds the profile was not made for.</summary>
public static class RootResolver
{
    /// <summary>The build every hard-coded offset was found on (v1.0.20), used when no profile is available.</summary>
    public const string BuiltInBuild = "AEE20BBC6F47C0D8";
    private static readonly Dictionary<string, long> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        [RootNames.Tokens] = 0x2C5C9D8, [RootNames.Rtts] = 0x3A88798, [RootNames.Stats] = 0x3A88600,
        [RootNames.PerkSlots] = 0x2C53E50, [RootNames.PerkRecords] = 0x2280EF8,
    };

    /// <summary>Field offsets on the built-in build (field signatures).</summary>
    private static readonly Dictionary<string, long> BuiltInFields = new(StringComparer.OrdinalIgnoreCase)
    {
        [RootNames.TokenField] = 0x12C0,
    };

    /// <summary>The Perks screen token copy on the built-in build (found 2026-12-02: [[main+3ACE160]+10] is the current screen's
    /// controller; on the Perks screen it is the perk manager, vtable main+21BA098, with the copy at +9E).</summary>
    private static TokenCacheInfo BuiltInTokenCache() => new()
    {
        Object = new PointerChain { BaseOffset = 0x3ACE160, Offsets = { 0x10, 0 } }, Vtable = 0x21BA098, Field = 0x9E,
    };

    private static bool IsBuiltInBuild(GuestLayout l) => l.BuildId?.StartsWith(BuiltInBuild, StringComparison.OrdinalIgnoreCase) == true;

    private static string Show(SignatureHit h, long? v) => v is not long x ? "?" : h.Field ? $"+{x:X}" : $"main+{x:X}";

    /// <summary>Runs every signature in the profile and picks the offsets:
    /// same build as the profile: the profile's offsets, with a logged warning for each signature that fails or disagrees;
    /// another build: the signature results, only if every root signature matched exactly once; otherwise refused.
    /// A failed field signature on another build does not refuse the roots: only that field stays unknown (and the entries
    /// that use it unresolved).</summary>
    public static GameRoots Resolve(GuestLayout l, TrainerSession? profile, string? profilePath)
    {
        if (l.Main == null) return new GameRoots { Trust = RootTrust.None, Reason = "main module not found" };
        var sigs = profile?.Roots ?? new();
        var prof = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sigs) prof[s.Name] = s.Offset;
        bool known = profile?.BuildId != null && l.BuildId != null && profile.BuildId.Equals(l.BuildId, StringComparison.OrdinalIgnoreCase);

        var hits = new List<SignatureHit>();
        if (sigs.Count > 0)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var text = SignatureResolver.ReadText(l);
            foreach (var s in sigs)
                hits.Add(text == null ? new SignatureHit(s.Name, 0, null, null, "main's code could not be read", s.IsField) : SignatureResolver.Find(l, text, s));
            Log.Info($"Signatures: {hits.Count} scanned over {(text?.Length ?? 0) * 4 / 1024} KB of .text in {sw.ElapsedMilliseconds} ms");
        }
        foreach (var h in hits)
            Log.Info($"Signature {h.Name}: {(h.Error ?? (h.Field ? "field " : "") + Show(h, h.Offset))} (profile {Show(h, prof.TryGetValue(h.Name, out var po) ? po : null)})");

        if (known || (profile?.Roots == null && IsBuiltInBuild(l)))
        {
            var use = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var fields = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in sigs) (s.IsField ? fields : use)[s.Name] = s.Offset;
            if (IsBuiltInBuild(l))
            {
                foreach (var kv in BuiltIn) use.TryAdd(kv.Key, kv.Value);
                foreach (var kv in BuiltInFields) fields.TryAdd(kv.Key, kv.Value);
            }
            int bad = 0;
            foreach (var h in hits)
            {
                if (h.Error != null) { bad++; Log.Warn($"Signature {h.Name} failed on the known build: {h.Error}. Using the profile offset."); }
                else if (h.Offset != prof[h.Name]) { bad++; Log.Warn($"Signature {h.Name} gives {Show(h, h.Offset)} but the profile says {Show(h, prof[h.Name])}. Using the profile offset."); }
            }
            string why = known
                ? (hits.Count == 0 ? "build matches the profile (it has no signatures)" : bad == 0 ? $"build matches the profile; all {hits.Count} signatures agree" : $"build matches the profile; {bad} of {hits.Count} signatures disagree (see log)")
                : "built-in offsets for build " + BuiltInBuild;
            var cache = profile?.TokenCache ?? (IsBuiltInBuild(l) ? BuiltInTokenCache() : null);
            return new GameRoots { Trust = RootTrust.Known, Offsets = use, Fields = fields, ProfileOffsets = prof, Signatures = hits, Reason = why, ProfilePath = profilePath, TokenCache = cache };
        }

        var rootHits = hits.Where(h => !h.Field).ToList();
        if (rootHits.Count == 0)
            return Refused(prof, hits, profilePath, profile == null ? $"no profile for title {l.TitleId ?? "?"}" : "unknown game build and the profile has no signatures");
        var failed = rootHits.Where(h => h.Error != null).ToList();
        if (failed.Count > 0)
            return Refused(prof, hits, profilePath, "unknown game build; " + string.Join("; ", failed.Select(h => $"signature {h.Name}: {h.Error}")));
        var offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in rootHits) offsets[h.Name] = h.Offset!.Value;
        var fieldOffsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var fieldErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in hits.Where(h => h.Field))
        {
            if (h.Error == null) fieldOffsets[h.Name] = h.Offset!.Value;
            else { fieldErrors[h.Name] = h.Error; Log.Warn($"Field signature {h.Name} failed on this build ({h.Error}): entries that use it stay unresolved; everything else keeps working"); }
        }
        Log.Warn($"Unverified game version {l.BuildId?[..16]}: using signature results for {offsets.Count} roots and {fieldOffsets.Count} fields");
        string reason = $"unknown game build; all {rootHits.Count} root signatures matched once";
        if (fieldErrors.Count > 0) reason += "; " + string.Join("; ", fieldErrors.Select(kv => $"field signature {kv.Key} failed ({kv.Value})"));
        return new GameRoots { Trust = RootTrust.Unverified, Offsets = offsets, Fields = fieldOffsets, FieldErrors = fieldErrors, ProfileOffsets = prof, Signatures = hits,
            ProfilePath = profilePath, Reason = reason };
    }

    private static GameRoots Refused(Dictionary<string, long> prof, List<SignatureHit> hits, string? path, string why)
    {
        Log.Warn("Roots refused: " + why);
        return new GameRoots { Trust = RootTrust.Refused, ProfileOffsets = prof, Signatures = hits, ProfilePath = path, Reason = why };
    }

    /// <summary>The roots for this layout (built-in ones for the known build when detection did not set any).</summary>
    public static GameRoots For(GuestLayout l) => l.Roots ??= l.Main == null ? new GameRoots { Trust = RootTrust.None, Reason = "main module not found" }
        : IsBuiltInBuild(l) ? new GameRoots { Trust = RootTrust.Known, Offsets = new(BuiltIn, StringComparer.OrdinalIgnoreCase),
            Fields = new(BuiltInFields, StringComparer.OrdinalIgnoreCase), TokenCache = BuiltInTokenCache(), Reason = "built-in offsets for build " + BuiltInBuild }
        : new GameRoots { Trust = RootTrust.Refused, Reason = "unknown game build and no profile was loaded" };

    /// <summary>A root's offset from main for this launch, or null.</summary>
    public static long? Root(GuestLayout l, string name) => For(l).Get(name);

    /// <summary>The token count's offset in the [main+tokens] record for this launch (the "tokenfield" signature; +12C0 on
    /// v1.0.20), or null when it is unknown (its signature failed on an unverified build, or no usable roots).</summary>
    public static long? TokenField(GuestLayout l) => For(l).GetField(RootNames.TokenField);

    /// <summary>Checked before every memory write (on top of each write's own guards). Null = allowed.
    /// On an unverified build the RTTS player and the stats object must pass <see cref="CheckPlayerAndStats"/>.</summary>
    public static string? WriteGate(GuestLayout l)
    {
        var g = For(l);
        switch (g.Trust)
        {
            case RootTrust.Known: return null;
            case RootTrust.Unverified: return CheckPlayerAndStats(l) is string why ? "unverified game version: " + why : null;
            default: return $"game version not recognised ({g.Reason})";
        }
    }

    /// <summary>Null when the RTTS player entry looks right (a parsed name and ratings pointer, and the row before it holding
    /// the previous player ID, since the ID is the row index) and the stats object [[main+stats]+0] carries the same ID at +130.
    /// The rtts root is an array whose other elements are real players too, so a valid-looking player alone is not enough.</summary>
    public static string? CheckPlayerAndStats(GuestLayout l)
    {
        if (PlayerTable.UserEntry(l) is not ulong e) return "the RTTS player entry is not readable (loading?)";
        var b = l.Memory.ReadBytes(e - PlayerTable.Stride, PlayerTable.Stride * 2);
        if (b == null) return "the RTTS player entry is not readable (loading?)";
        var row = b.AsSpan(PlayerTable.Stride).ToArray();
        if (PlayerTable.Parse(l, row, e) == null) return "the RTTS player entry does not look like a player (name check failed)";
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(0x98)), prev = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x98));
        if (id == 0 || prev != id - 1) return $"the RTTS player ID check failed (ID {id}, previous row {prev})";
        if (Root(l, RootNames.Stats) is not long st || l.Memory.ReadU64(l.Main!.Va + (ulong)st) is not ulong s1 || s1 == 0
            || l.Memory.ReadU64(s1) is not ulong so || so == 0 || l.Memory.ReadBytes(so + 0x130, 2) is not { } ob)
            return "the stats object is not readable (loading?)";
        if (BinaryPrimitives.ReadUInt16LittleEndian(ob) != id)
            return $"the stats object belongs to player {BinaryPrimitives.ReadUInt16LittleEndian(ob)}, not the RTTS player {id}";
        return null;
    }

    /// <summary>On an unverified build, moves a profile's chains onto the signature roots. Alternate chains start at
    /// other statics that have no signature, so they are dropped (MinAgree becomes 1); chains with no root stay unresolved.
    /// A chain under a root that a field signature covers (its last offset equals the field's profile offset) gets the
    /// field offset found on this build, or stays unresolved when that field signature failed.</summary>
    public static void Rebase(TrainerSession s, GameRoots g)
    {
        if (g.Trust != RootTrust.Unverified) return;
        var sigs = s.Roots ?? new();
        var byOffset = sigs.Where(r => !r.IsField).GroupBy(r => r.Offset).ToDictionary(x => x.Key, x => x.First().Name);
        var fieldSigs = sigs.Where(r => r.IsField && r.Root != null).ToList();
        foreach (var e in s.Entries)
        {
            e.AltPointers = null; e.MinAgree = 1; e.MainOffset = null; e.HeapOffset = null; e.Address = 0; e.Resolved = false;
            if (e.Pointer is not { } p) continue;
            var name = p.Root ?? (byOffset.TryGetValue(p.BaseOffset, out var n) ? n : null);
            if (name == null || g.Get(name) is not long o) { Log.Warn($"{e.Name}: no signature for its root main+{p.BaseOffset:X}; left unresolved"); e.Pointer = null; continue; }
            p.Root = name; p.BaseOffset = o;
            foreach (var f in fieldSigs)
            {
                if (!name.Equals(f.Root, StringComparison.OrdinalIgnoreCase) || p.Offsets.Count == 0 || p.Offsets[^1] != f.Offset) continue;
                if (g.GetField(f.Name) is long fo)
                {
                    if (fo != f.Offset) Log.Warn($"{e.Name}: field {f.Name} moved from +{f.Offset:X} to +{fo:X} on this build");
                    p.Offsets[^1] = fo;
                }
                else
                {
                    Log.Warn($"{e.Name}: field signature {f.Name} failed ({(g.FieldErrors.TryGetValue(f.Name, out var why) ? why : "not found")}); left unresolved");
                    e.Pointer = null;
                }
                break;
            }
        }
        foreach (var r in sigs)
            if ((r.IsField ? g.GetField(r.Name) : g.Get(r.Name)) is long o) r.Offset = o;
    }
}
