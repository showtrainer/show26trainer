using System.Windows;
using System.Windows.Media;
using ShowTrainer.Core.Guest;
using ShowTrainer.Core.Infra;
using ShowTrainer.Core.Resolve;

namespace ShowTrainer.App;

/// <summary>Live "safe to edit" indicator: every timer tick runs EditSafety.Probe (the checks a write would run) on a pool
/// thread and shows the result as a coloured dot in the status bar. The Apply buttons on Targets, Players and Perks bind to
/// EditAllowed. It is only a hint: every write still runs its own guards.</summary>
public partial class MainWindow
{
    public static readonly DependencyProperty EditAllowedProperty =
        DependencyProperty.Register(nameof(EditAllowed), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public static readonly DependencyProperty EditBlockedReasonProperty =
        DependencyProperty.Register(nameof(EditBlockedReason), typeof(string), typeof(MainWindow), new PropertyMetadata("Edits blocked: not attached to Eden."));

    /// <summary>True while the indicator is green (two passing probes in a row).</summary>
    public bool EditAllowed { get => (bool)GetValue(EditAllowedProperty); set => SetValue(EditAllowedProperty, value); }
    /// <summary>Tooltip for the greyed-out Apply buttons; null while edits are allowed.</summary>
    public string? EditBlockedReason { get => (string?)GetValue(EditBlockedReasonProperty); set => SetValue(EditBlockedReasonProperty, value); }

    private int _probeBusy, _passes;
    private string? _lastSafety;

    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)), Amber = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
        Grey = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)), Red = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));

    /// <summary>Starts one background probe unless one is still running; the result is shown on the UI thread.</summary>
    private void ProbeSafety()
    {
        var l = _ctx.IsAttached ? _ctx.Layout : null;
        if (l == null) { ShowSafety(new SafetyResult(SafetyState.NotAttached, false, "not attached")); return; }
        if (Interlocked.Exchange(ref _probeBusy, 1) == 1) return;
        Task.Run(() =>
        {
            try { return EditSafety.Probe(l); }
            catch (Exception ex) { return new SafetyResult(SafetyState.Blocked, false, "the check failed: " + ex.Message); }
        }).ContinueWith(t =>
        {
            Volatile.Write(ref _probeBusy, 0);
            if (_ctx.Layout == l) ShowSafety(t.Result); // ignore a probe from before a detach / re-detect
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ShowSafety(SafetyResult r)
    {
        // Debounce: green needs two passing probes in a row (about a second), so a half-loaded screen never flashes green.
        _passes = r.State == SafetyState.Ok ? Math.Min(_passes + 1, 2) : 0;
        bool ok = _passes >= 2;
        (Brush dot, string text, string tip) = r.State switch
        {
            SafetyState.NotAttached => (Grey, "Not attached", "Not attached to Eden."),
            SafetyState.UnknownVersion => (Red, "Unverified game version – edits blocked", "This game version is not recognised: " + r.Reason),
            _ when r.Unverified => ok
                ? (Red, "Unverified game version – checks pass", "Unknown game build, found by signatures. The RTTS player, stats owner and token checks pass, so edits are allowed; every write still runs its guards.")
                : (Red, "Unverified game version – edits blocked", "Unknown game build, found by signatures. " + (r.State == SafetyState.Ok ? "Checking again..." : "Blocked: " + r.Reason)),
            _ => ok
                ? (Green, "On hub – safe to edit", "The RTTS player, stats owner and token checks pass. Every write still runs its own guards.")
                : (Amber, "Loading / in game – edits blocked", r.State == SafetyState.Ok ? "Checks pass once; confirming on the next check..." : "Blocked: " + r.Reason),
        };
        SafetyDot.Fill = dot;
        SafetyText.Text = text;
        SafetyItem.ToolTip = tip;
        EditAllowed = ok;
        EditBlockedReason = ok ? null : $"Edits are blocked right now: {(r.State == SafetyState.Ok ? "confirming the checks" : r.Reason)}. Go to the hub; the status bar dot turns green when it is safe.";
        if (text != _lastSafety) { Log.Info($"Edit safety: {text}" + (ok ? "" : $" ({r.Reason})")); _lastSafety = text; }
    }
}
