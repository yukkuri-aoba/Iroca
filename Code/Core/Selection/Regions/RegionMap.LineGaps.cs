// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;

namespace Iroca {
    // 台紙と同じ色の面が、輪郭の線に開いた小さな切れ目で、外の台紙とつながっている所(白い背景に、淡い線で囲んで描いた白い髪の束など)を、線で切り離す。
    // 人は、線に小さな切れ目があっても、線はつながっていると見て、囲まれた中を部品と見る。部品どうしの細いすき間は、線の切れ目とは見ない。
    internal sealed unsafe partial class RegionMap {
        // 広い塊(WideFlats)の数の上限。
        private const int MostWideFlats = (int)(1 / WideFlatShare) + 1;

        // 線とみる太さの上限(画素)。
        private static int LineReach(int w, int h) => Math.Max(SeenReach(w, h), Math.Max(w, h) / SheetFaceShare);

        // 物(台紙でない所)の画素 (x, y) を通る、向き way(0〜3 = 横・縦・斜め 2 つ)の並びが、太さ thin のうちに、両側とも台紙(block が 0 でない塊)へ出るか。one・other = 両側の最初の台紙の画素。
        // 太さは、4 つの向きのうちいちばん短い所で見る(横と縦だけでは、斜めの線の太さを 1.4 倍に取り違える)。斜めは 1 画素の長さが √2 なので、数を 5/7 にする。
        private static bool AcrossLine(int* labels, int* block, int w, int h, int x, int y, int way, int thin, out (int x, int y) one, out (int x, int y) other) {
            int dx = way == 1 ? 0 : 1, dy = way == 0 ? 0 : way == 3 ? -1 : 1, most = way < 2 ? thin : thin * 5 / 7;
            int back = 1, ahead = 1;
            while (back <= most && IsThing(x - back * dx, y - back * dy)) {
                back++;
            }
            while (back + ahead - 1 <= most && IsThing(x + ahead * dx, y + ahead * dy)) {
                ahead++;
            }
            one = (x - back * dx, y - back * dy);
            other = (x + ahead * dx, y + ahead * dy);
            return back + ahead - 1 <= most && IsGround(one.x, one.y) && IsGround(other.x, other.y);

            bool IsInImage(int px, int py) => px >= 0 && px < w && py >= 0 && py < h && labels[(long)py * w + px] >= 0;
            bool IsGround(int px, int py) => IsInImage(px, py) && block[labels[(long)py * w + px]] != 0;
            bool IsThing(int px, int py) => IsInImage(px, py) && block[labels[(long)py * w + px]] == 0;
        }

        // 台紙の画素 (x, y) の、向き side の隣にある物が、線か。線の向こうがまた台紙なら、その線は布の輪郭か、布に描いた線か、細い部品で、台紙の色の面が布か背景かを言えない。
        private static bool IsLine(int* labels, int x, int y, int w, int h, int side, int thin, int* block) {
            int qx = side == 0 ? x - 1 : side == 1 ? x + 1 : x, qy = side == 2 ? y - 1 : side == 3 ? y + 1 : y;
            for (int way = 0; way < 4; way++) {
                if (AcrossLine(labels, block, w, h, qx, qy, way, thin, out _, out _)) {
                    return true;
                }
            }
            return false;
        }

        // 線(太さ LineReach まで)に開いた、同じ幅までの切れ目をふさぎ、それで外の台紙から離れて、布とみてよい面を、新しい塊(番号は flatCount から)にして labels を書き換える。戻り値は塊の数。
        // 離しても部品の穴(台紙)とみる面(IsHole)は、元の塊のままにする。
        // sheet は台紙の塊の印、colorOf は塊ごとの色(どちらも、新しい塊の分 MostWideFlats だけ余分に取ってあり、離した面の分を書き足す)。least は、広い塊とみる画素の数の下限。
        private static int PartInsideLines(int* labels, int w, int h, int flatCount, int* sheet, int* colorOf, long least, WorkScratch work) {
            int stride = (w + 63) >> 6;
            ulong* thing = Plane(work, stride, h), shut = Plane(work, stride, h);
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                int* row = labels + (long)y * w;
                int last = -2;
                bool on = false;
                for (int i = 0; i < stride; i++) {
                    ulong word = 0;
                    for (int x = i << 6, b = 0; b < 64 && x < w; x++, b++) {
                        if (row[x] != last) {
                            last = row[x];
                            on = last < 0 || sheet[last] == 0;
                        }
                        word |= on ? 1UL << b : 0UL;
                    }
                    thing[(long)y * stride + i] = word;
                }
            });
            if (!ShutGapsInLines(thing, shut, stride, w, h, LineReach(w, h) / 2, work)) {
                return flatCount;
            }
            using RunLabels runs = RunsOfSheet(labels, thing, shut, stride, w, h);
            Dictionary<(int shut, int face), int> contact = ContactOfShut(labels, shut, stride, w, h, runs);
            List<int> part = FacesInsideLines(labels, sheet, shut, stride, w, h, least, runs, contact, work);
            if (part.Count == 0) {
                return flatCount;
            }

