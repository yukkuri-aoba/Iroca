// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
//
// Unity 不要の部品を検査する最小のテストランナー（NuGet に依存しない）。
//
// テストの足し方: Tests クラスに `public static void 名前()` を書くだけ。リフレクションで全件拾う。
// 失敗は例外（Check.* が投げる）で表す。出力は 1 行 1 件:
//   PASS <名前>
//   FAIL <名前>: <理由>
// 終了コードは失敗件数。pytest(test_unit_run.py) はこの出力を件ごとに読む。
using System;
using System.Collections.Generic;
using Color = UnityEngine.Color;
using Mathf = UnityEngine.Mathf;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Iroca.UnitRun {
    internal static class Program {
        private static int Main(string[] args) {
            var tests = typeof(Tests).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.GetParameters().Length == 0 && m.ReturnType == typeof(void))
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .ToList();
            if (args.Length > 0 && args[0] == "--list") {
                foreach (var t in tests) {
                    Console.WriteLine(t.Name);
                }
                return 0;
            }
            int failed = 0;
            foreach (var t in tests) {
                try {
                    t.Invoke(null, null);
                    Console.WriteLine($"PASS {t.Name}");
                } catch (TargetInvocationException ex) {
                    failed++;
                    string msg = (ex.InnerException?.Message ?? ex.Message).Replace('\n', ' ').Replace('\r', ' ');
                    Console.WriteLine($"FAIL {t.Name}: {msg}");
                }
            }
            return failed;
        }
    }

    internal static class Check {
        public static void Equal<T>(T expected, T actual, string what) {
            if (!Equals(expected, actual)) {
                throw new Exception($"{what}: expected <{expected}> but was <{actual}>");
            }
        }

        public static void True(bool cond, string what) {
            if (!cond) {
                throw new Exception(what);
            }
        }

        public static TEx Throws<TEx>(Action a, string what) where TEx : Exception {
            try { a(); } catch (TEx ex) { return ex; } catch (Exception ex) { throw new Exception($"{what}: expected {typeof(TEx).Name} but got {ex.GetType().Name}"); }
            throw new Exception($"{what}: expected {typeof(TEx).Name} but nothing was thrown");
        }
    }

    /// <summary>テスト本体。1 メソッド = 1 件。</summary>
    public static class Tests {
        // ─── ZoomSteps（Ctrl+スクロールのズーム。マウスの 1 目盛りは量 3、上向き = 拡大が負） ───

        private const float ZoomLimit = 128f;

        // 倍率を量 delta のスクロール count 回分動かし、通った倍率を順に返す。
        private static List<float> ScrollZoom(float zoom, float delta, int count, float max = ZoomLimit) {
            var seen = new List<float>();
            float pending = 0f;
            for (int i = 0; i < count; i++) {
                seen.Add(zoom = ZoomSteps.Scroll(zoom, delta, max, ref pending));
            }
            return seen;
        }

        // マウスはどの目盛りでも動き、速さは以前と同じ(4 目盛りで、きりのよい倍率 3 つ分)。戻せば同じ倍率を通って戻る。
        public static void Zoom_EveryMouseNotchMoves_AtTheSameSpeed() {
            var up = ScrollZoom(1f, -3f, 24);
            for (int i = 0; i < up.Count; i++) {
                Check.True(up[i] > (i == 0 ? 1f : up[i - 1]), $"{i + 1} 目盛り目で拡大しない: {string.Join(", ", up)}");
            }
            Check.Equal(2f, up[3], "4 目盛りで 100% → 200%(125・150・200)");
            Check.Equal(5f, up[7], "8 目盛りで 500%");
            var down = ScrollZoom(up[up.Count - 1], 3f, up.Count);
            for (int i = 0; i < down.Count - 1; i++) {
                Check.Equal(up[up.Count - 2 - i], down[i], $"戻しの {i + 1} 目盛り目");
            }
            Check.Equal(1f, down[down.Count - 1], "同じだけ戻すと 100%");
        }

        // タッチパッドの細かい量では、少しずつ(1 回に 1 刻みまで)動き、量の合計が同じならマウスと同じ倍率に着く。
        public static void Zoom_SmallScrolls_MoveLittleByLittle() {
            foreach (float delta in new[] { 0.05f, 0.125f, 0.25f, 0.3f, 0.45f, 0.5f }) {   // 0.3・0.45 は刻みを割り切らない(端数の持ち越し)
                var seen = ScrollZoom(1f, -delta, (int)Math.Round(12.0 / delta));
                float prev = 1f, largest = 1f;
                foreach (float z in seen) {
                    Check.True(z >= prev, $"量 {delta} で拡大中に縮んだ");
                    largest = Math.Max(largest, z / prev);
                    prev = z;
                }
                Check.True(largest < 1.05f, $"量 {delta} の 1 回で {largest:F3} 倍に飛んだ");
                Check.True(Math.Abs(prev - 2f) < 0.07f, $"量 {delta} の合計 12 で 200% の近くに着かない: {prev}");
            }
        }

        // 向きを変えたら、持ち越した量を捨ててすぐ反対へ動く。
        public static void Zoom_ReversingTheDirection_ActsAtOnce() {
            float pending = 0f;
            float z = ZoomSteps.Scroll(2f, -0.45f, ZoomLimit, ref pending);
            Check.Equal(2f, z, "刻みに満たない量で動いた");
            z = ZoomSteps.Scroll(z, 0.5f, ZoomLimit, ref pending);
            Check.True(z < 2f, "向きを変えた最初の 1 刻みで縮小しない");
        }

        // 100% を通り過ぎるときは 100% で止まり、次のスクロールで先へ進む。
        public static void Zoom_StopsAt100OnTheWay() {
            foreach (float delta in new[] { -3f, 3f, -7f, 7f, -30f }) {
                for (float start = 0.25f; start < 4f; start += 0.03125f) {
                    float from = ZoomSteps.Snap(start, ZoomLimit), z = from;
                    float pending = 0f;
                    bool hit = false;
                    for (int i = 0; i < 40 && !hit && (delta < 0f ? z < 1f : z > 1f); i++) {
                        z = ZoomSteps.Scroll(z, delta, ZoomLimit, ref pending);
                        hit = z == 1f;
                    }
                    if (delta < 0f ? from < 1f : from > 1f) {
                        Check.True(hit, $"{from} から量 {delta} のスクロールで 100% を飛び越えた");
                        float next = ZoomSteps.Scroll(1f, delta, ZoomLimit, ref pending);
                        Check.True(delta < 0f ? next > 1f : next < 1f, "100% から先へ進まない");
                    }
                }
            }
        }

        // 下限 25% と、画像の大きさで決まる上限を超えない。上限が 100% より小さくても 100% には届く。
        public static void Zoom_StaysInRange() {
            Check.Equal(0.25f, ScrollZoom(1f, 3f, 40)[39], "下限");
            Check.Equal(128f, ScrollZoom(1f, -3f, 80)[79], "上限");
            Check.Equal(128f, ZoomSteps.Max, "見出しの幅を決める最大の倍率");
            float limited = ScrollZoom(1f, -3f, 80, 5.3f)[79];
            Check.True(limited <= 5.3f && limited > 5.1f, $"上限 5.3 の手前で止まらない: {limited}");
            Check.Equal(limited, ZoomSteps.Snap(40f, 5.3f), "上限が下がったら、上限へ寄せる");
            Check.Equal(1f, ScrollZoom(0.25f, -3f, 40, 0.5f)[39], "上限が 100% より小さくても 100% まで拡大できる");
        }

        // 以前の刻み(保存されている倍率)と、いまの刻みの倍率は、そのまま残る。半端な値は近い刻みへ寄せる。
        public static void Zoom_SnapKeepsTheSteps() {
            foreach (float z in new[] { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f, 5f, 6f, 8f, 10f, 12f, 16f, 20f, 24f, 32f, 40f, 48f, 64f, 80f, 96f, 128f }) {
                Check.Equal(z, ZoomSteps.Snap(z, ZoomLimit), "きりのよい倍率");
            }
            foreach (float z in ScrollZoom(0.25f, -0.5f, 200)) {
                Check.Equal(z, ZoomSteps.Snap(z, ZoomLimit), "スクロールで着く倍率");
            }
            Check.Equal(1f, ZoomSteps.Snap(1.01f, ZoomLimit), "半端な値");
        }

        // ─── PathUtils.SanitizeFileName（プリセット保存・エクスポートの新規ファイル名） ───

        private static string San(string s) => PathUtils.SanitizeFileName(s, "fallback");

        public static void Sanitize_KeepsOrdinaryName() => Check.Equal("my_preset 01", San("my_preset 01"), "ordinary");
        public static void Sanitize_KeepsJapanese() => Check.Equal("青い服", San("青い服"), "japanese");
        public static void Sanitize_EmptyUsesFallback() {
            Check.Equal("fallback", San(null), "null");
            Check.Equal("fallback", San(""), "empty");
            Check.Equal("fallback", San("   "), "spaces");
        }

        public static void Sanitize_CannotEscapeFolder() {
            // 区切りを置換するので、どう書いても同じフォルダの 1 ファイル名にしかならない。
            foreach (var s in new[] { "../evil", "..\\evil", "a/b", "a\\b", "/abs", "C:\\x\\y" }) {
                string r = San(s);
                Check.True(r.IndexOf('/') < 0 && r.IndexOf('\\') < 0, $"separator left in <{r}> from <{s}>");
                Check.True(r != ".." && r != ".", $"dot name <{r}> from <{s}>");
            }
            Check.Equal("fallback", San(".."), "dotdot alone");
        }

        public static void Sanitize_TrimsTrailingDotsAndSpaces() {
            // Windows は末尾の '.' / ' ' を無言で落とすので、残すと保存名と参照名がずれる。
            Check.Equal("name", San("name. . "), "trailing");
            Check.Equal("a.b", San("a.b"), "inner dot kept");
        }

        public static void Sanitize_EscapesWindowsReservedNames() {
            Check.Equal("_CON", San("CON"), "CON");
            Check.Equal("_con", San("con"), "lowercase");
            Check.Equal("_LPT1.backup", San("LPT1.backup"), "with extension");
            Check.Equal("CONSOLE", San("CONSOLE"), "prefix only is not reserved");
        }

        public static void Sanitize_ReplacesInvalidChars() {
            // どの OS で保存しても同じ名前にする(Mac・Linux の Path.GetInvalidFileNameChars() は '/' と NUL しか返さない)。
            Check.Equal("a_b_c_d_e_f_g_h", San("a:b*c?d\"e<f>g|h"), "symbols");
            Check.Equal("a_b_c", San("a\tb\u001fc"), "control characters");
        }

        // ─── ShortcutText（文言の中のキー操作の書き方） ───

        public static void Shortcut_WindowsAndLinuxKeepCtrl() =>
            Check.Equal("戻す（Ctrl+Z / Ctrl+Y）", ShortcutText.For("戻す（Ctrl+Z / Ctrl+Y）", false), "not mac");

        public static void Shortcut_MacUsesCmd() {
            Check.Equal("戻す（Cmd+Z）", ShortcutText.For("戻す（Ctrl+Z）", true), "undo");
            Check.Equal("Cmd+Shift+Z でやり直す", ShortcutText.For("Ctrl+Y でやり直す", true), "redo");
            Check.Equal("Cmd+scroll to zoom", ShortcutText.For("Ctrl+scroll to zoom", true), "zoom");
        }

        // ─── JapaneseWrap（折り返す日本語の文の行頭・行末の体裁） ───

        // 期待する囲みは [ ] で書く。
        private static void Wrapped(string expected, string what) {
            string text = expected.Replace("[", "").Replace("]", "");
            Check.Equal(expected.Replace("[", "<nobr>").Replace("]", "</nobr>"), JapaneseWrap.Apply(text), what);
        }

        public static void JapaneseWrap_KeepsPunctuationWithNeighbour() {
            Wrapped("使えま[す。]次", "句点は前の 1 字と");
            Wrapped("色[（赤]と青", "括弧の始まりは次の 1 字と");
            Wrapped("名前[「袖」]です", "1 字の括弧はひとまとまり");
            Wrapped("色[（陰]影も含[む）。]次", "続く約物は 1 つの囲み");
        }

        public static void JapaneseWrap_KeepsSmallKanaAndLongMark() {
            Wrapped("[チェッ]ク", "小書きの仮名は続けて 1 つの囲み");
            Wrapped("[ゾー]ン", "長音は前の 1 字と");
        }

        public static void JapaneseWrap_LeavesOtherTextAlone() {
            foreach (string s in new[] { null, "", "日本語の文字", "Loading the image…", "名前 <b> です。", "1 行目\n・2 行目", "A ・B" }) {
                Check.True(ReferenceEquals(s, JapaneseWrap.Apply(s)), "そのまま返す: " + s);
            }
        }

        public static void JapaneseWrap_DoesNotSplitSurrogatePairs() =>
            Wrapped("印[\U0001F600。]次", "絵文字を割らない");

        // 印を外すと、どの文も元に戻る(字を落とさない・並べ替えない)。
        public static void JapaneseWrap_OnlyAddsTags() {
            foreach (string s in new[] { "（「」）。、", "。", "（", "あ（い）う「え」お。\nか、き（", "50％です！？", "……", "ー\nー" }) {
                Check.Equal(s, JapaneseWrap.Apply(s).Replace("<nobr>", "").Replace("</nobr>", ""), "字");
            }
        }

        public static void JapaneseWrap_CacheIsReusedAndBounded() {
            const string text = "覚える。";
            Check.True(ReferenceEquals(JapaneseWrap.Apply(text), JapaneseWrap.Apply(text)), "同じ文は作り直さない");
            for (int i = 0; i < JapaneseWrap.CacheLimit * 2 + 3; i++) {
                JapaneseWrap.Apply("名前" + i + "です。");
            }
            Check.True(JapaneseWrap.CacheCount <= JapaneseWrap.CacheLimit, "覚える数の上限");
        }

        // ─── PathUtils.ToAssetsRelativeOrNull（出力先が Assets 配下かの判定） ───

        private static readonly string ProjectRoot =
            Path.Combine(Path.GetTempPath(), "iroca_unitrun_project").Replace('\\', '/');
        private static readonly string AssetsFolder = ProjectRoot + "/Assets";

        private static string Rel(string p) => PathUtils.ToAssetsRelativeOrNull(p, AssetsFolder);

        public static void AssetsRel_RelativeInside() => Check.Equal("Assets/Tex/a.png", Rel("Assets/Tex/a.png"), "relative");
        public static void AssetsRel_AbsoluteInside() => Check.Equal("Assets/Tex/a.png", Rel(AssetsFolder + "/Tex/a.png"), "absolute");
        public static void AssetsRel_AssetsFolderItself() => Check.Equal("Assets", Rel(AssetsFolder), "folder");
        public static void AssetsRel_ParentTraversalRejected() => Check.Equal(null, Rel("Assets/../evil.png"), "traversal");
        public static void AssetsRel_SiblingPrefixRejected() => Check.Equal(null, Rel(ProjectRoot + "/AssetsExtra/a.png"), "prefix trap");
        public static void AssetsRel_OutsideRejected() => Check.Equal(null, Rel(ProjectRoot + "/Packages/a.png"), "outside");
        public static void AssetsRel_EmptyIsNull() {
            Check.Equal(null, Rel(null), "null");
            Check.Equal(null, Rel(""), "empty");
        }

        public static void AssetsRel_BackslashesNormalized()
            => Check.Equal("Assets/Tex/a.png", Rel((AssetsFolder + "/Tex/a.png").Replace('/', Path.DirectorySeparatorChar)), "native separators");

        public static void AssetsRel_DriveLetterCaseInsensitive() {
            // Windows ではドライブレターの大小が揺れる（C:/ と c:/）。他 OS では該当しない。
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }
            string flipped = char.IsUpper(AssetsFolder[0])
                ? char.ToLowerInvariant(AssetsFolder[0]) + AssetsFolder.Substring(1)
                : char.ToUpperInvariant(AssetsFolder[0]) + AssetsFolder.Substring(1);
            Check.Equal("Assets/a.png", Rel(flipped + "/a.png"), "drive letter case");
        }

        // ─── PathUtils.ExportFolderFor（書き出しの置き場所。パッケージの中には書かない） ───

        public static void ExportFolder_InsideAssetsIsTheSameFolder() {
            Check.Equal("Assets/Tex", PathUtils.ExportFolderFor("Assets/Tex/a.png"), "Assets の中");
            Check.Equal("Assets", PathUtils.ExportFolderFor("Assets/a.png"), "Assets 直下");
        }

        public static void ExportFolder_PackageMirrorsUnderExports() {
            // VCC / ALCOM の更新でパッケージのフォルダは丸ごと入れ替わるので、Assets の下へ写す。
            Check.Equal("Assets/Iroca/Exports/Packages/com.example.outfit/Textures",
                PathUtils.ExportFolderFor("Packages/com.example.outfit/Textures/a.png"), "Packages");
            Check.Equal("Assets/Iroca/Exports/Packages/com.example.outfit/Textures",
                PathUtils.ExportFolderFor("Packages\\com.example.outfit\\Textures\\a.png"), "backslash");
        }

        public static void ExportFolder_RoundTripsToTheSourceFolder() {
            string src = "Packages/com.example.outfit/Textures";
            Check.Equal(src, PathUtils.SourceFolderOfExport(PathUtils.ExportFolderFor(src + "/a.png")), "round trip");
            Check.Equal("Assets/Tex", PathUtils.SourceFolderOfExport("Assets/Tex"), "ordinary folder");
            Check.Equal("Assets/Iroca/Exports", PathUtils.SourceFolderOfExport("Assets/Iroca/Exports"), "exports root");
            Check.Equal("Assets/Iroca/Exports/Assets/x", PathUtils.SourceFolderOfExport("Assets/Iroca/Exports/Assets/x"),
                "Assets の中の元は写さない");
        }

        public static void ExportFolder_ParentTraversalStaysInExports()
            => Check.Equal("Assets/Iroca/Exports", PathUtils.ExportFolderFor("Packages/../../evil/a.png"), "traversal");

        // ─── AtomicFile（エクスポート・セッション・マスク保存の書き込み） ───

        private static string TempDir() {
            string d = Path.Combine(Path.GetTempPath(), "iroca_unitrun_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        public static void Atomic_CreatesNewFile() {
            string d = TempDir();
            try {
                string p = Path.Combine(d, "new.txt");
                AtomicFile.WriteAllText(p, "こんにちは");
                Check.Equal("こんにちは", File.ReadAllText(p), "content");
                var bytes = File.ReadAllBytes(p);
                Check.True(!(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF), "no BOM");
                Check.True(!File.Exists(p + ".tmp"), "tmp removed");
            } finally { Directory.Delete(d, true); }
        }

        public static void Atomic_OverwritesExisting() {
            string d = TempDir();
            try {
                string p = Path.Combine(d, "a.bin");
                File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
                AtomicFile.WriteAllBytes(p, new byte[] { 9, 8 });
                Check.Equal("9,8", string.Join(",", File.ReadAllBytes(p)), "content");
                Check.True(!File.Exists(p + ".tmp"), "tmp removed");
            } finally { Directory.Delete(d, true); }
        }

        public static void Atomic_LockedTargetKeepsOriginal() {
            // 置換先が他プロセスに開かれたまま（Unity が読み込み中など）だと、しばらく繰り返したあと失敗する。
            // そのとき原本は元のまま残り、書きかけの一時ファイルも残らないこと。
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return; // Linux は開いたままでも置換できる
            }
            string d = TempDir();
            try {
                string p = Path.Combine(d, "locked.png");
                File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
                using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    Check.Throws<IOException>(() => AtomicFile.WriteAllBytes(p, new byte[] { 7 }), "locked");
                }
                Check.Equal("1,2,3", string.Join(",", File.ReadAllBytes(p)), "original intact");
                Check.True(!File.Exists(p + ".tmp"), "tmp removed");
            } finally { Directory.Delete(d, true); }
        }

        public static void Atomic_RetriesWhileTargetIsBrieflyLocked() {
            // ウイルス対策・検索インデクサなどが置換先を一瞬つかんでいる間は、待って繰り返して書き切る
            // （以前はここで「置換されるファイルを削除できません」になり、セッション保存が失敗していた）。
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }
            string d = TempDir();
            try {
                string p = Path.Combine(d, "busy.json");
                File.WriteAllBytes(p, new byte[] { 1 });
                var holder = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None);
                var release = System.Threading.Tasks.Task.Run(() => {
                    System.Threading.Thread.Sleep(100);
                    holder.Dispose();
                });
                AtomicFile.WriteAllBytes(p, new byte[] { 2, 3 });
                release.Wait();
                Check.Equal("2,3", string.Join(",", File.ReadAllBytes(p)), "content after the lock was released");
                Check.True(!File.Exists(p + ".tmp"), "tmp removed");
            } finally { Directory.Delete(d, true); }
        }

        public static void Atomic_IfChanged_SkipsSameContent() {
            // 自動保存: 中身が同じなら書かない(更新時刻も変えない)。
            string d = TempDir();
            try {
                string p = Path.Combine(d, "same.json");
                Check.True(AtomicFile.WriteAllTextIfChanged(p, "{\"a\":\"マスク\"}"), "first write creates the file");
                var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(p, old);
                Check.True(!AtomicFile.WriteAllTextIfChanged(p, "{\"a\":\"マスク\"}"), "same content is not written");
                Check.Equal(old, File.GetLastWriteTimeUtc(p), "file untouched");
                Check.True(!File.Exists(p + ".tmp"), "no tmp");
            } finally { Directory.Delete(d, true); }
        }

        public static void Atomic_IfChanged_WritesDifferentContent() {
            // 長さが同じでも中身が違えば書く。長さが違っても書く。
            string d = TempDir();
            try {
                string p = Path.Combine(d, "diff.json");
                File.WriteAllText(p, "abc");
                Check.True(AtomicFile.WriteAllTextIfChanged(p, "abd"), "same length, different bytes");
                Check.Equal("abd", File.ReadAllText(p), "content after same-length change");
                Check.True(AtomicFile.WriteAllTextIfChanged(p, "abde"), "different length");
                Check.Equal("abde", File.ReadAllText(p), "content after length change");
                var bytes = File.ReadAllBytes(p);
                Check.True(!(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF), "no BOM");
            } finally { Directory.Delete(d, true); }
        }

        public static void Atomic_IfChanged_BomFileIsRewritten() {
            // 比べるのはバイト列。BOM 付きの同じ文字列は別物として BOM なしで書き直す(WriteAllText と同じ結果にそろえる)。
            string d = TempDir();
            try {
                string p = Path.Combine(d, "bom.json");
                File.WriteAllText(p, "x", new System.Text.UTF8Encoding(true));
                Check.True(AtomicFile.WriteAllTextIfChanged(p, "x"), "BOM file differs");
                Check.Equal("x", string.Join(",", File.ReadAllBytes(p).Select(b => ((char)b).ToString())), "no BOM after rewrite");
            } finally { Directory.Delete(d, true); }
        }

        public static void Atomic_MissingFolderThrowsWithoutLeftovers() {
            string d = TempDir();
            try {
                string p = Path.Combine(d, "no_such_dir", "x.txt");
                Check.Throws<DirectoryNotFoundException>(() => AtomicFile.WriteAllText(p, "x"), "missing dir");
                Check.True(Directory.GetFiles(d, "*", SearchOption.AllDirectories).Length == 0, "nothing written");
            } finally { Directory.Delete(d, true); }
        }

        // ─── MetaFile（書き出しでインポート設定を引き継ぐときの .meta の GUID の差し替え） ───

        private const string NewGuid = "0123456789abcdef0123456789abcdef";

        private static string Meta(string nl) =>
            "fileFormatVersion: 2" + nl
            + "guid: 5f1e2d3c4b5a69788796a5b4c3d2e1f0" + nl
            + "TextureImporter:" + nl
            + "  externalObjects: {}" + nl
            + "  spriteSheet:" + nl
            + "    sprites: []" + nl
            + "  - first: {fileID: 2800000, guid: 5f1e2d3c4b5a69788796a5b4c3d2e1f0, type: 3}" + nl;

        public static void Meta_ReplacesGuidLf() {
            Check.True(MetaFile.TryReplaceGuid(Meta("\n"), NewGuid, out var r), "LF の .meta で GUID の行が見つからない");
            Check.Equal(Meta("\n").Replace("guid: 5f1e2d3c4b5a69788796a5b4c3d2e1f0\n", "guid: " + NewGuid + "\n"), r, "LF");
        }

        public static void Meta_ReplacesGuidCrlfAndKeepsLineEnds() {
            // Windows の Git(autocrlf)で取り出した .meta。以前は CRLF の行末で一致せず、元の GUID のまま写していた。
            Check.True(MetaFile.TryReplaceGuid(Meta("\r\n"), NewGuid, out var r), "CRLF の .meta で GUID の行が見つからない");
            Check.True(r.Contains("guid: " + NewGuid + "\r\n"), "CRLF の行末が保たれていない");
            Check.Equal(Meta("\r\n").Split('\n').Length, r.Split('\n').Length, "行数");
            Check.True(!r.Replace("\r\n", "").Contains("\n"), "LF だけの行ができた");
        }

        public static void Meta_LeavesNestedReferencesAlone() {
            // 行頭でない guid:(入れ子の参照)は差し替えない。
            MetaFile.TryReplaceGuid(Meta("\n"), NewGuid, out var r);
            Check.True(r.Contains("{fileID: 2800000, guid: 5f1e2d3c4b5a69788796a5b4c3d2e1f0, type: 3}"), "入れ子の参照まで書き換えた");
        }

        public static void Meta_LastLineWithoutNewline() {
            Check.True(MetaFile.TryReplaceGuid("fileFormatVersion: 2\r\nguid: abc123", NewGuid, out var r), "末尾の改行が無い");
            Check.Equal("fileFormatVersion: 2\r\nguid: " + NewGuid, r, "content");
        }

        public static void Meta_NoGuidLineIsRefused() {
            Check.True(!MetaFile.TryReplaceGuid("fileFormatVersion: 2\nTextureImporter:\n", NewGuid, out var r), "GUID の行が無いのに成功した");
            Check.Equal(null, r, "replaced");
            Check.True(!MetaFile.TryReplaceGuid("guid: XYZ\n", NewGuid, out _), "16 進でない GUID");
            Check.True(!MetaFile.TryReplaceGuid("", NewGuid, out _), "empty");
        }

        // ─── PreviewLatency（プレビューの体感時間: 操作 → 画面） ───
        // 周波数 1000 = 1 タイムスタンプ 1 ms として時刻を直接書く。

        private const long Hz = 1000;

        private static void SetStage(LatencyStageMarks m, long scheduled, long workStart, long coreStart,
            long coreEnd, long workEnd, long applied, long uploadStart, long uploadEnd) {
            m.Scheduled = scheduled; m.WorkStart = workStart; m.CoreStart = coreStart; m.CoreEnd = coreEnd;
            m.WorkEnd = workEnd; m.Applied = applied; m.UploadStart = uploadStart; m.UploadEnd = uploadEnd;
        }

        // 操作 100 → 準備 110..112 → プロキシ(コア 20ms) が 152 に表示 → フル(コア 200ms) が 363 に表示。
        private static PreviewLatencyCycle ProxyAndFullCycle() {
            var c = new PreviewLatencyCycle { Input = 100, FirstInput = 100, PrepStart = 110, PrepEnd = 112 };
            SetStage(c.Proxy, 112, 113, 115, 135, 136, 140, 150, 152);
            SetStage(c.Full, 140, 141, 145, 345, 350, 355, 360, 363);
            return c;
        }

        private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

        public static void Latency_ProxyAndFull_MilestonesAndSums() {
            var r = PreviewLatencyReport.Build(ProxyAndFullCycle(), Hz);
            Check.True(r.HasInput, "has input");
            Check.True(Near(52, r.FirstShownMs), $"first shown = proxy upload end (52), was {r.FirstShownMs}");
            Check.True(Near(263, r.FinalShownMs), $"final shown = full upload end (263), was {r.FinalShownMs}");
            Check.True(double.IsNaN(r.DetailShownMs), "no detail");
            Check.True(Near(263, r.LastShownMs), "last shown = final without detail");
            Check.True(Near(52, r.StaleMs), "stale = first shown when the first input is the last");
            // メインスレッド = 準備 2 + プロキシ転送 2 + フル転送 3。コア = 20 + 200。
            Check.True(Near(7, r.MainThreadMs), $"main thread 7, was {r.MainThreadMs}");
            Check.True(Near(220, r.CoreMs), $"core 220, was {r.CoreMs}");
            Check.Equal(16, r.Segments.Length, "2 request + 7 proxy + 7 full segments");
            Check.True(r.Segments.All(s => s.EndMs >= s.StartMs), "segments are not reversed");
        }

        public static void Latency_ApplyWork_IsMainThreadBeforeRepaintWait() {
            // フル段の受け取り(シーンへの反映など)が 355..358。再描画待ちはその終わりから数える。
            var c = ProxyAndFullCycle();
            c.Full.ApplyEnd = 358;
            var r = PreviewLatencyReport.Build(c, Hz);
            var apply = r.Segments.Single(s => s.Lane == PreviewLatencyReport.LaneFull && s.Name.StartsWith("受け取り"));
            Check.True(apply.Kind == LatencyKind.Main && Near(255, apply.StartMs) && Near(258, apply.EndMs),
                $"apply 255..258 on the main thread, was {apply.Kind} {apply.StartMs}..{apply.EndMs}");
            var wait = r.Segments.Single(s => s.Lane == PreviewLatencyReport.LaneFull && s.Name == "再描画待ち");
            Check.True(Near(258, wait.StartMs) && Near(260, wait.EndMs), $"repaint wait 258..260, was {wait.StartMs}..{wait.EndMs}");
            Check.True(Near(7 + 3, r.MainThreadMs), $"main thread adds the apply work, was {r.MainThreadMs}");
            Check.Equal(17, r.Segments.Length, "one more segment than without the apply mark");
        }

        public static void Latency_WaitIsInputToGenerationStart() {
            var r = PreviewLatencyReport.Build(ProxyAndFullCycle(), Hz);
            var wait = r.Segments.Single(s => s.Lane == PreviewLatencyReport.LaneRequest && s.Kind == LatencyKind.Wait);
            Check.True(Near(0, wait.StartMs) && Near(10, wait.EndMs), $"wait 0..10, was {wait.StartMs}..{wait.EndMs}");
        }

        public static void Latency_NoProxy_FirstEqualsFinal() {
            var c = new PreviewLatencyCycle { Input = 100, FirstInput = 100, PrepStart = 101, PrepEnd = 102 };
            SetStage(c.Full, 102, 103, 104, 204, 205, 210, 220, 222);
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(Near(122, r.FinalShownMs), "final");
            Check.True(Near(r.FinalShownMs, r.FirstShownMs), "first == final without proxy");
            Check.True(r.Segments.All(s => s.Lane != PreviewLatencyReport.LaneProxy), "no proxy lane");
        }

        public static void Latency_DragFinish_ShowsWaitBeforeFull() {
            // ドラッグの追従: プロキシが 152 に出たあと、手を止めて 0.2 秒後にフル段を投入した。
            var c = new PreviewLatencyCycle { Input = 100, FirstInput = 100, PrepStart = 110, PrepEnd = 112 };
            SetStage(c.Proxy, 112, 113, 115, 135, 136, 140, 150, 152);
            SetStage(c.Full, 340, 341, 345, 545, 550, 555, 560, 563);
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(Near(52, r.FirstShownMs), "first shown is the drag proxy");
            Check.True(Near(463, r.FinalShownMs), "final shown");
            var wait = r.Segments.Single(s => s.Lane == PreviewLatencyReport.LaneFull && s.Kind == LatencyKind.Wait
                                              && s.Name.StartsWith("待ち"));
            Check.True(Near(40, wait.StartMs) && Near(240, wait.EndMs), $"wait 40..240, was {wait.StartMs}..{wait.EndMs}");
        }

        public static void Latency_ChainedFull_HasNoStartWait() {
            // 通常の直列ではプロキシの受け取りと同時にフル段を投入するので、待ちの区間は出さない。
            var r = PreviewLatencyReport.Build(ProxyAndFullCycle(), Hz);
            Check.True(!r.Segments.Any(s => s.Lane == PreviewLatencyReport.LaneFull && s.Name.StartsWith("待ち")),
                "no start wait in the chained case");
        }

        public static void Latency_Detail_WaitStartsAtFinalShown() {
            var c = ProxyAndFullCycle();
            c.Detail.PrepStart = 663;
            SetStage(c.Detail, 665, 666, 667, 707, 710, 712, 720, 722);
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(Near(622, r.DetailShownMs), $"detail shown 622, was {r.DetailShownMs}");
            Check.True(Near(622, r.LastShownMs), "last shown = detail");
            var wait = r.Segments.First(s => s.Lane == PreviewLatencyReport.LaneDetail);
            Check.True(wait.Kind == LatencyKind.Wait && Near(263, wait.StartMs) && Near(563, wait.EndMs),
                $"detail wait 263..563 (the debounce after the final), was {wait.StartMs}..{wait.EndMs}");
            Check.True(Near(7 + 2 + 2, r.MainThreadMs), $"main thread adds detail prep/upload, was {r.MainThreadMs}");
            Check.True(Near(260, r.CoreMs), $"core adds detail 40, was {r.CoreMs}");
        }

        public static void Latency_DetailNotShown_IsIgnored() {
            var c = ProxyAndFullCycle();
            c.Detail.PrepStart = 663;
            c.Detail.Scheduled = 665;
            c.Detail.WorkStart = 666; // 取り消されて画面に出なかった
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(double.IsNaN(r.DetailShownMs), "no detail");
            Check.True(r.Segments.All(s => s.Lane != PreviewLatencyReport.LaneDetail), "no detail lane");
        }

        public static void Latency_Stale_CountsFromFirstUnshownInput() {
            var c = ProxyAndFullCycle();
            c.FirstInput = 40; // ドラッグの開始。最後の操作(100)の 60ms 前
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(Near(112, r.StaleMs), $"stale = 60 + first shown 52, was {r.StaleMs}");
            Check.True(Near(52, r.FirstShownMs), "milestones stay relative to the last input");
        }

        public static void Latency_ProxyOnly_ReportsFirstWithoutFinal() {
            // ドラッグの追従・確定前: プロキシだけ画面に出た段階でもレポートを出し、確定は未(NaN)。
            var c = ProxyAndFullCycle();
            c.Full.Applied = c.Full.UploadStart = c.Full.UploadEnd = 0;
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(r != null, "proxy-only cycle has a report");
            Check.True(!r.IsFinal && double.IsNaN(r.FinalShownMs), "final is pending");
            Check.True(Near(52, r.FirstShownMs), $"first shown = proxy (52), was {r.FirstShownMs}");
            Check.True(Near(52, r.LastShownMs), "last shown = proxy");
            Check.True(r.Segments.All(s => s.Lane != PreviewLatencyReport.LaneFull), "no full lane yet");
        }

        public static void Latency_NothingShown_ReturnsNull() {
            var c = ProxyAndFullCycle();
            c.Proxy.UploadEnd = 0;
            c.Full.UploadEnd = 0;
            Check.True(PreviewLatencyReport.Build(c, Hz) == null, "nothing on screen yet -> no report");
        }

        public static void Latency_NoInput_OriginIsGenerationStart() {
            var c = ProxyAndFullCycle();
            c.Input = 0;
            c.FirstInput = 0;
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(!r.HasInput, "no input");
            Check.True(Near(253, r.FinalShownMs), $"final from prep start (110), was {r.FinalShownMs}");
            Check.True(r.Segments.All(s => s.Kind != LatencyKind.Wait || s.Lane != PreviewLatencyReport.LaneRequest),
                "no input wait segment");
        }

        // スクロール・ズーム: 最後の操作 100 → 手を止めて間引きの待ち(ここでは 300)のあと拡大表示の準備 400..402 →
        // 切り出し(コア無し) → 430 に表示。プロキシ・フル段は無い。
        private static PreviewLatencyCycle ViewChangeCycle() {
            var c = new PreviewLatencyCycle { ViewChange = true, Input = 100 };
            c.Detail.PrepStart = 400;
            SetStage(c.Detail, 402, 403, 0, 0, 415, 420, 426, 430);
            return c;
        }

        public static void Latency_ViewChange_MeasuresDetailFromLastViewChange() {
            var r = PreviewLatencyReport.Build(ViewChangeCycle(), Hz);
            Check.True(r != null && r.ViewChange && r.HasInput, "view-change cycle has a report");
            Check.True(Near(330, r.DetailShownMs), $"detail shown 330, was {r.DetailShownMs}");
            Check.True(Near(330, r.LastShownMs), "last shown = detail");
            Check.True(double.IsNaN(r.FirstShownMs) && double.IsNaN(r.FinalShownMs) && double.IsNaN(r.StaleMs),
                "no first / final / stale for a view change");
            var wait = r.Segments.Single(s => s.Lane == PreviewLatencyReport.LaneRequest);
            Check.True(wait.Kind == LatencyKind.Wait && Near(0, wait.StartMs) && Near(300, wait.EndMs),
                $"request wait 0..300 (the debounce), was {wait.StartMs}..{wait.EndMs}");
            Check.True(r.Segments.All(s => s.Lane == PreviewLatencyReport.LaneRequest
                                           || s.Lane == PreviewLatencyReport.LaneDetail),
                "only the request and detail lanes");
            // メインスレッド = 切り出し範囲の計算 2 + 転送 4。コア処理は無い(フル段の出力の切り出しだけ)。
            Check.True(Near(6, r.MainThreadMs), $"main thread 6, was {r.MainThreadMs}");
            Check.True(Near(0, r.CoreMs), $"no core, was {r.CoreMs}");
        }

        public static void Latency_ViewChange_DetailNotShown_ReturnsNull() {
            var c = ViewChangeCycle();
            c.Detail.UploadStart = c.Detail.UploadEnd = 0; // 次のスクロールで取り消された
            Check.True(PreviewLatencyReport.Build(c, Hz) == null, "view change with nothing on screen -> no report");
        }

        public static void Latency_CoreReports_FollowShownStages() {
            var c = ProxyAndFullCycle();
            c.Proxy.CoreReport = new PerfReport(20, 512, 512, new ZonePerfEntry[0]);
            c.Full.CoreReport = new PerfReport(200, 4096, 4096, new ZonePerfEntry[0]);
            var r = PreviewLatencyReport.Build(c, Hz);
            Check.True(ReferenceEquals(c.Proxy.CoreReport, r.ProxyCore), "proxy core of this operation");
            Check.True(ReferenceEquals(c.Full.CoreReport, r.FullCore), "full core of this operation");

            // 確定前(ドラッグの追従): フル段の計測はワーカーが書き終えていても、画面に出るまで載せない。
            c.Full.Applied = c.Full.UploadStart = c.Full.UploadEnd = 0;
            r = PreviewLatencyReport.Build(c, Hz);
            Check.True(ReferenceEquals(c.Proxy.CoreReport, r.ProxyCore) && r.FullCore == null,
                "full core is not shown before the final");
        }

        public static void Latency_ViewChange_HasNoCoreReport() {
            var r = PreviewLatencyReport.Build(ViewChangeCycle(), Hz);
            Check.True(r.ProxyCore == null && r.FullCore == null, "scroll / zoom runs no core");
        }

        public static void InputClock_CarriesUnshownInputsAcrossCancelledCycles() {
            var clock = new PreviewInputClock();
            clock.NoteInput(10);
            clock.NoteInput(20);
            var c1 = new PreviewLatencyCycle();
            clock.Snapshot(c1);
            Check.Equal(20L, c1.Input, "c1 last input");
            Check.Equal(10L, c1.FirstInput, "c1 first input");

            // c1 は新しい操作で取り消された。画面はまだ止まったまま。
            clock.NoteInput(30);
            var c2 = new PreviewLatencyCycle();
            clock.Snapshot(c2);
            Check.Equal(30L, c2.Input, "c2 last input");
            Check.Equal(10L, c2.FirstInput, "c2 keeps the first unshown input");

            // c2 のスナップショット後の操作は、c2 が画面に出てもまだ反映されていない。
            clock.NoteInput(35);
            clock.NoteShown();
            var c3 = new PreviewLatencyCycle();
            clock.Snapshot(c3);
            Check.Equal(35L, c3.FirstInput, "input after the shown snapshot carries over");

            clock.NoteShown();
            clock.NoteInput(50);
            var c4 = new PreviewLatencyCycle();
            clock.Snapshot(c4);
            Check.Equal(50L, c4.FirstInput, "fresh start after everything was shown");
        }

        // ─── MeshRaycast（Scene でモデルをクリックした場所をプレビューで示す） ───

        // z = 0 の平面に置いた 1×1 の四角(2 枚の三角形)。UV は位置の xy と同じ。
        private static readonly UnityEngine.Vector3[] QuadVerts = {
            new UnityEngine.Vector3(0, 0, 0), new UnityEngine.Vector3(1, 0, 0),
            new UnityEngine.Vector3(1, 1, 0), new UnityEngine.Vector3(0, 1, 0),
        };
        private static readonly UnityEngine.Vector2[] QuadUv = {
            new UnityEngine.Vector2(0, 0), new UnityEngine.Vector2(1, 0),
            new UnityEngine.Vector2(1, 1), new UnityEngine.Vector2(0, 1),
        };
        private static readonly int[] QuadTris = { 0, 1, 2, 0, 2, 3 };

        private static void Near(float expected, float actual, string what) {
            if (Math.Abs(expected - actual) > 1e-4f) {
                throw new Exception($"{what}: expected <{expected}> but was <{actual}>");
            }
        }

        public static void Raycast_HitsQuadAndInterpolatesUv() {
            bool hit = MeshRaycast.Intersect(new UnityEngine.Vector3(0.25f, 0.75f, -1f), new UnityEngine.Vector3(0, 0, 1),
                                             QuadVerts, QuadTris, float.PositiveInfinity, MeshRaycast.Faces.Both, out var h);
            Check.True(hit, "hit");
            Check.Equal(1, h.triangle, "upper-left triangle");
            Near(1f, h.t, "distance");
            var uv = MeshRaycast.InterpolateUv(QuadUv, QuadTris, h);
            Near(0.25f, uv.x, "u");
            Near(0.75f, uv.y, "v");
        }

        public static void Raycast_HitsBackFace() {
            // 両面を描くマテリアル(Faces.Both)では、服の内側の裏面もクリックで拾う。
            bool hit = MeshRaycast.Intersect(new UnityEngine.Vector3(0.6f, 0.2f, 2f), new UnityEngine.Vector3(0, 0, -1),
                                             QuadVerts, QuadTris, float.PositiveInfinity, MeshRaycast.Faces.Both, out var h);
            Check.True(hit, "hit from behind");
            Near(2f, h.t, "distance");
            var uv = MeshRaycast.InterpolateUv(QuadUv, QuadTris, h);
            Near(0.6f, uv.x, "u");
            Near(0.2f, uv.y, "v");
        }

        public static void Raycast_RespectsCulledFaces() {
            // QuadTris の並びは cross(b − a, c − a) が +z を向く = 表は +z 側。
            var fromFront = new UnityEngine.Vector3(0.5f, 0.4f, 1f);
            var fromBack = new UnityEngine.Vector3(0.5f, 0.4f, -1f);
            var toMinusZ = new UnityEngine.Vector3(0, 0, -1);
            var toPlusZ = new UnityEngine.Vector3(0, 0, 1);
            Check.True(MeshRaycast.Intersect(fromFront, toMinusZ, QuadVerts, QuadTris, float.PositiveInfinity,
                                             MeshRaycast.Faces.Front, out _), "front face, front only");
            Check.True(!MeshRaycast.Intersect(fromBack, toPlusZ, QuadVerts, QuadTris, float.PositiveInfinity,
                                              MeshRaycast.Faces.Front, out _), "back face is culled");
            Check.True(MeshRaycast.Intersect(fromBack, toPlusZ, QuadVerts, QuadTris, float.PositiveInfinity,
                                             MeshRaycast.Faces.Back, out _), "back face, back only");
            Check.True(!MeshRaycast.Intersect(fromFront, toMinusZ, QuadVerts, QuadTris, float.PositiveInfinity,
                                              MeshRaycast.Faces.Back, out _), "front face is culled");

            // 手前の面が消える向きなら、奥で表を向いている面に当たる(カメラが服の内側にあるとき)。
            // 手前 z = 0 は表が +z(光線から見て裏)、奥 z = 1 は並びを逆にして表が −z(光線から見て表)。
            var verts = new UnityEngine.Vector3[8];
            for (int i = 0; i < 4; i++) {
                verts[i] = QuadVerts[i];
                verts[i + 4] = QuadVerts[i] + new UnityEngine.Vector3(0, 0, 1);
            }
            int[] tris = { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6 };
            Check.True(MeshRaycast.Intersect(fromBack, toPlusZ, verts, tris, float.PositiveInfinity,
                                             MeshRaycast.Faces.Front, out var h), "far front face");
            Check.True(h.triangle >= 2, $"far quad expected, got triangle {h.triangle}");
            Near(2f, h.t, "distance to the far quad");
            Check.True(MeshRaycast.Intersect(fromBack, toPlusZ, verts, tris, float.PositiveInfinity,
                                             MeshRaycast.Faces.Both, out h) && h.triangle < 2, "both faces: the near quad");
        }

        public static void Raycast_PicksNearestTriangle() {
            // 奥(z = 1)の四角を先に並べても、手前(z = 0)が選ばれる。
            var verts = new UnityEngine.Vector3[8];
            for (int i = 0; i < 4; i++) {
                verts[i] = QuadVerts[i] + new UnityEngine.Vector3(0, 0, 1);
                verts[i + 4] = QuadVerts[i];
            }
            int[] tris = { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
            bool hit = MeshRaycast.Intersect(new UnityEngine.Vector3(0.5f, 0.4f, -1f), new UnityEngine.Vector3(0, 0, 1),
                                             verts, tris, float.PositiveInfinity, MeshRaycast.Faces.Both, out var h);
            Check.True(hit, "hit");
            Check.True(h.triangle >= 2, $"front quad expected, got triangle {h.triangle}");
            Near(1f, h.t, "distance to the front quad");
        }

        public static void Raycast_Misses() {
            var origin = new UnityEngine.Vector3(0.5f, 0.5f, -1f);
            Check.True(!MeshRaycast.Intersect(new UnityEngine.Vector3(1.5f, 0.5f, -1f), new UnityEngine.Vector3(0, 0, 1),
                                              QuadVerts, QuadTris, float.PositiveInfinity, MeshRaycast.Faces.Both, out _), "outside the quad");
            Check.True(!MeshRaycast.Intersect(origin, new UnityEngine.Vector3(0, 0, -1),
                                              QuadVerts, QuadTris, float.PositiveInfinity, MeshRaycast.Faces.Both, out _), "pointing away");
            Check.True(!MeshRaycast.Intersect(origin, new UnityEngine.Vector3(1, 0, 0),
                                              QuadVerts, QuadTris, float.PositiveInfinity, MeshRaycast.Faces.Both, out _), "parallel");
            Check.True(!MeshRaycast.Intersect(origin, new UnityEngine.Vector3(0, 0, 1),
                                              QuadVerts, QuadTris, 0.5f, MeshRaycast.Faces.Both, out _), "farther than maxT");
            Check.True(!MeshRaycast.Intersect(origin, new UnityEngine.Vector3(0, 0, 1),
                                              QuadVerts, new[] { 0, 1, 9 }, float.PositiveInfinity, MeshRaycast.Faces.Both, out _), "bad index is skipped");
        }

        public static void Raycast_WrapToTexture() {
            var w = MeshRaycast.WrapToTexture(new UnityEngine.Vector2(1.25f, -0.5f), out var shift);
            Near(0.25f, w.x, "u wrapped");
            Near(0.5f, w.y, "v wrapped");
            Near(1f, shift.x, "u shift");
            Near(-1f, shift.y, "v shift");
            // 0..1 の内側(端の 1 を含む)はそのまま。1.0 を 0 へ畳むと端の画素が反対側へ飛ぶ。
            w = MeshRaycast.WrapToTexture(new UnityEngine.Vector2(1f, 0f), out shift);
            Near(1f, w.x, "u = 1 kept");
            Near(0f, w.y, "v = 0 kept");
            Near(0f, shift.x + shift.y, "no shift");
        }

        // ─── MaskRegionEdit(右クリックの「ここも塗る / ここは塗らない / この部分だけ塗る」) ───
        // 画素は 6 つ: 範囲 = [0..2]、範囲の外 = [3..5]。範囲は bool[]、マスクの層は 1 画素 1 ビットの語の並び。

        private static bool[] Mask(params int[] on) {
            var m = new bool[6];
            foreach (int i in on) {
                m[i] = true;
            }
            return m;
        }

        private static ulong[] Layer(params int[] on) => PackBits(6, on);

        private static ulong[] PackBits(int n, params int[] on) {
            var b = new ulong[(n + 63) >> 6];
            foreach (int i in on) {
                b[i >> 6] |= 1UL << (i & 63);
            }
            return b;
        }

        private static bool Bit(ulong[] b, int i) => (b[i >> 6] & (1UL << (i & 63))) != 0UL;

        private static string Bits(ulong[] b) {
            var c = new char[6];
            for (int i = 0; i < 6; i++) {
                c[i] = Bit(b, i) ? '1' : '0';
            }
            return new string(c);
        }

        private static int CountBits(ulong[] b, int n) {
            int k = 0;
            for (int i = 0; i < n; i++) {
                if (Bit(b, i)) {
                    k++;
                }
            }
            return k;
        }

        private static unsafe MaskRegionEditResult Apply(MaskRegionOp op, ulong[] ex, ulong[] inc, ulong[] common) {
            fixed (bool* r = Region)
            fixed (ulong* e = ex, i = inc, c = common) {
                return MaskRegionEdit.Apply(op, r, Region.Length, e, i, c);
            }
        }

        private static unsafe void Span(ulong[] target, ulong[] opposite, int start, int end, bool paint) {
            fixed (ulong* t = target, o = opposite) {
                MaskRegionEdit.BrushSpan(t, o, start, end, paint);
            }
        }

        private static unsafe void Stamp(ulong[] target, ulong[] opposite, int w, int h, float cx, float cy, float r,
                                         bool paint, out int x0, out int y0, out int x1, out int y1) {
            fixed (ulong* t = target, o = opposite) {
                MaskRegionEdit.StampDisk(t, o, w, h, cx, cy, r, paint, out x0, out y0, out x1, out y1);
            }
        }

        private static readonly bool[] Region = Mask(0, 1, 2);

        public static void MaskEdit_PaintHere_IncludesAndClearsZoneExclusion() {
            var ex = Layer(1, 4);          // 範囲の中 1 と外 4 を外していた
            var inc = Layer(5);
            var common = Layer(2, 3);
            var r = Apply(MaskRegionOp.PaintHere, ex, inc, common);
            Check.Equal("111001", Bits(inc), "include = 範囲 + 既存");
            Check.Equal("000010", Bits(ex), "範囲の中の除外だけ消える");
            Check.Equal("001100", Bits(common), "共通の除外は触らない");
            Check.Equal(1, r.commonOverlap, "範囲の中の共通の重なり");
            Check.Equal(4, r.changed, "含める 3 + 除外を消す 1");
        }

        public static void MaskEdit_PaintHere_AllowsMissingExclusion() {
            var inc = Layer();
            var r = Apply(MaskRegionOp.PaintHere, null, inc, null);
            Check.Equal("111000", Bits(inc), "include");
            Check.Equal(0, r.commonOverlap, "no common");
        }

        public static void MaskEdit_DontPaintHere_ExcludesAndClearsInclude() {
            var ex = Layer(4);
            var inc = Layer(0, 5);
            var r = Apply(MaskRegionOp.DontPaintHere, ex, inc, null);
            Check.Equal("111010", Bits(ex), "exclude = 範囲 + 既存");
            Check.Equal("000001", Bits(inc), "範囲の中の含めるだけ消える");
            Check.Equal(4, r.changed, "除外 3 + 含めるを消す 1");
        }

        public static void MaskEdit_DontPaintHere_CommonWithoutInclude() {
            var common = Layer(5);
            Apply(MaskRegionOp.DontPaintHere, common, null, null);
            Check.Equal("111001", Bits(common), "共通の除外へ足す");
        }

        public static void MaskEdit_OnlyThisPart_ExcludesOutsideOnly() {
            var ex = Layer(1);             // 範囲の中で外していた所は、この部分を塗るので消す
            var inc = Layer(2, 4);         // 範囲の外の含めるは消し、中は残す
            var common = Layer(0);
            var r = Apply(MaskRegionOp.OnlyThisPart, ex, inc, common);
            Check.Equal("000111", Bits(ex), "範囲の外だけ除外");
            Check.Equal("001000", Bits(inc), "範囲の中の含めるは残る(足しもしない)");
            Check.Equal(1, r.commonOverlap, "範囲の中の共通の重なり");
            Check.Equal(5, r.changed, "外 3 + 中の除外 1 + 外の含める 1");
        }

        public static void MaskEdit_ClearHere_RemovesBothMasksInRegionOnly() {
            var ex = Layer(1, 4);
            var inc = Layer(0, 5);
            var common = Layer(2);
            var r = Apply(MaskRegionOp.ClearHere, ex, inc, common);
            Check.Equal("000010", Bits(ex), "範囲の中の除外だけ消える");
            Check.Equal("000001", Bits(inc), "範囲の中の含めるだけ消える");
            Check.Equal("001000", Bits(common), "共通の除外は触らない");
            Check.Equal(2, r.changed, "除外 1 + 含める 1");
        }

        public static void MaskEdit_ClearHere_CountsCommonOverlap() {
            var ex = Layer(1);
            var common = Layer(2, 5);
            var r = Apply(MaskRegionOp.ClearHere, ex, null, common);
            Check.Equal(1, r.commonOverlap, "範囲の中の共通の除外だけ数える");
            Check.Equal("001001", Bits(common), "共通の除外は消さない");
        }

        private static unsafe MaskRegionEditResult CountClear(ulong[] ex, ulong[] inc, ulong[] common) {
            fixed (bool* region = Region)
            fixed (ulong* e = ex, i = inc, c = common) {
                return MaskRegionEdit.CountClear(region, Region.Length, e, i, c);
            }
        }

        public static void MaskEdit_CountClear_MatchesApplyWithoutWriting() {
            var ex = Layer(1, 4);
            var inc = Layer(0, 1, 5);
            var common = Layer(2);
            var counted = CountClear(ex, inc, common);
            Check.Equal("010010", Bits(ex), "数えるだけでは除外を書き換えない");
            Check.Equal("110001", Bits(inc), "数えるだけでは含めるを書き換えない");
            var applied = Apply(MaskRegionOp.ClearHere, ex, inc, common);
            Check.Equal(applied.changed, counted.changed, "changed が当てたときと同じ");
            Check.Equal(applied.commonOverlap, counted.commonOverlap, "commonOverlap が当てたときと同じ");
            Check.Equal(3, counted.changed, "除外 1 + 含める 2");
        }

        public static void MaskEdit_CountClear_NothingToClearIsZero() {
            var r = CountClear(Layer(4), null, null);
            Check.Equal(0, r.changed, "範囲の外にしかマスクが無い");
            r = CountClear(null, null, null);
            Check.Equal(0, r.changed, "層が無い");
        }

        // 大きい範囲(語の区間ごとに並列に当てる)でも、画素ごとに素直に当てた結果と同じになる。
        // 画素数は 64 の倍数にしない(最後の語の途中で終わる)。
        private static unsafe MaskRegionEditResult ApplyN(MaskRegionOp op, bool[] region, int n, ulong[] ex, ulong[] inc,
                                                          ulong[] common, out MaskRegionEditResult counted) {
            counted = default;
            fixed (bool* rp = region)
            fixed (ulong* e = ex, ic = inc, c = common) {
                if (op == MaskRegionOp.ClearHere) {
                    counted = MaskRegionEdit.CountClear(rp, n, e, ic, c);
                }
                return MaskRegionEdit.Apply(op, rp, n, e, ic, c);
            }
        }

        public static void MaskEdit_LargeRegion_MatchesPerPixelReference() {
            const int n = (1 << 19) + 37;
            var rng = new Random(20261111);
            bool[] RandomBools(int percent) {
                var b = new bool[n];
                for (int i = 0; i < n; i++) {
                    b[i] = rng.Next(100) < percent;
                }
                return b;
            }
            ulong[] Pack(bool[] b) {
                var w = new ulong[(n + 63) >> 6];
                for (int i = 0; i < n; i++) {
                    if (b[i]) {
                        w[i >> 6] |= 1UL << (i & 63);
                    }
                }
                return w;
            }
            var region = RandomBools(40);
            var ex0 = RandomBools(30);
            var inc0 = RandomBools(20);
            var com0 = RandomBools(10);
            foreach (MaskRegionOp op in Enum.GetValues(typeof(MaskRegionOp))) {
                // 期待値: 画素ごとに規則どおり当てる。
                var ex = (bool[])ex0.Clone();
                var inc = (bool[])inc0.Clone();
                int changed = 0, overlap = 0;
                for (int i = 0; i < n; i++) {
                    bool inR = region[i];
                    switch (op) {
                        case MaskRegionOp.PaintHere:
                            if (inR) {
                                if (!inc[i]) { inc[i] = true; changed++; }
                                if (ex[i]) { ex[i] = false; changed++; }
                                if (com0[i]) {
                                    overlap++;
                                }
                            }
                            break;
                        case MaskRegionOp.DontPaintHere:
                            if (inR) {
                                if (!ex[i]) { ex[i] = true; changed++; }
                                if (inc[i]) { inc[i] = false; changed++; }
                            }
                            break;
                        case MaskRegionOp.OnlyThisPart:
                            if (inR) {
                                if (ex[i]) { ex[i] = false; changed++; }
                                if (com0[i]) {
                                    overlap++;
                                }
                            } else {
                                if (!ex[i]) { ex[i] = true; changed++; }
                                if (inc[i]) { inc[i] = false; changed++; }
                            }
                            break;
                        case MaskRegionOp.ClearHere:
                            if (inR) {
                                if (ex[i]) { ex[i] = false; changed++; }
                                if (inc[i]) { inc[i] = false; changed++; }
                                if (com0[i]) {
                                    overlap++;
                                }
                            }
                            break;
                    }
                }
                var exBits = Pack(ex0);
                var incBits = Pack(inc0);
                var comBits = Pack(com0);
                var got = ApplyN(op, region, n, exBits, incBits, comBits, out var counted);
                Check.True(exBits.SequenceEqual(Pack(ex)), op + ": 除外が画素ごとの規則と同じ");
                Check.True(incBits.SequenceEqual(Pack(inc)), op + ": 含めるが画素ごとの規則と同じ");
                Check.True(comBits.SequenceEqual(Pack(com0)), op + ": 共通の除外は触らない");
                Check.Equal(changed, got.changed, op + ": changed");
                Check.Equal(overlap, got.commonOverlap, op + ": commonOverlap");
                if (op == MaskRegionOp.ClearHere) {
                    Check.Equal(changed, counted.changed, "CountClear の changed");
                    Check.Equal(overlap, counted.commonOverlap, "CountClear の commonOverlap");
                }
            }
        }

        public static void MaskEdit_PickClearTarget_PrefersPaintingThenActiveThenOrder() {
            Check.Equal(1, MaskRegionEdit.PickClearTarget(new[] { true, true, true }, 1, 2), "塗っているゾーンにマスクがあればそれ");
            Check.Equal(2, MaskRegionEdit.PickClearTarget(new[] { true, false, true }, 1, 2), "無ければいま直しているゾーン");
            Check.Equal(0, MaskRegionEdit.PickClearTarget(new[] { true, false, false }, 1, 2), "それも無ければ並びの順");
            Check.Equal(-1, MaskRegionEdit.PickClearTarget(new[] { false, false }, 1, 0), "どこにも無ければ -1");
            Check.Equal(1, MaskRegionEdit.PickClearTarget(new[] { false, true }, -1, -1), "塗っているゾーンが無い所");
            Check.Equal(-1, MaskRegionEdit.PickClearTarget(null, 0, 0), "null");
        }

        private static unsafe bool AnyBitNear(ulong[] bits, int w, int h, int cx, int cy, int radius) {
            fixed (ulong* b = bits) {
                return MaskRegionEdit.AnyBitNear(b, w, h, cx, cy, radius);
            }
        }

        public static void MaskEdit_AnyBitNear_LooksInsideTheSquareOnly() {
            const int w = 8, h = 8;
            var bits = PackBits(w * h, 3 * w + 3);   // (3, 3) だけ立っている
            Check.Equal(true, AnyBitNear(bits, w, h, 3, 3, 0), "真上");
            Check.Equal(true, AnyBitNear(bits, w, h, 1, 1, 2), "半径の角");
            Check.Equal(false, AnyBitNear(bits, w, h, 0, 0, 2), "半径の外");
            Check.Equal(false, AnyBitNear(bits, w, h, 7, 7, 2), "画像の端をまたいでも外へ読まない");
            Check.Equal(false, AnyBitNear(null, w, h, 3, 3, 2), "層が無い");
        }

        // ─── ここのマスクを消す: つながったかたまり(AI を使わない) ───

        // 文字の絵からマスクを作る(1 行目が画像の上。'#' が立っている画素)。行 0 = 画像の下端にそろえて返す。
        private static ulong[] Art(out int w, out int h, params string[] rows) {
            h = rows.Length;
            w = rows[0].Length;
            var b = new ulong[(w * h + 63) >> 6];
            for (int y = 0; y < h; y++) {
                string row = rows[h - 1 - y];
                for (int x = 0; x < w; x++) {
                    if (row[x] == '#') {
                        int i = y * w + x;
                        b[i >> 6] |= 1UL << (i & 63);
                    }
                }
            }
            return b;
        }

        private static string[] ArtOf(ulong[] b, int w, int h) {
            var rows = new string[h];
            for (int y = 0; y < h; y++) {
                var c = new char[w];
                for (int x = 0; x < w; x++) {
                    c[x] = Bit(b, y * w + x) ? '#' : '.';
                }
                rows[h - 1 - y] = new string(c);
            }
            return rows;
        }

        private static void CheckArt(ulong[] b, int w, int h, string what, params string[] expected)
            => Check.Equal(string.Join("/", expected), string.Join("/", ArtOf(b, w, h)), what);

        // (x, yFromTop) の場所のかたまりを消す(yFromTop は絵の上からの行)。
        private static unsafe MaskRegionEditResult ErasePiece(ulong[] bits, int w, int h, int x, int yFromTop, int radius,
                                                              ulong[] common = null) {
            var r = new MaskRegionEditResult();
            int cy = h - 1 - yFromTop;
            fixed (ulong* b = bits, c = common) {
                MaskRegionEdit.NearestBit(b, w, h, x, cy, radius, out int d);
                MaskRegionEdit.ErasePieceAt(b, w, h, x, cy, d, c, new List<int>(), ref r);
            }
            return r;
        }

        public static void MaskPiece_ErasesTheWholeConnectedPiece_AndNothingElse() {
            var bits = Art(out int w, out int h,
                "##....##",
                "#.#...##",
                "...#....",
                "....#.#.",
                "......#.");
            var r = ErasePiece(bits, w, h, 0, 0, 0);
            CheckArt(bits, w, h, "斜めにつながる所まで消え、離れたかたまりは残る",
                "......##",
                "......##",
                "........",
                "......#.",
                "......#.");
            Check.Equal(6, r.changed, "消した画素数");
        }

        public static void MaskPiece_FollowsBendsBackAndForth() {
            // 行をまたいで戻る形(渦)でも取りこぼさない。
            var bits = Art(out int w, out int h,
                "#######",
                "......#",
                "#####.#",
                "#...#.#",
                "#.###.#",
                "#.....#",
                "#######");
            int total = CountBits(bits, w * h);
            var r = ErasePiece(bits, w, h, 2, 4, 0);
            Check.Equal(0, CountBits(bits, w * h), "全部つながっているので全部消える");
            Check.Equal(total, r.changed, "消した画素数");
        }

        public static void MaskPiece_NothingUnderTheClick_ErasesNothing() {
            var bits = Art(out int w, out int h,
                "#....",
                ".....",
                "....#");
            var r = ErasePiece(bits, w, h, 2, 1, 1);
            Check.Equal(2, CountBits(bits, w * h), "半径 1 の中に無ければ消さない");
            Check.Equal(0, r.changed, "changed");
        }

        public static void MaskPiece_NearestPieceWins_WhenTwoAreInReach() {
            var bits = Art(out int w, out int h,
                "#.....#",
                "#.....#");
            // x = 2 から左は距離 2、右は距離 4。
            var r = ErasePiece(bits, w, h, 2, 0, 4);
            CheckArt(bits, w, h, "近いかたまりだけ消える", "......#", "......#");
            Check.Equal(2, r.changed, "changed");
        }

        public static void MaskPiece_CountsCommonOverlap() {
            var bits = Art(out int w, out int h, "###..#");
            var common = Art(out _, out _, ".##..#");
            var r = ErasePiece(bits, w, h, 0, 0, 0, common);
            Check.Equal(3, r.changed, "changed");
            Check.Equal(2, r.commonOverlap, "消したかたまりに重なる共通の除外だけ数える");
            CheckArt(common, w, h, "共通の除外は消さない", ".##..#");
        }

        public static void MaskPiece_MatchesFloodFillReference() {
            // 乱数のマスクで、素朴な塗りつぶしと画素単位で一致する(語の境目・画像の端をまたぐ)。
            const int w = 131, h = 67;
            var rng = new Random(20261112);
            int compared = 0;
            for (int trial = 0; trial < 60; trial++) {
                var bits = new ulong[(w * h + 63) >> 6];
                double density = 0.35 + 0.3 * rng.NextDouble();
                for (int i = 0; i < w * h; i++) {
                    if (rng.NextDouble() < density) {
                        bits[i >> 6] |= 1UL << (i & 63);
                    }
                }
                int cx = rng.Next(w), cy = rng.Next(h);
                if (!Bit(bits, cy * w + cx)) {
                    continue;
                }
                compared++;
                var expected = (ulong[])bits.Clone();
                int count = 0;
                var queue = new Queue<int>();
                queue.Enqueue(cy * w + cx);
                expected[(cy * w + cx) >> 6] &= ~(1UL << ((cy * w + cx) & 63));
                while (queue.Count > 0) {
                    int i = queue.Dequeue();
                    count++;
                    int py = i / w, px = i % w;
                    for (int ny = Math.Max(0, py - 1); ny <= Math.Min(h - 1, py + 1); ny++) {
                        for (int nx = Math.Max(0, px - 1); nx <= Math.Min(w - 1, px + 1); nx++) {
                            int j = ny * w + nx;
                            if (Bit(expected, j)) {
                                expected[j >> 6] &= ~(1UL << (j & 63));
                                queue.Enqueue(j);
                            }
                        }
                    }
                }
                var r = ErasePiece(bits, w, h, cx, h - 1 - cy, 0);
                Check.Equal(count, r.changed, $"trial {trial}: 画素数");
                Check.True(bits.SequenceEqual(expected), $"trial {trial}: 残りが素朴な塗りつぶしと同じ");
            }
            Check.True(compared >= 10, $"比べた回数が少ない({compared})");
        }

        private static unsafe int Nearest(ulong[] bits, int w, int h, int cx, int cy, int radius) {
            fixed (ulong* b = bits) {
                MaskRegionEdit.NearestBit(b, w, h, cx, cy, radius, out int distance);
                return distance;
            }
        }

        public static void MaskPiece_NearestBitDistance() {
            const int w = 9, h = 9;
            var bits = PackBits(w * h, 4 * w + 7);   // (7, 4)
            Check.Equal(0, Nearest(bits, w, h, 7, 4, 3), "真上");
            Check.Equal(3, Nearest(bits, w, h, 4, 4, 3), "横に 3");
            Check.Equal(3, Nearest(bits, w, h, 4, 2, 3), "横 3・縦 2 は 3(大きいほう)");
            Check.Equal(-1, Nearest(bits, w, h, 3, 4, 3), "半径の外");
            Check.Equal(1, Nearest(bits, w, h, 8, 5, 5), "画像の端をまたいでも外へ読まない");
            Check.Equal(-1, Nearest(null, w, h, 4, 4, 3), "層が無い");
        }

        // 中心が画像の外にあっても、隣の行の画素を「輪の左右の端」として拾わない(以前は端の検査が片側だけで、
        // x1 < 0 や x0 >= w のとき y * w + x が前後の行やバッファの外を指していた)。
        public static void MaskPiece_NearestBitCenterOutsideTheImage() {
            const int w = 4, h = 4;
            var bits = PackBits(w * h, 1 * w + 2);   // (2, 1)
            Check.Equal(-1, Nearest(bits, w, h, -3, 2, 1), "左の外: 輪の右端 x = -2 は画像の外(前の行の (2, 1) ではない)");
            Check.Equal(-1, Nearest(bits, w, h, 7, 0, 1), "右の外: 輪の左端 x = 6 は画像の外(次の行の (2, 1) ではない)");
            Check.Equal(5, Nearest(bits, w, h, -3, 1, 5), "左の外から届く距離は、縦横の大きいほうで 5");
            Check.Equal(-1, Nearest(bits, w, h, -3, -3, 2), "角の外で半径が届かない");
        }

        public static void MaskPiece_NearestBitReturnsThePixel() {
            unsafe {
                const int w = 9, h = 9;
                var bits = PackBits(w * h, 4 * w + 7, 6 * w + 4);   // (7, 4) と (4, 6)
                fixed (ulong* b = bits) {
                    Check.Equal(6 * w + 4, MaskRegionEdit.NearestBit(b, w, h, 4, 4, 4, out int d), "近いほう(距離 2)の画素");
                    Check.Equal(2, d, "距離");
                    Check.Equal(4 * w + 7, MaskRegionEdit.NearestBit(b, w, h, 7, 4, 4, out d), "真上");
                    Check.Equal(0, d, "距離 0");
                    Check.Equal(-1, MaskRegionEdit.NearestBit(b, w, h, 0, 0, 2, out d), "半径の中に無い");
                    Check.Equal(-1, d, "距離も -1");
                }
            }
        }

        // ─── ここのマスクを消す: 塗った操作の画素(patch)をそっくり消す ───

        public static void MaskPatch_ErasesExactlyThePaintedPixelsThatAreStillSet() {
            unsafe {
                const int n = 200;   // 語の境目をまたぐ
                var bits = PackBits(n, 1, 2, 63, 64, 65, 130, 199);
                var patch = PackBits(n, 2, 63, 64, 131, 199);      // 131 はもう立っていない
                var common = PackBits(n, 64, 65);
                var r = new MaskRegionEditResult();
                fixed (ulong* b = bits, p = patch, c = common) {
                    MaskRegionEdit.ErasePatch(b, p, n, c, ref r);
                }
                Check.Equal(4, r.changed, "立っていた 4 画素だけ数える");
                Check.Equal(1, r.commonOverlap, "消した画素に重なる共通の除外");
                Check.True(bits.SequenceEqual(PackBits(n, 1, 65, 130)), "patch の外は残る");
                Check.True(common.SequenceEqual(PackBits(n, 64, 65)), "共通の除外は消さない");
            }
        }

        public static void MaskPatch_NullsAreIgnored() {
            unsafe {
                var bits = PackBits(70, 3);
                var r = new MaskRegionEditResult();
                fixed (ulong* b = bits) {
                    MaskRegionEdit.ErasePatch(b, null, 70, null, ref r);
                    MaskRegionEdit.ErasePatch(null, b, 70, null, ref r);
                }
                Check.Equal(0, r.changed, "何もしない");
                Check.True(Bit(bits, 3), "残る");
            }
        }

        public static void MaskPiece_ProbeRadiusFollowsTheZoom() {
            Check.Equal(MaskRegionEdit.ClearProbeRadius, MaskRegionEdit.ClearProbeRadiusFor(0.25f), "拡大表示では下限");
            Check.Equal(3, MaskRegionEdit.ClearProbeRadiusFor(1f), "等倍は画面の 3 画素");
            Check.Equal(21, MaskRegionEdit.ClearProbeRadiusFor(6.83f), "4K を 600 画素で見ているとき");
            Check.Equal(64, MaskRegionEdit.ClearProbeRadiusFor(100f), "上限");
            Check.Equal(MaskRegionEdit.ClearProbeRadius, MaskRegionEdit.ClearProbeRadiusFor(0f), "倍率が分からない");
            Check.Equal(MaskRegionEdit.ClearProbeRadius, MaskRegionEdit.ClearProbeRadiusFor(float.NaN), "NaN");
        }

        // ─── 範囲で消すときの、縁の切れ端 ───

        // 範囲(region)で layer を消す。切れ端の掃除 → 範囲の中、の順(MaskWorkspace.ClearRegion と同じ)。消した画素数を返す。
        private static unsafe int ClearWithCrumbs(ulong[] layer, ulong[] regionBits, int w, int h, int reach) {
            var region = new bool[w * h];
            for (int i = 0; i < w * h; i++) {
                region[i] = Bit(regionBits, i);
            }
            fixed (bool* g = region)
            fixed (ulong* b = layer) {
                int crumbs = 0;
                if (MaskRegionEdit.RegionBounds(g, w, h, out int x0, out int y0, out int x1, out int y1)) {
                    MaskRegionEdit.CrumbWindow(w, h, x0, y0, x1, y1, reach, out int wx0, out int wy0, out int wx1, out int wy1);
                    // 印の置き場は窓の大きさだけ。前の中身に頼らないこと(初期化しないで渡す)を、ごみを入れて確かめる。
                    var near = new byte[(wx1 - wx0) * (wy1 - wy0)];
                    for (int i = 0; i < near.Length; i++) {
                        near[i] = 0xEE;
                    }
                    fixed (byte* n = near) {
                        MaskRegionEdit.MarkNear(g, w, reach, n, wx0, wy0, wx1, wy1);
                        crumbs = MaskRegionEdit.EraseCrumbs(g, b, w, h, n, wx0, wy0, wx1, wy1, 0, new List<int>());
                    }
                }
                return crumbs + MaskRegionEdit.Apply(MaskRegionOp.ClearHere, g, w * h, b, null, null).changed;
            }
        }

        public static void MaskCrumbs_EdgeLeftoversGoWithTheRegion() {
            // 塗ったときの範囲(layer)と、消すときの範囲(region)が 1〜2 画素ずれている。
            var layer = Art(out int w, out int h,
                "............",
                ".########...",
                ".########...",
                ".########...",
                ".########...",
                "............",
                "............");
            var region = Art(out _, out _,
                "............",
                "............",
                "...#######..",
                "...#######..",
                "...#######..",
                "...#######..",
                "............");
            int n = ClearWithCrumbs(layer, region, w, h, 2);
            Check.Equal(0, CountBits(layer, w * h), "縁に残る切れ端も消える");
            Check.Equal(32, n, "消した画素数(マスクの全部)");
        }

        public static void MaskCrumbs_KeepsTheNeighbourPartsMask() {
            // 左の広いマスク(隣の部分)は、範囲に接していても遠くまで続くので残る。上の出っ張りは切れ端。
            var layer = Art(out int w, out int h,
                "..........##..",
                "#######.###...",
                "#######.###...",
                "#######.###...",
                "##########....");
            var region = Art(out _, out _,
                "..............",
                "........###...",
                "........###...",
                "........###...",
                "........##....");
            ClearWithCrumbs(layer, region, w, h, 2);
            CheckArt(layer, w, h, "隣の部分のマスクは残り、切れ端だけ消える",
                "..............",
                "#######.......",
                "#######.......",
                "#######.......",
                "########......");
        }

        public static void MaskCrumbs_KeepsNearbyMasksThatDoNotTouchWhatIsCleared() {
            // 範囲のすぐそばにあっても、消す画素に接していない小さなマスク(別に塗った点)は残す。
            var layer = Art(out int w, out int h,
                "#........",
                "..###....",
                "..###...#",
                ".........");
            var region = Art(out _, out _,
                ".........",
                "..###....",
                "..###....",
                ".........");
            ClearWithCrumbs(layer, region, w, h, 3);
            CheckArt(layer, w, h, "接していない点は残る",
                "#........",
                ".........",
                "........#",
                ".........");
        }

        public static void MaskCrumbs_KeepsMasksTouchingARegionThatClearsNothingThere() {
            // 範囲に接していても、その範囲がマスクを 1 画素も消さないなら切れ端ではない。
            var layer = Art(out int w, out int h,
                "##.....",
                ".......",
                ".......");
            var region = Art(out _, out _,
                ".......",
                ".###...",
                ".###...");
            int n = ClearWithCrumbs(layer, region, w, h, 2);
            Check.Equal(2, CountBits(layer, w * h), "残る");
            Check.Equal(0, n, "何も消していない");
        }

        public static void MaskCrumbs_ReachFollowsTheImageSize() {
            Check.Equal(16, MaskRegionEdit.CrumbReach(4096, 4096), "4K");
            Check.Equal(8, MaskRegionEdit.CrumbReach(2048, 1024), "長辺で決める");
            Check.Equal(32, MaskRegionEdit.CrumbReach(8192, 8192), "8K");
            Check.Equal(5, MaskRegionEdit.CrumbReach(1025, 512), "端数は切り上げ");
            Check.Equal(1, MaskRegionEdit.CrumbReach(64, 64), "小さい画像でも 1 画素");
        }

        private static unsafe bool Bounds(bool[] region, int w, int h, out int x0, out int y0, out int x1, out int y1) {
            fixed (bool* g = region) {
                return MaskRegionEdit.RegionBounds(g, w, h, out x0, out y0, out x1, out y1);
            }
        }

        public static void MaskCrumbs_RegionBounds() {
            const int w = 21, h = 5;   // 8 画素ずつ読む所と端数の両方を通る幅
            var region = new bool[w * h];
            Check.Equal(false, Bounds(region, w, h, out _, out _, out _, out _), "空");
            region[1 * w + 3] = true;
            region[3 * w + 19] = true;
            region[2 * w + 9] = true;
            Check.Equal(true, Bounds(region, w, h, out int x0, out int y0, out int x1, out int y1), "ある");
            Check.Equal("3,1,20,4", $"{x0},{y0},{x1},{y1}", "外接矩形 [x0, x1) × [y0, y1)");
        }

        // 切れ端の掃除の素朴な版(並列にし、空の語を飛ばすようにする前の、1 本で 1 画素ずつ見る形)。製品の版と、外接矩形・印・
        // 消したビット・戻り値が完全に一致することを確かめる。印の値は MaskRegionEdit の NearNo / NearRow / NearColumn / NearSeen。
        private static unsafe bool NaiveRegionBounds(bool* region, int w, int h, out int x0, out int y0, out int x1, out int y1) {
            int bx0 = int.MaxValue, bx1 = -1, by0 = int.MaxValue, by1 = -1;
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    if (!region[y * w + x]) {
                        continue;
                    }
                    bx0 = Math.Min(bx0, x);
                    bx1 = Math.Max(bx1, x);
                    by0 = Math.Min(by0, y);
                    by1 = y;
                }
            }
            x0 = bx0; y0 = by0; x1 = bx1 + 1; y1 = by1 + 1;
            return bx1 >= 0;
        }

        private static unsafe void NaiveMarkNear(bool* region, int w, int reach, byte* near, int wx0, int wy0, int wx1, int wy1) {
            int ww = wx1 - wx0, wh = wy1 - wy0;
            for (int y = wy0; y < wy1; y++) {
                byte* n = near + (y - wy0) * ww;
                bool* g = region + y * w + wx0;
                int left = 0;
                for (int x = 0; x < ww; x++) {
                    left = g[x] ? reach + 1 : left - 1;
                    n[x] = (byte)(left > 0 ? 1 : 0);
                }
                left = 0;
                for (int x = ww - 1; x >= 0; x--) {
                    left = g[x] ? reach + 1 : left - 1;
                    if (left > 0) {
                        n[x] = 1;
                    }
                }
            }
            for (int x = 0; x < ww; x++) {
                int left = 0;
                for (int y = 0; y < wh; y++) {
                    byte* n = near + y * ww + x;
                    left = *n == 1 ? reach + 1 : left - 1;
                    if (left > 0 && *n == 0) {
                        *n = 2;
                    }
                }
                left = 0;
                for (int y = wh - 1; y >= 0; y--) {
                    byte* n = near + y * ww + x;
                    left = *n == 1 ? reach + 1 : left - 1;
                    if (left > 0 && *n == 0) {
                        *n = 2;
                    }
                }
            }
        }

        private static unsafe int NaiveEraseCrumbs(bool* region, ulong* bits, int w, int h, byte* near,
                                                   int wx0, int wy0, int wx1, int wy1, int layer) {
            byte seen = (byte)(3 + layer);
            int ww = wx1 - wx0;
            int erased = 0;
            var work = new List<int>();
            bool On(int i) => (bits[i >> 6] & (1UL << (i & 63))) != 0UL;
            for (int y = wy0; y < wy1; y++) {
                for (int x = wx0; x < wx1; x++) {
                    int start = y * w + x;
                    byte* nearStart = near + (y - wy0) * ww + (x - wx0);
                    if (*nearStart == 0 || *nearStart == seen || region[start] || !On(start)) {
                        continue;
                    }
                    work.Clear();
                    work.Add(start);
                    *nearStart = seen;
                    bool escaped = false, touchesCleared = false;
                    for (int head = 0; head < work.Count; head++) {
                        int i = work[head];
                        int py = i / w, px = i - py * w;
                        for (int ny = Math.Max(0, py - 1); ny <= Math.Min(h - 1, py + 1); ny++) {
                            for (int nx = Math.Max(0, px - 1); nx <= Math.Min(w - 1, px + 1); nx++) {
                                int j = ny * w + nx;
                                if (j == i || !On(j)) {
                                    continue;
                                }
                                if (region[j]) {
                                    touchesCleared = true;
                                    continue;
                                }
                                if (nx < wx0 || nx >= wx1 || ny < wy0 || ny >= wy1) {
                                    escaped = true;
                                    continue;
                                }
                                byte* nearJ = near + (ny - wy0) * ww + (nx - wx0);
                                if (*nearJ == 0) {
                                    escaped = true;
                                } else if (*nearJ != seen) {
                                    *nearJ = seen;
                                    work.Add(j);
                                }
                            }
                        }
                    }
                    if (escaped || !touchesCleared) {
                        continue;
                    }
                    foreach (int i in work) {
                        bits[i >> 6] &= ~(1UL << (i & 63));
                    }
                    erased += work.Count;
                }
            }
            return erased;
        }

        // 長方形をいくつか重ねた形(切れ端・隣の部分・離れた点ができるように、大小を混ぜる)と、まばらな点。
        private static void Blobs(Random rng, bool[] g, int w, int h, int count, int maxSide, double dots) {
            for (int c = 0; c < count; c++) {
                int bw = 1 + rng.Next(maxSide), bh = 1 + rng.Next(maxSide);
                int bx = rng.Next(-bw / 2, w), by = rng.Next(-bh / 2, h);
                for (int y = Math.Max(0, by); y < Math.Min(h, by + bh); y++) {
                    for (int x = Math.Max(0, bx); x < Math.Min(w, bx + bw); x++) {
                        g[y * w + x] = true;
                    }
                }
            }
            for (int i = 0; i < g.Length; i++) {
                if (rng.NextDouble() < dots) {
                    g[i] = true;
                }
            }
        }

        private static ulong[] PackBools(bool[] g) {
            var b = new ulong[(g.Length + 63) / 64];
            for (int i = 0; i < g.Length; i++) {
                if (g[i]) {
                    b[i >> 6] |= 1UL << (i & 63);
                }
            }
            return b;
        }

        // 製品の版と素朴な版で、範囲で消す前の切れ端の掃除(2 つの層。MaskWorkspace.EraseCrumbs と同じ順)を比べる。
        private static unsafe void CheckCrumbsSameAsNaive(bool[] region, bool[] l0, bool[] l1, int w, int h, int reach, string what) {
            ulong[] a0 = PackBools(l0), a1 = PackBools(l1);
            ulong[] b0 = PackBools(l0), b1 = PackBools(l1);
            fixed (bool* g = region) {
                bool got = MaskRegionEdit.RegionBounds(g, w, h, out int x0, out int y0, out int x1, out int y1);
                bool want = NaiveRegionBounds(g, w, h, out int nx0, out int ny0, out int nx1, out int ny1);
                Check.Equal(want, got, what + ": 範囲があるか");
                Check.Equal($"{nx0},{ny0},{nx1},{ny1}", $"{x0},{y0},{x1},{y1}", what + ": 外接矩形");
                if (!got) {
                    return;
                }
                MaskRegionEdit.CrumbWindow(w, h, x0, y0, x1, y1, reach, out int wx0, out int wy0, out int wx1, out int wy1);
                int len = (wx1 - wx0) * (wy1 - wy0);
                var nearA = new byte[len];
                var nearB = new byte[len];
                for (int i = 0; i < len; i++) {
                    nearA[i] = 0xEE;   // 前の中身に頼らない(全部を書く)ことも確かめる
                }
                fixed (byte* na = nearA, nb = nearB)
                fixed (ulong* pa0 = a0, pa1 = a1, pb0 = b0, pb1 = b1) {
                    MaskRegionEdit.MarkNear(g, w, reach, na, wx0, wy0, wx1, wy1);
                    NaiveMarkNear(g, w, reach, nb, wx0, wy0, wx1, wy1);
                    Check.True(nearA.SequenceEqual(nearB), what + ": 範囲の近くの印");
                    var work = new List<int>();
                    int e0 = MaskRegionEdit.EraseCrumbs(g, pa0, w, h, na, wx0, wy0, wx1, wy1, 0, work);
                    int e1 = MaskRegionEdit.EraseCrumbs(g, pa1, w, h, na, wx0, wy0, wx1, wy1, 1, work);
                    int n0 = NaiveEraseCrumbs(g, pb0, w, h, nb, wx0, wy0, wx1, wy1, 0);
                    int n1 = NaiveEraseCrumbs(g, pb1, w, h, nb, wx0, wy0, wx1, wy1, 1);
                    Check.Equal(n0, e0, what + ": 1 つ目の層で消した数");
                    Check.Equal(n1, e1, what + ": 2 つ目の層で消した数");
                }
                Check.True(a0.SequenceEqual(b0), what + ": 1 つ目の層のビット");
                Check.True(a1.SequenceEqual(b1), what + ": 2 つ目の層のビット");
                Check.True(nearA.SequenceEqual(nearB), what + ": たどった後の印");
            }
        }

        public static void MaskCrumbs_SameAsNaive_RandomRegionsAndSizes() {
            var rng = new Random(20261114);
            // 小さい(1 本で回る)・64 の倍数でない幅・並列で回る大きさ(ParallelMinPixels = 2^18 画素以上。縦の帯が何本にもなる幅)。
            var sizes = new[] { (37, 23), (64, 64), (130, 70), (700, 450), (1030, 300) };
            int checkedCases = 0;
            foreach (var (w, h) in sizes) {
                int n = w * h;
                int side = Math.Max(4, Math.Min(w, h) / 3);
                foreach (int reach in new[] { MaskRegionEdit.CrumbReach(w, h), 3 }) {
                    for (int trial = 0; trial < 3; trial++) {
                        var region = new bool[n];
                        var l0 = new bool[n];
                        var l1 = new bool[n];
                        Blobs(rng, region, w, h, 2 + rng.Next(3), side, 0.0);
                        Blobs(rng, l0, w, h, 4 + rng.Next(6), side, 0.002);
                        Blobs(rng, l1, w, h, 2 + rng.Next(4), side / 2 + 1, 0.001);
                        CheckCrumbsSameAsNaive(region, l0, l1, w, h, reach, $"{w}x{h} reach={reach} #{trial}");
                        checkedCases++;
                    }
                }
                // 範囲が空・全面・画像の端に掛かる(右上の隅の 1 画素)。
                var layer = new bool[n];
                Blobs(rng, layer, w, h, 5, side, 0.002);
                CheckCrumbsSameAsNaive(new bool[n], layer, layer, w, h, 2, $"{w}x{h} 空");
                var full = new bool[n];
                for (int i = 0; i < n; i++) {
                    full[i] = true;
                }
                CheckCrumbsSameAsNaive(full, layer, new bool[n], w, h, 2, $"{w}x{h} 全面");
                var corner = new bool[n];
                corner[n - 1] = true;
                CheckCrumbsSameAsNaive(corner, layer, layer, w, h, 4, $"{w}x{h} 隅");
                checkedCases += 3;
            }
            Check.Equal(sizes.Length * 9, checkedCases, "調べた組の数");
        }

        public static void MaskEdit_ClearHere_AllowsMissingLayers() {
            var common = Layer(0, 4);
            var r = Apply(MaskRegionOp.ClearHere, common, null, null);
            Check.Equal("000010", Bits(common), "共通宛: 範囲の中だけ消える");
            Check.Equal(1, r.changed, "changed");
            var inc = Layer(1);
            Apply(MaskRegionOp.ClearHere, null, inc, null);
            Check.Equal("000000", Bits(inc), "含めるだけの層");
        }

        public static void MaskEdit_LaterInstructionWins() {
            // 塗る → 塗らない: 除外だけが残る(含めるが残っていても除外が勝つが、見た目と食い違わないよう消す)。
            var ex = Layer();
            var inc = Layer();
            Apply(MaskRegionOp.PaintHere, ex, inc, null);
            Apply(MaskRegionOp.DontPaintHere, ex, inc, null);
            Check.Equal("111000", Bits(ex), "paint→dont: excluded");
            Check.Equal("000000", Bits(inc), "paint→dont: not included");
            // 塗らない → 塗る: 含めるだけが残る(除外が残ると合成で含めるが無効になる)。
            Apply(MaskRegionOp.PaintHere, ex, inc, null);
            Check.Equal("000000", Bits(ex), "dont→paint: not excluded");
            Check.Equal("111000", Bits(inc), "dont→paint: included");
        }

        // 右クリックの宛先: クリックした所(ここでは 4 画素)をいま塗っているゾーン。
        private static float[] Strength(params float[] s) => s;

        public static void PaintingZone_LowerZoneWhenTopDoesNotPaint() {
            // 上のゾーンは塗っていない所を、下のゾーンが塗っている(上を宛先にしても何も変わらない場面)。
            var s = new[] { Strength(0f, 0f, 0f, 0f), Strength(1f, 1f, 1f, 1f) };
            Check.Equal(1, MaskRegionEdit.PaintingZoneAt(s, 4), "下のゾーン");
        }

        public static void PaintingZone_TopZoneWinsWhereBothPaint() {
            // 両方が選んでいる所は、合成で上のゾーンだけが効く。
            var s = new[] { Strength(1f, 1f, 1f, 1f), Strength(1f, 1f, 1f, 1f) };
            Check.Equal(0, MaskRegionEdit.PaintingZoneAt(s, 4), "上のゾーン");
        }

        public static void PaintingZone_WeakTopLeavesRoomForLower() {
            // 上が 0.3 しか取らなければ、残り 0.7 を下が塗る(見えている色は下のゾーンが大半)。
            var s = new[] { Strength(0.3f, 0.3f, 0.3f, 0.3f), Strength(1f, 1f, 1f, 1f) };
            Check.Equal(1, MaskRegionEdit.PaintingZoneAt(s, 4), "取り分の大きい下のゾーン");
        }

        public static void PaintingZone_NoneWhenMostlyUnpainted() {
            // 4 画素のうち 1 画素だけ(縁など)では、塗られている所とみなさない。
            var s = new[] { Strength(1f, 0f, 0f, 0f), Strength(0.2f, 0.2f, 0.2f, 0.2f) };
            Check.Equal(-1, MaskRegionEdit.PaintingZoneAt(s, 4), "誰も塗っていない");
        }

        public static void PaintingZone_SkipsZonesWithoutValues() {
            // 無効のゾーン・選択の値が取れないゾーン(null)は飛ばす。
            var s = new[] { null, Strength(1f, 1f, 0f, 1f) };
            Check.Equal(1, MaskRegionEdit.PaintingZoneAt(s, 4), "値のあるゾーン");
            Check.Equal(-1, MaskRegionEdit.PaintingZoneAt(new float[][] { null, null }, 4), "どれも値なし");
        }

        public static void MaskEdit_CanvasSizeFollowsSourceFile() {
            // 4K の元画像を 2048 で取り込んでも、マスクは元画像(書き出しの解像度)に合わせる。
            MaskRegionEdit.CanvasSize(4096, 4096, 2048, 2048, out int w, out int h);
            Check.Equal(4096, w, "file width"); Check.Equal(4096, h, "file height");
            // 元画像の寸法が分からない(生成テクスチャ等)なら取り込み後の寸法。
            MaskRegionEdit.CanvasSize(0, 0, 1024, 512, out w, out h);
            Check.Equal(1024, w, "import width"); Check.Equal(512, h, "import height");
            // 長辺 8192 を超える元画像は縦横比を保って縮める。
            MaskRegionEdit.CanvasSize(16384, 8192, 2048, 1024, out w, out h);
            Check.Equal(8192, w, "capped width"); Check.Equal(4096, h, "capped height");
            // 取り込み後の寸法より小さくはしない。
            MaskRegionEdit.CanvasSize(16384, 16384, 16384, 16384, out w, out h);
            Check.Equal(16384, w, "not below import");
        }

        public static void MaskEdit_StampDiskPaintsPixelsInsideCircle() {
            const int W = 11, H = 11;
            var target = PackBits(W * H);
            var opposite = PackBits(W * H, Enumerable.Range(0, W * H).ToArray());
            // 中心が画素 (5,5) の中心、半径 1.5: 中心からの距離が 1.5 以下の画素(3x3 の 9 画素)。
            Stamp(target, opposite, W, H, 5.5f, 5.5f, 1.5f, true, out int x0, out int y0, out int x1, out int y1);
            Check.Equal(9, CountBits(target, W * H), "painted pixels");
            Check.True(Bit(target, 5 * W + 5) && Bit(target, 4 * W + 4) && Bit(target, 6 * W + 6), "3x3 painted");
            Check.True(!Bit(opposite, 5 * W + 5) && Bit(opposite, 5 * W + 8), "opposite cleared under the brush only");
            Check.Equal(4, x0, "bbox x0"); Check.Equal(4, y0, "bbox y0");
            Check.Equal(7, x1, "bbox x1"); Check.Equal(7, y1, "bbox y1");
            // 消す: 塗った円の中だけ消え、反対側の層には触らない。
            Stamp(target, opposite, W, H, 5.5f, 5.5f, 0.5f, false, out _, out _, out _, out _);
            Check.True(!Bit(target, 5 * W + 5) && Bit(target, 4 * W + 4), "erase center only");
        }

        public static void MaskEdit_StampDiskTinyBrushPaintsCenterPixel() {
            const int W = 8, H = 8;
            var target = PackBits(W * H);
            // 半径 0(拡大して最小のブラシ): 中心が画素の中心から外れていても、その画素は塗る。
            Stamp(target, null, W, H, 3.9f, 2.1f, 0f, true, out int x0, out int y0, out int x1, out int y1);
            Check.Equal(1, CountBits(target, W * H), "one pixel");
            Check.True(Bit(target, 2 * W + 3), "the pixel under the center");
            Check.Equal(3, x0, "bbox x0"); Check.Equal(4, x1, "bbox x1");
            // 画像の外にかかる円は切る(落ちない)。
            Stamp(target, null, W, H, -1f, -1f, 2.2f, true, out x0, out y0, out x1, out y1);
            Check.True(Bit(target, 0) && x0 == 0 && y0 == 0, "clipped at the corner");
        }

        public static void MaskEdit_StampDiskWithCenterOutsidePaintsOnlyTheOverlap() {
            // 塗りながら画像の外へ出ると、ブラシの中心は画像の外になる(プレビューは中心を縁へ寄せない。寄せると縁に沿って
            // 帯状に塗れる)。中心が外でも、円が画像にかかる所だけを塗り、かからなければ何も塗らない。
            const int W = 8, H = 8;
            var target = PackBits(W * H);
            Stamp(target, null, W, H, -1.5f, 4.5f, 1f, true, out int x0, out int y0, out int x1, out int y1);
            Check.Equal(0, CountBits(target, W * H), "left: the circle does not reach the image");
            Check.True(x1 <= x0 && y1 <= y0, "left: empty bbox");
            Stamp(target, null, W, H, 4.5f, H + 1.5f, 1f, true, out x0, out y0, out x1, out y1);
            Check.Equal(0, CountBits(target, W * H), "top: the circle does not reach the image");
            // 左の外 0.5 画素・半径 1.2: 重なるのは (0, 4) だけ(縁の列の上下には広がらない)。
            Stamp(target, null, W, H, -0.5f, 4.5f, 1.2f, true, out x0, out y0, out x1, out y1);
            Check.Equal(1, CountBits(target, W * H), "left: one pixel");
            Check.True(Bit(target, 4 * W + 0), "left: the overlapping pixel");
            Check.Equal(0, x0, "bbox x0"); Check.Equal(1, x1, "bbox x1");
            Check.Equal(4, y0, "bbox y0"); Check.Equal(5, y1, "bbox y1");
            // 右の外も同じ。
            target = PackBits(W * H);
            Stamp(target, null, W, H, W + 0.5f, 4.5f, 1.2f, true, out _, out _, out _, out _);
            Check.Equal(1, CountBits(target, W * H), "right: one pixel");
            Check.True(Bit(target, 4 * W + W - 1), "right: the overlapping pixel");
        }

        public static void MaskEdit_BrushPaintClearsOppositeLayerInSpanOnly() {
            // 含めるを [1, 4) に塗る: 同じゾーンの除外はその区間だけ消え、区間の外(0, 4, 5)は残る。
            var inc = Layer();
            var ex = Layer(0, 1, 2, 3, 4, 5);
            Span(inc, ex, 1, 4, paint: true);
            Check.Equal("011100", Bits(inc), "painted span");
            Check.Equal("100011", Bits(ex), "opposite cleared in span only");
        }

        public static void MaskEdit_BrushEraseKeepsOppositeLayer() {
            // 消しゴムは塗っている層だけを消す(反対側の層まで消すと、消しただけで別の指定が消える)。
            var inc = Layer(0, 1, 2);
            var ex = Layer(1, 2, 3);
            Span(inc, ex, 0, 6, paint: false);
            Check.Equal("000000", Bits(inc), "erased");
            Check.Equal("011100", Bits(ex), "opposite untouched");
            // 反対側の層が無い(null)ときも塗れる。
            Span(inc, null, 2, 3, paint: true);
            Check.Equal("001000", Bits(inc), "no opposite layer");
        }

        public static void MaskEdit_NoChangeReportsZero() {
            var ex = Layer(3, 4, 5);
            var r = Apply(MaskRegionOp.OnlyThisPart, ex, null, null);
            Check.Equal(0, r.changed, "already only this part");
        }

        // ─── UpdateCheck（新しい版のお知らせ: 公開リストから知らせる版を選ぶ） ───

        private const string UpdatePackageId = "com.yukkuri-aoba.iroca";

        // VPM のリポジトリ形式。ほかのパッケージ(NDMF の写し)も同じリストに載る。
        private static string Listing(params (string version, string unity)[] versions) {
            var entries = versions.Select(v =>
                $"\"{v.version}\": {{ \"name\": \"{UpdatePackageId}\", \"version\": \"{v.version}\", \"displayName\": \"\\u3044\\u308d\\u304b\""
                + (v.unity == null ? "" : $", \"unity\": \"{v.unity}\"") + " }");
            return "{ \"name\": \"repo\", \"id\": \"com.yukkuri-aoba.repo\", \"packages\": {"
                   + " \"nadena.dev.ndmf\": { \"versions\": { \"9.0.0\": { \"name\": \"nadena.dev.ndmf\", \"version\": \"9.0.0\" } } },"
                   + $" \"{UpdatePackageId}\": {{ \"versions\": {{ {string.Join(", ", entries)} }} }} }} }}";
        }

        private static string Latest(string json, bool includePrerelease = false, string unity = "2022.3.22f1") {
            Check.True(UpdateCheck.TryFindLatest(json, UpdatePackageId, includePrerelease, unity, out string latest),
                "listing readable");
            return latest;
        }

        private static int SemVerCompare(string a, string b) {
            Check.True(UpdateCheck.SemVer.TryParse(a, out var va), a);
            Check.True(UpdateCheck.SemVer.TryParse(b, out var vb), b);
            return Math.Sign(va.CompareTo(vb));
        }

        public static void Update_SemVerComparesLikeVpm() {
            Check.Equal(1, SemVerCompare("0.2.1", "0.2.0"), "patch");
            Check.Equal(1, SemVerCompare("0.10.0", "0.9.9"), "numeric, not text");
            Check.Equal(1, SemVerCompare("1.0.0", "1.0.0-beta.2"), "prerelease comes before release");
            Check.Equal(1, SemVerCompare("1.0.0-beta.10", "1.0.0-beta.2"), "numeric prerelease ids");
            Check.Equal(1, SemVerCompare("1.0.0-alpha.1", "1.0.0-alpha"), "more ids is later");
            Check.Equal(1, SemVerCompare("1.0.0-alpha", "1.0.0-1"), "numeric ids come before text");
            Check.Equal(0, SemVerCompare("1.2.3+build.5", "1.2.3"), "build metadata ignored");
        }

        public static void Update_SemVerRejectsMalformed() {
            foreach (string s in new[] { "", null, "0.2", "v0.2.0", "0.2.0.1", "1.2.3-", "1.2.3-beta..1", "1.x.3", "1.2.3 " }) {
                Check.True(!UpdateCheck.SemVer.TryParse(s, out _), $"<{s}> rejected");
            }
        }

        public static void Update_PicksNewestInstallable() {
            string json = Listing(("0.2.0", "2022.3"), ("0.2.1", "2022.3"), ("0.3.0-beta.1", "2022.3"), ("0.4.0", "6000.0"));
            Check.Equal("0.2.1", Latest(json), "skips prerelease and versions needing Unity 6");
            Check.Equal("0.3.0-beta.1", Latest(json, includePrerelease: true), "prerelease channel");
            Check.Equal("0.4.0", Latest(json, unity: "6000.0.58f2"), "Unity 6");
            Check.Equal("0.2.1", Latest(Listing(("0.2.1", null), ("0.2.0", null))), "no unity field");
        }

        public static void Update_NoEntryIsNotAnError() {
            Check.Equal(null, Latest("{ \"packages\": {} }"), "package not listed");
            Check.Equal(null, Latest(Listing(("0.3.0-beta.1", "2022.3"))), "only prereleases");
        }

        public static void Update_RejectsUnexpectedShapes() {
            foreach (string json in new[] {
                         "", null, "<html>404</html>", "{ \"name\": \"repo\" }", "{ \"packages\": {} } trailing",
                         "{ \"packages\": { \"" + UpdatePackageId + "\": { \"versions\": [] } } }",
                     }) {
                Check.True(!UpdateCheck.TryFindLatest(json, UpdatePackageId, false, "2022.3.22f1", out _), $"<{json}> rejected");
            }
        }

        public static void Update_ReadsThePublishedListing() {
            // リポジトリの docs/index.json(Pages に載るリストの元)をそのまま読めるか。
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docs", "index.json"))) {
                dir = dir.Parent;
            }
            Check.True(dir != null, "docs/index.json not found above the test binary");
            string latest = Latest(File.ReadAllText(Path.Combine(dir.FullName, "docs", "index.json")));
            Check.True(latest != null, "docs/index.json lists an installable version");
        }

        public static void Update_UnitySatisfiesComparesMajorMinor() {
            Check.True(UpdateCheck.UnitySatisfies("2022.3", "2022.3.22f1"), "same");
            Check.True(UpdateCheck.UnitySatisfies("2022.3", "6000.0.58f2"), "newer major");
            Check.True(!UpdateCheck.UnitySatisfies("2022.3", "2021.3.45f1"), "older major");
            Check.True(!UpdateCheck.UnitySatisfies("6000.0", "2022.3.22f1"), "needs Unity 6");
            Check.True(!UpdateCheck.UnitySatisfies("6000.1", "6000.0.58f2"), "older minor");
            Check.True(UpdateCheck.UnitySatisfies("someday", "2022.3.22f1"), "unreadable field is not a reason to skip");
        }

        public static void Update_IsDueOncePerDay() {
            var now = new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc);
            string Ticks(DateTime t) => t.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Check.True(UpdateCheck.IsDue("", now), "never checked");
            Check.True(UpdateCheck.IsDue("garbage", now), "unreadable");
            Check.True(!UpdateCheck.IsDue(Ticks(now.AddHours(-23)), now), "23 hours ago");
            Check.True(UpdateCheck.IsDue(Ticks(now.AddHours(-24)), now), "a day ago");
            Check.True(UpdateCheck.IsDue(Ticks(now.AddHours(1)), now), "clock went back");
        }

        public static void Update_MiniJsonReadsValues() {
            var root = UpdateCheck.MiniJson.Parse("\uFEFF{ \"a\": [1, -2.5e1, true, false, null, \"x\\\"\\n\\u3044\"], \"b\": {} }")
                as System.Collections.Generic.Dictionary<string, object>;
            Check.True(root != null, "parsed");
            var a = (System.Collections.Generic.List<object>)root["a"];
            Check.Equal<object>(1.0, a[0], "int");
            Check.Equal<object>(-25.0, a[1], "exponent");
            Check.Equal<object>(true, a[2], "true");
            Check.Equal<object>(false, a[3], "false");
            Check.Equal<object>(null, a[4], "null");
            Check.Equal<object>("x\"\nい", a[5], "escapes");
            Check.Equal(0, ((System.Collections.Generic.Dictionary<string, object>)root["b"]).Count, "empty object");
        }

        public static void Update_MiniJsonRejectsMalformed() {
            foreach (string json in new[] { "{ \"a\": 1, }", "{ \"a\" 1 }", "[1 2]", "\"unterminated", "tru", "\"\\u12\"" }) {
                Check.True(UpdateCheck.MiniJson.Parse(json) == null, $"<{json}> rejected");
            }
            // 深い入れ子でスタックを使い切らない。
            Check.True(UpdateCheck.MiniJson.Parse(new string('[', 10000) + new string(']', 10000)) == null, "deep nesting");
        }

        // ─── OkLab.OklabToRgbInGamut（sRGB の範囲に収める） ───

        // 同じ色相・同じ鮮やかさのまま明度をなだらかに上げていくと、範囲に収めた後の明るさも下がらない。暗い布を塗った濃淡に、元に無い暗い線を出さない。
        public static void Gamut_DarkGradientStaysInOrder() {
            float worst = 0f;
            string where = "";
            for (float hue = 0f; hue < 360f; hue += 0.5f) {
                float a = 0.2f * Mathf.Cos(hue * Mathf.Deg2Rad), b = 0.2f * Mathf.Sin(hue * Mathf.Deg2Rad), before = 0f;
                for (float light = 0.05f; light < 0.6f; light += 0.002f) {
                    OkLab.OklabToRgbInGamut(light, a, b, out float red, out float green, out float blue, scaled: true);
                    float shown = 255f * (0.2126f * red + 0.7152f * green + 0.0722f * blue);
                    if (before - shown > worst) {
                        worst = before - shown;
                        where = $"hue {hue} light {light}";
                    }
                    before = shown;
                }
            }
            Check.True(worst < 0.5f, $"brightness never drops ({worst} at {where})");
        }

        // ─── ShadowColorMatch（影の色を塗り先に合わせる） ───

        private static readonly Color PaleBlue = new Color(0.676f, 0.851f, 0.998f);
        private static readonly Color PaleGreen = new Color(0.904f, 1f, 0.896f);
        private static readonly Color BlueShadow = new Color(0.606f, 0.693f, 0.784f, 0.75f);

        private static float OkHue(Color c) {
            OkLab.RgbToOklab(c.r, c.g, c.b, out _, out float a, out float b);
            return Mathf.Atan2(b, a);
        }

        private static float OkLight(Color c) {
            OkLab.RgbToOklab(c.r, c.g, c.b, out float L, out _, out _);
            return L;
        }

        // サンプル色と同じ色味の向きの影(OkLab の明るさ 0.7・色味 0.05)。不透明度は BlueShadow と同じ。
        private static Color ShadowAt(float degreesFromSample) {
            float hue = OkHue(PaleBlue) + degreesFromSample * Mathf.Deg2Rad;
            OkLab.OklabToRgbInGamut(0.7f, 0.05f * Mathf.Cos(hue), 0.05f * Mathf.Sin(hue), out float r, out float g, out float b);
            return new Color(r, g, b, BlueShadow.a);
        }

        private static float HueGapDegrees(Color x, Color y)
            => Mathf.Abs(Mathf.DeltaAngle(OkHue(x) * Mathf.Rad2Deg, OkHue(y) * Mathf.Rad2Deg));

        // 青い布に合わせた青い影 × 緑の塗り先: 色味の向きは塗り先へ回り、明るさと不透明度は変わらない。
        public static void ShadowMatch_TurnsHueToTargetAndKeepsLightness() {
            var aligned = ShadowAt(0f);
            var matched = ShadowColorMatch.Compute(aligned, PaleBlue, PaleGreen);
            Check.True(HueGapDegrees(matched, PaleGreen) < 3f, "hue follows target");
            Check.True(Mathf.Abs(OkLight(matched) - OkLight(aligned)) < 0.005f, "lightness kept");
            Check.True(matched.a == aligned.a, "alpha kept");
            Check.True(ShadowColorMatch.Differs(aligned, matched), "visible change");
            // 影とパーツの色の小さなずれ(作った人が付けたもの)は、回した後も同じ向きに残る(少し離れた影は回す量も少し減る)。
            var slightly = ShadowAt(10f);
            var turned = ShadowColorMatch.Compute(slightly, PaleBlue, PaleGreen);
            float signed = Mathf.DeltaAngle(OkHue(PaleGreen) * Mathf.Rad2Deg, OkHue(turned) * Mathf.Rad2Deg);
            Check.True(signed > 9f && signed < 25f, $"offset kept ({signed} deg)");
        }

        // 無彩色の塗り先なら影も無彩色になる。
        public static void ShadowMatch_GrayTargetGivesNeutralShadow() {
            var matched = ShadowColorMatch.Compute(ShadowAt(0f), PaleBlue, new Color(0.5f, 0.5f, 0.5f));
            Check.True(Mathf.Abs(matched.r - matched.g) < 0.01f && Mathf.Abs(matched.g - matched.b) < 0.01f, "neutral");
        }

        // パーツの色と関係の無い画風の影(青い布に紫の影など。色味の向きが 45 度以上離れる)は変えない。
        public static void ShadowMatch_StylisticShadowIsKept() {
            foreach (float degrees in new[] { 45f, 70f, 180f, -60f }) {
                var style = ShadowAt(degrees);
                var matched = ShadowColorMatch.Compute(style, PaleBlue, PaleGreen);
                Check.True(matched == style, $"kept at {degrees} deg");
                Check.Equal(0f, ShadowColorMatch.Affinity(style, PaleBlue), $"affinity at {degrees} deg");
            }
        }

        // 白・黒・灰のパーツ(元の色に向きが無い)の影は、どのパーツのものか分からないので変えない。
        public static void ShadowMatch_AchromaticPartKeepsShadow() {
            var aligned = ShadowAt(0f);
            foreach (var part in new[] { Color.white, new Color(0.5f, 0.5f, 0.5f), new Color(0.05f, 0.05f, 0.05f) }) {
                Check.True(ShadowColorMatch.Compute(aligned, part, PaleGreen) == aligned, $"kept on {part}");
            }
        }

        // 向きが少し離れた影は、離れているほど回す量が減る(なめらかに)。
        public static void ShadowMatch_PartialAffinityTurnsPartway() {
            float full = HueGapDegrees(ShadowAt(0f), ShadowColorMatch.Compute(ShadowAt(0f), PaleBlue, PaleGreen));
            float part = HueGapDegrees(ShadowAt(30f), ShadowColorMatch.Compute(ShadowAt(30f), PaleBlue, PaleGreen));
            Check.True(part > 5f && part < full - 5f, $"turned {part} of {full}");
            Check.True(ShadowColorMatch.Affinity(ShadowAt(0f), PaleBlue) > 0.99f, "aligned");
            float a15 = ShadowColorMatch.Affinity(ShadowAt(15f), PaleBlue), a30 = ShadowColorMatch.Affinity(ShadowAt(30f), PaleBlue);
            Check.True(a15 > a30 && a30 > 0f, "decreasing");
        }

        // 色味の無い影は、どの塗り先でも見て分かる色にならない(案内を出さない)。
        public static void ShadowMatch_NeutralShadowStaysNeutral() {
            var gray = new Color(0.7f, 0.7f, 0.7f);
            var matched = ShadowColorMatch.Compute(gray, PaleBlue, new Color(1f, 0f, 0f));
            Check.True(!ShadowColorMatch.Differs(gray, matched), "no visible change");
        }

        // 同じ色相への色替えなら、影はほとんど変わらない(案内を出さない)。
        public static void ShadowMatch_SameHueDoesNotDiffer() {
            var deeper = new Color(0.3f, 0.6f, 0.95f);
            Check.True(!ShadowColorMatch.Differs(BlueShadow, ShadowColorMatch.Compute(BlueShadow, PaleBlue, deeper)), "same hue");
        }

        // 塗り先の方が鮮やかでも影を元より鮮やかにしない。
        public static void ShadowMatch_DoesNotExceedOriginalChroma() {
            var matched = ShadowColorMatch.Compute(BlueShadow, PaleBlue, new Color(1f, 0f, 0f));
            OkLab.RgbToOklab(BlueShadow.r, BlueShadow.g, BlueShadow.b, out _, out float a0, out float b0);
            OkLab.RgbToOklab(matched.r, matched.g, matched.b, out _, out float a1, out float b1);
            Check.True(a1 * a1 + b1 * b1 <= (a0 * a0 + b0 * b0) * 1.01f, "chroma not raised");
        }

        // ─── ColorTintLut（「アバターの色」表示: マテリアルのメインカラーの掛け算） ───

        // 白の掛け算の表は、どの値もそのまま返す。
        public static void TintLut_WhiteIsIdentity() {
            foreach (bool linear in new[] { true, false }) {
                var lut = ColorTintLut.Build(1f, linear);
                for (int v = 0; v < 256; v++) {
                    Check.Equal((byte)v, lut[v], $"{(linear ? "linear" : "gamma")} v={v}");
                }
            }
        }

        public static void TintLut_BlackGivesZero() {
            var lut = ColorTintLut.Build(0f, true);
            for (int v = 0; v < 256; v++) {
                Check.Equal((byte)0, lut[v], $"v={v}");
            }
        }

        // Gamma のプロジェクトでは保存された値どうしをそのまま掛ける。
        public static void TintLut_GammaMultipliesStoredValues() {
            var lut = ColorTintLut.Build(0.5f, false);
            Check.Equal((byte)100, lut[200], "200 * 0.5");
            Check.Equal((byte)128, lut[255], "255 * 0.5");
        }

        // Linear のプロジェクトでは線形で掛けて sRGB へ戻す。白(255)に 0.5 を掛けると、保存値の 0.5 に戻る。
        public static void TintLut_LinearMultipliesInLinearSpace() {
            var lut = ColorTintLut.Build(0.5f, true);
            Check.Equal((byte)128, lut[255], "white * 0.5");
            // 中間の値は線形の積を sRGB に戻したもの(保存値どうしの積 64 とは違う)。
            float expect = ColorTintLut.LinearToSrgb(ColorTintLut.SrgbToLinear(128 / 255f) * ColorTintLut.SrgbToLinear(0.5f));
            Check.Equal((byte)Math.Round(expect * 255f), lut[128], "128 * 0.5");
            Check.True(lut[128] != 64, "not the gamma product");
        }

        // HDR の色(1 を超える)は明るくし、表示先で飽和するのと同じく 255 で止める。
        public static void TintLut_HdrBrightensAndClamps() {
            var lut = ColorTintLut.Build(2f, true);
            Check.Equal((byte)255, lut[255], "clamped");
            Check.True(lut[100] > 100, "brighter");
            for (int v = 1; v < 256; v++) {
                Check.True(lut[v] >= lut[v - 1], $"monotonic at {v}");
            }
        }

        public static void TintLut_SrgbRoundTrips() {
            for (int v = 0; v < 256; v++) {
                float back = ColorTintLut.LinearToSrgb(ColorTintLut.SrgbToLinear(v / 255f));
                Check.Equal(v, (int)Math.Round(back * 255f), $"v={v}");
            }
        }

        public static void TintLut_ApplyMapsChannelsAndKeepsAlpha() {
            var r = ColorTintLut.Build(1f, true);
            var g = ColorTintLut.Build(0.5f, false);
            var b = ColorTintLut.Build(0f, true);
            var src = new[] { new UnityEngine.Color32(10, 200, 30, 77), new UnityEngine.Color32(255, 255, 255, 0) };
            var dst = new UnityEngine.Color32[2];
            ColorTintLut.Apply(src, dst, r, g, b);
            Check.Equal((byte)10, dst[0].r, "r identity");
            Check.Equal((byte)100, dst[0].g, "g halved");
            Check.Equal((byte)0, dst[0].b, "b zero");
            Check.Equal((byte)77, dst[0].a, "alpha kept");
            Check.Equal((byte)0, dst[1].a, "alpha kept (0)");
            // 同じ配列へ書いてもよい。
            ColorTintLut.Apply(src, src, r, g, b);
            Check.Equal((byte)100, src[0].g, "in place");
        }

        // 大きい画像(区間ごとに並列に当てる)でも、画素ごとに表を引いた結果と同じ。同じ配列へ書いても同じ。
        public static void TintLut_LargeImageMatchesPerPixel() {
            var r = ColorTintLut.Build(0.8f, true);
            var g = ColorTintLut.Build(1.7f, true);
            var b = ColorTintLut.Build(0.3f, false);
            const int n = (1 << 19) + 11;
            var rng = new Random(1111);
            var src = new UnityEngine.Color32[n];
            for (int i = 0; i < n; i++) {
                src[i] = new UnityEngine.Color32((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            }
            var dst = new UnityEngine.Color32[n];
            ColorTintLut.Apply(src, dst, r, g, b);
            var inPlace = (UnityEngine.Color32[])src.Clone();
            ColorTintLut.Apply(inPlace, inPlace, r, g, b);
            for (int i = 0; i < n; i++) {
                var c = src[i];
                var want = new UnityEngine.Color32(r[c.r], g[c.g], b[c.b], c.a);
                if (dst[i].r != want.r || dst[i].g != want.g || dst[i].b != want.b || dst[i].a != want.a) {
                    throw new Exception($"画素 {i} が画素ごとの表引きと違う");
                }
                if (inPlace[i].r != want.r || inPlace[i].g != want.g || inPlace[i].b != want.b || inPlace[i].a != want.a) {
                    throw new Exception($"同じ配列へ書いたとき、画素 {i} が画素ごとの表引きと違う");
                }
            }
        }

        // ─── 行の並列ループ(RowLoop) ───
        // どの行も 1 度ずつ回すこと。スレッドごとの持ち物は、作った分だけ後始末すること(例外・取り消しのときも)。例外と取り消しの
        // 見え方は Parallel.For と同じこと。短いループを続けて・重ねて・入れ子で回しても、行が抜けたり止まったりしないこと。

        private static System.Threading.Tasks.ParallelOptions Workers(int degree, System.Threading.CancellationToken ct = default) =>
            CoreParallelism.Options(ct, degree);

        public static void RowLoop_RunsEveryRowExactlyOnce() {
            foreach (int degree in new[] { 1, 2, 5, 16 }) {
                foreach (int count in new[] { 0, 1, 2, 15, 16, 17, 512, 5001 }) {
                    for (int round = 0; round < 20; round++) {
                        var ran = new int[count];
                        RowLoop.For(-3, count - 3, Workers(degree), y => System.Threading.Interlocked.Increment(ref ran[y + 3]));
                        Check.True(Array.TrueForAll(ran, n => n == 1), $"並列度 {degree}・{count} 行の {round} 回目: 1 度ずつ");
                    }
                }
            }
        }

        public static void RowLoop_LocalsAreMadeAndFinishedInPairs() {
            for (int round = 0; round < 200; round++) {
                int made = 0, finished = 0;
                long sum = 0;
                RowLoop.For(0, 300, Workers(8), () => {
                    System.Threading.Interlocked.Increment(ref made);
                    return 0L;
                }, (y, local) => local + y, local => {
                    System.Threading.Interlocked.Increment(ref finished);
                    System.Threading.Interlocked.Add(ref sum, local);
                });
                Check.Equal(300L * 299 / 2, sum, "持ち物の合計");
                Check.Equal(made, finished, "作った持ち物は全部後始末する");
                Check.True(made >= 1 && made <= 8, "持ち物は並列度まで");
            }
        }

        public static void RowLoop_ExceptionStopsTheLoopAndFinishesLocals() {
            for (int round = 0; round < 50; round++) {
                int made = 0, finished = 0, ran = 0;
                var e = Check.Throws<AggregateException>(() => RowLoop.For(0, 100000, Workers(6), () => System.Threading.Interlocked.Increment(ref made), (y, local) => {
                    System.Threading.Interlocked.Increment(ref ran);
                    if (y == 40) {
                        throw new InvalidOperationException("行 40");
                    }
                    return local;
                }, local => System.Threading.Interlocked.Increment(ref finished)), "body の例外");
                Check.True(e.InnerException is InvalidOperationException, "元の例外を中に持つ");
                Check.Equal(made, finished, "例外でも後始末する");
                Check.True(ran < 100000, "残りの行は回さない");
            }
            int after = 0;
            RowLoop.For(0, 64, Workers(6), y => System.Threading.Interlocked.Increment(ref after));
            Check.Equal(64, after, "次のループは普通に回る");
        }

        public static void RowLoop_CancellationThrowsLikeParallelFor() {
            using (var cts = new System.Threading.CancellationTokenSource()) {
                int ran = 0, made = 0, finished = 0;
                Check.Throws<OperationCanceledException>(() => RowLoop.For(0, 100000, Workers(6, cts.Token), () => System.Threading.Interlocked.Increment(ref made), (y, local) => {
                    if (System.Threading.Interlocked.Increment(ref ran) == 30) {
                        cts.Cancel();
                    }
                    cts.Token.ThrowIfCancellationRequested();   // body が自分で投げた取り消しも、まとめて 1 つの取り消しに見える
                    return local;
                }, local => System.Threading.Interlocked.Increment(ref finished)), "途中の取り消し");
                Check.Equal(made, finished, "取り消しでも後始末する");
                Check.True(ran < 100000, "残りの行は回さない");
                ran = 0;
                Check.Throws<OperationCanceledException>(() => RowLoop.For(0, 10, Workers(6, cts.Token), y => ran++), "始める前の取り消し");
                Check.Equal(0, ran, "1 行も回さない");
            }
        }

        public static void RowLoop_NestedAndConcurrentLoopsLoseNoRow() {
            var threads = new System.Threading.Thread[4];
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            for (int t = 0; t < threads.Length; t++) {
                threads[t] = new System.Threading.Thread(() => {
                    for (int round = 0; round < 150; round++) {
                        int inner = 0;
                        RowLoop.For(0, 20, Workers(5), y => RowLoop.For(0, 30, Workers(5), x => System.Threading.Interlocked.Increment(ref inner)));
                        if (inner != 600) {
                            errors.Enqueue($"{round} 回目: {inner}");
                        }
                    }
                });
                threads[t].Start();
            }
            foreach (var thread in threads) {
                Check.True(thread.Join(60000), "止まらずに終わる");
            }
            Check.True(errors.IsEmpty, string.Join("、", errors));
        }

        public static void ThreadArray_IsClearedAndNeverSharedWhileRented() {
            int[] a = ThreadArray<int>.Rent(8);
            int[] b = ThreadArray<int>.Rent(8);
            Check.True(!ReferenceEquals(a, b), "借りている間は別の配列");
            a[3] = 7;
            ThreadArray<int>.Return(a);
            int[] c = ThreadArray<int>.Rent(5);
            Check.True(ReferenceEquals(a, c) && c[3] == 0, "返したものを、0 にして使い回す");
            Check.True(ThreadArray<int>.Rent(100).Length >= 100, "足りなければ作る");
        }

        // ─── 行のビット列(Bits)。1 個ずつ数えた答えと比べる ───
        public static void Bits_NearAndWindowMatchCountingOneByOne() {
            Check.True(BitsMismatch() == null, BitsMismatch());
        }

        private static unsafe string BitsMismatch() {
            var rng = new Random(20261224);
            const int Width = 192;
            ulong* row = stackalloc ulong[3];
            for (int round = 0; round < 60; round++) {
                // まばら・半々・密の 3 通り(密の方は、隙間の無い 64 個の早抜けも通る)。
                for (int k = 0; k < 3; k++) {
                    ulong a = (ulong)rng.NextInt64(), b = (ulong)rng.NextInt64(), c = (ulong)rng.NextInt64() << 1;
                    row[k] = round % 3 == 0 ? a & b & c : round % 3 == 1 ? a ^ c : (round % 2 == 0 ? ~0UL : a | b | c);
                }
                bool At(ulong* r, int x) => x >= 0 && x < Width && (r[x >> 6] & (1UL << (x & 63))) != 0;
                foreach (int d in new[] { 1, 2, 5, 31, 63 }) {
                    for (int k = 0; k < 3; k++) {
                        ulong near = Iroca.Bits.Near(k > 0 ? row[k - 1] : 0UL, row[k], k < 2 ? row[k + 1] : 0UL, d);
                        for (int x = k * 64; x < k * 64 + 64; x++) {
                            bool any = false;
                            for (int j = -d; j <= d; j++) {
                                any |= At(row, x + j);
                            }
                            if (any != ((near & (1UL << (x & 63))) != 0)) {
                                return $"Near が違う(±{d}・列 {x})";
                            }
                        }
                    }
                }
                for (int x = 0; x < Width; x++) {
                    foreach (int n in new[] { 1, 3, 5, 63 }) {
                        if (x + n > Width) {
                            continue;
                        }
                        ulong got = Iroca.Bits.Window(row, x, n), want = 0UL;
                        for (int j = 0; j < n; j++) {
                            want |= At(row, x + j) ? 1UL << j : 0UL;
                        }
                        if (got != want) {
                            return $"Window が違う(列 {x} から {n} 個)";
                        }
                    }
                }
            }
            return null;
        }

        // ─── 一括の写し(NativeBuffer.CopyParallel。NativePixels.CopyFrom・NativeFloatBuffer の出し入れ) ───
        // 帯に分けても分けなくても、元と全バイト同じ。帯は 1M 画素(4MB)以上なので、その境目の前後・帯の数で割り切れない
        // 大きさ・小さいものを、並列度を変えて写す(並列度 3 では大きいものの帯の数が並列度で頭打ちになる)。
        private static readonly (int w, int h)[] s_copySizes = {
            (1, 1), (7, 3), (1023, 1025), (1024, 1024), (1025, 1024), (1447, 1449), (2048, 1024), (1531, 1777), (2600, 2601),
        };
        private static readonly int[] s_copyDegrees = { 0, 1, 3, 7 };   // 0 は既定(CoreParallelism.Default)

        // 画素の領域の中身(バイトの並び)。ポインタを読むのはここだけ(テストのメソッドには unsafe を付けない。
        // test_unit_run.py は unsafe の付かない形のメソッドだけをテスト名としてソースから拾うため)。
        private static unsafe Span<byte> BytesOf(NativePixels p) => new Span<byte>(p.Ptr, p.Length * 4);

        public static void ParallelCopy_PixelsEqualSource() {
            var rng = new Random(20261114);
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            int saved = CoreParallelism.Override;
            try {
                foreach (var (w, h) in s_copySizes) {
                    var src = new UnityEngine.Color32[w * h];
                    for (int i = 0; i < src.Length; i++) {
                        int v = rng.Next();
                        src[i] = new UnityEngine.Color32((byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24));
                    }
                    var a = NativePixels.CopyOf(src, w, h);
                    var b = NativePixels.Allocate(w, h);
                    try {
                        foreach (int degree in s_copyDegrees) {
                            CoreParallelism.Override = degree;
                            BytesOf(b).Fill(0xA5);
                            b.CopyFrom(a);
                            Check.True(BytesOf(b).SequenceEqual(MemoryMarshal.AsBytes(src.AsSpan())),
                                $"{w}x{h}(並列度 {degree}): 写した画素が元と違う");
                        }
                    } finally {
                        b.Release();
                        a.Release();
                    }
                }
            } finally {
                CoreParallelism.Override = saved;
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels), "画素の領域が残っていない");
        }

        public static void ParallelCopy_FloatBufferRoundTrips() {
            var rng = new Random(20261115);
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            int saved = CoreParallelism.Override;
            try {
                foreach (var (w, h) in s_copySizes) {
                    int n = w * h;
                    var src = new float[n];
                    for (int i = 0; i < n; i++) {
                        src[i] = BitConverter.Int32BitsToSingle(rng.Next());   // NaN の並びも、ビットのまま写ること
                    }
                    var back = new float[n];
                    using (var buf = new NativeFloatBuffer(n)) {
                        foreach (int degree in s_copyDegrees) {
                            CoreParallelism.Override = degree;
                            Array.Clear(back, 0, n);
                            buf.CopyFrom(src, n);
                            buf.CopyTo(back, n);
                            Check.True(MemoryMarshal.AsBytes(back.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(src.AsSpan())),
                                $"{n} 個(並列度 {degree}): 出し入れした値が元と違う");
                        }
                    }
                }
            } finally {
                CoreParallelism.Override = saved;
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        // ─── 選択を決めた材料(SelectionCache.DecisionOf)。取り出した手が、決め直さずに同じ決定を使う ───

        private sealed class FakeDecision : SelectionCache.DecisionNote {
            internal string What;
            internal override bool SameAs(SelectionCache.DecisionNote other) => other is FakeDecision o && o.What == What;
        }

        private static unsafe long StoreDecided(SelectionCache c, string key, SelectionCache.DecisionNote decision) {
            fixed (float* p = new float[12]) {
                return c.StoreFrom("z", key, p, default, null, null, 0, 0, 4, 3, default, decision);
            }
        }

        public static void SelectionCache_DecisionBelongsToTheEntry() {
            using (var c = new SelectionCache()) {
                var first = new FakeDecision { What = "a" };
                long id = StoreDecided(c, "k1", first);
                Check.True(ReferenceEquals(first, c.DecisionOf("z", id)), "保存した材料を返す");
                Check.True(c.TryRekey("z", "k2", new FakeDecision { What = "a" }, 4, 3, default), "同じ材料なので鍵だけ替わる");
                Check.True(ReferenceEquals(first, c.DecisionOf("z", id)), "鍵を付け替えても同じ項目");
                long id2 = StoreDecided(c, "k3", null);
                Check.True(c.DecisionOf("z", id) == null, "替わった項目の番号では引けない");
                Check.True(c.DecisionOf("z", id2) == null, "材料を添えなければ null");
                Check.True(c.DecisionOf("other", id2) == null && c.DecisionOf("z", 0) == null, "無いゾーン・番号 0");
            }
        }

        // ─────────────── 選択キャッシュの強さのランレングス(NativeRunLengthFloats) ───────────────
        // 畳んで戻した値が、全画素・点の読みのどちらでもビットまで元と同じこと(−0・NaN も)。行をまたいで畳まないこと。
        // 大きさが「全画素の float + 行の表 + 行ごとのヘッダ」を超えないこと。選択キャッシュが領域を使い回す決まり。

        private static bool SameBits(float[] a, float[] b, int n) =>
            MemoryMarshal.AsBytes(a.AsSpan(0, n)).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan(0, n)));

        // 大きさの上限(語): 行の表 h+1 と、1 行あたり画素数 + ヘッダ 1 語。
        private static long RunLengthWordBound(int w, int h) => (long)w * h + 2L * h + 1;

        private static float[] RunLengthRandomBits(int n, int seed) {
            var rng = new Random(seed);
            var s = new float[n];
            for (int i = 0; i < n; i++) {
                s[i] = BitConverter.Int32BitsToSingle(rng.Next() ^ (rng.Next() << 1));   // NaN・−0 の並びも混ざる
            }
            return s;
        }

        // 選択らしい並び: 円の外は 0、内は 1、縁の帯は途中の値。−0 と NaN の短い・長い連なりも混ぜる。
        private static float[] RunLengthSelectionLike(int w, int h, int seed) {
            var rng = new Random(seed);
            var s = new float[w * h];
            double cx = w * 0.45, cy = h * 0.55, r = Math.Min(w, h) * 0.35;
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;
                    float v = d <= -2 ? 1f : d >= 2 ? 0f : (float)((2 - d) / 4);
                    s[y * w + x] = v;
                }
            }
            for (int k = 0; k < 40; k++) {
                int at = rng.Next(s.Length), len = 1 + rng.Next(9);
                float v = (k % 3) switch {
                    0 => -0f,
                    1 => BitConverter.Int32BitsToSingle(unchecked((int)0xFFC00001u)),
                    _ => float.NaN,
                };
                for (int i = at; i < Math.Min(s.Length, at + len); i++) {
                    s[i] = v;
                }
            }
            return s;
        }

        // 畳んで、全画素の戻し・全画素を昇順に渡した点の読みが元と同じかを、並列度を変えて見る。
        private static void RunLengthCheckRoundTrip(float[] src, int w, int h, string what) {
            int n = w * h;
            int saved = CoreParallelism.Override;
            try {
                foreach (int degree in s_copyDegrees) {
                    CoreParallelism.Override = degree;
                    using (var rl = NativeRunLengthFloats.Encode(src, w, h)) {
                        Check.True(rl.UsedWords == rl.CapacityWords, $"{what}(並列度 {degree}): ちょうどの大きさで確保していない");
                        Check.True(rl.UsedWords <= RunLengthWordBound(w, h), $"{what}(並列度 {degree}): 語数 {rl.UsedWords} が上限を超えた");
                        Check.Equal(rl.CapacityWords * sizeof(uint), rl.Bytes, $"{what}: 確保したバイト数");
                        var back = new float[n];
                        Array.Fill(back, 123.25f);   // 宛先の中身は不定(前の値に依らないこと)
                        rl.CopyTo(back, w, h);
                        Check.True(SameBits(src, back, n), $"{what}(並列度 {degree}): 戻した値が元とビットで違う");
                        var all = Enumerable.Range(0, n).ToArray();
                        var pts = new float[n];
                        rl.ReadAt(all, pts);
                        Check.True(SameBits(src, pts, n), $"{what}(並列度 {degree}): 点の読みが元とビットで違う");
                    }
                }
            } finally {
                CoreParallelism.Override = saved;
            }
        }

        public static void RunLength_RoundTripsShapes() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            foreach (var (w, h) in new[] { (1, 1), (7, 3), (1, 37), (37, 1), (64, 64), (1023, 1025), (1531, 1777) }) {
                int n = w * h;
                RunLengthCheckRoundTrip(new float[n], w, h, $"{w}x{h} 全部 0");
                var same = new float[n];
                Array.Fill(same, 0.375f);
                RunLengthCheckRoundTrip(same, w, h, $"{w}x{h} 全部同じ値");
                RunLengthCheckRoundTrip(RunLengthRandomBits(n, w * 31 + h), w, h, $"{w}x{h} 全部ばらばら");
                RunLengthCheckRoundTrip(RunLengthSelectionLike(w, h, w + h), w, h, $"{w}x{h} 選択らしい並び");
                // 長さ 1〜5 の連なりを順に並べる(繰り返しにする最短の長さの前後)。
                var steps = new float[n];
                for (int i = 0, k = 0; i < n; k++) {
                    for (int j = 0; j < 1 + k % 5 && i < n; j++, i++) {
                        steps[i] = k;
                    }
                }
                RunLengthCheckRoundTrip(steps, w, h, $"{w}x{h} 長さ 1〜5 の連なり");
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        public static void RunLength_SplitsRunsAtRowEnds() {
            // 全部同じ値でも、行ごとに 1 つの繰り返し(ヘッダと値)に切れる: 行の表 h+1 語 + 2h 語。
            const int W = 50, H = 9;
            var same = new float[W * H];
            Array.Fill(same, 1f);
            using (var rl = NativeRunLengthFloats.Encode(same, W, H)) {
                Check.Equal((long)(H + 1) + 2L * H, rl.UsedWords, "全部同じ値の語数");
            }
            // 行の終わりの 2 画素と次の行の初めの 2 画素が同じ値(合わせて 4 でも、行をまたいで畳まない)。
            var cross = RunLengthRandomBits(W * H, 7);
            for (int y = 0; y + 1 < H; y++) {
                cross[y * W + W - 2] = cross[y * W + W - 1] = cross[(y + 1) * W] = cross[(y + 1) * W + 1] = 0.5f;
            }
            RunLengthCheckRoundTrip(cross, W, H, "行をまたぐ同じ値");
            using (var rl = NativeRunLengthFloats.Encode(cross, W, H)) {
                Check.Equal(RunLengthWordBound(W, H), rl.UsedWords, "行をまたぐ 4 画素は繰り返しにしない");
            }
            // 行をまたいで続く長い連なり(前の行の後半から次の行の前半まで)も、行ごとに切れて戻る。
            var longCross = new float[W * H];
            for (int i = W / 2; i < W * H - W / 2; i++) {
                longCross[i] = 0.75f;
            }
            RunLengthCheckRoundTrip(longCross, W, H, "行をまたぐ長い連なり");
        }

        public static void RunLength_KeepsNegativeZeroAndNaNBits() {
            const int W = 40, H = 3;
            uint[] patterns = { 0x80000000u, 0x00000000u, 0x7FC00000u, 0xFFC00000u, 0x7FC00001u, 0x7F800001u, 0x3F800000u };
            var src = new float[W * H];
            int at = 0;
            // 同じビットの連なり(長いもの・短いもの)を、ビットが違うだけの値(−0 と +0、NaN の種類)と隣り合わせる。
            foreach (int len in new[] { 6, 1, 4, 3, 5, 2 }) {
                foreach (uint p in patterns) {
                    for (int j = 0; j < len && at < src.Length; j++) {
                        src[at++] = BitConverter.Int32BitsToSingle(unchecked((int)p));
                    }
                }
            }
            RunLengthCheckRoundTrip(src, W, H, "−0・NaN");
        }

        public static void RunLength_ReadAtAnyOrder() {
            const int W = 97, H = 61;
            var src = RunLengthSelectionLike(W, H, 3);
            using (var rl = NativeRunLengthFloats.Encode(src, W, H)) {
                var rng = new Random(11);
                var idx = new int[5000];
                for (int i = 0; i < idx.Length; i++) {
                    idx[i] = rng.Next(W * H);
                }
                // 同じ行の中で後戻りする・同じ画素を続けて読む・行を下から上へ読む並びも混ぜる。
                idx[0] = W * 5 + 90; idx[1] = W * 5 + 3; idx[2] = W * 5 + 3; idx[3] = W * 60; idx[4] = 0; idx[5] = W * H - 1;
                var got = new float[idx.Length];
                rl.ReadAt(idx, got);
                for (int i = 0; i < idx.Length; i++) {
                    Check.True(BitConverter.SingleToInt32Bits(got[i]) == BitConverter.SingleToInt32Bits(src[idx[i]]),
                        $"点の読み {i}(画素 {idx[i]})が元と違う");
                }
                var desc = Enumerable.Range(0, W * H).Reverse().ToArray();
                var gotDesc = new float[desc.Length];
                rl.ReadAt(desc, gotDesc);
                for (int i = 0; i < desc.Length; i++) {
                    Check.True(BitConverter.SingleToInt32Bits(gotDesc[i]) == BitConverter.SingleToInt32Bits(src[desc[i]]),
                        $"逆順の点の読み(画素 {desc[i]})が元と違う");
                }
                Check.Throws<ArgumentOutOfRangeException>(() => rl.ReadAt(new[] { -1 }, new float[1]), "負の添字");
                Check.Throws<ArgumentOutOfRangeException>(() => rl.ReadAt(new[] { W * H }, new float[1]), "w*h の添字");
                Check.Throws<ArgumentException>(() => rl.CopyTo(new float[W * H], W - 1, H), "寸法の違う戻し");
            }
        }

        public static void RunLength_RandomInputStaysWithinRawPlusOverhead() {
            foreach (var (w, h) in new[] { (1, 1), (1, 200), (200, 1), (513, 257) }) {
                var src = RunLengthRandomBits(w * h, w ^ h);
                using (var rl = NativeRunLengthFloats.Encode(src, w, h)) {
                    Check.True(rl.UsedWords <= RunLengthWordBound(w, h),
                        $"{w}x{h}: 語数 {rl.UsedWords} が 全画素 + 2h + 1 = {RunLengthWordBound(w, h)} を超えた");
                }
            }
        }

        // 選択キャッシュの StoreFrom。参照が辞書の分だけで、容量が足りて要る量の 2 倍以下なら使い回し、そうでなければ返してから
        // 確保し直す(大きい → 小さい → 大きい)。写している間(参照が 2 つ)に同じゾーンへ保存しても、写す側は前の値を読み切る。
        public static void SelectionCache_RunLengthReuse() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            const int W = 61, H = 23;
            var big = RunLengthRandomBits(W * H, 21);
            var big2 = RunLengthRandomBits(W * H, 22);
            var zeros = new float[W * H];
            long Live() => IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) - before;
            long bigBytes = RunLengthWordBound(W, H) * sizeof(uint);
            long zeroBytes = (3L * H + 1) * sizeof(uint);
            using (var c = new SelectionCache()) {
                c.Store("z", "big", big, W, H);
                Check.Equal(bigBytes, Live(), "大きい選択を保存した大きさ");
                c.Store("z", "big2", big2, W, H);
                Check.Equal(bigBytes, Live(), "同じ大きさは使い回す");
                c.Store("z", "zeros", zeros, W, H);
                Check.Equal(zeroBytes, Live(), "要る量の 2 倍を超える領域は返して確保し直す");
                var back = new float[W * H];
                Check.True(c.TryGet("z", "zeros", W, H, back) && SameBits(zeros, back, W * H), "小さい選択が戻る");
                c.Store("z", "big", big, W, H);
                Check.Equal(bigBytes, Live(), "足りない領域は返して確保し直す");
                Check.True(c.TryGet("z", "big", W, H, back) && SameBits(big, back, W * H), "大きい選択が戻る");
                Check.True(!c.TryGet("z", "zeros", W, H), "前の鍵は外れる");
                Check.True(RunLengthCopyWhileStoring(c, W, H, big, big2), "写している間に保存しても、写す側は前の値を読み切る");
                Check.Equal(bigBytes, Live(), "写していた領域は写し終えた時点で返る");
                Check.True(c.TryGet("z", "big2", W, H, back) && SameBits(big2, back, W * H), "写している間に保存した選択が引ける");
                var idx = new[] { 0, 5, W * H - 1, W + 2 };
                var pts = new float[idx.Length];
                Check.True(c.TryReadLatest("z", W, H, idx, pts), "点の読み");
                for (int i = 0; i < idx.Length; i++) {
                    Check.True(BitConverter.SingleToInt32Bits(pts[i]) == BitConverter.SingleToInt32Bits(big2[idx[i]]), $"点の読み {idx[i]}");
                }
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        // 除外マスクを変えて TryCopy し、使えるかの判定(lock の外・写す側が参照を持っている間)の中で同じゾーンへ別の選択を
        // 保存する。保存は前の領域を使い回せない(参照が 2 つ)ので新しく確保し、写す側は前の値を読む。
        private static unsafe bool RunLengthCopyWhileStoring(SelectionCache c, int w, int h, float[] stored, float[] next) {
            var other = NativeBitMask.Allocate(w, h);
            try {
                var dst = new float[w * h];
                bool hit;
                fixed (float* dp = dst) {
                    hit = c.TryCopy("z", "big", w, h, dp, other, null, (sc, sz) => {
                        c.Store("z", "big2", next, w, h);
                        return true;
                    }, out _);
                }
                return hit && SameBits(stored, dst, w * h);
            } finally {
                other.Release();
            }
        }

        // ─────────────── 選択キャッシュの引き取り(SelectionCache.TryAdopt) ───────────────
        // 自動調整の漏れの確かめで回した選択を、塗る側(プレビューの確定段・ハーネスのセッション)のキャッシュへ写さずに移す口。
        // 世代・原本のハッシュ・寸法が合わなければ引き取らないこと、引き取った後は元が持たないこと、引き取った項目がそのまま
        // 引けること(強さも後段の範囲も)、元を返しても引き取った側は生きていることを見る。

        private const int AdoptW = 7, AdoptH = 5;

        private static float[] AdoptStrength(int seed) {
            var rng = new Random(seed);
            var s = new float[AdoptW * AdoptH];
            for (int i = 0; i < s.Length; i++) {
                s[i] = (float)rng.NextDouble();
            }
            return s;
        }

        private static readonly SelectionCache.PostBox s_adoptBox = new SelectionCache.PostBox {
            Has = true, MinX = 1, MinY = 2, MaxX = 5, MaxY = 4,
        };

        private static unsafe void AdoptStore(SelectionCache c, string zoneId, string key, float[] s, int w = AdoptW, int h = AdoptH) {
            fixed (float* p = s) {
                c.StoreFrom(zoneId, key, p, s_adoptBox, null, null, 0, 0, w, h);
            }
        }

        // 引けたら強さと後段の範囲を返す(引けなければ null)。
        private static unsafe float[] AdoptRead(SelectionCache c, string zoneId, string key, out SelectionCache.PostBox box) {
            var dst = new float[AdoptW * AdoptH];
            fixed (float* p = dst) {
                return c.TryCopy(zoneId, key, AdoptW, AdoptH, p, null, null, null, out box) ? dst : null;
            }
        }

        public static void SelectionCacheAdopt_MovesEntriesAndOutlivesSource() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            var s = AdoptStrength(1);
            using (var to = new SelectionCache()) {
                int epoch = to.Epoch;
                var from = new SelectionCache();
                try {
                    AdoptStore(from, "z", "k", s);
                    Check.True(to.TryAdopt(from, epoch, AdoptW, AdoptH), "引き取れる");
                    Check.True(AdoptRead(from, "z", "k", out _) == null, "引き取った後、元は持たない");
                } finally {
                    from.Dispose();
                }
                var got = AdoptRead(to, "z", "k", out var box);
                Check.True(got != null, "元を返しても、引き取った側で引ける");
                Check.True(MemoryMarshal.AsBytes(got.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(s.AsSpan())), "強さがビットまで同じ");
                Check.True(box.Has && box.MinX == 1 && box.MinY == 2 && box.MaxX == 5 && box.MaxY == 4, "後段の範囲も同じ");
                Check.True(AdoptRead(to, "z", "other", out _) == null, "鍵が違えば当たらない");
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        public static void SelectionCacheAdopt_ReplacesSameZone() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            var older = AdoptStrength(2);
            var newer = AdoptStrength(3);
            using (var to = new SelectionCache())
            using (var from = new SelectionCache()) {
                AdoptStore(to, "z", "old", older);
                int epoch = to.Epoch;
                AdoptStore(from, "z", "new", newer);
                Check.True(to.TryAdopt(from, epoch, AdoptW, AdoptH), "引き取れる");
                Check.True(AdoptRead(to, "z", "old", out _) == null, "同じゾーンの前の項目は差し替わる");
                var got = AdoptRead(to, "z", "new", out _);
                Check.True(got != null && got.SequenceEqual(newer), "引き取った項目が引ける");
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        public static void SelectionCacheAdopt_RefusesAfterClear() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            using (var to = new SelectionCache())
            using (var from = new SelectionCache()) {
                int epoch = to.Epoch;
                AdoptStore(from, "z", "k", AdoptStrength(4));
                to.Clear();   // 始めた後に原本が替わったかもしれない
                Check.True(!to.TryAdopt(from, epoch, AdoptW, AdoptH), "世代が違えば引き取らない");
                Check.True(AdoptRead(to, "z", "k", out _) == null, "引き取っていない");
                Check.True(AdoptRead(from, "z", "k", out _) != null, "元に残る");
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        public static void SelectionCacheAdopt_RefusesDifferentSourceHash() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            using (var to = new SelectionCache())
            using (var from = new SelectionCache()) {
                int epoch = to.Epoch;
                to.StoreSourceHash(AdoptW, AdoptH, 0x1111UL, to.Epoch);
                from.StoreSourceHash(AdoptW, AdoptH, 0x2222UL, from.Epoch);
                AdoptStore(from, "z", "k", AdoptStrength(5));
                Check.True(!to.TryAdopt(from, epoch, AdoptW, AdoptH), "原本のハッシュが違えば引き取らない");
                Check.True(AdoptRead(from, "z", "k", out _) != null, "元に残る");
                from.StoreSourceHash(AdoptW, AdoptH, 0x1111UL, from.Epoch);
                Check.True(to.TryAdopt(from, epoch, AdoptW, AdoptH), "同じハッシュなら引き取る");
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        public static void SelectionCacheAdopt_RefusesOtherSizes() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            using (var to = new SelectionCache())
            using (var from = new SelectionCache()) {
                int epoch = to.Epoch;
                AdoptStore(from, "z", "k", new float[(AdoptW + 1) * AdoptH], AdoptW + 1, AdoptH);
                Check.True(!to.TryAdopt(from, epoch, AdoptW, AdoptH), "寸法の違う項目しか無ければ引き取らない");
                AdoptStore(from, "y", "k", AdoptStrength(6));
                to.StoreSourceHash(AdoptW + 1, AdoptH, 0x3333UL, to.Epoch);
                Check.True(!to.TryAdopt(from, epoch, AdoptW, AdoptH), "引き取る側の原本の寸法が違えば引き取らない");
            }
            using (var to = new SelectionCache())
            using (var from = new SelectionCache()) {
                int epoch = to.Epoch;
                AdoptStore(from, "z", "k", new float[(AdoptW + 1) * AdoptH], AdoptW + 1, AdoptH);
                AdoptStore(from, "y", "k", AdoptStrength(7));
                Check.True(to.TryAdopt(from, epoch, AdoptW, AdoptH), "寸法の合う項目だけ引き取る");
                Check.True(AdoptRead(to, "y", "k", out _) != null, "合う項目は引ける");
                Check.True(!to.TryGet("z", "k", AdoptW + 1, AdoptH), "合わない項目は引き取らない");
                Check.True(from.TryGet("z", "k", AdoptW + 1, AdoptH), "合わない項目は元に残る");
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        public static void SelectionCacheAdopt_RefusesDisposedOrSampled() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            var disposed = new SelectionCache();
            int epoch = disposed.Epoch;
            disposed.Dispose();
            using (var from = new SelectionCache()) {
                AdoptStore(from, "z", "k", AdoptStrength(8));
                Check.True(!disposed.TryAdopt(from, epoch, AdoptW, AdoptH), "破棄した側へは引き取らない");
                Check.True(AdoptRead(from, "z", "k", out _) != null, "元に残る");
                using (var sampled = SelectionCache.ForSamples(new[] { 0, 1 })) {
                    Check.True(!sampled.TryAdopt(from, sampled.Epoch, AdoptW, AdoptH), "標本だけの作りへは引き取らない");
                }
                using (var to = new SelectionCache()) {
                    Check.True(!to.TryAdopt(to, to.Epoch, AdoptW, AdoptH), "自分からは引き取らない");
                    Check.True(!to.TryAdopt(null, to.Epoch, AdoptW, AdoptH), "null からは引き取らない");
                }
            }
            using (var to = new SelectionCache()) {
                var gone = new SelectionCache();
                AdoptStore(gone, "z", "k", AdoptStrength(9));
                gone.Dispose();
                Check.True(!to.TryAdopt(gone, to.Epoch, AdoptW, AdoptH), "破棄した元からは引き取らない");
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "強さの領域が残っていない");
        }

        // ─────────────── 保存した項目の番号(SelectionCache.StoreFrom の戻り値) ───────────────
        // 選択を計算し直した手でも、終わった段の控えを項目に添えられるように、保存は項目の番号を返す。取り出しが返す番号と同じこと、
        // 保存しなかったとき(取り消し・破棄の後・ゾーンの id が無い)と標本だけの作りでは 0 を返すことを見る。

        private static unsafe long StoreForId(SelectionCache c, string zoneId, string key, System.Threading.CancellationToken ct = default) {
            var s = AdoptStrength(11);
            fixed (float* p = s) {
                return c.StoreFrom(zoneId, key, p, s_adoptBox, null, null, 0, 0, AdoptW, AdoptH, ct);
            }
        }

        private static unsafe long ReadId(SelectionCache c, string zoneId, string key) {
            var dst = new float[AdoptW * AdoptH];
            fixed (float* p = dst) {
                return c.TryCopy(zoneId, key, AdoptW, AdoptH, p, null, null, null, out _, out long id) ? id : -1;
            }
        }

        public static void SelectionCacheStore_ReturnsTheEntryIdThatReadsReturn() {
            using (var c = new SelectionCache()) {
                long a = StoreForId(c, "z", "k");
                Check.True(a != 0, "保存すれば番号を返す");
                Check.Equal(a, ReadId(c, "z", "k"), "取り出しが返す番号と同じ");
                long b = StoreForId(c, "z", "k");
                Check.True(b != 0 && b != a, "同じ鍵でも、保存し直せば別の項目");
                Check.Equal(b, ReadId(c, "z", "k"), "今の項目の番号");
                Check.Equal(0L, StoreForId(c, "", "k"), "ゾーンの id が無ければ保存しない");
                Check.Equal(0L, StoreForId(c, "z", "k2", new System.Threading.CancellationToken(true)), "取り消した計算は保存しない");
                Check.Equal(b, ReadId(c, "z", "k"), "保存しなければ前の項目が残る");
            }
            using (var sampled = SelectionCache.ForSamples(new[] { 0, 1 })) {
                Check.Equal(0L, StoreForId(sampled, "z", "k"), "標本だけの作りは番号を返さない(取り出せないので控えを添えない)");
            }
            var gone = new SelectionCache();
            gone.Dispose();
            Check.Equal(0L, StoreForId(gone, "z", "k"), "破棄した後は保存しない");
        }

        // ─────────────── 領域と素材の地図の先読み(SelectionCache.BeginSceneBuild・AcquireScene・ShareSceneFrom) ───────────────
        // スポイトを構えた時点で背景に作り始めた地図を、作りかけのうちに要った道が重複して作らずに待って使うこと、
        // 作っている間に Clear・Dispose が来たら置かずに手放すこと、塗る側の作りかけを自動調整の流れ専用のキャッシュが
        // メインスレッドで待たずに借りられることを見る。地図の中身は持たない(参照の数だけの代用品)。

        private sealed class FakeScene : SelectionCache.ISharedScene {
            private int _refs = 1;
            public int Width { get; }
            public int Height { get; }
            public bool Disposed => System.Threading.Volatile.Read(ref _refs) <= 0;
            public FakeScene(int w, int h) { Width = w; Height = h; }
            public string[] Retained;   // 最後に渡された、残すゾーンの一覧(呼ばれていなければ null)
            public void RetainZones(ICollection<string> liveZoneIds) => Retained = liveZoneIds.ToArray();
            public string Settled;      // 最後に渡された、操作の終わったゾーン
            public SelectionCache.DecisionNote SettledBy;   // そのとき確定した選択の材料
            public void KeepNewest(string zoneId, SelectionCache.DecisionNote used) {
                Settled = zoneId;
                SettledBy = used;
            }
            public void AddRef() => System.Threading.Interlocked.Increment(ref _refs);
            public void Dispose() => System.Threading.Interlocked.Decrement(ref _refs);
        }

        private static void WaitUntil(Func<bool> cond, string what) {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond()) {
                Check.True(sw.ElapsedMilliseconds < 20000, what);
                System.Threading.Thread.Sleep(2);
            }
        }

        // gate が開くまで作り終えない代用の構築。作った数を数える。
        private sealed class GatedBuild {
            public readonly System.Threading.ManualResetEventSlim Gate = new System.Threading.ManualResetEventSlim(false);
            public int Built;
            public FakeScene Scene;
            public FakeScene Build(int w, int h) {
                System.Threading.Interlocked.Increment(ref Built);
                Gate.Wait();
                Scene = new FakeScene(w, h);
                return Scene;
            }
        }

        public static void SelectionCacheScene_AcquireWaitsForThePrefetchAndDoesNotBuildTwice() {
            using (var c = new SelectionCache()) {
                var g = new GatedBuild();
                Check.True(c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "作り始める");
                Check.True(c.IsBuildingScene(4, 3), "作っている途中");
                Check.True(!c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "作っている間は重ねて作り始めない");
                Check.True(!c.HasScene(4, 3), "出来るまでは持たない");
                FakeScene got = null;
                int ownBuilds = 0;
                var t = new System.Threading.Thread(() => got = c.AcquireScene(4, 3, () => { ownBuilds++; return new FakeScene(4, 3); }));
                t.Start();
                System.Threading.Thread.Sleep(50);
                Check.True(got == null, "作りかけを待っている(自分では作らない)");
                g.Gate.Set();
                t.Join();
                Check.True(ReferenceEquals(got, g.Scene), "先読みの地図をそのまま使う");
                Check.Equal(0, ownBuilds, "重複して作らない");
                Check.Equal(1, g.Built, "作ったのは 1 回");
                Check.True(c.HasScene(4, 3) && !c.IsBuildingScene(4, 3), "出来た地図をキャッシュが持つ");
                Check.True(!c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "持っていれば作り始めない");
                got.Dispose();
                Check.True(!g.Scene.Disposed, "キャッシュの持ち分が残る");
            }
            // Dispose で手放す(上の using の後)ことは別の場面で見る。
        }

        public static void SelectionCacheScene_RetainOnlyReachesTheScene() {
            using (var c = new SelectionCache()) {
                c.RetainOnly(new[] { "a" });   // 地図が無くても落ちない
                c.SettleZone("a", null);
                var got = c.AcquireScene(4, 3, () => new FakeScene(4, 3));
                c.RetainOnly(new[] { "a", "b" });   // 選択の項目が 1 つも無くても、地図には伝える
                Check.True(got.Retained != null && got.Retained.SequenceEqual(new[] { "a", "b" }), "残すゾーンを地図へ伝える");
                var used = new FakeDecision { What = "a" };
                c.SettleZone("a", used);
                Check.True(got.Settled == "a" && ReferenceEquals(used, got.SettledBy), "操作の終わったゾーンと、確定した選択の材料を地図へ伝える");
                got.Dispose();
            }
        }

        public static void SelectionCacheScene_ClearDuringBuildDropsTheStaleScene() {
            using (var c = new SelectionCache()) {
                var g = new GatedBuild();
                Check.True(c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "作り始める");
                c.Clear();   // 原本が替わった
                Check.True(!c.IsBuildingScene(4, 3), "Clear で作りかけを外す");
                g.Gate.Set();
                WaitUntil(() => g.Scene != null && g.Scene.Disposed, "古い画素の地図を手放す");
                Check.True(!c.HasScene(4, 3), "古い画素の地図を新しい原本に使わない");
                // 新しい原本では作り直せる。
                var g2 = new GatedBuild();
                g2.Gate.Set();
                Check.True(c.BeginSceneBuild(4, 3, () => g2.Build(4, 3)), "Clear の後は作り始められる");
                WaitUntil(() => c.HasScene(4, 3), "新しい地図を持つ");
            }
        }

        public static void SelectionCacheScene_WaiterFromBeforeTheClearDoesNotKeepItsScene() {
            using (var c = new SelectionCache()) {
                var g = new GatedBuild();
                Check.True(c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "作り始める");
                FakeScene got = null, own = null;
                var t = new System.Threading.Thread(() => got = c.AcquireScene(4, 3, () => own = new FakeScene(4, 3)));
                t.Start();
                System.Threading.Thread.Sleep(50);
                c.Clear();   // 作りかけを待っている間に、原本が替わった
                g.Gate.Set();
                t.Join();
                Check.True(own != null && ReferenceEquals(got, own), "古い計算は、自分の画素で作った地図を使う");
                Check.True(!c.HasScene(4, 3), "その地図を新しい原本のものとして持たない");
                got.Dispose();
                Check.True(own.Disposed, "使い終わったら手放される");
            }
        }

        public static void SelectionCacheScene_CancelledRunNeitherKeepsNorWaits() {
            using (var c = new SelectionCache())
            using (var cts = new System.Threading.CancellationTokenSource()) {
                // 取り消し → Clear の後で、古い計算が地図を取りに来た(世代では見分けられない)。
                cts.Cancel();
                c.Clear();
                var late = c.AcquireScene(4, 3, () => new FakeScene(4, 3), cts.Token);
                Check.True(!c.HasScene(4, 3), "取り消した計算の地図は持たない");
                late.Dispose();
                Check.True(late.Disposed, "使い終わったら手放される");

                var g = new GatedBuild();
                Check.True(c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "作り始める");
                bool stopped = false;
                try {
                    c.AcquireScene(4, 3, () => new FakeScene(4, 3), cts.Token);
                } catch (OperationCanceledException) {
                    stopped = true;
                }
                Check.True(stopped, "取り消した計算は、作りかけを待たない");
                g.Gate.Set();
                WaitUntil(() => c.HasScene(4, 3), "先読みは続き、出来た地図を持つ");
            }
        }

        public static void SelectionCacheScene_DisposeDuringBuildReleasesTheScene() {
            var c = new SelectionCache();
            var g = new GatedBuild();
            Check.True(c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "作り始める");
            c.Dispose();
            g.Gate.Set();
            WaitUntil(() => g.Scene != null && g.Scene.Disposed, "窓を閉じた後に出来た地図を手放す");
            Check.True(!c.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "破棄した後は作り始めない");
        }

        public static void SelectionCacheScene_FlowCacheBorrowsAnInFlightSceneWithoutBlocking() {
            using (var donor = new SelectionCache())
            using (var flow = new SelectionCache()) {
                var g = new GatedBuild();
                Check.True(donor.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "塗る側が作り始める");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                flow.ShareSceneFrom(donor, 4, 3);   // メインスレッド: 待たずに約束だけ
                Check.True(sw.ElapsedMilliseconds < 1000, "借りる約束で待たない");
                Check.True(!flow.HasScene(4, 3), "まだ持たない");
                FakeScene got = null;
                int ownBuilds = 0;
                var t = new System.Threading.Thread(() => got = flow.AcquireScene(4, 3, () => { ownBuilds++; return new FakeScene(4, 3); }));
                t.Start();
                System.Threading.Thread.Sleep(50);
                Check.True(got == null, "流れが地図を要る時点(ワーカー)で待つ");
                g.Gate.Set();
                t.Join();
                Check.True(ReferenceEquals(got, g.Scene), "塗る側の地図を借りて使う");
                Check.Equal(0, ownBuilds, "流れも重複して作らない");
                Check.Equal(1, g.Built, "作ったのは 1 回");
                got.Dispose();
                Check.True(!g.Scene.Disposed, "塗る側の持ち分が残る");
            }
        }

        public static void SelectionCacheScene_BorrowedPromiseFallsBackToBuildingWhenTheDonorIsCleared() {
            using (var donor = new SelectionCache())
            using (var flow = new SelectionCache()) {
                var g = new GatedBuild();
                Check.True(donor.BeginSceneBuild(4, 3, () => g.Build(4, 3)), "塗る側が作り始める");
                flow.ShareSceneFrom(donor, 4, 3);
                donor.Clear();   // 待つ間に原本が替わった
                g.Gate.Set();
                int ownBuilds = 0;
                var got = flow.AcquireScene(4, 3, () => { ownBuilds++; return new FakeScene(4, 3); });
                Check.Equal(1, ownBuilds, "借りられなければ自分の画素で作る(古い地図を使わない)");
                Check.True(!ReferenceEquals(got, g.Scene), "古い地図を使わない");
                got.Dispose();
            }
        }

        // ─────────────── UV の地図: 作る間も 2 バイトで持つ道(UvChartMap.BuildBaked) ───────────────
        // BuildBaked は、島が 65535 未満ならラスタと距離を 2 バイトで持って描き・にじみ代を割り当てる。結果(各画素の持ち主・
        // 半径の外を落とすこと・同じ距離のときの持ち主の決まり方)が、4 バイトの道(Build → AssignPaddingBaked)と、
        // 焼き込まない道(Build → AssignPadding してから同じ半径で引く)のどちらとも全画素で同じことを見る。

        // 離れた三角形・辺を共有する四角・大きく重なる三角形を混ぜる(同じ距離の取り合いと、後の三角形が勝つ所を作る)。
        // UV は 0..1 の外へ少しはみ出させ、メッシュの 1 つには Tiling / Offset を掛ける。
        private static List<UvChartSource> UvRandomSources(int seed, int meshes, int perMesh) {
            var rng = new Random(seed);
            float R(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
            var sources = new List<UvChartSource>();
            for (int s = 0; s < meshes; s++) {
                var uv = new List<UnityEngine.Vector2>();
                var tris = new List<int>();
                for (int k = 0; k < perMesh; k++) {
                    float cx = R(-0.05f, 1.05f), cy = R(-0.05f, 1.05f), r = R(0.005f, k % 7 == 0 ? 0.3f : 0.08f);
                    int b = uv.Count;
                    if (k % 2 == 0) {
                        uv.Add(new UnityEngine.Vector2(cx - r, cy - r));
                        uv.Add(new UnityEngine.Vector2(cx + r, cy - r));
                        uv.Add(new UnityEngine.Vector2(cx + r, cy + r));
                        uv.Add(new UnityEngine.Vector2(cx - r, cy + r));
                        tris.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                    } else {
                        uv.Add(new UnityEngine.Vector2(cx, cy + r));
                        uv.Add(new UnityEngine.Vector2(cx - r, cy - r));
                        uv.Add(new UnityEngine.Vector2(cx + R(0f, r), cy - r));
                        tris.AddRange(new[] { b, b + 1, b + 2 });
                    }
                }
                sources.Add(new UvChartSource {
                    name = "s" + s,
                    uv = uv.ToArray(),
                    triangles = tris.ToArray(),
                    scale = s == 1 ? new UnityEngine.Vector2(0.5f, 0.5f) : UnityEngine.Vector2.one,
                    offset = s == 1 ? new UnityEngine.Vector2(0.25f, 0.5f) : UnityEngine.Vector2.zero,
                });
            }
            return sources;
        }

        // ポインタを読むのはここだけ(テストのメソッドには unsafe を付けない。BytesOf の説明)。
        private static unsafe bool UvHasNoFourByteArrays(UvChartMap m) =>
            m.Raster == null && m.Owner == null && m.OwnerDistance == null;

        private static bool[] UvTake(NativeBools mask) {
            var array = mask.ToArray();
            mask.Release();
            return array;
        }

        // 3 つの地図が、範囲の外を含む全画素の持ち主と、いくつかのマスクで同じか。
        private static void UvCheckSame(UvChartMap full, UvChartMap baked, UvChartMap fast, int w, int h, int radius,
            string what) {
            Check.Equal(full.ChartCount, fast.ChartCount, what + ": 島の数");
            Check.True(full.ChartSource.SequenceEqual(fast.ChartSource), what + ": 島 → メッシュの対応が違う");
            int owned = 0, padded = 0;
            for (int y = -1; y <= h; y++) {
                for (int x = -1; x <= w; x++) {
                    int want = full.ChartAt(x, y, radius);
                    int viaInt = baked.ChartAt(x, y, radius);
                    int via16 = fast.ChartAt(x, y, radius);
                    if (want != viaInt || want != via16) {
                        throw new Exception($"{what}: ({x}, {y}) の持ち主 焼き込まない {want} / 4 バイト {viaInt} / 2 バイト {via16}");
                    }
                    if (want >= 0) {
                        owned++;
                        if (full.ChartAt(x, y, 0) < 0) {
                            padded++;
                        }
                    }
                }
            }
            Check.True(owned > 0, what + ": 持ち主のある画素が無い(テストの前提)");
            if (radius > 0) {
                Check.True(padded > 0, what + ": にじみ代で割り当てた画素が無い(テストの前提)");
            }
            Func<int, bool>[] selects = { c => c == 0, c => c % 2 == 1, c => true };
            foreach (var sel in selects) {
                var want = UvTake(full.MaskOf(sel, radius));
                Check.True(want.SequenceEqual(UvTake(fast.MaskOf(sel, radius))), what + ": MaskOf が違う");
            }
            Check.True(UvTake(full.ExcludeOtherSources(new[] { 1 }, radius))
                    .SequenceEqual(UvTake(fast.ExcludeOtherSources(new[] { 1 }, radius))),
                what + ": ExcludeOtherSources が違う");
        }

        public static void UvChart_BuildBakedMatchesFourByteAndUnbakedPaths() {
            var cases = new (int w, int h, int seed, int radius)[] {
                (200, 150, 1, -1), (200, 150, 2, 0), (97, 61, 3, 3), (256, 256, 4, 20), (333, 517, 5, -1),
                (640, 9, 7, 100), (64, 64, 8, 70000),
            };
            long beforeOther = IrocaNativeMemory.LiveBytesOf(NativeUsage.Other);
            long beforeWork = IrocaNativeMemory.LiveBytesOf(NativeUsage.Work);
            int saved = CoreParallelism.Override;
            try {
                foreach (var (w, h, seed, r) in cases) {
                    var sources = UvRandomSources(seed, 3, 40);
                    int radius = r < 0 ? UvChartMap.DefaultPaddingRadiusFor(w, h) : r;
                    using var full = UvChartMap.Build(w, h, sources);
                    full.AssignPadding();
                    using var baked = UvChartMap.Build(w, h, sources);
                    baked.AssignPaddingBaked(radius);
                    // 並列度を変えても同じ(列パスの帯の分け方が変わる)。
                    foreach (int degree in s_copyDegrees) {
                        CoreParallelism.Override = degree;
                        using var fast = r < 0
                            ? UvChartMap.BuildBaked(w, h, sources)
                            : UvChartMap.BuildBaked(w, h, sources, radius);
                        Check.True(UvHasNoFourByteArrays(fast), $"{w}x{h}: 2 バイトの道で 4 バイトの配列が残っている");
                        UvCheckSame(full, baked, fast, w, h, radius, $"{w}x{h} seed {seed} 半径 {radius} 並列度 {degree}");
                        bool rejected = false;
                        try {
                            fast.ChartAt(0, 0, radius + 1);
                        } catch (InvalidOperationException) {
                            rejected = true;
                        }
                        Check.True(rejected, $"{w}x{h}: 焼き込んだのと別の半径で引けた");
                    }
                }
            } finally {
                CoreParallelism.Override = saved;
            }
            Check.Equal(beforeOther, IrocaNativeMemory.LiveBytesOf(NativeUsage.Other), "地図の領域が残っている");
            Check.Equal(beforeWork, IrocaNativeMemory.LiveBytesOf(NativeUsage.Work), "距離の領域が残っている");
        }

        public static void UvChart_BuildBakedPeakIsFourBytesPerPixel() {
            // 作る間の山: 2 バイトのラスタ(Other。そのまま常駐する持ち主になる)と 2 バイトの距離(Work)だけ。
            // 4 バイトの道は 4 バイトのラスタ + 4 バイトの距離(1 画素 8 バイト)。
            const int W = 512, H = 384;
            var sources = UvRandomSources(9, 3, 40);
            long px = (long)W * H;
            IrocaNativeMemory.ResetPeaks();
            long other0 = IrocaNativeMemory.LiveBytesOf(NativeUsage.Other);
            long work0 = IrocaNativeMemory.LiveBytesOf(NativeUsage.Work);
            using (var fast = UvChartMap.BuildBaked(W, H, sources)) {
                Check.Equal(px * sizeof(ushort), IrocaNativeMemory.PeakBytesOf(NativeUsage.Other) - other0, "ラスタの山");
                Check.Equal(px * sizeof(ushort), IrocaNativeMemory.PeakBytesOf(NativeUsage.Work) - work0, "距離の山");
                Check.Equal(px * sizeof(ushort), IrocaNativeMemory.LiveBytesOf(NativeUsage.Other) - other0, "常駐");
                Check.Equal(work0, IrocaNativeMemory.LiveBytesOf(NativeUsage.Work), "距離を返していない");
            }
            Check.Equal(other0, IrocaNativeMemory.LiveBytesOf(NativeUsage.Other), "地図を返していない");
        }

        public static void UvChart_BuildBakedWithTooManyChartsKeepsFourBytes() {
            // 島が 65535 以上なら 2 バイトに収まらないので、4 バイトの道(Build → AssignPaddingBaked)と同じ。
            const int W = 600, H = 600, Side = 260;   // 260² = 67,600 個の離れた三角形 = 67,600 個の島
            var uv = new UnityEngine.Vector2[Side * Side * 3];
            var tris = new int[Side * Side * 3];
            float cell = 1f / Side;
            for (int gy = 0; gy < Side; gy++) {
                for (int gx = 0; gx < Side; gx++) {
                    int b = (gy * Side + gx) * 3;
                    float x = gx * cell, y = gy * cell;
                    uv[b] = new UnityEngine.Vector2(x + 0.1f * cell, y + 0.1f * cell);
                    uv[b + 1] = new UnityEngine.Vector2(x + 0.9f * cell, y + 0.1f * cell);
                    uv[b + 2] = new UnityEngine.Vector2(x + 0.1f * cell, y + 0.9f * cell);
                    tris[b] = b;
                    tris[b + 1] = b + 1;
                    tris[b + 2] = b + 2;
                }
            }
            var sources = new List<UvChartSource> {
                new UvChartSource { name = "many", uv = uv, triangles = tris },
                new UvChartSource { name = "one", uv = new[] { new UnityEngine.Vector2(0f, 0f), new UnityEngine.Vector2(0.01f, 0f), new UnityEngine.Vector2(0f, 0.01f) }, triangles = new[] { 0, 1, 2 } },
            };
            int radius = UvChartMap.DefaultPaddingRadiusFor(W, H);
            using var full = UvChartMap.Build(W, H, sources);
            Check.True(full.ChartCount >= ushort.MaxValue, "テストの前提: 島が 65535 以上");
            full.AssignPadding();
            using var baked = UvChartMap.Build(W, H, sources);
            baked.AssignPaddingBaked(radius);
            long other0 = IrocaNativeMemory.LiveBytesOf(NativeUsage.Other);
            using var fast = UvChartMap.BuildBaked(W, H, sources);
            Check.Equal((long)W * H * sizeof(int), IrocaNativeMemory.LiveBytesOf(NativeUsage.Other) - other0,
                "島が多い地図が 4 バイトのままでない");
            UvCheckSame(full, baked, fast, W, H, radius, "島 67,601 個");
        }

        // ─────────────── 近くの領域の一覧(NearRegionLists) ───────────────
        // 詰めた一覧が、定義どおりの素朴な探索(なだらかな接触だけを伝う・色の箱の隙間が打ち切りの幅より小さい・番号の昇順)と同じこと。
        // 作る順・並列度・分けて頼む(要る領域を少しずつ増やす)ことに依らないこと。番号の差が 1〜3 バイトになる並びを含むこと。

        private static void NearGraph(int seed, int n, out int[] min, out int[] max, out int[] start, out int[] neighbors, out bool[] soft) {
            var rng = new Random(seed);
            var links = new List<(int to, bool soft)>[n + 1];
            min = new int[n + 1];
            max = new int[n + 1];
            for (int r = 1; r <= n; r++) {
                links[r] = new List<(int, bool)>();
                for (int shift = 0; shift < 24; shift += 8) {
                    // 半分は番号に沿ってなだらかに変わる色(長い一覧ができる)、半分は散らばった色。
                    // 4 つに 1 つは、色の箱が番号の近いものと同じ(中身が同じ一覧ができる)。
                    int c = r % 2 == 0 ? 40 + (r * 60 / n) : rng.Next(256), d = r % 4 == 0 ? 2 : rng.Next(6);
                    min[r] |= Math.Max(0, c - d) << shift;
                    max[r] |= Math.Min(255, c + d) << shift;
                }
            }
            void Link(int a, int b, bool isSoft) {
                if (a != b && a >= 1 && b >= 1 && a <= n && b <= n && !links[a].Exists(l => l.to == b)) {
                    links[a].Add((b, isSoft));
                    links[b].Add((a, isSoft));
                }
            }
            for (int r = 2; r <= n; r += 2) {
                Link(r, r + 2, rng.Next(50) != 0);
                Link(r, 1 + rng.Next(n), rng.Next(3) != 0);     // 遠い番号へのつながり(差の大きい一覧)
                Link(r + 1, 1 + rng.Next(n), rng.Next(3) != 0);
            }
            start = new int[n + 2];
            for (int r = 1; r <= n; r++) {
                start[r + 1] = start[r] + links[r].Count;
            }
            neighbors = links.Skip(1).SelectMany(l => l.Select(x => x.to)).ToArray();
            soft = links.Skip(1).SelectMany(l => l.Select(x => x.soft)).ToArray();
        }

        // 接触を 1 周ずつ伝い、合わせて most 個を超える周の手前で止める(最初の 1 周は、いつも載せる)。
        private static int[] NearBySearch(int origin, int[] min, int[] max, int[] start, int[] neighbors, bool[] soft, double reach, int most) {
            var seen = new HashSet<int> { origin };
            var ring = new List<int> { origin };
            for (int step = 1; ring.Count > 0; step++) {
                var next = new HashSet<int>();
                foreach (int at in ring) {
                    for (int k = start[at]; k < start[at + 1]; k++) {
                        int nb = neighbors[k], gap = 0;
                        for (int shift = 0; shift < 24; shift += 8) {
                            int loA = (min[origin] >> shift) & 255, hiA = (max[origin] >> shift) & 255, loB = (min[nb] >> shift) & 255, hiB = (max[nb] >> shift) & 255;
                            gap = Math.Max(gap, Math.Max(loA - hiB, loB - hiA));
                        }
                        if (soft[k] && gap < reach && !seen.Contains(nb)) {
                            next.Add(nb);
                        }
                    }
                }
                if (step > 1 && seen.Count + next.Count > most) {
                    break;
                }
                seen.UnionWith(next);
                ring = next.ToList();
            }
            return seen.OrderBy(r => r).ToArray();
        }

        public static void NearRegionLists_MatchPlainSearch() {
            // 少ない方は、どの一覧も上限に届かず、届く所の全部が載る。多い方は、上限で止まる。
            NearListsMatch(20000, out int longest, out _, out int cut, out int repeated);
            Check.True(cut == 0 && repeated > 0 && longest > 1000, $"テストの前提: 上限に届かない長い一覧({longest})と、同じ中身の一覧({repeated})を含む(上限で止まる一覧 {cut})");
            NearListsMatch(40000, out longest, out int widest, out cut, out _);
            Check.True(cut > 0 && longest > 1000 && widest >= 1 << 14, $"テストの前提: 上限で止まる一覧({cut})・長い一覧({longest})・3 バイトの差({widest})を含む");
        }

        private static void NearListsMatch(int N, out int longest, out int widest, out int cut, out int repeated) {
            const double Reach = 24.0;
            NearGraph(20261224, N, out var min, out var max, out var start, out var neighbors, out var soft);
            var rng = new Random(3);
            var few = new bool[N + 1];
            var more = new bool[N + 1];
            for (int k = 0; k < 60; k++) {
                few[1 + rng.Next(N)] = true;
            }
            few.CopyTo(more, 0);
            for (int k = 0; k < 200; k++) {
                more[1 + rng.Next(N)] = true;
            }
            longest = widest = cut = repeated = 0;
            foreach (int degree in new[] { 0, 1, 7 }) {
                int saved = CoreParallelism.Override;
                CoreParallelism.Override = degree;
                try {
                    var lists = new NearRegionLists(N, r => (min[r], max[r]), start, neighbors, k => soft[k], Reach, false);
                    lists.Ensure(few);
                    int origin = Array.IndexOf(few, true);
                    int[] early = lists.ToArray(origin);
                    lists.Ensure(more);
                    long bytes = lists.Bytes;
                    lists.Ensure(few);
                    Check.Equal(bytes, lists.Bytes, "作り終えた領域は作り直さない");
                    Check.True(early.SequenceEqual(lists.ToArray(origin)), "後から足しても、前の一覧は変わらない");
                    var marked = new bool[N + 1];
                    lists.MarkListed(few, marked);
                    var expected = new bool[N + 1];
                    for (int r = 1; r <= N; r++) {
                        if (!more[r]) {
                            continue;
                        }
                        int[] want = NearBySearch(r, min, max, start, neighbors, soft, Reach, lists.Most), got = lists.ToArray(r);
                        Check.True(want.SequenceEqual(got), $"並列度 {degree}: 領域 {r} の一覧が素朴な探索と同じ({want.Length} / {got.Length})");
                        Check.Equal(want.Length, lists.CountOf(r), "一覧の長さ");
                        cut += want.Length < NearBySearch(r, min, max, start, neighbors, soft, Reach, int.MaxValue).Length ? 1 : 0;
                        longest = Math.Max(longest, want.Length);
                        for (int k = 0; k < want.Length; k++) {
                            widest = Math.Max(widest, k == 0 ? want[0] : want[k] - want[k - 1]);
                            expected[want[k]] |= few[r];
                        }
                    }
                    Check.True(expected.SequenceEqual(marked), $"並列度 {degree}: 一覧に載っている領域の印");
                    // 中身が同じ一覧は 1 つだけ持つ(見分けが同じ ⇔ 中身が同じ)。
                    var byContent = new Dictionary<string, long>();
                    int made = 0;
                    for (int r = 1; r <= N; r++) {
                        if (more[r]) {
                            made++;
                            string content = string.Join(",", lists.ToArray(r));
                            if (!byContent.TryGetValue(content, out long identity)) {
                                byContent.Add(content, identity = lists.IdentityOf(r));
                            }
                            Check.Equal(identity, lists.IdentityOf(r), $"並列度 {degree}: 領域 {r} の一覧は、同じ中身のものと同じ置き場");
                        }
                    }
                    Check.Equal(byContent.Count, byContent.Values.Distinct().Count(), "中身が違う一覧は、見分けも違う");
                    repeated += made - byContent.Count;
                } finally {
                    CoreParallelism.Override = saved;
                }
            }
        }

        // ─────────────── 組の控え(SoftEdgePairMemo。(領域, 色) → (強さ, F)) ───────────────
        // 集めた鍵が全部引け、帯の外の領域・集めていない色は引けないこと(衝突の多い鍵の並びでも)。印の初期値(強さ = 符号ビット・F = 0)。
        // 組が多すぎれば空の控えになること。同じ組へ同時に同じ値を書いても割れないこと。

        // 画素の並び(領域・色)から控えを作る。ポインタを読むのはここだけ(テストのメソッドには unsafe を付けない)。
        private static unsafe SoftEdgePairMemo BuildPairs(bool[] listed, int[] labels, byte[] rgba, int w, int h, int maxPairs) {
            fixed (int* l = labels)
            fixed (byte* c = rgba) {
                return SoftEdgePairMemo.TryBuild(listed, new SoftEdgeRegion[1], 1.0, 1.0, l, c, w, h, maxPairs);
            }
        }

        private static unsafe uint BitsOfStrength(SoftEdgePairMemo m, int slot) => *(uint*)m.StrengthAt(slot);
        private static unsafe uint SourceOf(SoftEdgePairMemo m, int slot) => *m.SourceAt(slot);
        private static unsafe void WriteBoth(SoftEdgePairMemo m, int slot, float strength, uint source) {
            *m.StrengthAt(slot) = strength;
            *m.SourceAt(slot) = source;
        }

        // 領域 1..regions のうち、番号が 3 の倍数でないものが帯の升。色は、少ない色数(重なりを多く)と、広い色(衝突を多く)の混ぜ。
        private static void PairImage(int seed, int w, int h, int regions, out bool[] listed, out int[] labels, out byte[] rgba, out HashSet<long> inBandKeys, out HashSet<long> outBandKeys) {
            var rng = new Random(seed);
            listed = new bool[regions + 1];
            for (int r = 1; r <= regions; r++) {
                listed[r] = r % 3 != 0;
            }
            labels = new int[w * h];
            rgba = new byte[w * h * 4];
            inBandKeys = new HashSet<long>();
            outBandKeys = new HashSet<long>();
            for (int i = 0; i < labels.Length; i++) {
                int label = 1 + rng.Next(regions);
                bool few = rng.Next(4) != 0;
                int r = few ? rng.Next(6) * 40 : rng.Next(256), g = few ? rng.Next(6) * 40 : rng.Next(256), b = few ? rng.Next(4) * 60 : rng.Next(256);
                labels[i] = label;
                rgba[i * 4] = (byte)r; rgba[i * 4 + 1] = (byte)g; rgba[i * 4 + 2] = (byte)b; rgba[i * 4 + 3] = (byte)rng.Next(256);
                long key = SoftEdgePairMemo.KeyOf(label, r, g, b);
                if (listed[label]) {
                    inBandKeys.Add(key);
                } else {
                    outBandKeys.Add(key);
                }
            }
        }

        public static void PairMemo_FindsCollectedKeysOnly() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            foreach (int degree in new[] { 0, 1, 7 }) {
                int saved = CoreParallelism.Override;
                CoreParallelism.Override = degree;
                try {
                    PairImage(20261222 + degree, 211, 157, 60, out var listed, out var labels, out var rgba, out var inKeys, out var outKeys);
                    using var m = BuildPairs(listed, labels, rgba, 211, 157, 1 << 20);
                    Check.True(!m.IsEmpty, "控えが作れる");
                    Check.Equal(inKeys.Count, m.Count, $"並列度 {degree}: 組の数が、帯の升の画素の異なる (領域, 色) の数と同じ");
                    foreach (long key in inKeys) {
                        int slot = m.Find(key);
                        Check.True(slot >= 0, $"並列度 {degree}: 集めた鍵が引ける");
                        Check.Equal(0xFFFFFFFFu, BitsOfStrength(m, slot), "強さの初期値は印(全ビット 1)");
                        Check.Equal(0u, SourceOf(m, slot), "F の初期値は印(0)");
                    }
                    foreach (long key in outKeys) {
                        Check.True(m.Find(key) < 0, $"並列度 {degree}: 帯の外の領域の鍵は引けない");
                    }
                    var rng = new Random(7);
                    for (int t = 0; t < 2000; t++) {
                        long absent = SoftEdgePairMemo.KeyOf(1 + rng.Next(60), 255 - rng.Next(3), rng.Next(256), 255);
                        if (!inKeys.Contains(absent)) {
                            Check.True(m.Find(absent) < 0, "集めていない鍵は引けない");
                        }
                    }
                } finally {
                    CoreParallelism.Override = saved;
                }
            }
            Check.Equal(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection), "控えの領域が残っていない");
        }

        public static void PairMemo_TooManyPairsIsEmpty() {
            PairImage(11, 128, 128, 40, out var listed, out var labels, out var rgba, out var inKeys, out _);
            Check.True(inKeys.Count > 100, "テストの前提: 組が 100 より多い");
            using var tooMany = BuildPairs(listed, labels, rgba, 128, 128, inKeys.Count - 1);
            Check.True(tooMany.IsEmpty, "上限を 1 つ超える組は空の控え");
            Check.Equal(0L, tooMany.Bytes, "空の控えは領域を持たない");
            using var justFits = BuildPairs(listed, labels, rgba, 128, 128, inKeys.Count);
            Check.True(!justFits.IsEmpty, "上限ちょうどの組は作れる");
            using var none = BuildPairs(new bool[41], labels, rgba, 128, 128, 1000);
            Check.True(none.IsEmpty, "帯の升が無ければ空の控え");
            Check.Equal(0, SoftEdgePairMemo.MaxPairsFor(16), "表が 2 枠に満たなければ作らない");
            Check.True(SoftEdgePairMemo.MaxPairsFor(SoftEdgePairMemo.MaxTableBytes * 4) * (long)SoftEdgePairMemo.BytesPerSlot * 2 <= SoftEdgePairMemo.MaxTableBytes, "組の上限は表の上限に収まる");
        }

        public static void PairMemo_CollectsAgainWhenManyPairs() {
            // 最初に試す大きさ(26 万組)を超える帯は、上限の大きさで集め直す。
            PairImage(17, 900, 1500, 3000, out var listed, out var labels, out var rgba, out var inKeys, out _);
            Check.True(inKeys.Count > 1 << 18, $"テストの前提: 組が最初の大きさを超える({inKeys.Count})");
            using var m = BuildPairs(listed, labels, rgba, 900, 1500, inKeys.Count);
            Check.Equal(inKeys.Count, m.Count, "集め直した組の数");
            Check.True(inKeys.All(key => m.Find(key) >= 0), "集めた鍵が全部引ける");
        }

        public static void PairMemo_ConcurrentSameWritesAreWhole() {
            PairImage(5, 64, 64, 20, out var listed, out var labels, out var rgba, out var inKeys, out _);
            using var m = BuildPairs(listed, labels, rgba, 64, 64, 1 << 20);
            var keys = inKeys.ToArray();
            System.Threading.Tasks.Parallel.For(0, 8, t => {
                for (int k = 0; k < keys.Length; k++) {
                    int slot = m.Find(keys[k]);
                    WriteBoth(m, slot, (keys[k] & 0xFFFF) * 0.25f, SoftEdgePairMemo_Packed(keys[k]));
                }
            });
            foreach (long key in keys) {
                int slot = m.Find(key);
                Check.Equal((key & 0xFFFF) * 0.25f, BitConverter.UInt32BitsToSingle(BitsOfStrength(m, slot)), "強さが割れない");
                Check.Equal(SoftEdgePairMemo_Packed(key), SourceOf(m, slot), "F が割れない");
            }
        }

        private static uint SoftEdgePairMemo_Packed(long key) => 0x01000000u | (uint)(key & 0xFFFFFF);

        public static void PairMemo_MatchesByReferenceAndValue() {
            PairImage(3, 32, 32, 10, out var listed, out var labels, out var rgba, out _, out _);
            var near = new SoftEdgeRegion[4];
            unsafe {
                fixed (int* l = labels)
                fixed (byte* c = rgba) {
                    using var m = SoftEdgePairMemo.TryBuild(listed, near, 12.0, 1.5, l, c, 32, 32, 1 << 20);
                    Check.True(m.Matches(near, 12.0, 1.5, 32, 32), "同じ鍵");
                    Check.True(!m.Matches((SoftEdgeRegion[])near.Clone(), 12.0, 1.5, 32, 32), "別の値の表(同じ中身でも参照が違う)は別の鍵");
                    Check.True(!m.Matches(near, 12.5, 1.5, 32, 32), "幅が違えば別の鍵");
                    Check.True(!m.Matches(near, 12.0, 2.0, 32, 32), "倍率が違えば別の鍵");
                    Check.True(!m.Matches(near, 12.0, 1.5, 32, 33), "寸法が違えば別の鍵");
                    Check.True(m.IsOf(near) && !m.IsOf(new SoftEdgeRegion[4]), "どの帯の控えか");
                    m.AddRef();
                    m.Release();
                }
            }
        }
    }
}
