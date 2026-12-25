using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using R2JpPatcher.Core;
using R2JpPatcher.Formats;
using R2JpPatcher.Ui;

namespace R2JpPatcher
{
    /// <summary>
    /// パッチツールの入口。
    ///
    ///   1. ゲーム(Epic Games 版 ROME II)がインストールされているかを調べる。
    ///   2. 見つからなければ、その旨を表示して終了する。
    ///   3. 見つかれば、日本語化 / 元に戻す の画面を開く。
    /// </summary>
    internal static class Program
    {
        public const string AppTitle = "Total War: ROME II 日本語化パッチ";

        /// <summary>訳文データの既定のファイル名(exe と同じフォルダに置く)。</summary>
        public const string DataFileName = "r2jp-data.zip";

        private const string LogFileName = "R2JpPatcher.log";

        /// <summary>このツールの版("1.0.0" の形)。</summary>
        public static string ToolVersion
        {
            get
            {
                var version = typeof(Program).Assembly.GetName().Version ?? new Version(0, 0, 0);
                return $"{version.Major}.{version.Minor}.{version.Build}";
            }
        }

        [STAThread]
        private static int Main(string[] arguments)
        {
            var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            var log = new FileLog(Path.Combine(baseDirectory, LogFileName));

            CommandLineOptions options;
            string dataPath;
            try
            {
                options = CommandLineOptions.Parse(arguments);
                dataPath = options.ResolveDataPath(Path.Combine(baseDirectory, DataFileName));
            }
            catch (PatcherException error)
            {
                if (CommandLineOptions.IsWindowless(arguments))
                {
                    // 台本から呼ばれているので、窓を出すと、閉じる人がいないまま止まってしまう
                    PrepareConsole();
                    Console.Error.WriteLine(error.Message);
                }
                else
                {
                    MessageBox.Show(error.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                return 2;
            }

            if (options.BuildPackOutput != null)
            {
                return BuildPackOnly(options, dataPath, options.BuildPackOutput);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 想定していない例外でも、無言で落ちずに内容を伝えてから終了する
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => ReportFatalError(log, e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportFatalError(log, e.ExceptionObject as Exception);

            var located = GameLocator.Locate(options.GameDirectory);
            foreach (var note in located.Notes)
            {
                log.TryAppend("[検出] " + note);
            }

            if (located.Installation == null)
            {
                MessageBox.Show(
                    "Total War: ROME II - Emperor Edition(Epic Games 版)がインストールされていません。\n\n"
                    + "Epic Games Launcher でゲームをインストールしてから、もう一度このツールを起動してください。\n\n"
                    + "インストール済みなのにこの表示が出る場合は、付属の README の「うまくいかないとき」をご覧ください。",
                    AppTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return 1;
            }

            Application.Run(new MainForm(located.Installation, dataPath, ToolVersion, log));
            return 0;
        }

        /// <summary>
        /// 画面を出さずに日本語化 pack を指定の場所へ作る(開発・検証用)。
        /// ゲームのフォルダには何も書き込まない。結果は標準出力、エラーは標準エラーに出す。
        /// </summary>
        private static int BuildPackOnly(CommandLineOptions options, string dataPath, string outputPath)
        {
            PrepareConsole();
            try
            {
                var located = GameLocator.Locate(options.GameDirectory);
                if (located.Installation == null)
                {
                    Console.Error.WriteLine("ROME II のインストール先が見つかりません。--game-dir で指定してください。");
                    return 1;
                }

                var gameDirectory = located.Installation.Directory;
                var targetPath = CommandLineOptions.ResolveOutputPath(outputPath, gameDirectory);
                using var data = PatchDataArchive.Open(dataPath);
                var built = PatchService.BuildPack(PatchService.GetSourcePackPath(gameDirectory), data, data.Manifest, ToolVersion);

                var directory = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                WriteThenReplace(targetPath, output => PackFile.Write(output, built.Header, built.Files));
                Console.Out.WriteLine(
                    $"{targetPath}: {built.Files.Count} ファイル / 日本語 {built.Info.TranslatedRows} 行 / 訳文なし {built.Info.UntranslatedRows} 行 / "
                    + $"原文変更 {built.Info.StaleRows} 行 / フォント {built.Info.Fonts} 個");
                return 0;
            }
            catch (Exception error) when (error is PatcherException || error is DataFormatException || error is IOException || error is UnauthorizedAccessException)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }

        /// <summary>標準出力と標準エラーを、呼び出し元のコンソールやファイルに正しく出せるようにする。</summary>
        private static void PrepareConsole()
        {
            AttachParentConsoleIfNeeded();
            UseUtf8WhenRedirected();
        }

        /// <summary>隣に書いてから本来の名前に変える。途中で失敗しても、書きかけのファイルを残さない。</summary>
        private static void WriteThenReplace(string path, Action<Stream> write)
        {
            var tempPath = path + ".tmp";
            try
            {
                using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    write(output);
                }

                SafeFile.Replace(tempPath, path);
            }
            catch
            {
                SafeFile.Delete(tempPath);
                throw;
            }
        }

        private static void ReportFatalError(FileLog log, Exception? error)
        {
            var detail = error?.ToString() ?? "(詳細不明)";
            var logProblem = log.TryAppend("[致命的なエラー] " + detail);
            MessageBox.Show(
                "予期しないエラーが発生したため終了します。\n\n"
                + (error?.Message ?? "(詳細不明)")
                + "\n\n"
                + (logProblem ?? $"詳細は次のファイルに記録しました。\n{log.Path}"),
                AppTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Environment.Exit(3);
        }

        /// <summary>
        /// 出力先がパイプやファイルのときは UTF-8 で書く(受け取る側が文字コードを決め打ちできるように)。
        /// コンソールに直接出すときは、コンソール側の設定を変えないよう既定のままにする。
        /// </summary>
        private static void UseUtf8WhenRedirected()
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            if (Console.IsOutputRedirected)
            {
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
            }

            if (Console.IsErrorRedirected)
            {
                Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
            }
        }

        /// <summary>
        /// ウィンドウアプリは既定ではコンソールに何も出せないので、出力先がまだ無いときだけ
        /// 起動元のコンソールにつなぐ(パイプなどに出力先が設定済みならそのまま使う)。
        /// </summary>
        private static void AttachParentConsoleIfNeeded()
        {
            const int StandardOutputHandle = -11;
            var handle = GetStdHandle(StandardOutputHandle);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                AttachConsole(AttachParentProcess);
            }
        }

        private const uint AttachParentProcess = 0xFFFFFFFF;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int standardHandle);
    }
}
