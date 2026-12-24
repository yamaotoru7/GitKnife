using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GitKnife.Core.Diff;

/// <summary>片側の 1 行の中で変わった範囲（文字位置。End は含まない）。</summary>
public readonly record struct DifftasticSpan(int Start, int End);

/// <summary>左右の行の対応。片側だけのときはもう一方が null（詰め物）。行番号は 0 始まり。</summary>
public readonly record struct DifftasticRow(int? Left, int? Right);

/// <summary>difft の結果。<see cref="Status"/> が "unchanged" なら構文上の変更なし。</summary>
public sealed class DifftasticResult
{
    public string Status { get; init; } = "";
    public string Language { get; init; } = "";
    public IReadOnlyList<DifftasticRow> Rows { get; init; } = [];
    public IReadOnlyDictionary<int, IReadOnlyList<DifftasticSpan>> LeftChanges { get; init; } = new Dictionary<int, IReadOnlyList<DifftasticSpan>>();
    public IReadOnlyDictionary<int, IReadOnlyList<DifftasticSpan>> RightChanges { get; init; } = new Dictionary<int, IReadOnlyList<DifftasticSpan>>();
}

/// <summary>
/// 構文木で比べる diff（外部コマンド difft、Difftastic）。実験中の機能。
/// 2 つの内容を一時フォルダのファイルに書き（拡張子から言語が決まる）、`difft --display json` の結果を読む。
/// </summary>
public static class Difftastic
{
    public static string? Locate(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitKnife", "tools", "difft.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), "difft.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    public static async Task<DifftasticResult> RunAsync(string exe, string oldText, string newText, string fileName, CancellationToken ct = default, bool lineOnly = false)
    {
        var dir = Directory.CreateTempSubdirectory("gitknife-difft-");
        try
        {
            var name = Path.GetFileName(fileName);
            var oldPath = Path.Combine(dir.FullName, "old_" + name);
            var newPath = Path.Combine(dir.FullName, "new_" + name);
            var utf8 = new UTF8Encoding(false);
            await File.WriteAllTextAsync(oldPath, oldText, utf8, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(newPath, newText, utf8, ct).ConfigureAwait(false);

            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = dir.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = utf8,
                StandardErrorEncoding = utf8,
            };
            foreach (var a in new[] { "--display", "json", "--color", "never", Path.GetFileName(oldPath), Path.GetFileName(newPath) }) psi.ArgumentList.Add(a);
            if (lineOnly) { psi.ArgumentList.Insert(0, "--override"); psi.ArgumentList.Insert(1, "*:text"); }
            psi.Environment["DFT_UNSTABLE"] = "yes";
            // 既定の上限（300 万）だと、100KB ほどのファイルでも構文解析をやめて行単位の比較になる
            psi.Environment["DFT_GRAPH_LIMIT"] = "30000000";

            using var process = Process.Start(psi) ?? throw new InvalidOperationException("difft を起動できません。");
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var json = await stdout.ConfigureAwait(false);
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("difft が失敗しました：" + (await stderr.ConfigureAwait(false)).Trim());
            return Parse(json);
        }
        finally
        {
            try { dir.Delete(true); } catch (IOException) { }
        }
    }

    public static DifftasticResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var rows = new List<DifftasticRow>();
        if (root.TryGetProperty("aligned_lines", out var aligned))
            foreach (var pair in aligned.EnumerateArray())
                rows.Add(new DifftasticRow(Line(pair[0]), Line(pair[1])));

        var left = new Dictionary<int, IReadOnlyList<DifftasticSpan>>();
        var right = new Dictionary<int, IReadOnlyList<DifftasticSpan>>();
        if (root.TryGetProperty("chunks", out var chunks))
            foreach (var chunk in chunks.EnumerateArray())
                foreach (var line in chunk.EnumerateArray())
                {
                    Collect(line, "lhs", left);
                    Collect(line, "rhs", right);
                }

        return new DifftasticResult
        {
            Status = root.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "",
            Language = root.TryGetProperty("language", out var l) ? l.GetString() ?? "" : "",
            Rows = rows,
            LeftChanges = left,
            RightChanges = right,
        };

        static int? Line(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetInt32() : null;

        static void Collect(JsonElement line, string side, Dictionary<int, IReadOnlyList<DifftasticSpan>> into)
        {
            if (!line.TryGetProperty(side, out var d) || !d.TryGetProperty("line_number", out var n)) return;
            var spans = new List<DifftasticSpan>();
            if (d.TryGetProperty("changes", out var changes))
                foreach (var c in changes.EnumerateArray())
                    spans.Add(new DifftasticSpan(c.GetProperty("start").GetInt32(), c.GetProperty("end").GetInt32()));
            into[n.GetInt32()] = spans;
        }
    }
}
