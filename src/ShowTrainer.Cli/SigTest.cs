using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using ShowTrainer.Core.Resolve;
using ShowTrainer.Core.Session;

/// <summary>Offline signature tests (no game needed): <c>sigtest [main.bin] [profile.json]</c>.
/// 1. Decoder self-test on hand-built instruction words (LDRH/STRH unsigned offset, and an ADRP + ADD root pair).
/// 2. With a dump from <c>dumpmain</c>: every signature in the profile through <see cref="SignatureResolver.Find(uint[], ulong, ulong, ulong, ulong, RootSignature)"/>,
///    compared with the profile's offsets. Exit code 0 = all passed.</summary>
static class SigTest
{
    public static int Run(List<string> args)
    {
        int fail = SelfTest();
        if (args.Count > 0) fail += Dump(args[0], args.ElementAtOrDefault(1));
        else Console.WriteLine("(no dump given: skipped the profile signatures; make one with 'dumpmain <file.bin>')");
        Console.WriteLine(fail == 0 ? "sigtest: all passed" : $"sigtest: {fail} FAILED");
        return fail == 0 ? 0 : 7;
    }

    // Hand-built words. STRH/LDRH (unsigned offset): size 01, 111001, opc 00 = store / 01 = load, imm12 = offset >> 1, Rn, Rt.
    static uint Strh(int rt, int rn, int offset) => 0x79000000u | ((uint)(offset >> 1) << 10) | ((uint)rn << 5) | (uint)rt;
    static uint Ldrh(int rt, int rn, int offset) => 0x79400000u | ((uint)(offset >> 1) << 10) | ((uint)rn << 5) | (uint)rt;

    static int SelfTest()
    {
        int fail = 0;
        void Check(string what, bool ok) { Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}"); if (!ok) fail++; }
        Console.WriteLine("Decoder self-test:");

        // The words on v1.0.20 (main+440930 / main+44095C), built by hand and as read from the game.
        uint st = Strh(20, 8, 0x12C0), ld = Ldrh(8, 8, 0x12C0);
        Check($"STRH w20,[x8,#0x12C0] builds as 79258114 (got {st:X8})", st == 0x79258114);
        Check($"LDRH w8,[x8,#0x12C0] builds as 79658108 (got {ld:X8})", ld == 0x79658108);
        Check("STRH decodes: store, base x8, Rt w20, offset 0x12C0",
            SignatureResolver.DecodeHalfword(st, out var l1, out var n1, out var t1, out var o1) && !l1 && n1 == 8 && t1 == 20 && o1 == 0x12C0);
        Check("LDRH decodes: load, base x8, Rt w8, offset 0x12C0",
            SignatureResolver.DecodeHalfword(ld, out var l2, out var n2, out var t2, out var o2) && l2 && n2 == 8 && t2 == 8 && o2 == 0x12C0);
        Check("largest offset: imm12 0xFFF -> 0x1FFE", SignatureResolver.DecodeHalfword(0x793FFC00, out _, out _, out _, out var o3) && o3 == 0x1FFE);
        Check("LDRH/STRH pair -> field +12C0", SignatureResolver.DecodeField(ld, st, out _) == 0x12C0);
        Check("different base registers fail", SignatureResolver.DecodeField(Ldrh(8, 9, 0x12C0), st, out var e1) == null && e1!.Contains("base"));
        Check("different offsets fail", SignatureResolver.DecodeField(Ldrh(8, 8, 0x12C2), st, out var e2) == null && e2!.Contains("offsets"));
        Check("load and store swapped fail", SignatureResolver.DecodeField(st, ld, out _) == null);
        Check("LDRB (39400108) is not a halfword load", !SignatureResolver.DecodeHalfword(0x39400108, out _, out _, out _, out _));
        Check("LDR x8 (F9400108) is not a halfword load", !SignatureResolver.DecodeHalfword(0xF9400108, out _, out _, out _, out _));
        Check("LDURH (unscaled, 78400108) is not accepted", !SignatureResolver.DecodeHalfword(0x78400108, out _, out _, out _, out _));
        Check("LDRSH (79C00108) is not accepted", !SignatureResolver.DecodeHalfword(0x79C00108, out _, out _, out _, out _));

        // A root pair: ADRP x8 at 0x1000 to page +0x5000, then LDR x8,[x8,#0x48] -> 0x6048.
        uint adrp = 0x90000008u | (5u & 3) << 29 | (5u >> 2) << 5, ldr = 0xF9400000u | (0x48u >> 3) << 10 | 8u << 5 | 8u;
        Check("ADRP + LDR root decodes to 0x6048", SignatureResolver.Decode(0x1000, adrp, ldr, out _) == 0x6048);

        // Find on a tiny synthetic .text: the field pattern must match once and decode; a second copy makes it ambiguous.
        var sig = new RootSignature { Name = "t", Kind = RootSignature.FieldKind, Root = "tokens", Pattern = "F94003E8 79000114/FFC003FF 2A1F03E0 79400108/FFC003FF", Store = 1, Load = 3 };
        uint[] text = { 0xD503201F, 0xF94003E8, st, 0x2A1F03E0, ld, 0xD65F03C0 };
        var h = SignatureResolver.Find(text, 0x1000, 0x2000, 0x1000, 0x3000, sig);
        Check($"Find on synthetic code -> field +12C0 at 0x1004 ({h.Error ?? $"+{h.Offset:X} at {h.MatchVa:X}"})", h is { Error: null, Offset: 0x12C0, MatchVa: 0x1004, Field: true });
        var twice = text.Concat(text).ToArray();
        Check("two matches are refused", SignatureResolver.Find(twice, 0x1000, 0x2000, 0x1000, 0x3000, sig).Error?.Contains("2 times") == true);
        var moved = (uint[])text.Clone(); moved[4] = Ldrh(8, 8, 0x12C4);
        Check("LDRH/STRH offsets that disagree are refused", SignatureResolver.Find(moved, 0x1000, 0x2000, 0x1000, 0x3000, sig).Error?.Contains("offsets") == true);

        // Rebase on an unverified build: the tokens chain takes the field offset found on that build; a failed field
        // signature leaves only the tokens entry unresolved; other entries keep their (rebased) roots.
        TrainerSession Session() => new()
        {
            Roots = new()
            {
                new RootSignature { Name = RootNames.Tokens, Offset = 0x2C5C9D8 },
                new RootSignature { Name = RootNames.Rtts, Offset = 0x3A88798 },
                new RootSignature { Name = RootNames.TokenField, Kind = RootSignature.FieldKind, Root = RootNames.Tokens, Offset = 0x12C0 },
            },
            Entries = new()
            {
                new AddressEntry { Name = "RTTS tokens", Kind = ShowTrainer.Core.Scan.ValueKind.Int16, Pointer = new PointerChain { Root = RootNames.Tokens, BaseOffset = 0x2C5C9D8, Offsets = { 0x12C0 } } },
                new AddressEntry { Name = "Other tokens-record field", Pointer = new PointerChain { BaseOffset = 0x2C5C9D8, Offsets = { 0x1200 } } },
                new AddressEntry { Name = "Player", Pointer = new PointerChain { Root = RootNames.Rtts, BaseOffset = 0x3A88798, Offsets = { 0x1E98, 0 } } },
            },
        };
        var offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { [RootNames.Tokens] = 0x2D00000, [RootNames.Rtts] = 0x3B00000 };
        var s1 = Session();
        RootResolver.Rebase(s1, new GameRoots { Trust = RootTrust.Unverified, Offsets = offsets, Fields = new(StringComparer.OrdinalIgnoreCase) { [RootNames.TokenField] = 0x1300 } });
        Check("Rebase: tokens chain gets the new root and field +1300",
            s1.Entries[0].Pointer is { BaseOffset: 0x2D00000 } p1 && p1.Offsets.SequenceEqual(new long[] { 0x1300 }) && s1.Roots![2].Offset == 0x1300);
        Check("Rebase: another field in the token record is left alone", s1.Entries[1].Pointer is { BaseOffset: 0x2D00000 } p2 && p2.Offsets[0] == 0x1200);
        var s2 = Session();
        RootResolver.Rebase(s2, new GameRoots { Trust = RootTrust.Unverified, Offsets = offsets, FieldErrors = new(StringComparer.OrdinalIgnoreCase) { [RootNames.TokenField] = "pattern not found in main's code" } });
        Check("Rebase with a failed tokenfield: tokens unresolved, player still rebased",
            s2.Entries[0].Pointer == null && s2.Entries[2].Pointer is { BaseOffset: 0x3B00000 });
        Check("TokenGuard: 9999 is plausible, 10000 and -1 are not",
            TokenGuard.Plausible(new byte[] { 0x0F, 0x27 }) == null && TokenGuard.Plausible(new byte[] { 0x10, 0x27 }) != null && TokenGuard.Plausible(new byte[] { 0xFF, 0xFF }) != null);
        Console.WriteLine();
        return fail;
    }

