using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace R2JpPatcher.Core
{
    /// <summary>見つかったゲームのインストール先。</summary>
    /// <param name="Directory">Rome2.exe のあるフォルダ。</param>
    /// <param name="DetectedBy">どの記録から見つけたか(ログ表示用)。</param>
    public sealed record GameInstallation(string Directory, string DetectedBy);

    /// <summary>検出の結果。</summary>
    /// <param name="Installation">見つかったインストール先。見つからなければ null。</param>
    /// <param name="Notes">調べた場所と、読めなかった記録などの経過(ログ表示用)。</param>
    public sealed record LocateResult(GameInstallation? Installation, IReadOnlyList<string> Notes);

    /// <summary>
    /// Epic Games 版 ROME II のインストール先を探す。
    ///
    ///   1. 新しい Epic Games Launcher の記録
    ///        レジストリ HKCU\Software\Epic Games\EpicGamesLauncher の AppDataPath が指すフォルダ
    ///        (既定は %LOCALAPPDATA%\com.epicgames.eglv2)にある installations.jsonl。
    ///        1 行 1 JSON の追記ログで、同じ installationId は後の行が有効。"deleted" の行は削除を表す。
    ///   2. 従来の Epic Games Launcher の記録
    ///        %ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item (JSON)。
    ///   3. どの記録でも、フォルダに Rome2.exe と data\local_en.pack が実在することを確認する。
    /// </summary>
    public static class GameLocator
    {
        /// <summary>Epic のカタログ上で ROME II を表す ID(インストール記録から確認した値)。</summary>
        public const string ArtifactId = "634a920ea3bb4aad8746b59c50603890";

        public const string CatalogNamespace = "47066f6d386e4097a112676b5858e5a6";

        public const string GameExecutable = "Rome2.exe";
        public const string DataDirectory = "data";
        public const string EnglishPack = "local_en.pack";

        /// <summary>開発時にインストール先を上書きするための環境変数。</summary>
        public const string OverrideVariable = "R2JP_GAME_DIR";

        private const string EpicRegistryKey = @"Software\Epic Games\EpicGamesLauncher";
        private const string JournalFileName = "installations.jsonl";

        /// <summary>
        /// フォルダが ROME II のインストール先として使える状態かを返す。
        /// 相対パスは受け付けない(記録が空のときに、たまたま今いるフォルダを調べてしまわないため)。
        /// </summary>
        public static bool IsGameDirectory(string directory)
        {
            try
            {
                return Path.IsPathRooted(directory)
                    && File.Exists(Path.Combine(directory, GameExecutable))
                    && File.Exists(Path.Combine(directory, DataDirectory, EnglishPack));
            }
            catch (ArgumentException)
            {
                // パスとして使えない文字を含む記録は、インストール先ではないものとして扱う
                return false;
            }
        }

        /// <summary>
        /// installations.jsonl の行の並びから、ROME II のインストール先候補を返す(純粋関数)。
        /// 壊れた行や ID のない行は読み飛ばす。ランチャーが書き込み途中でも探索を続けられるようにするため。
        /// </summary>
        public static IReadOnlyList<string> CandidatesFromJournal(IEnumerable<string> lines)
        {
            var serializer = new JavaScriptSerializer();
            // installationId → (最後に現れた順番, 記録)。後の行が前の行を上書きする
            var latest = new Dictionary<string, KeyValuePair<int, Dictionary<string, object>>>(StringComparer.Ordinal);
            var order = 0;
            foreach (var line in lines)
            {
                var text = line.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                if (!(TryDeserialize(serializer, text) is Dictionary<string, object> record)
                    || !(record.TryGetValue("installationId", out var idValue) && idValue is string id))
                {
                    continue; // 先頭のヘッダ行や壊れた行
                }

                if (record.TryGetValue("deleted", out var deleted) && deleted is bool isDeleted && isDeleted)
                {
                    latest.Remove(id);
                }
                else
                {
                    latest[id] = new KeyValuePair<int, Dictionary<string, object>>(order++, record);
                }
            }

            return latest.Values
                .OrderBy(pair => pair.Key)
                .Select(pair => pair.Value)
                .Where(IsRome2Record)
                .Select(record => record.TryGetValue("dir", out var dir) ? dir as string : null)
                .OfType<string>()
                .ToArray();
        }

        /// <summary>従来ランチャーの *.item の内容から、ROME II のインストール先候補を返す(純粋関数)。</summary>
        public static string? CandidateFromLegacyManifest(string json)
        {
            if (!(TryDeserialize(new JavaScriptSerializer(), json) is Dictionary<string, object> record))
            {
                return null;
            }

            var isRome2 = HasValue(record, "AppName", ArtifactId) || HasValue(record, "CatalogNamespace", CatalogNamespace);
            return isRome2 && record.TryGetValue("InstallLocation", out var location) ? location as string : null;
        }

        /// <summary>このパソコンから ROME II のインストール先を探す。</summary>
        /// <param name="overrideDirectory">コマンドラインで指定されたフォルダ。指定があれば記録より優先する。</param>
        public static LocateResult Locate(string? overrideDirectory = null)
        {
            var notes = new List<string>();

            var forced = !string.IsNullOrWhiteSpace(overrideDirectory)
                ? overrideDirectory
                : Environment.GetEnvironmentVariable(OverrideVariable);
            if (!string.IsNullOrWhiteSpace(forced))
            {
                // フォルダを明示されたときは、記録からの自動検出には進まない
                // (指定が間違っていたときに、意図しない別のフォルダを対象にしないため)
                var directory = forced!.Trim();
                var fullPath = TryGetFullPath(directory);
                if (fullPath != null && IsGameDirectory(fullPath))
                {
                    return new LocateResult(new GameInstallation(fullPath, "指定されたフォルダ"), notes);
                }

                notes.Add($"指定されたフォルダは ROME II のインストール先ではありません: {directory}");
                return new LocateResult(null, notes);
            }

            foreach (var journal in JournalPaths(notes))
            {
                foreach (var candidate in ReadCandidates(journal, notes, path => CandidatesFromJournal(ReadSharedLines(path))))
                {
                    if (IsGameDirectory(candidate))
                    {
                        return new LocateResult(new GameInstallation(candidate, "Epic Games Launcher のインストール記録"), notes);
                    }

                    notes.Add($"記録にあるフォルダにゲームが見つかりません: {candidate}");
                }
            }

            foreach (var manifestDirectory in LegacyManifestDirectories(notes))
            {
                foreach (var item in EnumerateFilesSafely(manifestDirectory, "*.item", notes))
                {
                    foreach (var candidate in ReadCandidates(item, notes, path => ToList(CandidateFromLegacyManifest(File.ReadAllText(path)))))
                    {
                        if (IsGameDirectory(candidate))
                        {
                            return new LocateResult(new GameInstallation(candidate, "Epic Games Launcher のインストール記録(旧形式)"), notes);
                        }

                        notes.Add($"記録にあるフォルダにゲームが見つかりません: {candidate}");
                    }
                }
            }

            return new LocateResult(null, notes);
        }

        private static bool IsRome2Record(Dictionary<string, object> record) =>
            HasValue(record, "artifactId", ArtifactId) || HasValue(record, "namespace", CatalogNamespace);

        private static bool HasValue(Dictionary<string, object> record, string key, string expected) =>
            record.TryGetValue(key, out var value) && value is string text && string.Equals(text, expected, StringComparison.OrdinalIgnoreCase);

        private static object? TryDeserialize(JavaScriptSerializer serializer, string json)
        {
            try
            {
                return serializer.DeserializeObject(json);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is FormatException)
            {
                // JSON として読めない行・ファイルは「記録なし」として扱う(呼び出し側が次の候補へ進む)。
                // FormatException は「\u」の後ろが 16 進数でないときに出る。記録にはほかのゲームの分も入っているので、
                // 関係のない 1 件が壊れているだけで、このツールが起動できなくなることのないようにする
                return null;
            }
        }

        private static IReadOnlyList<string> ToList(string? value) =>
            value == null ? Array.Empty<string>() : new[] { value };

        /// <summary>新しいランチャーの installations.jsonl がありそうな場所を、重複なしで返す。</summary>
        private static IReadOnlyList<string> JournalPaths(List<string> notes)
        {
            var directories = new List<string>();
            var fromRegistry = ReadRegistryString(Registry.CurrentUser, EpicRegistryKey, "AppDataPath", notes);
            if (!string.IsNullOrWhiteSpace(fromRegistry))
            {
                directories.Add(fromRegistry!);
            }

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local))
            {
                directories.Add(Path.Combine(local, "com.epicgames.eglv2"));
            }

            return directories
                .Select(directory => SafeCombine(directory, JournalFileName))
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>従来ランチャーの Manifests フォルダがありそうな場所を、重複なしで返す。</summary>
        private static IReadOnlyList<string> LegacyManifestDirectories(List<string> notes)
        {
            var directories = new List<string>();
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
                var fromRegistry = ReadRegistryString(machine, @"SOFTWARE\Epic Games\EpicGamesLauncher", "AppDataPath", notes);
                if (!string.IsNullOrWhiteSpace(fromRegistry))
                {
                    directories.Add(fromRegistry!);
                }
            }
            catch (Exception error) when (error is SecurityException || error is UnauthorizedAccessException || error is IOException)
            {
                notes.Add($"レジストリ(HKLM)を開けませんでした: {error.Message}");
            }

            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrEmpty(programData))
            {
                directories.Add(Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data"));
            }

            return directories
                .Select(directory => SafeCombine(directory, "Manifests"))
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static string? ReadRegistryString(RegistryKey root, string keyPath, string valueName, List<string> notes)
        {
            try
            {
                using var key = root.OpenSubKey(keyPath);
                return key?.GetValue(valueName) as string;
            }
            catch (Exception error) when (error is SecurityException || error is UnauthorizedAccessException || error is IOException)
            {
                notes.Add($"レジストリ {keyPath} を読めませんでした: {error.Message}");
                return null;
            }
        }

        /// <summary>相対パスを絶対パスに直す。パスとして使えない文字列なら null。</summary>
        private static string? TryGetFullPath(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException || error is SecurityException)
            {
                return null;
            }
        }

        private static string? SafeCombine(string directory, string name)
        {
            try
            {
                return Path.Combine(directory.Trim(), name);
            }
            catch (ArgumentException)
            {
                return null; // パスとして使えない値がレジストリに入っていた
            }
        }

        /// <summary>記録ファイルを読んで候補を返す。読めないときは経過に残して空を返す(次の記録を試すため)。</summary>
        private static IReadOnlyList<string> ReadCandidates(string path, List<string> notes, Func<string, IReadOnlyList<string>> read)
        {
            if (!File.Exists(path))
            {
                notes.Add($"記録がありません: {path}");
                return Array.Empty<string>();
            }

            try
            {
                var candidates = read(path);
                if (candidates.Count > 0)
                {
                    // 関係のないゲームの記録まで並べると読みにくいので、ROME II の記録があったときだけ残す
                    notes.Add($"記録を読みました: {path}(ROME II の候補 {candidates.Count} 件)");
                }

                return candidates;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SecurityException)
            {
                notes.Add($"記録を読めませんでした: {path} ({error.Message})");
                return Array.Empty<string>();
            }
        }

        private static IReadOnlyList<string> EnumerateFilesSafely(string directory, string pattern, List<string> notes)
        {
            if (!Directory.Exists(directory))
            {
                notes.Add($"記録がありません: {directory}");
                return Array.Empty<string>();
            }

            try
            {
                return Directory.GetFiles(directory, pattern).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SecurityException)
            {
                notes.Add($"フォルダを読めませんでした: {directory} ({error.Message})");
                return Array.Empty<string>();
            }
        }

        /// <summary>ランチャーが書き込み中でも読めるよう、共有を許可して全行を読む。</summary>
        private static IReadOnlyList<string> ReadSharedLines(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                lines.Add(line);
            }

            return lines;
        }
    }
}
