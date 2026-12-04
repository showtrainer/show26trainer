using System.Text.Json.Serialization;
using ShowTrainer.Core.Scan;

namespace ShowTrainer.Core.Session;

/// <summary>Games often keep several copies of a value. Recording which one an address is matters for writes.</summary>
public enum CopyKind
{
    Unknown,
    /// <summary>UI/display copy: changing it changes what is shown, but it is overwritten from the real value.</summary>
    Display,
    /// <summary>Stored copy: the value that is written to the save file. Edits persist after save + reload.</summary>
    Stored,
    /// <summary>Derived value (e.g. an overall rating) recomputed from other values.</summary>
    Calculated,
}

/// <summary>A named, saved address (the "cheat table" row).</summary>
public sealed class AddressEntry
{
    public string Name { get; set; } = "";
    /// <summary>Target section, e.g. "Pitching", "Season stats", "RTTS points", "Positions".</summary>
    public string Category { get; set; } = "General";
    public ValueKind Kind { get; set; } = ValueKind.Int32;
    /// <summary>Guest virtual address resolved for the current launch.</summary>
    public ulong Address { get; set; }
    public CopyKind Copy { get; set; } = CopyKind.Unknown;
    /// <summary>True once the user confirmed a write survives save + reload.</summary>
    public bool VerifiedPersists { get; set; }
    public string Notes { get; set; } = "";
    public bool Frozen { get; set; }
    public string? FreezeValue { get; set; }
    /// <summary>Optional clamp for the UI editor, e.g. 0..99 for attributes.</summary>
    public double? Min { get; set; }
    public double? Max { get; set; }

    /// <summary>Byte entries only: the bits this entry owns. Values are shifted into them and all other bits are kept.</summary>
    public byte? Mask { get; set; }

    /// <summary>The entry's own value from its raw bytes (just the masked bits when there is a mask).</summary>
    public byte[] Own(byte[] raw) => Mask is byte m && m != 0 && raw.Length == 1
        ? new[] { (byte)((raw[0] & m) >> System.Numerics.BitOperations.TrailingZeroCount(m)) } : raw;

    /// <summary>Pitch entries only: the RTTS player's pitch slot (0-4) this byte belongs to. Writes are refused when the
    /// player is not a pitcher or has no pitch in that slot; the Targets tab labels the row with the live pitch type.</summary>
    public int? PitchSlot { get; set; }

    /// <summary>Set for rows of a per-year table whose order shifts when a season is added.</summary>
    public SeasonRow? Row { get; set; }

    // Phase 2: how to re-resolve the address after relaunch.
    public PointerChain? Pointer { get; set; }
    /// <summary>Other chains to the same value; MinAgree of all chains must reach the address before a write.</summary>
    public List<PointerChain>? AltPointers { get; set; }
    public int MinAgree { get; set; } = 1;
    /// <summary>When set, only chains whose owner record belongs to the RTTS player count (and MinAgree counts those).</summary>
    public OwnerCheck? Owner { get; set; }
    /// <summary>Byte ranges that must look plausible; catches records zeroed or reused during loading.</summary>
    public List<GuardRange>? Guards { get; set; }
    public AobSignature? Signature { get; set; }
    /// <summary>Offset from main module when the value lives in main's .data/.bss (stable across launches).</summary>
    public long? MainOffset { get; set; }
    public long? HeapOffset { get; set; }

    /// <summary>True only when Address is known good for the running game; writes and freezes require it.</summary>
    [JsonIgnore] public bool Resolved { get; set; }

    [JsonIgnore] public string? LiveValue { get; set; }
}

/// <summary>[[main + Base] + O1] + ... + Last  (all guest addresses).</summary>
public sealed class PointerChain
{
    /// <summary>Name of the profile root (<see cref="RootSignature"/>) that BaseOffset belongs to, e.g. "stats".
    /// On a game build with no profile of its own, BaseOffset is replaced by that root's signature result.</summary>
    public string? Root { get; set; }
    public long BaseOffset { get; set; }
    public List<long> Offsets { get; set; } = new();
    public override string ToString() =>
        "[main+" + BaseOffset.ToString("X") + "]" + string.Concat(Offsets.Select((o, i) => (i < Offsets.Count - 1 ? " -> [+" : " -> +") + o.ToString("X") + (i < Offsets.Count - 1 ? "]" : "")));
}

