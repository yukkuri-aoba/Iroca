// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// ゾーンが持つ、塗る範囲の選び方(ColorZone.selectionMethod)の決まりの自己検査(--regionselftest の一部)。
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Iroca {
    internal static partial class Harness {
        // 欄の無い保存データは旧い選択、新しく作るゾーンは新しい選択になること。写す・戻す・別のテクスチャへ読む操作で、選び方が変わらないこと。
        private static void CheckSelectionMethodOfZones(Action<bool, string> check) {
            // 製品の保存(JsonUtility)も、JSON に無い欄をフィールドの初期値のまま残す。
            var fields = new JsonSerializerOptions { IncludeFields = true };
            var old = JsonSerializer.Deserialize<ColorZone>("{\"name\":\"old\",\"tolerance\":0.3}", fields);
            check(old.name == "old" && old.selectionMethod == SelectionMethod.Classic && !old.UsesMaterialSelection,
                "選び方: 欄の無いゾーンの JSON は、旧い選択と読む");
            check(new ColorZone().selectionMethod == SelectionMethod.Classic, "選び方: フィールドの初期値は旧い選択(JSON に無い欄はこの値で残る)");
            var saved = JsonSerializer.Deserialize<ColorZone>("{\"selectionMethod\":1}", fields);
            check(saved.UsesMaterialSelection && (int)SelectionMethod.Classic == 0, "選び方: 保存する数は、旧い選択が 0・新しい選択が 1");
            saved.mode = SelectionMode.Rect;
            check(!saved.UsesMaterialSelection, "選び方: 矩形で選ぶゾーンは、新しい選択を使わない");

            // 新しく作るゾーン。環境変数で替えていなければ、製品の既定(新しい選択)。
            string env = Environment.GetEnvironmentVariable("IROCA_MATERIAL_SELECTION");
            var expected = env == "0" ? SelectionMethod.Classic : SelectionMethod.Material;
            check(ZoneEdits.NewZone("new").selectionMethod == expected, $"選び方: 新しく作るゾーンは {expected}(環境変数 \"{env}\")");
            check(BuildZone(new ZoneCfg()).selectionMethod == expected, $"選び方: 選び方を書いていない zones JSON のゾーンは {expected}");
            check(BuildZone(new ZoneCfg { selectionMethod = "classic" }).selectionMethod == SelectionMethod.Classic
                && BuildZone(new ZoneCfg { selectionMethod = "material" }).selectionMethod == SelectionMethod.Material,
                "選び方: zones JSON に書いた選び方が、既定より優先される");
            check(!SelectionDefaults.TryParse("Material ", out _), "選び方: 知らない名前は受け付けない");

            // 素材を絞る値は、zones JSON へ書いて読み直しても同じ。
            var tuned = ZoneEdits.NewZone("tuned");
            tuned.selectionMethod = SelectionMethod.Material;
            tuned.materialTube = new[] { 0.02f, 0.31f, 0.7f, 0.5f, 0.012345678f, -0.0321f };
            tuned.materialSeenColors = new[] { 12, 34, 56 };
            tuned.materialSpreadColors = new[] { 0x0C2238 };
            var back = BuildZone(JsonSerializer.Deserialize<ZoneCfg>(JsonSerializer.Serialize(ZoneToCfg(tuned))));
            check(back.materialTube.AsSpan().SequenceEqual(tuned.materialTube)
                && back.materialSeenColors.AsSpan().SequenceEqual(tuned.materialSeenColors)
                && back.materialSpreadColors.AsSpan().SequenceEqual(tuned.materialSpreadColors),
                "選び方: 素材を絞る値は、zones JSON へ書いて読み直しても同じ");
            var empty = BuildZone(new ZoneCfg { materialTube = new float[0], materialSeenColors = new int[0], materialSpreadColors = new int[0] });
            check(empty.materialTube == null && empty.materialSeenColors == null && empty.materialSpreadColors == null,
                "選び方: zones JSON の空の配列は「無し」と読む");

            // 新しい選択の自動調整が上書きする項目と、提案を使ったかの判定。
            var hand = ZoneEdits.NewZone("hand");
            hand.selectionMethod = SelectionMethod.Material;
            hand.tolerance = 0.33f;
            hand.saturationGuard = 0.5f;
            hand.valueBlend = 0.4f;
            var listed = ZoneAutoTuner.PreviewOverwrittenSettings(hand);
            check(listed.Count == 2 && listed[0] == ZoneAutoTuner.TunedSetting.Tolerance && listed[1] == ZoneAutoTuner.TunedSetting.PatternPreserve,
                "選び方: 新しい選択の上書きの確認は、許容範囲と模様保持だけを並べる");
            check(!AutoTuneFlow.UsedEvidenceOf(new ZoneAutoTuner.TuneResult { evidenceDiag = ZoneAutoTuner.MaterialDiagNoEvidence })
                && AutoTuneFlow.UsedEvidenceOf(new ZoneAutoTuner.TuneResult { evidenceDiag = ZoneAutoTuner.MaterialDiag }),
                "選び方: 提案が無かった自動調整は、提案を使ったと言わない");

            foreach (var method in new[] { SelectionMethod.Classic, SelectionMethod.Material }) {
                var zone = ZoneEdits.NewZone("keep");
                zone.selectionMethod = method;
                var clone = zone.Clone();
                clone.ResetTuningToDefault();
                new IrocaPresetData { zones = new List<ColorZone> { clone } }.DropSamplePositions();
                var written = ZoneToCfg(clone);
                check(clone.selectionMethod == method && BuildZone(written).selectionMethod == method,
                    $"選び方: 複製・詳細設定を既定へ戻す・別のテクスチャへ読む・JSON へ書いて読む、で変わらない({method})");
            }
        }
    }
}
