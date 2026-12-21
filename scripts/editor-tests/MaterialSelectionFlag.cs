// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca.EditorTests {
    /// <summary>
    /// テストの中だけ新しい選択(<see cref="DebugCaptureHooks.UseMaterialSelection"/>。0.5.0 の作り直し)を立てる。
    /// batchmode は EditorPrefs を読まないので、立てない限り EditMode は旧い選択でしか回らない。
    /// 戻すのは必ず finally(ほかのテストへ漏らさない)。Dispose で元の値へ戻す: <c>using (MaterialSelectionFlag.On()) { ... }</c>。
    /// </summary>
    internal sealed class MaterialSelectionFlag : IDisposable {
        private readonly bool _before;

        private MaterialSelectionFlag(bool value) {
            _before = DebugCaptureHooks.UseMaterialSelection;
            DebugCaptureHooks.UseMaterialSelection = value;
        }

        public static MaterialSelectionFlag On() => new MaterialSelectionFlag(true);

        public void Dispose() {
            DebugCaptureHooks.UseMaterialSelection = _before;
        }
    }
}
