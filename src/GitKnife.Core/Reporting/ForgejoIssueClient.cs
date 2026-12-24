using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using GitKnife.Core.Logging;
using GitKnife.Core.Update;

namespace GitKnife.Core.Reporting;

/// <summary>作った Issue。</summary>
public sealed record CreatedIssue(long Number, string HtmlUrl);

/// <summary>
/// Forgejo（Gitea 互換）の Issue API でバグ報告を作る（#26）。認証は Git の資格情報（更新の確認と同じ。トークンを Bearer で送る）。
/// ブラウザで New issue を開く方式は、サインインしていないと Forgejo が長い URL を Cookie（redirect_to）に入れてログイン画面へ移し、
/// 前段のプロキシが 502 を返す。そこで先に API の /user でサインインを確かめてから作る。
/// 1. GET /api/v1/user（401 なら資格情報を捨てて 1 回だけ取り直す。通ったら資格情報を保存させる）
/// 2. POST /api/v1/repos/{owner}/{repo}/issues
/// 3. POST .../issues/{index}/assets で画像と log.txt を添付する（multipart の "attachment"）
/// 4. PATCH .../issues/{index} で本文に画像を埋める
/// </summary>
public sealed class ForgejoIssueClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _api;
    private readonly string _repoApi;
    private readonly IUpdateGitCredentials _credentials;
    private string? _token;

    /// <param name="serverUrl">Web の URL（https://host/ など。サブパスも可）。</param>
    /// <param name="repository">"owner/repo"。</param>
    public ForgejoIssueClient(string serverUrl, string repository, IUpdateGitCredentials credentials, HttpMessageHandler? handler = null)
    {
        var parts = repository.Trim().Trim('/').Split('/');
        if (parts.Length != 2 || parts.Any(p => p.Length == 0)) throw new ArgumentException($"Repository must be 'owner/repo': '{repository}'");
        _credentials = credentials;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(serverUrl.Trim().TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(60);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(ProductInfo.Name, ProductInfo.Version));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _api = "api/v1";
        _repoApi = $"{_api}/repos/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}";
    }

    /// <summary>
    /// サインインを確かめる。通ればユーザー名、資格情報が取れない（サインインをやめた）か通らなければ null。
    /// interactive なら、保存した資格情報が無いとき Git の資格情報の画面（ブラウザのサインインなど）を出す。
    /// </summary>
    public async Task<string?> SignInAsync(bool interactive, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await _credentials.GetTokenAsync(interactive, ct).ConfigureAwait(false);
            if (token is null) return null;
            using var r = await SendAsync(HttpMethod.Get, $"{_api}/user", null, token, ct).ConfigureAwait(false);
            if (r.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                Log.Info("Bug report server rejected the Git credential; renewing it once");
                await _credentials.RejectAsync(ct).ConfigureAwait(false);
                continue;
            }
            if (!r.IsSuccessStatusCode)
            {
                Log.Info($"Bug report server did not accept the Git credential ({(int)r.StatusCode} {r.ReasonPhrase})");
                return null;
            }
            await _credentials.ApproveAsync(ct).ConfigureAwait(false);
            _token = token;
            var user = await r.Content.ReadFromJsonAsync<UserResponse>(ct).ConfigureAwait(false);
            return user?.Login ?? "";
        }
        return null;
    }

    public async Task<CreatedIssue> CreateIssueAsync(string title, string body, CancellationToken ct = default)
    {
        using var r = await SendAsync(HttpMethod.Post, $"{_repoApi}/issues", JsonContent.Create(new { title, body }), Token, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(r, "Creating issue", ct).ConfigureAwait(false);
        var issue = await r.Content.ReadFromJsonAsync<IssueResponse>(ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Empty response");
        return new CreatedIssue(issue.Number, issue.HtmlUrl ?? "");
    }

    /// <summary>添付して、ブラウザで開ける URL を返す。</summary>
    public async Task<string> UploadAttachmentAsync(long number, string fileName, byte[] content, string mediaType, CancellationToken ct = default)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(file, "attachment", fileName);
        using var r = await SendAsync(HttpMethod.Post, $"{_repoApi}/issues/{number}/assets?name={Uri.EscapeDataString(fileName)}", form, Token, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(r, $"Uploading {fileName}", ct).ConfigureAwait(false);
        var a = await r.Content.ReadFromJsonAsync<AttachmentResponse>(ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Empty response");
        return a.BrowserDownloadUrl ?? "";
    }

    public async Task UpdateBodyAsync(long number, string body, CancellationToken ct = default)
    {
        using var r = await SendAsync(HttpMethod.Patch, $"{_repoApi}/issues/{number}", JsonContent.Create(new { body }), Token, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(r, "Updating issue", ct).ConfigureAwait(false);
    }

    /// <summary>
    /// バグ報告を Issue にする。サインインできなければ null（呼ぶ側はブラウザで New issue を開く方式に戻す）。
    /// 作った後の添付と本文の書き換えに失敗しても、作った Issue を返す（ログに書く）。
    /// </summary>
    public async Task<CreatedIssue?> SubmitAsync(BugReport report, bool interactive, CancellationToken ct = default)
    {
        if (await SignInAsync(interactive, ct).ConfigureAwait(false) is null) return null;
        Log.Info("Bug report: signed in; creating the issue");
        var issue = await CreateIssueAsync(report.Title.Trim(), report.IssueBody([]), ct).ConfigureAwait(false);
        try
        {
            var urls = new List<string>();
            foreach (var img in report.Images)
                urls.Add(await UploadAttachmentAsync(issue.Number, img.FileName, img.Png, "image/png", ct).ConfigureAwait(false));
            if (report.LogTail is { Length: > 0 } log)
                await UploadAttachmentAsync(issue.Number, BugReport.LogFileName, System.Text.Encoding.UTF8.GetBytes(log.TrimEnd() + "\n"), "text/plain", ct).ConfigureAwait(false);
            if (urls.Count > 0) await UpdateBodyAsync(issue.Number, report.IssueBody(urls), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Warning($"Bug report: issue #{issue.Number} was created, but attaching failed: {ex.Message}");
        }
        return issue;
    }

    private string Token => _token ?? throw new InvalidOperationException("Not signed in.");

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _http.SendAsync(request, ct).ConfigureAwait(false);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage r, string what, CancellationToken ct)
    {
        if (r.IsSuccessStatusCode) return;
        var text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (text.Length > 500) text = text[..500];
        throw new HttpRequestException($"{what} failed: {(int)r.StatusCode} {r.ReasonPhrase}\n{text}".Trim(), null, r.StatusCode);
    }

    public void Dispose() => _http.Dispose();

    private sealed class UserResponse
    {
        [JsonPropertyName("login")] public string? Login { get; set; }
    }

    private sealed class IssueResponse
    {
        [JsonPropertyName("number")] public long Number { get; set; }
        [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
    }

    private sealed class AttachmentResponse
    {
        [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
    }
}
