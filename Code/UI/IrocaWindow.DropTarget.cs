// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // ウィンドウ全体へのドラッグ＆ドロップ。テクスチャ（Texture2D）を落とせばそのテクスチャを開き、アバターの FBX・Prefab・
    // シーンのオブジェクト（GameObject）を落とせばメッシュ欄で選んだときと同じにメッシュとして使う（欄の上に正確に
    // 落とさなくてよい）。両方一緒に落とされたら、テクスチャを開いてからメッシュを使う。
    //
    // メッシュの FBX・Prefab は、プロジェクトのアセットのまま読む（MeshUvLocator.FromObject）。シーンへ一時的に置く
    // ことはしないので、ウィンドウを閉じても後に残るものは無い。使えるものが落とされていなければ何も横取りしない
    // （ほかの欄のドロップはそのまま働く）。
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

        /// <summary>落とされた物から、開くテクスチャとメッシュにする物を選ぶ（無ければ null）。テクスチャはプロジェクトのアセットだけ。</summary>
        internal static void ClassifyDrop(Object[] dropped, out Texture2D texture, out GameObject mesh) {
            texture = null;
            mesh = null;
            if (dropped == null) {
                return;
            }
            foreach (var o in dropped) {
                if (texture == null && o is Texture2D t && EditorUtility.IsPersistent(t)) {
                    texture = t;
                } else if (mesh == null && o is GameObject go) {
                    mesh = go;
                }
            }
        }

        private void OnDropUpdated(DragUpdatedEvent e) {
            ClassifyDrop(DragAndDrop.objectReferences, out var texture, out var mesh);
            if (texture == null && mesh == null) {
                return;
            }
            DragAndDrop.visualMode = IsJobBlockingUI ? DragAndDropVisualMode.Rejected : DragAndDropVisualMode.Copy;
            e.StopPropagation();
        }

        private void OnDropPerform(DragPerformEvent e) {
            ClassifyDrop(DragAndDrop.objectReferences, out var texture, out var mesh);
            if (texture == null && mesh == null) {
                return;
            }
            e.StopPropagation();
            if (IsJobBlockingUI) {
                return;
            }
            DragAndDrop.AcceptDrag();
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
