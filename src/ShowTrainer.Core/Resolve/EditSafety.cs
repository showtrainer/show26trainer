using ShowTrainer.Core.Guest;

namespace ShowTrainer.Core.Resolve;

public enum SafetyState
{
    /// <summary>No game attached.</summary>
    NotAttached,
    /// <summary>The game version is not recognised (no usable roots): nothing resolves.</summary>
    UnknownVersion,
    /// <summary>A check failed: loading, in a game, or a record that moved.</summary>
    Blocked,
    /// <summary>Every check passed.</summary>
    Ok,
}

/// <summary>One probe result. <see cref="Unverified"/> is set on a build the profile was not made for (signature roots).</summary>
public sealed record SafetyResult(SafetyState State, bool Unverified, string Reason);

/// <summary>The checks a write would run, as one cheap read-only probe for the live "safe to edit" indicator:
/// the RTTS player entry (name, ID = row), the stats object's owner ID at +130, and the token record (at the token field
/// offset found for this launch). It is only a hint: every write still runs its own guards.</summary>
public static class EditSafety
{
    public static SafetyResult Probe(GuestLayout? l)
    {
        if (l?.Main == null) return new(SafetyState.NotAttached, false, "not attached");
        var g = RootResolver.For(l);
        if (!g.Usable) return new(SafetyState.UnknownVersion, false, g.Reason);
        bool unverified = g.Trust == RootTrust.Unverified;
        l.Memory.Refresh(); // a write refreshes first too (about 3 ms)
        if (RootResolver.CheckPlayerAndStats(l) is string why) return new(SafetyState.Blocked, unverified, why);
        // The token field is unknown only when its signature failed on an unverified build: tokens are then off, the rest still works.
        if (RootResolver.TokenField(l) is not long field)
            return new(SafetyState.Ok, unverified, "RTTS player and stats owner check out; tokens are off on this build (" +
                (g.FieldErrors.TryGetValue(RootNames.TokenField, out var fe) ? fe : "token field not found") + ")");
        if (g.Get(RootNames.Tokens) is not long t || l.Memory.ReadU64(l.Main.Va + (ulong)t) is not ulong tp || tp == 0
            || tp < l.HeapBase || tp >= l.HeapBase + l.HeapSize || l.Memory.ReadBytes(tp + (ulong)field, 2) is not { } tb)
            return new(SafetyState.Blocked, unverified, "the token record is not readable (loading?)");
        if (TokenGuard.Plausible(tb) is string bad) return new(SafetyState.Blocked, unverified, bad);
        return new(SafetyState.Ok, unverified, "RTTS player, stats owner and tokens all check out");
    }
}
