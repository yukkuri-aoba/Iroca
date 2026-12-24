// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    // PreviewView: プレビュー上の入力処理(ズーム/パン/マスクペイント/FF シード/スポイト)と、
    // 真ソースの参照(スポイトの画素取得・AI 提案と自動調整が共有するキャッシュキー)。
    internal partial class PreviewView {

        /// <param name="maxZoom">ズーム(previewZoom)の上限。全体表示の倍率込みで Draw が決めたもの。</param>
        private void HandlePreviewGlobalInput(Rect previewRect, float maxZoom) {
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
                    // 受けるのは枠の見えている範囲(縮小した画像の左右の余白も含む)。画像の上だけにすると、枠の端で縮小したときに
                    // 画像がカーソルから離れ、そのまま逆へ回しても効かなかった。
                    if (_previewFrameScreenRect.width > 0f ? InPreviewFrame(e.mousePosition) : previewRect.Contains(e.mousePosition)) {
                        ZoomByScroll(e, previewRect, e.mousePosition, maxZoom);
                    }
                    break;

            }
        }

        /// <summary>
        /// Ctrl+スクロールのズーム。<paramref name="previewRect"/> は画像の矩形(前後比較では 2 枚をまたぐ)、
        /// <paramref name="mouse"/> はそれと同じ座標のカーソルの位置(画像の外なら、いちばん近い縁を基準にする)。
        /// </summary>
        private void ZoomByScroll(Event e, Rect previewRect, Vector2 mouse, float maxZoom) {
            // Mac は Cmd でも受ける(actionKey。案内の文言は Cmd)。Control+スクロールは OS の画面拡大に取られることがある。
            if (!(e.control || EditorGUI.actionKey) || Mathf.Abs(e.delta.y) <= ZoomEpsilon) {
                return;
            }
            // スクロール量を蓄積し、閾値ぶんたまるごとに 1 ストップだけ進める。
            // 拡大↔縮小で向きが変わったら蓄積をリセットし、逆方向の繰り越しが
            // 残って一瞬反対に動くのを防ぐ（即応性を保つ）。
            if (_zoomScrollAccum != 0f && Mathf.Sign(e.delta.y) != Mathf.Sign(_zoomScrollAccum)) {
                _zoomScrollAccum = 0f;
            }
            _zoomScrollAccum += e.delta.y;

            // 閾値を超えたぶんのストップ数。端数は次イベントへ繰り越す。
            int steps = (int)(_zoomScrollAccum / ZoomScrollStepThreshold);
            if (steps != 0) {
                _zoomScrollAccum -= steps * ZoomScrollStepThreshold;

                float oldZoom = previewZoom;
                // 上スクロール(delta.y<0 ⇒ steps<0)で拡大。
                bool zoomIn = steps < 0;
                int count = Mathf.Abs(steps);
                float newZoom = oldZoom;
                for (int i = 0; i < count; i++) {
                    newZoom = StepZoom(newZoom, zoomIn, maxZoom);
                }

                if (previewTexture != null && Mathf.Abs(newZoom - oldZoom) > 0.0001f) {
                    // 全体表示(100%)以下でも、枠の下限高で止まる低いウィンドウでは
                    // ビューポートが画像より小さいことがある。画像が収まるときだけ
                    // スクロールを原点へ戻す(アンカー補正の残差が残ると枠からずれたまま
                    // 直せない)。収まらないときはスクロール位置が正当なのでアンカー補正で
                    // 追従させる(その間はパンも 100% 以下で有効になる)。
                    int panels = PanelCount;
                    float dispW = previewTexture.width * newZoom * _fitScale * panels
                        + (panels - 1) * IrocaConsts.Preview.PanelSpacing;
                    float dispH = previewTexture.height * newZoom * _fitScale;
                    bool fitsViewport = newZoom <= 1f + ZoomEpsilon &&
                        dispW <= DetailView.lastViewportW + 1f &&
                        dispH <= DetailView.lastViewportH + 1f;
                    if (fitsViewport) {
                        _previewScrollPos = Vector2.zero;
                    } else {
                        // カーソルの下の点を動かさない。画像は枠の左右中央に置くので
                        // (Draw 参照)、枠より狭いあいだは左の余白もズームで変わる。
                        // その差も足さないと、全体表示から拡大した瞬間に余白の分だけ横へ飛ぶ。
                        var pad = GUI.skin.scrollView.padding;
                        float oldOffsetX = previewRect.x - pad.left;
                        float newOffsetX = Mathf.Max(0f,
                            (DetailView.lastViewportW - pad.horizontal - dispW) * 0.5f);
                        Vector2 mouseInImage = ZoomAnchor(previewRect, mouse, previewTexture.width * oldZoom * _fitScale, panels);
                        _previewScrollPos += mouseInImage * (newZoom / oldZoom - 1f);
                        _previewScrollPos.x += newOffsetX - oldOffsetX;
                        _previewScrollPos.x = Mathf.Max(0f, _previewScrollPos.x);
                        _previewScrollPos.y = Mathf.Max(0f, _previewScrollPos.y);
                    }
                }

                previewZoom = newZoom;
                // 見えている範囲と倍率が変わるので拡大表示を作り直させる。できるまでは前の切り出しを
                // 新しい倍率で(元の画像の座標の位置に)描き続ける。
                DetailView.OnViewMoved();
                // 倍率の表示もプレビューの見出し行にあるので、プレビューを描いているウィンドウだけを描き直す。
                _host.RequestPreviewRepaint();
            }

            // ストップが動かなくてもイベントは消費し、外側スクロールビューが
            // 動かないようにする（蓄積中も含め Ctrl+スクロールはここで完結）。
            e.Use();
        }

        /// <summary>
        /// ズームで動かさない点の、画像の左上からの距離のうち倍率で伸びる分。画像の外のカーソルは近い縁へ丸める。前後比較の 2 枚の間の
        /// 間隔は倍率で伸びないので除く(除かないと、2 枚目の上で拡大するたびに見ていた点がカーソルから離れていく)。
        /// </summary>
        /// <param name="panelWidth">1 枚の画像の今の幅。</param>
        internal static Vector2 ZoomAnchor(Rect imageRect, Vector2 mouse, float panelWidth, int panels) {
            var p = new Vector2(Mathf.Clamp(mouse.x - imageRect.x, 0f, imageRect.width),
                                Mathf.Clamp(mouse.y - imageRect.y, 0f, imageRect.height));
            if (panels > 1) {
                p.x -= Mathf.Clamp(p.x - panelWidth, 0f, IrocaConsts.Preview.PanelSpacing);
            }
            return p;
        }

        /// <summary>
        /// 枠の外(縮小すると枠も画像の高さまで縮むので、その下に空いた所)の Ctrl+スクロール。枠のスクロールビューの中では、枠の外の
        /// 入力は届かない(切り抜きの外になる)ので、閉じた後に受ける。Ctrl なしのスクロールは使わない(列のスクロールへ渡す)。
        /// </summary>
        private void HandleZoomOutsideFrame(Rect previewRect, float maxZoom) {
            var e = Event.current;
            if (e.type != EventType.ScrollWheel || !GUI.enabled) {
                return;
            }
            var frame = GUILayoutUtility.GetLastRect();
            if (frame.Contains(e.mousePosition)) {
                return;
            }
            ZoomByScroll(e, previewRect, e.mousePosition - frame.position + _previewScrollPos, maxZoom);
        }

        // カーソルがプレビューの枠の見えている範囲にあるか(枠をまだ測っていない初回は、あるとみなす)。拡大中は画像が枠より大きく、枠の
        // 外でも座標はスクロールの中へ写されるので、画像の矩形だけでは見えていない所と区別できない。
        private bool InPreviewFrame(Vector2 mouse) =>
            _previewFrameScreenRect.width <= 0f || _previewFrameScreenRect.Contains(GUIUtility.GUIToScreenPoint(mouse));

        // カーソルが画像の見えている所の上にあるか。
        private bool OverVisibleImage(Rect imageRect, Vector2 mouse) => imageRect.Contains(mouse) && InPreviewFrame(mouse);

        // プレビューの枠の見えている範囲(今の GUI の座標。まだ測っていなければ幅 0)。
        private Rect PreviewFrameInGui() =>
            _previewFrameScreenRect.width > 0f ? GUIUtility.ScreenToGUIRect(_previewFrameScreenRect) : default;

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
        private void HandlePreviewPanInput(Rect previewRect, bool leftDragPans, Rect beforeRect = default,
            bool beforeLeftDragPans = true) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            bool isInRect = previewRect.Contains(e.mousePosition);
            // 前後比較の変更前の画像の上。ブラシ・シード指定・右クリックは変更後の画像にしか効かないので、
            // こちらは素の左ドラッグもパンにする(スポイトの間を除く)。
            bool isInBefore = beforeRect.width > 0f && beforeRect.Contains(e.mousePosition);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            switch (e.GetTypeForControl(controlId)) {
                case EventType.MouseDown:
                    if ((isInRect && IsPanButton(e, leftDragPans)) || (isInBefore && IsPanButton(e, beforeLeftDragPans))) {
                        GUIUtility.hotControl = controlId;
                        e.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == controlId) {
                        // 「掴んで動かす」操作なので、ドラッグ量と画像の移動量を 1:1 にする。
                        // _previewScrollPos はコンテンツ座標(=ズーム後の displayW/H 空間)で持ち、
                        // この単位は画面ピクセルと等価。よって e.delta(画面 px)をそのまま引けば、
                        // カーソル下に掴んだ点が常にカーソルへ追従する（ズーム倍率に依らず一定）。
                        // 以前は e.delta に previewZoom を掛けて「1 ストロークで全幅横断」を狙って
                        // いたが、高ズームほど画像がカーソルの何倍も飛んで感度が高すぎたため廃止。
                        // 端の先へは書かない(書くと次の描画でスクロールビューが端へ戻し、表示が動かないのに
                        // 端を越えて動かし続ける間ずっと拡大表示を作り直させていた)。
                        var scroll = _previewScrollPos - e.delta;
                        scroll.x = Mathf.Clamp(scroll.x, 0f, _previewScrollMax.x);
                        scroll.y = Mathf.Clamp(scroll.y, 0f, _previewScrollMax.y);
                        e.Use();
                        if (scroll != _previewScrollPos) {
                            _previewScrollPos = scroll;
                            // パンで見えている範囲が変わるので拡大表示を作り直させる。
                            DetailView.OnViewMoved();
                            // 動くのはプレビューの中だけ。切り出しているときに本体のウィンドウ全体を描き直さない。
                            _host.RequestPreviewRepaint();
                        }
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
                    if (isInRect && leftDragPans) {
                        EditorGUIUtility.AddCursorRect(previewRect, MouseCursor.Pan);
                    }
                    if (beforeRect.width > 0f && beforeLeftDragPans) {
                        EditorGUIUtility.AddCursorRect(beforeRect, MouseCursor.Pan);
                    }
                    break;
            }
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

        private void HandlePreviewPaintInput(Rect previewRect) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            bool isInRect = previewRect.Contains(e.mousePosition);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            var maskView = _host._maskView;

            switch (e.GetTypeForControl(controlId)) {
                case EventType.MouseDown:
                    // Alt+左ドラッグはパンに譲る（塗っている最中でも表示を動かせるように）。
                    // 譲らないと、後段のパン処理へイベントが届く前にここで塗ってしまう。
                    if (e.button == 0 && isInRect && !e.alt) {
                        // マウスを離したイベントを受け取れなかった前のストロークが残っていれば、混ぜずに閉じる。
                        maskView.FinishStroke();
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
                    if (OverVisibleImage(previewRect, e.mousePosition)) {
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

            bool isInRect = previewRect.Contains(e.mousePosition);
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
                        _host.Editing.SetFloodFillSeed(targetZone, newSeed);
                        if (armed) {
                            // 一発で武装解除（同じ位置を選び直したときも解除する）。
                            // ★ここで hotControl を取ってはいけない★。武装が解けた次のイベントでは
                            // このハンドラが呼ばれないことがあり（AI 提案が武装していると呼ばれない）、
                            // MouseUp で解放できずに残る。残った hotControl は以降のマウス入力を
                            // すべて Ignore に落とすため、ウィンドウが固まったように見える。
                            // クリック 1 回で完結する操作なのでマウスを掴み続ける必要もない。
                            _host.SeedPickZoneId = null;
                        } else {
                            // Shift+クリック経路は武装が続く＝次のイベントでも必ずここへ来るので、
                            // 従来どおり掴んで MouseUp で解放する。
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
                    if (hasFloodFill && isInRect && (armed || e.shift)) {
                        EditorGUIUtility.AddCursorRect(previewRect, MouseCursor.Link);
                    }
                    break;
            }
        }

        // プレビュー上のクリックで、武装中ゾーンのサンプルカラーを実テクスチャ画素から取得する。
        // 一発取得したら自動で武装解除する（one-shot）。マスクペイント中は呼ばれない。
        // 前後比較のときは変更前(左。beforeRect)の画像でも取れる。取るのは元のテクスチャの色なので、変更前の上で選ぶ方が自然。
        private void HandleEyedropperInput(Rect previewRect, int srcW, int srcH, Rect beforeRect = default) {
            Event e = Event.current;
            if (e == null) {
                return;
            }

            if (beforeRect.width > 0f && !previewRect.Contains(e.mousePosition) && beforeRect.Contains(e.mousePosition)) {
                previewRect = beforeRect;
            }
            bool isInRect = previewRect.Contains(e.mousePosition);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            switch (e.GetTypeForControl(controlId)) {
                case EventType.MouseDown:
                    // 素のクリックのみ受ける（修飾キー付きは別操作なので拾わない）。
                    if (e.button == 0 && isInRect && !e.shift && !e.control && !e.alt) {
                        var uv = PreviewCoords.ScreenToUv(e.mousePosition, previewRect);
                        if (SampleTrueSourceColor(uv.x, uv.y, srcW, srcH, out Color picked)) {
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
                            // ★hotControl は取らない★。武装解除後は次のイベントでこのハンドラが
                            // 呼ばれないため、MouseUp で解放できずに残る。残った hotControl は以降の
                            // マウス入力を Ignore に落とす。これまでは、呼ばれなくなったぶん後続の
                            // ハンドラへ同じ ID が回り、そちらの MouseUp が偶然解放していただけで、
                            // 呼び出し順を変えると壊れる作りだった（2026-09-11）。
                            // クリック 1 回で完結する操作なのでマウスを掴む必要もない。
                            _host.EyedropperZoneId = null;
                            e.Use();
                            _host.RequestRepaint();
                        }
                    }
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == controlId) {
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;

                case EventType.Repaint:
                    if (OverVisibleImage(previewRect, e.mousePosition)) {
                        EditorGUIUtility.AddCursorRect(previewRect, MouseCursor.Link);
                        // クリックしたら取れる色の見本。スポイトは 1 画素だけを取るので、縁のなじませた画素や
                        // 線の上をクリックすると狙いと違う色になる。押す前に確かめられるようにする。
                        var hoverUv = PreviewCoords.ScreenToUv(e.mousePosition, previewRect);
                        if (SampleTrueSourceColor(hoverUv.x, hoverUv.y, srcW, srcH, out Color hover)) {
                            DrawEyedropperSwatch(e.mousePosition, hover);
                        }
                    }
                    break;
            }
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
            if (_previewFrameScreenRect.width > 0f) {
                Vector2 screenMax = GUIUtility.GUIToScreenPoint(new Vector2(r.xMax, r.yMax));
                if (screenMax.x > _previewFrameScreenRect.xMax) {
                    r.x = mouse.x - off - s;
                }
                if (screenMax.y > _previewFrameScreenRect.yMax) {
                    r.y = mouse.y - off - s;
                }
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
            var label = SwatchLabelRect(mouse, swatch, size, PreviewFrameInGui());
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
        private void HandleHoverRepaint(Rect previewRect) {
            var e = Event.current;
            if (e == null) {
                return;
            }
            if (e.type == EventType.MouseMove) {
                bool inside = OverVisibleImage(previewRect, e.mousePosition);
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
