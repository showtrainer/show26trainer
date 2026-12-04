using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShowTrainer.Core.Resolve;

namespace ShowTrainer.App;

public sealed record SlotChoice(byte Value, string Label);

public sealed class PerkRow : Notify
{
    public required int Id { get; init; }
    public string Category => PerkTable.Category(Id);
    public string Name => PerkTable.Names[Id];
    public bool Editable => !PerkTable.Disabled(Id);
    public required List<SlotChoice> Choices { get; init; }

    private byte[] _live = new byte[4];
    public byte[] Live { get => _live; set { _live = value; Raise(nameof(LevelNow)); Changed(); } }
    private readonly byte[] _new = new byte[4];

    public byte S0 { get => _new[0]; set => SetSlot(0, value); }
    public byte S1 { get => _new[1]; set => SetSlot(1, value); }
    public byte S2 { get => _new[2]; set => SetSlot(2, value); }
    public byte S3 { get => _new[3]; set => SetSlot(3, value); }
    public byte[] New => (byte[])_new.Clone();

    private void SetSlot(int i, byte v) { if (_new[i] == v) return; _new[i] = v; Raise("S" + i); Changed(); }
    public void SetAll(byte[] v) { for (int i = 0; i < 4; i++) SetSlot(i, v[i]); }
    public void Reset() => SetAll(_live);

    private static string Lv(byte[] s) { int n = s.Count(b => b != PerkTable.Empty); return n == 4 ? "Mastered" : $"Level {n + 1}"; }
    public string LevelNow => Lv(_live);
    public string LevelNew => Pending ? Lv(_new) : "";
    public bool Pending => !_new.AsSpan().SequenceEqual(_live);

    private string _note = "";
    public string Note { get => _note; set => Set(ref _note, value); }

    /// <summary>Why the chosen slots can't be written (filled upgrades must come first), or null.</summary>
    public string? Problem
    {
        get
        {
            bool empty = false;
            foreach (var b in _new) { if (b == PerkTable.Empty) empty = true; else if (empty) return "fill upgrades from the left (no gaps)"; }
            return null;
        }
    }

    private void Changed() { Raise(nameof(Pending)); Raise(nameof(LevelNew)); Note = Pending ? (Problem ?? "not applied yet") : ""; }
}

/// <summary>Perks tab: every RTTS perk's 4 upgrade slots (PerkTable), editable with guarded, undoable writes.</summary>
public partial class MainWindow
{
    private readonly ObservableCollection<PerkRow> _perks = new();

    private void InitPerks()
    {
        PerkGrid.ItemsSource = new ListCollectionView(_perks);
        PerkFilter.ItemsSource = new[] { "All", "Batting", "Pitching", "Baserunning", "Fielding" };
        PerkFilter.SelectedIndex = 0;
    }

    private void PerkFilter_Changed(object s, SelectionChangedEventArgs e)
    {
        if (PerkGrid.ItemsSource is not ListCollectionView v) return;
        var f = PerkFilter.SelectedItem as string ?? "All";
        v.Filter = f == "All" ? null : o => o is PerkRow r && r.Category == f;
    }

    private void PerksRefresh_Click(object s, RoutedEventArgs e) => _ = LoadPerksInBackground(keepEdits: false);

    /// <summary>The slot table and condition records, read in one go (safe off the UI thread).</summary>
    private sealed record PerkRead(byte[]? Table, List<byte[]>? Conditions, string? Why);

    private static PerkRead ReadPerks(Core.Guest.GuestLayout l) =>
        PerkTable.Read(l, out var why) is byte[] t ? new(t, PerkTable.Conditions(l), null) : new(null, null, why);

    /// <summary>Reads the perks in the background, then fills the grid. False if not readable (or another job is running).</summary>
    private async Task<bool> LoadPerksInBackground(bool keepEdits)
    {
        var l = _ctx.Layout;
        if (l == null) { PerkStatus.Text = "Game not detected."; return false; }
        var (ok, r) = await RunJob("Read perks", (ct, p) => ReadPerks(l), cancellable: false);
        return ok && ShowPerks(r, keepEdits);
    }

    /// <summary>Reads the table on the calling thread (a single small read; used right before Apply and after attach).</summary>
    private bool LoadPerks(bool keepEdits)
    {
        var l = _ctx.Layout;
        if (l == null) { PerkStatus.Text = "Game not detected."; return false; }
        return ShowPerks(ReadPerks(l), keepEdits);
    }

