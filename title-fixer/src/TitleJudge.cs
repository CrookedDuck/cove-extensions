using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace TitleFixer;

/// <summary>What a video's title is worth.</summary>
public enum TitleKind
{
    /// <summary>A title of its own, not taken from the file name.</summary>
    Own,
    /// <summary>The file name, but it reads like a title ("Red Dress").</summary>
    Clean,
    /// <summary>The file name with words in it, plus separators, resolutions, site names and so on.</summary>
    Untidy,
    /// <summary>No readable words: random characters, numbers or a camera's file name.</summary>
    Random,
}

/// <summary>Decides whether a title was taken from the file name and whether anyone could read it. Has no Cove dependency.</summary>
public static partial class TitleJudge
{
    // Average log2 probability per letter pair. Words and names of European languages score above it, typed noise below.
    private const double ReadableScore = -5.0;
    // Below this it is noise; in between it is an unusual name, such as Krzysztof, that is neither readable nor noise.
    private const double NoiseScore = -6.5;
    private const int CacheLimit = 200_000;

    private static readonly ConcurrentDictionary<string, TitleKind> Judged = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Part> Parts = new(StringComparer.Ordinal);

    private static int _judged;
    private static int _parts;

    private readonly record struct Part(int Readable, int Noise, int Words, bool Technical);

    private static readonly Lazy<(HashSet<string> Words, double[,] Pairs)> Model = new(LoadModel);

    // Words that cameras, phones and download tools put in file names. They say nothing about the video.
    private static readonly HashSet<string> Empty = new(StringComparer.Ordinal)
    {
        "img", "vid", "video", "videos", "dsc", "dscn", "dscf", "mov", "movie", "gopr", "gx", "gh", "pxl", "mvi", "mvimg", "clip", "scene",
        "file", "download", "untitled", "unnamed", "output", "videoplayback", "rpreplay", "final", "screen", "recording", "record", "whatsapp",
        "snapchat", "telegram", "trim", "copy", "sequence", "render", "export", "part", "new", "tmp", "temp", "source", "original", "full",
        "decrypt", "decrypted", "encrypted", "encode", "encoded", "decoded", "convert", "converted", "transcoded", "compressed", "processed", "remuxed", "merged",
    };

    [GeneratedRegex(@"^(?:\d{3,4}[pi]|[248]k|uhd|fhd|qhd|hd|sd|hdr\d*|sdr|x26[45]|h26[45]|hevc|avc|av1|vp9|xvid|divx|aac\d*|ac3|dts|mp3|opus|flac|10bit|8bit|\d{2,3}fps|web|webdl|webrip|hdrip|bdrip|brrip|dvdrip|bluray|remux|hdtv|xxx|mp4|mkv|avi|wmv|m4v|webm|flv|mov|\d{3,4}x\d{3,4}|\d{3,5}kbps)$")]
    private static partial Regex Technical();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex Chunk();

    [GeneratedRegex(@"\p{Lu}+(?!\p{Ll})|\p{Lu}?\p{Ll}+|\p{Lo}+|\p{Lu}")]
    private static partial Regex LetterRun();

    [GeneratedRegex(@"\b(?:www\.\S+|[\w-]+\.(?:com|net|org)\b)", RegexOptions.IgnoreCase)]
    public static partial Regex Site();

    [GeneratedRegex(@"%[0-9A-Fa-f]{2}|\(\d{1,3}\)\s*$|[_\[\]{}]|\S\.\S+\.\S|\p{Ll}\p{Lu}\p{Ll}", RegexOptions.CultureInvariant)]
    private static partial Regex Clutter();

    /// <summary>True for a word a camera or a tool put in the name.</summary>
    public static bool IsEmpty(string word) => Empty.Contains(word.ToLowerInvariant());

    public static bool IsTechnical(string chunk) => Technical().IsMatch(chunk.ToLowerInvariant());

