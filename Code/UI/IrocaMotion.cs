// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 動きの間、エディタを眠らせない。Unity のエディタは、入力も描き直しも無いと、次の更新まで約 100ms 眠る(前面にあっても、設定の
    /// Interaction Mode が No Throttling でも)。マウスを止めていると、動きは 1 秒に 10 コマになる(2026-12-29、本物の操作の記録で確かめた)。
    /// 描き直すたびに次の更新が来るので、更新のたびに描き直しを頼み続ける。
    /// </summary>
    internal static class UiAwake {
        private static readonly Dictionary<VisualElement, double> Until = new Dictionary<VisualElement, double>();
        private static readonly List<VisualElement> Over = new List<VisualElement>();

        /// <summary>眠らせないでいるか(テスト用)。</summary>
        internal static bool Any => Until.Count > 0;

        /// <summary><paramref name="part"/> のあるウィンドウを、これから <paramref name="seconds"/> 秒の間、描き直し続ける。</summary>
        public static void Keep(VisualElement part, double seconds) {
            if (part.panel == null) {
                return;
            }
            double until = EditorApplication.timeSinceStartup + seconds;
            Until[part] = Until.TryGetValue(part, out double now) ? Math.Max(now, until) : until;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            part.MarkDirtyRepaint();
        }

        /// <summary>もう描き直し続けなくてよい(動きが早く終わったとき)。</summary>
        public static void Release(VisualElement part) => Until.Remove(part);

        private static void Tick() => TickAt(EditorApplication.timeSinceStartup);

        // internal はテストが時刻を進めて呼ぶため。
        internal static void TickAt(double now) {
            Over.Clear();
            foreach (var part in Until) {
                if (part.Key.panel == null || now >= part.Value) {
                    Over.Add(part.Key);
                } else {
                    part.Key.MarkDirtyRepaint();
                }
            }
            foreach (var part in Over) {
                Until.Remove(part);
            }
            Over.Clear();
            if (Until.Count == 0) {
                EditorApplication.update -= Tick;
            }
        }
    }

    /// <summary>
    /// 0→1 へ、終わりに向けてゆっくりになる動き。途中で次の動きが始まったら、今の位置から続ける(呼ぶ側が今の値を始まりにする)。
    /// 高さや位置は auto を含む USS の transition では動かせないので、これで動かす。色と回転は USS の transition に任せる。
    /// </summary>
    internal sealed class IrocaTween {
        // 重い処理で 1 コマが長くなったとき、そこで動きが飛ばないように、進みを 1 コマ StepMs までに抑える。
        // ただし抑えるのは 1 回の動きで合わせて SpareMs まで。どのコマも遅いとき(CPU がふさがっているとき)に抑え続けると、動きが間延びする。
        private const float StepMs = 34f, SpareMs = 80f;

        // 動きを進める間隔(秒)。UI Toolkit の schedule は、エディタが起きていても約 10ms ごとで、60Hz の画面(16.7ms)では 1 コマに 1 回分と
        // 2 回分が混ざり、移動量が 18・7・11・7px のように行き来する。細かく進めれば、どのコマにも直前の位置が出る(2026-12-29)。
        // 描くのが間に合わないときは、描き終わるたびに進む。更新そのものが来続けるようにするのは UiAwake。
        private const double TickSeconds = 0.004;

        private static readonly HashSet<IrocaTween> Active = new HashSet<IrocaTween>();
        private static readonly List<IrocaTween> Stepping = new List<IrocaTween>();
        private static double _due;

        /// <summary>時計が回っているか(動いている部品が無い間は止める)。</summary>
        internal static bool Ticking { get; private set; }

        /// <summary>どれかの動きの途中か。重い処理を動きの後へ回すために見る。</summary>
        public static bool AnyRunning {
            get {
                Active.RemoveWhere(t => t._host.panel == null);
                return Active.Count > 0;
            }
        }

        private readonly VisualElement _host;
        private Action<float> _step;
        private Action _done;
        private Func<float, float> _ease;
        private float _ms, _t, _spare;
        private double _last;

        public IrocaTween(VisualElement host) {
            _host = host;
            // 途中でウィンドウから外れた動き(タブの切り替えなど)は、戻ったときに続ける。
            host.RegisterCallback<AttachToPanelEvent>(_ => {
                if (_step != null && !Active.Contains(this)) {
                    _last = -1;
                    Enter();
                }
            });
        }

        private void Enter() {
            Active.Add(this);
            UiMotion.Started((_ms + SpareMs) / 1000.0);
            UiAwake.Keep(_host, (_ms + SpareMs) / 1000.0);
            if (!Ticking) {
                Ticking = true;
                _due = EditorApplication.timeSinceStartup;
                EditorApplication.update += TickNow;
            }
        }

        private static void TickNow() => TickAt(EditorApplication.timeSinceStartup);

        // internal はテストが時刻を進めて呼ぶため。
        internal static void TickAt(double now) {
            if (now < _due) {
                return;
            }
            _due = now + TickSeconds;
            Stepping.Clear();
            Stepping.AddRange(Active);
            foreach (var t in Stepping) {
                if (t._host.panel == null) {
                    Active.Remove(t);
                    continue;
                }
                try {
                    t.Tick(now);
                } catch (Exception e) {
                    // 毎回同じ所で落ち続けないように、その動きだけ止める。
                    t.Stop();
                    IrocaLog.Unexpected(e);
                }
            }
            Stepping.Clear();
            if (Active.Count == 0) {
                Ticking = false;
                EditorApplication.update -= TickNow;
                UiMotion.Ended();
            }
        }

        public bool Running => _step != null;

        /// <summary>動き全体の長さ(ms)。動きの途中で、進んだ割合を保ったまま変えてよい(動かす距離が、並べ終わるまで分からないとき)。</summary>
        public float Ms {
            set => _ms = value;
        }

        /// <summary>
        /// 高さの開け閉めの進み方。ほぼ同じ速さで進み、終わりだけゆっくりになる(速さは平均の 1.33 倍まで)。<see cref="EaseOut"/> は始まりが
        /// 平均の 3 倍速く、90px を開くと最初の 1 コマで 27px 跳んで、残りは止まって見える(2026-12-29)。
        /// </summary>
        internal static float Even(float t) => t * (1f + t * (1f - t));

        private static float EaseOut(float t) => 1f - Mathf.Pow(1f - t, 3f);

        /// <summary>高さを px 動かす時間(ms)。長く動くほど延ばして、1 コマの移動量を抑える。</summary>
        internal static float TravelMs(float px) => Mathf.Clamp(170f + 0.4f * Mathf.Abs(px), 180f, MaxTravelMs);

        internal const float MaxTravelMs = 300f;

        public void Run(float ms, Action<float> step, Action done = null, Func<float, float> ease = null) {
            (_step, _done, _ease, _ms, _t, _spare, _last) = (step, done, ease ?? EaseOut, ms, 0f, SpareMs, -1);
            if (_host.panel == null) {
                Finish();
                return;
            }
            Enter();
            step(0f);
        }

        private void Tick(double now) {
            // 同じ回の中で、ほかの動きの終わりに止められた。
            if (_step == null) {
                return;
            }
            if (_last >= 0) {
                float dt = (float)((now - _last) * 1000.0);
                float cut = Mathf.Min(Mathf.Max(0f, dt - StepMs), _spare);
                _spare -= cut;
                _t += (dt - cut) / _ms;
            }
            _last = now;
            if (_t >= 1f) {
                Finish();
            } else {
                _step(_ease(_t));
            }
        }

        public void Finish() {
            var (step, done) = (_step, _done);
            Stop();
            step?.Invoke(1f);
            done?.Invoke();
        }

        public void Stop() {
            _step = null;
            _done = null;
            if (Active.Remove(this)) {
                UiAwake.Release(_host);
                if (!AnyRunning) {
                    UiMotion.Ended();
                }
            }
        }
    }

    /// <summary>
    /// 箱が開く・畳まれる間、箱の下の端を横切っている行を、見えている分だけ濃くする。端で切るだけだと、文字が途中で切れたまま動いて見える。
    /// </summary>
    internal sealed class RowFade {
        // これより高い行(中の折りたたみなど)は、その中の行ごとに見る。
        private const float TallRow = 64f;

        private readonly VisualElement _box;
        // 濃さを変えた行の、元の指定と元の濃さ(使えない行はもともと薄い)。
        private readonly Dictionary<VisualElement, (StyleFloat was, float full)> _rows = new Dictionary<VisualElement, (StyleFloat, float)>();

        public RowFade(VisualElement box) {
            _box = box;
        }

        /// <summary>箱の上から height までが見えているときの濃さにする。行の高さは開き始めてから決まるので、毎回見直す。</summary>
        public void Apply(float height) => Apply(_box, height);

        private void Apply(VisualElement parent, float height) {
            foreach (var e in parent.hierarchy.Children()) {
                float h = e.layout.height;
                if (e.resolvedStyle.display == DisplayStyle.None || !(h > 0f)) {
                    continue;
                }
                if (h > TallRow && e.hierarchy.childCount > 0) {
                    if (_rows.Remove(e, out var own)) {
                        e.style.opacity = own.was;
                    }
                    Apply(e, height - e.layout.y);
                    continue;
                }
                if (!_rows.TryGetValue(e, out var row)) {
                    row = (e.style.opacity, e.resolvedStyle.opacity);
                    _rows.Add(e, row);
                }
                float seen = Mathf.Clamp01((height - e.layout.y) / h);
                e.style.opacity = row.full * seen * seen;
            }
        }

        /// <summary>元の濃さへ戻す。</summary>
        public void Clear() {
            foreach (var row in _rows) {
                row.Key.style.opacity = row.Value.was;
            }
            _rows.Clear();
        }
    }

    /// <summary>上から順に現れて、下から畳まれる箱。開き切った後の高さは中身に任せる(auto)。中身の余白は margin でなく padding で付ける。</summary>
    internal sealed class RevealBox : VisualElement {
        public readonly VisualElement Body;
        private readonly IrocaTween _tween;
        private readonly RowFade _fade;
        private float _k;

        public bool Open { get; private set; }
        /// <summary>高さが変わるたびに呼ぶ。</summary>
        public Action Moving;

        public RevealBox(string bodyClass) {
            AddToClassList("iroca-reveal");
            Body = IrocaParts.Div(bodyClass);
            Body.AddToClassList("iroca-reveal__in");
            Add(Body);
            style.display = DisplayStyle.None;
            _tween = new IrocaTween(this);
            _fade = new RowFade(Body);
        }

        public void Set(bool open, bool animate, Action done = null) {
            if (open == Open) {
                return;
            }
            Open = open;
            float from = _k;
            style.display = DisplayStyle.Flex;
            Float(Body, true);
            _tween.Run(IrocaTween.MaxTravelMs, e => {
                _k = Mathf.Lerp(from, open ? 1f : 0f, e);
                float full = float.IsNaN(Body.layout.height) ? 0f : Body.layout.height, h = OnPixel(full * _k);
                _tween.Ms = IrocaTween.TravelMs(full * ((open ? 1f : 0f) - from));
                style.height = h;
                _fade.Apply(h);
                Moving?.Invoke();
            }, () => {
                _fade.Clear();
                Float(Body, false);
                if (open) {
                    style.height = StyleKeyword.Auto;
                } else {
                    style.display = DisplayStyle.None;
                }
                Moving?.Invoke();
                done?.Invoke();
            }, IrocaTween.Even);
            if (!animate) {
                _tween.Finish();
            }
        }

        /// <summary>画面の画素にそろえた高さ。そろえないと、下に並ぶ物が別々に丸められて、間隔が 1px ずつ揺れる。</summary>
        internal static float OnPixel(float h) {
            float ppp = EditorGUIUtility.pixelsPerPoint;
            return Mathf.Round(h * ppp) / ppp;
        }

        // 動いている間は、中身を絶対配置にする。普通に置くと、中身の高さまで箱の高さに押さえられて、本来の高さが測れない。
        internal static void Float(VisualElement body, bool on) {
            body.style.position = on ? Position.Absolute : Position.Relative;
            body.style.left = body.style.right = body.style.top = on ? 0f : new StyleLength(StyleKeyword.Null);
        }
    }

    /// <summary>
    /// 浮かぶ板を、少しずらした所から薄く現す・消す。しまっている間も display は消さず、画面の外へ置いておく。
    /// 消すと、出すたびに並べ直しと文字の作り直しが起きて、最初の 1 コマが遅れる。
    /// </summary>
    internal sealed class FloatFade {
        private readonly VisualElement _e;
        private readonly Vector2 _from;
        private readonly IrocaTween _tween;
        private float _k;

        public bool On { get; private set; }

        public FloatFade(VisualElement e, Vector2 from) {
            (_e, _from) = (e, from);
            _tween = new IrocaTween(e);
            Stow(true);
        }

        private void Stow(bool on) {
            _e.userData = on ? IrocaParts.Away : null;
            _e.style.translate = on ? new StyleTranslate(new Translate(0f, 20000f)) : new StyleTranslate(StyleKeyword.Null);
        }

        public void Set(bool on, bool animate) {
            if (on == On) {
                return;
            }
            On = on;
            float from = _k;
            _e.userData = null;
            _e.AddToClassList("iroca-ghost");   // 色の欄(IMGUI)は透けないので、薄い間は隠す
            _tween.Run(on ? 160f : 110f, t => {
                _k = Mathf.Lerp(from, on ? 1f : 0f, t);
                _e.style.opacity = _k;
                _e.style.translate = new Translate(_from.x * (1f - _k), _from.y * (1f - _k));
            }, () => {
                _e.RemoveFromClassList("iroca-ghost");
                _e.style.opacity = StyleKeyword.Null;
                Stow(!on);
            });
            if (!animate) {
                _tween.Finish();
            }
        }
    }

    /// <summary>1 つを選ぶ(か、どれも選ばない)ボタンの並び。選んだ印の面が、前の場所から滑って移る。横にも縦にも並べられる。</summary>
    internal sealed class SegmentedBar : VisualElement {
        private readonly VisualElement _thumb = IrocaParts.Div("iroca-seg__thumb");
        private readonly List<(string id, Button button)> _items = new List<(string, Button)>();
        private readonly IrocaTween _tween;
        private Rect _shown;
        private Button _on;
        private const string ThumbOffClass = "iroca-seg__thumb--off";

        public SegmentedBar(string cls) {
            AddToClassList("iroca-seg");
            AddToClassList(cls);
            _thumb.pickingMode = PickingMode.Ignore;
            _thumb.AddToClassList(ThumbOffClass);
            Add(_thumb);
            _tween = new IrocaTween(this);
        }

        /// <summary>その id のボタン(無ければ null)。</summary>
        public Button ButtonOf(string id) {
            foreach (var (key, b) in _items) {
                if (key == id) {
                    return b;
                }
            }
            return null;
        }

        public void Item(string id, Button b) {
            b.AddToClassList("iroca-seg__button");
            _items.Add((id, b));
            Add(b);
            b.RegisterCallback<GeometryChangedEvent>(_ => {
                if (b == _on && !_tween.Running) {
                    Put(Target());
                }
            });
        }

        // 絶対配置の left は枠線の内側から、layout は枠線の外側から数えるので、枠線の分を引く。
        private Rect Target() {
            var r = _on.layout;
            float line = resolvedStyle.borderLeftWidth;
            // 印は枠線の上まで広げる。枠の内側に控えると、上下に並ぶ文字やほかのボタンと、端が数 px だけずれて見える。
            return new Rect(r.x - line * 2f, r.y - line * 2f, r.width + line * 2f, r.height + line * 2f);
        }

        private void Put(Rect r) {
            _shown = r;
            IrocaParts.Put(_thumb, r);
        }

        /// <summary><paramref name="id"/> のボタンを選んだ形にする(その id のボタンが無ければ、どれも選んでいない形)。</summary>
        public void Select(string id, bool animate) {
            Button next = null;
            foreach (var (key, b) in _items) {
                b.EnableInClassList("iroca-button--on", key == id);
                next = key == id ? b : next;
            }
            if (next == _on) {
                return;
            }
            // どれも選んでいなかったなら、滑ってくる元の場所が無い。その場で現す。
            bool appear = _on == null;
            _on = next;
            _thumb.EnableInClassList(ThumbOffClass, next == null);
            if (next == null) {
                _tween.Stop();
                return;
            }
            var from = _shown;
            if (appear || !animate || !(layout.width > 0f)) {
                _tween.Stop();
                if (layout.width > 0f) {
                    Put(Target());
                }
                return;
            }
            _tween.Run(160f, e => Put(IrocaParts.Lerp(from, Target(), e)));
        }
    }

    /// <summary>
    /// 標準の Foldout の中身を、上から順に開き、下から畳む。値・開閉の保存は標準のまま: 標準は値が変わった瞬間に中身を出し入れするので、
    /// その直後(描く前)に高さを前の値へ戻してから動かす。知らせの無い書き込み(状態を写しただけ)では動かさない。
    ///
    /// 中身は切り抜く箱に入れ、動いている間は絶対配置で本来の高さに並べる。中身そのものの高さを変えると、開き切るまで中の行がつぶれて、
    /// 伸びながら下へずれて見える。
    /// </summary>
    internal sealed class FoldMotion {
        private readonly Foldout _foldout;
        private readonly VisualElement _content, _clip;
        private readonly IrocaTween _tween;
        private readonly RowFade _fade;
        private float _k;

        public static void Attach(Foldout foldout) => new FoldMotion(foldout);

        private FoldMotion(Foldout foldout) {
            _foldout = foldout;
            _content = foldout.contentContainer;
            _clip = IrocaParts.Div("iroca-fold__clip");
            foldout.hierarchy.Insert(foldout.hierarchy.IndexOf(_content), _clip);
            _clip.Add(_content);
            _tween = new IrocaTween(foldout);
            _fade = new RowFade(_content);
            foldout.RegisterValueChangedCallback(e => {
                if (e.target == _foldout) {
                    Move(e.newValue);
                }
            });
        }

        private void Move(bool open) {
            if (_foldout.panel == null) {
                return;
            }
            float from = _tween.Running ? _k : open ? 0f : 1f, to = open ? 1f : 0f;
            _content.style.display = DisplayStyle.Flex;
            RevealBox.Float(_content, true);
            _tween.Run(IrocaTween.MaxTravelMs, k => {
                _k = Mathf.Lerp(from, to, k);
                float full = float.IsNaN(_content.layout.height) ? 0f : _content.layout.height, h = RevealBox.OnPixel(full * _k);
                _tween.Ms = IrocaTween.TravelMs(full * (to - from));
                _clip.style.height = h;
                _fade.Apply(h);
            }, () => {
                _fade.Clear();
                RevealBox.Float(_content, false);
                _clip.style.height = StyleKeyword.Null;
                // 動いている間に、値が知らせなしに書き換わっている(取り消しなど)ことがある。
                _content.style.display = _foldout.value ? DisplayStyle.Flex : DisplayStyle.None;
            }, IrocaTween.Even);
        }
    }
}
