using System.Diagnostics;
using JetBrains.Annotations;
using TorrentSharp.Wrap.Enums;

namespace TorrentSharp.Wrap.Tests;

/// <summary>
/// Creating .torrent files from temporary data, with no network. The results are checked with
/// <see cref="BencodedTorrent"/>, which recomputes the hashes itself.
/// </summary>
[TestSubject(typeof(TorrentCreator))]
[Collection(nameof(TorrentCreatorTests))]
public class TorrentCreatorTests : IDisposable
{
    private const int PieceLength = 32 * 1024;

    private readonly string _root = Directory.CreateTempSubdirectory("tsw-create-test-").FullName;

    public static TheoryData<TorrentVersion> Versions => new(TorrentVersion.Hybrid, TorrentVersion.V1, TorrentVersion.V2);

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Directory_IsSharedWithItsFilesUnderItsName(TorrentVersion version)
    {
        var (source, files) = SampleDirectory();

        var bytes = await Create(new CreateTorrentOptions { SourcePath = source, Version = version, PieceSize = PieceLength });

        AssertTorrent(bytes, version, "Раздача 🎬", files, path => Path.Combine(source, path));
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Name_ReplacesTheDirectoryName(TorrentVersion version)
    {
        var (source, files) = SampleDirectory();

        var bytes = await Create(new CreateTorrentOptions { SourcePath = source, Name = "Другое имя", Version = version, PieceSize = PieceLength });

        AssertTorrent(bytes, version, "Другое имя", files, path => Path.Combine(source, path));
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task SingleFile_IsSharedUnderItsName(TorrentVersion version)
    {
        var source = WriteFile("фильм.mkv", 100_000);

        var bytes = await Create(new CreateTorrentOptions { SourcePath = source, Version = version, PieceSize = PieceLength });

        AssertSingleFileTorrent(bytes, version, "фильм.mkv", source);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Name_ReplacesTheFileName_OfASingleFile(TorrentVersion version)
    {
        var source = WriteFile("original.mkv", 100_000);

        var bytes = await Create(new CreateTorrentOptions { SourcePath = source, Name = "renamed.mkv", Version = version, PieceSize = PieceLength });

        AssertSingleFileTorrent(bytes, version, "renamed.mkv", source);
    }

    [Theory]
    [InlineData(TorrentVersion.Hybrid)]
    [InlineData(TorrentVersion.V1)]
    public async Task DirectoryWithOneFile_StaysADirectory(TorrentVersion version)
    {
        var file = WriteFile("wrapper/inner.bin", 50_000);

        var torrent = new TorrentInfo(await Create(new CreateTorrentOptions { SourcePath = Path.GetDirectoryName(file)!, Version = version }));

        Assert.Equal("wrapper", torrent.Metadata.Name);
        Assert.Equal(Path.Combine("wrapper", "inner.bin"), Assert.Single(torrent.Files, f => !f.IsPadFile).Path);
    }

    // A limitation of the v2 format, pinned here so that a change in it doesn't go unnoticed.
    [Fact]
    public async Task DirectoryWithOneFile_IsReadAsThatFile_InAV2OnlyTorrent()
    {
        var file = WriteFile("wrapper/inner.bin", 50_000);

        var torrent = new TorrentInfo(await Create(new CreateTorrentOptions { SourcePath = Path.GetDirectoryName(file)!, Version = TorrentVersion.V2 }));

        Assert.Equal("inner.bin", torrent.Metadata.Name);
    }

    [Fact]
    public async Task Options_AreWrittenToTheTorrent()
    {
        var source = WriteFile("data.bin", 200_000);

        var bytes = await Create(new CreateTorrentOptions
        {
            SourcePath = source,
            PieceSize = 64 * 1024,
            IsPrivate = true,
            Comment = "Комментарий",
            Creator = "tsw tests",
            Trackers =
            [
                new CreateTorrentTracker("udp://backup-1.example.test:1337/announce", 1),
                new CreateTorrentTracker("http://main.example.test/announce"),
                new CreateTorrentTracker("udp://backup-2.example.test:1337/announce", 1),
                new CreateTorrentTracker("http://last.example.test/announce", 7),
            ],
        });

        var torrent = new BencodedTorrent(bytes);
        Assert.Equal(64 * 1024, torrent.PieceLength);
        Assert.Equal(1L, torrent.Info["private"]);
        Assert.Equal("Комментарий", BencodedTorrent.Text(torrent.Root["comment"]));
        Assert.Equal("tsw tests", BencodedTorrent.Text(torrent.Root["created by"]));
        Assert.Equal("http://main.example.test/announce", BencodedTorrent.Text(torrent.Root["announce"]));

        // the order within a tier isn't promised
        var tiers = ((List<object>)torrent.Root["announce-list"])
            .Select(tier => string.Join(' ', ((List<object>)tier).Select(BencodedTorrent.Text).Order()));
        Assert.Equal(
            [
                "http://main.example.test/announce",
                "udp://backup-1.example.test:1337/announce udp://backup-2.example.test:1337/announce",
                "http://last.example.test/announce",
            ],
            tiers);

        var metadata = new TorrentInfo(bytes).Metadata;
        Assert.Equal("Комментарий", metadata.Comment);
        Assert.Equal("tsw tests", metadata.Creator);
    }

    [Fact]
    public async Task Defaults_MakeAPublicHybridTorrent_WithNothingExtra()
    {
        var bytes = await Create(new CreateTorrentOptions { SourcePath = WriteFile("data.bin", 100_000) });

        var torrent = new BencodedTorrent(bytes);
        Assert.True(torrent.HasV1);
        Assert.True(torrent.HasV2);
        Assert.False(torrent.Info.ContainsKey("private"));
        Assert.False(torrent.Root.ContainsKey("announce"));
        Assert.False(torrent.Root.ContainsKey("announce-list"));
        Assert.False(torrent.Root.ContainsKey("comment"));
        Assert.False(torrent.Root.ContainsKey("created by"));
    }

    [Fact]
    public async Task Progress_RisesOncePerPieceUpToOne()
    {
        var source = WriteFile("data.bin", 10 * PieceLength + 1);
        var reported = new List<double>();

        await TorrentCreator.CreateAsync(new CreateTorrentOptions { SourcePath = source, PieceSize = PieceLength }, new Inline(reported.Add));

        Assert.Equal(Enumerable.Range(1, 11).Select(piece => piece / 11.0), reported);
    }

    [Fact]
    public async Task Cancelled_BeforeTheStart()
    {
        var options = new CreateTorrentOptions { SourcePath = WriteFile("data.bin", 100_000) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TorrentCreator.CreateAsync(options, null, new CancellationToken(true)));
    }

    [Fact]
    public async Task Cancelled_WhileHashing_ThenWorksAgain()
    {
        var source = WriteFile("data.bin", 200 * PieceLength);
        var options = new CreateTorrentOptions { SourcePath = source, PieceSize = PieceLength };

        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var cancellation = new CancellationTokenSource();
            var calls = 0;

            var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TorrentCreator.CreateAsync(
                options,
                new Inline(_ =>
                {
                    if (++calls == 3)
                    {
                        cancellation.Cancel();
                    }
                }),
                cancellation.Token));

            Assert.Equal(cancellation.Token, exception.CancellationToken);
            Assert.Equal(3, calls);
        }

        AssertSingleFileTorrent(await Create(options), TorrentVersion.Hybrid, "data.bin", source);
    }

    // Cancelling reports itself the same way whether or not hashing really stopped, so the only evidence is
    // the time it takes. The file is sparse - 4 GiB to hash, nothing on disk - and long enough to hash that
    // the margin doesn't depend on the machine.
    [UnixOnlyFact]
    public async Task Cancelled_WhileHashing_DoesNotReadTheRest()
    {
        var options = new CreateTorrentOptions { SourcePath = SparseFile("huge.bin", 4L << 30) };

        var full = Stopwatch.StartNew();
        await TorrentCreator.CreateAsync(options);
        full.Stop();

        using var cancellation = new CancellationTokenSource();
        var cancelled = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TorrentCreator.CreateAsync(options, new Inline(_ => cancellation.Cancel()), cancellation.Token));
        cancelled.Stop();

        Assert.True(cancelled.Elapsed < full.Elapsed / 2, $"cancelled after {cancelled.Elapsed}, a full run takes {full.Elapsed}");
    }

