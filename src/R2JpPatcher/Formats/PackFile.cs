using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace R2JpPatcher.Formats
{
    /// <summary>
    /// pack の種別。ゲームは Boot → Release → Patch → Mod → Movie の順に読み込み、
    /// 同じパスのファイルは後から読んだ pack のものが使われる。
    /// </summary>
    public enum PackType
    {
        Boot = 0,
        Release = 1,
        Patch = 2,
        Mod = 3,
        Movie = 4,
    }

    /// <summary>pack のヘッダ情報(ファイル数や索引サイズのように中身から決まる値は持たない)。</summary>
    /// <param name="Type">種別。</param>
    /// <param name="Flags">種別より上のビット(索引タイムスタンプ付きなど)。</param>
    /// <param name="Timestamp">作成日時(UNIX 秒)。</param>
    /// <param name="Dependencies">先に読み込むべき pack 名の並び。</param>
    public sealed record PackHeader(PackType Type, uint Flags, uint Timestamp, IReadOnlyList<string> Dependencies)
    {
        /// <summary>ヘッダ 0x04 に書く値(種別とフラグの合成)。</summary>
        public uint Bitmask => (uint)Type | Flags;
    }

    /// <summary>pack 内の 1 ファイルの位置情報。</summary>
    /// <param name="Path">pack 内パス(区切りは "\")。</param>
    /// <param name="Size">バイト数。</param>
    /// <param name="Offset">pack ファイル先頭からの位置。</param>
    public sealed record PackEntry(string Path, uint Size, long Offset);

    /// <summary>pack のヘッダと索引。</summary>
    public sealed record PackIndex(PackHeader Header, IReadOnlyList<PackEntry> Entries);

    /// <summary>pack に入れる 1 ファイル(パスと中身)。</summary>
    public sealed record PackFileItem(string Path, byte[] Data);

    /// <summary>
    /// Total War: ROME II が使う PFH4 形式の pack ファイルの読み書き。
    ///
    /// 形式(インストール済みの pack を読んで確認した内容):
    ///   0x00  4  マジック "PFH4"
    ///   0x04  4  種別(下位 4bit) | フラグ
    ///   0x08  4  依存 pack の数
    ///   0x0C  4  依存 pack 名ブロックのバイト数
    ///   0x10  4  格納ファイル数
    ///   0x14  4  ファイル索引ブロックのバイト数
    ///   0x18  4  タイムスタンプ(UNIX 秒)
    ///   以降     依存 pack 名(NUL 終端)の並び → ファイル索引 → ファイル本体(無圧縮で連結)
    ///   索引の 1 件: u32 サイズ [+ u32 タイムスタンプ(フラグ 0x40 のとき)] + NUL 終端パス
    ///
    /// 暗号化(0x80 / 0x10)と拡張ヘッダ(0x100)は、テキストとフォントの pack では使われていないので
    /// 読み込み時に検出したらエラーにする(壊れたデータを黙って返さない)。
    /// </summary>
    public static class PackFile
    {
        public const int HeaderSize = 28;

        private const uint FlagExtendedHeader = 0x0100;
        private const uint FlagEncryptedIndex = 0x0080;
        private const uint FlagIndexWithTimestamps = 0x0040;
        private const uint FlagEncryptedData = 0x0010;
        private const uint UnsupportedFlags = FlagExtendedHeader | FlagEncryptedIndex | FlagEncryptedData;

        /// <summary>依存 pack 名ブロックと索引ブロックの上限(実際の pack では数 MB 以下)。</summary>
        private const uint MaxBlockSize = 256 * 1024 * 1024;

        private static readonly byte[] Magic = { (byte)'P', (byte)'F', (byte)'H', (byte)'4' };

        // 不正なバイト列を別の文字に置き換えず、例外にする UTF-8
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        /// <summary>pack ファイルのヘッダと索引だけを読む(本体は読まない)。</summary>
        public static PackIndex ReadIndex(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ReadIndex(stream, path);
        }

        /// <summary>ストリームの先頭から pack のヘッダと索引を読む。</summary>
        /// <param name="stream">シーク可能な読み取りストリーム。</param>
        /// <param name="name">エラーメッセージに出すファイル名。</param>
        /// <exception cref="PackFormatException">マジック不一致、未対応フラグ、索引と実サイズの不整合など。</exception>
        public static PackIndex ReadIndex(Stream stream, string name)
        {
            stream.Position = 0;
            var head = ReadExactly(stream, HeaderSize, name, "ヘッダ");
            for (var i = 0; i < Magic.Length; i++)
            {
                if (head[i] != Magic[i])
                {
                    throw new PackFormatException($"PFH4 形式の pack ではありません: {name}");
                }
            }

            var reader = new ByteReader(head, Magic.Length, HeaderSize - Magic.Length, message => new PackFormatException($"{name}: {message}"));
            var bitmask = reader.ReadUInt32("種別");
            var dependencyCount = reader.ReadUInt32("依存 pack 数");
            var dependencySize = reader.ReadUInt32("依存 pack 名ブロックのサイズ");
            var fileCount = reader.ReadUInt32("ファイル数");
            var indexSize = reader.ReadUInt32("索引サイズ");
            var timestamp = reader.ReadUInt32("タイムスタンプ");

            var flags = bitmask & ~0xFu;
            if ((flags & UnsupportedFlags) != 0)
            {
                throw new PackFormatException($"未対応のフラグを持つ pack です: {name} (flags = 0x{flags:X})");
            }

            var typeValue = (int)(bitmask & 0xF);
            if (!Enum.IsDefined(typeof(PackType), typeValue))
            {
                throw new PackFormatException($"未知の pack 種別です: {name} (type = {typeValue})");
            }

            if ((long)HeaderSize + dependencySize + indexSize > stream.Length)
            {
                throw new PackFormatException($"索引がファイルの長さを超えています: {name}");
            }

            // ヘッダの値をそのまま信じて巨大なメモリを確保しないよう、あり得ない大きさは先に弾く。
            // 索引の 1 件は最低 5 バイト(サイズ 4 + パス終端の NUL 1)なので、件数の上限は索引サイズから決まる。
            if (dependencySize > MaxBlockSize || indexSize > MaxBlockSize || fileCount > indexSize / 5)
            {
                throw new PackFormatException($"索引の大きさが想定の範囲を超えています: {name}");
            }

            var dependencyBlock = ReadExactly(stream, checked((int)dependencySize), name, "依存 pack 名");
            var indexBlock = ReadExactly(stream, checked((int)indexSize), name, "ファイル索引");

            var dependencies = SplitNulTerminated(dependencyBlock, name);
            if (dependencies.Count != dependencyCount)
            {
                throw new PackFormatException($"依存 pack 数がヘッダと合いません: {name} ({dependencies.Count} != {dependencyCount})");
            }

            var hasTimestamps = (flags & FlagIndexWithTimestamps) != 0;
            var entries = new List<PackEntry>(checked((int)fileCount));
            var index = new ByteReader(indexBlock, message => new PackFormatException($"{name}: {message}"));
            long dataOffset = (long)HeaderSize + dependencySize + indexSize;
            for (uint i = 0; i < fileCount; i++)
            {
                var size = index.ReadUInt32("ファイル索引");
                if (hasTimestamps)
                {
                    index.Skip(4, "ファイル索引のタイムスタンプ");
                }

                var pathStart = index.Position;
                var pathEnd = Array.IndexOf(indexBlock, (byte)0, pathStart);
                if (pathEnd < 0)
                {
                    throw new PackFormatException($"ファイル索引のパスが NUL で終わっていません: {name}");
                }

                var entryPath = DecodeUtf8(indexBlock, pathStart, pathEnd - pathStart, name);
                index.Skip(pathEnd - pathStart + 1, "ファイル索引のパス");
                entries.Add(new PackEntry(entryPath, size, dataOffset));
                dataOffset += size;
            }

            if (index.Remaining != 0)
            {
                throw new PackFormatException($"ファイル索引に余りがあります: {name} ({index.Remaining} バイト)");
            }

            if (dataOffset != stream.Length)
            {
                throw new PackFormatException($"索引の合計サイズが実ファイルと合いません: {name} ({dataOffset} != {stream.Length})");
            }

            return new PackIndex(new PackHeader((PackType)typeValue, flags, timestamp, dependencies), entries);
        }

        /// <summary>索引の 1 件が指すファイル本体を読む。</summary>
        public static byte[] ReadEntry(Stream stream, PackEntry entry, string name)
        {
            stream.Position = entry.Offset;
            return ReadExactly(stream, checked((int)entry.Size), name, $"ファイル本体 [{entry.Path}]");
        }

        /// <summary>ヘッダとファイルの並びを pack としてストリームに書く。</summary>
        /// <exception cref="PackFormatException">書き出せないフラグ、パスの重複など。</exception>
        public static void Write(Stream output, PackHeader header, IReadOnlyList<PackFileItem> files)
        {
            if ((header.Flags & (UnsupportedFlags | FlagIndexWithTimestamps)) != 0)
            {
                // 索引タイムスタンプ付きの書き出しは必要がないので対応しない
                throw new PackFormatException($"このフラグを持つ pack は書き出せません (flags = 0x{header.Flags:X})");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                if (!seen.Add(file.Path))
                {
                    // ゲームはパスの大文字小文字を区別しないので、重複は読み込み結果が不定になる
                    throw new PackFormatException($"pack 内パスが重複しています: {file.Path}");
                }
            }

            var dependencyBlock = JoinNulTerminated(header.Dependencies);
            var indexBlock = BuildIndexBlock(files);

            var head = new MemoryStream(HeaderSize);
            head.Write(Magic, 0, Magic.Length);
            WriteUInt32(head, header.Bitmask);
            WriteUInt32(head, (uint)header.Dependencies.Count);
            WriteUInt32(head, (uint)dependencyBlock.Length);
            WriteUInt32(head, (uint)files.Count);
            WriteUInt32(head, (uint)indexBlock.Length);
            WriteUInt32(head, header.Timestamp);

            output.Write(head.GetBuffer(), 0, (int)head.Length);
            output.Write(dependencyBlock, 0, dependencyBlock.Length);
            output.Write(indexBlock, 0, indexBlock.Length);
            foreach (var file in files)
            {
                output.Write(file.Data, 0, file.Data.Length);
            }
        }

        /// <summary>ヘッダとファイルの並びから pack のバイト列を組み立てる(小さな pack とテスト用)。</summary>
        public static byte[] Build(PackHeader header, IReadOnlyList<PackFileItem> files)
        {
            using var stream = new MemoryStream();
            Write(stream, header, files);
            return stream.ToArray();
        }

        private static byte[] BuildIndexBlock(IReadOnlyList<PackFileItem> files)
        {
            using var stream = new MemoryStream();
            foreach (var file in files)
            {
                WriteUInt32(stream, (uint)file.Data.Length);
                var pathBytes = StrictUtf8.GetBytes(file.Path);
                stream.Write(pathBytes, 0, pathBytes.Length);
                stream.WriteByte(0);
            }

            return stream.ToArray();
        }

        private static byte[] JoinNulTerminated(IReadOnlyList<string> names)
        {
            using var stream = new MemoryStream();
            foreach (var name in names)
            {
                var bytes = StrictUtf8.GetBytes(name);
                stream.Write(bytes, 0, bytes.Length);
                stream.WriteByte(0);
            }

            return stream.ToArray();
        }

        private static IReadOnlyList<string> SplitNulTerminated(byte[] block, string name)
        {
            var result = new List<string>();
            var start = 0;
            for (var i = 0; i < block.Length; i++)
            {
                if (block[i] != 0)
                {
                    continue;
                }

                if (i > start)
                {
                    result.Add(DecodeUtf8(block, start, i - start, name));
                }

                start = i + 1;
            }

            if (start < block.Length)
            {
                // 最後が NUL で終わっていない名前も 1 件として扱う
                result.Add(DecodeUtf8(block, start, block.Length - start, name));
            }

            return result;
        }

        private static string DecodeUtf8(byte[] bytes, int start, int count, string name)
        {
            try
            {
                return StrictUtf8.GetString(bytes, start, count);
            }
            catch (DecoderFallbackException error)
            {
                throw new PackFormatException($"pack 内のパスを UTF-8 として読めません: {name}", error);
            }
        }

        private static byte[] ReadExactly(Stream stream, int count, string name, string what)
        {
            var buffer = new byte[count];
            var total = 0;
            while (total < count)
            {
                var read = stream.Read(buffer, total, count - total);
                if (read <= 0)
                {
                    throw new PackFormatException($"{what}の途中でファイルが終わっています: {name}");
                }

                total += read;
            }

            return buffer;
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
