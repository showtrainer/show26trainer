using System.Collections.Concurrent;
using ShowTrainer.Core.Guest;
using ShowTrainer.Core.Infra;
using ShowTrainer.Core.Resolve;
using ShowTrainer.Core.Session;

namespace ShowTrainer.Core.Scan;

/// <summary>Writes values and keeps frozen values pinned. Every write re-resolves and sanity-checks its target first.
/// This narrows, but cannot remove, the gap between the check and the write.</summary>
public sealed class FreezeService : IDisposable
{
    private readonly ConcurrentDictionary<AddressEntry, byte[]> _frozen = new();
    private readonly ConcurrentDictionary<AddressEntry, string> _paused = new();
    private readonly Timer _timer;
    private GuestLayout? _layout;
    private int _busy;
    private long _lastRefresh;

    public FreezeService(int intervalMs = 100) => _timer = new Timer(_ => Tick(), null, intervalMs, intervalMs);

    public void Attach(GuestLayout? layout) => _layout = layout;

    /// <summary>User writes (not freeze ticks) are recorded here for undo.</summary>
    public EditHistory History { get; } = new();

    /// <summary>Returns null on success, else the reason nothing was written.</summary>
    public string? Write(AddressEntry e, string value)
    {
        _layout?.Memory.Refresh();
        var why = TryWrite(e, ValueCodec.Parse(e.Kind, value), record: true);
        Log.Info($"Write {e.Name} = {value}: {why ?? "ok"}");
        return why;
    }

    private string? TryWrite(AddressEntry e, byte[] bytes, bool record = false)
    {
        lock (WriteLock.Gate) return TryWriteLocked(e, bytes, record);
    }

    private string? TryWriteLocked(AddressEntry e, byte[] bytes, bool record)
    {
        var l = _layout;
        if (l == null) return "not attached";
        bool tokens = TokenGuard.IsTokens(l, e);
        if (tokens && TokenGuard.NeedsConfirm(l)) return TokenGuard.ConfirmFirst;
        if (PointerResolver.CheckForWrite(l, e, out var why) is not ulong at) return why;
        // While the Perks screen is open it keeps its own copy of the tokens, and a perk purchase writes "copy - cost" back to
        // the record: write the copy too, or the edit is lost on the next purchase.
        ulong? perkCopy = null;
        if (tokens)
        {
            var ps = TokenGuard.PerkScreen(l);
            if (ps.Problem != null) return ps.Problem;
            perkCopy = ps.Copy;
        }
        var before = record ? l.Memory.ReadBytes(at, ValueCodec.SizeOf(e.Kind)) : null;
        if (record && before == null) return "memory read failed";
        if (e.Mask is byte m)
        {
            if (m == 0 || bytes.Length != 1) return "a mask needs a byte entry";
            if (l.Memory.ReadBytes(at, 1) is not [var old]) return "memory read failed";
            int v = bytes[0] << System.Numerics.BitOperations.TrailingZeroCount(m);
            if ((v & ~m) != 0) return "value does not fit the masked bits";
            bytes = new[] { (byte)((old & ~m) | v) };
        }
        if (record && AutoBackup.Gate() is string nb) return nb; // user writes only; a freeze is backed up when it starts
        var copyBefore = perkCopy is ulong pc0 && record ? l.Memory.ReadBytes(pc0, 2) : null;
        if (!l.Memory.Write(at, bytes)) return "memory write failed";
        if (perkCopy is ulong pc)
        {
            if (!l.Memory.Write(pc, bytes))
            {
                Log.Warn($"{e.Name}: written, but the Perks screen's token copy at {pc:X} was not");
                return "the tokens were written, but the Perks screen's own copy was not; leave the Perks screen and write again";
            }
            if (record) Log.Info($"{e.Name}: also wrote the Perks screen's token copy at {pc:X} ({(copyBefore != null ? ValueCodec.Format(e.Kind, copyBefore) : "?")} -> {ValueCodec.Format(e.Kind, bytes)})");
        }
        if (record && !before!.AsSpan().SequenceEqual(bytes))
            History.Add(new EditRecord
            {
                Target = e.Category, Field = e.Name, Address = at, Before = before!, After = bytes,
                OldText = ValueCodec.Format(e.Kind, e.Own(before!)), NewText = ValueCodec.Format(e.Kind, e.Own(bytes)),
                // Undo writes the record only, so it is refused while the Perks screen holds its own copy of the tokens.
                Revalidate = gl => PointerResolver.CheckForWrite(gl, e, out var w) is not ulong a ? w : a != at ? "the value has moved (new season row or relaunch)"
                    : tokens && TokenGuard.PerkScreen(gl) is { } ps2 && (ps2.Copy != null || ps2.Problem != null) ? TokenGuard.LeavePerks : null,
            });
        return null;
    }

    /// <summary>Starts keeping a value pinned. Null on success, else why not (the save backup comes first).</summary>
    public string? Freeze(AddressEntry e, string value)
    {
        if (_layout is { } l && TokenGuard.IsTokens(l, e) && TokenGuard.NeedsConfirm(l)) { Log.Warn($"Freeze {e.Name} refused: {TokenGuard.ConfirmFirst}"); return TokenGuard.ConfirmFirst; }
        if (AutoBackup.Gate() is string nb) { Log.Warn($"Freeze {e.Name} refused: {nb}"); return nb; }
        _frozen[e] = ValueCodec.Parse(e.Kind, value); Log.Info($"Freeze {e.Name} = {value}");
        return null;
    }
    public void Unfreeze(AddressEntry e) { _paused.TryRemove(e, out _); if (_frozen.TryRemove(e, out _)) Log.Info($"Unfreeze {e.Name}"); }
    public void Clear() { _frozen.Clear(); _paused.Clear(); }

    private void Tick()
    {
        if (_layout == null || _frozen.IsEmpty || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (Environment.TickCount64 - _lastRefresh > 1000) { _layout.Memory.Refresh(); _lastRefresh = Environment.TickCount64; }
            foreach (var kv in _frozen)
            {
                var why = TryWrite(kv.Key, kv.Value);
                if (why == null) { if (_paused.TryRemove(kv.Key, out _)) Log.Info($"Freeze resumed: {kv.Key.Name}"); }
                else if (_paused.TryAdd(kv.Key, why)) Log.Warn($"Freeze paused: {kv.Key.Name}: {why}");
            }
        }
        catch (Exception ex) { Log.Error("Freeze: " + ex.Message); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    public void Dispose() => _timer.Dispose();
}
