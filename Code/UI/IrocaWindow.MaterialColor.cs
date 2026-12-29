// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using Effect = Iroca.MaterialColorSettings.Effect;
using Toggle = UnityEngine.UIElements.Toggle;

namespace Iroca {
    /// <summary>
    /// 編集中のテクスチャを使うマテリアルの色の設定(<see cref="MaterialColorSettings"/>)を見つけて、テクスチャ欄の下で
    /// 知らせる。プレビューの「アバターの色」(<see cref="PreviewView"/>)に使う設定もここで決める。
    /// </summary>
    public partial class IrocaWindow {
        // 見つけたマテリアルの読み取り結果を、同じ見た目になるもの(要約が同じ)ごとにまとめた組。使っている数の多い順。
        [System.NonSerialized] private List<List<MaterialColorSettings.Report>> _materialColorGroups;
        [System.NonSerialized] private Texture2D _materialColorsFor;
        [System.NonSerialized] private HashSet<Texture> _materialColorTargets;
        [System.NonSerialized] private int _materialColorsScene, _materialColorsSceneVersion;
        [System.NonSerialized] private bool _materialColorsInScene;
        [System.NonSerialized] private double _materialColorsScannedAt, _materialColorsReadAt;
        // 表示に使う組の番号(テクスチャを替えたら先頭に戻す)。
        [System.NonSerialized] private int _materialColorChoice;

        // 開いているシーンの Renderer を探し直す最短の間隔(マテリアルの付け替えを追う。変化の通知があったときだけ)と、
        // 見つけたマテリアルの値を読み直す間隔(インスペクタで色を変えたのを追う)。どちらもウィンドウを描いているときだけ。
        private const double MaterialColorRescanSeconds = 2.0;
        private const double MaterialColorRereadSeconds = 0.5;
        // 動きの途中・入力の直後に、時間で決まる読み直しを待たせる長さの上限(前に読んでから)。マウスを動かし続けていても、案内が古いまま
        // にならないように。
        private const double MaterialColorMaxWaitSeconds = 3.0;

        // 部品が動いている途中か、マウスやキーを使った直後(ズームの途中など)で、読み直しを待たせるか。読み直しは 1 コマを長くする。
        // readAt を 0 に戻した所(影の色の切り替えを押したなど)では待たない。
        private bool HoldsRereads(double now, double readAt) => now - readAt < MaterialColorMaxWaitSeconds
            && (IrocaTween.AnyRunning || now - _lastInputAt < InputRestSeconds);
        private const string MaterialColorDismissedKeyPrefix = IrocaPrefs.MaterialColorDismissedPrefix;

        /// <summary>プレビューの「アバターの色」に使う読み取り結果。マテリアルが見つからなければ null。</summary>
        internal MaterialColorSettings.Report AppearanceReport { get; private set; }

        // ───────────── 開いているテクスチャと、その書き出し物 ─────────────
        // 「このテクスチャを使うもの」を探す所(マテリアルの色の案内・メッシュの探索・Scene のクリック・書き出した画像を使う
        // マテリアルの数)は、どれも元のテクスチャと、いろかで書き出したもの(名前_recolored*)の両方を見る。その組を探すのは
        // アセットの検索なので、ここに 1 つ持って共有する。以前は使う所がそれぞれ探していて、テクスチャを開くと 3 回、
        // その後も 2 秒ごとと Scene のクリックのたびに検索していた。
        [System.NonSerialized] private HashSet<Texture> _sourceTargets;
        [System.NonSerialized] private Texture2D _sourceTargetsFor;
        [System.NonSerialized] private bool _sourceTargetsStale;

        /// <summary>
        /// 開いているテクスチャと、その書き出し物の組(<see cref="MeshUvLocator.TargetTextures"/>)。テクスチャが無ければ null。
        /// 探し直すのは、テクスチャを替えたときと、書き出し物が増えた・消えたかもしれないとき(<see cref="MarkSourceTargetsStale"/>)。
        /// 探し直しても顔ぶれが同じなら同じ組を返す(使う側は、組が替わったかを参照で見てよい)。
        /// </summary>
        internal HashSet<Texture> SourceTargets() {
            var tex = SourceTexture;
            if (tex == null) {
                _sourceTargets = null;
                _sourceTargetsFor = null;
                return null;
            }
            bool sameTexture = _sourceTargets != null && _sourceTargetsFor == tex;
            if (sameTexture && !_sourceTargetsStale) {
                return _sourceTargets;
            }
            var fresh = MeshUvLocator.TargetTextures(tex);
            if (!sameTexture || !_sourceTargets.SetEquals(fresh)) {
                _sourceTargets = fresh;
            }
            _sourceTargetsFor = tex;
            _sourceTargetsStale = false;
            return _sourceTargets;
        }

        /// <summary>
        /// 書き出し物が増えた・消えたかもしれない(自分で書き出した・Project で取り込まれた・消された・動かされた)。
        /// 次に <see cref="SourceTargets"/> を読むときに探し直す。
        /// </summary>
        internal void MarkSourceTargetsStale() => _sourceTargetsStale = true;

