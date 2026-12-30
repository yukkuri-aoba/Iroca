// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>SVG の path と同じ書き方の線画。Unity の Painter2D で描くので、画像ファイルが要らず、色は文字の色に従う。</summary>
    internal sealed class IrocaIcon : VisualElement {
        public const string UssClass = "iroca-icon";

        private readonly List<(char cmd, float[] args)> _path;
        private readonly Rect _box = new Rect(0, 0, 16, 16);

        private static readonly Dictionary<string, string> s_paths = new Dictionary<string, string> {
            ["hand"] = "M3 5h10M3 8h10M3 11h10",
            ["pip"] = "M10 3l3 3M12.5 1.5l2 2l-3 3l-2 -2zM9 5L3 11l-1 3l3 -1l6 -6",
            ["plus"] = "M8 3v10M3 8h10",
            ["more"] = "M3 8h.8M7.6 8h.8M12.2 8h.8",
            ["x"] = "M4 4l8 8M12 4l-8 8",
            ["res"] = "M2.5 2.5h11v11h-11zM2.5 11l3.5 -3.5l2.5 2.5l2 -2l3 3",
            ["cmp"] = "M8 1.5v13M5.5 4h-3v8h3M10.5 4h3v8h-3",
            ["side"] = "M1.5 4h5.5v8h-5.5zM9 4h5.5v8h-5.5z",
            ["dif"] = "M5 7h6M8 4v6M5 12.5h6",
            ["src"] = "M1.5 8Q4.2 4 8 4M8 4Q11.8 4 14.5 8M14.5 8Q11.8 12 8 12M8 12Q4.2 12 1.5 8M7.5 8h1",
            ["full"] = "M9.5 2.5h4v4M6.5 13.5h-4v-4M13.5 2.5l-4.5 4.5M2.5 13.5l4.5 -4.5",
            ["back"] = "M13 7H9V3M3 9h4v4M9 7l4.5 -4.5M7 9l-4.5 4.5",
            ["again"] = "M13 8Q13 3 8 3Q3 3 3 8Q3 13 8 13Q10.2 13 11.7 11.6M13 4.2V8H9.4",
            ["lr"] = "M5.5 5l-3 3l3 3M10.5 5l3 3l-3 3",
            ["ups"] = "M1.5 5h3.5v6h-3.5zM6.3 5h3.5v6h-3.5zM11 5h3.5v6h-3.5z",
        };

        public const string LogoPath = "M101 -464Q59 -464 30 -494Q0 -523 0 -565Q0 -607 30 -636Q59 -666 101 -666Q143 -666 173 -636Q203 -607 203 -565Q203 -523 173 -494Q143 -464 101 -464ZM102 -444Q144 -444 174 -414Q203 -384 203 -342V-95Q203 -53 174 -24Q144 6 102 6Q60 6 30 -24Q0 -53 0 -95V-342Q0 -384 30 -414Q60 -444 102 -444ZM526 -481Q568 -481 598 -451Q627 -421 627 -379Q627 -337 598 -308Q568 -278 526 -278Q505 -278 492 -264Q480 -249 480 -228V-89Q480 -47 450 -17Q420 13 378 13Q336 13 306 -17Q277 -47 277 -89V-377Q277 -419 306 -449Q336 -479 378 -479Q390 -479 404 -475Q440 -467 467 -473Q497 -481 526 -481ZM930 13Q828 13 755 -60Q682 -133 682 -236Q682 -338 755 -411Q828 -484 930 -484Q1033 -484 1106 -411Q1179 -338 1179 -236Q1179 -133 1106 -60Q1033 13 930 13ZM930 -281Q911 -281 898 -268Q885 -255 885 -236Q885 -217 898 -204Q911 -190 930 -190Q949 -190 962 -204Q976 -217 976 -236Q976 -255 962 -268Q949 -281 930 -281ZM1492 14Q1389 14 1316 -59Q1243 -132 1243 -235Q1243 -339 1316 -412Q1389 -484 1492 -484Q1585 -484 1655 -424Q1690 -394 1690 -347Q1690 -310 1666 -281Q1635 -246 1589 -246Q1551 -246 1523 -271Q1510 -282 1492 -282Q1473 -282 1460 -268Q1446 -255 1446 -235Q1446 -216 1460 -202Q1473 -188 1492 -188Q1510 -188 1523 -200Q1551 -224 1589 -224Q1635 -224 1666 -189Q1690 -161 1690 -123Q1690 -77 1655 -46Q1585 14 1492 14ZM2156 -472Q2198 -472 2228 -442Q2258 -413 2258 -371V-101Q2258 -59 2228 -29Q2198 1 2156 1Q2138 1 2124 -5Q2112 -9 2100 -5Q2056 12 2009 12Q1907 12 1834 -60Q1761 -133 1761 -236Q1761 -339 1834 -412Q1907 -484 2009 -484Q2059 -484 2104 -465Q2111 -462 2122 -466Q2139 -472 2156 -472ZM2009 -190Q2028 -190 2042 -204Q2055 -217 2055 -236Q2055 -255 2042 -268Q2028 -281 2009 -281Q1990 -281 1977 -268Q1964 -255 1964 -236Q1964 -217 1977 -204Q1990 -190 2009 -190Z";

        public IrocaIcon(string name) {
            _path = Parse(s_paths[name]);
            AddToClassList(UssClass);
            pickingMode = PickingMode.Ignore;
            generateVisualContent += Draw;
        }

        private static List<(char, float[])> Parse(string d) {
            var need = new Dictionary<char, int> { ['m'] = 2, ['l'] = 2, ['h'] = 1, ['v'] = 1, ['q'] = 4, ['z'] = 0 };
            var list = new List<(char, float[])>();
            foreach (Match m in Regex.Matches(d, @"([A-Za-z])([^A-Za-z]*)")) {
                char c = m.Groups[1].Value[0];
                var nums = Regex.Matches(m.Groups[2].Value, @"-?\d*\.?\d+");
                int n = need[char.ToLowerInvariant(c)];
                var a = new float[n];
                for (int i = 0; i < n; i++) {
                    a[i] = float.Parse(nums[i].Value, CultureInfo.InvariantCulture);
                }
                list.Add((c, a));
            }
            return list;
        }

        private void Draw(MeshGenerationContext ctx) {
            var r = contentRect;
            float k = Mathf.Min(r.width / _box.width, r.height / _box.height);
            if (!(k > 0f)) {
                return;
            }
            var off = new Vector2(r.x + (r.width - _box.width * k) * 0.5f, r.y + (r.height - _box.height * k) * 0.5f);
            Vector2 P(Vector2 v) => off + (v - _box.position) * k;
            var p = ctx.painter2D;
            p.strokeColor = resolvedStyle.color;
            p.lineWidth = 1.5f * k;
            p.lineCap = LineCap.Round;
            p.lineJoin = LineJoin.Round;
            p.BeginPath();
            Vector2 cur = Vector2.zero, start = Vector2.zero;
            foreach (var (cmd, a) in _path) {
                bool rel = char.IsLower(cmd);
                var b = rel ? cur : Vector2.zero;
                switch (char.ToLowerInvariant(cmd)) {
                    case 'm': cur = start = b + new Vector2(a[0], a[1]); p.MoveTo(P(cur)); break;
                    case 'l': cur = b + new Vector2(a[0], a[1]); p.LineTo(P(cur)); break;
                    case 'h': cur = new Vector2(b.x + a[0], cur.y); p.LineTo(P(cur)); break;
                    case 'v': cur = new Vector2(cur.x, b.y + a[0]); p.LineTo(P(cur)); break;
                    case 'q':
                        var c = b + new Vector2(a[0], a[1]);
                        cur = b + new Vector2(a[2], a[3]);
                        p.QuadraticCurveTo(P(c), P(cur));
                        break;
                    case 'z': cur = start; p.ClosePath(); break;
                }
            }
            p.Stroke();
        }

        /// <summary>輪郭を折れ線にする(曲線は 12 に分ける)。</summary>
        public static List<List<Vector2>> Flatten(string path) {
            var all = new List<List<Vector2>>();
            List<Vector2> now = null;
            Vector2 cur = Vector2.zero;
            foreach (var (cmd, a) in Parse(path)) {
                var b = char.IsLower(cmd) ? cur : Vector2.zero;
                switch (char.ToLowerInvariant(cmd)) {
                    case 'm': all.Add(now = new List<Vector2>()); cur = b + new Vector2(a[0], a[1]); break;
                    case 'l': cur = b + new Vector2(a[0], a[1]); break;
                    case 'h': cur = new Vector2(b.x + a[0], cur.y); break;
                    case 'v': cur = new Vector2(cur.x, b.y + a[0]); break;
                    case 'q':
                        Vector2 p0 = cur, p1 = b + new Vector2(a[0], a[1]), p2 = b + new Vector2(a[2], a[3]);
                        for (int i = 1; i < 12; i++) {
                            float s = i / 12f;
                            now.Add((1 - s) * (1 - s) * p0 + 2 * s * (1 - s) * p1 + s * s * p2);
                        }
                        cur = p2;
                        break;
                    case 'z': continue;
                }
                now.Add(cur);
            }
            return all;
        }
    }

    /// <summary>
    /// ロゴ。画面の画素の数ちょうどの絵を、輪郭から面積の割合で作る(2022.3 の Painter2D の塗りは縁がなめらかにならず、小さい穴の縁が欠けた)。
    /// 色は USS の -unity-background-image-tint-color。続けて 10 回クリックすると、いま直しているゾーンの色に染まる(<see cref="Dye"/>)。隠し要素なのでツールチップは付けない(ユーザー判断)。
    /// </summary>
    internal sealed class IrocaLogo : VisualElement {
        public const string UssClass = "iroca-logo";

        private const int Rows = 8;   // 1 画素を縦に分ける数(横は面積をそのまま求める)
        private static readonly Rect Box = new Rect(0, -666, 2258, 680);
        private Texture2D _tex;
        private Color? _dye;
        private const int Clicks = 10;   // 染め始めるまでのクリックの数
        private const double ClickGap = 1.0;   // 次のクリックまでにこの秒数が空いたら数え直す
        private int _count;
        private double _clickedAt;

        /// <summary>クリックで「ゾーンの色に染める」を切り替えた状態。色そのものは <see cref="Dye"/> で持ち主が当てる。</summary>
        public bool Dyeing { get; private set; }

        /// <summary><see cref="Dyeing"/> が切り替わった。</summary>
        public event System.Action DyeingChanged;

        public IrocaLogo() {
            AddToClassList(UssClass);
            RegisterCallback<ClickEvent>(_ => Click());
            RegisterCallback<GeometryChangedEvent>(_ => Build());
            // 外して付け直したとき、大きさが同じなら GeometryChangedEvent は来ない(絵は外すときに捨てている)。
            RegisterCallback<AttachToPanelEvent>(_ => Build());
            RegisterCallback<DetachFromPanelEvent>(_ => UnityEngine.Object.DestroyImmediate(_tex));
        }

        // 続けて 10 回で染め始め、染めている間は 1 回で戻る。
        private void Click() {
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            _count = now - _clickedAt > ClickGap ? 1 : _count + 1;
            _clickedAt = now;
            if (!Dyeing && _count < Clicks) {
                return;
            }
            _count = 0;
            Dyeing = !Dyeing;
            DyeingChanged?.Invoke();
        }

        /// <summary>ロゴをこの色にする(null は USS の色に戻す)。前と同じなら触らない。</summary>
        public void Dye(Color? color) {
            if (_dye == color) {
                return;
            }
            _dye = color;
            style.unityBackgroundImageTintColor = color.HasValue ? new StyleColor(color.Value) : new StyleColor(StyleKeyword.Null);
        }

        private void Build() {
            float ppp = UnityEditor.EditorGUIUtility.pixelsPerPoint;
            int w = Mathf.RoundToInt(layout.width * ppp), h = Mathf.RoundToInt(layout.height * ppp);
            if (w <= 0 || h <= 0 || (_tex != null && _tex.width == w && _tex.height == h)) {
                return;
            }
            float k = Mathf.Min(w / Box.width, h / Box.height);
            var shapes = IrocaIcon.Flatten(IrocaIcon.LogoPath);
            var xs = new List<float>();
            var cover = new float[w];   // 1 行分の、輪郭の内側が占める割合
            UnityEngine.Object.DestroyImmediate(_tex);
            _tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            var pixels = _tex.GetRawTextureData<Color32>();
            for (int line = 0; line < h; line++) {
                System.Array.Clear(cover, 0, w);
                for (int sub = 0; sub < Rows; sub++) {
                    float y = Box.y + (line + (sub + 0.5f) / Rows) / k;
                    xs.Clear();
                    foreach (var s in shapes) {
                        for (int i = 0; i < s.Count; i++) {
                            Vector2 a = s[i], b = s[(i + 1) % s.Count];
                            if ((a.y <= y) != (b.y <= y)) {
                                xs.Add((a.x + (y - a.y) / (b.y - a.y) * (b.x - a.x) - Box.x) * k);
                            }
                        }
                    }
                    xs.Sort();
                    for (int i = 0; i + 1 < xs.Count; i += 2) {
                        for (int x = Mathf.Max(0, (int)xs[i]); x < w && x < xs[i + 1]; x++) {
                            cover[x] += Mathf.Max(0f, Mathf.Min(xs[i + 1], x + 1f) - Mathf.Max(xs[i], x)) / Rows;
                        }
                    }
                }
                // 画素の並びは下の行から。
                for (int x = 0; x < w; x++) {
                    pixels[(h - 1 - line) * w + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(cover[x]) * 255f));
                }
            }
            _tex.Apply(false);
            style.backgroundImage = _tex;
        }
    }

    /// <summary>
    /// ウィンドウの部品の小物。部品は Unity 標準の見た目のまま使い、余白と高さだけを USS(iroca-theme.uss)でそろえる
    /// (例外は、ゾーンのオン・オフのスイッチだけ)。
    /// </summary>
    internal static class IrocaParts {
        public const string FoldClass = "iroca-fold", TriangleClass = "iroca-triangle", SwitchClass = "iroca-switch";

        /// <summary>しまってある部品の印(userData に付ける)。消さずに画面の外か、重ねた面の下に置いてある。</summary>
        public const string Away = "away";

        /// <summary>見えている部品か(しまってある・畳んである箱の中でないか)。</summary>
        public static bool Seen(VisualElement e) {
            for (; e != null; e = e.parent) {
                if (e.userData as string == Away || e.resolvedStyle.display == DisplayStyle.None) {
                    return false;
                }
            }
            return true;
        }

        public static VisualElement Div(string cls, params VisualElement[] children) {
            var e = new VisualElement();
            foreach (string c in cls.Split(' ')) {
                e.AddToClassList(c);
            }
            foreach (var c in children) {
                e.Add(c);
            }
            return e;
        }

        /// <summary>絶対配置の要素を矩形に置く。</summary>
        public static void Put(VisualElement e, Rect r) {
            e.style.left = r.x;
            e.style.top = r.y;
            e.style.width = r.width;
            e.style.height = r.height;
        }

        public static Rect Lerp(Rect a, Rect b, float k) => new Rect(Vector2.Lerp(a.position, b.position, k), Vector2.Lerp(a.size, b.size, k));

        /// <summary>チェックボックスの名前(印の右の文字)を写す(前と同じなら触らない)。</summary>
        public static void SetText(Toggle toggle, string text) {
            if (toggle.text != text) {
                toggle.text = text;
            }
        }

        /// <summary>
        /// 標準のチェックボックスを、スイッチの形にする(ゾーンのオン・オフだけに使う)。値・キーボードの操作・通知は標準のまま。つまみの位置と
        /// 色は USS の :checked が決めるので、値を写す側(SetValueWithoutNotify)は何も呼ばなくてよい。
        /// </summary>
        public static Toggle AsSwitch(Toggle toggle) {
            toggle.AddToClassList(SwitchClass);
            var track = toggle.Q(className: Toggle.checkmarkUssClassName);
            track.AddToClassList(SwitchClass + "__track");
            // 標準の印は、オン・選んだとき・押したときで絵が替わる。どの絵も出さない。
            track.style.backgroundImage = StyleKeyword.None;
            var knob = Div(SwitchClass + "__knob");
            knob.pickingMode = PickingMode.Ignore;
            track.Add(knob);
            return toggle;
        }

        /// <summary>折りたたみの開閉を動かす(中身の高さは <see cref="FoldMotion"/>、三角の回転は USS)。</summary>
        public static Foldout DressFoldout(Foldout foldout) {
            foldout.AddToClassList(FoldClass);
            var head = foldout.Q<Toggle>(className: Foldout.toggleUssClassName);
            head.AddToClassList(FoldClass + "__head");
            var mark = head.Q(className: Toggle.checkmarkUssClassName);
            mark.AddToClassList(FoldClass + "__mark");
            // 標準の印は、開いたとき・選んだとき・押したときで絵が替わる。回すのは 1 枚の絵なので、標準の絵は出さず、中に置いた三角を回す。
            mark.style.backgroundImage = StyleKeyword.None;
            mark.Add(Div(TriangleClass));
            foldout.contentContainer.AddToClassList(FoldClass + "__content");
            FoldMotion.Attach(foldout);
            return foldout;
        }

    }

    /// <summary>絵(と文字)のボタン。標準の Button は、文字と中の要素を並べられない(重なる)ので、文字も中の要素にする。</summary>
    internal sealed class IconButton : Button {
        private readonly Label _caption;

        public IconButton(string icon, System.Action clicked, string classes = "") : base(clicked) {
            AddToClassList("iroca-button--content");
            foreach (string c in classes.Split(' ')) {
                if (c.Length > 0) {
                    AddToClassList(c);
                }
            }
            Add(new IrocaIcon(icon));
            _caption = new Label { pickingMode = PickingMode.Ignore };
            _caption.AddToClassList("iroca-button__caption");
            _caption.AddToClassList("iroca-button__caption--after");
            _caption.style.display = DisplayStyle.None;
            Add(_caption);
        }

        /// <summary>ボタンの文字(中の Label が持つ)。</summary>
        public override string text {
            get => _caption != null ? _caption.text : "";
            set {
                // 親のコンストラクターからも呼ばれる(まだ中の要素が無い)。
                if (_caption != null) {
                    _caption.text = value;
                    _caption.style.display = string.IsNullOrEmpty(value) ? DisplayStyle.None : DisplayStyle.Flex;
                }
            }
        }
    }

    /// <summary>
    /// 色の帯の半分の面。上は色のまま、下は白い文字が読める濃さまで、境目を見せずに濃くする(USS にグラデーションは無い)。
    /// 1 枚の絵で描く。色の面の上に濃い面を重ねると、板ごと薄く現れる間、重なった所だけ濃く見える。
    /// </summary>
    internal sealed class ColorBandFill : VisualElement {
        private const int Rows = 54, Hold = 21, Ramp = 15;   // 帯の高さと、下から数えて濃いままの高さ・なじませる高さ
        private Texture2D _tex;
        private Color _color;

        public ColorBandFill(string cls) {
            AddToClassList(cls);
            pickingMode = PickingMode.Ignore;
            RegisterCallback<DetachFromPanelEvent>(_ => UnityEngine.Object.DestroyImmediate(_tex));
        }

        /// <summary>色の面を消す(まだ色を決めていない)。</summary>
        public new void Clear() {
            if (_tex != null) {
                style.backgroundImage = StyleKeyword.Null;
                UnityEngine.Object.DestroyImmediate(_tex);
            }
        }

        public void Show(Color c) {
            c.a = 1f;
            if (_tex != null && c == _color) {
                return;
            }
            _color = c;
            if (_tex == null) {
                _tex = new Texture2D(1, Rows, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                style.backgroundImage = _tex;
            }
            float shade = ShadeFor(c);
            for (int up = 0; up < Rows; up++) {
                float k = 1f - shade * Mathf.SmoothStep(1f, 0f, (up + 0.5f - Hold) / Ramp);
                _tex.SetPixel(0, up, new Color(c.r * k, c.g * k, c.b * k));
            }
            _tex.Apply(false);
            MarkDirtyRepaint();
        }

        private static float Luminance(Color c) {
            var l = c.linear;
            return 0.2126f * l.r + 0.7152f * l.g + 0.0722f * l.b;
        }

        /// <summary>
        /// 白い文字がコントラスト比 4.5 で読めるように、地の色へ重ねる黒の濃さ(0〜1)。暗い色では 0 で、明るい色ほど無段階に濃くなる。
        /// (文字の色のほうを白から黒へ無段階に動かすと、中間の明るさのどこかで地の色と同じになって読めなくなる)
        /// </summary>
        public static float ShadeFor(Color c) {
            const float MaxLuminance = 1.05f / 4.5f - 0.05f;
            if (Luminance(c) <= MaxLuminance) {
                return 0f;
            }
            float lo = 0f, hi = 1f;
            for (int i = 0; i < 12; i++) {
                float mid = (lo + hi) * 0.5f;
                if (Luminance(new Color(c.r * (1f - mid), c.g * (1f - mid), c.b * (1f - mid))) > MaxLuminance) {
                    lo = mid;
                } else {
                    hi = mid;
                }
            }
            return hi;
        }
    }
}
