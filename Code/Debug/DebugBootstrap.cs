// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;

namespace Iroca.DebugTools {
    /// <summary>
    /// Editor 起動時に <see cref="DebugCaptureHooks"/> へファクトリを、<see cref="DebugWindowHooks"/> へ描画フックを登録する。
    /// この asmdef ごと削除すれば <c>InitializeOnLoadMethod</c> は呼ばれず、
    /// 本体 <see cref="DebugCaptureHooks.Factory"/> は null のままで何も起きない。
    /// </summary>
    internal static class DebugBootstrap {
        [InitializeOnLoadMethod]
        private static void Init() {
            DebugCaptureHooks.Factory = DebugView.CurrentCaptureOrNull;
            // 新しい選択(T5)の切り替え。EditorPrefs は PC の全プロジェクトで共有なので、テスト(batchmode)には持ち込まない。
            DebugCaptureHooks.UseMaterialSelection = !UnityEngine.Application.isBatchMode
                && EditorPrefs.GetBool(IrocaPrefs.DebugMaterialSelection, false);
            // ジョブ完了時（メインスレッド）に埋め終わったキャプチャを公開する。生成時公開だと
            // 背景ジョブの Snapshots.Add と DebugWindow の OnGUI foreach が競合するため。
            DebugCaptureHooks.OnCaptureComplete += DebugView.PublishCompletedCapture;
            PerfView.Register();
            // 「パフォーマンス」セクション 1 つに集約。デバッグモード ON のとき
            // 詳細内訳・スレッド設定・段階キャプチャ(DebugView)を PerfView が内包して描画する。
            DebugWindowHooks.OnDrawFoldout += PerfView.Draw;
            // 再現データ書き出し(ReproDump)が読む自動調整の証拠を記録させる。この asmdef が無ければ記録しない。
            AutoTuneService.KeepEvidenceForRepro = true;
        }
    }
}
