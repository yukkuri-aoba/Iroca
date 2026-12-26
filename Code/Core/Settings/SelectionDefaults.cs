// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;

namespace Iroca {
    /// <summary>
    /// 塗る範囲の選び方(<see cref="SelectionMethod"/>)の既定と、JSON に書く名前。選び方はゾーンが持つ
    /// (<see cref="ColorZone.selectionMethod"/>)ので、ここが決めるのは「まだ選び方の決まっていない所」だけ。
    /// </summary>
    internal static class SelectionDefaults {
        /// <summary>
        /// 新しく作るゾーンの選び方。ウィンドウの新しいゾーン(<see cref="ZoneEdits.NewZone"/>)と、選び方を書いていない
        /// zones JSON のゾーンが読む。初期値が製品の既定。替えてよいのは、開発者向けの設定(Code/Debug)・テスト・ハーネスだけ。
        /// </summary>
        internal static SelectionMethod ForNewZones = SelectionMethod.Material;

        /// <summary>zones JSON の selectionMethod に書く名前(<see cref="SelectionMethod.Classic"/>)。</summary>
        internal const string ClassicName = "classic";
        /// <summary>zones JSON の selectionMethod に書く名前(<see cref="SelectionMethod.Material"/>)。</summary>
        internal const string MaterialName = "material";

        // 前の選び方(Classic)だけが読む欄の一覧。自動化の知らせ(IrocaAutomation.ReportClassicOnlyFields)と、窓で隠す欄
        // (ZoneCard・ProcessingSection)が同じ一覧を読む。新しい選択の経路がこの欄を読むようにしたら、ここから外す
        // (外し忘れると、効く設定が窓から隠れる)。
        /// <summary>ゾーンの欄。名前は <see cref="ColorZone"/> と zones JSON で同じ。</summary>
        internal static readonly string[] ClassicOnlyZoneFields = {
            nameof(ColorZone.edgeSoftness), nameof(ColorZone.saturationStrictness), nameof(ColorZone.saturationGuard),
            nameof(ColorZone.shadowForgivenessSatMin), nameof(ColorZone.shadowValueFloor), nameof(ColorZone.partSatCeiling),
            nameof(ColorZone.partHueBand), nameof(ColorZone.chromaCeiling), nameof(ColorZone.holeFillMargin),
            nameof(ColorZone.matchCutoff), nameof(ColorZone.highlightRecovery), nameof(ColorZone.highlightBandExpand),
        };

        /// <summary>ゾーンの欄のうち、開発者向けの距離の重み。zones JSON には書けないので、自動化の知らせには出ない。</summary>
        internal static readonly string[] ClassicOnlyDeveloperZoneFields = {
            nameof(ColorZone.valueWeight), nameof(ColorZone.satDistWeight), nameof(ColorZone.satRampScale),
        };

        /// <summary>全体の設定の欄。全部のゾーンが新しい選択のときだけ効かない。</summary>
        internal static readonly string[] ClassicOnlySettingFields = {
            nameof(RecolorSettings.antiAliasCleanup), nameof(RecolorSettings.holeFillPasses),
            nameof(RecolorSettings.holeFillMinNeighbors), nameof(RecolorSettings.relaxedSatMin),
        };

        /// <summary>
        /// <see cref="ClassicOnlySettingFields"/> が効くゾーンがあるか。有効・ソロは見ない(見ると、切り替えるたびに欄が出入りする)。
        /// ゾーンが無ければ、これから作るゾーンの選び方で決める。
        /// </summary>
        internal static bool ClassicSettingsApply(IReadOnlyList<ColorZone> zones) {
            bool any = false;
            if (zones != null) {
                for (int i = 0; i < zones.Count; i++) {
                    if (zones[i] == null) {
                        continue;
                    }
                    if (!zones[i].UsesMaterialSelection) {
                        return true;
                    }
                    any = true;
                }
            }
            return !any && ForNewZones == SelectionMethod.Classic;
        }

        /// <summary>ゾーンの選び方。ゾーンが無ければ(全ゾーン共通の操作・これから作るゾーン)、新しく作るゾーンの既定。</summary>
        internal static SelectionMethod Of(ColorZone zone) => zone != null ? zone.selectionMethod : ForNewZones;

        /// <summary>zones JSON に書く名前。</summary>
        internal static string NameOf(SelectionMethod method) =>
            method == SelectionMethod.Material ? MaterialName : ClassicName;

        /// <summary>zones JSON の名前を選び方にする。空(書いていない)なら新しく作るゾーンの既定。知らない名前なら false。</summary>
        internal static bool TryParse(string name, out SelectionMethod method) {
            method = ForNewZones;
            if (string.IsNullOrEmpty(name)) {
                return true;
            }
            if (name == ClassicName) {
                method = SelectionMethod.Classic;
                return true;
            }
            if (name == MaterialName) {
                method = SelectionMethod.Material;
                return true;
            }
            return false;
        }

        /// <summary><see cref="TryParse"/> と同じ。知らない名前なら例外(文は呼び出し側へそのまま出せる)。</summary>
        internal static SelectionMethod Parse(string name) {
            if (!TryParse(name, out var method)) {
                throw new System.ArgumentException(
                    $"unknown selectionMethod '{name}' (use \"{ClassicName}\" or \"{MaterialName}\", or omit it).");
            }
            return method;
        }
    }
}
