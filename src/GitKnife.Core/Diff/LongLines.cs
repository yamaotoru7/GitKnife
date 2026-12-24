namespace GitKnife.Core.Diff;

/// <summary>
/// 極端に長い行（改行の無い JSON や minify した JS など）の扱い。
/// エディタはそういう行を丸ごと組み立てて色を付けるので UI が止まる。表示する文字数を切り詰め、
/// 長い行があるときは構文ハイライトと行内の差分強調をやめる。
/// </summary>
public static class LongLines
{
    /// <summary>これより長い行は切り詰め、構文ハイライトをやめる。</summary>
    public const int Limit = 10_000;

    public static bool IsTooLong(string? line) => line is not null && line.Length > Limit;

    public static bool AnyTooLong(IEnumerable<string?> lines) => lines.Any(IsTooLong);

    /// <summary>複数行のテキストに長い行があるか。</summary>
    public static bool AnyTooLong(string? text)
    {
        if (text is null || text.Length <= Limit) return false;
        var start = 0;
        while (start < text.Length)
        {
            var end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            if (end - start > Limit) return true;
            start = end + 1;
        }
        return false;
    }

    /// <summary>長い行を Limit 文字で切り、残りの文字数を書き添える。短い行はそのまま。</summary>
    public static string Shorten(string line)
    {
        if (line.Length <= Limit) return line;
        var cut = Limit;
        if (char.IsHighSurrogate(line[cut - 1])) cut--;   // サロゲートペアを割らない
        return $"{line[..cut]} … ({line.Length - cut:N0} more characters not shown)";
    }

    /// <summary>複数行のテキストの長い行をそれぞれ切り詰める（改行は \n と \r\n をそのまま残す）。</summary>
    public static string ShortenText(string text)
    {
        if (!AnyTooLong(text)) return text;
        var sb = new System.Text.StringBuilder(text.Length > Limit * 4 ? Limit * 4 : text.Length);
        var start = 0;
        while (start <= text.Length)
        {
            var end = text.IndexOf('\n', start);
            var last = end < 0;
            if (last) end = text.Length;
            var lineEnd = end > start && text[end - 1] == '\r' ? end - 1 : end;
            sb.Append(Shorten(text[start..lineEnd]));
            if (last) break;
            sb.Append(text, lineEnd, end - lineEnd + 1);   // \r\n か \n
            start = end + 1;
        }
        return sb.ToString();
    }
}
