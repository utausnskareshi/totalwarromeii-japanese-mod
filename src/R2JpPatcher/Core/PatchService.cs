using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using R2JpPatcher.Formats;

namespace R2JpPatcher.Core
{
    /// <summary>ゲームフォルダの日本語化の状態。</summary>
    public enum PatchStatus
    {
        /// <summary>日本語化されていない(日本語化 pack がない)。</summary>
        NotPatched,

        /// <summary>このツールが作った日本語化 pack がある。</summary>
        Patched,

        /// <summary>同じ名前の、このツールが作ったものではないファイルがある。</summary>
        Foreign,
    }

    /// <summary>ゲームフォルダを調べた結果。</summary>
    /// <param name="Status">状態。</param>
    /// <param name="PackPath">日本語化 pack の置き場所。</param>
    /// <param name="Info">適用済みのときの記録。適用済みでも、記録を読めなかったときは null。</param>
    /// <param name="Detail">Foreign と判定した理由、または記録を読めなかった理由。</param>
    public sealed record PatchState(PatchStatus Status, string PackPath, PatchInfo? Info, string? Detail);

    /// <summary>適用済みの内容が、今のゲームと訳文データに対して古くなっていないかの判定。</summary>
    /// <param name="State">ゲームフォルダの状態。</param>
    /// <param name="SourceChanged">適用後にゲーム側の元データが変わった(ゲームの更新など)。</param>
    /// <param name="DataChanged">適用時と違う版の訳文データが手元にある。</param>
    /// <param name="SourceProblem">ゲーム側の元データを開けず、変わったかどうかを確かめられなかったときの理由。確かめられたら null。</param>
    public sealed record PatchAssessment(PatchState State, bool SourceChanged, bool DataChanged, PatcherException? SourceProblem = null)
    {
        /// <summary>適用し直したほうがよい状態か(内容が古い、または適用時の記録を読めない)。</summary>
        public bool NeedsReapply => State.Status == PatchStatus.Patched && (State.Info == null || SourceChanged || DataChanged);
    }

    /// <summary>ファイルの同一性を確かめるための大きさとハッシュ。</summary>
    public sealed record SourceFingerprint(long Size, string Sha256);

    /// <summary>進み具合の通知。</summary>
    /// <param name="Percent">0〜100。</param>
    /// <param name="Message">いま行っている作業。</param>
    public sealed record ProgressReport(int Percent, string Message);

    /// <summary>組み立てた日本語化 pack(まだ書き出していない)。</summary>
    public sealed record BuiltPack(PackHeader Header, IReadOnlyList<PackFileItem> Files, PatchInfo Info);

    /// <summary>適用の結果。</summary>
    public sealed record ApplyResult(PatchInfo Info, string PackPath, long PackSize);

    /// <summary>
    /// 日本語化の適用と復元。
    ///
    /// 方式: 英語版のテキストとフォントを日本語化したものと、文字入りの画像を日本語で描き直したものだけを入れた
    /// 「上書き用 pack」を data フォルダに 1 個追加する。ゲームに元からあるファイルは一切書き換えないので、
    /// 追加した pack を消せば適用前の状態に戻る。
    ///
    /// pack の名前について: ROME II は、実行ファイルに内蔵された公式 pack 名の一覧にある名前の pack だけを
    /// 無条件で読み込む(それ以外は MOD 扱いになり、ゲーム内オプションの設定や、強制終了後に出る
    /// 警告ウィンドウでの選択によっては読み込まれなくなる)。そこで、一覧にあるが製品版には存在しない
    /// rome_test.pack という名前を使う。
    ///
    /// pack の種別について: 同じパスのファイルは、種別が後の pack のもの(release → patch → mod → movie の順)が使われる。
    /// テキストとフォントは release 型の local_en.pack にあるので patch 型でも上書きできるが、UI の画像は
    /// patch 型の data_rome2.pack にあり、同じ patch 型の pack では上書きできない(実機で確認済み)。
    /// そこで種別を movie にする。公式名の pack は、movie 型でもゲーム内オプションに関係なく読み込まれる。
    /// 以前の版が作った patch 型の pack も、目印で見分けて「元に戻す」「適用し直す」ができる。
    /// </summary>
    public static class PatchService
    {
        /// <summary>追加する日本語化 pack のファイル名。</summary>
        public const string PatchPackName = "rome_test.pack";

