using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SDPhotoImport;

public sealed record ImportProgress(int Done, int Total, long BytesDone, long BytesTotal, TimeSpan? TimeLeft);

public sealed record FileProblem(string Name, string Reason);

public sealed class ImportResult
{
    /// <summary>Files copied and confirmed identical to the card. Only these may be deleted.</summary>
    public List<PlannedCopy> Verified { get; } = [];
    public List<FileProblem> Failed { get; } = [];
    public bool Cancelled { get; set; }
    /// <summary>Set when the import had to stop early, for example because the card was removed.</summary>
    public string? StoppedBecause { get; set; }
}

public sealed record DeleteResult(int Deleted, int Protected, List<FileProblem> Failed);

public sealed class Importer
{
    /// <summary>OneDrive ignores .tmp files, so it won't start uploading a half-finished copy.</summary>
    public const string TempSuffix = ".importing.tmp";

    const int BufferSize = 1024 * 1024;
    const FileOptions NoBuffering = (FileOptions)0x20000000; // FILE_FLAG_NO_BUFFERING

    const int ErrorWriteProtect = unchecked((int)0x80070013);
    const int ErrorDiskFull = unchecked((int)0x80070070);
    const int ErrorHandleDiskFull = unchecked((int)0x80070027);

    /// <summary>Test hook: runs on the temporary copy before it is checked.</summary>
    internal Action<string>? BeforeVerify { get; init; }

