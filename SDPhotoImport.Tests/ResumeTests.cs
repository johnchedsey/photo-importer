namespace SDPhotoImport.Tests;

public class ResumeTests : IDisposable
{
    readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    sealed class Crash : Exception;

    /// <summary>Runs an import that breaks off while the given file (counting from 1) is being copied.</summary>
    ImportResult? Interrupt(int atFile, Action<string>? how = null, CancellationToken cancel = default)
    {
        int n = 0;
        var plan = _box.Plan();
        var importer = new Importer { BeforeVerify = temp => { if (++n == atFile) (how ?? (_ => throw new Crash()))(temp); } };
        try { return ImportSession.Track(_box.Data, plan, _box.Pc, true, null, () => importer.Run(plan, [], _box.History(), null, cancel)); }
        catch (Crash) { return null; }
    }

    /// <summary>What the app does when the card comes back.</summary>
    (List<MediaFile> ToResume, ImportSession Session) Reinsert(string? card = null)
    {
        var session = ImportSession.Load(_box.Data)!;
        session.RemoveLeftovers();
        var fresh = ImportPlanner.SplitNew(CardScanner.Scan(card ?? _box.Card), _box.Pc, _box.History()).New;
        return (session.FilesOn(fresh), session);
    }

    ImportResult Resume(List<MediaFile> files, ImportSession session)
    {
        var history = _box.History();
        var plan = ImportPlanner.Plan(files, _box.Pc, true, history, session.Names());
        return ImportSession.Track(_box.Data, plan, _box.Pc, true, session, () => new Importer().Run(plan, [], history));
    }

    void Photos(int count)
    {
        for (int i = 1; i <= count; i++) _box.OnCard($"IMG_000{i}.CR3", Samples.Cr3($"2026:12:30 08:00:0{i}"));
    }

    static string[] Expected(int count) => [.. Enumerable.Range(1, count).Select(i => $@"2026-12-30\2026-12-30 00{i}.CR3")];

    [Fact]
    public void AfterACrashTheRestIsCopiedWithNoGapsOrDuplicates()
    {
        Photos(5);
        Interrupt(atFile: 3);
        _box.OnPc(@"2026-12-30\2026-12-30 003.CR3.importing.tmp"); // what a power failure leaves behind
        var mine = _box.OnPc(@"2026-12-30\my own.tmp");

        var (files, session) = Reinsert();
        Assert.True(session.AutoResume);
        Assert.Equal(["IMG_0003.CR3", "IMG_0004.CR3", "IMG_0005.CR3"], files.Select(f => f.Name));
        Assert.True(File.Exists(mine));
        File.Delete(mine);

        Assert.Equal(3, Resume(files, session).Verified.Count);
        Assert.Equal(Expected(5), _box.PcFiles());
        Assert.Null(ImportSession.Load(_box.Data)); // nothing left to resume
        Assert.All(CardChecker.Check(CardScanner.Scan(_box.Card), _box.Pc, _box.History()), c => Assert.Equal(CheckStatus.Match, c.Status));
    }

    [Fact]
    public void ACopyFinishedJustBeforeTheCrashIsNotRepeated()
    {
        Photos(3);
        Interrupt(atFile: 3);
        // The second copy got its final name, but the crash came before it was written to the history.
        var history = Path.Combine(_box.Data, "history.txt");
        File.WriteAllLines(history, File.ReadAllLines(history).Take(2));
        var (files, session) = Reinsert();
        Assert.Equal("IMG_0003.CR3", Assert.Single(files).Name);
        Resume(files, session);
        Assert.Equal(Expected(3), _box.PcFiles());
    }

