using System;
using System.Collections.Generic;
using System.IO;

namespace R2JpPatcher.Formats
{
    /// <summary>
    /// zip の各項目の CRC-32(内容の検査値)。
    ///
    /// .NET Framework の ZipArchive は、展開した内容が CRC-32 と合うかを確かめず、値も公開していない。
    /// そのままでは、ダウンロードや保存の途中で 1 バイト変わっただけの zip を正しいものとして扱ってしまうので、
    /// 値を zip の目次から自分で読み、展開した内容と照合できるようにする。
    /// </summary>
    internal static class ZipChecksum
    {
        private const uint EndSignature = 0x06054B50;
        private const int EndRecordSize = 22;
        private const int MaxCommentSize = 0xFFFF;
        private const uint EntrySignature = 0x02014B50;
        private const int EntryHeaderSize = 46;

        private static readonly uint[] Table = CreateTable();

        /// <summary>zip の目次を読み、項目の並び順に CRC-32 を返す。</summary>
        /// <exception cref="InvalidDataException">目次が見つからない、途中で終わっている。</exception>
        public static IReadOnlyList<uint> ReadAll(Stream stream)
        {
            // 目次の場所は、ファイルの末尾にある終端の記録に書いてある(後ろに注釈が付くことがあるので、さかのぼって探す)
            var tail = ReadAt(stream, Math.Max(0, stream.Length - EndRecordSize - MaxCommentSize), stream.Length);
            var end = tail.Length - EndRecordSize;
            while (end >= 0 && BitConverter.ToUInt32(tail, end) != EndSignature)
            {
                end--;
            }

            if (end < 0)
            {
                throw new InvalidDataException("zip の終端の記録が見つかりません。");
            }

            var count = BitConverter.ToUInt16(tail, end + 10);
            var size = BitConverter.ToUInt32(tail, end + 12);
            var offset = BitConverter.ToUInt32(tail, end + 16);
            var directory = ReadAt(stream, offset, (long)offset + size);

            var result = new List<uint>(count);
            var position = 0;
            for (var i = 0; i < count; i++)
            {
                if (position > directory.Length - EntryHeaderSize || BitConverter.ToUInt32(directory, position) != EntrySignature)
                {
                    throw new InvalidDataException("zip の目次を読めません。");
                }

                result.Add(BitConverter.ToUInt32(directory, position + 16));
                position += EntryHeaderSize
                    + BitConverter.ToUInt16(directory, position + 28)   // 名前
                    + BitConverter.ToUInt16(directory, position + 30)   // 拡張欄
                    + BitConverter.ToUInt16(directory, position + 32);  // 注釈
            }

            return result;
        }

        /// <summary>バイト列の CRC-32 を計算する。</summary>
        public static uint Compute(byte[] data)
        {
            var value = 0xFFFFFFFFu;
            foreach (var item in data)
            {
                value = Table[(value ^ item) & 0xFF] ^ (value >> 8);
            }

            return ~value;
        }

        private static byte[] ReadAt(Stream stream, long start, long end)
        {
            if (start > stream.Length || end > stream.Length)
            {
                throw new InvalidDataException("zip の目次がファイルの外を指しています。");
            }

            var buffer = new byte[(int)(end - start)];
            stream.Position = start;
            var total = 0;
            while (total < buffer.Length)
            {
                var read = stream.Read(buffer, total, buffer.Length - total);
                if (read <= 0)
                {
                    throw new InvalidDataException("zip の途中でデータが終わっています。");
                }

                total += read;
            }

            return buffer;
        }

        private static uint[] CreateTable()
        {
            var table = new uint[256];
            for (var i = 0u; i < table.Length; i++)
            {
                var value = i;
                for (var bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
                }

                table[i] = value;
            }

            return table;
        }
    }
}
