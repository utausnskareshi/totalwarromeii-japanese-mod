using System;
using System.Collections.Generic;

namespace R2JpPatcher.Formats
{
    /// <summary>フォント 1 個に追加するグリフの集合。</summary>
    /// <param name="LineHeight">想定している行の高さ(追加先のフォントと一致していること)。</param>
    /// <param name="Glyphs">文字コードの昇順に並んだ (文字コード, グリフ)。</param>
    public sealed record GlyphSet(int LineHeight, IReadOnlyList<KeyValuePair<int, CufGlyph>> Glyphs);

    /// <summary>
    /// 配布用の日本語グリフデータ(.r2g、フォント 1 個ぶん)の読み込み。
    ///
    /// パッチツールは、利用者の PC にある元の .cuf にこのデータのグリフを足して日本語入りの .cuf を作る。
    /// 元の .cuf そのもの(原作のデータ)は配布物に含めない。
    ///
    /// 形式(リトルエンディアン):
    ///   0x00  4   マジック "R2JG"
    ///   0x04  2   バージョン(1)
    ///   0x06  2   行の高さ
    ///   0x08  4   グリフ数 n
    ///   0x0C  4   ビットマップ領域のバイト数
    ///   0x10  6n  グリフごとの [u16 文字コード, u8 フラグ, u8 送り幅, u8 幅, u8 高さ]
    ///   +     ... ビットマップ(幅×高さ バイトをグリフ順に連結)
    /// </summary>
    public static class GlyphData
    {
        private const int HeaderSize = 16;
        private const int RecordSize = 6;
        private const ushort SupportedVersion = 1;

        /// <summary>配布用のバイト列をグリフの集合に戻す。</summary>
        /// <param name="data">.r2g の内容。</param>
        /// <param name="name">エラーメッセージに出す名前。</param>
        public static GlyphSet Parse(byte[] data, string name)
        {
            var reader = new ByteReader(data, message => new GlyphDataFormatException($"{name}: {message}"));
            var magic = reader.ReadBytes(4, "マジック");
            if (magic[0] != 'R' || magic[1] != '2' || magic[2] != 'J' || magic[3] != 'G')
            {
                throw new GlyphDataFormatException($"グリフデータのマジックが一致しません: {name}");
            }

            var version = reader.ReadUInt16("バージョン");
            if (version != SupportedVersion)
            {
                throw new GlyphDataFormatException($"グリフデータの版に対応していません: {name} (version = {version})");
            }

            int lineHeight = reader.ReadUInt16("行の高さ");
            var count = reader.ReadUInt32("グリフ数");
            var bitmapSize = reader.ReadUInt32("ビットマップ領域のサイズ");

            long bitmapStart = HeaderSize + (long)RecordSize * count;
            if (data.Length != bitmapStart + bitmapSize)
            {
                throw new GlyphDataFormatException($"グリフデータの長さがヘッダの値と合いません: {name}");
            }

            var glyphs = new List<KeyValuePair<int, CufGlyph>>((int)count);
            var position = (int)bitmapStart;
            var previous = -1;
            for (uint i = 0; i < count; i++)
            {
                int codepoint = reader.ReadUInt16("グリフの文字コード");
                var flag = reader.ReadByte("グリフのフラグ");
                var advance = reader.ReadByte("グリフの送り幅");
                var width = reader.ReadByte("グリフの幅");
                var height = reader.ReadByte("グリフの高さ");
                if (codepoint <= previous)
                {
                    throw new GlyphDataFormatException($"グリフが文字コードの昇順に並んでいません: {name} (U+{codepoint:X4})");
                }

                previous = codepoint;
                var size = width * height;
                if (position + size > data.Length)
                {
                    throw new GlyphDataFormatException($"グリフのビットマップがデータをはみ出しています: {name} (U+{codepoint:X4})");
                }

                glyphs.Add(new KeyValuePair<int, CufGlyph>(codepoint, new CufGlyph(flag, advance, width, height, new ArraySegment<byte>(data, position, size))));
                position += size;
            }

            if (position != data.Length)
            {
                throw new GlyphDataFormatException($"グリフのビットマップ合計がヘッダの値と合いません: {name}");
            }

            return new GlyphSet(lineHeight, glyphs);
        }
    }
}
