namespace SDPhotoImport.Tests;

public class CaptureDateTests
{
    const string When = "2026:12:30 14:23:05";
    static DateTime? Read(byte[] data) => CaptureDate.Read(new MemoryStream(data));

    [Fact] public void Cr3() => Assert.Equal(Samples.Date(When), Read(Samples.Cr3(When)));
    [Fact] public void Cr3WithFractions() => Assert.Equal(Samples.Date(When + ".47"), Read(Samples.Cr3(When, subSec: "47")));
    [Fact] public void Jpeg() => Assert.Equal(Samples.Date(When), Read(Samples.Jpeg(When)));
    [Theory, InlineData(true), InlineData(false)]
    public void TiffRaw(bool little) => Assert.Equal(Samples.Date(When), Read(Samples.Tiff(When, little: little)));

    [Fact] public void BlankCameraClockIsNotADate() => Assert.Null(Read(Samples.Cr3("0000:00:00 00:00:00")));
    [Fact] public void OtherFiles() => Assert.Null(Read("just some text here"u8.ToArray()));
    [Fact] public void EmptyFile() => Assert.Null(Read([]));

    [Fact]
    public void DamagedFilesNeverThrow()
    {
        foreach (var good in new[] { Samples.Cr3(When), Samples.Jpeg(When), Samples.Tiff(When) })
        {
            for (int n = 0; n < good.Length; n++) Read(good[..n]);
            var random = new Random(1);
            for (int i = 0; i < 3000; i++)
            {
                var bad = (byte[])good.Clone();
                for (int k = 0; k < 4; k++) bad[random.Next(bad.Length)] = (byte)random.Next(256);
                Read(bad);
            }
        }
    }
}

public class PlannerTests : IDisposable
{
    readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    string[] Names(bool rename = true) => [.. _box.Plan(rename).Select(p => Path.GetRelativePath(_box.Pc, p.Destination))];

    [Fact]
    public void EachDayGetsItsOwnFolderAndNumbers()
    {
        _box.OnCard("IMG_0003.CR3", Samples.Cr3("2026:12:31 00:00:01"));
        _box.OnCard("IMG_0002.CR3", Samples.Cr3("2026:12:30 23:59:59"));
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 08:00:00"));
        Assert.Equal([@"2026-12-30\2026-12-30 001.CR3", @"2026-12-30\2026-12-30 002.CR3", @"2026-12-31\2026-12-31 001.CR3"], Names());
    }

    [Fact]
    public void OrderFollowsTimeTakenEvenWhenCameraNumbersWrap()
    {
        _box.OnCard("IMG_9999.CR3", Samples.Cr3("2026:12:30 10:00:00", subSec: "10"));
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 10:00:00", subSec: "20"), "101CANON");
        Assert.Equal(["IMG_9999.CR3", "IMG_0001.CR3"], _box.Plan().Select(p => p.Source.Name));
    }

    [Fact]
    public void NumberingContinuesAfterHighestIncludingSubfolders()
    {
        _box.OnPc(@"2026-12-30\2026-12-30 007.CR3");
        _box.OnPc(@"2026-12-30\jpg\2026-12-30 011.jpg");
        _box.OnPc(@"2026-12-30\unrelated 500.jpg");
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 08:00:00"));
        Assert.Equal([@"2026-12-30\2026-12-30 012.CR3"], Names());
    }

    [Fact]
    public void RawAndJpegOfOneShotShareANumber()
    {
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 08:00:00"));
        _box.OnCard("IMG_0001.JPG", Samples.Jpeg("2026:12:30 08:00:00"));
        _box.OnCard("IMG_0002.CR3", Samples.Cr3("2026:12:30 08:00:01"));
        Assert.Equal([@"2026-12-30\2026-12-30 001.CR3", @"2026-12-30\2026-12-30 001.JPG", @"2026-12-30\2026-12-30 002.CR3"], Names());
    }

    [Fact]
    public void WithoutRenamingClashesGetASuffix()
    {
        _box.OnPc(@"2026-12-30\IMG_0001.CR3");
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 08:00:00"));
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 09:00:00"), "101CANON");
        Assert.Equal([@"2026-12-30\IMG_0001 (2).CR3", @"2026-12-30\IMG_0001 (3).CR3"], Names(rename: false));
    }

    [Fact]
    public void VideosUseFileTimeAndOtherFilesAreIgnored()
    {
        File.SetLastWriteTime(_box.OnCard("MVI_0001.MP4", [1, 2, 3]), new DateTime(2026, 12, 29, 12, 0, 0));
        _box.OnCard("NOTES.TXT", [1]);
        _box.OnCard("._IMG_0001.CR3", [1]);
        var file = Assert.Single(CardScanner.Scan(_box.Card));
        Assert.True(file is { DateFromFile: true, Kind: MediaKind.Video });
        Assert.Equal([@"2026-12-29\2026-12-29 001.MP4"], Names());
    }

    [Fact]
    public void PhotosBridgeAlreadyImportedAreNotOffered()
    {
        var a = Samples.Cr3("2026:12:30 08:00:00");
        _box.OnCard("IMG_0001.CR3", a);
        _box.OnCard("IMG_0002.CR3", Samples.Cr3("2026:12:30 09:00:00")); // same size, different time
        _box.OnPc(@"2026-12-30\2026-12-30 001.CR3", a);
        var (fresh, imported) = ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, _box.History());
        Assert.Equal("IMG_0002.CR3", Assert.Single(fresh).Name);
        Assert.Equal("IMG_0001.CR3", Assert.Single(imported).Name);
    }

    [Fact]
    public void OneCopyOnThePcOnlyAccountsForOneFileOnTheCard()
    {
        var same = Samples.Cr3("2026:12:30 08:00:00");
        _box.OnCard("IMG_0001.CR3", same);
        _box.OnCard("IMG_0002.CR3", same);
        _box.OnPc(@"2026-12-30\2026-12-30 001.CR3", same);
        Assert.Single(ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, _box.History()).New);
    }

    [Fact]
    public void OnlineOnlyFilesMatchBySizeWithoutBeingOpened()
    {
        var path = _box.OnPc(@"2026-12-30\2026-12-30 001.CR3", Samples.Cr3("2026:12:30 08:00:00"));
        File.SetAttributes(path, FileAttributes.Offline);
        _box.OnCard("IMG_0001.CR3", Samples.Cr3("2026:12:30 08:00:00"));
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); // opening it would fail
        Assert.Empty(ImportPlanner.SplitNew(CardScanner.Scan(_box.Card), _box.Pc, _box.History()).New);
    }

    [Fact]
    public void SubfolderNames()
    {
        Assert.Equal(["jpg", "other edits"], ImportPlanner.ParseSubfolders(" jpg, other edits,, JPG "));
        Assert.Empty(ImportPlanner.ParseSubfolders(""));
        foreach (var bad in new[] { "a/b", @"a\b", "..", "what?" })
            Assert.Throws<FormatException>(() => ImportPlanner.ParseSubfolders(bad));
    }
}
