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

    readonly Button _import, _cancel, _close, _change, _openFolder, _delete, _checkAgain, _verify, _copyMissing;

    string? _card;
    List<MediaFile> _all = [], _new = [];
    /// <summary>Files confirmed identical on the PC, either by the last import or by Verify.</summary>
    List<PlannedCopy> _confirmed = [];
    List<CheckedFile> _missing = [];
    ImportSession? _unfinished;
    CancellationTokenSource? _running;
    bool _busy, _closeWhenDone;

    public MainForm(string? card, string dataFolder)
    {
        _card = card;
        _dataFolder = dataFolder;
        _settings = Settings.Load(dataFolder);
        _history = new ImportHistory(dataFolder);

        Text = $"SD Photo Import v{Application.ProductVersion}"; // from Directory.Build.props
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(660, 500);
        MinimumSize = new Size(640, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = SystemColors.Window;

        _import = MakeButton("&Import", async () => await ImportAsync());
        _cancel = MakeButton("Cancel", CancelImport);
        _close = MakeButton("Close", Close);
        _change = MakeButton("&Change...", ChangeDestination);
        _openFolder = MakeButton("&Open folder", OpenFolder);
        _delete = MakeButton("&Delete from card...", async () => await DeleteAsync());
        _checkAgain = MakeButton("Check &again", async () => await ScanAsync(null));
        _verify = MakeButton("&Verify", async () => await VerifyAsync());
        _copyMissing = MakeButton("Copy &missing files", async () => await CopyMissingAsync());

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
        _days.Columns.Add("", 245);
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
        if (_busy) return;
        _busy = true;
        List<MediaFile> toResume = [];
        try
        {
            _confirmed = [];
            ShowScreen("Looking for photos...", "", null, _close);
            var progress = new Progress<int>(n => { if (_busy) _subtitle.Text = $"{Wording.Count(n, "file")} found so far"; });
            var destination = _settings.Destination;

            var (root, all, fresh, unfinished) = await Task.Run(() =>
            {
                var unfinished = ImportSession.Load(_dataFolder);
                unfinished?.RemoveLeftovers();
                var root = card ?? CardScanner.FindCard();
                if (root == null || !CardScanner.LooksLikeCard(root)) return ((string?)null, new List<MediaFile>(), new List<MediaFile>(), unfinished);
                var all = CardScanner.Scan(root, progress);
                return ((string?)root, all, ImportPlanner.SplitNew(all, destination, _history).New, unfinished);
            });
            (_card, _all, _new, _unfinished) = (root, all, fresh, unfinished);
            if (unfinished != null)
            {
                toResume = unfinished.FilesOn(fresh);
                if (toResume.Count == 0 && unfinished.FilesOn(all).Count > 0) // it was finished after all
                {
                    ImportSession.Clear(_dataFolder);
                    _unfinished = null;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowScreen("The card couldn't be read", e.Message, null, _checkAgain, _close);
            return;
        }
        finally { _busy = false; }

        string? note = null;
        if (toResume.Count > 0 && _unfinished!.AutoResume)
        {
            note = !_unfinished.Fits(_settings) ? "you changed where or how files are saved" : WhyNotImport(toResume);
            if (note == null)
            {
                await RunImportAsync(toResume, _unfinished.Names(), _unfinished);
                return;
            }
        }
        ShowSummary(note == null ? null : $"Your last import didn't finish. It couldn't resume because {note}.");
    }

    void ShowSummary(string? note)
    {
        if (_card == null)
        {
            ShowScreen("No photo card found", "Insert a card, then choose Check again.", null, _checkAgain, _close);
            return;
        }
        int imported = _all.Count - _new.Count;
        var already = imported > 0 ? $"{imported:N0} already imported" : "";
        if (_new.Count == 0)
        {
            if (imported > 0) ShowScreen("No new photos on this card", already, null, _close, _verify, _checkAgain);
            else ShowScreen("No new photos on this card", already, null, _close, _checkAgain);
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
        if (note != null) subtitle = note + "\n" + subtitle;
        if (imported > 0) ShowScreen(Wording.Media(_new, "new "), subtitle, _summary, _import, _close, _verify);
        else ShowScreen(Wording.Media(_new, "new "), subtitle, _summary, _import, _close);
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

    string? WhyNotImport(IEnumerable<MediaFile> files) => Importer.WhyNot(files, _settings.Destination);

    async Task ImportAsync()
    {
        if (_busy) return;
        try { if (_makeSubfolders.Checked) ImportPlanner.ParseSubfolders(_subfolders.Text); }
        catch (FormatException e) { Warn(e.Message); return; }

        SaveOptions();
        var files = CheckedFiles();
        if (WhyNotImport(files) is { } reason) { Warn($"The import can't start because {reason}."); return; }
        // After a cancelled import, the remaining files still get the names they were going to have.
        await RunImportAsync(files, _unfinished?.Fits(_settings) == true ? _unfinished.Names() : null, null);
    }

    async Task RunImportAsync(List<MediaFile> files, IReadOnlyDictionary<string, string>? promised, ImportSession? resuming)
    {
        var (destination, rename) = (_settings.Destination, _settings.Rename);
        List<string> subfolders = [];
        try { if (_settings.CreateSubfolders) subfolders = ImportPlanner.ParseSubfolders(_settings.Subfolders); }
        catch (FormatException) { } // resuming with an unusable name typed since: leave the subfolders out

        // When resuming, count what was transferred before the interruption too.
        var remaining = files.Select(f => f.Key).ToHashSet();
        var before = resuming?.FilesOn(_all).Where(f => !remaining.Contains(f.Key)).ToList() ?? [];
        var verb = resuming != null ? "Resuming" : "Importing";

        var result = await RunBusyAsync(verb + "...", "transferred", before.Count, before.Sum(f => f.Size), files.Count, (progress, cancel) =>
        {
            var plan = ImportPlanner.Plan(files, destination, rename, _history, promised);
            return ImportSession.Track(_dataFolder, plan, destination, rename, resuming,
                () => new Importer().Run(plan, subfolders, _history, progress, cancel));
        }, e => new ImportResult { StoppedBecause = e.Message });

        if (_closeWhenDone) Close();
        else ShowFinished(result, files, before.Count);
    }

    /// <summary>Runs long work in the background with the progress screen showing.</summary>
    async Task<T> RunBusyAsync<T>(string title, string verb, int doneBefore, long bytesBefore, int count,
        Func<IProgress<ImportProgress>, CancellationToken, T> work, Func<Exception, T> onError)
    {
        _busy = true;
        using var running = _running = new CancellationTokenSource();
        _cancel.Enabled = true;
        _bar.Value = 0;
        ShowScreen(title, $"{doneBefore:N0} {verb}, {count:N0} remaining", _bar, _cancel);
        KeepAwake(true);
        try
        {
            var progress = new Progress<ImportProgress>(p =>
            {
                if (_running != running) return;
                long total = p.BytesTotal + bytesBefore;
                _subtitle.Text = Wording.Progress(p with { Done = p.Done + doneBefore, Total = p.Total + doneBefore }, verb);
                _bar.Value = total == 0 ? 0 : (int)(1000 * (p.BytesDone + bytesBefore) / total);
            });
            return await Task.Run(() => work(progress, running.Token));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return onError(e); }
        finally
        {
            _running = null;
            _busy = false;
            KeepAwake(false);
        }
    }

    void CancelImport()
    {
        _cancel.Enabled = false;
        _title.Text = "Cancelling...";
        _running?.Cancel();
    }

    void ShowFinished(ImportResult result, List<MediaFile> planned, int before)
    {
        _confirmed = result.Verified;
        int done = _confirmed.Count;
        var plannedKeys = planned.Select(f => f.Key).ToHashSet();
        int others = _new.Count(f => !plannedKeys.Contains(f.Key));
        _new = [.. _new.Except(result.Verified.Select(v => v.Source))];

        var lines = new List<string>();
        if (result.StoppedBecause != null) lines.Add(result.StoppedBecause);
        if (done < planned.Count) lines.Add($"{Wording.Count(planned.Count - done, "file")} not imported. They're still on the card.");
        if (result.StoppedBecause != null) lines.Add("Once that's fixed, put the card back in or choose Check again, and the import will carry on from here.");
        lines.AddRange(result.Failed.Select(f => $"{f.Name}: {f.Reason}"));
        if (lines.Count > 0 && done > 0) lines.Add("");
        lines.AddRange(_confirmed.GroupBy(v => v.Folder).Select(g => $"{Wording.Count(g.Count(), "file")} in {g.Key}"));
        if (before > 0) lines.Add($"{Wording.Count(before, "file")} transferred before the interruption. Choose Verify to check everything together.");
        if (others > 0) lines.Add($"{Wording.Count(others, "other new file")} on the card. Choose Check again to import.");
        if (done > 0 && result.StoppedBecause == null)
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
        _delete.Enabled = true;
        if (result.StoppedBecause != null) ShowScreen(title, subtitle, _details, _checkAgain, _close);
        else if (done == 0) ShowScreen(title, subtitle, _details, _close, _checkAgain);
        else ShowScreen(title, subtitle, _details, _close, others > 0 ? _checkAgain : _openFolder, _delete, _verify);
    }

    async Task VerifyAsync()
    {
        if (_busy) return;
        var (files, destination) = (_all, _settings.Destination);
        string? problem = null;
        var results = await RunBusyAsync<List<CheckedFile>?>("Verifying...", "checked", 0, 0, files.Count, (progress, cancel) =>
        {
            try { return CardChecker.Check(files, destination, _history, progress, cancel); }
            catch (OperationCanceledException) { return null; }
        }, e => { problem = e.Message; return null; });

        if (_closeWhenDone) { Close(); return; }
        if (problem != null) { ShowScreen("The files couldn't be checked", problem, null, _checkAgain, _close); return; }
        if (results == null) { await ScanAsync(_card); return; }

        _confirmed = [.. results.Where(r => r.Status == CheckStatus.Match).Select(r => r.Copy!)];
        _missing = [.. results.Where(r => r.Status == CheckStatus.Missing)];
        var (title, subtitle, lines) = Wording.Checked(results);
        if (_confirmed.Count > 0)
        {
            lines.Add("");
            lines.Add($"Would you like to delete the {Wording.Count(_confirmed.Count, "confirmed file")} from the card?");
        }
        _details.Lines = [.. lines];
        _delete.Enabled = true;
        var buttons = new List<Button> { _close };
        if (_missing.Count > 0) buttons.Add(_copyMissing);
        else if (_confirmed.Count > 0) buttons.Add(_openFolder);
        if (_confirmed.Count > 0) buttons.Add(_delete);
        ShowScreen(title, subtitle, _details, [.. buttons]);
    }

    async Task CopyMissingAsync()
    {
        if (_busy) return;
        var files = _missing.Select(m => m.Source).ToList();
        if (WhyNotImport(files) is { } reason) { Warn($"The files can't be copied because {reason}."); return; }

        // Give each file its old name back where possible.
        var names = new Dictionary<string, string>();
        foreach (var file in files)
            if (_history.Find(file)?.Path is { } path) names[file.Key] = Path.GetFileName(path);
        try { _history.Forget(files); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(e.Message); return; }
        await RunImportAsync(files, names, null);
    }

    void OpenFolder()
    {
        var folders = _confirmed.Select(v => v.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var folder = folders.Count == 1 ? folders[0] : _settings.Destination;
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { Warn(e.Message); }
    }

    async Task DeleteAsync()
    {
        if (_busy || _confirmed.Count == 0) return;
        var files = _confirmed;
        _busy = true; // a newly inserted card must not replace this screen while the question is open
        try
        {
            var answer = MessageBox.Show(this,
                $"Do you really want to delete {Wording.Count(files.Count, "file")} from the card?\n\nThis can't be undone.",
                "Delete from card", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            _delete.Enabled = _close.Enabled = false;
            var progress = new Progress<int>(n => { if (_busy) _subtitle.Text = $"Deleted {n:N0} of {files.Count:N0}"; });
            var deletion = await Task.Run(() => Importer.DeleteFromCard(files, progress));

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
        if (e.CloseReason == CloseReason.WindowsShutDown) return; // an interruption: resume next time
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