        /// <summary>
        /// 読み取り結果を必要なら作り直す。Layout のときだけ動く(同じフレームの Repaint と並ぶ要素をそろえる)。
        /// テクスチャか開いているシーンが替わったら探し直し、シーンで見つけていたら時々探し直す
        /// (素材フォルダから探したときは重いので繰り返さない)。それ以外は値だけを時々読み直す。
        /// 本体の描画(テクスチャ欄の下の案内)と、プレビューの描画(<see cref="PreviewView"/> の「アバターの色」)の両方から呼ぶ。
        /// 本体が裏のタブだと本体の欄が描かれないので、別ウィンドウのプレビューが前のテクスチャのマテリアルの色で描いていた。
        /// 同じフレームに 2 回呼ばれても、探し直し・読み直しは間隔をあけるので 2 回目は何もしない。
        /// </summary>
        /// <param name="outsideGui">IMGUI の描画の外から呼ぶ(UI Toolkit の欄へ写すとき)。そろえる相手の Repaint が無いので、
        /// いつでも動く。描画の外では Event.current は無いか、前のイベントの残りなので見ない。</param>
        internal void RefreshMaterialColors(bool outsideGui = false) {
            if (!outsideGui && (Event.current == null || Event.current.type != EventType.Layout)) {
                return;
            }
            var tex = SourceTexture;
            if (tex == null) {
                _materialColorGroups = null;
                _materialColorsFor = null;
                AppearanceReport = null;
                return;
            }
            double now = EditorApplication.timeSinceStartup;
            int scene = MeshPartController.SceneStamp();
            // 書き出し物の顔ぶれが変わったときも探し直す。以前はテクスチャを替えたときにしか組を作り直さず、書き出した画像へ
            // 差し替えたマテリアルが、案内と「アバターの色」の対象から外れたままになっていた。
            var targets = SourceTargets();
            bool retarget = tex != _materialColorsFor || scene != _materialColorsScene
                            || !ReferenceEquals(targets, _materialColorTargets);
            // 時間で決まる探し直し・読み直しは、マウスを押していない(スライダーのドラッグ中でない)ときだけ。
            // シーンの走査と素材の読み直しがドラッグ中の 1 フレームを止める。素材の値はドラッグでは変わらない。動きの途中・入力の直後も待つ。
            bool idle = !PointerHeld && !HoldsRereads(now, _materialColorsReadAt);
            List<MaterialColorSettings.Report> reports;
            // シーンで見つけていたら、Renderer が変わったかもしれないという通知(SceneRendererChanges)が来たときだけ
            // 探し直す(通知が続いても間隔はあける)。
            if (retarget || (idle && _materialColorsInScene && SceneRendererChanges.Version != _materialColorsSceneVersion
                             && now - _materialColorsScannedAt >= MaterialColorRescanSeconds)) {
                _materialColorsSceneVersion = SceneRendererChanges.Version;
                if (tex != _materialColorsFor) {
                    _materialColorChoice = 0;
                }
                _materialColorTargets = targets;
                reports = MaterialColorSettings.FindForTexture(tex, _materialColorTargets, out _materialColorsInScene);
                _materialColorsFor = tex;
                _materialColorsScene = scene;
                _materialColorsScannedAt = now;
            } else if (idle && now - _materialColorsReadAt >= MaterialColorRereadSeconds && _materialColorGroups != null) {
                reports = new List<MaterialColorSettings.Report>();
                foreach (var g in _materialColorGroups) {
                    foreach (var r in g) {
                        var again = MaterialColorSettings.Analyze(r.material, _materialColorTargets);
                        if (again != null) {
                            reports.Add(again);
                        }
                    }
                }
            } else {
                return;
            }
            _materialColorsReadAt = now;

            var groups = new List<List<MaterialColorSettings.Report>>();
            var bySignature = new Dictionary<string, List<MaterialColorSettings.Report>>();
            foreach (var r in reports) {
                if (!bySignature.TryGetValue(r.signature, out var g)) {
                    g = new List<MaterialColorSettings.Report>();
                    bySignature.Add(r.signature, g);
                    groups.Add(g);
                }
                g.Add(r);
            }
            _materialColorGroups = groups;
            _materialColorChoice = Mathf.Clamp(_materialColorChoice, 0, Mathf.Max(0, groups.Count - 1));
            AppearanceReport = groups.Count > 0 ? groups[_materialColorChoice][0] : null;
        }

