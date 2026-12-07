using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using TorrentSharp.Wrap.Imports;

namespace TorrentSharp.Wrap;

/// <summary>
/// Creates .torrent files from local data.
/// </summary>
public static class TorrentCreator
{
    private const int MinPieceSize = 16 * 1024;
    private const int MaxPieceSize = 128 * 1024 * 1024;

    /// <summary>
    /// Hashes the data at <see cref="CreateTorrentOptions.SourcePath"/> on a thread pool thread and returns
    /// the .torrent file's contents. The data must not change while this runs.
    /// </summary>
    /// <param name="options">What to create</param>
    /// <param name="progress">Receives the hashed fraction, 0 to 1, after every piece. Reported from the
    /// hashing call's thread, so a slow handler slows hashing down.</param>
    /// <param name="cancellationToken">Stops hashing</param>
    /// <exception cref="ArgumentException">The options are invalid</exception>
    /// <exception cref="FileNotFoundException">Nothing exists at <see cref="CreateTorrentOptions.SourcePath"/></exception>
    /// <exception cref="InvalidOperationException">The data couldn't be read, or there is none</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled</exception>
    public static Task<byte[]> CreateAsync(CreateTorrentOptions options, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.SourcePath);
        ArgumentNullException.ThrowIfNull(options.Trackers);

        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.SourcePath));

        if (path == Path.GetPathRoot(path))
        {
            throw new ArgumentException("A whole file system root can't be made into a torrent.", nameof(options));
        }

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FileNotFoundException("The source file or directory does not exist.", path);
        }

        if (options.Name is { } name && (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.AsSpan().IndexOfAny('/', '\\', '\0') >= 0))
        {
            throw new ArgumentException($"'{name}' can't be used as a torrent name.", nameof(options));
        }

        if (!Enum.IsDefined(options.Version))
        {
            throw new ArgumentException($"Unknown torrent version '{options.Version}'.", nameof(options));
        }

        if (options.PieceSize != 0 && (options.PieceSize is < MinPieceSize or > MaxPieceSize || !BitOperations.IsPow2(options.PieceSize)))
        {
            throw new ArgumentException("The piece size must be 0 or a power of two from 16 KiB to 128 MiB.", nameof(options));
        }

        // copied now, so changes to the caller's list can't reach the hashing thread
        var trackers = options.Trackers.ToArray();

        if (trackers.Any(t => t is null || string.IsNullOrWhiteSpace(t.Url) || t.Tier is < 0 or > byte.MaxValue))
        {
            throw new ArgumentException("Every tracker needs a URL and a tier from 0 to 255.", nameof(options));
        }

        return Task.Run(() => Create(options, path, trackers, progress, cancellationToken), cancellationToken);
    }

    private static unsafe byte[] Create(CreateTorrentOptions options, string path, CreateTorrentTracker[] trackers, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // unmanaged, so its address stays put for the native side to read while the token writes it
        var cancelFlag = (int*)NativeMemory.AllocZeroed(sizeof(int));

        try
        {
            ExceptionDispatchInfo? progressError = null;
            Methods.CreateTorrentProgressCallback? onProgress = null;

            if (progress is not null)
            {
                var flag = (IntPtr)cancelFlag;

                onProgress = (done, total) =>
                {
                    // an exception escaping into native code would take the process down: stop hashing
                    // and rethrow it once the call has returned
                    try
                    {
                        progress.Report((double)done / total);
                    }
                    catch (Exception exception)
                    {
                        progressError = ExceptionDispatchInfo.Capture(exception);
                        Volatile.Write(ref *(int*)flag, 1);
                    }
                };
            }

            int result;
            IntPtr data;
            long size;
            IntPtr error;

            // disposed before the flag is freed: Dispose waits for a callback that is still running
            using (cancellationToken.Register(static state => Volatile.Write(ref *(int*)(IntPtr)state!, 1), (IntPtr)cancelFlag))
            {
                result = Methods.CreateTorrentFromPath(
                    path,
                    options.Name,
                    (int)options.Version,
                    options.PieceSize,
                    options.IsPrivate,
                    options.Comment,
                    options.Creator,
                    [.. trackers.Select(t => t.Url)],
                    [.. trackers.Select(t => t.Tier)],
                    trackers.Length,
                    onProgress,
                    cancelFlag,
                    out data,
                    out size,
                    out error);

                GC.KeepAlive(onProgress);
            }

            try
            {
                progressError?.Throw();

                if (result == Methods.CreateTorrentCancelled)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                if (result != Methods.CreateTorrentOk || data == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"Failed to create a torrent from '{path}': {Marshal.PtrToStringUTF8(error)}");
                }

                var bytes = new byte[size];
                Marshal.Copy(data, bytes, 0, bytes.Length);
                return bytes;
            }
            finally
            {
                Methods.FreeTorrentBytes(data);
                Methods.FreeTorrentBytes(error);
            }
        }
        finally
        {
            NativeMemory.Free(cancelFlag);
        }
    }
}
