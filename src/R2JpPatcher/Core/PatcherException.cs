using System;

namespace R2JpPatcher.Core
{
    /// <summary>画面側が対処を変えるための、エラーの大まかな種類。</summary>
    public enum PatcherErrorKind
    {
        /// <summary>特別な対処のない一般的なエラー。</summary>
        General,

        /// <summary>ゲームのフォルダに書き込む権限がない(管理者として再起動すれば解決する可能性がある)。</summary>
        AccessDenied,

        /// <summary>ゲームが起動中で、ファイルを変更できない。</summary>
        GameRunning,

        /// <summary>このツールが作ったものではない同名のファイルがある。</summary>
        ForeignFile,

        /// <summary>配布用データ(r2jp-data.zip)が見つからない、または壊れている。</summary>
        DataUnavailable,

        /// <summary>ディスクの空き容量が足りない。</summary>
        DiskFull,
    }

    /// <summary>
    /// 利用者にそのまま見せられる日本語のメッセージを持つ例外。
    /// 原因になった例外は InnerException に入れ、ログに詳細を残す。
    /// </summary>
    public sealed class PatcherException : Exception
    {
        public PatcherException(string message, PatcherErrorKind kind = PatcherErrorKind.General, Exception? innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
        }

        public PatcherErrorKind Kind { get; }
    }
}
