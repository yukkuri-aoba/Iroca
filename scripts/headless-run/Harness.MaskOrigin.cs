// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// マスクの由来(--explain と一緒に --oneshot・--script で使う)。開発者だけが使う調査用の機能で、製品の出力も保存形式も変えない。
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        /// <summary>
        /// マスクの画素の由来のラベル(手の種類)。<see cref="MaskOriginTracker"/> が画素ごとに持つ。0 = その層に立っていない。
        /// </summary>
        internal enum MaskOrigin : byte {
            None = 0,
            /// <summary>ラベルを付けられない(入力のマスク・再現データの層など、ハーネスが手を見ていない画素)。</summary>
            Unknown = 1,
            /// <summary>利用者の右クリック「ここは塗らない」。</summary>
            UserDontPaint = 2,
            /// <summary>利用者の右クリック「この部分だけ塗る」(範囲の外の除外)。</summary>
            UserOnlyThisPart = 3,
            /// <summary>自動調整の漏れの確かめが書いた「塗らない」(ZoneAutoTuner.Leak.cs)。</summary>
            AutoTuneLeak = 4,
            /// <summary>利用者の右クリック「ここも塗る」。</summary>
            UserPaintHere = 5,
            /// <summary>自動調整の線の段が書いた「ここも塗る」(ZoneAutoTuner.LeakLines.cs)。</summary>
            AutoTuneLine = 6,
        }

        private static string MaskOriginName(MaskOrigin o) => o switch {
            MaskOrigin.Unknown => "unknown",
            MaskOrigin.UserDontPaint => "user-dont-paint",
            MaskOrigin.UserOnlyThisPart => "user-only-this-part",
            MaskOrigin.AutoTuneLeak => "autotune-leak",
            MaskOrigin.UserPaintHere => "user-paint-here",
            MaskOrigin.AutoTuneLine => "autotune-line",
            _ => "none",
        };

        // 由来の色(凡例は legend.json の maskOriginColors)。除外は暗め、含めるは明るめ。由来不明は前からの除外の紺と、
        // 含めるの段(Include)を暗くした色。理由の画像の段の色(照合の青・連結成分の赤など)と色相が重ならないように選んだ。
        private static readonly Dictionary<MaskOrigin, Color32> s_maskOriginColors = new Dictionary<MaskOrigin, Color32> {
            [MaskOrigin.Unknown] = new Color32(40, 40, 80, 255),
            [MaskOrigin.UserDontPaint] = new Color32(120, 0, 60, 255),
            [MaskOrigin.UserOnlyThisPart] = new Color32(110, 80, 0, 255),
            [MaskOrigin.AutoTuneLeak] = new Color32(0, 110, 60, 255),
            [MaskOrigin.UserPaintHere] = new Color32(0, 255, 200, 255),
            [MaskOrigin.AutoTuneLine] = new Color32(255, 0, 255, 255),
        };
        // 含めるの層の由来不明(除外の由来不明と見分ける)。
        private static readonly Color32 s_includeUnknownColor = new Color32(0, 130, 105, 255);

        private static Color32 MaskOriginColor(MaskOrigin o, bool include) {
            if (o == MaskOrigin.Unknown && include) {
                return s_includeUnknownColor;
            }
            return s_maskOriginColors.TryGetValue(o, out var c) ? c : new Color32(255, 0, 255, 255);
        }

        private static Dictionary<string, object> MaskOriginColorLegend() => new Dictionary<string, object> {
            ["exclude"] = new Dictionary<string, int[]> {
                ["unknown"] = ColorArray(MaskOriginColor(MaskOrigin.Unknown, false)),
                ["user-dont-paint"] = ColorArray(MaskOriginColor(MaskOrigin.UserDontPaint, false)),
                ["user-only-this-part"] = ColorArray(MaskOriginColor(MaskOrigin.UserOnlyThisPart, false)),
                ["autotune-leak"] = ColorArray(MaskOriginColor(MaskOrigin.AutoTuneLeak, false)),
            },
            ["include"] = new Dictionary<string, int[]> {
                ["unknown"] = ColorArray(MaskOriginColor(MaskOrigin.Unknown, true)),
                ["user-paint-here"] = ColorArray(MaskOriginColor(MaskOrigin.UserPaintHere, true)),
                ["autotune-line"] = ColorArray(MaskOriginColor(MaskOrigin.AutoTuneLine, true)),
            },
        };

        private static int[] ColorArray(Color32 c) => new int[] { c.r, c.g, c.b };

        /// <summary>範囲の操作(右クリック)のラベル。消す操作(ClearHere)は画素を足さないのでラベルは使われない。</summary>
        private static MaskOrigin OriginOf(MaskRegionOp op) => op switch {
            MaskRegionOp.PaintHere => MaskOrigin.UserPaintHere,
            MaskRegionOp.DontPaintHere => MaskOrigin.UserDontPaint,
            MaskRegionOp.OnlyThisPart => MaskOrigin.UserOnlyThisPart,
            _ => MaskOrigin.Unknown,
        };

        // 今の --oneshot・--script のマスクの由来(--explain のときだけ。塗る処理の理由の画像が読む)。
        [ThreadStatic] private static MaskOriginTracker s_maskOrigins;

        /// <summary>
        /// 編集中のマスク(<see cref="MaskWorkspace"/>)の層ごと・画素ごとに、どの手で立ったかを覚える。手のたびに
        /// <see cref="Sync"/> を呼び、層に新しく立った画素へその手のラベルを付け、層から消えた画素のラベルを外す(前から立っている画素は
        /// 前のラベルのまま。MaskPatch の「その操作が塗った画素」と同じ数え方。ブラシ・Undo のように手を見ていない書き込みが
        /// あっても、層との食い違いは次の Sync で直る)。始めに立っている画素(入力のマスク)は由来不明。
        /// ラベルは Core にも保存形式にも書かない(ハーネスの中だけ)。
        /// </summary>
        internal sealed class MaskOriginTracker {
            // 層の鍵("E:" + ゾーン id は除外、"I:" + ゾーン id は含める、"E:" だけは全ゾーン共通の除外) → 画素ごとのラベル(マスクの寸法)。
            private readonly Dictionary<string, byte[]> _labels = new Dictionary<string, byte[]>();
            public int Width { get; private set; }
            public int Height { get; private set; }

            private static string Key(bool include, string zoneId) => (include ? "I:" : "E:") + (zoneId ?? "");

            /// <summary>始めの層を全部「由来不明」にする。</summary>
            public void Seed(MaskWorkspace m) {
                _labels.Clear();
                Sync(m, MaskOrigin.Unknown);
            }

            /// <summary>層とラベルを合わせる: 新しく立った画素に label を付け、層から消えた画素はラベルを外す。</summary>
            public unsafe void Sync(MaskWorkspace m, MaskOrigin label) {
                if (m.Width != Width || m.Height != Height) {
                    // 土台の寸法が変わった(写し直し): 前のラベルは画素が合わないので捨て、今の層を label で付け直す。
                    _labels.Clear();
                    Width = m.Width;
                    Height = m.Height;
                }
                var seen = new HashSet<string>();
                if (m.Common != null) {
                    SyncLayer(Key(false, null), m.Common, label);
                    seen.Add(Key(false, null));
                }
                foreach (bool include in new[] { false, true }) {
                    foreach (var kv in m.Layers(include)) {
                        if (kv.Value == null) {
                            continue;
                        }
                        string key = Key(include, kv.Key);
                        SyncLayer(key, kv.Value, label);
                        seen.Add(key);
                    }
                }
                var gone = new List<string>();
                foreach (var key in _labels.Keys) {
                    if (!seen.Contains(key)) {
                        gone.Add(key);
                    }
                }
                foreach (var key in gone) {
                    _labels.Remove(key);
                }
            }

            private unsafe void SyncLayer(string key, NativeBitMask layer, MaskOrigin label) {
                int len = Width * Height;
                if (layer.Width != Width || layer.Height != Height) {
                    return;
                }
                if (!_labels.TryGetValue(key, out var lab)) {
                    lab = new byte[len];
                    _labels[key] = lab;
                }
                ulong* bits = layer.Bits;
                for (int i = 0; i < len; i++) {
                    bool on = ((bits[i >> 6] >> (i & 63)) & 1UL) != 0UL;
                    if (!on) {
                        lab[i] = 0;
                    } else if (lab[i] == 0) {
                        lab[i] = (byte)label;
                    }
                }
            }

            /// <summary>
            /// マスクの画素 idx の除外の由来(ゾーンの層を先に、無ければ全ゾーン共通の層)。立っていなければ None。
            /// </summary>
            public MaskOrigin ExcludeOrigin(string zoneId, int idx) {
                if (zoneId != null && _labels.TryGetValue(Key(false, zoneId), out var z) && idx < z.Length && z[idx] != 0) {
                    return (MaskOrigin)z[idx];
                }
                if (_labels.TryGetValue(Key(false, null), out var c) && idx < c.Length && c[idx] != 0) {
                    return (MaskOrigin)c[idx];
                }
                return MaskOrigin.None;
            }

            /// <summary>マスクの画素 idx の含めるの由来。立っていなければ None。</summary>
            public MaskOrigin IncludeOrigin(string zoneId, int idx) {
                if (zoneId != null && _labels.TryGetValue(Key(true, zoneId), out var z) && idx < z.Length && z[idx] != 0) {
                    return (MaskOrigin)z[idx];
                }
                return MaskOrigin.None;
            }

            /// <summary>層ごとの由来ごとの画素数(SCRIPT・ONESHOT の行の maskOrigins)。</summary>
            public Dictionary<string, Dictionary<string, long>> Counts() {
                var d = new Dictionary<string, Dictionary<string, long>>();
                foreach (var kv in _labels) {
                    var counts = new long[8];
                    foreach (byte b in kv.Value) {
                        counts[b]++;
                    }
                    var c = new Dictionary<string, long>();
                    for (int k = 1; k < counts.Length; k++) {
                        if (counts[k] > 0) {
                            c[MaskOriginName((MaskOrigin)k)] = counts[k];
                        }
                    }
                    string name = kv.Key.StartsWith("I:", StringComparison.Ordinal) ? "include:" + kv.Key.Substring(2)
                        : kv.Key == "E:" ? "common" : "exclude:" + kv.Key.Substring(2);
                    d[name] = c;
                }
                return d;
            }
        }
    }
}
