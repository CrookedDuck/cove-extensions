using System.Buffers.Binary;

namespace VideoCheck;

/// <summary>
/// Finds and blanks "pssh" boxes in MP4 and QuickTime files. A pssh box carries DRM key-system data. Files that
/// were decrypted or ripped often keep it although their streams are clear, and Firefox then treats the whole
/// file as encrypted: it waits for a decryption key that never comes, so Direct playback stalls with no error.
/// Chrome ignores it. Only box headers are read, a few hundred bytes per file.
/// </summary>
public static class Mp4Boxes
{
    private static readonly HashSet<string> Mp4Extensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".3gp" };
    // pssh lives in moov (and in moof for fragmented files); trak-level pssh is not standard but seen in the wild.
    private static readonly HashSet<string> Containers = ["moov", "moof", "trak", "mdia", "minf", "stbl"];

    public static bool IsMp4Path(string path) => Mp4Extensions.Contains(Path.GetExtension(path));

    /// <summary>File offsets of every pssh box.</summary>
    public static List<long> FindPssh(Stream stream)
    {
        var found = new List<long>();
        Walk(stream, 0, stream.Length, 0, found);
        return found;
    }

    public static bool HasPssh(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            return FindPssh(stream).Count > 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Turns every pssh box into a "free" box of the same size, which every player skips. Nothing moves, so the
    /// sample offsets stay valid and the picture and sound are untouched. Returns how many boxes were blanked.
    /// </summary>
    public static int Neutralize(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var offsets = FindPssh(stream);
        foreach (var offset in offsets)
        {
            stream.Position = offset + 4;
            stream.Write("free"u8);
        }
        stream.Flush();
        return offsets.Count;
    }

    private static void Walk(Stream stream, long start, long end, int depth, List<long> found)
    {
        var header = new byte[16];
        var position = start;
        while (position + 8 <= end)
        {
            stream.Position = position;
            if (!ReadExactly(stream, header, 8))
                return;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = System.Text.Encoding.ASCII.GetString(header, 4, 4);
            var headerSize = 8;
            if (size == 1)
            {
                if (!ReadExactly(stream, header.AsSpan(8, 8), 8))
                    return;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
                headerSize = 16;
            }
            else if (size == 0)
                size = end - position; // runs to the end of the file
            if (size < headerSize || position + size > end)
                return; // not a box structure we understand; stop rather than guess
            if (type == "pssh")
                found.Add(position);
            else if (depth < 6 && Containers.Contains(type))
                Walk(stream, position + headerSize, position + size, depth + 1, found);
            position += size;
        }
    }

    private static bool ReadExactly(Stream stream, Span<byte> buffer, int count)
    {
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer[read..count]);
            if (n == 0)
                return false;
            read += n;
        }
        return true;
    }

    private static bool ReadExactly(Stream stream, byte[] buffer, int count) => ReadExactly(stream, buffer.AsSpan(), count);
}
