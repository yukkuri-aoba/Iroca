// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using NUnit.Framework;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 拡大表示のクロップは、フル解像度の配列から見えている範囲を直接縮小する
    /// (<see cref="PixelProcessor.BoxDownsampleRegion"/>)。以前の「切り出してから
    /// <see cref="PixelProcessor.BoxDownsample"/>」とビット単位で同じ絵になることを確かめる。
    /// </summary>
    public class PreviewDownsampleTests {
        private static Color32[] Noise(int w, int h, int seed) {
            var rng = new System.Random(seed);
            var px = new Color32[w * h];
            for (int i = 0; i < px.Length; i++) {
                px[i] = new Color32((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            }
            return px;
        }

        private static Color32[] Crop(Color32[] src, int srcW, int x0, int y0, int cw, int ch) {
            var crop = new Color32[cw * ch];
            for (int y = 0; y < ch; y++) {
                System.Array.Copy(src, (y0 + y) * srcW + x0, crop, y * cw, cw);
            }
            return crop;
        }

        // (x0, y0, cropW, cropH, 表示倍率): 端に接するもの・割り切れない倍率・1 画素幅を含める。
        [TestCase(0, 0, 300, 200, 0.37f)]
        [TestCase(17, 9, 211, 163, 0.5f)]
        [TestCase(120, 75, 280, 225, 0.8f)]
        [TestCase(399, 0, 1, 300, 0.3f)]
        [TestCase(5, 11, 97, 1, 0.61f)]
        public void Region_MatchesCropThenDownsample(int x0, int y0, int cw, int ch, float pxPerSrc) {
            const int w = 400, h = 300;
            var src = Noise(w, h, x0 * 31 + y0);
            int outW = Mathf.Clamp(Mathf.RoundToInt(cw * pxPerSrc), 1, cw);
            int outH = Mathf.Clamp(Mathf.RoundToInt(ch * pxPerSrc), 1, ch);

            var want = PixelProcessor.BoxDownsample(Crop(src, w, x0, y0, cw, ch), cw, ch, outW, outH, pxPerSrc);
            var got = PixelProcessor.BoxDownsampleRegion(src, w, x0, y0, cw, ch, outW, outH, pxPerSrc);

            Assert.AreEqual(want.Length, got.Length);
            for (int i = 0; i < want.Length; i++) {
                Assert.AreEqual(want[i], got[i], $"画素 {i}");
            }
        }

        // 細長いテクスチャは短い辺が丸めで同じ値になる。短い辺で率を求めると比 1.0 で、下の一部だけが映って絵が崩れた。
        [Test]
        public unsafe void ProxyToDisplay_TallTexture_CoversTheWholeHeight() {
            const int w = 2, proxyH = 512, prevH = 384;
            float scale = PreviewPipeline.ProxyToDisplayScale(w, proxyH, w, prevH);
            Assert.AreEqual(0.75f, scale, 1e-5f);

            // 行の番号を色にした細長い画像を縮めると、最後の行は元の最後の方の行になる。
            var src = new Color32[w * proxyH];
            for (int y = 0; y < proxyH; y++) {
                for (int x = 0; x < w; x++) {
                    src[y * w + x] = new Color32((byte)(y * 255 / (proxyH - 1)), 0, 0, 255);
                }
            }
            var dst = new Color32[w * prevH];
            fixed (Color32* s = src)
            fixed (Color32* d = dst) {
                PixelProcessor.BoxDownsampleInto(s, w, proxyH, d, w, prevH, scale);
            }
            Assert.Greater(dst[(prevH - 1) * w].r, 250, "元の最後の行まで届いていない");
        }

        // 1 画素ずつ抜く縮小は、色を混ぜない(元の範囲の中にある色だけ)。縮小率と同じ周期の柄でも、両方の色を元の割合どおりに拾う。
        [Test]
        public unsafe void PointSample_KeepsColorsUnmixed_EvenForPatternsAtTheSamplingPeriod() {
            const int w = 1024, h = 512, dw = 128, dh = 64;   // 1/8
            var a = new Color32(200, 30, 30, 255);
            var b = new Color32(20, 20, 60, 255);
            var src = new Color32[w * h];
            for (int i = 0; i < src.Length; i++) {
                src[i] = i % w % 8 < 2 ? b : a;   // 8 画素ごとの縦縞(b が 1/4)
            }
            var dst = new Color32[dw * dh];
            fixed (Color32* s = src)
            fixed (Color32* d = dst) {
                PixelProcessor.PointSampleInto(s, w, h, d, dw, dh, dw / (float)w);
            }
            int nb = 0;
            foreach (var c in dst) {
                Assert.IsTrue(c.Equals(a) || c.Equals(b), $"元に無い色 {c}");
                nb += c.Equals(b) ? 1 : 0;
            }
            Assert.AreEqual(0.25, nb / (double)dst.Length, 0.03, "柄の色の割合が元と違う");
        }

        // 操作中(縮小した画像)の塗りの平らな所が、確定と同じ色になる。細い暗い線の入った布では、箱平均の色で基準色を数えると
        // 線と地が混ざった暗い色が増え、平らな所が確定より淡く塗られていた。
        [Test]
        public unsafe void ProxyRecolor_FlatAreaMatchesTheFullResolutionResult() {
            const int size = 2048;
            var ground = new Color32(40, 90, 200, 255);
            var line = new Color32(12, 26, 60, 255);
            var src = new Color32[size * size];
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    // 右上の 1/4 は平らな地。ほかは 13 画素ごとに 3 画素の線。
                    bool flat = x >= size / 2 && y >= size / 2;
                    src[y * size + x] = !flat && (x % 13 < 3 || y % 13 < 3) ? line : ground;
                }
            }
            var zone = new ColorZone { sampleColor = ground, targetColor = new Color(1f, 0.9f, 0.1f), tolerance = 0.5f };
            zone.EnsureId();
            var zones = new System.Collections.Generic.List<ColorZone> { zone };
            var settings = RecolorSettings.Default;
            var full = (Color32[])src.Clone();
            PixelProcessor.ProcessPixelsArray(full, size, size, null, zones, in settings);

            PixelProcessor.ComputeFitSize(size, size, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float scale);
            var raw = PixelProcessor.BoxDownsample(src, size, size, pw, ph, scale);
            var stats = new Color32[pw * ph];
            fixed (Color32* s = src)
            fixed (Color32* d = stats) {
                PixelProcessor.PointSampleInto(s, size, size, d, pw, ph, scale);
            }
            var proxy = (Color32[])raw.Clone();
            PixelProcessor.ProcessPixelsArray(proxy, pw, ph, null, zones, in settings, sourcePixels: raw, statsPixels: stats);
            var averaged = (Color32[])raw.Clone();
            PixelProcessor.ProcessPixelsArray(averaged, pw, ph, null, zones, in settings, sourcePixels: raw);

            Color32 want = full[size * 3 / 4 * size + size * 3 / 4];
            Color32 got = proxy[ph * 3 / 4 * pw + pw * 3 / 4];
            Color32 before = averaged[ph * 3 / 4 * pw + pw * 3 / 4];
            TestContext.WriteLine($"平らな所: 確定 {want} / 操作中 {got} / 平均した色で数えたとき {before}");
            Assert.IsFalse(want.Equals(ground), "テストの前提: 確定の出力が変わっている");
            Assert.LessOrEqual(MaxDiff(want, got), 4, "操作中の平らな所の色が確定と違う");
            Assert.LessOrEqual(MaxDiff(want, got), MaxDiff(want, before), "平均した色で数えるより確定から遠い");
        }

        private static int MaxDiff(Color32 a, Color32 b) {
            return Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Max(Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b)));
        }

        [Test]
        public void Region_RejectsOutOfRange() {
            var src = new Color32[100 * 50];
            Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                PixelProcessor.BoxDownsampleRegion(src, 100, 90, 0, 20, 10, 10, 5, 0.5f));
            Assert.Throws<System.ArgumentException>(() =>
                PixelProcessor.BoxDownsampleRegion(src, 100, 0, 45, 10, 10, 5, 5, 0.5f));
        }
    }
}
