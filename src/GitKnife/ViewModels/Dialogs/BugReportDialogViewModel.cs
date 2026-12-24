using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using GitKnife.Core;
using GitKnife.Core.Logging;
using GitKnife.Core.Reporting;

namespace GitKnife.ViewModels.Dialogs;

/// <summary>撮った画像 1 枚。プレビューの左上のチェックで添付するかを選ぶ（#8）。</summary>
public sealed partial class BugReportImageChoice(BugReportImage image, BitmapSource preview) : ObservableObject
{
    public BugReportImage Image { get; } = image;
    public BitmapSource Preview { get; } = preview;
    [ObservableProperty] private bool _isSelected = true;
}

/// <summary>
/// "Report a Bug"（Ctrl+Shift+F12）。撮った画面の縮小、題名、説明、ログと環境を付けるか、送り先（GitHub か Forgejo の URL とリポジトリ）。
/// Open in Browser で %LocalAppData%\GitKnife\bug-reports\ に保存してから、題名と本文を入れた New issue の画面と、画像を保存したフォルダを開く。
/// Issue は報告する人が自分のアカウントで作る（画像と log.txt はドラッグして貼る。担当も画面で選ぶ）。送り先の URL が空なら保存だけしてフォルダを開く。
/// Forgejo（HTTPS）は、Git の資格情報でサインインを確かめてから API で作り（画像と log.txt も添付）、できた Issue を開く（#26）。
/// </summary>
public sealed partial class BugReportDialogViewModel : DialogViewModel
{
    private readonly string _activeWindowTitle;
    private string? _savedDirectory;

