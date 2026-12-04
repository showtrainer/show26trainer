using ShowTrainer.Core.Infra;

namespace ShowTrainer.Core.Session;

/// <summary>Backs up the save automatically before the first write of each session (one attach to Eden), from any tab or the CLI.
/// Every write path calls <see cref="Ensure"/> right before it changes memory; if the backup fails, the write is refused.
/// A manual backup ("Back up save now") counts, and the CLI's --backed-up skips it explicitly.</summary>
public sealed class AutoBackup
{
    private readonly Func<string> _create;
    private readonly object _gate = new();
    private string? _dir, _skipped;

    /// <summary>The backup in use for this session for writes: registered by TrainerContext on attach, cleared on detach.
    /// Writes are refused while it is null.</summary>
    public static AutoBackup? Current { get; set; }

    /// <summary>Raised with the backup folder after an automatic backup is made.</summary>
    public event Action<string>? BackedUp;

    public AutoBackup(Func<string> create) => _create = create;

    /// <summary>The folder backed up this session, or null.</summary>
    public string? Folder { get { lock (_gate) return _dir; } }
    public bool Ready { get { lock (_gate) return _dir != null || _skipped != null; } }

    /// <summary>Null when the save is backed up for this session (now or earlier), else why the write must not happen.</summary>
    public string? Ensure()
    {
        string dir;
        lock (_gate)
        {
            if (_dir != null || _skipped != null) return null;
            try { dir = _dir = _create(); }
            catch (Exception ex)
            {
                Log.Error("Automatic save backup failed: " + ex.Message);
                return "the automatic save backup failed (" + ex.Message + "), so nothing was written";
            }
        }
        Log.Info("Automatic save backup before the first write: " + dir);
        BackedUp?.Invoke(dir);
        return null;
    }

    /// <summary>A manual backup made this session counts as the session's backup.</summary>
    public void MarkDone(string dir) { lock (_gate) _dir = dir; }

    /// <summary>Explicit skip (CLI --backed-up): the user says they backed up themselves.</summary>
    public void Skip(string reason) { lock (_gate) _skipped = reason; Log.Warn("Automatic save backup skipped: " + reason); }

    /// <summary>Called by every write path. Null = go ahead.</summary>
    public static string? Gate() => Current is { } b ? b.Ensure() : "no save backup is set up (not attached?), so nothing was written";
}
