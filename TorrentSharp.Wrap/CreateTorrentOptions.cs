using TorrentSharp.Wrap.Enums;

namespace TorrentSharp.Wrap;

/// <summary>
/// A tracker to put in a created torrent.
/// </summary>
/// <param name="Url">Announce URL</param>
/// <param name="Tier">Fallback priority, 0-255: tier 0 is tried first. The .torrent format keeps only the
/// order and grouping of tiers, so gaps between the numbers are lost.</param>
public record CreateTorrentTracker(string Url, int Tier = 0);

/// <summary>
/// What <see cref="TorrentCreator.CreateAsync"/> should create.
/// </summary>
public record CreateTorrentOptions
{
    /// <summary>
    /// The file or directory to share. A directory is added with everything in it, hidden files included.
    /// </summary>
    public required string SourcePath { get; init; }

    /// <summary>
    /// Name of the torrent: the directory (or, for a single file, the file) downloaders get.
    /// <c>null</c> keeps the name of <see cref="SourcePath"/>.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>Which metadata versions to generate.</summary>
    public TorrentVersion Version { get; init; } = TorrentVersion.Hybrid;

    /// <summary>
    /// Piece size in bytes: <c>0</c> picks one from the total size, otherwise a power of two from 16 KiB
    /// to 128 MiB.
    /// </summary>
    public int PieceSize { get; init; }

    /// <summary>Whether peers may only come from the trackers (no DHT, PEX or local discovery).</summary>
    public bool IsPrivate { get; init; }

    /// <summary>Free-form comment.</summary>
    public string? Comment { get; init; }

    /// <summary>Name of the program creating the torrent.</summary>
    public string? Creator { get; init; }

    /// <summary>Trackers to announce to.</summary>
    public IReadOnlyList<CreateTorrentTracker> Trackers { get; init; } = [];
}
