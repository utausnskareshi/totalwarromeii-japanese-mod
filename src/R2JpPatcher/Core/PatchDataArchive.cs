using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using R2JpPatcher.Formats;

namespace R2JpPatcher.Core
{
    /// <summary>配布用データの目録(manifest.json)。</summary>
    /// <param name="DataVersion">訳文データの版。</param>
    /// <param name="GameVersion">作成時に対象としたゲームの版(表示用)。</param>
    /// <param name="Fonts">グリフを持っているフォント名。</param>
    /// <param name="Tables">訳文を持っている表名。</param>
    /// <param name="Files">pack にそのまま足すファイルのパス("/" 区切り)。</param>
    public sealed record PatchManifest(
        string DataVersion,
        string GameVersion,
        IReadOnlyList<string> Fonts,
        IReadOnlyList<string> Tables,
        IReadOnlyList<string> Files);

    /// <summary>
    /// 配布用データファイル(r2jp-data.zip)の読み込み。
    ///
    ///   manifest.json        形式の版、データの版、対象のゲームの版
    ///   glyphs/名前.r2g      フォント 1 個に足すグリフ。名前は .cuf の名前
    ///   text/表名.tsv        訳文。折り返し用のゼロ幅スペースは挿入済み
    ///   files/pack 内パス    日本語化 pack にそのまま足すファイル(文字入りの画像を日本語で描き直したもの)。無くてもよい
    ///
    /// 中身は自作の訳文と、自由なライセンスのフォントから描いた日本語グリフと画像だけで、原作のデータは含まない。
    /// 必要な項目をその都度取り出すので、全体を一度にメモリへ展開することはない。
    /// </summary>
    public sealed class PatchDataArchive : IPatchDataSource, IDisposable
    {
        /// <summary>このツールが読める形式の版。</summary>
        public const int SupportedFormat = 1;

        private const string ManifestName = "manifest.json";
        private const string GlyphDirectory = "glyphs/";
        private const string GlyphSuffix = ".r2g";
        private const string TextDirectory = "text/";
        private const string TextSuffix = ".tsv";
        private const string FileDirectory = "files/";

        /// <summary>このパッチがゲームのデータから作るファイルと、目印の置き場所。そのまま足すファイルはここへ置けない。</summary>
        private static readonly string[] ReservedPrefixes = { "text/", "font/", "r2jp/" };

        /// <summary>1 項目として読む最大サイズ(実際は最大でも数 MB)。壊れた zip で巨大なメモリを確保しないため。</summary>
        private const long MaxEntrySize = 256L * 1024 * 1024;

        private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly ZipArchive _archive;
        private readonly IReadOnlyDictionary<ZipArchiveEntry, uint> _checksums;
        private readonly string _path;

        // 名前(小文字)→ zip 内の項目。ゲーム側のファイル名と大文字小文字が違っても対応できるようにする
        private readonly Dictionary<string, ZipArchiveEntry> _glyphEntries;
        private readonly Dictionary<string, ZipArchiveEntry> _textEntries;

        // pack にそのまま足すファイル。パス("/" 区切り)の文字コード順
        private readonly List<KeyValuePair<string, ZipArchiveEntry>> _extraEntries;

        private PatchDataArchive(ZipArchive archive, IReadOnlyDictionary<ZipArchiveEntry, uint> checksums, string path)
        {
            _archive = archive;
            _checksums = checksums;
            _path = path;
            EnsureReasonableSizes();
            Manifest = ReadManifest();
            _glyphEntries = IndexEntries(archive, GlyphDirectory, GlyphSuffix);
            _textEntries = IndexEntries(archive, TextDirectory, TextSuffix);
            _extraEntries = IndexExtraEntries(archive, path);
            EnsureComplete();
            UncompressedSize = archive.Entries.Sum(entry => entry.Length);
        }

        public PatchManifest Manifest { get; }

        /// <summary>展開後の合計バイト数(必要な空き容量の見積もりに使う)。</summary>
        public long UncompressedSize { get; }

        /// <summary>配布用データを開く。</summary>
        /// <exception cref="PatcherException">ファイルがない、zip として読めない、形式の版が違う、目録にある項目が入っていない。</exception>
        public static PatchDataArchive Open(string path)
        {
            if (!File.Exists(path))
            {
                throw new PatcherException($"訳文データが見つかりません。\n{path}\n\n配布された ZIP を展開し直してください。", PatcherErrorKind.DataUnavailable);
            }

            // ZipArchive は開くのに失敗したとき渡されたストリームを閉じないので、ストリームも自分で後始末する
            FileStream? stream = null;
            ZipArchive? archive = null;
            try
            {
                stream = OpenFile(path);
                var checksums = ZipChecksum.ReadAll(stream);
                archive = new ZipArchive(stream, ZipArchiveMode.Read);
                return new PatchDataArchive(archive, MatchChecksums(archive, checksums), path);
            }
            catch (Exception error)
            {
                archive?.Dispose();
                stream?.Dispose();
                if (error is PatcherException)
                {
                    throw;
                }

                // 壊れ方によっては、ZipArchive から ArgumentException(項目名に使えない文字がある)など、
                // ファイルの読み書きとは関係のない種類の例外も出る。どれも「このファイルは使えない」という意味なので、
                // 種類を限らずに受け止める。ここから漏れると、訳文データが壊れているだけで「元に戻す」もできなくなる
                throw Damaged("訳文データを読めません。", path, error);
            }
        }

