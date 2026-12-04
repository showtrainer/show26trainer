using ShowTrainer.Core.Guest;

namespace ShowTrainer.Core.Resolve;

/// <summary>RTTS perk upgrades (found 2026-12-01 with Eden's GDB stub on build AEE20BBC6F47C0D8).
/// <c>[main+2C53E50] + 0x63E80</c> holds 59 perks x 4 bytes, in perk-ID order (PERKS.XML order).
/// Each byte is one upgrade slot: 0xFF = empty, otherwise the value the purchase routine stored (0x00-0x0A seen).
/// Level = 1 + filled slots; 4 filled = mastered. The game fills slots in order and refuses a 5th.</summary>
public static class PerkTable
{
    /// <summary>[main+root] (root "perkslots", main+2C53E50 on v1.0.20) points at the record holding the slot table.</summary>
    public const ulong TableOffset = 0x63BBC + 0x2C4;
    public const int Count = 59, Slots = 4;
    public const byte Empty = 0xFF, MaxSlotValue = 0x0F;

    /// <summary>Perk IDs from the game's own list (FRONTEND/RTTS/GOALS.XML), same order as PERKS.XML.</summary>
    public static readonly string[] Names =
    {
        "Lead Off Magic", "Wake Up", "Rattled", "Sizzling Hot", "Inner Peace", "Heart Attack", "Down But Not Out", "Rally Time",
        "Jump Start", "Green Light", "Running on Fumes", "Fore!", "Top Floor", "Bunt Cheese", "Oppo-Taco", "Life Line", "Insider Info",
        "Eagle Eye", "Clear for Takeoff", "Spark Plug", "Off the Radar", "Ice-Water Veins", "Defibrillator", "Scorched", "Frozen Rope",
        "Battle Tested", "Lone Wolf", "Cannon Arms", "Hotshot", "Theft Detection", "Last Stand", "Corner Painter", "First Strike",
        "Recharge", "Pulse Pounder", "Precision Strike", "Conductor", "Flamethrower", "Filthy Break",
        "Base Commander", "Quick and Easy", "Swift Bandit", "Agile Reflexes", "Breakaway Speed", "Crowd Favorite",
        "High-Risk, High-Reward", "Fleet-footed", "On Your Mark",
        "Slick Fielding", "Safety Net", "Flashing the Leather", "Stronghold", "Brick Wall", "Hose Piece", "Lockdown", "Cannon Arm",
        "Pinpoint Accuracy", "Stout Defender", "Defensive Stalwart",
    };

    public static string Category(int id) => id <= 24 ? "Batting" : id <= 38 ? "Pitching" : id <= 47 ? "Baserunning" : "Fielding";

    public static int? Find(string nameOrId)
    {
        if (int.TryParse(nameOrId, out var n)) return n is >= 0 and < Count ? n : null;
        var i = Array.FindIndex(Names, x => x.Equals(nameOrId.Trim(), StringComparison.OrdinalIgnoreCase));
        return i < 0 ? null : i;
    }

    /// <summary>Address of the table, or null with the reason.</summary>
    public static ulong? Locate(GuestLayout l, out string? why)
    {
        why = null;
        if (l.Main == null) { why = "main module not found"; return null; }
        l.Memory.Refresh();
        if (RootResolver.Root(l, RootNames.PerkSlots) is not long root) { why = $"perk root unknown: {RootResolver.For(l).Reason}"; return null; }
        var p = l.Memory.ReadBytes(l.Main.Va + (ulong)root, 8);
        if (p == null) { why = "pointer unreadable"; return null; }
        var b = BitConverter.ToUInt64(p);
        if (b == 0 || b < l.HeapBase || b >= l.HeapBase + l.HeapSize) { why = $"pointer {b:X} is not in the heap (loading, or not in an RTTS career?)"; return null; }
        return b + TableOffset;
    }

    /// <summary>Returns null when the table looks like perk slots: every byte FF or small, and every perk's
    /// filled slots come first (the game fills them in order).</summary>
    public static string? Validate(byte[] t)
    {
        if (t.Length != Count * Slots) return "wrong size";
        int filled = 0;
        for (int i = 0; i < Count; i++)
        {
            bool seenEmpty = false;
            for (int s = 0; s < Slots; s++)
            {
                byte v = t[i * Slots + s];
                if (v == Empty) { seenEmpty = true; continue; }
                if (v > MaxSlotValue) return $"{Names[i]} slot {s + 1} holds {v:X2}, not a slot value";
                if (seenEmpty) return $"{Names[i]} has a filled slot after an empty one";
                filled++;
            }
        }
        return filled == 0 ? "no perk has any upgrade (not loaded yet?)" : null;
    }

    public static byte[]? Read(GuestLayout l, out string? why)
    {
        if (Locate(l, out why) is not ulong va) return null;
        var t = l.Memory.ReadBytes(va, Count * Slots);
        if (t == null) { why = "table unreadable"; return null; }
        why = Validate(t);
        return why == null ? t : null;
    }

