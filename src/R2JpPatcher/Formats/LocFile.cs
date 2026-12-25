using System;
using System.Collections.Generic;
using System.IO;

namespace R2JpPatcher.Formats
{
    /// <summary>.loc の 1 行。</summary>
    /// <param name="Key">キー(例: "uied_component_texts_localised_string_...")。</param>
    /// <param name="Text">画面に出る本文。</param>
    /// <param name="Flag">原作では全行 1。意味は不明なので、読んだ値をそのまま書き戻す。</param>
    public sealed record LocEntry(string Key, string Text, byte Flag);

    /// <summary>.loc 1 ファイルの内容。</summary>
    public sealed record LocTable(uint Version, IReadOnlyList<LocEntry> Entries);

    /// <summary>
    /// .loc(ゲーム内テキストの表)の読み書き。
    ///
    /// 形式(英語版の 191 ファイルを読み書き往復してバイト一致を確認済み):
    ///   FF FE            BOM
    ///   "LOC" 00         マジック
    ///   u32              バージョン(1)
    ///   u32              行数
    ///   各行: u16 文字数 + UTF-16LE のキー / u16 文字数 + UTF-16LE の本文 / u8 フラグ
    ///
    /// 文字数は UTF-16 のコード単位数。サロゲートが単独で現れても壊さないよう、
    /// 文字列への変換は Encoding を使わず 2 バイトずつ自前で行う。
    /// </summary>
    public static class LocFile
    {
        private static readonly byte[] Prefix = { 0xFF, 0xFE, (byte)'L', (byte)'O', (byte)'C', 0x00 };
        private const int HeaderSize = 6 + 8;
        private const int MinimumEntrySize = 5; // 1 行は最低 5 バイト(文字数 2 + 文字数 2 + フラグ 1)
        private const int MaxUnits = 0xFFFF; // 文字数は u16 で持つ

        /// <summary>.loc のバイト列を構造に分解する。</summary>
        /// <param name="data">ファイルの内容。</param>
        /// <param name="name">エラーメッセージに出すファイル名。</param>
        public static LocTable Parse(byte[] data, string name)
        {
            if (!HasPrefix(data))
            {
                throw new LocFormatException($".loc のマジックが一致しません: {name}");
            }

            var reader = new ByteReader(data, Prefix.Length, data.Length - Prefix.Length, message => new LocFormatException($"{name}: {message}"));
            var version = reader.ReadUInt32("バージョン");
            var count = reader.ReadUInt32("行数");

            // 1 行の長さには下限があるので、残りの長さで行数を検証できる
            if (count > (uint)(reader.Remaining / MinimumEntrySize))
            {
                throw new LocFormatException($".loc の行数がファイルの長さに対して大きすぎます: {name} ({count} 行)");
            }

            var entries = new List<LocEntry>((int)count);
            for (uint i = 0; i < count; i++)
            {
                var key = ReadString(reader, $"{i} 行目のキー");
                var text = ReadString(reader, $"{i} 行目の本文");
                var flag = reader.ReadByte($"{i} 行目のフラグ");
                entries.Add(new LocEntry(key, text, flag));
            }

            if (reader.Remaining != 0)
            {
                throw new LocFormatException($".loc の末尾に余分なデータがあります: {name} ({reader.Remaining} バイト)");
            }

            return new LocTable(version, entries);
        }

        /// <summary>構造から .loc のバイト列を組み立てる。</summary>
        public static byte[] Build(LocTable table)
        {
            using var stream = new MemoryStream();
            stream.Write(Prefix, 0, Prefix.Length);
            WriteUInt32(stream, table.Version);
            WriteUInt32(stream, (uint)table.Entries.Count);
            foreach (var entry in table.Entries)
            {
                WriteString(stream, entry.Key);
                WriteString(stream, entry.Text);
                stream.WriteByte(entry.Flag);
            }

            return stream.ToArray();
        }

        /// <summary>
        /// 中身を解析せずに、ヘッダに書かれた行数だけを返す。
        /// ヘッダが読めないときと、ファイルの長さに対して多すぎるときは 0(Python 実装と同じ規則)。
        /// </summary>
        public static int CountEntries(byte[] data)
        {
            if (data.Length < HeaderSize || !HasPrefix(data))
            {
                return 0;
            }

            var count = data[10] | ((uint)data[11] << 8) | ((uint)data[12] << 16) | ((uint)data[13] << 24);
            return count <= (uint)((data.Length - HeaderSize) / MinimumEntrySize) ? (int)count : 0;
        }

        private static bool HasPrefix(byte[] data)
        {
            if (data.Length < Prefix.Length)
            {
                return false;
            }

            for (var i = 0; i < Prefix.Length; i++)
            {
                if (data[i] != Prefix[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static string ReadString(ByteReader reader, string what)
        {
            var units = reader.ReadUInt16($"{what}の文字数");
            var segment = reader.ReadSegment(units * 2, what);
            var chars = new char[units];
            var bytes = segment.Array!;
            for (var i = 0; i < units; i++)
            {
                var offset = segment.Offset + i * 2;
                chars[i] = (char)(bytes[offset] | (bytes[offset + 1] << 8));
            }

            return new string(chars);
        }

        private static void WriteString(Stream stream, string text)
        {
            if (text.Length > MaxUnits)
            {
                var head = text.Substring(0, 30);
                throw new LocFormatException($".loc に書ける長さ({MaxUnits} 文字)を超えています: \"{head}...\"");
            }

            stream.WriteByte((byte)text.Length);
            stream.WriteByte((byte)(text.Length >> 8));
            foreach (var unit in text)
            {
                stream.WriteByte((byte)unit);
                stream.WriteByte((byte)(unit >> 8));
            }
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            stream.WriteByte((byte)value);
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 24));
        }
    }
}
