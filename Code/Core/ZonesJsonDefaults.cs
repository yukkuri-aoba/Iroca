// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    /// <summary>
    /// zones JSON スキーマ（"zones" / "settings" のフラット形式）の既定値の唯一の正。
    ///
    /// このスキーマには DTO が 2 つある:
    ///   1. Code/Automation/IrocaAutomation.cs の ZoneDto / SettingsDto
    ///      … 製品の入口（MCP・batchmode）。UnityEngine.JsonUtility でデシリアライズするため public フィールド。
    ///   2. scripts/headless-run/Harness.cs の ZoneCfg / SettingsCfg
    ///      … 検証ハーネスの入口。System.Text.Json でデシリアライズするため public プロパティ。
    ///
    /// **両者が既定値を各自リテラルで持っていたため乖離した。** 2026-08-06 時点で
    /// useFloodFill が製品 true / ハーネス false になっており、zones JSON がこのフィールドを
    /// 明示しないケースでは「テストが測る挙動」と「製品の挙動」が別物になっていた
    /// （tools/visual_review.py は 7 フィールドしか書かないため、出荷ゲートの視覚レビューまで
    /// 非製品既定で生成されていた）。Python プロキシが製品から乖離した過去の事故と同型で、
    /// 「実 C# を測る」という大原則に抜けができる。
    ///
    /// したがって **既定値リテラルをここ以外に書かないこと。** 両 DTO はこのクラスを参照し、
    /// 一致は dev_safe/Tests/regression/test_zones_schema_parity.py が機械検査する。
    ///
    /// なお ColorZone のフィールド既定値とは意図的に異なるものがある（例: tolerance は
    /// ColorZone が 0＝未設定センチネル、zones JSON は 0.2＝バッチで使える値）。
    /// ここは「JSON スキーマの既定」であって「ColorZone の既定」ではない。
    /// </summary>
    internal static class ZonesJsonDefaults {
        public const string Name = "Zone";
        // sample は白、target は黒。配列は DTO ごとに新しい実体が要る（共有すると
        // 1 ゾーンへの書き込みが全ゾーンに波及する）ので、定数ではなくファクトリで返す。
        public const float SampleR = 1f, SampleG = 1f, SampleB = 1f;
        public const float TargetR = 0f, TargetG = 0f, TargetB = 0f;

        // 塗る範囲の選び方("classic" / "material")。空 = 書いていない = 新しく作るゾーンの既定(SelectionDefaults.ForNewZones)。
        public const string SelectionMethod = "";

        public const float Tolerance = 0.2f;
        public const float ValueBlend = 1.0f;
        public const float EdgeSoftness = 0.0f;
        public const float SaturationStrictness = 0.5f;
        public const float SaturationGuard = 0.0f;
        public const float ChromaThreshold = 0.05f;
        public const float ShadowDesaturation = 0.35f;
        public const float ShadowForgivenessSatMin = 0.05f;
        // 陰影の明度下限。0 = 無効(ColorZone の既定と同じ)。証拠つき自動調整だけが導出する。
        public const float ShadowValueFloor = 0f;
        public const float PartSatCeiling = 0f;
        public const float PartHueBand = 0f;
        // 彩度天井(グレーモード専用)。0 = 自動(ColorZone の既定と同じ)。証拠つき自動調整だけが導出する。
        public const float ChromaCeiling = 0f;
        // 穴埋めの余白。0 = 余白なし(ColorZone の既定と同じ)。証拠つき自動調整だけが入れる。
        public const float HoleFillMargin = 0f;
        // 照合の上限距離。0 = 無効(ColorZone の既定と同じ)。製品では自動調整だけが入れる(ハーネスの AUTOTUNE の
        // 出力を、自動調整なしで再現するときに書く)。
        public const float MatchCutoff = 0f;
        public const float OutputSaturation = 1.0f;
        // 既定 OFF。**ColorZone.highlightRecovery（= true）と意図的に異なる。**
        //
        // UI ではこの値を自動調整がテクスチャ統計から決める（ZoneAutoTuner.cs の
        // highlightCandidates 判定 + ZoneAutoTuner.Verify.cs の成長テストによる拒否）。
        // ColorZone の既定 true は「自動調整を一度も走らせていないゾーンの初期値」でしかない。
        // 一方 zones JSON 経路（MCP・batchmode）には自動調整が無く、ここの値がテクスチャに
        // 関係なくそのまま使われる。
        //
        // 2026-08-07 に true へ揃えて GT で実測したところ、70 ケース平均で
        // IoU 0.6150→0.6060 / Precision 0.6315→0.6200 / Recall 0.9520→0.9724 となり、
        // 悪化が 2 被写体に集中した（黒い布は Recall 1.000 のまま
        // IoU 0.718→0.654 の純粋な過検出、白い服は IoU 0.199→0.144）。
        // テクスチャ適応のない固定既定としては、再現率より過検出耐性を取る false が妥当。
        // 明部の回復が要るバッチ呼び出しは JSON で true を明示すること。
        public const bool HighlightRecovery = false;
        public const bool HighlightBandExpand = true;
        public const bool ApplyHighlightWash = false;
        // 俯瞰スポイト補正(wash 用サンプル明度の自動導出)。ColorZone.autoHighlightSample と同既定。
        // 2026-08-15 まで zones JSON 経路(製品/ハーネスとも)は false ハードコードでパース不能だった
        // (dev_safe/docs/specular-hue-drift-2026-08.md §5a)。
        public const bool AutoHighlightSample = false;
        // 既定 ON: 影をスポイトしても出力が過度に明るく/ベタ塗りにならないよう、再着色アンカーを
        // 領域の代表地色から自動推定する（ColorZone.autoRecolorAnchor と同既定）。
        public const bool AutoRecolorAnchor = true;
        public const int LayerIndex = 0;
        // 連続領域モード（連結成分アンカリング）。既定 ON＝製品 UI の標準および
        // ColorZone.useFloodFill と一致。自動アンカリング（シード非依存）なのでバッチでも安全。
        // 従来どおり絞り込みたくない場合は JSON で false を明示する。
        public const bool UseFloodFill = true;

        public const float EdgeFeather = RecolorSettings.DefaultEdgeFeather;
        public const int AntiAliasCleanup = RecolorSettings.DefaultAntiAliasCleanup;
        public const int HoleFillPasses = RecolorSettings.DefaultHoleFillPasses;
        public const int HoleFillMinNeighbors = RecolorSettings.DefaultHoleFillMinNeighbors;
        public const float RelaxedSatMin = RecolorSettings.DefaultRelaxedSatMin;
        public const float RelaxedSatRamp = RecolorSettings.DefaultRelaxedSatRamp;
        public const bool UseDecontamination = RecolorSettings.DefaultUseDecontamination;
        public const int DecontaminationRadius = RecolorSettings.DefaultDecontaminationRadius;

        /// <summary>既定のサンプル色 [r,g,b]。呼び出しごとに新しい配列を返す。</summary>
        public static float[] NewSample() { return new float[] { SampleR, SampleG, SampleB }; }

        /// <summary>既定のターゲット色 [r,g,b]。呼び出しごとに新しい配列を返す。</summary>
        public static float[] NewTarget() { return new float[] { TargetR, TargetG, TargetB }; }
    }
}
