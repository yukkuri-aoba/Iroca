// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    /// <summary>新しい選択(<see cref="MaterialMap.SelectedRegions(ColorZone,int,int,out bool[],MaterialTrace)"/> とその後の段)の、領域ごとの追跡の段。番号は記録の中でだけ使う(保存しない)。</summary>
    internal enum MaterialStage : byte {
        None = 0,
        /// <summary>素材で選ぶ(スポイトの素材と同じ素材の領域)。</summary>
        Material = 1,
        /// <summary>管(色の幅と、明度の上端)で落とす。</summary>
        Tube = 2,
        /// <summary>管の芯と、なだらかなつながり。</summary>
        KeepCore = 3,
        /// <summary>提案に見えた領域を足す。</summary>
        EvidenceSeen = 4,
        /// <summary>提案の小さな点と同じ色の領域を、つながりで足す。</summary>
        EvidenceSpread = 5,
        /// <summary>ツヤ(囲まれた淡い小さな領域)を足す。</summary>
        Glint = 6,
        /// <summary>広さを上げたときに、選んだ素材の落とした領域を足す。</summary>
        Widen = 7,
        /// <summary>シードからつながる領域に絞る。</summary>
        KeepConnected = 8,
        /// <summary>色移りの升。</summary>
        Tint = 9,
        /// <summary>面ごとに過半でそろえる(<see cref="FaceMap"/>)。</summary>
        Face = 11,
        /// <summary>塗った色と同じ色なのに残っている片を足す(<see cref="FaceMap.SameColorLeftovers"/>)。</summary>
        SameColor = 12,
        /// <summary>細かい模様(刺しゅうの糸・粒)ごとに過半でそろえる。</summary>
        Pattern = 13,
        /// <summary>つまみを既定より下げたとき、スポイト色から遠い部分を外す。</summary>
        Narrow = 14,
        /// <summary>帯や柄の上の、布と同じ色のぼけた小さい点を足す(いちばん最後に走る)。</summary>
        BlurredDot = 15,
        /// <summary>つまみで足す素材の領域を、管で外れていても選ぶ。</summary>
        ExtraMaterial = 16,
        /// <summary>平らに塗られた同じ色の部品の扱いを、広い方にそろえる(<see cref="MaterialMap.AgreeOnFlatColors"/>)。</summary>
        FlatColor = 17,
        /// <summary>押した布と同じ色の台紙を外す(<see cref="RegionMap.Sheet"/>。広げる前では、いちばん最後に走る)。</summary>
        Sheet = 18,
    }

    /// <summary>判定の理由の種類。量(Value)としきい(Limit)の意味はそれぞれのコメントに書く。</summary>
    internal enum MaterialReason : byte {
        None = 0,
        /// <summary>入った: 選んだ素材の領域。Value = 領域の素材の番号・Limit = クリックの素材の番号。</summary>
        MaterialPicked = 1,
        /// <summary>入らなかった: 別の素材。Value = 領域の素材の番号・Limit = クリックの素材の番号。</summary>
        OtherMaterial = 2,
        /// <summary>管の上端より明るい。Value = 領域の明度 L・Limit = 管の上端。</summary>
        TubeLightHigh = 4,
        /// <summary>管の幅の外。Value = 管の線からの残差・Limit = 幅。</summary>
        TubeWidth = 5,
        /// <summary>芯の明度の範囲の外。Value = 明度 L・Limit = 範囲の近い方の端。</summary>
        CoreLight = 6,
        /// <summary>芯の色相の向きの外。Value = 向きの外れ・Limit = 幅。</summary>
        CoreHue = 7,
        /// <summary>芯の外だが、なだらかな接触でつながって戻った。Value = 接触の強さ(なだらかな辺の数)・Limit = 0。</summary>
        SoftJoined = 8,
        /// <summary>提案に見えた色で管に入るので足した。Value = 管の線からの残差・Limit = 幅。</summary>
        EvidenceSeen = 9,
        /// <summary>無彩の守りで足さなかった。Value = 領域の彩度・Limit = 管の中心までの距離(彩度がこれより小さいと守る)。</summary>
        NeutralGuard = 10,
        /// <summary>提案の小さな点と同じ色で、選んだ領域から同じ色だけを通ってつながったので足した。量・しきいは無い。</summary>
        SpreadConnected = 11,
        /// <summary>提案の小さな点と同じ色だが、選んだ領域につながらないので足さなかった。量・しきいは無い。</summary>
        SpreadDisconnected = 12,
        /// <summary>ツヤとして足した。Value = 選んだ領域との接触の割合・Limit = その下限。</summary>
        GlintAdded = 13,
        /// <summary>ツヤの候補だが、選んだ領域との接触が足りない。Value = 接触の割合・Limit = 下限。</summary>
        GlintContactLow = 14,
        /// <summary>ツヤの候補だが、なだらかな接触が足りない(小さいことの免除も無い)。Value = なだらかな割合・Limit = 下限。</summary>
        GlintNotSoft = 15,
        /// <summary>ツヤの候補だが、選んだ隣より暗い。Value = 領域の明度・Limit = 隣の明度の平均。</summary>
        GlintDarker = 16,
        /// <summary>ツヤの候補だが、選んだ隣より彩度が高い。Value = 領域の彩度・Limit = 隣の彩度の平均 + 余白。</summary>
        GlintChroma = 17,
        /// <summary>ツヤの候補だが、色みが、選んだ隣の色みと無彩を結ぶ線から外れている(布の色に白い光が混ざった色でない)。Value = 線からの距離・Limit = 余裕。</summary>
        GlintHue = 39,
        /// <summary>ツヤの候補だが、大きすぎて足さない(選んだ領域との接触は足りている。なだらかさ・明るさ・彩度は見ていない)。Value = 領域の面積の割合(見える面積に対して)・Limit = その上限(GlintArea)。</summary>
        GlintTooLarge = 32,
        /// <summary>広げて足した(管の外へ)。Value = 管の幅に対する残差の比・Limit = その上限。</summary>
        WidenAdded = 18,
        /// <summary>広げる順の内で足した。Value = 領域の距離・Limit = 最後に足した領域の距離。</summary>
        WidenOrder = 22,
        /// <summary>広げても戻さない: 管の中(明度・幅とも内側)にあるのに、別の段(外した段は DropStage の欄)が外した領域。Value = 管の線からの残差・Limit = 幅。</summary>
        WidenKeptOut = 31,
        /// <summary>シードにつながらないので外した。量・しきいは無い。</summary>
        NotConnectedToSeed = 23,
        /// <summary>色移りの升として塗る。Value = 島の接触の割合・Limit = その下限。</summary>
        TintAccepted = 24,
        /// <summary>色移りの島だが、選んだ領域との接触が足りない。Value = 島の接触の割合・Limit = 下限。</summary>
        TintContact = 25,
        /// <summary>色移りの島だが、島が選んだ領域より大きい。Value = 島の面積・Limit = 接する選んだ領域の面積。</summary>
        TintDirection = 26,
        /// <summary>色移りの島だが、選んだ色の色みが短い。Value = 色みの長さの 2 乗・Limit = 下限の 2 乗。</summary>
        TintLength = 27,
        /// <summary>色移りの島だが、囲まれていない(外へつながる)。量・しきいは無い。</summary>
        TintOpen = 28,
        /// <summary>色移りの升に採った島の中のツヤの仮の選択(E)なので、硬い選択から外した。量・しきいは無い。</summary>
        TintTakesGlint = 29,
        /// <summary>色移りの島だが、全部塗ると決まった面の中のツヤの仮の選択(E)だけでできていて、もっと淡い選んだ領域に接している(柄でなく、布の濃い所と淡い所の間の色)。選んだままにする。量・しきいは無い。</summary>
        TintBetweenPainted = 42,
        /// <summary>つまみで広げるとき、背景(余白)の領域は候補にしない(クリックが背景の上のときは除く)。量・しきいは無い。</summary>
        Background = 33,
        /// <summary>同じ面(まだらになる面は、中を分けた部分)の画素の過半が選ばれているので足した。Value = 選ばれた割合・Limit = そのしきい(過半。押した領域のある面は、その割合まで下がる)。</summary>
        FaceAdded = 34,
        /// <summary>同じ面(まだらになる面は、中を分けた部分)の画素の過半が選ばれていないので外した(段が Widen なら、つまみで広げた分)。Value = 選ばれた割合・Limit = 過半。</summary>
        FaceDropped = 35,
        /// <summary>つまみで広げて、同じ面の画素の過半が入ったので、面の残りも足した。Value = 入った割合・Limit = 過半。</summary>
        WidenRejoined = 36,
        /// <summary>同じ島の中で塗った色と同じ色の片なので足した。Value = 片の中の、同じ色の画素の割合・Limit = 過半。</summary>
        SameColorAdded = 37,
        /// <summary>選んだ領域からなだらかに続く淡い所なので、色移りの升にした(<see cref="MaterialMap.TintRegions"/>)。量・しきいは無い。</summary>
        TintSoft = 38,
        /// <summary>平らに塗られた同じ色の部品の、広い方が塗る側なので足した(<see cref="MaterialMap.AgreeOnFlatColors"/>)。量・しきいは無い。</summary>
        FlatColorAdded = 40,
        /// <summary>平らに塗られた同じ色の部品の、広い方が塗らない側なので外した。量・しきいは無い。</summary>
        FlatColorDropped = 41,
        /// <summary>色相の向きだけが芯の外だが、選んだ所に囲まれているので戻した(布の上の縫い目など)。Value = 続きの外(余白を除く)と接する長さのうち、選んだ領域と接する割合・Limit = 過半。</summary>
        Enclosed = 43,
        /// <summary>選んだ布に囲まれた柄の上の、ごく小さい点で、色が布とまわりの混色なので足した。Value = 混色の中の布の割合・Limit = 過半。</summary>
        BlurredDot = 44,
        /// <summary>同じ模様の、押した素材の画素の過半が選ばれているので足した。Value = 選ばれた割合・Limit = そのしきい(過半。押した領域のある模様は、その割合まで下がる)。</summary>
        PatternAdded = 45,
        /// <summary>同じ模様の、押した素材の画素の過半が選ばれていないので外した(段が Widen なら、つまみで広げた分)。Value = 選ばれた割合・Limit = 過半。</summary>
        PatternDropped = 46,
        /// <summary>つまみで広げて、同じ模様の画素の過半が入ったので、模様の残りも足した。Value = 入った割合・Limit = 過半。</summary>
        WidenPatternRejoined = 47,
        /// <summary>つまみを下げて、部分の平均の色がスポイト色から離れすぎになった。Value = 離れた階調の数・Limit = 離れてよい階調の数。</summary>
        NarrowTooFar = 48,
        /// <summary>許容範囲が 0 なので、何も塗らない。量・しきいは無い。</summary>
        ToleranceZero = 49,
        /// <summary>つまみで足す素材の領域なので、管で外れていても選んだ。Value = 領域の素材の番号・Limit は無い。</summary>
        ExtraMaterial = 50,
        /// <summary>台紙か、台紙の側に付く所(見分けの付かない所・塗らない部品のぼけ)なので外した。量・しきいは無い。</summary>
        SheetSkipped = 51,
    }

    /// <summary>画素の強さを決めた式(<see cref="PixelProcessor.MaterialStrengthRows"/>)。番号は記録の中でだけ使う(保存しない)。</summary>
    internal enum MaterialPixelRule : byte {
        /// <summary>塗らない領域の画素で、縁や細い線の式も当てはまらない(強さ 0)。</summary>
        None = 0,
        /// <summary>塗る領域の画素(強さ 1)。</summary>
        Region = 1,
        /// <summary>色移りの升の式。</summary>
        TintCell = 2,
        /// <summary>細い領域の画素を、両側の面の色の混ざりとみた、塗る側の割合。</summary>
        ThinCoverage = 3,
        /// <summary>小さな塊の画素を、隣の塗る画素と地の色の混ざりとみた、塗る側の割合。</summary>
        RimShare = 4,
        /// <summary>1〜2 画素の線とその縁を、線がどちらの面の物かから決めた割合。</summary>
        EdgeShare = 5,
        /// <summary>塗る領域と塗らない領域の混色の、塗る側の被覆率。</summary>
        Mixture = 6,
        /// <summary>色移りの升と塗らない領域の混色: 升の式 × 升の側の被覆率。</summary>
        TintMixture = 7,
        /// <summary>塗る領域と色移りの升の混色: 升の式。</summary>
        TintBeside = 8,
        /// <summary>塗るはずが、除外の壁でシードから切り離されたので 0 にした。</summary>
        CutByExclusion = 9,
        /// <summary>塗るはずが、どこにもつながらない半透明なので 0 にした。</summary>
        DetachedTranslucent = 10,
        /// <summary>塗る領域だが、島の外の背景か、塗らない島のまわりに描いてある物(<see cref="BareGround"/>)なので 0 にした。</summary>
        OutsideCloth = 11,
    }

    /// <summary>
    /// 新しい選択の、領域ごとの追跡。「なぜこの領域を塗った/塗らなかったか」を、入った段・外した段・理由・量としきいで持つ。
    /// <para>
    /// 持ち主は呼び出し側(記録があるときだけ <see cref="PixelProcessor"/> が作る)。段の関数は <c>trace?.…</c> と書くだけで、null のとき何も確保せず出力も変えない。
    /// 領域ごとの最後の答え(段・理由・量・しきい)と、起きた順の履歴(<see cref="Steps"/>)を持つ。画素ごとの物は、最後に呼び出し側が書き足す。
    /// 段を足したら、その段の関数の中で Enter / Drop / Reject を呼び、呼び出し側で <see cref="EndStage"/> を呼ぶ。記録を書き忘れて選択だけを変えた段は、
    /// 履歴に「記録なし」と出る(<see cref="Unrecorded"/>)。
    /// </para>
    /// 領域の添字は <see cref="MaterialMap"/> の領域の番号(1 から。0 は使わない)。
    /// </summary>
    internal sealed class MaterialTrace {
        internal const byte FlagFinal = 1;    // 最後に選ばれた(硬い選択)
        internal const byte FlagTint = 2;     // 色移りの升として塗る
        internal const byte FlagDecisive = 8; // ツヤの仮の選択(E)
        internal const byte FlagKeptOut = 16; // 広げるとき、管の中にあるのに別の段が外していたので戻さなかった(外した段は DropStage)
        /// <summary>画素ごとの理由(<see cref="PixelReason"/>)の最上位ビット: その領域が最後に選ばれた。下位 7 ビットが <see cref="MaterialReason"/>。</summary>
        internal const byte PixelFinalBit = 128;

        /// <summary>最初に選んだ段。</summary>
        public readonly byte[] EnterStage;
        /// <summary>最後に外した段(後で戻っても残る。履歴)。</summary>
        public readonly byte[] DropStage;
        /// <summary>最後の判定の段。</summary>
        public readonly byte[] ReasonStage;
        public readonly byte[] Reason;
        /// <summary>最後に試した段と、その理由(後の段の不採用はここへ残り、<see cref="ReasonStage"/>・<see cref="Reason"/> は上書きしない)。</summary>
        public readonly byte[] LastStage;
        public readonly byte[] LastReason;
        public readonly byte[] Flags;
        public readonly float[] Value;
        public readonly float[] Limit;
        public int Count => EnterStage.Length;

        // 記録があるときだけ、最後に呼び出し側が書き足す(領域の表示用。画素数に比例しない)。
        public int[] Area;
        public byte[] Rgb;
        public int[] Material;
        /// <summary>素材をまとめる前の領域ごとの素材の番号と、素材の組ごとの、まとめた・まとめなかったの記録。</summary>
        public int[] SubMaterial;
        public MaterialMap.MergeRecord[] Merges;
        /// <summary>管で見た、領域の色の接線方向の残差(管の段が見た領域だけ。見ていない領域は NaN)。</summary>
        public readonly float[] Tangential;
        public float[] MeanStrength;
        /// <summary>画素ごとの領域の理由(下位 7 ビットが <see cref="MaterialReason"/>・最上位ビット = 最後に選ばれた領域。領域が無い画素は 0)。記録があるときだけ。</summary>
        public byte[] PixelReason;
        internal const byte PixelRuleOn = 128;
        public int Width, Height;
        /// <summary>
        /// 画素ごとの、領域の番号・選択の段の強さ・強さを決めた式(下位 7 ビットが <see cref="MaterialPixelRule"/>・最上位ビット = その式で強さが 0 より大きくなった)。
        /// 記録を渡す間(<see cref="IDebugCapture.RecordMaterialTrace"/> の中)だけ読める。指す先の持ち主は、領域の地図と、ゾーンの作業配列。後で読むなら写すこと。
        /// </summary>
        public unsafe int* Labels;
        public unsafe float* Strength;
        public unsafe byte* PixelRule;

        /// <summary>領域の扱い。0 = 塗らない・1 = 塗る・2 = 色移りの升。</summary>
        internal const byte StateOff = 0, StateOn = 1, StateTint = 2;

        internal enum StepKind : byte {
            /// <summary>足した。</summary>
            Enter,
            /// <summary>外した。</summary>
            Drop,
            /// <summary>試したが足さなかった(扱いは変わらない)。</summary>
            Reject,
            /// <summary>段が、記録せずに扱いを変えた(<see cref="EndStage"/> が見つけた)。</summary>
            Unrecorded,
        }

        /// <summary>起きたこと 1 つ。State = その後の扱い。</summary>
        internal readonly struct Step {
            public readonly int Region;
            public readonly MaterialStage Stage;
            public readonly StepKind Kind;
            public readonly MaterialReason Reason;
            public readonly byte State;
            public readonly float Value, Limit;

            public Step(int region, MaterialStage stage, StepKind kind, MaterialReason reason, byte state, float value, float limit) {
                Region = region;
                Stage = stage;
                Kind = kind;
                Reason = reason;
                State = state;
                Value = value;
                Limit = limit;
            }
        }

        /// <summary>起きたことの全部(起きた順)。同じ領域を同じ段が同じ理由で続けて断ったときは、最初の 1 つだけ。</summary>
        public readonly List<Step> Steps = new List<Step>();
        /// <summary>走り終えた段(走った順。何も変えなかった段も入る)。</summary>
        public readonly List<MaterialStage> Stages = new List<MaterialStage>();
        /// <summary>記録せずに扱いを変えた領域の延べの数。0 でなければ、その段に記録の書き忘れがある。</summary>
        public int Unrecorded { get; private set; }
        private readonly byte[] _state;

        public MaterialTrace(int regionSlots) {
            EnterStage = new byte[regionSlots];
            DropStage = new byte[regionSlots];
            ReasonStage = new byte[regionSlots];
            Reason = new byte[regionSlots];
            LastStage = new byte[regionSlots];
            LastReason = new byte[regionSlots];
            Tangential = new float[regionSlots];
            for (int i = 0; i < regionSlots; i++) {
                Tangential[i] = float.NaN;
            }
            _state = new byte[regionSlots];
            Flags = new byte[regionSlots];
            Value = new float[regionSlots];
            Limit = new float[regionSlots];
        }

        private void Set(int r, MaterialStage stage, MaterialReason reason, double value, double limit) {
            LastStage[r] = (byte)stage;
            LastReason[r] = (byte)reason;
            ReasonStage[r] = (byte)stage;
            Reason[r] = (byte)reason;
            Value[r] = (float)value;
            Limit[r] = (float)limit;
        }

        /// <summary>選んだ(足した)。最初の段は残し、判定は上書きする。</summary>
        public void Enter(int r, MaterialStage stage, MaterialReason reason, double value = double.NaN, double limit = double.NaN) {
            if (EnterStage[r] == 0) {
                EnterStage[r] = (byte)stage;
            }
            Set(r, stage, reason, value, limit);
            Note(r, stage, StepKind.Enter, reason, stage == MaterialStage.Tint ? StateTint : StateOn, value, limit);
        }

        private void Note(int r, MaterialStage stage, StepKind kind, MaterialReason reason, byte state, double value, double limit) {
            _state[r] = state;
            Steps.Add(new Step(r, stage, kind, reason, state, (float)value, (float)limit));
        }

        /// <summary>
        /// 段が終わった。段の並びを残し、選択 selected が記録と違う領域(記録せずに変えた領域)を「記録なし」として足す。
        /// tint(null 可)を渡すと、色移りの升も確かめる。
        /// </summary>
        public void EndStage(MaterialStage stage, bool[] selected, MaterialMap.Tint tint = null) {
            Stages.Add(stage);
            for (int r = 1; r < selected.Length && r < _state.Length; r++) {
                byte now = tint != null && tint.IsOn(r) ? StateTint : selected[r] ? StateOn : StateOff;
                if (_state[r] != now) {
                    Unrecorded++;
                    Note(r, stage, StepKind.Unrecorded, MaterialReason.None, now, double.NaN, double.NaN);
                }
            }
        }

        /// <summary>選んでいたものを外した(色移りの段なら、硬い選択から外して升にした)。</summary>
        public void Drop(int r, MaterialStage stage, MaterialReason reason, double value = double.NaN, double limit = double.NaN) {
            DropStage[r] = (byte)stage;
            Set(r, stage, reason, value, limit);
            Note(r, stage, StepKind.Drop, reason, stage == MaterialStage.Tint ? StateTint : StateOff, value, limit);
        }

        /// <summary>
        /// 一度も選んでいない(外してもいない)領域の、足さなかった理由。
        /// 「なぜ選ばれなかったか」(<see cref="Reason"/>)は、選ぶ段のうち最初に断った段を残す(別の素材は、素材の段が既定で付けるだけなので、後の段の具体的な断りに譲る)。
        /// 色移りの升の段の断りは「なぜ選ばれなかったか」ではなく「なぜ色移りで塗らなかったか」なので <see cref="Reason"/> を動かさない。
        /// どの断りも、最後に試した段(<see cref="LastStage"/>・<see cref="LastReason"/>)には残る。
        /// </summary>
        public void Reject(int r, MaterialStage stage, MaterialReason reason, double value = double.NaN, double limit = double.NaN) {
            if (LastStage[r] != (byte)stage || LastReason[r] != (byte)reason) {
                Note(r, stage, StepKind.Reject, reason, _state[r], value, limit);
            }
            LastStage[r] = (byte)stage;
            LastReason[r] = (byte)reason;
            if (EnterStage[r] != 0 || DropStage[r] != 0 || stage == MaterialStage.Tint) {
                return;
            }
            if (Reason[r] != 0 && Reason[r] != (byte)MaterialReason.OtherMaterial) {
                return;
            }
            Set(r, stage, reason, value, limit);
        }

        /// <summary>広げても戻さなかった領域の印(管の中にあるのに別の段が外した領域)。後の段の断りに「最後に試した段」を取られても残る。</summary>
        public void MarkKeptOut(int r, double value, double limit) {
            Flags[r] |= FlagKeptOut;
            Reject(r, MaterialStage.Widen, MaterialReason.WidenKeptOut, value, limit);
        }

        /// <summary>つまみで広げて過半が入った面・模様の、残りの領域を足した(広げても戻さなかった印は消す)。</summary>
        public void Rejoin(int r, MaterialReason reason, double value, double limit) {
            Flags[r] = (byte)(Flags[r] & ~FlagKeptOut);
            Enter(r, MaterialStage.Widen, reason, value, limit);
        }

        /// <summary>選んだ領域の最終の状態(硬い選択)を旗にする。</summary>
        public void Finish(bool[] selected) {
            for (int r = 1; r < selected.Length && r < Flags.Length; r++) {
                if (selected[r]) {
                    Flags[r] |= FlagFinal;
                } else {
                    Flags[r] = (byte)(Flags[r] & ~FlagFinal);
                }
            }
        }

        /// <summary>色移りの升の印を付ける(tint が null なら何もしない)。</summary>
        public void MarkTint(MaterialMap.Tint tint) {
            for (int r = 1; tint != null && r < Flags.Length; r++) {
                if (tint.IsOn(r)) {
                    Flags[r] |= FlagTint;
                }
            }
        }

        /// <summary>塗るはずだった画素のうち、強さ strength が 0 になった物の式を rule に書き替える(強さを決めた後で外す段の直後に呼ぶ)。</summary>
        public unsafe void MarkLost(float* strength, int length, MaterialPixelRule rule) {
            for (int i = 0; i < length; i++) {
                if ((PixelRule[i] & PixelRuleOn) != 0 && !(strength[i] > 0f)) {
                    PixelRule[i] = (byte)rule;
                }
            }
        }

        public static string StageName(byte stage) => Enum.IsDefined(typeof(MaterialStage), stage) ? ((MaterialStage)stage).ToString() : stage.ToString();
        public static string ReasonName(byte reason) => Enum.IsDefined(typeof(MaterialReason), reason) ? ((MaterialReason)reason).ToString() : reason.ToString();
    }
}
