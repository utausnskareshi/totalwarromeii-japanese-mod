using System;

namespace R2JpPatcher.Formats
{
    /// <summary>
    /// ファイルの中身が想定した形式と合わないときの例外の基底。
    /// メッセージには「どのファイルの何が合わないか」を日本語で入れる。
    /// </summary>
    public abstract class DataFormatException : Exception
    {
        protected DataFormatException(string message, Exception? innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>pack(PFH4)の形式エラー。</summary>
    public sealed class PackFormatException : DataFormatException
    {
        public PackFormatException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }

    /// <summary>.loc(テキストの表)の形式エラー。</summary>
    public sealed class LocFormatException : DataFormatException
    {
        public LocFormatException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }

    /// <summary>.cuf(ビットマップフォント)の形式エラー。</summary>
    public sealed class CufFormatException : DataFormatException
    {
        public CufFormatException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }

    /// <summary>配布用グリフデータ(.r2g)の形式エラー。</summary>
    public sealed class GlyphDataFormatException : DataFormatException
    {
        public GlyphDataFormatException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }

    /// <summary>訳文ファイル(.tsv)の形式エラー。</summary>
    public sealed class TranslationFormatException : DataFormatException
    {
        public TranslationFormatException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }
}