    /// <summary>Returns the free space on the destination drive, or null if Windows can't say (network paths).</summary>
    public static long? FreeSpace(string destination)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destination))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Returns the reason an import can't start, worded to follow "because", or null if it can.</summary>
    public static string? WhyNot(IEnumerable<MediaFile> files, string destination, Func<string, long?>? freeSpace = null)
    {
        if (!Directory.Exists(destination)) return "the save folder isn't available";
        long needed = files.Sum(f => f.Size) + 200L * 1024 * 1024; // leave a little room for everything else
        return (freeSpace ?? FreeSpace)(destination) is { } free && free < needed
            ? $"there isn't enough free space ({Wording.Size(needed)} needed, {Wording.Size(free)} free)"
            : null;
    }

    public ImportResult Run(IReadOnlyList<PlannedCopy> plan, IReadOnlyList<string> subfolders, ImportHistory history,
        IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        var result = new ImportResult();
        long totalBytes = plan.Sum(p => p.Source.Size), finishedBytes = 0;
        int finished = 0;
        var estimate = new TimeEstimator(totalBytes);
        var sinceReport = Stopwatch.StartNew();

        void Report(long bytes, bool always)
        {
            if (!always && sinceReport.ElapsedMilliseconds < 200) return;
            sinceReport.Restart();
            progress?.Report(new ImportProgress(finished, plan.Count, bytes, totalBytes, estimate.Update(bytes)));
        }

        Report(0, true);
        foreach (var item in plan)
        {
            try
            {
                cancel.ThrowIfCancellationRequested();
                Directory.CreateDirectory(item.Folder);
                foreach (var name in subfolders) Directory.CreateDirectory(Path.Combine(item.Folder, name));

                var hash = CopyVerified(item, bytes => Report(finishedBytes + bytes, false), cancel);
                result.Verified.Add(item);
                history.Add(item, hash);
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A verified file whose history entry couldn't be saved is still a good copy.
                if (result.Verified.LastOrDefault() != item) result.Failed.Add(new FileProblem(item.Source.Name, e.Message));
                if (StopReason(e, item) is { } reason)
                {
                    result.StoppedBecause = reason;
                    break;
                }
            }
            finished++;
            finishedBytes += item.Source.Size;
            Report(finishedBytes, true);
        }
        return result;
    }

    static string? StopReason(Exception e, PlannedCopy item)
    {
        if (e.HResult is ErrorDiskFull or ErrorHandleDiskFull) return "The destination drive is full.";
        if (!Directory.Exists(Path.GetDirectoryName(item.Source.Path))) return "The card was removed or stopped responding.";
        if (!Directory.Exists(Path.GetPathRoot(item.Folder))) return "The destination drive is no longer available.";
        return null;
    }

    /// <summary>Returns the file's SHA-256 fingerprint.</summary>
    string CopyVerified(PlannedCopy item, Action<long> onBytes, CancellationToken cancel)
    {
        var temp = item.Destination + TempSuffix;
        try
        {
            var cardHash = Copy(item.Source, temp, onBytes, cancel);
            BeforeVerify?.Invoke(temp);
            if (!cardHash.AsSpan().SequenceEqual(HashFromDisk(temp, cancel)))
                throw new IOException("The copy didn't match the original on the card.");

            File.SetLastWriteTimeUtc(temp, item.Source.ModifiedUtc);
            File.Move(temp, item.Destination, overwrite: false);
            return Convert.ToHexString(cardHash);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    static byte[] Copy(MediaFile source, string temp, Action<long> onBytes, CancellationToken cancel)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var from = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan);
        using var to = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 0);
        var buffer = new byte[BufferSize];
        long copied = 0;
        for (int read; (read = from.Read(buffer)) > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            to.Write(buffer, 0, read);
            hash.AppendData(buffer, 0, read);
            onBytes(copied += read);
        }
        if (copied != source.Size) throw new IOException("The file on the card changed or couldn't be read completely.");
        to.Flush(flushToDisk: true);
        return hash.GetHashAndReset();
    }

    /// <summary>Hashes a file, asking Windows to read it from the drive and not from memory.</summary>
    internal static byte[] HashFromDisk(string path, CancellationToken cancel)
    {
        try { return Hash(path, NoBuffering, cancel); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Hash(path, FileOptions.SequentialScan, cancel); // some network drives refuse unbuffered reads
        }
    }

    static unsafe byte[] Hash(string path, FileOptions options, CancellationToken cancel)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, options);
        void* memory = NativeMemory.AlignedAlloc(BufferSize, 4096); // unbuffered reads need aligned memory
        try
        {
            var buffer = new Span<byte>(memory, BufferSize);
            long length = RandomAccess.GetLength(handle);
            for (long offset = 0; offset < length;)
            {
                cancel.ThrowIfCancellationRequested();
                int read = RandomAccess.Read(handle, buffer, offset);
                if (read == 0) break;
                hash.AppendData(buffer[..read]);
                offset += read;
            }
            return hash.GetHashAndReset();
        }
        finally { NativeMemory.AlignedFree(memory); }
    }

    /// <summary>Deletes imported files from the card, skipping any that changed, are protected, or lost their copy.</summary>
    public static DeleteResult DeleteFromCard(IEnumerable<PlannedCopy> verified, IProgress<int>? progress = null)
    {
        int deleted = 0, locked = 0;
        var failed = new List<FileProblem>();
        foreach (var item in verified)
        {
            var name = item.Source.Name;
            try
            {
                var card = new FileInfo(item.Source.Path);
                var copy = new FileInfo(item.Destination);
                // Guards against a different card having been inserted since the import.
                if (!card.Exists || card.Length != item.Source.Size || card.LastWriteTimeUtc != item.Source.ModifiedUtc)
                    failed.Add(new FileProblem(name, "It's no longer the same file on the card."));
                else if (!copy.Exists || copy.Length != item.Source.Size)
                    failed.Add(new FileProblem(name, "The imported copy has been moved or changed."));
                else if (card.IsReadOnly) locked++; // protected in the camera
                else
                {
                    card.Delete();
                    deleted++;
                    progress?.Report(deleted);
                }
            }
            catch (IOException e) when (e.HResult == ErrorWriteProtect)
            {
                failed.Add(new FileProblem(name, "The card is locked. Slide its lock switch and try again."));
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add(new FileProblem(name, e.Message));
            }
        }
        return new DeleteResult(deleted, locked, failed);
    }
}

/// <summary>Estimates time left from the speed over the last several seconds.</summary>
public sealed class TimeEstimator(long totalBytes, TimeProvider? clock = null)
{
    static readonly TimeSpan Window = TimeSpan.FromSeconds(15), WarmUp = TimeSpan.FromSeconds(2);

    readonly TimeProvider _clock = clock ?? TimeProvider.System;
    readonly Queue<(long Time, long Bytes)> _samples = new();

    /// <summary>Returns null until there is enough data for a sensible guess.</summary>
    public TimeSpan? Update(long bytesDone)
    {
        long now = _clock.GetTimestamp();
        _samples.Enqueue((now, bytesDone));
        while (_samples.Count > 2 && _clock.GetElapsedTime(_samples.Peek().Time, now) > Window) _samples.Dequeue();

        var (startTime, startBytes) = _samples.Peek();
        var elapsed = _clock.GetElapsedTime(startTime, now);
        if (elapsed < WarmUp || bytesDone <= startBytes) return null;
        return elapsed * ((double)(totalBytes - bytesDone) / (bytesDone - startBytes));
    }
}
