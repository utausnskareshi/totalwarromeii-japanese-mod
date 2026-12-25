using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;
using R2JpPatcher.Core;
using R2JpPatcher.Formats;

namespace R2JpPatcher.Ui
{
    /// <summary>
    /// パッチツールの画面。
    ///
    /// 大きなボタンが 1 つあり、日本語化されていなければ「日本語化する」、日本語化済みなら「元に戻す」として働く。
    /// 時間のかかる処理は別スレッドで行い、画面は進み具合の表示だけを受け持つ。
    /// </summary>
    internal sealed class MainForm : Form
    {
        private readonly GameInstallation _game;
        private readonly string _dataPath;
        private readonly string _toolVersion;
        private readonly FileLog _log;

        private readonly Label _dataValue = CreateValueLabel();
        private readonly Label _stateValue = CreateValueLabel();
        private readonly Label _guide = new Label();
        private readonly Button _mainButton = new Button();
        private readonly Button _reapplyButton = new Button();
        private readonly ProgressBar _progressBar = new ProgressBar();
        private readonly Label _progressLabel = new Label();
        private readonly TextBox _logBox = new TextBox();
        private readonly LinkLabel _refreshLink = new LinkLabel();

        /// <summary>手元の訳文データの目録。訳文データを読めなかったときは null。</summary>
        private PatchManifest? _manifest;

        /// <summary>訳文データを読めなかった理由。</summary>
        private string? _dataProblem;

        /// <summary>最後に調べたゲームフォルダの状態。調べられなかったときは null。</summary>
        private PatchAssessment? _assessment;

        /// <summary>状態を調べられなかった理由。</summary>
        private string? _stateProblem;

        private bool _busy;
        private bool _logProblemShown;

        public MainForm(GameInstallation game, string dataPath, string toolVersion, FileLog log)
        {
            _game = game;
            _dataPath = dataPath;
            _toolVersion = toolVersion;
            _log = log;
            BuildLayout();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Bounds = FitToWorkingArea(Bounds, Screen.FromControl(this).WorkingArea);
        }