        /// <summary>
        /// テクスチャ欄の下の案内(上部の <see cref="_nMaterialColor"/> へ写す)。テクスチャを使うマテリアルに色の設定があるときだけ出す。
        /// 何をしているか・プレビューに入っているか・入っていないものと、色を変えても見た目に出にくい設定を知らせる。
        /// 閉じると、そのテクスチャでは Unity を閉じるまで出さない。どのマテリアルの設定で見るかは、組が 2 つ以上あるときだけ
        /// 本文の下の選択肢(<see cref="_materialChoice"/>)で選ぶ。
        /// </summary>
        private void RefreshMaterialColorNotice() {
            bool shown = MaterialColorNoticeShown();
            _nMaterialColor.Show(shown);
            var groups = _materialColorGroups;
            bool choice = shown && groups.Count > 1;
            NoticeView.SetDisplay(_materialChoice, choice);
            if (!shown) {
                return;
            }
            var r = AppearanceReport;
            // 文面と選択肢は、読み取り結果が替わったとき(読み直しは 0.5 秒ごと)・「アバターの色」の入切・言語の切り替えでだけ作り直す。
            var lang = Localization.CurrentLanguage;
            bool appearanceOn = _previewView != null && _previewView.appearanceMode;
            if (!ReferenceEquals(_materialNoticeFor, r) || _materialNoticeAppearance != appearanceOn || _materialNoticeLang != lang) {
                _materialNoticeText = MaterialColorNoticeText(r, appearanceOn, out _materialNoticeWarn);
                _materialNoticeFor = r;
                _materialNoticeAppearance = appearanceOn;
                _materialNoticeLang = lang;
            }
            _nMaterialColor.Set(_materialNoticeText, _materialNoticeWarn ? MessageType.Warning : MessageType.Info,
                (Localization.LargeSourceDismiss, Localization.MaterialColorDismissTooltip));
            if (!choice) {
                return;
            }
            if (!ReferenceEquals(_materialChoiceLabelsFor, groups) || _materialChoiceLabelsLang != lang) {
                var built = new List<string>(groups.Count);
                for (int i = 0; i < groups.Count; i++) {
                    var g = groups[i];
                    string name = g[0].material.name;
                    built.Add(UniqueChoice(built,
                        g.Count > 1 ? string.Format(Localization.MaterialColorChoiceManyFormat, name, g.Count - 1) : name));
                }
                _materialChoice.choices = built;
                _materialChoiceLabelsFor = groups;
                _materialChoiceLabelsLang = lang;
                _materialChoice.label = Localization.MaterialColorChoice;
                _materialChoice.tooltip = Localization.MaterialColorChoiceTooltip;
            }
            var labels = _materialChoice.choices;
            int index = Mathf.Clamp(_materialColorChoice, 0, labels.Count - 1);
            if (_materialChoice.index != index) {
                _materialChoice.SetValueWithoutNotify(labels[index]);
            }
        }

        /// <summary>
        /// 選択肢の文字列を、前に並べたものと重ならないようにする(2 つ目からに番号を付ける)。DropdownField は選択を文字列で持つので、
        /// 同じ名前のマテリアルが並ぶと、2 つ目を選んでも値が変わらず、選んだことが届かない。internal はテストが見るため。
        /// </summary>
        internal static string UniqueChoice(List<string> before, string label) {
            string unique = label;
            for (int n = 2; before.Contains(unique); n++) {
                unique = string.Format(Localization.MaterialColorChoiceSameNameFormat, label, n);
            }
            return unique;
        }

        // マテリアルの色の案内を出すか(色の設定を読み直してから見る)。
        private bool MaterialColorNoticeShown() {
            RefreshMaterialColors(outsideGui: true);
            var groups = _materialColorGroups;
            if (SourceTexture == null || groups == null || AppearanceReport == null) {
                return false;
            }
            bool any = false;
            foreach (var g in groups) {
                any |= g[0].AffectsColor;
            }
            return any && !TextureNoticeDismissed(MaterialColorDismissedKeyPrefix);
        }

        // 案内の文面と選択肢を何から作ったかの記録。
        [System.NonSerialized] private MaterialColorSettings.Report _materialNoticeFor;
        [System.NonSerialized] private bool _materialNoticeAppearance, _materialNoticeWarn;
        [System.NonSerialized] private LanguageMode _materialNoticeLang, _materialChoiceLabelsLang;
        [System.NonSerialized] private string _materialNoticeText;
        [System.NonSerialized] private List<List<MaterialColorSettings.Report>> _materialChoiceLabelsFor;

        // ───────────── 影の色を塗り先に合わせる ─────────────

        // 影の色を合わせられるマテリアル(lilToon で影を使い、元テクスチャをメインに使い、映す所を一番多く塗っているのが
        // 色の決まったゾーン)。「アバターに反映」欄の「影の色を変更先カラーに合わせる」に出す。無ければ null。
        // 色替えしていないパーツのマテリアル(同じテクスチャを共有する肌など)は入れない(合わせても影の色は変わらない)。
        // 読み直しの間隔は上と同じ。
        [System.NonSerialized] private List<Material> _shadowEligible;
        // そのうち、影の色を合わせる設定になっている数(シーンの「Iroca Recolor」のどれかに入っているか、登録前の保留に入っている)。
        [System.NonSerialized] private int _shadowMatchedCount;

        // 登録前に保留している「影の色を合わせる」マテリアルと、その元テクスチャ(開いているテクスチャと違えば無いものとして扱う)。
        // まだ「Iroca Recolor」が無いときに合わせると、登録を始めずにここへ入れ、シーンのプレビュー(ライブ)にだけ当てる
        // (LivePreview.Target.pendingShadowMatch)。「アバターに非破壊で登録」したらコンポーネントへ書いて空にする(CommitRegistration)。
        // ドメインリロードで消えないようウィンドウに直列化する。文書(Undo の対象)には入れない(切り替えを Ctrl+Z すると色替えの作り直しが走るため)。
        [SerializeField] private Texture2D _pendingShadowSource;
        [SerializeField] private List<Material> _pendingShadowMaterials = new List<Material>();
        // 上をシーンのプレビューへ渡す配列(変えたら作り直す。毎フレーム作らない)。
        [System.NonSerialized] private Material[] _pendingShadowArray;
        [System.NonSerialized] private bool _pendingShadowArrayValid;
        [System.NonSerialized] private Texture2D _pendingShadowArrayFor;

