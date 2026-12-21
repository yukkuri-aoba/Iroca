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

        // 弱めた結果がこれ以上(ほぼ元の塗り)なら触らない。
        private const float PaleTakeBelow = 0.98f;
        // 縁の画素の判定: 3×3 の a = t / t_F の幅がこれ以上。
        private const float PaleEdgeSpan = 0.6f;

        /// <summary>色み t が 8bit の 1 階調に満たない画素は、色みが有るとも無いとも言えない(κ の分母の下限)。</summary>
        private const float PaleTintFloor = 1f;
        // 波・候補を数えるタイルの一辺(計算の都合)。
        private const int PaleTile = 16;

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
        private const byte PaleTgt = 1, PaleEdge = 2, PaleAtt = 4, PaleSeed = 8, PaleOpaque = 16, PaleOk = 32;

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

            // W の画素ごとに 10 B(着いた種・待ち行列・歩数・印。A の探索は待ち行列を作業の並びに使い回す)。t・e は
            // 画素から都度求める。種の (t_B, e_B) は種の数だけ持つ(種を数える前は、まだ空いている seedOf・queue に仮置きする)。
            int* seedOf = null;   // 着いた種の番号(−1 = 未着)
            byte* dist = null;    // 種からの歩数
            byte* flag = null;    // PaleTgt・PaleEdge・PaleAtt・PaleSeed・PaleOpaque(不透明)・PaleOk(使える)
            int* queue = null;
            int* scratch = null;  // 波が着いた弱める候補の並び(A を調べるあいだだけ)
            int* tile = null;     // タイルごとの弱める候補の数
            int* tileAct = null;  // 候補のあるタイルから Rmax ぶん広げた所(1)
            int* rowSeeds = null; // 行ごとの種の数 → 行の頭の番号
            float* sT = null;     // 種の t_B(種の番号ごと)
            float* sE = null;     // 種の e_B
            int* rowQ = null;     // 行ごとの波に積む種の数 → 行の頭の位置
            try {
                flag = s_bytePool.Rent(wLen);
                tile = s_intPool.Rent(tLen);
                new Span<int>(tile, tLen).Clear();
                int nTgt = 0;
                // 1) 不透明・使える画素の印と、弱める候補。
                Parallel.For(0, wH, po, ly => {
                    int y = wy0 + ly;
                    int nRow = 0, nTile = 0;
                    for (int lx = 0; lx < wW; lx++) {
                        int x = wx0 + lx;
                        int i = y * w + x;
                        int li = ly * wW + lx;
                        Color32 c = px[i];
                        bool ok = c.a > 0 && (maskExcluded == null || !maskExcluded[i]) && (includedPx == null || !includedPx[i]);
                        // 縁の判定は不透明の画素ぜんぶで見る。
                        flag[li] = (byte)((c.a > 0 ? PaleOpaque : 0) | (ok ? PaleOk : 0));
                        if (ok) {
                            // 選ばれているかを先に見る(選ばれていない画素が大半なので、t を求めずに済ませる)。
                            float s = strength[i];
                            bool inR4 = x >= r4x0 && x <= r4x1 && y >= r4y0 && y <= r4y1;
                            float ma = inR4 ? mixAlpha[i] : -1f;
                            bool asMat = ma >= MixAsMaterial;
                            // 合成の段が塗らない弱さ(RecolorMinStrength 以下)は選ばれていないのと同じ。
                            if ((s > RecolorMinStrength && ma < MixAsMaterial) || asMat) {
                                float t = PaleT(c, uR, uG, uB, out float m);
                                // 素材より明るい画素だけ。t ≤ 0 も候補に入れる(割合の式が t について連続なので、
                                // 地とみなされて元の色のまま残る)。
                                if (m > fM && t < MixAlphaPure * tF) {
                                    flag[li] |= PaleTgt;
                                    nTile++;
                                    nRow++;
                                }
                            }
                        }
                        // タイルの数は、同じタイルの画素をまとめて 1 回で足す(画素ごとの原子的な加算は取り合いが重い)。
                        if ((lx % PaleTile) == PaleTile - 1 || lx == wW - 1) {
                            if (nTile > 0) {
                                Interlocked.Add(ref tile[(ly / PaleTile) * tW + lx / PaleTile], nTile);
                                nTile = 0;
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
                // 2) 候補のあるタイルから Rmax のタイルぶん広げた所だけで種と波を扱う。
                tileAct = s_intPool.Rent(tLen);
                int td = (rmax + 1 + PaleTile - 1) / PaleTile;
                Parallel.For(0, tH, po, ty => {
                    for (int tx = 0; tx < tW; tx++) {
                        int f = 0;
                        for (int yy = Mathf.Max(0, ty - td); yy <= Mathf.Min(tH - 1, ty + td) && f == 0; yy++) {
                            for (int xx = Mathf.Max(0, tx - td); xx <= Mathf.Min(tW - 1, tx + td); xx++) {
                                if (tile[yy * tW + xx] > 0) {
                                    f = 1;
                                    break;
                                }
                            }
                        }
                        tileAct[ty * tW + tx] = f;
                    }
                });
                // 3) 種の印を付けて行ごとに数える(種が無ければ縁と A を求めずに抜ける)。種の (t_B, e_B) は、まだ使っていない
                //    seedOf・queue の領域(画素ごとの 4 B)へ float のまま書いておき、4) で種の番号の配列へ写す(求め直さない)。
                queue = s_intPool.Rent(wLen);
                seedOf = s_intPool.Rent(wLen);
                float* seedTb = (float*)seedOf, seedEb = (float*)queue;
                rowSeeds = s_intPool.Rent(wH);
                Parallel.For(0, wH, po, ly => {
                    int n = 0;
                    for (int lx = 0; lx < wW; lx++) {
                        int li = ly * wW + lx;
                        if (SeedGround(px, strength, mixAlpha, flag, tileAct, li, lx, ly, wx0, wy0, wx1, wy1, wW, tW,
                            r4x0, r4y0, r4x1, r4y1, w, h, seedMin, uR, uG, uB, rho, orientFree, out float st, out float se)) {
                            flag[li] |= PaleSeed;
                            seedTb[li] = st;
                            seedEb[li] = se;
                            n++;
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
                var ctx = new PaleCtx {
                    Px = px, Strength = strength, Flag = flag, W = w, WW = wW, WH = wH, WX0 = wx0, WY0 = wy0,
                    UR = uR, UG = uG, UB = uB, EdgeTh = edgeTh, PureT = MixAlphaPure * tF, Rho = rho,
                };
                // 4) 種に番地の順の番号を振り、(t_B, e_B) を写す。8 近傍がみな種の種は誰にも着かないので波に積まない
                //    (着く先と順は変わらない)。積む数を行ごとに数え、番地の順に積む。
                dist = s_bytePool.Rent(wLen);
                sT = s_floatPool.Rent(nSeed);
                sE = s_floatPool.Rent(nSeed);
                rowQ = s_intPool.Rent(wH);
                Parallel.For(0, wH, po, ly => {
                    int id = rowSeeds[ly];
                    int nq = 0;
                    for (int lx = 0; lx < wW; lx++) {
                        int li = ly * wW + lx;
                        dist[li] = 0;
                        if ((flag[li] & PaleSeed) == 0) {
                            seedOf[li] = -1;
                            continue;
                        }
                        sT[id] = seedTb[li];
                        sE[id] = seedEb[li];
                        seedOf[li] = id++;
                        if (!AllNeighbors(flag, li, wW, wH, PaleSeed)) {
                            dist[li] = 1;   // 波に積む種の印(積むときに 0 へ戻す)
                            nq++;
                        }
                    }
                    rowQ[ly] = nq;
                });
                int qt = 0;
                for (int ly = 0; ly < wH; ly++) {
                    int n = rowQ[ly];
                    rowQ[ly] = qt;
                    qt += n;
                }
                Parallel.For(0, wH, po, ly => {
                    if (rowSeeds[ly] == (ly + 1 < wH ? rowSeeds[ly + 1] : nSeed)) {
                        return;   // この行に種が無い
                    }
                    int k = rowQ[ly];
                    for (int lx = 0; lx < wW; lx++) {
                        int li = ly * wW + lx;
                        if (dist[li] == 1) {
                            dist[li] = 0;
                            queue[k++] = li;
                        }
                    }
                });
                // 5) 波(複数始点の幅優先)。地は強い縁を越えない範囲でだけ同じとみなす: 種でない縁の画素へは入るが、
                //    そこから先へは進まない。種は番地の順に積むので、同じ歩数の取り合いは決まった順で解ける。
                //    歩数ごとに並列で回す(順に依らない作りにして、直列の先入れ先出しの待ち行列と同じ結果を得る):
                //    (a) 並び(先に積んだ順)の各画素 i が、進めるなら(縁・白さの幅で止まらず、近傍が未着・使える・白さが
                //    種の e_B の 1−MixAlphaPure 倍以上)近傍へ名乗りを上げ、近傍ごとに一番小さい i を残す。直列では
                //    先に積んだ画素から順に近傍を取るので、取るのは名乗りを上げた中で一番小さい i のもの。
                //    (b) 取った近傍を、i の順・近傍の順(dy・dx の昇順)で次の歩数の並びの後ろへ積む(直列と同じ並び)。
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
                            Action<int> claimPass = ch => {
                                int i1 = Mathf.Min(lb, la + (ch + 1) * chunkLen);
                                for (int i = la + ch * chunkLen; i < i1; i++) {
                                    int li = queue[i];
                                    int sd = seedOf[li];
                                    if (ll > 0 && PaleWaveStops(ref ctx, li, sE[sd])) {
                                        continue;
                                    }
                                    float passE = passK * sE[sd];
                                    int ly = li / wW, lx = li - ly * wW;
                                    for (int dy = -1; dy <= 1; dy++) {
                                        int ny = ly + dy;
                                        if (ny < 0 || ny >= wH) {
                                            continue;
                                        }
                                        for (int dx = -1; dx <= 1; dx++) {
                                            int nx = lx + dx;
                                            if ((dx == 0 && dy == 0) || nx < 0 || nx >= wW) {
                                                continue;
                                            }
                                            int lj = ny * wW + nx;
                                            if (seedOf[lj] >= 0 || tileAct[(ny / PaleTile) * tW + nx / PaleTile] == 0) {
                                                continue;
                                            }
                                            if ((flag[lj] & PaleOk) == 0) {
                                                continue;
                                            }
                                            float te = PaleT(px[(wy0 + ny) * w + wx0 + nx], uR, uG, uB, out float me);
                                            if (me - rho * te < passE) {
                                                continue;
                                            }
                                            // 名乗りは seedOf の負の値で持つ(−1 = 未着・名乗りなし、−2 − i = 並びの i が名乗り)。
                                            // 小さい i ほど値が大きいので、値が大きくなる方へだけ書き換える。
                                            // 向きに依らない版(orientFree)は、同じ歩数で複数の種が着くとき、並びの先の画素(= 走査の順で先の
                                            // 画素。上下を反転すると変わる)ではなく、種の値(e_B・t_B の小さい方)で勝者を決める。
                                            int enc = -2 - i;
                                            int* pc = seedOf + lj;
                                            int cur = *pc;
                                            while (cur == -1 || (orientFree ? WaveClaimBeats(seedOf, queue, sE, sT, i, -2 - cur) : enc > cur)) {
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
                                int i1 = Mathf.Min(lb, la + (ch + 1) * chunkLen);
                                int n = 0;
                                for (int i = la + ch * chunkLen; i < i1; i++) {
                                    int li = queue[i];
                                    int ly = li / wW, lx = li - ly * wW;
                                    for (int dy = -1; dy <= 1; dy++) {
                                        int ny = ly + dy;
                                        if (ny < 0 || ny >= wH) {
                                            continue;
                                        }
                                        for (int dx = -1; dx <= 1; dx++) {
                                            int nx = lx + dx;
                                            if (nx < 0 || nx >= wW) {
                                                continue;
                                            }
                                            if (seedOf[ny * wW + nx] == -2 - i) {
                                                n++;
                                            }
                                        }
                                    }
                                }
                                chCnt[ch] = n;
                            };
                            if (nCh == 1) {
                                claimPass(0);
                                countPass(0);
                            } else {
                                Parallel.For(0, nCh, po, claimPass);
                                Parallel.For(0, nCh, po, countPass);
                            }
                            int next = lb;
                            for (int ch = 0; ch < nCh; ch++) {
                                int n = chCnt[ch];
                                chCnt[ch] = next;
                                next += n;
                            }
                            Action<int> pushPass = ch => {
                                int i1 = Mathf.Min(lb, la + (ch + 1) * chunkLen);
                                int pos = chCnt[ch];
                                for (int i = la + ch * chunkLen; i < i1; i++) {
                                    int li = queue[i];
                                    int sd = seedOf[li];
                                    int ly = li / wW, lx = li - ly * wW;
                                    for (int dy = -1; dy <= 1; dy++) {
                                        int ny = ly + dy;
                                        if (ny < 0 || ny >= wH) {
                                            continue;
                                        }
                                        for (int dx = -1; dx <= 1; dx++) {
                                            int nx = lx + dx;
                                            if (nx < 0 || nx >= wW) {
                                                continue;
                                            }
                                            int lj = ny * wW + nx;
                                            if (seedOf[lj] == -2 - i) {
                                                seedOf[lj] = sd;
                                                dist[lj] = (byte)(ll + 1);
                                                queue[pos++] = lj;
                                            }
                                        }
                                    }
                                }
                            };
                            if (nCh == 1) {
                                pushPass(0);
                            } else {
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
                int nReach = 0;
                for (int k = 0; k < qt; k++) {
                    if ((flag[queue[k]] & PaleTgt) != 0) {
                        nReach++;
                    }
                }
                if (nReach > 0) {
                    scratch = s_intPool.Rent(nReach);
                    int n = 0;
                    for (int k = 0; k < qt; k++) {
                        int li = queue[k];
                        if ((flag[li] & PaleTgt) != 0) {
                            scratch[n++] = li;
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
                }
                s_intPool.Return(queue);
                queue = null;
                // 7) 弱める。
                int bitBytes = h * wpr * sizeof(ulong);
                res.Bits = (ulong*)s_bytePool.Rent(bitBytes);
                new Span<byte>(res.Bits, bitBytes).Clear();
                ulong* bits = res.Bits;
                object bboxLock = new object();
                using (var builder = new PaintListBuilder<MixPaint>()) {
                    Parallel.For(0, wH, po, builder.NewChunk, (ly, _, chunk) => {
                        int y = wy0 + ly;
                        int rMinX = int.MaxValue, rMaxX = -1;
                        for (int lx = 0; lx < wW; lx++) {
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
                if (tile != null) {
                    s_intPool.Return(tile);
                }
                if (tileAct != null) {
                    s_intPool.Return(tileAct);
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

        /// <summary>
        /// 画素 li が種(地)かを決め、種なら 3×3 の平均の (t_B, e_B) を返す。種 = 候補の近くのタイルにあり、使える・選ばれて
        /// いない・混色帯が塗っていない・明るい(m ≥ seedMin)・3×3 が全部選ばれていない・e_B &gt; 0。
        /// </summary>
        private static bool SeedGround(Color32* px, float* strength, float* mixAlpha, byte* flag, int* tileAct,
            int li, int lx, int ly, int wx0, int wy0, int wx1, int wy1, int wW, int tW,
            int r4x0, int r4y0, int r4x1, int r4y1, int w, int h, float seedMin, float uR, float uG, float uB, float rho,
            bool orientFree, out float tB, out float eB) {
            tB = 0f;
            eB = 0f;
            if (tileAct[(ly / PaleTile) * tW + lx / PaleTile] == 0 || (flag[li] & PaleOk) == 0) {
                return false;
            }
            int x = wx0 + lx, y = wy0 + ly;
            int i = y * w + x;
            if (strength[i] > 0f) {
                return false;
            }
            bool inR4 = x >= r4x0 && x <= r4x1 && y >= r4y0 && y <= r4y1;
            if (inR4 && mixAlpha[i] > 0f) {
                return false;   // 混色帯が塗った画素は「塗られていない面」でない
            }
            Color32 c = px[i];
            if ((c.r + c.g + c.b) * (1f / 3f) < seedMin) {
                return false;
            }
            float st = 0f, se = 0f;
            // 向きに依らない版は、3×3 の和を倍精度で足す(9 個の float の和は倍精度でちょうど表せるので、足す順
            // (上下を反転すると変わる)で丸めが変わらない)。
            double dst = 0.0, dse = 0.0;
            int n = 0;
            for (int dy = -1; dy <= 1; dy++) {
                int ny = y + dy;
                if (ny < 0 || ny >= h) {
                    continue;
                }
                for (int dx = -1; dx <= 1; dx++) {
                    int nx = x + dx;
                    if (nx < 0 || nx >= w) {
                        continue;
                    }
                    if (strength[ny * w + nx] > 0f) {
                        return false;
                    }
                    if (nx >= wx0 && nx <= wx1 && ny >= wy0 && ny <= wy1) {
                        int lj = (ny - wy0) * wW + (nx - wx0);
                        if ((flag[lj] & PaleOk) != 0) {
                            float t = PaleT(px[ny * w + nx], uR, uG, uB, out float m);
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
                }
            }
            if (n == 0) {
                return false;
            }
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

        /// <summary>A の探索と縁の判定が読む範囲と画素(解析の中だけで使う)。</summary>
        private struct PaleCtx {
            public Color32* Px;
            public float* Strength;
            public byte* Flag;
            public int* Queue;
            public int W, WW, WH, WX0, WY0;
            public float UR, UG, UB, EdgeTh, PureT, Rho;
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
                    if ((c.Flag[ny * c.WW + nx] & PaleOpaque) == 0) {
                        continue;
                    }
                    float t = PaleT(c.Px[(c.WY0 + ny) * c.W + c.WX0 + nx], c.UR, c.UG, c.UB, out _);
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
                    if ((c.Flag[ny * c.WW + nx] & PaleOpaque) == 0) {
                        continue;
                    }
                    float t = PaleT(c.Px[(c.WY0 + ny) * c.W + c.WX0 + nx], c.UR, c.UG, c.UB, out float m);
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
            if ((c.Flag[li] & PaleOpaque) == 0) {
                return false;
            }
            int ly = li / c.WW, lx = li - ly * c.WW;
            int i = (c.WY0 + ly) * c.W + c.WX0 + lx;
            return c.Strength[i] >= MixSolidStrength && PaleT(c.Px[i], c.UR, c.UG, c.UB, out _) >= c.PureT;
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
            if ((f & PaleNotA) != 0 || (f & PaleOpaque) == 0) {
                return false;
            }
            if (PaleIsStart(ref c, li)) {
                flag[li] |= PaleAtt;
                return true;
            }
            int ly0 = li / c.WW;
            if (!(c.Strength[(c.WY0 + ly0) * c.W + c.WX0 + li - ly0 * c.WW] > RecolorMinStrength) || PaleIsEdge(ref c, li)) {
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
                        if ((fj & PaleNotA) != 0 || (fj & PaleOpaque) == 0) {
                            continue;
                        }
                        if (PaleIsStart(ref c, lj)) {
                            hit = true;
                            break;
                        }
                        if (!(c.Strength[(c.WY0 + ny) * c.W + c.WX0 + nx] > RecolorMinStrength) || PaleIsEdge(ref c, lj)) {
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
                    if ((c.Flag[lj] & PaleOpaque) == 0 || PaleIsEdge(ref c, lj)) {
                        continue;
                    }
                    if (PaleIsStart(ref c, lj) || PaleInA(ref c, lj)) {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>W の中の 8 近傍(範囲の外は数えない)がみな印 bit を持つか。</summary>
        private static bool AllNeighbors(byte* flag, int li, int wW, int wH, byte bit) {
            int ly = li / wW, lx = li - ly * wW;
            for (int dy = -1; dy <= 1; dy++) {
                int ny = ly + dy;
                if (ny < 0 || ny >= wH) {
                    continue;
                }
                for (int dx = -1; dx <= 1; dx++) {
                    int nx = lx + dx;
                    if ((dx == 0 && dy == 0) || nx < 0 || nx >= wW) {
                        continue;
                    }
                    if ((flag[ny * wW + nx] & bit) == 0) {
                        return false;
                    }
                }
            }
            return true;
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