    [Fact]
    public void RawAndJpegKeepTheirSharedNumberAndNewPhotosComeAfter()
    {
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 08:00:01"));
        _box.OnCard("IMG_0001.JPG", Samples.Jpeg("2026:12:30 08:00:01"));
        _box.OnCard("IMG_0002.CR3", Samples.Cr3("2026:12:30 08:00:02"));
        Interrupt(atFile: 2); // between the CR3 and its JPG
        _box.OnCard("IMG_0003.CR3", Samples.Cr3("2026:12:30 07:00:00"));

        var (files, session) = Reinsert();
        Assert.Equal(["IMG_0001.JPG", "IMG_0002.CR3"], files.Select(f => f.Name).Order()); // not the photo added later
        Resume(files, session);
        var history = _box.History();
        var late = ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, history).New;
        new Importer().Run(ImportPlanner.Plan(late, _box.Pc, true, history), [], history);
        Assert.Equal([@"2026-12-30\2026-12-30 001.CR3", @"2026-12-30\2026-12-30 001.JPG", @"2026-12-30\2026-12-30 002.CR3", @"2026-12-30\2026-12-30 003.CR3"], _box.PcFiles());
    }

    [Fact]
    public void CardPulledOutThenBackUnderAnotherDriveLetter()
    {
        Photos(4);
        var elsewhere = Path.Combine(_box.Root, "other-letter");
        var result = Interrupt(atFile: 2, how: _ => Directory.Move(_box.Card, elsewhere));
        Assert.NotNull(result!.StoppedBecause);

        var (files, session) = Reinsert(elsewhere);
        Assert.True(session.AutoResume);
        Assert.Equal(2, files.Count);
        Resume(files, session);
        Assert.Equal(Expected(4), _box.PcFiles());
    }

    [Fact]
    public void InterruptedTwiceStillCountsEverything()
    {
        Photos(5);
        Interrupt(atFile: 2);
        var (files, session) = Reinsert();
        var history = _box.History();
        var plan = ImportPlanner.Plan(files, _box.Pc, true, history, session.Names());
        int n = 0;
        var importer = new Importer { BeforeVerify = _ => { if (++n == 2) throw new Crash(); } };
        Assert.Throws<Crash>(() => ImportSession.Track(_box.Data, plan, _box.Pc, true, session, () => importer.Run(plan, [], history)));

        (files, session) = Reinsert();
        Assert.Equal((3, 5), (files.Count, session.FilesOn(CardScanner.Scan(_box.Card)).Count));
        Resume(files, session);
        Assert.Equal(Expected(5), _box.PcFiles());
    }

    [Fact]
    public void ADeliberateCancelDoesNotResumeByItselfButKeepsNames()
    {
        Photos(3);
        using var cancel = new CancellationTokenSource();
        Assert.True(Interrupt(atFile: 2, how: _ => cancel.Cancel(), cancel.Token)!.Cancelled);
        var (files, session) = Reinsert();
        Assert.False(session.AutoResume);
        Assert.Equal("2026-12-30 002.CR3", session.Names()[files[0].Key]);
    }

    [Fact]
    public void ADifferentCardHasNothingToResume()
    {
        Photos(3);
        Interrupt(atFile: 2);
        var other = Path.Combine(_box.Root, "other");
        Directory.CreateDirectory(Path.Combine(other, "DCIM"));
        File.WriteAllBytes(Path.Combine(other, "DCIM", "IMG_0002.CR3"), Samples.Cr3("2026:12:30 11:11:11"));
        Assert.Empty(Reinsert(other).ToResume);
        Assert.NotNull(ImportSession.Load(_box.Data)); // still waiting for the first card
    }

    [Fact]
    public void AnUnreadableFileIsReportedAndNotRetriedForever()
    {
        Photos(3);
        var result = Interrupt(atFile: 2, how: _ => throw new IOException("bad sector"));
        Assert.Single(result!.Failed);
        Assert.Equal(2, result.Verified.Count);
        Assert.Null(ImportSession.Load(_box.Data));
    }

    [Fact]
    public void DoesNotFitOnceTheFolderOrNamingChanges()
    {
        Photos(2);
        Interrupt(atFile: 1);
        var session = ImportSession.Load(_box.Data)!;
        Assert.True(session.Fits(new Settings { Destination = _box.Pc }));
        Assert.False(session.Fits(new Settings { Destination = _box.Root }));
        Assert.False(session.Fits(new Settings { Destination = _box.Pc, Rename = false }));
    }

    [Fact]
    public void WaitsIfTheFolderIsMissingOrTheDriveIsFull()
    {
        Photos(2);
        Interrupt(atFile: 1);
        var files = Reinsert().ToResume;
        Assert.Null(Importer.WhyNot(files, _box.Pc, _ => 300L << 20));
        Assert.Null(Importer.WhyNot(files, _box.Pc, _ => null)); // unknown, as on some network drives
        Assert.Contains("free space", Importer.WhyNot(files, _box.Pc, _ => 100L << 20));
        Assert.Contains("isn't available", Importer.WhyNot(files, Path.Combine(_box.Root, "unplugged")));
    }

    [Fact]
    public void ADamagedListIsIgnored()
    {
        Directory.CreateDirectory(_box.Data);
        File.WriteAllText(Path.Combine(_box.Data, "session.json"), "{ \"Destination\": ");
        Assert.Null(ImportSession.Load(_box.Data));
    }

    [Fact]
    public void APromisedNameThatIsNowTakenIsNotOverwritten()
    {
        Photos(2);
        Interrupt(atFile: 2);
        var mine = _box.OnPc(@"2026-12-30\2026-12-30 002.CR3", [42]);
        var (files, session) = Reinsert();
        Assert.Equal("2026-12-30 003.CR3", Assert.Single(Resume(files, session).Verified).Name);
        Assert.Equal([42], File.ReadAllBytes(mine));
    }
}
