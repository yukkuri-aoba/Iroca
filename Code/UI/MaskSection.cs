// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 設定列の「マスク」の欄(UI Toolkit。docs/ui-toolkit-migration.md の段 5b)。マスク編集の操作と状態はマスク編集ウィンドウ
    /// (MaskBrushWindow)にあり、ここには入口(「マスクを編集…」)と、いま何を編集する状態かの読み取り専用のまとめと、メッシュの行
    /// (<see cref="MeshPartSection"/>)だけを置く。
    ///
    /// 状態はウィンドウの <see cref="MaskPaintView"/> にあり、ここは写すだけ(<see cref="Refresh"/>。前と同じなら触らない)。押したときは
    /// MaskPaintView の入口(<see cref="MaskPaintView.SetFoldout"/>・<see cref="MaskPaintView.OpenEditor"/>)へ。
    /// </summary>
    internal sealed class MaskSection : VisualElement {
        public const string UssClass = "iroca-mask";

        private IrocaWindow Host { get; }

        private readonly Foldout _foldout;
        private readonly Toggle _foldoutToggle;
        private readonly Label _summary;
        private readonly Button _edit;
        private readonly MeshPartSection _mesh;

        // まとめの文言を作ったときの値(対象の名前・種類・言語が同じなら作り直さない)。
        private string _summaryTarget, _summaryLayer;
        private LanguageMode _summaryLang = (LanguageMode)(-1);

        public MaskSection(IrocaWindow host) {
            Host = host;
            name = "iroca-mask";
            AddToClassList(UssClass);

            _foldout = new Foldout { name = "iroca-mask-foldout", value = true };
            _foldout.AddToClassList(UssClass + "__foldout");
            _foldoutToggle = _foldout.Q<Toggle>();
            _foldout.text = "-";   // 見出しのラベルを作らせる(文言は Refresh)
            _foldout.Q<Label>(className: Foldout.textUssClassName)?.AddBoldClass(UssClass + "__title");
            _foldout.Q(className: Foldout.contentUssClassName)?.AddToClassList(UssClass + "__content");
            _foldout.RegisterValueChangedCallback(e => {
                if (e.target == _foldout) {
                    Host._maskView?.SetFoldout(e.newValue);
                }
            });
            Add(_foldout);
            var body = _foldout.contentContainer;

            _summary = new Label { name = "iroca-mask-summary" };
            _summary.AddToClassList(UssClass + "__summary");
            body.Add(_summary);

            _edit = new Button(() => Host._maskView?.OpenEditor()) { name = "iroca-mask-edit" };
            _edit.AddToClassList(UssClass + "__edit");
            body.Add(_edit);

            // 右クリックの「パーツ」操作と UV の島の表示に使うメッシュ。パレットを開かなくても、見つかったか・どれを使っているかが
            // 分かり、ここで差し替えられる(2026-09-30)。
            _mesh = new MeshPartSection(host, host._maskView);
            body.Add(_mesh);

            // AI の「一度きりの有効化」(Sentis 導入・モデル取得)はウィンドウ上部の帯(AiSetupView)にある。ここに置くと、マスク欄を
            // 畳んでいる間は見えず、機能の存在にも準備が要ることにも気づけなかった(2026-09-11 の UX 見直し)。
        }

        /// <summary>ウィンドウの状態を写す(前と同じなら触らない)。</summary>
        public void Refresh() {
            var mv = Host._maskView;
            if (mv == null) {
                return;
            }
            bool open = mv.maskFoldout;
            if (_foldout.value != open) {
                _foldout.SetValueWithoutNotify(open);
            }
            // 開いているときだけ下に間を空ける(変更前の IMGUI と同じ。畳んだ見出しの下は詰める)。
            ZoneCard.SetClass(this, UssClass + "--open", open);
            if (_foldout.text != Localization.ExclusionMask) {
                _foldout.text = Localization.ExclusionMask;
            }
            ZoneCard.SetTooltip(_foldoutToggle, Localization.ExclusionMaskTooltip);
            if (!open) {
                return;
            }

            // 含めるはゾーン単位だけなので、共通マスクが対象なら除外へ戻してから写す。
            mv.EnsureLayerConsistency();
            string target = mv.ActiveTargetName();
            string layer = mv.ActiveLayerName();
            if (target != _summaryTarget || layer != _summaryLayer || _summaryLang != Localization.CurrentLanguage) {
                _summaryTarget = target;
                _summaryLayer = layer;
                _summaryLang = Localization.CurrentLanguage;
                // 切るのは利用者が付けた名前だけにする。全体を後ろから省略すると、いちばん大事な種類(除外・含める)から消える。
                string shown = mv.ActiveTargetIsCommon ? target : ShortName(target);
                ZoneCard.SetText(_summary, string.Format(Localization.MaskCurrentTargetFormat, shown, layer));
                ZoneCard.SetTooltip(_summary, string.Format(Localization.MaskCurrentTargetFormat, target, layer)
                    + "\n" + Localization.MaskCurrentTargetTooltip);
            }

            ZoneCard.SetText(_edit, Localization.MaskEditOpen);
            ZoneCard.SetTooltip(_edit, Localization.MaskEditOpenTooltip);
            // ブラシが ON の間は色を付ける(マスク編集ウィンドウを閉じていても、塗れる状態だと分かるように)。
            ZoneCard.SetClass(_edit, UssClass + "__edit--armed", mv.maskPaintActive);

            _mesh.Refresh();
        }

        // まとめに出す名前の長さの上限(文字数。… を含む)。設定列の下限の幅でも、日英とも種類まで 1 行に入る長さ。
        internal const int MaxSummaryNameLength = 14;

        /// <summary>まとめの 1 行に出す名前(長ければ後ろを … にする。全文はツールチップに出す)。</summary>
        internal static string ShortName(string name) {
            if (name == null || name.Length <= MaxSummaryNameLength) {
                return name;
            }
            int keep = MaxSummaryNameLength - 1;
            // 2 つで 1 文字の組(絵文字など)の途中では切らない。
            if (char.IsHighSurrogate(name[keep - 1])) {
                keep--;
            }
            return name.Substring(0, keep) + "…";
        }

        /// <summary>メッシュの欄のラベルの幅を合わせる(設定列のほかの欄と同じ幅)。</summary>
        public void ApplyLabelWidth(float labelWidth) => _mesh.ApplyLabelWidth(labelWidth);

        /// <summary>ウィンドウへ落とされたメッシュ(FBX・Prefab・シーンのオブジェクト)を、メッシュ欄で選んだときと同じに使う。</summary>
        internal void UseDroppedMesh(GameObject dropped) => _mesh.UseDropped(dropped);
    }
}
