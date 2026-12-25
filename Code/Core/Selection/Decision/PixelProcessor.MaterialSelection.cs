// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca
{
    internal static unsafe partial class PixelProcessor
    {
        /// <summary>
        /// 領域と素材の地図(テクスチャの色だけで決まる)。作るのが重いので、選択キャッシュがあれば原本が替わるまで使い回す
        /// (<see cref="SelectionCache.AcquireScene{T}"/>)。持ち方は参照の数: 作った側が 1 つ目を持ち、最後の <see cref="Dispose"/> で解放する。
        /// </summary>
        internal sealed class MaterialScene : SelectionCache.ISharedScene
        {
            private static long s_nextId;
            private int _refs = 1;
            /// <summary>作るたびに進む通し番号。地図が同じ = 原本が同じ、の見分けに使う。</summary>
            public readonly long Id = Interlocked.Increment(ref s_nextId);
            public int Width { get; }
            public int Height { get; }
            public readonly RegionMap Regions;
            public readonly MaterialMap Materials;
            /// <summary>画像の半透明の画素(1 つも無ければ null)。</summary>
            internal readonly TranslucentRows Translucent;

            public MaterialScene(Color32* pixels, int w, int h)
            {
                Width = w;
                Height = h;
                Regions = RegionMap.Build(pixels, w, h, RegionMapSettings.Default);
                Materials = MaterialMap.Build(Regions, Regions.Background);
                Translucent = TranslucentRows.Find(pixels, Regions.Labels, w, h);
            }

            public void AddRef() => Interlocked.Increment(ref _refs);

            public void Dispose()
            {
                if (Interlocked.Decrement(ref _refs) == 0) {
                    Materials.ReleaseSoftPairs();
                    lock (_sampledBands) {
                        foreach (var held in _sampledBands) {
                            held.Release();
                        }
                        _sampledBands.Clear();
                    }
                    lock (_shrunk) {
                        DropShrunk(held => true);
                    }
                    Regions.Dispose();
                }
            }

            // 操作中の縮小の画素への、境の帯の写し(新しい順。SampledBandPixels)と、その数の上限(1 つ約 2.3MB。色だけ変えたコマは段の控えが持つ)。
            private const int MaxSampledBands = 3;
            private readonly List<SampledBandPixels> _sampledBands = new List<SampledBandPixels>();

            /// <summary>帯 edge を縮小の画素(w × h)へ写したものを借りる(使い終わったら Release)。同じ帯の写しがあればそれを返す。</summary>
            internal SampledBandPixels AcquireSampledBand(MaterialMap.SoftEdge edge, int w, int h) {
                lock (_sampledBands) {
                    int k = _sampledBands.FindIndex(b => b.Matches(edge, w, h));
                    SampledBandPixels band = k >= 0 ? _sampledBands[k] : new SampledBandPixels(edge, Regions, Width, Height, w, h);
                    if (k >= 0) {
                        _sampledBands.RemoveAt(k);
                    }
                    _sampledBands.Insert(0, band);
                    if (_sampledBands.Count > MaxSampledBands) {
                        _sampledBands[_sampledBands.Count - 1].Release();
                        _sampledBands.RemoveAt(_sampledBands.Count - 1);
                    }
                    return band.AddRef();
                }
            }

            // 操作中の縮小後の強さの控え(新しい順)と、その数の上限(1 つ約 3MB)。境の帯が替わる所を行き来しても作り直さないように、同じゾーンの
            // 分も、帯と同じ数まで持つ。
            private const int MaxShrunk = 4;
            private readonly List<ShrunkStrength> _shrunk = new List<ShrunkStrength>();

            /// <summary>
            /// ゾーンの縮小後の強さの控えを一覧から外して渡す。離れてよい階調のほかは note と同じ材料の控えがあればそれを(sameButNarrow が真)、
            /// 無くて上限まで持っていれば書き直してよい一番古いものを渡す(どちらも無ければ null)。使い終わったら <see cref="PutShrunk"/> で戻すか Release する。
            /// source = sameButNarrow が偽のとき、選んだ領域・帯・階調のほかは note と同じ材料の一番新しい控え(無ければ null)。これも一覧から外して渡すので、
            /// 読み終えたら先に <see cref="PutShrunk"/> で戻す。
            /// </summary>
            internal ShrunkStrength TakeShrunk(string zoneId, int w, int h, SelectionCache.DecisionNote note, SelectionCache.MaskReuseCheck exclusionUnchanged,
                out bool sameButNarrow, out ShrunkStrength source) {
                source = null;
                lock (_shrunk) {
                    bool Fits(ShrunkStrength held) => held.ZoneId == zoneId && held.W == w && held.H == h;
                    int k = _shrunk.FindIndex(held => Fits(held) && held.SameButNarrow(note, exclusionUnchanged));
                    sameButNarrow = k >= 0;
                    if (k < 0) {
                        int from = _shrunk.FindIndex(held => Fits(held) && held.SameButRegions(note, exclusionUnchanged));
                        if (from >= 0) {
                            source = _shrunk[from];
                            _shrunk.RemoveAt(from);
                        }
                        if (_shrunk.FindAll(Fits).Count + (from >= 0 ? 1 : 0) >= MaterialMap.MaxBandsPerZone) {
                            k = _shrunk.FindLastIndex(Fits);
                        }
                    }
                    if (k < 0) {
                        return null;
                    }
                    ShrunkStrength taken = _shrunk[k];
                    _shrunk.RemoveAt(k);
                    return taken;
                }
            }

            /// <summary>控えを一覧の先頭へ戻す(上限を超えた古い分は手放す)。</summary>
            internal void PutShrunk(ShrunkStrength shrunk) {
                lock (_shrunk) {
                    _shrunk.Insert(0, shrunk);
                    DropShrunk(held => _shrunk.IndexOf(held) >= MaxShrunk);
                }
            }

            /// <summary>
            /// 控えから取り出した選択を決めた材料 decision の境の帯(null = 帯は無い)。この地図のもので、帯をまだ持っているときだけ true。
            /// 使ったことにして一番新しい所へ移す。手放した帯は使わない(組の控えの持ち主が一覧に無くなり、ゾーンを消しても返らない)。
            /// </summary>
            internal bool HeldBandOf(SelectionCache.DecisionNote decision, out MaterialMap.SoftEdge edge) {
                if (decision is MaterialDecisionNote made && made.Map == Id && Materials.StillHeld(made.Edge)) {
                    edge = made.Edge;
                    return true;
                }
                edge = null;
                return false;
            }

            /// <summary>
            /// 動かしている間だけ持つ控えを、ゾーンの 1 つだけにする(離した後の確定から呼ぶ)。帯は、材料 used の選択の物(null なら一番新しい物)を残す。
            /// </summary>
            public void KeepNewest(string zoneId, SelectionCache.DecisionNote used) {
                HeldBandOf(used, out _);
                Materials.KeepNewestBand(zoneId);
                lock (_shrunk) {
                    ShrunkStrength newest = _shrunk.Find(held => held.ZoneId == zoneId);
                    DropShrunk(held => held.ZoneId == zoneId && held != newest);
                }
            }

            // 当てはまる控えを手放す(_shrunk を lock して呼ぶ)。後ろから見る。
            private void DropShrunk(Predicate<ShrunkStrength> which) {
                for (int k = _shrunk.Count - 1; k >= 0; k--) {
                    if (which(_shrunk[k])) {
                        _shrunk[k].Release();
                        _shrunk.RemoveAt(k);
                    }
                }
            }

            // 領域の選び方の控え(新しく使った順)と、その数の上限。1 つは領域の数の大きさの表が数個で、同じゾーンの間は、選んだ領域が同じ許容範囲どうしで
            // 1 つを共有し、違う選び方も、広げる前までの表(Unwidened)は共有する。地図と一緒に手放す。
            private const int MaxChoices = 4;
            private readonly List<RegionChoice> _choices = new List<RegionChoice>();

            /// <summary>
            /// 許容範囲より後の段(階調の絞り・境の帯)へ渡す、領域の選び方: 領域の選択 → 色移りの升。作った後は、どの表も書き換えない。
            /// </summary>
            internal sealed class RegionChoice {
                internal string Key;            // 許容範囲のほかに選び方を決める物の全部
                internal readonly List<float> Tolerances = new List<float>();   // この選び方になる許容範囲(分かった分だけ)
                internal MaterialMap.Unwidened Unwidened;
                internal bool[] Glints;         // ツヤとして足した領域
                internal bool[] Glint;          // ツヤの足し方が決め手で足した領域(升の材料)
                /// <summary>色移りの升に採る前の選択(階調の絞りが読む)と、採った後の選択。</summary>
                public bool[] BeforeTint, Selected;
                /// <summary>余白として扱う領域の印(<see cref="MaterialMap.BackgroundToSkip"/>)。</summary>
                public bool[] Margin;
                /// <summary>色移りの升(無ければ null)。</summary>
                public MaterialMap.Tint Tint;
                /// <summary>この選び方で最後に仕上げた境の帯(まだなら null)。書き換えず、作るたびに差し替える。</summary>
                public FinishedBand Band;
            }

            /// <summary>仕上げた境の帯(<see cref="MaterialBandBuild"/>)と、選び方のほかにそれを決めた物。作った後は書き換えないので、コマの間で共有できる。</summary>
            internal sealed class FinishedBand {
                internal Vector2 SampleUv, SeedUv;
                internal double Width;
                internal bool ContactAny;
                internal MaterialMap.SoftEdge Edge;     // null = 帯は無い
            }

            /// <summary>
            /// ゾーン zone の領域の選び方。key は、許容範囲のほかにこれを決める物の全部(許容範囲を抜いた選択の鍵)。標準の許容範囲までは選ぶ領域が
            /// 許容範囲に依らない(絞るのは画素の階調。<see cref="MaterialMap.NarrowLimit"/>)ので、標準以下は同じ控えを使う。
            /// 許容範囲が 0 のとき(何も塗らない)は呼ばない。
            /// </summary>
            internal RegionChoice ChooseRegions(string key, ColorZone zone) {
                float tolerance = Mathf.Max(zone.tolerance, MaterialMap.ToleranceStandard);
                MaterialMap.Unwidened unwidened;
                lock (_choices) {
                    RegionChoice held = _choices.Find(c => c.Key == key && c.Tolerances.Contains(tolerance));
                    if (held != null) {
                        return UsedChoice(held);
                    }
                    unwidened = _choices.Find(c => c.Key == key)?.Unwidened;
                }
                bool[] before = Materials.SelectedRegions(zone, Width, Height, ref unwidened);
                bool[] glint = unwidened.GlintDecisive, glints = unwidened.Glints;
                bool[] margin = Materials.BackgroundToSkip(zone, Width, Height);
                RegionChoice same;
                lock (_choices) {
                    // 許容範囲が違っても、選んだ領域が同じなら、升は探し直さない。
                    bool Same(RegionChoice c) => c.Margin == margin && c.BeforeTint.AsSpan().SequenceEqual(before) && c.Glint.AsSpan().SequenceEqual(glint) && c.Glints.AsSpan().SequenceEqual(glints);
                    same = _choices.Find(c => c.Key == key && Same(c));
                    if (same != null) {
                        same.Tolerances.Add(tolerance);
                        same.Unwidened = unwidened;
                        return UsedChoice(same);
                    }
                    same = _choices.Find(Same);
                }
                var made = new RegionChoice { Key = key, Margin = margin, Glints = glints, Unwidened = unwidened };
                made.Tolerances.Add(tolerance);
                if (same != null) {
                    made.BeforeTint = same.BeforeTint;
                    made.Glint = same.Glint;
                    made.Selected = same.Selected;
                    made.Tint = same.Tint;
                    made.Band = same.Band;
                } else {
                    made.BeforeTint = before;
                    made.Glint = glint;
                    made.Selected = (bool[])before.Clone();
                    made.Tint = Materials.TintRegions(made.Selected, glint, null, margin);
                }
                lock (_choices) {
                    _choices.Insert(0, made);
                    if (_choices.Count > MaxChoices) {
                        _choices.RemoveAt(_choices.Count - 1);
                    }
                }
                return made;
            }

            // 控えを、一番新しく使った所へ移して返す(_choices を lock して呼ぶ)。
            private RegionChoice UsedChoice(RegionChoice choice) {
                _choices.Remove(choice);
                _choices.Insert(0, choice);
                return choice;
            }

            public void RetainZones(ICollection<string> liveZoneIds) {
                Materials.RetainZoneBands(liveZoneIds);
                lock (_shrunk) {
                    DropShrunk(held => !liveZoneIds.Contains(held.ZoneId));
                }
            }
        }

        /// <summary>
        /// 新しい選択(T5 の L3)。ゾーンの素材の領域を塗り、縁の混色の画素は素材の側の被覆率にする。
        /// マスクを掛ける前の強度と後段の範囲を返す(<see cref="SelectionResult"/>。旧の選択と同じ形)。
        /// </summary>
        /// <summary>
        /// ゾーンが選ぶ素材の色(素材の地図の地色)。地図は処理(選択キャッシュがあればキャッシュ)が持つものを使い、無ければ作る。
        /// 操作中に元の解像度で選ぶゾーン(fromFull)は、元の解像度の地図から引く: 縮小した画像の地図では、細い部品の色が隣と混ざって素材の色が変わり、
        /// 色の境に近い素材で、縁の塗り方(混色帯モードか)まで確定と食い違う。
        /// </summary>
        private static Color MaterialColorOf(RunContext run, ColorZone zone, bool fromFull)
        {
            if (fromFull) {
                return FullMaterialsOf(run).Materials.GroundColor(zone, run.FullSource.W, run.FullSource.H);
            }
            int w = run.W, h = run.H;
            Color32* original = run.Original;
            var scene = run.Materials ??= run.SelectionCache != null
                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h), run.Ct)
                : new MaterialScene(original, w, h);
            return scene.Materials.GroundColor(zone, w, h);
        }

        /// <summary>
        /// 操作中で、このゾーンを元の解像度で選んで縮めるか。このゾーンを元の解像度で一度でも選んだ(確定か操作中の写しが控えた)ときだけ真。
        /// 一度も選んでいない最初の 1 回は、地図があっても縮小の道で先に出す(元の解像度の境の帯を作り終えるまで、大きな面では
        /// 数秒なにも出ないため。ユーザーの判断「粗くても先に出す」)。確定が届けば置き換わり、次の操作から元の解像度で選ぶ。
        /// 確定の処理が同時に進むと途中で変わるので、ゾーンの処理の初めに 1 度だけ決める。
        /// </summary>
        private static bool SelectsFromFull(RunContext run, ColorZone zone) {
            ProxyFromFull fs = run.FullSource;
            return fs != null && (fs.W != run.W || fs.H != run.H) && fs.Cache.HasZoneSelection(zone.id, fs.W, fs.H);
        }

        // 操作中の処理が使う、元の解像度の地図(処理の終わりに手放す)。
        private static MaterialScene FullMaterialsOf(RunContext run) {
            ProxyFromFull fs = run.FullSource;
            Color32* full = fs.Pixels;
            int fw = fs.W, fh = fs.H;
            return run.FullMaterials ??= fs.Cache.AcquireScene(fw, fh, () => new MaterialScene(full, fw, fh), run.Ct);
        }

        // 境の帯の幅(色の階調)。
        private static double MaterialBandWidth() {
            return MaterialMap.SoftEdgeBandWidth;
        }

        /// <summary>新しい選択が領域の単位で決めたもの(<see cref="DecideMaterialRegions"/>)。画素数の大きさの配列は持たない。</summary>
        private struct MaterialDecision {
            /// <summary>硬く選んだ領域(領域番号で引く)。色移りの升に採った島は外れている。</summary>
            public bool[] Selected;
            /// <summary>スポイト色から離れてよい階調(負 = 絞らない)。</summary>
            public int Narrow;
            /// <summary>境の帯と色移りの升(どちらも無ければ null)。</summary>
            public MaterialMap.SoftEdge Edge;
        }

        /// <summary>
        /// 選択キャッシュの項目に添える、選択を決めた材料: 許容範囲を除いた選択の鍵と、地図の番号と、領域の単位で決めたもの(<see cref="MaterialDecision"/>)。
        /// 決定の後の段(<see cref="RunMaterialSelection"/>)が読むのは、これと原本・除外だけ(原本は選択キャッシュが、除外は取り出しが見る)。
        /// 決定の後の段が許容範囲を読むようにするなら、その値もここへ足す。
        /// </summary>
        private sealed class MaterialDecisionNote : SelectionCache.DecisionNote {
            public string KeyWithoutTolerance;
            /// <summary>領域の番号が指す地図(<see cref="MaterialScene.Id"/>)。縮小した画像の地図と元の解像度の地図では、番号も数もたまたま同じになりうる。</summary>
            public long Map;
            public bool[] Selected;
            public int Narrow;
            public MaterialMap.SoftEdge Edge;

            internal override bool SameAs(SelectionCache.DecisionNote other) => other is MaterialDecisionNote o && Narrow == o.Narrow && SameButNarrow(o);

            /// <summary>スポイト色から離れてよい階調のほかは同じか。</summary>
            internal bool SameButNarrow(SelectionCache.DecisionNote other) {
                return other is MaterialDecisionNote o && SameButRegions(o) && Selected.AsSpan().SequenceEqual(o.Selected) && SameEdge(Edge, o.Edge);
            }

            /// <summary>選んだ領域・境の帯・スポイト色から離れてよい階調のほかは同じか(同じ地図の、許容範囲だけが違う選択)。</summary>
            internal bool SameButRegions(SelectionCache.DecisionNote other) {
                return other is MaterialDecisionNote o && Map == o.Map && KeyWithoutTolerance == o.KeyWithoutTolerance;
            }

            // 境の帯が同じか。帯の表は、同じ帯の間は同じ配列(作り直せば別の配列)なので、参照で比べる。色移りの升だけの帯は表が空。
            private static bool SameEdge(MaterialMap.SoftEdge a, MaterialMap.SoftEdge b) {
                if (a == null || b == null) {
                    return a == b;
                }
                return (a.Table == b.Table || (a.Table.Length == 0 && b.Table.Length == 0)) && a.Width == b.Width && a.Lambda == b.Lambda
                    && a.TintOn.AsSpan().SequenceEqual(b.TintOn) && a.TintR.AsSpan().SequenceEqual(b.TintR)
                    && a.TintG.AsSpan().SequenceEqual(b.TintG) && a.TintB.AsSpan().SequenceEqual(b.TintB) && a.Uncounted.AsSpan().SequenceEqual(b.Uncounted);
            }
        }

        /// <summary>
        /// 新しい選択の、領域の単位の決定: 領域の選択 → 許容 0 の扱い → 色移りの升 → 境の帯。選択(<see cref="RunMaterialSelection"/>)と、
        /// 選択キャッシュから戻したゾーンの再着色の段(<see cref="MaterialBandOf"/>)の両方がここを通る。手順を分けて書くと、強さと帯が食い違う。
        /// 地図・ゾーンの値・原本だけで決まるので、同じ入力なら同じ結果になる。
        /// key(許容範囲を抜いた選択の鍵。null 可)があれば、領域の選び方を地図の控えから引く(<see cref="MaterialScene.ChooseRegions"/>)。
        /// </summary>
        private static MaterialDecision DecideMaterialRegions(MaterialScene scene, ColorZone zone, int w, int h, Color32* original,
            MaterialTrace trace = null, string key = null) {
            if (key != null && trace == null && zone.tolerance > 0f && DebugCaptureHooks.Tint) {
                MaterialScene.RegionChoice choice = scene.ChooseRegions(key, zone);
                // 帯は、選び方が同じ間(許容範囲だけ動かして選ぶ領域が変わらないコマ)は仕上げたものをそのまま使う。
                MaterialScene.FinishedBand band = choice.Band;
                double width = MaterialBandWidth();
                if (band == null || !band.SampleUv.Equals(zone.sampleUV) || !band.SeedUv.Equals(zone.seedUV) || band.Width != width
                    || band.ContactAny != DebugCaptureHooks.SoftEdgeAny || !scene.Materials.StillHeld(band.Edge)) {
                    choice.Band = band = new MaterialScene.FinishedBand {
                        SampleUv = zone.sampleUV, SeedUv = zone.seedUV, Width = width, ContactAny = DebugCaptureHooks.SoftEdgeAny,
                        Edge = MaterialBandBuild(scene, zone, choice.Selected, choice.Tint, choice.Margin, choice.Glints, w, h, original),
                    };
                }
                return new MaterialDecision {
                    Selected = choice.Selected,
                    Narrow = scene.Materials.NarrowLimit(choice.BeforeTint, zone),
                    Edge = band.Edge,
                };
            }
            var glints = new bool[scene.Materials.MaterialOfRegion.Length];
            bool[] selected = scene.Materials.SelectedRegions(zone, w, h, out bool[] glintDecisive, trace, glints);
            int narrow = scene.Materials.NarrowLimit(selected, zone);
            // 広さ 0 は何も塗らない(スポイト色と同じ画素だけを塗ると、グラデの等高線に沿った点々になる)。
            if (zone.tolerance <= 0f) {
                Array.Clear(selected, 0, selected.Length);
            }
            // 境の帯: 選択が、なだらかな接触の上で終わる所は、強さを近くの領域の色への近さの比で連続に決める(選んだ升の画素も対象)。
            // 色移りの升: 升に採った島の仮の選択 E は硬い選択から外れる(selected を書き換える)。
            bool[] margin = scene.Materials.BackgroundToSkip(zone, w, h);
            MaterialMap.Tint tint = DebugCaptureHooks.Tint ? scene.Materials.TintRegions(selected, glintDecisive, trace, margin) : null;
            return new MaterialDecision {
                Selected = selected,
                Narrow = narrow,
                Edge = MaterialBandBuild(scene, zone, selected, tint, margin, glints, w, h, original),
            };
        }

        // 升の無い帯(色移りの升・余白の印だけを載せる入れ物)。
        private static MaterialMap.SoftEdge EmptyBand(bool[] selected) {
            return new MaterialMap.SoftEdge {
                Listed = new bool[selected.Length], Selected = (bool[])selected.Clone(), InBand = new bool[selected.Length],
                Table = new SoftEdgeRegion[0],
                Width = MaterialBandWidth(),
            };
        }

        /// <summary>
        /// 境の帯を作り、クリックした色(スポイト位置・シード位置の画素)が選んだ側と少なくとも五分になる倍率 λ を決める
        /// (<see cref="MaterialMap.SoftEdgeClickLambda"/>。位置が無い経路は λ = 1)。
        /// </summary>
        private static MaterialMap.SoftEdge MaterialBandBuild(MaterialScene scene, ColorZone zone, bool[] selected, MaterialMap.Tint tint, bool[] margin, bool[] glints, int w, int h, Color32* original)
        {
            MaterialMap.SoftEdge edge = scene.Materials.SoftEdgeBand(selected, MaterialBandWidth(), zone.id);
            // 色移りの升: 選んだ素材よりはっきり淡い領域は、選んだ色と白の混色として、画素ごとの割合で塗る。境の帯が無くても、空の帯(升なし)に載せる。
            if (tint != null) {
                edge ??= EmptyBand(selected);
                edge.TintOn = tint.On; edge.TintR = tint.R; edge.TintG = tint.G; edge.TintB = tint.B;
                for (int r = 1; r < tint.On.Length; r++) {
                    if (tint.On[r]) {
                        edge.InBand[r] = true;
                    }
                }
                DebugCaptureHooks.SoftEdgeNote?.Invoke($"[tint] regions {tint.Count} area {tint.Area}");
            }
            // 選んだ素材と同じ色の余白: 布と地続きのことがあり(白い余白に描いた白い布)、画素だけでは見分けられないので、塗る(MaterialStrengthRows)。
            // ただし広いので、基準色や部品ごとの明るさには数えない。ツヤとして足した領域も数えない(数の多い白い柄を足すと、押した地の色が基準から外れる)。
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] && (glints[r] || (margin != null && zone.HasSampleUV && margin[r]))) {
                    edge ??= EmptyBand(selected);
                    edge.Uncounted ??= new bool[selected.Length];
                    edge.Uncounted[r] = true;
                }
            }
            if (edge == null) {
                return edge;
            }
            int* labels = scene.Regions.Labels;
            double lambda = MaterialMap.ClickEvenOdds;
            for (int s = 0; s < 2; s++) {
                UnityEngine.Vector2 uv = s == 0 ? zone.sampleUV : zone.seedUV;
                if (!(uv.x >= 0f)) {
                    continue;
                }
                PreviewCoords.UvToPixel(uv.x, uv.y, w, h, out int x, out int y);
                int i = y * w + x;
                Color32 c = original[i];
                lambda = Math.Max(lambda, scene.Materials.SoftEdgeClickLambda(edge, labels[i], c.r, c.g, c.b));
            }
            edge.Lambda = lambda;
            if (lambda > 1.0) {
                DebugCaptureHooks.SoftEdgeNote?.Invoke($"[soft-edge] click lambda {lambda:G6}");
            }
            return edge;
        }

        // 除外マスクがどう変わっても、保存した選択を使ってよいか。新しい選択の強さが除外を読むのは、シードから先を切る壁(CutBehindExclusion)だけなので、壁の要らないゾーンでは、
        // 除外が変わっても計算し直さない(除外は、統計の後の ApplyMaskContract が掛ける)。選択に除外を読む段を足すときは、ここに条件を足すこと。
        private static SelectionCache.MaskReuseCheck MaterialExclusionCheck(ColorZone zone, int maskW, int maskH, ulong* common, ulong* own) {
            bool wall = CutsBehindExclusion(zone);
            return (oldCommon, oldOwn) => !wall || ExclusionUnchanged(maskW, maskH, oldCommon, oldOwn, common, own);
        }

        // 除外を壁として扱うゾーンか(連続領域のシードがある)。
        private static bool CutsBehindExclusion(ColorZone zone) => zone.useFloodFill && zone.seedUV.x >= 0f;

        private static SelectionResult RunMaterialSelection(RunContext run, ColorZone zone, ZoneBuffers zb, NativeBitMask zoneMaskLayer, bool zMixMode, bool fromFull)
        {
            if (fromFull) {
                return RunMaterialSelectionFromFull(run, zone, zb, zoneMaskLayer, zMixMode);
            }
            int w = run.W, h = run.H, len = run.Len;
            Color32* original = run.Original;
            var selectionCache = run.SelectionCache;
            int maskW = run.MaskW, maskH = run.MaskH;
            ulong* commonMask = run.CommonBits;
            ulong* zoneMask = NativeBitMask.BitsOf(zoneMaskLayer);
            // 選択キャッシュ(旧の選択と同じ使い方): 選択に効く入力(ゾーンの値・全体設定・マスクの寸法)の鍵が同じで、除外が 1 画素も
            // 変わっていなければ、保存した選択を写して地図の取得から全部省く。色だけ変えた手・同じ設定でもう一度、で効く。
            // 鍵は旧の選択の鍵(BuildSelectionKey)に管と新しい選択の印を足したもの。
            string selKey = null, anyToleranceKey = null;
            // 操作中の縮小の写し(RunMaterialSelectionFromFull)が元の解像度の選択を回しているときの、差し込み口。
            var probe = run.SelectionOnly?.Probe;
            // 項目が合えば、保存した選択を取り出して返す(下で 2 回試す: 鍵が同じとき・決めた領域が同じとき)。
            System.Func<SelectionResult?> tryKept = null;
            if (selectionCache != null)
            {
                var match = run.SelectionOnly != null ? run.SelectionOnly.Match : SelectionMatch.Paint;
                float edgeFeather = run.EdgeFeather, relaxedSatMin = run.RelaxedSatMin;
                int antiAliasCleanup = run.AntiAliasCleanup, holeFillPasses = run.HoleFillPasses, holeFillMinNeighbors = run.HoleFillMinNeighbors;
                selKey = BuildSelectionKey(zone, edgeFeather, antiAliasCleanup, holeFillPasses, holeFillMinNeighbors,
                    relaxedSatMin, maskW, maskH, zMixMode, match, material: true);
                anyToleranceKey = BuildSelectionKey(zone, edgeFeather, antiAliasCleanup, holeFillPasses, holeFillMinNeighbors,
                    relaxedSatMin, maskW, maskH, zMixMode, match, material: true, anyTolerance: true);
                SelectionCache.MaskReuseCheck exclusionUnchanged = MaterialExclusionCheck(zone, maskW, maskH, commonMask, zoneMask);
                // 縮小後の強さを写し側が控えていれば、ここで止まる(元の解像度の取り出し・縮小をしない)。
                if (probe != null) {
                    run.Materials ??= selectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h), run.Ct);
                    if (probe.TryServe(run.Materials, selKey)) {
                        return new SelectionResult { Served = true };
                    }
                }
                tryKept = () => {
                    // 操作中の縮小の写しは、元の解像度の配列へ広げずにそのまま縮める。
                    if (probe != null && probe.Cache != null && MaterialStrengthRows.CanShrink(w, probe.W, null)) {
                        if (!selectionCache.TryRead(zone.id, selKey, w, h, strength => BoxDownsampleStrength(strength, probe.Into, probe.W, probe.H, run.Po),
                                run.CommonMask, zoneMaskLayer, exclusionUnchanged, out _, out long readEntryId)) {
                            return null;
                        }
                        // 選択を決めた材料も、縮小後の強さと一緒に控える。無いと、塗り先の色だけ動かすコマが領域を毎回決め直す。
                        probe.Note ??= selectionCache.DecisionOf(zone.id, readEntryId);
                        probe.KnowBand(run.Materials, probe.Note);
                        return new SelectionResult { Served = true };
                    }
                    float* restored = zb.Strength = s_floatPool.Rent(len);
                    if (selectionCache.TryCopy(zone.id, selKey, w, h, restored, run.CommonMask, zoneMaskLayer, exclusionUnchanged,
                            out var cachedBox, out long cachedEntryId))
                    {
                        zb.Kept = selectionCache.DecisionOf(zone.id, cachedEntryId);
                        return new SelectionResult { Strength = restored, Box = cachedBox, CacheEntryId = cachedEntryId };
                    }
                    s_floatPool.Return(restored);
                    zb.Strength = null;
                    return null;
                };
                SelectionResult? kept = tryKept();
                if (kept.HasValue) {
                    if (probe == null) {
                        selectionCache.SettleZone(zone.id, zb.Kept);
                    }
                    return kept.Value;
                }
            }
            var scene = run.Materials ??= run.SelectionCache != null
                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h), run.Ct)
                : new MaterialScene(original, w, h);
            RegionMap regions = scene.Regions;
            // 追跡(新しい選択の領域ごとの理由)は、デバッグの記録があるときだけ作る。無ければ null で、段は何も記録しない。
            MaterialTrace trace = run.Debug != null ? new MaterialTrace(regions.RegionCount + 1) : null;
            MaterialDecision decision = DecideMaterialRegions(scene, zone, w, h, original, trace, anyToleranceKey);
            if (probe == null && selectionCache != null) {
                scene.KeepNewest(zone.id, null);
            }
            bool[] selected = decision.Selected;
            int narrow = decision.Narrow;
            MaterialMap.SoftEdge edge = decision.Edge;
            Color32 sample = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(zone.sampleColor.r * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(zone.sampleColor.g * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(zone.sampleColor.b * 255f), 0, 255), 255);

            if (trace != null) {
                trace.Finish(selected);
                trace.MarkTintAndBand(edge);
            }
            zb.Band = edge;
            zb.BandKnown = true;
            if (probe != null) {
                probe.Band = edge;
                probe.BandKnown = true;
            }
            // 許容範囲は、ここまで(領域の決定)でしか読まない。決めた物が前の手と同じなら、強さも同じなので、保存した選択を使い回す
            // (許容範囲を少し動かした手の多くがこれに当たる。後の段の控えも、そのまま使える)。追跡を記録する手は、下で強さから作るので計算し直す。
            var note = selKey != null ? new MaterialDecisionNote { KeyWithoutTolerance = anyToleranceKey, Map = scene.Id, Selected = selected, Narrow = narrow, Edge = edge } : null;
            if (note != null && trace == null && probe != null && probe.TryServeDecided(note, run.Ct)) {
                return new SelectionResult { Served = true };
            }
            if (note != null && trace == null && selectionCache.TryRekey(zone.id, selKey, note, w, h, run.Ct)) {
                SelectionResult? kept = tryKept();
                if (kept.HasValue) {
                    return kept.Value;
                }
            }
            MaterialMap map = scene.Materials;
            // 選んでいない余白(背景の面)には、クリックが余白の上でなければ、境の帯・色移りの升を載せない。クリックの場所が無いゾーンは従来どおり。
            bool[] backgroundSkip = zone.HasSampleUV ? map.BackgroundToSkip(zone, w, h) : null;
            int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
            // 帯の強さは (帯・領域・画素の色) だけで決まるので、組((領域, 色))ごとに 1 度だけまとめて求めた控えから引く。同じ帯の間
            // (許容範囲だけ動かして選ぶ領域が変わらない手・色だけ変えた手)は、手をまたいで使い回す。
            using SoftEdgePairMemo pairMemo = edge != null ? map.AcquireSoftPairs(edge, (byte*)original, w, h) : null;
            // 強さは除外を掛ける前のもの(除外を掛けるのは ApplyMaskContract)。シードから先を切る壁(下)だけは、ここで除外を読む。
            var rows = new MaterialStrengthRows(map, regions, edge, pairMemo, original, w, h, selected, backgroundSkip, narrow, sample);
            bool seeded = CutsBehindExclusion(zone);
            int keepX = -1, keepY = -1;     // スポイト位置(つながらない半透明を外す段が残す所)
            if (zone.HasSampleUV) {
                PreviewCoords.UvToPixel(zone.sampleUV.x, zone.sampleUV.y, w, h, out keepX, out keepY);
            }
            // 操作中の縮小の写しは、元の解像度の強さの配列を作らずに、行ごとに求めながら縮める。行をまたぐ段のうち除外の壁(下)が要るときは、配列を作る。
            if (probe != null && probe.Cache != null && note != null && trace == null
                && !(seeded && maskColOf != null && MaskRowsWithBits(maskW, maskH, commonMask, zoneMask) != null)
                && MaterialStrengthRows.CanShrink(w, probe.W, scene.Translucent)) {
                ShrinkStrength(run, scene, rows, note, keepX, keepY, probe);
                return new SelectionResult { Served = true };
            }
            float* strength = zb.Strength = s_floatPool.Rent(len);
            int translucent = 0;
            RowLoop.For(0, h, run.Po, rows.NewMemo, (y, memo) => {
                if (rows.Row(y, 0, w, strength + (long)y * w, null, memo)) {
                    Volatile.Write(ref translucent, 1);
                }
                return memo;
            }, memo => { });

            // 除外は壁: 連続領域のシードがあるとき、除外した画素で切り離された面は塗らない(領域のつながり KeepConnected は除外を見ず、
            // 1 つの領域が線の両側にまたがることもあるので、画素でたどる)。除外が 1 画素も無ければ何もしない。
            if (seeded) {
                PreviewCoords.UvToPixel(zone.seedUV.x, zone.seedUV.y, w, h, out int seedX, out int seedY);
                CutBehindExclusion(strength, original, regions.Clear != null, w, h, seedX, seedY, regions.Labels, selected, narrow >= 0, edge, maskColOf, maskRowBase, maskW, maskH, commonMask, zoneMask, run.Po);
            }

            // 不透明な選択にもスポイト位置にもつながらない半透明は塗らない(別の部位の半透明の重ね)。
            if (translucent != 0) {
                DropDetachedTranslucent(strength, run.Original, w, h, keepX, keepY, run.Ct, keepClear: true);
            }

            int blurRadius = run.EdgeFeather > EdgeFeatherBlurMin ? Mathf.CeilToInt(run.EdgeFeather * GaussianRadiusPerSigma) : 0;
            int margin = run.HoleFillPasses + Mathf.Max(0, run.AntiAliasCleanup) + blurRadius + 2;
            bool has = TryComputeStrengthBBox(strength, w, h, 0f, out int minX, out int minY, out int maxX, out int maxY, run.Ct);
            var box = new SelectionCache.PostBox
            {
                Has = has,
                MinX = has ? Mathf.Max(0, minX - margin) : 0,
                MinY = has ? Mathf.Max(0, minY - margin) : 0,
                MaxX = has ? Mathf.Min(w - 1, maxX + margin) : 0,
                MaxY = has ? Mathf.Min(h - 1, maxY + margin) : 0,
            };
            if (trace != null) {
                FillMaterialTrace(trace, scene, strength, w, h);
                run.Debug.RecordMaterialTrace(zone.id, trace);
            }
            // 計算し直した手でも項目の番号を返す。この手で終わった段の控えが項目に添うので、次に色だけ変えた手から判定を飛ばせる。
            long entryId = selKey != null
                ? selectionCache.StoreFrom(zone.id, selKey, strength, box, run.CommonMask, zoneMaskLayer, maskW, maskH, w, h, run.Ct, note)
                : 0;
            return new SelectionResult { Strength = strength, Box = box, CacheEntryId = entryId };
        }

        /// <summary>
        /// 除外が無ければシードから 4 近傍で届く画素(塗る画素と、除外した画素のうち塗る側になりうる領域のもの = 壁)のうち、壁を通らないと
        /// 届かないものの強さを 0 にする。シードの画素が塗られない・除外されているときは何もしない。
        /// 許容範囲を既定より下げて画素を絞ったとき(narrowed)は、選んだ領域の中の、絞りで塗られない画素も伝う。壁の向こうかどうかは、許容範囲に依らない
        /// (絞りで細くなった布が画素の上では途切れ、壁を通せばつながる段でだけ、布が丸ごと消えるのを防ぐ)。
        /// たどる単位は行の中の連続(ラン)で、作業配列の大きさはランの数に比例する(画素数の大きさの配列は持たない)。
        /// 塗るランと壁のランを 1 つの一覧に並べ、先に塗るランどうしだけをつなぎ(除外を避けたつながり)、続けて壁も通してつなぐ
        /// (除外が無かったときのつながり)。画素を読むのは、数えるときと書き出すときの 2 回だけ。
        /// </summary>
        private static void CutBehindExclusion(float* strength, Color32* px, bool hasClear, int w, int h, int seedX, int seedY, int* labels, bool[] selected, bool narrowed,
            MaterialMap.SoftEdge edge, int[] maskColOf, int[] maskRowBase, int maskW, int maskH, ulong* commonMask, ulong* zoneMask, ParallelOptions po) {
            bool[] maskRows = maskColOf != null ? MaskRowsWithBits(maskW, maskH, commonMask, zoneMask) : null;
            if (maskRows == null || !(strength[seedY * w + seedX] > 0f)
                || IsExcludedAt(maskColOf, maskRowBase, seedX, seedY, commonMask, zoneMask)) {
                return;
            }
            // 透明な所に続く色(RegionMap.Clear)は、見えない回り道になるので通らない。透明な所にシードを置いたときは通る。
            bool skipClear = hasClear && px[seedY * w + seedX].a != 0;
            var runs = new RunForest(h);
            try {
                RowLoop.For(0, h, po, y => {
                    runs.RowFirst[y + 1] = ScanRuns(y, null, null, null, out runs.RowHasWall[y]);
                });
                if (Array.IndexOf(runs.RowHasWall, true) < 0) {
                    return;     // 除外は塗る側の領域に掛かっていない
                }
                runs.Allocate();
                int* start = runs.Start, end = runs.End;
                RunKind* kind = runs.Kind;
                RowLoop.For(0, h, po, y => {
                    int first = runs.RowFirst[y];
                    ScanRuns(y, start + first, end + first, kind + first, out _);
                });

                int seedRun = runs.RunAt(seedY, seedX);
                runs.Connect(false, po.CancellationToken);
                if (!runs.MarkOpenOutside(runs.Find(seedRun))) {
                    return;     // 除外を避けても全部つながっている
                }
                runs.Connect(true, po.CancellationToken);
                bool[] cutRows = runs.MarkCut(runs.Find(seedRun));
                RowLoop.For(0, h, po, y => {
                    if (!cutRows[y]) {
                        return;
                    }
                    float* row = strength + (long)y * w;
                    for (int k = runs.RowFirst[y]; k < runs.RowFirst[y + 1]; k++) {
                        if (kind[k] == RunKind.Cut) {
                            for (int x = start[k]; x < end[k]; x++) {
                                row[x] = 0f;
                            }
                        }
                    }
                });
            } finally {
                runs.Release();
            }

            // 除外が無かったとしたら塗る側になりうる領域か(除外した画素を通れるか)。
            bool Passable(int label) => selected[label] || (edge != null && label > 0
                && (edge.Listed[label] || (edge.TintOn != null && edge.TintOn[label])));

            // 行 y のランを数える(start が null でなければ書き出す)。
            int ScanRuns(int y, int* start, int* end, RunKind* kind, out bool hasWall) {
                const long BothOne = 0x3F8000003F800000L;   // 1f が 2 つ並んだビット
                int count = 0, width = w;
                float* row = strength + (long)y * width;
                hasWall = false;
                if (!skipClear && !narrowed && !maskRows[maskRowBase[y] / maskW]) {
                    // 除外の無い行(ほとんどの行): 塗る画素の連続だけ。同じ値の並び(0 か 1)は 2 画素ずつ読む。
                    int x = 0;
                    while (true) {
                        while (x + 1 < width && *(long*)(row + x) == 0L) {
                            x += 2;
                        }
                        while (x < width && !(row[x] > 0f)) {
                            x++;
                        }
                        if (x >= width) {
                            return count;
                        }
                        int from = x;
                        while (x < width && row[x] > 0f) {
                            x++;
                            while (x + 1 < width && *(long*)(row + x) == BothOne) {
                                x += 2;
                            }
                        }
                        if (start != null) {
                            start[count] = from;
                            end[count] = x;
                            kind[count] = RunKind.Open;
                        }
                        count++;
                    }
                }
                int* rowLabels = labels + (long)y * width;
                int[] colOf = maskColOf, rowBase = maskRowBase;
                ulong* common = commonMask, own = zoneMask;
                RunKind current = RunKind.None;
                int runFrom = 0;
                for (int x = 0; x <= width; x++) {
                    RunKind here = RunKind.None;
                    if (x < width) {
                        if (IsExcludedAt(colOf, rowBase, x, y, common, own)) {
                            here = Passable(rowLabels[x]) ? RunKind.Wall : RunKind.None;
                        } else {
                            here = (row[x] > 0f || (narrowed && selected[rowLabels[x]])) && !(skipClear && px[(long)y * width + x].a == 0) ? RunKind.Open : RunKind.None;
                        }
                    }
                    if (here == current) {
                        continue;
                    }
                    if (current != RunKind.None) {
                        if (start != null) {
                            start[count] = runFrom;
                            end[count] = x;
                            kind[count] = current;
                        }
                        count++;
                    }
                    hasWall |= here == RunKind.Wall;
                    current = here;
                    runFrom = x;
                }
                return count;
            }
        }

        /// <summary>ランの種類。Outside = 塗るランのうち、除外を避けるとシードに届かないもの。Cut = そのうち、除外が無ければ届いたもの。</summary>
        private enum RunKind : byte { None, Open, Wall, Outside, Cut }

        /// <summary>
        /// 行ごとのランと、そのつながり(素集合)。<see cref="RowFirst"/> に行ごとの本数を、<see cref="RowHasWall"/> に壁の有無を書いてから
        /// <see cref="Allocate"/> で作業配列を借り、ランを書いてから <see cref="Connect"/> する。借りた配列は <see cref="Release"/> で返す。
        /// </summary>
        private sealed class RunForest {
            public readonly int[] RowFirst;     // 行の先頭のランの番号(長さ 行数 + 1)
            public readonly bool[] RowHasWall;
            public int* Start, End;             // ランの左端と右端の次
            public RunKind* Kind;
            private int* _parent;

            public RunForest(int rows) {
                RowFirst = new int[rows + 1];
                RowHasWall = new bool[rows];
            }

            private int Count => RowFirst[RowFirst.Length - 1];

            public void Allocate() {
                for (int y = 1; y < RowFirst.Length; y++) {
                    RowFirst[y] += RowFirst[y - 1];
                }
                int n = Math.Max(1, Count);
                Start = s_intPool.Rent(n);
                End = s_intPool.Rent(n);
                Kind = (RunKind*)s_bytePool.Rent(n);
                _parent = s_intPool.Rent(n);
                for (int k = 0; k < n; k++) {
                    _parent[k] = k;
                }
            }

            /// <summary>
            /// 隣り合うランをつなぐ。throughWalls が偽なら塗るランどうしだけ、真なら片方でも壁の組だけ(偽の後に続けて呼ぶと、壁も通したつながりになる)。
            /// </summary>
            public void Connect(bool throughWalls, CancellationToken ct) {
                for (int y = 0; y < RowHasWall.Length; y++) {
                    ct.ThrowIfCancellationRequested();
                    int k = RowFirst[y], kEnd = RowFirst[y + 1];
                    if (throughWalls && RowHasWall[y]) {
                        // 同じ行で端が接するランは、必ず種類が違う(塗るランと壁)。
                        for (int j = k + 1; j < kEnd; j++) {
                            if (End[j - 1] == Start[j]) {
                                Join(j - 1, j);
                            }
                        }
                    }
                    if (y == 0 || (throughWalls && !RowHasWall[y] && !RowHasWall[y - 1])) {
                        continue;
                    }
                    int up = RowFirst[y - 1], upEnd = k;
                    while (up < upEnd && k < kEnd) {
                        if (Start[up] < End[k] && Start[k] < End[up] && (Kind[up] == RunKind.Wall || Kind[k] == RunKind.Wall) == throughWalls) {
                            Join(up, k);
                        }
                        if (End[up] < End[k]) {
                            up++;
                        } else {
                            k++;
                        }
                    }
                }
            }

            /// <summary>塗るランのうち、根が seedRoot でないものに Outside の印を付ける。1 つも無ければ偽。</summary>
            public bool MarkOpenOutside(int seedRoot) {
                bool any = false;
                for (int k = 0; k < Count; k++) {
                    if (Kind[k] == RunKind.Open && Find(k) != seedRoot) {
                        Kind[k] = RunKind.Outside;
                        any = true;
                    }
                }
                return any;
            }

            /// <summary>Outside のランのうち、根が seedRoot になったものに Cut の印を付け、それがある行を返す。</summary>
            public bool[] MarkCut(int seedRoot) {
                var rows = new bool[RowHasWall.Length];
                for (int y = 0; y < rows.Length; y++) {
                    for (int k = RowFirst[y]; k < RowFirst[y + 1]; k++) {
                        if (Kind[k] == RunKind.Outside && Find(k) == seedRoot) {
                            Kind[k] = RunKind.Cut;
                            rows[y] = true;
                        }
                    }
                }
                return rows;
            }

            private void Join(int a, int b) {
                a = Find(a);
                b = Find(b);
                if (a != b) {
                    _parent[b] = a;
                }
            }

            public int Find(int k) {
                while (_parent[k] != k) {
                    _parent[k] = _parent[_parent[k]];
                    k = _parent[k];
                }
                return k;
            }

            public int RunAt(int y, int x) {
                int k = RowFirst[y];
                while (End[k] <= x) {
                    k++;
                }
                return k;
            }

            public void Release() {
                if (Start != null) {
                    s_intPool.Return(Start);
                }
                if (End != null) {
                    s_intPool.Return(End);
                }
                if (Kind != null) {
                    s_bytePool.Return((byte*)Kind);
                }
                if (_parent != null) {
                    s_intPool.Return(_parent);
                }
                Start = End = _parent = null;
                Kind = null;
            }
        }

        /// <summary>
        /// 操作中(縮小した画像)の処理で使う、元の解像度の入力。縮小した画像で領域・素材の地図を作り直すと、選択が確定(元の解像度)と
        /// 食い違う(細い境が縮小でつぶれて連結が変わる・領域の定数は画素の絶対値)ので、選択は元の解像度で決めて、縮小の画素へ平均で写す。
        /// 持ち主は呼び出し側(処理が返るまで保つ)。Cache は元の解像度の選択キャッシュ(確定の処理と同じものなら領域・素材の地図を使い回す)。
        /// </summary>
        internal sealed class ProxyFromFull
        {
            public Color32* Pixels;
            public int W, H;
            public RecolorSettings Settings;
            public MaskSnapshot Masks;
            public SelectionCache Cache;
        }

        /// <summary>
        /// 操作中の処理を、元の解像度の選択で行えるなら <see cref="ProxyFromFull"/> を作る(行えなければ null = 縮小した画像で選ぶ今の道)。
        /// 行える条件: 新しい選択が有効で、元の解像度の領域・素材の地図を <paramref name="cache"/> が既に持っている
        /// (確定の処理か自動調整の受け渡しが作ったもの)。地図が無い最初の 1 回は縮小の道で出し、操作を止めない(元の解像度の地図を
        /// 作ると 4K で 0.4〜1.1 秒かかる)。地図ができた次の回から切り替わる。地図があっても、元の解像度で一度も選んでいないゾーンは
        /// そのゾーンだけ縮小の道で選ぶ(<see cref="RunMaterialSelection"/>。境の帯を作る間、操作を止めない)。作った物が指す画素・マスクの持ち主は呼び出し側で、
        /// 操作中の処理が返るまで保つこと(ここでは参照を足さない)。
        /// </summary>
        internal static ProxyFromFull TryCreateProxyFromFull(Color32* pixels, int w, int h, in RecolorSettings settings,
            MaskSnapshot masks, SelectionCache cache)
        {
            if (!DebugCaptureHooks.UseMaterialSelection || pixels == null || cache == null || !cache.HasScene(w, h)) {
                return null;
            }
            return new ProxyFromFull { Pixels = pixels, W = w, H = h, Settings = settings, Masks = masks, Cache = cache };
        }

        /// <summary>
        /// 元の解像度で選択を決め(<see cref="SimulateSelection"/>。確定の処理と同じ道・同じ強度)、縮小した画素の強さにする
        /// (<see cref="BoxDownsampleStrength"/>)。縮小した画像の領域の地図は選択に使わない。
        /// 境の帯は元の解像度の地図から引く(<see cref="MaterialBandOf"/>)。帯を捨てると、帯の升の画素の混ぜ直しと統計の数え方が確定と変わり、
        /// 選んでいない淡い所まで塗り先の色で塗られたり、無彩の面の明るさが変わったりする。
        ///
        /// 縮小後の強さは、縮小用の選択キャッシュ(<see cref="RunContext.SelectionCache"/>)の項目に控える(<see cref="FullSelectionProbe"/>)。
        /// 同じ項目の間(色だけ変えたコマ・許容範囲を動かしても決めた領域が変わらないコマ)は、元の解像度の画素を読まず、返す項目の番号
        /// (<see cref="SelectionResult.CacheEntryId"/>)も同じなので、段の控え(<see cref="StageMemo"/>)も縮小の道と同じに効く。
        /// 縮小用の選択キャッシュが無いときは控えず、番号は 0。
        /// 控える強さは、除外を掛ける前・含める前のもの。どちらのマスクも、縮小の画素の再着色が、確定と同じ順(統計の後)で掛ける。
        /// </summary>
        private static SelectionResult RunMaterialSelectionFromFull(RunContext run, ColorZone zone, ZoneBuffers zb,
            NativeBitMask zoneMaskLayer, bool zMixMode) {
            var fs = run.FullSource;
            int w = run.W, h = run.H;
            float* strength = zb.Strength = s_floatPool.Rent(run.Len);
            int maskW = run.MaskW, maskH = run.MaskH;
            ulong* commonMask = run.CommonBits;
            ulong* zoneMask = NativeBitMask.BitsOf(zoneMaskLayer);
            var cache = run.SelectionCache;
            bool keep = cache != null && cache.KeepsWholeSelection && !string.IsNullOrEmpty(zone.id);
            var probe = new FullSelectionProbe {
                Into = strength,
                W = w,
                H = h,
                Cache = keep ? cache : null,
                ZoneId = zone.id,
                KeyTail = BuildSelectionKey(zone, run.EdgeFeather, run.AntiAliasCleanup, run.HoleFillPasses, run.HoleFillMinNeighbors,
                    run.RelaxedSatMin, maskW, maskH, zMixMode, SelectionMatch.Paint, material: true, anyTolerance: true),
                CommonMask = run.CommonMask,
                ZoneMask = zoneMaskLayer,
                ExclusionUnchanged = MaterialExclusionCheck(zone, maskW, maskH, commonMask, zoneMask),
            };
            SimulateSelectionCore(fs.Pixels, fs.W, fs.H, zone, in fs.Settings, fs.Masks, null, null, run.Ct, fs.Cache, SelectionMatch.Paint, probe);
            zb.BandFromFull = true;   // 境の帯は、要る段が元の解像度の地図から引く(MaterialBandOf)
            if (probe.BandKnown) {
                zb.Band = probe.Band;   // このコマで選び直したなら、選択が決めた帯をそのまま使う
                zb.BandKnown = true;
            }
            if (probe.Served) {
                return new SelectionResult { Strength = strength, Box = probe.Box, CacheEntryId = probe.EntryId };
            }
            int blurRadius = run.EdgeFeather > EdgeFeatherBlurMin ? Mathf.CeilToInt(run.EdgeFeather * GaussianRadiusPerSigma) : 0;
            int margin = run.HoleFillPasses + Mathf.Max(0, run.AntiAliasCleanup) + blurRadius + 2;
            bool has = TryComputeStrengthBBox(strength, w, h, 0f, out int minX, out int minY, out int maxX, out int maxY, run.Ct);
            var box = new SelectionCache.PostBox {
                Has = has,
                MinX = has ? Mathf.Max(0, minX - margin) : 0,
                MinY = has ? Mathf.Max(0, minY - margin) : 0,
                MaxX = has ? Mathf.Min(w - 1, maxX + margin) : 0,
                MaxY = has ? Mathf.Min(h - 1, maxY + margin) : 0,
            };
            long entryId = keep
                ? cache.StoreFrom(zone.id, probe.Key, strength, box, run.CommonMask, zoneMaskLayer, maskW, maskH, w, h, run.Ct, probe.Note)
                : 0;
            return new SelectionResult { Strength = strength, Box = box, CacheEntryId = entryId };
        }

        /// <summary>
        /// 追跡に、領域の表示用の情報(面積・代表色・素材・選択段の強さの平均)と、画素ごとの理由の画像を書き足す。記録があるときだけ呼ぶ(画素数に比例する)。
        /// </summary>
        private static void FillMaterialTrace(MaterialTrace trace, MaterialScene scene, float* strength, int w, int h) {
            RegionMap regions = scene.Regions;
            int n = regions.RegionCount;
            int* labels = regions.Labels;
            RegionInfo* table = regions.Regions;
            trace.Width = w;
            trace.Height = h;
            trace.Area = new int[n + 1];
            trace.Rgb = new byte[(n + 1) * 3];
            trace.Material = new int[n + 1];
            trace.SubMaterial = new int[n + 1];
            trace.Merges = scene.Materials.MergeRecords;
            trace.MeanStrength = new float[n + 1];
            var sum = new double[n + 1];
            var count = new long[n + 1];
            int len = w * h;
            byte* pixelReason = s_bytePool.Rent(len);
            try {
                for (int i = 0; i < len; i++) {
                    int r = labels[i];
                    if (r <= 0 || r > n) {
                        pixelReason[i] = 0;
                        continue;
                    }
                    sum[r] += strength[i];
                    count[r]++;
                    pixelReason[i] = (byte)(trace.Reason[r] | ((trace.Flags[r] & MaterialTrace.FlagFinal) != 0 ? MaterialTrace.PixelFinalBit : 0));
                }
                trace.PixelReason = ToManaged(pixelReason, len);
            } finally {
                s_bytePool.Return(pixelReason);
            }
            for (int r = 1; r <= n; r++) {
                trace.Area[r] = table[r].Area;
                trace.Rgb[r * 3] = (byte)Mathf.Clamp(Mathf.RoundToInt(table[r].R), 0, 255);
                trace.Rgb[r * 3 + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(table[r].G), 0, 255);
                trace.Rgb[r * 3 + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(table[r].B), 0, 255);
                trace.Material[r] = scene.Materials.MaterialOfRegion[r];
                trace.SubMaterial[r] = scene.Materials.SubOfRegion[r];
                trace.MeanStrength[r] = count[r] > 0 ? (float)(sum[r] / count[r]) : 0f;
            }
        }

        /// <summary>
        /// 小さな塊(MixThin。細い線・文字の縁で、混色とも領域とも決められなかった画素)のうち、色が割り当てた領域の色の箱から離れた画素の判定。
        /// 領域の地図から画素ごとに求める(別の配列は持たない。持ち主は <see cref="MaterialScene"/>)。
        /// </summary>
        internal readonly struct ThinLeftover
        {
            private readonly int* _labels;
            private readonly byte* _mix;
            private readonly RegionInfo* _table;
            private readonly Color32* _px;
            private readonly int _margin;

            public ThinLeftover(RegionMap regions, Color32* px, int margin)
            {
                _labels = regions.Labels; _mix = regions.Mix; _table = regions.Regions; _px = px; _margin = margin;
            }

            public bool Active => _mix != null;

            /// <summary>
            /// 画素 i の色が、素材色 f と、入っていた領域の平均色を結ぶ線分の上(各成分の差の最大が
            /// <see cref="RegionMap.MixtureResidualMax"/> 以内 = 領域の地図が混色と認めるのと同じ許し)にあるか。
            /// 選ばれていない領域に入った画素が「素材とその領域の混色」と言えるかの確かめ(別のもの(白い筋)との混色は線分から外れる)。
            /// </summary>
            public bool OnMixtureSegment(int i, float fr, float fg, float fb)
            {
                int l = _labels[i];
                return l > 0 && RegionMap.OnMixtureSegment(_px[i], fr, fg, fb, _table[l].R, _table[l].G, _table[l].B, out _, out _);
            }

            public bool Is(int i)
            {
                return _mix != null && _mix[i] == RegionMap.MixThin && !InRegionBox(_table, _labels[i], _px[i], _margin);
            }
        }

        // 箱の余白は、被覆率が「素材そのもの」(MixAlphaPure = 0.9)とみなせる範囲 = 素材から 1 − 0.9 の割合(各成分で 255 × 0.1 = 26)。
        private static readonly int ThinLeftoverMargin = (int)Math.Ceiling((1f - MixAlphaPure) * 255f);

        internal static ThinLeftover ThinLeftoverOf(MaterialScene scene, Color32* px)
        {
            return new ThinLeftover(scene.Regions, px, ThinLeftoverMargin);
        }

        // 画素の色が、領域の内側の色の箱(各成分の最小〜最大)を StepMax だけ広げた中にあるか。
        private static bool InRegionBox(RegionInfo* table, int label, Color32 c, int m)
        {
            if (label <= 0) return true;
            int lo = table[label].BoxMin, hi = table[label].BoxMax;
            return c.r >= (lo & 255) - m && c.r <= (hi & 255) + m
                && c.g >= ((lo >> 8) & 255) - m && c.g <= ((hi >> 8) & 255) + m
                && c.b >= ((lo >> 16) & 255) - m && c.b <= ((hi >> 16) & 255) + m;
        }

        /// <summary>
        /// 自動調整の新しい形(T5 の P2 の先取り): クリックの素材を決め、スポイト色をその素材の地色にする。
        /// AI 提案(無ければ null)は、クリックが端の色や縁に当たったときに素材を選び直す投票に使う。
        /// </summary>
        internal static void TuneZoneByMaterial(Color32* pixels, int w, int h, ColorZone zone, bool* evidence, int evidenceW, int evidenceH,
            SelectionCache selections = null)
        {
            using var scene = selections != null
                ? selections.AcquireScene(w, h, () => new MaterialScene(pixels, w, h))
                : new MaterialScene(pixels, w, h);
            scene.Materials.TuneZone(zone, w, h, evidence, evidenceW, evidenceH, pixels);
        }
    }
}
