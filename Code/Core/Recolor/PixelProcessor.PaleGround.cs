// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        // ───────── 淡い地の被覆率(PaleGround) ─────────
        // 選択が淡い勾配の途中で切れている所(白い柄の中の淡い陰・肌の白いツヤの周りなど)では、選ばれた側の淡い画素を
        // 全強度で塗ると、すぐ隣の塗られていない淡い面との間に元に無い段差ができる。この段は、選ばれた側の淡い画素の塗りを
        // 「隣の塗られていない淡い面(地)の色みを超える分だけ」に弱める。選ばれていない画素は塗らない(塗りが増える画素は
        // 作りの上で無い)。混色帯の解析の後に回り、混色帯が書いた被覆率を読む。
        //
        // 画素 p を「素材(任意の濃淡 s·F)と明るい地 B の混色」 p = α·s·F + (1−α)·B とみる。色度 c = rgb − 平均、明るさ
        // m = 平均、ĉF = ゾーンの素材色(MostChromaticSample)の色度の単位ベクトル、t = c·ĉF、ρ = m_F / t_F とすると、
        // 白さの余り e = m − ρ·t は素材そのものなら濃淡に依らず ≈ 0、地なら大きい。1−α = clamp01(e_p / e_B)。
        // 全強度の再着色は「地が無彩」の仮定と同じなので、地の色み t_B のぶん塗りすぎる。正しい割合は
        // κ = max(0, t_p − (1−α)·max(0, t_B)) / max(t_p, PaleTintFloor)(t_p が 1 階調以上なら 1 − (1−α)·t_B⁺ / t_p。
        // t_p ≤ 0 は素材の色みが無いので κ = 0)。地から離れるほど元の塗りに戻す: κ' = κ + (1−κ)·d / Rmax(d = 地からの歩数)。
        //
        // 種(地) = 選ばれていない・3×3 が全部選ばれていない・明るい(m ≥ (m_F + 255)/2)画素。値は 3×3 の平均の (t_B, e_B)。
        // 波 = 種から 8 連結の幅優先(最大 Rmax 歩)。通れるのは使える・含めるマスクでない・素材そのものでない
        // (e ≥ (1 − MixAlphaPure)·e_B)画素。最初に着いた種と歩数を持つ。入力に強い縁がある画素(縁の画素か、3×3 の e の幅が
        // PaleEdgeSpan·e_B 以上)へは入るが、そこから先へは進まない(地は強い縁を越えない範囲でだけ同じとみなす)。
        // 弱める画素 = 波が着いた選択済みの画素で、素材より明るく(m > m_F)、t_p < MixAlphaPure·t_F、かつ
        //   (i) 素材へなめらかにつながる集合 A(素材そのものから、縁の画素を通らずに選択済みの画素づたいに着く)に入らない。
        //       縁の画素は、8 近傍に A に入っている縁でない画素があれば A の葉とみなす(そこから先へは広げない)。縁の画素は
        //       「素材へなめらかにつながる」ことを確かめられないだけで、地に属する証拠があるわけではない(細い明るい線が
        //       A の面に接しているとき、線だけが弱められて破線になるのを防ぐ)、
        //   (ii) 混色帯が混色として書いた画素なら縁の画素でない(縁の画素は混色帯の塗りのまま)。
        // 縁の画素 = 3×3 の t の幅が PaleEdgeSpan·t_F 以上(入力に強い縁がある所。ここだけは段差を許す)。
        // κ' < PaleTakeBelow のとき、塗りは元の強さ s0 の代わりに s0·κ'(混色帯が混色として書いた画素は、その被覆率を κ' 倍)。
        // 入力は選択の強さ・元の画素・ゾーンの素材色・マスク・混色帯の被覆率だけ(照合の理由や帯成長の途中の状態に依らない)。
        // 計算の順: 波は A に依らないので先に回し、A に入るかは波が着いた候補についてだけ調べる(着かない候補は弱めないので要らない)。
        // 波は歩数ごとの並列(同じ歩数の取り合いは、並びの先に積んだ画素が取る、という直列の先入れ先出しと同じ結果になる)。
        // 使うのは候補に着いた種と歩数だけなので、種と波は候補に届きうる所でだけ扱う。画素 q からいちばん近い候補までの歩数を
        // D(q) とすると、歩数 l で q に入った波が候補へ着けるのは l + D(q) ≤ Rmax のときだけ。隣り合う画素の D の差は 1 以下
        // なので、l + D(q) ≤ Rmax の画素へ入る波は、同じ条件を満たす画素からしか来ない(取り合う相手もみな条件を満たす)。
        // だから条件を満たさない画素へ入らなくても、満たす画素に着く種・歩数・並びの前後は変わらない。D はタイルごとの
        // 下限で代える(入る画素が増えるだけで、条件を満たす画素の結果は同じ)。

        // 弱めた結果がこれ以上(ほぼ元の塗り)なら触らない。
        private const float PaleTakeBelow = 0.98f;
        // 縁の画素の判定: 3×3 の a = t / t_F の幅がこれ以上。
        private const float PaleEdgeSpan = 0.6f;

        /// <summary>色み t が 8bit の 1 階調に満たない画素は、色みが有るとも無いとも言えない(κ の分母の下限)。</summary>
        private const float PaleTintFloor = 1f;
        // 候補までの距離の下限を持つタイルの一辺(計算の都合。上のとおり出力に効かない)。
        private const int PaleTile = 8;

        // MixPaint.Kind: 自分の色の再着色を、元の強さの代わりに倍率で塗る(淡い地の被覆率)。
        private const byte MixPaintSelf = 4;
        // 引き受けた画素の mixAlpha = MixSelfBase + 倍率。合成の段は、この画素を「元の強さの代わりに倍率で」ふつうの経路で塗る
        // (同じ再着色の色へ、より小さい割合で寄せるので、元の塗りより入力から遠ざかる画素は出ない)。
        internal const float MixSelfBase = 3f;

        // 地から元の塗りへ戻すまでの歩数 Rmax = 長辺 / PaleRmaxDiv を [PaleRmaxMin, PaleRmaxMax] に収めた値(4K で 64)。
        // 波はこの歩数より先へ行かないので、作業の範囲(選択の矩形 ± Rmax)の上限にもなる。
        private const int PaleRmaxDiv = 64, PaleRmaxMin = 8, PaleRmaxMax = 64;

        private static int PaleRmax(int w, int h) => Mathf.Clamp(Mathf.Max(w, h) / PaleRmaxDiv, PaleRmaxMin, PaleRmaxMax);

        // 画素ごとの印(1 バイトにまとめる)。
        private const byte PaleTgt = 1, PaleEdge = 2, PaleAtt = 4, PaleSeed = 8, PaleOk = 32;

        // 画素の t(素材の色度の向きの成分)と明るさ m。解析のどこでも同じ式で求め、作業の配列には持たない(e = m − ρ·t)。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float PaleT(Color32 c, float uR, float uG, float uB, out float m) {
            m = (c.r + c.g + c.b) * (1f / 3f);
            return (c.r - m) * uR + (c.g - m) * uG + (c.b - m) * uB;
        }

        /// <summary>
        /// 淡い地の被覆率の解析の結果。Bits = 弱めた画素(1 画素 1 bit、行ごと。何も弱めなければ null)。List = 自分の色で塗る
        /// 画素の塗りの並び(混色帯が書いた画素は並びに入れず、mixAlpha を直接 κ' 倍にしてある)。範囲 = List の画素の外接矩形
        /// (無ければ MaxX &lt; 0)。Bits と List は呼んだ側が Release で返す。
        /// </summary>
        private sealed class PaleGroundResult {
            public ulong* Bits;
            public PaintList<MixPaint> List;
            public int MinX = int.MaxValue, MinY = int.MaxValue, MaxX = -1, MaxY = -1;

            public void Release() {
                if (Bits != null) {
                    s_bytePool.Return((byte*)Bits);
                    Bits = null;
                }
                List?.Release();
                List = null;
            }
        }

        /// <summary>解析が読む範囲(除外フラグを埋める範囲)。選択の矩形 ± (Rmax + 1)。</summary>
        private static void PaleGroundReadRect(int w, int h, int bx0, int by0, int bx1, int by1,
            out int x0, out int y0, out int x1, out int y1) {
            int m = PaleRmax(w, h) + 1;
            x0 = Mathf.Max(0, bx0 - m); y0 = Mathf.Max(0, by0 - m);
            x1 = Mathf.Min(w - 1, bx1 + m); y1 = Mathf.Min(h - 1, by1 + m);
        }

        /// <summary>
        /// 淡い地の被覆率を解析する(上のコメント)。mixAlpha は混色帯の解析の後の値(書いた画素 ≥ 0)で、r4 の範囲の外は
        /// 書いていないとみなす。混色帯が混色として書いた画素を弱めるときは mixAlpha をその場で κ' 倍にする(混色帯の並びの
        /// α は <see cref="ApplyPaleGround"/> が合わせる)。maskExcluded は <see cref="PaleGroundReadRect"/> の範囲まで埋まっていること。
        /// </summary>
        private static PaleGroundResult AnalyzePaleGround(
            Color32* px, float* strength, float* mixAlpha, int r4x0, int r4y0, int r4x1, int r4y1, int w, int h,
            float* regMidMap, float* regUpMap, float regLmid,
            Color zoneMaterial, bool* includedPx, bool* maskExcluded,
            int bbMinX, int bbMinY, int bbMaxX, int bbMaxY, CancellationToken ct, bool orientFree = false) {
            var res = new PaleGroundResult();
            float fR = Mathf.Round(zoneMaterial.r * 255f), fG = Mathf.Round(zoneMaterial.g * 255f), fB = Mathf.Round(zoneMaterial.b * 255f);
            float fM = (fR + fG + fB) * (1f / 3f);
            float cfR = fR - fM, cfG = fG - fM, cfB = fB - fM;
            float tF = Mathf.Sqrt(cfR * cfR + cfG * cfG + cfB * cfB);
            if (tF < MixMinChroma || bbMaxX < 0) {
                return res;
            }
            float uR = cfR / tF, uG = cfG / tF, uB = cfB / tF;
            float rho = fM / tF;
            int rmax = PaleRmax(w, h);
            float edgeTh = PaleEdgeSpan * tF;   // a の幅を t の幅に直す
            float seedMin = (fM + 255f) * 0.5f;
            var po = CoreParallelism.Options(ct);

            // 範囲 W = 選択の矩形 ± (Rmax + 1)(種の 3×3 まで)。
            int wx0 = Mathf.Max(0, bbMinX - rmax - 1), wy0 = Mathf.Max(0, bbMinY - rmax - 1);
            int wx1 = Mathf.Min(w - 1, bbMaxX + rmax + 1), wy1 = Mathf.Min(h - 1, bbMaxY + rmax + 1);
            int wW = wx1 - wx0 + 1, wH = wy1 - wy0 + 1;
            int wLen = wW * wH;
            int tW = (wW + PaleTile - 1) / PaleTile, tH = (wH + PaleTile - 1) / PaleTile;
            int tLen = tW * tH;
            int wpr = (w + 63) >> 6;

            // W の画素ごとに 10 B(着いた種・待ち行列・歩数・印。A の探索は待ち行列を作業の並びに使い回す)。印のほかは、候補の
            // 近くのタイルでだけ書いて読む。t・e は画素から都度求める。種の (t_B, e_B) は種の数だけ持つ(種を数える前は、
            // まだ空いている seedOf・queue に仮置きする)。
            int* seedOf = null;   // 着いた種の番号(−1 = 未着)
            byte* dist = null;    // 種からの歩数
            byte* flag = null;    // PaleTgt・PaleEdge・PaleAtt・PaleSeed・PaleOk(使える。候補の近くのタイルでだけ付ける)
            int* queue = null;
            int* scratch = null;  // 波が着いた弱める候補の並び(A を調べるあいだだけ)
            int* tileDist = null; // いちばん近い候補のあるタイルまでの距離(タイル単位・8 近傍の歩数。0 = 候補がある)
            int* rowSeeds = null; // 行ごとの種の数 → 行の頭の番号
            float* sT = null;     // 種の t_B(種の番号ごと)
            float* sE = null;     // 種の e_B
            int* rowQ = null;     // 行ごとの波に積む種の数 → 行の頭の位置
            try {
                flag = s_bytePool.Rent(wLen);
                tileDist = s_intPool.Rent(tLen);
                new Span<int>(tileDist, tLen).Fill(tW + tH);   // どのタイルの間の距離よりも大きい値
                int nTgt = 0;
                // 1) 印を消し、弱める候補を探す。候補は範囲のごく一部なので、強さと混色帯の被覆率だけで先にふるい、画素の色は
                //    残ったものだけ読む(不透明・使えるの印を範囲の全部に付けると、画素の列を端から端まで読むことになる)。
                Parallel.For(0, wH, po, ly => {
                    int y = wy0 + ly;
                    int liRow = ly * wW;
                    new Span<byte>(flag + liRow, wW).Clear();
                    float* sRow = strength + (long)y * w;
                    float* maRow = mixAlpha + (long)y * w;
                    int* tileRow = tileDist + (ly / PaleTile) * tW;
                    // 混色帯が書いた範囲とこの行の重なり [ra, rb](無ければ空)。外は「書いていない」(−1)とみなす。
                    int ra = wx1 + 1, rb = wx1;
                    if (y >= r4y0 && y <= r4y1 && Mathf.Max(wx0, r4x0) <= Mathf.Min(wx1, r4x1)) {
                        ra = Mathf.Max(wx0, r4x0);
                        rb = Mathf.Min(wx1, r4x1);
                    }
                    float unwritten = -1f;
                    ulong unwritten2 = *(uint*)&unwritten;
                    unwritten2 |= unwritten2 << 32;
                    int nRow = 0;
                    int x = wx0;
                    while (x <= wx1) {
                        bool inR4 = x >= ra && x <= rb;
                        int segEnd = x < ra ? ra - 1 : (inR4 ? rb : wx1);
                        for (; x <= segEnd; x++) {
                            // 強さが 0 で混色帯も書いていない所(大半)は 4 画素ずつ飛ばす。
                            if (x + 3 <= segEnd && *(ulong*)(sRow + x) == 0UL && *(ulong*)(sRow + x + 2) == 0UL
                                && (!inR4 || (*(ulong*)(maRow + x) == unwritten2 && *(ulong*)(maRow + x + 2) == unwritten2))) {
                                x += 3;
                                continue;
                            }
                            float s = sRow[x];
                            float ma = inR4 ? maRow[x] : -1f;
                            bool asMat = ma >= MixAsMaterial;
                            // 合成の段が塗らない弱さ(RecolorMinStrength 以下)は選ばれていないのと同じ。
                            if (!((s > RecolorMinStrength && ma < MixAsMaterial) || asMat)) {
                                continue;
                            }
                            int i = y * w + x;
                            Color32 c = px[i];
                            if (!PaleUsable(c, maskExcluded, includedPx, i)) {
                                continue;
                            }
                            float t = PaleT(c, uR, uG, uB, out float m);
                            // 素材より明るい画素だけ。t ≤ 0 も候補に入れる(割合の式が t について連続なので、
                            // 地とみなされて元の色のまま残る)。
                            if (m > fM && t < MixAlphaPure * tF) {
                                int lx = x - wx0;
                                flag[liRow + lx] = PaleTgt;
                                tileRow[lx / PaleTile] = 0;   // 同じタイルへ何本のスレッドが書いても同じ値
                                nRow++;
                            }
                        }
                    }
                    if (nRow > 0) {
                        Interlocked.Add(ref nTgt, nRow);
                    }
                });
                if (nTgt == 0) {
                    return res;   // 素材より明るい淡い選択済みの画素が無い(大半のテクスチャはここで抜ける)
                }
                // 2) タイルごとに、いちばん近い候補のあるタイルまでの距離。種は、候補まで Rmax 歩以内でありうるタイルだけで探す。
                PaleTileDistance(tileDist, tW, tH);
                int seedReach = PaleTileReach(rmax);
                var ctx = new PaleCtx {
                    Px = px, Strength = strength, MixAlpha = mixAlpha, Flag = flag, Excluded = maskExcluded, Included = includedPx,
                    W = w, H = h, WW = wW, WH = wH, WX0 = wx0, WY0 = wy0, WX1 = wx1, WY1 = wy1,
                    R4X0 = r4x0, R4Y0 = r4y0, R4X1 = r4x1, R4Y1 = r4y1,
                    UR = uR, UG = uG, UB = uB, EdgeTh = edgeTh, PureT = MixAlphaPure * tF, Rho = rho, SeedMin = seedMin,
                };
                // 3) 種の印を付けて行ごとに数える(種が無ければ縁と A を求めずに抜ける)。種の (t_B, e_B) は、まだ使っていない
                //    seedOf・queue の領域(画素ごとの 4 B)へ float のまま書いておき、4) で種の番号の配列へ写す(求め直さない)。
                //    波が読む所(種を探すタイルと、その 1 つ外のタイルまで。波の画素の 8 近傍が必ず入る)の用意も同じ行でする。
                queue = s_intPool.Rent(wLen);
                seedOf = s_intPool.Rent(wLen);
                dist = s_bytePool.Rent(wLen);
                float* seedTb = (float*)seedOf, seedEb = (float*)queue;
                rowSeeds = s_intPool.Rent(wH);
                Parallel.For(0, wH, po, ly => {
                    int y = wy0 + ly;
                    int liRow = ly * wW;
                    int* tileRow = tileDist + (ly / PaleTile) * tW;
                    int tx = 0;
                    while (PaleNextRun(tileRow, tW, wW, seedReach + 1, ref tx, out int a0, out int a1)) {
                        new Span<byte>(seedOf + liRow + a0, (a1 - a0) * sizeof(int)).Fill(0xFF);   // −1(未着)
                        new Span<byte>(dist + liRow + a0, a1 - a0).Clear();
                        for (int lx = a0; lx < a1; lx++) {
                            int i = y * w + wx0 + lx;
                            if (PaleUsable(px[i], maskExcluded, includedPx, i)) {
                                flag[liRow + lx] |= PaleOk;
                            }
                        }
                    }
                    int n = 0;
                    tx = 0;
                    while (PaleNextRun(tileRow, tW, wW, seedReach, ref tx, out int b0, out int b1)) {
                        for (int lx = b0; lx < b1; lx++) {
                            int li = liRow + lx;
                            if ((flag[li] & PaleOk) != 0
                                && SeedGround(ref ctx, wx0 + lx, y, orientFree, out float tB, out float eB)) {
                                flag[li] |= PaleSeed;
                                seedTb[li] = tB;
                                seedEb[li] = eB;
                                n++;
                            }
                        }
                    }
                    rowSeeds[ly] = n;
                });
                int nSeed = 0;
                for (int ly = 0; ly < wH; ly++) {
                    int n = rowSeeds[ly];
                    rowSeeds[ly] = nSeed;
                    nSeed += n;
                }
                if (nSeed == 0) {
                    return res;   // 塗られていない明るい面が近くに無い
                }
                // 4) 種に番地の順の番号を振り、(t_B, e_B) を写す。8 近傍に波が入れる画素(使える・種でない)が無い種は誰にも
                //    着かないので波に積まない(着く先と、残りの種の順は変わらない)。積む数を行ごとに数え、番地の順に積む。
                sT = s_floatPool.Rent(nSeed);
                sE = s_floatPool.Rent(nSeed);
                rowQ = s_intPool.Rent(wH);
                Parallel.For(0, wH, po, ly => {
                    int id = rowSeeds[ly];
                    int idEnd = ly + 1 < wH ? rowSeeds[ly + 1] : nSeed;
                    int nq = 0;
                    if (id < idEnd) {
                        int liRow = ly * wW;
                        int* tileRow = tileDist + (ly / PaleTile) * tW;
                        int tx = 0;
                        while (id < idEnd && PaleNextRun(tileRow, tW, wW, seedReach, ref tx, out int lx0, out int lx1)) {
                            for (int lx = lx0; lx < lx1; lx++) {
                                int li = liRow + lx;
                                if ((flag[li] & PaleSeed) == 0) {
                                    continue;
                                }
                                sT[id] = seedTb[li];
                                sE[id] = seedEb[li];
                                seedOf[li] = id++;
                                if (PaleHasOpenNeighbor(flag, lx, ly, wW, wH)) {
                                    dist[li] = 1;   // 波に積む種の印(積むときに 0 へ戻す)
                                    nq++;
                                }
                            }
                        }
                    }
                    rowQ[ly] = nq;
                });
                int nSeedQ = 0;
                for (int ly = 0; ly < wH; ly++) {
                    int n = rowQ[ly];
                    rowQ[ly] = nSeedQ;
                    nSeedQ += n;
                }
                Parallel.For(0, wH, po, ly => {
                    int k = rowQ[ly], kEnd = ly + 1 < wH ? rowQ[ly + 1] : nSeedQ;
                    if (k == kEnd) {
                        return;   // この行に積む種が無い
                    }
                    int liRow = ly * wW;
                    int* tileRow = tileDist + (ly / PaleTile) * tW;
                    int tx = 0;
                    while (k < kEnd && PaleNextRun(tileRow, tW, wW, seedReach, ref tx, out int lx0, out int lx1)) {
                        for (int lx = lx0; lx < lx1; lx++) {
                            int li = liRow + lx;
                            if (dist[li] == 1) {
                                dist[li] = 0;
                                queue[k++] = li;
                            }
                        }
                    }
                });
                int qt = nSeedQ;
                // 5) 波(複数始点の幅優先)。地は強い縁を越えない範囲でだけ同じとみなす: 種でない縁の画素へは入るが、
                //    そこから先へは進まない。種は番地の順に積むので、同じ歩数の取り合いは決まった順で解ける。
                //    歩数ごとに並列で回す(順に依らない作りにして、直列の先入れ先出しの待ち行列と同じ結果を得る):
                //    (a) 並び(先に積んだ順)の各画素 i が、進めるなら(縁・白さの幅で止まらず、近傍が未着・使える・白さが
                //    種の e_B の 1−MixAlphaPure 倍以上)近傍へ名乗りを上げ、近傍ごとに一番小さい i を残す。直列では
                //    先に積んだ画素から順に近傍を取るので、取るのは名乗りを上げた中で一番小さい i のもの。
                //    (b) 取った近傍を、i の順・近傍の順(dy・dx の昇順)で次の歩数の並びの後ろへ積む(直列と同じ並び)。
                //    残りの歩数で候補に届かないタイルへは入らない(ファイルの頭のコメント)。
                {
                    float passK = 1f - MixAlphaPure;
                    const int chunkLen = 1024;
                    int maxCh = (wLen + chunkLen - 1) / chunkLen + 1;
                    int* chCnt = s_intPool.Rent(maxCh);
                    try {
                        int fa = 0, fb = qt, lvl = 0;
                        while (fb > fa && lvl < rmax) {
                            ct.ThrowIfCancellationRequested();
                            int la = fa, lb = fb, ll = lvl;
                            int nCh = (lb - la + chunkLen - 1) / chunkLen;
                            int reach = PaleTileReach(rmax - (ll + 1));   // 歩数 ll + 1 で入ってよいタイル
                            Action<int> claimPass = ch => {
                                int* q = queue, so = seedOf, tiles = tileDist;
                                byte* fl = flag;
                                float* seedE = sE, seedT = sT;
                                int i1 = Mathf.Min(lb, la + (ch + 1) * chunkLen);
                                for (int i = la + ch * chunkLen; i < i1; i++) {
                                    int li = q[i];
                                    int sd = so[li];
                                    float passE = passK * seedE[sd];
                                    int ly = li / wW, lx = li - ly * wW;
                                    int ny1 = Mathf.Min(wH - 1, ly + 1), nx0 = Mathf.Max(0, lx - 1), nx1 = Mathf.Min(wW - 1, lx + 1);
                                    // 名乗りは seedOf の負の値で持つ(−1 = 未着・名乗りなし、−2 − i = 並びの i が名乗り)。
                                    // 小さい i ほど値が大きいので、値が大きくなる方へだけ書き換える。
                                    // 向きに依らない版(orientFree)は、同じ歩数で複数の種が着くとき、並びの先の画素(= 走査の順で先の
                                    // 画素。上下を反転すると変わる)ではなく、種の値(e_B・t_B の小さい方)で勝者を決める。
                                    int enc = -2 - i;
                                    // 止まるかの判定(3×3 を読む)は重いので、名乗りを上げる近傍が見つかってから 1 回だけ求める。
                                    // 種(歩数 0)は止まらない。
                                    bool mayStop = ll > 0, stopped = false;
                                    for (int ny = Mathf.Max(0, ly - 1); ny <= ny1 && !stopped; ny++) {
                                        int* tileRow = tiles + (ny / PaleTile) * tW;
                                        int ljRow = ny * wW;
                                        for (int nx = nx0; nx <= nx1; nx++) {
                                            // タイルを先に見る(遠いタイルの seedOf は用意していない)。
                                            if (tileRow[nx / PaleTile] > reach) {
                                                continue;
                                            }
                                            int lj = ljRow + nx;
                                            int* pc = so + lj;
                                            int cur = *pc;
                                            if (cur >= 0 || (fl[lj] & PaleOk) == 0) {
                                                continue;   // 着いている(自分の画素も)か、使えない
                                            }
                                            // もう負けている名乗りは色を読まずに飛ばす(勝者は強い方へしか替わらない)。
                                            if (cur != -1 && !(orientFree ? WaveClaimBeats(so, q, seedE, seedT, i, -2 - cur) : enc > cur)) {
                                                continue;
                                            }
                                            float te = PaleT(px[(wy0 + ny) * w + wx0 + nx], uR, uG, uB, out float me);
                                            if (me - rho * te < passE) {
                                                continue;
                                            }
                                            if (mayStop) {
                                                mayStop = false;
                                                if (PaleWaveStops(ref ctx, li, seedE[sd])) {
                                                    stopped = true;
                                                    break;
                                                }
                                            }
                                            while (cur == -1 || (orientFree ? WaveClaimBeats(so, q, seedE, seedT, i, -2 - cur) : enc > cur)) {
                                                int prev = Interlocked.CompareExchange(ref *pc, enc, cur);
                                                if (prev == cur) {
                                                    break;
                                                }
                                                cur = prev;
                                            }
                                        }
                                    }
                                }
                            };
                            Action<int> countPass = ch => {
                                int* q = queue, so = seedOf;
                                int i1 = Mathf.Min(lb, la + (ch + 1) * chunkLen);
                                int n = 0;
                                for (int i = la + ch * chunkLen; i < i1; i++) {
                                    int li = q[i];
                                    int ly = li / wW, lx = li - ly * wW;
                                    int ny1 = Mathf.Min(wH - 1, ly + 1), nx0 = Mathf.Max(0, lx - 1), nx1 = Mathf.Min(wW - 1, lx + 1);
                                    int enc = -2 - i;
                                    for (int ny = Mathf.Max(0, ly - 1); ny <= ny1; ny++) {
                                        int* soRow = so + ny * wW;
                                        for (int nx = nx0; nx <= nx1; nx++) {
                                            if (soRow[nx] == enc) {
                                                n++;
                                            }
                                        }
                                    }
                                }
                                chCnt[ch] = n;
                            };
                            // chCnt[ch] の位置から積み、積み終わりの位置を chCnt[ch] へ返す。
                            Action<int> pushPass = ch => {
                                int* q = queue, so = seedOf;
                                byte* ds = dist;
                                int i1 = Mathf.Min(lb, la + (ch + 1) * chunkLen);
                                int pos = chCnt[ch];
                                for (int i = la + ch * chunkLen; i < i1; i++) {
                                    int li = q[i];
                                    int sd = so[li];
                                    int ly = li / wW, lx = li - ly * wW;
                                    int ny1 = Mathf.Min(wH - 1, ly + 1), nx0 = Mathf.Max(0, lx - 1), nx1 = Mathf.Min(wW - 1, lx + 1);
                                    int enc = -2 - i;
                                    for (int ny = Mathf.Max(0, ly - 1); ny <= ny1; ny++) {
                                        int ljRow = ny * wW;
                                        for (int nx = nx0; nx <= nx1; nx++) {
                                            int lj = ljRow + nx;
                                            if (so[lj] == enc) {
                                                so[lj] = sd;
                                                ds[lj] = (byte)(ll + 1);
                                                q[pos++] = lj;
                                            }
                                        }
                                    }
                                }
                                chCnt[ch] = pos;
                            };
                            int next = lb;
                            if (nCh == 1) {
                                // 仕事が 1 つなら積む位置は並びの後ろと決まっているので、数えずに積む。
                                claimPass(0);
                                chCnt[0] = lb;
                                pushPass(0);
                                next = chCnt[0];
                            } else {
                                Parallel.For(0, nCh, po, claimPass);
                                Parallel.For(0, nCh, po, countPass);
                                for (int ch = 0; ch < nCh; ch++) {
                                    int n = chCnt[ch];
                                    chCnt[ch] = next;
                                    next += n;
                                }
                                Parallel.For(0, nCh, po, pushPass);
                            }
                            fa = lb;
                            fb = next;
                            lvl++;
                        }
                        qt = fb;
                    } finally {
                        s_intPool.Return(chCnt);
                    }
                }
                // 6) 波が着いた弱める候補だけ、素材へなめらかにつながる集合 A に入るかを調べ、入るものは候補から外す
                //    (波は A に依らないので、着かない候補の A は調べない)。着いた候補だけを小さな並びへ写し、波の並びは
                //    A の探索の作業の並びに使い回す(画素数の大きさの並びを足さない)。調べる順は波の並びのまま。
                //    並びの頭の種は候補でない(種は選ばれておらず、混色帯も塗っていない)ので見ない。
                int nReach = 0;
                for (int k = nSeedQ; k < qt; k++) {
                    if ((flag[queue[k]] & PaleTgt) != 0) {
                        nReach++;
                    }
                }
                if (nReach == 0) {
                    return res;   // どの候補にも波が着かなかった(弱める画素が無い)
                }
                scratch = s_intPool.Rent(nReach);
                int nr = 0;
                for (int k = nSeedQ; k < qt; k++) {
                    int li = queue[k];
                    if ((flag[li] & PaleTgt) != 0) {
                        scratch[nr++] = li;
                    }
                }
                ctx.Queue = queue;
                for (int k = 0; k < nReach; k++) {
                    if ((k & 0xFFFF) == 0) {
                        ct.ThrowIfCancellationRequested();
                    }
                    int li = scratch[k];
                    bool inA = !PaleIsEdge(ref ctx, li) ? PaleInA(ref ctx, li) : PaleEdgeLeaf(ref ctx, li);
                    if (inA) {
                        flag[li] = (byte)(flag[li] & ~PaleTgt);
                    }
                }
                s_intPool.Return(scratch);
                scratch = null;
                s_intPool.Return(queue);
                queue = null;
                // 7) 弱める。候補のあるタイル(距離 0)だけを見る。
                int bitBytes = h * wpr * sizeof(ulong);
                res.Bits = (ulong*)s_bytePool.Rent(bitBytes);
                new Span<byte>(res.Bits, bitBytes).Clear();
                ulong* bits = res.Bits;
                object bboxLock = new object();
                using (var builder = new PaintListBuilder<MixPaint>()) {
                    Parallel.For(0, wH, po, builder.NewChunk, (ly, _, chunk) => {
                        int y = wy0 + ly;
                        int rMinX = int.MaxValue, rMaxX = -1;
                        int* tileRow = tileDist + (ly / PaleTile) * tW;
                        int tx = 0, lx1 = 0;
                        for (int lx = 0; ; lx++) {
                            if (lx >= lx1 && !PaleNextRun(tileRow, tW, wW, 0, ref tx, out lx, out lx1)) {
                                break;
                            }
                            int li = ly * wW + lx;
                            if ((flag[li] & PaleTgt) == 0) {
                                continue;
                            }
                            int sd = seedOf[li];
                            if (sd < 0) {
                                continue;   // 波が着かなかった
                            }
                            float tp = PaleT(px[y * w + wx0 + lx], uR, uG, uB, out float mp);
                            float ep = mp - rho * tp;
                            int x = wx0 + lx;
                            int i = y * w + x;
                            float tB = sT[sd], eB = sE[sd];
                            int d = dist[li];
                            float oneMinusA = Mathf.Clamp01(ep / eB);
                            // 素材の色みの分 = t_p − 地が持ち込む色み (1−α)·t_B⁺。色みが 1 階調に満たない画素は 0〜1 の間を
                            // つなぎ、t_p ≤ 0 は地のまま(κ = 0)。t_p ≥ 1 階調では κ = 1 − (1−α)·t_B⁺ / t_p。
                            float kappa = Mathf.Max(0f, tp - oneMinusA * Mathf.Max(0f, tB)) / Mathf.Max(tp, PaleTintFloor);
                            float kp = kappa + (1f - kappa) * Mathf.Clamp01((float)d / rmax);
                            if (!(kp < PaleTakeBelow)) {
                                continue;
                            }
                            bool inR4 = x >= r4x0 && x <= r4x1 && y >= r4y0 && y <= r4y1;
                            float maHere = inR4 ? mixAlpha[i] : -1f;
                            if (maHere >= 0f && maHere < MixAsMaterial) {
                                // 混色帯が混色として書いた画素: 縁の画素なら混色帯のまま、そうでなければ被覆率を κ' 倍に。
                                if ((flag[li] & PaleEdge) != 0) {
                                    continue;
                                }
                                mixAlpha[i] = maHere * kp;
                            } else {
                                // 元の塗りの強さ = 合成が使う値(確かな選択でも 1 に丸めない。丸めると元より強く塗る)。
                                float s0 = maHere >= MixAsMaterial ? 1f : Mathf.Min(1f, strength[i]);
                                bool hasMap = regMidMap != null && regMidMap[i] >= 0f;
                                chunk.Add(new MixPaint {
                                    Index = i, Alpha = MixSelfBase + s0 * kp, Kind = MixPaintSelf,
                                    RegL = hasMap ? regMidMap[i] : regLmid,
                                    RegU = hasMap && regUpMap != null ? regUpMap[i] : AchromaFormOffset,
                                });
                                if (x < rMinX) {
                                    rMinX = x;
                                }
                                if (x > rMaxX) {
                                    rMaxX = x;
                                }
                            }
                            bits[y * wpr + (x >> 6)] |= 1UL << (x & 63);
                        }
                        if (rMaxX >= 0) {
                            lock (bboxLock) {
                                res.MinX = Mathf.Min(res.MinX, rMinX);
                                res.MaxX = Mathf.Max(res.MaxX, rMaxX);
                                res.MinY = Mathf.Min(res.MinY, y);
                                res.MaxY = Mathf.Max(res.MaxY, y);
                            }
                        }
                        return chunk;
                    }, _ => { });
                    res.List = builder.Build();
                }
            } catch {
                res.Release();
                throw;
            } finally {
                if (seedOf != null) {
                    s_intPool.Return(seedOf);
                }
                if (sT != null) {
                    s_floatPool.Return(sT);
                }
                if (sE != null) {
                    s_floatPool.Return(sE);
                }
                if (dist != null) {
                    s_bytePool.Return(dist);
                }
                if (flag != null) {
                    s_bytePool.Return(flag);
                }
                if (scratch != null) {
                    s_intPool.Return(scratch);
                }
                if (queue != null) {
                    s_intPool.Return(queue);
                }
                if (tileDist != null) {
                    s_intPool.Return(tileDist);
                }
                if (rowSeeds != null) {
                    s_intPool.Return(rowSeeds);
                }
                if (rowQ != null) {
                    s_intPool.Return(rowQ);
                }
            }
            return res;
        }

        /// <summary>
        /// 向きに依らない波の取り合い: 並びの画素 i が、すでに名乗りを上げている並びの画素 iCur に勝つか。種の e_B の小さい方、
        /// 同じなら t_B の小さい方が勝ち、値が同じなら並びの先(同じ値なら誰が勝っても結果は同じ)。
        /// </summary>
        private static bool WaveClaimBeats(int* seedOf, int* queue, float* sE, float* sT, int i, int iCur) {
            int a = seedOf[queue[i]], b = seedOf[queue[iCur]];
            if (sE[a] != sE[b]) {
                return sE[a] < sE[b];
            }
            if (sT[a] != sT[b]) {
                return sT[a] < sT[b];
            }
            return i < iCur;
        }

        /// <summary>使える画素か: 不透明・除外するマスクでない・含めるマスクでない。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool PaleUsable(Color32 p, bool* excluded, bool* included, int i)
            => p.a > 0 && (excluded == null || !excluded[i]) && (included == null || !included[i]);

        /// <summary>
        /// タイルごとに、いちばん近い 0 のタイルまでの距離(8 近傍の歩数)を求める。呼ぶ前は 0 か十分大きい値。8 近傍の歩数は、
        /// 左上からと右下からの 2 回の走査でちょうど求まる。
        /// </summary>
        private static void PaleTileDistance(int* d, int tW, int tH) {
            for (int ty = 0; ty < tH; ty++) {
                int* row = d + ty * tW;
                int* up = ty > 0 ? row - tW : null;
                for (int tx = 0; tx < tW; tx++) {
                    int v = row[tx];
                    if (tx > 0) {
                        v = Math.Min(v, row[tx - 1] + 1);
                    }
                    if (up != null) {
                        v = Math.Min(v, up[tx] + 1);
                        if (tx > 0) {
                            v = Math.Min(v, up[tx - 1] + 1);
                        }
                        if (tx + 1 < tW) {
                            v = Math.Min(v, up[tx + 1] + 1);
                        }
                    }
                    row[tx] = v;
                }
            }
            for (int ty = tH - 1; ty >= 0; ty--) {
                int* row = d + ty * tW;
                int* down = ty + 1 < tH ? row + tW : null;
                for (int tx = tW - 1; tx >= 0; tx--) {
                    int v = row[tx];
                    if (tx + 1 < tW) {
                        v = Math.Min(v, row[tx + 1] + 1);
                    }
                    if (down != null) {
                        v = Math.Min(v, down[tx] + 1);
                        if (tx > 0) {
                            v = Math.Min(v, down[tx - 1] + 1);
                        }
                        if (tx + 1 < tW) {
                            v = Math.Min(v, down[tx + 1] + 1);
                        }
                    }
                    row[tx] = v;
                }
            }
        }

        /// <summary>
        /// 候補まで steps 歩以内の画素を含みうるタイルの、<see cref="PaleTileDistance"/> の値の上限。距離 k ≥ 1 のタイルの画素から
        /// 候補までは、間に k − 1 個のタイルを挟むので (k − 1)·PaleTile + 1 歩以上ある。
        /// </summary>
        private static int PaleTileReach(int steps) => steps <= 0 ? 0 : (steps - 1) / PaleTile + 1;

        /// <summary>タイルの 1 行で、距離が reach 以下のタイルの続きを tx から探し、W の中の列 [lx0, lx1) で返す。無ければ false。</summary>
        private static bool PaleNextRun(int* tileRow, int tW, int wW, int reach, ref int tx, out int lx0, out int lx1) {
            int t = tx;
            while (t < tW && tileRow[t] > reach) {
                t++;
            }
            lx0 = t * PaleTile;
            int from = t;
            while (t < tW && tileRow[t] <= reach) {
                t++;
            }
            lx1 = Math.Min(wW, t * PaleTile);
            tx = t;
            return t > from;
        }

        /// <summary>
        /// 使える画素 (x, y)(W の中)が種(地)かを決め、種なら 3×3 の平均の (t_B, e_B) を返す。種 = 選ばれていない・混色帯が
        /// 塗っていない・明るい(m ≥ SeedMin)・3×3 が全部選ばれていない・e_B &gt; 0。候補の近くのタイルでだけ呼ぶ。
        /// </summary>
        private static bool SeedGround(ref PaleCtx c, int x, int y, bool orientFree, out float tB, out float eB) {
            tB = 0f;
            eB = 0f;
            int w = c.W, h = c.H;
            int i = y * w + x;
            float* strength = c.Strength;
            if (strength[i] > 0f) {
                return false;
            }
            bool inR4 = x >= c.R4X0 && x <= c.R4X1 && y >= c.R4Y0 && y <= c.R4Y1;
            if (inR4 && c.MixAlpha[i] > 0f) {
                return false;   // 混色帯が塗った画素は「塗られていない面」でない
            }
            Color32* px = c.Px;
            Color32 p = px[i];
            if ((p.r + p.g + p.b) * (1f / 3f) < c.SeedMin) {
                return false;
            }
            int ny0 = Mathf.Max(0, y - 1), ny1 = Mathf.Min(h - 1, y + 1);
            int nx0 = Mathf.Max(0, x - 1), nx1 = Mathf.Min(w - 1, x + 1);
            // 3×3 に選ばれた画素があれば種でない(色の平均より先に見る)。
            for (int ny = ny0; ny <= ny1; ny++) {
                float* sRow = strength + (long)ny * w;
                for (int nx = nx0; nx <= nx1; nx++) {
                    if (sRow[nx] > 0f) {
                        return false;
                    }
                }
            }
            // 平均は W の中の使える画素だけで取る(maskExcluded が埋まっているのは W の中だけ)。
            ny0 = Mathf.Max(ny0, c.WY0);
            ny1 = Mathf.Min(ny1, c.WY1);
            nx0 = Mathf.Max(nx0, c.WX0);
            nx1 = Mathf.Min(nx1, c.WX1);
            float uR = c.UR, uG = c.UG, uB = c.UB, rho = c.Rho;
            bool* excluded = c.Excluded;
            bool* included = c.Included;
            float st = 0f, se = 0f;
            // 向きに依らない版は、3×3 の和を倍精度で足す(9 個の float の和は倍精度でちょうど表せるので、足す順
            // (上下を反転すると変わる)で丸めが変わらない)。
            double dst = 0.0, dse = 0.0;
            int n = 0;
            for (int ny = ny0; ny <= ny1; ny++) {
                for (int nx = nx0; nx <= nx1; nx++) {
                    int j = ny * w + nx;
                    Color32 q = px[j];
                    if (!PaleUsable(q, excluded, included, j)) {
                        continue;
                    }
                    float t = PaleT(q, uR, uG, uB, out float m);
                    if (orientFree) {
                        dst += t;
                        dse += m - rho * t;
                    } else {
                        st += t;
                        se += m - rho * t;
                    }
                    n++;
                }
            }
            // n ≥ 1(真ん中の画素は使える)。
            if (orientFree) {
                st = (float)(dst / n);
                se = (float)(dse / n);
            } else {
                se /= n;
                st = st / n;
            }
            if (!(se > 0f)) {
                return false;
            }
            tB = st;
            eB = se;
            return true;
        }

        // 縁を求めたか・A でないと決まったか(A の印は PaleAtt)。
        private const byte PaleEdgeKnown = 64, PaleNotA = 128;

        /// <summary>種・縁の判定と A の探索が読む範囲と画素(解析の中だけで使う)。</summary>
        private struct PaleCtx {
            public Color32* Px;
            public float* Strength, MixAlpha;
            public byte* Flag;
            public bool* Excluded, Included;
            public int* Queue;
            public int W, H, WW, WH, WX0, WY0, WX1, WY1;
            public int R4X0, R4Y0, R4X1, R4Y1;
            public float UR, UG, UB, EdgeTh, PureT, Rho, SeedMin;
        }

        /// <summary>
        /// 縁の画素か(3×3 の t の幅(不透明の画素だけ)が θ·t_F 以上)。初めて聞かれたときに求めて印に残す。
        /// 並列の中では自分の画素についてだけ呼ぶ(印の書き込みが重ならないように)。
        /// </summary>
        private static bool PaleIsEdge(ref PaleCtx c, int li) {
            byte f = c.Flag[li];
            if ((f & PaleEdgeKnown) != 0) {
                return (f & PaleEdge) != 0;
            }
            int ly = li / c.WW, lx = li - ly * c.WW;
            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            for (int dy = -1; dy <= 1; dy++) {
                int ny = ly + dy;
                if (ny < 0 || ny >= c.WH) {
                    continue;
                }
                for (int dx = -1; dx <= 1; dx++) {
                    int nx = lx + dx;
                    if (nx < 0 || nx >= c.WW) {
                        continue;
                    }
                    Color32 p = c.Px[(c.WY0 + ny) * c.W + c.WX0 + nx];
                    if (p.a == 0) {
                        continue;
                    }
                    float t = PaleT(p, c.UR, c.UG, c.UB, out _);
                    if (t < lo) {
                        lo = t;
                    }
                    if (t > hi) {
                        hi = t;
                    }
                }
            }
            bool e = hi - lo >= c.EdgeTh;
            c.Flag[li] = (byte)(f | PaleEdgeKnown | (e ? PaleEdge : 0));
            return e;
        }

        /// <summary>
        /// 波が画素 li から先へ進まないか(並列でも呼べる。書くのは自分の画素の印だけ): 縁の画素(3×3 の t の幅が θ·t_F 以上)か、3×3 の白さ e の幅
        /// (不透明の画素だけ)がその波の種の e_B の θ 倍以上。色みの薄いものどうしの明るさの縁も、地の境とみなす。
        /// 縁の判定(<see cref="PaleIsEdge"/> と同じ式・同じ印)と e の幅を 1 回の 3×3 の走査で求める。
        /// </summary>
        private static bool PaleWaveStops(ref PaleCtx c, int li, float eB) {
            byte f = c.Flag[li];
            bool known = (f & PaleEdgeKnown) != 0;
            if (known && (f & PaleEdge) != 0) {
                return true;
            }
            int ly = li / c.WW, lx = li - ly * c.WW;
            float tLo = float.PositiveInfinity, tHi = float.NegativeInfinity;
            float eLo = float.PositiveInfinity, eHi = float.NegativeInfinity;
            for (int dy = -1; dy <= 1; dy++) {
                int ny = ly + dy;
                if (ny < 0 || ny >= c.WH) {
                    continue;
                }
                for (int dx = -1; dx <= 1; dx++) {
                    int nx = lx + dx;
                    if (nx < 0 || nx >= c.WW) {
                        continue;
                    }
                    Color32 p = c.Px[(c.WY0 + ny) * c.W + c.WX0 + nx];
                    if (p.a == 0) {
                        continue;
                    }
                    float t = PaleT(p, c.UR, c.UG, c.UB, out float m);
                    float e = m - c.Rho * t;
                    if (t < tLo) {
                        tLo = t;
                    }
                    if (t > tHi) {
                        tHi = t;
                    }
                    if (e < eLo) {
                        eLo = e;
                    }
                    if (e > eHi) {
                        eHi = e;
                    }
                }
            }
            if (!known) {
                bool edge = tHi - tLo >= c.EdgeTh;
                c.Flag[li] = (byte)(f | PaleEdgeKnown | (edge ? PaleEdge : 0));
                if (edge) {
                    return true;
                }
            }
            return eHi - eLo >= PaleEdgeSpan * eB;
        }

        /// <summary>素材そのもの(A の出発点)か: 不透明・確かな選択・t ≥ MixAlphaPure·t_F。印は書かない。</summary>
        private static bool PaleIsStart(ref PaleCtx c, int li) {
            int ly = li / c.WW, lx = li - ly * c.WW;
            int i = (c.WY0 + ly) * c.W + c.WX0 + lx;
            Color32 p = c.Px[i];
            if (p.a == 0) {
                return false;
            }
            return c.Strength[i] >= MixSolidStrength && PaleT(p, c.UR, c.UG, c.UB, out _) >= c.PureT;
        }

        /// <summary>
        /// 画素 li が A に入るか(直列で呼ぶ)。A = 素材そのものと、そこから「不透明・選択済み・縁でない画素」づたいに
        /// 着く画素。li から同じ条件の画素づたいに幅優先で訪ね、素材そのもの(か A と決まった画素)に隣り合えば、訪ねた
        /// 画素をみな A に、着かずに訪ね尽くせばみな「A でない」にする(どちらも印に残すので、同じ成分は 1 度しか訪ねない)。
        /// </summary>
        private static bool PaleInA(ref PaleCtx c, int li) {
            byte* flag = c.Flag;
            byte f = flag[li];
            if ((f & PaleAtt) != 0) {
                return true;
            }
            int ly0 = li / c.WW;
            int i0 = (c.WY0 + ly0) * c.W + c.WX0 + li - ly0 * c.WW;
            if ((f & PaleNotA) != 0 || c.Px[i0].a == 0) {
                return false;
            }
            if (PaleIsStart(ref c, li)) {
                flag[li] |= PaleAtt;
                return true;
            }
            if (!(c.Strength[i0] > RecolorMinStrength) || PaleIsEdge(ref c, li)) {
                return false;
            }
            int* q = c.Queue;
            int qh = 0, qt = 0;
            q[qt++] = li;
            flag[li] |= PaleNotA;
            bool hit = false;
            while (qh < qt && !hit) {
                int u = q[qh++];
                int ly = u / c.WW, lx = u - ly * c.WW;
                for (int dy = -1; dy <= 1 && !hit; dy++) {
                    int ny = ly + dy;
                    if (ny < 0 || ny >= c.WH) {
                        continue;
                    }
                    for (int dx = -1; dx <= 1; dx++) {
                        int nx = lx + dx;
                        if ((dx == 0 && dy == 0) || nx < 0 || nx >= c.WW) {
                            continue;
                        }
                        int lj = ny * c.WW + nx;
                        byte fj = flag[lj];
                        if ((fj & PaleAtt) != 0) {
                            hit = true;
                            break;
                        }
                        if ((fj & PaleNotA) != 0) {
                            continue;
                        }
                        // 選ばれていない画素は素材そのものでも A の通り道でもない(強さを先に見れば色を読まずに済む)。
                        int j = (c.WY0 + ny) * c.W + c.WX0 + nx;
                        if (!(c.Strength[j] > RecolorMinStrength) || c.Px[j].a == 0) {
                            continue;
                        }
                        if (PaleIsStart(ref c, lj)) {
                            hit = true;
                            break;
                        }
                        if (PaleIsEdge(ref c, lj)) {
                            continue;
                        }
                        flag[lj] |= PaleNotA;
                        q[qt++] = lj;
                    }
                }
            }
            if (hit) {
                for (int k = 0; k < qt; k++) {
                    int lj = q[k];
                    flag[lj] = (byte)((flag[lj] & ~PaleNotA) | PaleAtt);
                }
            }
            return hit;
        }

        /// <summary>縁の画素 li が「A の葉」か: 8 近傍に A に入っている縁でない画素がある(直列で呼ぶ)。</summary>
        private static bool PaleEdgeLeaf(ref PaleCtx c, int li) {
            int ly = li / c.WW, lx = li - ly * c.WW;
            for (int dy = -1; dy <= 1; dy++) {
                int ny = ly + dy;
                if (ny < 0 || ny >= c.WH) {
                    continue;
                }
                for (int dx = -1; dx <= 1; dx++) {
                    int nx = lx + dx;
                    if ((dx == 0 && dy == 0) || nx < 0 || nx >= c.WW) {
                        continue;
                    }
                    int lj = ny * c.WW + nx;
                    if (c.Px[(c.WY0 + ny) * c.W + c.WX0 + nx].a == 0 || PaleIsEdge(ref c, lj)) {
                        continue;
                    }
                    if (PaleIsStart(ref c, lj) || PaleInA(ref c, lj)) {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>W の中の 8 近傍(範囲の外は数えない)に、波が入れる画素(使える・種でない)があるか。</summary>
        private static bool PaleHasOpenNeighbor(byte* flag, int lx, int ly, int wW, int wH) {
            int ny1 = Mathf.Min(wH - 1, ly + 1), nx0 = Mathf.Max(0, lx - 1), nx1 = Mathf.Min(wW - 1, lx + 1);
            for (int ny = Mathf.Max(0, ly - 1); ny <= ny1; ny++) {
                byte* row = flag + ny * wW;
                for (int nx = nx0; nx <= nx1; nx++) {
                    if ((row[nx] & (PaleSeed | PaleOk)) == PaleOk) {
                        return true;   // 真ん中は種なので当たらない
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 解析の結果を混色帯の控えへ入れる。(1) 弱めた画素のうち混色帯が混色として書いたものは、並びの α を mixAlpha の値
        /// (κ' 倍した値)に合わせ、その画素の「素材そのもの」の印は外す。(2) 自分の色で塗る画素は、並びの項目を種類に依らず
        /// 全部外す(控えから被覆率を作り直すときに上書きし合わないため)。(3) 範囲を自分の色で塗る画素まで広げ、広げた分の被覆率を −1 で埋めてから、その画素の被覆率
        /// (MixSelfBase + 倍率)を書き、並びの後ろへつなぐ。pg.List は memo.Mix へ移す。
        /// </summary>
        private static void ApplyPaleGround(PaleGroundResult pg, StageMemo memo, float* mixAlpha, int w, ParallelOptions po) {
            if (pg.Bits == null) {
                return;
            }
            ulong* bits = pg.Bits;
            int wpr = (w + 63) >> 6;
            if (memo.Mix != null && memo.Mix.Count > 0) {
                MixPaint* mi = memo.Mix.Items;
                int mn = memo.Mix.Count, mk = 0;
                for (int k = 0; k < mn; k++) {
                    MixPaint e = mi[k];
                    int ex = e.Index % w, ey = e.Index / w;
                    bool taken = (bits[ey * wpr + (ex >> 6)] & (1UL << (ex & 63))) != 0;
                    if (taken) {
                        // 自分の色で塗ることになった画素(解析の時点で mixAlpha が −1 か MixAsMaterial 以上。pg.List に入る)は、
                        // 混色帯の並びの項目を種類に依らず全部外す(同じ画素の Local が残ると、合成が控えの色を書く)。
                        // 混色帯が混色として書いたままの画素(0 ≤ mixAlpha < MixAsMaterial)だけ、α を κ' 倍した値に合わせる。
                        float ma = mixAlpha[e.Index];
                        if (!(ma >= 0f && ma < MixAsMaterial) || e.Kind == MixPaintMaterial) {
                            continue;
                        }
                        if (e.Kind == MixPaintLocal || e.Kind == MixPaintZone) {
                            e.Alpha = ma;
                        }
                    }
                    mi[mk++] = e;
                }
                if (mk != mn) {
                    var filtered = new PaintList<MixPaint>(mk);
                    if (mk > 0) {
                        long bytes = (long)mk * sizeof(MixPaint);
                        Buffer.MemoryCopy(mi, filtered.Items, bytes, bytes);
                    }
                    memo.Mix.Release();
                    memo.Mix = filtered;
                }
            }
            if (pg.List == null || pg.List.Count == 0) {
                return;
            }
            int ox0 = memo.MixMinX, oy0 = memo.MixMinY, ox1 = memo.MixMaxX, oy1 = memo.MixMaxY;
            int nx0 = Mathf.Min(ox0, pg.MinX), ny0 = Mathf.Min(oy0, pg.MinY);
            int nx1 = Mathf.Max(ox1, pg.MaxX), ny1 = Mathf.Max(oy1, pg.MaxY);
            Parallel.For(ny0, ny1 + 1, po, y => {
                float* row = mixAlpha + (long)y * w;
                bool inRows = y >= oy0 && y <= oy1;
                for (int x = nx0; x <= nx1; x++) {
                    if (inRows && x >= ox0 && x <= ox1) {
                        x = ox1;
                        continue;
                    }
                    row[x] = -1f;
                }
            });
            MixPaint* pit = pg.List.Items;
            for (int k = 0; k < pg.List.Count; k++) {
                mixAlpha[pit[k].Index] = pit[k].Alpha;
            }
            memo.MixMinX = nx0; memo.MixMinY = ny0; memo.MixMaxX = nx1; memo.MixMaxY = ny1;
            memo.Mix = ConcatMixPaint(memo.Mix, pg.List);
            pg.List = null;
        }

        /// <summary>2 本の塗りの並びを 1 本にまとめる(a の後に b)。どちらも返す。</summary>
        private static PaintList<MixPaint> ConcatMixPaint(PaintList<MixPaint> a, PaintList<MixPaint> b) {
            int n = a.Count + b.Count;
            var list = new PaintList<MixPaint>(n);
            long ab = (long)a.Count * sizeof(MixPaint), bb = (long)b.Count * sizeof(MixPaint);
            if (a.Count > 0) {
                Buffer.MemoryCopy(a.Items, list.Items, ab, ab);
            }
            if (b.Count > 0) {
                Buffer.MemoryCopy(b.Items, list.Items + a.Count, bb, bb);
            }
            a.Release();
            b.Release();
            return list;
        }
    }
}
