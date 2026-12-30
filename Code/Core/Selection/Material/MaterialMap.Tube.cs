// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    // AI の提案に見えた色から管(陰影の線と幅・明度の範囲)を作り、同じ素材の中の別の部品を外す所と、つまみで広げるときに足す所。
    internal sealed unsafe partial class MaterialMap {
        // 素材の内側を AI 提案の色で絞る管: 提案の中の領域の面積がこれ以上のときだけ。
        internal const double TubeMinEvidence = 64.0;
        // 管の線を引くときの、明度で分ける区間の数。
        internal const int TubeSegments = 4;
        // 管の幅と明度の範囲を測る分位(提案の縁に混じる少数の色を入れない)。
        internal const double TubeQuantile = 0.95;
        // 管の幅の倍率と下限、明度の範囲の余白。
        internal const double TubeWidthScale = 1.5;
        internal const double TubeWidthFloor = 0.02;
        // 色相の向きだけで測った外れを、向きを分けずに測った外れと同じ物差しにそろえる倍率。倍率 TubeWidthScale は、向きを分けない外れで決めた。どの向きにも同じだけ揺れる色では、
        // 外れの 95% 点(TubeQuantile)は、向きを分けないと √(−2 ln 0.05) = 2.45 σ、1 つの向きだけなら 1.96 σ で、その比。
        internal const double TubeHueScale = 1.25;
        internal const double TubeLightMargin = 0.15;
        // 彩度の高い素材は (a, b) の揺れも大きいので、管の幅は線の彩度のこの割合までは広げる。
        internal const double TubeChromaShare = 0.4;
        // 管の芯(AI 提案が直接支える範囲)の明度の余白。提案が見た明度の範囲(分位)からこの余白までを芯にする(KeepCoreAndSoftlyJoined)。
        internal const double TubeSeenLightMargin = 0.08;
        // 芯の色相の向きの幅の下限(平塗りで測った幅が 0 に近い素材のために)。
        internal const double TubeHueFloor = 0.01;
        // 提案の外へ色で広げる条件。ある色(8bit)の被覆(提案の中の画素 / 管に入るその色の全画素)が、提案が選んだ素材を見た割合のこの倍以上なら、その色を広げてよい。
        // その色の過半がクリックした物に属するときだけ広げる(提案がほとんど見ていない色は、同じ色でも提案の外へ広げない)。
        internal const double SpreadMajority = 0.5;
        // ゼロ割りを避ける小さな値。
        private const double TubeGuard = 1e-3;

        // 折れ線からの (a, b) の距離。線の外は、暗い側は黒へ・明るい側は白へ向かう直線(黒・白との混色)で延ばす。
        // tube = [幅(提案から測った値。下限を掛ける前), 明度の下限, 明度の上限, L0, a0, b0, L1, a1, b1, ..., 色相の向きの幅(芯が使う。無い管もある)]。chroma はその明度での線の彩度。
        private static double TubeResidual(float[] tube, double L, double a, double b, out double chroma)
        {
            return TubeResidual(tube, L, a, b, out chroma, out _);
        }

        // tangential = 外れのうち、線の (a, b) に直角な成分(色相の向き)。線が無彩(彩度 0)なら 0。
        internal static double TubeResidual(float[] tube, double L, double a, double b, out double chroma, out double tangential)
        {
            int knots = (tube.Length - 3) / 3;
            double ea, eb;
            double firstL = tube[3], lastL = tube[3 + (knots - 1) * 3];
            if (L < firstL)
            {
                double f = Math.Min(1.0, Math.Max(0.0, L / Math.Max(firstL, TubeGuard)));
                ea = tube[4] * f;
                eb = tube[5] * f;
            }
            else if (L > lastL)
            {
                double f = Math.Min(1.0, Math.Max(0.0, (1.0 - L) / Math.Max(1.0 - lastL, TubeGuard)));
                ea = tube[3 + (knots - 1) * 3 + 1] * f;
                eb = tube[3 + (knots - 1) * 3 + 2] * f;
            }
            else
            {
                int k = 0;
                while (k < knots - 2 && L > tube[3 + (k + 1) * 3]) k++;
                double L0 = tube[3 + k * 3], L1 = knots > 1 ? tube[3 + (k + 1) * 3] : L0;
                double t = L1 > L0 ? (L - L0) / (L1 - L0) : 0.0;
                int next = knots > 1 ? k + 1 : k;
                ea = tube[3 + k * 3 + 1] + (float)(tube[3 + next * 3 + 1] - tube[3 + k * 3 + 1]) * t;
                eb = tube[3 + k * 3 + 2] + (float)(tube[3 + next * 3 + 2] - tube[3 + k * 3 + 2]) * t;
            }
            chroma = Math.Sqrt(ea * ea + eb * eb);
            double da = a - ea, db = b - eb;
            tangential = chroma > 1e-9 ? Math.Abs(da * eb - db * ea) / chroma : 0.0;
            return Math.Sqrt(da * da + db * db);
        }

        /// <summary>
        /// 素材の内側を絞る管(同じ素材の中の、色の離れた別の部品を分ける)。AI 提案の中にあるその素材の領域から管を作り、管の芯に入る同じ島の同じ素材の領域を加えて作り直すことを、
        /// 増えなくなるまで繰り返す。押した部品の中で色がすき間なく続く所(糸ごとに色の違う刺しゅう・縫い目・陰影の端)へは伸び、色のすき間で止まる。
        /// 提案に見えた分だけで決めると、同じ部品でも、押す所(提案の覆い方)しだいで端の色が管を外れ、粒や線になって残る。
        /// 提案の中の領域が足りなければ null(素材を丸ごと選ぶ)。
        /// </summary>
        private float[] FitTube(int material, float[] perRegion) {
            RegionInfo* table = _regions.Regions;
            var members = new List<int>();
            var share = new List<int>();
            bool Seen(int r) => MaterialOfRegion[r] == material && perRegion[r] >= (float)(RegionMap.MajorityShare * Math.Max(table[r].Area, 1));
            // 色の揺れは、提案に見えた所のある島(余白で区切られたひとつながり)の中から学ぶ。離れた部品の、少しずれた色へは伸ばさない。
            var island = new List<int>();
            var reached = new bool[_regions.RegionCount + 1];
            for (int r = 1; r <= _regions.RegionCount; r++) {
                if (Seen(r)) {
                    island.Add(r);
                    reached[r] = true;
                }
            }
            for (int i = 0; i < island.Count; i++) {
                int at = island[i];
                for (int k = _neighborStart[at]; k < _neighborStart[at + 1]; k++) {
                    int next = _neighbors[k];
                    if (!reached[next] && (_background == null || !_background[next])) {
                        reached[next] = true;
                        island.Add(next);
                    }
                }
            }
            for (int r = 1; r <= _regions.RegionCount; r++) {
                if (reached[r] && MaterialOfRegion[r] == material) {
                    members.Add(r);
                    share.Add(Seen(r) ? (int)perRegion[r] : 0);
                }
            }
            var fitter = new TubeFitter(_lab, members, share);
            float[] tube = fitter.Fit();
            if (tube == null) {
                return null;
            }
            // 加わる領域は増えるだけなので、必ず止まる。加わった後の重みは、提案の画素数でなく領域の広さ(押す所に依らない)。
            for (bool first = true; ; first = false) {
                bool grown = false;
                for (int i = 0; i < fitter.Regions.Length; i++) {
                    int r = fitter.Regions[i];
                    if (fitter.Weight[i] == 0 && InTube(tube, r) && InCore(tube, r)) {
                        fitter.Weight[i] = table[r].Area;
                        grown = true;
                    } else if (first && fitter.Weight[i] > 0) {
                        fitter.Weight[i] = table[r].Area;
                    }
                }
                if (!grown) {
                    return tube;
                }
                tube = fitter.Fit() ?? tube;
            }
        }

        /// <summary>
        /// 広さを既定より上げたとき: 選んだ素材のまだ選ばれていない領域(管が落とした陰・ツヤ)だけを足す。
        /// スポイト色からの OkLab の距離の小さい順(同じなら領域番号順)に、候補の面積の累積が t × (候補の面積の合計)に届くまで
        /// (越える領域は足す)。t = (広さ - 既定) / (1 - 既定)。隣接は見ない。ほかの素材の領域は足さない。
        /// </summary>
        internal void WidenInMaterial(bool[] selected, ColorZone zone, bool[] wanted, MaterialTrace trace = null, bool[] skipBackground = null)
        {
            double width = zone.tolerance, standard = ToleranceStandard;
            if (width <= standard) {
                return;
            }
            if (DebugCaptureHooks.WidenTubeMode != 0 && zone.materialTube != null && zone.materialTube.Length >= 3) {
                WidenAlongTube(selected, zone.materialTube, wanted, width, standard, trace, skipBackground);
                return;
            }
            OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out float L, out float a, out float b);
            RegionInfo* table = _regions.Regions;
            var candidates = new List<(double d2, int region)>();
            double total = 0;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] || !IsWanted(wanted, r)) {
                    continue;
                }
                if (skipBackground != null && skipBackground[r]) {
                    trace?.Reject(r, MaterialStage.Widen, MaterialReason.Background);
                    continue;
                }
                double dL = _lab[r * 3] - L, da = _lab[r * 3 + 1] - a, db = _lab[r * 3 + 2] - b;
                candidates.Add((dL * dL + da * da + db * db, r));
                total += table[r].Area;
            }
            candidates.Sort((x, y) => x.d2 != y.d2 ? x.d2.CompareTo(y.d2) : x.region.CompareTo(y.region));
            double limit = (width - standard) / (1 - standard) * total;
            double cumulative = 0;
            int addedCount = 0;
            foreach (var (_, region) in candidates) {
                if (cumulative >= limit) {
                    break;
                }
                selected[region] = true;
                cumulative += table[region].Area;
                addedCount++;
            }
            if (trace != null) {
                double lastDist = addedCount > 0 ? Math.Sqrt(candidates[addedCount - 1].d2) : 0.0;
                for (int k = 0; k < addedCount; k++) {
                    trace.Enter(candidates[k].region, MaterialStage.Widen, MaterialReason.WidenOrder, Math.Sqrt(candidates[k].d2), lastDist);
                }
            }
        }

        /// <summary>
        /// 広さを既定より上げたとき、管そのものを広げる(管が落とした理由と同じ向きに、管のすぐ外から順に入る)。選んだ素材の、まだ選ばれていない領域だけが対象。
        /// s = (広さ − 既定) / (1 − 既定)。明度の範囲の端を、管の端から対象の領域の明度の最小・最大へ s で内挿し、幅のしきいに対する比の上限を 1 から対象の領域の比の最大へ s で内挿する。
        /// 対象は「管が落とした領域」(明度が管の範囲の外か、幅のしきいの外)だけ。管の中にあるのに芯・なだらかな接触の段(<see cref="KeepCoreAndSoftlyJoined"/>)で外れた領域は戻さない(戻すと、広さが既定をわずかでも超えた所で一度に入って飛ぶ)。広げた後は、面の段と同じ単位でそろえ直す(<see cref="AlignWidened"/>)。
        /// 広さが 1 のとき、管が落とした領域の全部が入る。新しい定数は無い。
        /// </summary>
        private void WidenAlongTube(bool[] selected, float[] tube, bool[] wanted, double width, double standard, MaterialTrace trace = null, bool[] skipBackground = null)
        {
            var candidates = new List<(int region, double L, double ratio)>();
            double minL = double.MaxValue, maxL = double.MinValue, maxRatio = 1.0;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] || !IsWanted(wanted, r)) {
                    continue;
                }
                if (skipBackground != null && skipBackground[r]) {
                    trace?.Reject(r, MaterialStage.Widen, MaterialReason.Background);
                    continue;
                }
                double L = _lab[r * 3];
                double residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out double chroma);
                if (L >= tube[1] && L <= tube[2] && WithinWidth(tube, residual, chroma)) {
                    trace?.MarkKeptOut(r, residual, TubeWidthLimit(tube, chroma));
                    continue;
                }
                double limit = Math.Max(Math.Max(tube[0], TubeWidthFloor), TubeChromaShare * chroma);
                double ratio = residual / limit;
                candidates.Add((r, L, ratio));
                minL = Math.Min(minL, L);
                maxL = Math.Max(maxL, L);
                maxRatio = Math.Max(maxRatio, ratio);
            }
            double lo, hi, ratioLimit;
            double s = Math.Min(1.0, (width - standard) / (1.0 - standard));
            if (s >= 1.0) {
                lo = double.NegativeInfinity;
                hi = double.PositiveInfinity;
                ratioLimit = double.PositiveInfinity;
            } else {
                lo = tube[1] + s * (Math.Min(minL, tube[1]) - tube[1]);
                hi = tube[2] + s * (Math.Max(maxL, tube[2]) - tube[2]);
                ratioLimit = 1.0 + s * (maxRatio - 1.0);
            }
            foreach (var (region, L, ratio) in candidates) {
                if (L >= lo && L <= hi && ratio <= ratioLimit) {
                    selected[region] = true;
                    trace?.Enter(region, MaterialStage.Widen, MaterialReason.WidenAdded, ratio, ratioLimit);
                }
            }
        }

        // 領域の過半が AI 提案の中にある(提案に見えた色の領域)。
        private static bool SeenInProposal(float share) => share >= RegionMap.MajorityShare;

        /// <summary>
        /// 半分以上が AI 提案の中にある領域で、管(陰影の線と幅・明度の範囲)に入るものを、素材に依らず足す。
        /// 部品が明度の谷で別の素材に割れたとき(白と灰・クリームと純白)に、提案の中の分だけ拾う。
        /// </summary>
        /// <summary>
        /// 証拠の段の無彩の守り: 管に色がある(管の結び目の彩度の最大が <see cref="TubeWidthFloor"/> を超える)とき、領域の代表色が無彩の軸のほうが管の中心より近い
        /// (領域の彩度 &lt; 管の中心までの距離)なら true。有彩の素材を選んだときに、提案に見えた別の部品の白・灰・黒を足さないために使う。
        /// 明度に対する割合では見ない: 暗い所では 1〜3 階調の色のにじみ(JPEG)でも割合が大きくなり、黒い布を色のある布と見て、布の一部を外す(2026-12-25 に試して戻した)。
        /// 中心の彩度は管の端(暗部・明部)で 0 へ細る外挿を見ず、結び目の最大で決める。管の端の外の領域は、外挿のために管の中心が軸へ寄るので、守りをすり抜ける(足す側のまま)。
        /// 新しい定数は無い(<see cref="TubeWidthFloor"/> を管に色があるかの下限に使う)。
        /// </summary>
        private bool AxisCloserThanCenter(float[] tube, int r) => AxisCloserThanCenter(tube, r, out _, out _);

        private bool AxisCloserThanCenter(float[] tube, int r, out double chroma, out double residual)
        {
            double a = _lab[r * 3 + 1], b = _lab[r * 3 + 2];
            residual = TubeResidual(tube, _lab[r * 3], a, b, out _);
            chroma = Math.Sqrt(a * a + b * b);
            double knotChroma = 0.0;
            for (int k = 3; k + 2 < tube.Length; k += 3) {
                knotChroma = Math.Max(knotChroma, Math.Sqrt((double)tube[k + 1] * tube[k + 1] + (double)tube[k + 2] * tube[k + 2]));
            }
            return knotChroma > TubeWidthFloor && chroma < residual;
        }

        internal void AddEvidenceInTube(bool[] selected, float[] tube, int[] seenColors, int[] spreadColors, MaterialTrace trace = null)
        {
            for (int r = 1; r < selected.Length; r++)
            {
                if (selected[r] || !InTube(tube, r) || !IsSeenColor(seenColors, r)) continue;
                if (DebugCaptureHooks.EvidenceNeutralGuardOn && AxisCloserThanCenter(tube, r, out double guardChroma, out double guardCenter)) {
                    trace?.Reject(r, MaterialStage.EvidenceSeen, MaterialReason.NeutralGuard, guardChroma, guardCenter);
                    continue;
                }
                selected[r] = true;
                if (trace != null) {
                    double chroma;
                    double residual = TubeResidual(tube, _lab[r * 3], _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma);
                    trace.Enter(r, MaterialStage.EvidenceSeen, MaterialReason.EvidenceSeen, residual, TubeWidthLimit(tube, chroma));
                }
            }
            if (spreadColors == null || spreadColors.Length == 0) {
                return;
            }
            // 提案の中の小さな点と同じ色(8bit に丸めた色)の領域のうち、選んだ領域から同じ色の領域だけを通ってつながる分を足す。
            // つながりを問わないと、同じ色の別の部品(UV の余白など)まで漏れる。
            var candidate = new bool[selected.Length];
            bool any = false;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] || !InTube(tube, r)) {
                    continue;
                }
                if (DebugCaptureHooks.EvidenceNeutralGuardOn && AxisCloserThanCenter(tube, r, out double guardChroma, out double guardCenter)) {
                    trace?.Reject(r, MaterialStage.EvidenceSpread, MaterialReason.NeutralGuard, guardChroma, guardCenter);
                    continue;
                }
                RegionInfo info = _regions.Regions[r];
                if (Array.BinarySearch(spreadColors, Quantized(info.R, info.G, info.B)) >= 0) {
                    candidate[r] = true;
                    any = true;
                }
            }
            if (!any) {
                return;
            }
            var stack = new Stack<int>();
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r]) {
                    stack.Push(r);
                }
            }
            while (stack.Count > 0) {
                int r = stack.Pop();
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (candidate[nb] && !selected[nb]) {
                        selected[nb] = true;
                        stack.Push(nb);
                        trace?.Enter(nb, MaterialStage.EvidenceSpread, MaterialReason.SpreadConnected);
                    }
                }
            }
            if (trace != null) {
                for (int r = 1; r < selected.Length; r++) {
                    if (candidate[r] && !selected[r]) {
                        trace.Reject(r, MaterialStage.EvidenceSpread, MaterialReason.SpreadDisconnected);
                    }
                }
            }
        }

        // 提案の外へ広げてよい色(0xRRGGBB の昇順・重複なし。無ければ null)。管に入る・選んだ素材の外・提案に見えた領域の色のうち、
        // その色の被覆(提案の中の画素 / 管に入るその色の全画素)が、提案が選んだ素材を見た割合の SpreadMajority 倍以上のもの。
        private int[] SpreadColorsOf(float[] tube, int material, float[] perRegion)
        {
            int n = _regions.RegionCount;
            double seenM = 0.0, areaM = 0.0;
            var seenBy = new Dictionary<int, double>();
            var areaBy = new Dictionary<int, double>();
            for (int r = 1; r <= n; r++) {
                if (!InTube(tube, r)) {
                    continue;
                }
                RegionInfo info = _regions.Regions[r];
                if (MaterialOfRegion[r] == material) {
                    seenM += perRegion[r];
                    areaM += info.Area;
                }
                int q = Quantized(info.R, info.G, info.B);
                seenBy.TryGetValue(q, out double s0);
                seenBy[q] = s0 + perRegion[r];
                areaBy.TryGetValue(q, out double a0);
                areaBy[q] = a0 + info.Area;
            }
            double coverM = areaM > 0.0 ? seenM / areaM : 0.0;
            var colors = new SortedSet<int>();
            for (int r = 1; r <= n; r++) {
                if (MaterialOfRegion[r] == material || !SeenInProposal((float)(perRegion[r] / Math.Max(_regions.Regions[r].Area, 1))) || !InTube(tube, r)) {
                    continue;
                }
                RegionInfo info = _regions.Regions[r];
                int q = Quantized(info.R, info.G, info.B);
                if (areaBy[q] > 0.0 && seenBy[q] / areaBy[q] >= SpreadMajority * coverM) {
                    colors.Add(q);
                }
            }
            if (colors.Count == 0) {
                return null;
            }
            var result = new int[colors.Count];
            colors.CopyTo(result);
            return result;
        }

        private static int Quantized(float r, float g, float b) {
            return ((int)(float)(r + 0.5f) << 16) | ((int)(float)(g + 0.5f) << 8) | (int)(float)(b + 0.5f);
        }

        // 領域の代表色が管(陰影の線と幅・明度の範囲)に入るか(AddEvidenceInTube と TuneZone が同じ判定を使う)。
        private bool InTube(float[] tube, int r)
        {
            double L = _lab[r * 3];
            if (L < tube[1] || L > tube[2]) return false;
            double residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out double chroma);
            return WithinWidth(tube, residual, chroma);
        }

        // 管の芯(管を作った色が直接支える範囲): 明度は lo〜hi、色相の向き(線に直角)の外れは hueWidth まで。色相の向きの幅を持たない管では、向きを分けずに測った幅で代える。
        private static void CoreOf(float[] tube, out double lo, out double hi, out double hueWidth) {
            lo = tube[1] + TubeLightMargin - TubeSeenLightMargin;
            hi = tube[2] - TubeLightMargin + TubeSeenLightMargin;
            hueWidth = HueWidthOf(tube);
        }

        internal static double HueWidthOf(float[] tube) {
            return Math.Max(tube.Length % 3 == 1 ? tube[tube.Length - 1] : tube[0], TubeHueFloor);
        }

        private bool InCore(float[] tube, int r) {
            CoreOf(tube, out double lo, out double hi, out double hueWidth);
            double L = _lab[r * 3];
            if (L < lo || L > hi) {
                return false;
            }
            TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out _, out double tangential);
            return tangential <= hueWidth;
        }

        // 管の幅の判定。幅は、測った幅と下限の大きい方。彩度の高い素材では線の彩度の割合まで広げる。
        private static bool WithinWidth(float[] tube, double residual, double chroma) {
            return residual <= TubeWidthLimit(tube, chroma);
        }

        private static double TubeWidthLimit(float[] tube, double chroma) {
            return Math.Max(Math.Max(tube[0], TubeWidthFloor), TubeChromaShare * chroma);
        }

        // 管を 2 段に使う。芯 = AI 提案が直接支える範囲(色相の向きの外れが提案から測った幅まで・明度が提案の見た範囲 ± TubeSeenLightMargin)は
        // そのまま選ぶ。芯の外で管に入るだけの領域(幅の下限・彩度の割合・明度の広い余白で入った分)は、選んだ所から「なだらかな接触」で
        // つながる分だけ選ぶ。陰影やグラデーションの続きは境なしで選び、離れた所にある色相や明るさの違う別の色は選ばない。
        // 管の段(ApplyTube)が幅だけで落とした領域(beforeTube にあって、明度は芯の下端から管の上端まで)も、同じ「なだらかな接触」でつながれば戻す。
        // ただし、管の明度の下端より暗い領域は、つながった一続きの過半が下端より明るい所だけ戻す(DropDarkParts)。
        // 色相の向きだけが芯の外で、向きを分けずに測った幅には入る領域は、選んだ所に囲まれていれば戻す(KeepEnclosed)。塗る布の上の縫い目は布に、別の服の柄はその服の地に囲まれている。
        // つながりは到達できるかだけで決まるので、領域の番号(走査の順)に依らない。
        private void KeepCoreAndSoftlyJoined(bool[] selected, float[] tube, MaterialTrace trace = null, bool[] beforeTube = null) {
            CoreOf(tube, out double lo, out double hi, out double hueWidth);
            var outside = new bool[selected.Length];
            // 芯から色相の向きだけで外れ、向きを分けずに測った幅には入る領域。
            var offHue = new bool[selected.Length];
            // 幅の外で芯の上端より明るい、縁や点でない(AnchorArea 以上の)領域の、あとどれだけなだらかに接すれば戻すか(辺の数。ほかの領域は 0)。
            var needed = new double[selected.Length];
            var queue = new Queue<int>();
            for (int r = 1; r < selected.Length; r++) {
                if (!selected[r]) {
                    // 管の幅が落とした領域も、芯からぼけでつながれば戻す(なだらかな階調の途中の色が、測った幅をわずかに超えてまだらに残るのを防ぐ)。明るい側は、幅の中の領域と同じく管の上端までを戻す
                    // (芯の上端までにすると、網目の布の明るい糸のように、幅も明度も少しずつ外れた画素だけが元の色で残る)。ただし、芯の上端より明るい所は、
                    // 色の違う別の部品かもしれないので、同じ素材の領域と接する長さのうち、選んだ側となだらかに接する割合が SoftMergeContact(素材をまとめる段と同じ)に
                    // 届いたときだけ戻す(硬い輪郭に、なだらかに見える所が数画素あるだけでは続きとみなさない)。
                    if (beforeTube != null && beforeTube[r] && _lab[r * 3] >= lo && _lab[r * 3] <= tube[2]) {
                        outside[r] = true;
                        needed[r] = _lab[r * 3] > hi && _regions.Regions[r].Area >= AnchorArea ? 1.0 : 0.0;
                    }
                    continue;
                }
                double L = _lab[r * 3];
                bool core = L >= lo && L <= hi;
                double tangential = double.NaN;
                if (core) {
                    TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out _, out tangential);
                    core = tangential <= hueWidth;
                    offHue[r] = !core && tangential <= tube[0];
                }
                if (core) {
                    queue.Enqueue(r);
                } else {
                    outside[r] = true;
                    selected[r] = false;
                    if (trace != null) {
                        if (L < lo) {
                            trace.Drop(r, MaterialStage.KeepCore, MaterialReason.CoreLight, L, lo);
                        } else if (L > hi) {
                            trace.Drop(r, MaterialStage.KeepCore, MaterialReason.CoreLight, L, hi);
                        } else {
                            trace.Drop(r, MaterialStage.KeepCore, MaterialReason.CoreHue, tangential, hueWidth);
                        }
                    }
                }
            }
            DropDarkParts(selected, outside, tube[1]);
            for (int r = 1; r < needed.Length; r++) {
                if (needed[r] > 0.0) {
                    long contact = 0;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        contact += selected[_neighbors[k]] || outside[_neighbors[k]] ? _neighborContact[k] : 0;
                    }
                    needed[r] = SoftMergeContact * contact;
                }
            }
            do {
                while (queue.Count > 0) {
                    int r = queue.Dequeue();
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if (!outside[other] || selected[other] || _neighborSoft[k] < SoftEdgesMin) {
                            continue;
                        }
                        needed[other] -= _neighborSoft[k];      // 選んだ領域は 1 度ずつ取り出すので、同じ組は 1 度だけ数える
                        if (needed[other] <= 0.0) {
                            selected[other] = true;
                            queue.Enqueue(other);
                            trace?.Enter(other, MaterialStage.KeepCore, MaterialReason.SoftJoined, _neighborSoft[k], 0.0);
                        }
                    }
                }
                KeepEnclosed(selected, offHue, queue, trace);
            } while (queue.Count > 0);
        }

        // offHue の領域を、隣り合う続きごとに見て、続きの外と接する長さの過半が選んだ領域なら、その続きを選んで queue へ入れる。余白と透明な所は服の地ではないので、
        // 接する長さに数えない(布の端の縁取りは、片側が余白)。選んだ領域は増えるだけなので、くり返しても、着く先は領域の番号に依らない。
        private void KeepEnclosed(bool[] selected, bool[] offHue, Queue<int> queue, MaterialTrace trace) {
            bool[] clear = _regions.Clear;
            var reached = new bool[selected.Length];
            var joined = new List<int>();
            var enclosed = new List<(int Region, double Share)>();
            for (int first = 1; first < selected.Length; first++) {
                if (!offHue[first] || selected[first] || reached[first]) {
                    continue;
                }
                joined.Clear();
                joined.Add(first);
                reached[first] = true;
                double contact = 0.0, on = 0.0;
                for (int i = 0; i < joined.Count; i++) {
                    int r = joined[i];
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if (offHue[other] && !selected[other]) {
                            if (!reached[other]) {
                                reached[other] = true;
                                joined.Add(other);
                            }
                            continue;
                        }
                        if (!selected[other] && ((_background != null && _background[other]) || (clear != null && clear[other]))) {
                            continue;
                        }
                        contact += _neighborContact[k];
                        on += selected[other] ? _neighborContact[k] : 0.0;
                    }
                }
                if (on > 0.0 && on >= RegionMap.MajorityShare * contact) {
                    foreach (int r in joined) {
                        enclosed.Add((r, on / contact));
                    }
                }
            }
            // 判定が済んでから、まとめて選ぶ(途中で選ぶと、後の続きの判定が見る順番で変わる)。
            foreach ((int r, double share) in enclosed) {
                selected[r] = true;
                queue.Enqueue(r);
                trace?.Enter(r, MaterialStage.KeepCore, MaterialReason.Enclosed, share, RegionMap.MajorityShare);
            }
        }

        // 帯や柄の上の、布と同じ色のごく小さい点を足す。小さい点はぼけてまわりの色が混ざるので、色だけでは布の仲間から外れ(別の素材になることもある)、同じ柄の大きい点だけが塗られる。
        // 点 = 1 色の地にぐるりと囲まれた、布らしい色の領域の続き(IsDot)で、どの領域の色も、布の地色と地の色の混色のもの。続きの一部だけを足すと柄が半分だけ塗られるので、
        // 足すなら全部を足す。地が布の色の仲間(管の中)なら、点は柄ではなく、同じ色の面の陰影なので足さない(IsClothColor)。
        // 足すのは、同じ地の上のいちばん近い柄が塗られているときだけ(FollowsPattern)。
        private void AddBlurredDots(bool[] selected, float[] tube, MaterialTrace trace) {
            RegionInfo* table = _regions.Regions;
            int cloth = 0;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] && !IsMargin(r) && (cloth == 0 || table[r].Area > table[cloth].Area)) {
                    cloth = r;
                }
            }
            if (cloth == 0) {
                return;
            }
            long limit = (long)(GlintTinyArea * _visibleArea);
            int[][] bounds = null;
            var added = new List<(int Region, float Share)>();
            var piece = new List<int>();
            var reached = new bool[selected.Length];
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] || reached[r] || IsMargin(r) || table[r].Area > limit) {
                    continue;
                }
                int ground = LongestNeighbor(r);
                if (ground == 0 || IsClothColor(tube, ground) || !IsClothLike(r, cloth, ground, out _, out _) || !IsDot(r, cloth, ground, limit, selected, piece)) {
                    continue;
                }
                int start = added.Count;
                bool mixed = true;
                foreach (int part in piece) {
                    reached[part] = true;
                    IsClothLike(part, cloth, ground, out float share, out bool mixture);
                    mixed &= mixture;
                    added.Add((part, share));
                }
                bounds ??= PatternBounds(selected, cloth);
                if (!mixed || !FollowsPattern(r, cloth, ground, limit, selected, bounds)) {
                    added.RemoveRange(start, added.Count - start);
                }
            }
            foreach ((int r, float share) in added) {
                selected[r] = true;
                trace?.Enter(r, MaterialStage.BlurredDot, MaterialReason.BlurredDot, share, RegionMap.MajorityShare);
            }
        }

        private bool IsMargin(int r) {
            return (_background != null && _background[r]) || (_regions.Clear != null && _regions.Clear[r]);
        }

        private UnityEngine.Color32 ColorOf(int r) {
            RegionInfo region = _regions.Regions[r];
            return new UnityEngine.Color32((byte)Math.Round(region.R), (byte)Math.Round(region.G), (byte)Math.Round(region.B), 255);
        }

        private int LongestNeighbor(int r) {
            int best = -1;
            for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                if (best < 0 || _neighborContact[k] > _neighborContact[best]) {
                    best = k;
                }
            }
            return best < 0 ? 0 : _neighbors[best];
        }

        // 領域 r の色が、管の明度の下端以上で、管の幅に入るか。
        private bool IsClothColor(float[] tube, int r) {
            double L = _lab[r * 3];
            double residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out double chroma);
            return L >= tube[1] && WithinWidth(tube, residual, chroma);
        }

        // 領域 r の色が、布 cloth と地 ground のうち、布に近い側か。share は布の割合、mixture は 2 色の混色と言えるか。
        private bool IsClothLike(int r, int cloth, int ground, out float share, out bool mixture) {
            RegionInfo a = _regions.Regions[cloth], b = _regions.Regions[ground];
            mixture = RegionMap.OnMixtureSegment(ColorOf(r), a.R, a.G, a.B, b.R, b.G, b.B, out share, out _);
            return share >= RegionMap.MajorityShare;
        }

        // 領域 first から布らしい色の領域をたどった続き(piece)が、全体でごく小さく、まわりがどこも地 ground と同じ色か。ぼけた点に混ざるのは、まわりの 1 色だけ。まわりに違う色が
        // あれば(金属の面の映り込み・部品の境の細い線・陰で割れた柄の切れ端)、混色に見えても点ではない。選んだ領域・余白・透明な所に接する物も、囲まれていないので点ではない。
        private bool IsDot(int first, int cloth, int ground, long limit, bool[] selected, List<int> piece) {
            piece.Clear();
            piece.Add(first);
            long area = _regions.Regions[first].Area;
            for (int i = 0; i < piece.Count; i++) {
                for (int k = _neighborStart[piece[i]]; k < _neighborStart[piece[i] + 1]; k++) {
                    int other = _neighbors[k];
                    if (selected[other] || IsMargin(other)) {
                        return false;
                    }
                    if (piece.Contains(other) || IsSameGround(other, ground)) {
                        continue;
                    }
                    area += _regions.Regions[other].Area;
                    if (area > limit || !IsClothLike(other, cloth, ground, out _, out _)) {
                        return false;
                    }
                    piece.Add(other);
                }
            }
            foreach (int r in piece) {
                if (TouchesOutside(r)) {
                    return false;
                }
            }
            return true;
        }

        // 2 つの領域が、同じ地か(色の成分の差の最大が、混色の許し幅以下)。
        private bool IsSameGround(int r, int ground) {
            RegionInfo a = _regions.Regions[r], b = _regions.Regions[ground];
            return Math.Max(Math.Abs((float)(a.R - b.R)), Math.Max(Math.Abs((float)(a.G - b.G)), Math.Abs((float)(a.B - b.B)))) <= RegionMap.MixtureResidualMax;
        }

        // 領域 r が、画像の端か、領域の番号の無い画素(透明)に接しているか。番号の無い画素は隣の一覧に載らないので、画素を見る(ごく小さい領域にだけ使う)。
        private bool TouchesOutside(int r) {
            RegionInfo region = _regions.Regions[r];
            int w = _regions.Width, h = _regions.Height;
            if (region.MinX == 0 || region.MinY == 0 || region.MaxX == w - 1 || region.MaxY == h - 1) {
                return true;
            }
            int* labels = _regions.Labels;
            for (int y = region.MinY; y <= region.MaxY; y++) {
                for (int x = region.MinX; x <= region.MaxX; x++) {
                    int* at = labels + ((long)y * w) + x;
                    if (*at == r && (at[-1] <= 0 || at[1] <= 0 || at[-w] <= 0 || at[w] <= 0)) {
                        return true;
                    }
                }
            }
            return false;
        }

        // 選んだ領域の続きごとの外接矩形(左・右・下・上)。領域から、その続きの矩形を引く。いちばん大きい布(cloth)を含む続きと、選んでいない領域は null。
        private int[][] PatternBounds(bool[] selected, int cloth) {
            RegionInfo* table = _regions.Regions;
            var bounds = new int[selected.Length][];
            var joined = new List<int>();
            for (int first = 1; first < selected.Length; first++) {
                if (!selected[first] || bounds[first] != null) {
                    continue;
                }
                int[] box = { table[first].MinX, table[first].MaxX, table[first].MinY, table[first].MaxY };
                joined.Clear();
                joined.Add(first);
                bounds[first] = box;
                for (int i = 0; i < joined.Count; i++) {
                    int r = joined[i];
                    box[0] = Math.Min(box[0], table[r].MinX);
                    box[1] = Math.Max(box[1], table[r].MaxX);
                    box[2] = Math.Min(box[2], table[r].MinY);
                    box[3] = Math.Max(box[3], table[r].MaxY);
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if (selected[other] && bounds[other] == null) {
                            bounds[other] = box;
                            joined.Add(other);
                        }
                    }
                }
            }
            int[] frame = bounds[cloth];
            for (int r = 1; r < bounds.Length; r++) {
                bounds[r] = bounds[r] == frame ? null : bounds[r];
            }
            return bounds;
        }

        // 点 dot の地 ground から、地の領域を 1 段ずつたどり、最初に柄に届いた段で、接する長さの過半が塗っている柄か。柄 = 点を囲んでいない、選んだ領域の続きか、
        // 選んでいない布らしい領域。どちらも、ごく小さい物は手本にしない(星空の柄の星が 1 つ選ばれていても、ほかの星へ広げない)。点を囲む続きは、柄ではなく点の乗った物の
        // まわりの布なので数えない。
        // 点は、同じ地の上のいちばん近い柄にそろう。陰で塗られていない柄の点・別の布の上の点・布に付いた金具の光は塗らない。
        private bool FollowsPattern(int dot, int cloth, int ground, long limit, bool[] selected, int[][] bounds) {
            RegionInfo at = _regions.Regions[dot];
            var seen = new HashSet<int> { ground };
            var step = new List<int> { ground };
            while (step.Count > 0) {
                var next = new List<int>();
                double on = 0.0, off = 0.0;
                foreach (int r in step) {
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if (IsMargin(other) || (selected[other] && _regions.Regions[other].Area <= limit)) {
                            continue;
                        }
                        if (selected[other]) {
                            int[] box = bounds[other];
                            bool around = box == null || (box[0] <= at.MinX && box[1] >= at.MaxX && box[2] <= at.MinY && box[3] >= at.MaxY);
                            on += around ? 0.0 : _neighborContact[k];
                        } else if (!IsClothLike(other, cloth, ground, out _, out _)) {
                            if (seen.Add(other)) {
                                next.Add(other);
                            }
                        } else if (_regions.Regions[other].Area > limit) {
                            off += _neighborContact[k];
                        }
                    }
                }
                if (on + off > 0.0) {
                    return on >= RegionMap.MajorityShare * (on + off);
                }
                step = next;
            }
            return false;
        }

        // 芯 core と、戻す候補 outside を合わせて、なだらかにつながった一続きごとに見て、明度 darkest(管の下端)より暗い画素が過半の所では、その暗い領域を候補から外す。
        // 影は、明るい地のある布の一部なので、地とつながっている。離れた暗い部品も、その中のいちばん明るい数十画素だけは芯の明度に届くことがあり、
        // そこを足がかりに部品が丸ごと戻ると、布の影として真っ黒に塗られる。色の比が同じなので影としてまとめた素材(_shadeSub)は、暗い側だけの一続きでも影なので数えない。
        private void DropDarkParts(bool[] core, bool[] outside, double darkest) {
            RegionInfo* table = _regions.Regions;
            bool Dark(int r) => _lab[r * 3] < darkest && !_shadeSub[SubOfRegion[r]];
            var reached = new bool[core.Length];
            var joined = new List<int>();
            for (int first = 1; first < core.Length; first++) {
                if (!core[first] || reached[first]) {
                    continue;
                }
                joined.Clear();
                joined.Add(first);
                reached[first] = true;
                long area = 0, dark = 0;
                for (int i = 0; i < joined.Count; i++) {
                    int r = joined[i];
                    area += table[r].Area;
                    dark += Dark(r) ? table[r].Area : 0;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if ((core[other] || outside[other]) && !reached[other] && _neighborSoft[k] >= SoftEdgesMin) {
                            reached[other] = true;
                            joined.Add(other);
                        }
                    }
                }
                if (dark <= (float)(RegionMap.MajorityShare * area)) {
                    continue;
                }
                foreach (int r in joined) {
                    if (Dark(r)) {
                        outside[r] = false;
                    }
                }
            }
        }

        // 提案に見えた色の一覧(R・G・B の 3 つ組を R, G, B の順に昇順で並べた int の列)の鍵。領域の代表色の float のビットをそのまま使う(丸めない)。
        internal static void SeenKey(RegionInfo info, out int k0, out int k1, out int k2)
        {
            k0 = BitConverter.SingleToInt32Bits(info.R);
            k1 = BitConverter.SingleToInt32Bits(info.G);
            k2 = BitConverter.SingleToInt32Bits(info.B);
        }

        // 領域の代表色が、保存された「提案に見えた色の一覧」にあるか(二分探索。領域の番号は使わない)。
        private bool IsSeenColor(int[] seenColors, int r)
        {
            if (seenColors == null) return false;
            SeenKey(_regions.Regions[r], out int k0, out int k1, out int k2);
            int lo = 0, hi = seenColors.Length / 3 - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int c = seenColors[mid * 3].CompareTo(k0);
                if (c == 0) c = seenColors[mid * 3 + 1].CompareTo(k1);
                if (c == 0) c = seenColors[mid * 3 + 2].CompareTo(k2);
                if (c == 0) return true;
                if (c < 0) lo = mid + 1; else hi = mid - 1;
            }
            return false;
        }

        // 選んだ素材のうち、色が管の幅から外れる領域と、管の上端より明るい領域を外す。暗い側では外さない: 影は色の比を保ったまま暗くなるので、同じ素材の暗い所は
        // 同じ布の影(提案が見た明度から離れた領域は、次の段 KeepCoreAndSoftlyJoined が、なだらかにつながる分だけ残す)。明るい側は、白に近づくほど色の比が
        // 決まらなくなり、紺と白い布が同じ素材に入ることがあるので、上端で切る。
        internal void ApplyTube(bool[] selected, float[] tube, MaterialTrace trace = null)
        {
            for (int r = 1; r < selected.Length; r++)
            {
                if (!selected[r]) continue;
                double L = _lab[r * 3];
                double residual, chroma;
                if (trace != null) {
                    residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma, out double tangential);
                    trace.Tangential[r] = (float)tangential;
                } else {
                    residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma);
                }
                if (L > tube[2]) {
                    selected[r] = false;
                    trace?.Drop(r, MaterialStage.Tube, MaterialReason.TubeLightHigh, L, tube[2]);
                } else if (!WithinWidth(tube, residual, chroma)) {
                    selected[r] = false;
                    trace?.Drop(r, MaterialStage.Tube, MaterialReason.TubeWidth, residual, TubeWidthLimit(tube, chroma));
                }
            }
        }
    }
}
