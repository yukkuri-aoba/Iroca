// 実 Unity DLL を参照して PixelProcessor を Unity なしで実行する CLI ハーネス。
// Code/ と同一アセンブリにコンパイルされるので internal にアクセスできる。
using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using UnityEngine;

namespace Iroca {
    // ─── --zones <json> 用の簡易設定 DTO(System.Text.Json, Unity 非依存) ───
    // Python(headless_io.write_zones_json)が組み立てるフラットなスキーマ。色は [r,g,b] 0..1。
    // 欠落フィールドは既定値(=従来 Harness のハードコード値)にフォールバックする。
    internal sealed class ZonesConfig {
        public List<ZoneCfg> zones { get; set; } = new List<ZoneCfg>();
        public SettingsCfg settings { get; set; } = new SettingsCfg();
    }

    // 既定値は ZonesJsonDefaults が唯一の正。ここにリテラルを書き戻さないこと
    // (IrocaAutomation.ZoneDto と乖離し、テストが製品でない挙動を測る事故になる)。
    internal sealed class ZoneCfg {
        public string name { get; set; } = ZonesJsonDefaults.Name;
        public float[] sample { get; set; } = ZonesJsonDefaults.NewSample();
        // 追加スポイト（マルチサンプル選択）。各要素は [r,g,b] 0..1。未指定=null=単一サンプル。
        // ★ハーネス専用フィールド★ — 製品側 ZoneDto には対応が無い。UnityEngine.JsonUtility が
        // 配列の配列(float[][])をデシリアライズできないため製品 DTO では表現できず、
        // ColorZone.extraSamples は本来 ZoneAutoTuner が自動生成するもので JSON 入力を想定しない。
        // 現在どのテストからも使われていない。test_zones_schema_parity.py の除外リスト参照。
        public float[][] samples { get; set; } = null;
        public float[] target { get; set; } = ZonesJsonDefaults.NewTarget();
        // 塗る範囲の選び方。"classic" / "material"。空・省略 = 新しく作るゾーンの既定(SelectionDefaults.ForNewZones。
        // 環境変数 IROCA_MATERIAL_SELECTION で替わる。Main の説明)。
        public string selectionMethod { get; set; } = ZonesJsonDefaults.SelectionMethod;
        public float tolerance { get; set; } = ZonesJsonDefaults.Tolerance;
        public float valueBlend { get; set; } = ZonesJsonDefaults.ValueBlend;
        public float edgeSoftness { get; set; } = ZonesJsonDefaults.EdgeSoftness;
        public float saturationStrictness { get; set; } = ZonesJsonDefaults.SaturationStrictness;
        public float saturationGuard { get; set; } = ZonesJsonDefaults.SaturationGuard;
        public float chromaThreshold { get; set; } = ZonesJsonDefaults.ChromaThreshold;
        public float shadowDesaturation { get; set; } = ZonesJsonDefaults.ShadowDesaturation;
        public float shadowForgivenessSatMin { get; set; } = ZonesJsonDefaults.ShadowForgivenessSatMin;
        public float shadowValueFloor { get; set; } = ZonesJsonDefaults.ShadowValueFloor;
        public float partSatCeiling { get; set; } = ZonesJsonDefaults.PartSatCeiling;
        public float partHueBand { get; set; } = ZonesJsonDefaults.PartHueBand;
        public float chromaCeiling { get; set; } = ZonesJsonDefaults.ChromaCeiling;
        public float holeFillMargin { get; set; } = ZonesJsonDefaults.HoleFillMargin;
        public float matchCutoff { get; set; } = ZonesJsonDefaults.MatchCutoff;
        public float outputSaturation { get; set; } = ZonesJsonDefaults.OutputSaturation;
        public bool highlightRecovery { get; set; } = ZonesJsonDefaults.HighlightRecovery;
        public bool highlightBandExpand { get; set; } = ZonesJsonDefaults.HighlightBandExpand;
        public bool applyHighlightWash { get; set; } = ZonesJsonDefaults.ApplyHighlightWash;
        public bool autoHighlightSample { get; set; } = ZonesJsonDefaults.AutoHighlightSample;
        public bool autoRecolorAnchor { get; set; } = ZonesJsonDefaults.AutoRecolorAnchor;
        public int layerIndex { get; set; } = ZonesJsonDefaults.LayerIndex;
        // 連続領域モード(連結成分アンカリング)。seedUV=[u,v] は任意の上書きシード
        // (未指定=null=自動アンカリング)。
        public bool useFloodFill { get; set; } = ZonesJsonDefaults.UseFloodFill;
        public float[] seedUV { get; set; } = null;
        // スポイト位置 [u,v](未指定=null=位置なし)。自動調整の証拠はハーネスでは evidenceMask で
        // 渡すので、ここでは「この位置を含む連結成分は包絡ゲートで落とさない」ためにだけ効く。
        public float[] sampleUV { get; set; } = null;
        // 新しい選択(selectionMethod = material)だけが読む、素材を絞る値(ColorZone の同じ名前の項目。自動調整が作る)。
        // 省略・空 = 無し。
        public float[] materialTube { get; set; } = null;
        public int[] materialSeenColors { get; set; } = null;
        public int[] materialSpreadColors { get; set; } = null;
        // ゾーン別の含めるマスク(raw ファイルパス, [int32 w][int32 h][w*h bytes], 1=含める)。
        // 寸法は mask.raw と一致必須。未指定=null=含めるマスクなし。
        // ★ハーネス専用フィールド★ — 製品の含めるマスクは MaskFileStore / プリセット経由で、
        // zones JSON 経路(MCP/batchmode)は v1 でマスク自体を適用しない(IrocaAutomation の警告参照)。
        // テストから含めるマスク経路を駆動するための入力。test_zones_schema_parity.py の
        // HARNESS_ONLY 参照。
        public string includeMask { get; set; } = null;
        // ゾーン別の除外マスク(raw ファイルパス、形式・寸法制約は includeMask と同じ。1=除外)。
        // ★ハーネス専用フィールド★ — 製品ではマスクは MaskFileStore/セッション経由で zones JSON に
        // 載らない。再現ケース(repro_cases)とテストが MaskSnapshot.zones(ゾーン別除外)経路を
        // 駆動するための入力。
        public string excludeMask { get; set; } = null;
        // 自動調整の証拠マスク(raw ファイルパス、形式は includeMask と同じ。1=このゾーンの素材)。
        // ★ハーネス専用フィールド★ — 製品では AI マスク提案のセグメントが UI 経由で
        // ZoneAutoTuner.AnalyzeWithEvidence へ渡る想定で、zones JSON には載らない。
        // --autotune のときだけ解釈され、証拠つき導出(セグメント教師)を駆動する。
        // 通常実行(選択・再着色)には一切影響しない。
        public string evidenceMask { get; set; } = null;
    }

    internal sealed class SettingsCfg {
        public float edgeFeather { get; set; } = ZonesJsonDefaults.EdgeFeather;
        public int antiAliasCleanup { get; set; } = ZonesJsonDefaults.AntiAliasCleanup;
        public int holeFillPasses { get; set; } = ZonesJsonDefaults.HoleFillPasses;
        public int holeFillMinNeighbors { get; set; } = ZonesJsonDefaults.HoleFillMinNeighbors;
        public float relaxedSatMin { get; set; } = ZonesJsonDefaults.RelaxedSatMin;
        public float relaxedSatRamp { get; set; } = ZonesJsonDefaults.RelaxedSatRamp;
        public bool useDecontamination { get; set; } = ZonesJsonDefaults.UseDecontamination;
        public int decontaminationRadius { get; set; } = ZonesJsonDefaults.DecontaminationRadius;

        // 製品と同じ RecolorSettings へ写す（ProcessPixelsArray の入口はこれだけ）。
        public RecolorSettings ToRecolorSettings() => new RecolorSettings(
            edgeFeather, antiAliasCleanup,
            holeFillPasses, holeFillMinNeighbors,
            relaxedSatMin, relaxedSatRamp,
            useDecontamination, decontaminationRadius);
    }

    // ─── --batch <json> 用 DTO ───
    // 同じテクスチャに対する複数ケースを 1 プロセスで処理するための入れ物。
    // 1 ケースごとに dotnet を起動すると、起動 + 入力 raw の読み直し(4096² で 64MB)が
    // ケース数ぶん積み上がる。回帰スイートは同じテクスチャを 5 色ぶん回すのでそこが丸損だった。
    // 処理そのものは単発実行と同じ ProcessZones() を通す(経路を分岐させない)。
    internal sealed class BatchCase {
        public string zones { get; set; }
        public string @out { get; set; }
        // 布の場所の raw(--cloth-area と同じ形式)。省略 = 無し。
        public string clothArea { get; set; } = null;
    }

    internal sealed class BatchConfig {
        public string input { get; set; }
        public string mask { get; set; }
        public List<BatchCase> cases { get; set; } = new List<BatchCase>();
        // true なら、製品のプレビューと同じく選択の結果をケース間で使い回す(SelectionCache を持ち越し、
        // 設定の中で同じ位置のゾーンを同じゾーンとみなす。製品で 1 つのゾーンの色や名前を変えても id が変わらない
        // のと同じ)。使えるかどうかは選択の鍵の一致で決まるので、どのゾーンを同じとみなしても結果は変わらない。
        // 回帰の 5 色ケースは変更先の色(とゾーン名)だけが違い、選択は同じなので、毎ケース一から計算していた分が省ける。出力が単発実行とビット一致することは
        // dev_safe の test_harness_batch_parity が見る(使い回しの正しさは製品の契約で、test_session_state も見る)。
        // 既定は false(性能計測などで、ケースごとに選択から測りたい呼び出しのため)。
        public bool shareSelection { get; set; }
    }

    // ─── --session <json> 用 DTO ───
    // 連続適用セッション(設定変更・マスク塗り・ゾーン追加の往復)の再現。--batch と違い
    // ステップ間で SelectionCache を持ち越す(製品 PreviewView の _selectionCache 相当)。
    internal sealed class SessionStep {
        public string zones { get; set; }
        public string mask { get; set; }
        // 布の場所の raw(--cloth-area と同じ形式)。省略 = 無し。手ごとに違ってよい(ウィンドウでは、クリックの後に届く)。
        public string clothArea { get; set; }
        public string @out { get; set; }
        // true なら、確定ではなく操作中のコマ(ドラッグ中の追従)として処理する。出力は縮小寸法(ProxyMaxSize)。
        public bool drag { get; set; }
    }

    internal sealed class SessionConfig {
        public string input { get; set; }
        public List<SessionStep> steps { get; set; } = new List<SessionStep>();
    }

    internal static partial class Harness {
        private static (int w, int h, byte[] payload) ReadRaw(string path, int bpp) {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var br = new BinaryReader(fs);
            int w = br.ReadInt32();
            int h = br.ReadInt32();
            byte[] payload = br.ReadBytes(w * h * bpp);
            return (w, h, payload);
        }

        // ─── raw 規約([int32 w][int32 h][payload]、行 0 = 下端)の読み書き ───
        // 画像は RGBA 4 バイト/画素、マスクは 1 バイト/画素(非 0 = true)。
        // 寸法の検査が要る呼び出し元は ReadRaw で読んで検査してから ToColor32 / ToBoolMask へ渡す。
        //
        // 速い道(2026-11-25): 画素・マスクを 1 要素ずつ詰め直さず、配列のバイト列へそのまま写す(4K の読み書きで数百 ms かかっていた)。
        // 書くバイト列・作る値は 1 要素ずつの道と同じ。長さが足りない・寸法が負などの異常な入力は、例外の種類と出る所を今と同じに
        // するため、1 要素ずつの道(…Slow)へ回す。

        // Color32 が r,g,b,a の順の 4 バイトなら true(UnityEngine の Color32 は明示レイアウト。違えば 1 画素ずつの道を使う)。
        private static readonly bool s_color32IsRgbaBytes = CheckColor32Layout();

        private static bool CheckColor32Layout() {
            if (System.Runtime.CompilerServices.Unsafe.SizeOf<Color32>() != 4) {
                return false;
            }
            var probe = new[] { new Color32(1, 2, 3, 4) };
            var b = System.Runtime.InteropServices.MemoryMarshal.AsBytes(probe.AsSpan());
            return b[0] == 1 && b[1] == 2 && b[2] == 3 && b[3] == 4;
        }

        // bool のバイト列が 0/1 だけか(0/1 以外のバイトが bool に入ると mask[a] != mask[b] の比較が狂うので、そのときは写さない)。
        private static bool IsZeroOne(ReadOnlySpan<byte> bytes) => bytes.IndexOfAnyExcept((byte)0, (byte)1) < 0;

