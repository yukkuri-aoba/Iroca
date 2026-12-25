// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// AI モデルのファイルの扱い。モデルと変換済みのキャッシュは全プロジェクト共有のフォルダ
    /// (<see cref="MaskSuggestBridge.ModelsDirectory"/>)にあるので、バージョンの違うプロジェクトや同時に開いた別の Unity と
    /// ぶつからないこと。本物のモデルと名前がぶつからないよう、置くファイルはテスト用の名前にして必ず片付ける。
    /// AI 統合アセンブリ(Sentis / Inference Engine)が無ければ、その部分は Ignore。
    /// </summary>
    public class MaskSuggestModelFilesTests {
        static string CacheDir => Path.Combine(MaskSuggestBridge.ModelsDirectory, "cache");

        // AI 統合アセンブリの内部なので名前で呼ぶ(名前を変えたらこのテストも直す)。
        static Type Repository() {
            var repo = Type.GetType("Iroca.SentisIntegration.SentisModelRepository, Iroca.SentisIntegration");
            if (repo == null) {
                Assert.Ignore("AI 統合アセンブリが無い（Sentis / Inference Engine 未導入）");
            }
            return repo;
        }

        static MethodInfo Method(Type t, string name) {
            var m = t.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(m, $"{t.Name}.{name} が見つからない（名前を変えたらこのテストも直す）");
            return m;
        }

        static string TestStem() => "iroca_test_" + Guid.NewGuid().ToString("N");

        [Test]
        public void OtherVersionCaches_OnlyLongUnusedOnesAreRemoved() {
            // バージョンの違うプロジェクト(Unity 2022 の Sentis と Unity 6 の Inference Engine など)は、それぞれのバージョンの
            // キャッシュを使う。行き来するたびに消し合わないよう、ほかのバージョンは長く使われていないものだけ消す。
            var sweep = Method(Repository(), "DeleteStaleCaches");
            Directory.CreateDirectory(CacheDir);
            string stem = TestStem();
            string F(string version) => Path.Combine(CacheDir, stem + "." + version + ".sentis");
            string mine = F("2.1.3"), recent = F("2.4.1"), unused = F("2.0.0");
            var all = new[] { mine, recent, unused };
            try {
                foreach (var f in all) {
                    File.WriteAllText(f, "x");
                }
                File.SetLastWriteTimeUtc(mine, DateTime.UtcNow.AddDays(-60));   // 自分のバージョンは古くても消さない
                File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddDays(-3));
                File.SetLastWriteTimeUtc(unused, DateTime.UtcNow.AddDays(-40));

                sweep.Invoke(null, new object[] { Path.Combine(MaskSuggestBridge.ModelsDirectory, stem + ".onnx"), mine });

                Assert.IsTrue(File.Exists(mine), "今の版のキャッシュを消した");
                Assert.IsTrue(File.Exists(recent), "最近ほかのプロジェクトが使った版のキャッシュを消した");
                Assert.IsFalse(File.Exists(unused), "長く使われていない版のキャッシュを消していない");
            } finally {
                foreach (var f in all) {
                    if (File.Exists(f)) {
                        File.Delete(f);
                    }
                }
            }
        }

        [Test]
        public void OnnxWithTheSameTimeButOtherContent_GetsAnotherCache() {
            // キャッシュが有効かを日時だけで見ていたので、ONNX を古い日時のまま置き直す(元の時刻のままコピーする)と、
            // 古い .sentis を使い続けた。キャッシュの名前に ONNX の中身の目印(SHA-256 の先頭 8 桁)を入れる。
            var cachePathFor = Method(Repository(), "CachePathFor");
            string dir = Path.Combine(Path.GetTempPath(), "iroca_onnx_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string onnx = Path.Combine(dir, TestStem() + ".onnx");
                var when = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                File.WriteAllBytes(onnx, new byte[] { 1, 2, 3, 4 });
                File.SetLastWriteTimeUtc(onnx, when);
                string first = (string)cachePathFor.Invoke(null, new object[] { onnx });

                File.WriteAllBytes(onnx, new byte[] { 1, 2, 3, 5 });   // 同じ大きさ・同じ時刻で中身だけ違う
                File.SetLastWriteTimeUtc(onnx, when);
                string other = (string)cachePathFor.Invoke(null, new object[] { onnx });
                Assert.AreNotEqual(first, other, "中身の違う ONNX が同じキャッシュを使う");

                // 中身が同じなら、時刻が変わっても同じキャッシュ(ダウンロードし直しても変換し直さない)。
                File.SetLastWriteTimeUtc(onnx, when.AddDays(3));
                Assert.AreEqual(other, (string)cachePathFor.Invoke(null, new object[] { onnx }));
                StringAssert.EndsWith(".sentis", other);
                StringAssert.StartsWith(Path.GetFileNameWithoutExtension(onnx) + ".", Path.GetFileName(other),
                    "キャッシュの名前は <stem>. で始める(版の違うキャッシュの掃除が同じ形で見つける)");
            } finally {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void PrefetchedContentTag_IsUsedOnlyWhileTheFileIsUnchanged() {
            // モデルの読み込みで一番重い中身の目印(SHA-256)は、ファイルがあると分かった時点で背景で計算しておき、
            // 読み込むときに受け取る。計算した後で同じ大きさ・同じ時刻のまま中身だけ書き換えられたら、受け取らずに
            // その場で計算し直す(取り違えると、別の中身から作った .sentis を使ってしまう)。
            var repo = Repository();
            var cachePathFor = Method(repo, "CachePathFor");
            var prefetch = Method(repo, "PrefetchContentTag");
            var pending = (System.Collections.IDictionary)repo
                .GetField("s_prefetchedTags", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            Assert.IsNotNull(pending, "s_prefetchedTags が見つからない（名前を変えたらこのテストも直す）");
            string dir = Path.Combine(Path.GetTempPath(), "iroca_onnx_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string onnx = Path.Combine(dir, TestStem() + ".onnx");
                var when = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                void Write(byte[] bytes) {
                    File.WriteAllBytes(onnx, bytes);
                    File.SetLastWriteTimeUtc(onnx, when);
                }
                string Prefetched() {
                    prefetch.Invoke(null, new object[] { onnx });
                    ((System.Threading.Tasks.Task)pending[onnx]).Wait();
                    string path = (string)cachePathFor.Invoke(null, new object[] { onnx });
                    Assert.IsFalse(pending.Contains(onnx), "先に計算した印を受け取った後も残っている（2 回目に古い印を使う）");
                    return path;
                }
                string Direct() => (string)cachePathFor.Invoke(null, new object[] { onnx });

                Write(new byte[] { 1, 2, 3, 4 });
                string first = Direct();
                Assert.AreEqual(first, Prefetched(), "先に計算した印が、その場で計算した印と違う");

                // 先に計算した後で、同じ大きさ・同じ時刻のまま中身だけ書き換える。
                prefetch.Invoke(null, new object[] { onnx });
                ((System.Threading.Tasks.Task)pending[onnx]).Wait();
                Write(new byte[] { 1, 2, 3, 5 });
                string afterRewrite = Direct();
                Assert.AreNotEqual(first, afterRewrite, "書き換える前に計算した印を使った");
                Assert.AreEqual(afterRewrite, Direct());

                // 見本(1MB)より大きいファイルでも、中身ごと置き換えたら見分ける(見本の塊の外だけが違うものは見分けないが、
                // 別のモデルへの置き換えでそうなることは無い)。
                var big = new byte[3 * 1024 * 1024];
                new System.Random(1).NextBytes(big);
                Write(big);
                string bigFirst = Direct();
                prefetch.Invoke(null, new object[] { onnx });
                ((System.Threading.Tasks.Task)pending[onnx]).Wait();
                new System.Random(2).NextBytes(big);
                Write(big);
                string bigAfter = Direct();
                Assert.AreNotEqual(bigFirst, bigAfter, "大きいファイルで、書き換える前に計算した印を使った");
                Assert.AreEqual(bigAfter, Prefetched());
            } finally {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void ContentTag_IsKeptAcrossReloads_OnlyWhileTheFileIsUnchanged() {
            // 同じ Unity の間は、目印をファイルの状態と組で覚え、再読み込みのたびに 44MB の全体を読み直さない。状態が違えば
            // 覚えた目印を使わず、中身の全体から計算し直す。覚えた目印を使ったかは、覚えた値を書き換えて見分ける。
            var repo = Repository();
            var cachePathFor = Method(repo, "CachePathFor");
            var prefetch = Method(repo, "PrefetchContentTag");
            var pending = (System.Collections.IDictionary)repo
                .GetField("s_prefetchedTags", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            Assert.IsNotNull(pending, "s_prefetchedTags が見つからない（名前を変えたらこのテストも直す）");
            string dir = Path.Combine(Path.GetTempPath(), "iroca_onnx_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string onnx = Path.Combine(dir, TestStem() + ".onnx");
            string key = (string)Method(repo, "SessionTagKey").Invoke(null, new object[] { onnx });
            try {
                var when = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var bytes = new byte[3 * 1024 * 1024];
                void Write(int seed) {
                    new System.Random(seed).NextBytes(bytes);
                    File.WriteAllBytes(onnx, bytes);
                    File.SetLastWriteTimeUtc(onnx, when);
                }
                string Prefetched() {
                    prefetch.Invoke(null, new object[] { onnx });
                    ((System.Threading.Tasks.Task)pending[onnx]).Wait();
                    return Path.GetFileName((string)cachePathFor.Invoke(null, new object[] { onnx }));
                }

                Write(1);
                string first = Prefetched();
                // 覚えるのはメインスレッドへ回してから(ほかの仕事が先に積まれていると 1 回では回り切らない)。
                for (int i = 0; i < 100 && SessionState.GetString(key, "") == ""; i++) {
                    PreviewJobMainThread.Drain();
                    System.Threading.Thread.Sleep(2);
                }
                string kept = SessionState.GetString(key, "");
                Assert.IsNotEmpty(kept, "計算した目印を覚えていない");
                StringAssert.Contains(kept.Split('|')[0], first, "計算した目印を覚えていない");
                SessionState.SetString(key, "0badf00d|" + kept.Split('|')[1]);
                StringAssert.Contains("0badf00d", Prefetched(), "ファイルが同じなのに、覚えた目印を使わない");

                Write(2);   // 同じ大きさ・同じ時刻で中身だけ違う
                string second = Prefetched();
                StringAssert.DoesNotContain("0badf00d", second, "ファイルが替わったのに、覚えた目印を使った");
                Assert.AreNotEqual(first, second);
            } finally {
                SessionState.EraseString(key);
                Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void LeftoverCacheTempFiles_OnlyOldOnesAreRemoved() {
            // キャッシュは一時ファイルに書いてから置き換える。保存中に落ちて残った一時ファイルだけを消し、
            // 別の Unity が今書いている一時ファイルは消さない。
            var sweep = Method(Repository(), "DeleteLeftoverTempCaches");
            Directory.CreateDirectory(CacheDir);
            string stem = TestStem();
            string writing = Path.Combine(CacheDir, stem + ".2.1.3.sentis.tmp.12345");
            string leftover = Path.Combine(CacheDir, stem + ".2.1.3.sentis.tmp.23456");
            var all = new[] { writing, leftover };
            try {
                foreach (var f in all) {
                    File.WriteAllText(f, "x");
                }
                File.SetLastWriteTimeUtc(leftover, DateTime.UtcNow.AddDays(-2));

                sweep.Invoke(null, new object[] { Path.Combine(MaskSuggestBridge.ModelsDirectory, stem + ".onnx") });

                Assert.IsTrue(File.Exists(writing), "書いている最中かもしれない一時ファイルを消した");
                Assert.IsFalse(File.Exists(leftover), "残った一時ファイルを消していない");
            } finally {
                foreach (var f in all) {
                    if (File.Exists(f)) {
                        File.Delete(f);
                    }
                }
            }
        }

        // いま動いていないプロセス ID(Windows の ID は 4 の倍数)。
        static int UnusedProcessId() {
            for (int pid = 4_000_000; pid > 0; pid -= 4) {
                try { using (System.Diagnostics.Process.GetProcessById(pid)) { } } catch (ArgumentException) { return pid; }
            }
            Assert.Inconclusive("使われていないプロセス ID が見つからない");
            return 0;
        }

        // 自分以外の、いま動いているプロセスの ID。
        static int OtherLiveProcessId() {
            int self = System.Diagnostics.Process.GetCurrentProcess().Id;
            foreach (var p in System.Diagnostics.Process.GetProcesses()) {
                using (p) {
                    try {
                        if (p.Id != self && !p.HasExited) {
                            return p.Id;
                        }
                    } catch { /* 権限で見られないプロセスは飛ばす */ }
                }
            }
            Assert.Inconclusive("ほかに動いているプロセスが見つからない");
            return 0;
        }

        [Test]
        public void LeftoverDownloads_OnlyThoseOfGoneUnitiesAreRemoved() {
            // ダウンロードの途中で Unity が落ちると、途中までのファイル(<モデル>.download.<プロセス ID>)が残る。
            // 次に始めるときに、持ち主の Unity がもう動いていないもの(と 1 日以上前のもの)だけを消す。
            string dir = MaskSuggestBridge.ModelsDirectory;
            Directory.CreateDirectory(dir);
            string F(int pid) => Path.Combine(dir, MaskSuggestBridge.EncoderFileName + ".download." + pid);
            int live = OtherLiveProcessId();
            string ofGone = F(UnusedProcessId());
            string ofSelf = F(System.Diagnostics.Process.GetCurrentProcess().Id);
            string ofLive = F(live);
            var all = new[] { ofGone, ofSelf, ofLive };
            try {
                foreach (var f in all) {
                    File.WriteAllText(f, "x");
                }

                MaskSuggestModelDownload.DeleteLeftoverDownloads();

                Assert.IsFalse(File.Exists(ofGone), "落ちた Unity の途中のファイルを消していない");
                Assert.IsTrue(File.Exists(ofSelf), "自分のダウンロード中のファイルを消した");
                Assert.IsTrue(File.Exists(ofLive), "別の Unity がダウンロード中のファイルを消した");

                // プロセス ID は使い回されるので、1 日以上前のものは持ち主が動いていても消す。
                File.SetLastWriteTimeUtc(ofLive, DateTime.UtcNow.AddDays(-2));
                MaskSuggestModelDownload.DeleteLeftoverDownloads();
                Assert.IsFalse(File.Exists(ofLive), "1 日以上前の途中のファイルを消していない");
            } finally {
                foreach (var f in all) {
                    if (File.Exists(f)) {
                        File.Delete(f);
                    }
                }
            }
        }

        [Test]
        public void LegacyFolderCleanup_AlsoRemovesTheCacheSubfolder() {
            // 共有の置き場へ移した後、プロジェクト内の旧フォルダのモデルは消していたが、変換キャッシュは旧フォルダの直下しか
            // 見ておらず、その下の cache フォルダ(今の置き場と同じ形)の .sentis と、空になった cache・旧フォルダが残っていた。
            string encStem = Path.GetFileNameWithoutExtension(MaskSuggestBridge.EncoderFileName);
            string decStem = Path.GetFileNameWithoutExtension(MaskSuggestBridge.DecoderFileName);
            string legacy = Path.Combine(Path.GetTempPath(), TestStem());
            string cache = Path.Combine(legacy, "cache");
            try {
                Directory.CreateDirectory(cache);
                var ours = new[] {
                    Path.Combine(legacy, MaskSuggestBridge.EncoderFileName),
                    Path.Combine(legacy, MaskSuggestBridge.DecoderFileName),
                    Path.Combine(legacy, encStem + ".2.1.3.sentis"),
                    Path.Combine(cache, encStem + ".2.1.3.0123abcd.sentis"),
                    Path.Combine(cache, decStem + ".2.1.3.0123abcd.sentis"),
                    Path.Combine(cache, decStem + ".2.1.3.0123abcd.sentis.tmp.12345"),
                };
                foreach (var f in ours) {
                    File.WriteAllText(f, "x");
                }
                string others = Path.Combine(cache, "other.txt");
                File.WriteAllText(others, "x");

                MaskSuggestBridge.DeleteLegacyModels(legacy);

                foreach (var f in ours) {
                    Assert.IsFalse(File.Exists(f), "旧フォルダのモデル・変換キャッシュが残っている: " + f);
                }
                Assert.IsTrue(File.Exists(others), "いろかのものでないファイルを消した");
                Assert.IsTrue(Directory.Exists(cache), "ほかのファイルが残っているフォルダを消した");

                // ほかのファイルが無ければ、空になった cache と旧フォルダも消える。
                File.Delete(others);
                File.WriteAllText(ours[3], "x");
                MaskSuggestBridge.DeleteLegacyModels(legacy);
                Assert.IsFalse(Directory.Exists(cache), "空になった cache フォルダが残っている");
                Assert.IsFalse(Directory.Exists(legacy), "空になった旧フォルダが残っている");
            } finally {
                if (Directory.Exists(legacy)) {
                    Directory.Delete(legacy, true);
                }
            }
        }

        [Test]
        public void CheckingModelFiles_DoesNotLoadTheModels() {
            // いろかのウィンドウは描くたびに(コンパイルや Play の開始の後も)モデルがあるかを見る。見るのは
            // ファイルがあるかだけで、読み込みは使うときまでしない(以前はここで読み込み、そのたびに
            // 進捗バーが出てエディタが止まっていた)。読み込んでいなくても準備済みとして扱う。
            var t = Type.GetType("Iroca.SentisIntegration.SentisMaskSuggestService, Iroca.SentisIntegration");
            if (t == null) {
                Assert.Ignore("AI 統合アセンブリが無い（Sentis / Inference Engine 未導入）");
            }
            if (!MaskSuggestBridge.ModelFilesPresent) {
                Assert.Ignore("AI モデルが未配置");
            }
            // 共有のサービスは読み込み済みのことがあるので、作りたての別のサービスで見る。
            var svc = (IMaskSuggestService)Activator.CreateInstance(t, nonPublic: true);
            var loaded = t.GetField("_modelsLoaded", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(loaded, "_modelsLoaded が見つからない（名前を変えたらこのテストも直す）");
            var shared = MaskSuggestBridge.Service;
            try {
                Assert.AreEqual(MaskSuggestPhase.NoModel, svc.Phase);
                svc.RefreshModelFiles();
                Assert.AreEqual(MaskSuggestPhase.NotLoaded, svc.Phase, "モデルがあるのに置いていない扱いのまま");
                Assert.IsFalse((bool)loaded.GetValue(svc), "ファイルを確かめただけで読み込んだ");

                MaskSuggestBridge.Service = svc;
                Assert.IsTrue(MaskSuggestSection.ToolReady, "読み込む前だと右クリックの AI の項目が使えない表示になる");
            } finally {
                MaskSuggestBridge.Service = shared;
            }
        }

        [Test]
        public void OnnxImporterConflicts_CountOnlyOtherPackages() {
            // AI の導入で入る Sentis は、Barracuda など .onnx を取り込む別のパッケージとぶつかる。導入の前に
            // 知らせるのはそういう別のパッケージだけで、差し替えになる同じ名前の Sentis は数えない。
            var owners = MaskSuggestInstall.OnnxImporterOwners();
            if (MaskSuggestBridge.Available) {
                Assert.IsTrue(owners.ContainsKey(MaskSuggestInstall.SentisPackageId),
                    ".onnx を取り込む Sentis の取り込みを見つけられていない（探し方が壊れている）");
            }
            var conflicts = MaskSuggestInstall.OnnxImporterConflicts();
            int others = 0;
            foreach (var owner in owners) {
                if (owner.Key != MaskSuggestInstall.SentisPackageId) {
                    others++;
                }
            }
            Assert.AreEqual(others, conflicts.Count, string.Join(", ", conflicts));
            foreach (var c in conflicts) {
                StringAssert.DoesNotContain("(" + MaskSuggestInstall.SentisPackageId + ")", c);
            }
        }

        [Test]
        public void CacheOpenedByAnotherReader_IsLoadedWithoutConverting() {
            // 別の Unity が同じキャッシュを読んでいる最中でも、こちらも読める(以前は開けずに
            // 「壊れたキャッシュ」として消し、ONNX から変換し直していた)。小さいデコーダーで見る。
            var repo = Repository();
            if (!MaskSuggestBridge.ModelFilesPresent) {
                Assert.Ignore("AI モデルが未配置");
            }
            string onnx = (string)repo.GetProperty("DecoderOnnxPath", BindingFlags.Public | BindingFlags.Static).GetValue(null);
            string cache = (string)Method(repo, "CachePathFor").Invoke(null, new object[] { onnx });
            if (!File.Exists(cache)) {
                Assert.Ignore("この版・このモデルの変換済みキャッシュがまだ無い（AI を一度使ってから回す）");
            }

            var warnings = new List<string>();
            Application.LogCallback onLog = (condition, _, type) => {
                if (type == LogType.Warning && condition.StartsWith("[Iroca]", StringComparison.Ordinal)) {
                    warnings.Add(condition);
                }
            };
            Application.logMessageReceived += onLog;
            try {
                using (new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    var args = new object[] { onnx, null };
                    var model = Method(repo, "LoadOrConvert").Invoke(null, args);
                    Assert.IsNotNull(model, $"読み込めなかった: {args[1]}");
                }
            } finally {
                Application.logMessageReceived -= onLog;
            }
            CollectionAssert.IsEmpty(warnings, "キャッシュを使えずに変換し直した");
            Assert.IsTrue(File.Exists(cache), "キャッシュを消した");
        }
    }
}
