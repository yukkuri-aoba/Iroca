// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    internal static class IrocaColors {
        public static Color ActiveMaskTarget =>
            EditorGUIUtility.isProSkin
                ? new Color(0.45f, 0.65f, 0.95f)
                : new Color(0.30f, 0.55f, 0.85f);

        // プレビューの見出しの「ソロ表示中」の文字。枠線向けの ActiveMaskTarget は、ライトのスキンの灰色の地では小さい文字が読めない
        // (コントラスト約 2:1)ので、ライトだけ濃くする(約 5:1)。
        public static Color SoloText =>
            EditorGUIUtility.isProSkin ? ActiveMaskTarget : new Color(0.05f, 0.30f, 0.60f);

        // エディタのウィンドウ地の色（Unity 既定の Pro / Personal スキン）。下の要素に重ねて描く帯の下地に使う。
        public static Color WindowBackground =>
            EditorGUIUtility.isProSkin
                ? new Color32(56, 56, 56, 255)
                : new Color32(194, 194, 194, 255);

        // ── プレビューの中で IMGUI で描く分の配色(iroca-theme.uss の 2 つの配色と同じ値) ──
        /// <summary>画像のまわりの地。</summary>
        public static Color PreviewStage => EditorGUIUtility.isProSkin ? new Color32(0x30, 0x30, 0x30, 255) : new Color32(0xd8, 0xd8, 0xd8, 255);
        /// <summary>浮かぶ板の地・枠・文字。</summary>
        public static Color Panel => EditorGUIUtility.isProSkin ? new Color32(0x27, 0x27, 0x29, 255) : new Color32(255, 255, 255, 255);
        public static Color Line => EditorGUIUtility.isProSkin ? new Color32(0x43, 0x43, 0x48, 255) : new Color32(0xcd, 0xcb, 0xc7, 255);
        public static Color Ink => EditorGUIUtility.isProSkin ? new Color32(0xed, 0xed, 0xf0, 255) : new Color32(0x1d, 0x1d, 0x1f, 255);
        public static Color Dim => EditorGUIUtility.isProSkin ? new Color32(0xa9, 0xa9, 0xb2, 255) : new Color32(0x62, 0x5f, 0x59, 255);
        /// <summary>白い線をはさむ暗い線(白い布の上でも見えるように)。</summary>
        public static Color MarkOutline => new Color32(0x11, 0x11, 0x11, 255);

        public static Color ExcludeButton =>
            EditorGUIUtility.isProSkin
                ? new Color(1f, 0.55f, 0.55f)
                : new Color(0.85f, 0.30f, 0.30f);

        public static Color IncludeButton =>
            EditorGUIUtility.isProSkin
                ? new Color(0.55f, 1f, 0.55f)
                : new Color(0.30f, 0.75f, 0.30f);

        // ブラシカーソルは「いま塗ろうとしているマスクの色」を映す。オーバーレイと同じ
        // 赤=除外 / 緑=含める にしておかないと、含めるマスクを塗っている最中に赤い
        // カーソルが出て意味が食い違う（2026-09-11 の UX 見直し。以前はカーソル色が
        // 塗る/消すの別を表しており、マスクの種類とは無関係だった）。
        public static Color BrushCursorExclude => new Color(1f, 0f, 0f, 0.5f);
        public static Color BrushCursorInclude => new Color(0f, 1f, 0f, 0.5f);
        // 消しゴムはどちらの種類でも「取り除く」操作なので、種類の色を出さず中立の白にする。
        public static Color BrushCursorErase => new Color(1f, 1f, 1f, 0.45f);

        // UV の島の輪郭。マスクの塗り(赤=除外 / 緑=含める / ゾーン色)と取り違えないよう線だけで出し、
        // どんな生地の上でも見えるよう、暗い影を 1px ずらして下に敷く。
        public static Color MeshIslandLine => new Color(1f, 0.9f, 0.2f, 0.9f);
        public static Color MeshIslandLineShadow => new Color(0f, 0f, 0f, 0.6f);

        // Scene でモデルをクリックした場所。マスクの赤・緑、ゾーン色の塗り、島の輪郭の黄と別の色にする。
        public static Color SceneHighlight => new Color(0.25f, 0.9f, 1f, 0.95f);

        // Scene でクリックした部分が別のテクスチャだったときの案内の下地。灰色の文字のヒントと見分けられるよう、
        // Scene の場所の表示と同じ水色を薄く敷く。
        public static Color SceneOtherNotice =>
            EditorGUIUtility.isProSkin
                ? new Color(0.25f, 0.9f, 1f, 0.16f)
                : new Color(0.10f, 0.55f, 0.85f, 0.18f);
    }
}
