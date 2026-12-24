using System.Text;

namespace GitKnife.Core.Git;

/// <summary>
/// タグのメッセージを git に -F／-f で渡す一時ファイル（UTF-8、BOM なし。空でも作る）。
/// ローカルと WSL は %TEMP%\GitKnife\gitknife-tagMessage.txt（WSL へは引数の変換で /mnt/… になる）。
/// SSH の接続先は Windows の一時フォルダが見えないので、リポジトリの git ディレクトリに置く（#25）。
/// </summary>
public static class TagMessageFile
{
    public const string FileName = "gitknife-tagMessage.txt";

    /// <summary>書く場所。SSH なら git ディレクトリ（\\gitknife-ssh\… の形）、それ以外は %TEMP%\GitKnife。</summary>
    public static string PathFor(GitHost host, string? gitDirectory) =>
        host is SshGitHost && gitDirectory is { Length: > 0 }
            ? Path.Combine(gitDirectory, FileName)
            : Path.Combine(Path.GetTempPath(), "GitKnife", FileName);

    public static string Write(GitHost host, string? gitDirectory, string? message)
    {
        var path = PathFor(host, gitDirectory);
        if (host is not SshGitHost) HostDirectory.CreateDirectory(Path.GetDirectoryName(path)!);
        HostFile.WriteAllText(path, message ?? "", new UTF8Encoding(false));
        return path;
    }

    public static Task<string> WriteAsync(GitHost host, string? gitDirectory, string? message, CancellationToken ct = default) =>
        HostIO.RunAsync(() => Write(host, gitDirectory, message), ct);
}
