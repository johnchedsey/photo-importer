namespace SDPhotoImport.Tests;

public class ImporterTests : IDisposable
{
    readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    sealed class Now<T>(Action<T> act) : IProgress<T> { public void Report(T value) => act(value); }

    void ThreePhotos(int size = 100)
    {
        for (int i = 1; i <= 3; i++) _box.OnCard($"IMG_000{i}.CR3", Samples.Cr3($"2026:12:30 08:00:0{i}", size));
    }

    [Fact]
    public void CopiesExactlyKeepsTimesAndRemembers()
    {
        ThreePhotos(3_000_001); // larger than the buffer and not a multiple of it
        var stamp = new DateTime(2026, 12, 30, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(_box.Card, @"DCIM\100CANON\IMG_0001.CR3"), stamp);
        var last = default(ImportProgress);

        var result = new Importer().Run(_box.Plan(), ["jpg", "other edits"], _box.History(), new Now<ImportProgress>(p => last = p));

        Assert.Equal(3, result.Verified.Count);
        Assert.All(result.Verified, v => Assert.Equal(File.ReadAllBytes(v.Source.Path), File.ReadAllBytes(v.Destination)));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(result.Verified[0].Destination));
        Assert.True(Directory.Exists(Path.Combine(_box.Pc, @"2026-12-30\jpg")));
        Assert.True(Directory.Exists(Path.Combine(_box.Pc, @"2026-12-30\other edits")));
        Assert.Equal(3, _box.PcFiles().Length); // no temporary files left
        Assert.True(last is { Done: 3, Total: 3 } && last.BytesDone == last.BytesTotal);

        // Nothing is new afterwards, even if the PC folder is emptied.
        Directory.Delete(Path.Combine(_box.Pc, "2026-12-30"), true);
        Assert.Empty(ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, _box.History()).New);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void SecondTransferOfTheDayContinuesTheNumbers(bool lastMorningPhotosWereDeleted)
    {
        ThreePhotos();
        var morning = new Importer().Run(_box.Plan(), ["jpg"], _box.History()).Verified;
        var firstPhoto = File.ReadAllBytes(morning[0].Destination);
        Assert.Equal(3, Importer.DeleteFromCard(morning).Deleted);
        if (lastMorningPhotosWereDeleted) { File.Delete(morning[1].Destination); File.Delete(morning[2].Destination); }

        // The camera may start again at the same file names on an empty card.
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 16:00:00"));
        _box.OnCard("IMG_0002.CR3", Samples.Cr3("2026:12:30 16:00:05"));
        var (fresh, imported) = ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, _box.History());
        Assert.Equal((2, 0), (fresh.Count, imported.Count));
        var afternoon = new Importer().Run(_box.Plan(), ["jpg"], _box.History());

        Assert.Empty(afternoon.Failed);
        Assert.Equal(["2026-12-30 004.CR3", "2026-12-30 005.CR3"], afternoon.Verified.Select(v => v.Name));
        Assert.Equal(firstPhoto, File.ReadAllBytes(morning[0].Destination)); // morning photos untouched
        Assert.Single(Directory.GetDirectories(_box.Pc)); // same folder, not a second one
    }

    [Fact]
    public void NumbersStartOverIfTheDayFolderIsGone()
    {
        ThreePhotos();
        new Importer().Run(_box.Plan(), [], _box.History());
        Directory.Delete(Path.Combine(_box.Pc, "2026-12-30"), true);
        Assert.Equal("2026-12-30 001.CR3", _box.Plan()[0].Name);
    }

    [Fact]
    public void NoSubfoldersWhenTurnedOff()
    {
        ThreePhotos();
        new Importer().Run(_box.Plan(), [], _box.History());
        Assert.Empty(Directory.GetDirectories(Path.Combine(_box.Pc, "2026-12-30")));
    }

    [Fact]
    public void ACorruptedCopyIsDiscardedAndNeverDeletedFromTheCard()
    {
        ThreePhotos();
        int n = 0;
        var importer = new Importer
        {
            BeforeVerify = temp =>
            {
                if (++n != 2) return;
                var bytes = File.ReadAllBytes(temp);
                bytes[^1] ^= 1;
                File.WriteAllBytes(temp, bytes);
            }
        };
        var result = importer.Run(_box.Plan(), [], _box.History());

        Assert.Equal("IMG_0002.CR3", Assert.Single(result.Failed).Name);
        Assert.Equal([@"2026-12-30\2026-12-30 001.CR3", @"2026-12-30\2026-12-30 003.CR3"], _box.PcFiles());
        Assert.Equal(2, Importer.DeleteFromCard(result.Verified).Deleted);
        Assert.Equal("IMG_0002.CR3", Assert.Single(CardScanner.Scan(_box.Card)).Name);
        Assert.Single(ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, _box.History()).New); // offered again
    }

    [Fact]
    public void CancellingMidFileLeavesNoPartialPhoto()
    {
        ThreePhotos(3_000_000);
        using var cancel = new CancellationTokenSource();
        int n = 0;
        var importer = new Importer { BeforeVerify = _ => { if (++n == 2) cancel.Cancel(); } };
        var result = importer.Run(_box.Plan(), [], _box.History(), null, cancel.Token);

        Assert.True(result.Cancelled);
        Assert.Single(result.Verified);
        Assert.Equal([@"2026-12-30\2026-12-30 001.CR3"], _box.PcFiles());
        Assert.Equal(3, CardScanner.Scan(_box.Card).Count);
    }

    [Fact]
    public void RemovingTheCardStopsCleanly()
    {
        ThreePhotos();
        var plan = _box.Plan();
        int n = 0;
        var importer = new Importer { BeforeVerify = _ => { if (++n == 1) Directory.Delete(_box.Card, true); } };
        var result = importer.Run(plan, [], _box.History());

        Assert.Single(result.Verified);
        Assert.Contains("card was removed", result.StoppedBecause);
        Assert.Equal([@"2026-12-30\2026-12-30 001.CR3"], _box.PcFiles());
    }

    [Fact]
    public void NeverOverwritesAFileThatAppearsDuringTheImport()
    {
        ThreePhotos();
        var plan = _box.Plan();
        _box.OnPc(@"2026-12-30\2026-12-30 001.CR3", [42]);
        var result = new Importer().Run(plan, [], _box.History());
        Assert.Single(result.Failed);
        Assert.Equal([42], File.ReadAllBytes(plan[0].Destination));
    }

    [Fact]
    public void DeleteSkipsProtectedChangedAndMissingCopies()
    {
        for (int i = 1; i <= 4; i++) _box.OnCard($"IMG_000{i}.CR3", Samples.Cr3($"2026:12:30 08:00:0{i}"));
        _box.OnCard("KEEP.TXT", [1]);
        var done = new Importer().Run(_box.Plan(), [], _box.History()).Verified;

        File.SetAttributes(done[0].Source.Path, FileAttributes.ReadOnly);                    // protected in camera
        File.WriteAllBytes(done[1].Source.Path, Samples.Cr3("2025:01:01 01:01:01"));         // another card, same name
        File.Delete(done[2].Destination);                                                    // copy is gone
        var result = Importer.DeleteFromCard(done);

        Assert.Equal((1, 1, 2), (result.Deleted, result.Protected, result.Failed.Count));
        Assert.Equal([true, true, true, false], done.Select(d => File.Exists(d.Source.Path)));
        Assert.True(File.Exists(Path.Combine(_box.Card, @"DCIM\100CANON\KEEP.TXT")));
    }
}

