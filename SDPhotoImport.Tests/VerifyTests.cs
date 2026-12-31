namespace SDPhotoImport.Tests;

public class VerifyTests : IDisposable
{
    readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    List<PlannedCopy> ImportPhotos(int count = 3)
    {
        for (int i = 1; i <= count; i++) _box.OnCard($"IMG_000{i}.CR3", Samples.Cr3($"2026:12:30 08:00:0{i}", 5000));
        return new Importer().Run(_box.Plan(), [], _box.History()).Verified;
    }

    List<CheckedFile> Check() => CardChecker.Check(CardScanner.Scan(_box.Card), _box.Pc, _box.History());
    CheckStatus[] Statuses() => [.. Check().OrderBy(c => c.Source.Name).Select(c => c.Status)];

    static void FlipOneBit(string path)
    {
        var (bytes, time) = (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path));
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, time);
    }

    [Fact]
    public void EverythingMatches()
    {
        ImportPhotos();
        var checkedFiles = Check();
        Assert.All(checkedFiles, c => Assert.Equal(CheckStatus.Match, c.Status));
        Assert.Equal("All 3 files are safely on your PC", Wording.Checked(checkedFiles).Title);
    }

    [Fact]
    public void ImportedFilesAreCheckedWithoutReadingTheCard()
    {
        var done = ImportPhotos();
        var card = CardScanner.Scan(_box.Card);
        using var locked = new FileStream(done[0].Source.Path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.All(CardChecker.Check(card, _box.Pc, _box.History()), c => Assert.Equal(CheckStatus.Match, c.Status));
    }

    [Fact]
    public void ReportsMissingEditedAndDamagedCopiesAndDeletesOnlyMatches()
    {
        var done = ImportPhotos(5);
        File.Delete(done[1].Destination);
        File.AppendAllText(done[2].Destination, "edited");
        FlipOneBit(done[3].Destination);
        _box.OnCard("IMG_0006.CR3", Samples.Cr3("2026:12:30 09:00:00"));

        Assert.Equal([CheckStatus.Match, CheckStatus.Missing, CheckStatus.Changed, CheckStatus.Changed, CheckStatus.Match, CheckStatus.NotImported], Statuses());
        Assert.Equal("2 of 6 files confirmed on your PC", Wording.Checked(Check()).Title);

        var matched = Check().Where(c => c.Status == CheckStatus.Match).Select(c => c.Copy!);
        Assert.Equal(2, Importer.DeleteFromCard(matched).Deleted);
        Assert.Equal(["IMG_0002.CR3", "IMG_0003.CR3", "IMG_0004.CR3", "IMG_0006.CR3"], CardScanner.Scan(_box.Card).Select(f => f.Name).Order());
    }

    [Fact]
    public void ARenamedCopyInTheSameFolderIsStillFound()
    {
        var done = ImportPhotos();
        File.Move(done[0].Destination, Path.Combine(done[0].Folder, "best one.CR3"));
        Assert.All(Check(), c => Assert.Equal(CheckStatus.Match, c.Status));
    }

    [Fact]
    public void OnlineOnlyCopiesAreNotOpened()
    {
        var done = ImportPhotos();
        File.SetAttributes(done[0].Destination, FileAttributes.Offline);
        using var locked = new FileStream(done[0].Destination, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal([CheckStatus.OnlineOnly, CheckStatus.Match, CheckStatus.Match], Statuses());
    }

    [Theory, InlineData(false), InlineData(true)]
    public void PhotosWithoutAFingerprintAreComparedWithTheCard(bool oldHistory)
    {
        // Copied by Bridge, or by a version of this app that didn't save fingerprints.
        var photo = Samples.Cr3("2026:12:30 08:00:00", 5000);
        _box.OnCard("IMG_0001.CR3", photo);
        var copy = _box.OnPc(@"2026-12-30\2026-12-30 001.CR3", photo);
        if (oldHistory)
        {
            Directory.CreateDirectory(_box.Data);
            File.WriteAllLines(Path.Combine(_box.Data, "history.txt"), [CardScanner.Scan(_box.Card)[0].Key, "#2026-12-30 001"]);
            Assert.True(_box.History().Contains(CardScanner.Scan(_box.Card)[0]));
            Assert.Equal(1, _box.History().LastNumber(new DateOnly(2026, 12, 30)));
        }
        Assert.Equal([CheckStatus.Match], Statuses());
        FlipOneBit(copy);
        Assert.Equal([CheckStatus.Changed], Statuses());
    }

    [Fact]
    public void LookalikeFilesAreEachReadFromTheCard()
    {
        // Same name, size and time in two card folders, but different contents.
        var stamp = new DateTime(2026, 12, 30, 8, 0, 0);
        File.SetLastWriteTime(_box.OnCard("MVI_0001.MP4", [1, 2, 3]), stamp);
        new Importer().Run(_box.Plan(), [], _box.History());
        File.SetLastWriteTime(_box.OnCard("MVI_0001.MP4", [7, 8, 9], "101CANON"), stamp);
        Assert.Equal([CheckStatus.Changed, CheckStatus.Match], Check().Select(c => c.Status).OrderByDescending(s => s));
    }

    [Fact]
    public void MissingFilesCanBeCopiedAgainUnderTheirOldNames()
    {
        var done = ImportPhotos();
        File.Delete(done[1].Destination);
        var history = _box.History();
        var missing = Check().Single(c => c.Status == CheckStatus.Missing).Source;
        history.Forget([missing]);
        Assert.False(_box.History().Contains(missing));

        var plan = ImportPlanner.Plan([missing], _box.Pc, true, history, new Dictionary<string, string> { [missing.Key] = done[1].Name });
        Assert.Single(new Importer().Run(plan, [], history).Verified);
        Assert.Equal(done[1].Destination, plan[0].Destination);
        Assert.All(Check(), c => Assert.Equal(CheckStatus.Match, c.Status));
    }

    [Fact]
    public void HistorySurvivesALineCutShortByAPowerFailure()
    {
        var done = ImportPhotos();
        var path = Path.Combine(_box.Data, "history.txt");
        File.AppendAllText(path, "IMG_00"); // no line ending
        _box.OnCard("IMG_0004.CR3", Samples.Cr3("2026:12:30 09:00:00"));
        var history = _box.History();
        var fresh = ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, history).New;
        new Importer().Run(ImportPlanner.Plan(fresh, _box.Pc, true, history), [], history);
        Assert.All(CardScanner.Scan(_box.Card), f => Assert.NotNull(_box.History().Find(f)?.Hash));
    }

    [Fact]
    public void CheckingCanBeCancelled()
    {
        ImportPhotos();
        Assert.Throws<OperationCanceledException>(() =>
            CardChecker.Check(CardScanner.Scan(_box.Card), _box.Pc, _box.History(), null, new CancellationToken(true)));
    }
}
