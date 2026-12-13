using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace PathParser;

/// <summary>
/// Splits names written as one run of lowercase letters into words:
/// "mybigfatgreekwedding" → "My Big Fat Greek Wedding". It picks the most likely split by word
/// frequency (English words, most common first) and only splits when every piece is a real word,
/// so foreign words and unknown names stay as they are. Names Cove knows (performers, studios,
/// tags) count as words too, and a name of several words is kept together, so
/// "weddingsusanrose" becomes "Wedding Susan Rose" and the analyzer then finds Susan Rose.
/// Has no Cove dependency.
/// </summary>
public sealed class WordSplitter
{
    /// <summary>Words shorter than this are never split.</summary>
    public const int MinLength = 6;

    private const string ResourceName = "PathParser.words.txt.gz";

    // Two-letter pieces are only these, so "strandurlaub" does not become "strand url a ub".
    private static readonly HashSet<string> TwoLetterWords = new(StringComparer.Ordinal)
    {
        "am", "an", "as", "at", "be", "by", "do", "go", "he", "hi", "if", "in", "is", "it", "me", "my",
        "no", "of", "oh", "ok", "on", "or", "so", "to", "tv", "up", "us", "we",
    };

    // Kept lowercase inside a split title, unless they start it.
    private static readonly HashSet<string> MinorWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "as", "at", "but", "by", "for", "in", "of", "on", "or", "the", "to", "with",
    };

    private static readonly Lazy<string[]> BuiltInWords = new(LoadBuiltIn);
    private static readonly Regex LetterRun = new(@"\p{L}+", RegexOptions.CultureInvariant);

    /// <summary>A piece the split may use: its cost and how it is written out.</summary>
    private readonly record struct Piece(double Cost, string[]? Words);

    private readonly Dictionary<string, Piece> _pieces = new(StringComparer.Ordinal);
    private readonly int _longest;

    /// <param name="names">Names Cove knows (performers, studios, tags and their aliases).</param>
    /// <param name="words">The dictionary, most common first. Defaults to the bundled English list.</param>
    public WordSplitter(IEnumerable<string>? names = null, IReadOnlyList<string>? words = null)
    {
        words ??= BuiltInWords.Value;
        var scale = Math.Log(Math.Max(words.Count, 2));
        for (var rank = 0; rank < words.Count; rank++)
        {
            var word = words[rank];
            if (!Allowed(word, rank) || _pieces.ContainsKey(word))
                continue;
            // Zipf's law: a word's cost grows with the log of its rank.
            _pieces[word] = new Piece(Math.Log((rank + 1) * scale), null);
        }

        // A name is as cheap as a common word, and one of several words is cheaper still, so it
        // stays together ("susanrose" is the name, not "susan" + "rose" by chance).
        var nameCost = Math.Log(500 * scale);
        foreach (var name in names ?? [])
        {
            var tokens = NameIndex.SplitWords(name).Select(word => NameIndex.Fold(word.Text))
                .Where(token => token.Length > 0 && token.All(char.IsLetter)).ToArray();
            if (tokens.Length == 0)
                continue;
            foreach (var token in tokens.Where(token => token.Length >= 3))
                if (!_pieces.TryGetValue(token, out var known) || known.Cost > nameCost)
                    _pieces[token] = new Piece(nameCost, null);
            if (tokens.Length > 1)
                _pieces[string.Concat(tokens)] = new Piece(nameCost - 1, tokens);
        }

        _longest = _pieces.Count == 0 ? 0 : _pieces.Keys.Max(key => key.Length);
    }

    /// <summary>The bundled dictionary with no Cove names, for tests and for settings without names.</summary>
    public static WordSplitter Default { get; } = new();

    private static bool Allowed(string word, int rank) => word.Length switch
    {
        0 => false,
        1 => word is "a" or "i",
        2 => TwoLetterWords.Contains(word),
        // Rare three-letter entries are mostly abbreviations ("ies", "aub"), which make bad splits.
        3 => rank < 10_000,
        _ => true,
    };

    /// <summary>
    /// The words <paramref name="word"/> is made of, in lowercase, or null when it should stay as
    /// it is: too short, not all one case, already a single word, or not made of known words only.
    /// </summary>
    public IReadOnlyList<string>? Split(string word)
    {
        if (word.Length < MinLength || !word.All(char.IsLetter))
            return null;
        if (!(word.All(char.IsLower) || word.All(char.IsUpper)))
            return null;
        var text = word.ToLowerInvariant();
        if (text.Length != word.Length)
            return null;

        // best[i]: the cheapest way to write text[..i] with known pieces, and the length of its last piece.
        var cost = new double[text.Length + 1];
        var last = new int[text.Length + 1];
        Array.Fill(cost, double.PositiveInfinity);
        cost[0] = 0;
        for (var end = 1; end <= text.Length; end++)
        {
            for (var length = 1; length <= Math.Min(end, _longest); length++)
            {
                var before = cost[end - length];
                if (double.IsPositiveInfinity(before))
                    continue;
                if (!_pieces.TryGetValue(text.Substring(end - length, length), out var piece))
                    continue;
                if (before + piece.Cost < cost[end])
                {
                    cost[end] = before + piece.Cost;
                    last[end] = length;
                }
            }
        }
        if (double.IsPositiveInfinity(cost[text.Length]))
            return null;

        var result = new List<string>();
        for (var end = text.Length; end > 0; end -= last[end])
        {
            var key = text.Substring(end - last[end], last[end]);
            var piece = _pieces[key];
            if (piece.Words is { } words)
                result.InsertRange(0, words);
            else
                result.Insert(0, key);
        }
        return result.Count > 1 ? result : null;
    }

    /// <summary>
    /// Splits every run-together word in <paramref name="text"/> and capitalises the words it makes:
    /// "2021 mybigfatgreekwedding" → "2021 My Big Fat Greek Wedding". Other text is left as it is.
    /// </summary>
    public string SplitText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        return LetterRun.Replace(text, match =>
        {
            if (Split(match.Value) is not { } words)
                return match.Value;
            var builder = new StringBuilder();
            for (var index = 0; index < words.Count; index++)
            {
                if (index > 0)
                    builder.Append(' ');
                var word = words[index];
                builder.Append(index > 0 && MinorWords.Contains(word) ? word : char.ToUpperInvariant(word[0]) + word[1..]);
            }
            return builder.ToString();
        });
    }

    private static string[] LoadBuiltIn()
    {
        using var stream = typeof(WordSplitter).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The word list {ResourceName} is missing from the extension.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
