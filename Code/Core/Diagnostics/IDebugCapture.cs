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

        /// <summary>
        /// 照合の段で、各画素の強さがどの関門で決まったかを記録する(<see cref="MatchReason"/> の値。
        /// 量子化をならした色で照合した画素は <see cref="MatchReason.QuantSmoothedFlag"/> を足す)。
        /// 記録があるときだけ、照合の直後(彩度の天井などの後段の前)に 1 回呼ぶ。
        /// </summary>
        void RecordMatchReasons(string zoneId, byte[] reasons, int width, int height);

        /// <summary>
        /// 新しい選択(素材の地図)の、領域ごとの追跡(<see cref="MaterialTrace"/>)を渡す。選択を計算したときだけ、選択の直後に 1 回呼ぶ
        /// (選択キャッシュから復元したときは呼ばない)。記録は借りずに持ってよい(ポインターの欄 <see cref="MaterialTrace.Labels"/>・<see cref="MaterialTrace.Strength"/>・
        /// <see cref="MaterialTrace.PixelRule"/> だけは、呼ばれている間しか読めない)。
        /// </summary>
        void RecordMaterialTrace(string zoneId, MaterialTrace trace);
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
        /// <summary>塗り足し(塗らずに残した台紙のうち、塗った所のすぐまわり)。強さの配列は変えない段なので、塗り足した画素を 1 にした、実効の強さを記録する。</summary>
        public const string Padding = "Padding";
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

    /// <summary>
    /// 照合(ColorZone.Matcher)で、画素の強さがどの関門で決まったか(記録があるときだけ照合が書く。
    /// <see cref="IDebugCapture.RecordMatchReasons"/>)。サンプルが複数あるときは、強さを決めたサンプルの理由
    /// (どのサンプルでも 0 なら主サンプルの理由)。番号は記録の中でだけ使う(保存しない)。
    /// </summary>
    internal enum MatchReason : byte {
        /// <summary>記録されていない。</summary>
        None = 0,
        /// <summary>除外マスクの画素(照合しない)。</summary>
        Excluded = 1,
        /// <summary>ゾーンが無効。</summary>
        Disabled = 2,
        /// <summary>矩形モードで矩形の中。</summary>
        RectInside = 3,
        /// <summary>矩形モードで矩形の外。</summary>
        RectOutside = 4,

        // ── 選ばれなかった(強さ 0) ──
        /// <summary>彩度ガード(高彩度のサンプルで、画素の彩度が床より低い)。</summary>
        SaturationGuard = 10,
        /// <summary>グレーモード: 距離(RGB・暗いサンプルは彩度へ寄せた距離)が許容の外。</summary>
        GrayFar = 11,
        /// <summary>グレーモード: 暗いサンプルの輝度超過の罰が無ければ許容の内だった。</summary>
        GrayLumExcess = 12,
        /// <summary>グレーモード: 中性の罰(彩度整合ゲート)が無ければ許容の内だった。</summary>
        GrayNeutralPenalty = 13,
        /// <summary>グレーモード: 許容の内だが、照合の上限距離(matchCutoff)で切った。</summary>
        GrayCutoff = 14,
        /// <summary>有彩: ハイブリッド距離が許容の外。距離の項のうち色相が最も大きい。</summary>
        HueFar = 15,
        /// <summary>有彩: ハイブリッド距離が許容の外。彩度の差の項が最も大きい。</summary>
        SatFar = 16,
        /// <summary>有彩: ハイブリッド距離が許容の外。明るさの差の項が最も大きい。</summary>
        ValueFar = 17,
        /// <summary>有彩: ハイブリッド距離が許容の外。RGB の距離の項が最も大きい(色の確信度の低いサンプル)。</summary>
        RgbFar = 18,
        /// <summary>有彩: 距離は許容の内だが、彩度の確信度(画素の彩度がサンプルに比べて低い)で 0。</summary>
        SatGate = 19,

        // ── 選ばれた(強さ > 0) ──
        /// <summary>グレーモードで選ばれ、芯(matchConf &gt; 0)。</summary>
        GrayMatch = 30,
        /// <summary>有彩で、免除なしで選ばれ、芯。</summary>
        ChromaMatch = 31,
        /// <summary>選ばれたが、色がサンプルから遠く芯にならない(matchConf = 0)。</summary>
        MatchNotCore = 32,
        /// <summary>暗部の免除が無ければ選ばれない。</summary>
        DarkForgiven = 33,
        /// <summary>明部の免除が無ければ選ばれない(芯にはなる)。</summary>
        BrightForgiven = 34,
        /// <summary>明部の免除でしか選ばれない淡い画素で、芯にしない(塗る選択の照合だけ)。</summary>
        PaleNotCore = 35,

        /// <summary>記録のために呼び直した強さが、照合の段の強さと合わなかった(記録の誤り。出たら記録を直す)。</summary>
        Inconsistent = 127,
        /// <summary>量子化のならし(TryQuantSmoothedColor)の色で照合したことを表すフラグ(上の値に足す)。</summary>
        QuantSmoothedFlag = 128,
    }
}
