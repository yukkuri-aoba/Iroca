// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        // 塗り足しの幅 = 画像の長い方の辺 / この値(4096 なら 16 画素)。
        private const int PaddingShare = 256;

        // 塗り足しの判定を並列に回すときの、1 つの仕事が受け持つ行の数。分け方は出力に効かない。
        private const int PaddingBandRows = 128;

        /// <summary>塗り足す画素の、横に続くひと続き。</summary>
        private struct PaddingRun {
            public int Index, Length;
            public bool Edge;       // 塗った所と台紙の間の、半端に塗った縁の画素か(偽 = 台紙の画素)
        }

        /// <summary>
        /// 再着色の段の 7 つ目「塗り足し」。塗らずに残した台紙(部品の後ろの、何も描いていない面。<see cref="RegionMap.Sheet"/>)のうち、塗った所のすぐまわりにだけ、同じ塗り方を続ける。
        /// 台紙が部品と同じ色の絵では、作者は台紙を、部品のまわりの塗り足しとして使っている(縁の外に別の色が来ないので、描き足していない)。台紙を元の色のまま残すと、アバターでは、離れて見たとき
        /// (縮小表示 = ミップマップは、近くの画素を混ぜて読む)に、残した色が部品の縁へにじみ、縫い目に筋が出る。
        /// 除外と含めるを掛け終えた「実際に塗る所」から広げるので、除外した部品のまわりには塗り足さない。除外した画素・ほかのゾーンが塗った画素・塗らない部品の方が近い画素には書かない。
        /// 広げる元は、塗り足しの幅の半分より厚く塗った所だけ(ほかの部品の縁に残った細い線や点から広げると、塗り足しの幅の帯や斑点になる)。
        /// 布の場所が分かるときは、アバターに写るのは島の中だけなので、島の中の塗った所から広げ(細くても)、避けるのも島の中の塗らない所だけにする。作者が島の外まで塗り足した所からは広げない(外側に、元に無い縁取りが付く)。
        /// 島から離れた部品(まだ見つかっていないメッシュの布)は、分からないときと同じ。
        /// 選んだ範囲(<see cref="SimulateSelection"/>)・再着色の統計には入れない(部品ではない)。台紙ごと塗る絵と、部品と違う色の台紙では何もしない。
        /// </summary>
        private static class SheetPaddingStage {
            // 画素の種類。Painted = 塗った所、Kept = 塗らない部品(上のゾーンが塗った所も。そのまわりは、上のゾーンが塗り足す)、Sheet = 塗らずに残した台紙、Edge・PaintedEdge = 半端に塗った縁(PaintedEdge は、塗りが半分以上で、塗り足しの元にもする物)、
            // None = 塗った細い線や点(塗り足しの元にも、妨げにもしない)と、透明な所と、島のまわりに描いてある物。PaintedCloth = 塗った所のうち、島の中の物(細くても、塗り足しの元にする)。
            private enum Class : byte { None, Painted, Kept, Sheet, Edge, PaintedEdge, PaintedCloth }

            // 縦の相手が、塗り足しの幅の中に無い印。
            private const byte Far = byte.MaxValue;

            /// <summary>塗り足す画素を決める(塗り先を読まない)。上のゾーンが塗った画素を避けるので、このゾーンの合成の前に呼ぶ。</summary>
            internal static void Analyze(RunContext run, ZoneState z) {
                PaintPixels paint = PaintPixelsOf(run, z);
                if (z.Memo.Ready || !paint.HasSheet || z.RcMaxX < 0) {
                    return;
                }
                int w = run.W, h = run.H;
                // 縁のにじみの幅は、元の画素で数える。操作中の縮めた絵では、同じ割合で縮める(塗り足す所を、確定と同じにする)。
                float shrink = z.Buffers.PaintFromFull ? (float)((float)w / (float)run.FullSource.W) : 1f;
                int blur = Mathf.CeilToInt((float)(RegionMap.MixtureWindowRadius * shrink));
                int reach = Mathf.Max(blur, Mathf.RoundToInt((float)(Mathf.Max(w, h) / (float)PaddingShare)));
                int thick = Mathf.Max(Mathf.CeilToInt((float)(2 * RegionMap.MixtureWindowRadius * shrink)), reach / 2);     // 広げる元の厚みの下限。縁のにじみ(両側に 1 つずつ)よりは厚い所
                // 塗り足すのは、塗った所から reach まで。その画素に、塗らない部品の方が近いかも見るので、さらに reach だけ広く読む。
                int x0 = Mathf.Max(0, z.RcMinX - 2 * reach), x1 = Mathf.Min(w - 1, z.RcMaxX + 2 * reach), y0 = Mathf.Max(0, z.RcMinY - 2 * reach), y1 = Mathf.Min(h - 1, z.RcMaxY + 2 * reach);
                int across = x1 - x0 + 1, bands = (y1 - y0) / PaddingBandRows + 1;
                using var found = new PaintListBuilder<PaddingRun>();
                RowLoop.For(0, bands, run.Po, b => {
                    int from = y0 + b * PaddingBandRows, to = Mathf.Min(y1, from + PaddingBandRows - 1), first = Mathf.Max(y0, from - reach - thick), rows = Mathf.Min(y1, to + reach + thick) - first + 1;
                    // 種類・縦にいちばん近い塗った画素までの行の差・同じく塗らない部品まで。
                    byte* rented = s_bytePool.Rent(3 * rows * across);
                    try {
                        var band = new Band(run, z, paint, x0, first, across, rows, reach, blur, rented);
                        if (band.Classify()) {
                            band.DropThin(thick);
                            band.LookAlongColumns();
                            var chunk = found.NewChunk();
                            for (int y = from; y <= to; y++) {
                                band.CollectRow(y - first, chunk);
                            }
                        }
                    } finally {
                        s_bytePool.Return(rented);
                    }
                });
                z.Memo.Padding = found.Build();
                run.Sub.Mark(SpPadding);
            }

            /// <summary>塗り足す。このゾーンの合成と縁の段の後に呼ぶ(半端に塗った縁は上書きする)。</summary>
            internal static void Paint(RunContext run, ZoneState z) {
                PaintList<PaddingRun> paints = z.Memo.Padding;
                if (paints != null && paints.Count > 0) {
                    PaddingRun* items = paints.Items;
                    Color32* pixels = run.Pixels, original = run.Original;
                    float* claimed = run.Buf.Claimed;
                    RecolorParams p = z.Params;
                    // 台紙に載った部品は 1 つの成分なので(BuildComponentMedianLMap)、台紙のどの画素にも、同じ基準が配ってある。ただし、塗る所のまわりの数画素まで(その外は印だけ)。
                    int at = ComponentRef.None;
                    for (int k = 0; z.RegRefs != null && at == ComponentRef.None && k < paints.Count; k++) {
                        at = items[k].Edge ? ComponentRef.None : Mathf.Max(z.RegRefs[items[k].Index], z.RegRefs[items[k].Index + items[k].Length - 1]);
                    }
                    float mid = at != ComponentRef.None ? ComponentRef.Mid[at] : z.RegLmid, up = at != ComponentRef.None ? ComponentRef.Up[at] : AchromaFormOffset;
                    ForEachPaletteChunk(paints.Count, run.Po, (k0, k1) => {
                        // 台紙はほとんど同じ色なので、直前と同じ色なら、その結果を使う。
                        bool any = false;
                        Color32 last = default, lastOut = default;
                        for (int k = k0; k < k1; k++) {
                            PaddingRun e = items[k];
                            for (int i = e.Index; i < e.Index + e.Length; i++) {
                                Color32 c = original[i];
                                if (!any || c.r != last.r || c.g != last.g || c.b != last.b || c.a != last.a) {
                                    lastOut = RecolorPixel(c.r, c.g, c.b, (float)(Mathf.Max(c.r, Mathf.Max(c.g, c.b)) / 255f), (float)(c.a / 255f), in p, mid, up);
                                    last = c;
                                    any = true;
                                }
                                pixels[i] = lastOut;
                                // 台紙は占有しない(下のゾーンが台紙を塗るなら、そちらを優先する)。
                                if (e.Edge && claimed != null) {
                                    claimed[i] = 1f;
                                }
                            }
                        }
                    });
                    if (run.Debug != null) {
                        float[] shown = MixtureStrengthRecorder.Effective(run, z.Strength, z.MixAlpha, z.RcMinX, z.RcMinY, z.RcMaxX, z.RcMaxY);
                        for (int k = 0; k < paints.Count; k++) {
                            shown.AsSpan(items[k].Index, items[k].Length).Fill(1f);
                        }
                        run.Debug.RecordStage(z.Zone.id, DebugStages.Padding, shown, run.W, run.H);
                    }
                }
                run.Sub.Mark(SpPadding);
            }

            // 帯(行 y0 から rows 行・列 x0 から across 列)の、画素の種類と、縦の相手。
            private readonly struct Band {
                private readonly RunContext _run;
                private readonly ZoneState _z;
                private readonly PaintPixels _paint;
                private readonly int _x0, _y0, _across, _rows, _reach, _blur;
                private readonly Class* _class;
                private readonly byte* _painted, _kept;     // 縦にいちばん近い、塗った画素・塗らない部品の画素までの行の数

                public Band(RunContext run, ZoneState z, PaintPixels paint, int x0, int y0, int across, int rows, int reach, int blur, byte* rented) {
                    (_run, _z, _paint) = (run, z, paint);
                    (_x0, _y0, _across, _rows, _reach, _blur) = (x0, y0, across, rows, reach, blur);
                    long n = (long)rows * across;
                    _class = (Class*)rented;
                    _painted = rented + n;
                    _kept = rented + 2 * n;
                }

                /// <summary>画素の種類を書く。戻り値は、塗った所と台紙の両方があるか。</summary>
                public bool Classify() {
                    float* strength = _z.Strength, claimed = _run.Buf.Claimed;
                    byte* mix = _paint.Mix;
                    bool tint = _paint.Active, cloth = _paint.KnowsCloth, painted = false, sheet = false;
                    for (int r = 0; r < _rows; r++) {
                        Class* row = _class + (long)r * _across;
                        long i = (long)(_y0 + r) * _run.W + _x0;
                        for (int x = 0; x < _across; x++, i++) {
                            float s = strength[i];
                            bool most = s >= RegionMap.MajorityShare, bare = _paint.LabelAt((int)i) > 0 && _paint.IsLeft((int)i, s);
                            Class c = _paint.LabelAt((int)i) <= 0 ? Class.None : claimed != null && claimed[i] >= RegionMap.MajorityShare ? Class.Kept : bare && !most ? Class.Sheet
                                : !bare && s < 1f && (s > 0f || mix[i] != RegionMap.MixInterior) && !(tint && _paint.IsTint((int)i)) ? most ? Class.PaintedEdge : Class.Edge
                                : most ? Class.Painted : Class.Kept;
                            row[x] = c = cloth ? AtCloth(c, (int)i) : c;
                            painted |= IsPainted(c);
                            sheet |= c == Class.Sheet;
                        }
                        MarkBand(_y0 + r, row);
                    }
                    return painted && sheet;
                }

                // 布の場所が分かるときの、画素の種類。島のまわりに描いてある物は、塗ってあっても元にせず、塗らない物でも避けない。
                private Class AtCloth(Class c, int i) {
                    if (_paint.IsCloth(i)) {
                        return c == Class.Painted ? Class.PaintedCloth : c;
                    }
                    bool at = (c == Class.Painted || c == Class.PaintedEdge || c == Class.Kept) && !IsClaimed(i) && _paint.IsAtIslands(i);
                    return !at ? c : c == Class.PaintedEdge ? Class.Edge : Class.None;
                }

                private bool IsClaimed(int i) => _run.Buf.Claimed != null && _run.Buf.Claimed[i] >= RegionMap.MajorityShare;

                // 選択の外でも、混色帯が被覆率で塗る画素は縁。
                private void MarkBand(int y, Class* row) {
                    StageMemo memo = _z.Memo;
                    if (memo.MixRows == null || y < memo.MixMinY || y > memo.MixMaxY) {
                        return;
                    }
                    MixPaint* list = memo.Mix.Items;
                    for (int k = memo.MixRows.Items[y - memo.MixMinY], end = memo.MixRows.Items[y - memo.MixMinY + 1]; k < end; k++) {
                        int x = list[k].Index - y * _run.W - _x0;
                        if (x >= 0 && x < _across && row[x] == Class.Kept && list[k].Alpha > 0f) {
                            row[x] = Class.Edge;
                        }
                    }
                }

                /// <summary>塗った所のうち、side 画素四方の正方形が収まらない細い所を、塗り足しの元から外す。</summary>
                public void DropThin(int side) {
                    byte* square = _painted;     // 画素を右下の角とする、塗った画素だけの正方形の辺(side で頭打ち)。後で、縦の相手に使う場所を借りる
                    for (int r = 0; r < _rows; r++) {
                        Class* own = _class + (long)r * _across;
                        byte* row = square + (long)r * _across;
                        for (int x = 0; x < _across; x++) {
                            int before = r > 0 && x > 0 ? Mathf.Min(row[x - 1], Mathf.Min(row[x - _across], row[x - _across - 1])) : 0;
                            row[x] = IsPainted(own[x]) ? (byte)Mathf.Min(side, before + 1) : (byte)0;
                        }
                    }
                    // 正方形の右下の角から、左と上へ side 画素の中が、正方形の中。
                    int* down = stackalloc int[_across];
                    new Span<int>(down, _across).Clear();
                    for (int r = _rows - 1; r >= 0; r--) {
                        Class* own = _class + (long)r * _across;
                        byte* row = square + (long)r * _across;
                        int left = 0;
                        for (int x = _across - 1; x >= 0; x--) {
                            left = row[x] == side ? side : left - 1;
                            down[x] = left > 0 ? side : down[x] - 1;
                            if (down[x] <= 0) {
                                own[x] = own[x] == Class.Painted ? Class.None : own[x] == Class.PaintedEdge ? Class.Edge : own[x];
                            }
                        }
                    }
                }

                /// <summary>縦にいちばん近い、塗った画素・塗らない部品の画素までの行の数を書く。</summary>
                public void LookAlongColumns() {
                    for (int pass = 0; pass < 2; pass++) {
                        byte* near = pass == 0 ? _painted : _kept;
                        for (int r = 0; r < _rows; r++) {
                            Class* own = _class + (long)r * _across;
                            byte* row = near + (long)r * _across;
                            for (int x = 0; x < _across; x++) {
                                row[x] = (pass == 0 ? IsPainted(own[x]) : own[x] == Class.Kept) ? (byte)0 : r > 0 ? Next(row[x - _across]) : Far;
                            }
                        }
                        for (int r = _rows - 2; r >= 0; r--) {
                            byte* row = near + (long)r * _across;
                            for (int x = 0; x < _across; x++) {
                                row[x] = Math.Min(row[x], Next(row[x + _across]));
                            }
                        }
                    }
                }

                private static bool IsPainted(Class c) => c == Class.Painted || c == Class.PaintedEdge || c == Class.PaintedCloth;

                private byte Next(byte rows) => rows < _reach ? (byte)(rows + 1) : Far;

                /// <summary>行 r の、塗り足す画素を積む。</summary>
                public void CollectRow(int r, PaintListBuilder<PaddingRun>.Chunk into) {
                    Class* row = _class + (long)r * _across;
                    byte* near = _painted + (long)r * _across;
                    float* claimed = _run.Buf.Claimed;
                    var open = default(PaddingRun);     // まだ積んでいない、ひと続き
                    int y = _y0 + r, seen = -_reach - 1, ahead = 0;     // seen = 塗った画素が縦に近い列のうち、いま届く、いちばん右の列。ahead = 次に見る列
                    for (int x = 0; x < _across; x++) {
                        for (; ahead < _across && ahead <= x + _reach; ahead++) {
                            seen = near[ahead] != Far ? ahead : seen;
                        }
                        bool edge = row[x] == Class.Edge || row[x] == Class.PaintedEdge;
                        if ((row[x] != Class.Sheet && !edge) || seen < x - _reach) {
                            continue;
                        }
                        int i = y * _run.W + _x0 + x;
                        if ((claimed != null && claimed[i] > ClaimedFlagThreshold) || IsExcludedAt(_run.MaskColOf, _run.MaskRowBase, _x0 + x, y, _run.CommonBits, _z.ZoneMask)
                            || (edge && !IsBesideSheet(r, x)) || !IsNearPainted(r, x)) {
                            continue;
                        }
                        if (open.Length > 0 && open.Index + open.Length == i && open.Edge == edge) {
                            open.Length++;
                            continue;
                        }
                        if (open.Length > 0) {
                            into.Add(open);
                        }
                        open = new PaddingRun { Index = i, Length = 1, Edge = edge };
                    }
                    if (open.Length > 0) {
                        into.Add(open);
                    }
                }

                // 縁の画素が、塗った所と台紙の間の物か(縁のにじみの幅の中に台紙があり、塗らない部品は無い)。
                private bool IsBesideSheet(int r, int x) {
                    bool sheet = false;
                    for (int rr = Mathf.Max(0, r - _blur); rr <= Mathf.Min(_rows - 1, r + _blur); rr++) {
                        for (int xx = Mathf.Max(0, x - _blur); xx <= Mathf.Min(_across - 1, x + _blur); xx++) {
                            Class c = _class[(long)rr * _across + xx];
                            if (c == Class.Kept) {
                                return false;
                            }
                            sheet |= c == Class.Sheet;
                        }
                    }
                    return sheet;
                }

                // 塗り足しの幅の中に塗った画素があり、塗らない部品の方が近くはないか。
                private bool IsNearPainted(int r, int x) {
                    int painted = Nearest(_painted, r, x, _reach * _reach);
                    return painted <= _reach * _reach && Nearest(_kept, r, x, painted - 1) >= painted;
                }

                // 表 near から、画素 (r, x) にいちばん近い相手までの距離の 2 乗。most より遠ければ most + 1。
                private int Nearest(byte* near, int r, int x, int most) {
                    byte* row = near + (long)r * _across;
                    int best = most + 1;
                    for (int d = 0; d * d < best; d++) {
                        int rows = Math.Min(x - d >= 0 ? row[x - d] : Far, x + d < _across ? row[x + d] : Far);
                        best = rows == Far ? best : Mathf.Min(best, d * d + rows * rows);
                    }
                    return best;
                }
            }
        }
    }
}