/// <summary>The pointer leads to this field in row 0; the row whose year word (at value + YearOffset) equals Year is used.
/// Exactly one row must match.</summary>
public sealed class SeasonRow
{
    public int Year { get; set; }
    public int YearOffset { get; set; }
    public int Stride { get; set; }
    public int MaxRows { get; set; } = 24;
}

/// <summary>The record reached after <see cref="Depth"/> pointer reads of a chain ([main+Base] is read 1, [that+O1] is read 2, ...)
/// holds a u16 player ID at <see cref="IdOffset"/> that must equal the RTTS player's ID (player entry +98).
/// Used for the per-player stats object, which other chains reach for other players.</summary>
public sealed class OwnerCheck
{
    public int Depth { get; set; }
    public int IdOffset { get; set; }
}

/// <summary>Every byte in [Address+Offset, +Length) must be within Min..Max.</summary>
public sealed record GuardRange(int Offset, int Length, byte Min, byte Max);

/// <summary>A code signature in main's .text. <see cref="Pattern"/> is a list of 32-bit ARM64 instruction words in hex,
/// each optionally "/mask" (bits set = must match). Two kinds:
/// <list type="bullet">
/// <item>"root" (default): a static root in main (a pointer or table in .data/.bss). The instruction at <see cref="Adrp"/> is an
/// ADRP and the one at <see cref="Lo"/> is the ADD or LDR/STR (unsigned offset) that adds the low 12 bits; together they give
/// the root's address. <see cref="Offset"/> is the root's offset from main.</item>
/// <item>"field": a halfword field inside the record a root points to. The instructions at <see cref="Load"/> (LDRH) and
/// <see cref="Store"/> (STRH, unsigned offset) must use the same base register and the same offset, which is the field offset.
/// <see cref="Root"/> names the root whose record holds it; <see cref="Offset"/> is the field offset on the profile's build.</item>
/// </list></summary>
public sealed class RootSignature
{
    public const string RootKind = "root", FieldKind = "field";

    public string Name { get; set; } = "";
    /// <summary>"root" (default) or "field".</summary>
    public string? Kind { get; set; }
    /// <summary>Root kind: the root's offset from main. Field kind: the field offset in the record. Both on the profile's build.</summary>
    public long Offset { get; set; }
    public string Pattern { get; set; } = "";
    public int Adrp { get; set; }
    public int Lo { get; set; }
    /// <summary>Field kind: the root whose record holds the field (e.g. "tokens").</summary>
    public string? Root { get; set; }
    /// <summary>Field kind: pattern indexes of the LDRH and the STRH.</summary>
    public int Load { get; set; }
    public int Store { get; set; }
    public string Notes { get; set; } = "";

    [JsonIgnore] public bool IsField => FieldKind.Equals(Kind, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A second copy of the token count that the RTTS Perks screen keeps: its manager object (the perk purchase routine's x19)
/// loads tokens into <see cref="Field"/> when the screen opens, and each perk purchase writes "copy - cost" to both the copy and the
/// token record. So an edit made while the screen is open is lost on the next purchase unless the copy is written too.
/// <see cref="Object"/> resolves to the current screen's controller; it is the perk manager only when its first word is the
/// vtable main+<see cref="Vtable"/> (on other screens it is another object, or unmapped).</summary>
public sealed class TokenCacheInfo
{
    public PointerChain Object { get; set; } = new();
    public long Vtable { get; set; }
    public int Field { get; set; }
    public string Notes { get; set; } = "";
}

/// <summary>Byte signature near the value: address = match + ValueOffset. Pattern uses "??" for wildcards.</summary>
public sealed class AobSignature
{
    public string Pattern { get; set; } = "";
    public int ValueOffset { get; set; }
    public string Scope { get; set; } = "heap";
}
