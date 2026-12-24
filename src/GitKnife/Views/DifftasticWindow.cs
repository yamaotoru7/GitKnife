using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using GitKnife.Core.Diff;
using GitKnife.Core.Git;
using GitKnife.Controls;
using GitKnife.ViewModels;
using GitKnife.Views.Dialogs;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace GitKnife.Views;

/// <summary>
/// 構文木で比べた diff（Difftastic）を左右に並べて見せる窓（実験）。ファイル全体を出し、変わった行に色を付け、変わったトークンを濃くする。
/// 保存済みの内容（blob）と作業フォルダのファイルを difft に渡すだけで、ステージ操作はできない。Esc で閉じる。
/// </summary>
internal sealed class DifftasticWindow : Window
{
    private readonly TextEditor _left = MakeEditor();
    private readonly TextEditor _right = MakeEditor();
    private readonly TextBlock _status = new() { Margin = new Thickness(20, 4, 20, 6), FontSize = 11 };
    private readonly Button _toggle = new() { Content = "構文 diff 表示中 · 行 diff に切替", IsEnabled = false, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(20, 4, 0, 4) };
    private bool _syncing;
    private DifftasticResult? _lineResult, _syntaxResult;
    private string _oldText = "", _newText = "", _path = "";
    private bool _showingSyntax;

    public static async void Open(Window? owner, RepositoryViewModel repo, FileDiff diff)
    {
        var exe = Difftastic.Locate(App.Settings.DifftasticPath);
        if (exe is null)
        {
            Alerts.ShowError("Difftastic", "difft.exe was not found.\nPut it in %LocalAppData%\\GitKnife\\tools\\ or on PATH, or set DifftasticPath in settings.json.");
            return;
        }
        var window = new DifftasticWindow(diff) { Owner = owner };
        window.Show();
        await window.LoadAsync(exe, repo, diff);
    }

