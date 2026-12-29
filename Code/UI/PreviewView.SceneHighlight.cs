// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using Unity.Collections.LowLevel.Unsafe;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// Scene でモデルをクリックした場所(テクスチャ上の位置と、その UV の島)。
    /// <see cref="IrocaWindow"/> が作り、<see cref="PreviewView"/> がプレビューに重ねて描く。
    /// </summary>
    internal sealed class SceneClickHighlight {
        /// <summary>この位置を求めたテクスチャ(別のテクスチャを開いたら描かない)。</summary>
        public Texture2D texture;
        /// <summary>クリックした位置の UV(下原点、0..1)。</summary>
        public Vector2 point;
        /// <summary>島の三角形だけを持つ UV 情報(Tiling / Offset と繰り返しの戻し込み済み)。塗りを作るのに使う。</summary>
        public UvChartSource island;
        /// <summary>島の輪郭(2 点で 1 本、UV 下原点)。</summary>
        public Vector2[] outline;
        /// <summary>表示を始めた時刻(EditorApplication.timeSinceStartup)。塗りを薄めていくのに使う。</summary>
        public double shownAt;
        /// <summary>
        /// 島の塗りの下絵(画素が島の内側か。fillW × fillH、行 0 = 下端)。背景で作っておいたもの。null か寸法が
        /// プレビューと違えば、描くときに作る。
        /// </summary>
        public bool[] fillMask;
        public int fillW, fillH;

        /// <summary>
        /// Scene でクリックした当たり(メッシュの UV・当たったサブメッシュの三角形・当たった三角形・その UV)から作る。
        /// scale / offset は当たったマテリアルのメインテクスチャの Tiling / Offset。島は右クリックの「この島」と同じまとまり
        /// (<see cref="IslandTriangles"/>)。Unity の API に触らない計算(島のチャート分け・輪郭と、fillW × fillH が正なら
        /// その寸法の塗りの下絵)なので、背景のスレッドで呼べる(Scene のクリックでメインスレッドを止めない)。
        /// shownAt は呼び出し側がメインスレッドで入れる。
        /// </summary>
        internal static SceneClickHighlight Compute(Texture2D texture, string name, Vector2[] uv, int[] submeshTriangles,
            int triangle, Vector2 hitUv, Vector2 scale, Vector2 offset, int fillW, int fillH) {
            var tiled = UvChartSource.Tile(hitUv, scale, offset);
            Vector2 point = MeshRaycast.WrapToTexture(tiled, out Vector2 shift);
            var island = new UvChartSource {
                name = name,
                uv = uv,
                triangles = IslandTriangles(uv, submeshTriangles, triangle),
                scale = scale,
                // 繰り返しで戻した分(shift)だけ島もずらし、クリック位置と同じ場所に描く。
                offset = offset - shift,
            };
            var h = new SceneClickHighlight {
                texture = texture,
                point = point,
                island = island,
                outline = MeshPartController.ComputeIslandOutline(new[] { island }),
            };
            if (fillW > 0 && fillH > 0 && island.triangles.Length >= 3) {
                h.fillMask = FillMaskOf(island, fillW, fillH);
                h.fillW = fillW;
                h.fillH = fillH;
            }
            return h;
        }

        /// <summary>島の塗りの下絵(w × h の画素が島の内側か)。Unity の API に触らないので背景でも呼べる。</summary>
        internal static unsafe bool[] FillMaskOf(UvChartSource island, int w, int h) {
            // 島の内側の判定は右クリックの「この島」と同じラスタライズ(画素中心が三角形の内側か)
            using var map = UvChartMap.Build(w, h, new[] { island });
            int* raster = map.Raster;
            var mask = new bool[w * h];
            for (int i = 0; i < mask.Length; i++) {
                mask[i] = raster[i] >= 0;
            }
            return mask;
        }

        /// <summary>
        /// 三角形 hitTriangle と同じ UV の島(<see cref="UvChartMap.ComputeCharts"/> と同じ分け方)に属する
        /// 三角形を、triangles と同じ形式(頂点番号 ×3)で返す。右クリックの「この島」と同じまとまりになる。
        /// </summary>
        internal static int[] IslandTriangles(Vector2[] uv, int[] triangles, int hitTriangle) {
            int[] charts = UvChartMap.ComputeCharts(uv, triangles, out _);
            if ((uint)hitTriangle >= (uint)charts.Length) {
                return new int[0];
            }
            int chart = charts[hitTriangle];
            var list = new List<int>();
            for (int t = 0; t < charts.Length; t++) {
                if (charts[t] != chart) {
                    continue;
                }
                list.Add(triangles[t * 3]);
                list.Add(triangles[t * 3 + 1]);
                list.Add(triangles[t * 3 + 2]);
            }
            return list.ToArray();
        }
    }

    internal partial class PreviewView {
        // 塗りは最初だけ濃く出して目を引き、その後は消して輪郭と目印だけを残す(色の確認の邪魔をしない)。
        private const double SceneFillHoldSeconds = 1.0;
        private const double SceneFillFadeSeconds = 1.0;
        private const float SceneFillAlpha = 0.45f;
        // クリック位置の輪(画面上の大きさで固定。4K の全体表示では 1 テクセルが見えないため)。
        private const float SceneRingRadius = 9f;
        // 拡大中にクリック位置へ寄せるとき、枠の端からこの割合より内側に見えていれば動かさない。
        private const float SceneFocusMargin = 0.1f;

        [System.NonSerialized] private SceneClickHighlight _sceneHighlight;
        // 次の描画で、この UV が見えるようにスクロールする(拡大中だけ)。
        [System.NonSerialized] private Vector2? _pendingFocusUv;
        [System.NonSerialized] private Vector3[] _sceneLineBuffer;
        // 島の塗り(プレビューテクスチャと同じ寸法に描いたもの)。テクスチャを GUI.DrawTexture で重ねると
        // 枠のクリップに確実に従う。拡大するとぼやけるが、くっきりした輪郭を上に描くので場所は読める。
        [System.NonSerialized] private Texture2D _sceneFillTexture;
        [System.NonSerialized] private SceneClickHighlight _sceneFillFor;

        // 背景で求めている Scene クリックの世代。後のクリック・消去・同期の表示が来たら、前の結果は捨てる。
        [System.NonSerialized] private int _sceneHighlightGen;

        /// <summary>Scene でクリックした場所を表示する(拡大中ならそこへスクロールする)。</summary>
        internal void ShowSceneHighlight(SceneClickHighlight highlight) {
            _sceneHighlightGen++;
            _sceneHighlight = highlight;
            _pendingFocusUv = highlight?.point;
        }

        /// <summary>
        /// 島の計算(当たったサブメッシュ全体のチャート分け・輪郭・塗りの下絵)を背景で行い、できたらメインスレッドで
        /// 表示する。以前はクリックの処理の中で同期に求め、塗りは次の描画でチャート分けとラスタライズをもう 1 回していた。
        /// compute には今のプレビューの寸法(塗りの下絵の寸法)を渡す。後のクリック・消去が来たら結果は捨てる。
        /// </summary>
        internal void ShowSceneHighlightLater(System.Func<int, int, SceneClickHighlight> compute) {
            int gen = ++_sceneHighlightGen;
            int fw = previewTexture != null ? previewTexture.width : 0;
            int fh = previewTexture != null ? previewTexture.height : 0;
            var host = _host;
            System.Threading.Tasks.Task.Run(() => compute(fw, fh)).ContinueWith(t => PreviewJobMainThread.Post(() => {
                if (gen != _sceneHighlightGen || host == null) {
                    return;
                }
                if (t.IsFaulted) {
                    IrocaLog.Unexpected(t.Exception?.InnerException ?? t.Exception);
                    return;
                }
                var h = t.Result;
                if (h == null) {
                    return;
                }
                h.shownAt = EditorApplication.timeSinceStartup;
                ShowSceneHighlight(h);
                host.RequestRepaint();
            }), System.Threading.Tasks.TaskScheduler.Default);
        }

        internal void ClearSceneHighlight() {
            _sceneHighlightGen++;
            _sceneHighlight = null;
            _pendingFocusUv = null;
            ReleaseSceneFill();
        }

        private void ReleaseSceneFill() {
            if (_sceneFillTexture != null) {
                Object.DestroyImmediate(_sceneFillTexture);
            }
            _sceneFillTexture = null;
            _sceneFillFor = null;
        }

        /// <summary>島の塗りのテクスチャ(w×h、島の内側だけ色付き)。作れなければ null。</summary>
        private unsafe Texture2D SceneFillTexture(SceneClickHighlight h, int w, int hgt) {
            if (h.island?.triangles == null || h.island.triangles.Length < 3 || w <= 0 || hgt <= 0) {
                return null;
            }
            if (_sceneFillFor == h && _sceneFillTexture != null
                && _sceneFillTexture.width == w && _sceneFillTexture.height == hgt) {
                return _sceneFillTexture;
            }
            ReleaseSceneFill();
            // 背景で作った下絵が今の寸法なら使う(チャート分けとラスタライズをメインスレッドでやり直さない)。
            bool[] mask = h.fillMask != null && h.fillW == w && h.fillH == hgt
                ? h.fillMask
                : SceneClickHighlight.FillMaskOf(h.island, w, hgt);
            var c = IrocaColors.SceneHighlight;
            var on = new Color32((byte)(c.r * 255f), (byte)(c.g * 255f), (byte)(c.b * 255f), 255);
            _sceneFillTexture = new Texture2D(w, hgt, TextureFormat.RGBA32, false) {
                name = TextureSlot.OwnedName("scene highlight"),
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            // テクスチャの生データへ直接書く(プレビューの寸法の管理配列を作らない)。
            var pixels = (Color32*)NativeArrayUnsafeUtility.GetUnsafePtr(_sceneFillTexture.GetRawTextureData<Color32>());
            int count = w * hgt;
            for (int i = 0; i < count; i++) {
                pixels[i] = mask[i] ? on : default;
            }
            _sceneFillTexture.Apply(false, true);
            _sceneFillFor = h;
            return _sceneFillTexture;
        }

        /// <summary>
        /// 拡大中で、クリック位置が枠の中に見えていなければ、そこが枠の中央に来るように画像を動かす。画像を置く前に呼ぶ。
        /// </summary>
        private void ApplyPendingSceneFocus() {
            if (!_pendingFocusUv.HasValue) {
                return;
            }
            var uv = _pendingFocusUv.Value;
            _pendingFocusUv = null;
            var image = ImageRect(previewZoom, ref _pan);
            if (!Overflows(image)) {
                return;   // 全体が見えている(動かす必要が無い)
            }
            var view = new Vector2(PaneWidth, _frameSize.y);
            Vector2 p = PreviewCoords.UvToScreen(uv, image);
            float mx = view.x * SceneFocusMargin, my = view.y * SceneFocusMargin;
            if (p.x >= mx && p.x <= view.x - mx && p.y >= my && p.y <= view.y - my) {
                return;
            }
            PanBy(view * 0.5f - p);
        }

        /// <summary>モードの行が空いているときの中身の種類(<see cref="CurrentIdleHint"/>)。</summary>
        internal enum IdleHint {
            /// <summary>何も出さない(行の高さは保つ)。</summary>
            None,
            /// <summary>Scene でクリックした所が別のテクスチャだった案内と「開く」。</summary>
            SceneOther,
            /// <summary>右クリックの使い方。</summary>
            ContextMenu,
            /// <summary>Scene のクリックの使い方。</summary>
            SceneClick,
        }

        /// <summary>
        /// モードの行が空いているときの中身: 別のテクスチャの部分をクリックした案内(と「開く」。<paramref name="other"/> がその
        /// テクスチャ)か、まだ一度も使っていない操作の使い方。どれも無ければ <see cref="IdleHint.None"/>。
        /// 使い方は、色替えが済んだら右クリック、それまでは Scene のクリック。どちらも一度使えば出ない。
        /// 行はモードが無いときも高さを取っているので、案内を出しても下のプレビューは動かない。
        /// </summary>
        internal IdleHint CurrentIdleHint(out Texture2D other) {
            other = _host != null ? _host.SceneOtherTexture : null;
            if (other != null) {
                return IdleHint.SceneOther;
            }
            // 範囲を直す操作(右クリック)はメニューの奥にあり、マスク編集ウィンドウを開かないと案内が無かった。
            // 色替えが済んで「同じ色の別の所まで変わった」と気づく頃に出す。
            if (_host != null && _host.StepZonesDone && !ContextMenuUsed) {
                return IdleHint.ContextMenu;
            }
            return IrocaWindow.SceneClickUsed ? IdleHint.None : IdleHint.SceneClick;
        }

        /// <summary>案内の「開く」: Scene でクリックした所のテクスチャへ切り替える。</summary>
        internal void OpenSceneOtherTexture() {
            _host?.OpenSceneOtherTexture();
        }

        private const int SceneRingSegments = 32;
        [System.NonSerialized] private static Vector3[] s_sceneRingPoints;

        private static void DrawSceneRing(Vector2 center, float width, Color color) {
            s_sceneRingPoints ??= new Vector3[SceneRingSegments + 1];
            for (int i = 0; i <= SceneRingSegments; i++) {
                float a = i * (2f * Mathf.PI / SceneRingSegments);
                s_sceneRingPoints[i] = new Vector3(center.x + Mathf.Cos(a) * SceneRingRadius,
                                                   center.y + Mathf.Sin(a) * SceneRingRadius, 0f);
            }
            using (new Handles.DrawingScope(color)) {
                Handles.DrawAAPolyLine(width, s_sceneRingPoints);
            }
        }

        /// <summary>
        /// 出してから <paramref name="age"/> 秒たった島の塗りの濃さ(0 = 消えた)。<paramref name="wait"/> は、濃さが変わり始めるまでの秒数
        /// (0 = もう薄め始めている)。
        /// </summary>
        internal static float SceneFillAlphaAt(double age, out double wait) {
            wait = System.Math.Max(0.0, SceneFillHoldSeconds - age);
            return SceneFillAlpha * (1f - Mathf.Clamp01((float)((age - SceneFillHoldSeconds) / SceneFillFadeSeconds)));
        }

        /// <summary>
        /// Scene でクリックした場所を重ねる: 島の塗り(しばらくして消える)・島の輪郭・クリック位置の輪。
        /// 線は Handles、塗りは GUI.DrawTexture で描くので、プレビュー枠の外へははみ出さない(IMGUI のクリップに従う)。
        /// </summary>
        private void DrawSceneHighlightOverlay(Rect previewRect) {
            var h = _sceneHighlight;
            if (h == null || h.texture == null || h.texture != _host.SourceTexture) {
                return;
            }

            GUI.BeginClip(previewRect);
            var local = new Rect(0f, 0f, previewRect.width, previewRect.height);

            double age = EditorApplication.timeSinceStartup - h.shownAt;
            float fillAlpha = SceneFillAlphaAt(age, out double wait);
            if (fillAlpha > 0f && previewTexture != null) {
                var fillTex = SceneFillTexture(h, previewTexture.width, previewTexture.height);
                if (fillTex != null) {
                    var prevColor = GUI.color;
                    GUI.color = new Color(1f, 1f, 1f, fillAlpha);
                    GUI.DrawTexture(local, fillTex, ScaleMode.StretchToFill, true);
                    GUI.color = prevColor;
                }
                // 濃さが変わらない間は、薄め始める時刻に 1 回だけ描き直す。薄めている 1 秒は、描くたびに次のコマを頼む(時刻の予約では
                // 描き直しの間にエディタが眠り、段々に消えて見えた)。変わるのはプレビューの塗りの濃さだけなので、プレビューを描いている
                // ウィンドウだけを描く。
                if (wait > 0) {
                    _host.RequestRepaintAfter(wait);
                } else {
                    _host.RequestPreviewRepaint();
                }
            } else if (_sceneFillTexture != null) {
                ReleaseSceneFill(); // 消し終わったら手放す
            }

            if (h.outline != null && h.outline.Length >= 2) {
                DrawUvSegments(h.outline, local, ref _sceneLineBuffer, IrocaColors.SceneHighlight);
            }

            // 目印は明るい生地でも暗い生地でも見えにくくならないよう、暗い縁取りの上に本体を重ねる(ほかの目印と同じ方針)。
            // 輪は折れ線で描く(Handles.DrawWireDisc の太さ指定は 3D 用で、GUI の座標では崩れる)。
            Vector2 center = PreviewCoords.UvToScreen(h.point, local);
            DrawSceneRing(center, 4f, new Color(0f, 0f, 0f, 0.6f));
            DrawSceneRing(center, 2f, IrocaColors.SceneHighlight);
            EditorGUI.DrawRect(new Rect(center.x - 2f, center.y - 2f, 4f, 4f), new Color(0f, 0f, 0f, 0.6f));
            EditorGUI.DrawRect(new Rect(center.x - 1f, center.y - 1f, 2f, 2f), IrocaColors.SceneHighlight);

            GUI.EndClip();
        }
    }
}
