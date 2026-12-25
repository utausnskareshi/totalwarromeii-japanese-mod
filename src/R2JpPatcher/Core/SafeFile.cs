using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace R2JpPatcher.Core
{
    /// <summary>
    /// 途中で失敗しても元のファイルを失わない、ファイルの置き換えと削除。
    ///
    /// ウイルス対策ソフトやバックアップソフトは、できたばかりの大きなファイルをすぐに開いて読むことがある。
    /// その短いあいだは名前の変更も削除もできないので、使用中のときだけ少し待ってやり直す。
    /// </summary>
    internal static class SafeFile
    {
        /// <summary>置き換えのあいだ、古いファイルをどけておく名前に付ける接尾辞。</summary>
        public const string AsideSuffix = ".r2jp-old";

        /// <summary>使用中のときに試す回数と間隔(合わせて約 3 秒)。</summary>
        private const int MaxAttempts = 21;
        private const int RetryDelayMilliseconds = 150;

        private const int ErrorSharingViolation = 32;
        private const int ErrorLockViolation = 33;

        /// <summary>
        /// source の名前を destination に変える。destination がすでにあれば置き換える。
        ///
        /// 先に古いほうを消してしまうと、名前の変更だけが失敗したときに元のファイルまで失われる。
        /// そこで、古いほうは消さずに別の名前にしてどけておき、新しいほうを置けてから消す。置けなければ元の名前に戻す。
        /// </summary>
        /// <exception cref="IOException">使用中のまま変わらない、ディスクの問題など。どちらのファイルも元のまま残る。</exception>
        /// <exception cref="UnauthorizedAccessException">権限がない。どちらのファイルも元のまま残る。</exception>
        public static void Replace(string source, string destination)
        {
            if (!File.Exists(destination))
            {
                RetryWhileInUse(() => File.Move(source, destination));
                return;
            }

            var aside = destination + AsideSuffix;
            Delete(aside);
            RetryWhileInUse(() => File.Move(destination, aside));
            try
            {
                RetryWhileInUse(() => File.Move(source, destination));
            }
            catch
            {
                RetryWhileInUse(() => File.Move(aside, destination));
                throw;
            }

            try
            {
                Delete(aside);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // 置き換えそのものは済んでいるので、失敗とは扱わない。残ったファイルは、次に状態を調べるときに
                // PatchService.CleanUpLeftover が片付け、それでも消せなければ理由を知らせる
            }
        }

        /// <summary>ファイルを消す(無ければ何もしない)。読み取り専用の印が付いていても消す。</summary>
        /// <exception cref="IOException">使用中のまま変わらないなど。</exception>
        /// <exception cref="UnauthorizedAccessException">権限がない。</exception>
        public static void Delete(string path)
        {
            if (!File.Exists(path))
            {
                return;
            }

            // 読み取り専用の印が付いたままでは、権限があっても削除を断られる
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }

            RetryWhileInUse(() => File.Delete(path));
        }

        /// <summary>
        /// フォルダに書き込める空き容量を返す。調べられなければ null。
        /// 別のドライブを指すリンク(ジャンクション)や、フォルダとしてつないだドライブでは、パスの先頭の
        /// ドライブ名と実際に書き込むドライブが違う。そのため、ドライブ名ではなくフォルダそのものを渡して調べる。
        /// </summary>
        public static long? GetAvailableFreeSpace(string directory)
        {
            // 末尾の \ は、ネットワーク上のフォルダを渡すときに必要
            var path = directory.EndsWith(@"\", StringComparison.Ordinal) ? directory : directory + @"\";
            return GetDiskFreeSpaceEx(path, out var available, out _, out _)
                ? (long)Math.Min(available, long.MaxValue)
                : (long?)null;
        }

        /// <summary>ほかのソフトが開いているせいで失敗するあいだだけ、間隔を空けてやり直す。</summary>
        private static void RetryWhileInUse(Action action)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    action();
                    return;
                }
                catch (IOException error) when (attempt < MaxAttempts && IsInUse(error))
                {
                    Thread.Sleep(RetryDelayMilliseconds);
                }
            }
        }

        private static bool IsInUse(IOException error)
        {
            var code = error.HResult & 0xFFFF;
            return code == ErrorSharingViolation || code == ErrorLockViolation;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetDiskFreeSpaceExW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceEx(string directoryName, out ulong freeBytesAvailable, out ulong totalBytes, out ulong totalFreeBytes);
    }
}