        public IReadOnlyList<Translation>? FindTranslations(string table)
        {
            if (!_textEntries.TryGetValue(table.ToLowerInvariant(), out var entry))
            {
                return null;
            }

            var bytes = ReadEntry(entry);
            string content;
            try
            {
                content = StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException error)
            {
                throw new TranslationFormatException($"{entry.FullName}: UTF-8 として読めません", error);
            }

            return TranslationFile.Parse(content, entry.FullName);
        }

        public GlyphSet? FindGlyphSet(string fontName)
        {
            return _glyphEntries.TryGetValue(fontName.ToLowerInvariant(), out var entry)
                ? GlyphData.Parse(ReadEntry(entry), entry.FullName)
                : null;
        }

        public IReadOnlyList<PackFileItem> ReadExtraFiles() =>
            _extraEntries.Select(pair => new PackFileItem(pair.Key.Replace('/', '\\'), ReadEntry(pair.Value))).ToArray();

        /// <summary>
        /// pack にそのまま足すファイルのパスとして使えるかどうか。
        /// 「/」区切りで 2 階層以上、各階層は英小文字・数字・「_」「-」「.」だけ(先頭と末尾は「.」以外)。
        /// 大文字小文字の扱いや並び順が実装によって変わらないよう、使える文字を絞ってある(Python 実装と同じ規則)。
        /// </summary>
        public static bool IsUsableExtraPath(string path)
        {
            var segments = path.Split('/');
            if (segments.Length < 2 || ReservedPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)))
            {
                return false;
            }

