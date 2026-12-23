// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Iroca.EditorTests {
    /// <summary>
    /// PNG の読み込みのファザー(本物の Mono の上。.NET の上のファザーが見つけられない、Mono の DeflateStream の例外の違いで漏れる経路を見る)。
    /// IROCA_FUZZ_PNG_DIR(IROCA_REPO からの相対パスでもよい)のフォルダにある <c>s&lt;シード&gt;.png</c> を 1 件ずつ読む
    /// (フォルダは dev_safe/scripts/fuzz/editor_fuzz.py が nf_png.py で作る。<c>s&lt;シード&gt;.png.exp</c> があれば期待も照合する:
    /// 先頭 'N' = 必ず null、'P' + int 幅 + int 高さ + RGBA(行 0 = 下端)= 同じ画素)。カテゴリ Fuzz。環境変数が無ければ Ignore。
    /// <para>
    /// 検査する決まり(根拠: PngFileDecoder.TryDecode の説明・PngFileDecoderTests・TextureIOTests): (a) 例外は、ファイルを開けない・読めないときの
    /// IOException と取り消し(OperationCanceledException)だけ。ファイルは開けるので、何か出たら発見。壊れたデータ・扱わない形式は null。
    /// (b) TryDecode が成功したら、LoadImage と寸法・画素がバイト一致(LoadImage が読めないものを TryDecode が読んだら「観察」: LoadImage は
    /// 仕様の外の PNG にも寛容・厳格のどちらもありうるので、決まりにしない)。(c) null のあと、読み込みの関数(TextureIO.DecodeSourceFile)は
    /// LoadImage に回って落ちない。(d) ヒープの外の画素を返す(読み終えた・取り消した後に残さない)。
    /// </para>
    /// </summary>
    [Category("Fuzz")]
    public class FuzzPngTests {
        private const string Target = "png";
        public const string DirVar = "IROCA_FUZZ_PNG_DIR";

        [Test, Timeout(2700000)]
        public void Fuzz_PngFiles() {
            string dirEnv = Environment.GetEnvironmentVariable(DirVar);
            string targets = Environment.GetEnvironmentVariable(FuzzEnv.TargetsVar);
            if (string.IsNullOrWhiteSpace(dirEnv)
                || (!string.IsNullOrWhiteSpace(targets) && !targets.Split(',').Select(t => t.Trim()).Contains(Target, StringComparer.OrdinalIgnoreCase))) {
                Assert.Ignore(DirVar + " が無いので回さない(ファザー。普段の EditMode では回らない)");
            }
            string dir = FuzzEnv.ResolvePath(dirEnv);
            Assert.IsTrue(Directory.Exists(dir), "PNG のコーパスのフォルダが無い: " + dir);

            var rec = new FuzzRecorder(Target);
            using (var log = new FuzzLogCapture(rec)) {
                string currentPath = null;
                log.CurrentInput = () => currentPath;
                rec.Info("dir", dirEnv);
                var files = Directory.GetFiles(dir, "*.png").OrderBy(f => f, StringComparer.Ordinal).ToList();
                // 範囲(IROCA_FUZZ_SEEDS_PNG・IROCA_FUZZ_SEEDS)があれば、シードで絞る
                bool ranged = FuzzEnv.TryGetSeeds(Target, out long from, out long to);
                double maxSeconds = FuzzEnv.MaxSeconds;
                bool stoppedEarly = false;
                long cancelled = 0;
                foreach (string path in files) {
                    long seed = SeedOf(path);
                    if (ranged && (seed < from || seed >= to)) {
                        continue;
                    }
                    if (maxSeconds > 0 && rec.ElapsedSeconds > maxSeconds) {
                        stoppedEarly = true;
                        rec.Info("stopped_at_seed", seed.ToString(CultureInfo.InvariantCulture));
                        break;
                    }
                    log.CurrentSeed = seed;
                    currentPath = path;
                    RunOne(rec, seed, path, ref cancelled);
                    rec.Total++;
                }
                rec.Info("cancelled_decodes", cancelled.ToString(CultureInfo.InvariantCulture));
                rec.WriteSummary(stoppedEarly);
            }
            Assert.AreEqual(0, rec.Findings, $"発見 {rec.Findings} 件(署名ごとの内訳は {FuzzEnv.OutDir(Target)}/summary.json)");
        }

        private static long SeedOf(string path) {
            string n = Path.GetFileNameWithoutExtension(path).TrimStart('s');
            return long.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : -1;
        }

        private static void RunOne(FuzzRecorder rec, long seed, string path, ref long cancelled) {
            byte[] bytes = File.ReadAllBytes(path);
            string expPath = path + ".exp";
            byte[] exp = File.Exists(expPath) ? File.ReadAllBytes(expPath) : null;
            long pixelsBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            var watch = Stopwatch.StartNew();

            void Find(string sig, string detail, Exception ex = null) {
                var files = new List<(string name, object content)> { ("input.png", bytes) };
                if (exp != null) {
                    files.Add(("input.png.exp", exp));
                }
                if (ex != null) {
                    files.Add(("exception.txt", FuzzSig.Describe(ex)));
                }
                rec.Finding(sig, seed, detail, files.ToArray());
            }

            NativePixels mine = null;
            bool decoded = false;
            try {
                mine = PngFileDecoder.TryDecode(path);
                decoded = true;
            } catch (Exception ex) {
                Find(FuzzSig.Of(ex, "EXC-TryDecode"), FuzzSig.Unwrap(ex).GetType().Name + ": " + FuzzSig.Unwrap(ex).Message, ex);
            }

            try {
                if (decoded) {
                    CheckDecoded(rec, seed, path, bytes, exp, mine, Find);
                }
                CheckCancel(rec, path, Find, ref cancelled);
                CheckLoadPath(rec, path, bytes, mine, decoded, Find);
            } finally {
                mine?.Release();
            }
            long pixelsAfter = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            if (pixelsAfter != pixelsBefore) {
                Find("LEAK:native-pixels-not-returned", $"{pixelsAfter - pixelsBefore} バイト残った");
            }
            if (watch.Elapsed.TotalSeconds > 20) {
                Find("SLOW-CASE", $"{watch.Elapsed.TotalSeconds:F1} 秒かかった");
            }
        }

        private static void CheckDecoded(FuzzRecorder rec, long seed, string path, byte[] bytes, byte[] exp, NativePixels mine,
            Action<string, string, Exception> find) {
            if (FuzzEnv.Break == "check" && seed % 11 == 0 && mine != null) {
                find("BREAK:decoded-flagged-on-purpose", "わざと壊した検査(IROCA_FUZZ_BREAK=check): デコードできた PNG を発見にする", null);
            }
            // CanDecode(読む前に扱う PNG かを答える)と TryDecode の整合: CanDecode が false なのに TryDecode が読めたら食い違い
            try {
                bool can = PngFileDecoder.CanDecode(path);
                if (mine != null && !can) {
                    find("PNG:CanDecode-false-but-TryDecode-succeeded", $"{mine.Width}x{mine.Height}", null);
                }
            } catch (Exception ex) {
                find(FuzzSig.Of(ex, "EXC-CanDecode"), FuzzSig.Unwrap(ex).GetType().Name + ": " + FuzzSig.Unwrap(ex).Message, ex);
            }
            // 期待
            if (exp != null && exp.Length > 0) {
                if (exp[0] == (byte)'N') {
                    if (mine != null) {
                        find("PNG:decoded-but-expected-null", $"{mine.Width}x{mine.Height}", null);
                    }
                } else if (exp[0] == (byte)'P') {
                    int ew = BitConverter.ToInt32(exp, 1), eh = BitConverter.ToInt32(exp, 5);
                    if (mine == null) {
                        find("PNG:null-but-expected-pixels", $"期待 {ew}x{eh}", null);
                    } else if (mine.Width != ew || mine.Height != eh) {
                        find("PNG:size-differs-from-expected", $"{mine.Width}x{mine.Height} (期待 {ew}x{eh})", null);
                    } else {
                        var px = mine.ToArray();
                        for (int i = 0; i < px.Length; i++) {
                            if (px[i].r != exp[9 + i * 4] || px[i].g != exp[10 + i * 4] || px[i].b != exp[11 + i * 4] || px[i].a != exp[12 + i * 4]) {
                                find("PNG:pixels-differ-from-expected", $"画素 {i} が期待と違う", null);
                                break;
                            }
                        }
                    }
                }
            }
            if (mine == null) {
                rec.Observe("TryDecode: null");
                return;
            }
            rec.Observe("TryDecode: decoded");
            // LoadImage との突き合わせ
            if (!ReadDims(bytes, out long w, out long h) || w > 16384 || h > 16384 || w * h > 40_000_000) {
                rec.Observe("LoadImage comparison skipped: dimensions beyond Unity's limit");
                return;
            }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try {
                bool loaded;
                try {
                    loaded = tex.LoadImage(bytes);
                } catch (Exception ex) {
                    find(FuzzSig.Of(ex, "EXC-LoadImage"), FuzzSig.Unwrap(ex).GetType().Name + ": " + FuzzSig.Unwrap(ex).Message, ex);
                    return;
                }
                if (!loaded) {
                    rec.Observe("OBSERVATION: TryDecode decoded a file LoadImage rejected");
                    return;
                }
                var theirs = WorkingResolution.NativePixelsOf(tex, null);
                try {
                    if (theirs.Width != mine.Width || theirs.Height != mine.Height) {
                        find("PNG:size-differs-from-LoadImage", $"TryDecode {mine.Width}x{mine.Height}, LoadImage {theirs.Width}x{theirs.Height}", null);
                        return;
                    }
                    var a = mine.ToArray();
                    var b = theirs.ToArray();
                    for (int i = 0; i < a.Length; i++) {
                        if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a) {
                            find("PNG:pixels-differ-from-LoadImage", $"画素 {i}: TryDecode {a[i]} / LoadImage {b[i]}", null);
                            break;
                        }
                    }
                } finally {
                    theirs.Release();
                }
            } finally {
                Object.DestroyImmediate(tex);
            }
        }

        // 取り消し済みの合図で読む: 取り消しの例外か、読めた(取り消しの前に終わった)か。どちらでも画素を残さない。
        private static void CheckCancel(FuzzRecorder rec, string path, Action<string, string, Exception> find, ref long cancelled) {
            using (var cts = new CancellationTokenSource()) {
                cts.Cancel();
                try {
                    var p = PngFileDecoder.TryDecode(path, cts.Token);
                    p?.Release();
                } catch (OperationCanceledException) {
                    cancelled++;
                } catch (Exception ex) {
                    find(FuzzSig.Of(ex, "EXC-TryDecode-cancelled"), FuzzSig.Unwrap(ex).GetType().Name + ": " + FuzzSig.Unwrap(ex).Message, ex);
                }
            }
        }

        // 読み込みの関数の全体(TextureIO.DecodeSourceFile)。null のあと LoadImage に回って落ちない・TryDecode が読めたものは同じ画素。
        private static void CheckLoadPath(FuzzRecorder rec, string path, byte[] bytes, NativePixels mine, bool decoded,
            Action<string, string, Exception> find) {
            NativePixels whole = null;
            try {
                if (!ReadDims(bytes, out long w, out long h) || w > 16384 || h > 16384 || w * h > 40_000_000) {
                    if (mine != null) {
                        return;   // 大きな寸法で LoadImage に回る(TryDecode が null)のは、ここでは確かめない
                    }
                    rec.Observe("TextureIO.DecodeSourceFile skipped: TryDecode null and dimensions beyond Unity's limit");
                    return;
                }
                try {
                    whole = TextureIO.DecodeSourceFile(path, null);
                } catch (Exception ex) {
                    find(FuzzSig.Of(ex, "EXC-DecodeSourceFile"), FuzzSig.Unwrap(ex).GetType().Name + ": " + FuzzSig.Unwrap(ex).Message, ex);
                    return;
                }
                if (decoded && mine != null) {
                    if (whole == null) {
                        find("PNG:DecodeSourceFile-null-though-TryDecode-succeeded", $"{mine.Width}x{mine.Height}", null);
                    } else if (whole.Width != mine.Width || whole.Height != mine.Height) {
                        find("PNG:DecodeSourceFile-size-differs-from-TryDecode", $"{whole.Width}x{whole.Height} / {mine.Width}x{mine.Height}", null);
                    }
                }
                rec.Observe(whole == null ? "DecodeSourceFile: null" : "DecodeSourceFile: pixels");
            } finally {
                whole?.Release();
            }
        }

        private static bool ReadDims(byte[] b, out long w, out long h) {
            w = h = 0;
            if (b.Length < 24 || b[12] != 'I' || b[13] != 'H' || b[14] != 'D' || b[15] != 'R') {
                // IHDR が先頭に無い・短い: 寸法は不明。LoadImage を呼ぶと危ない大きさではないとみなして呼ぶ
                w = h = 1;
                return true;
            }
            w = (long)((uint)b[16] << 24 | (uint)b[17] << 16 | (uint)b[18] << 8 | b[19]);
            h = (long)((uint)b[20] << 24 | (uint)b[21] << 16 | (uint)b[22] << 8 | b[23]);
            return true;
        }
    }
}
