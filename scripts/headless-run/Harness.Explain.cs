// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// 理由の画像(--explain)。開発者だけが使う調査用の機能で、製品の出力は変えない。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        // --explain <出力フォルダ>: どの入口(単発・--batch・--session・--oneshot・--script・--stage)とも一緒に使える。
        // 塗る処理(ProcessZones)を 1 回呼ぶごとに、<出力フォルダ>/call<n>/ へゾーンごとの理由の画像を書く。
        // 記録(IDebugCapture)を渡し、選択キャッシュは使わない(キャッシュから復元すると途中の段が走らず、理由が
        // 分からないため。復元と計算し直しがビット一致することは --selcache が見ている)。
        // --explain-top-origin: raw の行 0 を画像の上にする(dev_safe の fixtures.run_harness の経路は上原点の配列を
        // そのまま渡す)。既定は製品の規約(raw の行 0 = 下端。oneshot.py の経路)で、PNG は上下を戻して書く。
        [ThreadStatic] private static string s_explainDir;
        [ThreadStatic] private static bool s_explainTopOrigin;
        [ThreadStatic] private static int s_explainCall;

        /// <summary>引数から --explain と --explain-top-origin を抜いて、残りを返す(Main の最初に呼ぶ)。</summary>
        private static string[] TakeExplainArgs(string[] args) {
            s_explainDir = null;
            s_explainTopOrigin = false;
            s_explainCall = 0;
            var rest = new List<string>(args.Length);
            for (int i = 0; i < args.Length; i++) {
                if (args[i] == "--explain" && i + 1 < args.Length) {
                    s_explainDir = args[++i];
                } else if (args[i] == "--explain-top-origin") {
                    s_explainTopOrigin = true;
                } else {
                    rest.Add(args[i]);
                }
            }
            return rest.ToArray();
        }

        private static bool ExplainOn => s_explainDir != null;

        /// <summary>
        /// 段ごとの強さの記録から、画素ごとに「強さを最後に変えた段」「最初に選んだ段」を集める記録。
        /// 強さの配列は Core が記録のたびに写した管理配列(ToManaged)で、ここでは直前の 1 本だけを持つ。
        /// </summary>
        private sealed class ExplainCapture : IDebugCapture {
            /// <summary>
            /// 変わったとみなす強さの差。1/255 は、塗り先との差が最大(255 段)の色でも出力の 8bit を 1 段動かすのに要る
            /// 強さの差で、これより小さい変化は出力の丸めの中に入る。段どうしは float のまま量子化せずに比べるので、
            /// float の誤差(1e-7 程度)には十分大きい。「選ばれた」もこの幅を超えたものにする。
            /// </summary>
            internal const float ChangeEps = 1f / 255f;

            internal sealed class ZoneTrace {
                public string Id;
                public readonly List<string> Stages = new List<string>();
                public readonly List<long> Up = new List<long>();
                public readonly List<long> Down = new List<long>();
                public float[] Prev;
                // 画素ごと: 最後に変えた段・最初に選んだ段(どちらも段の番号 + 1。0 = 無し)。
                public byte[] Last;
                public byte[] First;
                public bool Overflow;
                public Dictionary<string, long> Branches;
                public long AaPixels = -1;
                // 画素ごとの照合の理由(MatchReason。量子化のならしのフラグつき)。照合が走らなかったら null。
                public byte[] MatchReasons;
                // 新しい選択の領域ごとの追跡(選択を計算したときだけ)と、画素ごとの領域の番号・選択の段の強さ・強さを決めた式(記録を渡された間に写した物)。
                public MaterialTrace Material;
                public int[] Regions;
                public float[] MaterialStrength;
                public byte[] PixelRule;
            }

            internal readonly List<ZoneTrace> Zones = new List<ZoneTrace>();
            private readonly Dictionary<string, ZoneTrace> _byId = new Dictionary<string, ZoneTrace>();
            internal int W, H;

            public void BeginCapture(int width, int height) {
                W = width;
                H = height;
            }

            private ZoneTrace Of(string zoneId) {
                string key = zoneId ?? "";
                if (!_byId.TryGetValue(key, out var t)) {
                    t = new ZoneTrace { Id = key };
                    _byId[key] = t;
                    Zones.Add(t);
                }
                return t;
            }

            public void RecordStage(string zoneId, string stageName, float[] strength, int width, int height) {
                var t = Of(zoneId);
                int len = width * height;
                if (t.Last == null) {
                    t.Last = new byte[len];
                    t.First = new byte[len];
                }
                // 合成(Recolor)は強さを変えない段で、記録は合成に入ったときの強さの配列そのもの。混色帯の実効の強さ
                // (MixtureBand)の後に比べると「戻した」ように見えるので、段の一覧には載せるが差は取らない。
                bool diff = stageName != DebugStages.Recolor;
                t.Stages.Add(stageName);
                long up = 0, down = 0;
                if (diff) {
                    if (t.Stages.Count > 254) {
                        t.Overflow = true;
                        diff = false;
                    }
                }
                if (diff) {
                    byte code = (byte)t.Stages.Count;
                    float[] prev = t.Prev;
                    for (int i = 0; i < len; i++) {
                        float p = prev != null ? prev[i] : 0f;
                        float s = strength[i];
                        float d = s - p;
                        if (d > ChangeEps) {
                            up++;
                            t.Last[i] = code;
                            if (t.First[i] == 0) {
                                t.First[i] = code;
                            }
                        } else if (d < -ChangeEps) {
                            down++;
                            t.Last[i] = code;
                        }
                    }
                    t.Prev = strength;
                }
                t.Up.Add(up);
                t.Down.Add(down);
            }

            public void RecordDecontamination(string zoneId, bool[] aaMask, int width, int height) {
                if (aaMask == null) {
                    return;
                }
                long n = 0;
                foreach (bool b in aaMask) {
                    if (b) {
                        n++;
                    }
                }
                Of(zoneId).AaPixels = n;
            }

            public void RecordRecolorBranches(string zoneId, byte[] branchMap, int width, int height) {
                var counts = new long[256];
                foreach (byte b in branchMap) {
                    counts[b]++;
                }
                var d = new Dictionary<string, long>();
                for (int k = 0; k < 256; k++) {
                    if (counts[k] > 0) {
                        d[Enum.IsDefined(typeof(DebugBranch), (byte)k) ? ((DebugBranch)k).ToString() : k.ToString()] = counts[k];
                    }
                }
                Of(zoneId).Branches = d;
            }

            public void RecordMatchReasons(string zoneId, byte[] reasons, int width, int height) {
                // Core が記録のたびに写した管理配列(ToManaged)なので、そのまま持つ。
                Of(zoneId).MatchReasons = reasons;
            }

            public unsafe void RecordMaterialTrace(string zoneId, MaterialTrace trace) {
                ZoneTrace t = Of(zoneId);
                int len = trace.Width * trace.Height;
                t.Material = trace;
                t.Regions = new ReadOnlySpan<int>(trace.Labels, len).ToArray();
                t.MaterialStrength = new ReadOnlySpan<float>(trace.Strength, len).ToArray();
                t.PixelRule = new ReadOnlySpan<byte>(trace.PixelRule, len).ToArray();
            }
        }

        // 照合の理由の色(凡例は legend.json の matchReasonColors)。落ちた理由は色相の違う色、選ばれたものは白・明るい色。
        private static readonly Dictionary<MatchReason, Color32> s_matchReasonColors = new Dictionary<MatchReason, Color32> {
            [MatchReason.None] = new Color32(0, 0, 0, 255),
            [MatchReason.Excluded] = new Color32(40, 40, 80, 255),
            [MatchReason.Disabled] = new Color32(90, 90, 90, 255),
            [MatchReason.RectInside] = new Color32(255, 255, 255, 255),
            [MatchReason.RectOutside] = new Color32(60, 60, 60, 255),
            [MatchReason.SaturationGuard] = new Color32(171, 71, 188, 255),
            [MatchReason.GrayFar] = new Color32(120, 120, 120, 255),
            [MatchReason.GrayLumExcess] = new Color32(255, 235, 59, 255),
            [MatchReason.GrayNeutralPenalty] = new Color32(0, 188, 212, 255),
            [MatchReason.GrayCutoff] = new Color32(255, 87, 34, 255),
            [MatchReason.HueFar] = new Color32(229, 57, 53, 255),
            [MatchReason.SatFar] = new Color32(33, 150, 243, 255),
            [MatchReason.ValueFar] = new Color32(130, 119, 23, 255),
            [MatchReason.RgbFar] = new Color32(121, 85, 72, 255),
            [MatchReason.SatGate] = new Color32(233, 30, 99, 255),
            [MatchReason.GrayMatch] = new Color32(224, 224, 255, 255),
            [MatchReason.ChromaMatch] = new Color32(255, 255, 255, 255),
            [MatchReason.MatchNotCore] = new Color32(149, 117, 205, 255),
            [MatchReason.DarkForgiven] = new Color32(27, 94, 32, 255),
            [MatchReason.BrightForgiven] = new Color32(255, 193, 7, 255),
            [MatchReason.PaleNotCore] = new Color32(0, 230, 118, 255),
            [MatchReason.Inconsistent] = new Color32(255, 0, 255, 255),
        };

        private static MatchReason MatchReasonOf(byte r) => (MatchReason)(r & ~(int)MatchReason.QuantSmoothedFlag);

        private static Color32 MatchReasonColor(MatchReason r) =>
            s_matchReasonColors.TryGetValue(r, out var c) ? c : new Color32(255, 0, 255, 255);

        private static string MatchReasonName(MatchReason r) =>
            Enum.IsDefined(typeof(MatchReason), r) ? r.ToString() : ((int)r).ToString();

        private static Dictionary<string, long> MatchReasonCounts(long[] counts) {
            var d = new Dictionary<string, long>();
            for (int k = 0; k < counts.Length; k++) {
                if (counts[k] > 0) {
                    d[MatchReasonName((MatchReason)k)] = counts[k];
                }
            }
            return d;
        }

        // 段の色(凡例は legend.json)。知らない段は名前から決まる色。
        private static readonly Dictionary<string, Color32> s_stageColors = new Dictionary<string, Color32> {
            [DebugStages.Match] = new Color32(66, 133, 244, 255),
            [DebugStages.ChromaCeiling] = new Color32(171, 71, 188, 255),
            [DebugStages.EnclosedNeutral] = new Color32(0, 172, 193, 255),
            [DebugStages.HighlightPropagate] = new Color32(255, 214, 0, 255),
            [DebugStages.HighlightBandGrow] = new Color32(255, 138, 0, 255),
            [DebugStages.EnclosedHighlight] = new Color32(255, 64, 129, 255),
            [DebugStages.EnclosedNearWhite] = new Color32(255, 171, 145, 255),
            [DebugStages.ExclusionWall] = new Color32(120, 120, 120, 255),
            [DebugStages.FloodFill] = new Color32(229, 57, 53, 255),
            [DebugStages.HoleFill] = new Color32(124, 179, 66, 255),
            [DebugStages.BoundaryRecover] = new Color32(0, 137, 123, 255),
            [DebugStages.Blur] = new Color32(189, 189, 140, 255),
            [DebugStages.SelectionCacheRestore] = new Color32(200, 200, 255, 255),
            [DebugStages.MaskReapply] = new Color32(141, 110, 99, 255),
            [DebugStages.AchromaSolidify] = new Color32(205, 220, 57, 255),
            [DebugStages.Decontaminate] = new Color32(213, 0, 249, 255),
            [DebugStages.Include] = new Color32(0, 255, 200, 255),
            [DebugStages.MixtureBand] = new Color32(140, 90, 255, 255),
            [DebugStages.Recolor] = new Color32(255, 255, 255, 255),
            [DebugStages.Padding] = new Color32(255, 110, 199, 255),
        };
        // 選ばれなかった画素: 照合から一度も選ばれていない / 除外マスクの画素 / 出力だけ変わった(このゾーンの強さは 0)。
        private static readonly Color32 s_neverColor = new Color32(0, 0, 0, 255);
        private static readonly Color32 s_excludedColor = new Color32(40, 40, 80, 255);
        private static readonly Color32 s_outputOnlyColor = new Color32(255, 255, 255, 255);
        // 一度選ばれて最後に落ちた画素は、落とした段の色をこの割合に暗くする。
        private const float DroppedShade = 0.4f;

        private static Color32 StageColor(string name) {
            if (s_stageColors.TryGetValue(name, out var c)) {
                return c;
            }
            int hsh = 17;
            foreach (char ch in name) {
                hsh = hsh * 31 + ch;
            }
            Color rgb = Color.HSVToRGB((hsh & 0xFFFF) / 65536f, 0.6f, 0.95f);
            return rgb;
        }

        private static Color32 Shade(Color32 c, float k) =>
            new Color32((byte)(c.r * k), (byte)(c.g * k), (byte)(c.b * k), 255);

        /// <summary>
        /// 記録を書く。original は処理前の画素、output は処理後。zoneNames は zone.id → 表示名。
        /// </summary>
        private static void WriteExplain(ExplainCapture cap, Color32[] original, Color32[] output, int w, int h,
            MaskSnapshot masks, List<ColorZone> zones) {
            string dir = Path.Combine(s_explainDir, $"call{s_explainCall++}");
            Directory.CreateDirectory(dir);
            int len = w * h;
            var summary = new List<object>();
            for (int zi = 0; zi < cap.Zones.Count; zi++) {
                var t = cap.Zones[zi];
                ColorZone zone = zones.Find(z => z.id == t.Id);
                int zoneIndex = zone != null ? zones.IndexOf(zone) : -1;
                string prefix = $"zone{(zoneIndex >= 0 ? zoneIndex : zi)}";
                float[] fin = t.Prev ?? new float[len];
                // 除外マスク(共通 ∪ ゾーン)。マスクの寸法は原本と違ってよい(製品と同じ整数の拡縮)。
                NativeBitMask zoneEx = null;
                if (masks != null && masks.zones != null && t.Id != null) {
                    masks.zones.TryGetValue(t.Id, out zoneEx);
                }
                NativeBitMask commonEx = masks?.common;
                NativeBitMask zoneInc = null;
                if (masks != null && masks.zoneIncludes != null && t.Id != null) {
                    masks.zoneIncludes.TryGetValue(t.Id, out zoneInc);
                }
                int mw = masks?.width ?? 0, mh = masks?.height ?? 0;
                // マスクの由来(--oneshot・--script のときだけ。Harness.MaskOrigin.cs)。無ければ立っている画素はどれも由来不明。
                var origins = s_maskOrigins != null && s_maskOrigins.Width == mw && s_maskOrigins.Height == mh ? s_maskOrigins : null;
                int MaskIndex(int x, int y) {
                    int mx = Mathf.Clamp(x * mw / w, 0, mw - 1);
                    int my = Mathf.Clamp(y * mh / h, 0, mh - 1);
                    return my * mw + mx;
                }
                // 除外の由来(除外されていなければ None)。
                MaskOrigin ExcludedOrigin(int x, int y) {
                    if (mw <= 0 || mh <= 0 || (commonEx == null && zoneEx == null)) {
                        return MaskOrigin.None;
                    }
                    int idx = MaskIndex(x, y);
                    if (!((commonEx != null && commonEx.Get(idx)) || (zoneEx != null && zoneEx.Get(idx)))) {
                        return MaskOrigin.None;
                    }
                    MaskOrigin o = origins != null ? origins.ExcludeOrigin(t.Id, idx) : MaskOrigin.Unknown;
                    return o == MaskOrigin.None ? MaskOrigin.Unknown : o;
                }
                // 含めるの由来(含めていなければ None)。
                MaskOrigin IncludedOrigin(int x, int y) {
                    if (mw <= 0 || mh <= 0 || zoneInc == null) {
                        return MaskOrigin.None;
                    }
                    int idx = MaskIndex(x, y);
                    if (!zoneInc.Get(idx)) {
                        return MaskOrigin.None;
                    }
                    MaskOrigin o = origins != null ? origins.IncludeOrigin(t.Id, idx) : MaskOrigin.Unknown;
                    return o == MaskOrigin.None ? MaskOrigin.Unknown : o;
                }
                int includeStage = t.Stages.IndexOf(DebugStages.Include) + 1;
                int reapplyStage = t.Stages.IndexOf(DebugStages.MaskReapply) + 1;
                // 由来ごとの画素数(テクスチャの画素で数える): 除外・含める・除外の掛け直しで落ちた画素・含めるで最後に上がった画素。
                var originEx = new long[8];
                var originInc = new long[8];
                var originDropped = new long[8];
                var originRaised = new long[8];
                var originRows = new Color32[w];
                int nst = t.Stages.Count;
                var lastSel = new long[nst + 1];
                var lastDrop = new long[nst + 1];
                var firstSel = new long[nst + 1];
                long selected = 0, never = 0, excluded = 0, outputOnly = 0;
                byte[] mr = t.MatchReasons != null && t.MatchReasons.Length == len ? t.MatchReasons : null;
                // 照合の理由ごとの画素数: 全体・「最後に変えた段」で黒(照合から一度も選ばれず)だった画素・最後に選ばれた画素。
                var mrAll = new long[128];
                var mrNever = new long[128];
                var mrSelected = new long[128];
                long mrQuant = 0;
                var matchRows = new Color32[w];
                var matchOverRows = new Color32[w];
                PngRgbWriter pngMatch = null, pngMatchOver = null;
                if (mr != null) {
                    pngMatch = new PngRgbWriter(Path.Combine(dir, prefix + "_match_reason.png"), w, h);
                    pngMatchOver = new PngRgbWriter(Path.Combine(dir, prefix + "_match_reason_overlay.png"), w, h);
                }
                var lastRows = new Color32[w];
                var lastOverRows = new Color32[w];
                var firstRows = new Color32[w];
                var strengthRows = new Color32[w];
                using var pngLast = new PngRgbWriter(Path.Combine(dir, prefix + "_reason_last.png"), w, h);
                using var pngLastOver = new PngRgbWriter(Path.Combine(dir, prefix + "_reason_last_overlay.png"), w, h);
                using var pngFirst = new PngRgbWriter(Path.Combine(dir, prefix + "_reason_first_overlay.png"), w, h);
                using var pngStrength = new PngRgbWriter(Path.Combine(dir, prefix + "_strength.png"), w, h);
                using var pngOrigin = new PngRgbWriter(Path.Combine(dir, prefix + "_mask_origin.png"), w, h);
                // 自動調整の判断の絵が待っていれば、理由の画像(重ねた版)を全部コピーして土台にする(Harness.AutoTuneTrace.cs)。
                Color32[] leakBase = HasPendingLeakRender(t.Id) ? new Color32[len] : null;
                for (int row = 0; row < h; row++) {
                    int y = s_explainTopOrigin ? row : h - 1 - row;
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++) {
                        int i = rowOff + x;
                        Color32 o = original[i];
                        byte g = (byte)((o.r * 299 + o.g * 587 + o.b * 114) / 1000);
                        Color32 gray = new Color32(g, g, g, 255);
                        float s = fin[i];
                        int last = t.Last != null ? t.Last[i] : 0;
                        int first = t.First != null ? t.First[i] : 0;
                        Color32 c;
                        bool marked = true;
                        bool neverPixel = false;
                        MaskOrigin exO = ExcludedOrigin(x, y);
                        MaskOrigin inO = IncludedOrigin(x, y);
                        originEx[(int)exO]++;
                        originInc[(int)inO]++;
                        if (s > ExplainCapture.ChangeEps) {
                            selected++;
                            lastSel[last]++;
                            if (last > 0 && last == includeStage && inO != MaskOrigin.None) {
                                // 含めるの段で最後に上がった画素は、含めるの由来の色(利用者の「ここも塗る」・線の段・由来不明)。
                                originRaised[(int)inO]++;
                                c = MaskOriginColor(inO, true);
                            } else {
                                c = last > 0 ? StageColor(t.Stages[last - 1]) : s_neverColor;
                            }
                        } else if (first > 0) {
                            lastDrop[last]++;
                            if (last > 0 && last == reapplyStage && exO != MaskOrigin.None) {
                                // 除外の掛け直しで落ちた画素は、除外の由来の色(利用者の「塗らない」・自動調整の「塗らない」・由来不明)。
                                originDropped[(int)exO]++;
                                c = MaskOriginColor(exO, false);
                            } else {
                                c = last > 0 ? Shade(StageColor(t.Stages[last - 1]), DroppedShade) : s_neverColor;
                            }
                        } else {
                            Color32 a = original[i], b = output[i];
                            bool outChanged = a.r != b.r || a.g != b.g || a.b != b.b;
                            if (exO != MaskOrigin.None) {
                                excluded++;
                                c = MaskOriginColor(exO, false);
                            } else if (outChanged) {
                                outputOnly++;
                                c = s_outputOnlyColor;
                            } else {
                                never++;
                                c = s_neverColor;
                                marked = false;
                                neverPixel = true;
                            }
                        }
                        if (first > 0 && s > ExplainCapture.ChangeEps) {
                            firstSel[first]++;
                        }
                        lastRows[x] = c;
                        // 重ねた版: marked の画素は段の色 65% + 元の明るさ 35%、そうでない画素は元の明るさを 60% に落とす。
                        lastOverRows[x] = marked ? Mix(c, gray, 0.65f) : Shade(gray, 0.6f);
                        if (s > ExplainCapture.ChangeEps && first > 0) {
                            firstRows[x] = Mix(StageColor(t.Stages[first - 1]), gray, 0.65f);
                        } else {
                            firstRows[x] = Shade(gray, 0.6f);
                        }
                        if (mr != null) {
                            MatchReason r = MatchReasonOf(mr[i]);
                            int rk = (int)r;
                            mrAll[rk]++;
                            if (neverPixel) {
                                mrNever[rk]++;
                            }
                            if (s > ExplainCapture.ChangeEps) {
                                mrSelected[rk]++;
                            }
                            if ((mr[i] & (byte)MatchReason.QuantSmoothedFlag) != 0) {
                                mrQuant++;
                            }
                            Color32 mc = MatchReasonColor(r);
                            matchRows[x] = mc;
                            matchOverRows[x] = Mix(mc, gray, 0.65f);
                        }
                        byte sv = (byte)Mathf.Clamp(Mathf.RoundToInt(s * 255f), 0, 255);
                        strengthRows[x] = new Color32(sv, sv, sv, 255);
                        // マスクの由来だけの絵(選択に依らない。含めるを除外の上に)。
                        originRows[x] = inO != MaskOrigin.None ? Mix(MaskOriginColor(inO, true), gray, 0.75f)
                            : exO != MaskOrigin.None ? Mix(MaskOriginColor(exO, false), gray, 0.75f)
                            : Shade(gray, 0.6f);
                    }
                    pngLast.WriteRow(lastRows);
                    pngLastOver.WriteRow(lastOverRows);
                    if (leakBase != null) {
                        Array.Copy(lastOverRows, 0, leakBase, row * w, w);
                    }
                    pngFirst.WriteRow(firstRows);
                    pngStrength.WriteRow(strengthRows);
                    pngOrigin.WriteRow(originRows);
                    if (mr != null) {
                        pngMatch.WriteRow(matchRows);
                        pngMatchOver.WriteRow(matchOverRows);
                    }
                }
                pngMatch?.Dispose();
                pngMatchOver?.Dispose();
                if (leakBase != null) {
                    FlushPendingLeakRenders(t.Id, leakBase, original, w, h);
                }
                var stages = new List<object>();
                for (int k = 0; k < nst; k++) {
                    Color32 sc = StageColor(t.Stages[k]);
                    stages.Add(new Dictionary<string, object> {
                        ["order"] = k,
                        ["stage"] = t.Stages[k],
                        ["color"] = new int[] { sc.r, sc.g, sc.b },
                        ["raised"] = t.Up[k],
                        ["lowered"] = t.Down[k],
                        ["lastChangedSelected"] = lastSel[k + 1],
                        ["lastChangedDropped"] = lastDrop[k + 1],
                        ["firstSelectedStillSelected"] = firstSel[k + 1],
                        ["diffed"] = t.Stages[k] != DebugStages.Recolor,
                    });
                }
                var files = new List<string> {
                    prefix + "_reason_last.png", prefix + "_reason_last_overlay.png",
                    prefix + "_reason_first_overlay.png", prefix + "_strength.png", prefix + "_mask_origin.png",
                };
                if (mr != null) {
                    files.Add(prefix + "_match_reason.png");
                    files.Add(prefix + "_match_reason_overlay.png");
                }
                List<object> materialLegend = null, pixelRules = null, materialStages = null;
                if (t.Material != null && t.Material.PixelReason != null && t.Material.Width == w && t.Material.Height == h) {
                    WriteMaterialTraceTsv(Path.Combine(dir, prefix + "_material_trace.tsv"), t.Material);
                    materialLegend = WriteMaterialTraceImage(Path.Combine(dir, prefix + "_material_trace.png"), t.Material, original, w, h);
                    files.Add(prefix + "_material_trace.tsv");
                    files.Add(prefix + "_material_trace.png");
                    WriteMaterialSteps(Path.Combine(dir, prefix + "_material_steps.tsv"), t.Material);
                    files.Add(prefix + "_material_steps.tsv");
                    materialStages = MaterialStageSummary(t.Material);
                    pixelRules = WritePixelRules(Path.Combine(dir, prefix), t, original, fin, w, h);
                    files.Add(prefix + "_pixel_rule.png");
                    files.Add(prefix + "_data_regions.png");
                    files.Add(prefix + "_data_pixels.png");
                    if (t.Material.Unrecorded > 0) {
                        Console.Error.WriteLine($"EXPLAIN {prefix}: 記録せずに選択を変えた段がある(延べ {t.Material.Unrecorded} 領域。{prefix}_material_steps.tsv の Unrecorded の行)");
                    }
                }
                summary.Add(new Dictionary<string, object> {
                    ["materialTraceLegend"] = materialLegend,
                    ["materialStages"] = materialStages,
                    ["materialUnrecorded"] = t.Material?.Unrecorded,
                    ["pixelRules"] = pixelRules,
                    ["zoneIndex"] = zoneIndex,
                    ["zoneId"] = t.Id,
                    ["name"] = zone?.name,
                    ["files"] = files,
                    ["selectedPixels"] = selected,
                    ["neverSelectedPixels"] = never,
                    ["excludedNeverSelectedPixels"] = excluded,
                    ["outputChangedUnselectedPixels"] = outputOnly,
                    ["aaPixels"] = t.AaPixels,
                    ["recolorBranches"] = t.Branches,
                    ["stagesOverflow"] = t.Overflow,
                    ["stages"] = stages,
                    ["matchReasons"] = mr != null ? MatchReasonCounts(mrAll) : null,
                    ["neverSelectedByMatchReason"] = mr != null ? MatchReasonCounts(mrNever) : null,
                    ["selectedByMatchReason"] = mr != null ? MatchReasonCounts(mrSelected) : null,
                    ["quantSmoothedPixels"] = mr != null ? mrQuant : -1,
                    ["maskOriginTracked"] = origins != null,
                    ["excludedByOrigin"] = OriginCounts(originEx),
                    ["includedByOrigin"] = OriginCounts(originInc),
                    ["droppedByReapplyByOrigin"] = OriginCounts(originDropped),
                    ["raisedByIncludeByOrigin"] = OriginCounts(originRaised),
                });
            }
            var legend = new Dictionary<string, object> {
                ["changeEps"] = ExplainCapture.ChangeEps,
                ["changeEpsReason"] = "1/255: 塗り先との差が最大の色でも出力の 8bit を 1 段動かすのに要る強さの差。段どうしは float のまま比べる",
                ["selectedMeans"] = "最終の強さ(混色帯モードなら合成が使う実効の重み) > changeEps",
                ["rowOrder"] = s_explainTopOrigin ? "raw の行 0 が画像の上(--explain-top-origin)" : "raw の行 0 が画像の下(製品の規約。PNG は上下を戻した)",
                ["reasonLast"] = "選ばれた画素: 強さを最後に(changeEps を超えて)変えた段の色。一度選ばれて最後に落ちた画素: 落とした段の色を "
                    + DroppedShade + " 倍に暗く。一度も選ばれなかった画素: 黒(照合で選ばれず)・除外マスク: 除外の由来の色・出力だけ変わった: 白。"
                    + "含めるの段(Include)で最後に上がった画素は含めるの由来の色、除外の掛け直し(MaskReapply)で落ちた画素は除外の由来の色(暗くしない)",
                ["maskOrigin"] = "マスクの由来(maskOriginColors)。--oneshot・--script の手ごとに編集中のマスクの層の差を見て、新しく立った画素に手の種類の札を付ける"
                    + "(自動調整の漏れの確かめ・線の段・利用者の右クリック)。入力のマスク・再現データの層・単発の実行など、手を見ていない画素は unknown。"
                    + "<zone>_mask_origin.png は選択に依らずマスクの由来だけを元の明るさに重ねた絵(含めるを除外の上に)",
                ["maskOriginColors"] = MaskOriginColorLegend(),
                ["reasonFirst"] = "選ばれた画素を、最初に changeEps を超えて強さを上げた段の色で(元の明るさに重ねて)",
                ["notes"] = new[] {
                    "Recolor(合成)は強さを変えない段なので差を取らない(混色帯の後に比べると戻したように見えるため)",
                    "出力だけ変わった(白): このゾーンの強さは 0 だが出力が変わった画素。無彩のフチ消し(強さを使わず画素を書く)か、ほかのゾーン",
                    "ゾーンが複数のとき、上のゾーンが占めた分(claimed)は強さに出ない",
                    "選択キャッシュは使わない(--explain のとき)。製品のデバッグ窓でキャッシュから復元したときは SelectionCacheRestore が出る",
                },
                ["matchReason"] = "照合(Match の段)で、画素の強さがどの関門で決まったか。照合そのものが書く(同じ関数を理由つきで呼び直す)。"
                    + "サンプルが複数なら強さを決めたサンプルの理由(どれでも 0 なら主サンプル)。Far は距離が許容の外で、項(色相・彩度・明るさ・RGB)の最大で分ける。"
                    + "Gray* はグレーモード(サンプルが無彩)。*Forgiven は免除が無ければ選ばれない。PaleNotCore は明部の免除でしか選ばれない淡い画素で芯にしない。"
                    + "MatchNotCore は選ばれたが色が遠く芯にならない。照合の後の段(天井・ハイライト・連結成分など)の前の状態",
                ["neverSelectedByMatchReason"] = "reasonLast で黒(照合から一度も選ばれず、除外でも出力だけの変化でもない)だった画素の、照合の理由ごとの数",
                ["matchReasonColors"] = MatchReasonColorLegend(),
                ["unselectedColors"] = new Dictionary<string, object> {
                    ["never"] = new int[] { s_neverColor.r, s_neverColor.g, s_neverColor.b },
                    ["excluded"] = new int[] { s_excludedColor.r, s_excludedColor.g, s_excludedColor.b },
                    ["outputOnly"] = new int[] { s_outputOnlyColor.r, s_outputOnlyColor.g, s_outputOnlyColor.b },
                },
                ["zones"] = summary,
            };
            File.WriteAllText(Path.Combine(dir, "legend.json"),
                JsonSerializer.Serialize(legend, new JsonSerializerOptions {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
            Console.Error.WriteLine($"EXPLAIN {dir} zones={cap.Zones.Count}");
        }

        private static Dictionary<string, long> OriginCounts(long[] counts) {
            var d = new Dictionary<string, long>();
            for (int k = 1; k < counts.Length; k++) {
                if (counts[k] > 0) {
                    d[MaskOriginName((MaskOrigin)k)] = counts[k];
                }
            }
            return d;
        }

        private static Dictionary<string, int[]> MatchReasonColorLegend() {
            var d = new Dictionary<string, int[]>();
            foreach (var kv in s_matchReasonColors) {
                d[MatchReasonName(kv.Key)] = new int[] { kv.Value.r, kv.Value.g, kv.Value.b };
            }
            return d;
        }

        private static Color32 Mix(Color32 a, Color32 b, float ka) {
            float kb = 1f - ka;
            return new Color32((byte)(a.r * ka + b.r * kb), (byte)(a.g * ka + b.g * kb), (byte)(a.b * ka + b.b * kb), 255);
        }

        /// <summary>8bit RGB の PNG を行ごとに書く(画像全体の配列を持たない)。フィルタは無し。</summary>
        private sealed class PngRgbWriter : IDisposable {
            private readonly FileStream _fs;
            private readonly MemoryStream _idat = new MemoryStream();
            private readonly ZLibStream _z;
            private readonly byte[] _row;

            public PngRgbWriter(string path, int w, int h) {
                _fs = new FileStream(path, FileMode.Create, FileAccess.Write);
                _fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
                var ihdr = new byte[13];
                WriteBE(ihdr, 0, w);
                WriteBE(ihdr, 4, h);
                ihdr[8] = 8;   // ビット深度
                ihdr[9] = 2;   // RGB
                WriteChunk("IHDR", ihdr, ihdr.Length);
                _z = new ZLibStream(_idat, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true);
                _row = new byte[1 + w * 3];
            }

            public void WriteRow(Color32[] px) {
                _row[0] = 0;
                for (int x = 0; x < px.Length; x++) {
                    _row[1 + x * 3] = px[x].r;
                    _row[2 + x * 3] = px[x].g;
                    _row[3 + x * 3] = px[x].b;
                }
                _z.Write(_row, 0, _row.Length);
            }

            public void Dispose() {
                _z.Dispose();
                WriteChunk("IDAT", _idat.GetBuffer(), (int)_idat.Length);
                WriteChunk("IEND", Array.Empty<byte>(), 0);
                _fs.Dispose();
            }

            private void WriteChunk(string type, byte[] data, int n) {
                var hdr = new byte[8];
                WriteBE(hdr, 0, n);
                for (int k = 0; k < 4; k++) {
                    hdr[4 + k] = (byte)type[k];
                }
                _fs.Write(hdr, 0, 8);
                _fs.Write(data, 0, n);
                uint crc = Crc32(hdr, 4, 4, 0xFFFFFFFFu);
                crc = Crc32(data, 0, n, crc) ^ 0xFFFFFFFFu;
                var c = new byte[4];
                WriteBE(c, 0, (int)crc);
                _fs.Write(c, 0, 4);
            }

            private static void WriteBE(byte[] b, int o, int v) {
                b[o] = (byte)(v >> 24);
                b[o + 1] = (byte)(v >> 16);
                b[o + 2] = (byte)(v >> 8);
                b[o + 3] = (byte)v;
            }

            private static uint[] s_crcTable;

            private static uint Crc32(byte[] b, int o, int n, uint crc) {
                if (s_crcTable == null) {
                    var t = new uint[256];
                    for (uint k = 0; k < 256; k++) {
                        uint c = k;
                        for (int j = 0; j < 8; j++) {
                            c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                        }
                        t[k] = c;
                    }
                    s_crcTable = t;
                }
                for (int k = 0; k < n; k++) {
                    crc = s_crcTable[(crc ^ b[o + k]) & 0xFF] ^ (crc >> 8);
                }
                return crc;
            }
        }
    }
}
