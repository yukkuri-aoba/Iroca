// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    [Serializable]
    public class IrocaPresetData {
        // スキーマバージョン。保存時に CurrentSchemaVersion を記録する。JsonUtility は欠落フィールドを
        // 型既定(0)にするため、本フィールド導入前の旧 JSON は schemaVersion=0 として読める。
        // 将来「旧版検出 → 警告/移行」の分岐点にできる(今回は記録するだけで分岐は未実装)。
        // v2: zoneIncludeMasks(含めるマスク)を追加。旧 JSON は欠落フィールド=空リストとして読める。
        public const int CurrentSchemaVersion = 2;
        public int schemaVersion;

        public string name = "";
        // 作ったテクスチャの GUID(無ければ空 = 古いプリセット・手書き)。マスクと連続領域の起点はそのテクスチャ上の位置なので、
        // 別のテクスチャへ読み込むときに見る(PresetApplier)。
        public string sourceTextureGuid = "";
        public List<ColorZone> zones = new List<ColorZone>();
        public float edgeFeather = RecolorSettings.DefaultEdgeFeather;

        public bool advancedMode;
        public int antiAliasCleanup = RecolorSettings.DefaultAntiAliasCleanup;
        public int holeFillPasses = RecolorSettings.DefaultHoleFillPasses;
        public int holeFillMinNeighbors = RecolorSettings.DefaultHoleFillMinNeighbors;
        public float relaxedSatMin = RecolorSettings.DefaultRelaxedSatMin;
        public float relaxedSatRamp = RecolorSettings.DefaultRelaxedSatRamp;
        public bool useDecontamination = RecolorSettings.DefaultUseDecontamination;
        public int decontaminationRadius = RecolorSettings.DefaultDecontaminationRadius;

        // マスク配列の解像度。0 の場合はマスク情報なし。
        public int maskWidth;
        public int maskHeight;
        // 共通マスク（RLE + Base64。「R:」で始まる。古いバージョンの bitpack + Base64 も読める）。空文字列ならマスクなし。
        public string commonMaskBase64 = "";
        // ゾーン別マスク。全 false のゾーンはシリアライズ省略。
        public List<ZoneMaskEntry> zoneMasks = new List<ZoneMaskEntry>();
        // ゾーン別「含める」マスク(強制的に色替えへ含める領域)。全 false のゾーンは省略。
        public List<ZoneMaskEntry> zoneIncludeMasks = new List<ZoneMaskEntry>();

        /// <summary>
        /// 読み込んだゾーンからスポイト位置と、そのテクスチャで作った素材の管・提案に見えた色の一覧を外す。位置はそのテクスチャ上の位置なので、別のテクスチャ（どのテクスチャのものか
        /// 分からない古いプリセットを含む）へ読むときに外す（<see cref="PresetApplier"/>。連続領域の起点と同じ条件）。
        /// 塗る範囲の選び方（<see cref="ColorZone.selectionMethod"/>）は絵に依らないので残す。
        /// </summary>
        internal void DropSamplePositions() {
            if (zones == null) {
                return;
            }
            foreach (var z in zones) {
                z?.ClearSampleUV();
                if (z != null) {
                    z.materialSeenColors = null;
                    z.materialSpreadColors = null;
                    z.materialTube = null;
                }
            }
        }
    }

    [Serializable]
    public class ZoneMaskEntry {
        public string zoneId = "";
        public string maskBase64 = "";
    }
}
