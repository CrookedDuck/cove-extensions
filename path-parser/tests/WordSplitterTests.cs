using PathParser;
using Xunit;

public class WordSplitterTests
{
    private static readonly WordSplitter Plain = WordSplitter.Default;

    [Theory]
    [InlineData("mybigfatgreekwedding", "My Big Fat Greek Wedding")]
    [InlineData("beachday", "Beach Day")]
    [InlineData("redlingeriebedroom", "Red Lingerie Bedroom")]
    [InlineData("blackandwhite", "Black and White")]
    [InlineData("christmasspecial", "Christmas Special")]
    [InlineData("MYBIGFATGREEKWEDDING", "My Big Fat Greek Wedding")]
    [InlineData("2021-05-03 mybigfatgreekwedding (120 pics)", "2021-05-03 My Big Fat Greek Wedding (120 pics)")]
    public void SplitsRunTogetherWords(string text, string expected)
        => Assert.Equal(expected, Plain.SplitText(text));

    [Theory]
    [InlineData("lingerie")]          // one word
    [InlineData("strandurlaub")]      // not English: no split into rare pieces
    [InlineData("selfies")]
    [InlineData("BeachDay")]          // mixed case is for Split words at capital letters
    [InlineData("party")]             // too short
    [InlineData("Beach Day")]
    [InlineData("IMG_20210503")]
    public void LeavesOtherWordsAlone(string text)
        => Assert.Equal(text, Plain.SplitText(text));

    [Fact]
    public void KeepsCoveNamesTogether()
    {
        var splitter = new WordSplitter(["Susan Rose", "Zyrella"]);
        Assert.Equal("My Big Fat Greek Wedding Susan Rose", splitter.SplitText("mybigfatgreekweddingsusanrose"));
        // A name the word list does not know is still a word.
        Assert.Equal("Beach Zyrella", splitter.SplitText("beachzyrella"));
    }
}