        /// <summary>開いているテクスチャについて、登録前に保留している影の色を合わせるマテリアル(無ければ空。読むだけに使う)。</summary>
        internal IReadOnlyList<Material> PendingShadowMatch {
            get {
                var source = SourceTexture;
                if (source == null || _pendingShadowSource != source || _pendingShadowMaterials == null) {
                    return System.Array.Empty<Material>();
                }
                return _pendingShadowMaterials;
            }
        }

        // シーンのプレビューへ渡す保留(無ければ null)。消えたマテリアルは入れない。internal はテストが見るため。
        internal Material[] PendingShadowMatchForPreview() {
            // 作ったときに開いていたテクスチャも覚える(別のテクスチャを開いている間に作った空の配列を、戻ってきたときに使わない)。
            if (!_pendingShadowArrayValid || _pendingShadowArrayFor != SourceTexture) {
                _pendingShadowArrayValid = true;
                _pendingShadowArrayFor = SourceTexture;
                List<Material> alive = null;
                foreach (var m in PendingShadowMatch) {
                    if (m != null) {
                        (alive ??= new List<Material>()).Add(m);
                    }
                }
                _pendingShadowArray = alive?.ToArray();
            }
            // 開いているテクスチャを替えたら、保留は前のテクスチャのもの(作り直しは足す・外すときだけなので、ここで外す)。
            return _pendingShadowSource == SourceTexture ? _pendingShadowArray : null;
        }

        private static bool Contains(IReadOnlyList<Material> list, Material m) {
            for (int i = 0; i < list.Count; i++) {
                if (list[i] == m) {
                    return true;
                }
            }
            return false;
        }

        // 保留へ足す(開いているテクスチャ以外の保留は捨てる)。
        private void AddPendingShadowMatch(List<Material> materials) {
            var source = SourceTexture;
            if (source == null) {
                return;
            }
            if (_pendingShadowSource != source || _pendingShadowMaterials == null) {
                _pendingShadowSource = source;
                _pendingShadowMaterials = new List<Material>();
            }
            foreach (var m in materials) {
                if (m != null && !_pendingShadowMaterials.Contains(m)) {
                    _pendingShadowMaterials.Add(m);
                }
            }
            _pendingShadowArrayValid = false;
        }

        // 保留から外す。
        private void RemovePendingShadowMatch(List<Material> materials) {
            if (_pendingShadowSource != SourceTexture || _pendingShadowMaterials == null) {
                return;
            }
            foreach (var m in materials) {
                _pendingShadowMaterials.Remove(m);
            }
            _pendingShadowMaterials.RemoveAll(m => m == null);
            _pendingShadowArrayValid = false;
        }

        // 保留を、登録でできたコンポーネントへ書いて空にする(Undo 可。呼び出し側の Undo グループに入る)。
        // 範囲の外のマテリアルは足されない(AddShadowMatch。ビルドで使われない)。
        private void CommitPendingShadowMatch(IrocaRecolor component) {
            var pending = PendingShadowMatch;
            if (component == null || pending.Count == 0) {
                return;
            }
            RecipeRegistration.AddShadowMatch(component, new List<Material>(pending));
            _pendingShadowMaterials = new List<Material>();
            _pendingShadowSource = null;
            _pendingShadowArrayValid = false;
            _shadowMismatchReadAt = 0;
        }

        // 影の色が塗り先とずれていて、まだ合わせる設定になっていないマテリアル(案内に出す)。
        [System.NonSerialized] private List<Material> _shadowMismatch;
        // 影色テクスチャが元テクスチャと別に描かれているマテリアルとそのテクスチャ(影はその色のまま残るので案内に出す)。
        [System.NonSerialized] private List<(Material material, Texture texture)> _shadowTextures;
        [System.NonSerialized] private double _shadowMismatchReadAt;
        // 上を何の読み取り結果・どのゾーンがどこを塗るかから作ったか(テクスチャを替えた・プレビューの確定段が新しい塗る所を
        // 知らせたら、間隔を待たずに作り直す)。
        [System.NonSerialized] private List<List<MaterialColorSettings.Report>> _shadowStateGroups;
        [System.NonSerialized] private ZoneShareGrid _shadowStateShares;
        [System.NonSerialized] private Texture2D _shadowStateFor;

        // 開いているシーンの、マテリアル → それを使う Renderer(マテリアルが映す所を求める。ShadowArea)。シーンの Renderer の
        // 顔ぶれが変わったら(SceneRendererChanges)作り直す。
        [System.NonSerialized] private Dictionary<Material, List<Renderer>> _sceneRenderersByMaterial;
        [System.NonSerialized] private int _sceneRenderersVersion = -1;

