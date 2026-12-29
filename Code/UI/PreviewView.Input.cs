// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    // PreviewView: プレビュー上の入力処理(ズーム/パン/マスクペイント/FF シード/スポイト)と、
    // 真ソースの参照(スポイトの画素取得・AI 提案と自動調整が共有するキャッシュキー)。
    internal partial class PreviewView {

        /// <param name="maxZoom">ズーム(previewZoom)の上限。全体表示の倍率込みで Draw が決めたもの。</param>
        private void HandlePreviewGlobalInput(float maxZoom) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            // Esc でプレビュー上の一時モード（スポイト／シード指定／マスクのブラシ／AI 提案）を
            // 解除する。以前は各モードのボタンを「もう一度押す」以外に抜ける手段が無く、
            // そのボタンが設定列のスクロール外や別ウィンドウにあると解除できなかった。
            //
            // GetTypeForControl を通さず生の type を見るのは、Passive な controlId では
            // キーイベントが Ignore に落ちるため。e.Use() 後は下の switch が Used を見て
            // 何もしない（control ID の消費順は変えないので IMGUI の整合は保たれる）。
            // エディタ全体の受け手（IrocaWindow.InstallGlobalEscape）があれば、同じ Esc はそちらが処理する。ここでも処理すると、
            // 段に分けた解除（ブラシ → AI の待ち）が 1 回の Esc で 2 段進む。
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && !_host.HandlesEscapeGlobally
                && _host.ClearPreviewInteractionModes()) {
                e.Use();
            }

            switch (e.GetTypeForControl(controlId)) {
                case EventType.ScrollWheel:
                    // 受けるのは枠のどこでも(画像の左右の余白も含む)。画像の上だけにすると、縮んだ画像がカーソルから離れて効かなくなる。
                    StopGlide();
                    if (e.control || EditorGUI.actionKey) {
                        ZoomByScroll(e, maxZoom);
                    } else {
                        // 2 本指のスクロール(とマウスのホイール)は画像を動かす。Shift で横。端に着いていても、ほかの欄へは渡さない。
                        var by = e.shift && Mathf.Approximately(e.delta.x, 0f) ? new Vector2(e.delta.y, 0f) : e.delta;
                        _zoomAnchorAt = -1.0;
                        PanBy(-by * PointsPerScroll);
                        e.Use();
                    }
                    break;
            }
        }

        // スクロール 1 の量で画像を動かす大きさ(1 目盛り = 3 で、Unity のスクロールの欄と同じくらい動く)。
        private const float PointsPerScroll = 18f;

        // 続いているズームの基準: カーソルの位置と、その下にあった画像の点(0〜1)。1 回のピンチの間は最初の点を覚えておく。毎回取り直すと、
        // 画像が枠の端で止められている間に、少しずつ別の点へずれていく。
        [System.NonSerialized] private double _zoomAnchorAt = -1.0;
        [System.NonSerialized] private Vector2 _zoomAnchorMouse, _zoomAnchorPoint;
        private const double ZoomAnchorSeconds = 0.3;
        private const float ZoomAnchorMove = 3f;

        /// <summary>
        /// Ctrl+スクロールと、タッチパッドのピンチ(Ctrl+スクロールとして届く)のズーム。カーソルの下の点を動かさずに拡大・縮小する。
        /// </summary>
        private void ZoomByScroll(Event e, float maxZoom) {
            // Mac は Cmd でも受ける(actionKey。案内の文言は Cmd)。Control+スクロールは OS の画面拡大に取られることがある。
            if (Mathf.Abs(e.delta.y) <= ZoomEpsilon) {
                return;
            }
            float oldZoom = previewZoom;
            double now = EditorApplication.timeSinceStartup;
            bool pinch = _zoomGesture.Next(now, e.delta.y, _host.CanTellPinch, _host.CtrlKey);
            float newZoom = pinch
                ? ZoomSteps.Pinch(oldZoom, e.delta.y, maxZoom, ref _zoomScrollPending, ref _zoomGesture.HeldAtFit)
                : ZoomSteps.Scroll(oldZoom, e.delta.y, maxZoom, ref _zoomScrollPending);
            if (previewTexture != null) {
                // 横並びの右の半分の上では、左の画像の同じ所として扱う(2 枚は同じ所を見せている)。
                var mouse = e.mousePosition;
                if (mouse.x >= LeftPaneWidth) {
                    mouse.x -= LeftPaneWidth;
                }
                if (now - _zoomAnchorAt > ZoomAnchorSeconds || (mouse - _zoomAnchorMouse).magnitude > ZoomAnchorMove) {
                    _zoomAnchorMouse = mouse;
                    _zoomAnchorPoint = ZoomAnchor(ImageRect(oldZoom, ref _pan), mouse);
                }
                _zoomAnchorAt = now;
                if (newZoom != oldZoom) {
                    var pan = _pan;
                    var image = ImageRect(newZoom, ref pan);
                    pan += mouse - (image.position + Vector2.Scale(_zoomAnchorPoint, image.size));
                    ImageRect(newZoom, ref pan);
                    _pan = pan;
                }
            }
            if (newZoom != oldZoom) {
                previewZoom = newZoom;
                // 見えている範囲と倍率が変わるので拡大表示を作り直させる。できるまでは前の切り出しを
                // 新しい倍率で(元の画像の座標の位置に)描き続ける。
                DetailView.OnViewMoved();
                // 倍率の表示もプレビューの見出し行にあるので、プレビューを描いているウィンドウだけを描き直す。
                _host.RequestPreviewRepaint();
            }
            // 倍率が動かなくてもイベントは消費する(刻みに満たない量も含め Ctrl+スクロールはここで完結)。
            e.Use();
        }

        /// <summary>ズームで動かさない点(画像の中の割合)。画像の外のカーソルは近い縁へ丸める。</summary>
        internal static Vector2 ZoomAnchor(Rect image, Vector2 mouse) => new Vector2(
            Mathf.Clamp01((mouse.x - image.x) / image.width), Mathf.Clamp01((mouse.y - image.y) / image.height));

        /// <summary>
        /// プレビューの表示位置を掴んで動かす。
        /// </summary>
        /// <param name="leftDragPans">
        /// 素の左ドラッグをパンに使ってよいか。ブラシ・スポイト・シード指定が左クリックを
        /// 使っている間は false。false でも中ボタンドラッグと Alt+左ドラッグは常にパンになる
        /// （塗っている最中でも表示を動かせるように。2026-09-11 の UX 見直し）。
        /// </param>
        /// <param name="beforeLeftDragPans">
        /// 前後比較の変更前の画像で、素の左ドラッグをパンに使ってよいか。スポイトは変更前でも取れるので、その間は false。
        /// </param>
        /// <param name="canPan">
        /// 新しく掴めるか(画像が枠からはみ出しているか)。false でも毎回呼ぶ: 掴んだままホイールで全体表示まで縮めると、
        /// 離した知らせを受ける所が無くなり、hotControl が残って以降のクリックが効かなくなる。
        /// </param>
        private void HandlePreviewPanInput(Rect previewRect, bool leftDragPans, Rect beforeRect,
            bool beforeLeftDragPans, bool canPan) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            bool isInRect = OverMain(previewRect, e.mousePosition);
            // 横並びの変更前の画像の上。ブラシ・シード指定・右クリックは変更後の画像にしか効かないので、
            // こちらは素の左ドラッグもパンにする(スポイトの間を除く)。
            bool isInBefore = OverBefore(beforeRect, e.mousePosition);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            switch (e.GetTypeForControl(controlId)) {
                case EventType.MouseDown:
                    if (canPan && ((isInRect && IsPanButton(e, leftDragPans))
                                   || (isInBefore && IsPanButton(e, beforeLeftDragPans)))) {
                        GUIUtility.hotControl = controlId;
                        e.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == controlId) {
                        // 「掴んで動かす」操作なので、ドラッグ量と画像の移動量を 1:1 にする(カーソル下に掴んだ点が常にカーソルへ
                        // 追従する)。端の先へは動かさない(PanBy)。
                        PanBy(e.delta);
                        e.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == controlId) {
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;

                case EventType.Repaint:
                    // 「掴めるカーソル」を出すのは素の左ドラッグがパンのときだけ。中ボタン・
                    // Alt は補助操作なので、ブラシのカーソル表示を上書きしない。
                    // マウスが外にある間も足しておく: 道具なしの間は、画像へ入っただけでは描き直さない。
                    if (canPan && leftDragPans) {
                        AddPanCursor(previewRect, MainPane, isInRect);
                    }
                    if (canPan && beforeLeftDragPans && beforeRect.width > 0f) {
                        AddPanCursor(beforeRect, LeftPane, isInBefore);
                    }
                    break;
            }
        }

        // 掴めるカーソルを、画像の見えている所に出す。マウスが上に無い間は、浮かぶ道具が覆う所を除く(道具の上で手のカーソルにしない)。
        private void AddPanCursor(Rect image, Rect pane, bool mouseOver) {
            var area = Intersect(image, pane);
            if (!mouseOver) {
                area = Intersect(area, Rect.MinMaxRect(_cover.x, _cover.y, _frameSize.x - _cover.z, _frameSize.y - _cover.w));
            }
            AddCursorAroundSplit(area, image, MouseCursor.Pan);
        }

        // 2 つの矩形の重なり(重ならなければ大きさ 0)。
        internal static Rect Intersect(Rect a, Rect b) {
            float x = Mathf.Max(a.xMin, b.xMin), y = Mathf.Max(a.yMin, b.yMin);
            return new Rect(x, y, Mathf.Max(0f, Mathf.Min(a.xMax, b.xMax) - x), Mathf.Max(0f, Mathf.Min(a.yMax, b.yMax) - y));
        }

        /// <summary>
        /// このマウス押下をパンの開始として受けるか。
        /// 中ボタンと Alt+左はどのツールとも衝突しないので常に受ける。
        /// </summary>
        private static bool IsPanButton(Event e, bool leftDragPans) {
            if (e.button == 2) {
                return true;   // 中ボタンドラッグ
            }
            if (e.button != 0) {
                return false;
            }
            if (e.alt) {
                return true;           // Alt+左ドラッグ（Unity 慣習に合わせる）
            }
            return leftDragPans;
        }

        // ── 押して離すまでの 1 回のクリック(スポイト・シード指定) ───────────────────
        // 押した瞬間には決めず、離したときに「押した位置」で決める。拡大中に左ドラッグで動かそうとしただけで、狙っていない色が
        // 取られて自動調整まで走っていた。

        /// <summary>画像を 1 回クリックして位置を決める道具。</summary>
        internal enum PickTool { Eyedropper, Seed }

        /// <summary>押してからこれ(pt)より動いたら移動とみなす。タッチパッドのクリックで少しずれても色を取れる大きさ。</summary>
        internal const float PickMoveThreshold = 6f;

        private struct PressedPick {
            public bool Active;
            // 移動に切り替わったか(離しても決めない)。
            public bool Panning;
            // 押したとき Unity が前面にあったか(背面のまま操作する自動の確認では、前面でないことを理由にやめない)。
            public bool AppWasActive;
            public PickTool Tool;
            public string ZoneId;
            public Texture2D Texture;
            public Vector2 Mouse, Uv;
            public int HotId;
        }

        [System.NonSerialized] private PressedPick _pick;
        // 押している間の hotControl に使う ID。武装の有無に依らず毎回発行する(HandleFrameInput)。
        [System.NonSerialized] private int _pickControlId;

        /// <summary>スポイト・シード指定で押している途中か。</summary>
        internal bool PickPressed => _pick.Active;

        // その道具で武装しているゾーンの id(武装していなければ null)。
        private string ArmedZoneId(PickTool tool) {
            if (_host._maskView.maskPaintActive) {
                return null;
            }
            string id = tool == PickTool.Eyedropper ? _host.EyedropperZoneId : _host.SeedPickZoneId;
            return string.IsNullOrEmpty(id) ? null : id;
        }

        // 押したときの武装とテクスチャのままか(Esc・ブラシへの切り替え・テクスチャの切り替えで変わる)。
        private bool PickStillArmed() {
            return _host != null && ReferenceEquals(_pick.Texture, _host.SourceTexture)
                && ArmedZoneId(_pick.Tool) == _pick.ZoneId;
        }

        /// <summary>押した。位置を覚え、離すまでマウスを掴む。</summary>
        internal void BeginPick(PickTool tool, Vector2 uv, Vector2 mouse, int hotId) {
            EndPick();
            GUIUtility.hotControl = hotId;
            _pick = new PressedPick {
                Active = true, Tool = tool, ZoneId = ArmedZoneId(tool), Texture = _host.SourceTexture, Uv = uv, Mouse = mouse,
                HotId = hotId, AppWasActive = UnityEditorInternal.InternalEditorUtility.isApplicationActive,
            };
            EditorApplication.update += WatchPick;
        }

        /// <summary>
        /// 押したまま動いた。画像が枠からはみ出していて、しきい値を超えたら移動に切り替える。収まっているときは動かせないので、
        /// どれだけ動いても離したら決める。
        /// </summary>
        internal void DragPick(Vector2 mouse, Vector2 delta, bool canPan) {
            if (_pick.Panning) {
                PanBy(delta);
            } else if (canPan && (mouse - _pick.Mouse).sqrMagnitude > PickMoveThreshold * PickMoveThreshold) {
                // しきい値までの分も動かし、掴んだ点をカーソルに合わせる。動かせない向き(片側だけはみ出している・もう端)なら、少しずれた
                // クリックのままとする(色も取れず画像も動かない、にしない)。
                _pick.Panning = PanBy(mouse - _pick.Mouse);
            }
        }

        /// <summary>離した。移動していなければ、押した位置で決めて武装を解く。決めたら true。</summary>
        internal bool ReleasePick(int srcW, int srcH) {
            var pick = _pick;
            bool take = pick.Active && !pick.Panning && PickStillArmed();
            // 決めると武装が解けるので、先にマウスを放す。
            EndPick();
            if (!take) {
                return false;
            }
            return pick.Tool == PickTool.Eyedropper ? TakeEyedropperSample(pick.Uv, srcW, srcH) : TakeSeed(pick.Uv);
        }

        /// <summary>押している途中をやめ、マウスを放す(決めない)。押していなければ何もしない。</summary>
        internal void EndPick() {
            if (!_pick.Active) {
                return;
            }
            if (GUIUtility.hotControl == _pick.HotId) {
                GUIUtility.hotControl = 0;
            }
            _pick = default;
            EditorApplication.update -= WatchPick;
        }

        // 押している間だけ、エディタの更新ごとに見る。武装が解けた・Unity が背面へ回った・ジョブが始まったときは、離した知らせを受ける所が
        // 無くなる(このビューが描かれないこともある)。残った hotControl は以降のマウス入力を止めるので、ここで必ず放す。
        internal void WatchPick() {
            if (!_pick.Active) {
                EditorApplication.update -= WatchPick;
                return;
            }
            bool leftApp = _pick.AppWasActive && !UnityEditorInternal.InternalEditorUtility.isApplicationActive;
            if (GUIUtility.hotControl == _pick.HotId && PickStillArmed() && !leftApp && !_host.IsJobBlockingUI) {
                return;
            }
            EndPick();
            if (_host != null) {
                _host.RequestPreviewRepaint();
            }
        }

        /// <summary>押している間の入力。道具の入力より先に呼ぶ(離したら武装が解ける)。</summary>
        private void HandlePressedPick(bool overflowsFrame, int srcW, int srcH) {
            if (!_pick.Active) {
                return;
            }
            if (GUIUtility.hotControl != _pick.HotId || !PickStillArmed()) {
                EndPick();
                return;
            }
            var e = Event.current;
            switch (e.GetTypeForControl(_pick.HotId)) {
                case EventType.MouseDown:
                    // 押している途中の右・中ボタンはやめる合図。左なら、離した知らせを受け取れなかった前の回を閉じ、この後の道具の入力が
                    // 押し直しとして受ける。
                    EndPick();
                    if (e.button != 0) {
                        e.Use();
                        _host.RequestPreviewRepaint();
                    }
                    break;

                case EventType.MouseDrag:
                    DragPick(e.mousePosition, e.delta, overflowsFrame);
                    e.Use();
                    _host.RequestPreviewRepaint();
                    break;

                case EventType.MouseMove:
                    // ボタンを押していない移動が来た = 離した知らせを受け取れなかった。
                    EndPick();
                    _host.RequestPreviewRepaint();
                    break;

                case EventType.MouseUp:
                    if (e.button == 0) {
                        ReleasePick(srcW, srcH);
                        _host.RequestRepaint();
                    }
                    e.Use();
                    break;

                case EventType.Repaint:
                    if (_pick.Panning) {
                        EditorGUIUtility.AddCursorRect(Frame, MouseCursor.Pan);
                    }
                    break;
            }
        }

        /// <summary>
        /// ブラシで塗り始める押下か。Alt+左はパンに譲る。Mac の Control+クリックは右クリックなので塗らない(メニューと一緒に 1 点塗らない)。
        /// </summary>
        internal static bool IsPaintPress(Event e, bool isMac) => e.button == 0 && !e.alt && !(isMac && e.control);

        private void HandlePreviewPaintInput(Rect previewRect) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            bool isInRect = OverMain(previewRect, e.mousePosition);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            var maskView = _host._maskView;

            switch (e.GetTypeForControl(controlId)) {
                case EventType.MouseDown:
                    // Alt+左ドラッグはパンに譲る（塗っている最中でも表示を動かせるように）。
                    // 譲らないと、後段のパン処理へイベントが届く前にここで塗ってしまう。
                    if (isInRect && IsPaintPress(e, ShortcutText.IsMac)) {
                        // マウスを離したイベントを受け取れなかった前のストロークが残っていれば、混ぜずに閉じる。
                        maskView.FinishStroke();
                        maskView.ForgetLastAiClick();
                        GUIUtility.hotControl = controlId;
                        maskView.isPainting = true;
                        maskView._maskStrokeStarted = false;
                        maskView.lastPaintUV = MaskPaintView.NoLastPaintUV;
                        PaintAtScreenPos(e.mousePosition, previewRect);
                        e.Use();
                        // 塗った所を GPU へ上げるのは次の Repaint(TickMaskOverlay)なので、描き直しを頼む。
                        _host.RequestPreviewRepaint();
                    }
                    break;

                case EventType.MouseDrag:
                    if (maskView.isPainting && GUIUtility.hotControl == controlId) {
                        PaintAtScreenPos(e.mousePosition, previewRect);
                        e.Use();
                        // 塗っている間に変わる表示はプレビューの中だけ(本体とマスク編集のウィンドウは、離したときに描き直す)。
                        _host.RequestPreviewRepaint();
                    }
                    break;

                case EventType.MouseUp:
                    if (e.button == 0 && GUIUtility.hotControl == controlId) {
                        GUIUtility.hotControl = 0;
                        maskView.FinishStroke();
                        e.Use();
                        _host.RequestRepaint();
                    }
                    break;

                case EventType.Repaint:
                    // 押す前(マウスを乗せただけ)も出す。塗り始める前に、どこまで塗るかを確かめられるように。
                    // マウスに付いて動くのは HandleHoverRepaint が描き直しを頼むから。
                    // 見比べの線の札の上では出さない(押すと線をつかむ)。塗っている途中なら札の上も塗れるので出す。
                    if (isInRect && (maskView.isPainting || !OverSplitTag(previewRect, e.mousePosition))) {
                        // 実際に塗られる円の直径は、全体表示で (2*brushSize+1) 格子セル。拡大するとその倍率だけ
                        // 小さく塗る(MaskPaintView.BrushRadiusPx)ので、画面上の大きさは拡大率に関係なく一定:
                        // 1 セルの画面上のサイズ(EffectiveZoom)÷ 拡大率(previewZoom)。
                        float brushPixels = (maskView.brushSize * 2f + 1f) * EffectiveZoom / Mathf.Max(1f, previewZoom);
                        // カーソル色は「いま塗ろうとしているマスクの色」を映す（オーバーレイと
                        // 同じ 赤=除外 / 緑=含める）。消しゴムはどちらの種類でも「取り除く」操作
                        // なので中立の白にする。以前は塗る/消すの別を色で表していたため、含める
                        // マスクを塗っている最中に赤いカーソルが出て意味が食い違っていた
                        // （2026-09-11 の UX 見直し）。
                        var cursorColor = maskView.brushEraseMode
                            ? IrocaColors.BrushCursorErase
                            : (maskView.editIncludeLayer
                                ? IrocaColors.BrushCursorInclude
                                : IrocaColors.BrushCursorExclude);
                        DrawBrushCursor(e.mousePosition, brushPixels * 0.5f, cursorColor);
                    }
                    break;
            }
        }

        // ブラシのカーソルの円周の点(使い回し。始点を終点にも入れて閉じる)。
        private const int BrushCursorSegments = 48;
        private static readonly Vector3[] s_brushCursorPoints = new Vector3[BrushCursorSegments + 1];
        // 小さいブラシでも輪が潰れて見えなくならない最小の半径(画面 px)。
        private const float BrushCursorMinRadius = 3f;

        /// <summary>
        /// ブラシのカーソルを、実際に塗る円と同じ形の輪で描く。以前は半透明の四角の塗りで、円で塗るのに形が違い、
        /// カーソルの下の画素も隠れて、どこを塗るのか確かめにくかった。どんな生地の上でも見えるよう、暗い縁を下に敷く
        /// (UV の島の輪郭と同じやり方。IrocaColors.MeshIslandLineShadow)。
        /// </summary>
        private static void DrawBrushCursor(Vector2 center, float radius, Color color) {
            radius = Mathf.Max(BrushCursorMinRadius, radius);
            for (int i = 0; i <= BrushCursorSegments; i++) {
                float a = i * (Mathf.PI * 2f / BrushCursorSegments);
                s_brushCursorPoints[i] = new Vector3(center.x + Mathf.Cos(a) * radius, center.y + Mathf.Sin(a) * radius, 0f);
            }
            var prev = Handles.color;
            Handles.color = IrocaColors.MeshIslandLineShadow;
            Handles.DrawAAPolyLine(4f, s_brushCursorPoints);
            color.a = 1f;
            Handles.color = color;
            Handles.DrawAAPolyLine(2f, s_brushCursorPoints);
            Handles.color = prev;
        }

        /// <param name="armed">
        /// ゾーンカードの「指定」ボタンで武装しているか。true なら対象ゾーンが一意に決まり、
        /// 素のクリックでシードを置いて一発で武装解除する（スポイトと同じ one-shot）。
        /// false のときは従来どおり Shift+クリックで、対象は「マスク編集対象のゾーン、
        /// 無ければ先頭の該当ゾーン」という暗黙の選び方になる。
        /// </param>
        private void HandleFloodFillSeedInput(Rect previewRect, bool armed) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            bool isInRect = OverMain(previewRect, e.mousePosition);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            var zones = _host.Session.zones;
            ColorZone targetZone = null;

            if (armed) {
                // 武装したゾーンへ確実に入れる（enabled は問わない。ユーザーがそのゾーンを
                // 名指ししているので、無効でも値は記録しておき、有効にした時点で使われる）。
                var z = _host.FindZoneById(_host.SeedPickZoneId);
                if (ZoneEdits.AcceptsFloodFillSeed(z)) {
                    targetZone = z;
                }
            } else if (zones != null) {
                int activeZoneIndex = _host._maskView.activeMaskTarget;
                if (activeZoneIndex >= 0 && activeZoneIndex < zones.Count) {
                    var activeZone = zones[activeZoneIndex];
                    if (activeZone.enabled && ZoneEdits.AcceptsFloodFillSeed(activeZone)) {
                        targetZone = activeZone;
                    }
                }
                if (targetZone == null) {
                    for (int i = 0; i < zones.Count; i++) {
                        var zone = zones[i];
                        if (zone == null || !zone.enabled || !ZoneEdits.AcceptsFloodFillSeed(zone)) {
                            continue;
                        }
                        targetZone = zone;
                        break;
                    }
                }
            }

            bool hasFloodFill = targetZone != null;

            switch (e.GetTypeForControl(controlId)) {
                case EventType.MouseDown:
                    // 武装中は素のクリック。武装していないときは、自動アンカリングが既定なので
                    // 通常クリックをパン/検分に温存し、Shift+クリックでのみシードを置く。
                    bool accept = hasFloodFill && e.button == 0 && isInRect && !e.control && !e.alt
                                  && (armed ? !e.shift : e.shift);
                    if (accept) {
                        // 変わるときだけ、書く前に Undo へ記録する（EditingSession.SetFloodFillSeed）。
                        var newSeed = PreviewCoords.ScreenToUv(e.mousePosition, previewRect);
                        if (armed) {
                            // 離したときに決める(TakeSeed)。controlId は掴まない: 武装が解けた後もこのハンドラが
                            // 呼ばれるとは限らず、MouseUp で解放できずに残りうる。
                            BeginPick(PickTool.Seed, newSeed, e.mousePosition, _pickControlId);
                        } else {
                            // Shift+クリック経路は武装が続く＝次のイベントでも必ずここへ来るので、
                            // 従来どおり掴んで MouseUp で解放する。
                            _host.Editing.SetFloodFillSeed(targetZone, newSeed);
                            GUIUtility.hotControl = controlId;
                        }
                        // 値が変わらなくてもイベントは消費する。消さないと後段のパンが
                        // 掴んでしまい、シードを置いたつもりの操作が表示移動になる。
                        e.Use();
                        _host.RequestRepaint();
                    }
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == controlId) {
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;

                case EventType.Repaint:
                    // 武装中はマウスが外にある間も足しておく(画像へ入っただけでは描き直さない)。
                    if (hasFloodFill && !_pick.Panning && (armed || (isInRect && e.shift))) {
                        EditorGUIUtility.AddCursorRect(Intersect(previewRect, MainPane), MouseCursor.Link);
                    }
                    break;
            }
        }

        // シード指定のクリックで決める。一発で武装解除(同じ位置を選び直したときも解除する)。
        private bool TakeSeed(Vector2 uv) {
            var zone = _host.FindZoneById(_host.SeedPickZoneId);
            if (!ZoneEdits.AcceptsFloodFillSeed(zone)) {
                return false;
            }
            _host.Editing.SetFloodFillSeed(zone, uv);
            _host.SeedPickZoneId = null;
            return true;
        }

        // プレビュー上のクリックで、武装中ゾーンのサンプルカラーを実テクスチャ画素から取得する。
        // 一発取得したら自動で武装解除する（one-shot）。取るのは離したとき（TakeEyedropperSample）。マスクペイント中は呼ばれない。
        // 前後比較のときは変更前(左。beforeRect)の画像でも取れる。取るのは元のテクスチャの色なので、変更前の上で選ぶ方が自然。
        private void HandleEyedropperInput(Rect previewRect, int srcW, int srcH, Rect beforeRect = default) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            bool isInRect = OverMain(previewRect, e.mousePosition);
            if (!isInRect && OverBefore(beforeRect, e.mousePosition)) {
                previewRect = beforeRect;
                isInRect = true;
            }
            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            switch (e.GetTypeForControl(controlId)) {
                case EventType.MouseDown:
                    // 素のクリックのみ受ける（修飾キー付きは別操作なので拾わない）。
                    if (e.button == 0 && isInRect && !e.shift && !e.control && !e.alt) {
                        var uv = PreviewCoords.ScreenToUv(e.mousePosition, previewRect);
                        if (SampleTrueSourceColor(uv.x, uv.y, srcW, srcH, out _)) {
                            BeginPick(PickTool.Eyedropper, uv, e.mousePosition, _pickControlId);
                            e.Use();
                            _host.RequestPreviewRepaint();
                        }
                    }
                    break;

                case EventType.Repaint:
                    // 押している間は、離したら取れる色(押した位置の色)を見せる。画像を動かしている間は出さない。
                    if (_pick.Active ? !_pick.Panning : isInRect) {
                        EditorGUIUtility.AddCursorRect(previewRect, MouseCursor.Link);
                        // クリックしたら取れる色の見本。スポイトは 1 画素だけを取るので、縁のなじませた画素や
                        // 線の上をクリックすると狙いと違う色になる。押す前に確かめられるようにする。
                        var hoverUv = _pick.Active ? _pick.Uv : PreviewCoords.ScreenToUv(e.mousePosition, previewRect);
                        if (SampleTrueSourceColor(hoverUv.x, hoverUv.y, srcW, srcH, out Color hover)) {
                            DrawEyedropperSwatch(e.mousePosition, hover);
                        }
                    }
                    break;
            }
        }

        // スポイトのクリックで、その位置の色を取る。取れたら武装を解いて true。
        private bool TakeEyedropperSample(Vector2 uv, int srcW, int srcH) {
            if (!SampleTrueSourceColor(uv.x, uv.y, srcW, srcH, out Color picked)) {
                return false;
            }
            // 「元を表示」のままだと、色を取っても絵が変わらず、効いていないように見える。ほかの見せ方は結果も見えているので替えない。
            if (Mode == PreviewMode.Original) {
                SetMode(PreviewMode.Result);
            }
            if (_host.EyedropperZoneId == IrocaWindow.NewZoneEyedropperId) {
                // ゾーンがまだ無いときの開始操作: ゾーンを作ってこの色を入れる。
                // ゾーンリストの変更はこのイベントの後で適用する（遅延ミューテーション。本体が裏のタブでも作る）。
                // 編集の合図はそのときに出る(EditingSession.AddZoneFromSample)。
                _host.RequestNewZoneFromSample(picked, uv);
            } else {
                // 武装ゾーンは id で解決する（並べ替え・削除で index がずれても正しいゾーンに入る）。
                // 手で調整していないゾーンなら、設定に従って自動調整し直す(IrocaWindow.ApplyEyedropperSample)。
                var zone = _host.FindZoneById(_host.EyedropperZoneId);
                if (zone != null) {
                    _host.ApplyEyedropperSample(zone, picked, uv);
                }
            }
            // one-shot: 取得したら武装解除。
            _host.EyedropperZoneId = null;
            return true;
        }

        // スポイトの見本の大きさと、カーソルからの離れ(画面 px)。
        private const float EyedropperSwatchSize = 28f;
        private const float EyedropperSwatchOffset = 16f;

        // 見本に添える文字(「テクスチャの色」)の書式(暗い下地に白い小さな文字)。
        private static GUIStyle s_eyedropperLabelStyle;
        private const float EyedropperLabelGap = 4f;

        /// <summary>
        /// スポイトのカーソルの右下に、クリックしたら取れる色の見本を描く。枠の右・下の端からはみ出すときは
        /// カーソルの反対側へ置く(拡大中は画像が枠より大きく、枠の外は見えない)。どの色の上でも見えるよう
        /// 黒と白の二重の縁を付ける。見本の横(カーソルと反対の側)に「テクスチャの色」と添える: 見本は元のテクスチャの画素の色で、
        /// プレビューは色替えの結果や「アバターの色」で描くので、カーソルの下と違って見えることがある(点検の D-20)。
        /// </summary>
        private void DrawEyedropperSwatch(Vector2 mouse, Color color) {
            float s = EyedropperSwatchSize, off = EyedropperSwatchOffset;
            var r = new Rect(mouse.x + off, mouse.y + off, s, s);
            var frame = Frame;
            if (r.xMax > frame.xMax) {
                r.x = mouse.x - off - s;
            }
            if (r.yMax > frame.yMax) {
                r.y = mouse.y - off - s;
            }
            EditorGUI.DrawRect(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), Color.black);
            EditorGUI.DrawRect(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), Color.white);
            color.a = 1f;
            EditorGUI.DrawRect(r, color);
            DrawEyedropperSwatchLabel(mouse, r);
        }

        private void DrawEyedropperSwatchLabel(Vector2 mouse, Rect swatch) {
            if (s_eyedropperLabelStyle == null) {
                s_eyedropperLabelStyle = new GUIStyle(EditorStyles.miniLabel) {
                    padding = new RectOffset(3, 3, 1, 1),
                    alignment = TextAnchor.MiddleCenter,
                };
                s_eyedropperLabelStyle.normal.textColor = Color.white;
            }
            var content = TempContent.Of(Localization.EyedropperSwatchLabel, Localization.EyedropperSwatchTooltip);
            Vector2 size = s_eyedropperLabelStyle.CalcSize(content);
            var label = SwatchLabelRect(mouse, swatch, size, Frame);
            EditorGUI.DrawRect(label, new Color(0f, 0f, 0f, 0.75f));
            GUI.Label(label, content, s_eyedropperLabelStyle);
        }

        /// <summary>
        /// 見本に添える札の位置。見本の横(カーソルと反対の側)に置き、枠(<paramref name="frame"/>。幅 0 なら分からない)の横から
        /// はみ出すなら、見本の下(見本がカーソルの上にあれば上)へ、カーソルの側へ伸ばして置く。下に置くと枠の下で字が切れるときは、
        /// カーソルの上へ回す(見本のすぐ上だと、見本より長い札がカーソルの下の点を隠す)。
        /// </summary>
        internal static Rect SwatchLabelRect(Vector2 mouse, Rect swatch, Vector2 size, Rect frame) {
            bool swatchRight = swatch.x > mouse.x;
            var label = new Rect(swatchRight ? swatch.xMax + EyedropperLabelGap : swatch.x - EyedropperLabelGap - size.x,
                swatch.center.y - size.y * 0.5f, size.x, size.y);
            if (frame.width <= 0f || (label.xMin >= frame.xMin && label.xMax <= frame.xMax)) {
                return label;
            }
            label.x = swatchRight ? swatch.xMax + 2f - size.x : swatch.x - 2f;
            if (swatch.y > mouse.y) {
                label.y = swatch.yMax + EyedropperLabelGap;
                if (label.yMax > frame.yMax) {
                    label.y = mouse.y - EyedropperLabelGap - size.y;
                }
            } else {
                label.y = swatch.y - EyedropperLabelGap - size.y;
            }
            // どちらにも入らない小さい枠では、枠の中へ寄せる(字が切れるより、見本に少し重なる方がよい)。
            label.x = Mathf.Clamp(label.x, frame.xMin, Mathf.Max(frame.xMin, frame.xMax - size.x));
            label.y = Mathf.Clamp(label.y, frame.yMin, Mathf.Max(frame.yMin, frame.yMax - size.y));
            return label;
        }

        // カーソルが前の描画でプレビューの上にあったか(出たときに 1 回だけ描き直して、見本・カーソルを消す)。
        [System.NonSerialized] private bool _hoverInside;

        /// <summary>
        /// スポイトの見本とブラシのカーソルを、ボタンを押していないときもマウスに付いて動かす。
        /// エディタのウィンドウはマウスの移動だけでは描き直さないので、プレビューの上で動いたときと出たときに描き直しを頼む。
        /// 移動のイベントを受け取る設定は、このモードの間だけウィンドウがオンにする(IrocaWindow.TrackDeferredPreview)。
        /// </summary>
        /// <param name="previewRect">変更後の画像の矩形。</param>
        /// <param name="beforeRect">変更前の画像の矩形(その上でも見本を出すときだけ。無ければ幅 0)。</param>
        private void HandleHoverRepaint(Rect previewRect, Rect beforeRect) {
            var e = Event.current;
            if (e == null) {
                return;
            }
            // ドラッグも見る: 塗り・移動のどちらでもないドラッグ(右ボタンなど)の間も、輪と見本をマウスに付けて動かす。
            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag) {
                bool inside = OverMain(previewRect, e.mousePosition) || OverBefore(beforeRect, e.mousePosition);
                if (inside || _hoverInside) {
                    _host.RequestPreviewRepaint();
                }
                _hoverInside = inside;
            } else if (e.type == EventType.MouseLeaveWindow && _hoverInside) {
                _hoverInside = false;
                _host.RequestPreviewRepaint();
            }
        }

        /// <summary>
        /// マウスがプレビューを描いている欄(UI Toolkit の IMGUIContainer)から出たときに、殻が呼ぶ。IMGUI のウィンドウだった頃は、
        /// プレビューの外での移動も同じ OnGUI に届いたので HandleHoverRepaint が見本・カーソルを消せたが、欄に分かれた後は
        /// 外での移動は別の欄に届く。出たことを受けて、前の描画の見本・カーソルを消す。
        /// </summary>
        internal void OnPointerLeftPreviewElement() {
            if (!_hoverInside) {
                return;
            }
            _hoverInside = false;
            _host.RequestPreviewRepaint();
        }

        // u,v(0-1, v は下端=0)を実フル解像度ソース画素にマップして色を返す。
        // TrueSource は GetPixels32 と同じ並びで行 0 = 画像下端。取得不能なら false。
        private bool SampleTrueSourceColor(float u, float v, int srcW, int srcH, out Color color) {
            color = Color.white;
            var px = TrueSource;
            if (px == null || srcW <= 0 || srcH <= 0 || px.Length < srcW * srcH) {
                return false;
            }
            // サンプルカラーはマッチング基準(HSV)に使い α は無関係。スウォッチを不透明にするため a=1(規則は Core の ZoneEdits)。
            color = ZoneEdits.SampleColorAt(px, srcW, srcH, u, v);
            return true;
        }

        // 埋め込みキャッシュのキー(PreviewPipeline.SourceCacheKey)。
        // internal: 自動調整の証拠要求(IrocaWindow.AutoTune)が AI 提案と同じキーで
        // SetSource するために使う(別キーだとソース切替扱いになり埋め込みを捨てる)。
        internal string TrueSourceCacheKey() => _pipeline?.SourceCacheKey();

        private void PaintAtScreenPos(Vector2 screenPos, Rect previewRect) {
            var maskView = _host._maskView;
            // ストローク開始時に1度だけ Unity Undo を登録する。
            maskView.BeginStroke();

            var currentUV = ScreenToUvForBrush(screenPos, previewRect);

            // ブラシの半径(マスクの画素単位)。ブラシサイズは全体表示のプレビュー格子セル単位で、拡大すると
            // その倍率だけ小さく塗る(画面上の大きさは変わらない。MaskPaintView.BrushRadiusPx)。
            maskView.EnsureMasks();
            int gridW = previewTexture != null ? previewTexture.width : maskView.maskWidth;
            float radiusPx = maskView.BrushRadiusPx(gridW, previewZoom);
            // 中心が画像からこれより離れたスタンプは、円が画像にかからない(塗る画素が無い)ので飛ばす(UV の単位)。
            float reachU = (radiusPx + 1f) / Mathf.Max(1, maskView.maskWidth);
            float reachV = (radiusPx + 1f) / Mathf.Max(1, maskView.maskHeight);

            if (!float.IsNaN(maskView.lastPaintUV.x)) {
                // 補間ステップは半径の半分(最小 0.5 画素)。UV 距離は正規化空間なので、長辺の画素数で割る
                // (短辺基準だと縦長/横長テクスチャで長辺方向のスタンプ間隔が空いて点線になる)。
                float dist = Vector2.Distance(maskView.lastPaintUV, currentUV);
                int maskLong = Mathf.Max(1, Mathf.Max(maskView.maskWidth, maskView.maskHeight));
                float step = Mathf.Max(0.5f, radiusPx * 0.5f) / maskLong;
                if (dist > step) {
                    int steps = Mathf.CeilToInt(dist / step);
                    for (int i = 1; i < steps; i++) {
                        Vector2 lerped = Vector2.Lerp(maskView.lastPaintUV, currentUV, (float)i / steps);
                        if (StampReachesImage(lerped, reachU, reachV)) {
                            maskView.PaintMask(lerped, radiusPx);
                        }
                    }
                }
            }

            if (StampReachesImage(currentUV, reachU, reachV)) {
                maskView.PaintMask(currentUV, radiusPx);
            }
            maskView.lastPaintUV = currentUV;
            // 直接書き込みしたオーバーレイを GPU へ上げるのは、描く直前に 1 フレーム 1 回(TickMaskOverlay)。
        }

        private static bool StampReachesImage(Vector2 uv, float reachU, float reachV) =>
            uv.x > -reachU && uv.x < 1f + reachU && uv.y > -reachV && uv.y < 1f + reachV;

        /// <summary>
        /// ブラシで塗るときのスクリーン座標 → UV(下原点)。<see cref="PreviewCoords.ScreenToUv"/> と同じ換算で、0〜1 に丸めない。
        /// 丸めると、塗りながら画像の外へ出たブラシの中心が縁へ寄せられ、縁に沿って帯状に塗れていた。円は塗る側
        /// (<see cref="MaskRegionEdit.StampDisk"/>・オーバーレイへの直接書き込み)が画像の中で切るので、中心が外なら重なった所だけ塗る。
        /// PreviewCoords は Core(ハーネスがコンパイルし、視覚レビューの対象になる)なので、丸めない版はここに置く。
        /// 換算を変えるときは PreviewCoords.ScreenToUv と揃える。
        /// </summary>
        private static Vector2 ScreenToUvForBrush(Vector2 screenPos, Rect previewRect) => new Vector2(
            (screenPos.x - previewRect.x) / previewRect.width,
            1f - (screenPos.y - previewRect.y) / previewRect.height);
    }
}
