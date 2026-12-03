# GitKnife

[English](README.md) | 日本語

Windows 向けの Git クライアント（C# / .NET 10 / WPF）。

- コミットグラフ、ブランチ、タグ、リモート、stash、サブモジュール、worktree を 1 つのウィンドウで扱う
- ローカルの変更を行・ハンク単位でステージ。左右に並べた diff とインラインの diff、画像の diff
- interactive rebase、マージの競合の解決、blame、ファイルの履歴、Git Flow
- カスタムコマンド、Issue トラッカーへのリンク、ワークスペース
- WSL 上や SSH 先のリポジトリ（それぞれの場所の git を使う）
- Git の操作はすべて git CLI で行う（インストーラに portable git を同梱）

## インストール

[Releases](../../releases) から `GitKnife-<版>-setup.exe` をダウンロードして実行する。GitKnife は 1 日に 1 回リリースを見て更新を確かめる（File > Check for Updates... で手動でも確かめられる）。

## ビルド

```sh
dotnet build                          # 全体をビルド
dotnet test                           # テストを実行
dotnet run --project src/GitKnife     # アプリを起動
pwsh tools/git/fetch-portable-git.ps1           # 同梱する git → vendor/portable-git（無ければ PATH の git を使う）
pwsh tools/installer/build-installer.ps1        # インストーラ → .work/installer/（Inno Setup 6 か 7 が要る）
```

## 構成

- `src/GitKnife.Core`：Git の操作（1 操作 1 クラス）、モデル、diff と競合のパーサ、グラフの配置、設定。UI には依存しない
- `src/GitKnife`：WPF のアプリ
- `src/GitKnife.AskPass`、`src/GitKnife.RI`：GIT_ASKPASS／認証の入力と、interactive rebase のエディタ役の補助プログラム
- `tests/GitKnife.Core.Tests`：xUnit のテスト

## バグの報告

アプリで Ctrl+Shift+F12 を押す。報告（スクリーンショット、環境、ログの末尾）が `%LocalAppData%\GitKnife\bug-reports` に保存され、本文を入れた新しい Issue がブラウザで開く。開いたフォルダからスクリーンショットを Issue にドラッグする。

## ライセンス

[MIT](LICENSE)
