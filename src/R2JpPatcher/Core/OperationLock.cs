using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace R2JpPatcher.Core
{
    /// <summary>
    /// 同じゲームのフォルダを書き換える処理を、同時に 1 つだけに絞る。
    ///
    /// ツールを 2 つ開いて同時に実行すると、もう一方が書いている途中の作業用ファイルを
    /// 「残骸」と取り違えて消そうとしたり、消したばかりの pack を読もうとしたりするため。
    /// </summary>
    internal sealed class OperationLock : IDisposable
    {
        private readonly Mutex _mutex;

        private OperationLock(Mutex mutex) => _mutex = mutex;

        /// <summary>処理する権利を取る。別のウィンドウが処理中なら、待たずに null を返す。</summary>
        /// <remarks>取った権利は、同じスレッドで Dispose して返すこと。</remarks>
        public static OperationLock? TryEnter(string gameDirectory)
        {
            Mutex mutex;
            try
            {
                mutex = new Mutex(false, CreateName(gameDirectory));
            }
            catch (UnauthorizedAccessException)
            {
                // 管理者として動いているツールが処理中(通常の権限からは、その権利に触れない)
                return null;
            }

            try
            {
                if (mutex.WaitOne(0))
                {
                    return new OperationLock(mutex);
                }
            }
            catch (AbandonedMutexException)
            {
                // 権利を持ったまま強制終了したツールがあった。権利はこちらに移っているので、そのまま続けられる
                return new OperationLock(mutex);
            }

            mutex.Dispose();
            return null;
        }

        public void Dispose()
        {
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }

        /// <summary>フォルダごとに決まる名前を作る(名前には \ を使えず長さにも上限があるので、ハッシュにする)。</summary>
        private static string CreateName(string gameDirectory)
        {
            var normalized = Path.GetFullPath(gameDirectory).TrimEnd('\\').ToUpperInvariant();
            using var sha256 = SHA256.Create();
            var digest = sha256.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            return @"Local\R2JpPatcher-" + BitConverter.ToString(digest).Replace("-", string.Empty);
        }
    }
}
