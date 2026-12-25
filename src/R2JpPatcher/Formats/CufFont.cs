using System;
using System.Collections.Generic;

namespace R2JpPatcher.Formats
{
    /// <summary>グリフ 1 個。ビットマップは元の配列の区間を共有する(コピーしない)。</summary>
    public readonly struct CufGlyph
    {
        public CufGlyph(byte flag, byte advance, byte width, byte height, ArraySegment<byte> bitmap)
        {
            Flag = flag;
            Advance = advance;
            Width = width;
            Height = height;
            Bitmap = bitmap;
        }

        /// <summary>レコードの 1 バイト目。通常のグリフは行の高さ、空白類は 0x80。</summary>
        public byte Flag { get; }

        /// <summary>送り幅(次の文字までのピクセル数)。</summary>
        public byte Advance { get; }

        /// <summary>ビットマップの幅。</summary>
        public byte Width { get; }

        /// <summary>ビットマップの高さ。</summary>
        public byte Height { get; }

        /// <summary>幅 × 高さ バイト。0 = 透明、255 = 不透明。</summary>
        public ArraySegment<byte> Bitmap { get; }
    }

    /// <summary>.cuf 1 ファイルの内容。</summary>
    public sealed class CufFont
    {
        public CufFont(string magic, IReadOnlyList<ushort> props, IReadOnlyList<int> mapping, IReadOnlyList<CufGlyph> glyphs, ArraySegment<byte> tail)
        {
            Magic = magic;
            Props = props;
            Mapping = mapping;
            Glyphs = glyphs;
            Tail = tail;
        }

        /// <summary>"CUF0"(カーニングあり)または "CUF1"(カーニングなし)。</summary>
        public string Magic { get; }

        /// <summary>ヘッダの u16 × 11。[1] が行の高さ。</summary>
        public IReadOnlyList<ushort> Props { get; }

        /// <summary>文字コード(U+0000〜U+FFFF)→ グリフ番号。<see cref="CufFile.NoGlyph"/> と <see cref="CufFile.RawInvalid"/> は特殊値。</summary>
        public IReadOnlyList<int> Mapping { get; }

        public IReadOnlyList<CufGlyph> Glyphs { get; }

        /// <summary>末尾ブロック(カーニング等)。解釈せずそのまま保持する。</summary>
        public ArraySegment<byte> Tail { get; }

        /// <summary>行の高さ(ピクセル)。</summary>
        public int LineHeight => Props[CufFile.PropLineHeight];
    }

    /// <summary>
    /// .cuf(ROME II のビットマップフォント)の読み書きとグリフの追加。
    ///
    /// 形式(原作の 37 ファイルを読み書き往復してバイト一致を確認済み):
    ///   0x00  4          マジック "CUF0" / "CUF1"
    ///   0x04  2 x 11     フォント全体の値
    ///   0x1A  2          グリフ数 n
    ///   0x1C  4          ビットマップ領域のバイト数
    ///   0x20  2 x 65536  文字 → グリフ番号の表(値が n のとき「グリフなし」。U+0000 だけは 0xFFFF)
    ///   +     4 x n      グリフごとの [フラグ, 送り幅, 幅, 高さ]
    ///   +     4 x n      グリフごとのビットマップ位置(幅×高さの累積。空グリフも累積値を持つ)
    ///   +     ...        8bit 濃度のビットマップ(行優先・無圧縮)
    ///   +     ...        末尾ブロック(CUF0: カーニング行列 / CUF1: 6 バイト)
    ///
    /// カーニング行列は文字コードを添字にしていて対象が U+0021〜U+017E だけなので、
    /// 日本語のグリフを足しても影響を受けない。
    /// </summary>
    public static class CufFile
    {
        /// <summary>表の値: グリフなし(ファイル上はグリフ数 n で表す)。</summary>
        public const int NoGlyph = -1;

        /// <summary>表の値: U+0000 に入っている特殊値(そのまま書き戻す)。</summary>
        public const int RawInvalid = 0xFFFF;

        /// <summary>文字 → グリフ番号の表の件数(BMP のみ)。</summary>
        public const int TableSize = 0x10000;

        /// <summary>props の添字: 行の高さ。</summary>
        public const int PropLineHeight = 1;

        private const int PropCount = 11;
        private const int HeaderSize = 0x20;
        private const int RecordStart = HeaderSize + TableSize * 2;
        private const int MaxGlyphs = 0xFFFE; // 0xFFFF は特殊値に使われているため

