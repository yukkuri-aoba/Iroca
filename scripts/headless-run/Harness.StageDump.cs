// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// 段ごとの強さの書き出し(IROCA_STAGE_DUMP=<フォルダ>)。開発者だけが使う調査用の機能で、製品の出力は変えない。
using System;
using System.IO;

namespace Iroca {
    internal static partial class Harness {
        [ThreadStatic] private static int s_stageDumpCall;

        private sealed class StageDumpCapture : IDebugCapture {
            private readonly string _dir;
            private readonly int _call;
            private int _seq;
            public StageDumpCapture(string dir, int call) {
                _dir = dir;
                _call = call;
                Directory.CreateDirectory(dir);
            }
            public void BeginCapture(int width, int height) { }
            public void RecordStage(string zoneId, string stageName, float[] strength, int width, int height) {
                int len = width * height;
                var bytes = new byte[len * 4];
                Buffer.BlockCopy(strength, 0, bytes, 0, len * 4);
                File.WriteAllBytes(Path.Combine(_dir, $"c{_call}_{_seq++:D2}_{stageName}.f32"), bytes);
            }
            public void RecordDecontamination(string zoneId, bool[] aaMask, int width, int height) { }
            public void RecordRecolorBranches(string zoneId, byte[] branchMap, int width, int height) {
                File.WriteAllBytes(Path.Combine(_dir, $"c{_call}_{_seq++:D2}_branches.u8"), branchMap);
            }
            public void RecordMatchReasons(string zoneId, byte[] reasons, int width, int height) { }
            public void RecordMaterialTrace(string zoneId, MaterialTrace trace) { }
        }

        private static IDebugCapture TakeStageDump() {
            string dir = Environment.GetEnvironmentVariable("IROCA_STAGE_DUMP");
            if (string.IsNullOrEmpty(dir)) {
                return null;
            }
            return new StageDumpCapture(dir, s_stageDumpCall++);
        }
    }
}