            int* order = work.Int(runs.Count, clear: true);     // つながりの根 → 離す面の順番(1 から)
            for (int k = 0; k < part.Count; k++) {
                order[part[k]] = k + 1;
            }
            // ふさいだ所は、いちばん長く接する面に付ける。
            var beside = new List<(int length, int face, int shut)>();
            foreach (var kv in contact) {
                if (order[kv.Key.face] > 0) {
                    beside.Add((-kv.Value, kv.Key.face, kv.Key.shut));
                }
            }
            beside.Sort();
            foreach ((_, int face, int gap) in beside) {
                order[gap] = order[gap] == 0 ? order[face] : order[gap];
            }

            // 新しい塊の番号を仮に書いて輪郭を見直し、部品の穴(台紙)とみる面は元へ戻す。
            int[] was = new int[part.Count], label = new int[part.Count];
            var atRim = new bool[part.Count + 2];
            atRim[1] = true;
            for (int k = 0; k < part.Count; k++) {
                was[k] = labels[(long)runs.Y[part[k]] * w + runs.X0[part[k]]];
                label[k] = flatCount + k;
                colorOf[label[k]] = colorOf[was[k]];
                sheet[label[k]] = k + 2;
            }
            Relabel();
            MeasureOutlines(labels, w, h, colorOf, sheet, part.Count + 1, atRim, out long[] outline, out long[] seen, out bool[] facing);
            int total = flatCount;
            for (int k = 0; k < part.Count; k++) {
                sheet[flatCount + k] = 0;       // 離した面は、布(台紙でない)
                label[k] = was[k];
                if (!IsHole(outline[k + 2], seen[k + 2], facing[k + 2])) {
                    colorOf[total] = colorOf[was[k]];
                    label[k] = total++;
                }
            }
            Relabel();
            return total;

