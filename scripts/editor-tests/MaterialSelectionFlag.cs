// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca.EditorTests {
    /// <summary>
    /// テストの中だけ、新しく作るゾーンの選び方の既定(<see cref="SelectionDefaults.ForNewZones"/>)を替える。替わるのは、この間に
    /// ウィンドウ・zones JSON から作るゾーンだけで、テストが自分で作るゾーン(new ColorZone)・すでにあるゾーンの選び方は変わらない
    /// (そちらは <see cref="ColorZone.selectionMethod"/> を直に書く)。
    /// 戻すのは必ず finally(ほかのテストへ漏らさない)。Dispose で元の値へ戻す: <c>using (MaterialSelectionFlag.On()) { ... }</c>。
    /// </summary>
    internal sealed class MaterialSelectionFlag : IDisposable {
        private readonly SelectionMethod _before;

        private MaterialSelectionFlag(SelectionMethod value) {
            _before = SelectionDefaults.ForNewZones;
            SelectionDefaults.ForNewZones = value;
        }

        /// <summary>新しく作るゾーンを、新しい選択(<see cref="SelectionMethod.Material"/>)にする。</summary>
        public static MaterialSelectionFlag On() => new MaterialSelectionFlag(SelectionMethod.Material);

        /// <summary>新しく作るゾーンを、旧い選択(<see cref="SelectionMethod.Classic"/>)にする。</summary>
        public static MaterialSelectionFlag Off() => new MaterialSelectionFlag(SelectionMethod.Classic);

        public void Dispose() {
            SelectionDefaults.ForNewZones = _before;
        }
    }
}
