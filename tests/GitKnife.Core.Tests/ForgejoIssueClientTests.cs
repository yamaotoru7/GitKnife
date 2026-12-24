using System.Net;
using System.Text;
using GitKnife.Core.Reporting;
using GitKnife.Core.Update;

namespace GitKnife.Core.Tests;

/// <summary>Forgejo の API でバグ報告を作る（#26）。サインインを確かめてから作り、画像と log.txt を添付して本文に画像を埋める。</summary>
public class ForgejoIssueClientTests
{
    private static BugReport Sample()
    {
        var r = new BugReport { Title = " Tag fails ", Description = "Steps" };
        r.Images.Add(new BugReportImage("window-1.png", [1, 2, 3]));
        r.LogTail = string.Join("\n", Enumerable.Range(1, 200).Select(i => $"line {i}"));
        return r;
    }

    [Fact]
    public async Task SignsInThenCreatesIssueAndAttaches()
    {
        var server = new FakeForgejo();
        var credentials = new FakeCredentials("old", "new");
        using var client = new ForgejoIssueClient("https://git.example/", "owner/repo", credentials, server);

        var issue = await client.SubmitAsync(Sample(), interactive: true);

        Assert.Equal(new CreatedIssue(7, "https://git.example/owner/repo/issues/7"), issue);
        // 1 回目の資格情報は 401 なので捨てて取り直し、通った資格情報を保存させる
        Assert.Equal((1, 1), (credentials.Rejections, credentials.Approvals));
        Assert.Equal([true, true], credentials.Interactions);
        Assert.Equal([
            "GET api/v1/user Bearer old",
            "GET api/v1/user Bearer new",
            "POST api/v1/repos/owner/repo/issues Bearer new",
            "POST api/v1/repos/owner/repo/issues/7/assets?name=window-1.png Bearer new",
            "POST api/v1/repos/owner/repo/issues/7/assets?name=log.txt Bearer new",
            "PATCH api/v1/repos/owner/repo/issues/7 Bearer new",
        ], server.Requests);
        // 作るときの本文：目印、ログは 200 行すべて、画像はまだ無い。書き換えた本文には添付の URL で画像を載せる
        Assert.StartsWith(BugReport.IssueMarker + "\n\nSteps\n", server.Bodies[0]);
        Assert.Equal(["Tag fails"], server.Titles);
        Assert.Contains("line 1\nline 2\n", server.Bodies[0]);
        Assert.Contains("line 200\n", server.Bodies[0]);
        Assert.DoesNotContain("![", server.Bodies[0]);
        Assert.Contains("![window-1.png](https://git.example/attachments/1)", server.Bodies[^1]);
    }

    [Fact]
    public async Task NoCredentialMeansNoIssue()
    {
        var server = new FakeForgejo();
        using var client = new ForgejoIssueClient("https://git.example/", "owner/repo", new FakeCredentials(), server);

        Assert.Null(await client.SubmitAsync(Sample(), interactive: true));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task RejectedTwiceMeansNoIssue()
    {
        var server = new FakeForgejo { AcceptedToken = "never" };
        var credentials = new FakeCredentials("a", "b");
        using var client = new ForgejoIssueClient("https://git.example/", "owner/repo", credentials, server);

        Assert.Null(await client.SubmitAsync(Sample(), interactive: false));
        Assert.Equal(0, credentials.Approvals);
        Assert.DoesNotContain(server.Requests, r => r.StartsWith("POST", StringComparison.Ordinal));
    }

    /// <summary>ブラウザの方式に戻したときの Forgejo の URL は、サインインの Cookie に入る長さに抑える。</summary>
    [Fact]
    public void ForgejoNewIssueUrlStaysShort()
    {
        var url = Sample().NewIssueUrl("https://git.example/", "owner/repo", ServerKind.Forgejo, BugReport.MaxForgejoUrlLength);
        Assert.True(url.Length <= BugReport.MaxForgejoUrlLength, url.Length.ToString());
        Assert.Contains("line%20200", url);
    }

    private sealed class FakeCredentials(params string[] tokens) : IUpdateGitCredentials
    {
        public List<bool> Interactions { get; } = [];
        public int Rejections { get; private set; }
        public int Approvals { get; private set; }

        public Task<string?> GetTokenAsync(bool interactive, CancellationToken ct)
        {
            Interactions.Add(interactive);
            return Task.FromResult(Interactions.Count <= tokens.Length ? tokens[Interactions.Count - 1] : null);
        }

        public Task RejectAsync(CancellationToken ct) { Rejections++; return Task.CompletedTask; }
        public Task ApproveAsync(CancellationToken ct) { Approvals++; return Task.CompletedTask; }
    }

    private sealed class FakeForgejo : HttpMessageHandler
    {
        public string AcceptedToken { get; init; } = "new";
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public List<string> Titles { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery.TrimStart('/');
            Requests.Add($"{request.Method} {path} {request.Headers.Authorization}");
            if (request.Content is { } c && c.Headers.ContentType?.MediaType == "application/json")
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await c.ReadAsStringAsync(ct));
                Bodies.Add(doc.RootElement.GetProperty("body").GetString()!);
                if (doc.RootElement.TryGetProperty("title", out var t)) Titles.Add(t.GetString()!);
            }
            if (request.Headers.Authorization?.Parameter != AcceptedToken) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            return path switch
            {
                "api/v1/user" => Json("""{"login":"me"}"""),
                "api/v1/repos/owner/repo/issues" => Json("""{"number":7,"html_url":"https://git.example/owner/repo/issues/7"}""", HttpStatusCode.Created),
                _ when path.Contains("/assets?") => Json($$"""{"browser_download_url":"https://git.example/attachments/{{Requests.Count(r => r.Contains("/assets?"))}}"}""", HttpStatusCode.Created),
                "api/v1/repos/owner/repo/issues/7" => Json("{}", HttpStatusCode.Created),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
            new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