        /// <summary>.cuf のバイト列を構造に分解する。</summary>
        /// <param name="data">ファイルの内容。</param>
        /// <param name="name">エラーメッセージに出すファイル名。</param>
        public static CufFont Parse(byte[] data, string name)
        {
            if (data.Length < RecordStart)
            {
                throw new CufFormatException($".cuf が文字表の途中で終わっています: {name}");
            }

            var magic = new string(new[] { (char)data[0], (char)data[1], (char)data[2], (char)data[3] });
            if (magic != "CUF0" && magic != "CUF1")
            {
                throw new CufFormatException($".cuf のマジックが一致しません: {name}");
            }

            var reader = new ByteReader(data, 4, data.Length - 4, message => new CufFormatException($"{name}: {message}"));
            var props = new ushort[PropCount];
            for (var i = 0; i < PropCount; i++)
            {
                props[i] = reader.ReadUInt16("ヘッダ");
            }

            int count = reader.ReadUInt16("グリフ数");
            var bitmapSize = reader.ReadUInt32("ビットマップ領域のサイズ");

            var mapping = new int[TableSize];
            for (var codepoint = 0; codepoint < TableSize; codepoint++)
            {
                mapping[codepoint] = DecodeTableValue(reader.ReadUInt16("文字表"), count, codepoint, name);
            }

            long offsetStart = RecordStart + 4L * count;
            long bitmapStart = offsetStart + 4L * count;
            long bitmapEnd = bitmapStart + bitmapSize;
            if (bitmapEnd > data.Length)
            {
                throw new CufFormatException($".cuf がビットマップ領域の途中で終わっています: {name}");
            }

            // ビットマップ位置は「幅×高さの累積」になっているはず。書き出し側がその規則で作り直すので、
            // 規則に合わないファイルは受け付けない。
            var glyphs = new CufGlyph[count];
            long expectedOffset = 0;
            for (var i = 0; i < count; i++)
            {
                var record = RecordStart + 4 * i;
                var flag = data[record];
                var advance = data[record + 1];
                var width = data[record + 2];
                var height = data[record + 3];
                var offsetPosition = (int)offsetStart + 4 * i;
                long offset = (uint)(data[offsetPosition]
                    | (data[offsetPosition + 1] << 8)
                    | (data[offsetPosition + 2] << 16)
                    | (data[offsetPosition + 3] << 24));
                if (offset != expectedOffset)
                {
                    throw new CufFormatException($"グリフ {i} のビットマップ位置が想定と違います: {name} ({offset} != {expectedOffset})");
                }

                var size = width * height;
                if (expectedOffset + size > bitmapSize)
                {
                    throw new CufFormatException($"グリフ {i} のビットマップが領域をはみ出しています: {name}");
                }

                glyphs[i] = new CufGlyph(flag, advance, width, height, new ArraySegment<byte>(data, (int)(bitmapStart + expectedOffset), size));
                expectedOffset += size;
            }

            if (expectedOffset != bitmapSize)
            {
                throw new CufFormatException($"ビットマップ領域のサイズが合いません: {name} ({expectedOffset} != {bitmapSize})");
            }

            var tail = new ArraySegment<byte>(data, (int)bitmapEnd, data.Length - (int)bitmapEnd);
            return new CufFont(magic, props, mapping, glyphs, tail);
        }