        /// <summary>書き出し途中のファイルに付ける接尾辞。完成してから本来の名前に変える。</summary>
        private const string TempSuffix = ".r2jp-tmp";

        /// <summary>目印ファイルとして読む最大サイズ。これより大きければ別物とみなす。</summary>
        private const uint MaxInfoSize = 64 * 1024;

        /// <summary>空き容量の見積もりに足す余裕。</summary>
        private const long FreeSpaceMargin = 32L * 1024 * 1024;

        private const int ErrorHandleDiskFull = 0x27;
        private const int ErrorDiskFull = 0x70;

        public static string GetPatchPackPath(string gameDirectory) =>
            Path.Combine(gameDirectory, GameLocator.DataDirectory, PatchPackName);

        public static string GetSourcePackPath(string gameDirectory) =>
            Path.Combine(gameDirectory, GameLocator.DataDirectory, GameLocator.EnglishPack);

        /// <summary>ゲームフォルダが日本語化済みかどうかを調べる。</summary>
        /// <exception cref="PatcherException">日本語化 pack はあるが開けない(使用中、権限なし)。</exception>
        public static PatchState Inspect(string gameDirectory)
        {
            var packPath = GetPatchPackPath(gameDirectory);
            if (Directory.Exists(packPath))
            {
                return new PatchState(PatchStatus.Foreign, packPath, null, "同じ名前のフォルダがあります。");
            }

            if (!File.Exists(packPath))
            {
                return new PatchState(PatchStatus.NotPatched, packPath, null, null);
            }

            try
            {
                // ゲームが起動中でも状態だけは読めるよう、他のプロセスの読み書きを妨げない
                using var stream = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var index = PackFile.ReadIndex(stream, packPath);
                var marker = index.Entries.FirstOrDefault(entry => string.Equals(entry.Path, PatchInfo.PackPath, StringComparison.OrdinalIgnoreCase));
                if (marker == null)
                {
                    return new PatchState(PatchStatus.Foreign, packPath, null, "このツールの目印が入っていません。");
                }

                // 目印があれば、このツール(別の版を含む)が作った pack とみなす。
                // 記録の中身を読めなくても「元に戻す」はできるようにしておく(新しい版のツールで適用した場合など)。
                if (marker.Size > MaxInfoSize)
                {
                    return new PatchState(PatchStatus.Patched, packPath, null, "適用時の記録が想定より大きく、読めません。");
                }

                try
                {
                    var info = PatchInfo.Parse(PackFile.ReadEntry(stream, marker, packPath));
                    return new PatchState(PatchStatus.Patched, packPath, info, null);
                }
                catch (Exception error) when (error is FormatException || error is OverflowException)
                {
                    return new PatchState(PatchStatus.Patched, packPath, null, error.Message);
                }
            }
            catch (DataFormatException error)
            {
                return new PatchState(PatchStatus.Foreign, packPath, null, error.Message);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new PatcherException($"日本語化の状態を確認できませんでした。次のファイルを開けません。\n{packPath}\n\n{error.Message}", PatcherErrorKind.General, error);
            }
        }