    /// <summary>The kind of title a video has, from its stored title and the names of its files.</summary>
    public static TitleKind Judge(string? title, IEnumerable<string> fileNames)
    {
        var files = fileNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (string.IsNullOrWhiteSpace(title))
            // Cove shows the file name for a video without a title.
            return files.Count == 0 ? TitleKind.Own : Read(StemOf(files[0]));

        var key = Compact(title);
        var fromFile = files.Any(f => Compact(StemOf(f)) == key || Compact(f) == key);
        if (fromFile)
            return Read(StripExtension(title, files));
        // The title has to look bad by itself then, whatever the file is called now.
        return Read(title) switch
        {
            TitleKind.Random when LooksGenerated(title) => TitleKind.Random,
            TitleKind.Untidy when !title.Trim().Contains(' ') && FileStyle().IsMatch(title) => TitleKind.Untidy,
            _ => TitleKind.Own,
        };
    }

    // Titles such as "1917", "S.W.A.T." and "Krzysztof" have no readable words either, but people do type them.
    private static bool LooksGenerated(string title)
    {
        var chunks = Chunk().Matches(title).Select(m => m.Value).ToList();
        return Generated().IsMatch(title.Trim()) || chunks.Any(c => IsNoise(c) || IsEmpty(c));
    }

    [GeneratedRegex(@"_|\d{5}|^[a-z]{5,}$")]
    private static partial Regex Generated();

    [GeneratedRegex(@"_|%[0-9A-Fa-f]{2}|\S\.\S+\.\S")]
    private static partial Regex FileStyle();

    /// <summary>True when what Cove shows as the title is unreadable or untidy. A file name that reads well is fine.</summary>
    public static bool NeedsTitle(TitleKind kind) => kind is TitleKind.Random or TitleKind.Untidy;

    public static string StemOf(string fileName)
    {
        var name = fileName.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 && name.Length - dot <= 6 ? name[..dot] : name;
    }

    private static string StripExtension(string title, List<string> files) =>
        files.Any(f => Compact(f) == Compact(title)) ? StemOf(title) : title;