        private List<Renderer> SceneRenderersUsing(Material material) {
            if (_sceneRenderersByMaterial == null || _sceneRenderersVersion != SceneRendererChanges.Version) {
                _sceneRenderersVersion = SceneRendererChanges.Version;
                _sceneRenderersByMaterial = new Dictionary<Material, List<Renderer>>();
                foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                    if (EditorUtility.IsPersistent(r)) {
                        continue;
                    }
                    foreach (var m in r.sharedMaterials) {
                        if (m == null) {
                            continue;
                        }
                        if (!_sceneRenderersByMaterial.TryGetValue(m, out var list)) {
                            _sceneRenderersByMaterial.Add(m, list = new List<Renderer>());
                        }
                        if (!list.Contains(r)) {
                            list.Add(r);
                        }
                    }
                }
            }
            return _sceneRenderersByMaterial.TryGetValue(material, out var found) ? found : null;
        }

        // シーンの部品を探すので、毎回は読まない(下の間隔)。案内(テクスチャ欄の下)と切り替え(「アバターに反映」欄)の両方から
        // 呼ぶ。どちらも UI Toolkit の欄へ写すとき(IMGUI の描画の外)なので、Event.current は見ない(以前 Layout のときだけ
        // 読んでいたのは、同じフレームの Repaint と並ぶ要素をそろえるため。UI Toolkit にはその縛りが無い)。
        private void RefreshShadowState() {
            RefreshMaterialColors(outsideGui: true);
            var groups = _materialColorGroups;
            var source = SourceTexture;
            // どのゾーンがどこを塗るか(プレビューの確定段が知らせる。まだ無ければ、どのマテリアルも選べない)。
            var shares = LivePreview.ShadowSharesOf(source);
            double now = EditorApplication.timeSinceStartup;
            // シーンの全「Iroca Recolor」を探すので、マウスを押している間(スライダーのドラッグ中)は読み直さない。
            // 塗る所が替わっていても待つ: 確定段は押したままでも手を止めると届き、その場で読み直すと、つまんでいる途中に案内と切り替えが
            // 出入りして欄ごとずれた。離したときの写し直し(PollShellVersion)が、記録との違いから 1 回だけ読み直す。
            // 押していなければ、読み取り結果・塗る所が替わったとき(マテリアルを読み直した・確定段が届いた)は間隔を待たない
            // (動きの途中・入力の直後だけは、済むまで待つ)。
            bool sameTexture = ReferenceEquals(source, _shadowStateFor);
            bool sameInput = ReferenceEquals(groups, _shadowStateGroups) && ReferenceEquals(shares, _shadowStateShares);
            if (sameTexture && (PointerHeld || HoldsRereads(now, _shadowMismatchReadAt)
                                || (sameInput && now - _shadowMismatchReadAt < MaterialColorRereadSeconds))) {
                // 読み直さない間に消されたマテリアルは、案内にも切り替えにも使わない。
                _shadowEligible?.RemoveAll(m => m == null);
                _shadowMismatch?.RemoveAll(m => m == null);
                _shadowTextures?.RemoveAll(t => t.material == null || t.texture == null);
                return;
            }
            _shadowStateFor = source;
            _shadowStateGroups = groups;
            _shadowStateShares = shares;
            _shadowMismatchReadAt = now;
            _shadowEligible = null;
            _shadowMatchedCount = 0;
            _shadowMismatch = null;
            _shadowTextures = null;
            if (source == null || groups == null || shares == null) {
                return;
            }
            var colors = ZoneColors.From(Session?.zones);
            if (colors.IsEmpty) {
                return;
            }
            // シーンの「Iroca Recolor」は、影の色を合わせられるマテリアルが見つかってから探す。
            IrocaRecolor[] components = null;
            // 登録してあれば、候補は設定を足す範囲(登録先とその子)の中だけ。範囲の外のマテリアルは、押しても足されず
            // 混在の表示のまま変わらなかった。登録が無ければ、押すと保留に入る(シーン全体。登録のときに範囲の中だけが入る)。
            var pending = PendingShadowMatch;
            HashSet<Material> scope = null;
            bool scopeRead = false;
            foreach (var g in groups) {
                foreach (var r in g) {
                    var m = r.material;
                    if (r.slot != MaterialColorSettings.Slot.Main || !MaterialShadowColors.MainTextureIs(m, source)
                        || !MaterialShadowColors.IsEligible(m)) {
                        continue;
                    }
                    if (!scopeRead) {
                        scopeRead = true;
                        var registered = RegisteredComponents();
                        scope = registered.Count > 0 ? RecipeRegistration.ShadowScopeMaterials(registered) : null;
                    }
                    if (scope != null && !scope.Contains(m)) {
                        continue;
                    }
                    // このマテリアルが映す所を一番多く塗っているゾーンの色(ビルド・シーンのプレビューと同じ選び方)。
                    // 色替えしていないパーツなら選ばれない。選ばれても、影がそのパーツの元の色に合わせたものでなければ
                    // (画風の紫・灰の影、白・黒・灰のパーツ)合わせても変わらない。どちらも切り替えにも案内にも出さない。
                    var area = ShadowArea.Of(m, SceneRenderersUsing(m));
                    if (!MaterialShadowColors.TryChooseColors(shares, area, colors, out var sample, out var target)
                        || !MaterialShadowColors.NeedsMatch(m, sample, target)) {
                        continue;
                    }
                    (_shadowEligible ??= new List<Material>()).Add(m);
                    foreach (var t in MaterialShadowColors.SeparateShadowTextures(m, source)) {
                        (_shadowTextures ??= new List<(Material, Texture)>()).Add((m, t));
                    }
                    components ??= Object.FindObjectsByType<IrocaRecolor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                    // 保留は登録が無いときだけ使う(登録があれば設定はコンポーネントにある)。
                    if (RecipeRegistration.HasShadowMatch(components, m, source) || (scope == null && Contains(pending, m))) {
                        _shadowMatchedCount++;
                        continue;
                    }
                    (_shadowMismatch ??= new List<Material>()).Add(m);
                }
            }
        }

