using GitKnife.Core.Git;

namespace GitKnife.Core.Tests;

public class TagMessageFileTests
{
    [Fact]
    public void LocalUsesTempFolder()
    {
        var path = TagMessageFile.Write(GitHost.Local, @"C:\repo\.git", "v1\n");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "GitKnife", TagMessageFile.FileName), path);
        Assert.Equal("v1\n", File.ReadAllText(path));
    }

    [Fact]
    public void SshUsesGitDirectoryOnTheHost()
    {
        // 接続先の git には Windows の %TEMP% が見えないので、git ディレクトリに置いて接続先のパスで渡す
        var host = new SshGitHost("build01", "me@build01");
        var path = TagMessageFile.PathFor(host, @"\\gitknife-ssh\build01\home\a\repo\.git");
        Assert.Equal(@"\\gitknife-ssh\build01\home\a\repo\.git\" + TagMessageFile.FileName, path);
        Assert.Equal("/home/a/repo/.git/" + TagMessageFile.FileName, host.ConvertArgument(path));
    }
}
