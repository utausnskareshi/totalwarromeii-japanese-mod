# 第三者のソフトウェア・データについて

## BIZ UDPゴシック / BIZ UDP明朝

日本語の文字は、次のフォントから生成したビットマップ(グリフ)をゲームのフォントに追加して表示しています。
歴史的会戦の地名の画像も、BIZ UDPMincho で描いています。

| フォント | 使っている書体 | 著作権表示 | 入手元 |
|---|---|---|---|
| BIZ UDPGothic | Regular / Bold | Copyright 2022 The BIZ UDGothic Project Authors | https://github.com/googlefonts/morisawa-biz-ud-gothic |
| BIZ UDPMincho | Regular / Bold | Copyright 2022 The BIZ UDMincho Project Authors | https://github.com/googlefonts/morisawa-biz-ud-mincho |

`third_party/fonts` のフォントファイルは、上の入手元の次のコミットにあるものを、変更せずに置いたものです。

- BIZ UDPGothic: `18934af56b9c003ca58c54bffbf226848cb11032`
- BIZ UDPMincho: `c30a6221b1f3d09afae9137ffe73c7cbec649947`

どちらも **SIL Open Font License, Version 1.1** で公開されています。ライセンスの全文は次の場所にあります。

- リポジトリ: [third_party/fonts/bizudpgothic/OFL.txt](third_party/fonts/bizudpgothic/OFL.txt)、
  [third_party/fonts/bizudpmincho/OFL.txt](third_party/fonts/bizudpmincho/OFL.txt)
- 配布 ZIP: `licenses` フォルダーの `OFL-BIZUDPGothic.txt`、`OFL-BIZUDPMincho.txt`

配布 ZIP にフォントファイル(.ttf)そのものは入っていません。入っているのは、上のフォントを決まった大きさで
描いたビットマップ(`r2jp-data.zip` の中の `glyphs/*.r2g`)です。このビットマップは上記フォントから派生した
データであり、同じ SIL Open Font License 1.1 の下で配布します。フォントの名称は使っていません。

## 開発にだけ使っているもの(配布 ZIP には入りません)

| ソフトウェア | 用途 | ライセンス |
|---|---|---|
| Pillow(FreeType を内蔵) | フォントからビットマップを描く | MIT-CMU(HPND)/ FreeType License |
| fontTools | フォントが収録している文字を調べる | MIT |

## 原作について

Total War: ROME II は The Creative Assembly Limited が開発し、SEGA が発売しているゲームです。
Total War、ROME II とそれらのロゴは、The Creative Assembly Limited または SEGA の商標または登録商標です。
このプロジェクトは非公式のもので、両社とは関係がありません。原作のデータ(テキスト、フォント、プログラムなど)は、
リポジトリにも配布 ZIP にも含めていません。
