using System;
using System.Collections.Generic;
using R2JpPatcher.Formats;

namespace R2JpPatcher.Core
{
    /// <summary>置き換えの集計。</summary>
    /// <param name="Translated">日本語に置き換えた行数。</param>
    /// <param name="Untranslated">訳文がなく英語のまま残した行数。</param>
    /// <param name="Stale">訳文はあるが原文が変わっていて英語のまま残した行数。</param>
    /// <param name="Fonts">グリフを足したフォント数。</param>
    public sealed record PatchStats(int Translated, int Untranslated, int Stale, int Fonts)
    {
        public static PatchStats Empty { get; } = new PatchStats(0, 0, 0, 0);

        public PatchStats Add(PatchStats other) =>
            new PatchStats(Translated + other.Translated, Untranslated + other.Untranslated, Stale + other.Stale, Fonts + other.Fonts);
    }

    /// <summary>配布用データから、表ごとの訳文、フォントごとのグリフ、pack にそのまま足すファイルを取り出す窓口。</summary>
    public interface IPatchDataSource
    {
        /// <summary>表名(.loc のファイル名から拡張子を除いたもの)に対する訳文を返す。なければ null。</summary>
        IReadOnlyList<Translation>? FindTranslations(string table);

        /// <summary>フォント名(.cuf のファイル名から拡張子を除いたもの)に対するグリフを返す。なければ null。</summary>
        GlyphSet? FindGlyphSet(string fontName);

        /// <summary>
        /// pack にそのまま足すファイル(文字入りの画像を日本語で描き直したもの)を、パスの順(文字コード順)で返す。
        /// パスは pack 内パス(区切りは "\")。なければ空。
        /// </summary>
        IReadOnlyList<PackFileItem> ReadExtraFiles();
    }

    /// <summary>pack 内の 1 ファイルの処理結果。</summary>
    /// <param name="Path">pack 内パス。</param>
    /// <param name="Data">処理後の中身。</param>
    /// <param name="Changed">元と内容が変わったか(変わったファイルだけを上書き用 pack に入れる)。</param>
    /// <param name="Stats">このファイルの集計。</param>
    public sealed record PatchedFile(string Path, byte[] Data, bool Changed, PatchStats Stats);

    /// <summary>
    /// 英語版 pack の中のファイルと配布用データから、日本語化した中身を作る(入出力を伴わない純粋な処理)。
    ///
    ///   text\db\表名.loc : キーが訳文にあり、原文ハッシュも一致する行だけ日本語に置き換える
    ///   font\名前.cuf     : 配布用データのグリフを足す
    ///   それ以外           : 対象外
    ///
    /// 配布用データの「そのまま足すファイル」は、ここでは扱わない(PatchService.BuildPack が pack に加える)。
    /// </summary>
    public static class PatchBuilder
    {
        private const string LocPrefix = @"text\db\";
        private const string LocSuffix = ".loc";
        private const string FontPrefix = @"font\";
        private const string FontSuffix = ".cuf";

        /// <summary>pack 内パスがテキストの表なら表名を返す。そうでなければ null。</summary>
        public static string? GetTableName(string packPath) => StripAffixes(packPath, LocPrefix, LocSuffix);

        /// <summary>pack 内パスがフォントならフォント名を返す。そうでなければ null。</summary>
        public static string? GetFontName(string packPath) => StripAffixes(packPath, FontPrefix, FontSuffix);

        /// <summary>このパッチが書き換える可能性のあるファイルかどうか。</summary>
        public static bool IsTarget(string packPath) => GetTableName(packPath) != null || GetFontName(packPath) != null;

        /// <summary>pack 内の 1 ファイルを処理する。</summary>
        public static PatchedFile PatchFile(string path, byte[] content, IPatchDataSource data)
        {
            var table = GetTableName(path);
            if (table != null)
            {
                var translations = data.FindTranslations(table);
                if (translations == null)
                {
                    // 訳文のない表は解析せず、行数だけを「未訳」として数える
                    return new PatchedFile(path, content, false, new PatchStats(0, LocFile.CountEntries(content), 0, 0));
                }

                var (patched, stats) = TranslateLoc(LocFile.Parse(content, path), translations);
                return new PatchedFile(path, LocFile.Build(patched), stats.Translated > 0, stats);
            }

            var fontName = GetFontName(path);
            if (fontName != null)
            {
                var glyphSet = data.FindGlyphSet(fontName);
                if (glyphSet == null)
                {
                    return new PatchedFile(path, content, false, PatchStats.Empty);
                }

                var font = PatchFont(CufFile.Parse(content, path), glyphSet, fontName);
                return new PatchedFile(path, CufFile.Build(font), true, new PatchStats(0, 0, 0, 1));
            }

            return new PatchedFile(path, content, false, PatchStats.Empty);
        }

        /// <summary>.loc の行を訳文で置き換える。</summary>
        public static (LocTable Table, PatchStats Stats) TranslateLoc(LocTable table, IReadOnlyList<Translation> translations)
        {
            // 同じキーが原文違いで複数ある場合に備えて、キーごとに候補を並べておく
            var byKey = new Dictionary<string, List<Translation>>(StringComparer.Ordinal);
            foreach (var translation in translations)
            {
                if (!byKey.TryGetValue(translation.Key, out var candidates))
                {
                    candidates = new List<Translation>(1);
                    byKey.Add(translation.Key, candidates);
                }

                candidates.Add(translation);
            }

            var result = new List<LocEntry>(table.Entries.Count);
            int translated = 0, untranslated = 0, stale = 0;
            foreach (var entry in table.Entries)
            {
                if (!byKey.TryGetValue(entry.Key, out var candidates))
                {
                    untranslated++;
                    result.Add(entry);
                    continue;
                }

                var hash = TranslationFile.ComputeSourceHash(entry.Text);
                var match = candidates.Find(candidate => candidate.SourceHash == hash);
                if (match == null)
                {
                    // 訳文を作ったときと原文が違う(ゲームの更新など)。誤った訳を出さないよう英語のまま残す
                    stale++;
                    result.Add(entry);
                }
                else
                {
                    translated++;
                    result.Add(entry with { Text = match.Text });
                }
            }

            return (new LocTable(table.Version, result), new PatchStats(translated, untranslated, stale, 0));
        }

        /// <summary>フォントに日本語グリフを足す。行の高さが合わないデータは使わない。</summary>
        public static CufFont PatchFont(CufFont font, GlyphSet glyphSet, string name)
        {
            if (glyphSet.LineHeight != font.LineHeight)
            {
                throw new PatcherException(
                    $"フォント {name} の行の高さがグリフデータと合いません(ゲーム側 {font.LineHeight}、データ側 {glyphSet.LineHeight})。"
                    + "ゲームの更新でフォントが変わった可能性があります。");
            }

            return CufFile.AddGlyphs(font, glyphSet.Glyphs);
        }

        private static string? StripAffixes(string path, string prefix, string suffix)
        {
            if (path.Length <= prefix.Length + suffix.Length
                || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return path.Substring(prefix.Length, path.Length - prefix.Length - suffix.Length);
        }
    }
}