        /// <summary>
        /// 拡大率が大きい画面や小さい画面でも、ウィンドウの下端が画面の外に出ないように、作業領域に収まる位置と大きさを返す。
        /// 縮めたぶんは動作記録の欄が小さくなり、ボタンや案内文はそのまま残る。
        /// </summary>
        internal static Rectangle FitToWorkingArea(Rectangle window, Rectangle workingArea)
        {
            var width = Math.Min(window.Width, workingArea.Width);
            var height = Math.Min(window.Height, workingArea.Height);
            return new Rectangle(
                Math.Max(workingArea.Left, Math.Min(window.Left, workingArea.Right - width)),
                Math.Max(workingArea.Top, Math.Min(window.Top, workingArea.Bottom - height)),
                width,
                height);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            AppendLog($"ツールの版: {_toolVersion}");
            AppendLog($"ゲームのフォルダ: {_game.Directory}({_game.DetectedBy}から検出)");
            await RefreshStateAsync(_mainButton);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                // 書き出しの途中で閉じると作業用のファイルが残るので、終わるまで待ってもらう
                MessageBox.Show(this, "処理が終わるまでお待ちください。", Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                e.Cancel = true;
            }

            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------
        // 画面の組み立て
        // ------------------------------------------------------------------

        private void BuildLayout()
        {
            SuspendLayout();

            // 96dpi を基準に寸法を書き、実際の画面の拡大率に合わせて自動で拡大させる
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            Text = Program.AppTitle;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 560);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 8,
                Padding = new Padding(18, 14, 18, 12),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (var row = 0; row < 7; row++)
            {
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            root.RowStyles.Insert(6, new RowStyle(SizeType.Percent, 100F)); // 動作記録の欄だけが残りの高さを使う

            var title = new Label
            {
                Text = "Total War: ROME II - Emperor Edition 日本語化パッチ",
                Font = new Font(Font.FontFamily, Font.SizeInPoints + 3F, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 10),
            };
            root.Controls.Add(title, 0, 0);

            var info = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                Margin = new Padding(0, 0, 0, 8),
            };
            info.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            AddInfoRow(info, "ゲーム", CreateValueLabel("Total War: ROME II - Emperor Edition(Epic Games 版)"));
            AddInfoRow(info, "インストール先", CreateValueLabel(_game.Directory));
            AddInfoRow(info, "訳文データ", _dataValue);
            AddInfoRow(info, "現在の状態", _stateValue);
            root.Controls.Add(info, 0, 1);

            _guide.AutoSize = true;
            _guide.UseMnemonic = false; // パスの中の & を、キー操作の印と解釈させない
            _guide.Dock = DockStyle.Fill;
            _guide.Margin = new Padding(0, 0, 0, 10);
            root.Controls.Add(_guide, 0, 2);

            _mainButton.Dock = DockStyle.Fill;
            _mainButton.Height = 54;
            _mainButton.Font = new Font(Font.FontFamily, Font.SizeInPoints + 4F, FontStyle.Bold);
            _mainButton.Margin = new Padding(0, 0, 0, 6);
            _mainButton.Enabled = false;
            _mainButton.Text = "確認しています…";
            _mainButton.Click += OnMainButtonClick;
            root.Controls.Add(_mainButton, 0, 3);

            _reapplyButton.Dock = DockStyle.Fill;
            _reapplyButton.Height = 32;
            _reapplyButton.Margin = new Padding(0, 0, 0, 6);
            _reapplyButton.Text = "適用し直す";
            _reapplyButton.Visible = false;
            _reapplyButton.Click += OnReapplyButtonClick;
            root.Controls.Add(_reapplyButton, 0, 4);

            var progressPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 1,
                Margin = new Padding(0, 4, 0, 6),
            };
            progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _progressBar.Dock = DockStyle.Fill;
            _progressBar.Height = 12;
            _progressBar.Margin = new Padding(0, 0, 0, 4);
            _progressLabel.AutoSize = true;
            _progressLabel.Text = " ";
            progressPanel.Controls.Add(_progressBar, 0, 0);
            progressPanel.Controls.Add(_progressLabel, 0, 1);
            root.Controls.Add(progressPanel, 0, 5);

            _logBox.Dock = DockStyle.Fill;
            _logBox.Multiline = true;
            _logBox.ReadOnly = true;
            _logBox.ScrollBars = ScrollBars.Vertical;
            _logBox.BackColor = SystemColors.Window;
            _logBox.TabStop = false;
            _logBox.Margin = new Padding(0, 0, 0, 6);
            root.Controls.Add(_logBox, 0, 6);

            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                Margin = new Padding(0),
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(
                new Label
                {
                    Text = $"非公式の日本語化パッチです。SEGA / Creative Assembly とは関係ありません。  v{_toolVersion}",
                    AutoSize = true,
                    ForeColor = SystemColors.GrayText,
                    Margin = new Padding(0, 3, 0, 0),
                },
                0,
                0);
            _refreshLink.Text = "状態を再確認";
            _refreshLink.AutoSize = true;
            _refreshLink.Margin = new Padding(0, 3, 0, 0);
            _refreshLink.LinkClicked += async (_, __) => await RefreshStateAsync(_refreshLink);
            footer.Controls.Add(_refreshLink, 1, 0);
            root.Controls.Add(footer, 0, 7);

            Controls.Add(root);
            ResumeLayout(false);
            PerformLayout();
        }

