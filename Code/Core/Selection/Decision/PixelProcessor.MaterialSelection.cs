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

            public MaterialScene(Color32* pixels, int w, int h) : this(pixels, w, h, null) { }

            // whole = 台紙を分けていない地図(null なら、これがその地図)。
            private MaterialScene(Color32* pixels, int w, int h, MaterialScene whole)
            {
                Width = w;
                Height = h;
                _isApart = whole != null;
                RegionMapSettings settings = RegionMapSettings.Default;
                settings.ApartSheet = _isApart;
                Regions = RegionMap.Build(pixels, w, h, settings);
                Materials = MaterialMap.Build(Regions, Regions.Background);
                Translucent = whole != null ? whole.Translucent : TranslucentRows.Find(pixels, Regions.Labels, w, h);
            }

            // 台紙を分けた地図(要るゾーンが来たときに 1 度だけ作る)と、どちらの地図を使うかの控え(ゾーンの選び方の鍵ごと。新しく使った順)。
            private readonly bool _isApart;
            private readonly object _apartGate = new object();
            private MaterialScene _apart;
            private bool _cannotApart;      // 分けようとしたら台紙が無くなった(作り直さない)
            private bool _handedApart;      // 分けた地図を、一度でも渡したか(使っている処理があるかもしれないので、もう手放さない)
            private readonly List<(string key, bool apart)> _uses = new List<(string, bool)>();

            /// <summary>
            /// ゾーンが使う地図。この地図で選ぶ領域に台紙(<see cref="RegionMap.Sheet"/>)が入り、押した所が台紙でないなら、台紙を分けて作った地図。ほかのゾーンは、この地図のまま。
            /// 分けた地図は、この地図が持つ(一緒に手放す)。許容範囲には依らない(つまみの途中で地図が替わると、塗る所が飛ぶ)。pixels は、この地図を作った画素。
            /// ct = 呼び出し側の処理の取り消し。
            /// 布の場所 cloth から背景が分かるときは、分けない。背景は、この地図の答えから引く(<see cref="GroundOf"/>)。
            /// </summary>
            internal MaterialScene For(ColorZone zone, Color32* pixels, in ClothArea cloth, CancellationToken ct) {
                if (Regions.Sheet == null || _isApart || GroundOutside(pixels, cloth, ct) != null) {
                    return this;
                }
                string key = ZoneKey(zone);
                lock (_apartGate) {
                    int at = _uses.FindIndex(use => use.key == key);
                    bool apart;
                    if (at >= 0) {
                        apart = _uses[at].apart;
                        _uses.RemoveAt(at);
                    } else {
                        apart = !_cannotApart && Materials.PaintsSheet(Prepare(key, zone));
                        if (apart && _apart == null) {
                            // 原本が替わった後まで走っていた古い処理は、ここで止める(新しい原本の地図に、古い画素から作った物を残さない。取り消しは、選択キャッシュの Clear より先に来る)。
                            ct.ThrowIfCancellationRequested();
                            var made = new MaterialScene(pixels, Width, Height, this);
                            if (made.Regions.Sheet != null) {
                                _apart = made;
                            } else {
                                made.Dispose();
                                _cannotApart = true;
                            }
                        }
                        apart = apart && _apart != null && _apart.Materials.LeavesSheet(_apart.Prepare(key, zone), zone, Width, Height);
                        _handedApart |= apart;
                        // 作ってみたが使わない絵(背景も肌の地の色で塗ってある肌など)では、持ち続けない(4096 の画像で 100MB を超える)。
                        if (_apart != null && !_handedApart) {
                            _apart.Dispose();
                            _apart = null;
                        }
                    }
                    _uses.Insert(0, (key, apart));
                    if (_uses.Count > MaxChoices) {
                        _uses.RemoveAt(_uses.Count - 1);
                    }
                    return apart ? _apart : this;
                }
            }

            // 島の外の背景の控え(布の場所ごとに 1 つ。背景が無い画像では ground が null)。布の場所が替わるのはメッシュを見つけ直したときだけなので、地図と一緒に手放すまで持つ。
            private readonly List<(ulong cloth, BareGround ground)> _grounds = new List<(ulong, BareGround)>();

            /// <summary>島の外の背景(<see cref="BareGround.Find"/>)。布の場所が分からないか、背景が無ければ null。pixels は、この地図を作った画素。</summary>
            internal BareGround GroundOutside(Color32* pixels, in ClothArea cloth, CancellationToken ct) {
                if (!cloth.IsKnown || _isApart) {
                    return null;
                }
                ulong key = cloth.Key;
                lock (_grounds) {
                    int at = _grounds.FindIndex(held => held.cloth == key);
                    if (at < 0) {
                        at = _grounds.Count;
                        _grounds.Add((key, BareGround.Find(pixels, Regions, cloth, ct)));
                    }
                    return _grounds[at].ground;
                }
            }

            /// <summary>島の外の背景が分かっていて、ゾーンが押した所が、背景そのものではないか。</summary>
            internal bool LeavesGround(ColorZone zone, Color32* pixels, in ClothArea cloth, CancellationToken ct) {
                BareGround ground = GroundOutside(pixels, cloth, ct);
                int pressed = PressedPixel(zone);
                return ground != null && !(pressed >= 0 && ground.Has(pressed));
            }

            /// <summary>領域 selected を選んだゾーンが、塗らずに残す背景。選んだ所に背景が無いか(<see cref="BareGround.IsIn"/>)、背景そのものを押したゾーンでは null(背景ごと塗る)。</summary>
            internal BareGround GroundOf(ColorZone zone, bool[] selected, Color32* pixels, in ClothArea cloth, CancellationToken ct) {
                BareGround ground = LeavesGround(zone, pixels, cloth, ct) ? GroundOutside(pixels, cloth, ct) : null;
                return ground != null && ground.IsIn(selected) ? ground : null;
            }

            /// <summary>ゾーンのスポイトの位置の画素(無ければ -1)。</summary>
            internal int PressedPixel(ColorZone zone) {
                if (!zone.HasSampleUV) {
                    return -1;
                }
                PreviewCoords.UvToPixel(zone.sampleUV.x, zone.sampleUV.y, Width, Height, out int x, out int y);
                return y * Width + x;
            }

            // ゾーンの、この地図での選び方を決める物の全部(許容範囲を除く)。
            private static string ZoneKey(ColorZone zone) => BuildSelectionKey(zone, 0f, 0, 0, 0, 0f, 0, 0, false, material: true, anyTolerance: true);

            // 地図を決めるために先に求めた、つまみで広げる前の選び方。すぐ後の選択(ChooseRegions)が使い回す(_choices を lock して触る)。
            private string _preparedKey;
            private MaterialMap.Unwidened _prepared;

            private MaterialMap.Unwidened Prepare(string key, ColorZone zone) {
                MaterialMap.Unwidened chosen = Materials.SelectAtStandard(zone, Width, Height);
                lock (_choices) {
                    _preparedKey = key;
                    _prepared = chosen;
                }
                return chosen;
            }

            public void AddRef() => Interlocked.Increment(ref _refs);

            public void Dispose()
            {
                if (Interlocked.Decrement(ref _refs) == 0) {
                    _sampled?.Release();
                    _sampled = null;
                    lock (_shrunk) {
                        DropShrunk(held => true);
                    }
                    _apart?.Dispose();
                    foreach ((_, BareGround ground) in _grounds) {
                        ground?.Release();
                    }
                    Regions.Dispose();
                }
            }

            // 操作中の縮小の画素への、領域の番号の写し(寸法が替わるまで使い回す)。
            private readonly object _sampledGate = new object();
            private SampledRegions _sampled;

            /// <summary>領域の番号と種類を縮小の画素(w × h)へ写したものを借りる(使い終わったら Release)。</summary>
            internal SampledRegions AcquireSampled(int w, int h) {
                lock (_sampledGate) {
                    if (_sampled == null || !_sampled.IsOf(w, h)) {
                        _sampled?.Release();
                        _sampled = null;
                        _sampled = new SampledRegions(Regions, Width, Height, w, h);
                    }
                    return _sampled.AddRef();
                }
            }

            // 操作中の縮小後の強さの控え(新しい順)と、その数の上限(1 つ約 1MB)。許容範囲を既定より下げると、部分が 1 つ外れるごとに選ぶ領域が替わる。
            // ウィンドウのつまみの既定より下は 21 画素分なので、1 つのゾーンで行き来しても、その全部を作り直さずに済む数にする。
            private const int MaxShrunk = 24;
            private readonly List<ShrunkStrength> _shrunk = new List<ShrunkStrength>();

            /// <summary>
            /// ゾーンの縮小後の強さの控えを一覧から外して渡す。note と同じ材料の控えがあればそれを(same が真)、
            /// 無くて上限まで持っていれば書き直してよい一番古いものを渡す(どちらも無ければ null)。使い終わったら <see cref="PutShrunk"/> で戻すか Release する。
            /// source = same が偽のとき、選んだ領域・色移りの升のほかは note と同じ材料の一番新しい控え(無ければ null)。これも一覧から外して渡すので、
            /// 読み終えたら先に <see cref="PutShrunk"/> で戻す。
            /// </summary>
            internal ShrunkStrength TakeShrunk(string zoneId, int w, int h, SelectionCache.DecisionNote note, SelectionCache.MaskReuseCheck exclusionUnchanged,
                out bool same, out ShrunkStrength source) {
                source = null;
                lock (_shrunk) {
                    bool Fits(ShrunkStrength held) => held.ZoneId == zoneId && held.W == w && held.H == h;
                    int k = _shrunk.FindIndex(held => Fits(held) && held.Same(note, exclusionUnchanged));
                    same = k >= 0;
                    if (k < 0) {
                        int from = _shrunk.FindIndex(held => Fits(held) && held.SameButRegions(note, exclusionUnchanged));
                        if (from >= 0) {
                            source = _shrunk[from];
                            _shrunk.RemoveAt(from);
                        }
                        if (_shrunk.FindAll(Fits).Count + (from >= 0 ? 1 : 0) >= MaxShrunk) {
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

            /// <summary>選択キャッシュから取り出した選択を決めた材料 decision の、領域ごとの印(null = 印は無い)。この地図(と、台紙を分けた地図)のものだけ true。</summary>
            internal bool PaintOf(SelectionCache.DecisionNote decision, out MaterialMap.RegionPaint paint) {
                if (decision is MaterialDecisionNote made && (made.Map == Id || made.Map == Volatile.Read(ref _apart)?.Id)) {
                    paint = made.Paint;
                    return true;
                }
                paint = null;
                return false;
            }

            /// <summary>動かしている間だけ持つ縮小後の強さの控えを、ゾーンの一番新しい 1 つだけにする(離した後の確定から呼ぶ)。</summary>
            public void KeepNewest(string zoneId) {
                Volatile.Read(ref _apart)?.KeepNewest(zoneId);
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
            // 1 つを共有し、違う選び方も、広げる前までの表(Unwidened)は共有する。地図と一緒に手放す。数は、つまみの既定より下の全部が収まるように、縮小後の強さの控えと同じにする。
            private const int MaxChoices = 24;
            private readonly List<RegionChoice> _choices = new List<RegionChoice>();

            /// <summary>
            /// 許容範囲より後の段へ渡す、領域の選び方: 領域の選択 → 色移りの升 → 領域ごとの印。作った後は、どの表も書き換えないので、コマの間で共有できる。
            /// </summary>
            internal sealed class RegionChoice {
                internal string Key;            // 許容範囲のほかに選び方を決める物の全部
                internal readonly List<float> Tolerances = new List<float>();   // この選び方になる許容範囲(分かった分だけ)
                internal MaterialMap.Unwidened Unwidened;
                internal bool[] Glints;         // ツヤとして足した領域
                internal bool[] Glint;          // ツヤの足し方が決め手で足した領域(升の材料)
                /// <summary>色移りの升に採る前の選択(同じ選び方かの見分けに使う)と、採った後の選択。</summary>
                public bool[] BeforeTint, Selected;
                /// <summary>余白として扱う領域の印(<see cref="MaterialMap.BackgroundToSkip"/>)。</summary>
                public bool[] Margin;
                /// <summary>ゾーンにスポイトの位置があるか(余白を統計から外すかが変わる)。</summary>
                internal bool HasSampleUv;
                /// <summary>押した領域(<see cref="MaterialMap.PressedRegion"/>。升の割合が変わる)。</summary>
                internal int Pressed;
                /// <summary>塗らずに残す島の外の背景(<see cref="GroundOf"/>。無ければ null)。升の探し方が変わる。</summary>
                internal BareGround Ground;
                /// <summary>領域ごとの印(色移りの升・統計に数えない領域。1 つも無ければ null)。</summary>
                public MaterialMap.RegionPaint Paint;
            }

            /// <summary>
            /// ゾーン zone の領域の選び方。key は、許容範囲のほかにこれを決める物の全部(許容範囲を抜いた選択の鍵)。許容範囲が違っても
            /// 選ぶ領域が同じなら、同じ控えを使う。標準の許容範囲より下げると、部分ごとに、平均の色がスポイト色から遠い順に外す(NarrowByParts)。
            /// 許容範囲が 0 のとき(何も塗らない)は呼ばない。groundOf は <see cref="MaterialMap.SelectedRegions(ColorZone,int,int,ref MaterialMap.Unwidened,MaterialTrace,Func{bool[],BareGround})"/> と同じ(key に布の場所が入っているので、同じ key では同じ答え)。
            /// </summary>
            internal RegionChoice ChooseRegions(string key, ColorZone zone, Func<bool[], BareGround> groundOf = null) {
                float tolerance = zone.tolerance;
                MaterialMap.Unwidened unwidened;
                lock (_choices) {
                    RegionChoice held = _choices.Find(c => c.Key == key && c.Tolerances.Contains(tolerance));
                    if (held != null) {
                        return UsedChoice(held);
                    }
                    unwidened = _choices.Find(c => c.Key == key)?.Unwidened ?? (_prepared != null && _preparedKey == ZoneKey(zone) ? _prepared : null);
                }
                bool[] before = Materials.SelectedRegions(zone, Width, Height, ref unwidened, groundOf: groundOf);
                bool[] glint = unwidened.GlintDecisive, glints = unwidened.Glints;
                bool[] margin = Materials.BackgroundToSkip(zone, Width, Height);
                int pressed = Materials.PressedRegion(zone, Width, Height);
                BareGround ground = groundOf?.Invoke(before);
                RegionChoice same;
                lock (_choices) {
                    // 許容範囲が違っても、選んだ領域が同じなら、升は探し直さない。
                    bool Same(RegionChoice c) => c.Margin == margin && c.Ground == ground && c.HasSampleUv == zone.HasSampleUV && c.Pressed == pressed && c.BeforeTint.AsSpan().SequenceEqual(before) && c.Glint.AsSpan().SequenceEqual(glint) && c.Glints.AsSpan().SequenceEqual(glints)
                        && c.Unwidened.Sheet.AsSpan().SequenceEqual(unwidened.Sheet) && c.Unwidened.Bare.AsSpan().SequenceEqual(unwidened.Bare);
                    same = _choices.Find(c => c.Key == key && Same(c));
                    if (same != null) {
                        same.Tolerances.Add(tolerance);
                        same.Unwidened = unwidened;
                        return UsedChoice(same);
                    }
                    same = _choices.Find(Same);
                }
                var made = new RegionChoice { Key = key, Margin = margin, Ground = ground, HasSampleUv = zone.HasSampleUV, Pressed = pressed, Glints = glints, Unwidened = unwidened };
                made.Tolerances.Add(tolerance);
                if (same != null) {
                    made.BeforeTint = same.BeforeTint;
                    made.Glint = same.Glint;
                    made.Selected = same.Selected;
                    made.Paint = same.Paint;
                } else {
                    made.BeforeTint = before;
                    made.Glint = glint;
                    made.Selected = (bool[])before.Clone();
                    MaterialMap.Tint tint = Materials.TintRegions(made.Selected, glint, glints, null, margin, pressed, unwidened.Sheet, ground);
                    made.Paint = BuildRegionPaint(zone, made.Selected, tint, margin != null ? Regions.BackgroundFace : null, glints, unwidened.Bare);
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
                Volatile.Read(ref _apart)?.RetainZones(liveZoneIds);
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
            MaterialScene scene = fromFull ? FullMaterialsOf(run, zone) : MaterialsOf(run, zone);
            return scene.Materials.GroundColor(zone, scene.Width, scene.Height);
        }

        // この処理の画像の地図のうち、ゾーンが使う物(MaterialScene.For)。処理の終わりに手放すのは run.Materials。
        private static MaterialScene MaterialsOf(RunContext run, ColorZone zone) => WholeMaterialsOf(run).For(zone, run.Original, run.Cloth, run.Ct);

        private static MaterialScene WholeMaterialsOf(RunContext run) {
            int w = run.W, h = run.H;
            Color32* original = run.Original;
            return run.Materials ??= run.SelectionCache != null
                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h), run.Ct)
                : new MaterialScene(original, w, h);
        }

        /// <summary>
        /// 操作中で、このゾーンを元の解像度で選んで縮めるか。このゾーンを元の解像度で一度でも選んだ(確定か操作中の写しが控えた)ときだけ真。
        /// 一度も選んでいない最初の 1 回は、地図があっても縮小の道で先に出す(元の解像度の選択を終えるまで、大きな面では
        /// 数秒なにも出ないため。ユーザーの判断「粗くても先に出す」)。確定が届けば置き換わり、次の操作から元の解像度で選ぶ。
        /// 確定の処理が同時に進むと途中で変わるので、ゾーンの処理の初めに 1 度だけ決める。
        /// </summary>
        private static bool SelectsFromFull(RunContext run, ColorZone zone) {
            ProxyFromFull fs = run.FullSource;
            return fs != null && (fs.W != run.W || fs.H != run.H) && fs.Cache.HasZoneSelection(zone.id, fs.W, fs.H);
        }

        // 操作中の処理が使う、元の解像度の地図のうち、ゾーンが使う物(MaterialScene.For)。処理の終わりに手放すのは run.FullMaterials。
        private static MaterialScene FullMaterialsOf(RunContext run, ColorZone zone) {
            ProxyFromFull fs = run.FullSource;
            Color32* full = fs.Pixels;
            int fw = fs.W, fh = fs.H;
            run.FullMaterials ??= fs.Cache.AcquireScene(fw, fh, () => new MaterialScene(full, fw, fh), run.Ct);
            return run.FullMaterials.For(zone, full, run.Cloth, run.Ct);
        }

        /// <summary>新しい選択が領域の単位で決めたもの(<see cref="DecideMaterialRegions"/>)。画素数の大きさの配列は持たない。</summary>
        private struct MaterialDecision {
            /// <summary>硬く選んだ領域(領域番号で引く)。色移りの升に採った島は外れている。</summary>
            public bool[] Selected;
            /// <summary>領域ごとの印(色移りの升・統計に数えない領域。1 つも無ければ null)。</summary>
            public MaterialMap.RegionPaint Paint;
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
            public MaterialMap.RegionPaint Paint;

            internal override bool SameAs(SelectionCache.DecisionNote other) {
                return other is MaterialDecisionNote o && SameButRegions(o) && Selected.AsSpan().SequenceEqual(o.Selected) && MaterialMap.RegionPaint.Same(Paint, o.Paint);
            }

            /// <summary>選んだ領域・色移りの升のほかは同じか(同じ地図・同じ背景の、許容範囲だけが違う選択)。</summary>
            internal bool SameButRegions(SelectionCache.DecisionNote other) {
                return other is MaterialDecisionNote o && Map == o.Map && KeyWithoutTolerance == o.KeyWithoutTolerance && Paint?.Ground == o.Paint?.Ground;
            }
        }

        /// <summary>
        /// 新しい選択の、領域の単位の決定: 領域の選択 → 許容 0 の扱い → 色移りの升 → 領域ごとの印。選択(<see cref="RunMaterialSelection"/>)と、
        /// 選択キャッシュから戻したゾーンの再着色の段(<see cref="PaintPixelsOf"/>)の両方がここを通る。手順を分けて書くと、強さと升が食い違う。
        /// 地図・ゾーンの値・原本だけで決まるので、同じ入力なら同じ結果になる。
        /// key(許容範囲を抜いた選択の鍵。null 可)があれば、領域の選び方を地図の控えから引く(<see cref="MaterialScene.ChooseRegions"/>)。
        /// 布の場所 cloth が分かるときは、塗らずに残す島の外の背景も決める(<see cref="MaterialScene.GroundOf"/>)。pixels は地図を作った画素。
        /// </summary>
        private static MaterialDecision DecideMaterialRegions(MaterialScene scene, ColorZone zone, int w, int h, Color32* pixels, in ClothArea cloth, CancellationToken ct,
            MaterialTrace trace = null, string key = null) {
            ClothArea area = cloth;
            BareGround GroundOf(bool[] selected) => scene.GroundOf(zone, selected, pixels, area, ct);
            MaterialDecision decision = ChooseMaterialRegions(scene, zone, w, h, trace, key, GroundOf);
            BareGround ground = GroundOf(decision.Selected);
            if (ground != null) {
                int pressed = scene.PressedPixel(zone);
                decision.Paint = new MaterialMap.RegionPaint {
                    Selected = decision.Selected, Tint = decision.Paint?.Tint, Uncounted = decision.Paint?.Uncounted, Ground = ground, CountsClothOnly = pressed < 0 || ground.IsCloth(pressed),
                };
            }
            return decision;
        }

        // groundOf = 選んだ領域から、塗らずに残す背景を引く(MaterialScene.GroundOf)。
        private static MaterialDecision ChooseMaterialRegions(MaterialScene scene, ColorZone zone, int w, int h, MaterialTrace trace, string key, Func<bool[], BareGround> groundOf) {
            if (key != null && trace == null && zone.tolerance > 0f && DebugCaptureHooks.Tint) {
                MaterialScene.RegionChoice choice = scene.ChooseRegions(key, zone, groundOf);
                return new MaterialDecision { Selected = choice.Selected, Paint = choice.Paint };
            }
            var glints = new bool[scene.Materials.MaterialOfRegion.Length];
            bool[] selected = scene.Materials.SelectedRegions(zone, w, h, out bool[] glintDecisive, out MaterialMap.Unwidened chosen, trace, glints, groundOf);
            // 広さ 0 は何も塗らない(スポイト色と同じ画素だけを塗ると、グラデの等高線に沿った点々になる)。
            if (zone.tolerance <= 0f) {
                for (int r = 1; trace != null && r < selected.Length; r++) {
                    if (selected[r]) {
                        trace.Drop(r, MaterialStage.Narrow, MaterialReason.ToleranceZero);
                    }
                }
                Array.Clear(selected, 0, selected.Length);
            }
            // 色移りの升: 升に採った島の仮の選択 E は硬い選択から外れる(selected を書き換える)。
            bool[] margin = scene.Materials.BackgroundToSkip(zone, w, h);
            MaterialMap.Tint tint = DebugCaptureHooks.Tint ? scene.Materials.TintRegions(selected, glintDecisive, glints, trace, margin, scene.Materials.PressedRegion(zone, w, h), chosen.Sheet, groundOf(selected)) : null;
            trace?.EndStage(MaterialStage.Tint, selected, tint);
            return new MaterialDecision { Selected = selected, Paint = BuildRegionPaint(zone, selected, tint, margin != null ? scene.Regions.BackgroundFace : null, glints, chosen.Bare) };
        }

        /// <summary>選んだ領域 selected・色移りの升 tint(null 可)・余白とひと続きの面 margin(<see cref="RegionMap.BackgroundFace"/>。余白を押したときと、余白が無い絵では null)・ツヤとして足した領域 glints・塗り足す台紙 sheet(<see cref="MaterialMap.Unwidened.Bare"/>。null 可)を、強さと再着色の段が読む形にする。どれも無ければ null。</summary>
        private static MaterialMap.RegionPaint BuildRegionPaint(ColorZone zone, bool[] selected, MaterialMap.Tint tint, bool[] margin, bool[] glints, bool[] sheet) {
            // 選んだ素材と同じ色の余白: 布と地続きのことがあり(白い余白に描いた白い布)、画素だけでは見分けられないので、塗る(MaterialStrengthRows)。
            // ただし広いので、基準色や部品ごとの明るさには数えない。ツヤとして足した領域も数えない(数の多い白い柄を足すと、押した地の色が基準から外れる)。
            bool[] uncounted = null;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] && (glints[r] || (margin != null && zone.HasSampleUV && margin[r]))) {
                    uncounted ??= new bool[selected.Length];
                    uncounted[r] = true;
                }
            }
            return tint == null && uncounted == null && sheet == null ? null : new MaterialMap.RegionPaint { Selected = selected, Tint = tint, Uncounted = uncounted, Sheet = sheet };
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
                    relaxedSatMin, maskW, maskH, zMixMode, match, material: true, cloth: run.Cloth.Key);
                anyToleranceKey = BuildSelectionKey(zone, edgeFeather, antiAliasCleanup, holeFillPasses, holeFillMinNeighbors,
                    relaxedSatMin, maskW, maskH, zMixMode, match, material: true, anyTolerance: true, cloth: run.Cloth.Key);
                SelectionCache.MaskReuseCheck exclusionUnchanged = MaterialExclusionCheck(zone, maskW, maskH, commonMask, zoneMask);
                // 縮小後の強さを写し側が控えていれば、ここで止まる(元の解像度の取り出し・縮小をしない)。
                if (probe != null) {
                    if (probe.TryServe(WholeMaterialsOf(run), selKey)) {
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
                        probe.KnowPaint(run.Materials, probe.Note);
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
                        selectionCache.SettleZone(zone.id);
                    }
                    return kept.Value;
                }
            }
            MaterialScene scene = MaterialsOf(run, zone);
            RegionMap regions = scene.Regions;
            // 追跡(新しい選択の領域ごとの理由)は、デバッグの記録があるときだけ作る。無ければ null で、段は何も記録しない。
            MaterialTrace trace = run.Debug != null ? new MaterialTrace(regions.RegionCount + 1) : null;
            MaterialDecision decision = DecideMaterialRegions(scene, zone, w, h, original, run.Cloth, run.Ct, trace, anyToleranceKey);
            if (probe == null && selectionCache != null) {
                run.Materials.KeepNewest(zone.id);
            }
            bool[] selected = decision.Selected;
            MaterialMap.RegionPaint paint = decision.Paint;
            if (trace != null) {
                trace.Finish(selected);
                trace.MarkTint(paint?.Tint);
            }
            zb.Paint = paint;
            zb.PaintKnown = true;
            if (probe != null) {
                probe.Paint = paint;
                probe.PaintKnown = true;
            }
            // 許容範囲は、ここまで(領域の決定)でしか読まない。決めた物が前の手と同じなら、強さも同じなので、保存した選択を使い回す
            // (許容範囲を少し動かした手の多くがこれに当たる。後の段の控えも、そのまま使える)。追跡を記録する手は、下で強さから作るので計算し直す。
            var note = selKey != null ? new MaterialDecisionNote { KeyWithoutTolerance = anyToleranceKey, Map = scene.Id, Selected = selected, Paint = paint } : null;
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
            // 選んでいない余白の地(RegionMap.Background)には、クリックが余白の上でなければ、色移りの升を載せない。クリックの場所が無いゾーンは従来どおり。
            bool[] backgroundSkip = zone.HasSampleUV ? map.BackgroundToSkip(zone, w, h) : null;
            int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
            // 強さは除外を掛ける前のもの(除外を掛けるのは ApplyMaskContract)。シードから先を切る壁(下)だけは、ここで除外を読む。
            var rows = new MaterialStrengthRows(regions, paint, original, w, h, selected, backgroundSkip);
            bool seeded = CutsBehindExclusion(zone);
            int keepX = -1, keepY = -1;     // スポイト位置(つながらない半透明を外す段が残す所)
            if (zone.HasSampleUV) {
                PreviewCoords.UvToPixel(zone.sampleUV.x, zone.sampleUV.y, w, h, out keepX, out keepY);
            }
            // 操作中の縮小の写しは、元の解像度の強さの配列を作らずに、行ごとに求めながら縮める。行をまたぐ段のうち除外の壁(下)が要るときは、配列を作る。
            if (probe != null && probe.Cache != null && note != null && trace == null
                && !(seeded && (paint?.Ground != null || (maskColOf != null && MaskRowsWithBits(maskW, maskH, commonMask, zoneMask) != null)))
                && MaterialStrengthRows.CanShrink(w, probe.W, scene.Translucent)) {
                ShrinkStrength(run, scene, rows, note, keepX, keepY, probe);
                return new SelectionResult { Served = true };
            }
            float* strength = zb.Strength = s_floatPool.Rent(len);
            int translucent = 0;
            byte* rules = trace != null ? zb.PixelRule = trace.PixelRule = s_bytePool.Rent(len) : null;
            RowLoop.For(0, h, run.Po, y => {
                if (rows.Row(y, 0, w, strength + (long)y * w, rules != null ? rules + (long)y * w : null)) {
                    Volatile.Write(ref translucent, 1);
                }
            });

            // 除外は壁: 連続領域のシードがあるとき、除外した画素で切り離された面は塗らない(領域のつながり KeepConnected は除外を見ず、
            // 1 つの領域が線の両側にまたがることもあるので、画素でたどる)。除外が 1 画素も無ければ何もしない。塗らずに残す島の外の背景も、同じ壁とみる
            // (背景と同じ色の布は、地図の上では背景とひと続きの領域なので、背景をはさんで離れた部品までつながってしまう)。
            if (seeded) {
                PreviewCoords.UvToPixel(zone.seedUV.x, zone.seedUV.y, w, h, out int seedX, out int seedY);
                CutBehindExclusion(strength, original, regions.Clear != null, w, h, seedX, seedY, regions.Labels, selected, paint, maskColOf, maskRowBase, maskW, maskH, commonMask, zoneMask, run.Po);
                trace?.MarkLost(strength, len, MaterialPixelRule.CutByExclusion);
            }

            // 不透明な選択にもスポイト位置にもつながらない半透明は塗らない(別の部位の半透明の重ね)。
            if (translucent != 0) {
                DropDetachedTranslucent(strength, run.Original, w, h, keepX, keepY, run.Ct, keepClear: true);
                trace?.MarkLost(strength, len, MaterialPixelRule.DetachedTranslucent);
            }

            int blurRadius = run.EdgeFeather > EdgeFeatherBlurMin ? Mathf.CeilToInt((float)(run.EdgeFeather * GaussianRadiusPerSigma)) : 0;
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
                trace.Labels = regions.Labels;
                trace.Strength = strength;
                run.Debug.RecordMaterialTrace(zone.id, trace);
                trace.Labels = null;
                trace.Strength = null;
                trace.PixelRule = null;
                zb.ReturnPixelRule();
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
        /// たどる単位は行の中の連続(ラン)で、作業配列の大きさはランの数に比例する(画素数の大きさの配列は持たない)。
        /// 塗るランと壁のランを 1 つの一覧に並べ、先に塗るランどうしだけをつなぎ(除外を避けたつながり)、続けて壁も通してつなぐ
        /// (除外が無かったときのつながり)。画素を読むのは、数えるときと書き出すときの 2 回だけ。塗らずに残す島の外の背景(paint.Ground)も壁とみる。
        /// </summary>
        private static void CutBehindExclusion(float* strength, Color32* px, bool hasClear, int w, int h, int seedX, int seedY, int* labels, bool[] selected,
            MaterialMap.RegionPaint paint, int[] maskColOf, int[] maskRowBase, int maskW, int maskH, ulong* commonMask, ulong* zoneMask, ParallelOptions po) {
            bool[] maskRows = maskColOf != null ? MaskRowsWithBits(maskW, maskH, commonMask, zoneMask) : null;
            BareGround ground = paint?.Ground;
            if ((maskRows == null && ground == null) || !(strength[seedY * w + seedX] > 0f)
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
            bool Passable(int label) => selected[label] || (paint != null && paint.IsTint(label));

            // 行 y のランを数える(start が null でなければ書き出す)。
            int ScanRuns(int y, int* start, int* end, RunKind* kind, out bool hasWall) {
                const long BothOne = 0x3F8000003F800000L;   // 1f が 2 つ並んだビット
                int count = 0, width = w;
                float* row = strength + (long)y * width;
                hasWall = false;
                if (!skipClear && ground == null && !maskRows[maskRowBase[y] / maskW]) {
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
                        if (IsExcludedAt(colOf, rowBase, x, y, common, own) || (ground != null && ground.Has(y * width + x))) {
                            here = Passable(rowLabels[x]) ? RunKind.Wall : RunKind.None;
                        } else {
                            here = row[x] > 0f && !(skipClear && px[(long)y * width + x].a == 0) ? RunKind.Open : RunKind.None;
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
        /// 行える条件: <paramref name="zones"/> に新しい選択のゾーンがあり、元の解像度の領域・素材の地図を <paramref name="cache"/> が既に持っている
        /// (確定の処理か自動調整の受け渡しが作ったもの)。地図が無い最初の 1 回は縮小の道で出し、操作を止めない(元の解像度の地図を
        /// 作ると 4K で 0.4〜1.1 秒かかる)。地図ができた次の回から切り替わる。地図があっても、元の解像度で一度も選んでいないゾーンは
        /// そのゾーンだけ縮小の道で選ぶ(<see cref="RunMaterialSelection"/>。元の解像度の選択を終えるまで、操作を止めない)。作った物が指す画素・マスクの持ち主は呼び出し側で、
        /// 操作中の処理が返るまで保つこと(ここでは参照を足さない)。
        /// </summary>
        internal static ProxyFromFull TryCreateProxyFromFull(Color32* pixels, int w, int h, in RecolorSettings settings,
            MaskSnapshot masks, SelectionCache cache, List<ColorZone> zones)
        {
            if (pixels == null || cache == null || !AnyUsesMaterialSelection(zones) || !cache.HasScene(w, h)) {
                return null;
            }
            return new ProxyFromFull { Pixels = pixels, W = w, H = h, Settings = settings, Masks = masks, Cache = cache };
        }

        /// <summary>新しい選択のゾーンが 1 つでもあるか(切ってあるゾーンは数えない)。</summary>
        internal static bool AnyUsesMaterialSelection(List<ColorZone> zones) =>
            zones != null && zones.Exists(z => z != null && z.enabled && z.UsesMaterialSelection);

        /// <summary>
        /// 元の解像度で選択を決め(<see cref="SimulateSelection"/>。確定の処理と同じ道・同じ強度)、縮小した画素の強さにする
        /// (<see cref="BoxDownsampleStrength"/>)。縮小した画像の領域の地図は選択に使わない。
        /// 色移りの升も元の解像度の地図から引く(<see cref="PaintPixelsOf"/>)。升を捨てると、升の画素の塗り方と統計の数え方が確定と変わり、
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
                    run.RelaxedSatMin, maskW, maskH, zMixMode, SelectionMatch.Paint, material: true, anyTolerance: true, cloth: run.Cloth.Key),
                CommonMask = run.CommonMask,
                ZoneMask = zoneMaskLayer,
                ExclusionUnchanged = MaterialExclusionCheck(zone, maskW, maskH, commonMask, zoneMask),
            };
            SimulateSelectionCore(fs.Pixels, fs.W, fs.H, zone, in fs.Settings, fs.Masks, null, null, run.Ct, fs.Cache, SelectionMatch.Paint, probe);
            zb.PaintFromFull = true;   // 領域ごとの印は、要る段が元の解像度の地図から引く(PaintPixelsOf)
            if (probe.PaintKnown) {
                zb.Paint = probe.Paint;   // このコマで選び直したなら、選択が決めた物をそのまま使う
                zb.PaintKnown = true;
            }
            if (probe.Served) {
                return new SelectionResult { Strength = strength, Box = probe.Box, CacheEntryId = probe.EntryId };
            }
            int blurRadius = run.EdgeFeather > EdgeFeatherBlurMin ? Mathf.CeilToInt((float)(run.EdgeFeather * GaussianRadiusPerSigma)) : 0;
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
            SelectionCache selections = null, CancellationToken ct = default, ClothArea cloth = default)
        {
            using var scene = selections != null
                ? selections.AcquireScene(w, h, () => new MaterialScene(pixels, w, h))
                : new MaterialScene(pixels, w, h);
            Color pressed = zone.sampleColor;
            Vector2 pressedUv = zone.sampleUV;
            BareGround ground = scene.GroundOutside(pixels, cloth, ct);
            scene.Materials.TuneZone(zone, w, h, evidence, evidenceW, evidenceH, pixels, ground, onGround: ground != null && !scene.LeavesGround(zone, pixels, cloth, ct));
            // 塗るときに台紙を分けた地図を使うなら、素材の色も、押した所から、その地図で決め直す。
            MaterialScene used = scene.For(zone, pixels, cloth, ct);
            if (used != scene) {
                zone.sampleColor = pressed;
                zone.sampleUV = pressedUv;
                used.Materials.TuneZone(zone, w, h, evidence, evidenceW, evidenceH, pixels);
            }
        }
    }
}
