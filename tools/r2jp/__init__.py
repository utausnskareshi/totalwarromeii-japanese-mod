# -*- coding: utf-8 -*-
"""ROME II 日本語化パッチの開発用ライブラリ。

配布するパッチツール本体は C#(src/)で、このパッケージは開発時にだけ使う。
    - packfile : PFH4 形式の pack の読み書き
    - locfile  : .loc(テキスト表)の読み書き
    - cuffont  : .cuf(ビットマップフォント)の読み書きとグリフ追加
    - linebreak: 日本語の折り返し位置(ゼロ幅スペース)の挿入
    - glyphgen : TrueType フォントから日本語グリフを描画
    - glyphdata: 配布用グリフデータの読み書き
    - textcodec: 訳文ファイル(TSV)の読み書きと原文ハッシュ
"""
