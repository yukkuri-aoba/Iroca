// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// プリセットの状態(欄の開閉・保存名・保存先・マスクの扱い)と、一覧・保存 / 読込 / 削除 / JSON 入出力を担当する。
    /// 欄の要素は <see cref="PresetsSection"/>(UI Toolkit。docs/ui-toolkit-migration.md の段 5c)で、ここは要素を持たない。
    /// 欄はここを写すだけで、書くのはここの入口(Set*・<see cref="Save"/>・<see cref="Delete"/> ほか)を通す。
    /// マスクペイント・プレビュー生成・エクスポートには関与しない。
    /// </summary>
    [System.Serializable]
    internal class PresetsView {
        public bool presetsFoldout;
        public string presetSaveName = "Preset";
        public bool presetStorageProject = true;
        public bool presetIncludeMasks = true;
        public bool presetApplyMasks = true;
        // マスクオプションと JSON 入出力をまとめる低頻度操作の折りたたみ（既定で閉じる）。
        public bool presetAdvancedFoldout;

        [System.NonSerialized] private IrocaWindow _host;

        // プリセットの一覧のキャッシュ(欄へ写すたびにフォルダを列挙しない)。読み直すのは、保存・削除・取り込みの直後と、
        // テクスチャが替わったとき、前に読んでから ListRefreshSeconds 経ったとき(ほかの道具が置いたプリセットは、その分だけ
        // 遅れて見える)。
        //
        // 一覧は保存先ごとに分けて両方出す(2026-11-12)。以前は保存先の切り替えが「一覧に出すもの」も兼ねていて、
        // 反対側に保存したプリセットが見えず、2 つが何の違いなのかも分かりにくかった。
        // 並びは、このテクスチャで作ったものが先(_projectForTexture などがそのフラグ。読み直すときに一緒に決める)。
        [System.NonSerialized] private string[] _projectFiles;
        [System.NonSerialized] private string[] _userFiles;
        [System.NonSerialized] private bool[] _projectForTexture;
        [System.NonSerialized] private bool[] _userForTexture;
        [System.NonSerialized] private string _listedForGuid;
        [System.NonSerialized] private double _listedAt;
        private const double ListRefreshSeconds = 2.0;

        // ファイルごとの「作ったテクスチャ」(先頭だけ読む。更新日時が変わったら読み直す)。
        private struct SourceGuidEntry {
            internal System.DateTime writtenAt;
            internal string guid;
        }
        [System.NonSerialized] private System.Collections.Generic.Dictionary<string, SourceGuidEntry> _sourceGuids;

        private string ActivePresetFolder
            => presetStorageProject ? PresetStore.ProjectPresetFolder : PresetStore.UserPresetFolder;

        // 一覧のキャッシュを捨てる(次に写すときに読み直す)。欄へ写し直す通知も出す。internal は撮影の台本が呼ぶため。
        internal void InvalidatePresetList() {
            _projectFiles = null;
            _userFiles = null;
            _host?.RequestRepaint();
        }

        /// <summary>
        /// 一覧を読み直す: まだ読んでいない・キャッシュを捨てた・テクスチャが替わった・前に読んでから ListRefreshSeconds 経ったとき。
        /// </summary>
        private void RefreshPresetLists() {
            double now = EditorApplication.timeSinceStartup;
            string textureGuid = SessionPersistence.GuidOf(_host != null ? _host.SourceTexture : null);
            bool stale = _projectFiles == null || _userFiles == null
                || _listedForGuid != textureGuid || now - _listedAt >= ListRefreshSeconds;
            if (!stale) {
                return;
            }
            _listedAt = now;
            _listedForGuid = textureGuid;
            SortForTexture(PresetStore.ListJson(PresetStore.ProjectPresetFolder), textureGuid,
                out _projectFiles, out _projectForTexture);
            SortForTexture(PresetStore.ListJson(PresetStore.UserPresetFolder), textureGuid,
                out _userFiles, out _userForTexture);
        }

        /// <summary>
        /// 保存先ごとの一覧(このテクスチャで作ったものが先)と、それぞれがこのテクスチャで作ったものか。欄が写すときに呼ぶ
        /// (古ければ読み直す)。返す配列は読み直すまで同じものなので、写す側は書き換えない。
        /// </summary>
        internal void GetLists(out string[] projectFiles, out bool[] projectForTexture,
            out string[] userFiles, out bool[] userForTexture) {
            RefreshPresetLists();
            projectFiles = _projectFiles;
            projectForTexture = _projectForTexture;
            userFiles = _userFiles;
            userForTexture = _userForTexture;
        }

        // このテクスチャで作ったものを先に、それぞれの中は名前の順に並べる。
        private void SortForTexture(string[] files, string textureGuid, out string[] sorted, out bool[] forTexture) {
            var keys = new bool[files.Length];
            for (int i = 0; i < files.Length; i++) {
                keys[i] = MadeForTexture(files[i], textureGuid);
            }
            var order = new int[files.Length];
            for (int i = 0; i < order.Length; i++) {
                order[i] = i;
            }
            System.Array.Sort(order, (a, b) => keys[a] != keys[b]
                ? (keys[a] ? -1 : 1)
                : string.Compare(Path.GetFileNameWithoutExtension(files[a]), Path.GetFileNameWithoutExtension(files[b]),
                    System.StringComparison.CurrentCultureIgnoreCase));
            sorted = new string[files.Length];
            forTexture = new bool[files.Length];
            for (int i = 0; i < order.Length; i++) {
                sorted[i] = files[order[i]];
                forTexture[i] = keys[order[i]];
            }
        }

        /// <summary>このプリセットを、いま開いているテクスチャで作ったか(マスク・起点の位置がそのまま合う)。</summary>
        private bool MadeForTexture(string file, string textureGuid) {
            if (string.IsNullOrEmpty(textureGuid)) {
                return false;
            }
            System.DateTime writtenAt;
            try {
                writtenAt = File.GetLastWriteTimeUtc(file);
            } catch (System.Exception) {
                return false;
            }
            _sourceGuids ??= new System.Collections.Generic.Dictionary<string, SourceGuidEntry>();
            if (!_sourceGuids.TryGetValue(file, out var entry) || entry.writtenAt != writtenAt) {
                entry = new SourceGuidEntry { writtenAt = writtenAt, guid = PresetStore.ReadSourceTextureGuid(file) };
                _sourceGuids[file] = entry;
            }
            return entry.guid == textureGuid;
        }

        public void Initialize(IrocaWindow host) {
            _host = host;
        }

        // ゾーンが 1 つも無いときは、プリセットを読むのがいちばん多い場面なので、閉じていても開いて見せる(2026-11-12
        // ユーザー要望)。ただし、保存したプリセットがあり、開いても設定列の見えている高さに収まるときだけ(縦幅は
        // プレビューと取り合うので、収まらないなら畳んだまま。ゾーンのカードと同じ考え方)。開閉の保存値 presetsFoldout は
        // 書き換えないので、ゾーンを作れば利用者が選んだ開閉に戻る。見せている間に閉じたら、このウィンドウを開いている
        // 間はもう自動では開かない。決めるのは欄へ写すとき(UpdateAutoOpen)。
        [System.NonSerialized] private bool _autoOpen;
        [System.NonSerialized] private bool _autoOpenDismissed;
        // この欄の今の高さと、開いていたときの高さ(欄の大きさが変わったときに欄が知らせる。NoteHeight)。
        [System.NonSerialized] private float _shownHeight;
        [System.NonSerialized] private float _openHeight;

        /// <summary>欄を開いて見せるか(利用者が開いたか、ゾーンが無いので自動で開いているか)。</summary>
        internal bool ShownOpen => presetsFoldout || _autoOpen;

        /// <summary>自動で開いて見せるかを決め直す(欄へ写す前に呼ぶ)。</summary>
        internal void UpdateAutoOpen() {
            _autoOpen = DecideAutoOpen();
        }

        /// <summary>
        /// 欄の高さ(下の余白を含む)を覚える(欄の大きさが変わったときに欄が呼ぶ。<paramref name="open"/> = 開いて見せていたか)。
        /// </summary>
        internal void NoteHeight(float height, bool open) {
            if (float.IsNaN(height) || height <= 0f) {
                return;
            }
            _shownHeight = height;
            if (open) {
                _openHeight = height;
            }
        }

        private bool DecideAutoOpen() {
            if (presetsFoldout || _autoOpenDismissed || _host == null || _host.SourceTexture == null) {
                return false;
            }
            var zones = _host.Session?.zones;
            if (zones == null || zones.Count > 0) {
                return false;
            }
            RefreshPresetLists();
            if (_projectFiles.Length == 0 && _userFiles.Length == 0) {
                return false;   // 開いても「ありません」の枠が縦幅を取るだけ
            }
            float visible = _host.SettingsVisibleHeight;
            float contentEnd = _host.SettingsContentEnd;
            if (visible <= 0f || contentEnd <= 0f || _shownHeight <= 0f) {
                return false;   // まだ測っていない(欄の大きさが決まったら決め直す)
            }
            float open = _openHeight > 0f ? _openHeight : EstimateOpenHeight();
            return contentEnd - _shownHeight + open <= visible;
        }

        // まだ開いて描いていないときの見積もり(見出し・保存・保存先・詳細・一覧の見出し 2 つと行)。
        private float EstimateOpenHeight() {
            float line = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;
            return line * (6 + _projectFiles.Length + _userFiles.Length) + 8f;
        }

        // ───────────── 欄の入口(PresetsSection の要素のコールバックから) ─────────────
        // どれもウィンドウの表示の設定で、文書(Undo の対象)ではない。変えたら UI の版を進める(欄が写し直す)。

        /// <summary>欄の見出しで開く／畳む。自動で開いている間に畳んだら、このウィンドウではもう自動で開かない。</summary>
        internal void SetFoldout(bool open) {
            bool shownOpen = ShownOpen;
            if (open == shownOpen) {
                return;
            }
            presetsFoldout = open;
            if (!open && _autoOpen) {
                _autoOpenDismissed = true;
                _autoOpen = false;
            }
            if (open) {
                InvalidatePresetList();   // 閉じている間に増えた・消えたプリセットを、開いたときに読み直す
            } else {
                _host?.RequestRepaint();
            }
        }

        internal void SetSaveName(string value) {
            if (presetSaveName == value) {
                return;
            }
            presetSaveName = value;
            _host?.RequestRepaint();
        }

        internal void SetStorageProject(bool project) {
            if (presetStorageProject == project) {
                return;
            }
            presetStorageProject = project;
            _host?.RequestRepaint();
        }

        internal void SetAdvancedFoldout(bool open) {
            if (presetAdvancedFoldout == open) {
                return;
            }
            presetAdvancedFoldout = open;
            _host?.RequestRepaint();
        }

        internal void SetIncludeMasks(bool on) {
            if (presetIncludeMasks == on) {
                return;
            }
            presetIncludeMasks = on;
            _host?.RequestRepaint();
        }

        internal void SetApplyMasks(bool on) {
            if (presetApplyMasks == on) {
                return;
            }
            presetApplyMasks = on;
            _host?.RequestRepaint();
        }

        /// <summary>「保存」: 今の名前で、選んでいる保存先へ保存する(同じ名前があれば上書きしてよいか確かめる)。</summary>
        internal void Save() => SavePreset(presetSaveName);

        /// <summary>行の「×」: 確かめてから消す。internal はテストが確認の画面を出さずに答えるため(<see cref="DeleteConfirmForTests"/>)。</summary>
        internal void Delete(string file) {
            string pname = Path.GetFileNameWithoutExtension(file);
            bool yes = DeleteConfirmForTests?.Invoke() ?? EditorUtility.DisplayDialog(Localization.Confirm,
                Localization.DeletePresetConfirm(pname), Localization.OK, Localization.Cancel);
            if (!yes) {
                return;
            }
            bool ok = PresetStore.Delete(file);
            InvalidatePresetList();
            Notify(ok ? Localization.PresetDeleted : Localization.PresetDeleteFailed);
        }

        // テストが削除の確認の画面を出さずに答える(true = 消す)。
        internal static System.Func<bool> DeleteConfirmForTests;

        private void SavePreset(string name) {
            string existingPath = PresetStore.PresetFilePath(ActivePresetFolder, name);
            if (File.Exists(existingPath)) {
                if (!EditorUtility.DisplayDialog(
                        Localization.Confirm,
                        Localization.PresetOverwriteConfirm(Path.GetFileNameWithoutExtension(existingPath)),
                        Localization.Overwrite,
                        Localization.Cancel)) {
                    return;
                }
            }

            var data = BuildPresetData(name);
            bool ok = presetStorageProject
                ? PresetStore.SaveToProject(name, data)
                : PresetStore.SaveToUser(name, data);
            InvalidatePresetList();
            Notify(ok ? Localization.PresetSaved : Localization.PresetSaveFailed);
        }

        // ウィンドウ右下に非モーダル通知を出す（EditorUtility.DisplayDialog は Editor 全体を
        // ブロックするため、結果通知には ShowNotification を使う。ExportView.NotifyError と同型）。
        private void Notify(string message) {
            _host?.ShowNotification(new GUIContent(message));
        }

        private IrocaPresetData BuildPresetData(string presetName) {
            _host.EnsureAllZoneIds();
            var session = _host.Session;

            // 複製して書く（id は引き継ぐ）。スポイト位置も書き、読むときに別のテクスチャなら外す（PresetApplier）。
            var zonesCopy = session.zones.ConvertAll(z => z?.Clone());

            var data = new IrocaPresetData {
                name = presetName,
                sourceTextureGuid = SessionPersistence.GuidOf(_host.SourceTexture),
                zones = zonesCopy,
            };
            // 優先度は並び順(古い layerIndex を残すと、読み込みの移行が保存した並びを戻す)。
            foreach (var z in zonesCopy) {
                if (z != null) {
                    z.layerIndex = 0;
                }
            }
            // 編集モード(かんたん/通常/上級)は UI 表示の好みであり色設定ではないため、
            // プリセットには保存しない（読込で表示モードが勝手に変わらないように）。
            RecolorSettings.From(session).CopyTo(data);

            if (presetIncludeMasks) {
                _host.WriteMaskToPreset(data);
            }

            return data;
        }

        // テストが確認の画面を出さずに答える(0 = マスクは読まない、1 = やめる、2 = マスクも読む。画面の戻り値と同じ)。
        internal static System.Func<int> ForeignMaskChoiceForTests;

        // internal は OldFormatLoadTests が古いバージョンのプリセットを読み込むため。
        internal void LoadPreset(string filePath) {
            var data = PresetStore.Load(filePath);
            if (data == null) {
                Notify(Localization.PresetLoadFailed);
                return;
            }

            // 別のテクスチャで作ったプリセットのマスクは、このテクスチャの場所に合わない。今のマスクを置き換えてよいか確かめる。
            bool applyMasks = presetApplyMasks;
            if (applyMasks && PresetApplier.HasMasks(data)
                && PresetApplier.MadeForOtherTexture(data, SessionPersistence.GuidOf(_host.SourceTexture))) {
                int choice = ForeignMaskChoiceForTests?.Invoke() ?? EditorUtility.DisplayDialogComplex(Localization.Confirm,
                    Localization.PresetForeignMaskConfirm, Localization.PresetForeignMaskSkip, Localization.Cancel, Localization.PresetForeignMaskApply);
                if (choice == 1) {
                    return;
                }
                applyMasks = choice == 2;
            }

            // ゾーン・処理設定・(選んでいれば)マスクを 1 ステップの Undo で読み込む(EditingSession.ApplyPreset)。
            // 編集モードはプリセットで上書きしない（現在の表示モードを維持）。
            if (_host.Editing.ApplyPreset(data, applyMasks)) {
                _host.SaveMasksToFile();
            }

            _host.ResetActiveMaskTarget();
            Notify(Localization.PresetLoaded);
        }

        internal void ExportPresetJson() {
            string path = EditorUtility.SaveFilePanel(
                Localization.ExportJson, "", "Iroca_preset", "json");
            if (string.IsNullOrEmpty(path)) {
                return;
            }
            var data = BuildPresetData(Path.GetFileNameWithoutExtension(path));
            bool ok = PresetStore.SaveToPath(path, data);
            InvalidatePresetList();   // 書き出し先がプリセットのフォルダのこともある
            // 「プリセットを保存しました」とは出さない(一覧に増えないので、保存に失敗したように見えた)。
            Notify(ok ? string.Format(Localization.PresetJsonExportedFormat, Path.GetFileName(path)) : Localization.PresetJsonExportFailed);
        }

        internal void ImportPresetJson() {
            string path = EditorUtility.OpenFilePanel(
                Localization.ImportJson, "", "json");
            if (string.IsNullOrEmpty(path)) {
                return;
            }
            LoadPreset(path);
        }
    }
}
