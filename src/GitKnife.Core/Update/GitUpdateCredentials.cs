using System.Text;
using GitKnife.Core.Git;
using GitKnife.Core.Logging;

namespace GitKnife.Core.Update;

public interface IUpdateGitCredentials
{
    Task<string?> GetTokenAsync(bool interactive, CancellationToken ct);
    Task ApproveAsync(CancellationToken ct);
    Task RejectAsync(CancellationToken ct);
}

/// <param name="purpose">ログに書く用途（"updates"、"bug reports"）。</param>
public sealed class GitUpdateCredentials(GitExecutable executable, Uri repository, string purpose = "updates") : IUpdateGitCredentials
{
    private readonly GitProcess _git = new(executable);
    private string? _credential;

    public async Task<string?> GetTokenAsync(bool interactive, CancellationToken ct)
    {
        var input = $"url={repository.AbsoluteUri}";
        var fill = await RunAsync(["credential", "fill"], input, interactive: false, ct).ConfigureAwait(false);
        if (!fill.Succeeded)
        {
            // Only a Git HTTPS operation supplies the server's negotiation headers to the helper.
            Log.Info($"No stored Git credential for {purpose}; trying Git HTTPS authentication");
            var read = await RunAsync(["-c", "http.followRedirects=false", "ls-remote", "--", repository.AbsoluteUri, "HEAD"], null, interactive, ct).ConfigureAwait(false);
            if (!read.Succeeded)
            {
                Log.Info($"Git HTTPS authentication for {purpose} did not complete (exit {read.ExitCode})");
                return null;
            }
            fill = await RunAsync(["credential", "fill"], input, interactive: false, ct).ConfigureAwait(false);
        }
        if (!fill.Succeeded)
        {
            Log.Info($"Git could not return a credential for {purpose} (exit {fill.ExitCode})");
            return null;
        }
        var token = fill.StandardOutput.Split('\n')
            .FirstOrDefault(line => line.StartsWith("password=", StringComparison.Ordinal))?["password=".Length..].TrimEnd('\r');
        if (string.IsNullOrEmpty(token))
        {
            Log.Warning($"Git did not return a token usable for {purpose}");
            return null;
        }
        _credential = fill.StandardOutput;
        return token;
    }

    public Task ApproveAsync(CancellationToken ct) => NotifyAsync("approve", ct);

    public async Task RejectAsync(CancellationToken ct)
    {
        await NotifyAsync("reject", ct).ConfigureAwait(false);
        _credential = null;
    }

    private async Task NotifyAsync(string action, CancellationToken ct)
    {
        if (_credential is null) throw new InvalidOperationException("No Git credential to report.");
        var result = await RunAsync(["credential", action], _credential, interactive: false, ct).ConfigureAwait(false);
        if (!result.Succeeded) throw new IOException($"Git credential {action} failed for {purpose} (exit {result.ExitCode}).");
    }

    private async Task<GitResult> RunAsync(string[] args, string? input, bool interactive, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(interactive ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30));
        try
        {
            var environment = new Dictionary<string, string> { ["GIT_ASKPASS"] = "" };
            if (!interactive) environment["GCM_INTERACTIVE"] = "never";
            return await _git.RunCredentialAsync(new GitRequest(AppContext.BaseDirectory, args)
            {
                StandardInput = input is null ? null : Encoding.UTF8.GetBytes(input.TrimEnd('\r', '\n') + "\n\n"),
                Environment = environment,
            }, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"Timed out waiting for Git authentication for {purpose}.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new IOException($"Could not start Git for authentication ({purpose}).", ex);
        }
    }
}
