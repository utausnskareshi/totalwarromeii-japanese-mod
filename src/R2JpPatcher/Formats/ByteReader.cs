using System;

namespace R2JpPatcher.Formats
{
    /// <summary>
    /// バイト列をリトルエンディアンで先頭から順に読むための小さなカーソル。
    /// 範囲外を読もうとしたときは、呼び出し側が渡した関数で「何を読もうとして足りなかったか」を
    /// 含む例外を作って投げる(IndexOutOfRangeException のような意味の分からないエラーにしない)。
    /// </summary>
    internal sealed class ByteReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private readonly Func<string, Exception> _createError;

        /// <param name="data">読む対象。</param>
        /// <param name="createError">エラーメッセージから例外を作る関数(形式ごとの例外型を使うため)。</param>
        public ByteReader(byte[] data, Func<string, Exception> createError)
            : this(data, 0, data.Length, createError)
        {
        }

        public ByteReader(byte[] data, int start, int count, Func<string, Exception> createError)
        {
            _data = data;
            Position = start;
            _end = start + count;
            _createError = createError;
        }

        /// <summary>次に読む位置(元の配列の先頭からのバイト数)。</summary>
        public int Position { get; private set; }

        /// <summary>まだ読んでいないバイト数。</summary>
        public int Remaining => _end - Position;

        public byte ReadByte(string what)
        {
            Require(1, what);
            return _data[Position++];
        }

        public ushort ReadUInt16(string what)
        {
            Require(2, what);
            var value = (ushort)(_data[Position] | (_data[Position + 1] << 8));
            Position += 2;
            return value;
        }

        public uint ReadUInt32(string what)
        {
            Require(4, what);
            var value = (uint)(_data[Position]
                | (_data[Position + 1] << 8)
                | (_data[Position + 2] << 16)
                | (_data[Position + 3] << 24));
            Position += 4;
            return value;
        }

        /// <summary>元の配列を共有したまま、指定バイト数の区間を返す(コピーしない)。</summary>
        public ArraySegment<byte> ReadSegment(int count, string what)
        {
            if (count < 0)
            {
                throw _createError($"{what}の長さが負の値です ({count})。");
            }

            Require(count, what);
            var segment = new ArraySegment<byte>(_data, Position, count);
            Position += count;
            return segment;
        }

        /// <summary>指定バイト数をコピーして返す。</summary>
        public byte[] ReadBytes(int count, string what)
        {
            var segment = ReadSegment(count, what);
            var copy = new byte[count];
            Buffer.BlockCopy(segment.Array!, segment.Offset, copy, 0, count);
            return copy;
        }

        /// <summary>読まずに位置だけ進める。</summary>
        public void Skip(int count, string what)
        {
            ReadSegment(count, what);
        }

        private void Require(int count, string what)
        {
            if (Remaining < count)
            {
                throw _createError($"{what}の途中でデータが終わっています (位置 {Position}, 必要 {count} バイト, 残り {Remaining} バイト)。");
            }
        }
    }
}
