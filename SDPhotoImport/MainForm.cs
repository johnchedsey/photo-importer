using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SDPhotoImport;

/// <summary>One window with three screens: summary, progress and finished.</summary>
public sealed class MainForm : Form
{
    readonly string _dataFolder;
    readonly Settings _settings;
    readonly ImportHistory _history;

    readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 15F), Margin = new Padding(0, 0, 0, 2) };
    readonly Label _subtitle = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(2, 0, 0, 12) };
    readonly Panel _content = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    readonly FlowLayoutPanel _buttons = new()
    {
        Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 14, 0, 0)
    };

    // Summary screen
    readonly TableLayoutPanel _summary = new() { Dock = DockStyle.Fill, ColumnCount = 3 };
    readonly ListView _days = new()
    {
        Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, AccessibleName = "Days to import"
    };
    readonly TextBox _destination = new() { Dock = DockStyle.Fill, ReadOnly = true, AccessibleName = "Save to" };
    readonly CheckBox _rename = new() { Text = "&Rename files to yyyy-mm-dd xxx", AutoSize = true };
    readonly CheckBox _makeSubfolders = new() { Text = "Create s&ubfolders:", AutoSize = true, Anchor = AnchorStyles.Left };
    readonly TextBox _subfolders = new() { Dock = DockStyle.Fill, AccessibleName = "Subfolder names, separated by commas" };

    // Progress screen
    readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 26, Maximum = 1000 };

    // Finished screen
    readonly TextBox _details = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "Details"
    };

    readonly Button _import, _cancel, _close, _change, _openFolder, _delete, _checkAgain;

    string? _card;
    List<MediaFile> _new = [];
    ImportResult? _result;
    CancellationTokenSource? _running;
    bool _busy, _closeWhenDone;

    public MainForm(string? card, string dataFolder)
    {
        _card = card;
        _dataFolder = dataFolder;
        _settings = Settings.Load(dataFolder);
        _history = new ImportHistory(dataFolder);

        Text = "SD Photo Import";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(620, 470);
        MinimumSize = new Size(560, 430);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = SystemColors.Window;

        _import = MakeButton("&Import", async () => await ImportAsync());
        _cancel = MakeButton("Cancel", CancelImport);
        _close = MakeButton("Close", Close);
        _change = MakeButton("&Change...", ChangeDestination);
        _openFolder = MakeButton("&Open folder", OpenFolder);
        _delete = MakeButton("&Delete from card...", async () => await DeleteAsync());
        _checkAgain = MakeButton("Check &again", async () => await ScanAsync(null));

        BuildLayout();
        Shown += async (_, _) => { Activate(); await ScanAsync(_card); };
    }

    static Button MakeButton(string text, Action action)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(100, 34), Padding = new Padding(8, 0, 8, 0),
            Margin = new Padding(8, 0, 0, 0), UseVisualStyleBackColor = true
        };
        button.Click += (_, _) => action();
        return button;
    }

    void BuildLayout()
    {
        _days.Columns.Add("Date taken", 115);
        _days.Columns.Add("Photos", 65, HorizontalAlignment.Right);
        _days.Columns.Add("Videos", 65, HorizontalAlignment.Right);
        _days.Columns.Add("Size", 80, HorizontalAlignment.Right);
        _days.Columns.Add("", 235);
        _days.ItemChecked += (_, _) => UpdateImportButton();

        _summary.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _summary.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) _summary.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _summary.Controls.Add(_days, 0, 0);
        _summary.SetColumnSpan(_days, 3);
        _days.Margin = new Padding(0, 0, 0, 12);
        _summary.Controls.Add(new Label { Text = "Save to:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty }, 0, 1);
        _destination.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _destination.Dock = DockStyle.None;
        _summary.Controls.Add(_destination, 1, 1);
        _summary.Controls.Add(_change, 2, 1);
        _rename.Margin = new Padding(0, 10, 0, 6);
        _summary.Controls.Add(_rename, 0, 2);
        _summary.SetColumnSpan(_rename, 3);
        _makeSubfolders.Margin = new Padding(0, 0, 6, 0);
        _summary.Controls.Add(_makeSubfolders, 0, 3);
        _summary.Controls.Add(_subfolders, 1, 3);
        _summary.SetColumnSpan(_subfolders, 2);

        _destination.Text = _settings.Destination;
        _rename.Checked = _settings.Rename;
        _makeSubfolders.Checked = _settings.CreateSubfolders;
        _subfolders.Text = _settings.Subfolders;
        _subfolders.Enabled = _makeSubfolders.Checked;
        _makeSubfolders.CheckedChanged += (_, _) => _subfolders.Enabled = _makeSubfolders.Checked;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 18, 20, 18), ColumnCount = 1, RowCount = 4 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(_title, 0, 0);
        root.Controls.Add(_subtitle, 0, 1);
        root.Controls.Add(_content, 0, 2);
        root.Controls.Add(_buttons, 0, 3);
        Controls.Add(root);
    }

    /// <summary>Switches screens. Buttons are listed right to left; the first is the Enter key's default.</summary>
    void ShowScreen(string title, string subtitle, Control? content, params Button[] buttons)
    {
        _title.Text = title;
        _subtitle.Text = subtitle;
        _content.Controls.Clear();
        if (content != null) _content.Controls.Add(content);
        _buttons.Controls.Clear();
        _buttons.Controls.AddRange(buttons);
        AcceptButton = buttons.FirstOrDefault();
        buttons.FirstOrDefault()?.Focus();
    }

    /// <summary>Called when a card is inserted while the app is already open.</summary>
    public async void OpenCard(string? card)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (!_busy) await ScanAsync(card);
    }

    async Task ScanAsync(string? card)
    {
        _busy = true;
        try
        {
            _result = null;
            ShowScreen("Looking for photos...", "", null, _close);
            var progress = new Progress<int>(n => { if (_busy) _subtitle.Text = $"{Wording.Count(n, "file")} found so far"; });
            var destination = _settings.Destination;

            var (root, fresh, imported) = await Task.Run(() =>
            {
                var root = card ?? CardScanner.FindCard();
                if (root == null || !CardScanner.LooksLikeCard(root)) return ((string?)null, new List<MediaFile>(), new List<MediaFile>());
                var (fresh, imported) = ImportPlanner.SplitNew(CardScanner.Scan(root, progress), destination, _history);
                return ((string?)root, fresh, imported);
            });
            _card = root;
            _new = fresh;
            ShowSummary(imported.Count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowScreen("The card couldn't be read", e.Message, null, _checkAgain, _close);
        }
        finally { _busy = false; }

    }

    void ShowSummary(int imported)
    {
        if (_card == null)
        {
            ShowScreen("No photo card found", "Insert a card, then choose Check again.", null, _checkAgain, _close);
            return;
        }
        var already = imported > 0 ? $"{imported:N0} already imported" : "";
        if (_new.Count == 0)
        {
            ShowScreen("No new photos on this card", already, null, _close, _checkAgain);
            return;
        }

        _days.BeginUpdate();
        _days.Items.Clear();
        foreach (var day in _new.GroupBy(f => f.Day).OrderBy(g => g.Key))
        {
            int photos = day.Count(f => f.Kind == MediaKind.Photo), noExif = day.Count(f => f.DateFromFile);
            var notes = new List<string>();
            if (Directory.Exists(ImportPlanner.DayFolder(_settings.Destination, day.Key))) notes.Add("folder already exists");
            if (noExif > 0) notes.Add($"{noExif:N0} dated by file time");
            _days.Items.Add(new ListViewItem([
                ImportPlanner.DayName(day.Key),
                photos.ToString("N0"),
                (day.Count() - photos).ToString("N0"),
                Wording.Size(day.Sum(f => f.Size)),
                string.Join(", ", notes)
            ]) { Tag = day.ToList(), Checked = true });
        }
        _days.EndUpdate();

        var subtitle = $"{Wording.Size(_new.Sum(f => f.Size))} on {_card}" + (already.Length > 0 ? $"   ({already})" : "");
        ShowScreen(Wording.Media(_new, "new "), subtitle, _summary, _import, _close);
        UpdateImportButton();
    }

    List<MediaFile> CheckedFiles() => [.. _days.CheckedItems.Cast<ListViewItem>().SelectMany(i => (List<MediaFile>)i.Tag!)];

    void UpdateImportButton()
    {
        int count = CheckedFiles().Count;
        _import.Enabled = count > 0;
        _import.Text = count > 0 ? $"&Import {Wording.Count(count, "file")}" : "&Import";
    }

    async void ChangeDestination()
    {
        using var picker = new FolderBrowserDialog
        {
            Description = "Choose where to save photos. A folder for each date is created inside it.",
            UseDescriptionForTitle = true, InitialDirectory = _settings.Destination
        };
        if (picker.ShowDialog(this) != DialogResult.OK || picker.SelectedPath == _settings.Destination) return;
        SaveOptions();
        _settings.Destination = _destination.Text = picker.SelectedPath;
        TrySaveSettings();
        await ScanAsync(_card); // what counts as already imported depends on the folder
    }

    void SaveOptions()
    {
        _settings.Rename = _rename.Checked;
        _settings.CreateSubfolders = _makeSubfolders.Checked;
        _settings.Subfolders = _subfolders.Text;
        TrySaveSettings();
    }

    void TrySaveSettings()
    {
        try { _settings.Save(_dataFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn("Your settings couldn't be saved.\n\n" + e.Message); }
    }

    void Warn(string message) => MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    async Task ImportAsync()
    {
        if (_busy) return;
        List<string> subfolders;
        try { subfolders = _makeSubfolders.Checked ? ImportPlanner.ParseSubfolders(_subfolders.Text) : []; }
        catch (FormatException e) { Warn(e.Message); return; }

        SaveOptions();
        var destination = _settings.Destination;
        if (!Directory.Exists(destination))
        {
            Warn($"This folder isn't available:\n{destination}\n\nReconnect the drive or choose another folder.");
            return;
        }
        var files = CheckedFiles();
        long needed = files.Sum(f => f.Size);
        if (Importer.FreeSpace(destination) is { } free && free < needed + 200L * 1024 * 1024)
        {
            Warn($"There isn't enough free space.\n\nNeeded: {Wording.Size(needed)}\nFree: {Wording.Size(free)}");
            return;
        }

        _busy = true;
        using var running = _running = new CancellationTokenSource();
        _cancel.Enabled = true;
        _bar.Value = 0;
        ShowScreen("Importing...", $"0 transferred, {files.Count:N0} remaining", _bar, _cancel);
        KeepAwake(true);
        try
        {
            var progress = new Progress<ImportProgress>(p =>
            {
                if (_running == null) return;
                _subtitle.Text = Wording.Progress(p);
                _bar.Value = p.BytesTotal == 0 ? 0 : (int)(1000 * p.BytesDone / p.BytesTotal);
            });
            bool rename = _rename.Checked;
            _result = await Task.Run(() => new Importer().Run(
                ImportPlanner.Plan(files, destination, rename, _history), subfolders, _history, progress, running.Token));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _result = new ImportResult { StoppedBecause = e.Message };
        }
        finally
        {
            _running = null;
            _busy = false;
            KeepAwake(false);
        }
        if (_closeWhenDone) Close();
        else ShowFinished(_result, files.Count);
    }

    void CancelImport()
    {
        _cancel.Enabled = false;
        _title.Text = "Cancelling...";
        _running?.Cancel();
    }

    void ShowFinished(ImportResult result, int planned)
    {
        int done = result.Verified.Count;
        var lines = new List<string>();
        if (result.StoppedBecause != null) lines.Add(result.StoppedBecause);
        if (done < planned) lines.Add($"{Wording.Count(planned - done, "file")} not imported. They're still on the card.");
        lines.AddRange(result.Failed.Select(f => $"{f.Name}: {f.Reason}"));
        if (lines.Count > 0 && done > 0) lines.Add("");
        lines.AddRange(result.Verified.GroupBy(v => v.Folder).Select(g => $"{Wording.Count(g.Count(), "file")} in {g.Key}"));
        if (done > 0)
        {
            lines.Add("");
            lines.Add($"Would you like to delete the {Wording.Count(done, "imported file")} from the card?");
        }
        _details.Lines = [.. lines];

        var title = result.Cancelled ? "Import cancelled"
            : result.StoppedBecause != null ? "Import stopped early"
            : result.Failed.Count > 0 ? "Finished with problems"
            : "Import complete";
        var subtitle = done > 0 ? $"{Wording.Count(done, "file")} copied and checked against the card" : "Nothing was imported";
        if (done > 0) ShowScreen(title, subtitle, _details, _close, _openFolder, _delete);
        else ShowScreen(title, subtitle, _details, _close, _checkAgain);
        _delete.Enabled = true;
    }

    void OpenFolder()
    {
        var folders = _result!.Verified.Select(v => v.Folder).Distinct().ToList();
        var folder = folders.Count == 1 ? folders[0] : _settings.Destination;
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { Warn(e.Message); }
    }

    async Task DeleteAsync()
    {
        if (_busy || _result is not { Verified.Count: > 0 } result) return;
        int count = result.Verified.Count;
        _busy = true; // a newly inserted card must not replace this screen while the question is open
        try
        {
            var answer = MessageBox.Show(this,
                $"Do you really want to delete {Wording.Count(count, "file")} from the card?\n\nThis can't be undone.",
                "Delete from card", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            _delete.Enabled = _close.Enabled = false;
            var progress = new Progress<int>(n => { if (_busy) _subtitle.Text = $"Deleted {n:N0} of {count:N0}"; });
            var deletion = await Task.Run(() => Importer.DeleteFromCard(result.Verified, progress));

            var lines = new List<string>();
            if (deletion.Protected > 0)
                lines.Add($"{Wording.Count(deletion.Protected, "file")} kept because of protection set in the camera.");
            lines.AddRange(deletion.Failed.Select(f => $"{f.Name}: {f.Reason}"));
            if (lines.Count == 0) lines.Add("You can remove the card now.");
            _details.Lines = [.. lines];
            ShowScreen(deletion.Failed.Count > 0 ? "Some files weren't deleted" : "Card cleared of imported files",
                $"{Wording.Count(deletion.Deleted, "file")} deleted from the card", _details, _close, _openFolder);
        }
        finally
        {
            _busy = false;
            _close.Enabled = true;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_running == null)
        {
            SaveOptions();
            return;
        }
        // Let the current file be cleaned up before the window goes away.
        e.Cancel = true;
        _closeWhenDone = true;
        CancelImport();
    }

    static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000001 : 0x80000000);

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
}
