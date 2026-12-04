using ShowTrainer.Core.Guest;

namespace ShowTrainer.Core.Resolve;

/// <summary>One pitch in a player's arsenal (ratings record, one byte per slot).</summary>
public sealed record Pitch(int Slot, byte Type, string Name, byte Velocity, byte Break, byte Usage);

/// <summary>A player's pitch arsenal, from the ratings record (found 2026-12-02, matched against real arsenals league-wide):
/// +36.. velocity rating per slot, +3C.. break per slot, +42.. usage % per slot (sums to 100),
/// +48.. pitch-type IDs, 3 to 5 of them, ended by FF. Hitters carry 3 placeholder pitches (00 01 02, 34/33/33 %).</summary>
public static class Pitches
{
    /// <summary>Pitch type names by ID, in the game's PitchType order (RomFS FRONTEND/RTTS/ATTRIBUTECOSTS.XML).</summary>
    public static readonly string[] Names =
    {
        "4-Seam", "Sinker", "Curveball", "Slider", "Slurve", "Splitter", "Changeup", "Knuckleball", "2-Seam", "Cutter",
        "Circle Change", "Palmball", "Forkball", "Knuckle Curve", "Screwball", "12-6 Curve", "Sweeping Curve", "Sweeper", "Vulcan Change",
    };

    public const int MaxSlots = 5, VelocityOffset = 0x36, BreakOffset = 0x3C, UsageOffset = 0x42, TypeOffset = 0x48;

    public static string TypeName(byte t) => t < Names.Length ? Names[t] : $"type {t:X2}";

    /// <summary>The pitches in slot order, or null if the record is unreadable or does not look like an arsenal.</summary>
    public static List<Pitch>? Read(GuestLayout l, ulong ratings)
    {
        var b = l.Memory.ReadBytes(ratings + VelocityOffset, TypeOffset + MaxSlots + 1 - VelocityOffset);
        if (b == null) return null;
        int t0 = TypeOffset - VelocityOffset, n = Array.IndexOf(b, (byte)0xFF, t0, MaxSlots + 1) - t0;
        if (n < 1) return null;
        var list = new List<Pitch>();
        for (int i = 0; i < n; i++)
        {
            byte type = b[t0 + i];
            if (type >= Names.Length) return null;
            list.Add(new Pitch(i, type, Names[type], b[i], b[BreakOffset - VelocityOffset + i], b[UsageOffset - VelocityOffset + i]));
        }
        return list;
    }

    /// <summary>A pitcher is primary P, or has the two-way setting (entry +25 bit 7).</summary>
    public static bool IsPitcher(GuestLayout l, PlayerRef p) =>
        p.Primary == 0 || (l.Memory.ReadBytes(p.Entry + 0x25, 1) is [var b] && (b & 0x80) != 0);

    /// <summary>"4-Seam (velo 99, break 99, 30%), Slider (...)", or "not a pitcher".</summary>
    public static string Describe(GuestLayout l, PlayerRef p)
    {
        if (!IsPitcher(l, p)) return "not a pitcher";
        return Read(l, p.Ratings) is { } ps
            ? string.Join(", ", ps.Select(x => $"{x.Name} (velo {x.Velocity}, break {x.Break}, {x.Usage}%)"))
            : "unreadable";
    }

    /// <summary>For a write to the RTTS player's pitch slot: null if the player is a pitcher with a pitch in that slot, else why.</summary>
    public static string? CheckSlot(GuestLayout l, int slot)
    {
        if (PlayerTable.User(l) is not { } me) return "the RTTS player is not readable (loading?)";
        if (!IsPitcher(l, me)) return "your RTTS player is not a pitcher";
        if (Read(l, me.Ratings) is not { } ps) return "the pitch list does not look right (loading?)";
        return slot < ps.Count ? null : $"pitch slot {slot + 1} is empty (your RTTS player has {ps.Count} pitches)";
    }
}
