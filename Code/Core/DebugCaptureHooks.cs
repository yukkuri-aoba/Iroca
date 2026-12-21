// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    /// <summary>
    /// パイプライン透明化機能の静的接続点。実装が同梱されていなくても
    /// 本体は型としてこのクラスだけを参照する。
    ///
    /// Code/Debug/ の asmdef が存在し、かつ <c>[InitializeOnLoadMethod]</c> で
    /// <see cref="Factory"/> と UI 側の <c>DebugWindowHooks.OnDrawFoldout</c>（Code/UI/DebugWindowHooks.cs）を
    /// 登録したときだけデバッグ機能が有効化される。フォルダごと削除すれば本クラスは
    /// 単なる「null 入れ物」として静かに無効化される。
    /// ウィンドウの型を使う部分は UI の DebugWindowHooks に分けた(0.4.0 の計画の 3-2。partial のままだと、
    /// Core と UI を別の asmdef にしたときに 1 つの型にできない)。
    /// </summary>
    internal static class DebugCaptureHooks {
        /// <summary>
        /// プレビュー / エクスポートのジョブが <see cref="PixelProcessor"/> に渡す
        /// <see cref="IDebugCapture"/> を取得するためのファクトリ。
        /// null（= 機能未導入 or トグル OFF）の場合、本体は何もキャプチャしない。
        /// </summary>
        internal static Func<IDebugCapture> Factory;

        /// <summary>
        /// ProcessPixelsArray 完了時に発火されるパフォーマンスレポートイベント。
        /// バックグラウンドスレッドから呼ばれるためハンドラは最小限の処理に留めること。
        /// </summary>
        internal static event Action<PerfReport> OnPerfReport;

        // このスレッドで最後に出たレポート(TakeThreadPerfReport で取り出す)。
        [ThreadStatic] private static PerfReport t_lastPerfReport;

        internal static void RaisePerfReport(PerfReport report) {
            t_lastPerfReport = report;
            OnPerfReport?.Invoke(report);
        }

        /// <summary>
        /// 呼び出したスレッドで最後に出たレポートを取り出す(取り出したら空にする)。ProcessPixelsArray は
        /// 呼び出したスレッドでレポートを出すので、呼んだ直後に取ればその呼び出しのものになる
        /// (エクスポートなど別のスレッドの処理と重なっても取り違えない)。
        /// </summary>
        internal static PerfReport TakeThreadPerfReport() {
            var report = t_lastPerfReport;
            t_lastPerfReport = null;
            return report;
        }

        /// <summary>
        /// プレビュージョブ完了時（メインスレッド）に、埋め終わったキャプチャを公開するイベント。
        /// これを完了時に発火することで、DebugWindow が「背景ジョブが Add 中のリスト」を読まずに済む。
        /// 生成時に公開すると OnGUI の foreach と Snapshots.Add がスレッド競合する。
        /// </summary>
        internal static event Action<IDebugCapture> OnCaptureComplete;

        internal static void RaiseCaptureComplete(IDebugCapture capture) {
            OnCaptureComplete?.Invoke(capture);
        }

        /// <summary>
        /// Parallel.For の MaxDegreeOfParallelism を手動設定する。
        /// 0 以下のとき自動設定 (CoreParallelism.Default) を使用する。
        /// Debug モジュールの PerfView が EditorPrefs に永続化して管理する。
        /// 値は Foundation の <see cref="CoreParallelism.Override"/> が持つ(ここは転送役。0.4.0 の計画の 3-4)。
        /// </summary>
        internal static int ParallelismOverride {
            get => CoreParallelism.Override;
            set => CoreParallelism.Override = value;
        }

        /// <summary>
        /// true のとき色の表(PixelProcessor.Palette.cs)を作らず、全部の段を画素ごとの計算で回す。
        /// 色の表がある経路と無い経路は同じ式の別実装なので、両方の出力がビット単位で同じことを
        /// ハーネスを IROCA_NO_PALETTE=1 で動かして確かめる(scripts/golden/test_palette_parity.py)。製品からは設定しない。
        /// </summary>
        internal static bool DisablePalette;

        /// <summary>
        /// true のとき新しい選択(T5 の領域と素材の地図。0.5.0 の作り直し)を使う。旧と並べて測るための切り替えで、
        /// ハーネスの IROCA_MATERIAL_SELECTION=1 と開発者向けの設定(EditorPrefs。batchmode では読まない)からだけ立てる。
        /// ゾーンには保存しない。
        /// </summary>
        internal static bool UseMaterialSelection;

        /// <summary>
        /// 計測用(試作): 境の帯が伝わる「なだらかな接触」を、差 12 以下の辺が 1 本でもある組まで広げる(既定は接触の辺が全部なだらかな組だけ)。
        /// ハーネスの IROCA_SOFT_EDGE_ANY=1 から立てる。
        /// </summary>
        internal static bool SoftEdgeAny = false;

        /// <summary>
        /// 選んだ素材より「はっきり淡い」領域(彩度が選んだ隣より GlintChromaMargin を超えて低い)を、選んだ色と白の混色とみなして、画素ごとに混ざっている割合だけ塗り先へ動かす
        /// (<see cref="MaterialMap.TintRegions"/>)。既定 true。計測用の上書き: ハーネスの IROCA_TINT=0 で従来(ツヤの免除で足す・足さないの二択)。
        /// </summary>
        internal static bool Tint = true;

        /// <summary>新しい選択の証拠の段(<c>MaterialMap.AddEvidenceInTube</c>)の無彩の守り: 管の中心に色があるとき、無彩の軸のほうが管の中心より近い領域は、提案に見えていても足さない。既定 true。ハーネスの IROCA_EVIDENCE_NEUTRAL_GUARD=0 で fade28 と同じ。</summary>
        internal static bool EvidenceNeutralGuardOn = true;

        /// <summary>
        /// 広さを既定より上げたときの足し方(<c>MaterialMap.WidenInMaterial</c>)。3 = 管を素材の端まで内挿し、管が落とした領域(管の外)だけを足す(管の中で別の段が外した領域は戻さない。既定)、
        /// 0 = 元の規則(スポイト色からの距離の小さい順に面積の割合まで。管の無いゾーンの規則と同じで、検査が使う)。ハーネスの IROCA_WIDEN_TUBE=0 で 0。
        /// </summary>
        internal static int WidenTubeMode = 3;

        /// <summary>計測用(試作): λ &gt; 1 になったときの記録先(null なら記録しない)。ハーネスの IROCA_SOFT_EDGE_NOTE=1 で標準エラーへ。</summary>
        internal static Action<string> SoftEdgeNote;

    }
}
