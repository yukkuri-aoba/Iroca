// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    /// <summary>
    /// 素材の管(明度に沿った色の折れ線と、その幅・明度の上下端。<see cref="MaterialMap"/>)を、重みの付いた領域の色から作る。
    /// 重みを変えながら何度も作り直すので、並べ替えは、はじめの 1 度(明度の順)だけにする: 明度の分位は、重みを足し上げた表を二分探索し、
    /// ほかの分位は、値を細かい升に振り分けて重みを数え、順位の入る升の中だけを並べて求める。
    /// </summary>
    internal sealed class TubeFitter {
        private const int Bins = 2048;     // 振り分ける升の数(速さだけに効く。結果は変わらない)
        private const int DigitBits = 11;  // 明度の順に並べるときに、1 度に見るビットの数(速さだけに効く。3 度で 32 ビットを見終わる)
        private readonly double[] _light, _a, _b;     // 領域の色(OkLab)
        private readonly int[] _seen;                 // はじめの重み(提案に見えた分)
        private readonly int[] _sum, _seenSum;        // 先頭からそこまでの重みの合計(今の重み・はじめの重み)
        private readonly double[] _residual;          // 折れ線からの外れ(重みのある領域だけ)
        private readonly double[] _hue;               // そのうち、色相の向き(線に直角)の成分
        private readonly double[] _value;             // 分位を求める値と重み(詰めて置く)
        private readonly int[] _weight;
        private readonly int[] _binWeight = new int[Bins];

        /// <summary>領域の番号。明度の順に並ぶ。</summary>
        public readonly int[] Regions;
        /// <summary><see cref="Regions"/> と同じ並びの、領域ごとの重み(画素数。0 = まだ使わない)。</summary>
        public readonly int[] Weight;

        /// <summary>lab = 領域の番号 × 3 で引く OkLab、regions = 使いうる領域の番号、weight = その重み。</summary>
        public TubeFitter(double[] lab, List<int> regions, List<int> weight) {
            int n = regions.Count;
            Regions = new int[n];
            Weight = new int[n];
            _light = new double[n];
            _a = new double[n];
            _b = new double[n];
            _sum = new int[n];
            _seenSum = new int[n];
            _residual = new double[n];
            _hue = new double[n];
            _value = new double[n];
            _weight = new int[n];
            int[] order = ByLight(lab, regions);
            for (int i = 0; i < n; i++) {
                int r = regions[order[i]];
                Regions[i] = r;
                Weight[i] = weight[order[i]];
                _light[i] = lab[r * 3];
                _a[i] = lab[r * 3 + 1];
                _b[i] = lab[r * 3 + 2];
            }
            _seen = (int[])Weight.Clone();
            SumUp(_seen, _seenSum);
        }

        /// <summary>
        /// 管 [幅, 明度の下限, 明度の上限, L0, a0, b0, L1, a1, b1, ..., 色相の向きの幅]。領域が折れ線の区間より少ない(広い素材の一部の、ツヤの数領域だけが提案に入ったときなど)か、
        /// 重みの合計が足りなければ null。
        /// </summary>
        public float[] Fit() {
            int last = Regions.Length - 1;
            if (SumUp(Weight, _sum) < MaterialMap.TubeSegments || _sum[last] < MaterialMap.TubeMinEvidence) {
                return null;
            }
            // 広い面の色が加わると、線はそちらへ寄る。提案に見えた分がこぼれないように、幅も明度の上下端も、提案に見えた分だけで測った値の広い方にする。
            double low = Math.Min(_light[At(_sum, 0, last, 1.0 - MaterialMap.TubeQuantile)], _light[At(_seenSum, 0, last, 1.0 - MaterialMap.TubeQuantile)]);
            double high = Math.Max(_light[At(_sum, 0, last, MaterialMap.TubeQuantile)], _light[At(_seenSum, 0, last, MaterialMap.TubeQuantile)]);
            // 明度の区間ごとの中央の色をつないで折れ線にする
            var tube = new List<float> { 0f, (float)(low - MaterialMap.TubeLightMargin), (float)(high + MaterialMap.TubeLightMargin) };
            double previousL = double.NegativeInfinity;
            for (int k = 0; k < MaterialMap.TubeSegments; k++) {
                // 区間の端と同じ明度の領域は、両側の区間に数える
                int from = At(_sum, 0, last, k / (double)MaterialMap.TubeSegments), to = At(_sum, 0, last, (k + 1) / (double)MaterialMap.TubeSegments);
                while (from > 0 && _light[from - 1] == _light[from]) {
                    from--;
                }
                while (to < last && _light[to + 1] == _light[to]) {
                    to++;
                }
                double middle = _light[At(_sum, from, to, 0.5)];
                if (middle - previousL <= 1e-5) {
                    continue;
                }
                previousL = middle;
                tube.Add((float)middle);
                tube.Add((float)Quantile(_a, Weight, from, to, 0.5));
                tube.Add((float)Quantile(_b, Weight, from, to, 0.5));
            }
            float[] result = tube.ToArray();
            for (int i = 0; i <= last; i++) {
                if (Weight[i] > 0) {
                    _residual[i] = MaterialMap.TubeResidual(result, _light[i], _a[i], _b[i], out _, out _hue[i]);
                }
            }
            // 幅は、測った値のまま持つ(芯の判定に使う)。下限と彩度の割合は、判定のときに掛ける(MaterialMap.WithinWidth)。
            result[0] = WidthOf(_residual, last);
            // 芯が見るのは色相の向きの外れだけなので、その幅も同じ向きの外れから測る。向きを分けずに測ると、陰の鮮やかさの揺れで色相の幅まで広がり、同じ布の小さい片を押したときだけ、
            // 色相の違う別の部品が入る。
            Array.Resize(ref result, result.Length + 1);
            result[result.Length - 1] = (float)(WidthOf(_hue, last) * MaterialMap.TubeHueScale);
            return result;
        }

        // 外れの分位から決める幅。
        private float WidthOf(double[] off, int last) {
            return (float)(Math.Max(Quantile(off, Weight, 0, last, MaterialMap.TubeQuantile), Quantile(off, _seen, 0, last, MaterialMap.TubeQuantile)) * MaterialMap.TubeWidthScale);
        }

        // 明度の順に並べた regions の番目。明度(OkLab の計算の結果のまま)は 0 以上の float なので、ビットの並びを整数とみた順が値の順と同じ。その整数を、下から数ビットずつ数えて並べる
        // (Array.Sort は、Unity の Mono では、領域 5 万で管を 3 回作るのと同じだけかかる)。
        private static int[] ByLight(double[] lab, List<int> regions) {
            int n = regions.Count;
            int[] key = new int[n], order = new int[n], next = new int[n];
            for (int i = 0; i < n; i++) {
                key[i] = BitConverter.SingleToInt32Bits((float)lab[regions[i] * 3]);
                order[i] = i;
            }
            for (int shift = 0; shift < 32; shift += DigitBits) {
                var start = new int[(1 << DigitBits) + 1];
                for (int i = 0; i < n; i++) {
                    start[((key[i] >> shift) & ((1 << DigitBits) - 1)) + 1]++;
                }
                for (int d = 0; d < 1 << DigitBits; d++) {
                    start[d + 1] += start[d];
                }
                for (int i = 0; i < n; i++) {
                    next[start[(key[order[i]] >> shift) & ((1 << DigitBits) - 1)]++] = order[i];
                }
                (order, next) = (next, order);
            }
            return order;
        }

        // 重みを足し上げて sum に置く。戻り値は、重みのある領域の数。
        private static int SumUp(int[] weight, int[] sum) {
            int count = 0, total = 0;
            for (int i = 0; i < weight.Length; i++) {
                total += weight[i];
                count += weight[i] > 0 ? 1 : 0;
                sum[i] = total;
            }
            return count;
        }

        // 明度の、from〜to 番目の重みつきの分位(小さい順に重みを足し、q に届いた所の番号)。
        private static int At(int[] sum, int from, int to, double q) {
            int before = from > 0 ? sum[from - 1] : 0;
            double target = q * (sum[to] - before);
            while (from < to) {
                int middle = (from + to) / 2;
                int reached = sum[middle] - before;
                if (reached > 0 && reached >= target) {
                    to = middle;
                } else {
                    from = middle + 1;
                }
            }
            return from;
        }

        // from〜to 番目の value の、重みつきの分位(値の小さい順に重みを足し、q に届いた所の値)。
        private double Quantile(double[] value, int[] weight, int from, int to, double q) {
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            int n = 0, total = 0, sum = 0;
            for (int i = from; i <= to; i++) {
                if (weight[i] > 0) {
                    double v = value[i];
                    _value[n] = v;
                    _weight[n++] = weight[i];
                    total += weight[i];
                    min = v < min ? v : min;
                    max = v > max ? v : max;
                }
            }
            if (!(max > min)) {
                return min;
            }
            Array.Clear(_binWeight, 0, Bins);
            double scale = (Bins - 1) / (max - min), target = q * total;
            for (int i = 0; i < n; i++) {
                _binWeight[(int)((_value[i] - min) * scale)] += _weight[i];
            }
            int bin = 0;
            while (bin < Bins - 1 && (_binWeight[bin] == 0 || sum + _binWeight[bin] < target)) {
                sum += _binWeight[bin++];
            }
            int inside = 0;
            for (int i = 0; i < n; i++) {
                if ((int)((_value[i] - min) * scale) == bin) {
                    _value[inside] = _value[i];
                    _weight[inside++] = _weight[i];
                }
            }
            Array.Sort(_value, _weight, 0, inside);
            for (int i = 0; i < inside; i++) {
                sum += _weight[i];
                if (sum >= target) {
                    return _value[i];
                }
            }
            return max;
        }
    }
}