    [Fact]
    public async Task ExceptionFromTheProgressHandler_ReachesTheCaller()
    {
        var options = new CreateTorrentOptions { SourcePath = WriteFile("data.bin", 100_000) };

        var exception = await Assert.ThrowsAsync<FormatException>(
            () => TorrentCreator.CreateAsync(options, new Inline(_ => throw new FormatException("from the handler"))));

        Assert.Equal("from the handler", exception.Message);
    }

    [Fact]
    public async Task EmptyDirectory_Fails()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Create(new CreateTorrentOptions { SourcePath = _root }));

        Assert.Contains("no data", exception.Message);
    }

    [Fact]
    public async Task DirectoryOfEmptyFiles_Fails()
    {
        WriteFile("empty.bin", 0);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(new CreateTorrentOptions { SourcePath = _root }));
    }

    [Fact]
    public async Task MissingSource_Fails()
    {
        var options = new CreateTorrentOptions { SourcePath = Path.Combine(_root, "nothing-here") };

        await Assert.ThrowsAsync<FileNotFoundException>(() => Create(options));
    }

    [UnixOnlyFact]
    public async Task UnreadableFile_Fails()
    {
        WriteFile("source/a.bin", 100_000);
        var locked = WriteFile("source/b.bin", 100_000);

        if (!OperatingSystem.IsWindows()) // for the analyzer: the attribute already skips Windows
        {
            File.SetUnixFileMode(locked, UnixFileMode.None);
        }

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Create(new CreateTorrentOptions { SourcePath = Path.Combine(_root, "source") }));

        Assert.Contains("failed to read", exception.Message);
    }

    [UnixOnlyFact]
    public async Task FileRemovedWhileHashing_Fails()
    {
        // hashed in name order, so b is still unopened when the first piece of a is done
        SparseFile("source/a.bin", 64 << 20);
        var removed = WriteFile("source/b.bin", 100_000);
        var options = new CreateTorrentOptions { SourcePath = Path.Combine(_root, "source") };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => TorrentCreator.CreateAsync(options, new Inline(_ => File.Delete(removed))));

        Assert.Contains("failed to read", exception.Message);
    }

    [UnixOnlyFact]
    public async Task FileTruncatedWhileHashing_Fails()
    {
        var source = SparseFile("data.bin", 64 << 20);
        var truncated = false;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => TorrentCreator.CreateAsync(
            new CreateTorrentOptions { SourcePath = source },
            new Inline(_ =>
            {
                if (!truncated)
                {
                    truncated = true;
                    using var stream = File.OpenWrite(source);
                    stream.SetLength(1000);
                }
            })));

        Assert.Contains("failed to read", exception.Message);
    }

    [Theory]
    [InlineData(8 * 1024)]
    [InlineData(48 * 1024)]
    [InlineData(100_000)]
    [InlineData(256 * 1024 * 1024)]
    [InlineData(-1)]
    public async Task InvalidPieceSize_IsRejected(int pieceSize)
    {
        var options = new CreateTorrentOptions { SourcePath = WriteFile("data.bin", 100), PieceSize = pieceSize };

        await Assert.ThrowsAsync<ArgumentException>(() => Create(options));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public async Task InvalidName_IsRejected(string name)
    {
        var options = new CreateTorrentOptions { SourcePath = WriteFile("data.bin", 100), Name = name };

        await Assert.ThrowsAsync<ArgumentException>(() => Create(options));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("udp://tracker.example.test:1337", -1)]
    [InlineData("udp://tracker.example.test:1337", 256)]
    public async Task InvalidTracker_IsRejected(string url, int tier)
    {
        var options = new CreateTorrentOptions { SourcePath = WriteFile("data.bin", 100), Trackers = [new CreateTorrentTracker(url, tier)] };

        await Assert.ThrowsAsync<ArgumentException>(() => Create(options));
    }

    private static Task<byte[]> Create(CreateTorrentOptions options) => TorrentCreator.CreateAsync(options);

    // nested directories, non-ASCII names, an empty file, and sizes both below and above a piece
    private (string Source, Dictionary<string, long> Files) SampleDirectory()
    {
        var files = new Dictionary<string, long>
        {
            ["a.bin"] = 5 * PieceLength + 123,
            ["empty.bin"] = 0,
            ["sub/b with space.bin"] = 5,
            ["sub/глубже/ё-файл.bin"] = PieceLength + 1,
        };

        foreach (var (path, length) in files)
        {
            WriteFile("Раздача 🎬/" + path, (int)length);
        }

        return (Path.Combine(_root, "Раздача 🎬"), files);
    }

    private string WriteFile(string relativePath, int length)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var content = new byte[length];
        new Random(relativePath.Length + length).NextBytes(content);
        File.WriteAllBytes(path, content);

        return path;
    }

    private string SparseFile(string relativePath, long length)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var stream = File.Create(path);
        stream.SetLength(length);

        return path;
    }

    private static void AssertTorrent(byte[] bytes, TorrentVersion version, string name, Dictionary<string, long> files, Func<string, string> locate)
    {
        var torrent = new BencodedTorrent(bytes);
        Assert.Equal(name, torrent.Name);
        Assert.Equal(PieceLength, torrent.PieceLength);
        var expected = files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => (f.Key, f.Value)).ToList();

        AssertVersion(bytes, torrent, version);

        if (torrent.HasV1)
        {
            var entries = torrent.V1Files();
            Assert.Equal(expected, entries.Where(f => !f.IsPad).OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => (f.Path, f.Length)));
            torrent.AssertV1Hashes(locate);

            if (version == TorrentVersion.Hybrid)
            {
                // BEP 52: in a hybrid every file starts on a piece boundary
                var offset = 0L;

                foreach (var entry in entries)
                {
                    Assert.True(entry.IsPad || entry.Length == 0 || offset % PieceLength == 0, $"{entry.Path} starts at {offset}");
                    offset += entry.Length;
                }
            }
        }

        if (torrent.HasV2)
        {
            Assert.Equal(expected, torrent.V2Files().OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => (f.Key, f.Value.Length)));
            torrent.AssertV2Hashes(locate);
        }

        // and libtorrent reads the same thing back
        var parsed = new TorrentInfo(bytes);
        Assert.Equal(name, parsed.Metadata.Name);
        Assert.Equal(
            expected.Select(f => (Path.Combine(name, f.Key.Replace('/', Path.DirectorySeparatorChar)), f.Value)),
            parsed.Files.Where(f => !f.IsPadFile).OrderBy(f => f.Path.Replace('\\', '/'), StringComparer.Ordinal).Select(f => (f.Path, f.FileSize)));
    }

    private static void AssertSingleFileTorrent(byte[] bytes, TorrentVersion version, string name, string source)
    {
        var length = new FileInfo(source).Length;
        var torrent = new BencodedTorrent(bytes);
        Assert.Equal(name, torrent.Name);

        AssertVersion(bytes, torrent, version);

        if (torrent.HasV1)
        {
            Assert.False(torrent.Info.ContainsKey("files"));
            Assert.Equal(length, torrent.Info["length"]);
            torrent.AssertV1Hashes(_ => source);
        }

        if (torrent.HasV2)
        {
            // the file tree of a single-file torrent is keyed by the torrent's name
            var (path, file) = Assert.Single(torrent.V2Files());
            Assert.Equal(name, path);
            Assert.Equal(length, file.Length);
            torrent.AssertV2Hashes(_ => source);
        }

        var parsed = new TorrentInfo(bytes);
        Assert.Equal(name, parsed.Metadata.Name);
        // read back from a v2-only torrent it comes with a trailing pad file
        Assert.Equal((name, length), parsed.Files.Where(f => !f.IsPadFile).Select(f => (f.Path, f.FileSize)).Single());
    }

    private static void AssertVersion(byte[] bytes, BencodedTorrent torrent, TorrentVersion version)
    {
        Assert.Equal(version != TorrentVersion.V2, torrent.HasV1);
        Assert.Equal(version != TorrentVersion.V1, torrent.HasV2);

        var metadata = new TorrentInfo(bytes).Metadata;
        Assert.Equal(torrent.HasV1 ? torrent.InfoHashV1 : null, metadata.InfoHash);
        Assert.Equal(torrent.HasV2 ? torrent.InfoHashV2 : null, metadata.InfoHashV2);
    }

    // Progress<T> posts its reports elsewhere; these tests need them in place, on the hashing thread
    private sealed class Inline(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

/// <summary>Keeps the timing check from competing with other tests for the machine.</summary>
[CollectionDefinition(nameof(TorrentCreatorTests), DisableParallelization = true)]
public sealed class TorrentCreatorTestCollection;