    public BugReportDialogViewModel(IReadOnlyList<BugReportImage> images, string activeWindowTitle)
    {
        _activeWindowTitle = activeWindowTitle;
        Images = images.Select(i => new BugReportImageChoice(i, ToBitmap(i.Png))).ToList();
        foreach (var c in Images) c.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IncludeScreenshots));
        // ダウンロード元が分からなかったときは空にして入れてもらう（入れた URL は更新の送り先にもなる）
        var s = App.Settings.BugReport;
        RepositoryUnknown = !App.Settings.IsRepositoryKnown();
        _repositoryUrl = RepositoryUnknown ? "" : Core.Distribution.RepositoryUrl(s.ServerUrl, s.Repository);
    }

    public override string Title => "Report a Bug";
    public override string Subtitle => "Opens a new issue in the browser with the environment and the end of the log filled in.";
    public override string SubmitText => RepositoryUrl.Trim().Length == 0 ? "Save" : "Open in Browser";

    /// <summary>送り先のリポジトリが分からない（入れてもらう。案内を出す）。</summary>
    public bool RepositoryUnknown { get; }
    public string RepositoryUnknownText => $"Enter the repository you downloaded GitKnife from (for example {Core.Distribution.RepositoryUrl(Core.Distribution.DefaultServerUrl, Core.Distribution.DefaultRepository)}). It is also used to check for updates.";
    public override double DialogWidth => 640;

    public IReadOnlyList<BugReportImageChoice> Images { get; }

    /// <summary>
    /// "Attach screenshot"：画像ごとのチェックと連動する（全部なら true、どれもなければ false、一部なら null）。押すと全部を入れる／外す。
    /// 一部のときに押すと全部を入れる（CheckBox は null から false にするので、ここで向きを変える）。
    /// </summary>
    public bool? IncludeScreenshots
    {
        get => Images.All(i => i.IsSelected) ? true : Images.Any(i => i.IsSelected) ? null : false;
        set
        {
            var select = value != false || IncludeScreenshots is null;
            foreach (var i in Images) i.IsSelected = select;
        }
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSubmit), nameof(CanSubmitNow))] private string _issueTitle = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private bool _includeLog = true;
    /// <summary>送り先（"https://github.com/owner/repo"。空なら保存だけ）。</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SubmitText))] private string _repositoryUrl;

    public override bool CanSubmit => IssueTitle.Trim().Length > 0;

    private static BitmapSource ToBitmap(byte[] png)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.StreamSource = new System.IO.MemoryStream(png);
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.DecodePixelWidth = 480;
        b.EndInit();
        b.Freeze();
        return b;
    }

    /// <summary>今のタブの接続先の git で `git version`（SSH がつながらないときに待ちすぎないよう 5 秒で諦める。取れなければ null）。</summary>
    private static async Task<string?> GitVersionAsync(Core.Git.GitProcess git, string workingDirectory, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var r = await git.RunAsync(new Core.Git.GitRequest(workingDirectory, ["version"]), cts.Token);
            var line = r.StandardOutput.Trim();
            return r.Succeeded && line.Length > 0 ? (line.StartsWith("git version ", StringComparison.Ordinal) ? line["git version ".Length..] : line) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is System.IO.IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    private async Task<BugReport> BuildAsync(CancellationToken ct)
    {
        var report = new BugReport { Title = IssueTitle.Trim(), Description = Description };
        report.Images.AddRange(Images.Where(i => i.IsSelected).Select(i => i.Image));
        var main = App.Current.MainWindow?.DataContext as MainViewModel;
        var tab = main?.SelectedTab;
        // パス・ユーザー名・PC の名前・メールアドレスは伏せる（#21）。今のタブのリポジトリが <repository>
        var repositories = new List<string>();
        if (tab is { IsManager: false }) repositories.Add(tab.Path);
        if (main is not null) repositories.AddRange(main.Tabs.Where(t => !t.IsManager).Select(t => t.Path));
        // ログには前に開いたリポジトリも出るので、ワークスペースと Repository Manager の一覧のものも伏せる
        repositories.AddRange(App.Settings.Workspaces.All.SelectMany(w => w.Repositories));
        IReadOnlyList<string> sourceFolders = [];
        try
        {
            var list = Core.Settings.RepositoryList.Load();
            repositories.AddRange(list.Repositories.Select(r => r.Path));
            sourceFolders = list.SourceDirectories;
        }
        catch (System.IO.IOException) { }
        var privacy = Core.Reporting.BugReportPrivacy.ForCurrentUser(repositories, sourceFolders);
        void Env(string k, string? v) { if (!string.IsNullOrEmpty(v)) report.Environment.Add(new(k, privacy.Mask(v))); }
        Env("GitKnife", Core.ProductInfo.Version);
        Env("OS", Environment.OSVersion.VersionString);
        Env(".NET", Environment.Version.ToString());
        // 今のタブの接続先で使う git（WSL と SSH はその場所の git。Windows の git.exe ではない）と版
        var git = tab is { IsManager: false } ? tab.Git : main?.Git;
        if (git is not null)
        {
            Env("git", Core.Reporting.BugReportPrivacy.GitDescription(git.Host, git.Git.Path));
            Env("git version", await GitVersionAsync(git, tab is { IsManager: false } ? tab.Path : Environment.CurrentDirectory, ct));
        }
        Env("Theme", $"{App.Settings.Theme}{(App.Settings.FollowSystemTheme ? " (follow system)" : "")}");
        Env("Window", _activeWindowTitle);
        Env("Workspace", App.Settings.Workspaces.ActiveWorkspace);
        if (tab is { IsManager: false })
        {
            Env("Repository", Core.Reporting.BugReportPrivacy.RepositoryKind(tab.Path));
            Env("Branch", tab.CurrentBranchText);
        }
        Env("Time", report.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        if (IncludeLog && BugReport.ReadLogTail(Log.DefaultPath) is { } log) report.LogTail = privacy.Mask(log);
        return report;
    }

    public override async Task SubmitAsync(CancellationToken ct)
    {
        var report = await BuildAsync(ct);
        // 送り先の設定は送る前に覚える（送れなくても次に入れ直さなくてよい）
        // 入れたリポジトリは更新の送り先にもなる（同じリポジトリにリリースと Issue がある）。空なら保存だけ
        var s = App.Settings.BugReport;
        if (RepositoryUrl.Trim().Length == 0)
        {
            s.ServerUrl = "";
            s.Repository = "";
        }
        else if (Core.Distribution.ParseRepositoryUrl(RepositoryUrl) is { } r) App.Settings.SetRepository(r.ServerUrl, r.Repository);
        else Fail("Repository must be a URL like https://github.com/owner/repo.");
        App.SaveSettings();

        // もう一度押したときも保存は 1 回だけ
        _savedDirectory ??= await Task.Run(() => report.Save(), ct);
        Log.Info($"Bug report saved to {_savedDirectory}");
        if (s.ServerUrl.Length == 0)
        {
            Open(_savedDirectory);
            return;
        }
        var kind = (await ServerKinds.ResolveAsync(s.ServerUrl, ct)).OrGuess(s.ServerUrl);
        // Forgejo は先にサインインを確かめて API で作り、できた Issue を開く（#26）。サインインできなければブラウザの方式に戻す
        if (kind == ServerKind.Forgejo && await CreateWithApiAsync(report, s.ServerUrl, s.Repository, ct) is { } created)
        {
            Log.Info($"Bug report: created issue #{created.Number}");
            Open(created.HtmlUrl);
            return;
        }
        // 題名と本文を入れた New issue をブラウザで開く。画像と log.txt は保存したフォルダから貼ってもらう
        Log.Info($"Bug report: opening a new issue for {s.Repository} on {s.ServerUrl}");
        var url = report.NewIssueUrl(s.ServerUrl, s.Repository, kind, kind == ServerKind.Forgejo ? BugReport.MaxForgejoUrlLength : BugReport.MaxGitHubUrlLength);
        // 貼るものがあるときだけフォルダを開く（画像か、本文に入りきらなかったログ。そのときは本文が log.txt を案内する）
        if (report.Images.Count > 0 || url.Contains(BugReport.LogFileName, StringComparison.Ordinal)) Open(_savedDirectory);
        Open(url);
    }

    /// <summary>
    /// Forgejo の HTTPS で、Git の資格情報でサインインしてから API で Issue を作る（必要なら資格情報の画面を出す）。
    /// 資格情報が無い・通らない・作れないときは null（ブラウザの方式に戻す）。
    /// </summary>
    private async Task<CreatedIssue?> CreateWithApiAsync(BugReport report, string serverUrl, string repository, CancellationToken ct)
    {
        if (!Uri.TryCreate(serverUrl.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var server) || server.Scheme != Uri.UriSchemeHttps || server.UserInfo.Length != 0)
            return null;
        var repoPath = string.Join('/', repository.Trim().Trim('/').Split('/').Select(Uri.EscapeDataString));
        var credentials = new Core.Update.GitUpdateCredentials(Core.Git.GitExecutable.Resolve(App.Settings.GitInstancePath), new Uri(server, repoPath + ".git"), "bug reports");
        try
        {
            StatusIsWarning = false;
            StatusMessage = $"Signing in to {server.Host}...";
            using var client = new ForgejoIssueClient(serverUrl, repository, credentials);
            var issue = await client.SubmitAsync(report, interactive: true, ct);
            if (issue is null) Log.Info("Bug report: could not sign in; opening the new issue page in the browser instead");
            return issue;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.IO.IOException or InvalidOperationException or System.Text.Json.JsonException
                                   || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Warning($"Bug report: creating the issue failed ({ex.Message}); opening the new issue page in the browser instead");
            return null;
        }
        finally { StatusMessage = null; }
    }

    /// <summary>フッターに理由を出し、ダイアログは開いたままにする（DialogWindow は OperationCanceledException では閉じない）。</summary>
    private void Fail(string message)
    {
        StatusMessage = message;
        StatusIsWarning = true;
        throw new OperationCanceledException(message);
    }

    private static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warning($"Opening {target} failed: {ex.Message}"); }
    }
}