        /// <summary>状態に加えて、適用済みの内容が古くなっていないかを調べる。</summary>
        /// <param name="gameDirectory">ゲームのフォルダ。</param>
        /// <param name="manifest">手元の訳文データの目録。訳文データがなければ null。</param>
        /// <remarks>
        /// 英語版の pack を開けなくても例外にはせず、理由を SourceProblem に入れて返す。
        /// 「元に戻す」には英語版の pack が要らないので、ゲームの更新中などでも戻せるようにするため。
        /// </remarks>
        /// <exception cref="PatcherException">日本語化 pack はあるが開けない(使用中、権限なし)。</exception>
        public static PatchAssessment Assess(string gameDirectory, PatchManifest? manifest)
        {
            var state = Inspect(gameDirectory);
            if (state.Status != PatchStatus.Patched || state.Info == null)
            {
                return new PatchAssessment(state, false, false);
            }

            var sourcePath = GetSourcePackPath(gameDirectory);
            var sourceChanged = false;
            PatcherException? sourceProblem = null;
            try
            {
                // 大きさが同じときだけハッシュを計算する(違えば内容も違う)
                sourceChanged = new FileInfo(sourcePath).Length != state.Info.SourceSize
                    || !string.Equals(ComputeFingerprint(sourcePath).Sha256, state.Info.SourceSha256, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                sourceProblem = new PatcherException($"ゲームのデータを確認できませんでした。\n{sourcePath}\n\n{error.Message}", PatcherErrorKind.General, error);
            }

            var dataChanged = manifest != null && !string.Equals(manifest.DataVersion, state.Info.DataVersion, StringComparison.Ordinal);
            return new PatchAssessment(state, sourceChanged, dataChanged, sourceProblem);
        }

        /// <summary>ファイルの大きさと SHA-256 を求める。</summary>
        public static SourceFingerprint ComputeFingerprint(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            return ComputeFingerprint(stream);
        }

        /// <summary>開いているファイルの大きさと SHA-256 を、先頭から読んで求める。</summary>
        private static SourceFingerprint ComputeFingerprint(FileStream stream)
        {
            stream.Position = 0;
            using var sha256 = SHA256.Create();
            var digest = sha256.ComputeHash(stream);
            var builder = new StringBuilder(digest.Length * 2);
            foreach (var value in digest)
            {
                builder.Append(value.ToString("x2"));
            }

            return new SourceFingerprint(stream.Length, builder.ToString());
        }

        /// <summary>ゲーム本体(Rome2.exe)が起動中かどうか。</summary>
        public static bool IsGameRunning()
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameLocator.GameExecutable));
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        /// <summary>
        /// 英語版の pack と訳文データから、日本語化 pack の中身を組み立てる(ゲームフォルダへは書き込まない)。
        /// 変更のあったファイルだけを元の並び順で入れ、訳文データの「そのまま足すファイル」をパスの順に続け、
        /// 最後に目印ファイルを加える。
        /// </summary>
        /// <exception cref="PatcherException">適用できる訳文が 1 行もない、フォントの形が違うなど。</exception>
        public static BuiltPack BuildPack(string sourcePackPath, IPatchDataSource data, PatchManifest manifest, string toolVersion, IProgress<ProgressReport>? progress = null)
        {
            progress?.Report(new ProgressReport(2, "ゲームのデータを確認しています…"));

            // 開いたまま指紋の計算と読み取りを続けて行い、そのあいだに内容が書き換わらないようにする
            using var stream = OpenSourcePack(sourcePackPath);
            var fingerprint = ComputeFingerprint(stream);
            var index = PackFile.ReadIndex(stream, sourcePackPath);
            var targets = index.Entries.Where(entry => PatchBuilder.IsTarget(entry.Path)).ToList();

            var files = new List<PackFileItem>();
            var stats = PatchStats.Empty;
            for (var i = 0; i < targets.Count; i++)
            {
                var entry = targets[i];
                var patched = PatchBuilder.PatchFile(entry.Path, PackFile.ReadEntry(stream, entry, sourcePackPath), data);
                stats = stats.Add(patched.Stats);
                if (patched.Changed)
                {
                    files.Add(new PackFileItem(patched.Path, patched.Data));
                }

                var label = PatchBuilder.GetFontName(entry.Path) != null ? "フォントに日本語の文字を追加しています…" : "テキストを日本語に置き換えています…";
                progress?.Report(new ProgressReport(5 + 85 * (i + 1) / targets.Count, label));
            }

            if (stats.Translated == 0)
            {
                throw new PatcherException(
                    "訳文を 1 行も適用できませんでした。ゲームの版が訳文データの対象"
                    + (manifest.GameVersion.Length > 0 ? $"({manifest.GameVersion})" : string.Empty)
                    + "と合っていない可能性があります。");
            }

            var info = new PatchInfo(
                PatchInfo.ToolName,
                toolVersion,
                manifest.DataVersion,
                manifest.GameVersion,
                Path.GetFileName(sourcePackPath),
                fingerprint.Size,
                fingerprint.Sha256,
                stats.Translated,
                stats.Untranslated,
                stats.Stale,
                stats.Fonts);
            files.AddRange(data.ReadExtraFiles());
            files.Add(new PackFileItem(PatchInfo.PackPath, info.ToBytes()));

            // 作成日時は元の pack と同じ値にして、同じ入力からは常に同じ pack ができるようにする
            var header = new PackHeader(PackType.Movie, 0, index.Header.Timestamp, Array.Empty<string>());
            return new BuiltPack(header, files, info);
        }

