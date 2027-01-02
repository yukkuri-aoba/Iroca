// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Iroca {
    /// <summary>
    /// 右クリックメニューの「パーツ」操作(メッシュの UV の島・メッシュ単位でマスクへ足す)の状態。
    ///
    /// 編集中のテクスチャを使うメッシュを <see cref="MeshUvLocator"/> で探し、見つかれば
    /// マスクと同じ寸法の <see cref="UvChartMap"/> を作って持つ。見つからなければ何もしない
    /// (メニューは項目を無効表示にし、手動指定の導線だけを出す。色の処理は今まで通り)。
    /// 探索とチャート地図は重いので、テクスチャ単位でキャッシュする(プレビューを描き始めたとき・マスク欄の「メッシュ」行・
    /// 初回の右クリックのうち早いもので作る)。開いているシーンが替わったり、使っていた Renderer が消えたりしたら探し直す。
    /// 地図はメッシュが見つかった時点で背景で作り始める(4K で数百 ms。以前は初回の右クリックでメニューを
    /// 作る前にメインスレッドで作っていた)。UV の読み取り(Unity の API)は探索の中でメインスレッドで済んでいて、
    /// 背景でするのはラスタライズとにじみ代の割り当て(どちらも計算だけ)。
    ///
    /// 見つかったメッシュの UV の島の中(布の場所。<see cref="UvIslands"/>)も背景で作り、編集中のマスク(<see cref="MaskWorkspace.Cloth"/>)へ
    /// 渡す。背景を塗らないために使う手掛かりで、右クリックの操作とは別。
    /// </summary>
    internal sealed class MeshPartController {
        IrocaWindow _host;
        MaskPaintView _maskView;

        Texture2D _searchedFor;
        bool _searched;
        MeshUvLocator.Result _found;
        UvChartMap _map;
        // 背景で作っている地図(寸法 _mapTaskW×_mapTaskH)。Map() が引き取る。捨てるときは作り終わってから手放す。
        Task<UvChartMap> _mapTask;
        int _mapTaskW, _mapTaskH;
        // 手動で指定した物(マスク欄の「メッシュ」行や右クリックの「選択中の…を使う」)。自動なら null。
        Object _manualObject;
        // UV の島の輪郭(プレビューの重ね表示用)。_found と同じ寿命。
        Vector2[] _outline;
        // 探したときに開いていたシーンの組(SceneStamp)。自動の探索結果は、これが替わったら探し直す。
        int _sceneStamp;

        // 布の場所(UvIslands.Cover)。背景で作っている間は _clothTask、できたら _cloth。作ったか、作らないと決めたら _clothBuilt。
        Task<NativeBitMask> _clothTask;
        CancellationTokenSource _clothCancel;
        NativeBitMask _cloth;
        bool _clothBuilt;
        // _cloth を作ったテクスチャ(別のテクスチャへ替わった後に届いた結果は渡さない)。
        Texture2D _clothFor;
        // 利用者がメッシュを指定した・探し直したので、次に届く布の場所は足さずに置き換える。
        bool _clothReplaces;

        public void Initialize(IrocaWindow host, MaskPaintView maskView) {
            _host = host;
            _maskView = maskView;
        }

        // 自動の探索を次のエディタの更新へ回してあるか(FoundForDrawing)。
        bool _searchScheduled;

        /// <summary>メッシュの探索結果(未探索なら探す)。使っているメッシュが無ければ null。</summary>
        public MeshUvLocator.Result Found {
            get {
                ForgetIfOutdated();
                if (!_searched && _searchedFor != null) {
                    // 探すテクスチャの組は、ウィンドウが開いているテクスチャのものを保持している(IrocaWindow.SourceTargets)。
                    var targets = _host != null && _host.SourceTexture == _searchedFor
                        ? _host.SourceTargets() : MeshUvLocator.TargetTextures(_searchedFor);
                    _found = MeshUvLocator.FindForTexture(_searchedFor, targets);
                    _sceneStamp = SceneStamp();
                    _searched = true;
                }
                StartMapBuild();
                StartClothBuild();
                return _found;
            }
        }

        /// <summary>
        /// 描画(OnGUI)から読む探索結果。まだ探していなければ、その場では探さずに次のエディタの更新で探して描き直し、
        /// それまでは null を返す(<see cref="Searching"/> が true)。探索は全 Renderer の UV と三角形の読み出しと、
        /// 見つからなければ Prefab を最大 8 個読むので、テクスチャを開いた直後の最初の描画を止めていた。
        /// Unity の API を使うので背景には出せず、描画の外(次の更新)で行う。右クリックのメニューなど結果が要る所は
        /// <see cref="Found"/> がその場で探す。
        /// </summary>
        public MeshUvLocator.Result FoundForDrawing {
            get {
                ForgetIfOutdated();
                if (!_searched && _searchedFor != null) {
                    ScheduleSearch();
                    return null;
                }
                // 地図を手放した後(閉じる・リロードの前に返す。MaskPaintView.SuspendTransientState)も、描かれた時点で作り直し始める。
                StartMapBuild();
                StartClothBuild();
                return _found;
            }
        }

        /// <summary>自動の探索を次の更新へ回して、まだ探していないか(マスク欄に「探しています」を出す)。</summary>
        public bool Searching => !_searched && _searchedFor != null;

        // テクスチャが替わった・覚えた結果が古くなった(Renderer の消失・シーンの替わり)なら捨てる。
        // 古いかは Layout のとき(と描画の外)だけ確かめる。描画の中ではマウスが動くたびに 4〜5 回ずつ呼ばれ、
        // そのたびに見つけた Renderer の生存とシーンの組を確かめていた。Layout で捨てれば、同じフレームの
        // Repaint まで同じ結果を使うので、並ぶ要素の数も食い違わない。
        void ForgetIfOutdated() {
            var tex = _host != null ? _host.SourceTexture : null;
            var e = Event.current;
            bool check = e == null || e.type == EventType.Layout;
            // テクスチャだけで見分けていた頃は、シーンを替えてから同じテクスチャを開くと、消えたアバターを
            // 指したまま「メッシュ」欄が None になり(個数は前のまま)、右クリックの「メッシュの形で」も効かなかった。
            if (tex != _searchedFor || (check && _searched && IsStale(_found, _manualObject, _sceneStamp, SceneStamp()))) {
                Reset();
                _searchedFor = tex;
            }
        }

        void ScheduleSearch() {
            if (_searchScheduled) {
                return;
            }
            _searchScheduled = true;
            // delayCall で Unity は例外を受け止めない(投げると、同じ回に積まれた他のツールの処理が実行されなくなる)ので、ここで受け止める。
            UnityEditor.EditorApplication.delayCall += () => {
                _searchScheduled = false;
                try {
                    if (_host == null || !Searching) {
                        return;
                    }
                    _ = Found;
                    _host.RequestRepaint();
                } catch (System.Exception ex) { IrocaLog.Unexpected(ex); }
            };
        }

        /// <summary>
        /// 覚えている探索結果を捨てて探し直すべきか。使っていた Renderer が 1 つでも消えていたら(シーンを
        /// 閉じた・アバターを消した)捨てる。手動で指定した物は、残っている限りシーンが替わってもそのまま使う。
        /// 自動で探した結果(見つからなかった場合も含む)は、開いているシーンが替わったら捨てる。
        /// </summary>
        internal static bool IsStale(MeshUvLocator.Result found, Object manualObject, int stampAtSearch, int stampNow) {
            if (found != null) {
                foreach (var f in found.found) {
                    if (f.renderer == null) {
                        return true;
                    }
                }
            }
            if (manualObject != null) {
                return false;
            }
            return stampAtSearch != stampNow;
        }

        /// <summary>開いているシーンの組。シーンを開き直す・足す・閉じると変わる(同じシーンでもハンドルが替わる)。</summary>
        internal static int SceneStamp() {
            unchecked {
                int stamp = SceneManager.sceneCount;
                for (int i = 0; i < SceneManager.sceneCount; i++) {
                    stamp = stamp * 31 + SceneManager.GetSceneAt(i).handle;
                }
                return stamp;
            }
        }

        /// <summary>UV を読めるメッシュがあるか。</summary>
        public bool HasMesh => Found != null && Found.found.Count > 0;

        /// <summary>手動で指定したメッシュを使っているか。</summary>
        public bool IsManual => HasMesh && _manualObject != null;

        /// <summary>
        /// メッシュを見つけた元(表示用)。手動指定ならその物、自動なら最初のメッシュの一番上の親
        /// (シーンならアバターのルート、プロジェクトなら Prefab)。見つかっていなければ null。
        /// </summary>
        public Object SourceObject {
            get {
                if (!HasMesh) {
                    return null;
                }
                if (_manualObject != null) {
                    return _manualObject;
                }
                var renderer = _found.found[0].renderer;
                return renderer != null ? renderer.transform.root.gameObject : null;
            }
        }

        /// <summary>探し直す(アバターをシーンに置いた・FBX の Read/Write を変えたあと)。手動の指定も外す。</summary>
        public void Research() {
            Reset();
            _searchedFor = _host != null ? _host.SourceTexture : null;
            _clothReplaces = true;
        }

        /// <summary>
        /// 手動指定(FBX・Prefab・シーンの GameObject)。使えるメッシュがあれば true。
        /// テクスチャを切り替えるまで有効(別のテクスチャを開いたら自動の探索に戻る)。
        /// </summary>
        public bool UseObject(Object obj) {
            var tex = _host != null ? _host.SourceTexture : null;
            var r = MeshUvLocator.FromObject(obj, tex);
            if (r == null || r.found.Count == 0) {
                return false;
            }
            Reset();
            _searchedFor = tex;
            _found = r;
            _searched = true;
            _manualObject = obj;
            _sceneStamp = SceneStamp();
            _clothReplaces = true;
            StartMapBuild();
            StartClothBuild();
            return true;
        }

        void Reset() {
            _searched = false;
            _found = null;
            ReleaseMap();
            _clothReplaces = false;
            _manualObject = null;
            _outline = null;
        }

        /// <summary>チャート地図(ヒープの外。4K で 64MB)と布の場所の控えを手放す。次に引くときに作り直す。</summary>
        public void ReleaseMap() {
            ReleaseCloth();
            _map?.Dispose();
            _map = null;
            DiscardMapTask();
            _prebuildSkipped = false;
        }

        // ─────────────── 布の場所 ───────────────

        /// <summary>
        /// 布の場所を背景で作り始める(探索が済んでいて、まだ作っていないとき。何度呼んでもよい)。使えない探索結果
        /// (<see cref="MeshClothArea.Usable"/>)なら作らず、今ある布の場所はそのままにする。
        /// </summary>
        void StartClothBuild() {
            if (_clothBuilt || _clothTask != null || _maskView == null || !_searched) {
                return;
            }
            if (!MeshClothArea.Usable(_found)) {
                _clothBuilt = true;
                _clothReplaces = false;
                return;
            }
            _maskView.CanvasSize(out int w, out int h);
            if (w <= 0 || h <= 0) {
                return;
            }
            MeshClothArea.SizeFor(ref w, ref h);
            var sources = _found.Sources();
            var cancel = _clothCancel = new CancellationTokenSource();
            var token = cancel.Token;
            _clothFor = _searchedFor;
            NativeMemoryLifecycle.WorkStarted();
            // 取り消しのトークンは Task.Run に渡さない(始まる前に取り消されると中身が走らず、WorkEnded が呼ばれない)。
            _clothTask = Task.Run(() => {
                try { return UvIslands.Cover(w, h, sources, token); } finally { NativeMemoryLifecycle.WorkEnded(); }
            });
            EditorWake.When(_clothTask);
            EditorApplication.update -= PollCloth;
            EditorApplication.update += PollCloth;
        }

        // 背景の布の場所が届いたら受け取って渡す(EditorApplication.update)。Unity はそこで例外を受け止めないので、ここで受け止める。
        void PollCloth() {
            var task = _clothTask;
            if (task != null && !task.IsCompleted) {
                return;
            }
            EditorApplication.update -= PollCloth;
            if (task == null) {
                return;
            }
            try {
                _clothTask = null;
                _clothBuilt = true;
                bool replaces = _clothReplaces;
                _clothReplaces = false;
                _cloth = task.GetAwaiter().GetResult();
                DeliverCloth(replaces);
                _host?.RequestRepaint();
            } catch (System.Exception ex) { IrocaLog.Unexpected(ex); }
        }

        /// <summary>
        /// 布の場所を、届くまで待って渡す(まだ探していなければ、その場で探す)。書き出し・登録・ビルドの前に呼ぶ: 届く前の内容で書き出すと、
        /// すぐ後に届いて描き直したプレビューと違う絵になる。絵に効くゾーンが無ければ何もしない(always なら、ゾーンに依らず待つ)。メインスレッドで呼ぶ。
        /// 失敗しても例外は投げない(書き出し・ビルドは、布の場所が分からないときと同じに続ける)。
        /// </summary>
        public void FinishClothArea(bool always = false) {
            if (_host == null || _host.SourceTexture == null || _host.Session == null || (!always && !_host.Editing.UsesClothArea)) {
                return;
            }
            try {
                _ = Found;
                _clothTask?.Wait();
            } catch (System.AggregateException) {
                // 布の場所を作る仕事の失敗・取り消し。すぐ下で受け取って知らせる。
            } catch (System.Exception ex) {
                IrocaLog.Unexpected(ex);
                return;
            }
            PollCloth();
        }

        /// <summary>
        /// 作ってある布の場所を、編集中のマスクへ足し直す。マスクと布の場所をファイルやレシピから読み直した後に呼ぶ
        /// (読み直したものに、今のシーンのメッシュの島が無いことがある)。
        /// </summary>
        public void ApplyClothArea() => DeliverCloth(false);

        // 作った布の場所を、作ったテクスチャを開いているときだけ編集中のマスクへ渡す。足し合わせる(一度分かった島は忘れない)か、
        // replaces なら置き換える。変わったら、絵に効くゾーンがあればプレビューを作り直して自動保存を予約する。Undo には載せず、
        // マスクの版も動かさない。
        void DeliverCloth(bool replaces) {
            if (_cloth == null || _host == null || _clothFor == null || _host.SourceTexture != _clothFor) {
                return;
            }
            var masks = _maskView.Workspace;
            bool changed = replaces ? masks.SetClothArea(_cloth.AddRef()) : masks.AddClothArea(_cloth.AddRef());
            if (changed && _host.Session != null && _host.Editing.UsesClothArea) {
                _host.Editing.NotifyChanged(EditChange.Content);
            }
        }

        // 布の場所の控えと、作りかけの仕事を手放す。作っている途中のものは、取り消して、作り終わってから手放す。
        void ReleaseCloth() {
            EditorApplication.update -= PollCloth;
            var task = _clothTask;
            _clothTask = null;
            _clothCancel?.Cancel();
            _clothCancel = null;
            task?.ContinueWith(t => {
                if (t.Status == TaskStatus.RanToCompletion) {
                    t.Result?.Release();
                } else {
                    _ = t.Exception;   // 取り消しは例外で終わる。観測しておく
                }
            }, TaskScheduler.Default);
            _cloth?.Release();
            _cloth = null;
            _clothBuilt = false;
        }

        /// <summary>
        /// UV の島の輪郭(線分の端点の組。2 点で 1 本、UV 下原点)。メッシュが無ければ null。
        /// プレビューに重ねて、右クリックの「この島」がどこまでかを見せるのに使う。
        /// </summary>
        public Vector2[] IslandOutline() {
            if (!HasMesh) {
                return null;
            }
            return _outline ??= ComputeIslandOutline(_found.Sources());
        }

        /// <summary>
        /// UV の島の輪郭 = ほかの三角形と共有していない UV の辺(チャート分けと同じく、頂点番号でなく
        /// UV 座標で比べる)。左右対称のパーツが UV を重ねて使っていると同じ三角形が 2 回現れ、輪郭の辺まで
        /// 「2 つの三角形が共有する内側の辺」に数えられて消えるので、UV が完全に同じ三角形は 1 つにまとめてから数える。
        /// 戻り値は線分の端点の組(2 点で 1 本)で、マテリアルの Tiling / Offset を掛けた UV。
        /// </summary>
        internal static Vector2[] ComputeIslandOutline(IReadOnlyList<UvChartSource> sources) {
            var segments = new List<Vector2>();
            foreach (var src in sources) {
                if (src?.uv == null || src.triangles == null) {
                    continue;
                }
                var uv = src.uv;
                var seenTriangles = new HashSet<(long, long, long)>();
                // 辺(量子化した端点の組) → 使っている三角形の数と、描くときの端点(頂点番号)
                var edges = new Dictionary<(long, long), (int count, int a, int b)>();
                int triCount = src.triangles.Length / 3;
                for (int t = 0; t < triCount; t++) {
                    int a = src.triangles[t * 3], b = src.triangles[t * 3 + 1], c = src.triangles[t * 3 + 2];
                    if ((uint)a >= (uint)uv.Length || (uint)b >= (uint)uv.Length || (uint)c >= (uint)uv.Length) {
                        continue;
                    }
                    long ka = UvChartMap.UvKey(uv[a]), kb = UvChartMap.UvKey(uv[b]), kc = UvChartMap.UvKey(uv[c]);
                    if (ka == kb || kb == kc || kc == ka) {
                        continue; // UV 上でつぶれた三角形
                    }
                    if (!seenTriangles.Add(Sorted(ka, kb, kc))) {
                        continue;
                    }
                    CountEdge(edges, ka, kb, a, b);
                    CountEdge(edges, kb, kc, b, c);
                    CountEdge(edges, kc, ka, c, a);
                }
                foreach (var e in edges.Values) {
                    if (e.count != 1) {
                        continue;
                    }
                    segments.Add(src.Tile(uv[e.a]));
                    segments.Add(src.Tile(uv[e.b]));
                }
            }
            return segments.ToArray();
        }

        static void CountEdge(Dictionary<(long, long), (int count, int a, int b)> edges, long ka, long kb, int a, int b) {
            var key = ka < kb ? (ka, kb) : (kb, ka);
            edges[key] = edges.TryGetValue(key, out var e) ? (e.count + 1, e.a, e.b) : (1, a, b);
        }

        static (long, long, long) Sorted(long a, long b, long c) {
            if (a > b) {
                (a, b) = (b, a);
            }
            if (b > c) {
                (b, c) = (c, b);
            }
            if (a > b) {
                (a, b) = (b, a);
            }
            return (a, b, c);
        }

        /// <summary>マスクと同じ寸法のチャート地図(にじみ代の割り当て済み)。メッシュが無ければ null。</summary>
        UvChartMap Map() {
            if (!HasMesh || _maskView == null) {
                return null;
            }
            _maskView.EnsureMasks();
            int w = _maskView.maskWidth, h = _maskView.maskHeight;
            if (w <= 0 || h <= 0) {
                return null;
            }
            if (_map == null || _map.Width != w || _map.Height != h) {
                _map?.Dispose();
                _map = null;
                // 背景で作り始めていれば、作り終わるのを待って引き取る(同じ寸法・同じメッシュなら同じ地図)。
                _map = TakeBuiltMap(w, h) ?? BuildMap(w, h, _found.Sources());
            }
            return _map;
        }

        // 引くのは既定の半径だけなので、半径の外を落とした持ち主だけを持つ(4K で 192MB → 64MB)。
        // 計算だけ(Unity の API を使わない)なので、背景のスレッドで呼んでよい。
        // 島が 65535 未満なら、作る間も 1 画素 4 バイト(2 バイトのラスタと距離。8K で 256MB)で済む(UvChartMap.BuildBaked)。
        static UvChartMap BuildMap(int w, int h, IReadOnlyList<UvChartSource> sources) =>
            UvChartMap.BuildBaked(w, h, sources);

        // 先に作るのは一辺 4096 まで。8K では地図が 128MB(作る間は 256MB。島が 65535 以上なら 256MB・512MB)になり、右クリックの「メッシュの形で」を使わなくても
        // ウィンドウを開いている間持ち続けることになる。辺が 4096 を超えるテクスチャは少ないので(2026-11-08 に手元の 2,489 枚で 0.6%)、
        // 超えるときは右クリックのときに Map() が作る(そのときだけ止まる)。
        const int MaxPrebuildSide = 4096;
        // 先に作らないと決めたか(寸法が大きい・決まらない)。地図を手放す・探し直すと戻る(ReleaseMap)。
        bool _prebuildSkipped;

        /// <summary>
        /// 地図を背景で作り始める(メッシュが見つかっていて、地図をまだ持たず、作ってもいないとき。何度呼んでもよい)。
        /// 寸法は、いまのテクスチャでのマスクの土台の寸法(<see cref="MaskPaintView.CanvasSize"/>。Map() が
        /// <see cref="MaskPaintView.EnsureMasks"/> で合わせる先と同じ)。以前は「今のマスクの寸法」を使っていて、マスクを
        /// まだ持たないテクスチャでは 0(作らない)か前のテクスチャの寸法(作って捨てる)になり、最初の右クリックで止まっていた。
        /// 寸法がその後で変わったら(取り込み設定の変更)、Map() が捨てて作り直す。
        /// </summary>
        void StartMapBuild() {
            if (_map != null || _mapTask != null || _maskView == null || !_searched || _prebuildSkipped) {
                return;
            }
            if (_found == null || _found.found.Count == 0) {
                return;
            }
            _maskView.CanvasSize(out int w, out int h);
            if (w <= 0 || h <= 0 || w > MaxPrebuildSide || h > MaxPrebuildSide) {
                // 描くたびに呼ばれるので、作らないと決めたら覚える。
                _prebuildSkipped = true;
                return;
            }
            var sources = _found.Sources();
            _mapTaskW = w;
            _mapTaskH = h;
            NativeMemoryLifecycle.WorkStarted();
            _mapTask = Task.Run(() => {
                try { return BuildMap(w, h, sources); } finally { NativeMemoryLifecycle.WorkEnded(); }
            });
        }

        // 背景で作った地図を引き取る(作り終わっていなければ待つ)。寸法が違えば捨てて null。
        UvChartMap TakeBuiltMap(int w, int h) {
            if (_mapTask == null) {
                return null;
            }
            if (_mapTaskW != w || _mapTaskH != h) {
                DiscardMapTask();
                return null;
            }
            var task = _mapTask;
            _mapTask = null;
            return task.GetAwaiter().GetResult();   // 失敗は同期で作ったときと同じく投げる
        }

        // 背景の地図を使わない(探し直し・閉じる)。作り終わってから手放す(作っている途中のものは止められない)。
        void DiscardMapTask() {
            var task = _mapTask;
            _mapTask = null;
            task?.ContinueWith(t => {
                if (t.Status == TaskStatus.RanToCompletion) {
                    t.Result?.Dispose();
                }
            }, TaskScheduler.Default);
        }

        /// <summary>右クリックで足す範囲。</summary>
        public enum Region {
            /// <summary>クリックした UV の島(とそのにじみ代)。</summary>
            Island,
            /// <summary>クリックしたメッシュ以外のすべての島(このメッシュだけを残す除外用)。</summary>
            OtherMeshes,
        }

        /// <summary>UV(下原点)の位置にあるメッシュの名前。島が無い場所なら null。</summary>
        public string MeshNameAt(float u, float v) {
            var map = Map();
            if (map == null) {
                return null;
            }
            int c = ChartAt(map, u, v);
            return c < 0 ? null : _found.found[map.ChartSource[c]].source.name;
        }

        /// <summary>
        /// UV(下原点)の位置から、マスクと同じ寸法・下原点の領域を作る。島が無い場所なら null。
        /// 参照 1 で返す(呼び出し側が Release する)。
        /// </summary>
        public NativeBools RegionAt(float u, float v, Region kind) {
            var map = Map();
            if (map == null) {
                return null;
            }
            int c = ChartAt(map, u, v);
            if (c < 0) {
                return null;
            }
            int radius = map.DefaultPaddingRadius;
            return kind == Region.Island
                ? map.MaskOf(k => k == c, radius)
                : map.ExcludeOtherSources(new[] { map.ChartSource[c] }, radius);
        }

        static int ChartAt(UvChartMap map, float u, float v) {
            PreviewCoords.UvToPixel(u, v, map.Width, map.Height, out int x, out int y);
            return map.ChartAt(x, y, map.DefaultPaddingRadius);
        }
    }
}
