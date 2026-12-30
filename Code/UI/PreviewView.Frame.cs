// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>プレビューの見せ方。どれか 1 つ。</summary>
    internal enum PreviewMode {
        /// <summary>色を替えた結果だけ。</summary>
        Result,
        /// <summary>線の左に元、右に結果(線を動かして見比べる)。</summary>
        Split,
        /// <summary>元と結果を横に並べる。</summary>
        Side,
        /// <summary>変わっていない所を暗い灰色にする。</summary>
        Diff,
        /// <summary>元の画像。</summary>
        Original,
    }

    // PreviewView: 枠の中のどこに画像を置くか(大きさ・位置・浮かぶ道具を避ける・滑る動き)と、見せ方の切り替え、線での前後比較。
    //
    // スクロールビューは使わない。画像は枠の中に置いた矩形で、ドラッグ・2 本指のスクロールで動かし、画像の端が枠の余白に来る所で止める
    // (枠の外へ出し切れない)。座標はどれも枠の左上を原点にする。
    internal partial class PreviewView {
        // ── 見せ方 ────────────────────────────────────────

        // comparisonMode(横並び)と diffMode は前からある保存名。どちらでもなく下の 2 つも無ければ結果だけ。
        public bool splitMode;
        // 開き直し・再読み込みの後へ持ち越さない(元の画像が出たままだと、色替えが消えたように見える)。
        [System.NonSerialized] public bool originalMode;
        /// <summary>前後比較の線の位置(画像の見えている幅の中の割合)。</summary>
        public float split = 0.5f;

        /// <summary>いまの見せ方。</summary>
        internal PreviewMode Mode => comparisonMode ? PreviewMode.Side : diffMode ? PreviewMode.Diff
            : splitMode ? PreviewMode.Split : originalMode ? PreviewMode.Original : PreviewMode.Result;

        /// <summary>
        /// 見せ方を替える。横並びとの行き来では、変更前と変更後の境(<see cref="DivideX"/>)から 2 枚に開く・1 枚に閉じる(どの画像がどこへ
        /// 移ったかを見失わないように)。ほかは、見比べられるように一瞬で替える。
        /// </summary>
        internal void SetMode(PreviewMode mode) {
            var before = Mode;
            if (mode == before) {
                return;
            }
            bool sideChanges = before == PreviewMode.Side || mode == PreviewMode.Side;
            if (sideChanges) {
                Glide();
            }
            comparisonMode = mode == PreviewMode.Side;
            diffMode = mode == PreviewMode.Diff;
            splitMode = mode == PreviewMode.Split;
            originalMode = mode == PreviewMode.Original;
            if (sideChanges || mode == PreviewMode.Split) {
                // 画像の並び(位置)か、拡大表示に要る切り出し(変更前)が変わる。
                DetailView.OnViewMoved();
            }
            _host.RequestRepaint();
        }

        /// <summary>見せ方のボタンを押した。オンのボタンをもう一度押すと、結果だけの表示に戻る(戻すためのボタンを別に置かない)。</summary>
        internal void ToggleMode(PreviewMode mode) => SetMode(Mode == mode ? PreviewMode.Result : mode);

        // 変更前の画像がまだ無い間は、横並び・線での比較は結果だけを描く。
        private bool SideNow => comparisonMode && rawPreviewTexture != null;
        private bool SplitNow => splitMode && rawPreviewTexture != null;

        // ── 画像の場所 ──────────────────────────────────────

        /// <summary>画像のまわりの余白(ウィンドウのほかの余白と同じ)。</summary>
        internal const float FrameMargin = 12f;

        // 枠の大きさ(プレビューの欄の大きさ)と、枠の左上のウィンドウの中での位置(滑る動きの始まりを、欄が動いても同じ場所から始めるため)。
        [System.NonSerialized] private Vector2 _frameSize;
        [System.NonSerialized] private Vector2 _frameOrigin;
        // 浮かぶ道具が覆っている幅(左・上・右・下)。右と下は画像を重ねない大きさにし、左と上は、避けて置けるときだけ避ける。
        [System.NonSerialized] private Vector4 _cover;
        // 画像を、基準の位置(空きの真ん中)からずらした量。
        [System.NonSerialized] private Vector2 _pan;

        /// <summary>プレビューの欄の大きさと、ウィンドウの中での位置を渡す(描く前に毎回)。</summary>
        internal void SetFrame(Vector2 size, Vector2 origin) {
            _frameSize = size;
            _frameOrigin = origin;
        }

        /// <summary>浮かぶ道具が覆っている幅を渡す(変わったら true)。</summary>
        internal bool SetCover(float left, float top, float right, float bottom) {
            var v = new Vector4(left, top, right, bottom);
            if (v == _cover) {
                return false;
            }
            _cover = v;
            return true;
        }

        internal Rect Frame => new Rect(Vector2.zero, _frameSize);

        // 横並びは、右の道具の分を除いた幅を半分ずつ使う。
        private float LeftPaneWidth => SideNow ? Mathf.Floor((_frameSize.x - _cover.z) * 0.5f) : 0f;

        // 変更後の画像を見せる範囲(横並びでは右の半分)。入力も、この外では受けない。
        private Rect MainPane => new Rect(LeftPaneWidth, 0f, _frameSize.x - LeftPaneWidth, _frameSize.y);
        private Rect LeftPane => new Rect(0f, 0f, LeftPaneWidth, _frameSize.y);

        // 画像 1 枚に使える枠の幅。
        private float PaneWidth => SideNow ? LeftPaneWidth : _frameSize.x;

        /// <summary>全体表示(ズーム 100%)の倍率。右と下の道具と余白を除いた所に、画像全体が収まる最大の倍率。</summary>
        private float ComputeFitScale(int texW, int texH) {
            if (texW <= 0 || texH <= 0) {
                return 1f;
            }
            float right = SideNow ? 0f : _cover.z;
            float w = PaneWidth - right - FrameMargin * 2f, h = _frameSize.y - _cover.w - FrameMargin * 2f;
            return Mathf.Max(MinFitScale, Mathf.Min(w / texW, h / texH));
        }

        /// <summary>
        /// 1 つの向きの、画像の始まりの位置(基準の位置から <paramref name="pan"/> だけずらす。動ける範囲へ収めて返す)。
        /// 画像が、道具に覆われていない所(空き)より小さければ、空きの真ん中に固定する。大きければ、枠の真ん中を基準に、両端が空きの端に来る
        /// 所までしか動かせない。どちらの場合も画像が枠の外へ出ることは無く、大きさが変わっても位置は飛ばない。
        /// </summary>
        internal static float Place(float size, float view, float coverStart, float coverEnd, ref float pan) {
            float a = coverStart + FrameMargin, b = view - coverEnd - FrameMargin - size;
            if (a <= b) {
                pan = 0f;
                return (a + b) * 0.5f;
            }
            float home = Mathf.Clamp((view - size) * 0.5f, b, a);
            pan = Mathf.Clamp(home + pan, b, a) - home;
            return home + pan;
        }

        /// <summary>
        /// 画像の矩形(横並びでは左の画像。右の画像は <see cref="LeftPaneWidth"/> だけ右)。<paramref name="pan"/> は動ける範囲へ収める。
        /// </summary>
        private Rect ImageRect(float zoom, ref Vector2 pan) {
            float w = previewTexture.width * zoom * _fitScale, h = previewTexture.height * zoom * _fitScale;
            float x = Place(w, PaneWidth, _cover.x, SideNow ? 0f : _cover.z, ref pan.x);
            float y = Place(h, _frameSize.y, _cover.y, _cover.w, ref pan.y);
            return new Rect(x, y, w, h);
        }

        // 画像が枠に収まっていない(動かせる)か。
        private bool Overflows(Rect image) =>
            image.width > PaneWidth - _cover.x - (SideNow ? 0f : _cover.z) - FrameMargin * 2f + 0.5f
            || image.height > _frameSize.y - _cover.y - _cover.w - FrameMargin * 2f + 0.5f;

        /// <summary>
        /// 全体表示の倍率を枠の大きさに合わせて更新する。倍率が変わったとき(ウィンドウの大きさ・見せ方・道具の出し入れ)は、見ていた位置を
        /// 保つようにずらした量を同じ比で伸縮し、拡大表示を新しい倍率で作り直させる。
        /// </summary>
        private void UpdateFitScale() {
            float fit = ComputeFitScale(previewTexture.width, previewTexture.height);
            if (Mathf.Abs(fit - _fitScale) <= 1e-4f) {
                return;
            }
            _pan *= fit / _fitScale;
            _fitScale = fit;
            DetailView.MarkViewChanged();
        }

        /// <summary>画像をずらす(動ける範囲の端の先へは動かさない)。動いたら true。</summary>
        internal bool PanBy(Vector2 by) {
            var pan = _pan + by;
            ImageRect(previewZoom, ref pan);
            if ((pan - _pan).sqrMagnitude < 1e-4f) {
                return false;
            }
            _pan = pan;
            DetailView.OnViewMoved();
            _host.RequestPreviewRepaint();
            return true;
        }

        /// <summary>
        /// 高さ <paramref name="columnHeight"/> の列で、正方形の画像を高さいっぱいに全体表示するのに要る列の幅。ホストはこれを目安に
        /// 左右の列を分け、横に広いウィンドウで画像が幅で頭打ちになって下が空くのを防ぐ(2026-11-18)。<paramref name="chromeAbove"/> は
        /// 画像の枠以外(見出しと、仕上がりの列の見出し)の高さ。まだ配置されていなければ(0 以下)0 を返す。テクスチャの縦横比は見ない
        /// (切り替えるたびに設定列の幅が動かないように)。
        /// </summary>
        internal static float ColumnWidthForSquareFit(float columnHeight, float chromeAbove)
            => columnHeight <= 0f || chromeAbove <= 0f ? 0f : Mathf.Max(0f, columnHeight - chromeAbove);

        /// <summary>
        /// 高さ <paramref name="columnHeight"/>・幅 <paramref name="columnWidth"/> の列で、正方形の画像を全体表示したときの辺を、高さで
        /// 決まる辺と幅で決まる辺に分けて返す(下限で丸めない)。
        /// </summary>
        internal static void SquareFitSides(float columnHeight, float columnWidth, float chromeAbove, out float byHeight, out float byWidth) {
            byHeight = columnHeight - chromeAbove - FrameMargin * 2f;
            byWidth = columnWidth - FrameMargin * 2f;
        }

        // ── 滑る動き(「広げる」・横並び・ズームのリセット) ───────────────────

        private const double GlideSeconds = 0.24;
        // 1 コマで進める上限と、1 回の動きで抑えてよい合計(IrocaTween と同じ考え方)。
        private const double GlideStep = 0.034, GlideSpare = 0.08;

        /// <summary>変更前と変更後の並べ方。境の左に変更前、右に変更後を描く。</summary>
        private struct Arrangement {
            /// <summary>変更後の画像と、変更前の画像の矩形。</summary>
            public Rect after, before;
            /// <summary>境の x(<see cref="DivideX"/>)。</summary>
            public float divide;
            /// <summary>横並びの札と、見比べの線の濃さ(0〜1)。</summary>
            public float captions, line;

            public static Arrangement Lerp(in Arrangement a, in Arrangement b, float k) => new Arrangement {
                after = IrocaParts.Lerp(a.after, b.after, k), before = IrocaParts.Lerp(a.before, b.before, k),
                divide = Mathf.Lerp(a.divide, b.divide, k), captions = Mathf.Lerp(a.captions, b.captions, k), line = Mathf.Lerp(a.line, b.line, k),
            };

            public Arrangement MovedBy(Vector2 by) {
                var a = this;
                a.after.position += by;
                a.before.position += by;
                a.divide += by.x;
                return a;
            }
        }

        // 動きの始まりと、最後に描いた並べ方(ウィンドウの座標)。
        [System.NonSerialized] private Arrangement _glideFrom, _shown;
        [System.NonSerialized] private double _glideT = 1.0, _glideAt, _glideLeftOver;

        /// <summary>
        /// 変更前と変更後の境の x(枠の座標)。横並びは枠の真ん中、前後比較は線。1 枚だけの見せ方では画像の端(変更後だけなら左端、変更前だけなら
        /// 右端)にする。こうすると、横並びとの行き来の始まりと終わりが、替える前と替えた後の絵にそのまま重なる(前は境を 0 から動かしていて、
        /// 前後比較から横並びへ替えた瞬間に、線の左が変更後の絵に入れ替わった。2026-12-30 のユーザーの指摘)。
        /// </summary>
        private float DivideX(Rect after) => SideNow ? LeftPaneWidth : SplitNow ? SplitX(after)
            : originalMode && rawPreviewTexture != null ? after.xMax : after.x;

        /// <summary>いま見えている場所から、次の場所まで滑らせる。並べ替えの直前に呼ぶ。</summary>
        internal void Glide() {
            if (!HasFrameForCurrentTexture || _shown.after.width <= 0f) {
                return;
            }
            _glideFrom = _shown;
            _glideT = 0.0;
            _glideAt = -1.0;
            _glideLeftOver = GlideSpare;
        }

        private void StopGlide() => _glideT = 1.0;

        // 動きを進める(描く前に 1 回)。途中なら次のコマも頼む。
        private void TickGlide() {
            if (_glideT >= 1.0) {
                return;
            }
            double now = EditorApplication.timeSinceStartup;
            if (_glideAt >= 0.0) {
                double dt = now - _glideAt;
                double cut = System.Math.Min(System.Math.Max(0.0, dt - GlideStep), _glideLeftOver);
                _glideLeftOver -= cut;
                _glideT = System.Math.Min(1.0, _glideT + (dt - cut) / GlideSeconds);
            }
            _glideAt = now;
            _host.RequestPreviewRepaint();
        }

        // いま描く並べ方(動いている間は、始まりとの間)。描いたものはウィンドウの座標で覚えておく。
        private Arrangement ArrangedNow(Rect after, Rect before) {
            var now = new Arrangement { after = after, before = before, divide = DivideX(after), captions = SideNow ? 1f : 0f, line = SplitNow ? 1f : 0f };
            if (_glideT < 1.0) {
                now = Arrangement.Lerp(_glideFrom.MovedBy(-_frameOrigin), now, IrocaTween.Even((float)_glideT));
            }
            if (Event.current.type == EventType.Repaint) {
                _shown = now.MovedBy(_frameOrigin);
            }
            return now;
        }

        // 境の左に変更前を描く。下に描いた変更後のはみ出しは、地で隠す。masks = 塗っている途中のマスク(描かないなら null)。
        private void DrawBeforeHalf(in Arrangement a, in DetailPlacement detail, MaskPaintView masks) {
            var pane = new Rect(0f, 0f, a.divide, _frameSize.y);
            if (pane.width <= 0f) {
                return;
            }
            GUI.BeginClip(pane);
            EditorGUI.DrawRect(pane, IrocaColors.PreviewStage);
            _renderer.DrawBefore(a.before, detail);
            if (masks != null) {
                _renderer.DrawMasks(a.before, detail, masks);
            }
            GUI.EndClip();
        }

        private static Rect Shift(Rect r, Vector2 by) {
            r.position += by;
            return r;
        }

        // ── 線での前後比較 ───────────────────────────────────

        /// <summary>線をつかんでいるか(浮かぶ道具は、その間だけ薄くする)。</summary>
        internal bool HoldingSplit { get; private set; }

        private const float SplitHitHalf = 9f, SplitTagWidth = 96f, SplitTagHeight = 28f, SplitArrowHalf = 9f;

        // 線の位置。split は画像全体の幅の中の割合なので、拡大・移動しても線は画像の同じ所に付いて動く。その所が枠の外にある間は、
        // 線を見えている端で止める(見えているのは線の片側だけなので、絵は変わらず、線はつかめる)。画素の境目にそろえる(切り抜きの端と合わせる)。
        private float SplitX(Rect image) {
            SplitSpan(image, out float left, out float right);
            float x = Mathf.Clamp(image.x + image.width * split, left, right);
            return Mathf.Round(x * _pixelsPerPoint) / _pixelsPerPoint;
        }

        /// <summary>画面の <paramref name="x"/> へ線を引いたときの割合。見えている幅の外は端にする。internal はテストが見るため。</summary>
        internal static float SplitAt(Rect image, float visibleLeft, float visibleRight, float x) =>
            Mathf.Clamp01((Mathf.Clamp(x, visibleLeft, visibleRight) - image.x) / Mathf.Max(1f, image.width));

        private void SplitSpan(Rect image, out float left, out float right) {
            left = Mathf.Max(image.x, 0f);
            right = Mathf.Max(left + 1f, Mathf.Min(image.xMax, _frameSize.x));
        }

        private Rect SplitTag(Rect image) => SplitTag(image, SplitX(image));

        private Rect SplitTag(Rect image, float line) {
            float top = Mathf.Max(image.y, 0f), bottom = Mathf.Min(image.yMax, _frameSize.y);
            // 線が枠の端にある間も、札は枠の中に残す。
            float x = Mathf.Clamp(line - SplitTagWidth * 0.5f, 0f, Mathf.Max(0f, _frameSize.x - SplitTagWidth));
            return new Rect(x, (top + bottom - SplitTagHeight) * 0.5f, SplitTagWidth, SplitTagHeight);
        }

        private Rect SplitHit(Rect image) => Rect.MinMaxRect(SplitX(image) - SplitHitHalf, Mathf.Max(image.y, 0f),
            SplitX(image) + SplitHitHalf, Mathf.Min(image.yMax, _frameSize.y));

        // 見比べの線の札の上か(ブラシの輪を出さない所)。
        private bool OverSplitTag(Rect image, Vector2 mouse) => SplitNow && SplitTag(image).Contains(mouse);

        /// <summary>
        /// 線と札のどこでつかめるか。スポイト・シード指定の間は、どちらもクリックを取らない(見本を出したまま取れない所を作らない)。
        /// ブラシの間は札だけ(線をまたいで塗れるように)。
        /// </summary>
        internal static bool SplitTakesPress(bool onTag, bool onLine, bool picking, bool painting) =>
            !picking && (onTag || (onLine && !painting));

        /// <summary><paramref name="area"/> にカーソルを足す。線と札の当たりは除く(重ねると、どちらのカーソルになるかが足す順で決まる)。</summary>
        private void AddCursorAroundSplit(Rect area, Rect image, MouseCursor cursor) {
            if (!SplitNow) {
                AddCursor(area, cursor);
                return;
            }
            Rect tag = SplitTag(image), line = SplitHit(image);
            AddCursorBeside(area, area.yMin, tag.yMin, line, cursor);
            AddCursorBeside(area, tag.yMin, tag.yMax, tag, cursor);
            AddCursorBeside(area, tag.yMax, area.yMax, line, cursor);
        }

        // area の top〜bottom の帯のうち、hole の左右。
        private static void AddCursorBeside(Rect area, float top, float bottom, Rect hole, MouseCursor cursor) {
            float h = Mathf.Max(0f, bottom - top);
            AddCursor(Intersect(area, new Rect(area.xMin, top, Mathf.Max(0f, hole.xMin - area.xMin), h)), cursor);
            AddCursor(Intersect(area, new Rect(hole.xMax, top, Mathf.Max(0f, area.xMax - hole.xMax), h)), cursor);
        }

        private static void AddCursor(Rect r, MouseCursor cursor) {
            if (r.width > 0f && r.height > 0f) {
                EditorGUIUtility.AddCursorRect(r, cursor);
            }
        }

        /// <summary>線の入力。ほかの道具より先に受ける(つかめる所は <see cref="SplitTakesPress"/>)。</summary>
        /// <param name="picking">スポイトかシード指定で、画像のクリックを待っているか。</param>
        /// <param name="painting">ブラシの間か。</param>
        private void HandleSplitInput(Rect image, bool picking, bool painting) {
            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            bool over = SplitNow && SplitTakesPress(SplitTag(image).Contains(e.mousePosition),
                SplitHit(image).Contains(e.mousePosition), picking, painting);
            switch (e.GetTypeForControl(id)) {
                case EventType.MouseDown:
                    if (over && e.button == 0 && !e.alt) {
                        GUIUtility.hotControl = id;
                        HoldingSplit = true;
                        _host.OnSplitHoldChanged();
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id) {
                        SplitSpan(image, out float left, out float right);
                        split = SplitAt(image, left, right, e.mousePosition.x);
                        _host.RequestPreviewRepaint();
                        e.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id) {
                        GUIUtility.hotControl = 0;
                        EndSplitHold();
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    // つかんだまま、離した知らせが来なかった(別のウィンドウが前に出たなど)。
                    if (HoldingSplit && GUIUtility.hotControl != id) {
                        EndSplitHold();
                    }
                    if (SplitNow && SplitTakesPress(false, true, picking, painting)) {
                        EditorGUIUtility.AddCursorRect(SplitHit(image), MouseCursor.ResizeHorizontal);
                    }
                    if (SplitNow && SplitTakesPress(true, false, picking, painting)) {
                        EditorGUIUtility.AddCursorRect(SplitTag(image), MouseCursor.ResizeHorizontal);
                    }
                    break;
            }
        }

        // カーソルが、変更後(横並びでは右の半分)・変更前(左の半分)の画像の見えている所の上にあるか。画像は枠や自分の半分より大きいことがある。
        private bool OverMain(Rect image, Vector2 mouse) => image.Contains(mouse) && MainPane.Contains(mouse);
        private bool OverBefore(Rect image, Vector2 mouse) => image.width > 0f && image.Contains(mouse) && LeftPane.Contains(mouse);

        private void EndSplitHold() {
            HoldingSplit = false;
            _host.OnSplitHoldChanged();
        }

        private static Color Faded(Color c, float opacity) => new Color(c.r, c.g, c.b, c.a * opacity);

        private static void DrawChipText(Rect r, string text, float opacity) {
            var prev = GUI.color;
            GUI.color = Faded(prev, opacity);
            GUI.Label(r, text, ChipStyle);
            GUI.color = prev;
        }

        // 線と札。白い線を暗い線ではさむ(白い布の上でも黒い布の上でも見える)。
        private void DrawSplitLine(Rect image, float x, float opacity) {
            float top = Mathf.Max(image.y, 0f), h = Mathf.Min(image.yMax, _frameSize.y) - top;
            EditorGUI.DrawRect(new Rect(x - 2f, top, 4f, h), Faded(IrocaColors.MarkOutline, opacity));
            EditorGUI.DrawRect(new Rect(x - 1f, top, 2f, h), Faded(Color.white, opacity));
            var tag = SplitTag(image, x);
            DrawPlate(tag, opacity);
            var c = tag.center;
            // 真ん中の矢印の左右に 1 つずつ。
            float side = tag.width * 0.5f - SplitArrowHalf;
            DrawChipText(new Rect(tag.x, tag.y, side, tag.height), Localization.PreviewBeforeTag, opacity);
            DrawChipText(new Rect(c.x + SplitArrowHalf, tag.y, side, tag.height), Localization.PreviewAfterTag, opacity);
            var prev = Handles.color;
            Handles.color = Faded(IrocaColors.Ink, opacity);
            Handles.DrawAAPolyLine(2f, new Vector3(c.x - 3f, c.y - 4f), new Vector3(c.x - 7f, c.y), new Vector3(c.x - 3f, c.y + 4f));
            Handles.DrawAAPolyLine(2f, new Vector3(c.x + 3f, c.y - 4f), new Vector3(c.x + 7f, c.y), new Vector3(c.x + 3f, c.y + 4f));
            Handles.color = prev;
        }

        // 横並びの札(元・結果)。見えている画像の左下の角の内側に置く(上の左端には「広げる」の設定が浮かぶ)。
        private void DrawCaption(Rect image, float paneLeft, string text, float opacity) {
            var size = ChipStyle.CalcSize(TempContent.Of(text, ""));
            float left = Mathf.Max(image.x, paneLeft) + 8f, bottom = Mathf.Min(image.yMax, _frameSize.y - _cover.w) - 8f;
            var r = new Rect(left, bottom - 24f, size.x + 16f, 24f);
            DrawPlate(r, opacity);
            DrawChipText(r, text, opacity);
        }

        // 札の地(浮かぶ板と同じ地・枠・角の丸み)。
        private static void DrawPlate(Rect r, float opacity) {
            const float radius = 3f;
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Faded(IrocaColors.Panel, opacity), 0f, radius);
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Faded(IrocaColors.Line, opacity), 1f, radius);
        }

        private static GUIStyle s_messageStyle;
        private static GUIStyle MessageStyle {
            get {
                s_messageStyle ??= new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
                s_messageStyle.normal.textColor = s_messageStyle.hover.textColor = IrocaColors.Ink;
                return s_messageStyle;
            }
        }

        private static GUIStyle s_chipStyle;
        private static GUIStyle ChipStyle {
            get {
                s_chipStyle ??= new GUIStyle(EditorStyles.label) {
                    alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0),
                };
                // 色はスキンで変わる(途中で切り替えられる)ので毎回入れる。
                s_chipStyle.normal.textColor = s_chipStyle.hover.textColor = IrocaColors.Ink;
                return s_chipStyle;
            }
        }
    }
}
