// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // ウィンドウ全体へのドラッグ＆ドロップ。テクスチャ（Texture2D）を落とせばそのテクスチャを、マテリアルを落とせばその
    // メインテクスチャを開き、アバターの FBX・Prefab・
    // シーンのオブジェクト（GameObject）を落とせばメッシュ欄で選んだときと同じにメッシュとして使う（欄の上に正確に
    // 落とさなくてよい）。両方一緒に落とされたら、テクスチャを開いてからメッシュを使う。
    //
    // メッシュの FBX・Prefab は、プロジェクトのアセットのまま読む（MeshUvLocator.FromObject）。シーンへ一時的に置く
    // ことはしないので、ウィンドウを閉じても後に残るものは無い。使えるものが落とされていなければ何も横取りしない
    // （ほかの欄のドロップはそのまま働く）。プロジェクトの外の画像ファイルは開けないので、入れ方を知らせる。
    public partial class IrocaWindow {
        // テクスチャを開いた後に使うメッシュ（テクスチャの切り替えは次の Layout で行うので、その後へ回す）。
        [System.NonSerialized] private GameObject _pendingDropMesh;

        // テストが確認の画面を出さずに答える（true = 切り替える）。
        internal static System.Func<bool> DropSwitchConfirmForTests;

        private void RegisterDropTarget(VisualElement root) {
            // 欄(ObjectField)より先に見て、使える物のときだけ引き取る。
            root.RegisterCallback<DragUpdatedEvent>(OnDropUpdated, TrickleDown.TrickleDown);
            root.RegisterCallback<DragPerformEvent>(OnDropPerform, TrickleDown.TrickleDown);
        }

        /// <summary>落とされた物から、開くテクスチャとメッシュにする物を選ぶ（無ければ null）。テクスチャはプロジェクトのアセットだけ。
        /// マテリアルは、メインテクスチャを開く（テクスチャも一緒に落とされたら、そちらを優先する）。</summary>
        internal static void ClassifyDrop(Object[] dropped, out Texture2D texture, out GameObject mesh) {
            texture = null;
            mesh = null;
            if (dropped == null) {
                return;
            }
            Texture2D ofMaterial = null;
            foreach (var o in dropped) {
                if (texture == null && o is Texture2D t && EditorUtility.IsPersistent(t)) {
                    texture = t;
                } else if (mesh == null && o is GameObject go) {
                    mesh = go;
                } else if (ofMaterial == null && o is Material mat) {
                    ofMaterial = MeshUvLocator.EditableSourceOf(MeshUvLocator.MainTexture(mat));
                }
            }
            // メッシュと一緒に落とされたマテリアル(FBX とその中身をまとめて選んだときなど)では、テクスチャを切り替えない。
            if (texture == null && mesh == null) {
                texture = ofMaterial;
            }
        }

        // Unity が読む画像の拡張子（プロジェクトへ入れれば開けるもの）。
        private static readonly string[] s_droppedImageExtensions =
            { ".png", ".jpg", ".jpeg", ".tga", ".psd", ".tif", ".tiff", ".bmp", ".gif", ".exr", ".hdr" };

        /// <summary>エクスプローラーなど、Unity の外から画像ファイルだけが落とされたか（アセットを落としたときは <paramref name="dropped"/> がある）。</summary>
        internal static bool IsExternalImage(Object[] dropped, string[] paths) {
            if ((dropped != null && dropped.Length > 0) || paths == null || paths.Length == 0) {
                return false;
            }
            foreach (var path in paths) {
                bool image = false;
                foreach (var ext in s_droppedImageExtensions) {
                    image |= path != null && path.EndsWith(ext, System.StringComparison.OrdinalIgnoreCase);
                }
                if (!image) {
                    return false;
                }
            }
            return true;
        }

        private void OnDropUpdated(DragUpdatedEvent e) {
            ClassifyDrop(DragAndDrop.objectReferences, out var texture, out var mesh);
            if (texture == null && mesh == null && !IsExternalImage(DragAndDrop.objectReferences, DragAndDrop.paths)) {
                return;
            }
            DragAndDrop.visualMode = IsJobBlockingUI ? DragAndDropVisualMode.Rejected : DragAndDropVisualMode.Copy;
            e.StopPropagation();
        }

        private void OnDropPerform(DragPerformEvent e) {
            ClassifyDrop(DragAndDrop.objectReferences, out var texture, out var mesh);
            bool external = texture == null && mesh == null
                && IsExternalImage(DragAndDrop.objectReferences, DragAndDrop.paths);
            if (texture == null && mesh == null && !external) {
                return;
            }
            e.StopPropagation();
            if (IsJobBlockingUI) {
                return;
            }
            DragAndDrop.AcceptDrag();
            if (external) {
                ShowNotification(new GUIContent(Localization.DropExternalImage));
                return;
            }
            HandleDrop(texture, mesh);
        }

        private void HandleDrop(Texture2D texture, GameObject mesh) {
            var shown = _pendingSourceTextureSet ? _pendingSourceTexture : SourceTexture;
            if (texture != null && texture != shown) {
                if (shown == null) {
                    ApplyDroppedTexture(texture, mesh);
                    return;
                }
                // 確認の画面は、ドロップのイベントが終わってから出す。
                string current = shown.name;
                EditorApplication.delayCall += () => {
                    if (this == null) {
                        return;
                    }
                    bool ok = DropSwitchConfirmForTests?.Invoke() ?? EditorUtility.DisplayDialog(
                        Localization.Confirm, string.Format(Localization.DropSwitchConfirmFormat, current, texture.name),
                        Localization.DropSwitch, Localization.Cancel);
                    if (ok) {
                        ApplyDroppedTexture(texture, mesh);
                    }
                };
                return;
            }
            if (mesh == null) {
                return;
            }
            if (shown == null) {
                ShowNotification(new GUIContent(Localization.DropMeshNeedsTexture));
                return;
            }
            _pendingDropMesh = mesh;
            ApplyPendingDropMesh();
            RequestRepaint();
        }

        private void ApplyDroppedTexture(Texture2D texture, GameObject mesh) {
            _pendingDropMesh = mesh;
            RequestSourceTextureSwitch(texture);
            RequestRepaint();
        }

        // 待たせたメッシュを使う（テクスチャの切り替えの後。切り替えをやめたときや、テクスチャが無いときは捨てる）。
        private void ApplyPendingDropMesh() {
            var mesh = _pendingDropMesh;
            _pendingDropMesh = null;
            if (mesh == null || SourceTexture == null || _maskSection == null) {
                return;
            }
            _maskSection.UseDroppedMesh(mesh);
        }
    }
}
