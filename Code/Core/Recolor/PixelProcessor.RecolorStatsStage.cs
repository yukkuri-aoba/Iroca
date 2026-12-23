// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 再着色の段の 3 つ目「再着色の統計」(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore から中身を書き換えずに
        /// 切り出した)。ハイライト合成の実効サンプル・OkLab のゾーン定数・地色アンカー・無彩パスの領域 L を求め、
        /// ゾーン不変の再着色パラメータ(<see cref="ZoneState.Params"/>)と領域 L(<see cref="ZoneState.RegLmid"/>・
        /// 成分ごとの地図)を書く。途中で含めるマスクを強度へ足す(<see cref="ApplyInclude"/>。統計と成分の地図の後で、
        /// 足した画素の地図の値はその後に書き足す)。
        /// 地図はゾーンの作業配列(<see cref="ZoneBuffers"/>)の持ち物。
        /// 塗り先に依らない統計(基準色・彩度の分位・領域 L)は <see cref="Analyze"/> が段の控え(<see cref="StageMemo"/>)へ求め、
        /// <see cref="Run"/> がそれを読む(0.5.0 の E1。控えがそろっていれば Analyze は回らない)。
        /// </summary>
        private static class RecolorStatsStage {
            // 元の解像度の強さを平均で縮めた画素を、成分の地図で「選ばれた画素」と数える下限(半分以上が選ばれている)。
            // 確定と同じ MatchStrengthFloor(0.05)では、細い境を挟んだ別々の部品が境の画素でつながって 1 つの成分になり、
            // 明るい方の部品の明るさが基準になって、無彩の面全体が確定より暗く塗られた。
            private const float DownsampledMemberMin = 0.5f;

            /// <summary>
            /// 塗り先に依らない統計(<see cref="StatsAnalysis"/>)を求めて控えに書く。読むのは含める前の強さ(無彩の固めと
            /// デコンタミの後)・占有率・原本だけ(操作中の縮小した画像では、原本の代わりに <see cref="RunContext.StatsPixels"/>)。
            /// </summary>
            internal static void Analyze(RunContext run, ZoneState z) {
                int w = run.W;
                // 操作中(縮小した画像)は、平均していない色で数える(PointSampleInto)。色の表は平均した色のものなので使わない。
                Color32* originalPixels = run.StatsPixels != null ? run.StatsPixels : run.Original;
                var cancellationToken = run.Ct;
                var palette = run.StatsPixels != null ? null : run.Palette;
                var _sub = run.Sub;
                var zone = z.Zone;
                float* strength = z.Strength;
                int ppMinX = z.Box.MinX, ppMinY = z.Box.MinY, ppMaxX = z.Box.MaxX, ppMaxY = z.Box.MaxY;
                OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b,
                    out float zSL, out float zSa, out float zSb);
                bool zOkGray = Mathf.Sqrt(zSa * zSa + zSb * zSb) <= 1e-4f;
                var st = new StatsAnalysis { RegLmid = 0.5f };
                // 新しい選択では、境の帯の升の画素(混色の画素を除く)で 0 < 強さ < 1 のものを統計に入れない(選んだ領域だけで決める)。
                BandPixels statsMix = MaterialBandOf(run, z);
                // 基準色の推定と彩度の分位は同じコア画素を数えるので、色の表があれば 1 回だけ数える
                // (AnchorCoreCounts。出力は変わらない。個数の配列はここの終わりで返す)。
                using (var anchorCounts = zone.autoRecolorAnchor && !zOkGray
                    ? AnchorCoreCounts.Count(originalPixels, strength, w, ppMinX, ppMinY, ppMaxX, ppMaxY,
                        run.Buf.Claimed, cancellationToken, palette, statsMix)
                    : null) {
                    if (zone.autoRecolorAnchor && !zOkGray &&
                        TryComputeRecolorAnchor(originalPixels, strength, w,
                            ppMinX, ppMinY, ppMaxX, ppMaxY, out float anchorL, out float anchorC,
                            zSL, zSa, zSb,
                            run.Buf.Claimed, cancellationToken, palette, anchorCounts, statsMix)) {
                        st.Anchored = true;
                        st.AnchorL = anchorL;
                        st.AnchorC = anchorC;
                        ComputeCoreChromaMedianAndPercentile(originalPixels, strength, w,
                            ppMinX, ppMinY, ppMaxX, ppMaxY, run.Buf.Claimed, cancellationToken, palette,
                            AchromaDeepChromaPercentile, out st.CoreMedianC, out st.DeepC, anchorCounts, statsMix);
                    }
                }
                _sub.Mark(SpAnchor);
                // 無彩パスの領域 L 中央値(無彩の重みが効くときだけ)。
                if (z.AchromaWeight > AchromaWeightActiveMin) {
                    st.HasRegL = TryComputeRegionLRange(originalPixels, strength, w,
                        ppMinX, ppMinY, ppMaxX, ppMaxY,
                        out st.RegLmid, cancellationToken, palette, statsMix);
                    _sub.Mark(SpRegionLRange);
                }
                z.Memo.Stats = st;
            }

            internal static void Run(RunContext run, ZoneState z) {
                // ProcessPixelsArrayCore と同じ名前のローカルへ展開する(切り出した本体をそのまま読めるように)。
                int w = run.W, h = run.H;
                Color32* originalPixels = run.Original;
                var cancellationToken = run.Ct;
                var palette = run.Palette;
                var hsv = run.Hsv;
                var _phaseTicks = run.PhaseTicks;
                var _sub = run.Sub;
                long _tp = run.Tp;
                var zone = z.Zone;
                var zb = z.Buffers;
                float sampS = z.SampS;
                bool* includedPx = z.IncludedPx;
                float* strength = z.Strength;
                int ppMinX = z.Box.MinX, ppMinY = z.Box.MinY, ppMaxX = z.Box.MaxX, ppMaxY = z.Box.MaxY;
                float zAchromaWeight = z.AchromaWeight;

                // 4. 強度でブレンドした再色付けを適用
                // (サンプルの S/V は sampS/sampV としてゾーン先頭で算出済み)
                // ハイライト白方向射影(wash)・OkLab リカラーに必要な sample / target RGB を事前取得
                float zSR = zone.sampleColor.r;
                float zSG = zone.sampleColor.g;
                float zSB = zone.sampleColor.b;
                float zTR = zone.targetColor.r;
                float zTG = zone.targetColor.g;
                float zTB = zone.targetColor.b;
                float zValueBlend = zone.valueBlend;
                float zOutputSat = zone.outputSaturation;
                bool zApplyWash = zone.applyHighlightWash;

                // 俯瞰スポイト補正: ハイライト合成(wash)に使う実効サンプル。テクスチャの地色
                // (同色相・低V)を自動導出し、明るい所をスポイトしても wash がドーム全体に効く
                // ようにする。autoHighlightSample=false / 低彩度 / 地色不足のときは sample のまま。
                float zWR, zWG, zWB, zWV;
                Color zWash = HighlightSampleCorrector.ComputeWashSample(
                    originalPixels, hsv, w, h, zone);
                zWR = zWash.r; zWG = zWash.g; zWB = zWash.b;
                Color.RGBToHSV(zWash, out _, out _, out zWV);

                _sub.Mark(SpWashSample);
                // OkLab 明度保持リカラーのゾーン定数を事前計算 (per-pixel コスト削減)。
                // sample/target を OkLab に変換。彩度(a,b)は「大きさを |chroma|/sC で正規化し、
                // 向きは target 色相(zTa,zTb)に均一化」する。旧版は source の色相を回転保持していたが、
                // 単色ロゴなどでは AA 縁の混色が元と違う色相へ転写され、輪郭だけが別色に転ぶ色相ノイズを
                // 生んだ。向きを target に揃えることで L(リング除去)を保ったまま色相を均一化する。outputSaturation は
                // 大きさスケールに畳み込む。sample が無彩(zSC≈0)なら target chroma を一律付与する。
                OkLab.RgbToOklab(zSR, zSG, zSB, out float zSL, out float zSa, out float zSb);
                OkLab.RgbToOklab(zTR, zTG, zTB, out float zTL, out float zTa, out float zTb);
                float zSC = Mathf.Sqrt(zSa * zSa + zSb * zSb);
                float zOsat = zOutputSat < 0.999f ? zOutputSat : 1f;
                bool zOkGray = zSC <= 1e-4f;
                // サンプル自動補正: アンカー (zSL, zSC) をスポイト画素からマッチ領域の代表色
                // (サンプルと同じ素材のうち、平らで広い面ほど重く数えた明るい側 8 割の位置の色)へ置換する。スポイトを陰影のどの明るさで取ってもパーツの地色が
                // target 色に一致する。マッチング(strength)・wash・デコンタミはスポイト色の
                // まま＝再着色範囲は不変。フォールバック時(false)は従来挙動。
                float zEffShadowDesat = zone.shadowDesaturation;
                float zGateC = zSC;  // 明度の彩度ゲートの基準(倍率の基準を上げても動かさない。下の RecolorParams の okGateC)
                // 基準色の推定と彩度の分位は塗り先に依らないので、Analyze が段の控えへ求めてある。
                var stats = z.Memo.Stats;
                bool zAnchored = false;
                float zClickL = zSL;    // クリックした画素の明度(下の「塗り先に合わせる所」)
                float zSC0Click = zSC;  // クリックした画素の彩度(下の zChromaSampleW と「塗り先に合わせる所」)
                float zDeepC = 0f;      // 素材の濃い側の彩度(下の zChromaSampleW)
                if (stats.Anchored) {
                    float zSC0 = zSC;
                    zAnchored = true;
                    float anchorL = stats.AnchorL, anchorC = stats.AnchorC, coreMedianC = stats.CoreMedianC;
                    zDeepC = stats.DeepC;
                    zSL = anchorL;
                    zGateC = anchorC;
                    // 彩度の倍率の基準は、塗る範囲の彩度の中央値より下げない。白へ抜ける布で少数の淡い面が基準に選ばれると、
                    // その彩度を塗り先まで上げる倍率が布全体に掛かり、元の淡い所まで色が乗って濃淡の比が崩れる。淡い面が
                    // 大半を占める素材(明るい髪など)では中央値が基準以下なので、これまでどおり面が塗り先の彩度に届く。
                    // クリックの位置では決めない(濃い筋をクリックした髪が地味になり、結果がクリックに左右される)。
                    zSC = Mathf.Max(anchorC, coreMedianC);
                    // 暗部脱彩の領域相対化(アンカー採用時のみ): 絶対 V 閾値のままだと暗い
                    // パーツは全体が閾値未満になり一律最大50%脱彩される(=入力明度で出力彩度
                    // が変わる)。閾値に地色アンカーの V(地色の代表明度)を乗じ「パーツ内の
                    // 相対的な暗部」だけを脱彩する。アンカー非採用時は従来の絶対閾値で完全互換。
                    if (zEffShadowDesat > 0f) {
                        OkLab.OklabToRgb(zSL,
                            zSa / Mathf.Max(zSC0, 1e-9f) * zGateC,
                            zSb / Mathf.Max(zSC0, 1e-9f) * zGateC,
                            out float aRr, out float aGg, out float aBb);
                        Color.RGBToHSV(new Color(aRr, aGg, aBb), out _, out _, out float repV);
                        zEffShadowDesat *= repV;
                    }
                }
                // 彩度を塗り先へ一律にする重み。この重みは、彩度の倍率の分母が小さいと揺れが増幅される(oC/sC)のを止めるための
                // もの。基準色の自動補正を採ったら、クリックした画素の彩度と素材の代表の彩度(分母 zSC)の大きい方で決め、さらに
                // 素材の濃い側の彩度 zDeepC で上限を掛ける(AchromaDeepChromaPercentile のコメント)。白へ抜ける色の布は淡い所を
                // クリックしても濃い側に色があるので重みが 0 になり、濃淡がクリックの場所に依らない(旧: クリックした画素の彩度
                // だけで決め、淡い所をクリックすると濃淡が一律に寄った)。濃い側まで淡い白っぽい布と、濃い側が別の色の所
                // (AchromaDeepSameMaterialRatio)の布は上限を掛けない。
                // 無彩パスの明度の重みのサンプル側は、クリックした画素の彩度のまま(下げると 2 区間の明度リマップが効き、
                // 白っぽい布の明部の布目が広がって元に無い線が増えた)。採らなければ従来どおり。
                // クリックが代表の色より暗く、しかも彩度も低い(影の側)ときも従来どおり。白へ抜ける布では暗い所ほど彩度が
                // 高いので、この側のクリックは起きない。灰色の部品をクリックして範囲に明るいクリーム色が入ると、灰色が
                // クリーム色の影の線に乗り、代表の彩度で重みが下がって、クリックした灰色が塗り先に届かなくなった。
                bool zShadowClick = zClickL < zSL && zSC0Click < zGateC;
                float zChromaSampleW = ComputeAchromaSampleWeight(zone.sampleColor);
                if (zAnchored && !zShadowClick) {
                    float deepCap = Mathf.Clamp01((AchromaSampleC - zDeepC) / (AchromaSampleC * (1f - AchromaDeepChromaFloorFrac)));
                    // 濃い側が代表の彩度の AchromaDeepSameMaterialRatio 倍を超えるなら、濃い側は同じ素材の濃い所でなく範囲に
                    // 入った別の色の所(白い布の色の飾りなど)。上限を弱め、その倍の比で外す(外さないと白い布の重みが 0 になり、
                    // 小さな揺れが増幅されて元に無い線が増えた)。
                    float otherMaterial = Mathf.Clamp01(
                        (zDeepC / Mathf.Max(zSC, 1e-4f) - AchromaDeepSameMaterialRatio) / AchromaDeepSameMaterialRatio);
                    deepCap = deepCap + (1f - deepCap) * otherMaterial;
                    zChromaSampleW = Mathf.Min(ComputeAchromaSampleWeight(Mathf.Max(zSC0Click, zSC)), deepCap);
                }
                float zOkMagScale = 0f, zOkGa = 0f, zOkGb = 0f;
                if (zOkGray) {
                    zOkGa = zTa * zOsat;
                    zOkGb = zTb * zOsat;
                } else {
                    // na = |chroma| * (osat/sC) * zTa, nb = 同 zTb。oC=sC(sample) で (zTa,zTb)=target に一致。
                    zOkMagScale = zOsat / zSC;
                }
                // 彩度の写し方(PixelProcessor.Recolor.cs の「彩度の写し方」参照)。塗り先が元より鮮やか(osat·tC > sC)なときだけ、
                // 彩度を陰影・混色で予想できる分と残りに分けて写す。ゾーン不変なのでここで 1 回だけ決める。サンプルが無彩
                // (okGray)・塗り先が無彩(tC≈0)なら全体の比例のまま。
                bool zOkSplitChroma = false;
                float zOkInvTC = 0f;
                if (!zOkGray) {
                    float zTC = Mathf.Sqrt(zTa * zTa + zTb * zTb);
                    if (zTC > 1e-4f && zTC * zOsat > zSC) {
                        zOkSplitChroma = true;
                        zOkInvTC = 1f / zTC;
                    }
                }

                // 残りの揺れの頭打ち(ResidualSoftLimitFrac)と、クリックした色を塗り先に合わせる倍率(AnchorIntentQLo、
                // PixelProcessor.Recolor.cs のコメント参照)。どちらも基準色の自動補正を採ったときだけ(採らなければクリックした
                // 色がそのまま倍率の基準なので要らない)。
                float zResidRho = 0f;
                float zClickGain = 1f;
                if (zAnchored && !zOkGray) {
                    if (zOkSplitChroma) {
                        // 幅は無彩の境 AchromaSampleC より狭くしない(白に近い素材では素材の彩度の 2 倍が布目の揺れより
                        // 小さく、揺れまで抑えて塗り先の色そのものの画素が増え、プレビューと確定の差も出た)。
                        zResidRho = Mathf.Max(ResidualSoftLimitFrac * zSC, AchromaSampleC);
                    }
                    // クリックした色の彩度を、アンカーの素材をクリックの明るさまで黒(暗い側)・白(明るい側)と混ぜたときの
                    // 彩度と比べる。
                    float predC = zClickL <= zSL
                        ? zGateC * zClickL / Mathf.Max(zSL, 1e-4f)
                        : zGateC * (1f - zClickL) / Mathf.Max(1f - zSL, 1e-4f);
                    float q = zSC0Click / Mathf.Max(predC, 1e-4f);
                    float intent = Mathf.Clamp01((AnchorIntentQHi - q) / (AnchorIntentQHi - AnchorIntentQLo));
                    if (intent > 0f) {
                        // クリックした画素の写し先の彩度(RecolorPixel の mag と同じ式。倍率を掛ける前)
                        float clickMag;
                        if (zOkSplitChroma) {
                            float cHatC = zClickL <= zSL
                                ? zSC * zClickL / Mathf.Max(zSL, 1e-4f)
                                : zSC * (1f - zClickL) / Mathf.Max(1f - zSL, 1e-4f);
                            clickMag = Mathf.Max(0f, cHatC * zOkMagScale + SoftResidual(zSC0Click - cHatC, zResidRho) * zOkInvTC);
                        } else {
                            clickMag = zSC0Click * zOkMagScale;
                        }
                        if (zChromaSampleW > AchromaWeightActiveMin) {
                            clickMag = clickMag * (1f - zChromaSampleW) + zOsat * zChromaSampleW;
                        }
                        float xClick = clickMag / Mathf.Max(zOsat, 1e-4f);
                        if (xClick > 1e-4f && xClick < 1f) {
                            zClickGain = Mathf.Pow(1f / xClick, intent);
                        }
                    }
                }

                // 無彩パスの領域 L 中央値(Analyze が段の控えへ求めてある)。
                float zRegLmid = stats.RegLmid;
                bool zHasRegL = stats.HasRegL;
                // 形維持リマップの center 基準(中央値)を連結成分ごとに局所化する per-pixel マップ。
                // ゆるいマスクで明るい背景を巻き込んでも、各成分が自分の地色基準で再着色されるので、
                // 背景よりわずかに暗いだけの明るい対象がベタ黒へ潰れない。null のときは
                // zRegLmid(全体中央値)へフォールバック。
                float* zRegMidMap = null;
                float* zRegUpMap = null;
                // 成分の地図は帯の前の(硬い)選択で作る: 帯の升の画素は、強さに依らず領域が選ばれていれば 1・いなければ 0(強さ 0 = 除外・範囲外は 0 のまま)。
                // 強さの写しは作業配列のプールから借りる(ゾーンの強さと同じ持ち方。この段の終わりで返す)。強さは Scan の外で 0 なので、書き換えるのは Scan の中だけ。
                // 元の解像度の選択を縮めた強さ(操作中)は、選んだ領域の外側の画素にも小さな値を持つので、床を過半に上げる(DownsampledMemberMin)。
                float mapThr = zb.BandFromFull ? DownsampledMemberMin : ColorZone.MatchStrengthFloor;
                float* mapStrength = strength;
                float* mapCopy = null;
                // 新しい選択は縁の混色(隣の色との中間)まで塗るので、成分の地色の基準は芯の画素だけで数える(細い部品の基準が
                // 縁の明るさへ寄り、芯が部品ごとに違う明るさで塗られる)。硬い地図ではなく、選択の強さそのものを読む。
                float* coreStrength = z.MaterialSelected ? strength : null;
                BandPixels bm = default;
                // 地図は塗り先に依らない(読むのは原本・含める前の強さ・境の帯・走査範囲・領域 L で、どれも段の控えの鍵か中身で決まる)ので、
                // 色だけ変えた手では控えから戻す。含めるマスクがあるゾーンは、含めた後の強さでも作り直すので控えない。
                bool canKeepMaps = zHasRegL && z.Memo.Serial != 0 && z.Memo.Ready && !(includedPx != null && z.IncludedBox.Has);
                bool keptMaps = canKeepMaps && z.Memo.RegMid != null && z.Memo.RegMapsFromFull == zb.BandFromFull;
                if (zHasRegL && !keptMaps) {
                    bm = MaterialBandOf(run, z);
                }
                // 行ごとに並列で書く。順序に依らない理由: mapCopy[i] を書くのは画素 i の行を受け持つ 1 本だけ(行は重ならない)で、
                // 値は strength[i]・bm の読み取り(領域の番号の表と領域ごとの選択の印。どれも書かれない)・includedPx[i] だけから決まる。
                // ほかの画素の mapCopy・書いた値を読まない(読むのは strength で、これは書かない)ので、行を回す順・本数が変わっても
                // 同じ値が書かれる(逐次の 2 重ループと同じ出力)。まず行ごとに強さをそのまま写し、走査範囲の中だけ帯の升の画素を 0 / 1 に直す。
                void FillHardMap(bool afterInclude) {
                    float* src = strength, dst = mapCopy;
                    bool scanHas = z.Scan.Has;
                    int scanMinX = z.Scan.MinX, scanMaxX = z.Scan.MaxX, scanMinY = z.Scan.MinY, scanMaxY = z.Scan.MaxY;
                    long rowBytes = (long)w * sizeof(float);
                    Parallel.For(0, run.H, run.Po, y => {
                        long rowOff = (long)y * w;
                        System.Buffer.MemoryCopy(src + rowOff, dst + rowOff, rowBytes, rowBytes);
                        if (scanHas && y >= scanMinY && y <= scanMaxY) {
                            for (int x = scanMinX; x <= scanMaxX; x++) {
                                int i = y * w + x;
                                if (bm.Is(i)) {
                                    dst[i] = src[i] > 0f && (bm.SelectedAt(i) || (afterInclude && includedPx != null && includedPx[i])) ? 1f : 0f;
                                }
                            }
                        }
                    });
                }
                if (bm.Active) {
                    mapCopy = s_floatPool.Rent(run.Len);
                    FillHardMap(false);
                    mapStrength = mapCopy;
                }
                if (keptMaps) {
                    zb.RegMidMap = zRegMidMap = s_floatPool.Rent(run.Len);
                    zb.RegUpMap = zRegUpMap = s_floatPool.Rent(run.Len);
                    z.Memo.RegMid.CopyTo(zRegMidMap, w, h);
                    z.Memo.RegUp.CopyTo(zRegUpMap, w, h);
                } else if (zHasRegL) {
                    // 成分ごとの地図は、含める前の強さで作る(色で選ばれていた画素の基準は、含めても変わらない)。
                    // 地図はプールから借りる(ゾーンの終わりに返す)。
                    zRegMidMap = BuildComponentMedianLMap(originalPixels, mapStrength, w, h, mapThr, z.Scan,
                        out zRegUpMap, cancellationToken, palette, coreStrength: coreStrength);
                    zb.RegMidMap = zRegMidMap; zb.RegUpMap = zRegUpMap;
                }

                // 含めるマスクを足す(マスクの契約の 2 つ目。ApplyInclude)。ここまでの段(無彩の固め・デコンタミ・基準色・
                // 彩度の分位・領域 L・成分ごとの地図)は含める前の強さを読んだので、先に塗れていた画素と範囲の外の色は
                // 含める前と同じ統計から決まる。混色帯・合成の段は、含めた後の強さを読む。
                ApplyInclude(run, zone, strength, includedPx, z.IncludedBox, z.AaMask);

                // 含めた後の強さでつないだ成分で、地図を書き直す。成分の基準は含める前から選ばれていた画素だけで数えるので、
                // 足した画素はつながった先の基準で塗られ、先に塗れていた画素の基準は動かない(BuildComponentMedianLMap の
                // preMap)。足した画素まで数えていたころは、足した明るい地・ピンクの筋が成分の基準を上げ、先に塗れていた
                // 文字・瞳・裏地の地が暗く変わった。足した画素だけに別の基準を書く作り(2026-11-22 の案 2b)は、明るさの
                // 違う所がなだらかにつながる所を選択の境が横切ると、境に濃淡の逆転したぎざぎざの段差が出た。
                // 含めるマスクのある無彩寄りのゾーンでだけ、地図をもう 1 回数える。
                if (zHasRegL && includedPx != null && z.IncludedBox.Has) {
                    if (mapCopy != null) {
                        FillHardMap(true);   // 含めた後の強さで写し直す(含めた画素は選ばれた扱い)
                    }
                    if (zRegMidMap != null) {
                        BuildComponentMedianLMap(originalPixels, mapStrength, w, h, mapThr, z.Scan,
                            out _, cancellationToken, palette, zRegMidMap, zRegUpMap, coreStrength);
                    } else {
                        // 含める前に成分が無かった(色で選ばれた画素が床を超えていない)。含めた後の地図をそのまま使う。
                        zRegMidMap = BuildComponentMedianLMap(originalPixels, mapStrength, w, h, mapThr, z.Scan,
                            out zRegUpMap, cancellationToken, palette, coreStrength: coreStrength);
                        zb.RegMidMap = zRegMidMap; zb.RegUpMap = zRegUpMap;
                    }
                }

                if (mapCopy != null) {
                    s_floatPool.Return(mapCopy);
                }
                // 帯の升の画素は地図に入らない(上の硬い地図で 0)。そのままだとゾーン全体の基準で塗られ、隣の部品と基準が違う所が明るい輪になる。
                if (bm.Active && zRegMidMap != null) {
                    SpreadComponentRefToBand(strength, w, h, zRegMidMap, zRegUpMap, bm, zRegLmid, z.Scan, cancellationToken);
                }
                if (canKeepMaps && !keptMaps && zRegMidMap != null && zRegUpMap != null) {
                    KeepRegMaps(z.Memo, zRegMidMap, zRegUpMap, w, h, zb.BandFromFull);
                }
                _sub.Mark(SpMedianLMap);
                _phaseTicks[PhRegionStats] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

                // ゾーン不変の再着色パラメータをループ前に 1 回だけ構築(in 渡しで per-pixel コピー回避)。
                var rcParams = new RecolorParams(
                    zOkMagScale, zTa, zTb, zOkGray, zOkGa, zOkGb,
                    zSL, zTL, zSC, zGateC, zOkSplitChroma, zOkInvTC, zValueBlend, zEffShadowDesat,
                    sampS, zTR, zTG, zTB, zWR, zWG, zWB, zWV,
                    zApplyWash, zAchromaWeight, zChromaSampleW,
                    ComputeAchromaLightWeight(ComputeAchromaSampleWeight(zone.sampleColor), zone.targetColor), zOsat, zHasRegL,
                    zClickGain, zResidRho);
                z.Params = rcParams;
                z.RegLmid = zRegLmid;
                z.RegMidMap = zRegMidMap;
                z.RegUpMap = zRegUpMap;
                run.Tp = _tp;
            }

            // 成分の地図を畳んで控えに持つ。成分ごとに同じ値が続くのでふつうは小さい。畳んでも 2 枚で画素数 × 4 バイト(元の半分)を超えるなら持たない
            // (細かくばらけた地図では、戻す時間も持つ量も得にならない)。途中で例外が出ても、控えは「持っていない」ままになる。
            private static void KeepRegMaps(StageMemo memo, float* mid, float* up, int w, int h, bool fromFull) {
                memo.RegMid?.Release();
                memo.RegUp?.Release();
                memo.RegMid = null;
                memo.RegUp = null;
                var midLayout = NativeRunLengthFloats.Measure(mid, w, h);
                var upLayout = NativeRunLengthFloats.Measure(up, w, h);
                if (midLayout.TotalWords + upLayout.TotalWords > (long)w * h) {
                    return;
                }
                NativeRunLengthFloats keptMid = new NativeRunLengthFloats(midLayout.TotalWords), keptUp = null;
                try {
                    keptMid.Write(mid, midLayout);
                    keptUp = new NativeRunLengthFloats(upLayout.TotalWords);
                    keptUp.Write(up, upLayout);
                } catch {
                    keptMid.Release();
                    keptUp?.Release();
                    throw;
                }
                memo.RegMid = keptMid;
                memo.RegUp = keptUp;
                memo.RegMapsFromFull = fromFull;
            }
        }
    }
}
