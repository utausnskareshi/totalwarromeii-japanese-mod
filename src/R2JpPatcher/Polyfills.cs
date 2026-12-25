// .NET Framework 4.8 には無いが、新しい C# の構文(record / init)をコンパイルするために必要な型。
// 実行時の動作には関わらない目印の型なので、ここで定義するだけでよい。
namespace System.Runtime.CompilerServices
{
    /// <summary>record と init アクセサーのためにコンパイラが参照する型。</summary>
    internal static class IsExternalInit
    {
    }
}
