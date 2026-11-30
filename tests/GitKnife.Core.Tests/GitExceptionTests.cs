using GitKnife.Core.Git;

namespace GitKnife.Core.Tests;

public class GitExceptionTests
{
    [Fact]
    public void MessageLeavesOutTraceLines()
    {
        var stderr = string.Join("\r\n",
            "23:57:21.448924 exec-cmd.c:266          trace: resolved executable dir: C:/git/ucrt64/bin",
            "23:57:21.453434 git.c:506               trace: built-in: git rebase 79bb7cc",
            "23:57:21.455433 read-cache.c:2380       performance: 0.000087200 s:  read cache .git/index",
            "Rebasing (1/1)",
            "error: could not apply 6642f56... server: change",
            "hint: Resolve all conflicts manually",
            "23:57:21.525506 trace.c:416             performance: 0.073443300 s: git command: git.exe rebase 79bb7cc");
        var r = new GitResult { ExitCode = 1, StandardOutput = "", StandardError = stderr, Elapsed = TimeSpan.Zero, CommandLine = "git rebase 79bb7cc" };

        var ex = new GitException(r);

        Assert.Equal("Rebasing (1/1)\nerror: could not apply 6642f56... server: change\nhint: Resolve all conflicts manually", ex.Message);
        Assert.DoesNotContain("trace:", r.StandardError);
        Assert.Equal(stderr, r.RawStandardError);
    }

    [Fact]
    public void MessageWithoutTraceIsUnchanged()
    {
        var r = new GitResult { ExitCode = 128, StandardOutput = "", StandardError = "fatal: not a git repository\n", Elapsed = TimeSpan.Zero, CommandLine = "git status" };
        Assert.Equal("fatal: not a git repository", new GitException(r).Message);
    }
}
