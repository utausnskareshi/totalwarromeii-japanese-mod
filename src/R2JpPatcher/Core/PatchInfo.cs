using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace R2JpPatcher.Core
{
    /// <summary>
    /// 日本語化 pack の中に入れておく「このツールが作った pack である」ことの目印と、適用時の記録。
    ///
    /// 状態をゲームフォルダの外に持たず pack 自身に持たせることで、ツールを別の場所へ移したり
    /// ゲームを入れ直したりしても、「適用済みか」「何を元に作ったか」を正しく判定できる。
    /// </summary>
    /// <param name="Tool">作成したツールの名前。</param>
    /// <param name="ToolVersion">作成したツールの版。</param>
    /// <param name="DataVersion">使った訳文データの版。</param>
    /// <param name="GameVersion">訳文データが対象としたゲームの版(表示用)。</param>
    /// <param name="SourcePack">元にした pack のファイル名。</param>
    /// <param name="SourceSize">元にした pack のバイト数。</param>
    /// <param name="SourceSha256">元にした pack の SHA-256(小文字の 16 進)。</param>
    /// <param name="TranslatedRows">日本語に置き換えた行数。</param>
    /// <param name="UntranslatedRows">訳文がなく英語のまま残した行数。</param>
    /// <param name="StaleRows">原文が変わっていて英語のまま残した行数。</param>
    /// <param name="Fonts">日本語グリフを足したフォント数。</param>
    public sealed record PatchInfo(
        string Tool,
        string ToolVersion,
        string DataVersion,
        string GameVersion,
        string SourcePack,
        long SourceSize,
        string SourceSha256,
        int TranslatedRows,
        int UntranslatedRows,
        int StaleRows,
        int Fonts)
    {
        /// <summary>pack 内での目印ファイルのパス。ゲームはこのファイルを参照しない。</summary>
        public const string PackPath = @"r2jp\patch_info.json";

        /// <summary>目印ファイルの形式の版。</summary>
        public const int Format = 1;

        public const string ToolName = "R2JpPatcher";

        /// <summary>
        /// JSON 文字列にする。開発用の Python 実装と 1 バイトも違わない出力にするため、
        /// 項目の順序・改行・エスケープの規則を固定して自前で組み立てる。
        /// </summary>
        public string ToJson()
        {
            var lines = new[]
            {
                Member("format", Format),
                Member("tool", Tool),
                Member("toolVersion", ToolVersion),
                Member("dataVersion", DataVersion),
                Member("gameVersion", GameVersion),
                Member("sourcePack", SourcePack),
                Member("sourceSize", SourceSize),
                Member("sourceSha256", SourceSha256),
                Member("translatedRows", TranslatedRows),
                Member("untranslatedRows", UntranslatedRows),
                Member("staleRows", StaleRows),
                Member("fonts", Fonts),
            };
            return "{\n" + string.Join(",\n", lines) + "\n}\n";
        }

        /// <summary>pack に入れるバイト列(ASCII のみ)。</summary>
        public byte[] ToBytes() => Encoding.ASCII.GetBytes(ToJson());

        /// <summary>目印ファイルの内容を読む。</summary>
        /// <exception cref="FormatException">JSON として読めない、必要な項目がない、形式の版が違う。</exception>
        public static PatchInfo Parse(byte[] content)
        {
            object? parsed;
            try
            {
                parsed = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(content));
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is FormatException)
            {
                throw new FormatException("パッチ情報を JSON として読めません。", error);
            }

            if (!(parsed is Dictionary<string, object> values))
            {
                throw new FormatException("パッチ情報の形式が違います。");
            }

            var format = ReadInteger(values, "format");
            if (format != Format)
            {
                throw new FormatException($"パッチ情報の形式の版に対応していません (format = {format})。");
            }

            return new PatchInfo(
                ReadString(values, "tool"),
                ReadString(values, "toolVersion"),
                ReadString(values, "dataVersion"),
                ReadString(values, "gameVersion"),
                ReadString(values, "sourcePack"),
                ReadInteger(values, "sourceSize"),
                ReadString(values, "sourceSha256"),
                checked((int)ReadInteger(values, "translatedRows")),
                checked((int)ReadInteger(values, "untranslatedRows")),
                checked((int)ReadInteger(values, "staleRows")),
                checked((int)ReadInteger(values, "fonts")));
        }

        private static string ReadString(Dictionary<string, object> values, string key)
        {
            if (values.TryGetValue(key, out var value) && value is string text)
            {
                return text;
            }

            throw new FormatException($"パッチ情報に文字列の項目 {key} がありません。");
        }

        private static long ReadInteger(Dictionary<string, object> values, string key)
        {
            if (values.TryGetValue(key, out var value))
            {
                switch (value)
                {
                    case int number:
                        return number;
                    case long number:
                        return number;
                    case decimal number when number == decimal.Truncate(number):
                        return (long)number;
                }
            }

            throw new FormatException($"パッチ情報に整数の項目 {key} がありません。");
        }

        private static string Member(string name, long value) =>
            "  \"" + name + "\": " + value.ToString(CultureInfo.InvariantCulture);

        private static string Member(string name, string value) =>
            "  \"" + name + "\": \"" + Escape(value) + "\"";

        /// <summary>
        /// JSON の文字列として安全な形にする。" と \ はバックスラッシュを付け、
        /// 印字可能な ASCII 以外はすべて \uXXXX(小文字の 16 進 4 桁)にする。
        /// </summary>
        private static string Escape(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                if (c == '"' || c == '\\')
                {
                    builder.Append('\\').Append(c);
                }
                else if (c >= 0x20 && c <= 0x7E)
                {
                    builder.Append(c);
                }
                else
                {
                    builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
            }

            return builder.ToString();
        }
    }
}
