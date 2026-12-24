using GitKnife.Core.Diff;
using Xunit;

namespace GitKnife.Core.Tests;

public class DifftasticTests
{
    [Fact]
    public void Parse_ReadsRowsAndChangedSpans()
    {
        const string json = """
            {"aligned_lines":[[0,0],[null,1],[1,2]],
             "chunks":[[{"lhs":{"line_number":0,"changes":[]},"rhs":{"line_number":0,"changes":[{"start":2,"end":5,"content":"abc","highlight":"normal"}]}}]],
             "language":"C#","path":"b.cs","status":"changed"}
            """;
        var r = Difftastic.Parse(json);
        Assert.Equal("changed", r.Status);
        Assert.Equal("C#", r.Language);
        Assert.Equal([new DifftasticRow(0, 0), new DifftasticRow(null, 1), new DifftasticRow(1, 2)], r.Rows);
        Assert.Empty(r.LeftChanges[0]);
        Assert.Equal([new DifftasticSpan(2, 5)], r.RightChanges[0]);
    }

    [Fact]
    public void Parse_UnchangedHasNoChanges()
    {
        var r = Difftastic.Parse("""{"language":"C#","path":"b.cs","status":"unchanged"}""");
        Assert.Equal("unchanged", r.Status);
        Assert.Empty(r.RightChanges);
    }
}
