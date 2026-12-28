// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 0→1 へ、終わりに向けてゆっくりになる動き。途中で次の動きが始まったら、今の位置から続ける(呼ぶ側が今の値を始まりにする)。
    /// 高さや位置は auto を含む USS の transition では動かせないので、これで動かす。色と回転は USS の transition に任せる。
    /// </summary>
    internal sealed class IrocaTween {
        // 重い処理で 1 コマが長くなったとき、そこで動きが飛ばないように、進みを 1 コマ StepMs までに抑える。
        // ただし抑えるのは 1 回の動きで合わせて SpareMs まで。どのコマも遅いとき(CPU がふさがっているとき)に抑え続けると、動きが間延びする。
        private const float StepMs = 34f, SpareMs = 80f;

        // 動きを進める間隔(秒)。UI Toolkit の schedule は約 10ms ごとで、60Hz の画面(16.7ms)では 1 コマに 1 回分と 2 回分が混ざり、
        // 移動量が 18・7・11・7px のように行き来してがたついて見える。細かく進めれば、どのコマにも直前の位置が出る(2026-12-29)。
        // 描くのが間に合わないときは、描き終わるたびに進む。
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

        public void Run(float ms, Action<float> step, Action done = null) {
            (_step, _done, _ms, _t, _spare, _last) = (step, done, ms, 0f, SpareMs, -1);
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
                _step(1f - Mathf.Pow(1f - _t, 3f));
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
            if (Active.Remove(this) && !AnyRunning) {
                UiMotion.Ended();
            }
        }
    }

    /// <summary>上から順に現れて、下から畳まれる箱。開き切った後の高さは中身に任せる(auto)。中身の余白は margin でなく padding で付ける。</summary>
    internal sealed class RevealBox : VisualElement {
        public const float Ms = 180f;
        public readonly VisualElement Body;
        private readonly IrocaTween _tween;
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
        }

        public void Set(bool open, bool animate, Action done = null) {
            if (open == Open) {
                return;
            }
            Open = open;
            float from = _k;
            style.display = DisplayStyle.Flex;
            Float(true);
            _tween.Run(Ms, e => {
                _k = Mathf.Lerp(from, open ? 1f : 0f, e);
                float ppp = EditorGUIUtility.pixelsPerPoint, h = Body.layout.height;
                style.height = float.IsNaN(h) ? 0f : Mathf.Round(h * _k * ppp) / ppp;
                Moving?.Invoke();
            }, () => {
                Float(false);
                if (open) {
                    style.height = StyleKeyword.Auto;
                } else {
                    style.display = DisplayStyle.None;
                }
                Moving?.Invoke();
                done?.Invoke();
            });
            if (!animate) {
                _tween.Finish();
            }
        }

        // 動いている間は、中身を絶対配置にする。普通に置くと、中身の高さまで箱の高さに押さえられて、本来の高さが測れない。
        private void Float(bool on) {
            Body.style.position = on ? Position.Absolute : Position.Relative;
            Body.style.left = Body.style.right = Body.style.top = on ? 0f : new StyleLength(StyleKeyword.Null);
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

    /// <summary>1 つを選ぶボタンの並び。選んだ印の面が、前の場所から滑って移る。横にも縦にも並べられる。</summary>
    internal sealed class SegmentedBar : VisualElement {
        private readonly VisualElement _thumb = IrocaParts.Div("iroca-seg__thumb");
        private readonly List<(string id, Button button)> _items = new List<(string, Button)>();
        private readonly IrocaTween _tween;
        private Rect _shown;
        private Button _on;

        public SegmentedBar(string cls) {
            AddToClassList("iroca-seg");
            AddToClassList(cls);
            _thumb.pickingMode = PickingMode.Ignore;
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

        public void Select(string id, bool animate) {
            Button next = null;
            foreach (var (key, b) in _items) {
                b.EnableInClassList("iroca-button--on", key == id);
                next = key == id ? b : next;
            }
            if (next == null || next == _on) {
                return;
            }
            bool first = _on == null;
            _on = next;
            var from = _shown;
            if (first || !animate || !(layout.width > 0f)) {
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
    /// </summary>
    internal sealed class FoldMotion {
        private readonly Foldout _foldout;
        private readonly VisualElement _content;
        private readonly IrocaTween _tween;

        public static void Attach(Foldout foldout) => new FoldMotion(foldout);

        private FoldMotion(Foldout foldout) {
            _foldout = foldout;
            _content = foldout.contentContainer;
            // 切り抜きは動く間だけでなく、いつも掛けておく(切り替えたコマで中身が増えると、その部品が切り抜かれずに残る。iroca-window.uss の
            // .iroca-zone-card__clip)。
            _content.style.overflow = Overflow.Hidden;
            _tween = new IrocaTween(foldout);
            foldout.RegisterValueChangedCallback(e => {
                if (e.target == _foldout) {
                    Move(e.newValue);
                }
            });
        }

        // 中身の本来の高さ。箱の高さに押さえられて縮まないようにして測る。
        private float NaturalHeight() {
            float h = 0f;
            foreach (var child in _content.Children()) {
                if (child.resolvedStyle.display != DisplayStyle.None && child.resolvedStyle.position != Position.Absolute && !float.IsNaN(child.layout.yMax)) {
                    h = Mathf.Max(h, child.layout.yMax + child.resolvedStyle.marginBottom);
                }
            }
            return h + _content.resolvedStyle.paddingBottom;
        }

        private void Move(bool open) {
            if (_foldout.panel == null) {
                return;
            }
            float now = _content.layout.height;
            float from = _tween.Running ? _content.style.height.value.value : open || float.IsNaN(now) ? 0f : now;
            foreach (var child in _content.Children()) {
                child.style.flexShrink = 0f;
            }
            _content.style.display = DisplayStyle.Flex;
            _tween.Run(RevealBox.Ms, k => _content.style.height = Mathf.Lerp(from, open ? NaturalHeight() : 0f, k), () => {
                _content.style.height = StyleKeyword.Null;
                // 動いている間に、値が知らせなしに書き換わっている(取り消しなど)ことがある。
                _content.style.display = _foldout.value ? DisplayStyle.Flex : DisplayStyle.None;
            });
        }
    }
}