            return segments.All(segment =>
                segment.Length > 0
                && segment[0] != '.'
                && segment[segment.Length - 1] != '.'
                && segment.All(letter => (letter >= 'a' && letter <= 'z') || (letter >= '0' && letter <= '9') || letter == '_' || letter == '-' || letter == '.'));
        }

        public void Dispose() => _archive.Dispose();

        /// <summary>ファイルを開く。使用中や権限なしは「壊れている」のとは対処が違うので、理由をそのまま伝える。</summary>
        private static FileStream OpenFile(string path)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new PatcherException($"訳文データを開けません。\n{path}\n\n{error.Message}", PatcherErrorKind.DataUnavailable, error);
            }
        }

        /// <summary>ファイルが壊れているときの、対処の分かる例外を作る。</summary>
        private static PatcherException Damaged(string problem, string path, Exception? cause = null) =>
            new PatcherException(
                $"{problem}ファイルが壊れている可能性があります。配布された ZIP を展開し直してください。\n{path}",
                PatcherErrorKind.DataUnavailable,
                cause);

        /// <summary>目次から読んだ CRC-32 を、項目に結び付ける(どちらも目次の並び順)。</summary>
        private static IReadOnlyDictionary<ZipArchiveEntry, uint> MatchChecksums(ZipArchive archive, IReadOnlyList<uint> checksums)
        {
            if (archive.Entries.Count != checksums.Count)
            {
                throw new InvalidDataException($"zip の目次の項目数が合いません({archive.Entries.Count} と {checksums.Count})。");
            }

            return archive.Entries
                .Select((entry, index) => new KeyValuePair<ZipArchiveEntry, uint>(entry, checksums[index]))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
        }

        /// <summary>壊れた目次の大きさをそのまま信じて、巨大なメモリや空き容量を求めることのないようにする。</summary>
        private void EnsureReasonableSizes()
        {
            var tooLarge = _archive.Entries.FirstOrDefault(entry => entry.Length > MaxEntrySize);
            if (tooLarge != null)
            {
                throw Damaged($"訳文データの {tooLarge.FullName} が大きすぎます。", _path);
            }
        }

        private PatchManifest ReadManifest()
        {
            var entry = _archive.GetEntry(ManifestName) ?? throw Damaged("訳文データに manifest.json がありません。", _path);

            object? parsed;
            try
            {
                using var stream = new MemoryStream(ReadEntry(entry));
                using var reader = new StreamReader(stream, StrictUtf8);
                parsed = new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd());
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is FormatException || error is DecoderFallbackException)
            {
                throw Damaged("訳文データの manifest.json を読めません。", _path, error);
            }

            if (!(parsed is Dictionary<string, object> manifest))
            {
                throw Damaged("訳文データの manifest.json の形式が違います。", _path);
            }

            var format = manifest.TryGetValue("format", out var formatValue) && formatValue is int number ? number : -1;
            if (format != SupportedFormat)
            {
                throw new PatcherException(
                    $"この訳文データ(形式 {format})は、このツール(形式 {SupportedFormat})では扱えません。ツールとデータを同じ配布物のものに揃えてください。",
                    PatcherErrorKind.DataUnavailable);
            }

            return new PatchManifest(
                ReadString(manifest, "dataVersion"),
                ReadString(manifest, "gameVersion"),
                ReadStringList(manifest, "fonts"),
                ReadStringList(manifest, "tables"),
                ReadStringList(manifest, "files"));
        }

        /// <summary>
        /// 目録に挙がっている項目がすべて入っているかを確かめる。
        /// 作成が途中で止まって中身の欠けたデータを、気づかずに適用しないようにするため。
        /// </summary>
        private void EnsureComplete()
        {
            var lacking = Manifest.Fonts.Where(name => !_glyphEntries.ContainsKey(name.ToLowerInvariant())).Select(name => "フォント " + name)
                .Concat(Manifest.Tables.Where(name => !_textEntries.ContainsKey(name.ToLowerInvariant())).Select(name => "訳文 " + name))
                .Concat(Manifest.Files.Except(_extraEntries.Select(pair => pair.Key), StringComparer.Ordinal).Select(name => "ファイル " + name))
                .ToArray();
            if (lacking.Length > 0)
            {
                throw new PatcherException(
                    $"訳文データの中身が欠けています({lacking[0]} など {lacking.Length} 個)。配布された ZIP を展開し直してください。\n{_path}",
                    PatcherErrorKind.DataUnavailable);
            }
        }

        private static string ReadString(Dictionary<string, object> source, string key) =>
            source.TryGetValue(key, out var value) && value is string text ? text : string.Empty;

        private static IReadOnlyList<string> ReadStringList(Dictionary<string, object> source, string key) =>
            source.TryGetValue(key, out var value) && value is object[] items
                ? items.OfType<string>().ToArray()
                : Array.Empty<string>();

        private static Dictionary<string, ZipArchiveEntry> IndexEntries(ZipArchive archive, string directory, string suffix)
        {
            var result = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                if (name.Length > directory.Length + suffix.Length
                    && name.StartsWith(directory, StringComparison.Ordinal)
                    && name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    var key = name.Substring(directory.Length, name.Length - directory.Length - suffix.Length).ToLowerInvariant();
                    result[key] = entry;
                }
            }

            return result;
        }

        private static List<KeyValuePair<string, ZipArchiveEntry>> IndexExtraEntries(ZipArchive archive, string path)
        {
            var result = new List<KeyValuePair<string, ZipArchiveEntry>>();
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                if (!name.StartsWith(FileDirectory, StringComparison.Ordinal) || name.EndsWith("/", StringComparison.Ordinal))
                {
                    continue; // files/ の外の項目と、フォルダを表す項目
                }

                var packPath = name.Substring(FileDirectory.Length);
                if (!IsUsableExtraPath(packPath))
                {
                    throw Damaged($"訳文データの {name} は、日本語化に使えないパスです。", path);
                }

                result.Add(new KeyValuePair<string, ZipArchiveEntry>(packPath, entry));
            }

            result.Sort((left, right) => string.CompareOrdinal(left.Key, right.Key));
            for (var i = 1; i < result.Count; i++)
            {
                if (result[i].Key == result[i - 1].Key)
                {
                    throw Damaged($"訳文データに {FileDirectory}{result[i].Key} が 2 つあります。", path);
                }
            }

            return result;
        }

        /// <summary>1 項目を読み、内容が目次の CRC-32 と合うかを確かめて返す。空の項目は壊れているとみなす。</summary>
        private byte[] ReadEntry(ZipArchiveEntry entry)
        {
            try
            {
                if (entry.Length == 0)
                {
                    // 訳文データに空の項目は入れていない。目次の検査値と大きさがそろって 0 に化けると「正しい空の項目」に見え、
                    // その表の訳文がないものとして進んでしまうので、ここで気づけるようにする
                    throw new InvalidDataException("項目が空です。");
                }

                var buffer = new byte[(int)entry.Length];
                using var stream = entry.Open();
                var total = 0;
                while (total < buffer.Length)
                {
                    var read = stream.Read(buffer, total, buffer.Length - total);
                    if (read <= 0)
                    {
                        throw new InvalidDataException("項目の途中でデータが終わっています。");
                    }

                    total += read;
                }

                if (ZipChecksum.Compute(buffer) != _checksums[entry])
                {
                    throw new InvalidDataException("展開した内容が、記録されている CRC-32 と合いません。");
                }

                return buffer;
            }
            catch (Exception error) when (error is InvalidDataException || error is IOException)
            {
                throw Damaged($"訳文データの {entry.FullName} を読めません。", _path, error);
            }
        }
    }
}
