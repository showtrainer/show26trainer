using System.Buffers.Binary;
using ShowTrainer.Core.Guest;
using ShowTrainer.Core.Infra;
using ShowTrainer.Core.Scan;
using ShowTrainer.Core.Session;

namespace ShowTrainer.Core.Resolve;

/// <summary>Extra checks for the RTTS tokens entry ([main+tokens]+tokenfield, Int16), which has no record guard of its own:
/// <list type="bullet">
/// <item>every write and freeze tick: the current value must already be 0..9999 (<see cref="PointerResolver.CheckForWrite"/>);</item>
/// <item>on an unverified build: the user confirms once per attach that the value read is the count shown in-game
/// (<see cref="Confirm"/>; app dialog, CLI --confirm-tokens N). Writes and freezes are refused until then.</item>
/// </list></summary>
public static class TokenGuard
{
    public const int Max = 9999;

    /// <summary>True for the tokens entry: an Int16 whose chain starts at the tokens root (by name, or by this launch's offset).</summary>
    public static bool IsTokens(GuestLayout l, AddressEntry e) =>
        e.Kind == ValueKind.Int16 && e.Pointer is { } p
        && (RootNames.Tokens.Equals(p.Root, StringComparison.OrdinalIgnoreCase) || (p.Root == null && RootResolver.Root(l, RootNames.Tokens) == p.BaseOffset));

    /// <summary>Null when the two bytes read as a plausible token count (0..9999), else the refusal.</summary>
    public static string? Plausible(byte[] b)
    {
        short n = BinaryPrimitives.ReadInt16LittleEndian(b);
        return n is >= 0 and <= Max ? null : $"token value looks wrong ({n}); not writing";
    }

    /// <summary>Null when the current value at <paramref name="at"/> is plausible, else why not.</summary>
    public static string? CheckValue(GuestLayout l, ulong at) =>
        l.Memory.ReadBytes(at, 2) is { } b ? Plausible(b) : "token value not readable (loading?)";

    /// <summary>True while a token write still needs the user's confirmation (unverified build, not yet confirmed this attach).</summary>
    public static bool NeedsConfirm(GuestLayout l) => RootResolver.For(l) is { Trust: RootTrust.Unverified, TokensConfirmed: false };

    public const string ConfirmFirst = "unverified game version: confirm the token count first (app: answer the prompt; CLI: --confirm-tokens N)";

    /// <summary>The current token count through every write guard, or null with why.</summary>
    public static int? Current(GuestLayout l, AddressEntry e, out string why)
    {
        l.Memory.Refresh();
        if (PointerResolver.CheckForWrite(l, e, out why) is not ulong at) return null;
        if (l.Memory.ReadBytes(at, 2) is not { } b) { why = "token value not readable (loading?)"; return null; }
        return BinaryPrimitives.ReadInt16LittleEndian(b);
    }

    /// <summary>The Perks screen's copy of the token count. <see cref="Detectable"/> is false on a build with no
    /// <see cref="TokenCacheInfo"/> (unverified builds). <see cref="Copy"/> is the copy's address while the Perks screen is open
    /// (null when closed). <see cref="Problem"/> is set when the screen looks open but its copy is not plausible.</summary>
    public sealed record PerkScreenState(bool Detectable, ulong? Copy, string? Problem);

    public const string LeavePerks = "leave the Perks screen first (it keeps its own copy of the tokens)";

    /// <summary>Is the Perks screen open, and where is its token copy? See <see cref="TokenCacheInfo"/>.</summary>
    public static PerkScreenState PerkScreen(GuestLayout l)
    {
        if (RootResolver.For(l).TokenCache is not { } c || l.Main == null) return new(false, null, null);
        if (PointerResolver.Resolve(l, c.Object) is not ulong obj || l.Memory.ReadU64(obj) is not ulong vt || vt != l.Main.Va + (ulong)c.Vtable)
            return new(true, null, null); // another screen's controller: the Perks screen is closed
        ulong at = obj + (ulong)c.Field;
        if (l.Memory.ReadBytes(at, 2) is not { } b) return new(true, null, "the Perks screen's token copy is not readable; " + LeavePerks);
        if (Plausible(b) is not null)
            return new(true, null, $"the Perks screen's token copy looks wrong ({BinaryPrimitives.ReadInt16LittleEndian(b)}); " + LeavePerks);
        return new(true, at, null);
    }

    /// <summary>The user says <paramref name="shown"/> is the token count on screen. Null (and remembered for this attach)
    /// when it equals the value the trainer reads now; else why not.</summary>
    public static string? Confirm(GuestLayout l, AddressEntry e, int shown)
    {
        if (Current(l, e, out var why) is not int now) return why;
        if (now != shown) return $"the trainer reads {now} tokens, not {shown}; the token field may have moved on this build, so nothing was written";
        RootResolver.For(l).TokensConfirmed = true;
        Log.Info($"Unverified build: the user confirmed the token count {now} matches the game");
        return null;
    }
}
