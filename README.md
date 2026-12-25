# Total War: ROME II 日本語化パッチ(Epic Games 版)

Epic Games 版 **Total War: ROME II – Emperor Edition** のゲーム内テキストを日本語にする、非公式のパッチツールです。
ボタン 1 つで日本語化でき、同じボタンで元の英語に戻せます。

> このプロジェクトは非公式のもので、The Creative Assembly Limited および SEGA とは関係がありません。
> 利用は自己責任でお願いします。

## 特長

- **元のファイルを書き換えません。** ゲームの `data` フォルダーにファイルを 1 個(`rome_test.pack`)追加するだけです。
  元に戻すときは、そのファイルを削除します。
- **オフラインで動きます。** パッチツールは通信を一切行いません。
- **原作のデータを含みません。** 配布物に入っているのは、訳文、日本語の文字のデータ、このプロジェクトで描いた
  地名の画像だけで、お使いの PC にあるゲームのデータと組み合わせて、その場で日本語化用のファイルを作ります。
- 追加のランタイムは不要です(.NET Framework 4.8 は Windows 10 / 11 に標準で入っています)。

## 動作環境

| | |
|---|---|
| ゲーム | Epic Games 版 Total War: ROME II – Emperor Edition(v2.4.4 Build 1339 で確認) |
| OS | Windows 10 / 11 |
| 必要なもの | .NET Framework 4.8、空き容量 約 300 MB |

Steam 版など、Epic Games 版以外では確認していません。

## 使い方

1. [Releases](../../releases) から `R2JpPatcher-<バージョン>.zip` をダウンロードして、好きな場所に展開します。
2. ゲームと Total War Launcher を終了しておきます。
3. `R2JpPatcher.exe` を起動します。ゲームのインストール先は自動で探します
   (見つからない場合は、その旨を表示して終了します)。
   「Windows によって PC が保護されました」と表示されたときは、「詳細情報」→「実行」を押してください。
   このツールにはコード署名をしていないため、この表示が出ることがあります。
4. **「日本語化する」** を押します。数十秒で終わります。
5. ゲームを起動すると、日本語で表示されます。

### 元に戻す

`R2JpPatcher.exe` を起動して **「元に戻す」** を押すと、日本語化する前の状態に戻ります。

### ゲームが更新されたとき

ゲームの更新でテキストが変わると、パッチツールが「適用し直す」ことを案内します。ボタンを押すと、
新しいゲームのデータに合わせて作り直します(原文が変わった箇所は、対応する訳文ができるまで英語で表示されます)。

### うまくいかないとき

- インストール先が見つからない: コマンドプロンプトから `R2JpPatcher.exe --game-dir "<ROME II のフォルダー>"` で指定できます。
- 書き込めない: ゲームを `Program Files` などに入れている場合は、管理者として実行する確認が出ます。
- 動作の記録は、`R2JpPatcher.exe` と同じフォルダーの `R2JpPatcher.log` に残ります。フォルダーの場所として
  Windows の利用者名が入ることがあるので、Issues に貼るときは、その部分を消してください。

## 翻訳の範囲

| 日本語になるもの | 日本語にならないもの |
|---|---|
| メニュー、設定、キャンペーン、戦闘、外交、政治、出来事、任務、助言、ツールチップ、部隊・建物・技術・人物の名前と説明(歴史の解説を含む)、字幕、歴史的会戦の導入地図に重ねて表示される地名 | ゲーム内百科事典(公式サイトをブラウザーで開く仕組みのため)、音声、字幕のデータが無い動画、絵に描き込まれた文字(ロゴや背景の地図の地名など)、Total War Launcher |

- 訳文は、AI(Claude)が翻訳し、原文と突き合わせて AI がもう一度見直したうえで、用語集と自動検証で整えたものです。
  全文を人が校正したものではありません。誤訳や不自然な訳を見つけたら、Issues で教えてください。
- 人名・地名などの固有名詞はカタカナで表記しています。
- ローマの人物の個人名は、原作と同じく先頭の 1 文字に略して表示されます(例: 「ル. ユリウス リボ」)。
  ゲームの仕組みによるもので、訳文では変えられません。
- このパッチの pack は、ほかの pack より優先して読み込まれる形式(movie 形式)です。テキストや UI の画像を変える
  MOD と併用すると、重なる部分はこのパッチの内容が表示されます。
- マルチプレイヤーでの動作は確認していません。

## 開発者向け

### 構成

| 場所 | 内容 |
|---|---|
| `src/R2JpPatcher` | パッチツール本体(C# / Windows フォーム / .NET Framework 4.8) |
| `tools` | 配布物を作るためのスクリプト(Python 3.12 以降) |
| `translation/text` | 訳文(表ごとの TSV。キー・原文のハッシュ・訳文) |
| `translation/images` | 日本語で描き直した画像(歴史的会戦の地名ラベル)と、その指定 |
| `third_party/fonts` | 日本語の文字の元にしているフォント(BIZ UDPゴシック / BIZ UDP明朝) |

`work/` と `dist/` は作業用で、原作のデータやそれを元に作ったファイルが入るため、リポジトリには含めません。

### ビルド

```powershell
# パッチツール
dotnet build R2JpPatcher.sln -c Release

# Python の環境
python -m venv .venv
.venv\Scripts\python -m pip install -r tools/requirements.txt

# 配布物(ROME II がインストールされている PC で実行します)
.venv\Scripts\python -I -X utf8 tools/extract_source.py     # 原文とフォントを work/ に取り出す
.venv\Scripts\python -I -X utf8 tools/draw_labels.py --check # 地名の画像が指定どおりか確かめる(描き直すときは --check を外す)
.venv\Scripts\python -I -X utf8 tools/build_data.py         # 訳文と文字のデータ dist/r2jp-data.zip を作る
.venv\Scripts\python -I -X utf8 tools/make_dist.py          # 配布 ZIP を dist/ に作る
```

### 仕組み

ゲームは `data` フォルダーの pack ファイルを読み込み、後から読んだ pack の内容で前の内容を上書きします。
パッチツールは、英語のテキスト(`local_en.pack`)を読み、訳文がある行だけを日本語に置き換えたテキストと、
日本語の文字を追加したフォント、日本語で描き直した地名の画像を、新しい pack(`rome_test.pack`)として書き出します。
この pack は、ゲーム本体の画像よりも後に読み込まれるように、movie 形式にしています。訳文は
「キー」と「原文のハッシュ」で照合するので、ゲームの更新で原文が変わった行は、古い訳文が誤って当たることなく
英語のまま残ります。

## ライセンス

- プログラム(`src/`、`tools/`): [MIT License](LICENSE)
- フォントと、そこから生成した文字のデータ: SIL Open Font License 1.1([THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md))

### 訳文の扱い

`translation/` の訳文は、原作のテキストを翻訳したものです。原作のテキストの権利は The Creative Assembly Limited と
SEGA にあり、訳文は MIT License の対象ではありません。訳文のうちこのプロジェクトが権利を持つ部分については、
非営利の目的に限り、利用・改変・再配布を認めます。権利者から求めがあった場合は、公開を取りやめます。

Total War、ROME II は The Creative Assembly Limited または SEGA の商標または登録商標です。
