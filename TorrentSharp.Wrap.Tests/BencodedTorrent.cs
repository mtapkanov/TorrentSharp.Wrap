using System.Security.Cryptography;
using System.Text;

namespace TorrentSharp.Wrap.Tests;

/// <summary>
/// Reads a .torrent file without libtorrent, so what the library writes is checked by something other than
/// the library itself.
/// </summary>
internal sealed class BencodedTorrent
{
    private const int BlockSize = 16 * 1024;

    private readonly byte[] _data;
    private int _position;
    private Range _infoRange;

    public BencodedTorrent(byte[] data)
    {
        _data = data;
        Root = (Dictionary<string, object>)Next(0);
        Assert.Equal(data.Length, _position);
    }

    public Dictionary<string, object> Root { get; }

    public Dictionary<string, object> Info => (Dictionary<string, object>)Root["info"];

    public string Name => Text(Info["name"]);

    public long PieceLength => (long)Info["piece length"];

    public bool HasV1 => Info.ContainsKey("pieces");

    public bool HasV2 => Info.ContainsKey("file tree");

    /// <summary>The v1 info-hash: SHA-1 of the info dictionary exactly as it is in the file.</summary>
    public string InfoHashV1 => Convert.ToHexString(SHA1.HashData(_data.AsSpan(_infoRange)));

    /// <summary>The v2 info-hash: SHA-256 of the same bytes.</summary>
    public string InfoHashV2 => Convert.ToHexString(SHA256.HashData(_data.AsSpan(_infoRange)));

    /// <summary>
    /// Files of the v1 part, in order and including pad files. A single-file torrent has one entry with an
    /// empty path.
    /// </summary>
    public List<(string Path, long Length, bool IsPad)> V1Files() =>
        Info.TryGetValue("files", out var files)
            ? ((List<object>)files).Cast<Dictionary<string, object>>().Select(file => (
                string.Join('/', ((List<object>)file["path"]).Select(Text)),
                (long)file["length"],
                file.TryGetValue("attr", out var attr) && Text(attr).Contains('p'))).ToList()
            : [(string.Empty, (long)Info["length"], false)];

    /// <summary>Files of the v2 file tree, by path.</summary>
    public Dictionary<string, (long Length, byte[]? PiecesRoot)> V2Files()
    {
        var result = new Dictionary<string, (long, byte[]?)>();
        Walk((Dictionary<string, object>)Info["file tree"], []);
        return result;

        void Walk(Dictionary<string, object> node, string[] path)
        {
            foreach (var (key, value) in node)
            {
                var child = (Dictionary<string, object>)value;

                if (key.Length == 0)
                {
                    result.Add(string.Join('/', path), ((long)child["length"], child.TryGetValue("pieces root", out var root) ? (byte[])root : null));
                }
                else
                {
                    Walk(child, [.. path, Utf8(key)]);
                }
            }
        }
    }

    /// <summary>
    /// Recomputes every v1 piece hash from the data on disk.
    /// </summary>
    /// <param name="locate">Where the file with the given in-torrent path is</param>
    public void AssertV1Hashes(Func<string, string> locate)
    {
        var content = new MemoryStream();

        foreach (var file in V1Files())
        {
            var bytes = file.IsPad ? new byte[file.Length] : File.ReadAllBytes(locate(file.Path));
            Assert.Equal(file.Length, bytes.Length);
            content.Write(bytes);
        }

        var expected = content.ToArray()
            .Chunk((int)PieceLength)
            .SelectMany(piece => SHA1.HashData(piece))
            .ToArray();

        Assert.Equal(expected, (byte[])Info["pieces"]);
    }

    /// <summary>
    /// Recomputes every v2 merkle root, and the piece layer of every file longer than a piece.
    /// </summary>
    /// <param name="locate">Where the file with the given in-torrent path is</param>
    public void AssertV2Hashes(Func<string, string> locate)
    {
        var layers = (Dictionary<string, object>)Root["piece layers"];
        var layersExpected = 0;

        foreach (var (path, file) in V2Files())
        {
            var content = File.ReadAllBytes(locate(path));
            Assert.Equal(file.Length, content.Length);

            if (content.Length == 0)
            {
                Assert.Null(file.PiecesRoot);
                continue;
            }

            var level = content.Chunk(BlockSize).Select(block => SHA256.HashData(block)).ToList();
            var width = 1;

            while (width < level.Count)
            {
                width *= 2;
            }

            level.AddRange(Enumerable.Range(0, width - level.Count).Select(_ => new byte[32]));

            byte[]? pieceLayer = null;
            long nodeSize = BlockSize;

            while (true)
            {
                if (nodeSize == PieceLength && content.Length > PieceLength)
                {
                    var pieces = (int)((content.Length + PieceLength - 1) / PieceLength);
                    pieceLayer = level.Take(pieces).SelectMany(hash => hash).ToArray();
                }

                if (level.Count == 1)
                {
                    break;
                }

                level = level.Chunk(2).Select(pair => SHA256.HashData([.. pair[0], .. pair[1]])).ToList();
                nodeSize *= 2;
            }

            Assert.Equal(level[0], file.PiecesRoot);

            if (pieceLayer is not null)
            {
                layersExpected++;
                Assert.Equal(pieceLayer, (byte[])layers[Encoding.Latin1.GetString(level[0])]);
            }
        }

        Assert.Equal(layersExpected, layers.Count);
    }

    public static string Text(object value) => Encoding.UTF8.GetString((byte[])value);

    // dictionary keys are kept byte for byte (Latin-1): "piece layers" is keyed by raw hashes
    private static string Utf8(string key) => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(key));

    private object Next(int depth)
    {
        switch ((char)_data[_position])
        {
            case 'i':
            {
                var end = Array.IndexOf(_data, (byte)'e', ++_position);
                var number = long.Parse(Encoding.ASCII.GetString(_data, _position, end - _position));
                _position = end + 1;
                return number;
            }
            case 'l':
            {
                _position++;
                var list = new List<object>();

                while (_data[_position] != 'e')
                {
                    list.Add(Next(depth + 1));
                }

                _position++;
                return list;
            }
            case 'd':
            {
                _position++;
                var dictionary = new Dictionary<string, object>();

                while (_data[_position] != 'e')
                {
                    var key = Encoding.Latin1.GetString((byte[])Next(depth + 1));
                    var start = _position;
                    dictionary.Add(key, Next(depth + 1));

                    if (depth == 0 && key == "info")
                    {
                        _infoRange = start.._position;
                    }
                }

                _position++;
                return dictionary;
            }
            default:
            {
                var colon = Array.IndexOf(_data, (byte)':', _position);
                var length = int.Parse(Encoding.ASCII.GetString(_data, _position, colon - _position));
                var bytes = _data.AsSpan(colon + 1, length).ToArray();
                _position = colon + 1 + length;
                return bytes;
            }
        }
    }
}