    static int Dump(string bin, string? profilePath)
    {
        using var meta = JsonDocument.Parse(File.ReadAllText(bin + ".json"));
        ulong H(string k) => ulong.Parse(meta.RootElement.GetProperty(k).GetString()!, NumberStyles.HexNumber);
        ulong va = H("Va"), mod0 = H("Mod0"), size = H("Size");
        string build = meta.RootElement.GetProperty("Build").GetString() ?? "?", title = meta.RootElement.GetProperty("TitleId").GetString() ?? "?";
        profilePath ??= Path.Combine(AppContext.BaseDirectory, "profiles", $"{title}_{build[..16]}.json");
        var profile = TrainerSession.Load(profilePath);
        var bytes = File.ReadAllBytes(bin);
        ulong textEnd = mod0 & ~0xFFFUL;
        var text = MemoryMarshal.Cast<byte, uint>(bytes.AsSpan(0, (int)textEnd)).ToArray();
        Console.WriteLine($"Dump {Path.GetFileName(bin)}: build {build[..16]}, .text {textEnd / 1024} KB; profile {Path.GetFileName(profilePath)} (build {profile.BuildId?[..16] ?? "?"})");
        int fail = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var s in profile.Roots ?? new())
        {
            var h = SignatureResolver.Find(text, va, va + textEnd, va, va + size, s);
            string got = h.Offset is long o ? (h.Field ? $"field +{o:X}" : $"main+{o:X}") : "-";
            string want = s.IsField ? $"+{s.Offset:X}" : $"main+{s.Offset:X}";
            bool ok = h.Error == null && h.Offset == s.Offset;
            Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {s.Name,-10} {got} (profile {want})  code at {(h.MatchVa is ulong m ? $"main+{m - va:X}" : "-")}{(h.Error != null ? "  " + h.Error : "")}");
            if (!ok) fail++;
        }
        Console.WriteLine($"  {profile.Roots?.Count ?? 0} signatures in {sw.ElapsedMilliseconds} ms");
        return fail;
    }
}
