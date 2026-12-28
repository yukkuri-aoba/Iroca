// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    // ウィンドウの寸法とメニューの場所(UI だけが使う値)。表示文字列の正は Localization に残し、ここでは
    // 多言語化しない値だけを持つ。Core と共有するプレビューの寸法は Core の IrocaConsts.Preview
    // (0.4.0 の計画の 3-3 で IrocaConsts から分けた)。
    internal static class IrocaUiConsts {
        public const string MenuPath = "Tools/いろか";

        public static class Layout {
            public const float SideBySideMinWidth = 600f;
            public const float LeftColumnRatio = 0.4f;
            // 設定列の下限幅。設定行(日本語ラベル＋スライダー＋数値フィールド)が右端で
            // 切れずに収まる幅。SettingsLabelWidth は内容幅の 45% をラベルに割くので、
            // 最長ラベル(「連続領域モード (Flood Fill)」「境界クリーンアップ（α分解）」)の
            // 実測必要幅 ~138px を満たすにはカラム幅 320px が要る。280 時代は labelWidth が
            // 120px まで縮み、実ウィンドウのキャプチャでこれらのラベルが右端で欠けていた。
            // 列の左右の余白 12 と、300 のカード。
            public const float LeftColumnMin = 324f;
            // ウィンドウの端・列と列の間の余白(USS の「12」と同じ値)。
            public const float EdgeMargin = 12f;
            // 縦並びのウィンドウで、プレビューも本体に描くのに要る高さ。上の行・見出し・画像・下の帯と、設定列にカードの見出しと色の帯が
            // 見える分。これより低ければ、プレビューは別ウィンドウで見る。
            public const float StackedPreviewMinHeight = 700f;
            public const float LeftColumnMax = 450f;
            // 横並び時に右(プレビュー)カラムへ優先確保する幅。等倍(100%)の MaxSize px
            // プレビューが横スクロールバー無しで収まる幅＋外側縦バー(~13px)と丸めの余裕。
            // 左カラムは LeftColumnMin までの範囲でこの幅に譲る(テクスチャ非依存の固定値に
            // して、切替時に設定列の幅が動かないようにする)。
            // MaxSize=384 では 408 となり、既定ウィンドウ幅(728)＝左カラム下限 320 + 408 で
            // ちょうど収まる。512 時代は予約 536 が左カラムの幅を押し縮め、設定列の右端(数値
            // フィールド・ボタン)がプレビューの下に隠れて見えていた。
            public const float PreviewColumnReserve = IrocaConsts.Preview.MaxSize + 24f;
        }
    }
}
