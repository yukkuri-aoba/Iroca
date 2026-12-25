// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Iroca {
    /// <summary>漏れの確かめで調べた塊 1 つの記録(<see cref="AutoTuneTrace.Blobs"/>)。</summary>
    internal struct AutoTuneLeakBlobTrace {
        /// <summary>塊(問い合わせ点・面積・深さ)。</summary>
        public ZoneAutoTuner.LeakBlob Blob;
        /// <summary>縁の見分けられない割合の順で足した塊か(false = 面積の順で選んだ塊)。</summary>
        public bool SeamPick;
        /// <summary>自動の提案が届いたか・背景まで広がったか。</summary>
        public bool CoarseReceived, CoarseFlood;
        /// <summary>自動の提案を測ったか(測る段まで進んだか)と、その判定(細かい提案を見る前)。</summary>
        public bool HasCoarse;
        public ZoneAutoTuner.LeakVerdict Coarse;
        /// <summary>細かい提案を頼む塊だったか(自動の提案で外す側に入った)・届いたか・背景まで広がったか。</summary>
        public bool FineAsked, FineReceived, FineFlood;
        /// <summary>判定の段まで進んだか(進まなければ Final は無い)と、最後の判定(書いたか・塗る選択の画素数を含む)。</summary>
        public bool HasFinal;
        public ZoneAutoTuner.LeakVerdict Final;
    }

    /// <summary>線の段で問い合わせた候補 1 つの記録(<see cref="AutoTuneTrace.Lines"/>)。</summary>
    internal struct AutoTuneLineTrace {
        public ZoneAutoTuner.LeakLineCand Cand;
        /// <summary>細かい提案が届いたか・背景まで広がったか。</summary>
        public bool Received, Flood;
        /// <summary>判定まで進んだか(線の段を途中で飛ばせば false)と、その結果。</summary>
        public bool Judged;
        public ZoneAutoTuner.LeakLineOutcome Outcome;
    }

    /// <summary>
    /// 導出の主な値(<see cref="ZoneAutoTuner.TuneResult.evidenceDiag"/> の項目を型つきで写したもの)。書式は
    /// ZoneAutoTuner.Evidence.cs(証拠つきの導出と、従来の導出へ落ちたときの "fallback …")と ZoneAutoTuner.Cut.cs(tolCut)が作る。
    /// 無い項目は NaN か -1。
    /// </summary>
    internal struct AutoTuneDerivationTrace {
        /// <summary>診断があったか(証拠なしの解析なら false)。</summary>
        public bool HasDiag;
        /// <summary>証拠を使えず従来の導出へ落ちた理由(contaminated・no-domain など。落ちなければ null)。</summary>
        public string FallbackReason;
        /// <summary>芯・ドメイン・ツヤ・ハイライト候補の画素数(格子の点)。</summary>
        public int Core, Domain, Sheen, HighlightCandidates;
        /// <summary>芯のうち地色の素材の割合・クリックの陰影ランプ上の位置。</summary>
        public double MaterialFrac, ClickT;
        /// <summary>ハイライト補助を点けたか(-1 = 無し、0/1)。内部サンプルの数・補完で足した数。</summary>
        public int HighlightRecovery, Samples, Added;
        /// <summary>ドメインの被覆・最終の許容範囲・上限前の許容範囲。</summary>
        public double Coverage, Tolerance, ToleranceDerived;
        /// <summary>陰影の明度下限・彩度天井・別パーツの彩度上限・色相幅・穴埋めの余白。</summary>
        public double ShadowValueFloor, ChromaCeiling, PartSatCeiling, PartHueBand, HoleFillMargin;
        /// <summary>補完で許容範囲を上げた回数と最大の上げ幅。</summary>
        public int ToleranceRaises;
        public double ToleranceRaiseMax;
        /// <summary>有彩として導いたか・照合がグレーモードか(-1 = 無し、0/1)。</summary>
        public int TuneChroma, MatchGray;
        /// <summary>境界クリックの吸着をした点(無ければ -1)・色味の寄せ直しをしたか・裾なので寄せ直さなかったか。</summary>
        public int SnapX, SnapY;
        public bool TintRetry, TintSkipFringe;
        /// <summary>許容範囲の切り詰めをしたか・切る前・切った後・継ぎ目の組と輪郭の組・芯の保ち・穴埋めの届く上限。</summary>
        public bool Cut;
        public double CutFrom, CutTo, CutKeep, CutReach;
        public long CutSeamPairs, CutOutlinePairs;

        /// <summary>診断の文字列から値を読み取る(読むだけ。知らない項目は捨てる)。</summary>
        public static AutoTuneDerivationTrace FromDiag(string diag) {
            var d = new AutoTuneDerivationTrace {
                Core = -1, Domain = -1, Sheen = -1, HighlightCandidates = -1, MaterialFrac = double.NaN, ClickT = double.NaN,
                HighlightRecovery = -1, Samples = -1, Added = -1, Coverage = double.NaN, Tolerance = double.NaN,
                ToleranceDerived = double.NaN, ShadowValueFloor = double.NaN, ChromaCeiling = double.NaN,
                PartSatCeiling = double.NaN, PartHueBand = double.NaN, HoleFillMargin = double.NaN, ToleranceRaises = -1,
                ToleranceRaiseMax = double.NaN, TuneChroma = -1, MatchGray = -1, SnapX = -1, SnapY = -1,
                CutFrom = double.NaN, CutTo = double.NaN, CutKeep = double.NaN, CutReach = double.NaN,
                CutSeamPairs = -1, CutOutlinePairs = -1,
            };
            if (string.IsNullOrEmpty(diag)) {
                return d;
            }
            d.HasDiag = true;
            string[] tokens = diag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int start = 0;
            if (tokens.Length > 0 && tokens[0] == "fallback") {
                d.FallbackReason = tokens.Length > 1 ? tokens[1] : "";
                start = 2;
            }
            for (int k = start; k < tokens.Length; k++) {
                string t = tokens[k];
                int eq = t.IndexOf('=');
                string key = eq < 0 ? t : t.Substring(0, eq);
                string v = eq < 0 ? "" : t.Substring(eq + 1);
                switch (key) {
                    case "core": d.Core = Int(v); break;
                    case "domain": d.Domain = Int(v); break;
                    case "sheen": d.Sheen = Int(v); break;
                    case "hlCand": d.HighlightCandidates = Int(v); break;
                    case "matFrac":
                    case "materialFrac": d.MaterialFrac = Num(v); break;
                    case "clickT": d.ClickT = Num(v); break;
                    case "hlRec": d.HighlightRecovery = v == "True" ? 1 : v == "False" ? 0 : -1; break;
                    case "samples": d.Samples = Int(v); break;
                    case "added": d.Added = Int(v); break;
                    case "cov": d.Coverage = Num(v); break;
                    case "tol": d.Tolerance = Num(v); break;
                    case "tolDerived": d.ToleranceDerived = Num(v); break;
                    case "vFloor": d.ShadowValueFloor = Num(v); break;
                    case "ceil": d.ChromaCeiling = Num(v); break;
                    case "partSat": d.PartSatCeiling = Num(v); break;
                    case "partHue": d.PartHueBand = Num(v); break;
                    case "holeMargin": d.HoleFillMargin = Num(v); break;
                    case "tolRaise": d.ToleranceRaises = Int(v); break;
                    case "tolRaiseMax": d.ToleranceRaiseMax = Num(v); break;
                    case "tuneChroma": d.TuneChroma = Int(v); break;
                    case "matchGray": d.MatchGray = Int(v); break;
                    case "tint": d.TintRetry = true; break;
                    case "tintSkip": d.TintSkipFringe = v == "fringe"; break;
                    case "snap": {
                            int c = v.IndexOf(',');
                            if (c > 0) {
                                d.SnapX = Int(v.Substring(0, c));
                                d.SnapY = Int(v.Substring(c + 1));
                            }
                            break;
                        }
                    case "tolCut": {
                            // "tolCut=-"(切らなかった)か "tolCut=<前>><後>"
                            int gt = v.IndexOf('>');
                            if (gt > 0) {
                                d.Cut = true;
                                d.CutFrom = Num(v.Substring(0, gt));
                                d.CutTo = Num(v.Substring(gt + 1));
                            }
                            break;
                        }
                    case "cutSeam": {
                            int sl = v.IndexOf('/');
                            if (sl > 0) {
                                d.CutSeamPairs = Long(v.Substring(0, sl));
                                d.CutOutlinePairs = Long(v.Substring(sl + 1));
                            }
                            break;
                        }
                    case "eKeep": d.CutKeep = Num(v); break;
                    case "reach": d.CutReach = Num(v); break;
                }
            }
            return d;
        }

        static double Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        static int Int(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : -1;
        static long Long(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : -1;
    }

    /// <summary>
    /// 自動調整 1 回の判断の記録(<see cref="AutoTuneFlow.Trace"/>。読むだけ)。判定の段の結果を受け取る所(メインスレッド)で、
    /// 小さな配列(塊は多くて 2 × LeakMaxBlobs 個、線の候補も同じ数まで)を写すだけで、判定には使わない。
    /// 製品のウィンドウは読まない(ハーネスの autotuneTrace が JSON にする)。数十件なので常に取る。
    /// </summary>
    internal sealed class AutoTuneTrace {
        /// <summary>導出の主な値(解析が終わったら入る)。</summary>
        public AutoTuneDerivationTrace Derivation;
        /// <summary>解析が終わったか(Derivation が入っているか)。</summary>
        public bool Analyzed;
        /// <summary>塊探しの数(塊を探さなかったら null。確かめなかった塊とその理由もここ)。</summary>
        public ZoneAutoTuner.LeakBlobScan Scan;
        /// <summary>確かめた塊(<see cref="ZoneAutoTuner.FindLeakBlobs"/> の返した並び)。</summary>
        public AutoTuneLeakBlobTrace[] Blobs = Array.Empty<AutoTuneLeakBlobTrace>();
        /// <summary>細かい提案を 1 つでも頼んだか。</summary>
        public bool FineRequested;
        /// <summary>線の段で問い合わせた候補(<see cref="ZoneAutoTuner.FindLeakLineCandidates"/> の返した並び)。</summary>
        public AutoTuneLineTrace[] Lines = Array.Empty<AutoTuneLineTrace>();

        internal void SetAnalysis(string evidenceDiag, ZoneAutoTuner.LeakBlob[] blobs, ZoneAutoTuner.LeakBlobScan scan) {
            Analyzed = true;
            Derivation = AutoTuneDerivationTrace.FromDiag(evidenceDiag);
            if (blobs == null) {
                return;
            }
            Scan = scan;
            int areaPicked = scan != null ? scan.AreaPicked : blobs.Length;
            Blobs = new AutoTuneLeakBlobTrace[blobs.Length];
            for (int k = 0; k < blobs.Length; k++) {
                Blobs[k] = new AutoTuneLeakBlobTrace { Blob = blobs[k], SeamPick = k >= areaPicked };
            }
        }

        internal void SetProposal(bool fine, int k, bool flood) {
            if (k < 0 || k >= Blobs.Length) {
                return;
            }
            if (fine) {
                Blobs[k].FineReceived = true;
                Blobs[k].FineFlood = flood;
            } else {
                Blobs[k].CoarseReceived = true;
                Blobs[k].CoarseFlood = flood;
            }
        }

        internal void SetCoarse(ZoneAutoTuner.LeakVerdict[] verdicts) {
            if (verdicts == null) {
                return;
            }
            for (int k = 0; k < verdicts.Length && k < Blobs.Length; k++) {
                Blobs[k].HasCoarse = true;
                Blobs[k].Coarse = verdicts[k];
                Blobs[k].FineAsked = verdicts[k].NeedsFine;
                if (verdicts[k].NeedsFine) {
                    FineRequested = true;
                }
            }
        }

        internal void SetFinal(ZoneAutoTuner.LeakVerdict[] verdicts) {
            if (verdicts == null) {
                return;
            }
            for (int k = 0; k < verdicts.Length && k < Blobs.Length; k++) {
                Blobs[k].HasFinal = true;
                Blobs[k].Final = verdicts[k];
            }
        }

        internal void BeginLines(ZoneAutoTuner.LeakLineCand[] cands) {
            Lines = new AutoTuneLineTrace[cands.Length];
            for (int k = 0; k < cands.Length; k++) {
                Lines[k] = new AutoTuneLineTrace { Cand = cands[k] };
            }
        }

        internal void SetLineProposal(int k, bool received, bool flood) {
            if (k < 0 || k >= Lines.Length) {
                return;
            }
            Lines[k].Received = received;
            Lines[k].Flood = received && flood;
        }

        internal void SetLineOutcomes(ZoneAutoTuner.LeakLineOutcome[] outcomes) {
            if (outcomes == null) {
                return;
            }
            for (int k = 0; k < outcomes.Length && k < Lines.Length; k++) {
                Lines[k].Judged = true;
                Lines[k].Outcome = outcomes[k];
            }
        }
    }
}