public class SmallPartsTests
{
    sealed class FakeClock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }

    [Fact]
    public void TimeLeftFollowsCurrentSpeed()
    {
        var clock = new FakeClock();
        var estimate = new TimeEstimator(1000, clock);
        Assert.Null(estimate.Update(0));
        for (int s = 1; s <= 10; s++) { clock.Ticks += TimeSpan.TicksPerSecond; estimate.Update(s * 10); }
        clock.Ticks += TimeSpan.TicksPerSecond;
        Assert.Equal(89, estimate.Update(110)!.Value.TotalSeconds, 3); // 10 per second, 890 to go
        clock.Ticks += TimeSpan.TicksPerSecond;
        Assert.Equal(TimeSpan.Zero, estimate.Update(1000));
    }

    [Theory]
    [InlineData(3, "a few seconds left"), InlineData(42, "about 45 s left"), InlineData(80, "about 1 min 20 s left")]
    [InlineData(120, "about 2 min left"), InlineData(660, "about 11 min left"), InlineData(3700, "about 1 h 1 min left")]
    public void TimeWording(int seconds, string expected) => Assert.Equal(expected, Wording.TimeLeft(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void ProgressWording() => Assert.Equal("23 transferred, 14 remaining, about 1 min 20 s left",
        Wording.Progress(new ImportProgress(23, 37, 0, 0, TimeSpan.FromSeconds(80))));

    [Theory, InlineData("E:\""), InlineData("E:\\"), InlineData("E:"), InlineData("\"E:\\\"")]
    public void AutoPlayDriveArgument(string argument) => Assert.Equal("E:\\", Program.NormalizeCard(argument));

    [Fact]
    public void SettingsPersistAndSurviveADamagedFile()
    {
        using var box = new Sandbox();
        new Settings { Destination = @"X:\pics", Rename = false, Subfolders = "a, b" }.Save(box.Data);
        var loaded = Settings.Load(box.Data);
        Assert.Equal((@"X:\pics", false, "a, b"), (loaded.Destination, loaded.Rename, loaded.Subfolders));
        File.WriteAllText(Path.Combine(box.Data, "settings.json"), "{ broken");
        Assert.True(Settings.Load(box.Data).Rename);
    }
}
