using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace R2JpPatcher.Core
{
    /// <summary>
    /// 動作記録をテキストファイルに追記する。不具合の調査用。
    /// 書けなかったとき(読み取り専用の場所に置かれている等)は例外にせず理由を返し、
    /// 呼び出し側が画面に一度だけ表示する。記録が残せないことを理由に本来の処理を止めないため。
    /// </summary>
    public sealed class FileLog
    {
        private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public FileLog(string path)
        {
            Path = path;
        }

        public string Path { get; }

        /// <summary>1 行追記する。</summary>
        /// <returns>成功したら null。失敗したら理由。</returns>
        public string? TryAppend(string message)
        {
            try
            {
                // 和暦を使う設定の Windows では "yyyy" が元号の年(例: 08)になるので、利用者の設定に左右されない書式で書く
                var time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                var line = $"{time} {message.Replace("\r", string.Empty).Replace("\n", "\n    ")}{Environment.NewLine}";
                File.AppendAllText(Path, line, Utf8WithoutBom);
                return null;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is NotSupportedException)
            {
                return $"動作記録をファイルに書けませんでした({Path}): {error.Message}";
            }
        }
    }
}
