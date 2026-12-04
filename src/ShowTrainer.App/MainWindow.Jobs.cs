using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ShowTrainer.Core.Guest;
using ShowTrainer.Core.Infra;
using ShowTrainer.Core.Resolve;

namespace ShowTrainer.App;

/// <summary>Background jobs: slow reads (and the guarded writes of re-apply / restore) run off the UI thread, one job at a time.
/// The work must not touch controls: read what it needs from the UI first, and update the UI after the await.
/// Writes still go through the guards and Core's WriteLock, so they never overlap with another write.</summary>
public partial class MainWindow
{
    private CancellationTokenSource? _jobCts;
    private string? _jobName;

    private IEnumerable<Button> JobButtons => new[]
    {
        LeagueSnapshotBtn, LeagueCompareBtn, LeagueCsvBtn,
        PlayerFindBtn, PlayerSnapshotBtn, PlayerRestoreBtn, PlayerCopyBtn,
        PerksRefreshBtn, PerksMaxAllBtn,
        MemoryCheckBtn, MemoryReapplyAllBtn, MemoryReapplySelectedBtn, MemoryForgetBtn,
    };

    /// <summary>Runs <paramref name="work"/> on a pool thread. It gets a cancel token and a reporter for the status bar text.
    /// Returns Ok = false if another job is running, it was cancelled, or it threw (the error is shown).</summary>
    private async Task<(bool Ok, T Value)> RunJob<T>(string name, Func<CancellationToken, IProgress<string>, T> work, bool cancellable = true)
    {
        if (_jobCts != null) { StatusText.Text = $"Wait: {_jobName} is still running."; return (false, default!); }
        var cts = _jobCts = new CancellationTokenSource();
        _jobName = name;
        foreach (var b in JobButtons) b.IsEnabled = false;
        JobProgress.Visibility = Visibility.Visible;
        JobCancelBtn.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        JobCancelBtn.IsEnabled = true;
        StatusText.Text = name + "...";
        var report = new Progress<string>(t => { if (!cts.IsCancellationRequested) StatusText.Text = t; });

        // Measures how long the UI thread was ever unresponsive during the job (a 10 ms heartbeat on the dispatcher).
        long stall = 0, last = Stopwatch.GetTimestamp();
        var beat = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
        beat.Tick += (_, _) => { long now = Stopwatch.GetTimestamp(); stall = Math.Max(stall, now - last); last = now; };
        beat.Start();
        var sw = Stopwatch.StartNew();
        try
        {
            var v = await Task.Run(() => work(cts.Token, report), cts.Token);
            Log.Info($"Job {name}: {sw.ElapsedMilliseconds} ms in the background; longest UI stall {stall * 1000 / Stopwatch.Frequency} ms");
            return (true, v);
        }
        catch (OperationCanceledException)
        {
            Log.Info($"Job {name}: cancelled after {sw.ElapsedMilliseconds} ms");
            StatusText.Text = $"{name} cancelled.";
            return (false, default!);
        }
        catch (Exception ex)
        {
            Log.Error($"Job {name}: {ex}");
            StatusText.Text = $"{name} failed: {ex.Message}";
            MessageBox.Show(ex.Message, name + " failed");
            return (false, default!);
        }
        finally
        {
            beat.Stop();
            cts.Dispose();
            _jobCts = null; _jobName = null;
            JobProgress.Visibility = JobCancelBtn.Visibility = Visibility.Collapsed;
            foreach (var b in JobButtons) b.IsEnabled = true;
        }
    }

    private void JobCancel_Click(object s, RoutedEventArgs e)
    {
        _jobCts?.Cancel();
        JobCancelBtn.IsEnabled = false;
        StatusText.Text = $"Cancelling {_jobName}...";
    }

    /// <summary>The session's build warning, except on an unverified build, where the profile was moved onto the signature roots
    /// on purpose and every write is gated by RootResolver.WriteGate instead.</summary>
    private string? BuildWarning(GuestLayout l) => RootResolver.For(l).Trust == RootTrust.Unverified ? null : _session.CheckBuild(l);
}