        /// <summary>構造から .cuf のバイト列を組み立てる。</summary>
        public static byte[] Build(CufFont font)
        {
            var count = font.Glyphs.Count;
            if (count > MaxGlyphs)
            {
                throw new CufFormatException($"グリフ数が上限を超えています ({count} > {MaxGlyphs})");
            }

            if (font.Props.Count != PropCount || font.Mapping.Count != TableSize || font.Magic.Length != 4)
            {
                throw new CufFormatException("props は 11 件、mapping は 65536 件、マジックは 4 文字でなければなりません");
            }

            long bitmapTotal = 0;
            for (var i = 0; i < count; i++)
            {
                var glyph = font.Glyphs[i];
                if (glyph.Bitmap.Count != glyph.Width * glyph.Height)
                {
                    throw new CufFormatException($"グリフ {i} のビットマップ長が 幅×高さ と合いません");
                }

                bitmapTotal += glyph.Bitmap.Count;
            }

            var total = RecordStart + 8L * count + bitmapTotal + font.Tail.Count;
            if (total > int.MaxValue || bitmapTotal > uint.MaxValue)
            {
                throw new CufFormatException("フォントが大きすぎて書き出せません");
            }

            var data = new byte[total];
            for (var i = 0; i < 4; i++)
            {
                data[i] = (byte)font.Magic[i];
            }

            var position = 4;
            foreach (var prop in font.Props)
            {
                WriteUInt16(data, position, prop);
                position += 2;
            }

            WriteUInt16(data, position, (ushort)count);
            position += 2;
            WriteUInt32(data, position, (uint)bitmapTotal);
            position += 4;

            for (var codepoint = 0; codepoint < TableSize; codepoint++)
            {
                WriteUInt16(data, position, EncodeTableValue(font.Mapping[codepoint], count, codepoint));
                position += 2;
            }

            var offsetPosition = position + 4 * count;
            var bitmapPosition = offsetPosition + 4 * count;
            var bitmapStart = bitmapPosition;
            for (var i = 0; i < count; i++)
            {
                var glyph = font.Glyphs[i];
                data[position] = glyph.Flag;
                data[position + 1] = glyph.Advance;
                data[position + 2] = glyph.Width;
                data[position + 3] = glyph.Height;
                position += 4;

                WriteUInt32(data, offsetPosition, (uint)(bitmapPosition - bitmapStart));
                offsetPosition += 4;

                if (glyph.Bitmap.Count > 0)
                {
                    Buffer.BlockCopy(glyph.Bitmap.Array!, glyph.Bitmap.Offset, data, bitmapPosition, glyph.Bitmap.Count);
                    bitmapPosition += glyph.Bitmap.Count;
                }
            }

            if (font.Tail.Count > 0)
            {
                Buffer.BlockCopy(font.Tail.Array!, font.Tail.Offset, data, bitmapPosition, font.Tail.Count);
            }

            return data;
        }

        /// <summary>
        /// 文字コード → グリフ の対応を追加した新しいフォントを返す(元のフォントは変更しない)。
        /// 追加するグリフは既存グリフの後ろに並べる。既存の文字に割り当てがあっても、
        /// additions に含まれる文字は新しいグリフに付け替える。
        /// </summary>
        /// <param name="font">元のフォント。</param>
        /// <param name="additions">文字コードの昇順に並んだ追加グリフ。</param>
        public static CufFont AddGlyphs(CufFont font, IReadOnlyList<KeyValuePair<int, CufGlyph>> additions)
        {
            var glyphs = new List<CufGlyph>(font.Glyphs.Count + additions.Count);
            glyphs.AddRange(font.Glyphs);
            var mapping = new int[TableSize];
            for (var i = 0; i < TableSize; i++)
            {
                mapping[i] = font.Mapping[i];
            }

            var previous = 0;
            foreach (var addition in additions)
            {
                var codepoint = addition.Key;
                if (codepoint <= 0 || codepoint >= TableSize)
                {
                    throw new CufFormatException($"追加できない文字コードです: U+{codepoint:X4}");
                }

                if (codepoint <= previous)
                {
                    throw new CufFormatException($"追加するグリフが文字コードの昇順になっていません: U+{codepoint:X4}");
                }

                previous = codepoint;
                mapping[codepoint] = glyphs.Count;
                glyphs.Add(addition.Value);
            }

            return new CufFont(font.Magic, font.Props, mapping, glyphs, font.Tail);
        }

        /// <summary>ファイル上の表の値を、グリフ番号 / NoGlyph / RawInvalid に直す。</summary>
        private static int DecodeTableValue(ushort value, int count, int codepoint, string name)
        {
            if (value < count)
            {
                return value;
            }

            if (value == count)
            {
                return NoGlyph;
            }

            if (value == RawInvalid)
            {
                return RawInvalid;
            }

            throw new CufFormatException($"U+{codepoint:X4} の表の値が範囲外です: {name} ({value}, グリフ数 {count})");
        }

        /// <summary>グリフ番号 / NoGlyph / RawInvalid を、ファイル上の表の値に直す。</summary>
        private static ushort EncodeTableValue(int value, int count, int codepoint)
        {
            if (value == NoGlyph)
            {
                return (ushort)count;
            }

            if (value == RawInvalid || (value >= 0 && value < count))
            {
                return (ushort)value;
            }

            throw new CufFormatException($"U+{codepoint:X4} のグリフ番号が範囲外です ({value}, グリフ数 {count})");
        }

        private static void WriteUInt16(byte[] data, int position, ushort value)
        {
            data[position] = (byte)value;
            data[position + 1] = (byte)(value >> 8);
        }

        private static void WriteUInt32(byte[] data, int position, uint value)
        {
            data[position] = (byte)value;
            data[position + 1] = (byte)(value >> 8);
            data[position + 2] = (byte)(value >> 16);
            data[position + 3] = (byte)(value >> 24);
        }
    }
}