    /// <summary>Fills the grid from a read; pending edits survive a refresh when asked (the live column still updates).</summary>
    private bool ShowPerks(PerkRead read, bool keepEdits)
    {
        if (read.Table is not byte[] t) { PerkStatus.Text = $"Perks not readable right now: {read.Why}. Load your career and go to the hub."; return false; }
        var conds = read.Conditions;
        if (_perks.Count == 0)
            for (int i = 0; i < PerkTable.Count; i++)
            {
                var c = conds?[i];
                var choices = new List<SlotChoice> { new(PerkTable.Empty, "-"), new(PerkTable.Benefit, "Benefit"), new(PerkTable.Extra1, "Extra benefit 1"), new(PerkTable.Extra2, "Extra benefit 2") };
                if (c != null) choices.AddRange(c.Select(v => new SlotChoice(v, PerkTable.SlotLabel(v, c))));
                // Keep any value the game wrote that we don't list, so it shows as itself rather than blank.
                foreach (var v in t.Skip(i * 4).Take(4).Distinct()) if (choices.All(x => x.Value != v)) choices.Add(new(v, PerkTable.SlotLabel(v, c)));
                _perks.Add(new PerkRow { Id = i, Choices = choices });
            }
        foreach (var r in _perks)
        {
            var live = t.Skip(r.Id * 4).Take(4).ToArray();
            bool hadEdit = r.Pending;
            foreach (var v in live) if (r.Choices.All(x => x.Value != v)) r.Choices.Add(new(v, PerkTable.SlotLabel(v, conds?[r.Id])));
            r.Live = live;
            if (!keepEdits || !hadEdit) r.Reset();
        }
        PerkStatus.Text = $"{_perks.Count(r => r.LevelNow == "Mastered")} of {PerkTable.Count} perks mastered. Read {DateTime.Now:HH:mm:ss}."
            + (conds == null ? " (Condition names unavailable; conditions show as values.)" : "");
        return true;
    }

    private void PerksMaxSelected_Click(object s, RoutedEventArgs e)
    {
        var rows = PerkGrid.SelectedItems.OfType<PerkRow>().Where(r => r.Editable).ToList();
        if (rows.Count == 0) { PerkStatus.Text = "Select one or more perks first."; return; }
        foreach (var r in rows) r.SetAll(PerkTable.MaxBenefit);
        PerkStatus.Text = $"{rows.Count} perk(s) set to Benefit x3 + Extra benefit 1. Press Apply changes to write.";
    }

    private async void PerksMaxAll_Click(object s, RoutedEventArgs e)
    {
        if (_perks.Count == 0 && !await LoadPerksInBackground(false)) return;
        var rows = (PerkGrid.ItemsSource as ListCollectionView)!.Cast<PerkRow>().Where(r => r.Editable).ToList();
        foreach (var r in rows) r.SetAll(PerkTable.MaxBenefit);
        PerkStatus.Text = $"{rows.Count(r => r.Pending)} perk(s) set to Benefit x3 + Extra benefit 1. Press Apply changes to write.";
    }

    private void PerksDiscard_Click(object s, RoutedEventArgs e) { foreach (var r in _perks) r.Reset(); PerkStatus.Text = "Changes discarded."; }

    private void PerksApply_Click(object s, RoutedEventArgs e)
    {
        var l = _ctx.Layout;
        if (l == null) { MessageBox.Show("Game not detected."); return; }
        var rows = _perks.Where(r => r.Pending).ToList();
        if (rows.Count == 0) { PerkStatus.Text = "No changes to apply."; return; }
        if (rows.FirstOrDefault(r => r.Problem != null) is { } bad) { MessageBox.Show($"{bad.Name}: {bad.Problem}."); return; }
        if (BuildWarning(l) is string warn) { MessageBox.Show(warn); return; }
        // Re-read first: the game may have changed slots since the grid was filled (e.g. an in-game purchase).
        if (!LoadPerks(keepEdits: true)) { MessageBox.Show(PerkStatus.Text); return; }
        rows = _perks.Where(r => r.Pending).ToList();
        var list = string.Join("\n", rows.Take(25).Select(r => $"{r.Name}: {r.LevelNow} -> {r.LevelNew}"))
            + (rows.Count > 25 ? $"\n... and {rows.Count - 25} more" : "");
        if (MessageBox.Show($"Write these {rows.Count} perk(s)?\n\n{list}\n\nYou can undo in the History tab until you close the app.",
                "Apply perks", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!EnsureBackup()) return;
        int ok = 0;
        foreach (var r in rows)
        {
            var why = PerkTable.WriteSlots(l, r.Id, r.New, _ctx.Freezer.History);
            r.Note = why ?? "";
            if (why != null) { PerkStatus.Text = $"Stopped at {r.Name}: {why}. {ok} written."; break; }
            ok++;
        }
        LoadPerks(keepEdits: true);
        if (ok == rows.Count) PerkStatus.Text = $"Wrote {ok} perk(s). Leave and re-open the in-game perks screen to see them, then save in-game.";
    }
}