        /// <summary>
        /// 「アバターに反映」欄に「影の色を変更先カラーに合わせる」を出すか(影の色を合わせられるマテリアルがある)。
        /// </summary>
        internal bool HasShadowMatchToggle() {
            if (SourceTexture == null) {
                return false;
            }
            RefreshShadowState();
            return _shadowEligible != null && _shadowEligible.Count > 0;
        }

        // 切り替えのツールチップ(対象のマテリアルの名前を入れる)と、何から作ったか。
        [System.NonSerialized] private string _shadowToggleTooltip;
        [System.NonSerialized] private List<Material> _shadowToggleTooltipFor;
        [System.NonSerialized] private LanguageMode _shadowToggleTooltipLang;
        // 切り替えを一度出したテクスチャ(閉じる・替えるまで、対象が無くなっても行を残す)。
        [System.NonSerialized] private Texture2D _shadowToggleShownFor;

        /// <summary>
        /// 「アバターに反映」欄の「影の色を変更先カラーに合わせる」(書き出し欄の <paramref name="toggle"/> へ写す)。このテクスチャを
        /// メインに使う lilToon のマテリアルをまとめて切り替える(一部だけ合わせているときは混在の表示)。マテリアルごとの切り替えは
        /// 「Iroca Recolor」のインスペクタ。設定は「Iroca Recolor」が持つ(登録前はウィンドウの保留。登録したら書き移す)。テクスチャ欄の下の
        /// 案内の「影の色も合わせる」と同じ設定で、案内を閉じた後や、合わせた後に外したいときもここで切り替えられる。
        /// 対象があるかは変更先カラーの選び方で変わるので、同じテクスチャで一度出したら行を残し、対象が無い間は押せなくして理由を出す
        /// (色を替えるたびに行が出入りすると、設定列とプレビューが後から上下に動く)。<paramref name="blockedReason"/> は欄ごと押せない間
        /// (ジョブ中)の理由で、あるときはツールチップにこれを出す。
        /// </summary>
        internal void RefreshShadowMatchToggle(Toggle toggle, string blockedReason) {
            bool usable = HasShadowMatchToggle();
            var source = SourceTexture;
            if (usable) {
                _shadowToggleShownFor = source;
            } else if (source == null || _shadowToggleShownFor != source) {
                _shadowToggleShownFor = null;
            }
            bool shown = _shadowToggleShownFor != null;
            NoticeView.SetDisplay(toggle, shown);
            if (!shown) {
                return;
            }
            if (toggle.enabledSelf != usable) {
                toggle.SetEnabled(usable);
            }
            var lang = Localization.CurrentLanguage;
            if (!usable) {
                if (toggle.text != Localization.ShadowMatchHeader) {
                    toggle.text = Localization.ShadowMatchHeader;
                }
                string reason = blockedReason ?? Localization.ShadowMatchWindowNoTargetTooltip;
                if (toggle.tooltip != reason) {
                    toggle.tooltip = reason;
                }
                return;
            }
            var eligible = _shadowEligible;
            if (!ReferenceEquals(_shadowToggleTooltipFor, eligible) || _shadowToggleTooltipLang != lang) {
                var names = new List<string>(eligible.Count);
                foreach (var m in eligible) {
                    names.Add(m != null ? m.name : "");
                }
                _shadowToggleTooltip = string.Format(Localization.ShadowMatchWindowTooltipFormat,
                    string.Join(Localization.MaterialColorListSeparator, names));
                _shadowToggleTooltipFor = eligible;
                _shadowToggleTooltipLang = lang;
            }
            if (toggle.text != Localization.ShadowMatchHeader) {
                toggle.text = Localization.ShadowMatchHeader;
            }
            string tooltip = blockedReason ?? _shadowToggleTooltip;
            if (toggle.tooltip != tooltip) {
                toggle.tooltip = tooltip;
            }
            bool all = _shadowMatchedCount >= eligible.Count;
            bool mixed = _shadowMatchedCount > 0 && !all;
            if (toggle.showMixedValue != mixed) {
                toggle.showMixedValue = mixed;
            }
            if (toggle.value != all) {
                toggle.SetValueWithoutNotify(all);
            }
        }

        /// <summary>「影の色を変更先カラーに合わせる」を切り替えた(書き出し欄のトグルの変更のコールバックから)。</summary>
        internal void OnShadowMatchToggled(bool next) {
            if (!HasShadowMatchToggle()) {
                return;
            }
            var chosen = new List<Material>(_shadowEligible);
            // 設定(コンポーネント・保留)は次のエディタの更新で書き換える。
            EditorApplication.delayCall += () => {
                if (this == null) {
                    return;
                }
                if (next) {
                    MatchShadowColors(chosen);
                } else {
                    UnmatchShadowColors(chosen);
                }
            };
        }