            void Relabel() {
                RowLoop.For(0, runs.Count, CoreParallelism.Options(), i => {
                    int k = order[runs.Root[i]] - 1;
                    for (int x = runs.X0[i]; k >= 0 && x <= runs.X1[i]; x++) {
                        labels[(long)runs.Y[i] * w + x] = label[k];
                    }
                });
            }
        }

        // 離す面(つながりの根): 画像のふちに届かない広い面で、線の切れ目をふさぐとほかの面から離れ、それを囲む線(向こう側が別の面)が、切れ目より長い物。線の方が短ければ、線で囲まれているとは言えない。
        private static List<int> FacesInsideLines(int* labels, int* sheet, ulong* shut, int stride, int w, int h, long least, RunLabels runs, Dictionary<(int shut, int face), int> contact, WorkScratch work) {
            var part = new List<int>();
            if (runs.Count == 0) {
                return part;
            }
            int* area = work.Int(runs.Count, clear: true);
            bool* outside = work.Bool(runs.Count, clear: true);     // ふちに届く面か、ふさいだ所
            for (int i = 0; i < runs.Count; i++) {
                int root = runs.Root[i], y = runs.Y[i];
                area[root] += runs.X1[i] - runs.X0[i] + 1;
                outside[root] |= y == 0 || y == h - 1 || runs.X0[i] == 0 || runs.X1[i] == w - 1 || IsSet(shut, stride, runs.X0[i], y);
            }
            // 切れ目の長さ = ふさいだ所ごとの、面の側と、ほかの面の側の、短い方。ふさいだ所が 1 つの面にだけ接するのは、線の曲がり角。
            var around = new Dictionary<int, int>();
            foreach (var kv in contact) {
                around.TryGetValue(kv.Key.shut, out int all);
                around[kv.Key.shut] = all + kv.Value;
            }
            var gap = new Dictionary<int, long>();
            foreach (var kv in contact) {
                int face = kv.Key.face, length = Math.Min(kv.Value, around[kv.Key.shut] - kv.Value);
                if (length > 0 && !outside[face] && area[face] >= least) {
                    gap.TryGetValue(face, out long all);
                    gap[face] = all + length;
                }
            }
            if (gap.Count == 0) {
                return part;
            }
            var faces = new List<int>(gap.Keys);
            faces.Sort();
            int* faceOf = work.Int(runs.Count, clear: true);        // 根 → faces の中の順番(1 から)
            for (int f = 0; f < faces.Count; f++) {
                faceOf[faces[f]] = f + 1;
            }
            long[] line = LineAroundFaces(labels, sheet, shut, stride, w, h, LineReach(w, h), runs, faceOf, faces.Count);
            for (int f = 0; f < faces.Count; f++) {
                if (line[f + 1] >= gap[faces[f]]) {
                    part.Add(faces[f]);
                }
            }
            return part;
        }

        // 1 画素 1 ビットの面(1 行は stride 語)を借りる。
        private static ulong* Plane(WorkScratch work, int stride, int rows) => (ulong*)work.Byte(checked(stride * rows * sizeof(ulong)), clear: false);
        private static bool IsSet(ulong* plane, int stride, int x, int y) => ((plane[(long)y * stride + (x >> 6)] >> (x & 63)) & 1) != 0;

        // 台紙でない画素の面 thing から、線(差し渡し 2 × radius + 1 画素の八角形が入らない細い所)に開いた、同じ幅までの切れ目をふさぐ台紙の画素を、shut に書く。1 つも無ければ false。
        private static bool ShutGapsInLines(ulong* thing, ulong* shut, int stride, int w, int h, int radius, WorkScratch work) {
            ulong tail = (w & 63) == 0 ? ~0UL : (1UL << (w & 63)) - 1;      // 行の終わりの語のうち、画像の中の画素
            ulong* a = Plane(work, stride, h), b = Plane(work, stride, h);
            Invert(thing);
            Swell(b, a, stride, w, h, radius);
            Invert(a);      // 八角形の入る所の中心
            Swell(b, a, stride, w, h, radius);
            int lines = 0, gaps = 0;
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                ulong any = 0;
                for (long i = (long)y * stride, end = i + stride; i < end; i++) {
                    b[i] = thing[i] & ~a[i];
                    any |= b[i];
                }
                if (any != 0) {
                    Interlocked.Exchange(ref lines, 1);
                }
            });
            if (lines == 0) {
                return false;
            }
            Swell(b, a, stride, w, h, radius);
            Invert(a);
            Swell(b, a, stride, w, h, radius);
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                ulong any = 0;
                for (long i = (long)y * stride, end = i + stride; i < end; i++) {
                    shut[i] = ~a[i] & ~thing[i] & (i == end - 1 ? tail : ~0UL);
                    any |= shut[i];
                }
                if (any != 0) {
                    Interlocked.Exchange(ref gaps, 1);
                }
            });
            return gaps != 0;

            // b = from の裏返し(画像の中だけ)。
            void Invert(ulong* from) {
                RowLoop.For(0, h, CoreParallelism.Options(), y => {
                    for (long i = (long)y * stride, end = i + stride; i < end; i++) {
                        b[i] = ~from[i] & (i == end - 1 ? tail : ~0UL);
                    }
                });
            }
        }

        // 1 画素 1 ビットの面 from を、差し渡し 2 × radius + 1 画素の八角形(横・縦・斜め 2 つの線分の和。どの向きにもほぼ同じ幅)でふくらませて to へ書く(画像の外は 0)。
        // 64 行の帯ごとに、上下へ radius 行ずつ広げた手元の写しの上で計算する。
        private static void Swell(ulong* from, ulong* to, int stride, int w, int h, int radius) {
            const int Band = 64;
            // 横・縦の線分の半分の長さ(radius × tan 22.5° ≒ 29/70。斜めの線分だけでは市松に抜けるので、1 より短くしない)と、斜めの線分の長さ。
            int half = Math.Max(1, (radius * 29 + 35) / 70), slant = radius - half;
            int wide = ((w + radius + 63) >> 6) + 1, size = checked((Band + 2 * radius) * wide * sizeof(ulong));
            ulong tail = (w & 63) == 0 ? ~0UL : (1UL << (w & 63)) - 1;
            RowLoop.For(0, (h + Band - 1) / Band, CoreParallelism.Options(), () => (IntPtr)WorkPools.Byte.Rent(size), (band, held) => {
                ulong* copy = (ulong*)held;
                int top = band * Band, rows = Math.Min(Band, h - top) + 2 * radius;
                for (int r = 0; r < rows; r++) {
                    int y = top - radius + r;
                    for (int i = 0; i < wide; i++) {
                        copy[r * wide + i] = y >= 0 && y < h && i < stride ? from[(long)y * stride + i] : 0;
                    }
                }
                // 線分は、片側へ伸ばして作る(ずれは、書き出すときに戻す)。右から左へずらす斜めは最後にする(画像の左の外へ出た所は、もう使わない)。
                Stretch(copy, rows, 1, 0, 2 * half);
                Stretch(copy, rows, 0, 1, 2 * half);
                Stretch(copy, rows, 1, 1, slant);
                Stretch(copy, rows, -1, 1, slant);
                for (int r = 2 * radius; r < rows; r++) {
                    ulong* row = copy + r * wide, line = to + (long)(top + r - 2 * radius) * stride;
                    for (int i = 0; i < stride; i++) {
                        line[i] = (row[i] >> half) | (row[i + 1] << (64 - half));
                    }
                    line[stride - 1] &= tail;
                }
                return held;
            }, held => WorkPools.Byte.Return((byte*)held));

            // 写しを、向き (dx, dy) へ length 画素の線分で伸ばす(足す幅を倍にしていく)。下の行・右の語から順に書くので、足す元はまだ書き換わっていない。
            void Stretch(ulong* copy, int rows, int dx, int dy, int length) {
                for (int have = 1; have <= length;) {
                    int step = Math.Min(have, length + 1 - have);
                    for (int r = rows - 1; r >= step * dy; r--) {
                        ulong* own = copy + r * wide, source = own - step * dy * wide;
                        if (dx == 0) {
                            for (int i = 0; i < wide; i++) {
                                own[i] |= source[i];
                            }
                        } else if (dx > 0) {
                            for (int i = wide - 1; i > 0; i--) {
                                own[i] |= (source[i] << step) | (source[i - 1] >> (64 - step));
                            }
                            own[0] |= source[0] << step;
                        } else {
                            for (int i = 0; i < wide - 1; i++) {
                                own[i] |= (source[i] >> step) | (source[i + 1] << (64 - step));
                            }
                            own[wide - 1] |= source[wide - 1] >> step;
                        }
                    }
                    have += step;
                }
            }
        }

        // 同じ塊の台紙の、横の続きの一覧と、そのつながり。線の切れ目をふさぐ画素(shut)の続きと、ほかの画素の続き(面)は、つながない。
        private static RunLabels RunsOfSheet(int* labels, ulong* thing, ulong* shut, int stride, int w, int h) {
            return RunLabeler.Label(h, (y, x0, x1) => {
                int* row = labels + (long)y * w;
                int found = 0, end = -2, label = -1;        // end・label = 直前の続きの、右端と塊
                ulong filled = 0;       // 直前の続きが、ふさぐ画素か
                for (int i = 0; i < stride; i++) {
                    ulong sheet = ~thing[(long)y * stride + i], closed = shut[(long)y * stride + i];
                    for (int x = i << 6, last = Math.Min(w, x + 64); sheet != 0 && x < last; x++, sheet >>= 1, closed >>= 1) {
                        if ((sheet & 1) == 0) {
                            continue;
                        }
                        if (x != end + 1 || row[x] != label || (closed & 1) != filled) {
                            if (x0 != null) {
                                x0[found] = x;
                            }
                            found++;
                            label = row[x];
                            filled = closed & 1;
                        }
                        end = x;
                        if (x1 != null) {
                            x1[found - 1] = x;
                        }
                    }
                }
                return found;
            }, CoreParallelism.Options(), default, withRows: true, joins: (y, above, below) =>
                labels[(long)y * w + above] == labels[(long)(y + 1) * w + below] && IsSet(shut, stride, above, y) == IsSet(shut, stride, below, y + 1));
        }

        // ふさいだ所と面が接する長さ(どちらも、つながりの根で引く)。
        private static Dictionary<(int shut, int face), int> ContactOfShut(int* labels, ulong* shut, int stride, int w, int h, RunLabels runs) {
            var contact = new Dictionary<(int shut, int face), int>();
            void Meet(int i, int yi, int j, int yj, int length) {
                bool closed = IsSet(shut, stride, runs.X0[i], yi);
                if (closed != IsSet(shut, stride, runs.X0[j], yj) && labels[(long)yi * w + runs.X0[i]] == labels[(long)yj * w + runs.X0[j]]) {
                    (int shut, int face) key = closed ? (runs.Root[i], runs.Root[j]) : (runs.Root[j], runs.Root[i]);
                    contact.TryGetValue(key, out int all);
                    contact[key] = all + length;
                }
            }
            for (int y = 0; y < h; y++) {
                int start = runs.RowStart[y], end = runs.RowStart[y + 1];
                for (int i = start + 1; i < end; i++) {
                    if (runs.X0[i] == runs.X1[i - 1] + 1) {
                        Meet(i - 1, y, i, y, 1);
                    }
                }
                for (int i = start, j = end; y + 1 < h && i < end && j < runs.RowStart[y + 2];) {
                    int overlap = Math.Min(runs.X1[i], runs.X1[j]) - Math.Max(runs.X0[i], runs.X0[j]) + 1;
                    if (overlap > 0) {
                        Meet(i, y, j, y + 1, overlap);
                    }
                    if (runs.X1[i] < runs.X1[j]) {
                        i++;
                    } else {
                        j++;
                    }
                }
            }
            return contact;
        }

        // 面(faceOf が 1〜faces)ごとの、向こう側が別の面である線(太さ thin まで)に接する辺の数。
        private static long[] LineAroundFaces(int* labels, int* sheet, ulong* shut, int stride, int w, int h, int thin, RunLabels runs, int* faceOf, int faces) {
            var line = new long[faces + 1];
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                for (int i = runs.RowStart[y]; i < runs.RowStart[y + 1]; i++) {
                    int root = runs.Root[i], own = faceOf[root];
                    if (own == 0) {
                        continue;
                    }
                    int found = Divides(runs.X0[i] - 1, y, root) + Divides(runs.X1[i] + 1, y, root);
                    for (int x = runs.X0[i]; x <= runs.X1[i]; x++) {
                        found += Divides(x, y - 1, root) + Divides(x, y + 1, root);
                    }
                    if (found > 0) {
                        Interlocked.Add(ref line[own], found);
                    }
                }
            });
            return line;

            // 画素 (x, y) が、面 root と別の面とを隔てる線の画素なら 1。
            int Divides(int x, int y, int root) {
                if (x < 0 || x >= w || y < 0 || y >= h || labels[(long)y * w + x] < 0 || sheet[labels[(long)y * w + x]] != 0) {
                    return 0;
                }
                for (int way = 0; way < 4; way++) {
                    if (AcrossLine(labels, sheet, w, h, x, y, way, thin, out (int x, int y) one, out (int x, int y) other)) {
                        int a = FaceAt(one.x, one.y), b = FaceAt(other.x, other.y);
                        if (a >= 0 && b >= 0 && a != b && (a == root || b == root)) {
                            return 1;
                        }
                    }
                }
                return 0;
            }

            // 台紙の画素 (x, y) を含む面の根。ふさいだ画素なら -1。
            int FaceAt(int x, int y) {
                if (IsSet(shut, stride, x, y)) {
                    return -1;
                }
                int low = runs.RowStart[y], high = runs.RowStart[y + 1] - 1;
                while (low < high) {
                    int middle = (low + high + 1) >> 1;
                    if (runs.X0[middle] <= x) {
                        low = middle;
                    } else {
                        high = middle - 1;
                    }
                }
                return runs.Root[low];
            }
        }
    }
}
