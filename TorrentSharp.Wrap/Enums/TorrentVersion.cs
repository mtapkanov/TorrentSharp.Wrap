namespace TorrentSharp.Wrap.Enums;

/// <summary>
/// Which BitTorrent metadata a created torrent carries.
/// </summary>
public enum TorrentVersion
{
    /// <summary>Both v1 and v2 (BEP 52), usable by every client. Files are padded to piece boundaries.</summary>
    Hybrid = 0,

    /// <summary>v1 only.</summary>
    V1 = 1,

    /// <summary>
    /// v2 only: clients without BEP 52 support can't use it. The format can't express a directory holding a
    /// single file: downloaders get just the file, under its own name.
    /// </summary>
    V2 = 2,
}