        /// <summary>
        /// 影の色の案内(上部の <see cref="_nShadowColor"/> へ写す)。マテリアルの影の色は色替えしてもそのままで、元の布に合わせた色
        /// だと白に近い所に色が残って見える。ボタンで Iroca Recolor に設定を足す(登録前ならウィンドウの保留に入れ、登録のときに足す。
        /// マテリアルそのものは変えない)。閉じると、そのテクスチャでは Unity を閉じるまで出さない。
        /// 足した後の切り替えは「アバターに反映」欄(<see cref="RefreshShadowMatchToggle"/>)。
        /// </summary>
        private void RefreshShadowColorNotice() {
            bool same = ReferenceEquals(_shadowNoticeFor, SourceTexture) && _shadowNoticeLang == Localization.CurrentLanguage;
            _shadowNoticeFor = SourceTexture;
            _shadowNoticeLang = Localization.CurrentLanguage;
            // 閉じてある案内のためには読み直さない(読み直しはシーンの「Iroca Recolor」の全探索を含み、0.5 秒ごとに走る)。
            if (SourceTexture == null || TextureNoticeDismissed(IrocaPrefs.ShadowColorDismissedPrefix)) {
                _shadowNoticeMaterials = null;
                _shadowNoticeGoneAt = 0;
                _nShadowColor.Show(false);
                return;
            }
            RefreshShadowState();
            var materials = _shadowMismatch;
            var textures = _shadowTextures;
            bool mismatch = materials != null && materials.Count > 0;
            bool separate = textures != null && textures.Count > 0;
            if (!mismatch && !separate) {
                // 色を選び直している間は対象の有無が行き来するので、出ている案内は、対象の無い状態が続いてから消す(すぐ消すと、色を
                // 替えるたびに設定列とプレビューが上下に動く)。合わせた直後とテクスチャを替えたときは待たない。
                if (same && _nShadowColor.Shown && !_shadowNoticeSettled) {
                    double now = EditorApplication.timeSinceStartup;
                    if (_shadowNoticeGoneAt <= 0) {
                        _shadowNoticeGoneAt = now;
                    }
                    if (now - _shadowNoticeGoneAt < ShadowNoticeLingerSeconds) {
                        // ボタン(合わせるマテリアル)は、出ている文のまま使える。
                        _shadowNoticeMaterials?.RemoveAll(m => m == null);
                        return;
                    }
                }
                _shadowNoticeMaterials = null;
                _shadowNoticeGoneAt = 0;
                _shadowNoticeSettled = false;
                _nShadowColor.Show(false);
                return;
            }
            _shadowNoticeMaterials = null;
            _shadowNoticeGoneAt = 0;
            _shadowNoticeSettled = false;
            _nShadowColor.Show(true);
            // 2 つの案内は 1 つの枠にまとめる。
            string text = null;
            if (mismatch) {
                text = string.Format(Localization.ShadowColorNoticeFormat, materials[0].name);
            }
            // 影色テクスチャが別に描かれていると、影の色を合わせても影の部分はそのテクスチャの色のまま。
            if (separate) {
                string more = string.Format(Localization.ShadowColorTextureNoticeFormat, textures[0].material.name,
                    textures[0].texture.name);
                text = text == null ? more : text + "\n" + more;
            }
            var dismiss = (Localization.LargeSourceDismiss, Localization.ShadowColorDismissTooltip);
            // 「影の色も合わせる」は、合わせられるマテリアルがあるときだけ「閉じる」の前に出す。
            if (mismatch) {
                _shadowNoticeMaterials = materials;
                _nShadowColor.Set(text, MessageType.Info,
                    (Localization.ShadowColorMatchButton, Localization.ShadowColorMatchButtonTooltip), dismiss);
            } else {
                _nShadowColor.Set(text, MessageType.Info, dismiss);
            }
        }

        // 影の色の案内を写したテクスチャと言語・対象が無くなった時刻(0 = ある)・合わせた直後か(案内を待たずに消す)。
        [System.NonSerialized] private Texture2D _shadowNoticeFor;
        [System.NonSerialized] private LanguageMode _shadowNoticeLang;
        [System.NonSerialized] private double _shadowNoticeGoneAt;
        [System.NonSerialized] private bool _shadowNoticeSettled;
        // 対象が無くなってから、案内を消すまでの長さ(秒)。
        private const double ShadowNoticeLingerSeconds = 2.0;

