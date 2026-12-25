// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 再着色の段の 1 つ目「無彩の固め」(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore から中身を書き換えずに
        /// 切り出した)。極端な無彩ターゲットでは選択の内部を full strength に固める。無彩サンプル/極端無彩ターゲットの重み
        /// (<see cref="ZoneState.AchromaWeight"/>。無彩パスと AA フィデリティ修正で共用)は、段の控えの鍵に入れるので
        /// 段の前に <see cref="OpenStageMemo"/> が求めてある。
        /// </summary>
        private static class AchromaSolidifyStage {
            internal static void Run(RunContext run, ZoneState z) {
                // 無彩パスの内部固め: 極端な無彩ターゲット(白↔黒)では、マッチ強度が色のばらつきで内部まで
                // フルにならず、明るい画素ほど弱く塗られて元色が残り「中央の段差」になる。陰影は塗り
                // 強度でなく recolor の achroma レンジリマップ(gain≤1)で表現すべきなので、マッチ領域の
                // 内部を full strength に固め、AA 縁(侵食で除いた帯)の taper だけ残す。有彩ターゲット
                // (achromaWeight≈0)では no-op = byte 不変。
                // 新しい選択では、ぼけた縁の途中の画素(IsEdgeShare)は固めない: 数画素かけてぼけた縁の内側の列だけが全部塗られて、縁の途中に線ができる。
                // 元の解像度の選択を縮めた強さ(操作中のコマ)も固めない: 1 でない強さは、縮めた 1 画素の中で塗る画素が占める割合なので、
                // 固めると、細かい柄の間の塗らない色まで全部塗られ、確定と違う色になる。
                if (z.AchromaWeight > AchromaWeightActiveMin && !z.Buffers.BandFromFull) {
                    SolidifyAchromaInterior(z.Strength, run.W, run.H, z.AchromaWeight, z.Scan, run.Ct, MaterialBandOf(run, z), z.MaterialSelected);
                    run.Debug?.RecordStage(z.Zone.id, DebugStages.AchromaSolidify, ToManaged(z.Strength, run.Len), run.W, run.H);
                }

                run.Sub.Mark(SpSolidify);
            }
        }
    }
}
