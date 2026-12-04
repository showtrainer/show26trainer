using ShowTrainer.Core.Guest;
using ShowTrainer.Core.Infra;
using ShowTrainer.Core.Native;
using ShowTrainer.Core.Resolve;
using ShowTrainer.Core.Scan;
using ShowTrainer.Core.Session;

namespace ShowTrainer.Core;

/// <summary>Ties together the attached process, detected layout, scanner and freezer.</summary>
public sealed class TrainerContext : IDisposable
{
    public HostProcess? Process { get; private set; }
    public GuestLayout? Layout { get; private set; }
    public ScanEngine? Scanner { get; private set; }
    public FreezeService Freezer { get; } = new();
    /// <summary>Where address profiles (with their root signatures) are read from.</summary>
    public string ProfileDir { get; set; } = Path.Combine(AppContext.BaseDirectory, "profiles");
    /// <summary>Where save backups go (manual and automatic).</summary>
    public string BackupDir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShowTrainer", "save-backups");
    /// <summary>The save backup for this session (this attach): made automatically before the first write.</summary>
    public AutoBackup? Backup { get; private set; }

    /// <summary>Copies and verifies the save folder now.</summary>
    public string CreateBackup() =>
        SaveBackup.Create(Process?.ExePath, Layout?.TitleId ?? throw new InvalidOperationException("Game not detected."), BackupDir);

    public bool IsAttached => Process?.IsAlive == true;
    public bool GameDetected => Layout?.GameDetected == true;

    public void Attach(int? pid = null, Action<string>? progress = null)
    {
        Detach();
        if (pid == null)
        {
            var c = HostProcess.FindCandidates();
            if (c.Count == 0) throw new InvalidOperationException("No Eden process found. Start Eden (or pick the process manually if renamed).");
            foreach (var x in c) Log.Info($"Candidate: pid={x.Pid} {x.Name} \"{x.WindowTitle}\" {x.Path}");
            pid = c[0].Pid;
        }
        Process = HostProcess.Open(pid.Value);
        AutoBackup.Current = Backup = new AutoBackup(CreateBackup); // a new session: the next write backs up first
        Redetect(progress);
    }

    public void Redetect(Action<string>? progress = null)
    {
        if (Process == null) return;
        Layout = GuestLocator.Locate(Process, progress);
        if (Layout?.Main != null)
        {
            // Static roots: the profile's offsets on its own build, signature results on any other (or refused).
            var profile = TrainerSession.FindProfile(ProfileDir, Layout, out var path, out _);
            Layout.Roots = RootResolver.Resolve(Layout, profile, path);
            var msg = $"Roots: {Layout.Roots.Trust} - {Layout.Roots.Reason}";
            Layout.DetectionLog.Add(msg); progress?.Invoke(msg);
        }
        Scanner = Layout != null ? new ScanEngine(Layout) : null;
        Freezer.Attach(Layout);
    }

    public void Detach()
    {
        Freezer.Attach(null);
        Freezer.Clear();
        Process?.Dispose();
        Process = null; Layout = null; Scanner = null;
        if (AutoBackup.Current == Backup) AutoBackup.Current = null;
        Backup = null;
    }

    public void Dispose() { Detach(); Freezer.Dispose(); }
}