        private static Label CreateValueLabel(string text = "")
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 4),
                UseMnemonic = false, // パスの中の & を、キー操作の印と解釈させない
            };
        }

        private void AddInfoRow(TableLayoutPanel table, string caption, Label value)
        {
            var row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(
                new Label
                {
                    Text = caption,
                    AutoSize = true,
                    ForeColor = SystemColors.GrayText,
                    Margin = new Padding(0, 2, 14, 4),
                },
                0,
                row);
            table.Controls.Add(value, 1, row);
        }

        // ------------------------------------------------------------------
        // 状態の確認と表示
        // ------------------------------------------------------------------

        /// <summary>訳文データとゲームフォルダの状態を調べ直して、表示を更新する。</summary>
        /// <param name="focusTarget">終わったあとに、キーボードの操作先(フォーカス)を戻す部品。</param>
        private async Task RefreshStateAsync(Control focusTarget)
        {
            if (_busy)
            {
                return;
            }

            SetBusy(true, "状態を確認しています…");
            try
            {
                var snapshot = await Task.Run(() => LoadSnapshot(_game.Directory, _dataPath));
                _manifest = snapshot.Manifest;
                _dataProblem = snapshot.DataProblem?.Message;
                _assessment = snapshot.Assessment;
                _stateProblem = snapshot.StateProblem?.Message;
                if (snapshot.LeftoverNote != null)
                {
                    AppendLog("[片付け] " + snapshot.LeftoverNote);
                }

                if (snapshot.DataProblem != null)
                {
                    AppendLog("[訳文データ] " + Describe(snapshot.DataProblem));
                }

                if (snapshot.StateProblem != null)
                {
                    AppendLog("[状態の確認] " + Describe(snapshot.StateProblem));
                }

                if (snapshot.Assessment?.State.Detail is string detail)
                {
                    AppendLog("[状態の確認] " + detail);
                }

                if (snapshot.Assessment?.SourceProblem is PatcherException sourceProblem)
                {
                    AppendLog("[状態の確認] " + Describe(sourceProblem));
                }
            }
            finally
            {
                SetBusy(false, " ");
            }

            Render();
            RestoreFocus(focusTarget);
        }

        /// <summary>
        /// 画面に出す材料を 1 回ぶん集めたもの。問題は、動作記録に原因まで残せるよう例外のまま持つ。
        /// LeftoverNote は、前回の処理の残りを片付けた(または片付けられなかった)ことの記録。
        /// </summary>
        private sealed record Snapshot(
            PatchManifest? Manifest, PatcherException? DataProblem, PatchAssessment? Assessment, PatcherException? StateProblem, string? LeftoverNote);

        /// <summary>
        /// 前回の処理の残りを片付けてから、訳文データの目録とゲームフォルダの状態を読む(別スレッドで実行する)。
        /// 片方が読めなくても、もう片方の結果は使えるようにそれぞれの問題を別々に返す。
        /// </summary>
        private static Snapshot LoadSnapshot(string gameDirectory, string dataPath)
        {
            var leftoverNote = PatchService.CleanUpLeftover(gameDirectory);
            PatchManifest? manifest = null;
            PatcherException? dataProblem = null;
            try
            {
                using var data = PatchDataArchive.Open(dataPath);
                manifest = data.Manifest;
            }
            catch (PatcherException error)
            {
                dataProblem = error;
            }

            try
            {
                return new Snapshot(manifest, dataProblem, PatchService.Assess(gameDirectory, manifest), null, leftoverNote);
            }
            catch (PatcherException error)
            {
                return new Snapshot(manifest, dataProblem, null, error, leftoverNote);
            }
        }

        /// <summary>調べた状態に合わせて、文言とボタンを切り替える。</summary>
        private void Render()
        {
            _dataValue.Text = _manifest == null
                ? "読み込めません(r2jp-data.zip)"
                : $"版 {_manifest.DataVersion}" + (_manifest.GameVersion.Length > 0 ? $"(対象のゲーム: {_manifest.GameVersion})" : string.Empty);

            _reapplyButton.Visible = false;
            var assessment = _assessment;
            if (assessment == null)
            {
                _stateValue.Text = "確認できませんでした";
                _guide.Text = _stateProblem ?? string.Empty;
                _mainButton.Text = "操作できません";
                _mainButton.Enabled = false;
                return;
            }

            switch (assessment.State.Status)
            {
                case PatchStatus.NotPatched:
                    _stateValue.Text = "日本語化されていません(英語)";
                    _mainButton.Text = "日本語化する";
                    _mainButton.Enabled = _manifest != null;
                    _guide.Text = _manifest != null
                        ? "「日本語化する」を押すと、ゲームのテキストとフォントを日本語にします。ゲームに元からあるファイルは書き換えません。"
                        : (_dataProblem ?? "訳文データが見つからないため、日本語化できません。");
                    break;

                case PatchStatus.Patched:
                    var info = assessment.State.Info;
                    _stateValue.Text = info == null
                        ? "日本語化済み(適用時の記録を読めません)"
                        : $"日本語化済み(訳文データ 版 {info.DataVersion}、{info.TranslatedRows:N0} 行を日本語化)";
                    _mainButton.Text = "元に戻す";
                    _mainButton.Enabled = true;
                    _reapplyButton.Visible = assessment.NeedsReapply && _manifest != null;
                    _guide.Text = DescribePatched(assessment, _manifest == null ? _dataProblem : null);
                    break;

                default:
                    _stateValue.Text = "確認が必要です";
                    _mainButton.Text = "操作できません";
                    _mainButton.Enabled = false;
                    _guide.Text =
                        $"日本語化に使うファイル名({PatchService.PatchPackName})と同じ名前の、このツールが作ったものではないファイルがあります。"
                        + "安全のため操作できません。心当たりがなければ、そのファイルを別の場所へ移してから「状態を再確認」を押してください。\n"
                        + assessment.State.PackPath;
                    break;
            }
        }

        /// <summary>適用済みのときの案内文を作る。</summary>
        /// <param name="assessment">調べた状態。</param>
        /// <param name="dataProblem">訳文データを読めなかった理由。読めていれば null。</param>
        internal static string DescribePatched(PatchAssessment assessment, string? dataProblem)
        {
            var info = assessment.State.Info;
            if (info == null)
            {
                // このツールより新しい版で適用された場合など。pack を消すだけなので、元に戻すことはできる
                return "このツールとは別の版で日本語化されているようです。「元に戻す」を押すと、日本語化する前の状態に戻ります。"
                    + (dataProblem == null ? string.Empty : "\n" + dataProblem);
            }

            if (dataProblem != null)
            {
                // 訳文データがないと「適用し直す」は出せないので、戻せることと、読めなかった理由だけを伝える
                return "日本語化されています。「元に戻す」を押すと、日本語化する前の状態に戻ります。\n"
                    + "日本語化し直すための訳文データは使えません。\n" + dataProblem;
            }

            if (assessment.SourceProblem != null)
            {
                return "日本語化されています。「元に戻す」を押すと、日本語化する前の状態に戻ります。\n"
                    + "ゲームが更新されたかどうかは確認できませんでした。Epic Games Launcher が更新や検証をしているときは、終わってから「状態を再確認」を押してください。\n"
                    + assessment.SourceProblem.Message;
            }

            if (assessment.SourceChanged)
            {
                return "日本語化したあとでゲームが更新されたようです。「適用し直す」を押すと、今のゲームに合わせて日本語化し直します。「元に戻す」を押すと、日本語化する前の状態に戻ります。";
            }

            if (assessment.DataChanged)
            {
                return "適用済みのものと違う版の訳文データがあります。「適用し直す」を押すと、この訳文データで日本語化し直します。「元に戻す」を押すと、日本語化する前の状態に戻ります。";
            }

            var stale = info.StaleRows > 0 ? $"({info.StaleRows:N0} 行は原文が訳文データと違っていたため、英語のままです。)" : string.Empty;
            return "日本語化されています。「元に戻す」を押すと、日本語化する前の状態に戻ります。" + stale;
        }

        // ------------------------------------------------------------------
        // ボタンの処理
        // ------------------------------------------------------------------

        private async void OnMainButtonClick(object? sender, EventArgs e)
        {
            var assessment = _assessment;
            if (assessment == null || _busy)
            {
                return;
            }

            if (assessment.State.Status == PatchStatus.Patched)
            {
                await RunOperationAsync("元に戻しています…", _ => RevertAndDescribe(_game.Directory));
            }
            else if (assessment.State.Status == PatchStatus.NotPatched)
            {
                await RunApplyAsync();
            }
        }

        private async void OnReapplyButtonClick(object? sender, EventArgs e)
        {
            if (!_busy)
            {
                await RunApplyAsync();
            }
        }

        private Task RunApplyAsync()
        {
            var gameDirectory = _game.Directory;
            var dataPath = _dataPath;
            var toolVersion = _toolVersion;
            return RunOperationAsync("日本語化しています…", progress => ApplyAndDescribe(gameDirectory, dataPath, toolVersion, progress));
        }

        private static string ApplyAndDescribe(string gameDirectory, string dataPath, string toolVersion, IProgress<ProgressReport> progress)
        {
            var result = PatchService.Apply(gameDirectory, dataPath, toolVersion, progress);
            var stale = result.Info.StaleRows > 0
                ? $"\n({result.Info.StaleRows:N0} 行は原文が訳文データと違っていたため、英語のままです。)"
                : string.Empty;
            return $"日本語化が完了しました({result.Info.TranslatedRows:N0} 行)。{stale}\n\nEpic Games Launcher からゲームを起動してください。";
        }

        private static string RevertAndDescribe(string gameDirectory)
        {
            return PatchService.Revert(gameDirectory)
                ? "日本語化する前の状態に戻しました。"
                : "すでに日本語化する前の状態です。";
        }

        /// <summary>時間のかかる処理を別スレッドで実行し、結果やエラーを表示してから状態を調べ直す。</summary>
        /// <param name="startMessage">開始時に表示する文言。</param>
        /// <param name="work">処理の本体。完了時に表示する文言を返す。</param>
        private async Task RunOperationAsync(string startMessage, Func<IProgress<ProgressReport>, string> work)
        {
            SetBusy(true, startMessage);
            AppendLog(startMessage);
            string? completed = null;
            string? failed = null;
            PatcherException? accessDenied = null;
            try
            {
                // Progress は作られたスレッド(画面のスレッド)で通知を受け取る
                var progress = new Progress<ProgressReport>(report =>
                {
                    _progressBar.Value = Math.Max(_progressBar.Minimum, Math.Min(_progressBar.Maximum, report.Percent));
                    _progressLabel.Text = report.Message;
                });
                completed = await Task.Run(() => work(progress));
                AppendLog(completed);
            }
            catch (PatcherException error) when (error.Kind == PatcherErrorKind.AccessDenied && !IsAdministrator())
            {
                AppendLog("[エラー] " + Describe(error));
                accessDenied = error;
            }
            catch (PatcherException error)
            {
                AppendLog("[エラー] " + Describe(error));
                failed = error.Message;
            }
            catch (DataFormatException error)
            {
                AppendLog("[エラー] " + error);
                failed = "ゲームまたは訳文データの内容を読み取れませんでした。ゲームの版がこのツールの想定と違う可能性があります。\n\n" + error.Message;
            }
            catch (Exception error)
            {
                AppendLog("[エラー] " + error);
                failed = "処理の途中でエラーが発生しました。\n\n" + error.Message + $"\n\n詳細は次のファイルに記録しています。\n{_log.Path}";
            }
            finally
            {
                SetBusy(false, " ");
            }

            await RefreshStateAsync(_mainButton);

            // 結果の知らせは、処理中の表示を戻してから出す
            // (先に出すと、失敗を知らせている間も、後ろの画面が「日本語化しています…」のまま動いているように見える)
            if (completed != null)
            {
                MessageBox.Show(this, completed, Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (failed != null)
            {
                ShowError(failed);
            }
            else if (accessDenied != null)
            {
                OfferElevation(accessDenied);
            }
        }

        /// <summary>書き込む権限がなかったとき、管理者として起動し直すかを尋ねる。</summary>
        private void OfferElevation(PatcherException error)
        {
            var answer = MessageBox.Show(
                this,
                error.Message + "\n\nこのツールを管理者として起動し直しますか?",
                Program.AppTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                return;
            }

            try
            {
                // 別の管理者アカウントで昇格した場合はレジストリや AppData が別人のものになり自動検出できないので、
                // いま分かっているフォルダを引数で引き継ぐ
                var arguments = $"--game-dir {QuoteArgument(_game.Directory)} --data {QuoteArgument(_dataPath)}";
                using var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, arguments) { UseShellExecute = true, Verb = "runas" });
                Close();
            }
            catch (Win32Exception launchError)
            {
                // ユーザーアカウント制御の確認で「いいえ」を選んだ場合もここに来る
                AppendLog("[管理者として起動] " + launchError.Message);
                ShowError("管理者として起動できませんでした。\n\n" + launchError.Message);
            }
        }

        /// <summary>
        /// コマンドラインの 1 引数として渡せるように引用符で囲む。
        /// Windows の規則では、引用符の直前に並ぶ \ は 2 個で 1 個と解釈されるので、
        /// 末尾の \ を 2 倍にしておく(例: D:\Games\ → "D:\Games\\")。パスに引用符そのものは含まれない。
        /// </summary>
        private static string QuoteArgument(string value)
        {
            var trailing = value.Length - value.TrimEnd('\\').Length;
            return "\"" + value + new string('\\', trailing) + "\"";
        }

        private static bool IsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        // ------------------------------------------------------------------
        // 表示の補助
        // ------------------------------------------------------------------

        /// <summary>
        /// 処理中かどうかを切り替える。処理中は操作できないようにする。
        /// 処理が終わったあとのメインボタンの有効・無効は、状態を調べ直した結果から <see cref="Render"/> が決める。
        /// </summary>
        private void SetBusy(bool busy, string message)
        {
            _busy = busy;
            UseWaitCursor = busy;
            _reapplyButton.Enabled = !busy;
            _refreshLink.Enabled = !busy;
            _progressLabel.Text = message;
            if (busy)
            {
                _mainButton.Enabled = false;
                _progressBar.Value = 0;
            }
        }

        /// <summary>
        /// キーボードの操作先(フォーカス)を、押せる部品に戻す。
        /// 処理中は押せる部品をすべて無効にするので、フォーカスの行き場がなくなる。有効に戻しても自動では帰ってこないため、
        /// そのままでは Tab も Enter も効かず、キーボードだけでは操作できなくなる。
        /// </summary>
        /// <param name="target">戻したい部品。押せない状態になっていたら、いつでも押せる「状態を再確認」に戻す。</param>
        private void RestoreFocus(Control target)
        {
            ActiveControl = target.Enabled ? target : _refreshLink;
            if (CanFocus)
            {
                // 知らせの窓を出している間(CanFocus が false)は、その窓からフォーカスを奪わない。閉じたときに上の部品へ戻る
                ActiveControl.Focus();
            }
        }

        private void ShowError(string message)
        {
            MessageBox.Show(this, message, Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>例外のメッセージに、原因になった例外があればその内容も添える(動作記録用)。</summary>
        private static string Describe(Exception error)
        {
            return error.InnerException == null ? error.Message : $"{error.Message}\n原因: {error.InnerException}";
        }

        /// <summary>動作記録を画面とファイルの両方に残す。</summary>
        private void AppendLog(string message)
        {
            var time = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            _logBox.AppendText($"{time} {message.Replace("\n", Environment.NewLine + "         ")}{Environment.NewLine}");
            var problem = _log.TryAppend(message);
            if (problem != null && !_logProblemShown)
            {
                // ファイルに書けない理由は一度だけ画面に出す(以後も画面の記録は続く)
                _logProblemShown = true;
                _logBox.AppendText($"{time} {problem}{Environment.NewLine}");
            }
        }
    }
}
