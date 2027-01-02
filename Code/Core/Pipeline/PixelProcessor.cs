// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// テクスチャの再着色アルゴリズム本体。
    /// UnityEditor / EditorWindow / AssetDatabase に依存しない純粋ロジックだけを保持する。
    /// バックグラウンドスレッドからの呼び出しを前提にしている。
    /// </summary>
    internal static unsafe partial class PixelProcessor {
        // 画素の決まりは Foundation(PixelRules)が持つ。ここは今の名前を残す別名(0.4.0 の計画の 3-4。呼び出しが多い)。
        // 並列度は CoreParallelism を直接呼ぶ(転送役の GetMaxParallelism・DefaultParallelism は 2026-11-13 に消した)。
        internal const int OpaqueAlphaMin = PixelRules.OpaqueAlphaMin;

        private static double TicksToMs(long ticks) =>
            ticks * 1000.0 / Stopwatch.Frequency;

        // ProcessPixelsArray の各段の所要時間を全ゾーン合算で累積し PerfReport に載せる。
        // どのフェーズが重いかを実 C# で測ってから最適化するための計測専用(値・分岐は変えない)。
        private const int PhHsv = 0, PhMatch = 1, PhHighlight = 2, PhFloodFill = 3,
            PhHoleFill = 4, PhBoundary = 5, PhBlur = 6, PhDecontam = 7,
            PhRegionStats = 8, PhRecolor = 9, PhaseCount = 10;
        private static readonly string[] s_perfPhaseNames = {
            "HSV", "Match", "Highlight", "FloodFill", "HoleFill",
            "BoundaryRecover", "Blur", "Decontaminate", "RegionStats", "Recolor",
        };
        // フェーズの内訳(サブ段)。ゾーンループ内の主要な呼び出しごとに区切る(区切り間の時間を
        // 次の区切りに計上する。SubPhaseClock 参照)。キャッシュ命中で省いた段は 0 のまま。計測専用。
        private const int SpAlloc = 0, SpMatchLoop = 1, SpChromaCeiling = 2, SpEnclosedNeutral = 3,
            SpHlPropagate = 4, SpHlBand = 5, SpHlEnclosed = 6, SpFfComponents = 7,
            SpPostBBox = 8, SpHoleFillGate = 9, SpHoleFill = 10, SpBoundary = 11, SpBlurReapply = 12,
            SpSelCacheStore = 13, SpSolidify = 14, SpDecontamExcl = 15,
            SpDecontam = 16, SpWashSample = 17, SpAnchor = 18, SpRegionLRange = 19, SpMedianLMap = 20,
            SpRecolorBBox = 21, SpRecolorLoop = 22, SpAchromaFringe = 23, SpPaletteHash = 24,
            SpPaletteIds = 25, SpPaletteRemap = 26, SpMixBand = 27, SpPaleGround = 28, SpPadding = 29, SubPhaseCount = 30;
        private static readonly string[] s_perfSubPhaseNames = {
            "Alloc", "MatchLoop", "ChromaCeiling", "EnclosedNeutral",
            "HlPropagate", "HlBand", "HlEnclosed", "FfComponents",
            "PostBBox", "HoleFillGate", "HoleFill", "Boundary", "BlurReapply",
            "SelCacheStore", "Solidify", "DecontamExcl",
            "Decontam", "WashSample", "Anchor", "RegionLRange", "MedianLMap",
            "RecolorBBox", "RecolorLoop", "AchromaFringe", "PaletteHash", "PaletteIds", "PaletteRemap",
            "MixBand", "PaleGround", "Padding",
        };

        // 作業配列(フル解像度の float・bool など。1 ゾーンで同時に 20 本ほど借りる)は使い回す。毎回 new すると
        // プレビューのたびに数百 MB〜1GB の新規確保になる。
        // 0.3.0 から作業配列は Mono のヒープの外(NativeWorkPool、ポインタで貸し出す)に置く。以前は管理配列の
        // ArrayPool で使い回していたが、Mono のヒープは縮まないので、書き出し(元の解像度)などで一度大きく使った分が
        // エディタを閉じるまで残っていた(8K で約 3GB)。ネイティブなら ReleaseWorkBuffers ですぐ OS へ返せる。
        // ポインタにしたのは、Unity の Mono で配列より遅くならない書き方がポインタだけだったため(構造体の添字や
        // Span は Debug の最適化モードで 2〜4 倍遅い。scripts/editor-tests/KernelBenchTests.cs)。
        // 注意: プールの Rent はゼロ初期化を保証しない。既存のクリア(ClearWork)は残すこと。
        // 色の表(「画素 → 番号」と番号ごとの HSV)も Mono のヒープの外に置き、参照の数で解放する
        // (PixelProcessor.Palette.cs)。色の表が無いときの画素ごとの HSV は作業配列(s_floatPool)から借りる。
        // 入力の控え(originalPixels)はポインタで読む(ProcessPixelsArrayCore)。
        private static readonly NativeWorkPool<float> s_floatPool = WorkPools.Float;
        private static readonly NativeWorkPool<bool> s_boolPool = WorkPools.Bool;
        private static readonly NativeWorkPool<byte> s_bytePool = WorkPools.Byte;
        // デコンタミの書き込み先(decontamPixels)と、書き出しのときの入力の控え(originalPixels)。
        private static readonly NativeWorkPool<Color32> s_color32Pool = WorkPools.Rgba32;
        // int の作業配列: 連結成分のラベル付け(行の run の端・union-find の親・成分の番号)、閉領域の探索の印とキュー、
        // 距離の地図、デコンタミの窓の和など。Rent はゼロ初期化しないので、読む前に書くこと。
        private static readonly NativeWorkPool<int> s_intPool = WorkPools.Int;

        // 使っていないメモリをまとめて返す窓口は Foundation の CoreMemory。ここは今の名前を残す転送役(3-4)。
        internal static void ReleaseWorkBuffers() => CoreMemory.ReleaseIdle();
        internal static Task ReleaseWorkBuffersInBackground() => CoreMemory.ReleaseIdleInBackground();

        // 借りた作業配列を 0 で埋める([start, start+count))。
        private static void ClearWork<T>(T* p, int start, int count) where T : unmanaged
            => new Span<T>(p + start, count).Clear();

        // 借りた作業配列の [0, len) を区間に分けて並列に 0 で埋める。占有率(複数ゾーンは float で 4K 64MB・8K 256MB)を
        // 1 本で埋めると、色だけ変えた 1 手でも毎回その分メインの待ちに乗る。区間は 256K 要素(小さい画像は 1 本のまま)。
        // 0 を書くだけなので、どう分けても中身は同じ。
        private static void ClearWorkParallel<T>(T* p, int len, ParallelOptions po) where T : unmanaged {
            const int Chunk = 1 << 18;
            int chunks = (len + Chunk - 1) / Chunk;
            if (chunks <= 1) {
                ClearWork(p, 0, len);
                return;
            }
            T* q = p;
            Parallel.For(0, chunks, po, c => {
                int c0 = c * Chunk;
                ClearWork(q, c0, Math.Min(Chunk, len - c0));
            });
        }

        // 画素を帯に分けて並列に写す(書き出し・NDMF の入力スナップショット。4K で 64MB・8K で 256MB を 1 本で写していた)。
        // 帯は 1M 画素以上にする(小さい画像は 1 本のまま)。写すだけなので、どう分けても中身は同じ。
        private static void CopyPixelsParallel(Color32* src, Color32* dst, int len) {
            const int MinBand = 1 << 20;
            int bands = Math.Min(CoreParallelism.Max(), Math.Max(1, len / MinBand));
            if (bands <= 1) {
                Buffer.MemoryCopy(src, dst, (long)len * sizeof(Color32), (long)len * sizeof(Color32));
                return;
            }
            Parallel.For(0, bands, CoreParallelism.Options(degree: bands), b => {
                long s = (long)len * b / bands, e = (long)len * (b + 1) / bands;
                long bytes = (e - s) * sizeof(Color32);
                Buffer.MemoryCopy(src + s, dst + s, bytes, bytes);
            });
        }

        // 作業配列の中身を管理配列へ写した複製(デバッグの記録用。debug があるときだけ呼ぶ)。
        private static T[] ToManaged<T>(T* p, int count) where T : unmanaged {
            if (p == null) {
                return null;
            }
            var a = new T[count];
            new ReadOnlySpan<T>(p, count).CopyTo(a);
            return a;
        }

        // スタティック計算メソッド — バックグラウンドスレッドで実行可能
        // Texture2Dなし、UnityEngine.Object APIなし、Mathfとカラー計算のみ（いずれもスレッドセーフ）
        // 画像はいつも全体を渡す(部分クロップの検証経路は 0.4.0 の計画の 3-8 で消した)。
        // 全体設定は RecolorSettings で受け取る（呼び出し元ごとに位置引数を並べ直させない）。
        // cancellationToken: バックグラウンドのプレビュー/エクスポートが渡す
        // sourcePixels: 呼び出した時点の pixels と同じ中身の配列(長さ w*h 以上)。処理中は読むだけで、
        //   呼び出し側も書き換えないこと。渡すと入力のスナップショット(4K で 64MB の複製)を作らずにこれを読む。
        //   プレビューはソース画素を pixels へ写してから呼ぶので、写し元をそのまま渡せる。null なら内部で複製する。
        // statsPixels: 縮小した画像を処理するとき(操作中のプレビュー)だけ渡す、同じ寸法の「平均していない色」(PointSampleInto)。
        //   基準色などの統計(RecolorStatsStage.Analyze)を、pixels の代わりにこの色で数える。処理中は読むだけ。null なら pixels の色で数える。
        public static void ProcessPixelsArray(
            Color32[] pixels, int w, int h,
            MaskSnapshot masks,
            IList<ColorZone> sortedZones,
            in RecolorSettings settings,
            CancellationToken cancellationToken = default,
            IDebugCapture debug = null,
            SelectionCache selectionCache = null,
            Color32[] sourcePixels = null,
            ProxyFromFull proxyFrom = null,
            Color32[] statsPixels = null) {
            // 引数検証。長さの足りない配列をポインタで読み書きすると範囲の外を触るので、固定する前に確かめる。
            // 作業配列を借りるより前に投げるので、借りたものが返らないままになることも無い。
            if (pixels == null) {
                throw new System.ArgumentNullException(nameof(pixels));
            }
            long lenLong = CheckSize(w, h);
            if (pixels.Length < lenLong) {
                throw new System.ArgumentException(
                    $"pixels.Length({pixels.Length}) < w*h({lenLong})", nameof(pixels));
            }
            if (sourcePixels != null) {
                // pixels そのものは処理中に書き換わるので、入力の控えにはならない。
                if (ReferenceEquals(sourcePixels, pixels)) {
                    throw new System.ArgumentException("sourcePixels must not be the pixels array itself", nameof(sourcePixels));
                }
                if (sourcePixels.Length < lenLong) {
                    throw new System.ArgumentException(
                        $"sourcePixels.Length({sourcePixels.Length}) < w*h({lenLong})", nameof(sourcePixels));
                }
            }
            if (statsPixels != null && statsPixels.Length < lenLong) {
                throw new System.ArgumentException(
                    $"statsPixels.Length({statsPixels.Length}) < w*h({lenLong})", nameof(statsPixels));
            }
            // 処理の間だけ固定してポインタで読み書きする(出力の配列は呼び出し側の持ち物のまま)。
            fixed (Color32* px = pixels)
            fixed (Color32* src = sourcePixels)
            fixed (Color32* stats = statsPixels) {
                ProcessPixelsArrayCore(px, w, h, masks, sortedZones, in settings,
                    cancellationToken, debug, selectionCache, src, proxyFrom: proxyFrom, statsPixels: stats);
            }
        }

        /// <summary>
        /// <see cref="ProcessPixelsArray(Color32[], int, int, MaskSnapshot, IList{ColorZone}, in RecolorSettings, CancellationToken, IDebugCapture, SelectionCache, Color32[])"/> の
        /// ポインタ版。Mono のヒープの外に置いた画素(プレビューの原本と出力)を写さずに処理する。
        /// pixels(w*h 画素。入力の画素を入れておくと、その場で処理結果に書き換わる)と sourcePixels(null 可。
        /// 渡すなら pixels と同じ中身で、処理中は読むだけ)は、処理が返るまで呼び出し側が保つこと。
        /// </summary>
        public static void ProcessPixelsNative(
            Color32* pixels, int w, int h,
            MaskSnapshot masks,
            IList<ColorZone> sortedZones,
            in RecolorSettings settings,
            CancellationToken cancellationToken = default,
            IDebugCapture debug = null,
            SelectionCache selectionCache = null,
            Color32* sourcePixels = null,
            ProxyFromFull proxyFrom = null,
            Color32* statsPixels = null) {
            if (pixels == null) {
                throw new System.ArgumentNullException(nameof(pixels));
            }
            CheckSize(w, h);
            if (sourcePixels == pixels) {
                throw new System.ArgumentException("sourcePixels must not be the pixels buffer itself", nameof(sourcePixels));
            }
            ProcessPixelsArrayCore(pixels, w, h, masks, sortedZones, in settings,
                cancellationToken, debug, selectionCache, sourcePixels, proxyFrom: proxyFrom, statsPixels: statsPixels);
        }

        /// <summary>
        /// 選択の照合の種類(<see cref="SimulateSelection"/>。選択キャッシュの鍵にも入る)。どの呼び出しがどれを使うかは
        /// 入口ごとに決めてある: 塗り(プレビュー・書き出し・NDMF・自動化の塗り。<see cref="SimulateSelection"/> を通らない通常の道)と、
        /// 塗られる範囲を表す選択(自動調整の最終の選択・「ここも塗る」の絞り込み・ハーネスの --sel)は <see cref="Paint"/>。
        /// 自動調整の漏れの確かめの塊探しは <see cref="Probe"/> か <see cref="ProbeWide"/>(色のはっきりしたサンプル)。
        /// 自動調整の解析・線の段は選択を回さず、照合(<see cref="ColorZone.Matcher"/>)を探り針の設定で直接使う。
        /// </summary>
        internal enum SelectionMatch {
            /// <summary>製品が塗る照合(明部の免除でしか選ばれない淡い画素を芯にしない。Matcher の paleForgivenNotCore)。</summary>
            Paint = 0,
            /// <summary>
            /// 探り針: 明部の免除で入る淡い画素も芯にする照合。白い服の淡い陰のように「免除で入ってくる別の部品」を、塗りが
            /// 選ばなくても見つけ、AI で確かめるために使う。
            /// </summary>
            Probe = 1,
            /// <summary>
            /// 探り針に加え、明部の免除の色相の幅を画素の彩度で絞らない(Matcher の wideBrightHueGate。少し広い選択になる)。
            /// いまの許容範囲では塗られないが、利用者が許容範囲を上げると塗られる隣の淡い部品を、先に見つけて外すため。
            /// </summary>
            ProbeWide = 2,
        }

        /// <summary>
        /// 1 つのゾーンの選択だけを、製品が塗るときと同じ道(<see cref="ProcessPixelsArrayCore"/> → RunZone の
        /// 選択 → マスクの契約)に通し、最終の強度を返す。再着色の段は走らせない(マスクの契約の後で止まる。
        /// <see cref="RunContext.SelectionOnly"/>)。自動調整の後の確かめ(<see cref="ZoneAutoTuner.FindLeakBlobs"/>。
        /// 別の部品の一部だけが塗られた所を外す)と、右クリックの「ここも塗る」の絞り込み(<see cref="PaintHereNarrowing.NarrowBySelection"/>。
        /// 自動化とハーネス)が、ゾーンが実際に塗る画素を知るのに使う。
        /// pixels(w*h 画素。並びは処理の入口と同じ下原点)は読むだけで、処理が返るまで呼び出し側が保つこと。
        /// zone は範囲へ丸められうる(ProcessPixelsArrayCore の冒頭)ので写しを渡す。masks は null 可(除外・含めるなし)。
        /// selected(w*h 要素。null 可)には「強度 &gt; <see cref="RecolorMinStrength"/>」(再着色のループが塗る画素)を、
        /// strength(w*h 要素。null 可)にはマスクの契約を掛けた後の強度を書く。どちらも全画素を書く。混色帯(再着色の段が
        /// 選択の外側の縁に被覆率で塗る画素)は入らない。デバッグの記録・計測の知らせ(PerfReport)は使わない。
        /// selectionCache(null 可)を渡すと、通常の塗りと同じ所(RunSelection の終わり。マスクを掛ける前)で選択を保存し、同じ鍵の
        /// 選択があれば写して使い、原本のハッシュもそこから引く・そこへ覚える(どれも通常の塗りに渡したときと同じ契約で、
        /// 返す強度は渡さないときとビット単位で同じ)。渡すのは、pixels と同じ原本で作ったキャッシュだけ(覚えたハッシュは
        /// 原本を読み直さずに信じるので、別の画素のキャッシュを渡すと色の表を取り違える)。
        /// match はどの照合で選ぶか(<see cref="SelectionMatch"/>)。既定の <see cref="SelectionMatch.Paint"/> は製品が塗る選択そのもの。
        /// 探り針(<see cref="SelectionMatch.Probe"/>・<see cref="SelectionMatch.ProbeWide"/>)は自動調整の漏れの確かめの塊探しだけが使う。
        /// 照合が違えば選択も違うので、選択キャッシュの鍵に照合を入れる(<see cref="BuildSelectionKey"/>。塗る選択と取り違えない)。
        /// 作業配列をプールから借りるので、製品では計算の間(NativeMemoryLifecycle.WorkStarted 〜 WorkEnded)に呼ぶ。
        /// </summary>
        internal static void SimulateSelection(Color32* pixels, int w, int h, ColorZone zone,
            in RecolorSettings settings, MaskSnapshot masks, bool* selected, float* strength,
            CancellationToken cancellationToken = default, SelectionCache selectionCache = null,
            SelectionMatch match = SelectionMatch.Paint)
            => SimulateSelectionCore(pixels, w, h, zone, in settings, masks, selected, strength, cancellationToken, selectionCache, match, null);

        /// <summary>
        /// <see cref="SimulateSelection"/> の本体。probe(null 可)は操作中の縮小の写しが差し込む口(<see cref="FullSelectionProbe"/>)。
        /// 止まったとき(probe が控えから取り出し済み)は、selected・strength へ何も書かない。
        /// </summary>
        private static void SimulateSelectionCore(Color32* pixels, int w, int h, ColorZone zone,
            in RecolorSettings settings, MaskSnapshot masks, bool* selected, float* strength,
            CancellationToken cancellationToken, SelectionCache selectionCache, SelectionMatch match, FullSelectionProbe probe) {
            if (pixels == null) {
                throw new System.ArgumentNullException(nameof(pixels));
            }
            if (zone == null) {
                throw new System.ArgumentNullException(nameof(zone));
            }
            CheckSize(w, h);
            var sink = new SelectionSink { Selected = selected, Strength = strength, Match = match, Probe = probe };
            // 入力の控えに pixels そのものを渡す(選択だけなら pixels へは書かないので、写さない)。
            ProcessPixelsArrayCore(pixels, w, h, masks, new[] { zone }, in settings,
                cancellationToken, null, selectionCache, pixels, sink);
        }

        // 寸法の検証(画素数は int に収まること)。戻り値は画素数。
        private static long CheckSize(int w, int h) {
            if (w <= 0 || h <= 0) {
                throw new System.ArgumentOutOfRangeException(nameof(w), $"invalid size: {w}x{h}");
            }
            long lenLong = (long)w * h;
            if (lenLong > int.MaxValue) {
                throw new System.ArgumentOutOfRangeException(nameof(w), $"size too large: {w}x{h}");
            }
            return lenLong;
        }

        // デコンタミの「内部」判定しきい値。ユーザー設定ではない固定値。
        private const float DecontaminationInteriorThreshold = 0.97f;

        // 以下は「複数の箇所で同じ値でなければならない」しきい値。片側だけ変えると bbox 限定のビット不変や
        // 排他条件が崩れるので、名前で束ねておく。
        // ガウシアンブラーの半径 = ceil(sigma × これ)。GaussianBlur 本体と後段 bbox の余白の
        // 半径が同じでないと、bbox の外へ広がったブラーを取りこぼす。
        private const float GaussianRadiusPerSigma = 2.5f;
        // edgeFeather がこれを超えたら境界ぼかしを走らせる。後段 bbox の余白・ぼかしの実行条件・
        // 混色帯モードとの排他(IsMixtureBandZone)が同じ境目でないと、余白にぼかし半径が入らない設定や
        // ぼかしと混色帯が同時に走る設定が生まれる。
        private const float EdgeFeatherBlurMin = 0.01f;
        // 再着色を適用する最小の強度。これ以下の画素は再着色ループが読み飛ばすので、再着色 bbox の
        // しきい値とデバッグの分岐の写しも同じ値にする(bbox の外を飛ばしてもビット不変になる前提)。
        internal const float RecolorMinStrength = 0.001f;
        // 無彩パス(achromaWeight)を有効とみなす下限。有彩 × 有彩(weight≈0)では完全 no-op にする境目で、
        // 内部固め・領域 L の算出・無彩フチ消し・RecolorPixel 内の使用条件が同じ境目でそろう。
        private const float AchromaWeightActiveMin = 1e-4f;

        // 以下は、再着色の段の境のうち、選択の段も読むもの(塗ったときにどう見えるかを、選ぶ前に見分けるため)。選択が再着色の宣言を
        // 読まないよう、ここに置く(test_core_folder_directions)。
        // sample OkLab chroma がこれ未満で無彩扱い(→1)。
        private const float AchromaSampleC = 0.06f;
        // 弱AA画素を「選択領域の内部」とみなして strength=1 に固める背景密度のしきい(窓面積比)。
        // 旧実装は「窓内に背景ドナーが1画素でもあれば α 分解」だったため、淡 tint 布地の内部に
        // 点在するごく少数の未選択画素(彩度整合ゲートの残余等、窓内密度 ~2%)が偽の背景ドナーに
        // なり、布の内部を「背景との AA 混色」として α 再合成→明るい斑点ノイズになっていた。
        // 真の AA 境界は片側が背景に接するため窓内密度が高い(細い1px背景スリットでも
        // ≈1/(2r+1)=14% @r=3)。この比率未満は背景不在=内部と判定して完全再着色に固める。
        // テクスチャ非依存の幾何比率であり特定素材への較正ではない。
        private const float DecontamInteriorBgFrac = 0.08f;
        // 暗いターゲットの明部白暴走対策: 2区間リマップの上端を 1(白) でなく min(1, tL*この値) に
        // キャップする。tL≥1/MULT(=0.5) では topL=1 で完全 no-op(中〜明ターゲットは従来挙動=byte 不変)、
        // tL<0.5 の暗いターゲットだけ明部(スペキュラ)が白へ暴走せず tL×MULT に収まる。暗い色を
        // ターゲットにしても出力がその暗さに収まるための既定挙動。
        private const float HighlightLMult = 2.0f;
        // これ以上は素材そのもの。未選択なら、マッチが意図して落とした画素(包絡ゲート・彩度ガード等)とみて
        // 触らない。ただし選択に囲まれた小さな穴(IsEnclosedBySelection)は、色のばらつきで主マッチから漏れた
        // 素材の点・列なので全強度で塗る(ゲートが落とすのは成分・領域の単位で、囲まれた数 px の穴ではない)。
        private const float MixAlphaPure = 0.90f;

        // pixels・sourcePixels の検証(null・寸法・同じ領域でないこと)は入口(ProcessPixelsArray / ProcessPixelsNative)が済ませる。
        private static void ProcessPixelsArrayCore(
            Color32* pixels, int w, int h,
            MaskSnapshot masks,
            IList<ColorZone> sortedZones,
            in RecolorSettings settings,
            CancellationToken cancellationToken,
            IDebugCapture debug,
            SelectionCache selectionCache,
            Color32* sourcePixels,
            SelectionSink selectionOnly = null,
            ProxyFromFull proxyFrom = null,
            Color32* statsPixels = null) {
            // 全体設定を同じ名前のローカルへ展開する。in 引数はラムダから参照できないので、
            // 本体(ラムダを含む)はこのローカルだけを読み、settings は以降参照しない。
            float edgeFeather = settings.edgeFeather;
            int antiAliasCleanup = settings.antiAliasCleanup;
            int holeFillPasses = settings.holeFillPasses;
            int holeFillMinNeighbors = settings.holeFillMinNeighbors;
            float relaxedSatMin = settings.relaxedSatMin;
            bool useDecontamination = settings.useDecontamination;
            int decontaminationRadius = settings.decontaminationRadius;

            if (sortedZones == null) {
                throw new System.ArgumentNullException(nameof(sortedZones));
            }
            // ゾーンの値を範囲へ丸める(点検 A-8。全体設定は RecolorSettings のコンストラクタで丸めてある)。選択の鍵を
            // 作る前に、範囲の外のときだけ書き戻す。渡されるゾーンは製品では RecolorInput の写し、ハーネスでは自分で
            // 組んだゾーンなので、利用者の状態は書き換えない。範囲の中の値は触らない(出力はビット単位で同じ)。
            for (int zi = 0; zi < sortedZones.Count; zi++) {
                ColorZone zone = sortedZones[zi];
                if (zone != null) {
                    RecolorValueRanges.ClampZone(zone);
                }
            }
            long lenLong = (long)w * h;

            // マスクスナップショットからローカル変数に展開(1bit/画素)
            NativeBitMask commonMask = masks?.common;
            int maskW = masks?.width ?? 0;
            int maskH = masks?.height ?? 0;
            // マスク(除外・含める)の判定表(作業座標の列・行 → マスクの画素)。拡縮の割り算を画素ごとでなく
            // 列と行ごとに 1 回だけにする。マスクが無ければ null(=除外なし・含めるなし)。
            int[] maskColOf = null, maskRowBase = null;
            if (masks != null && maskW > 0 && maskH > 0) {
                BuildMaskIndexMap(w, h, maskW, maskH, out maskColOf, out maskRowBase);
            }

            int len = (int)lenLong;
            // 入力のスナップショット。以降は読むだけなので、呼び出し側が同じ中身を持っていればそれを使う。
            // 持っていなければ(書き出し・NDMF)作業配列のプールへ写す(8K で 256MB。Mono のヒープに積まない)。
            // 写した分は末尾の finally で返す。
            bool ownsOriginal = sourcePixels == null;
            Color32* originalPixels;
            if (ownsOriginal) {
                originalPixels = s_color32Pool.Rent(len);
                CopyPixelsParallel(pixels, originalPixels, len);
            } else {
                originalPixels = sourcePixels;
            }

            long _t0 = Stopwatch.GetTimestamp();
            var _perfZones = new ZonePerfEntry[sortedZones.Count];
            var _phaseTicks = new long[PhaseCount];
            var _sub = new SubPhaseClock(SubPhaseCount);
            long _tp = _t0;

            // 全ピクセルの HSV を zone ループに入る前に一括計算（zone 数に関わらず1回）
            // null 初期化してから try 内で Rent することで、
            // 2番目以降の Rent が例外を投げた場合に先行の配列をリークしない。
            // 色の表があれば表の H/S/V と画素 → 番号(pixIdx)を指す(フル解像度の配列は持たない)。
            // 表が無いときだけ画素ごとの配列を借りる(hsvRented)。読むときは HsvSlot(pixIdx, i) で引く。
            float* pixH = null, pixS = null, pixV = null;
            int* pixIdx = null;
            bool hsvRented = false;
            // ゾーンをまたいで持ち続ける作業配列(占有率。末尾の finally で返す)。
            // 占有率: 下位ゾーンは残り(1-claimed)の範囲だけ適用され、「重なった部分は上位ゾーンのみ適用」という
            // レイヤー排他を実現する。単一ゾーン/非重複ピクセルでは常に 0 のままで、従来挙動は不変。
            var rb = new RunBuffers();
            // 色の種類の表(PixelProcessor.Palette.cs)。色だけで決まる計算を色ごとに 1 回で済ませる。
            // 種類が多い画像では null(画素ごとに計算する)。どちらでも出力はビット単位で同じ。
            ColorPalette palette = null;
            RunContext runForCleanup = null;
            try {
                // po を占有率の 0 埋め・HSV 計算 + foreach 内の全 Parallel.For で共用。
                // MaxDegreeOfParallelism で Unity Editor のスレッドプール圧迫を防ぐ。
                var po = CoreParallelism.Options(cancellationToken);
                if (selectionOnly != null) {
                    // 選択だけ(SimulateSelection): 占有率とその印を読むのは再着色の段だけなので借りない。
                } else if (sortedZones.Count > 1) {
                    rb.Claimed = s_floatPool.Rent(len);
                    ClearWorkParallel(rb.Claimed, len, po);
                } else if (sortedZones.Count == 1 && sortedZones[0] != null
                           && AchromaFringeMayRun(sortedZones[0], useDecontamination, edgeFeather)) {
                    // ゾーンが 1 つ: 占有率は読むといつも 0 なので借りず、フチ消しが見る「占有したか」だけを持つ(RunBuffers)。
                    // その印を読むのはフチ消しだけなので、フチ消しが走らないと分かっているゾーン(既定の「有彩のサンプル →
                    // 有彩の塗り先」・混色帯モード)では借りない(4K で 16MB を借りて 0 で埋めていた)。合成の段は印が無ければ書かない。
                    rb.ClaimedFlag = s_boolPool.Rent(len);
                    ClearWorkParallel(rb.ClaimedFlag, len, po);
                }

                _sub.Restart();
                // 色の表と HSV を読むのは、前の選び方の選択と再着色の段。新しい選択のゾーンの選択だけを回すときは、どちらも
                // 走らないので作らない(表を作れない色数の絵では、元の解像度の float 3 本を借りて全画素を変換することになる)。
                bool needsColors = selectionOnly == null || !AllUseMaterialSelection(sortedZones);
                if (needsColors) {
                    palette = GetOrBuildPalette(originalPixels, w, h, po, _sub, selectionCache);
                }
                // 行並列(per-index デリゲートは 4K で 1670 万回の呼び出しになるため行単位に集約)。
                // 各画素は独立・書き込みは自 index のみなので出力は逐次版とビット不変。
                if (palette != null) {
                    // 色ごとに求めた HSV を番号で引く(同じ色に同じ RGBToHSV を当てた値なのでビット単位で同じ)。
                    pixH = palette.H; pixS = palette.S; pixV = palette.V;
                    pixIdx = palette.Index;
                } else if (needsColors) {
                    hsvRented = true;
                    pixH = s_floatPool.Rent(len);
                    pixS = s_floatPool.Rent(len);
                    pixV = s_floatPool.Rent(len);
                    Parallel.For(0, h, po, y => {
                        int rowOff = y * w;
                        for (int x = 0; x < w; x++) {
                            int i = rowOff + x;
                            FloatOps.RgbToHsv((Color)originalPixels[i], out pixH[i], out pixS[i], out pixV[i]);
                        }
                    });
                }
                // 色の表は originalPixels から作った(上の GetOrBuildPalette)ので、その α の最小が OpaqueAlphaMin 以上なら
                // originalPixels の全画素が不透明(選択の段はこの hsv と originalPixels を組で受け取る)。表が無ければ分からない。
                var hsv = new PixelHsv(pixH, pixS, pixV, pixIdx,
                    allOpaque: palette != null && palette.MinAlpha >= OpaqueAlphaMin);
                _phaseTicks[PhHsv] += Stopwatch.GetTimestamp() - _tp;

                debug?.BeginCapture(w, h);

                // デコンタミの 2 つのバッファ・除外フラグ・混色帯の被覆率は、ゾーンごとにプールから借りる(ZoneBuffers)。
                // 借りた配列はゼロ初期化されないが、どれも書いた位置しか読まない: aaMask は各ゾーン頭
                // (DecontaminateAaBoundary)で全域クリア、decontaminatedPixels は aaMask=true / 混色帯の対象の位置だけ
                // 書いて読む、除外フラグは各段が自分の読む範囲を埋める、被覆率は解析が書いた範囲だけを合成が読む。

                // ゾーンをまたいで変わらない入力。選択・マスクの契約へ渡す(RunSelection・ApplyMaskContract)。
                var run = new RunContext {
                    W = w,
                    H = h,
                    Len = len,
                    Original = originalPixels,
                    Pixels = pixels,
                    Po = po,
                    Ct = cancellationToken,
                    Palette = palette,
                    Hsv = hsv,
                    PixH = pixH,
                    PixS = pixS,
                    PixV = pixV,
                    PixIdx = pixIdx,
                    CommonMask = commonMask,
                    CommonBits = NativeBitMask.BitsOf(commonMask),
                    MaskW = maskW,
                    MaskH = maskH,
                    MaskColOf = maskColOf,
                    MaskRowBase = maskRowBase,
                    Cloth = ClothArea.Of(masks?.clothArea),
                    EdgeFeather = edgeFeather,
                    RelaxedSatMin = relaxedSatMin,
                    AntiAliasCleanup = antiAliasCleanup,
                    HoleFillPasses = holeFillPasses,
                    HoleFillMinNeighbors = holeFillMinNeighbors,
                    UseDecontamination = useDecontamination,
                    DecontaminationRadius = decontaminationRadius,
                    Buf = rb,
                    Debug = debug,
                    SelectionCache = selectionCache,
                    PhaseTicks = _phaseTicks,
                    PerfZones = _perfZones,
                    Sub = _sub,
                    SelectionOnly = selectionOnly,
                    FullSource = proxyFrom,
                    StatsPixels = statsPixels,
                };

                runForCleanup = run;
                foreach (var zone in sortedZones) {
                    RunZone(run, masks, zone);
                }

            } finally {
                runForCleanup?.Materials?.Dispose();
                runForCleanup?.FullMaterials?.Dispose();
                palette?.Release();
                rb.ReturnAll();
                if (hsvRented) {
                    if (pixV != null) {
                        s_floatPool.Return(pixV);
                    }
                    if (pixS != null) {
                        s_floatPool.Return(pixS);
                    }
                    if (pixH != null) {
                        s_floatPool.Return(pixH);
                    }
                }
                if (ownsOriginal) {
                    s_color32Pool.Return(originalPixels);
                }
            }
            if (selectionOnly != null) {
                return;   // 選択だけ: 計測の知らせは出さない(プレビューの計測と混ざらないように)
            }
            var _perfPhases = new PhasePerfEntry[PhaseCount];
            for (int p = 0; p < PhaseCount; p++) {
                _perfPhases[p] = new PhasePerfEntry(s_perfPhaseNames[p], TicksToMs(_phaseTicks[p]));
            }
            DebugCaptureHooks.RaisePerfReport(
                new PerfReport(TicksToMs(Stopwatch.GetTimestamp() - _t0), w, h, _perfZones, _perfPhases,
                    _sub.ToEntries(s_perfSubPhaseNames)));
        }

        // 全部のゾーンが新しい選択か(1 つでも前の選び方があれば false)。
        private static bool AllUseMaterialSelection(IList<ColorZone> zones) {
            for (int i = 0; i < zones.Count; i++) {
                if (zones[i] == null || !zones[i].UsesMaterialSelection) {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 長辺を maxSize に収める等比縮小の寸法規約（単一の正）。長辺が maxSize 以下なら
        /// scale=1（縮小なし）。表示寸法（Preview.MaxSize）・プロキシ寸法（Preview.ProxyMaxSize）・
        /// headless ハーネスのプレビュー段検証が全てこの丸めを共有する
        /// （呼び出し側が独自に丸めるとテストが製品と別の絵を測る）。
        /// </summary>
        public static void ComputeFitSize(int srcW, int srcH, int maxSize,
            out int dstW, out int dstH, out float scale) {
            int srcLong = Mathf.Max(srcW, srcH);
            scale = maxSize >= srcLong ? 1f : (float)(maxSize / (float)srcLong);
            dstW = Mathf.Max(1, Mathf.RoundToInt((float)(srcW * scale)));
            dstH = Mathf.Max(1, Mathf.RoundToInt((float)(srcH * scale)));
        }

        /// <summary>
        /// プレビュー表示用にダウンサンプルした Color32 配列を生成する。
        /// 各 dst 画素は対応する src ブロック内のピクセル平均色になる（box フィルタ）。
        /// </summary>
        public static Color32[] BoxDownsample(Color32[] src, int srcW, int srcH,
            int dstW, int dstH, float scale)
            => BoxDownsampleRegion(src, srcW, 0, 0, srcW, srcH, dstW, dstH, scale);

        /// <summary>
        /// <see cref="BoxDownsample(Color32[], int, int, int, int, float)"/> の、元(src。srcW*srcH 画素)をポインタで受け、
        /// 書き先(dst。dstW*dstH 画素)を呼び出し側が持つ版(プレビューの表示用の画素を Mono のヒープの外に置く)。
        /// </summary>
        public static void BoxDownsampleInto(Color32* src, int srcW, int srcH,
            Color32* dst, int dstW, int dstH, float scale)
            => BoxDownsampleRegionInto(src, (long)srcW * srcH, srcW, 0, 0, srcW, srcH, dst, dstW, dstH, scale);

        /// <summary>
        /// 縮小した画像の画素ごとに、対応する src の範囲(<see cref="BoxDownsampleInto"/> と同じ区切り)から 1 画素だけを抜いて並べる。
        /// 操作中のプレビューが、再着色の統計(基準色・彩度の分位・領域 L)を数える色に使う。箱平均の色で数えると、暗い輪郭線・縁・柄が
        /// 中間の色に混ざって数が増え、基準色が元の解像度より暗く淡くなる(プレビューが確定より淡く見えた)。抜いた色は混ざらないので、
        /// 色の割合が元の解像度と同じになる。
        /// 抜く位置は範囲の中で画素ごとに散らす(いつも同じ位置だと、織り目など縮小率と同じ周期の柄で片方の色だけを拾う)。
        /// 位置は (x, y) だけで決まるので、結果は毎回同じ。
        /// </summary>
        public static void PointSampleInto(Color32* src, int srcW, int srcH, Color32* dst, int dstW, int dstH, float scale) {
            if (src == null) {
                throw new System.ArgumentNullException(nameof(src));
            }
            if (dst == null) {
                throw new System.ArgumentNullException(nameof(dst));
            }
            if (srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0 || !(scale > 0f)) {
                throw new System.ArgumentOutOfRangeException(nameof(scale),
                    $"invalid downsample params: src={srcW}x{srcH} dst={dstW}x{dstH} scale={scale}");
            }
            Parallel.For(0, dstH, CoreParallelism.Options(), y => {
                Color32* row = dst + (long)y * dstW;
                for (int x = 0; x < dstW; x++) {
                    row[x] = src[PointSampleIndex(x, y, srcW, srcH, scale)];
                }
            });
        }

        // 縮小した画像の画素 (x, y) が抜く、元の画像の画素の番号(PointSampleInto の説明)。
        private static int PointSampleIndex(int x, int y, int srcW, int srcH, float scale) {
            int sx0 = Mathf.Clamp(Mathf.FloorToInt((float)(x / scale)), 0, srcW - 1);
            int sx1 = Mathf.Clamp(Mathf.CeilToInt((float)((float)(x + 1f) / scale)) - 1, sx0, srcW - 1);
            int sy0 = Mathf.Clamp(Mathf.FloorToInt((float)(y / scale)), 0, srcH - 1);
            int sy1 = Mathf.Clamp(Mathf.CeilToInt((float)((float)(y + 1f) / scale)) - 1, sy0, srcH - 1);
            // (x, y) を混ぜたハッシュ(MurmurHash3 の仕上げ)。上位と下位の 16bit を横と縦の位置に使う。
            uint n = unchecked(((uint)x * 73856093u) ^ ((uint)y * 19349663u));
            n ^= n >> 16;
            n = unchecked(n * 0x85EBCA6Bu);
            n ^= n >> 13;
            n = unchecked(n * 0xC2B2AE35u);
            n ^= n >> 16;
            int sx = sx0 + (int)((n & 0xFFFFu) * (uint)(sx1 - sx0 + 1) >> 16);
            int sy = sy0 + (int)((n >> 16) * (uint)(sy1 - sy0 + 1) >> 16);
            return sy * srcW + sx;
        }

        /// <summary>
        /// <see cref="BoxDownsample"/> の、src の一部(左下 (x0, y0)・regionW×regionH、1 行 srcStride 画素)を
        /// 切り出してから縮小したのと同じ結果を、切り出しの配列を作らずに返す。拡大表示のクロップが
        /// フル解像度の出力から直接縮小するのに使う(4K の 125% 表示でクロップ 1 枚 ~43MB の複製を避ける)。
        /// </summary>
        public static Color32[] BoxDownsampleRegion(Color32[] src, int srcStride, int x0, int y0,
            int regionW, int regionH, int dstW, int dstH, float scale) {
            if (src == null) {
                throw new System.ArgumentNullException(nameof(src));
            }
            fixed (Color32* p = src) {
                return BoxDownsampleRegion(p, src.Length, srcStride, x0, y0, regionW, regionH, dstW, dstH, scale);
            }
        }

        /// <summary>
        /// <see cref="BoxDownsampleRegion(Color32[], int, int, int, int, int, int, int, float)"/> のポインタ版。
        /// srcLength は src の画素数(読む範囲がその中に収まるかを確かめる)。
        /// </summary>
        public static Color32[] BoxDownsampleRegion(Color32* src, long srcLength, int srcStride, int x0, int y0,
            int regionW, int regionH, int dstW, int dstH, float scale) {
            if (dstW <= 0 || dstH <= 0) {
                throw new System.ArgumentOutOfRangeException(nameof(scale),
                    $"invalid downsample params: src={regionW}x{regionH} dst={dstW}x{dstH} scale={scale}");
            }
            Color32[] dst = new Color32[dstW * dstH];
            fixed (Color32* d = dst) {
                BoxDownsampleRegionInto(src, srcLength, srcStride, x0, y0, regionW, regionH, d, dstW, dstH, scale);
            }
            return dst;
        }

        /// <summary>
        /// <see cref="BoxDownsampleRegion(Color32*, long, int, int, int, int, int, int, int, float)"/> の、書き先
        /// (dst。dstW*dstH 画素)を呼び出し側が持つ版。拡大表示のタイルと、プレビューの表示用の画素を Mono のヒープの外に置く。
        /// </summary>
        public static void BoxDownsampleRegionInto(Color32* src, long srcLength, int srcStride, int x0, int y0,
            int regionW, int regionH, Color32* dst, int dstW, int dstH, float scale) {
            // scale と dst 寸法の整合を呼び出し側の契約に丸投げしており、不整合だと
            // src の範囲外を読んで IndexOutOfRange になっていた（レビュー §4 低）。
            // 読み出し位置を src 範囲にクランプして、契約違反を例外でなく劣化で吸収する。
            if (src == null) {
                throw new System.ArgumentNullException(nameof(src));
            }
            if (dst == null) {
                throw new System.ArgumentNullException(nameof(dst));
            }
            int srcW = regionW, srcH = regionH;
            if (srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0 || scale <= 0f) {
                throw new System.ArgumentOutOfRangeException(nameof(scale),
                    $"invalid downsample params: src={srcW}x{srcH} dst={dstW}x{dstH} scale={scale}");
            }
            if (x0 < 0 || y0 < 0 || x0 + srcW > srcStride) {
                throw new System.ArgumentOutOfRangeException(nameof(x0),
                    $"invalid region: origin=({x0},{y0}) size={srcW}x{srcH} stride={srcStride}");
            }
            if (srcLength < (long)(y0 + srcH - 1) * srcStride + x0 + srcW) {
                throw new System.ArgumentException(
                    $"src.Length({srcLength}) < region end({(long)(y0 + srcH - 1) * srcStride + x0 + srcW})", nameof(src));
            }

            // 列ごとの src の範囲 [sx0, sx1] は y に依らないので、行の外で 1 回だけ求める(式は行の中で求めていたときと同じ)。
            var cols = new int[dstW * 2];
            for (int x = 0; x < dstW; x++) {
                int sx0 = Mathf.Clamp(Mathf.FloorToInt((float)(x / scale)), 0, srcW - 1);
                cols[2 * x] = sx0;
                cols[2 * x + 1] = Mathf.Clamp(Mathf.CeilToInt((float)((float)(x + 1f) / scale)) - 1, sx0, srcW - 1);
            }
            // 行ごとに dst の異なる領域へ書き込み src は読み取り専用なので、y で行並列化できる
            // (出力ビット不変)。4K→512 で 16.8M 画素読みのためメインスレッド/ジョブどちらでも効く。
            var po = CoreParallelism.Options();
            Parallel.For(0, dstH, po, y => {
                int sy0 = Mathf.Clamp(Mathf.FloorToInt((float)(y / scale)), 0, srcH - 1);
                int sy1 = Mathf.Clamp(Mathf.CeilToInt((float)((float)(y + 1f) / scale)) - 1, sy0, srcH - 1);
                int rows = sy1 - sy0 + 1;
                Color32* outRow = dst + (long)y * dstW;
                for (int x = 0; x < dstW; x++) {
                    int sx0 = cols[2 * x], sx1 = cols[2 * x + 1];
                    int n = sx1 - sx0 + 1;
                    // 足す画素の数(範囲は空にならないので 1 以上)。1 チャンネルの合計は 255 × count 以下なので、それが int に
                    // 収まるときは int で足す(商は long で足したときと同じ)。収まらない大きなブロックは long で足す。
                    long count = (long)rows * n;
                    if (count <= int.MaxValue / 255) {
                        int r = 0, g = 0, b = 0, a = 0;
                        for (int ky = sy0; ky <= sy1; ky++) {
                            byte* p = (byte*)(src + ((y0 + ky) * srcStride + x0 + sx0));
                            byte* end = p + n * 4;
                            for (; p < end; p += 4) {
                                r += p[0];
                                g += p[1];
                                b += p[2];
                                a += p[3];
                            }
                        }
                        int c = (int)count;
                        outRow[x] = new Color32((byte)(r / c), (byte)(g / c), (byte)(b / c), (byte)(a / c));
                    } else {
                        long r = 0, g = 0, b = 0, a = 0;
                        for (int ky = sy0; ky <= sy1; ky++) {
                            byte* p = (byte*)(src + ((y0 + ky) * srcStride + x0 + sx0));
                            byte* end = p + (long)n * 4;
                            for (; p < end; p += 4) {
                                r += p[0];
                                g += p[1];
                                b += p[2];
                                a += p[3];
                            }
                        }
                        outRow[x] = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), (byte)(a / count));
                    }
                }
            });
        }
    }
}
