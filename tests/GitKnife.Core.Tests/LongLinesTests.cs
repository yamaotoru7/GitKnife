using GitKnife.Core.Diff;

namespace GitKnife.Core.Tests;

public class LongLinesTests
{
    [Fact]
    public void ShortLinesAreKept()
    {
        var line = new string('a', LongLines.Limit);
        Assert.False(LongLines.IsTooLong(line));
        Assert.Same(line, LongLines.Shorten(line));
    }

    [Fact]
    public void LongLineIsCutAndCounted()
    {
        var line = new string('a', LongLines.Limit + 1234);
        var shown = LongLines.Shorten(line);
        Assert.StartsWith(new string('a', LongLines.Limit) + " … (1,234 more characters", shown);
    }

    [Fact]
    public void CutDoesNotSplitSurrogatePair()
    {
        var line = new string('a', LongLines.Limit - 1) + "😀" + new string('b', 10);
        var shown = LongLines.Shorten(line);
        Assert.StartsWith(new string('a', LongLines.Limit - 1) + " … ", shown);
    }

    [Fact]
    public void TextKeepsLineEndingsAndShortLines()
    {
        var text = "first\r\n" + new string('x', LongLines.Limit + 5) + "\nlast";
        Assert.True(LongLines.AnyTooLong(text));
        var lines = LongLines.ShortenText(text).Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Equal("first\r", lines[0]);
        Assert.Contains("5 more characters", lines[1]);
        Assert.Equal("last", lines[2]);
    }

    [Fact]
    public void ManyShortLinesAreNotTooLong()
    {
        var text = string.Join("\n", Enumerable.Repeat(new string('y', 100), 1000));
        Assert.False(LongLines.AnyTooLong(text));
        Assert.Same(text, LongLines.ShortenText(text));
    }
}