    private DifftasticWindow(FileDiff diff)
    {
        Title = "Difftastic: " + diff.Path;
        Width = 1100;
        Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 26, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = WindowFrame.GlassThickness, CornerRadius = new CornerRadius(0) });
        SetResourceReference(BackgroundProperty, "Gk.Details.Background");
        SetResourceReference(ForegroundProperty, "Gk.Text");
        SetResourceReference(FontFamilyProperty, "Gk.UiFont");
        FontSize = 12.5;

        var root = new DockPanel();
        var bar = new DockPanel { Height = 26, LastChildFill = false };
        DockPanel.SetDock(bar, Dock.Top);
        var closePath = new System.Windows.Shapes.Path { Data = (Geometry)FindResource("Icon.Close"), StrokeThickness = 1 };
        closePath.SetResourceReference(StyleProperty, "Gk.IconPath");
        var close = new Button { Content = closePath };
        close.SetResourceReference(StyleProperty, "Gk.CloseCaptionButton");
        close.Click += (_, _) => Close();
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(new TextBlock { Text = Title, Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(bar);

        _status.Text = "Running difft...";
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Gk.Text.Dim");
        var footer = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(_toggle, Dock.Left);
        footer.Children.Add(_toggle);
        footer.Children.Add(_status);
        _toggle.Click += (_, _) => Display(!_showingSyntax);
        root.Children.Add(footer);

        var grid = new Grid { Margin = new Thickness(20, 0, 20, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var divider = new Border { Width = 1 };
        divider.SetResourceReference(Border.BackgroundProperty, "Gk.Splitter");
        Grid.SetColumn(_right, 2);
        Grid.SetColumn(divider, 1);
        grid.Children.Add(_left);
        grid.Children.Add(divider);
        grid.Children.Add(_right);
        root.Children.Add(grid);
        Content = new Border { Child = root, BorderThickness = new Thickness(0) }.With(b => b.SetResourceReference(Border.BorderBrushProperty, "Gk.Border"));

        _left.TextArea.TextView.ScrollOffsetChanged += (_, _) => Sync(_left, _right);
        _right.TextArea.TextView.ScrollOffsetChanged += (_, _) => Sync(_right, _left);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
    }

    private void Sync(TextEditor from, TextEditor to)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            var f = from.TextArea.TextView;
            var t = to.TextArea.TextView;
            if (Math.Abs(t.VerticalOffset - f.VerticalOffset) > 0.5) to.ScrollToVerticalOffset(f.VerticalOffset);
            if (Math.Abs(t.HorizontalOffset - f.HorizontalOffset) > 0.5) to.ScrollToHorizontalOffset(f.HorizontalOffset);
        }
        finally { _syncing = false; }
    }

    private static TextEditor MakeEditor()
    {
        var e = new TextEditor { IsReadOnly = true, ShowLineNumbers = true, FontSize = App.Settings.CodeEditorFontSize, HorizontalScrollBarVisibility = ScrollBarVisibility.Visible, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        e.SetResourceReference(Control.FontFamilyProperty, "Gk.CodeFont");
        e.SetResourceReference(Control.BackgroundProperty, "Gk.Diff.Background");
        e.SetResourceReference(Control.ForegroundProperty, "Gk.Text");
        e.SetResourceReference(Control.BorderBrushProperty, "Gk.Splitter");
        e.Options.EnableHyperlinks = false;
        e.Options.EnableEmailHyperlinks = false;
        return e;
    }

    private async Task LoadAsync(string exe, RepositoryViewModel repo, FileDiff diff)
    {
        try
        {
            var oldText = diff.IsNew ? "" : await ReadBlobAsync(repo, diff.OldIndex) ?? "";
            var newText = diff.IsDeleted ? "" : await ReadBlobAsync(repo, diff.NewIndex) ?? await ReadWorkingFileAsync(repo, diff.NewPath) ?? "";
            (_oldText, _newText, _path) = (oldText, newText, diff.Path);
            var syntaxTask = Task.Run(() => Difftastic.RunAsync(exe, oldText, newText, diff.Path));
            _lineResult = await Task.Run(() => Difftastic.RunAsync(exe, oldText, newText, diff.Path, lineOnly: true));
            Display(false);
            _status.Text += "   (building syntax diff...)";
            _syntaxResult = await syntaxTask;
            _toggle.IsEnabled = true;
            Display(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            _status.Text = ex.Message;
            _left.Document = new TextDocument(ex.Message);
        }
    }

    private void Display(bool syntax)
    {
        var result = syntax ? _syntaxResult : _lineResult;
        if (result is null) return;
        _showingSyntax = syntax;
        _toggle.Content = syntax ? "構文 diff 表示中 · 行 diff に切替" : "行 diff 表示中 · 構文 diff に切替";
        var offset = _left.TextArea.TextView.VerticalOffset;
        Show(result, _oldText, _newText, _path);
        _left.ScrollToVerticalOffset(offset);
    }

    private void Show(DifftasticResult result, string oldText, string newText, string path)
    {
        var oldLines = oldText.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var newLines = newText.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var rows = result.Rows.Count > 0 ? result.Rows : Enumerable.Range(0, Math.Max(oldLines.Length, newLines.Length)).Select(i => new DifftasticRow(i < oldLines.Length ? i : null, i < newLines.Length ? i : null)).ToList();
        _left.Document = new TextDocument(string.Join("\n", rows.Select(r => r.Left is { } i && i < oldLines.Length ? oldLines[i] : "")));
        _right.Document = new TextDocument(string.Join("\n", rows.Select(r => r.Right is { } i && i < newLines.Length ? newLines[i] : "")));
        _left.SyntaxHighlighting = _right.SyntaxHighlighting = null;
        Attach(_left, rows, true, result);
        Attach(_right, rows, false, result);
        var syntax = SyntaxColors.For(path);
        _left.SyntaxHighlighting = _right.SyntaxHighlighting = syntax;
        var changed = rows.Count(r => (r.Left is { } l && result.LeftChanges.ContainsKey(l)) || (r.Right is { } rr && result.RightChanges.ContainsKey(rr)));
        _status.Text = result.Status == "unchanged"
            ? $"No syntactic changes ({result.Language})."
            : $"{result.Language}: {changed} changed line(s).   Esc: close";
    }

    private static void Attach(TextEditor editor, IReadOnlyList<DifftasticRow> rows, bool leftSide, DifftasticResult result)
    {
        var lineNumbers = rows.Select(r => leftSide ? r.Left : r.Right).ToList();
        var changes = leftSide ? result.LeftChanges : result.RightChanges;
        editor.TextArea.LeftMargins.Clear();
        editor.TextArea.TextView.BackgroundRenderers.Clear();
        editor.TextArea.TextView.LineTransformers.Clear();
        editor.TextArea.LeftMargins.Add(new NumberMargin(lineNumbers));
        editor.TextArea.TextView.BackgroundRenderers.Add(new RowRenderer(lineNumbers, changes, leftSide));
        editor.TextArea.TextView.LineTransformers.Add(new SpanColorizer(lineNumbers, changes, leftSide));
    }

    private static async Task<string?> ReadBlobAsync(RepositoryViewModel repo, string? sha)
    {
        if (string.IsNullOrEmpty(sha) || sha.All(c => c == '0')) return null;
        var r = await repo.Git.RunAsync(new GitRequest(repo.Path, ["cat-file", "blob", sha]) { BinaryOutput = true });
        return r.Succeeded && r.BinaryStandardOutput is { } bytes ? new System.Text.UTF8Encoding(false).GetString(bytes) : null;
    }

    private static async Task<string?> ReadWorkingFileAsync(RepositoryViewModel repo, string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var full = System.IO.Path.Combine(repo.Path, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        return await HostIO.RunAsync(() => HostFile.Exists(full) ? HostFile.ReadAllText(full) : null);
    }

    /// <summary>左右で対応した行の元の行番号（詰め物は空）。</summary>
    private sealed class NumberMargin(IReadOnlyList<int?> numbers) : ICSharpCode.AvalonEdit.Editing.AbstractMargin
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            var digits = Math.Max(2, (numbers.Max() ?? 0).ToString().Length + 1);
            return new Size(digits * 8 + 10, 0);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var tv = TextView;
            if (tv is null || !tv.VisualLinesValid) return;
            var brush = (TryFindResource("Gk.Text.Faint") as Brush) ?? Brushes.Gray;
            var typeface = new Typeface((FontFamily)tv.GetValue(TextBlock.FontFamilyProperty), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            foreach (var vl in tv.VisualLines)
            {
                var i = vl.FirstDocumentLine.LineNumber - 1;
                if (i < 0 || i >= numbers.Count || numbers[i] is not { } n) continue;
                var ft = new FormattedText((n + 1).ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, brush, VisualTreeHelper.GetDpi(tv).PixelsPerDip);
                dc.DrawText(ft, new Point(RenderSize.Width - 6 - ft.Width, vl.VisualTop - tv.VerticalOffset + 2));
            }
        }
    }

    private sealed class RowRenderer(IReadOnlyList<int?> numbers, IReadOnlyDictionary<int, IReadOnlyList<DifftasticSpan>> changes, bool leftSide) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext dc)
        {
            if (!textView.VisualLinesValid) return;
            var width = Math.Max(textView.ActualWidth, ((System.Windows.Controls.Primitives.IScrollInfo)textView).ExtentWidth) + textView.HorizontalOffset;
            foreach (var vl in textView.VisualLines)
            {
                var i = vl.FirstDocumentLine.LineNumber - 1;
                if (i < 0 || i >= numbers.Count) continue;
                string? key = numbers[i] is not { } n ? "Gk.Diff.Filler" : changes.ContainsKey(n) ? (leftSide ? "Gk.Diff.Removed" : "Gk.Diff.Added") : null;
                if (key is null || textView.TryFindResource(key) is not Brush brush) continue;
                dc.DrawRectangle(brush, null, new Rect(0, vl.VisualTop - textView.VerticalOffset, width, vl.Height));
            }
        }
    }

    private sealed class SpanColorizer(IReadOnlyList<int?> numbers, IReadOnlyDictionary<int, IReadOnlyList<DifftasticSpan>> changes, bool leftSide) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var i = line.LineNumber - 1;
            if (i < 0 || i >= numbers.Count || numbers[i] is not { } n || !changes.TryGetValue(n, out var spans)) return;
            if (CurrentContext.TextView.TryFindResource(leftSide ? "Gk.Diff.RemovedInline" : "Gk.Diff.AddedInline") is not Brush brush) return;
            foreach (var s in spans)
            {
                var start = line.Offset + Math.Min(s.Start, line.Length);
                var end = line.Offset + Math.Min(s.End, line.Length);
                if (end > start) ChangeLinePart(start, end, el => el.BackgroundBrush = brush);
            }
        }
    }
}
