// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    /// <summary>
    /// 保存形式のマスク(<see cref="MaskState"/>: RLE + Base64)から処理用スナップショットを作る手順
    /// (<see cref="ToSnapshot"/>。非破壊ビルド・自動化・ハーネスが使う)、保存形式の層を読むときの読み飛ばしの規則
    /// (<see cref="ReadLayers"/>・<see cref="DecodeLayer"/>。編集側の MaskWorkspace.DecodeFrom も同じものを使う)と、bool[] との相互変換
    /// (<see cref="Encode"/>・<see cref="Decode"/>)。
    /// bool[] との相互変換は**テスト・ハーネス用**で、製品は呼ばない(scripts/source_checks/test_test_only_api.py が検査する)。
    /// 製品のマスクは 1 画素 1 ビットで持ち、保存形式との変換は編集側の MaskWorkspace.EncodeTo / DecodeFrom が正。
    /// 層の中身は同じ文字列になるが、保存形式のバージョン(schemaVersion)と塗った範囲の記録(patches)を書くのは MaskWorkspace だけ。
    /// </summary>
    internal static class MaskStateCodec {
        /// <summary>
        /// 作業用マスクを保存形式へ書き込む。全 false のマスクは書かない
        /// (共通は空文字、ゾーン別は項目ごと省く。ゾーン id の無い項目も省く)。
        /// </summary>
        public static void Encode(MaskState ms, int width, int height, bool[] common,
            IEnumerable<KeyValuePair<string, bool[]>> zones,
            IEnumerable<KeyValuePair<string, bool[]>> includes) {
            ms.width = width;
            ms.height = height;
            ms.commonMaskBase64 = MaskRle.EncodeIfAny(common, width, height) ?? "";

            if (ms.zones == null) {
                ms.zones = new List<MaskZoneEntry>();
            }
            ms.zones.Clear();
            AppendEntries(ms.zones, zones, width, height);

            if (ms.zoneIncludes == null) {
                ms.zoneIncludes = new List<MaskZoneEntry>();
            }
            ms.zoneIncludes.Clear();
            AppendEntries(ms.zoneIncludes, includes, width, height);
        }

        /// <summary>
        /// 展開の前に持っていた作業用マスク(<see cref="Decode"/> の previous)。寸法が同じで、中身が保存形式の
        /// 文字列と同じマスクは、展開し直さずにこの配列をそのまま使う。
        /// </summary>
        internal sealed class Previous {
            public int width, height;
            public bool[] common;
            public IReadOnlyDictionary<string, bool[]> zones, includes;
        }

        /// <summary>
        /// 保存形式を作業用マスクへ展開する。寸法が無効なら false(マスクなし)を返し、何も足さない。
        /// 壊れた項目・寸法の合わない項目・ゾーン id の無い項目は読み飛ばす。
        /// 辞書へは追加だけ行う(空にするのは呼び出し側)。
        /// 旧 JSON(v1)は zoneIncludes が欠落 = 空なので、含めるマスクが何も入らないだけになる。
        /// <paramref name="previous"/> を渡すと、中身の同じマスクはその配列を返す(Undo/Redo の書き戻しで
        /// 変わるのはふつう 1 枚だけ。全部を展開し直すと 4K で 1 枚 16.8MB の配列を毎回作り、Mono のヒープが
        /// 広がって GC も増える)。同じかどうかは、その配列を符号化した文字列が一致するかで見る(正確)。
        /// </summary>
        public static bool Decode(MaskState ms, out int width, out int height, out bool[] common,
            IDictionary<string, bool[]> zones, IDictionary<string, bool[]> includes, Previous previous = null) {
            width = height = 0;
            common = null;
            if (ms == null || ms.width <= 0 || ms.height <= 0) {
                return false;
            }
            width = ms.width;
            height = ms.height;
            // 寸法が違えば、同じ長さでも画素の並びが違うので使えない。
            if (previous != null && (previous.width != width || previous.height != height)) {
                previous = null;
            }

            if (!string.IsNullOrEmpty(ms.commonMaskBase64)) {
                common = DecodeSized(ms.commonMaskBase64, width, height, previous?.common);
            }
            ReadEntries(ms.zones, zones, width, height, previous?.zones);
            ReadEntries(ms.zoneIncludes, includes, width, height, previous?.includes);
            return true;
        }

        /// <summary>
        /// 保存形式から処理用スナップショットを作る。マスクも布の場所も無ければ null
        /// (<see cref="PixelProcessor.ProcessPixelsArray"/> は null を「マスクなし」として扱う)。
        /// 作業用の bool[] を経由せず、保存形式からヒープの外のマスクへ直接展開する(<see cref="MaskRle.DecodeBits"/>。
        /// 非破壊ビルド・シーンのプレビュー・自動化の入口で、8K ならマスクごとに 64MB の配列を作らずに済む)。
        /// 結果は <see cref="Decode"/> してから <see cref="MaskSnapshot.FromBuffers"/> したものと同じ
        /// (読み飛ばす項目・同じゾーン id の扱い・全 false の含めるマスクを載せないことも同じ)。
        /// </summary>
        public static MaskSnapshot ToSnapshot(MaskState ms) {
            if (ms == null) {
                return null;
            }
            var cloth = ClothAreaCodec.Decode(ms.clothArea);
            if (ms.width <= 0 || ms.height <= 0) {
                // 層が 1 枚も無くても、布の場所があれば渡す(寸法は布の場所のもの)。
                return cloth == null ? null : new MaskSnapshot {
                    width = cloth.Width,
                    height = cloth.Height,
                    zones = new Dictionary<string, NativeBitMask>(),
                    clothArea = cloth,
                };
            }
            int width = ms.width, height = ms.height;
            var snap = new MaskSnapshot {
                width = width,
                height = height,
                zones = new Dictionary<string, NativeBitMask>(),
                clothArea = cloth,
            };
            if (!string.IsNullOrEmpty(ms.commonMaskBase64)) {
                snap.common = DecodeLayer(ms.commonMaskBase64, width, height);
            }
            ReadLayers(ms.zones, snap.zones, width, height);
            var includes = new Dictionary<string, NativeBitMask>();
            ReadLayers(ms.zoneIncludes, includes, width, height);
            foreach (var kv in includes) {
                if (!kv.Value.Any()) {
                    kv.Value.Release();
                    continue;
                }
                if (snap.zoneIncludes == null) {
                    snap.zoneIncludes = new Dictionary<string, NativeBitMask>();
                }
                snap.zoneIncludes[kv.Key] = kv.Value;
            }
            return snap;
        }

        /// <summary>
        /// 保存形式の 1 つの欄(ゾーンごとの除外か、含める)を、ヒープの外のマスクへ展開して <paramref name="dst"/> へ足す。
        /// 読み飛ばしの規則はここ 1 か所(編集中のマスク MaskWorkspace.DecodeFrom と、非破壊ビルド・自動化の <see cref="ToSnapshot"/> が使う。
        /// bool[] の見本 <see cref="Decode"/> も同じ規則): null の項目・ゾーン id の無い項目・壊れた文字列・寸法の合わない項目は
        /// 読み飛ばし、同じゾーン id は後のものが勝つ。
        /// 戻り値は、中身があるのに読み飛ばした項目の数(文字列が空の項目は層が無いだけなので数えない)。読み飛ばすたびに
        /// <paramref name="onDropped"/> を呼ぶ(引数はゾーン id。id が無い項目なら空文字列)。
        /// <paramref name="reuse"/>(前に持っていた層)を渡すと、同じゾーンの層を符号化した文字列が同じなら、展開し直さずにその層を
        /// そのまま置く(参照は足さない。持ち主は呼ぶ側のまま)。
        /// </summary>
        internal static int ReadLayers(List<MaskZoneEntry> src, IDictionary<string, NativeBitMask> dst, int width, int height,
            IReadOnlyDictionary<string, NativeBitMask> reuse = null, Action<string> onDropped = null) {
            if (src == null) {
                return 0;
            }
            int dropped = 0;
            foreach (var entry in src) {
                if (entry == null) {
                    continue;
                }
                bool hasData = !string.IsNullOrEmpty(entry.maskBase64);
                if (string.IsNullOrEmpty(entry.zoneId)) {
                    if (hasData) {
                        dropped++;
                        onDropped?.Invoke("");
                    }
                    continue;
                }
                NativeBitMask candidate = null;
                reuse?.TryGetValue(entry.zoneId, out candidate);
                var m = DecodeLayer(entry.maskBase64, width, height, candidate);
                if (m == null) {
                    if (hasData) {
                        dropped++;
                        onDropped?.Invoke(entry.zoneId);
                    }
                    continue;
                }
                // 同じ id が 2 度出たら後のものが勝つ。前に置いたものが使い回し(reuse の層)でなければ手放す。
                if (dst.TryGetValue(entry.zoneId, out var replaced) && !ReferenceEquals(replaced, m)
                    && !ReferenceEquals(replaced, candidate)) {
                    replaced.Release();
                }
                dst[entry.zoneId] = m;
            }
            return dropped;
        }

        /// <summary>
        /// 保存形式の 1 枚の層を展開する(参照 1 で返す)。壊れた文字列と、寸法が <paramref name="width"/>×<paramref name="height"/> と
        /// 合わないものは null。<paramref name="reuse"/>(前に持っていた同じ層)を符号化した文字列が同じなら、展開し直さずに
        /// それをそのまま返す(参照は足さない)。
        /// </summary>
        internal static NativeBitMask DecodeLayer(string encoded, int width, int height, NativeBitMask reuse = null) {
            if (reuse != null && reuse.Width == width && reuse.Height == height
                && MaskRle.EncodeBitsIfAny(reuse) == encoded) {
                return reuse;
            }
            var bits = MaskRle.DecodeBits(encoded);
            if (bits == null || (bits.Width == width && bits.Height == height)) {
                return bits;
            }
            bits.Release();
            return null;
        }

        private static void AppendEntries(List<MaskZoneEntry> dst,
            IEnumerable<KeyValuePair<string, bool[]>> src, int width, int height) {
            if (src == null) {
                return;
            }
            foreach (var kv in src) {
                if (string.IsNullOrEmpty(kv.Key)) {
                    continue;
                }
                string encoded = MaskRle.EncodeIfAny(kv.Value, width, height);
                if (encoded == null) {
                    continue;
                }
                dst.Add(new MaskZoneEntry {
                    zoneId = kv.Key,
                    maskBase64 = encoded,
                });
            }
        }

        private static void ReadEntries(List<MaskZoneEntry> src,
            IDictionary<string, bool[]> dst, int width, int height,
            IReadOnlyDictionary<string, bool[]> previous) {
            if (src == null || dst == null) {
                return;
            }
            foreach (var entry in src) {
                if (entry == null || string.IsNullOrEmpty(entry.zoneId)) {
                    continue;
                }
                bool[] candidate = null;
                previous?.TryGetValue(entry.zoneId, out candidate);
                var arr = DecodeSized(entry.maskBase64, width, height, candidate);
                if (arr != null) {
                    dst[entry.zoneId] = arr;
                }
            }
        }

        // 寸法が保存形式の width/height と一致したときだけ採る(全レイヤー同一キャンバスが前提)。
        // candidate(同じ寸法で展開前に持っていた同じマスクの配列)を符号化すると encoded になるなら、それを返す。
        private static bool[] DecodeSized(string encoded, int width, int height, bool[] candidate = null) {
            if (candidate != null && candidate.Length == width * height
                && MaskRle.EncodeIfAny(candidate, width, height) == encoded) {
                return candidate;
            }
            var arr = MaskRle.Decode(encoded, out int w, out int h);
            return (arr != null && w == width && h == height) ? arr : null;
        }
    }
}