        /// <summary>
        /// このテクスチャのレシピを持つ Iroca Recolor に、影の色を合わせる設定を足す(Undo 可)。まだ登録していなければ
        /// 登録は始めず、ウィンドウの保留に入れる(シーンのプレビューにだけ反映される。「アバターに非破壊で登録」したときにコンポーネントへ書く)。
        /// </summary>
        internal void MatchShadowColors(List<Material> materials) {
            _shadowNoticeSettled = true;
            var components = RegisteredComponents();
            if (components.Count == 0) {
                AddPendingShadowMatch(materials);
                _shadowMismatchReadAt = 0;
                RequestRepaint();
                return;
            }
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Localization.UndoMatchShadowColor);
            foreach (var c in components) {
                RecipeRegistration.AddShadowMatch(c, materials);
            }
            Undo.CollapseUndoOperations(group);
            _shadowMismatchReadAt = 0;
            RequestRepaint();
        }

        /// <summary>
        /// このテクスチャのレシピを持つ、開いているシーンの Iroca Recolor から、影の色を合わせる設定を外す(Undo 可)。
        /// 合わせているかの判定(<see cref="RecipeRegistration.HasShadowMatch"/>)と同じ顔ぶれから外す。登録前の保留からも外す。
        /// </summary>
        internal void UnmatchShadowColors(List<Material> materials) {
            var source = SourceTexture;
            if (source == null) {
                return;
            }
            RemovePendingShadowMatch(materials);
            var components = Object.FindObjectsByType<IrocaRecolor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Localization.UndoUnmatchShadowColor);
            RecipeRegistration.RemoveShadowMatch(components, materials, source);
            Undo.CollapseUndoOperations(group);
            _shadowMismatchReadAt = 0;
            RequestRepaint();
        }

        // 結び付いたレシピを持つ、開いているシーンの Iroca Recolor。
        private List<IrocaRecolor> RegisteredComponents() => RecipeRegistration.OtherUsers(BoundRecipe, null);

        /// <summary>案内の文面。warn は警告の色で出すか(プレビューに入っていない・見た目に出にくい設定がある)。</summary>
        internal static string MaterialColorNoticeText(MaterialColorSettings.Report r, bool appearanceOn, out bool warn) {
            warn = false;
            var sb = new StringBuilder();
            string material = r.material != null ? r.material.name : "";
            bool layer = r.slot != MaterialColorSettings.Slot.Main;
            if (layer) {
                sb.Append(string.Format(Localization.MaterialColorLayerNoticeFormat, material,
                    r.slot == MaterialColorSettings.Slot.Layer2nd ? Localization.MaterialColorLayer2nd : Localization.MaterialColorLayer3rd));
            } else {
                sb.Append(string.Format(Localization.MaterialColorNoticeFormat, material, ShaderLabel(r),
                    EffectList(r.effects)));
            }

            var kind = AppearanceRenderer.KindOf(r);
            if (kind != AppearanceRenderer.Kind.None) {
                sb.Append('\n').Append(!appearanceOn ? Localization.MaterialColorPreviewOff
                    : layer ? Localization.MaterialColorShownInPreviewLayer : Localization.MaterialColorShownInPreview);
            }
            var notShown = AppearanceRenderer.NotPreviewed(r);
            if (notShown != Effect.None) {
                sb.Append('\n').Append(string.Format(Localization.MaterialColorNotPreviewedFormat, EffectList(notShown)));
                warn = true;
            }
            if ((r.effects & Effect.GradationFull) != 0) {
                sb.Append('\n').Append(Localization.MaterialColorGradationFull);
                warn = true;
            }
            if (!layer && (r.effects & Effect.Tint) != 0) {
                // 明るい色にしても届く明るさの目安(掛け算の色の一番明るいチャンネル)。
                float max = Mathf.Max(r.tint.r, Mathf.Max(r.tint.g, r.tint.b));
                if (max < 0.95f) {
                    sb.Append('\n').Append(string.Format(Localization.MaterialColorDarkTintFormat, Mathf.RoundToInt(max * 100f)));
                    if (max < 0.5f) {
                        warn = true;
                    }
                }
            }
            return sb.ToString();
        }

        private static string ShaderLabel(MaterialColorSettings.Report r) {
            switch (r.family) {
                case MaterialColorSettings.Family.LilToon: return "lilToon";
                case MaterialColorSettings.Family.Poiyomi: return "Poiyomi";
                default: return r.material != null && r.material.shader != null ? r.material.shader.name : "";
            }
        }

        // 設定の名前の並び(GradationFull は Gradation と同じものなので名前にしない)。
        private static readonly (Effect effect, System.Func<string> name)[] EffectNames = {
            (Effect.Tint, () => Localization.MaterialColorTint),
            (Effect.ToneCorrection, () => Localization.MaterialColorToneCorrection),
            (Effect.Gradation, () => Localization.MaterialColorGradation),
            (Effect.Layer2nd, () => Localization.MaterialColorLayer2nd),
            (Effect.Layer3rd, () => Localization.MaterialColorLayer3rd),
            (Effect.LayerOtherUv, () => Localization.MaterialColorLayerOtherUv),
            (Effect.PoiColorAdjust, () => Localization.MaterialColorPoiColorAdjust),
            (Effect.PoiDecal, () => Localization.MaterialColorPoiDecal),
            (Effect.PoiRgbMask, () => Localization.MaterialColorPoiRgbMask),
        };

        private static string EffectList(Effect effects) {
            var names = new List<string>();
            foreach (var (e, name) in EffectNames) {
                if ((effects & e) != 0) {
                    names.Add(name());
                }
            }
            return string.Join(Localization.MaterialColorListSeparator, names);
        }
    }
}
