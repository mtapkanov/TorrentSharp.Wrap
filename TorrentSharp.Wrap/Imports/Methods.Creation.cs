using System.Runtime.InteropServices;

namespace TorrentSharp.Wrap.Imports;

internal static partial class Methods
{
    /// <summary><see cref="CreateTorrentFromPath"/> succeeded.</summary>
    public const int CreateTorrentOk = 0;

    /// <summary><see cref="CreateTorrentFromPath"/> was stopped through its cancel flag.</summary>
    public const int CreateTorrentCancelled = 1;

    /// <summary>
    /// Callback signature for the progress of <see cref="CreateTorrentFromPath"/>.
    /// </summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void CreateTorrentProgressCallback(int done, int total);

    /// <summary>
    /// Hashes a file or directory into .torrent file bytes, blocking until done.
    /// </summary>
    /// <param name="rootPath">Absolute path of the file or directory, without a trailing separator</param>
    /// <param name="name">Name of the torrent, or <c>null</c> to keep the file's/directory's own</param>
    /// <param name="version"><see cref="Enums.TorrentVersion"/> as its raw value</param>
    /// <param name="pieceSize">Piece size in bytes, <c>0</c> for automatic</param>
    /// <param name="isPrivate">Whether to set the private flag</param>
    /// <param name="comment">Comment, or <c>null</c></param>
    /// <param name="creator">Creating program, or <c>null</c></param>
    /// <param name="trackerUrls">Tracker URLs</param>
    /// <param name="trackerTiers">Tier of each tracker, parallel to <paramref name="trackerUrls"/></param>
    /// <param name="trackerCount">Number of trackers</param>
    /// <param name="progress">Called on the calling thread after each hashed piece</param>
    /// <param name="cancelFlag">Hashing stops once this reads non-zero</param>
    /// <param name="data">Receives the .torrent file, released with <see cref="FreeTorrentBytes"/></param>
    /// <param name="size">Receives the size of <paramref name="data"/></param>
    /// <param name="error">Receives a UTF-8 error message, released with <see cref="FreeTorrentBytes"/></param>
    /// <returns><see cref="CreateTorrentOk"/>, <see cref="CreateTorrentCancelled"/>, or another value on failure</returns>
    [LibraryImport(LibraryName, EntryPoint = "create_torrent_from_path", StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int CreateTorrentFromPath(
        string rootPath,
        string? name,
        int version,
        int pieceSize,
        [MarshalAs(UnmanagedType.I1)] bool isPrivate,
        string? comment,
        string? creator,
        string[] trackerUrls,
        int[] trackerTiers,
        int trackerCount,
        CreateTorrentProgressCallback? progress,
        int* cancelFlag,
        out IntPtr data,
        out long size,
        out IntPtr error);
}