    public static int Filled(byte[] t, int id) { int n = 0; for (int s = 0; s < Slots; s++) if (t[id * Slots + s] != Empty) n++; return n; }
    public static int Level(byte[] t, int id) => 1 + Filled(t, id);

    // ---- slot meanings (proven 2026-12-01 on Base Commander; 09 untested)
    public const byte Benefit = 0x07, Extra1 = 0x08, Extra2 = 0x09;
    /// <summary>The mastered setup with the strongest main benefit: benefit x3 plus the first extra benefit.</summary>
    public static readonly byte[] MaxBenefit = { Benefit, Benefit, Benefit, Extra1 };
    /// <summary>Perks the game has switched off (disabled="1" in PERKS.XML).</summary>
    public static bool Disabled(int id) => id is 52 or 53;

    /// <summary>Static per-perk records: <c>[main+root] + id*0x24</c> (root "perkrecs", main+2280EF8 on v1.0.20).
    /// Byte 0 = number of conditions shown, bytes 1..4 = their indexes.</summary>
    public const int RecordSize = 0x24;

    /// <summary>Condition indexes (slot values 00-06) each perk shows, or null if the records don't look right.</summary>
    public static List<byte[]>? Conditions(GuestLayout l)
    {
        if (l.Main == null) return null;
        if (RootResolver.Root(l, RootNames.PerkRecords) is not long root) return null;
        var p = l.Memory.ReadBytes(l.Main.Va + (ulong)root, 8);
        if (p == null) return null;
        var recs = l.Memory.ReadBytes(BitConverter.ToUInt64(p), Count * RecordSize);
        if (recs == null) return null;
        var all = new List<byte[]>();
        for (int i = 0; i < Count; i++)
        {
            int n = recs[i * RecordSize];
            if (n > 4) return null;
            var c = recs.Skip(i * RecordSize + 1).Take(n).ToArray();
            if (c.Any(x => x >= Benefit)) return null;
            all.Add(c);
        }
        return all;
    }

    /// <summary>Plain-language name of a slot value for one perk (conditions are numbered as shown on its card).</summary>
    public static string SlotLabel(byte v, byte[]? conditions) => v switch
    {
        Empty => "-",
        Benefit => "Benefit",
        Extra1 => "Extra benefit 1",
        Extra2 => "Extra benefit 2",
        _ when v < Benefit && conditions != null && Array.IndexOf(conditions, v) is int k and >= 0 => $"Condition {k + 1}",
        _ => $"Value {v:X2}",
    };

    /// <summary>Sets the upgrade slots of one perk (null = leave, Empty = clear), re-checking the table first and re-reading after.
    /// The write is added to <paramref name="history"/> (for undo) when given. Returns null on success, else why nothing was written.</summary>
    public static string? WriteSlots(GuestLayout l, int id, byte[] slots, Session.EditHistory? history = null)
    {
        lock (Session.WriteLock.Gate) return WriteSlotsLocked(l, id, slots, history);
    }

    private static string? WriteSlotsLocked(GuestLayout l, int id, byte[] slots, Session.EditHistory? history)
    {
        var before = Read(l, out var why0);
        var err = WriteSlotsCore(l, id, slots);
        if (err != null || history == null || before == null) return err;
        var va = Locate(l, out _)!.Value + (ulong)(id * Slots);
        string Text(byte[] t) => $"Level {1 + t.Count(b => b != Empty)} ({BitConverter.ToString(t).Replace('-', ' ')})";
        var old = before.Skip(id * Slots).Take(Slots).ToArray();
        history.Add(new Session.EditRecord
        {
            Target = "Perks", Field = Names[id], OldText = Text(old), NewText = Text(slots),
            Address = va, Before = old, After = (byte[])slots.Clone(),
            Revalidate = l2 => Locate(l2, out var w) is ulong a && a + (ulong)(id * Slots) == va ? (Read(l2, out w) == null ? w : null) : (w ?? "the perk table moved"),
        });
        return null;
    }

    private static string? WriteSlotsCore(GuestLayout l, int id, byte[] slots)
    {
        if (id < 0 || id >= Count) return "no such perk";
        if (slots.Length != Slots) return "need 4 slot values";
        if (RootResolver.WriteGate(l) is string gate) return gate;
        bool seenEmpty = false;
        foreach (var v in slots)
        {
            if (v == Empty) { seenEmpty = true; continue; }
            if (v > MaxSlotValue) return $"slot value {v:X2} is out of range";
            if (seenEmpty) return "filled slots must come first";
        }
        if (Read(l, out var why) is not byte[] t) return why;
        var va = Locate(l, out why)!.Value + (ulong)(id * Slots);
        if (Session.AutoBackup.Gate() is string nb) return nb;
        if (!l.Memory.Write(va, slots)) return "memory write failed";
        var back = l.Memory.ReadBytes(va, Slots);
        if (back == null || !back.AsSpan().SequenceEqual(slots)) return "the write did not read back";
        return null;
    }
}