        private static Color32[] ToColor32(byte[] rgba, int len) {
            if (!s_color32IsRgbaBytes || len < 0 || rgba == null || rgba.Length < (long)len * 4) {
                return ToColor32Slow(rgba, len);
            }
            var pixels = new Color32[len];
            rgba.AsSpan(0, len * 4).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()));
            return pixels;
        }

        private static Color32[] ToColor32Slow(byte[] rgba, int len) {
            var pixels = new Color32[len];
            for (int i = 0; i < len; i++) {
                pixels[i] = new Color32(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]);
            }
            return pixels;
        }

        private static (int w, int h, Color32[] pixels) ReadRgbaRaw(string path) {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var br = new BinaryReader(fs);
            int w = br.ReadInt32();
            int h = br.ReadInt32();
            int len = w * h;
            int count = len * 4;
            // 寸法が負・桁あふれ・Color32 の並びが違うときは、今の道(ReadBytes → 1 画素ずつ)のまま読む。
            if (!s_color32IsRgbaBytes || w < 0 || h < 0 || (long)w * h * 4 != count) {
                return (w, h, ToColor32Slow(br.ReadBytes(count), len));
            }
            // BinaryReader.ReadInt32 は 4 バイトずつだけ読む(先読みしない)ので、続きは fs からそのまま読める。
            var pixels = new Color32[len];
            var span = System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan());
            int read = 0;
            while (read < count) {
                int n = fs.Read(span.Slice(read));
                if (n <= 0) {
                    break;
                }
                read += n;
            }
            if (read < count) {
                // 画素が足りない: 今の道と同じく、読めた分から 1 画素ずつ詰めて同じ例外を出す。
                return (w, h, ToColor32Slow(span.Slice(0, read).ToArray(), len));
            }
            return (w, h, pixels);
        }

        private static bool[] ToBoolMask(byte[] bytes, int len) {
            if (len < 0 || bytes == null || bytes.Length < len || !IsZeroOne(bytes.AsSpan(0, len))) {
                return ToBoolMaskSlow(bytes, len);
            }
            var mask = new bool[len];
            bytes.AsSpan(0, len).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(mask.AsSpan()));
            return mask;
        }

        private static bool[] ToBoolMaskSlow(byte[] bytes, int len) {
            var mask = new bool[len];
            for (int i = 0; i < mask.Length; i++) {
                mask[i] = bytes[i] != 0;
            }
            return mask;
        }

        private static (int w, int h, bool[] mask) ReadMaskRaw(string path) {
            var (w, h, bytes) = ReadRaw(path, 1);
            return (w, h, ToBoolMask(bytes, w * h));
        }

        private static void WriteMaskRaw(string path, int w, int h, bool[] mask) {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);
            bw.Write(w); bw.Write(h);
            int len = w * h;
            if (len >= 0 && mask != null && mask.Length >= len) {
                var src = System.Runtime.InteropServices.MemoryMarshal.AsBytes(mask.AsSpan(0, len));
                // bool[] は普通 0/1 だが、ネイティブから写した配列に 0/1 以外が入りうる(今の道は非 0 を 1 にして書く)。
                if (IsZeroOne(src)) {
                    bw.Write(src);
                    return;
                }
            }
            var bytes = new byte[len];
            for (int i = 0; i < bytes.Length; i++) {
                bytes[i] = mask[i] ? (byte)1 : (byte)0;
            }
            bw.Write(bytes);
        }

        // --zones / --batch / --session の JSON はキーの大文字小文字を区別せずに読む。
        private static readonly JsonSerializerOptions CaseInsensitiveJson =
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private static unsafe int RunUvCharts(string dumpPath, string textureKey, int w, int h, string outPrefix) {
            using var doc = JsonDocument.Parse(File.ReadAllText(dumpPath));
            if (!doc.RootElement.TryGetProperty(textureKey, out var entry)) {
                Console.Error.WriteLine("uvcharts: texture key not found: " + textureKey);
                return 2;
            }
            var sources = new List<UvChartSource>();
            foreach (var s in entry.GetProperty("slots").EnumerateArray()) {
                if (!s.GetProperty("isMain").GetBoolean() || !s.TryGetProperty("tris", out var tris)) {
                    continue;
                }
                var uvFlat = new List<float>();
                foreach (var v in s.GetProperty("uv").EnumerateArray()) {
                    uvFlat.Add(v.GetSingle());
                }
                var uv = new Vector2[uvFlat.Count / 2];
                for (int i = 0; i < uv.Length; i++) {
                    uv[i] = new Vector2(uvFlat[i * 2], uvFlat[i * 2 + 1]);
                }
                var triList = new List<int>();
                foreach (var t in tris.EnumerateArray()) {
                    triList.Add(t.GetInt32());
                }
                var sc = s.GetProperty("scale");
                var of = s.GetProperty("offset");
                sources.Add(new UvChartSource {
                    name = s.GetProperty("renderer").GetString(),
                    uv = uv,
                    triangles = triList.ToArray(),
                    scale = new Vector2(sc[0].GetSingle(), sc[1].GetSingle()),
                    offset = new Vector2(of[0].GetSingle(), of[1].GetSingle()),
                });
            }
            var sw = Stopwatch.StartNew();
            using var map = UvChartMap.Build(w, h, sources);
            long buildMs = sw.ElapsedMilliseconds;
            sw.Restart();
            map.AssignPadding();
            long padMs = sw.ElapsedMilliseconds;

            void WriteInts(string path, int* data) {
                using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
                using var bw = new BinaryWriter(fs);
                bw.Write(w); bw.Write(h);
                bw.Write(new ReadOnlySpan<byte>(data, w * h * sizeof(int)));
            }
            WriteInts(outPrefix + "_raster.raw", map.Raster);
            WriteInts(outPrefix + "_owner.raw", map.Owner);
            WriteInts(outPrefix + "_dist.raw", map.OwnerDistance);
            // 布の場所(島の中)と、その保存の文字列。
            sw.Restart();
            NativeBitMask cloth = UvIslands.Cover(w, h, sources, default);
            long clothMs = sw.ElapsedMilliseconds;
            string clothText = ClothAreaCodec.Encode(cloth);
            NativeBitMask read = ClothAreaCodec.Decode(clothText);
            bool clothSame = cloth != null && read != null && cloth.ToWords().AsSpan().SequenceEqual(read.ToWords());
            if (cloth != null) {
                var inside = new bool[w * h];
                for (int i = 0; i < inside.Length; i++) {
                    inside[i] = cloth.Get(i);
                }
                WriteMaskRaw(outPrefix + "_cloth.raw", w, h, inside);
            }
            cloth?.Release();
            read?.Release();
            var names = new List<string>();
            foreach (var s in sources) {
                names.Add(s.name);
            }
            Console.WriteLine("UVCHARTS " + JsonSerializer.Serialize(new {
                charts = map.ChartCount,
                chartSource = map.ChartSource,
                sources = names,
                paddingRadius = map.DefaultPaddingRadius,
                buildMs,
                padMs,
                clothMs,
                clothChars = clothText.Length,
                clothSame,
            }));
            return 0;
        }

        private static Color Col(float[] c) =>
            new Color(c != null && c.Length > 0 ? c[0] : 0f,
                      c != null && c.Length > 1 ? c[1] : 0f,
                      c != null && c.Length > 2 ? c[2] : 0f, 1f);

        private static List<Color> BuildExtraSamples(float[][] samples) {
            var list = new List<Color>();
            if (samples != null) {
                foreach (var s in samples) {
                    if (s != null && s.Length >= 3) {
                        list.Add(Col(s));
                    }
                }
            }
            return list;
        }

        private static ColorZone BuildZone(ZoneCfg z) {
            var zone = new ColorZone {
                name = z.name,
                enabled = true,
                mode = SelectionMode.ColorPick,
                selectionMethod = SelectionDefaults.Parse(z.selectionMethod),
                sampleColor = Col(z.sample),
                extraSamples = BuildExtraSamples(z.samples),
                targetColor = Col(z.target),
                tolerance = z.tolerance,
                valueBlend = z.valueBlend,
                edgeSoftness = z.edgeSoftness,
                saturationStrictness = z.saturationStrictness,
                saturationGuard = z.saturationGuard,
                chromaThreshold = z.chromaThreshold,
                highlightRecovery = z.highlightRecovery,
                highlightBandExpand = z.highlightBandExpand,
                applyHighlightWash = z.applyHighlightWash,
                autoHighlightSample = z.autoHighlightSample,
                autoRecolorAnchor = z.autoRecolorAnchor,
                outputSaturation = z.outputSaturation,
                shadowDesaturation = z.shadowDesaturation,
                shadowForgivenessSatMin = z.shadowForgivenessSatMin,
                shadowValueFloor = z.shadowValueFloor,
                partSatCeiling = z.partSatCeiling,
                partHueBand = z.partHueBand,
                chromaCeiling = z.chromaCeiling,
                holeFillMargin = z.holeFillMargin,
                matchCutoff = z.matchCutoff,
                layerIndex = z.layerIndex,
                useFloodFill = z.useFloodFill,
                seedUV = (z.seedUV != null && z.seedUV.Length >= 2)
                    ? new Vector2(z.seedUV[0], z.seedUV[1]) : new Vector2(-1f, -1f),
                sampleUV = (z.sampleUV != null && z.sampleUV.Length >= 2)
                    ? new Vector2(z.sampleUV[0], z.sampleUV[1]) : new Vector2(-1f, -1f),
                materialTube = z.materialTube?.Length > 0 ? z.materialTube : null,
                materialSeenColors = z.materialSeenColors?.Length > 0 ? z.materialSeenColors : null,
                materialSpreadColors = z.materialSpreadColors?.Length > 0 ? z.materialSpreadColors : null,
            };
            zone.EnsureId();
            return zone;
        }

        // ─── --serve: 常駐して依頼を続けて処理する(2026-11-11) ───
        // テストは 1 周でハーネスを約 1000 回起動し、起動の固定費(16 画素の入力でも 1 回約 0.14 秒)が積み上がっていた。
        // 標準入力から 1 行 1 件の依頼 {"args": [...]} を読み、同じプロセスの Main(args) にそのまま流して、
        // 1 行の応答 {"rc": 終了コード, "out": 標準出力, "err": 標準エラー, "fatal": 続けられないか} を標準出力へ返す。
        // 依頼ごとに、単発の起動に近い状態へ戻す:
        //   - Console の出力はその依頼の分だけを集める(依頼の外の書き込みは捨てる)。
        //   - 依頼が書き換えうる大域の設定(並列度の上書き・色の表を使わない)を依頼の前の値へ戻す。
        //   - 作業配列のプールと色の表のキャッシュを空にする(ReleaseWorkBuffers。単発の起動はどちらも空で始まる)。
        // 例外で終わった依頼は、単発の起動の「処理されない例外」と同じ終了コード(0xE0434352)と文を返し、状態が
        // 壊れているかもしれないので、そこでプロセスを終える(呼び手は次の依頼で起動し直す)。
        // 自己検査のモード(--nativememselftest など)は、ヒープの外の確保の数を起動からの絶対値で確かめるので受けない
        // (呼び手は単発で起動する。ここでは 64 を返す)。出力が単発の起動とビット一致することは dev_safe の
        // test_harness_server が見る。呼び手は dev_safe の headless_io.run(pytest の中で IROCA_HARNESS_SERVER=1 のとき)。
        private static readonly HashSet<string> s_unservedModes = new HashSet<string> {
            "--serve", "--selkey-audit", "--previewselftest", "--previewdump",
            "--nativememselftest", "--maskcodecselftest", "--bitmaskselftest", "--regionselftest",
        };

        private const int UnservedExitCode = 64;
        private const int UnhandledExceptionExitCode = unchecked((int)0xE0434352);

        private static int RunServe() {
            var utf8 = new System.Text.UTF8Encoding(false);
            var protocolOut = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
            var input = new StreamReader(Console.OpenStandardInput(), utf8);
            // 依頼の外で書かれたもの(後片付けのスレッドなど)が応答の行に混ざらないよう、ふだんは捨てる
            Console.SetOut(TextWriter.Null);
            Console.SetError(TextWriter.Null);
            string line;
            while ((line = input.ReadLine()) != null) {
                if (line.Length == 0) {
                    continue;
                }
                string[] reqArgs;
                using (var doc = JsonDocument.Parse(line)) {
                    var list = new List<string>();
                    foreach (var a in doc.RootElement.GetProperty("args").EnumerateArray()) {
                        list.Add(a.GetString());
                    }
                    reqArgs = list.ToArray();
                }
                if (reqArgs.Length >= 1 && s_unservedModes.Contains(reqArgs[0])) {
                    protocolOut.WriteLine(JsonSerializer.Serialize(new {
                        rc = UnservedExitCode, @out = "", err = "not served: " + reqArgs[0], fatal = false,
                    }));
                    continue;
                }
                var outBuf = new StringWriter();
                var errBuf = new StringWriter();
                int parallelism = DebugCaptureHooks.ParallelismOverride;
                bool disablePalette = DebugCaptureHooks.DisablePalette;
                Console.SetOut(TextWriter.Synchronized(outBuf));
                Console.SetError(TextWriter.Synchronized(errBuf));
                int rc;
                bool fatal = false;
                try {
                    rc = Main(reqArgs);
                } catch (Exception ex) {
                    rc = UnhandledExceptionExitCode;
                    Console.Error.WriteLine("Unhandled exception. " + ex);
                    fatal = true;
                } finally {
                    Console.Out.Flush();
                    Console.Error.Flush();
                    Console.SetOut(TextWriter.Null);
                    Console.SetError(TextWriter.Null);
                    DebugCaptureHooks.ParallelismOverride = parallelism;
                    DebugCaptureHooks.DisablePalette = disablePalette;
                    // 計測の内訳を出す口(--zones・--session が購読する)を外す。外さないと依頼のたびに購読が重なり、
                    // 次の依頼で PHASE の行が重複して出ていた(2026-11-25)。購読していない依頼では何もしない。
                    DebugCaptureHooks.OnPerfReport -= WritePerfPhases;
                }
                // 応答は後片付けの前に返す(呼び手を後片付けの間待たせない。2026-11-25)。応答の中身は上の finally までで
                // そろっていて、後片付けの間の Console は捨て先(TextWriter.Null)なので、応答は変わらない。
                protocolOut.WriteLine(JsonSerializer.Serialize(new {
                    rc, @out = outBuf.ToString(), err = errBuf.ToString(), fatal,
                }));
                if (fatal) {
                    return 1;
                }
                // 次の依頼を読むのはこの後なので、次の依頼は今までどおり後片付けが済んだ状態から始まる。
                PixelProcessor.ReleaseWorkBuffers();
                // 依頼の間に大きい配列(4096² で 64MB 級)を持ち越さない(常駐の分だけワーカーのメモリが増えないように)
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                    System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
            }
            return 0;
        }

        public static int Main(string[] args) {
            // --explain <dir>(理由の画像。Harness.Explain.cs)は、どの入口とも一緒に使えるようにここで抜く。
            args = TakeExplainArgs(args);
            // IROCA_MATERIAL_SELECTION: 選び方を書いていないゾーン(zones JSON・--oneshot・--script が作るゾーン)の選び方。
            // "1" = material(新しい選択)・"0" = classic(旧い選択)。未設定なら製品の既定(SelectionDefaults.ForNewZones)のまま。
            // 常駐(--serve)でもプロセスの間ずっと効くよう、入口を分ける前に読む(常駐の鍵は環境変数ごとなので、旧と新の常駐は別のプロセス)。
            string selection = Environment.GetEnvironmentVariable("IROCA_MATERIAL_SELECTION");
            if (selection == "1") {
                SelectionDefaults.ForNewZones = SelectionMethod.Material;
            } else if (selection == "0") {
                SelectionDefaults.ForNewZones = SelectionMethod.Classic;
            } else if (!string.IsNullOrEmpty(selection)) {
                // 書き間違いを既定として測らない。
                Console.Error.WriteLine($"IROCA_MATERIAL_SELECTION は \"0\" か \"1\"(渡された値: \"{selection}\")");
                return 2;
            }
            if (Environment.GetEnvironmentVariable("IROCA_TINT") == "0") {
                DebugCaptureHooks.Tint = false;
            }
            if (Environment.GetEnvironmentVariable("IROCA_EVIDENCE_NEUTRAL_GUARD") == "0") {
                DebugCaptureHooks.EvidenceNeutralGuardOn = false;
            }
            string widenTube = Environment.GetEnvironmentVariable("IROCA_WIDEN_TUBE");
            if (widenTube == "0") {
                DebugCaptureHooks.WidenTubeMode = 0;
            }
            // --serve: 1 行 1 件の依頼を同じプロセスで続けて処理する(テストの起動の固定費を省く。RunServe の説明)。
            if (args.Length == 1 && args[0] == "--serve") {
                return RunServe();
            }

            // 並列テスト実行時にスレッド数を絞れるようにする(既定=未設定=製品と同じ
            // CoreParallelism.Default)。設定したときだけ効くので、通常実行の挙動は変わらない。
            // 2026-11-25 まで、この読み込みは --sam-propose・--oneshot・--script の分岐より後にあり、ワンショット系は
            // 並列のテストでも既定のスレッド数(コア数 − 2)で走っていた。
            var threadsEnv = Environment.GetEnvironmentVariable("IROCA_HARNESS_THREADS");
            if (!string.IsNullOrEmpty(threadsEnv)
                && int.TryParse(threadsEnv, out int threads) && threads > 0) {
                DebugCaptureHooks.ParallelismOverride = threads;
            }

            // IROCA_NO_PALETTE=1: 色の表を作らず、全部の段を画素ごとの計算で回す(色の表あり・なしの
            // パリティ検査用。scripts/golden/test_palette_parity.py)。設定したときだけ効く。
            if (Environment.GetEnvironmentVariable("IROCA_NO_PALETTE") == "1") {
                DebugCaptureHooks.DisablePalette = true;
            }

            // --stagememo-audit <spec.json>: 段の控え(0.5.0 の E1)の鍵の漏れの検査(Harness.StageMemoAudit.cs)。
            if (args.Length >= 2 && args[0] == "--stagememo-audit") {
                return RunStageMemoAudit(args[1]);
            }

            // --selkey-audit: 入力画像不要の特別モード(選択キャッシュキーの網羅性監査)。
            if (args.Length >= 1 && args[0] == "--selkey-audit") {
                return RunSelectionKeyAudit();
            }

            // --previewselftest: 入力画像不要。RecolorPreview(自動化の目視検証パネル/メトリクス)を
            // 合成 before/after で実 C# 実行し、既知の不変量を検証する。
            if (args.Length >= 1 && args[0] == "--previewselftest") {
                return RunPreviewSelfTest();
            }

            // --previewdump: 入力画像不要。RecolorPreview の指標と比較パネルの要約を大きめの合成入力で出す(基準との突き合わせ用)。
            if (args.Length >= 1 && args[0] == "--previewdump") {
                return RunPreviewDump();
            }

            // --nativememselftest: 入力画像不要。Mono のヒープの外に置いた作業配列・色の表が、処理の後に
            // ReleaseWorkBuffers で全部解放されるか(参照の数え漏れ・返し忘れが無いか)を確かめる。
            if (args.Length >= 1 && args[0] == "--nativememselftest") {
                return RunNativeMemorySelfTest();
            }

            // --maskcodecselftest: 入力画像不要。保存形式のマスクの書き込み・展開と、展開のときに中身の同じマスクは
            // 前の配列をそのまま使う規則(Undo/Redo の書き戻し)を確かめる。
            if (args.Length >= 1 && args[0] == "--maskcodecselftest") {
                return RunMaskCodecSelfTest();
            }

            // --bitmaskselftest: 入力画像不要。ヒープの外の 1 画素 1 ビットのマスク(NativeBitMask)と、保存形式(RLE)との
            // 直接の変換が、bool[] を経由する変換と同じ結果になるか。参照の数と書く前の写しの決まりも。
            if (args.Length >= 1 && args[0] == "--bitmaskselftest") {
                return RunBitMaskSelfTest();
            }

            // --regionselftest: 入力画像不要。新しい選択(T5)の領域の地図(RegionMap)を合成画像で作り、平塗り・縁の混色・グラデの帯・
            // 透明に囲まれた島・細い線の扱いと、ヒープの外のメモリが返ることを確かめる(Harness.Regions.cs)。
            if (args.Length >= 1 && args[0] == "--regionselftest") {
                return RunRegionSelfTest();
            }

            // --regions <in.raw> <outPrefix> [stepMax widthMax minArea]: 領域の地図を実 C# で作って書き出す
            // (<outPrefix>_labels.raw は int32、_mix.raw は 1 バイト、_regions.bin・_adj.bin・_info.json)。
            // --regiontable <in.raw> <cases.json> <outDir>: 領域の表の書き出し(Harness.RegionTable.cs)。
            if (args.Length >= 2 && args[0] == "--fliptest") {
                return RunFlipTest(args);
            }
            if (args.Length >= 4 && args[0] == "--regiontable") {
                return RunRegionTable(args);
            }
            if (args.Length >= 3 && args[0] == "--regions") {
                return RunRegions(args);
            }

            // --sam-propose: AI 提案 1 クリック分を、製品と同じ段取り(SamProposalFlow)と後処理で作る。推論は onnxruntime の CPU
            // (OrtSamInference)。引数と出力は SamPropose.cs の説明。
            if (args.Length >= 1 && args[0] == "--sam-propose") {
                return SamProposeMode.Run(args);
            }

            // --oneshot: 窓のワンショット(スポイト → 自動調整(証拠の提案・漏れの確かめ) → 外す範囲をゾーンの除外へ → 塗る)を、
            // 製品と同じ段取り(AutoTuneFlow・SamProposalFlow)で回す。推論は onnxruntime。引数と出力は Harness.Oneshot.cs の説明。
            if (args.Length >= 1 && args[0] == "--oneshot") {
                return RunOneshot(args);
            }

            // --script: 窓の操作の列(スポイト・塗り先・自動調整・右クリックの範囲の操作・許容範囲)を、窓と同じ部品で再生する。
            // 引数と出力は Harness.Oneshot.cs の説明。
            if (args.Length >= 1 && args[0] == "--script") {
                return RunScript(args);
            }

            // --samops-*: AI マスク提案の純計算層(SamImageOps/SamCoordMapper/SamMaskPostprocess/
            // MaskRle)を実 C# で駆動し、pytest の NumPy リファレンスと突き合わせる決定的検証モード。
            if (args.Length >= 1 && args[0].StartsWith("--samops-", StringComparison.Ordinal)) {
                return RunSamOps(args);
            }

            // --previewcoords <rx> <ry> <rw> <rh> <sx> <sy> <texW> <texH>: 入力画像不要。
            // プレビュー座標変換(PreviewCoords: スポイト/シード/ペイント/AI クリックの単一の正)を
            // 実 C# で評価して uv・画素座標・スクリーン往復を出力する。v 反転の退行検証用。
            if (args.Length >= 9 && args[0] == "--previewcoords") {
                var ic = System.Globalization.CultureInfo.InvariantCulture;
                var rect = new Rect(
                    float.Parse(args[1], ic), float.Parse(args[2], ic),
                    float.Parse(args[3], ic), float.Parse(args[4], ic));
                var screen = new Vector2(float.Parse(args[5], ic), float.Parse(args[6], ic));
                int tw = int.Parse(args[7], ic), th = int.Parse(args[8], ic);
                var uv = PreviewCoords.ScreenToUv(screen, rect);
                PreviewCoords.UvToPixel(uv.x, uv.y, tw, th, out int px, out int py);
                var back = PreviewCoords.UvToScreen(uv, rect);
                Console.WriteLine(string.Format(ic,
                    "PREVIEWCOORDS {0:R} {1:R} {2} {3} {4:R} {5:R}",
                    uv.x, uv.y, px, py, back.x, back.y));
                return 0;
            }

            // --uvcharts <dump.json> <textureKey> <w> <h> <outPrefix>: 入力画像不要。UV ダンプ
            // (dev_safe の IrocaUvDump 形式)から UvChartMap を実 C# で作り、にじみ代を割り当てて
            // <outPrefix>_raster.raw / _owner.raw / _dist.raw(int32、行 0 = 下端)と要約 JSON を出す。
            if (args.Length >= 6 && args[0] == "--uvcharts") {
                return RunUvCharts(args[1], args[2], int.Parse(args[3]), int.Parse(args[4]), args[5]);
            }

            // --autotune-script: 製品の自動調整の段取り(AutoTuneFlow)を、AI の代わりに台本の提案で回す(golden の入口)。
            if (args.Length >= 1 && args[0] == "--autotune-script") {
                return RunAutoTuneScript(args);
            }
            // --leak-lines-grow: 漏れの確かめの線の段の「線のインクの模型」(ZoneAutoTuner.GrowLineInk)だけを回す(契約テストの入口)。
            if (args.Length >= 1 && args[0] == "--leak-lines-grow") {
                return RunLeakLinesGrow(args);
            }
            // --leak-probe / --leak-judge: 自動調整の後の漏れの確かめ(ZoneAutoTuner.Leak.cs)を、AI の提案を外から渡して回す。
            if (args.Length >= 1 && (args[0] == "--leak-probe" || args[0] == "--leak-judge")) {
                return RunLeak(args);
            }

            // --batch <json>: 同一入力・複数ゾーン設定をまとめて処理する(テスト実行の高速化)。
            if (args.Length >= 2 && args[0] == "--batch") {
                return RunBatch(args[1]);
            }

            // --session <json>: 連続適用セッション(SelectionCache をステップ間で持ち越す)。
            if (args.Length >= 2 && args[0] == "--session") {
                return RunSession(args[1]);
            }

            if (args.Length < 3) {
                Console.Error.WriteLine("usage: Harness <in.raw RGBA> <mask.raw 1=exclude> <out.raw RGBA> "
                    + "[sampleR sampleG sampleB targetR targetG targetB tolerance | --zones zones.json] | --selkey-audit");
                return 2;
            }
            string inPath = args[0], maskPath = args[1], outPath = args[2];

            // 未知の引数は黙って無視せず失敗させる。過去、パーサの無い --matchDistance が
            // 渡され続け、A/B 計測が同条件を 2 回測る「死にノブ」事故があった
            // (dev_safe/docs/oklab_matching_conclusion.md)。フラグを増やしたらここにも足すこと。
            for (int i = 3; i < args.Length; i++) {
                switch (args[i]) {
                    case "--zones": case "--stage": case "--cloth-area": i++; break;   // 値を 1 つ消費
                    case "--autotune": case "--selcache": case "--selcache-mask": case "--viastate": case "--proxy-from-full": case "--proxy-no-full": case "--proxy-first-call": break;
                    default:
                        // 後方互換の位置引数(sample/target/tolerance の数値 7 個)だけ許す。
                        if (i <= 9 && args.Length >= 10 && double.TryParse(
                                args[i], System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out _)) {
                            break;
                        }
                        Console.Error.WriteLine($"unknown arg: {args[i]}");
                        return 2;
                }
            }

            // --zones <path> があれば全ゾーン設定を JSON から読む(汎用パス)。
            string zonesPath = null;
            for (int i = 3; i < args.Length - 1; i++) {
                if (args[i] == "--zones") { zonesPath = args[i + 1]; break; }
            }

            // --autotune: 各ゾーンの (sample,target) から ZoneAutoTuner を no-mask で走らせ、
            // 導出パラメータを適用してから処理する（かんたんモードの自動実行を再現）。
            bool autotune = false;
            for (int i = 3; i < args.Length; i++) {
                if (args[i] == "--autotune") { autotune = true; break; }
            }

            // --stage proxy|full-display: 段階的リファインの表示画像を再現する検証モード。
            //   proxy        = ScheduleProxyPreview と同じ鎖（src→プロキシ縮小→処理→表示縮小）
            //   full-display = ScheduleFullPreview と同じ鎖（フル解像度処理→表示縮小）
            // どちらも出力は表示解像度（Preview.MaxSize フィット）。「ユーザーが操作中に見る絵」と
            // 「確定後に見る絵」を実 C# で取り出すためのモードで、通常実行（出力=フル解像度）の
            // 経路・出力は変えない。--batch では解釈しない（単発実行専用）。
            string stage = null;
            for (int i = 3; i < args.Length - 1; i++) {
                if (args[i] == "--stage") { stage = args[i + 1]; break; }
            }
            if (stage != null && stage != "proxy" && stage != "full-display") {
                Console.Error.WriteLine($"unknown --stage: {stage} (proxy|full-display)");
                return 2;
            }

            // --viastate: 非破壊ビルドと同じ入口(SessionRecolor.Apply)で処理する。ゾーン・設定・マスクを
            // 保存形式(IrocaSessionState + MaskState の RLE)へ詰め直してから流すので、raw マスク経路との
            // バイト一致で「保存形式を経由しても出力が変わらない」ことを検査できる。出力はフル解像度のみ。
            bool viaState = System.Array.IndexOf(args, "--viastate") >= 0;
            if (viaState && stage != null) {
                Console.Error.WriteLine("--viastate と --stage は併用できません");
                return 2;
            }

            // --cloth-area <raw>: 布の場所(テクスチャごと。形式・寸法は mask.raw と同じ。1 = UV の島の中)。
            // 製品の MaskSnapshot.clothArea。zones JSON には載らない。--viastate では保存形式(MaskState.clothArea)を通す。
            string clothPath = null;
            for (int i = 3; i < args.Length - 1; i++) {
                if (args[i] == "--cloth-area") { clothPath = args[i + 1]; break; }
            }
            var (w, h, pixels) = ReadRgbaRaw(inPath);

            var (mw, mh, common) = ReadMaskRaw(maskPath);
            // MaskSnapshot はヒープの外の層。autotune/exCount は下で bool[] common を使うので両方保持する。
            var masks = new MaskSnapshot { common = NativeBitMask.FromBools(common, mw, mh), width = mw, height = mh, zones = null };
            AttachClothArea(masks, clothPath);

            List<ColorZone> zoneList;
            SettingsCfg st;
            List<string> evidencePaths = null;
            if (zonesPath != null) {
                List<(string zoneId, string path, bool include)> zoneMasks;
                (zoneList, st, zoneMasks, evidencePaths) = LoadZones(zonesPath);
                AttachZoneMasks(masks, zoneMasks);
            } else {
                // 後方互換: 位置引数 sample/target/tolerance(無ければユーザー実設定 クリーム→黒, tol 0.32)。
                var z = new ZoneCfg {
                    name = "Bandana-Triangle",
                    sample = new[] { 252 / 255f, 247 / 255f, 243 / 255f },
                    target = new[] { 0f, 0f, 0f },
                    tolerance = 0.32f,
                };
                if (args.Length >= 10) {
                    z.sample = new[] { int.Parse(args[3]) / 255f, int.Parse(args[4]) / 255f, int.Parse(args[5]) / 255f };
                    z.target = new[] { int.Parse(args[6]) / 255f, int.Parse(args[7]) / 255f, int.Parse(args[8]) / 255f };
                    z.tolerance = float.Parse(args[9]);
                }
                st = new SettingsCfg();
                zoneList = new List<ColorZone> { BuildZone(z) };
            }

            // 自動調整: 各ゾーンの推奨値を導出して適用する（かんたんモード/手動 Auto-Tune 相当）。
            // 除外があれば実機 RunAutoTune と同様にマスクを渡す(マスク認識経路の検証用)。渡すのは製品
            // (AutoTuneService)と同じ「共通(mask.raw) ∪ そのゾーンの除外(zones JSON の excludeMask)」。
            // 2026-11-10 まで共通だけを渡していて、ゾーン別の除外が自動調整に効いていなかった。
            if (autotune) {
                // 解析が読む原本(ヒープの外。全ゾーンで同じ)。
                NativePixels autotuneSource = null;
                for (int zi = 0; zi < zoneList.Count; zi++) {
                    var z = zoneList[zi];
                    bool[] excluded = common;
                    if (masks.zones != null && masks.zones.TryGetValue(z.id, out var zoneExclude) && zoneExclude != null) {
                        excluded = (bool[])common.Clone();
                        for (int k = 0; k < excluded.Length; k++) {
                            if (zoneExclude.Get(k)) {
                                excluded[k] = true;
                            }
                        }
                    }
                    int exCount = 0;
                    for (int k = 0; k < excluded.Length; k++) {
                        if (excluded[k]) {
                            exCount++;
                        }
                    }
                    bool useMask = exCount > 0 && exCount < excluded.Length;
                    // 証拠マスク(zones JSON の evidenceMask)があれば証拠つき導出(セグメント教師)。
                    bool[] evidence = null;
                    int evW = 0, evH = 0;
                    string evPath = (evidencePaths != null && zi < evidencePaths.Count)
                        ? evidencePaths[zi] : null;
                    if (!string.IsNullOrEmpty(evPath)) {
                        (evW, evH, evidence) = ReadMaskRaw(evPath);
                    }
                    // 製品の自動調整と同じ段取り(AutoTuneFlow)で解析する。証拠は渡されたもの(無ければ証拠なし)で、
                    // 漏れの確かめはしない(この口は前から確かめない。確かめまで通すのは --oneshot)。
                    var tune = AutoTuneGiven(autotuneSource ??= NativePixels.CopyOf(pixels, w, h), z, evidence, evW, evH,
                        useMask ? excluded : null, useMask ? mw : 0, useMask ? mh : 0, st, masks);
                    // 導出結果 → ゾーンの写像は製品 UI と同じ TuneResult.ApplyTo
                    // （正規化サンプル・内部マルチサンプルを含む。ここに項目を並べ直さない）。
                    // 自動調整は全体設定(st)を変えない。2026-11-10 まではここで境界の回収(antiAliasCleanup)を
                    // 解像度で 4・5 に上げて写し戻していたが、製品では一度も当たらない経路だった(点検 B-8)。
                    tune.ApplyTo(z);
                    // 導出値を stderr に JSON で出す（stdout の "OK" を汚さない）。Python が拾って記録する。
                    Console.Error.WriteLine("AUTOTUNE " + JsonSerializer.Serialize(new {
                        name = z.name,
                        tolerance = z.tolerance,
                        saturationStrictness = z.saturationStrictness,
                        saturationGuard = z.saturationGuard,
                        chromaThreshold = z.chromaThreshold,
                        highlightRecovery = z.highlightRecovery,
                        valueBlend = z.valueBlend,
                        edgeSoftness = z.edgeSoftness,
                        shadowDesaturation = z.shadowDesaturation,
                        shadowForgivenessSatMin = z.shadowForgivenessSatMin,
                        shadowValueFloor = z.shadowValueFloor,
                        partSatCeiling = z.partSatCeiling,
                        partHueBand = z.partHueBand,
                        chromaCeiling = z.chromaCeiling,
                        holeFillMargin = z.holeFillMargin,
                        matchCutoff = z.matchCutoff,
                        autoSamples = z.extraSamples.Count,
                        // スポイト位置の正規化が効いたか（true のとき sample は代表地色へ差し替わっている）。
                        normalized = tune.hasNormalizedSample,
                        // 証拠つき導出(セグメント教師)が使われたか。診断は evidenceDiag(null=従来)。
                        evidence = evidence != null,
                        evidenceDiag = tune.evidenceDiag,
                        sample = new[] { z.sampleColor.r, z.sampleColor.g, z.sampleColor.b },
                        // 診断用: 自動トーン抽出の実色。アブレーション計測(--autotune なしで
                        // 同一パラメータを再現する)に必要。
                        autoSampleColors = z.extraSamples.ConvertAll(c => new[] { c.r, c.g, c.b }),
                    }));
                }
                autotuneSource?.Release();
            }

            // --selcache: 選択キャッシュのヒット経路が「フル再計算」と byte 一致するか自己検証する。
            // --selcache-mask はそれに続けて、マスクだけを変えた再生成も確かめる。
            // 元入力 pixels は未改変クローンを使い、ゾーンも複製するので本処理に影響しない。
            bool selCacheMask = System.Array.IndexOf(args, "--selcache-mask") >= 0;
            if (selCacheMask || System.Array.IndexOf(args, "--selcache") >= 0) {
                RunSelectionCacheCheck((Color32[])pixels.Clone(), w, h, masks, zoneList, st, selCacheMask);
            }

            // 段階的リファインの表示画像を出力して終了（--stage。上記コメント参照）。
            // 自動調整は実機同様フル解像度の pixels で済ませてから（この上のブロック）、
            // プロキシ縮小・処理・表示縮小を PreviewPipeline と同一の鎖・丸めで行う。
            if (stage != null) {
                PixelProcessor.ComputeFitSize(w, h, IrocaConsts.Preview.MaxSize,
                    out int prevW, out int prevH, out float dispScale);
                Color32[] display;
                if (stage == "proxy") {
                    PixelProcessor.ComputeFitSize(w, h, IrocaConsts.Preview.ProxyMaxSize,
                        out int proxyW, out int proxyH, out float proxyScale);
                    var proxyPixels = PixelProcessor.BoxDownsample(
                        pixels, w, h, proxyW, proxyH, proxyScale);
                    // ScheduleProxyPreview と同じく、処理前のプロキシの控えを Core の入力として渡す。
                    var proxyRaw = (Color32[])proxyPixels.Clone();
                    if (PixelProcessor.AnyUsesMaterialSelection(zoneList) && System.Array.IndexOf(args, "--proxy-no-full") < 0) {
                        proxyPixels = ProcessProxyLikeProduct(pixels, w, h, proxyPixels, proxyRaw, proxyW, proxyH, masks, zoneList, st,
                            warmMap: System.Array.IndexOf(args, "--proxy-first-call") < 0);
                    } else {
                        ProcessZones(proxyPixels, proxyW, proxyH, masks, zoneList, st, source: proxyRaw, stats: ProxyStatsPixels(pixels, w, h));
                    }
                    // ScheduleProxyPreview と同じ: プロキシ寸法≠表示寸法のときだけ再縮小。
                    bool needsResample = proxyW != prevW || proxyH != prevH;
                    float toDisplay = proxyW >= proxyH ? prevW / (float)proxyW : prevH / (float)proxyH;
                    display = needsResample
                        ? PixelProcessor.BoxDownsample(
                            proxyPixels, proxyW, proxyH, prevW, prevH, toDisplay)
                        : proxyPixels;
                } else {
                    // ScheduleFullPreview と同じく、写し元のソース画素を Core の入力として渡す。
                    var srcPixels = (Color32[])pixels.Clone();
                    ProcessZones(pixels, w, h, masks, zoneList, st, source: srcPixels);
                    display = dispScale < 1f
                        ? PixelProcessor.BoxDownsample(pixels, w, h, prevW, prevH, dispScale)
                        : pixels;
                }
                WriteRawRgba(outPath, prevW, prevH, display);
                Console.WriteLine(
                    $"OK-STAGE {stage} {prevW}x{prevH} -> {outPath} (zones={zoneList.Count})");
                return 0;
            }

            // ProcessPixelsArray のみを計測(dotnet 起動・raw I/O を除外)。stderr に出すので
            // stdout の "OK" を汚さない。Python 側が "PROCESS_MS " 行を拾って前後比較に使う。
            // フェーズ別内訳(HSV/Match/FloodFill/...)も stderr へ。--selcache の余分な実行を
            // 拾わないよう、本計測の直前で購読する(全ゾーン合算の 1 レポートだけが出る)。
            DebugCaptureHooks.OnPerfReport += WritePerfPhases;
            if (viaState) {
                var sw = Stopwatch.StartNew();
                SessionRecolor.Apply(pixels, w, h, BuildSessionState(zoneList, st, masks));
                sw.Stop();
                Console.Error.WriteLine($"PROCESS_MS {sw.Elapsed.TotalMilliseconds:F2}");
            } else {
                ProcessZones(pixels, w, h, masks, zoneList, st);
            }
            WriteRawRgba(outPath, w, h, pixels);
            Console.WriteLine($"OK {w}x{h} -> {outPath} (zones={zoneList.Count})");
            return 0;
        }

        // ─── 漏れの確かめ(--leak-probe / --leak-judge。Code/Core/AutoTune/ZoneAutoTuner.Leak.cs) ───
        // 自動調整の後の段を、AI の提案を外(Python の SAM)から渡して実 C# で回す。製品の Unity 側の流れ(提案の要求・保存)は持たない。
        //   --leak-probe <in.raw RGBA> <mask.raw 1=除外> <zones.json> <sel_out.raw> [--zone i] [--sel sel.raw]
        //     zones JSON の i 番目(既定 0)のゾーン(自動調整を当てた後の値。証拠 evidenceMask が要る)の選択を
        //     PixelProcessor.SimulateSelection で作り(--sel を渡せばそれを読む)、sel_out.raw(1 = 選ばれた)に書き、
        //     塊と問い合わせ点を stdout の LEAKPROBE 行(JSON)に出す。
        //   --leak-judge <in.raw RGBA> <mask.raw> <zones.json> <proposals.json> <exclude_out.raw> [--zone i] [--sel sel.raw]
        //     proposals.json = {"blobs": [{"proposal": raw か null, "flood": bool, "fine": raw か null, "fineFlood": bool}, ...]}
        //     (塊ごとの自動・細かい提案。並びは LEAKPROBE の blobs と同じにする)。選択を同じように作り(--sel なら読む)、
        //     判定して除外マスクを exclude_out.raw(1 = 除外)に書き、塊ごとの判定を stdout の LEAKJUDGE 行(JSON)に出す。
        //     [--cover-max v] [--seam-min v] [--fine-max v] は判定の閾値の差し替え(テストの掃引用。省略した項目は製品の閾値
        //     ZoneAutoTuner.LeakThresholds.Default。1 つも渡さなければ製品と同じ呼び出し)。
        //     [--painted p.raw] は製品が塗る選択(1 = 選ばれた)。渡すと、外す部品のうち塗る選択がほとんど入らない部品の「塗らない」を
        //     書かない(JudgeLeaks の painted。製品の AutoTuneFlow と同じ)。塊ごとの written・paintedPx を出す。
        //   どちらも [--match probe|wide|paint] で選択の照合を選ぶ(PixelProcessor.SelectionMatch。既定 probe = 製品の塊探しの
        //   探り針。製品は色のはっきりしたサンプルなら wide)。--sel を渡したときは効かない。
        // 画素の位置 x, y は raw の並び(添字 y*w + x。raw は行 0 = 画像の下端の規約)。dev_safe の fixtures は numpy の配列
        // (行 0 = 上)をそのまま raw に書くので、Python から見た y は numpy の行と同じ値になる。
        // マスク(mask.raw・ゾーン別の excludeMask / includeMask)は通常の実行と同じく選択に効く。全体設定は zones JSON の settings。

        // 台本の提案の源(--autotune-script)。問い合わせの種類ごとに答えの列を順に返す(列を使い切ったら最後の答えを繰り返す)。
        // 答えは、マスクの raw のパス・"empty"(来なかった)・"flood:<パス>"(背景まで広がった)・"fail"(AI のエラーとして投げる)。
        private sealed class ScriptedProposals : IProposalSource {
            private readonly Dictionary<string, List<string>> _answers;
            private readonly Dictionary<string, int> _next = new Dictionary<string, int>();
            public readonly List<object> Asked = new List<object>();
            private readonly int _w, _h;

            public ScriptedProposals(Dictionary<string, List<string>> answers, int w, int h) {
                _answers = answers;
                _w = w;
                _h = h;
            }

            public AutoTuneProposal Propose(AutoTuneAsk ask, System.Threading.CancellationToken ct) {
                string kind = ask.Kind.ToString();
                Asked.Add(new { kind, blob = ask.Blob, x = (int)Math.Floor(ask.U * _w), y = (int)Math.Floor(ask.V * _h) });
                if (!_answers.TryGetValue(kind, out var list) || list.Count == 0) {
                    return AutoTuneProposal.None;
                }
                _next.TryGetValue(kind, out int k);
                _next[kind] = k + 1;
                string a = list[Math.Min(k, list.Count - 1)];
                if (a == "empty") {
                    return AutoTuneProposal.None;
                }
                if (a == "fail") {
                    throw new InvalidOperationException("scripted AI error");
                }
                bool flood = a.StartsWith("flood:", StringComparison.Ordinal);
                var (mw, mh, m) = ReadMaskRaw(flood ? a.Substring("flood:".Length) : a);
                return new AutoTuneProposal(NativeBools.CopyOf(m, mw, mh), mw, mh, flood);
            }
        }

        // --autotune-script <in.raw> <zones.json> <answers.json> <out_dir> [--zone i]
        // 製品の自動調整の段取り(AutoTuneFlow。証拠 → 解析 → 漏れの確かめ → 線の段)を、AI の代わりに台本の提案で回す(golden の入口)。
        // answers.json = {"Evidence": [..], "LeakAuto": [..], "LeakFine": [..], "LineFine": [..]}(答えの書き方は ScriptedProposals)。
        // マスクは無し(窓で新しく足したゾーンと同じ)。出力: AUTOTUNE_SCRIPT 行(終わりの段・問い合わせの列・由来・漏れと線の段の数)と、
        // out_dir の exclude.raw・include.raw(作業解像度・raw の並び。無ければ書かない)。
        private static int RunAutoTuneScript(string[] args) {
            var pos = new List<string>();
            int zoneIndex = 0;
            for (int i = 1; i < args.Length; i++) {
                if (args[i] == "--zone" && i + 1 < args.Length) {
                    zoneIndex = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                } else if (args[i].StartsWith("--", StringComparison.Ordinal)) {
                    Console.Error.WriteLine($"unknown arg: {args[i]}");
                    return 2;
                } else {
                    pos.Add(args[i]);
                }
            }
            if (pos.Count != 4) {
                Console.Error.WriteLine("usage: Harness --autotune-script <in.raw> <zones.json> <answers.json> <out_dir> [--zone i]");
                return 2;
            }
            var (w, h, pixels) = ReadRgbaRaw(pos[0]);
            var (zoneList, st, _, _) = LoadZones(pos[1]);
            if (zoneIndex < 0 || zoneIndex >= zoneList.Count) {
                Console.Error.WriteLine($"--zone {zoneIndex} が zones JSON の範囲の外です(ゾーン {zoneList.Count} 個)");
                return 2;
            }
            var answers = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(pos[2]));
            Directory.CreateDirectory(pos[3]);
            var source = new ScriptedProposals(answers, w, h);
            var px = NativePixels.CopyOf(pixels, w, h);
            var flow = new AutoTuneFlow(zoneList[zoneIndex].Clone(), px, null, 0, 0, st.ToRecolorSettings(), null);
            try {
                var step = AutoTuneFlow.RunSynchronously(flow, source, System.Threading.CancellationToken.None);
                var exc = flow.TakeLeakExclusion();
                var inc = flow.TakeLeakInclusion();
                try {
                    if (exc != null) {
                        WriteMaskRaw(Path.Combine(pos[3], "exclude.raw"), w, h, exc.ToArray());
                    }
                    if (inc != null) {
                        WriteMaskRaw(Path.Combine(pos[3], "include.raw"), w, h, inc.ToArray());
                    }
                } finally {
                    exc?.Release();
                    inc?.Release();
                }
                Console.WriteLine("AUTOTUNE_SCRIPT " + JsonSerializer.Serialize(new {
                    step = step.ToString(), failure = flow.Failure.ToString(), asks = source.Asked, provenance = flow.Provenance,
                    leakDiag = flow.LeakDiag, leakChecked = flow.LeakChecked, leakBlobs = flow.LeakBlobCount,
                    excludedParts = flow.LeakExcludedParts, excludedPixels = flow.LeakExcludedPixels,
                    unwrittenParts = flow.LeakUnwrittenParts, leakSkip = flow.LeakSkipReason,
                    lineAsks = flow.LineAsks, linePassed = flow.LinePassed, lineIncludedPixels = flow.LineIncludedPixels,
                    lineSkip = flow.LineSkipReason, tunedHighlightRecovery = step == AutoTuneStep.Done && flow.Result.highlightRecovery,
                    tunedZone = step == AutoTuneStep.Done ? ZoneDocument(TunedCopy(flow)) : null,
                    // 判断の記録(製品の AutoTuneFlow.Trace を JSON にしたもの。Harness.AutoTuneTrace.cs)
                    autotuneTrace = AutoTuneTraceDocument(flow),
                }));
                if (ExplainOn) {
                    // 台本の提案は控えないので、絵は問い合わせ点と判定だけ(元の明るさに重ねる)。
                    var capture = BeginAutoTuneCapture(zoneList[zoneIndex].id, w, h);
                    EndAutoTuneCapture(capture, flow, AutoTuneTraceDocument(flow), new Dictionary<string, object> {
                        ["zoneId"] = zoneList[zoneIndex].id,
                        ["zoneName"] = zoneList[zoneIndex].name,
                    });
                    FlushPendingLeakRenders(null, null, pixels, w, h);
                }
                return 0;
            } finally {
                flow.Dispose();
                px.Release();
            }
        }

        // --leak-lines-grow <in.raw> <part.raw> <seed.raw> <zones.json> <include_out.raw> [--zone i] [--evidence ev.raw]
        // 線の段の「線のインクの模型」(ZoneAutoTuner.GrowLineInk): D = part ∧ ¬証拠、種 = seed ∧ D から広げた含める範囲を書く
        // (種を含む。並びは raw のまま)。ゾーンは zones JSON のそのままの値(ハイライト候補を見る。導いた値を当てた後のゾーンを渡す)。
        // 証拠は省略で無し。出力の行: LINEGROW {"added": 含める画素数, "ms": 時間}。
        private static unsafe int RunLeakLinesGrow(string[] args) {
            var pos = new List<string>();
            int zoneIndex = 0;
            string evPath = null;
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            for (int i = 1; i < args.Length; i++) {
                string a = args[i];
                if (a == "--zone" || a == "--evidence") {
                    if (i + 1 >= args.Length) {
                        Console.Error.WriteLine($"{a} の値がありません");
                        return 2;
                    }
                    if (a == "--zone") {
                        zoneIndex = int.Parse(args[++i], ic);
                    } else {
                        evPath = args[++i];
                    }
                } else if (a.StartsWith("--", StringComparison.Ordinal)) {
                    Console.Error.WriteLine($"unknown arg: {a}");
                    return 2;
                } else {
                    pos.Add(a);
                }
            }
            if (pos.Count != 5) {
                Console.Error.WriteLine("usage: Harness --leak-lines-grow <in.raw> <part.raw> <seed.raw> <zones.json> <include_out.raw>"
                    + " [--zone i] [--evidence ev.raw]");
                return 2;
            }
            var (w, h, pixels) = ReadRgbaRaw(pos[0]);
            var (pw, ph, part) = ReadMaskRaw(pos[1]);
            var (sw2, sh2, seed) = ReadMaskRaw(pos[2]);
            if (pw != w || ph != h || sw2 != w || sh2 != h) {
                Console.Error.WriteLine($"部品・種の寸法がテクスチャ {w}x{h} と違います");
                return 2;
            }
            var (zoneList, _, _, _) = LoadZones(pos[3]);
            if (zoneIndex < 0 || zoneIndex >= zoneList.Count) {
                Console.Error.WriteLine($"--zone {zoneIndex} が zones JSON の範囲の外です(ゾーン {zoneList.Count} 個)");
                return 2;
            }
            var evidence = NativeBools.Allocate(w, h);
            var inc = NativeBools.Allocate(w, h);
            try {
                if (evPath != null) {
                    var (ew, eh, ev) = ReadMaskRaw(evPath);
                    if (ew != w || eh != h) {
                        Console.Error.WriteLine($"証拠の寸法 {ew}x{eh} がテクスチャ {w}x{h} と違います");
                        return 2;
                    }
                    for (int i = 0; i < ev.Length; i++) {
                        evidence.Ptr[i] = ev[i];
                    }
                }
                var sw = Stopwatch.StartNew();
                int added;
                fixed (Color32* p = pixels)
                fixed (bool* pd = part, ps = seed) {
                    added = ZoneAutoTuner.GrowLineInk(p, pd, evidence.Ptr, ps, zoneList[zoneIndex], w, h, inc.Ptr);
                }
                double ms = sw.Elapsed.TotalMilliseconds;
                WriteMaskRaw(pos[4], w, h, inc.ToArray());
                Console.WriteLine("LINEGROW " + JsonSerializer.Serialize(new { added, ms = Math.Round(ms, 1) }));
                return 0;
            } finally {
                inc.Release();
                evidence.Release();
            }
        }

        // 導いた値を当てたゾーンの写し(--autotune-script の tunedZone。場面を作るときに、導いた設定を見る用)。
        private static ColorZone TunedCopy(AutoTuneFlow flow) {
            var t = flow.Zone.Clone();
            flow.Result.ApplyTo(t);
            return t;
        }

        private static unsafe int RunLeak(string[] args) {
            bool judge = args[0] == "--leak-judge";
            int nPos = judge ? 5 : 4;
            var pos = new List<string>();
            int zoneIndex = 0;
            string selPath = null;
            string paintedPath = null;
            var match = PixelProcessor.SelectionMatch.Probe;
            // 判定の閾値(--leak-judge だけ。省略した項目は製品の閾値。テストの掃引用)。
            var thresholds = ZoneAutoTuner.LeakThresholds.Default;
            bool customThresholds = false;
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            for (int i = 1; i < args.Length; i++) {
                string a = args[i];
                bool isThreshold = a == "--cover-max" || a == "--seam-min" || a == "--fine-max";
                if (a == "--zone" || a == "--sel" || a == "--match" || (judge && (isThreshold || a == "--painted"))) {
                    if (i + 1 >= args.Length) {
                        Console.Error.WriteLine($"{a} の値がありません");
                        return 2;
                    }
                    string val = args[++i];
                    if (a == "--zone") {
                        zoneIndex = int.Parse(val, ic);
                    } else if (a == "--sel") {
                        selPath = val;
                    } else if (a == "--painted") {
                        paintedPath = val;
                    } else if (a == "--match") {
                        if (val == "probe") {
                            match = PixelProcessor.SelectionMatch.Probe;
                        } else if (val == "wide") {
                            match = PixelProcessor.SelectionMatch.ProbeWide;
                        } else if (val == "paint") {
                            match = PixelProcessor.SelectionMatch.Paint;
                        } else {
                            Console.Error.WriteLine($"--match は probe・wide・paint のどれか: {val}");
                            return 2;
                        }
                    } else {
                        double d = double.Parse(val, System.Globalization.NumberStyles.Float, ic);
                        if (a == "--cover-max") {
                            thresholds.CoverMax = d;
                        } else if (a == "--seam-min") {
                            thresholds.SeamMin = d;
                        } else {
                            thresholds.FineCoverMax = d;
                        }
                        customThresholds = true;
                    }
                } else if (a.StartsWith("--", StringComparison.Ordinal)) {
                    Console.Error.WriteLine($"unknown arg: {args[i]}");
                    return 2;
                } else {
                    pos.Add(args[i]);
                }
            }
            if (pos.Count != nPos) {
                Console.Error.WriteLine(judge
                    ? "usage: Harness --leak-judge <in.raw> <mask.raw> <zones.json> <proposals.json> <exclude_out.raw> [--zone i] [--sel sel.raw]"
                      + " [--match probe|wide|paint] [--cover-max v] [--seam-min v] [--fine-max v] [--painted p.raw]"
                    : "usage: Harness --leak-probe <in.raw> <mask.raw> <zones.json> <sel_out.raw> [--zone i] [--sel sel.raw] [--match probe|wide|paint]");
                return 2;
            }

            var (w, h, pixels) = ReadRgbaRaw(pos[0]);
            var (mw, mh, common) = ReadMaskRaw(pos[1]);
            var masks = new MaskSnapshot { common = NativeBitMask.FromBools(common, mw, mh), width = mw, height = mh, zones = null };
            var (zoneList, st, zoneMasks, evidencePaths) = LoadZones(pos[2]);
            AttachZoneMasks(masks, zoneMasks);
            if (zoneIndex < 0 || zoneIndex >= zoneList.Count) {
                Console.Error.WriteLine($"--zone {zoneIndex} が zones JSON の範囲の外です(ゾーン {zoneList.Count} 個)");
                return 2;
            }
            var zone = zoneList[zoneIndex];
            string evPath = evidencePaths[zoneIndex];
            if (string.IsNullOrEmpty(evPath)) {
                Console.Error.WriteLine("漏れの確かめには、ゾーンの証拠(zones JSON の evidenceMask)が要ります");
                return 2;
            }
            var (ew, eh, evidence) = ReadMaskRaw(evPath);
            if (ew != w || eh != h) {
                Console.Error.WriteLine($"証拠の寸法 {ew}x{eh} がテクスチャ {w}x{h} と違います");
                return 2;
            }

            bool[] sel;
            double selMs = 0;
            var sw = Stopwatch.StartNew();
            if (selPath != null) {
                var (sw2, sh2, given) = ReadMaskRaw(selPath);
                if (sw2 != w || sh2 != h) {
                    Console.Error.WriteLine($"--sel の寸法 {sw2}x{sh2} がテクスチャ {w}x{h} と違います");
                    return 2;
                }
                sel = given;
            } else {
                sel = new bool[w * h];
                var settings = st.ToRecolorSettings();
                fixed (Color32* p = pixels)
                fixed (bool* s = sel) {
                    PixelProcessor.SimulateSelection(p, w, h, zone.Clone(), in settings, masks, s, null, match: match);
                }
                selMs = sw.Elapsed.TotalMilliseconds;
            }
            long selPx = 0, evPx = 0;
            for (int i = 0; i < sel.Length; i++) {
                if (sel[i]) {
                    selPx++;
                }
                if (evidence[i]) {
                    evPx++;
                }
            }
            if (!judge) {
                WriteMaskRaw(pos[3], w, h, sel);
                sw.Restart();
                ZoneAutoTuner.LeakBlob[] blobs;
                fixed (Color32* p = pixels)
                fixed (bool* s = sel)
                fixed (bool* e = evidence) {
                    // 製品(AutoTuneFlow.ProbeLeaks)と同じく、有彩のサンプルのゾーンだけ縁の見分けられない塊を足す。
                    blobs = ZoneAutoTuner.FindLeakBlobs(s, e, w, h, default,
                        ZoneAutoTuner.AddsSeamLeakCandidates(zone) ? p : null);
                }
                double blobMs = sw.Elapsed.TotalMilliseconds;
                var list = new List<object>();
                foreach (var b in blobs) {
                    list.Add(new { x = b.X, y = b.Y, area = b.Area, depthSq = b.DepthSq });
                }
                Console.WriteLine("LEAKPROBE " + JsonSerializer.Serialize(new {
                    w, h, yOrigin = "raw", selPx, evidencePx = evPx,
                    selMs = Math.Round(selMs, 1), blobMs = Math.Round(blobMs, 1), blobs = list,
                }));
                return 0;
            }

            // --leak-judge: 塊ごとの提案を読む(並びは LEAKPROBE の blobs と同じ)。
            var handles = new List<System.Runtime.InteropServices.GCHandle>();
            try {
                bool* Pin(string path, string what) {
                    var (pw, ph, m) = ReadMaskRaw(path);
                    if (pw != w || ph != h) {
                        throw new InvalidDataException($"{what} の寸法 {pw}x{ph} がテクスチャ {w}x{h} と違います: {path}");
                    }
                    var hd = System.Runtime.InteropServices.GCHandle.Alloc(m, System.Runtime.InteropServices.GCHandleType.Pinned);
                    handles.Add(hd);
                    return (bool*)hd.AddrOfPinnedObject();
                }
                var coarse = new List<ZoneAutoTuner.LeakProposal>();
                var fine = new List<ZoneAutoTuner.LeakProposal>();
                using (var doc = JsonDocument.Parse(File.ReadAllText(pos[3]))) {
                    foreach (var b in doc.RootElement.GetProperty("blobs").EnumerateArray()) {
                        string pp = b.TryGetProperty("proposal", out var pe) && pe.ValueKind == JsonValueKind.String ? pe.GetString() : null;
                        string fp = b.TryGetProperty("fine", out var fe) && fe.ValueKind == JsonValueKind.String ? fe.GetString() : null;
                        bool pf = b.TryGetProperty("flood", out var pfe) && pfe.ValueKind == JsonValueKind.True;
                        bool ff = b.TryGetProperty("fineFlood", out var ffe) && ffe.ValueKind == JsonValueKind.True;
                        coarse.Add(new ZoneAutoTuner.LeakProposal { Mask = pp != null ? Pin(pp, "proposal") : null, Flood = pf });
                        fine.Add(new ZoneAutoTuner.LeakProposal { Mask = fp != null ? Pin(fp, "fine") : null, Flood = ff });
                    }
                }
                bool* painted = paintedPath != null ? Pin(paintedPath, "painted") : null;
                var exclude = new bool[w * h];
                sw.Restart();
                ZoneAutoTuner.LeakVerdict[] verdicts;
                int exPx;
                fixed (Color32* p = pixels)
                fixed (bool* s = sel)
                fixed (bool* e = evidence)
                fixed (bool* x = exclude) {
                    // 閾値を渡さなければ製品と同じ呼び出し(省略 = 製品の閾値)。
                    verdicts = customThresholds
                        ? ZoneAutoTuner.JudgeLeaks(p, s, e, w, h, coarse.ToArray(), fine.ToArray(), x, out exPx,
                            thresholds: thresholds, painted: painted)
                        : ZoneAutoTuner.JudgeLeaks(p, s, e, w, h, coarse.ToArray(), fine.ToArray(), x, out exPx, painted: painted);
                }
                double judgeMs = sw.Elapsed.TotalMilliseconds;
                WriteMaskRaw(pos[4], w, h, exclude);
                double? Num(double v) => double.IsNaN(v) ? (double?)null : v;
                var list = new List<object>();
                foreach (var v in verdicts) {
                    string decision = v.Decision switch {
                        ZoneAutoTuner.LeakDecision.Skip => "skip",
                        ZoneAutoTuner.LeakDecision.SamePart => "same-part",
                        ZoneAutoTuner.LeakDecision.Keep => "keep",
                        _ => "exclude",
                    };
                    list.Add(new {
                        decision, proposalPx = v.ProposalPixels, same = Num(v.Same), cover = Num(v.Cover), seam = Num(v.Seam),
                        seamPairs = v.SeamPairs, outlinePairs = v.OutlinePairs, needsFine = v.NeedsFine,
                        finePx = v.FinePixels, fineCover = Num(v.FineCover), excludablePx = v.ExcludablePixels,
                        written = v.Written, paintedPx = v.PaintedPixels,
                    });
                }
                Console.WriteLine("LEAKJUDGE " + JsonSerializer.Serialize(new {
                    w, h, selPx, evidencePx = evPx, excludedPx = exPx,
                    coverMax = thresholds.CoverMax, seamMin = thresholds.SeamMin, fineMax = thresholds.FineCoverMax,
                    selMs = Math.Round(selMs, 1), judgeMs = Math.Round(judgeMs, 1), blobs = list,
                }));
                return 0;
            } catch (InvalidDataException ex) {
                Console.Error.WriteLine(ex.Message);
                return 2;
            } finally {
                foreach (var hd in handles) {
                    hd.Free();
                }
            }
        }

        // PerfReport のフェーズ別(PHASE)とサブ段(SUBPHASE)の内訳を stderr へ出す。
        // 1 回の ProcessPixelsArray につき 1 組で、その呼び出しの PROCESS_MS 行より前に出る。
        private static void WritePerfPhases(PerfReport rep) {
            if (rep.Phases != null) {
                foreach (var ph in rep.Phases) {
                    Console.Error.WriteLine($"PHASE {ph.Name} {ph.TotalMs:F2}");
                }
            }
            if (rep.SubPhases != null) {
                foreach (var ph in rep.SubPhases) {
                    Console.Error.WriteLine($"SUBPHASE {ph.Name} {ph.TotalMs:F2}");
                }
            }
        }

        /// <summary>
        /// --viastate 用: ハーネスの入力(ゾーン・設定・raw 由来のマスク)を、編集画面が保存する形
        /// (<see cref="IrocaSessionState"/>。マスクは <see cref="MaskStateCodec.Encode"/> で RLE 化)へ詰め直す。
        /// </summary>
        private static IrocaSessionState BuildSessionState(
            List<ColorZone> zones, SettingsCfg st, MaskSnapshot masks) {
            var state = new IrocaSessionState { zones = zones };
            st.ToRecolorSettings().CopyTo(state);
            int n = masks.width * masks.height;
            MaskStateCodec.Encode(state.maskState, masks.width, masks.height,
                UnpackMask(masks.common, n), UnpackMasks(masks.zones, n), UnpackMasks(masks.zoneIncludes, n));
            state.maskState.clothArea = ClothAreaCodec.Encode(masks.clothArea);
            return state;
        }

        private static bool[] UnpackMask(NativeBitMask packed, int n) {
            if (packed == null) {
                return null;
            }
            var arr = new bool[n];
            for (int i = 0; i < n; i++) {
                arr[i] = packed.Get(i);
            }
            return arr;
        }

        private static Dictionary<string, bool[]> UnpackMasks(Dictionary<string, NativeBitMask> packed, int n) {
            if (packed == null) {
                return null;
            }
            var dict = new Dictionary<string, bool[]>();
            foreach (var kv in packed) {
                dict[kv.Key] = UnpackMask(kv.Value, n);
            }
            return dict;
        }

        // ─── 単発実行・--batch・--session が共有する処理本体 ───
        // ここを経由しない処理経路を足さないこと(テストが製品と違う設定を測る事故になる)。
        // selectionCache は --session だけが渡す(製品 PreviewView の持ち越しを再現)。
        // source は処理前の pixels と同じ中身の配列。プレビューと同じく写し元を渡す経路(--batch・--session・
        // --stage)はこれを渡し、書き出しと同じく Core に複製させる経路(単発実行)は null のまま。
        // 操作中(--stage proxy)の処理。製品(PreviewPipeline.ScheduleProxyPreview)と同じ道: 新しい選択のときは、元の解像度の地図が
        // 選択キャッシュにあれば選択を元の解像度で決めて縮小の画素へ写し(PixelProcessor.TryCreateProxyFromFull)、無ければ縮小の道。
        // 製品は確定の処理か自動調整の受け渡しが地図とゾーンの選択を作った後に操作中を回すので、ここでも地図と元の解像度の選択を先に作る(--proxy-first-call で省いて
        // 最初の 1 回の道を測る)。IROCA_PROXY_REPEAT 回(既定 1)、同じ選択キャッシュで繰り返し、最後の回の出力を返す(2 回目 = 選択も温まった後)。
        // IROCA_PROXY_SELCACHE=1: 製品の _proxySelectionCache と同じく、縮小した画像用の選択キャッシュを回の間で持ち越す。
        // IROCA_PROXY_VARY: 2 回目以降に動かすもの。1 = 許容範囲(+IROCA_PROXY_TOLSTEP ずつ。既定 0.01)、color = 塗り先の色、mixed = 色 4 コマ → 許容 4 コマ → 色 4 コマ → 元へ。
        // IROCA_PROXY_HASH=1: 回ごとの出力の sha256 を "PROXY_HASH <回> <hex>" で出す(前後の版の出力を回ごとに突き合わせる)。
        private static unsafe Color32[] ProcessProxyLikeProduct(Color32[] fullPixels, int w, int h, Color32[] proxyPixelsIn, Color32[] proxyRaw, int proxyW, int proxyH,
                                                                MaskSnapshot masks, List<ColorZone> zoneList, SettingsCfg st, bool warmMap) {
            int repeat = int.TryParse(Environment.GetEnvironmentVariable("IROCA_PROXY_REPEAT"), out int rp) && rp > 1 ? rp : 1;
            bool hashEach = Environment.GetEnvironmentVariable("IROCA_PROXY_HASH") == "1";
            string varyMode = Environment.GetEnvironmentVariable("IROCA_PROXY_VARY");
            // IROCA_PROXY_TOLSTEP: 許容範囲を動かす刻み(既定 0.01。小さい刻みでは出力が変わらない被写体があるので、大きくも回せる)。
            float tolStep = float.TryParse(Environment.GetEnvironmentVariable("IROCA_PROXY_TOLSTEP"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float ts) && ts > 0f ? ts : 0.01f;
            Color32[] result = null;
            var statsPixels = ProxyStatsPixels(fullPixels, w, h);
            var fullCache = new SelectionCache();
            var proxySel = Environment.GetEnvironmentVariable("IROCA_PROXY_SELCACHE") == "1" ? new SelectionCache() : null;
            Color ColorAt(int k) {
                float f = (k * 0.07f) % 1f;
                return new Color(0.9f - 0.6f * f, 0.2f + 0.5f * f, 0.3f + 0.3f * ((k * 0.13f) % 1f), 1f);
            }
            try {
                fixed (Color32* fullPx = fullPixels) {
                    if (warmMap && PixelProcessor.AnyUsesMaterialSelection(zoneList)) {
                        Color32* scenePx = fullPx;
                        fullCache.AcquireScene(w, h, () => new PixelProcessor.MaterialScene(scenePx, w, h)).Dispose();
                        // 製品の確定の処理が控える、ゾーンごとの元の解像度の選択も先に作る(操作中は、元の解像度で一度選んだゾーンだけを
                        // 元の解像度で選ぶ。一度も選んでいない最初の 1 回は縮小の道。PixelProcessor.RunMaterialSelection)。
                        var warmSettings = st.ToRecolorSettings();
                        var warmStrength = new float[w * h];
                        fixed (float* warmPtr = warmStrength) {
                            foreach (var z in zoneList) {
                                if (z.enabled && z.UsesMaterialSelection) {
                                    PixelProcessor.SimulateSelection(fullPx, w, h, z, in warmSettings, masks, null, warmPtr, default, fullCache);
                                }
                            }
                        }
                    }
                    for (int it = 0; it < repeat; it++) {
                        var settings = st.ToRecolorSettings();
                        var from = PixelProcessor.TryCreateProxyFromFull(fullPx, w, h, in settings, masks, fullCache, zoneList);
                        var zones = zoneList;
                        if (it > 0 && varyMode != null) {
                            // 動かす量: tolK = 許容範囲を足す刻み(0.01 の倍数)、colK = 塗り先の色の番号(0 = 元のまま)。
                            int tolK = 0, colK = 0;
                            if (varyMode == "1") {
                                tolK = it;
                            } else if (varyMode == "color") {
                                colK = it;
                            } else if (varyMode == "mixed") {
                                int phase = (it - 1) / 4, k = (it - 1) % 4 + 1;
                                if (phase == 0) {
                                    colK = k;
                                } else if (phase == 1) {
                                    colK = 4;
                                    tolK = k;
                                } else if (phase == 2) {
                                    colK = 4 + k;
                                    tolK = 4;
                                }
                            }
                            if (tolK != 0 || colK != 0) {
                                zones = zoneList.ConvertAll(z => {
                                    var c = z.Clone();
                                    if (tolK != 0) {
                                        c.tolerance = Math.Min(1f, c.tolerance + tolStep * tolK);
                                    }
                                    if (colK != 0) {
                                        c.targetColor = ColorAt(colK);
                                    }
                                    return c;
                                });
                            }
                        }
                        result = (Color32[])proxyRaw.Clone();
                        ProcessZones(result, proxyW, proxyH, masks, zones, st, selectionCache: proxySel, source: proxyRaw, proxyFrom: from, stats: statsPixels);
                        if (hashEach) {
                            using var sha = System.Security.Cryptography.SHA256.Create();
                            byte[] hash = sha.ComputeHash(System.Runtime.InteropServices.MemoryMarshal.AsBytes(result.AsSpan()).ToArray());
                            Console.Error.WriteLine($"PROXY_HASH {it} {Convert.ToHexString(hash).ToLowerInvariant()} {(from != null ? 1 : 0)}");
                        }
                    }
                }
            } finally {
                fullCache.Dispose();
                proxySel?.Dispose();
            }
            return result;
        }

        // 操作中の処理が統計を数える色(製品の PreviewPipeline.ScheduleProxyPreview と同じ。縮小しないソースでは null)。
        internal static unsafe Color32[] ProxyStatsPixels(Color32[] full, int w, int h) {
            PixelProcessor.ComputeFitSize(w, h, IrocaConsts.Preview.ProxyMaxSize, out int proxyW, out int proxyH, out float scale);
            if (scale >= 1f) {
                return null;
            }
            var stats = new Color32[proxyW * proxyH];
            fixed (Color32* s = full)
            fixed (Color32* d = stats) {
                PixelProcessor.PointSampleInto(s, w, h, d, proxyW, proxyH, scale);
            }
            return stats;
        }

        private static void ProcessZones(Color32[] pixels, int w, int h,
                                         MaskSnapshot masks, List<ColorZone> zoneList, SettingsCfg st,
                                         SelectionCache selectionCache = null, Color32[] source = null,
                                         PixelProcessor.ProxyFromFull proxyFrom = null, Color32[] stats = null) {
            // --explain: 段ごとの強さを記録し、選択キャッシュは使わない(Harness.Explain.cs)。出力は変わらない。
            ExplainCapture explain = null;
            Color32[] explainOriginal = null;
            if (ExplainOn) {
                explain = new ExplainCapture();
                explainOriginal = source ?? (Color32[])pixels.Clone();
                selectionCache = null;
            }
            var sw = Stopwatch.StartNew();
            PixelProcessor.ProcessPixelsArray(
                pixels, w, h, masks, zoneList, st.ToRecolorSettings(),
                selectionCache: selectionCache, debug: (IDebugCapture)explain ?? TakeStageDump(), sourcePixels: source, proxyFrom: proxyFrom, statsPixels: stats);
            sw.Stop();
            Console.Error.WriteLine($"PROCESS_MS {sw.Elapsed.TotalMilliseconds:F2}");
            if (explain != null) {
                WriteExplain(explain, explainOriginal, pixels, w, h, masks, zoneList);
            }
        }

        private static void WriteRawRgba(string path, int w, int h, Color32[] pixels) {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);
            bw.Write(w); bw.Write(h);
            // Color32 の並びが r,g,b,a なら配列のバイト列をそのまま書く(1 画素ずつ詰めた 64MB の写しを作らない)。
            int len = w * h;
            // 寸法が負・桁あふれ・配列が短いときは今の道(例外の種類と出る所を同じに保つ)。
            if (s_color32IsRgbaBytes && w >= 0 && h >= 0 && (long)w * h * 4 <= int.MaxValue
                && pixels != null && pixels.Length >= len) {
                bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan(0, len)));
                return;
            }
            var outBytes = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++) {
                outBytes[i * 4] = pixels[i].r; outBytes[i * 4 + 1] = pixels[i].g;
                outBytes[i * 4 + 2] = pixels[i].b; outBytes[i * 4 + 3] = pixels[i].a;
            }
            bw.Write(outBytes);
        }

        // persistentIds: --session 用の name→id 台帳。同名ゾーンをセッション内の同一ゾーンと
        // みなして id を引き継ぐ(製品ではゾーン id が適用を跨いで安定なのを再現する。
        // SelectionCache の持ち越しはゾーン id 単位なので、これが無いと毎ステップ全ミスになり
        // ヒット経路を検証できない)。null(単発/--batch)なら従来どおり毎回新規 id。
        // bySlot: 名前でなく設定の中の位置で引き継ぐ(--batch の shareSelection)。
        private static (List<ColorZone> zones, SettingsCfg settings,
                        List<(string zoneId, string path, bool include)> zoneMasks,
                        List<string> evidencePaths) LoadZones(
            string path, Dictionary<string, string> persistentIds = null, bool bySlot = false)
            => LoadZones(JsonSerializer.Deserialize<ZonesConfig>(File.ReadAllText(path), CaseInsensitiveJson), persistentIds, bySlot);

        // 読んだ zones JSON から(--script は台本の中の zones を渡す)。
        private static (List<ColorZone> zones, SettingsCfg settings,
                        List<(string zoneId, string path, bool include)> zoneMasks,
                        List<string> evidencePaths) LoadZones(
            ZonesConfig cfg, Dictionary<string, string> persistentIds = null, bool bySlot = false) {
            var list = new List<ColorZone>();
            var zoneMasks = new List<(string zoneId, string path, bool include)>();
            // 証拠マスク(--autotune 専用入力)はゾーンと同じ並びで返す(未指定は null)。
            var evidencePaths = new List<string>();
            // 1 つの設定に同じ名前のゾーンが 2 つあっても同じ id にしないよう、何番目に出た名前かも鍵に入れる。
            var seen = persistentIds != null ? new Dictionary<string, int>() : null;
            foreach (var z in cfg.zones) {
                var zone = BuildZone(z);
                if (persistentIds != null) {
                    string name = zone.name ?? "";
                    seen.TryGetValue(name, out int nth);
                    seen[name] = nth + 1;
                    string idKey = bySlot ? "slot#" + list.Count : nth == 0 ? name : name + "#" + nth;
                    if (persistentIds.TryGetValue(idKey, out var known)) {
                        zone.id = known;
                    } else {
                        persistentIds[idKey] = zone.id;
                    }
                }
                list.Add(zone);
                evidencePaths.Add(z.evidenceMask);
                // ゾーン別マスクは MaskSnapshot 側(zone.id キー)に載るため、確定済み id と
                // ファイルパスの対応をここで確定させる。
                if (!string.IsNullOrEmpty(z.includeMask)) {
                    zoneMasks.Add((zone.id, z.includeMask, true));
                }
                if (!string.IsNullOrEmpty(z.excludeMask)) {
                    zoneMasks.Add((zone.id, z.excludeMask, false));
                }
            }
            return (list, cfg.settings ?? new SettingsCfg(), zoneMasks, evidencePaths);
        }

        /// <summary>
        /// ゾーン別マスク(含める/除外)の raw を読み、MaskSnapshot へ取り付ける。
        /// 寸法は mask.raw(= snapshot の寸法)と一致必須(製品でもマスクは全レイヤー同一
        /// キャンバス寸法で管理されるため、不一致はテスト側の組み立てミス)。
        /// </summary>
        private static void AttachZoneMasks(
            MaskSnapshot masks, List<(string zoneId, string path, bool include)> zoneMasks) {
            if (zoneMasks == null || zoneMasks.Count == 0) {
                return;
            }
            foreach (var (zoneId, path, include) in zoneMasks) {
                var (iw, ih, ibytes) = ReadRaw(path, 1);
                if (iw != masks.width || ih != masks.height) {
                    throw new InvalidOperationException(
                        $"ゾーン別マスク寸法 {iw}x{ih} が mask.raw 寸法 {masks.width}x{masks.height} と不一致: {path}");
                }
                var arr = ToBoolMask(ibytes, iw * ih);
                var dict = include
                    ? (masks.zoneIncludes ??= new Dictionary<string, NativeBitMask>())
                    : (masks.zones ??= new Dictionary<string, NativeBitMask>());
                if (dict.TryGetValue(zoneId, out var earlier)) {
                    earlier.Release();
                }
                dict[zoneId] = NativeBitMask.FromBools(arr, iw, ih);
            }
        }

        // 布の場所の raw(ReadRaw の 1 バイト/画素)を読んで MaskSnapshot へ取り付ける。path が空なら何もしない。
        private static void AttachClothArea(MaskSnapshot masks, string path) {
            if (string.IsNullOrEmpty(path)) {
                return;
            }
            var (hw, hh, bytes) = ReadRaw(path, 1);
            if (hw != masks.width || hh != masks.height) {
                throw new InvalidOperationException($"布の場所の寸法 {hw}x{hh} が mask.raw 寸法 {masks.width}x{masks.height} と不一致: {path}");
            }
            masks.clothArea = NativeBitMask.FromBools(ToBoolMask(bytes, hw * hh), hw, hh);
        }

        // ─── --batch: 同一入力・複数ゾーン設定をまとめて処理 ───
        // 各ケースは元入力のクローンから始め、マスクも複製して渡す。shareSelection が false なら
        // ケースを跨いだ状態の持ち越しは無い。true なら選択の結果だけを製品のプレビューと同じ規則で持ち越す
        // (どちらも単発実行と byte 一致することをテストで検証している)。
        private static int RunBatch(string batchPath) {
            var cfg = JsonSerializer.Deserialize<BatchConfig>(File.ReadAllText(batchPath), CaseInsensitiveJson);

            var (w, h, basePixels) = ReadRgbaRaw(cfg.input);

            var (mw, mh, common) = ReadMaskRaw(cfg.mask);
            var selCache = cfg.shareSelection ? new SelectionCache() : null;
            var ids = cfg.shareSelection ? new Dictionary<string, string>() : null;
            try {
                foreach (var c in cfg.cases) {
                    var (zoneList, st, zoneMasks, _) = LoadZones(c.zones, ids, bySlot: true);
                    if (selCache != null) {
                        // 今のケースに無いゾーンの選択(4K で 1 つ 64MB)は捨てる。製品が毎回生きているゾーンだけ残すのと同じ。
                        var live = new List<string>();
                        foreach (var z in zoneList) {
                            live.Add(z.id);
                        }
                        selCache.RetainOnly(live);
                    }
                    var pixels = (Color32[])basePixels.Clone();
                    var masks = new MaskSnapshot {
                        common = NativeBitMask.FromBools(common, mw, mh),
                        width = mw,
                        height = mh,
                        zones = null,
                    };
                    AttachZoneMasks(masks, zoneMasks);
                    AttachClothArea(masks, c.clothArea);
                    ProcessZones(pixels, w, h, masks, zoneList, st, selCache, source: basePixels);
                    masks.Release();
                    WriteRawRgba(c.@out, w, h, pixels);
                    Console.WriteLine($"OK {w}x{h} -> {c.@out} (zones={zoneList.Count})");
                }
            } finally {
                selCache?.Dispose();
            }
            return 0;
        }

        // ─── --session: 連続適用セッション(SelectionCache 持ち越し)の再現 ───
        // 製品のプレビュー生成は毎回ソース画素から処理し直すが、SelectionCache を
        // セッション内で持ち越す(PreviewView._selectionCache)。ここを再現し、
        // 「各ステップの出力がフレッシュ単発実行と byte 一致するか」を Python 側テスト
        // (test_session_state.py)が検証する。キーの取りこぼし=誤ヒットはここで露見する。
        // drag の手は、操作中のコマ(PreviewPipeline.ScheduleProxyPreview)と同じ組み立てで回す: 縮小用の選択キャッシュを別に持ち越し、
        // 元の解像度の地図と選択は確定と同じキャッシュを使う。確定 → ドラッグの数十コマ → 確定、の並びの速さと出力を見るのに使う。
        private static unsafe int RunSession(string sessionPath) {
            var cfg = JsonSerializer.Deserialize<SessionConfig>(File.ReadAllText(sessionPath), CaseInsensitiveJson);

            var (w, h, basePixels) = ReadRgbaRaw(cfg.input);

            var selCache = new SelectionCache();
            // 手ごとの内訳(PHASE/SUBPHASE)を出す。2 手目以降は JIT・初回確保を含まない暖機後の
            // 値になるので、性能計測(dev_safe/scripts/perf_bench.py)はこの経路を使う。
            DebugCaptureHooks.OnPerfReport += WritePerfPhases;
            var ids = new Dictionary<string, string>();
            using var proxySelCache = new SelectionCache();
            Color32[] proxyRaw = null, proxyStats = null;
            int proxyW = 0, proxyH = 0;
            if (cfg.steps.Exists(s => s.drag)) {
                PixelProcessor.ComputeFitSize(w, h, IrocaConsts.Preview.ProxyMaxSize, out proxyW, out proxyH, out float proxyScale);
                proxyRaw = PixelProcessor.BoxDownsample(basePixels, w, h, proxyW, proxyH, proxyScale);
                proxyStats = ProxyStatsPixels(basePixels, w, h);
            }
            int step = 0;
            foreach (var s in cfg.steps) {
                var (mw, mh, common) = ReadMaskRaw(s.mask);
                var masks = new MaskSnapshot {
                    common = NativeBitMask.FromBools(common, mw, mh),
                    width = mw,
                    height = mh,
                    zones = null,
                };
                var (zoneList, st, zoneMasks, _) = LoadZones(s.zones, ids);
                AttachZoneMasks(masks, zoneMasks);
                AttachClothArea(masks, s.clothArea);
                if (s.drag) {
                    var frame = (Color32[])proxyRaw.Clone();
                    fixed (Color32* fullPx = basePixels) {
                        var settings = st.ToRecolorSettings();
                        var from = PixelProcessor.TryCreateProxyFromFull(fullPx, w, h, in settings, masks, selCache, zoneList);
                        ProcessZones(frame, proxyW, proxyH, masks, zoneList, st, proxySelCache, source: proxyRaw, proxyFrom: from, stats: proxyStats);
                    }
                    masks.Release();
                    WriteRawRgba(s.@out, proxyW, proxyH, frame);
                    Console.WriteLine($"OK-SESSION step={step} {proxyW}x{proxyH} -> {s.@out} (zones={zoneList.Count}, drag)");
                    step++;
                    continue;
                }
                var pixels = (Color32[])basePixels.Clone();
                ProcessZones(pixels, w, h, masks, zoneList, st, selCache, source: basePixels);
                masks.Release();
                WriteRawRgba(s.@out, w, h, pixels);
                Console.WriteLine($"OK-SESSION step={step} {w}x{h} -> {s.@out} (zones={zoneList.Count})");
                step++;
            }
            return 0;
        }

        // ─── 選択キャッシュキー(BuildSelectionKey)の網羅性監査 ───
        // ColorZone の各 public フィールドを 1 つずつ摂動し、キーが変化するかを
        // "SELKEY <field> <0|1>" 行で stdout に出す(摂動不能な型は "?" )。新しい選択の鍵(material: true)は "SELKEY-MATERIAL <field> <0|1>"。
        // どのフィールドが選択に影響すべきかの判定は Python 側テスト
        // (scripts/golden/test_selection_key_audit.py) の分類台帳が行う。
        // フィールド追加時にキーへの反映を忘れると誤ヒット(古い選択のままのプレビュー)に
        // なるため、その取りこぼしを機械検出するのが目的。
        private static int RunSelectionKeyAudit() {
            // 直接呼ぶ(2026-10-27 まで名前の文字列で反射して呼んでいた。改名・引数の変更はコンパイルで分かる)。
            string KeyOf(ColorZone z, bool material = false) => PixelProcessor.BuildSelectionKey(
                z, edgeFeather: 0f, aaCleanup: 3, holeFillPasses: 5, holeFillMinNeighbors: 4,
                relaxedSatMin: 0.02f, maskW: 0, maskH: 0, mixtureBand: false, material: material);

            var baseline = new ColorZone();
            baseline.extraSamples = new List<Color> { new Color(0.3f, 0.4f, 0.5f, 1f) };
            string baseKey = KeyOf(baseline), baseMaterialKey = KeyOf(baseline, material: true);

            foreach (var f in typeof(ColorZone).GetFields(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)) {
                var z = baseline.Clone();
                if (!TryPerturbField(z, f)) {
                    Console.WriteLine($"SELKEY {f.Name} ?");
                    continue;
                }
                bool changed = KeyOf(z) != baseKey;
                Console.WriteLine($"SELKEY {f.Name} {(changed ? 1 : 0)}");
                Console.WriteLine($"SELKEY-MATERIAL {f.Name} {(KeyOf(z, material: true) != baseMaterialKey ? 1 : 0)}");
            }

            // 派生で選択に効く入力: 塗り先の色と模様保持(valueBlend)はそのものは鍵に入らないが、
            // NearWhiteRecolorIsGentle(白へ抜ける途中のほぼ白を 2 回目に戻すか)を通して選択を変える。鍵には
            // その bool が入っているので、gentle が変わる 2 つのゾーンで鍵が違うことを確かめる(1 本ずつ動かして
            // 鍵を見る上の監査では 1 つ動かしても bool が変わらないことがあり、bool を鍵から消しても気づけない)。
            // 色の淡い青のサンプル → 同じ色の塗り先・模様保持 1 なら gentle。暗い塗り先(明るさの上限に届かない)、
            // または模様保持 0(明るさが塗り先へ寄る)なら gentle ではない。
            var gentle = new ColorZone {
                sampleColor = new Color(0.55f, 0.70f, 0.95f, 1f),
                targetColor = new Color(0.55f, 0.70f, 0.95f, 1f),
                valueBlend = 1f,
            };
            var darkTarget = gentle.Clone();
            darkTarget.targetColor = new Color(0.05f, 0.05f, 0.05f, 1f);
            var lowBlend = gentle.Clone();
            lowBlend.valueBlend = 0f;
            string gentleKey = KeyOf(gentle);
            bool derived = KeyOf(darkTarget) != gentleKey && KeyOf(lowBlend) != gentleKey;
            Console.WriteLine($"SELKEY-DERIVED nearWhiteGentle {(derived ? 1 : 0)}");

            // 逆向き: その段(RecoverEnclosedNearWhite)が走らないゾーンでは、上と同じ 3 つ(gentle が変わる組)でも鍵が
            // 同じ(塗り先の色を動かすたびに選択を計算し直さない)。"SELKEY-INERT <名前> <1=鍵が同じ>"。走らないのは、
            // 色で選ばない(Rect)・ハイライト補助が切・サンプルの彩度が色相を信用するしきい(chromaThreshold +
            // ChromaConfidenceSpan)に届かない、のいずれか(PixelProcessor.EnclosedNearWhiteMayRun)。
            void Inert(string name, Action<ColorZone> off) {
                var a = gentle.Clone();
                var b = darkTarget.Clone();
                var c = lowBlend.Clone();
                off(a);
                off(b);
                off(c);
                string ka = KeyOf(a);
                bool same = KeyOf(b) == ka && KeyOf(c) == ka;
                Console.WriteLine($"SELKEY-INERT {name} {(same ? 1 : 0)}");
            }
            Inert("rectMode", z => z.mode = SelectionMode.Rect);
            Inert("highlightRecoveryOff", z => z.highlightRecovery = false);
            // サンプルの HSV の彩度は約 0.42。しきいを 0.40 にすると 0.40 + 0.10 に届かない。
            Inert("hueNotTrusted", z => z.chromaThreshold = 0.40f);

            // 新しい選択(material: true)は、ほぼ白を戻す段も、混色帯モードで変わる穴埋め・境界回復も持たない。どちらが変わっても
            // 鍵は同じ。旧い選択の鍵は混色帯モードで変わる(穴埋め・境界回復を行わなくなり、選択が変わる)。
            string FullKeyOf(ColorZone z, bool mixtureBand, bool material) => PixelProcessor.BuildSelectionKey(
                z, edgeFeather: 0f, aaCleanup: 3, holeFillPasses: 5, holeFillMinNeighbors: 4,
                relaxedSatMin: 0.02f, maskW: 0, maskH: 0, mixtureBand: mixtureBand, material: material);
            string materialKey = FullKeyOf(gentle, false, true);
            bool materialSame = FullKeyOf(darkTarget, false, true) == materialKey && FullKeyOf(lowBlend, false, true) == materialKey;
            Console.WriteLine($"SELKEY-INERT materialNearWhite {(materialSame ? 1 : 0)}");
            Console.WriteLine($"SELKEY-INERT materialMixtureBand {(FullKeyOf(gentle, true, true) == materialKey ? 1 : 0)}");
            Console.WriteLine($"SELKEY-DERIVED mixtureBand {(FullKeyOf(gentle, true, false) != FullKeyOf(gentle, false, false) ? 1 : 0)}");
            return 0;
        }

        // ─── RecolorPreview 自己検証(入力画像不要) ───
        // 合成した before/after で ComputeMetrics / BuildComparisonPanel を実 C# 実行し、
        // 既知の不変量(変化画素数・連結成分・パネル寸法・マゼンタ着色)を検証する。
        // 自動化(IrocaAutomation)は UnityEditor 依存で headless 実行できないため、Unity 非依存の
        // 診断ロジック本体をここで直接測る。1 件でも不変量に反したら非 0 を返す。
        // ─── RecolorPreview の出力の要約(入力画像不要) ───
        // 大きめの合成 before/after(64 の倍数でない寸法・疎な変化・塊・変化なし・1 行)で、変化の指標と比較パネルの
        // 中身(画素の FNV-1a)を 1 行ずつ出す。--previewselftest は 64x48 だけで並列の経路を通らないので、
        // 書き方を変えるときは基準と新の DLL でこの出力を突き合わせる(abcheck の checks/previewdump)。
        private static int RunPreviewDump() {
            var cases = new (string name, int w, int h, int seed, int density)[] {
                ("sparse-1500x1100", 1500, 1100, 11, 997),
                ("blobs-2048x1537", 2048, 1537, 23, 0),
                ("dense-777x513", 777, 513, 37, 3),
                ("none-1024x700", 1024, 700, 41, -1),
                ("row-4100x1", 4100, 1, 53, 5),
                ("col-1x3000", 1, 3000, 59, 7),
            };
            foreach (var (name, w, h, seed, density) in cases) {
                var before = new Color32[w * h];
                uint s = (uint)seed * 2654435761u;
                for (int i = 0; i < before.Length; i++) {
                    s = s * 1664525u + 1013904223u;
                    before[i] = new Color32((byte)(s >> 24), (byte)(s >> 16), (byte)(s >> 8), (byte)(200 + (s & 55)));
                }
                var after = (Color32[])before.Clone();
                if (density > 0) {
                    // ほぼ density 画素に 1 つ、ばらばらに変える
                    for (int i = 0; i < after.Length; i++) {
                        s = s * 1664525u + 1013904223u;
                        if ((s >> 8) % (uint)density == 0) {
                            after[i] = new Color32((byte)(after[i].r ^ 0x40), after[i].g, after[i].b, after[i].a);
                        }
                    }
                } else if (density == 0) {
                    // 大小の矩形の塊(重なり・端に触れるものを含む)
                    for (int k = 0; k < 40; k++) {
                        s = s * 1664525u + 1013904223u;
                        int x0 = (int)(s % (uint)w), y0 = (int)((s >> 11) % (uint)h);
                        int bw = 1 + (int)((s >> 3) % 300u), bh = 1 + (int)((s >> 17) % 200u);
                        for (int y = y0; y < Math.Min(h, y0 + bh); y++) {
                            for (int x = x0; x < Math.Min(w, x0 + bw); x++) {
                                int i = y * w + x;
                                after[i] = new Color32(after[i].r, (byte)(after[i].g ^ 0x21), after[i].b, after[i].a);
                            }
                        }
                    }
                }
                var m = RecolorPreview.ComputeMetrics(before, after, w, h);
                var panel = RecolorPreview.BuildComparisonPanel(before, after, w, h, RecolorPreview.DefaultMaxTile, out int pw, out int ph);
                ulong hash = 14695981039346656037UL;
                foreach (var c in panel) {
                    hash = (hash ^ c.r) * 1099511628211UL;
                    hash = (hash ^ c.g) * 1099511628211UL;
                    hash = (hash ^ c.b) * 1099511628211UL;
                    hash = (hash ^ c.a) * 1099511628211UL;
                }
                Console.WriteLine(
                    FormattableString.Invariant($"PREVIEWDUMP {name} total={m.totalPixels} changed={m.changedPixels} frac={m.changedFraction:R} ") +
                    FormattableString.Invariant($"bbox={m.bboxX},{m.bboxY},{m.bboxW},{m.bboxH} comps={m.componentCount} largest={m.largestComponentFraction:R} ") +
                    FormattableString.Invariant($"panel={pw}x{ph} hash={hash:x16}"));
            }
            return 0;
        }

        private static int RunPreviewSelfTest() {
            int fails = 0;
            void Check(bool cond, string label) {
                Console.WriteLine($"PREVIEWSELFTEST {(cond ? "PASS" : "FAIL")} {label}");
                if (!cond) {
                    fails++;
                }
            }

            // 64x48 の before(勾配)。after は矩形 [16,48)x[12,36) と孤立 2 画素だけ b を 128→129 に変える。
            // → 変化画素は「自分が変えた場所」だけと厳密に一致する。
            const int w = 64, h = 48;
            var before = new Color32[w * h];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    before[y * w + x] = new Color32((byte)((x * 4) & 255), (byte)((y * 4) & 255), 128, 255);
                }
            }

            var after = (Color32[])before.Clone();
            int rectCount = 0;
            for (int y = 12; y < 36; y++) {
                for (int x = 16; x < 48; x++) {
                    int i = y * w + x;
                    after[i] = new Color32(before[i].r, before[i].g, 129, 255);
                    rectCount++;
                }
            }
            // 矩形外の孤立 2 画素(別成分)。
            int iso0 = 2 * w + 2, iso1 = 45 * w + 61;
            after[iso0] = new Color32(before[iso0].r, before[iso0].g, 129, 255);
            after[iso1] = new Color32(before[iso1].r, before[iso1].g, 129, 255);
            int expectedChanged = rectCount + 2;   // 768 + 2

            var m = RecolorPreview.ComputeMetrics(before, after, w, h);
            Check(m.totalPixels == w * h, $"totalPixels={m.totalPixels}");
            Check(m.changedPixels == expectedChanged, $"changedPixels={m.changedPixels} (want {expectedChanged})");
            Check(m.componentCount == 3, $"componentCount={m.componentCount} (want 3)");
            // 最大成分は矩形(rectCount)。占有率 = rectCount / expectedChanged。
            float wantFrac = (float)rectCount / expectedChanged;
            Check(System.Math.Abs(m.largestComponentFraction - wantFrac) < 1e-4f,
                $"largestComponentFraction={m.largestComponentFraction:F5} (want {wantFrac:F5})");
            // bbox は孤立画素を含み (2,2)-(61,45) → x=2,y=2,w=60,h=44。
            Check(m.bboxX == 2 && m.bboxY == 2 && m.bboxW == 60 && m.bboxH == 44,
                $"bbox=({m.bboxX},{m.bboxY},{m.bboxW},{m.bboxH}) (want 2,2,60,44)");

            // 等倍(64<=512)なのでタイルは 64x48、パネル幅 = 64*3 + gutter*2。
            RecolorPreview.ComputeTileSize(w, h, RecolorPreview.DefaultMaxTile, out int tw, out int th);
            Check(tw == 64 && th == 48, $"tile={tw}x{th} (want 64x48)");
            var panel = RecolorPreview.BuildComparisonPanel(
                before, after, w, h, RecolorPreview.DefaultMaxTile, out int pw, out int ph);
            int expW = tw * 3 + RecolorPreview.PanelGutter * 2;
            Check(pw == expW && ph == th, $"panel={pw}x{ph} (want {expW}x{th})");
            Check(panel.Length == pw * ph, $"panelLen={panel.Length}");

            // 縮小経路: 2000x1000 → 512x256。
            RecolorPreview.ComputeTileSize(2000, 1000, RecolorPreview.DefaultMaxTile, out int dw, out int dh);
            Check(dw == 512 && dh == 256, $"downscaleTile={dw}x{dh} (want 512x256)");

            // 変化マップタイル(右端, xOff = tw*2 + gutter*2)の内容確認。
            int changeXoff = tw * 2 + RecolorPreview.PanelGutter * 2;
            // 矩形中央(変化) → マゼンタ。
            var cChanged = panel[24 * pw + (changeXoff + 32)];
            Check(cChanged.r == 255 && cChanged.g == 0 && cChanged.b == 255, "changeTile center is magenta");
            // 左上角(0,0 は非変化) → グレー(r==g==b, 非マゼンタ)。
            var cUnchanged = panel[0 * pw + (changeXoff + 0)];
            Check(cUnchanged.r == cUnchanged.g && cUnchanged.g == cUnchanged.b &&
                  !(cUnchanged.r == 255 && cUnchanged.g == 0 && cUnchanged.b == 255), "changeTile corner is gray");

            Console.WriteLine(fails == 0 ? "PREVIEWSELFTEST ALL PASS" : $"PREVIEWSELFTEST {fails} FAILED");
            return fails == 0 ? 0 : 4;
        }

        // ─── ネイティブメモリの自己検証(入力画像不要) ───
        // 作業配列(WorkPools)と色の表(PixelProcessor.Palette.cs)は Mono のヒープの外に置き、色の表は参照の数で
        // 解放する。処理の後に ReleaseWorkBuffers を呼ぶと LiveBytes が 0 に戻ること(数え漏れ・返し忘れが無いこと)を、
        // 色の表を作る経路・作らない経路・取り消し・使用中の表の追い出しで確かめる。追い出した表を使い終わる前に
        // 解放する誤りがあると、解放した大きい領域は OS へ戻るので、読んだ時点でアクセス違反で落ちる(非 0 で終わる)。
        private static int RunNativeMemorySelfTest() {
            int fails = 0;
            void Check(bool cond, string label) {
                Console.WriteLine($"NATIVEMEMSELFTEST {(cond ? "PASS" : "FAIL")} {label}");
                if (!cond) {
                    fails++;
                }
            }

            // 色の種類が少ない画像(色の表を作る。帯ごとに濃淡 7 段)と、ノイズで種類が多い画像(作らない)。
            Color32[] Flat(int n, int seed) {
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++) {
                    for (int x = 0; x < n; x++) {
                        byte shade = (byte)(120 + ((x + y) % 7) * 10);
                        px[y * n + x] = (((x / 37) + (y / 53) + seed) % 4) switch {
                            0 => new Color32(shade, 40, 40, 255),
                            1 => new Color32(40, shade, 60, 255),
                            2 => new Color32(230, 230, 230, 255),
                            _ => new Color32(30, 30, (byte)(shade / 2), 255),
                        };
                    }
                }
                return px;
            }
            Color32[] Noise(int n) {
                var rng = new System.Random(12345);
                var px = new Color32[n * n];
                for (int i = 0; i < px.Length; i++) {
                    px[i] = new Color32((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), 255);
                }
                return px;
            }
            var zone = new ColorZone {
                name = "nativemem",
                enabled = true,
                mode = SelectionMode.ColorPick,
                selectionMethod = SelectionDefaults.ForNewZones,
                sampleColor = new Color(170 / 255f, 40 / 255f, 40 / 255f),
                targetColor = new Color(0.2f, 0.4f, 0.9f),
                tolerance = 0.3f,
            };
            zone.EnsureId();
            var zones = new List<ColorZone> { zone };
            var settings = new SettingsCfg().ToRecolorSettings();
            Color32[] Run(Color32[] src, int n, System.Threading.CancellationToken ct = default) {
                var px = (Color32[])src.Clone();
                PixelProcessor.ProcessPixelsArray(px, n, n, null, zones, settings, ct);
                return px;
            }
            bool Same(Color32[] a, Color32[] b) {
                if (a == null || b == null || a.Length != b.Length) {
                    return false;
                }
                for (int i = 0; i < a.Length; i++) {
                    if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a) {
                        return false;
                    }
                }
                return true;
            }
            long Live() => IrocaNativeMemory.LiveBytes;
            long PoolFree() => WorkPools.Float.FreeBytes + WorkPools.Bool.FreeBytes + WorkPools.Byte.FreeBytes
                               + WorkPools.Rgba32.FreeBytes + WorkPools.Int.FreeBytes;
            int PoolRented() => WorkPools.Float.RentedCount + WorkPools.Bool.RentedCount + WorkPools.Byte.RentedCount
                                + WorkPools.Rgba32.RentedCount + WorkPools.Int.RentedCount;

            long start = Live();
            Check(start == 0, $"start live={start}");

            // 1) 色の表を作る経路。表はキャッシュに残る(プールの空きを除いた分 = 色の表。番号だけで 4 バイト/画素)。
            const int N = 1024;
            var flatA = Flat(N, 0);
            var outA = Run(flatA, N);
            long paletteA = Live() - PoolFree();
            Check(PoolRented() == 0, $"palette path: all work arrays returned (rented={PoolRented()})");
            Check(paletteA >= (long)N * N * sizeof(int), $"palette cached bytes={paletteA}");
            var outA2 = Run(flatA, N);   // キャッシュに当たる
            Check(Same(outA, outA2), "cache hit: output same");
            Check(Live() - PoolFree() == paletteA, $"cache hit: no new palette (bytes={Live() - PoolFree()}, want {paletteA})");
            PixelProcessor.ReleaseWorkBuffers();
            Check(Live() == start, $"after release (palette) live={Live()}");

            // 2) 色の表を作らない経路(画素ごとの HSV を作業配列から借りる)。
            const int NN = 512;
            Run(Noise(NN), NN);
            Check(PoolRented() == 0, $"no-palette path: all work arrays returned (rented={PoolRented()})");
            Check(Live() == PoolFree(), $"no-palette path: nothing but pool free blocks (live={Live()}, free={PoolFree()})");
            PixelProcessor.ReleaseWorkBuffers();
            Check(Live() == start, $"after release (no palette) live={Live()}");

            // 3) 途中で取り消す。取り消す時期をずらして何度か回し、どこで抜けても返し忘れが無いこと。
            const int NB = 2048;
            var flatB = Flat(NB, 1);
            for (int k = 0; k < 8; k++) {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(5 + 15 * k));
                try { Run(flatB, NB, cts.Token); } catch (OperationCanceledException) { } catch (AggregateException ae) when (ae.InnerException is OperationCanceledException) { }
            }
            Check(PoolRented() == 0, $"cancelled: all work arrays returned (rented={PoolRented()})");
            PixelProcessor.ReleaseWorkBuffers();
            Check(Live() == start, $"after release (cancelled) live={Live()}");

            // 4) 使っている表を追い出す。大きい画像 C を別スレッドで処理している間に、別の大きい画像 D の処理と
            //    ReleaseWorkBuffers(キャッシュの全消去)を繰り返す。C の表はキャッシュから外れても、C が使い終わる
            //    まで解放されてはいけない(出力が単独で処理したときと同じで、落ちないこと)。
            var flatC = Flat(NB, 2);
            var flatD = Flat(NB, 3);
            var refC = Run(flatC, NB);
            PixelProcessor.ReleaseWorkBuffers();
            bool allSame = true;
            int overlapRuns = 0;
            for (int round = 0; round < 3; round++) {
                Color32[] gotC = null;
                var t = System.Threading.Tasks.Task.Run(() => gotC = Run(flatC, NB));
                while (!t.IsCompleted) {
                    Run(flatD, NB);
                    PixelProcessor.ReleaseWorkBuffers();
                    overlapRuns++;
                }
                t.Wait();
                allSame &= Same(refC, gotC);
            }
            Check(allSame, $"evicted palette in use: output same (overlapping runs={overlapRuns})");
            Check(PoolRented() == 0, $"evicted: all work arrays returned (rented={PoolRented()})");
            PixelProcessor.ReleaseWorkBuffers();
            Check(Live() == start, $"after release (evicted in use) live={Live()}");

            // 5) 持ち主の型(NativeBuffer)の決まり。用途ごとに数える・最後の Release で解放する・返しすぎと解放後の
            //    AddRef は投げる・返し忘れはファイナライザが解放して用途つきで数える。
            long otherBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Other);
            var nb = new NativeBuffer(4096, NativeUsage.Other);
            Check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Other) == otherBefore + 4096 && nb.Ptr != IntPtr.Zero && nb.RefCount == 1,
                "buffer: allocated and counted by usage");
            Check(IrocaNativeMemory.PeakBytesOf(NativeUsage.Other) >= otherBefore + 4096, "buffer: peak recorded");
            nb.AddRef();
            nb.Release();
            Check(nb.Ptr != IntPtr.Zero && nb.RefCount == 1, "buffer: alive while a reference is held");
            nb.Release();
            Check(nb.Ptr == IntPtr.Zero && IrocaNativeMemory.LiveBytesOf(NativeUsage.Other) == otherBefore, "buffer: freed on the last release");
            bool threw = false;
            try { nb.Release(); } catch (InvalidOperationException) { threw = true; }
            Check(threw, "buffer: over-release throws");
            threw = false;
            try { nb.AddRef(); } catch (ObjectDisposedException) { threw = true; }
            Check(threw, "buffer: AddRef after release throws");

            int finOther = IrocaNativeMemory.FinalizedCount(NativeUsage.Other);
            LeakNativeBuffer();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(IrocaNativeMemory.FinalizedCount(NativeUsage.Other) == finOther + 1
                  && IrocaNativeMemory.LiveBytesOf(NativeUsage.Other) == otherBefore,
                "buffer: a forgotten buffer is freed and counted by the finalizer");
            // ここまでの処理(取り消し・使っている表の追い出しを含む)で、持ち主が返し忘れた塊は無い。
            foreach (NativeUsage u in new[] { NativeUsage.Work, NativeUsage.Pixels, NativeUsage.Palette, NativeUsage.Selection, NativeUsage.Mask }) {
                Check(IrocaNativeMemory.FinalizedCount(u) == 0, $"no buffer of {u} was left to the finalizer (count={IrocaNativeMemory.FinalizedCount(u)})");
                Check(IrocaNativeMemory.LiveBytesOf(u) == 0, $"nothing of {u} is left (live={IrocaNativeMemory.LiveBytesOf(u)})");
            }
            Check(IrocaNativeMemory.PeakBytesOf(NativeUsage.Palette) >= (long)N * N * sizeof(int), "palette peak recorded");
            Check(IrocaNativeMemory.PeakBytesOf(NativeUsage.Work) > 0, "work pool peak recorded");

            // 6) 選択キャッシュの強さ(NativeRunLengthFloats。NativeBuffer の参照の数)。写している途中に辞書から外されても、
            //    写し終えるまで解放されず、写し終えた時点で解放される。Dispose の後は何も残らない。
            {
                const int SW = 64, SH = 32;
                var strengthIn = new float[SW * SH];
                for (int i = 0; i < strengthIn.Length; i++) {
                    strengthIn[i] = (i % 97) / 97f;
                }
                var cache = new SelectionCache();
                var storedCommon = NativeBitMask.Allocate(SW, SH);
                var otherCommon = NativeBitMask.Allocate(SW, SH);
                unsafe {
                    fixed (float* sp = strengthIn) {
                        cache.StoreFrom("z", "k", sp, default, storedCommon, null, SW, SH, SW, SH);
                    }
                }
                // 強さは行ごとのランレングス(NativeRunLengthFloats)で持つ。この並びは隣どうしがみな違う値なので畳めず、
                // 全画素の float に行の表(SH+1 語)と行ごとのヘッダ(SH 語)を足した大きさを超えない。
                long sel = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
                Check(sel > 0 && sel <= ((long)SW * SH + 2L * SH + 1) * sizeof(float), $"selection: stored (live={sel})");
                var copied = new float[SW * SH];
                bool hit;
                unsafe {
                    fixed (float* dp = copied) {
                        hit = cache.TryCopy("z", "k", SW, SH, dp, otherCommon, null, (c, zm) => {
                            cache.Clear();   // 写している途中に外す
                            return true;
                        }, out _);
                    }
                }
                Check(hit && copied.AsSpan().SequenceEqual(strengthIn), "selection: copied while detached in the middle");
                Check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) == 0,
                    $"selection: freed when the copy ends (live={IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection)})");
                Check(!cache.TryGet("z", "k", SW, SH), "selection: cleared entry is gone");
                Check(storedCommon.RefCount == 1 && otherCommon.RefCount == 1, "selection: masks are released with the entry");
                storedCommon.Release();
                otherCommon.Release();
                unsafe {
                    fixed (float* sp = strengthIn) {
                        cache.StoreFrom("z", "k", sp, default, null, null, 0, 0, SW, SH);
                        cache.StoreFrom("z", "k2", sp, default, null, null, 0, 0, SW, SH);   // 同じ寸法なら使い回す
                    }
                }
                Check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) == sel,
                    "selection: the same zone reuses its buffer");
                cache.Dispose();
                Check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) == 0 && IrocaNativeMemory.FinalizedCount(NativeUsage.Selection) == 0,
                    "selection: nothing left after Dispose");
            }

            // 6b) 選択キャッシュが覚える原本のハッシュ(色の表の鍵)。原本が替わる Clear・取り消した計算・読んでいる間の Clear の
            //     どれでも、前の原本のハッシュを次の原本に使わない。寸法が違えば使わない。
            {
                var cache = new SelectionCache();
                Check(!cache.TryGetSourceHash(8, 4, out _, out int e0), "source hash: none at first");
                cache.StoreSourceHash(8, 4, 0x1234UL, e0);
                Check(cache.TryGetSourceHash(8, 4, out ulong got, out _) && got == 0x1234UL, "source hash: remembered");
                Check(!cache.TryGetSourceHash(8, 5, out _, out _), "source hash: another size does not hit");
                cache.Clear();
                Check(!cache.TryGetSourceHash(8, 4, out _, out int e1), "source hash: forgotten on Clear");
                cache.Clear();   // 読んでいる間に原本が替わった
                cache.StoreSourceHash(8, 4, 0x5678UL, e1);
                Check(!cache.TryGetSourceHash(8, 4, out _, out int e2), "source hash: not stored after a Clear in between");
                using (var cts = new System.Threading.CancellationTokenSource()) {
                    cts.Cancel();
                    cache.StoreSourceHash(8, 4, 0x5678UL, e2, cts.Token);
                }
                Check(!cache.TryGetSourceHash(8, 4, out _, out int e3), "source hash: not stored by a cancelled run");
                cache.StoreSourceHash(8, 4, 0x9ABCUL, e3);
                cache.Dispose();
                Check(!cache.TryGetSourceHash(8, 4, out _, out int e4), "source hash: forgotten on Dispose");
                cache.StoreSourceHash(8, 4, 0x9ABCUL, e4);
                Check(!cache.TryGetSourceHash(8, 4, out _, out _), "source hash: not stored after Dispose");
            }

            // 7) 作業配列のプールの決まり(テスト用の別のプールで)。手元の量は直近の貸し出し中の最大量の HoldFactor 倍まで
            //    (新しく作るときに空きを大きい順に手放す)。ReleaseFree で直近の最大量を今の貸し出し中の量へ戻す。
            //    検証用(IROCA_POOL_POISON=1)では、返した塊は寝かせるので、返したものをもう一度返すと投げる。
            //    検証用のはみ出し検出(IROCA_NATIVE_GUARD=1)では、返した塊をその場で解放する(解放後の読み書きを捕まえる)。
            bool poison = Environment.GetEnvironmentVariable("IROCA_POOL_POISON") == "1";
            var pool = new NativeWorkPool<float>(maxPerClass: 4);
            const int MB = 1 << 18;   // float で 1MB
            unsafe {
                long workBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Work);
                float* a = pool.Rent(MB);
                long workRented = IrocaNativeMemory.LiveBytesOf(NativeUsage.Work);
                pool.Return(a);
                if (IrocaNativeMemory.GuardPages) {
                    // 2026-11-10 まで、返した塊は解放されずにファイナライザまで残っていた。
                    Check(workRented >= workBefore + (long)MB * sizeof(float)
                          && IrocaNativeMemory.LiveBytesOf(NativeUsage.Work) == workBefore && pool.FreeBytes == 0,
                        $"pool (guard): a returned block is freed right away (work before={workBefore}, rented={workRented}, "
                        + $"after={IrocaNativeMemory.LiveBytesOf(NativeUsage.Work)})");
                } else if (poison) {
                    threw = false;
                    float* other = pool.Rent(MB);   // 寝かせている間は同じ塊を貸さない
                    try { pool.Return(a); } catch (InvalidOperationException) { threw = true; }
                    Check(threw && other != a, "pool (poison): returning a returned block again throws");
                    pool.Return(other);

                    // 置き場を共有する 2 つのプールは、合わせて 8 × 2 個まで寝かせる(2026-11-10 まで全部で 8 個に縮んでいた)。
                    // 2 つから 6 個ずつ(合わせて 12 個 > 8)返した後に借り直しても、返した塊は 1 つも貸し直されない。
                    var shared = new NativeBlockStore();
                    var pf = new NativeWorkPool<float>(maxPerClass: 4, shared);
                    var pi = new NativeWorkPool<int>(maxPerClass: 4, shared);
                    const int K = 6;
                    var first = new IntPtr[2 * K];
                    for (int k = 0; k < K; k++) {
                        first[2 * k] = (IntPtr)pf.Rent(MB);
                        first[2 * k + 1] = (IntPtr)pi.Rent(MB);   // int も 1MB(同じ区分の塊)
                    }
                    for (int k = 0; k < K; k++) {
                        pf.Return((float*)first[2 * k]);
                        pi.Return((int*)first[2 * k + 1]);
                    }
                    var returned = new HashSet<IntPtr>(first);
                    var again = new IntPtr[2 * K];
                    int relent = 0;
                    for (int k = 0; k < K; k++) {
                        again[2 * k] = (IntPtr)pf.Rent(MB);
                        again[2 * k + 1] = (IntPtr)pi.Rent(MB);
                        relent += (returned.Contains(again[2 * k]) ? 1 : 0) + (returned.Contains(again[2 * k + 1]) ? 1 : 0);
                    }
                    Check(relent == 0, $"pool (poison): two pools sharing a store keep 8 returned blocks each (lent again={relent})");
                    for (int k = 0; k < K; k++) {
                        pf.Return((float*)again[2 * k]);
                        pi.Return((int*)again[2 * k + 1]);
                    }
                    pf.ReleaseFree();
                    pi.ReleaseFree();
                    Check(pf.RentedBytes == 0 && pi.RentedBytes == 0 && pf.FreeBytes == 0 && pi.FreeBytes == 0,
                        "pool (poison): shared store emptied by ReleaseFree of both pools");
                } else {
                    float* b = pool.Rent(2 * MB);
                    pool.Return(b);
                    Check(pool.FreeBytes == 3L * MB * sizeof(float) && pool.PeakRentedBytes == 2L * MB * sizeof(float),
                        $"pool: free blocks kept within the hold limit (free={pool.FreeBytes}, peak={pool.PeakRentedBytes})");
                    float* c = pool.Rent(4 * MB);   // 手元が 1+2+4 = 7MB > 1.5 × 4MB なので、2MB の空きを手放す
                    Check(pool.FreeBytes == 1L * MB * sizeof(float) && pool.RentedBytes == 4L * MB * sizeof(float),
                        $"pool: the largest free block is released over the hold limit (free={pool.FreeBytes}, rented={pool.RentedBytes})");
                    pool.Return(c);

                    // 置き場を共有するプールは、区分ごとに残す数も置き場で 1 つ(最大の上限)。2026-12-24 まで返したプールの上限で数えていて、
                    // float の空きが並ぶところへ同じ大きさの Color32 を返すたびに捨て、次の処理で作り直していた。
                    var store = new NativeBlockStore();
                    var many = new NativeWorkPool<float>(maxPerClass: 3, store);
                    var few = new NativeWorkPool<int>(maxPerClass: 1, store);
                    float* m1 = many.Rent(MB), m2 = many.Rent(MB);
                    int* f1 = few.Rent(MB);
                    many.Return(m1);
                    many.Return(m2);
                    few.Return(f1);
                    Check(many.FreeBytes + few.FreeBytes == 3L * MB * sizeof(float),
                        $"pool: a shared store keeps blocks up to the largest limit (free={many.FreeBytes} + {few.FreeBytes})");
                    many.ReleaseFree();
                    few.ReleaseFree();
                }
            }
            pool.ReleaseFree();
            Check(pool.FreeBytes == 0 && pool.RentedBytes == 0 && pool.PeakRentedBytes == 0, "pool: ReleaseFree drops free blocks and resets the peak");
            Check(Live() == start, $"after the pool rules live={Live()}");

            // 8) 色ごとの数え上げ(Histogram.AccumulateParallelRowsNative)は、ワーカーが途中で入れ替わっても、
            //    ワーカーごとの集計を並列度の本数までしか借りない。各塊で眠って入れ替わりを起こす(Parallel.ForEach は
            //    長く動いたワーカーを新しいワーカーへ替え、そのたびに初期化を呼ぶ)。結果は逐次に数えたものと同じ。
            unsafe {
                const int HistBins = 1 << 16, HistRows = 48, HistWorkers = 2;
                int intBefore = WorkPools.Int.RentedCount;
                int* hist = WorkPools.Int.Rent(HistBins);
                new Span<int>(hist, HistBins).Clear();
                int maxRented = 0;
                int chunks = 0;
                int counted = Histogram.AccumulateParallelRowsNative(0, HistRows, hist, HistBins, (y0, y1, local) => {
                    System.Threading.Interlocked.Increment(ref chunks);
                    int now = WorkPools.Int.RentedCount - intBefore - 1;   // 1 は結果を入れる hist
                    int seen;
                    while (now > (seen = System.Threading.Volatile.Read(ref maxRented))
                           && System.Threading.Interlocked.CompareExchange(ref maxRented, now, seen) != seen) {
                    }
                    System.Threading.Thread.Sleep(150);
                    for (int y = y0; y < y1; y++) {
                        local[(y * 2654435761u) % HistBins]++;
                        local[y]++;
                    }
                    return 2 * (y1 - y0);
                }, default, maxWorkers: HistWorkers);
                bool same = counted == 2 * HistRows;
                var want = new int[HistBins];
                for (int y = 0; y < HistRows; y++) {
                    want[(y * 2654435761u) % HistBins]++;
                    want[y]++;
                }
                for (int b = 0; b < HistBins && same; b++) {
                    same = hist[b] == want[b];
                }
                WorkPools.Int.Return(hist);
                Check(same, "histogram: parallel count equals the serial count");
                Check(chunks > HistWorkers && maxRented >= 1 && maxRented <= HistWorkers,
                    $"histogram: per-worker counts stay within the degree of parallelism (chunks={chunks}, rented at most={maxRented}, workers={HistWorkers})");
                Check(WorkPools.Int.RentedCount == intBefore, "histogram: per-worker counts are returned");
            }
            WorkPools.ReleaseFree();
            Check(Live() == start, $"after the histogram live={Live()}");

            // 9) ゾーンの中で書いてから読む作業配列(除外フラグ・混色帯の被覆率)は、ゾーンの終わりに返す。2 ゾーン・
            //    混色帯モード(境界クリーンアップ ON の有彩サンプル)・共通の除外マスクありで、各ゾーンの照合の直後
            //    (デバッグ記録の最初の呼び出し)に借りている本数が同じ。2026-11-13 まで、2 つ目のゾーンの選択の間も
            //    1 つ目のゾーンが借りた 2 本が寝ていた。
            {
                const int Z = 256;
                var src = Flat(Z, 0);
                var excl = new bool[Z * Z];
                for (int y = 0; y < Z; y++) {
                    for (int x = 0; x < Z; x++) {
                        excl[y * Z + x] = x >= 100 && x < 110;
                    }
                }
                var z2 = new ColorZone {
                    name = "nativemem2",
                    enabled = true,
                    mode = SelectionMode.ColorPick,
                    selectionMethod = SelectionDefaults.ForNewZones,
                    sampleColor = new Color(40 / 255f, 170 / 255f, 60 / 255f),
                    targetColor = new Color(0.9f, 0.6f, 0.1f),
                    tolerance = 0.3f,
                };
                z2.EnsureId();
                var two = new List<ColorZone> { zone, z2 };
                var probe = new RentedAtMatch(() => PoolRented());
                var masks = new MaskSnapshot { common = NativeBitMask.FromBools(excl, Z, Z), width = Z, height = Z, zones = null };
                var px = (Color32[])src.Clone();
                PixelProcessor.ProcessPixelsArray(px, Z, Z, masks, two, settings, default, probe);
                masks.Release();
                Check(!Same(px, src), "zone buffers: the two-zone run recolors something");
                Check(probe.Counts.Count == 2 && probe.Counts[0] == probe.Counts[1],
                    $"zone buffers: the second zone starts with the same number of rented blocks ({string.Join(",", probe.Counts)})");
                Check(PoolRented() == 0, $"zone buffers: all returned (rented={PoolRented()})");
            }
            PixelProcessor.ReleaseWorkBuffers();
            Check(Live() == start, $"after the zone buffers live={Live()}");

            Console.WriteLine(fails == 0 ? "NATIVEMEMSELFTEST ALL PASS" : $"NATIVEMEMSELFTEST {fails} FAILED");
            return fails == 0 ? 0 : 4;
        }

        /// <summary>各ゾーンの照合の直後(その段の記録が最初に呼ばれた時)に、プールから借りている本数を控える。</summary>
        private sealed class RentedAtMatch : IDebugCapture {
            private readonly Func<int> _rented;
            public readonly List<int> Counts = new List<int>();
            public RentedAtMatch(Func<int> rented) { _rented = rented; }
            public void BeginCapture(int width, int height) { }
            private string _lastZone;
            // 旧の選択は照合(Match)を記録するが、新しい選択(領域と素材の地図)は記録しない。どちらでも「選択が終わった直後」を
            // 取れるよう、ゾーンごとに最初に記録された段(選択の後・再着色の前)で数える。
            public void RecordStage(string zoneId, string stageName, float[] strength, int width, int height) {
                if (zoneId != _lastZone) {
                    _lastZone = zoneId;
                    Counts.Add(_rented());
                }
            }
            public void RecordDecontamination(string zoneId, bool[] aaMask, int width, int height) { }
            public void RecordRecolorBranches(string zoneId, byte[] branchMap, int width, int height) { }
            public void RecordMatchReasons(string zoneId, byte[] reasons, int width, int height) { }
            public void RecordMaterialTrace(string zoneId, MaterialTrace trace) { }
        }

        /// <summary>
        /// --bitmaskselftest: NativeBitMask と MaskRle.EncodeBits / DecodeBits / EncodeBitsIfAny。bool[] の口(Encode・Decode・
        /// EncodeIfAny・MaskSnapshot.Pack)と同じ文字列・同じビットになること。参照の数・書く前の写し(Writable)・
        /// 終わったときにマスクの用途の量が 0 に戻ること。
        /// </summary>
        private static unsafe int RunBitMaskSelfTest() {
            int fails = 0;
            void Check(bool cond, string label) {
                Console.WriteLine($"BITMASKSELFTEST {(cond ? "PASS" : "FAIL")} {label}");
                if (!cond) {
                    fails++;
                }
            }
            bool SameBits(NativeBitMask m, ulong[] packed) {
                if (m == null || packed == null || m.Words != packed.Length) {
                    return false;
                }
                for (int k = 0; k < packed.Length; k++) {
                    if (m.Bits[k] != packed[k]) {
                        return false;
                    }
                }
                return true;
            }
            long live0 = IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask);
            var rng = new System.Random(20261028);
            bool[] Runs(int n, int meanRun, bool startTrue) {
                var m = new bool[n];
                bool v = startTrue;
                for (int i = 0; i < n;) {
                    int run = 1 + rng.Next(meanRun * 2);
                    for (int k = 0; k < run && i < n; k++, i++) {
                        m[i] = v;
                    }
                    v = !v;
                }
                return m;
            }
            bool[] Filled(int n, bool v) {
                var m = new bool[n];
                for (int i = 0; i < n; i++) {
                    m[i] = v;
                }
                return m;
            }
            var cases = new List<(string label, bool[] m, int w, int h)> {
                ("37x29 short runs", Runs(37 * 29, 3, false), 37, 29),
                ("37x29 starts true", Runs(37 * 29, 40, true), 37, 29),
                ("640x480 long runs", Runs(640 * 480, 900, false), 640, 480),
                ("64x1 all true", Filled(64, true), 64, 1),
                ("65x1 all true", Filled(65, true), 65, 1),
                ("70x3 all false", Filled(210, false), 70, 3),
                ("1x1 true", Filled(1, true), 1, 1),
                ("1x1 false", Filled(1, false), 1, 1),
            };
            foreach (var (label, b, w, h) in cases) {
                var m = NativeBitMask.FromBools(b, w, h);
                Check(SameBits(m, MaskSnapshot.Pack(b)), "FromBools equals Pack: " + label);
                // ヒープの外の版(自動調整の証拠。大きいマスクは語の区間ごとに並列に詰める)も同じ語の並び。
                var nb = NativeBools.CopyOf(b, w, h);
                Check(MaskSnapshot.Pack(nb).AsSpan().SequenceEqual(MaskSnapshot.Pack(b)), "Pack(NativeBools) equals Pack(bool[]): " + label);
                nb.Release();
                string viaBools = MaskRle.Encode(b, w, h);
                Check(MaskRle.EncodeBits(m) == viaBools, "EncodeBits equals Encode: " + label);
                Check(MaskRle.EncodeBitsIfAny(m) == MaskRle.EncodeIfAny(b, w, h), "EncodeBitsIfAny equals EncodeIfAny: " + label);
                var back = MaskRle.DecodeBits(viaBools);
                Check(back != null && back.Width == w && back.Height == h && SameBits(back, MaskSnapshot.Pack(b)),
                    "DecodeBits equals Pack: " + label);
                Check(m.Any() == (Array.IndexOf(b, true) >= 0), "Any: " + label);
                back?.Release();

                // ヒープの外の RLE(Undo の履歴): 保存形式の Base64 を解いた中身と同じバイト列で、展開すると同じビット。
                var rle = MaskRle.EncodeBitsNative(m);
                Check((rle != null) == (Array.IndexOf(b, true) >= 0), "EncodeBitsNative is null only when empty: " + label);
                if (rle != null) {
                    var expected = Convert.FromBase64String(viaBools.Substring(2));
                    var got = new byte[rle.Bytes];
                    System.Runtime.InteropServices.Marshal.Copy(rle.Ptr, got, 0, got.Length);
                    Check(got.AsSpan().SequenceEqual(expected), "EncodeBitsNative equals the saved bytes: " + label);
                    var decoded = MaskRle.DecodeBitsNative(rle);
                    Check(decoded.Width == w && decoded.Height == h && SameBits(decoded, MaskSnapshot.Pack(b)), "DecodeBitsNative: " + label);
                    Check(MaskRle.MatchesBits(m, rle), "MatchesBits same: " + label);
                    decoded.Set(0, !decoded.Get(0));
                    Check(!MaskRle.MatchesBits(decoded, rle), "MatchesBits first pixel differs: " + label);
                    decoded.Set(0, !decoded.Get(0));
                    decoded.Set(decoded.Length - 1, !decoded.Get(decoded.Length - 1));
                    Check(!MaskRle.MatchesBits(decoded, rle), "MatchesBits last pixel differs: " + label);
                    decoded.Release();
                    var otherSize = NativeBitMask.Allocate(w + 1, h);
                    Check(!MaskRle.MatchesBits(otherSize, rle), "MatchesBits other size: " + label);
                    otherSize.Release();
                    rle.Release();
                }
                m.Release();
            }
            Check(MaskRle.DecodeBits("R:" + Convert.ToBase64String(new byte[13])) == null, "DecodeBits rejects a zero size");

            // 参照の数と書く前の写し。
            var a = NativeBitMask.Allocate(100, 3);
            a.Set(5, true);
            var shared = a.AddRef();
            var w1 = a.Writable();   // 共有中なので写す(a の参照を 1 つ返す)
            Check(!ReferenceEquals(w1, a) && a.RefCount == 1 && w1.RefCount == 1 && w1.Get(5), "Writable copies a shared mask");
            w1.Set(7, true);
            Check(!shared.Get(7) && w1.Get(7), "writing the copy leaves the shared mask");
            var w2 = w1.Writable();  // 自分だけなので写さない
            Check(ReferenceEquals(w2, w1), "Writable keeps an unshared mask");
            bool threw = false;
            try { a.Get(300); } catch (ArgumentOutOfRangeException) { threw = true; }
            Check(threw, "Get out of range throws");
            shared.Release();
            w2.Release();
            threw = false;
            try { shared.Release(); } catch (InvalidOperationException) { threw = true; }
            Check(threw, "over-release throws");
            Check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask) == live0, $"nothing left (live={IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask)})");

            Console.WriteLine(fails == 0 ? "BITMASKSELFTEST ALL PASS" : $"BITMASKSELFTEST {fails} FAILED");
            return fails == 0 ? 0 : 4;
        }

        // 参照を返さずに手放す(--nativememselftest の取りこぼしの検査)。呼び出し元のフレームに参照が残らないよう、
        // 埋め込ませない。
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void LeakNativeBuffer() => new NativeBuffer(8192, NativeUsage.Other);

        /// <summary>
        /// --maskcodecselftest: 保存形式のマスク(MaskStateCodec)の書き込みと展開。展開に前の配列(previous)を渡すと、
        /// 中身の同じマスクはその配列を返し、違うもの・寸法の違うものは展開し直すこと(Undo/Redo の書き戻し)。
        /// </summary>
        private static int RunMaskCodecSelfTest() {
            int fails = 0;
            void Check(bool cond, string label) {
                Console.WriteLine($"MASKCODECSELFTEST {(cond ? "PASS" : "FAIL")} {label}");
                if (!cond) {
                    fails++;
                }
            }
            bool Same(bool[] a, bool[] b) {
                if (a == null || b == null) {
                    return a == b;
                }
                if (a.Length != b.Length) {
                    return false;
                }
                for (int i = 0; i < a.Length; i++) {
                    if (a[i] != b[i]) {
                        return false;
                    }
                }
                return true;
            }
            // 2^18 画素以上(符号化を区間ごとに並列にする大きさ)。
            const int W = 640, H = 480;
            bool[] Disc(int cx, int cy, int r) {
                var m = new bool[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        m[y * W + x] = (x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r;
                    }
                }
                return m;
            }

            var common = Disc(100, 100, 40);
            var zones = new Dictionary<string, bool[]> { ["a"] = Disc(300, 200, 60), ["b"] = Disc(500, 300, 30), ["empty"] = new bool[W * H] };
            var includes = new Dictionary<string, bool[]> { ["a"] = Disc(320, 220, 10) };
            var ms = new MaskState();
            MaskStateCodec.Encode(ms, W, H, common, zones, includes);
            Check(!string.IsNullOrEmpty(ms.commonMaskBase64), "common is written");
            Check(ms.zones.Count == 2 && ms.zoneIncludes.Count == 1, $"all-false zone is not written (zones={ms.zones.Count}, includes={ms.zoneIncludes.Count})");
            var msEmpty = new MaskState();
            MaskStateCodec.Encode(msEmpty, W, H, new bool[W * H], null, null);
            Check(msEmpty.commonMaskBase64 == "", "all-false common is an empty string");

            // 1) previous なし: 全部を新しい配列へ展開する。
            var z1 = new Dictionary<string, bool[]>();
            var i1 = new Dictionary<string, bool[]>();
            bool ok1 = MaskStateCodec.Decode(ms, out int w1, out int h1, out bool[] c1, z1, i1);
            Check(ok1 && w1 == W && h1 == H, "decode without previous");
            Check(Same(c1, common) && !ReferenceEquals(c1, common), "common decoded into a new array");
            Check(z1.Count == 2 && Same(z1["a"], zones["a"]) && Same(z1["b"], zones["b"]), "zones decoded");
            Check(i1.Count == 1 && Same(i1["a"], includes["a"]), "include decoded");

            // 2) Undo で b だけが保存形式の中身(半径 30)に戻る想定。今の b は半径 45。
            var bNow = Disc(500, 300, 45);
            var bNowCopy = (bool[])bNow.Clone();
            var prev = new MaskStateCodec.Previous {
                width = W,
                height = H,
                common = common,
                zones = new Dictionary<string, bool[]> { ["a"] = zones["a"], ["b"] = bNow, ["gone"] = Disc(10, 10, 5) },
                includes = new Dictionary<string, bool[]> { ["a"] = includes["a"] },
            };
            var z2 = new Dictionary<string, bool[]>();
            var i2 = new Dictionary<string, bool[]>();
            MaskStateCodec.Decode(ms, out _, out _, out bool[] c2, z2, i2, prev);
            Check(ReferenceEquals(c2, common), "unchanged common keeps the previous array");
            Check(ReferenceEquals(z2["a"], zones["a"]), "unchanged zone keeps the previous array");
            Check(ReferenceEquals(i2["a"], includes["a"]), "unchanged include keeps the previous array");
            Check(!ReferenceEquals(z2["b"], bNow) && Same(z2["b"], zones["b"]), "changed zone is decoded from the state");
            Check(Same(bNow, bNowCopy), "the previous array of the changed zone is not written");
            Check(!z2.ContainsKey("gone"), "a zone missing from the state is not kept");

            // 3) 寸法が違う previous は使わない(長さが同じでも画素の並びが違う)。
            var msT = new MaskState();
            var flat = Disc(200, 150, 50);
            MaskStateCodec.Encode(msT, H, W, flat, null, null);   // 縦横を入れ替えた寸法で同じ配列を書く
            var prevT = new MaskStateCodec.Previous { width = W, height = H, common = flat };
            MaskStateCodec.Decode(msT, out int wT, out int hT, out bool[] cT, new Dictionary<string, bool[]>(),
                new Dictionary<string, bool[]>(), prevT);
            Check(wT == H && hT == W && !ReferenceEquals(cT, flat) && Same(cT, flat), "previous with other dimensions is not used");

            // 4) 詰めた形への直接の展開(MaskRle.DecodeBits)は、bool[] へ展開してから詰めたもの(MaskSnapshot.Pack)と
            //    同じ配列になる。画素数が 64 の倍数でない・ランが語の境目をまたぐ・全部 true / false・旧 bitpack(最後の
            //    バイトの余りに 1 が立っている)・壊れた文字列も。
            bool SameBits(ulong[] a, ulong[] b) {
                if (a == null || b == null) {
                    return a == b;
                }
                if (a.Length != b.Length) {
                    return false;
                }
                for (int i = 0; i < a.Length; i++) {
                    if (a[i] != b[i]) {
                        return false;
                    }
                }
                return true;
            }
            string Legacy(bool[] m, int lw, int lh) {
                var bytes = new byte[8 + (m.Length + 7) / 8];
                BitConverter.GetBytes(lw).CopyTo(bytes, 0);
                BitConverter.GetBytes(lh).CopyTo(bytes, 4);
                for (int i = 0; i < m.Length; i++) {
                    if (m[i]) {
                        bytes[8 + i / 8] |= (byte)(1 << (i % 8));
                    }
                }
                if ((m.Length & 7) != 0) {
                    bytes[bytes.Length - 1] |= (byte)(0xFF << (m.Length & 7));   // 余りのビットに 1
                }
                return Convert.ToBase64String(bytes);
            }
            var rng = new System.Random(20261028);
            bool[] Runs(int n, int meanRun) {
                var m = new bool[n];
                bool v = rng.Next(2) == 0;
                for (int i = 0; i < n;) {
                    int run = 1 + rng.Next(meanRun * 2);
                    for (int k = 0; k < run && i < n; k++, i++) {
                        m[i] = v;
                    }
                    v = !v;
                }
                return m;
            }
            bool[] Filled(int n, bool v) {
                var m = new bool[n];
                for (int i = 0; i < n; i++) {
                    m[i] = v;
                }
                return m;
            }
            bool[] LastOnly(int n) {
                var m = new bool[n];
                m[n - 1] = true;
                return m;
            }
            var cases = new List<(string label, bool[] m, int w, int h)> {
                ("37x29 short runs", Runs(37 * 29, 5), 37, 29),
                ("37x29 long runs", Runs(37 * 29, 90), 37, 29),
                ("640x480 runs", Runs(W * H, 700), W, H),
                ("640x480 disc", Disc(300, 200, 120), W, H),
                ("65x1 all true", Filled(65, true), 65, 1),
                ("64x2 all true", Filled(128, true), 64, 2),
                ("70x3 all false", new bool[210], 70, 3),
                ("1x1 true", new[] { true }, 1, 1),
                ("last pixel only", LastOnly(100), 10, 10),
            };
            foreach (var (label, m, cw, ch) in cases) {
                var expected = MaskSnapshot.Pack(m);
                var rle = MaskRle.DecodeBits(MaskRle.Encode(m, cw, ch));
                Check(rle.Width == cw && rle.Height == ch && SameBits(rle.ToWords(), expected), "packed decode (RLE) equals Pack(Decode): " + label);
                var legacy = MaskRle.DecodeBits(Legacy(m, cw, ch));
                Check(legacy.Width == cw && legacy.Height == ch && SameBits(legacy.ToWords(), expected), "packed decode (legacy bitpack) equals Pack(Decode): " + label);
                rle.Release();
                legacy.Release();
                Check(SameBits(MaskSnapshot.Pack(MaskRle.Decode(Legacy(m, cw, ch), out _, out _)), expected),
                    "legacy bitpack decode ignores the padding bits: " + label);
            }
            string full = MaskRle.Encode(Runs(37 * 29, 5), 37, 29);
            string truncated = "R:" + Convert.ToBase64String(Convert.FromBase64String(full.Substring(2)), 0, 9 + 4);
            var huge = new byte[13];
            BitConverter.GetBytes(MaskRle.MaxSide + 1).CopyTo(huge, 0);
            BitConverter.GetBytes(1).CopyTo(huge, 4);
            BitConverter.GetBytes((uint)(MaskRle.MaxSide + 1)).CopyTo(huge, 9);
            // 壊れた Base64 は Debug.LogWarning を通る(ハーネスでは呼べない)ので、ここでは見ない(abprobe の codec が見る)。
            foreach (var (label, bad) in new[] { ("truncated runs", truncated), ("side over MaxSide", "R:" + Convert.ToBase64String(huge)),
                                                 ("short legacy", Convert.ToBase64String(new byte[9])) }) {
                Check(MaskRle.Decode(bad, out _, out _) == null, "bool decode rejects: " + label);
                Check(MaskRle.DecodeBits(bad) == null, "packed decode rejects: " + label);
            }

            // 5) 保存形式から作るスナップショット(MaskStateCodec.ToSnapshot。非破壊ビルド・シーンのプレビューの入口)は、
            //    bool[] へ展開してから組み立てたもの(MaskSnapshot.FromBuffers)と同じ。切れた項目・寸法の違う項目・
            //    ゾーン id の無い項目・同じゾーン id の 2 つ目・全 false の含めるマスクも同じに扱う。
            var msX = new MaskState();
            MaskStateCodec.Encode(msX, W, H, common, zones, includes);
            msX.zones.Add(new MaskZoneEntry { zoneId = "broken", maskBase64 = truncated });
            msX.zones.Add(new MaskZoneEntry { zoneId = "other size", maskBase64 = MaskRle.Encode(Disc(10, 10, 5), H, W) });
            msX.zones.Add(new MaskZoneEntry { zoneId = "", maskBase64 = MaskRle.Encode(Disc(10, 10, 5), W, H) });
            msX.zones.Add(null);
            msX.zones.Add(new MaskZoneEntry { zoneId = "a", maskBase64 = MaskRle.Encode(Disc(50, 60, 20), W, H) });   // 後が勝つ
            msX.zones.Add(new MaskZoneEntry { zoneId = "legacy", maskBase64 = Legacy(Disc(400, 100, 33), W, H) });
            msX.zoneIncludes.Add(new MaskZoneEntry { zoneId = "b", maskBase64 = MaskRle.Encode(new bool[W * H], W, H) });   // 全 false
            var zx = new Dictionary<string, bool[]>();
            var ix = new Dictionary<string, bool[]>();
            MaskStateCodec.Decode(msX, out int wx, out int hx, out bool[] cx, zx, ix);
            var viaBools = MaskSnapshot.FromBuffers(wx, hx, cx, zx, ix);
            var direct = MaskStateCodec.ToSnapshot(msX);
            bool SameLayer(NativeBitMask a, NativeBitMask b) {
                if (a == null || b == null) {
                    return a == b;
                }
                return SameBits(a.ToWords(), b.ToWords());
            }
            bool SameDict(Dictionary<string, NativeBitMask> a, Dictionary<string, NativeBitMask> b) {
                if (a == null || b == null) {
                    return a == b;
                }
                if (a.Count != b.Count) {
                    return false;
                }
                foreach (var kv in a) {
                    if (!b.TryGetValue(kv.Key, out var v) || !SameLayer(kv.Value, v)) {
                        return false;
                    }
                }
                return true;
            }
            Check(direct != null && direct.width == viaBools.width && direct.height == viaBools.height, "snapshot dimensions");
            Check(direct != null && SameLayer(direct.common, viaBools.common), "snapshot common");
            Check(direct != null && SameDict(direct.zones, viaBools.zones) && direct.zones.Count == 3,
                $"snapshot zones (count={direct?.zones?.Count})");
            Check(direct != null && SameDict(direct.zoneIncludes, viaBools.zoneIncludes) && direct.zoneIncludes.Count == 1,
                "snapshot includes (all-false include is not carried)");
            var msNoCommon = new MaskState { width = W, height = H, commonMaskBase64 = "" };
            var noCommon = MaskStateCodec.ToSnapshot(msNoCommon);
            Check(noCommon != null && noCommon.common == null && noCommon.zones.Count == 0 && noCommon.zoneIncludes == null,
                "snapshot of a state without masks");
            Check(MaskStateCodec.ToSnapshot(new MaskState()) == null && MaskStateCodec.ToSnapshot(null) == null,
                "no snapshot without dimensions");
            long maskLive = IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask);
            viaBools.Release();
            direct.Release();
            noCommon.Release();
            Check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask) < maskLive || maskLive == 0, "releasing a snapshot returns its layers");
            var shared = MaskSnapshot.FromBuffers(W, H, common, zones, includes);
            var extra = shared.AddRef();
            shared.Release();
            Check(extra.common != null && extra.common.RefCount == 1, "the other reference still holds the layers");
            extra.Release();

            Console.WriteLine(fails == 0 ? "MASKCODECSELFTEST ALL PASS" : $"MASKCODECSELFTEST {fails} FAILED");
            return fails == 0 ? 0 : 4;
        }

        // 対象フィールドを「必ず元と異なる値」に書き換える。未知の型は false。
        private static bool TryPerturbField(ColorZone z, System.Reflection.FieldInfo f) {
            object v = f.GetValue(z);
            object nv;
            if (f.FieldType == typeof(bool)) {
                nv = !(bool)v;
            } else if (f.FieldType == typeof(float)) {
                nv = (float)v + 0.1237f;
            } else if (f.FieldType == typeof(int)) {
                nv = (int)v + 1;
            } else if (f.FieldType == typeof(string)) {
                nv = ((string)v ?? "") + "_x";
            } else if (f.FieldType == typeof(float[])) {
                nv = new[] { 0.1237f };
            } else if (f.FieldType == typeof(int[])) {
                nv = new[] { 12, 34, 56 };
            } else if (f.FieldType == typeof(Color)) {
                var c = (Color)v;
                nv = new Color(PerturbChannel(c.r), PerturbChannel(c.g), PerturbChannel(c.b), c.a);
            } else if (f.FieldType == typeof(Rect)) {
                var r = (Rect)v;
                nv = new Rect(r.x + 0.1f, r.y + 0.1f, r.width * 0.8f + 0.01f, r.height * 0.8f + 0.01f);
            } else if (f.FieldType == typeof(Vector2)) {
                var p = (Vector2)v;
                nv = new Vector2(p.x + 0.17f, p.y + 0.17f);
            } else if (f.FieldType.IsEnum) {
                var vals = Enum.GetValues(f.FieldType);
                int idx = Array.IndexOf(vals, v);
                nv = vals.GetValue((idx + 1) % vals.Length);
            } else if (f.FieldType == typeof(List<Color>)) {
                var list = new List<Color>((List<Color>)v ?? new List<Color>());
                list.Add(new Color(0.9f, 0.1f, 0.2f, 1f));
                nv = list;
            } else {
                return false;
            }
            f.SetValue(z, nv);
            return true;
        }

        // 0..1 に収まりつつ必ず元と異なる値へ（反転だと 0.5 で不動点になる）。
        private static float PerturbChannel(float c) => c < 0.5f ? c + 0.25f : c - 0.25f;

        // 選択キャッシュ検証: 「再着色のみ変更した再生成」がキャッシュヒットでフル再計算と byte 一致し、
        // 「選択パラメータ変更」はミスして正しく再計算されることを確認する。
        //   populate_diff : 空キャッシュで populate した出力 == キャッシュ無し出力 か(0 が正)
        //   hit_vs_fresh  : ターゲット色のみ変更→ヒット復元→再着色した出力 == フル再計算 か(★0 が正)
        //   miss_vs_fresh : tolerance 変更→ミス再計算した出力 == フル再計算 か(0 が正)
        // withMaskChanges(--selcache-mask)なら続けてマスクだけを変える検証も行う(RunSelectionCacheMaskCheck)。
        private static void RunSelectionCacheCheck(
            Color32[] input, int w, int h, MaskSnapshot masks, List<ColorZone> zonesIn, SettingsCfg st,
            bool withMaskChanges) {
            var zones = new List<ColorZone>();
            foreach (var z in zonesIn) { zones.Add(z.Clone()); }

            void Run(Color32[] px, SelectionCache cache) {
                PixelProcessor.ProcessPixelsArray(px, w, h, masks, zones, st.ToRecolorSettings(),
                    selectionCache: cache);
            }
            int Diff(Color32[] a, Color32[] b) {
                int n = 0;
                for (int i = 0; i < a.Length; i++) {
                    if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a) {
                        n++;
                    }
                }
                return n;
            }

            // 1) target T1: キャッシュ無し O1 と、空キャッシュで populate した O1c。
            var o1 = (Color32[])input.Clone(); Run(o1, null);
            var cache = new SelectionCache();
            var o1c = (Color32[])input.Clone(); Run(o1c, cache);
            int dPopulate = Diff(o1, o1c);

            // 2) ターゲット色のみ変更(再着色のみ=選択キー不変)→ キャッシュ HIT。フル再計算 O2 と一致すべき。
            foreach (var z in zones) {
                z.targetColor = new Color(1f - z.targetColor.r, 1f - z.targetColor.g, 1f - z.targetColor.b, 1f);
            }
            var sw = Stopwatch.StartNew();
            var o2c = (Color32[])input.Clone(); Run(o2c, cache);
            sw.Stop();
            var swf = Stopwatch.StartNew();
            var o2 = (Color32[])input.Clone(); Run(o2, null);
            swf.Stop();
            int dHit = Diff(o2, o2c);

            // 3) tolerance 変更(選択キー変化)→ キャッシュ MISS。フル再計算と一致すべき。
            foreach (var z in zones) { z.tolerance = Mathf.Clamp01(z.tolerance + 0.05f); }
            var o3c = (Color32[])input.Clone(); Run(o3c, cache);
            var o3 = (Color32[])input.Clone(); Run(o3, null);
            int dMiss = Diff(o3, o3c);

            Console.Error.WriteLine(
                $"SELCACHE populate_diff={dPopulate} hit_vs_fresh={dHit} miss_vs_fresh={dMiss} "
                + $"hitMs={sw.Elapsed.TotalMilliseconds:F1} freshMs={swf.Elapsed.TotalMilliseconds:F1}");

            if (withMaskChanges) {
                RunSelectionCacheMaskCheck(input, w, h, masks, zones, st, cache, o3);
            }
        }

        // 選択キャッシュのマスク変更の検証: 除外マスク・含めるマスクだけを変えた再生成が、キャッシュを持ち越しても
        // フル再計算と byte 一致するかを確かめる("SELCACHE-MASK" 行。差分はどれも 0 が正)。
        //   quiet   : どのゾーンも変えなかった 24px 角を共通の除外に足す(照合が 0 なら使い回しになる)
        //   same    : quiet と中身が同じ別の配列(中身が同じなら選択を使い回す。reuse が 1 以上になる)
        //   busy    : いちばん変化の多い 24px 角を共通の除外に足す(そこに合うゾーンは計算し直しになる)
        //   back    : 共通の除外を元に戻す(中身は同じで別の配列)
        //   include : 先頭ゾーンの含めるマスクに quiet の角を足す(選択はそのまま使える)
        //   reuse   : 除外マスクが違うのに使い回した回数(選択キャッシュの数え)
        //   latest  : 右クリックの宛先が読む値(TryReadLatest)が、持ち越したキャッシュと同じマスクで作り直した
        //             キャッシュとで違う画素の数(各段・全ゾーンの合計)
        //   latest_excl : TryReadLatest が除外の画素で 0 を返さなかった数(保存はマスクを掛ける前なので、読むときに掛ける)
        //   wall    : 選択の端にまたがる角へ除外を足した再生成が、フル再計算と違う画素の数(下の wall の説明)。
        //             wallblocks は試した角の数、
        //             wallreuse はそのうち選択を使い回した角の数(0 だと、この検査は何も確かめていない)
        // マスクの寸法が画像と違うときは試さない(skipped)。
        private static void RunSelectionCacheMaskCheck(Color32[] input, int w, int h, MaskSnapshot masks,
            List<ColorZone> zones, SettingsCfg st, SelectionCache cache, Color32[] current) {
            if (masks == null || masks.width != w || masks.height != h || zones.Count == 0) {
                Console.Error.WriteLine("SELCACHE-MASK skipped");
                return;
            }
            const int B = 24;
            int bestBusy = -1, busyCount = 0, quiet = -1;
            int bx = w / B, by = h / B;
            for (int k = 0; k < bx * by; k++) {
                int x0 = (k % bx) * B, y0 = (k / bx) * B, n = 0;
                for (int y = y0; y < y0 + B; y++) {
                    for (int x = x0; x < x0 + B; x++) {
                        Color32 a = input[y * w + x], b = current[y * w + x];
                        if (a.r != b.r || a.g != b.g || a.b != b.b || a.a != b.a) {
                            n++;
                        }
                    }
                }
                if (n == 0 && quiet < 0) {
                    quiet = k;
                }
                if (n > busyCount) { busyCount = n; bestBusy = k; }
            }
            if (quiet < 0 || bestBusy < 0) {
                Console.Error.WriteLine("SELCACHE-MASK skipped");
                return;
            }
            NativeBitMask WithBlock(NativeBitMask src, int k) {
                var dst = src != null ? src.Clone() : NativeBitMask.Allocate(w, h);
                int x0 = (k % bx) * B, y0 = (k / bx) * B;
                for (int y = y0; y < y0 + B; y++) {
                    for (int x = x0; x < x0 + B; x++) {
                        dst.Set(y * w + x, true);
                    }
                }
                return dst;
            }
            MaskSnapshot With(NativeBitMask common, Dictionary<string, NativeBitMask> includes) => new MaskSnapshot {
                common = common,
                width = w,
                height = h,
                zones = masks.zones,
                zoneIncludes = includes,
            };
            int latestDiff = 0, latestExcl = 0;
            var all = new int[w * h];
            for (int i = 0; i < all.Length; i++) {
                all[i] = i;
            }
            void CompareLatest(MaskSnapshot m) {
                using (var rebuilt = new SelectionCache()) {
                    var px = (Color32[])input.Clone();
                    PixelProcessor.ProcessPixelsArray(px, w, h, m, zones, st.ToRecolorSettings(), selectionCache: rebuilt);
                    var a = new float[all.Length];
                    var b = new float[all.Length];
                    foreach (var z in zones) {
                        bool okA = cache.TryReadLatest(z.id, w, h, all, a), okB = rebuilt.TryReadLatest(z.id, w, h, all, b);
                        if (okA != okB) { latestDiff += all.Length; continue; }
                        if (!okA) {
                            continue;
                        }
                        NativeBitMask zm = null;
                        m.zones?.TryGetValue(z.id, out zm);
                        for (int i = 0; i < all.Length; i++) {
                            if (a[i] != b[i]) {
                                latestDiff++;
                            }
                            if (a[i] != 0f && ((m.common != null && m.common.Get(i)) || (zm != null && zm.Get(i)))) {
                                latestExcl++;
                            }
                        }
                    }
                }
            }
            double stepCachedMs = 0, stepFreshMs = 0;
            int Step(MaskSnapshot m) {
                var withCache = (Color32[])input.Clone();
                var swc = Stopwatch.StartNew();
                PixelProcessor.ProcessPixelsArray(withCache, w, h, m, zones, st.ToRecolorSettings(), selectionCache: cache);
                stepCachedMs = swc.Elapsed.TotalMilliseconds;
                var fresh = (Color32[])input.Clone();
                var swf = Stopwatch.StartNew();
                PixelProcessor.ProcessPixelsArray(fresh, w, h, m, zones, st.ToRecolorSettings());
                stepFreshMs = swf.Elapsed.TotalMilliseconds;
                int n = 0;
                for (int i = 0; i < fresh.Length; i++) {
                    if (fresh[i].r != withCache[i].r || fresh[i].g != withCache[i].g
                        || fresh[i].b != withCache[i].b || fresh[i].a != withCache[i].a) {
                        n++;
                    }
                }
                CompareLatest(m);
                return n;
            }
            int reuse0 = cache.MaskReuseCount;
            var quietCommon = WithBlock(masks.common, quiet);
            int dQuiet = Step(With(quietCommon, masks.zoneIncludes));
            // 体感の目安: 何も選ばれていない所(quiet)へ除外を足した 1 手の処理時間。キャッシュ付き(選択を計算し直す)と、
            // キャッシュなしのフル計算。除外が変われば計算し直すので、2 つはほぼ同じになる(2026-11-11 まで、照合が 0 の
            // 所を塗る手は選択を使い回していた)。
            string quietMs = $"quiet_cached_ms={stepCachedMs:F1} quiet_fresh_ms={stepFreshMs:F1}";
            int dSame = Step(With(quietCommon.Clone(), masks.zoneIncludes));
            int dBusy = Step(With(WithBlock(quietCommon, bestBusy), masks.zoneIncludes));
            var backCommon = masks.common?.Clone();
            int dBack = Step(With(backCommon, masks.zoneIncludes));
            var includes = masks.zoneIncludes == null
                ? new Dictionary<string, NativeBitMask>() : new Dictionary<string, NativeBitMask>(masks.zoneIncludes);
            includes.TryGetValue(zones[0].id, out var inc0);
            includes[zones[0].id] = WithBlock(inc0, quiet);
            int dInclude = Step(With(backCommon, includes));
            // wall: 選択の端にまたがる 24px 角(その中の一部の画素だけが再着色される角。細い橋・縁・穴埋めの画素を含む)を、
            //   角ごとに「除外なしで作ったキャッシュ」から共通の除外へ足す。除外は連結成分の直前にも掛け直す(線の向こうの
            //   成分を切る)ので、足した画素の照合が 0 でも、伝播・帯成長・閉領域で選択になっていた画素なら選択が変わる。
            //   照合が 0 かで使い回しを決める旧の近道は、この角で古い選択を出していた(2026-11-11 に外した)。
            //   角が多いと遅いので、64 個まで等間隔に選ぶ(wallblocks は試した数)。
            int dWall = 0, wallBlocks = 0, wallReuse = 0;
            {
                var edge = new List<int>();
                for (int k = 0; k < bx * by; k++) {
                    int x0 = (k % bx) * B, y0 = (k / bx) * B, n = 0;
                    for (int y = y0; y < y0 + B; y++) {
                        for (int x = x0; x < x0 + B; x++) {
                            Color32 a = input[y * w + x], b = current[y * w + x];
                            if (a.r != b.r || a.g != b.g || a.b != b.b || a.a != b.a) {
                                n++;
                            }
                        }
                    }
                    if (n > 0 && n < B * B) {
                        edge.Add(k);
                    }
                }
                // 画像が大きいと 1 角あたりが重い(3 回の全体処理)ので、4K 以上は 2 角まで(256² は 64 角)。
                int maxBlocks = Math.Clamp((int)(64L * 262144 / ((long)w * h)), 2, 64);
                int stride = Math.Max(1, (edge.Count + maxBlocks - 1) / maxBlocks);
                for (int e = 0; e < edge.Count; e += stride) {
                    using (var wallCache = new SelectionCache()) {
                        var seedRun = (Color32[])input.Clone();
                        PixelProcessor.ProcessPixelsArray(seedRun, w, h, masks, zones, st.ToRecolorSettings(), selectionCache: wallCache);
                        var m = With(WithBlock(masks.common, edge[e]), masks.zoneIncludes);
                        var withCache = (Color32[])input.Clone();
                        PixelProcessor.ProcessPixelsArray(withCache, w, h, m, zones, st.ToRecolorSettings(), selectionCache: wallCache);
                        var fresh = (Color32[])input.Clone();
                        PixelProcessor.ProcessPixelsArray(fresh, w, h, m, zones, st.ToRecolorSettings());
                        wallReuse += wallCache.MaskReuseCount;
                        for (int i = 0; i < fresh.Length; i++) {
                            if (fresh[i].r != withCache[i].r || fresh[i].g != withCache[i].g
                                || fresh[i].b != withCache[i].b || fresh[i].a != withCache[i].a) {
                                dWall++;
                            }
                        }
                    }
                    wallBlocks++;
                }
            }
            Console.Error.WriteLine(
                $"SELCACHE-MASK quiet={dQuiet} same={dSame} busy={dBusy} back={dBack} include={dInclude} "
                + $"reuse={cache.MaskReuseCount - reuse0} latest={latestDiff} latest_excl={latestExcl} "
                + $"wall={dWall} wallblocks={wallBlocks} wallreuse={wallReuse}");
            Console.Error.WriteLine($"SELCACHE-MASK-MS {quietMs}");
        }

        // ─── AI マスク提案の純計算層検証(--samops-*) ───
        // raw 規約: 画像 [int32 w][int32 h][RGBA w*h*4](行 0 = 画像下端 = GetPixels32 順)、
        //           マスク [int32 w][int32 h][bytes w*h](行 0 = 下端、非 0 = true)。
        // 浮動小数バイナリは float32 LE。数値の書式は InvariantCulture。
        private static int RunSamOps(string[] args) {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            switch (args[0]) {
                // --samops-encinput <in.raw RGBA> <out.bin>
                // 出力: [int32 newW][int32 newH] + float32[3*1024*1024] CHW(正規化・パディング済み)
                case "--samops-encinput": {
                        var (w, h, pixels) = ReadRgbaRaw(args[1]);
                        float[] chw = SamImageOps.BuildEncoderInput(pixels, w, h);
                        SamImageOps.GetResizedSize(w, h, out int newW, out int newH);
                        using (var fs = new FileStream(args[2], FileMode.Create, FileAccess.Write))
                        using (var bw = new BinaryWriter(fs)) {
                            bw.Write(newW); bw.Write(newH);
                            var bytes = new byte[chw.Length * 4];
                            System.Buffer.BlockCopy(chw, 0, bytes, 0, bytes.Length);
                            bw.Write(bytes);
                        }
                        Console.WriteLine($"ENCINPUT OK {w}x{h} -> {newW}x{newH}");
                        return 0;
                    }

                // --samops-coords <texW> <texH> <u> <v>
                case "--samops-coords": {
                        int w = int.Parse(args[1], inv), h = int.Parse(args[2], inv);
                        float u = float.Parse(args[3], inv), v = float.Parse(args[4], inv);
                        SamCoordMapper.UvTo1024(u, v, w, h, out float x, out float y);
                        SamImageOps.GetResizedSize(w, h, out int newW, out int newH);
                        Console.WriteLine(string.Format(inv, "COORDS {0:R} {1:R} {2} {3}", x, y, newW, newH));
                        return 0;
                    }

                // --samops-post <texW> <texH> <floodFrac> <logits.bin f32[4*256*256]> <scores.bin f32[4]> <out.raw> [granularity 0|1|2]
                case "--samops-post": {
                        int w = int.Parse(args[1], inv), h = int.Parse(args[2], inv);
                        float frac = float.Parse(args[3], inv);
                        float[] logits = ReadF32(args[4], 4 * 256 * 256);
                        float[] scores = ReadF32(args[5], 4);
                        var gran = args.Length > 7
                            ? (MaskSuggestGranularity)int.Parse(args[7], inv)
                            : MaskSuggestGranularity.Auto;
                        var res = SamMaskPostprocess.SelectAndUpscale(logits, scores, w, h, frac,
                                                                      granularity: gran);
                        // 提案マスクはヒープの外(NativeBools)。書き出す分を写して手放す。
                        bool[] resMask = res.mask.ToArray();
                        res.mask.Release();
                        WriteMaskRaw(args[6], w, h, resMask);
                        Console.WriteLine(string.Format(inv,
                            "POST channel={0} score={1:R} area={2:R} warn={3}",
                            res.channel, res.score, res.areaFrac, res.floodWarning ? 1 : 0));
                        return 0;
                    }

                // --samops-post-bycolor <texW> <texH> <floodFrac> <logits.bin> <scores.bin> <out.raw> <image.raw RGBA>
                //                      [growOverlap] [stabilityTie]
                // : 右クリックの提案(用途 Region・粒度 自動)の候補選び+拡大(SamMaskPostprocess.SelectAndUpscaleByColor。
                // 精密化しない)。growOverlap・stabilityTie は掃引用(既定は製品の定数)。出力は --samops-post と同じ形。
                case "--samops-post-bycolor": {
                        int w = int.Parse(args[1], inv), h = int.Parse(args[2], inv);
                        float frac = float.Parse(args[3], inv);
                        float[] logits = ReadF32(args[4], 4 * 256 * 256);
                        float[] scores = ReadF32(args[5], 4);
                        var (iw, ih, rgbaC) = ReadRaw(args[7], 4);
                        if (iw != w || ih != h) {
                            Console.Error.WriteLine("post-bycolor: image size mismatch");
                            return 2;
                        }
                        float grow = args.Length > 8 ? float.Parse(args[8], inv) : SamMaskPostprocess.ByColorGrowOverlap;
                        float tie = args.Length > 9 ? float.Parse(args[9], inv) : SamMaskPostprocess.ByColorStabilityTie;
                        var pxC = ToColor32(rgbaC, iw * ih);
                        var res = SamMaskPostprocess.SelectAndUpscaleByColor(logits, scores, w, h, frac, pxC,
                                                                             growOverlap: grow, stabilityTie: tie);
                        bool[] resMask = res.mask.ToArray();
                        res.mask.Release();
                        WriteMaskRaw(args[6], w, h, resMask);
                        Console.WriteLine(string.Format(inv,
                            "POST channel={0} score={1:R} area={2:R} warn={3}",
                            res.channel, res.score, res.areaFrac, res.floodWarning ? 1 : 0));
                        return 0;
                    }

                // --samops-refine <mask.raw> <image.raw RGBA> <out.raw> : 境界色スナップ単体
                case "--samops-refine": {
                        var (mw2, mh2, mask2) = ReadMaskRaw(args[1]);
                        var (iw, ih, rgba2) = ReadRaw(args[2], 4);
                        if (iw != mw2 || ih != mh2) {
                            Console.Error.WriteLine("refine: mask/image size mismatch");
                            return 2;
                        }
                        var px2 = ToColor32(rgba2, iw * ih);
                        SamMaskRefine.SnapBoundary(mask2, px2, iw, ih);
                        WriteMaskRaw(args[3], iw, ih, mask2);
                        Console.WriteLine($"REFINE OK {iw}x{ih}");
                        return 0;
                    }

                // --samops-fringe <mask.raw> <image.raw RGBA> <out.raw> : 房外郭への境界拡張単体
                case "--samops-fringe": {
                        var (mw2, mh2, mask2) = ReadMaskRaw(args[1]);
                        var (iw, ih, rgba2) = ReadRaw(args[2], 4);
                        if (iw != mw2 || ih != mh2) {
                            Console.Error.WriteLine("fringe: mask/image size mismatch");
                            return 2;
                        }
                        var px2 = ToColor32(rgba2, iw * ih);
                        SamMaskRefine.ExtendFringe(mask2, px2, iw, ih);
                        WriteMaskRaw(args[3], iw, ih, mask2);
                        Console.WriteLine($"FRINGE OK {iw}x{ih}");
                        return 0;
                    }

                // --samops-peel <mask.raw> <image.raw RGBA> <out.raw> : 細い描き込みの合わせ直し単体
                // (SamMaskPostprocess.RefineInPlace では最後。--samops-aainclude の後)
                case "--samops-peel": {
                        var (mw2, mh2, mask2) = ReadMaskRaw(args[1]);
                        var (iw, ih, rgba2) = ReadRaw(args[2], 4);
                        if (iw != mw2 || ih != mh2) {
                            Console.Error.WriteLine("peel: mask/image size mismatch");
                            return 2;
                        }
                        var px2 = ToColor32(rgba2, iw * ih);
                        SamMaskRefine.PeelThinSpill(mask2, px2, iw, ih);
                        WriteMaskRaw(args[3], iw, ih, mask2);
                        Console.WriteLine($"PEEL OK {iw}x{ih}");
                        return 0;
                    }

                // --samops-dropforeign <mask.raw> <image.raw RGBA> <out.raw> <clickX> <clickY> [nearColor] [ratio]
                // : クリック色の割合が低い離れた成分を外す(SamMaskRefine.DropForeignComponents。精密化 4 段・貼り戻しの後)。
                // クリックは下原点の画素座標。nearColor・ratio は掃引用(既定は製品の定数)。
                case "--samops-dropforeign": {
                        var (mw2, mh2, mask2) = ReadMaskRaw(args[1]);
                        var (iw, ih, rgba2) = ReadRaw(args[2], 4);
                        if (iw != mw2 || ih != mh2) {
                            Console.Error.WriteLine("dropforeign: mask/image size mismatch");
                            return 2;
                        }
                        int fx = int.Parse(args[4], inv), fy = int.Parse(args[5], inv);
                        float nc = args.Length > 6 ? float.Parse(args[6], inv) : SamMaskRefine.ForeignNearColor;
                        float fr = args.Length > 7 ? float.Parse(args[7], inv) : SamMaskRefine.ForeignNearFracRatio;
                        var px2 = ToColor32(rgba2, iw * ih);
                        int removed = SamMaskRefine.DropForeignComponents(mask2, px2, iw, ih, fx, fy, nc, fr);
                        WriteMaskRaw(args[3], iw, ih, mask2);
                        Console.WriteLine($"DROPFOREIGN OK {iw}x{ih} removed={removed}");
                        return 0;
                    }

                // --samops-refineall <mask.raw> <image.raw RGBA> <out.raw> [reps] : 精密化 4 段を製品の入口
                // (SamMaskPostprocess.RefineInPlace。提案が画像の一部なら切り出して回す)で通す。
                // --samops-refine → -fringe → -aainclude → -peel の連鎖(全画像)とビット同一であることの検証に使う。
                // reps(既定 1)を渡すと、製品の入口と全画像の 4 段をそれぞれ reps 回ずつ交互に回して最小の時間を出し、
                // 両者の出力の違う画素数(diff)も数える。
                // 出力: REFINEALL OK WxH crop=x,y,w,h(切り出さなかったときは crop=none) ms=<製品の入口>
                //       [full_ms=<全画像の 4 段> diff=<画素数>]
                case "--samops-refineall": {
                        var (mw2, mh2, mask2) = ReadMaskRaw(args[1]);
                        var (iw, ih, rgba2) = ReadRaw(args[2], 4);
                        if (iw != mw2 || ih != mh2) {
                            Console.Error.WriteLine("refineall: mask/image size mismatch");
                            return 2;
                        }
                        int reps = args.Length > 4 ? int.Parse(args[4], inv) : 1;
                        var px2 = ToColor32(rgba2, iw * ih);
                        string crop = SamMaskRefine.TryDeriveRefineCropRect(mask2, iw, ih, default,
                                out _, out int cx0, out int cy0, out int cw, out int ch)
                            ? $"{cx0},{cy0},{cw},{ch}" : "none";
                        bool[] result = null, fullResult = null;
                        double best = double.MaxValue, bestFull = double.MaxValue;
                        for (int r = 0; r < reps; r++) {
                            var m = (bool[])mask2.Clone();
                            var sw1 = Stopwatch.StartNew();
                            SamMaskPostprocess.RefineInPlace(m, px2, iw, ih);
                            best = Math.Min(best, sw1.Elapsed.TotalMilliseconds);
                            result = m;
                            if (reps <= 1) {
                                break;
                            }
                            var f = (bool[])mask2.Clone();
                            var sw2 = Stopwatch.StartNew();
                            SamMaskRefine.SnapBoundary(f, px2, iw, ih);
                            SamMaskRefine.ExtendFringe(f, px2, iw, ih);
                            SamMaskRefine.IncludeAaTransition(f, px2, iw, ih);
                            SamMaskRefine.PeelThinSpill(f, px2, iw, ih);
                            bestFull = Math.Min(bestFull, sw2.Elapsed.TotalMilliseconds);
                            fullResult = f;
                        }
                        WriteMaskRaw(args[3], iw, ih, result);
                        string extra = "";
                        if (fullResult != null) {
                            int diff = 0;
                            for (int i = 0; i < result.Length; i++) {
                                if (result[i] != fullResult[i]) {
                                    diff++;
                                }
                            }
                            extra = string.Format(inv, " full_ms={0:F1} diff={1}", bestFull, diff);
                        }
                        Console.WriteLine(string.Format(inv, "REFINEALL OK {0}x{1} crop={2} ms={3:F1}{4}",
                            iw, ih, crop, best, extra));
                        return 0;
                    }

                // --samops-aainclude <mask.raw> <image.raw RGBA> <out.raw> : AA 遷移帯の包含単体
                case "--samops-aainclude": {
                        var (mw2, mh2, mask2) = ReadMaskRaw(args[1]);
                        var (iw, ih, rgba2) = ReadRaw(args[2], 4);
                        if (iw != mw2 || ih != mh2) {
                            Console.Error.WriteLine("aainclude: mask/image size mismatch");
                            return 2;
                        }
                        var px2 = ToColor32(rgba2, iw * ih);
                        SamMaskRefine.IncludeAaTransition(mask2, px2, iw, ih);
                        WriteMaskRaw(args[3], iw, ih, mask2);
                        Console.WriteLine($"AAINCLUDE OK {iw}x{ih}");
                        return 0;
                    }

                // --samops-aainclude-crop <mask.raw> <image.raw RGBA> <out.raw> :
                // AA 遷移包含のクロップ実行(コミット段の経路)。--samops-aainclude と
                // 出力ビット同一であることの機械検証に使う。
                case "--samops-aainclude-crop": {
                        var (mw2, mh2, mask2) = ReadMaskRaw(args[1]);
                        var (iw, ih, rgba2) = ReadRaw(args[2], 4);
                        if (iw != mw2 || ih != mh2) {
                            Console.Error.WriteLine("aainclude-crop: mask/image size mismatch");
                            return 2;
                        }
                        if (SamMaskRefine.TryDeriveAaCropRect(mask2, iw, ih,
                                out int rx0, out int ry0, out int rw, out int rh, out int aaD)) {
                            var cropPx = new Color32[rw * rh];
                            for (int cy = 0; cy < rh; cy++) {
                                int srcRow = (ry0 + cy) * iw + rx0;
                                for (int cx = 0; cx < rw; cx++) {
                                    int s = (srcRow + cx) * 4;
                                    cropPx[cy * rw + cx] = new Color32(rgba2[s], rgba2[s + 1], rgba2[s + 2], rgba2[s + 3]);
                                }
                            }
                            SamMaskRefine.IncludeAaTransitionCropped(mask2, iw, ih, cropPx, rx0, ry0, rw, rh, aaD);
                            Console.Error.WriteLine($"AACROP rect=({rx0},{ry0}) {rw}x{rh} d={aaD}");
                        }
                        WriteMaskRaw(args[3], iw, ih, mask2);
                        Console.WriteLine($"AAINCLUDE-CROP OK {iw}x{ih}");
                        return 0;
                    }

                // --samops-covertransfer <mask.raw> <dw> <dh> <out.raw> : 被覆保存の解像度転写
                case "--samops-covertransfer": {
                        var (sw2, sh2, src2) = ReadMaskRaw(args[1]);
                        int dw = int.Parse(args[2]), dh = int.Parse(args[3]);
                        var dst2 = SamMaskRefine.TransferCoverage(src2, sw2, sh2, dw, dh);
                        if (dst2 == null) {
                            Console.Error.WriteLine("covertransfer: invalid input");
                            return 2;
                        }
                        WriteMaskRaw(args[4], dw, dh, dst2);
                        Console.WriteLine($"COVERTRANSFER OK {sw2}x{sh2} -> {dw}x{dh}");
                        return 0;
                    }

                // --samops-zoomrect <mask.raw> <clickX> <clickY> : ズームイン判定
                // (クリック成分 bbox 長辺 + クロップ矩形導出。座標は下原点)
                case "--samops-zoomrect": {
                        var (w, h, mask) = ReadMaskRaw(args[1]);
                        int cx = int.Parse(args[2], inv), cy = int.Parse(args[3], inv);
                        int bb = SamZoomOps.ClickComponentBBoxLong(mask, w, h, cx, cy);
                        if (SamZoomOps.TryDeriveCropRect(bb, cx, cy, w, h,
                                                         out int zx0, out int zy0, out int zside)) {
                            Console.WriteLine($"ZOOMRECT bb={bb} crop={zx0},{zy0},{zside}");
                        } else {
                            Console.WriteLine($"ZOOMRECT bb={bb} NONE");
                        }
                        return 0;
                    }

                // --samops-cropcoords <texW> <texH> <u> <v> <x0> <y0> <side> : クロップ 1024 座標
                case "--samops-cropcoords": {
                        int w = int.Parse(args[1], inv), h = int.Parse(args[2], inv);
                        float u = float.Parse(args[3], inv), v = float.Parse(args[4], inv);
                        int zx0 = int.Parse(args[5], inv), zy0 = int.Parse(args[6], inv);
                        int zside = int.Parse(args[7], inv);
                        SamCoordMapper.UvToCrop1024(u, v, w, h, zx0, zy0, zside,
                                                    out float x, out float y);
                        Console.WriteLine(string.Format(inv, "CROPCOORDS {0:R} {1:R}", x, y));
                        return 0;
                    }

                // --samops-crop <image.raw RGBA> <x0> <y0> <side> <out.raw> : クロップ切り出し
                case "--samops-crop": {
                        var (w, h, pixels) = ReadRgbaRaw(args[1]);
                        int zx0 = int.Parse(args[2], inv), zy0 = int.Parse(args[3], inv);
                        int zside = int.Parse(args[4], inv);
                        Color32[] crop = SamZoomOps.ExtractCrop(pixels, w, h, zx0, zy0, zside);
                        // ExtractCrop は zside*zside の配列を返すので、WriteRawRgba が書く w*h 画素と長さが一致する。
                        WriteRawRgba(args[5], zside, zside, crop);
                        Console.WriteLine($"CROP OK {zside}x{zside}");
                        return 0;
                    }

                // --samops-paste <cropmask.raw> <texW> <texH> <x0> <y0> <out.raw> : 貼り戻し
                case "--samops-paste": {
                        var (cw, ch, mbytes) = ReadRaw(args[1], 1);
                        if (cw != ch) {
                            Console.Error.WriteLine("paste: crop mask must be square");
                            return 2;
                        }
                        var cmask = ToBoolMask(mbytes, cw * ch);
                        int w = int.Parse(args[2], inv), h = int.Parse(args[3], inv);
                        int zx0 = int.Parse(args[4], inv), zy0 = int.Parse(args[5], inv);
                        bool[] full = SamZoomOps.PasteCrop(cmask, cw, w, h, zx0, zy0, out int trueCount);
                        WriteMaskRaw(args[6], w, h, full);
                        Console.WriteLine($"PASTE OK {w}x{h} count={trueCount}");
                        return 0;
                    }

                // --samops-rle <mask.raw> <encoded.txt> [threads] : エンコード文字列を書き出し、往復一致を自己検証。
                // threads を渡すと並列度をその値にする(大きいマスクは区間に分けて並列にエンコードするので、継ぎ目の検証用)。
                case "--samops-rle": {
                        if (args.Length >= 4) {
                            DebugCaptureHooks.ParallelismOverride = int.Parse(args[3], inv);
                        }
                        var (w, h, mask) = ReadMaskRaw(args[1]);
                        string encoded = MaskRle.Encode(mask, w, h);
                        File.WriteAllText(args[2], encoded);
                        // 保存の経路(MaskStateCodec)が使う EncodeIfAny: 全 false なら null、それ以外は Encode と同じ文字列。
                        bool any = Array.IndexOf(mask, true) >= 0;
                        string ifAny = MaskRle.EncodeIfAny(mask, w, h);
                        if (any ? ifAny != encoded : ifAny != null) {
                            Console.Error.WriteLine("RLE FAIL EncodeIfAny");
                            return 1;
                        }
                        bool[] back = MaskRle.Decode(encoded, out int dw, out int dh);
                        if (back == null || dw != w || dh != h) {
                            Console.Error.WriteLine("RLE FAIL decode");
                            return 1;
                        }
                        for (int i = 0; i < mask.Length; i++) {
                            if (mask[i] != back[i]) { Console.Error.WriteLine($"RLE FAIL at {i}"); return 1; }
                        }
                        Console.WriteLine($"RLE OK {w}x{h} len={encoded.Length} any={(any ? 1 : 0)}");
                        return 0;
                    }

                // --samops-rle-decode <encoded.txt> : 文字列をデコードだけする(不正・悪意ある入力の拒否検証)。
                // 出力: "RLE DECODE NULL"(拒否) / "RLE DECODE OK <w>x<h> count=<真の数>"。
                case "--samops-rle-decode": {
                        if (args.Length < 2) { Console.Error.WriteLine("rle-decode: <encoded.txt> required"); return 2; }
                        string encoded = File.ReadAllText(args[1]).Trim();
                        bool[] mask = MaskRle.Decode(encoded, out int w, out int h);
                        if (mask == null) { Console.WriteLine("RLE DECODE NULL"); return 0; }
                        int count = 0;
                        for (int i = 0; i < mask.Length; i++) {
                            if (mask[i]) {
                                count++;
                            }
                        }
                        Console.WriteLine($"RLE DECODE OK {w}x{h} count={count}");
                        return 0;
                    }

                default:
                    Console.Error.WriteLine($"unknown samops mode: {args[0]}");
                    return 2;
            }
        }

        private static float[] ReadF32(string path, int expected) {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length != expected * 4) {
                throw new InvalidDataException($"{path}: {bytes.Length} bytes != {expected * 4}");
            }
            var floats = new float[expected];
            System.Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
            return floats;
        }
    }
}