    /// <summary>Letters and digits only, in lowercase, so "Red_Dress" and "red dress" compare equal.</summary>
    public static string Compact(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in Ascii.IsValid(text) ? text : text.Normalize(NormalizationForm.FormC))
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        return builder.ToString();
    }

    /// <summary>How readable a file name is: Clean, Untidy or Random.</summary>
    public static TitleKind Read(string name)
    {
        if (Judged.TryGetValue(name, out var known))
            return known;
        var kind = ReadCore(name);
        Remember(Judged, name, kind, ref _judged);
        return kind;
    }

    private static TitleKind ReadCore(string name)
    {
        var (readable, noise, words, technical) = (0, 0, 0, false);
        foreach (Match match in Chunk().Matches(name))
        {
            var part = PartOf(match.Value);
            readable += part.Readable;
            noise += part.Noise;
            words += part.Words;
            technical |= part.Technical;
        }
        if (readable == 0 || readable < noise / 2)
            return TitleKind.Random;
        var untidy = noise > 0 || technical || Clutter().IsMatch(name) || Site().IsMatch(name)
            || (words > 1 && !name.Contains(' '))
            || (words == 1 && name.Length >= 12 && !name.Contains(' ') && Lookup(name) == false);
        return untidy ? TitleKind.Untidy : TitleKind.Clean;
    }

    /// <summary>What one run of letters and digits adds. The same ones come back in many names, so they are remembered.</summary>
    private static Part PartOf(string chunk)
    {
        if (Parts.TryGetValue(chunk, out var known))
            return known;
        Part part;
        if (IsTechnical(chunk))
            part = new Part(0, 0, 0, true);
        else if (IsNoise(chunk))
            part = new Part(0, chunk.Length, 0, false);
        else
        {
            var words = LetterRun().Matches(chunk).Select(m => m.Value).Where(w => !IsEmpty(w) && IsWord(w)).ToList();
            part = new Part(words.Sum(w => w.Length), 0, words.Count, false);
        }
        Remember(Parts, chunk, part, ref _parts);
        return part;
    }

    // Counts itself: ConcurrentDictionary.Count takes every lock, which is slow for a whole library.
    private static void Remember<T>(ConcurrentDictionary<string, T> cache, string key, T value, ref int count)
    {
        if (Interlocked.Increment(ref count) > CacheLimit)
        {
            cache.Clear();
            Interlocked.Exchange(ref count, 0);
        }
        cache[key] = value;
    }

    private static bool Lookup(string word) => Model.Value.Words.Contains(Fold(word));

    /// <summary>True for a run of letters and digits nobody would write: hashes, ids and keyboard noise.</summary>
    public static bool IsNoise(string chunk)
    {
        if (chunk.Length < 5 || chunk.All(char.IsDigit) || IsTechnical(chunk))
            return false;
        var switches = 0;
        for (var i = 1; i < chunk.Length; i++)
            if (char.IsDigit(chunk[i]) != char.IsDigit(chunk[i - 1]))
                switches++;
        if (switches >= 3)
            return true;
        if (chunk.Length >= 8 && switches > 0 && chunk.All(char.IsAsciiHexDigit))
            return true;

        var runs = LetterRun().Matches(chunk);
        var letters = runs.Sum(r => r.Length);
        if (letters < 4)
            return false;
        // aBkQzR: capitals all over the place.
        if (runs.Count >= 3 && letters < runs.Count * 2.6)
            return true;
        return !runs.Any(r => r.Length >= 3 && (IsWord(r.Value) || (runs.Count == 1 && switches == 0 && Score(r.Value) >= NoiseScore)));
    }

    /// <summary>True for a known word, or one with the letter patterns of a word or a name.</summary>
    public static bool IsWord(string word)
    {
        var text = Fold(word);
        if (text.Length == 0)
            return false;
        // Japanese, Cyrillic and other scripts: no model for those, and random names don't use them.
        if (text.Any(c => c > 'z'))
            return true;
        if (Model.Value.Words.Contains(text))
            return text.Length >= 3;
        return text.Length >= 4 && Score(text) >= ReadableScore;
    }

    public static double Score(string word)
    {
        var text = Fold(word);
        var pairs = Model.Value.Pairs;
        var (sum, previous) = (0.0, 26);
        foreach (var c in text)
        {
            var current = c is >= 'a' and <= 'z' ? c - 'a' : 26;
            sum += pairs[previous, current];
            previous = current;
        }
        return (sum + pairs[previous, 26]) / (text.Length + 1);
    }

    private static string Fold(string text)
    {
        if (Ascii.IsValid(text))
            return text.ToLowerInvariant();
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(c));
        return builder.Replace("ß", "ss").Replace("æ", "ae").Replace("ø", "o").Replace("œ", "oe").Replace("ł", "l").ToString();
    }

    private static (HashSet<string>, double[,]) LoadModel()
    {
        using var stream = typeof(TitleJudge).Assembly.GetManifestResourceStream("PathParser.words.txt.gz")
            ?? throw new InvalidOperationException("The word list is missing from the extension.");
        using var reader = new StreamReader(new GZipStream(stream, CompressionMode.Decompress), Encoding.UTF8);
        var words = new HashSet<string>(StringComparer.Ordinal);
        var counts = new double[27, 27];
        var rank = 0;
        while (reader.ReadLine() is { } line)
        {
            var word = line.Trim();
            if (word.Length == 0)
                continue;
            // Rare short entries are mostly abbreviations ("xvi", "hdl") and would let noise through.
            if (rank++ < (word.Length <= 3 ? 3_000 : 50_000))
                words.Add(word);
            if (word.Length < 4)
                continue;
            var previous = 26;
            foreach (var c in word.Where(c => c is >= 'a' and <= 'z'))
            {
                counts[previous, c - 'a']++;
                previous = c - 'a';
            }
            counts[previous, 26]++;
        }
        var pairs = new double[27, 27];
        for (var a = 0; a < 27; a++)
        {
            var total = 0.0;
            for (var b = 0; b < 27; b++)
                total += counts[a, b] + 0.5;
            for (var b = 0; b < 27; b++)
                pairs[a, b] = Math.Log2((counts[a, b] + 0.5) / total);
        }
        return (words, pairs);
    }
}
