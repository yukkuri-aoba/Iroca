// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// 「マウスのボタンを押したままか」(IrocaWindow.PointerHeld)が UI Toolkit のスライダーのドラッグも数えること。UI Toolkit の
    /// 操作要素は IMGUI の hotControl を立てず、パネルのポインタを捕捉する。hotControl だけを見ていたので、ゾーンカードと加工設定の
    /// スライダーを UI Toolkit にした後、ドラッグ中のプレビューが概要段で追従せず、離すまで変わらなかった(2026-12-11)。
    /// スライダーのつまみ(dragger)は押すとポインタを捕捉し、離すと放す。ここでは捕捉と解放を直に起こす(画面の無い batchmode では
    /// 要素の位置が決まらず、座標で押せない)。本物のドラッグの経路は入力のシナリオ(slider_drag_preview)で見る。
    /// </summary>
    public class PointerHeldTests {
        private EditorWindow _panelHost;
        private Slider _slider;
        private VisualElement _dragger;

        [SetUp]
        public void SetUp() {
            GUIUtility.hotControl = 0;
            _panelHost = ScriptableObject.CreateInstance<EditorWindow>();
            // 画面なしの batchmode(-nographics)では、ウィンドウを出す・閉じるたびに Unity が描く先が無いことを Console にエラーで出す。
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
            _panelHost.Show();
            _slider = new Slider(0f, 1f);
            _panelHost.rootVisualElement.Add(_slider);
            _dragger = _slider.Q(className: BaseSlider<float>.draggerUssClassName);
            Assert.IsNotNull(_slider.panel, "テストの前提: スライダーがパネルに付いている");
            Assert.IsNotNull(_dragger, "テストの前提: つまみがある");
        }

        [TearDown]
        public void TearDown() {
            if (_dragger != null && _dragger.panel != null && _dragger.HasPointerCapture(PointerId.mousePointerId)) {
                _dragger.ReleasePointer(PointerId.mousePointerId);
            }
            if (_panelHost != null) {
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                    LogAssert.ignoreFailingMessages = true;
                }
                _panelHost.Close();
                _panelHost = null;
            }
        }

        [Test]
        public void SliderDrag_IsHeldUntilTheDraggerReleases() {
            IPanel panel = _slider.panel;
            Assert.IsFalse(IrocaWindow.IsPointerHeld(panel), "触る前から押したままになっている");
            _dragger.CapturePointer(PointerId.mousePointerId);
            Assert.IsTrue(IrocaWindow.IsPointerHeld(panel), "スライダーのドラッグ中(つまみが捕捉)を押したままと見ない");
            _dragger.ReleasePointer(PointerId.mousePointerId);
            Assert.IsFalse(IrocaWindow.IsPointerHeld(panel), "離した後も押したままになっている");
        }

        // つまんだままカードが作り直された(要素が外れた)とき。Unity は次のイベントまで外れた要素の捕捉を返し続けるが、
        // 押したままとは見ない(残るとプレビューの確定が 0.2 秒待ちになり、欄の読み直しも止まったままになる)。
        [Test]
        public void RemovingTheCapturingSlider_IsNotHeld() {
            IPanel panel = _slider.panel;
            _dragger.CapturePointer(PointerId.mousePointerId);
            Assert.IsTrue(IrocaWindow.IsPointerHeld(panel));
            _slider.RemoveFromHierarchy();
            Assert.IsFalse(IrocaWindow.IsPointerHeld(panel), "外れた要素の捕捉を押したままと見た");
        }

        // パネルが無い(ウィンドウが閉じた・ツリーがまだ無い)ときは偽。IMGUI の hotControl が立っていれば真(プレビューの枠・色のウィンドウのドラッグ)。
        [Test]
        public void NoPanel_FollowsOnlyTheImguiHotControl() {
            Assert.IsFalse(IrocaWindow.IsPointerHeld(null));
            GUIUtility.hotControl = 12345;
            try {
                Assert.IsTrue(IrocaWindow.IsPointerHeld(null), "IMGUI のドラッグ(hotControl)を押したままと見ない");
            } finally {
                GUIUtility.hotControl = 0;
            }
        }
    }
}
