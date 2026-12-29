// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 「広げる」の設定の板に並べる、ゾーン 1 つ分の行(スイッチ・名前・色の見本・開いた印)。行のどこを押してもそのゾーンに切り替わり、
    /// 直しているゾーンをもう一度押すと、設定を畳む・開く。設定そのものは、カードの本文(<see cref="ZoneCard.LendBody"/>)を下に置く。
    /// </summary>
    internal sealed class ZoneRow : VisualElement {
        public const string UssClass = "iroca-zone-row";

        /// <summary>行が写すゾーンの鍵(<see cref="ZoneCard.Key"/>)。</summary>
        public readonly ZoneCard Card;

        private readonly IrocaWindow _host;
        private readonly Toggle _enabled;
        private readonly Label _name;
        private readonly ZoneChip _chip;

        public ZoneRow(IrocaWindow host, ZoneCard card, System.Action<ZoneRow> pressed) {
            _host = host;
            Card = card;
            name = "iroca-zone-row";
            focusable = true;
            AddToClassList(UssClass);
            _enabled = IrocaParts.AsSwitch(new Toggle { name = "iroca-zone-row-enabled" });
            _enabled.RegisterValueChangedCallback(e => {
                if (e.target == _enabled) {
                    _host.WriteZone(Card.Zone, z => z.enabled = e.newValue);
                }
            });
            // スイッチを押したときは、直すゾーンを替えない(効かせるかだけを変える)。
            _enabled.RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
            Add(_enabled);
            _name = new Label { pickingMode = PickingMode.Ignore };
            _name.AddToClassList(UssClass + "__name");
            Add(_name);
            _chip = new ZoneChip { pickingMode = PickingMode.Ignore };
            Add(_chip);
            var mark = IrocaParts.Div(IrocaParts.TriangleClass + " " + UssClass + "__mark");
            mark.pickingMode = PickingMode.Ignore;
            Add(mark);
            RegisterCallback<PointerDownEvent>(e => {
                if (e.button == 0) {
                    pressed(this);
                }
            });
            RegisterCallback<KeyDownEvent>(e => {
                if (e.target == this && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Space)) {
                    pressed(this);
                    e.StopPropagation();
                }
            });
        }

        /// <summary>ゾーンの状態を写す(前と同じなら触らない)。</summary>
        public void Refresh(bool current, bool open) {
            var z = Card.Zone;
            if (z == null) {
                return;
            }
            if (_enabled.value != z.enabled) {
                _enabled.SetValueWithoutNotify(z.enabled);
            }
            ZoneCard.SetTooltip(_enabled, Localization.ZoneEnabledTooltip);
            ZoneCard.SetText(_name, string.IsNullOrEmpty(z.name) ? Localization.UnnamedZone : z.name);
            _chip.Show(z);
            ZoneCard.SetClass(this, UssClass + "--current", current);
            ZoneCard.SetClass(this, UssClass + "--open", current && open);
            ZoneCard.SetTooltip(this, ZoneCard.TooltipWithName(z.name,
                !current ? Localization.ZoneRowSelectTooltip : open ? Localization.ZoneRowCloseTooltip : Localization.ZoneRowOpenTooltip));
        }
    }
}
