using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;

namespace R2JpPatcher.Core
{
    /// <summary>コマンドラインで指定できる項目(通常の利用では何も指定しなくてよい)。</summary>
    /// <param name="GameDirectory">--game-dir: ゲームのフォルダを直接指定する(自動検出の代わり)。</param>
    /// <param name="DataPath">--data: 訳文データのパスを直接指定する(既定は exe と同じフォルダの r2jp-data.zip)。</param>
    /// <param name="BuildPackOutput">--build-pack: 画面を出さず、日本語化 pack を指定の場所へ作るだけで終了する(開発・検証用)。</param>
    public sealed record CommandLineOptions(string? GameDirectory, string? DataPath, string? BuildPackOutput)
    {
        private const string BuildPackOption = "--build-pack";

        /// <summary>
        /// 画面を出さない使い方(--build-pack)かどうか。引数が間違っていて Parse できないときにも使えるよう、名前だけを見る。
        /// </summary>
        public static bool IsWindowless(IReadOnlyList<string> arguments) =>
            arguments.Contains(BuildPackOption, StringComparer.OrdinalIgnoreCase);

        /// <summary>引数の並びを解釈する(純粋関数)。</summary>
        /// <exception cref="PatcherException">知らないオプション、値のないオプション。</exception>
        public static CommandLineOptions Parse(IReadOnlyList<string> arguments)
        {
            string? gameDirectory = null;
            string? dataPath = null;
            string? buildPackOutput = null;

            for (var i = 0; i < arguments.Count; i++)
            {
                var name = arguments[i];
                switch (name.ToLowerInvariant())
                {
                    case "--game-dir":
                        gameDirectory = TakeValue(arguments, ref i);
                        break;
                    case "--data":
                        dataPath = TakeValue(arguments, ref i);
                        break;
                    case BuildPackOption:
                        buildPackOutput = TakeValue(arguments, ref i);
                        break;
                    default:
                        throw new PatcherException($"知らないオプションです: {name}\n\n使えるオプション: --game-dir <フォルダ> / --data <r2jp-data.zip>");
                }
            }

            return new CommandLineOptions(gameDirectory, dataPath, buildPackOutput);
        }

        /// <summary>
        /// 使う訳文データの絶対パスを決める。
        /// 相対パスのまま持っていると、管理者として起動し直したときに別のフォルダを基準に探してしまう。
        /// </summary>
        /// <param name="defaultPath">--data を指定しなかったときのパス。</param>
        /// <exception cref="PatcherException">--data の値がパスとして使えない。</exception>
        public string ResolveDataPath(string defaultPath)
        {
            return DataPath == null ? defaultPath : ToFullPath("--data", DataPath);
        }

        /// <summary>--build-pack の出力先の絶対パスを決める。</summary>
        /// <param name="output">--build-pack の値。</param>
        /// <param name="gameDirectory">ゲームのフォルダ。元からあるファイルを上書きしないよう、この中へは出力しない。</param>
        /// <exception cref="PatcherException">値がパスとして使えない、ゲームのフォルダの中を指している。</exception>
        public static string ResolveOutputPath(string output, string gameDirectory)
        {
            var path = ToFullPath(BuildPackOption, output);
            var game = Path.GetFullPath(gameDirectory).TrimEnd('\\') + @"\";
            return path.StartsWith(game, StringComparison.OrdinalIgnoreCase)
                ? throw new PatcherException($"{BuildPackOption} の出力先に、ゲームのフォルダの中は指定できません: {path}")
                : path;
        }

        /// <summary>オプションの値を絶対パスにする。パスとして使えない値は、理由の分かる例外にする。</summary>
        private static string ToFullPath(string option, string value)
        {
            try
            {
                return Path.GetFullPath(value);
            }
            catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException || error is SecurityException)
            {
                throw new PatcherException($"{option} の値をパスとして使えません: {value}\n\n{error.Message}", PatcherErrorKind.General, error);
            }
        }

        private static string TakeValue(IReadOnlyList<string> arguments, ref int index)
        {
            var name = arguments[index];
            if (index + 1 >= arguments.Count)
            {
                throw new PatcherException($"オプション {name} には値が必要です。");
            }

            index++;
            if (string.IsNullOrWhiteSpace(arguments[index]))
            {
                // 「--game-dir ""」を指定なしと同じに扱うと、意図しないフォルダを対象にしてしまう
                throw new PatcherException($"オプション {name} の値が空です。");
            }

            return arguments[index];
        }
    }
}