        /// <summary>英語版の pack を読むために開く(開いているあいだは、ほかのソフトは書き込めない)。</summary>
        private static FileStream OpenSourcePack(string path)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new PatcherException(
                    $"ゲームのデータを読めませんでした。Epic Games Launcher がゲームの更新や検証をしているときは、終わってからもう一度実行してください。\n{path}\n\n{error.Message}",
                    PatcherErrorKind.General,
                    error);
            }
        }

        /// <summary>日本語化する(日本語化 pack を作ってゲームの data フォルダに置く)。</summary>
        /// <param name="gameDirectory">ゲームのフォルダ。</param>
        /// <param name="dataPath">訳文データ(r2jp-data.zip)のパス。</param>
        /// <param name="toolVersion">このツールの版(記録用)。</param>
        /// <param name="progress">進み具合の通知先。</param>
        /// <param name="isGameRunning">ゲームが起動中かを返す関数。省略時は実際のプロセスを調べる(テストで差し替えるための引数)。</param>
        public static ApplyResult Apply(
            string gameDirectory,
            string dataPath,
            string toolVersion,
            IProgress<ProgressReport>? progress = null,
            Func<bool>? isGameRunning = null)
        {
            using var gate = EnterOperation(gameDirectory);
            var packPath = GetPatchPackPath(gameDirectory);
            var sourcePath = GetSourcePackPath(gameDirectory);
            if (!File.Exists(sourcePath))
            {
                throw new PatcherException($"ゲームの英語データが見つかりません。\n{sourcePath}\n\nEpic Games Launcher でゲームのファイルを検証してください。");
            }

            EnsureNotForeign(gameDirectory);
            EnsureGameNotRunning(isGameRunning);

            using var data = PatchDataArchive.Open(dataPath);
            EnsureFreeSpace(packPath, new FileInfo(sourcePath).Length + data.UncompressedSize + FreeSpaceMargin);

            var built = BuildPack(sourcePath, data, data.Manifest, toolVersion, progress);
            var tempPath = packPath + TempSuffix;
            long packSize;
            try
            {
                progress?.Report(new ProgressReport(92, "日本語化したデータを書き出しています…"));
                SafeFile.Delete(tempPath); // 前回の残りがあれば、読み取り専用でも消してから書く
                using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    PackFile.Write(output, built.Header, built.Files);
                    output.Flush(flushToDisk: true);
                    packSize = output.Length;
                }

                progress?.Report(new ProgressReport(97, "書き出した内容を確認しています…"));
                VerifyWrittenPack(tempPath, built);

                // 組み立てているあいだ(数秒)に、ほかのソフトが同じ名前のファイルを置いたかもしれないので確かめ直す
                EnsureNotForeign(gameDirectory);

                // 完成したものを本来の名前にする。途中で失敗しても、中途半端な pack がゲームに読まれることも、
                // 適用済みの pack が失われることもない
                SafeFile.Replace(tempPath, packPath);
            }
            catch (Exception error)
            {
                // 失敗したら作業用のファイルを片付ける。片付けにも失敗したときは、その旨を元のエラーに添えて伝える
                var leftoverProblem = DeleteLeftover(tempPath);
                if (error is IOException || error is UnauthorizedAccessException)
                {
                    throw TranslateWriteError(error, packPath, leftoverProblem);
                }

                if (leftoverProblem != null)
                {
                    var kind = error is PatcherException patcherError ? patcherError.Kind : PatcherErrorKind.General;
                    throw new PatcherException(error.Message + "\n\n" + leftoverProblem, kind, error);
                }

                throw;
            }

            progress?.Report(new ProgressReport(100, "日本語化が完了しました。"));
            return new ApplyResult(built.Info, packPath, packSize);
        }

        /// <summary>元に戻す(このツールが追加した日本語化 pack を消す)。</summary>
        /// <param name="gameDirectory">ゲームのフォルダ。</param>
        /// <param name="isGameRunning">ゲームが起動中かを返す関数。省略時は実際のプロセスを調べる(テストで差し替えるための引数)。</param>
        /// <returns>pack を消したら true。もともと日本語化されていなければ false。</returns>
        public static bool Revert(string gameDirectory, Func<bool>? isGameRunning = null)
        {
            using var gate = EnterOperation(gameDirectory);
            var state = Inspect(gameDirectory);
            switch (state.Status)
            {
                case PatchStatus.Foreign:
                    throw new PatcherException(ForeignFileMessage(state.PackPath), PatcherErrorKind.ForeignFile);
                case PatchStatus.NotPatched:
                    DeleteLeftoversOrThrow(state.PackPath);
                    return false;
            }

            EnsureGameNotRunning(isGameRunning);
            try
            {
                SafeFile.Delete(state.PackPath);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw TranslateWriteError(error, state.PackPath, null);
            }

            DeleteLeftoversOrThrow(state.PackPath);
            return true;
        }

        /// <summary>
        /// 前回の処理が途中で止まって(強制終了や停電)残った、作業用のファイルを片付ける。
        /// 別のウィンドウが処理中なら、書き出している最中のファイルかもしれないので触らない。
        /// </summary>
        /// <returns>動作記録に残す文言。片付けるものがなければ null。</returns>
        public static string? CleanUpLeftover(string gameDirectory)
        {
            var leftovers = LeftoverPaths(GetPatchPackPath(gameDirectory)).Where(File.Exists).ToArray();
            if (leftovers.Length == 0)
            {
                return null;
            }

            using var gate = OperationLock.TryEnter(gameDirectory);
            return gate == null
                ? null
                : string.Join("\n", leftovers.Select(path => DeleteLeftover(path) ?? $"前回の処理の途中で残っていた作業用のファイルを削除しました。\n{path}"));
        }

        /// <summary>処理が途中で止まったときに残りうる、作業用のファイル(書き出し途中のものと、置き換えの間どけておいたもの)。</summary>
        private static string[] LeftoverPaths(string packPath) => new[] { packPath + TempSuffix, packPath + SafeFile.AsideSuffix };

        /// <summary>このフォルダを書き換える権利を取る。別のウィンドウが処理中なら例外にする。</summary>
        private static OperationLock EnterOperation(string gameDirectory) =>
            OperationLock.TryEnter(gameDirectory)
            ?? throw new PatcherException("このツールの別のウィンドウで処理中です。終わってから、もう一度実行してください。");

        /// <summary>同じ名前の、このツールが作ったものではないファイルがあれば、上書きしないよう例外にする。</summary>
        private static void EnsureNotForeign(string gameDirectory)
        {
            var state = Inspect(gameDirectory);
            if (state.Status == PatchStatus.Foreign)
            {
                throw new PatcherException(ForeignFileMessage(state.PackPath), PatcherErrorKind.ForeignFile);
            }
        }

        private static void EnsureGameNotRunning(Func<bool>? isGameRunning)
        {
            if ((isGameRunning ?? IsGameRunning)())
            {
                throw new PatcherException("ゲームが起動中です。ゲームを終了してから、もう一度実行してください。", PatcherErrorKind.GameRunning);
            }
        }

        private static void EnsureFreeSpace(string targetPath, long requiredBytes)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath))!;

            // 調べられない場所(null)なら、書き込んだときのエラーに任せる
            if (SafeFile.GetAvailableFreeSpace(directory) is long available && available < requiredBytes)
            {
                throw new PatcherException(
                    $"ゲームのフォルダがあるドライブの空き容量が足りません(必要: 約 {ToMegabytes(requiredBytes)} MB、空き: {ToMegabytes(available)} MB)。\n{directory}",
                    PatcherErrorKind.DiskFull);
            }
        }

        /// <summary>書き出した pack を読み直して、意図した内容になっているかを確かめる。</summary>
        internal static void VerifyWrittenPack(string path, BuiltPack built)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            PackIndex index;
            try
            {
                index = PackFile.ReadIndex(stream, path);
            }
            catch (PackFormatException error)
            {
                throw new PatcherException($"書き出した pack を読み直せませんでした。ディスクに問題がある可能性があります。\n{error.Message}", PatcherErrorKind.General, error);
            }

            var matches = index.Header.Type == built.Header.Type
                && index.Entries.Count == built.Files.Count
                && index.Entries.Zip(built.Files, (entry, file) => entry.Path == file.Path && entry.Size == file.Data.Length).All(same => same);
            if (!matches)
            {
                throw new PatcherException("書き出した pack の内容が想定と一致しません。ディスクに問題がある可能性があります。");
            }

            var marker = index.Entries[index.Entries.Count - 1];
            var written = PackFile.ReadEntry(stream, marker, path);
            if (!written.SequenceEqual(built.Info.ToBytes()))
            {
                throw new PatcherException("書き出した pack の記録が想定と一致しません。ディスクに問題がある可能性があります。");
            }
        }

        /// <summary>書き出し途中のファイルを消す。消せなかったときは理由を返す(元のエラーに添えるため)。</summary>
        private static string? DeleteLeftover(string tempPath)
        {
            try
            {
                SafeFile.Delete(tempPath);
                return null;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                return $"作業用のファイルを削除できませんでした。手動で削除してください。\n{tempPath}\n({error.Message})";
            }
        }

        private static void DeleteLeftoversOrThrow(string packPath)
        {
            var problems = LeftoverPaths(packPath).Select(DeleteLeftover).OfType<string>().ToArray();
            if (problems.Length > 0)
            {
                throw new PatcherException(string.Join("\n\n", problems));
            }
        }

        /// <summary>書き込み・削除の失敗を、対処の分かるメッセージに直す。</summary>
        internal static PatcherException TranslateWriteError(Exception error, string packPath, string? leftoverProblem)
        {
            var suffix = leftoverProblem == null ? string.Empty : "\n\n" + leftoverProblem;
            if (error is UnauthorizedAccessException)
            {
                return new PatcherException(
                    $"ゲームのフォルダに書き込む権限がありません。\n{Path.GetDirectoryName(packPath)}{suffix}",
                    PatcherErrorKind.AccessDenied,
                    error);
            }

            var code = error.HResult & 0xFFFF;
            if (code == ErrorDiskFull || code == ErrorHandleDiskFull)
            {
                return new PatcherException($"ディスクの空き容量が足りず、書き込めませんでした。\n{packPath}{suffix}", PatcherErrorKind.DiskFull, error);
            }

            return new PatcherException(
                $"ファイルを書き換えられませんでした。ゲームやほかのソフトが使用中でないか確認してください。\n{packPath}\n\n{error.Message}{suffix}",
                PatcherErrorKind.General,
                error);
        }

        private static string ForeignFileMessage(string packPath) =>
            "日本語化に使うファイル名と同じ名前の、このツールが作ったものではないファイルがあります。\n"
            + packPath
            + "\n\n安全のため、このファイルには手を加えません。心当たりがなければ、このファイルを別の場所へ移してからもう一度実行してください。";

        private static long ToMegabytes(long bytes) => (bytes + 1024 * 1024 - 1) / (1024 * 1024);
    }
}
