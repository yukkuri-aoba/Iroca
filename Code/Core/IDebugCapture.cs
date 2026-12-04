// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    /// <summary>
    /// パイプライン透明化（診断/デバッグ）機能の本体側インターフェース。
    /// 実装は独立 asmdef（Code/Debug/、asmdef 名 com.yukkuri-aoba.iroca.Editor.Debug）側にあり、
    /// 本体は型として存在を知らない。
    /// <see cref="DebugCaptureHooks.Factory"/> が null（= Code/Debug/ 未導入 or トグル OFF）の
    /// とき、本体パイプラインは何もキャプチャしないし、何も呼び出さない。
    /// </summary>
    internal interface IDebugCapture {
        /// <summary>
        /// ピクセル幅・高さを最初に通知する（capture 対象の解像度を確定）。
        /// </summary>
        void BeginCapture(int width, int height);

        /// <summary>
        /// 各ステップ完了直後の strength マップを記録する。
        /// 実装は受け取った strength の量子化コピーを取るので、呼び出し側は配列を引き続き利用してよい。
        /// </summary>
        void RecordStage(string zoneId, string stageName, float[] strength, int width, int height);

        /// <summary>
        /// AA 境界 decontamination で α 分解された aaMask を記録する。
        /// </summary>
        void RecordDecontamination(string zoneId, bool[] aaMask, int width, int height);

        /// <summary>
        /// Recolor 段で各ピクセルに適用されたサブブランチを記録する。
        /// <see cref="DebugBranch"/> の値が格納された byte[] を受け取る。
        /// </summary>
        void RecordRecolorBranches(string zoneId, byte[] branchMap, int width, int height);
    }

    /// <summary>
    /// パイプラインの段階識別子。マジック文字列散在を防ぐ。
    /// Debug ウィンドウの表示順は記録順（PixelProcessor が RecordStage を呼んだ順）。
    /// 段ごとに名前を分ける(同じ名前を 2 か所で記録すると、どの段が強さを変えたか区別できない)。
    /// 記録するのは、その段が走ったときだけ(走らなかった段の名前は出ない)。並びは記録される順。
    /// </summary>
    internal static class DebugStages {
        // ── 選択(RunSelection) ──
        /// <summary>照合(画素ごとの色の照合。除外マスクの画素は 0)。</summary>
        public const string Match = "Match";
        /// <summary>彩度の天井(グレーモードだけ。独立した高彩度の別素材を落とす)。</summary>
        public const string ChromaCeiling = "ChromaCeiling";
        /// <summary>閉領域の中性の復帰(グレーモードだけ。選択に囲まれた純白のツヤを戻す)。</summary>
        public const string EnclosedNeutral = "EnclosedNeutral";
        /// <summary>ハイライトの伝播(明部の候補を隣の強さから広げる)。</summary>
        public const string HighlightPropagate = "HighlightPropagate";
        /// <summary>ハイライトの帯成長(サンプル→白の軸の明部へ空間連結で伸ばす)。</summary>
        public const string HighlightBandGrow = "HighlightBandGrow";
        /// <summary>閉領域のハイライトの復帰(選択に囲まれた色相の回った有彩の芯)。</summary>
        public const string EnclosedHighlight = "EnclosedHighlight";
        /// <summary>閉領域の白へ抜けるグラデーションの穴埋め。</summary>
        public const string EnclosedNearWhite = "EnclosedNearWhite";
        /// <summary>連結成分の直前の除外の掛け直し(除外を連結の壁にする)。</summary>
        public const string ExclusionWall = "ExclusionWall";
        /// <summary>連結成分(確信度のコアを含む成分だけを残す)。</summary>
        public const string FloodFill = "FloodFill";
        public const string HoleFill = "HoleFill";
        public const string BoundaryRecover = "BoundaryRecover";
        public const string Blur = "Blur";
        /// <summary>選択キャッシュから復元した(照合〜ぼかしの途中の段は走っておらず、どの段が決めたかは分からない)。</summary>
        public const string SelectionCacheRestore = "SelectionCacheRestore";
        // ── マスクの契約と再着色(RunZone) ──
        /// <summary>マスクの契約の 1 つ目(除外の掛け直し。ぼかしのはみ出しを消す)。</summary>
        public const string MaskReapply = "MaskReapply";
        /// <summary>無彩の固め(無彩の塗り先で内部の強さを 1 にする)。</summary>
        public const string AchromaSolidify = "AchromaSolidify";
        /// <summary>デコンタミ(AA 縁の α 分解。背景が実質無い画素の強さを 1 にする)。</summary>
        public const string Decontaminate = "Decontaminate";
        /// <summary>含めるマスク(「ここも塗る」など。強さを 1 にする)。</summary>
        public const string Include = "Include";
        /// <summary>
        /// 混色帯の実効の強さ(混色帯モードだけ)。強さの配列そのものは変えない段なので、合成が使う重み
        /// (被覆率の画素は被覆率、素材と判定した画素は 1、ほかは強さ)を記録する。
        /// </summary>
        public const string MixtureBand = "MixtureBand";
        /// <summary>合成(強さは変えない。合成に入ったときの強さの配列をそのまま記録する)。</summary>
        public const string Recolor = "Recolor";
    }

    /// <summary>
    /// Recolor 段でピクセルに適用されたサブブランチ。byte 値として byte[] に格納する。
    /// </summary>
    internal enum DebugBranch : byte {
        None = 0,
        Base = 1,
        Highlight = 2,
        Shadow = 3,
        Decontaminate = 4,
    }
}
