using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace R2JpPatcher.Formats
{
    /// <summary>訳文 1 項目。</summary>
    /// <param name="Key">ゲームの .loc のキー。</param>
    /// <param name="SourceHash">英語原文のハッシュ(<see cref="TranslationFile.ComputeSourceHash"/>)。</param>
    /// <param name="Text">日本語の訳文。</param>
    public sealed record Translation(string Key, string SourceHash, string Text);

    /// <summary>
    /// 訳文ファイル(TSV)の読み込みと、原文の変更を検知するためのハッシュ。
    ///
    /// 1 行 1 項目で、タブ区切りの 3 列: キー / 原文ハッシュ / 訳文。
    ///   - 原文ハッシュは英語原文(UTF-16LE)の SHA-1 の先頭 8 桁。英語の原文そのものは持たない
    ///     (原作のテキストを配布物に含めないため)。
    ///   - 訳文中の改行・タブ・バックスラッシュは \n \t \\ と書く。
    ///   - 同じキーが原文違いで複数回現れてもよい(原作に、同じキーで本文が違う行があるため)。
    ///     キーと原文ハッシュの組が重複しているのはエラー。
    /// </summary>
    public static class TranslationFile
    {
        private const int HashLength = 8;

        /// <summary>TSV の文字列を訳文の並びにする。</summary>
        /// <param name="content">ファイルの内容。</param>
        /// <param name="origin">エラーメッセージに出すファイル名。</param>
        public static IReadOnlyList<Translation> Parse(string content, string origin)
        {
            var rows = new List<Translation>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var lines = content.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var number = i + 1;
                var line = lines[i];
                if (line.EndsWith("\r", StringComparison.Ordinal))
                {
                    line = line.Substring(0, line.Length - 1);
                }

                if (line.Length == 0)
                {
                    continue;
                }

                var columns = line.Split('\t');
                if (columns.Length != 3)
                {
                    throw new TranslationFormatException($"{origin}:{number}: 列数が 3 ではありません ({columns.Length} 列)");
                }

                var key = columns[0];
                var hash = columns[1];
                if (key.Length == 0 || !IsHash(hash))
                {
                    throw new TranslationFormatException($"{origin}:{number}: キーまたは原文ハッシュの形式が不正です");
                }

                if (!seen.Add(key + "\t" + hash))
                {
                    throw new TranslationFormatException($"{origin}:{number}: キーと原文ハッシュの組が重複しています: {key}");
                }

                rows.Add(new Translation(key, hash, Unescape(columns[2], origin, number)));
            }

            return rows;
        }

        /// <summary>英語原文の変更検知用ハッシュを返す(UTF-16LE の SHA-1 の先頭 8 桁、小文字の 16 進)。</summary>
        public static string ComputeSourceHash(string text)
        {
            // サロゲートが単独で入っていても値が変わらないよう、Encoding を使わず 2 バイトずつ並べる
            var bytes = new byte[text.Length * 2];
            for (var i = 0; i < text.Length; i++)
            {
                bytes[i * 2] = (byte)text[i];
                bytes[i * 2 + 1] = (byte)(text[i] >> 8);
            }

            using var sha1 = SHA1.Create();
            var digest = sha1.ComputeHash(bytes);
            var builder = new StringBuilder(HashLength);
            for (var i = 0; i < HashLength / 2; i++)
            {
                builder.Append(digest[i].ToString("x2"));
            }

            return builder.ToString();
        }

        /// <summary>\n \t \r \\ の書き方を元の文字に戻す。</summary>
        private static string Unescape(string text, string origin, int number)
        {
            if (text.IndexOf('\\') < 0)
            {
                return text;
            }

            var builder = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var current = text[i];
                if (current != '\\')
                {
                    builder.Append(current);
                    continue;
                }

                var next = i + 1 < text.Length ? text[i + 1] : '\0';
                switch (next)
                {
                    case '\\':
                        builder.Append('\\');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    default:
                        throw new TranslationFormatException($"{origin}:{number}: 不正なエスケープです (\\ の後ろが {(next == '\0' ? "行末" : next.ToString())})");
                }

                i++;
            }

            return builder.ToString();
        }

        private static bool IsHash(string value)
        {
            if (value.Length != HashLength)
            {
                return false;
            }

            foreach (var c in value)
            {
                var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isHex)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
