// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// 自動調整の判断の記録(autotuneTrace)を JSON と絵にする。開発者だけが使う調査用の機能で、製品の出力は変えない。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        // ─── JSON ───
        // AutoTuneFlow.Trace(Core の判断の記録)と、流れの数・理由を 1 つの JSON にする(ONESHOT・SCRIPT・AUTOTUNE_SCRIPT の
        // autotuneTrace、--explain の autotune_trace.json)。座標 x, y は作業解像度の raw の並び(行 0 = 画像の下端)。
        // NaN(測っていない値)は null。
        private static Dictionary<string, object> AutoTuneTraceDocument(AutoTuneFlow flow) {
            var t = flow.Trace;
            var d = t.Derivation;
            var doc = new Dictionary<string, object> {
                ["rowOrder"] = "x,y は作業解像度の raw の並び(行 0 = 画像の下端)",
                ["width"] = flow.TextureWidth,
                ["height"] = flow.TextureHeight,
                ["hadEvidence"] = flow.HadEvidence,
                ["usedEvidence"] = t.Analyzed && flow.HadEvidence && flow.UsedEvidence,
                ["conventionalReason"] = flow.ConventionalReason,
                // 証拠の提案が背景まで広がったので、証拠なしで解析した
                ["evidenceFlood"] = flow.ConventionalReason == AutoTuneFlow.ReasonEvidenceFlood,
                ["analyzed"] = t.Analyzed,
                ["derivation"] = !t.Analyzed ? null : new Dictionary<string, object> {
                    ["hasDiag"] = d.HasDiag,
                    ["fallbackReason"] = d.FallbackReason,
                    ["core"] = IntOrNull(d.Core),
                    ["domain"] = IntOrNull(d.Domain),
                    ["sheen"] = IntOrNull(d.Sheen),
                    ["highlightCandidates"] = IntOrNull(d.HighlightCandidates),
                    ["materialFrac"] = Num(d.MaterialFrac),
                    ["clickT"] = Num(d.ClickT),
                    ["highlightRecovery"] = d.HighlightRecovery < 0 ? (bool?)null : d.HighlightRecovery == 1,
                    ["samples"] = IntOrNull(d.Samples),
                    ["added"] = IntOrNull(d.Added),
                    ["coverage"] = Num(d.Coverage),
                    ["tolerance"] = Num(d.Tolerance),
                    ["toleranceDerived"] = Num(d.ToleranceDerived),
                    ["toleranceRaises"] = IntOrNull(d.ToleranceRaises),
                    ["toleranceRaiseMax"] = Num(d.ToleranceRaiseMax),
                    ["shadowValueFloor"] = Num(d.ShadowValueFloor),
                    ["chromaCeiling"] = Num(d.ChromaCeiling),
                    ["partSatCeiling"] = Num(d.PartSatCeiling),
                    ["partHueBand"] = Num(d.PartHueBand),
                    ["holeFillMargin"] = Num(d.HoleFillMargin),
                    ["tuneChroma"] = d.TuneChroma < 0 ? (bool?)null : d.TuneChroma == 1,
                    ["matchGray"] = d.MatchGray < 0 ? (bool?)null : d.MatchGray == 1,
                    ["snap"] = d.SnapX >= 0 ? new[] { d.SnapX, d.SnapY } : null,
                    ["tintRetry"] = d.TintRetry,
                    ["tintSkipFringe"] = d.TintSkipFringe,
                    ["cut"] = !d.Cut ? null : new Dictionary<string, object> {
                        ["from"] = Num(d.CutFrom),
                        ["to"] = Num(d.CutTo),
                        ["seamPairs"] = d.CutSeamPairs,
                        ["outlinePairs"] = d.CutOutlinePairs,
                        ["evidenceKeep"] = Num(d.CutKeep),
                        ["fillReach"] = Num(d.CutReach),
                    },
                    ["final"] = !t.Analyzed ? null : new Dictionary<string, object> {
                        ["tolerance"] = flow.Result.tolerance,
                        ["matchCutoff"] = flow.Result.matchCutoff,
                        ["highlightRecovery"] = flow.Result.highlightRecovery,
                        ["normalized"] = flow.Result.hasNormalizedSample,
                        ["autoSamples"] = flow.Result.autoSamples?.Count ?? 0,
                    },
                },
            };
            var scan = t.Scan;
            var blobs = new List<object>();
            for (int k = 0; k < t.Blobs.Length; k++) {
                var b = t.Blobs[k];
                blobs.Add(new Dictionary<string, object> {
                    ["index"] = k,
                    ["x"] = b.Blob.X,
                    ["y"] = b.Blob.Y,
                    ["area"] = b.Blob.Area,
                    ["depth"] = Math.Round(Math.Sqrt(b.Blob.DepthSq), 3),
                    // 確かめる塊に選んだ順(面積の大きい順 / 縁の見分けられない割合の大きい順で足した)
                    ["pick"] = b.SeamPick ? "seam" : "area",
                    ["verdict"] = BlobVerdictName(b),
                    ["coarse"] = new Dictionary<string, object> {
                        ["received"] = b.CoarseReceived,
                        ["flood"] = b.CoarseFlood,
                        ["measured"] = b.HasCoarse,
                        ["decision"] = b.HasCoarse ? b.Coarse.Decision.ToString() : null,
                        ["proposalPixels"] = b.HasCoarse ? b.Coarse.ProposalPixels : (int?)null,
                        ["same"] = b.HasCoarse ? Num(b.Coarse.Same) : null,
                        ["cover"] = b.HasCoarse ? Num(b.Coarse.Cover) : null,
                        ["seam"] = b.HasCoarse ? Num(b.Coarse.Seam) : null,
                        ["outlinePairs"] = b.HasCoarse ? b.Coarse.OutlinePairs : (int?)null,
                        ["seamPairs"] = b.HasCoarse ? b.Coarse.SeamPairs : (int?)null,
                        ["needsFine"] = b.HasCoarse && b.Coarse.NeedsFine,
                    },
                    ["fine"] = new Dictionary<string, object> {
                        ["asked"] = b.FineAsked,
                        ["received"] = b.FineReceived,
                        ["flood"] = b.FineFlood,
                        ["pixels"] = b.HasFinal ? b.Final.FinePixels : (int?)null,
                        ["cover"] = b.HasFinal ? Num(b.Final.FineCover) : null,
                    },
                    ["final"] = !b.HasFinal ? null : new Dictionary<string, object> {
                        ["decision"] = b.Final.Decision.ToString(),
                        ["excludablePixels"] = b.Final.ExcludablePixels,
                        ["paintedPixels"] = b.Final.PaintedPixels,
                        ["written"] = b.Final.Written,
                    },
                });
            }
            var unchecked_ = new List<object>();
            if (scan != null) {
                foreach (var u in scan.Unchecked) {
                    unchecked_.Add(new Dictionary<string, object> {
                        ["x"] = u.X,
                        ["y"] = u.Y,
                        ["area"] = u.Area,
                        ["seamFrac"] = Num(u.SeamFrac),
                        // 資格はあったが、確かめる数の上限(面積の順 LeakMaxBlobs 個と、有彩なら割合の順 LeakMaxBlobs 個)の外
                        ["reason"] = "over-cap",
                    });
                }
            }
            doc["leak"] = new Dictionary<string, object> {
                ["checked"] = flow.LeakChecked,
                ["skip"] = flow.LeakSkipReason,
                ["scan"] = scan == null ? null : new Dictionary<string, object> {
                    ["selectedPixels"] = scan.SelectedPixels,
                    ["evidencePixels"] = scan.EvidencePixels,
                    ["evidenceSelectedPixels"] = scan.EvidenceSelectedPixels,
                    // クリックした部品が半分も塗られていないので塊を探さなかった
                    ["evidenceUndercovered"] = scan.EvidenceUndercovered,
                    ["minArea"] = scan.MinArea,
                    ["components"] = scan.Components,
                    ["tooSmall"] = scan.TooSmall,
                    ["touchingEvidence"] = scan.TouchingEvidence,
                    ["eligible"] = scan.Eligible,
                    ["areaPicked"] = scan.AreaPicked,
                    ["seamOrder"] = scan.SeamOrder,
                    ["uncheckedCount"] = scan.UncheckedCount,
                    ["uncheckedListed"] = scan.Unchecked.Length,
                },
                ["fineRequested"] = t.FineRequested,
                ["blobs"] = blobs,
                ["unchecked"] = unchecked_,
                ["excludedParts"] = flow.LeakExcludedParts,
                ["excludedPixels"] = flow.LeakExcludedPixels,
                ["unwrittenParts"] = flow.LeakUnwrittenParts,
            };
            var lines = new List<object>();
            for (int k = 0; k < t.Lines.Length; k++) {
                var l = t.Lines[k];
                var o = l.Outcome;
                lines.Add(new Dictionary<string, object> {
                    ["index"] = k,
                    ["x"] = l.Cand.X,
                    ["y"] = l.Cand.Y,
                    ["area"] = l.Cand.Area,
                    ["part"] = l.Cand.Part,
                    ["outline"] = l.Cand.Outline,
                    ["seamPairs"] = l.Cand.SeamPairs,
                    ["seamPairsCross"] = l.Cand.SeamPairsX,
                    // くっきりの物差し(またいで見分けられない組 / 縁の組。0.5 以上で落ちる)
                    ["crossSeamFrac"] = Math.Round(l.Cand.SeamPairsX / (double)Math.Max(1, l.Cand.Outline), 4),
                    ["received"] = l.Received,
                    ["flood"] = l.Flood,
                    ["judged"] = l.Judged,
                    ["result"] = l.Judged ? o.Result.ToString() : null,
                    ["passed"] = l.Judged && o.Result == ZoneAutoTuner.LeakLineResult.Passed,
                    ["proposalPixels"] = l.Judged && o.ProposalPixels >= 0 ? o.ProposalPixels : (long?)null,
                    ["proposalInT"] = l.Judged && o.ProposalInT >= 0 ? o.ProposalInT : (long?)null,
                    // 多数決の物差し(提案のうち T' の割合。0.5 未満で落ちる)
                    ["majorityFrac"] = l.Judged && o.ProposalPixels > 0 ? Math.Round(o.ProposalInT / (double)o.ProposalPixels, 4) : (double?)null,
                    ["partPixels"] = l.Judged && o.PartPixels >= 0 ? o.PartPixels : (long?)null,
                    ["proposalInPart"] = l.Judged && o.ProposalInPart >= 0 ? o.ProposalInPart : (long?)null,
                    // 小ささの物差し(部品 D のうち提案の割合。0.5 以上で落ちる)
                    ["partFrac"] = l.Judged && o.PartPixels > 0 ? Math.Round(o.ProposalInPart / (double)o.PartPixels, 4) : (double?)null,
                });
            }
            doc["lines"] = new Dictionary<string, object> {
                ["asks"] = flow.LineAsks,
                ["passed"] = flow.LinePassed,
                ["includedPixels"] = flow.LineIncludedPixels,
                ["skip"] = flow.LineSkipReason,
                ["candidates"] = lines,
            };
            return doc;
        }

        private static object Num(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : (object)Math.Round(v, 6);

        private static object IntOrNull(int v) => v < 0 ? null : (object)v;

        // 塊の最後の判定の名前(絵の色分けと同じ)。
        private static string BlobVerdictName(in AutoTuneLeakBlobTrace b) {
            var v = b.HasFinal ? b.Final : b.Coarse;
            if (!b.HasCoarse && !b.HasFinal) {
                return "not-judged";
            }
            switch (v.Decision) {
                case ZoneAutoTuner.LeakDecision.Exclude:
                    return b.HasFinal && !b.Final.Written ? "exclude-unwritten" : "exclude";
                case ZoneAutoTuner.LeakDecision.Keep:
                    return b.HasFinal || !b.Coarse.NeedsFine ? "keep" : "keep-pending-fine";
                case ZoneAutoTuner.LeakDecision.SamePart:
                    return "same-part";
                default:
                    return "skip";
            }
        }

        // ─── --explain: autotune_trace.json と autotune_leaks.png ───
        // 自動調整のたびに記録を 1 つ足し、<explain>/autotune_trace.json に全部を書き直す。絵は、そのゾーンを次に塗った呼び出しの
        // 理由の画像(reason_last_overlay)に重ねて <explain>/autotune_leaks.png(2 回目からは autotune_leaks_<n>.png)へ書く。
        // 塗らずに終わったら(--script の emit が none など)元の明るさに重ねて書く。
        [ThreadStatic] private static List<object> s_autotuneTraceLog;
        [ThreadStatic] private static List<PendingLeakRender> s_pendingLeakRenders;

        /// <summary>自動調整 1 回分の、絵にする材料(提案は 1bit/画素に詰めて持つ)。</summary>
        private sealed class PendingLeakRender {
            public int Index;
            public string ZoneId;
            public int W, H;
            public AutoTuneTrace Trace;
            public ulong[] Evidence;
            public Dictionary<int, ulong[]> Coarse = new Dictionary<int, ulong[]>();
            public Dictionary<int, ulong[]> Fine = new Dictionary<int, ulong[]>();
            public Dictionary<int, ulong[]> Line = new Dictionary<int, ulong[]>();
        }

        /// <summary>自動調整の前に呼ぶ: 提案を記録する入れ物を作る(--explain のときだけ。無ければ null)。</summary>
        private static PendingLeakRender BeginAutoTuneCapture(string zoneId, int w, int h) {
            if (!ExplainOn) {
                return null;
            }
            s_autotuneTraceLog ??= new List<object>();
            return new PendingLeakRender { Index = s_autotuneTraceLog.Count, ZoneId = zoneId, W = w, H = h };
        }

        private static void CaptureAutoTuneProposal(PendingLeakRender p, AutoTuneAsk ask, NativeBools mask) {
            if (p == null || mask == null || mask.Width != p.W || mask.Height != p.H) {
                return;
            }
            ulong[] bits = MaskSnapshot.Pack(mask);
            switch (ask.Kind) {
                case AutoTuneAskKind.Evidence: p.Evidence = bits; break;
                case AutoTuneAskKind.LeakAuto: p.Coarse[ask.Blob] = bits; break;
                case AutoTuneAskKind.LeakFine: p.Fine[ask.Blob] = bits; break;
                case AutoTuneAskKind.LineFine: p.Line[ask.Blob] = bits; break;
            }
        }

        /// <summary>自動調整の後に呼ぶ: 記録を足して JSON を書き直し、絵を次の塗りまで待たせる。</summary>
        private static void EndAutoTuneCapture(PendingLeakRender p, AutoTuneFlow flow, Dictionary<string, object> traceDoc,
            Dictionary<string, object> context) {
            if (p == null) {
                return;
            }
            p.Trace = flow.Trace;
            var entry = new Dictionary<string, object>(context) {
                ["index"] = p.Index,
                ["image"] = LeakImageName(p.Index),
                ["trace"] = traceDoc,
            };
            s_autotuneTraceLog.Add(entry);
            Directory.CreateDirectory(s_explainDir);
            File.WriteAllText(Path.Combine(s_explainDir, "autotune_trace.json"),
                JsonSerializer.Serialize(new Dictionary<string, object> {
                    ["legend"] = AutoTuneLeakLegend(),
                    ["autotunes"] = s_autotuneTraceLog,
                }, new JsonSerializerOptions {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
            s_pendingLeakRenders ??= new List<PendingLeakRender>();
            s_pendingLeakRenders.Add(p);
        }

        private static string LeakImageName(int index) => index == 0 ? "autotune_leaks.png" : $"autotune_leaks_{index}.png";

        /// <summary>そのゾーンの絵が待っているか(WriteExplain が理由の画像を残しておくかを決める)。</summary>
        private static bool HasPendingLeakRender(string zoneId) =>
            s_pendingLeakRenders != null && s_pendingLeakRenders.Exists(p => p.ZoneId == zoneId);

        /// <summary>
        /// 待っている絵を書く(zoneId が null なら全部)。baseRows は PNG の行の順(上から)の土台(w*h。null なら元の明るさ)。
        /// </summary>
        private static void FlushPendingLeakRenders(string zoneId, Color32[] baseRows, Color32[] original, int w, int h) {
            if (s_pendingLeakRenders == null) {
                return;
            }
            for (int k = 0; k < s_pendingLeakRenders.Count; k++) {
                var p = s_pendingLeakRenders[k];
                if ((zoneId != null && p.ZoneId != zoneId) || p.W != w || p.H != h) {
                    continue;
                }
                RenderLeakImage(p, baseRows, original, w, h);
                s_pendingLeakRenders.RemoveAt(k);
                k--;
            }
        }

        // 色(凡例は autotune_trace.json の legend)。
        private static readonly Color32 s_leakExclude = new Color32(255, 40, 40, 255);
        private static readonly Color32 s_leakExcludeUnwritten = new Color32(255, 160, 0, 255);
        private static readonly Color32 s_leakKeep = new Color32(60, 220, 60, 255);
        private static readonly Color32 s_leakSamePart = new Color32(0, 200, 255, 255);
        private static readonly Color32 s_leakSkip = new Color32(170, 170, 170, 255);
        private static readonly Color32 s_leakUnchecked = new Color32(255, 255, 0, 255);
        private static readonly Color32 s_leakEvidence = new Color32(255, 255, 255, 255);
        private static readonly Color32 s_linePassed = new Color32(255, 0, 255, 255);
        private static readonly Color32 s_lineFailed = new Color32(140, 60, 200, 255);

        private static Color32 LeakVerdictColor(string verdict) => verdict switch {
            "exclude" => s_leakExclude,
            "exclude-unwritten" => s_leakExcludeUnwritten,
            "keep" => s_leakKeep,
            "keep-pending-fine" => s_leakKeep,
            "same-part" => s_leakSamePart,
            _ => s_leakSkip,
        };

        private static Dictionary<string, object> AutoTuneLeakLegend() => new Dictionary<string, object> {
            ["image"] = "autotune_leaks.png: そのゾーンを次に塗ったときの理由の画像(reason_last_overlay。塗らなければ元の明るさ)に、"
                + "証拠(最初の提案)の輪郭(白)・確かめた塊ごとの自動の提案のうち証拠の外の輪郭(判定の色)・問い合わせ点(判定の色の四角)・"
                + "確かめなかった塊(黄色の×。塊の画素の 1 つ)・線の段の候補の提案の輪郭と点(通った = 桃、落ちた = 紫)を重ねた。"
                + "土台の理由の画像は 0.55 倍に暗くしてある。上下は PNG の向き",
            ["colors"] = new Dictionary<string, int[]> {
                ["evidence"] = ColorArray(s_leakEvidence),
                ["exclude"] = ColorArray(s_leakExclude),
                ["exclude-unwritten"] = ColorArray(s_leakExcludeUnwritten),
                ["keep"] = ColorArray(s_leakKeep),
                ["same-part"] = ColorArray(s_leakSamePart),
                ["skip / not-judged"] = ColorArray(s_leakSkip),
                ["unchecked"] = ColorArray(s_leakUnchecked),
                ["line-passed"] = ColorArray(s_linePassed),
                ["line-failed"] = ColorArray(s_lineFailed),
            },
            ["verdicts"] = new Dictionary<string, string> {
                ["exclude"] = "外す。「塗らない」を書いた",
                ["exclude-unwritten"] = "外すと判定したが、塗る選択がほとんど入らないので「塗らない」を書かなかった(線の段は中を探す)",
                ["keep"] = "外さない(半分以上塗られている・境目が見える縁に沿う・細かい提案がほぼ塗られている)",
                ["keep-pending-fine"] = "自動の提案では外す側だったが、細かい提案の判定まで進まなかった",
                ["same-part"] = "提案の半分以上が証拠と重なる(クリックした部品の続き)",
                ["skip"] = "提案が無い・空・背景まで広がった",
                ["not-judged"] = "提案を測る前に確かめを飛ばした",
            },
        };

        private static void RenderLeakImage(PendingLeakRender p, Color32[] baseRows, Color32[] original, int w, int h) {
            var img = new Color32[w * h];
            for (int row = 0; row < h; row++) {
                int y = s_explainTopOrigin ? row : h - 1 - row;
                for (int x = 0; x < w; x++) {
                    if (baseRows != null) {
                        // 理由の画像は色が多いので、重ねる輪郭や点が埋もれないよう暗くする。
                        img[row * w + x] = Shade(baseRows[row * w + x], 0.55f);
                    } else {
                        Color32 o = original[y * w + x];
                        byte g = (byte)((o.r * 299 + o.g * 587 + o.b * 114) / 1000 * 6 / 10);
                        img[row * w + x] = new Color32(g, g, g, 255);
                    }
                }
            }
            int thick = Math.Max(1, Math.Max(w, h) / 1024);
            int mark = Math.Max(3, Math.Max(w, h) / 256);
            void Put(int x, int y, Color32 c) {
                if (x < 0 || y < 0 || x >= w || y >= h) {
                    return;
                }
                int row = s_explainTopOrigin ? y : h - 1 - y;
                img[row * w + x] = c;
            }
            static bool Bit(ulong[] b, int i) => b != null && ((b[i >> 6] >> (i & 63)) & 1UL) != 0UL;
            // region = a ∖ minus の輪郭(4 近傍で thick 画素以内に region の外がある画素)。
            void Outline(ulong[] a, ulong[] minus, Color32 c) {
                if (a == null) {
                    return;
                }
                bool In(int x, int y) {
                    if (x < 0 || y < 0 || x >= w || y >= h) {
                        return false;
                    }
                    int i = y * w + x;
                    return Bit(a, i) && !Bit(minus, i);
                }
                for (int y = 0; y < h; y++) {
                    for (int x = 0; x < w; x++) {
                        if (!In(x, y)) {
                            continue;
                        }
                        bool edge = false;
                        for (int d = 1; d <= thick && !edge; d++) {
                            edge = !In(x - d, y) || !In(x + d, y) || !In(x, y - d) || !In(x, y + d);
                        }
                        if (edge) {
                            Put(x, y, c);
                        }
                    }
                }
            }
            void Square(int cx, int cy, Color32 c) {
                for (int dy = -mark; dy <= mark; dy++) {
                    for (int dx = -mark; dx <= mark; dx++) {
                        bool border = Math.Abs(dx) == mark || Math.Abs(dy) == mark;
                        Put(cx + dx, cy + dy, border ? new Color32(0, 0, 0, 255) : c);
                    }
                }
            }
            void Cross(int cx, int cy, Color32 c) {
                for (int d = -mark; d <= mark; d++) {
                    for (int t = -thick; t <= thick; t++) {
                        Put(cx + d, cy + d + t, c);
                        Put(cx + d, cy - d + t, c);
                    }
                }
            }
            void Diamond(int cx, int cy, Color32 c) {
                for (int dy = -mark; dy <= mark; dy++) {
                    int span = mark - Math.Abs(dy);
                    for (int dx = -span; dx <= span; dx++) {
                        Put(cx + dx, cy + dy, Math.Abs(dx) == span ? new Color32(0, 0, 0, 255) : c);
                    }
                }
            }
            var t = p.Trace;
            Outline(p.Evidence, null, s_leakEvidence);
            for (int k = 0; k < t.Blobs.Length; k++) {
                if (p.Coarse.TryGetValue(k, out var m)) {
                    Outline(m, p.Evidence, LeakVerdictColor(BlobVerdictName(t.Blobs[k])));
                }
            }
            for (int k = 0; k < t.Lines.Length; k++) {
                if (p.Line.TryGetValue(k, out var m)) {
                    bool passed = t.Lines[k].Judged && t.Lines[k].Outcome.Result == ZoneAutoTuner.LeakLineResult.Passed;
                    Outline(m, null, passed ? s_linePassed : s_lineFailed);
                }
            }
            if (t.Scan != null) {
                foreach (var u in t.Scan.Unchecked) {
                    Cross(u.X, u.Y, s_leakUnchecked);
                }
            }
            for (int k = 0; k < t.Blobs.Length; k++) {
                Square(t.Blobs[k].Blob.X, t.Blobs[k].Blob.Y, LeakVerdictColor(BlobVerdictName(t.Blobs[k])));
            }
            for (int k = 0; k < t.Lines.Length; k++) {
                bool passed = t.Lines[k].Judged && t.Lines[k].Outcome.Result == ZoneAutoTuner.LeakLineResult.Passed;
                Diamond(t.Lines[k].Cand.X, t.Lines[k].Cand.Y, passed ? s_linePassed : s_lineFailed);
            }
            string path = Path.Combine(s_explainDir, LeakImageName(p.Index));
            using (var png = new PngRgbWriter(path, w, h)) {
                var rowBuf = new Color32[w];
                for (int row = 0; row < h; row++) {
                    Array.Copy(img, row * w, rowBuf, 0, w);
                    png.WriteRow(rowBuf);
                }
            }
            Console.Error.WriteLine($"EXPLAIN {path}");
        }
    }
}
