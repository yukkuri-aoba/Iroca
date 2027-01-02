// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;

namespace Iroca {
    // 台紙(部品の後ろに見える、何も描いていない面)を見分ける所。
    // 余白(Background)は「1 階調ずつ続く面が、画像の 4 辺に届くか」で決めるので、白い背景に描いた白い布のように、布のどこか 1 か所が背景へなだらかに続いているだけで、布と 1 つの面になる。
    // 人は 1 か所のつながりではなく、輪郭の全体を見て、布と背景を見分ける。ここでは、広くて平らな 1 色の塊ごとに、輪郭のうち、目に見える境で終わっている所の割合を数える。
    internal sealed unsafe partial class RegionMap {
        // 目で見て境と分かる、色の差(階調)。
        internal const int SheetSeenStep = 6;
        // 輪郭の外側で色の差を探す幅 = 画像の長い方の辺 / この値(4096 なら 8 画素)。絵の全体を見るときの、1〜2 画素に当たる。
        internal const int SheetSeenReach = 512;
        // 広い塊とみる、見える画素に対する割合の下限。
        internal const double WideFlatShare = 2e-4;
        // 部品に囲まれた塊を、部品の穴(台紙)とみるのに要る、見える輪郭の割合。
        internal const float SheetEnclosedShare = 0.75f;
        // 台紙に載った物を、面の形とみる太さの下限(画像の長い辺 / この値。塗り足しの幅の 2 倍)。これより細い物は、線(輪郭・刺しゅう・柄・縫い目)とみる。
        internal const int SheetFaceShare = 128;

        /// <summary>
        /// 台紙の画素を持つ領域の印(添字は領域の番号)。台紙が無ければ null。<see cref="RegionMapSettings.ApartSheet"/> で作った地図では、台紙だけの領域の印になる。
        /// </summary>
        public bool[] Sheet { get; private set; }

        /// <summary>台紙の色(<see cref="PackRgb"/>)。台紙が無ければ null。</summary>
        internal int[] SheetTones { get; private set; }

        /// <summary>領域ごとの、くっきり塗り分けた 1 色の面(<see cref="KeepCrisp"/>)か、台紙とちょうど同じ色の画素の数(<see cref="RegionMapSettings.ApartSheet"/> で作り、台紙があった地図だけ。ほかは null)。</summary>
        internal int[] PlainPixels { get; private set; }

        /// <summary>
        /// 領域ごとの、台紙と接する辺の数と、そのうち、台紙の色からなだらかに始まる辺(<see cref="StartsGently"/>)の数。台紙はちょうど 1 色なので、部品の輪郭は、目に見えないほど淡くてもなだらかには始まらない。
        /// なだらかに始まるのは、部品のまわりのにじみか、布の中の、台紙と同じくらい明るい所。<see cref="PlainPixels"/> と同じ地図だけ。ほかは null。
        /// </summary>
        internal int[] SheetContact { get; private set; }
        internal int[] GentleContact { get; private set; }

        /// <summary>
        /// 領域ごとの、台紙と接する辺のうち、両側がちょうど同じ色の辺の数。元の絵には何も描かれていないのに、輪郭の切れ目を閉じる段(<see cref="CloseOutlines"/>)が、推測で引いた境。
        /// <see cref="PlainPixels"/> と同じ地図だけ。ほかは null。
        /// </summary>
        internal int[] GuessedContact { get; private set; }

        /// <summary>領域ごとの、台紙と接する辺のうち、どこが境かを言えない辺(<see cref="HasNoOutline"/>)の数。<see cref="PlainPixels"/> と同じ地図だけ。ほかは null。</summary>
        internal int[] VagueContact { get; private set; }

        // 広くて平らな 1 色の塊(見える画素の WideFlatShare 以上。透明な塊は除く)と、その画素の数。番号の昇順。
        private static List<(int flat, int area)> WideFlats(int* area, bool* clear, int flatCount) => WideFlats(area, clear, flatCount, out _);

        // least = 広い塊とみた、画素の数の下限。
        private static List<(int flat, int area)> WideFlats(int* area, bool* clear, int flatCount, out long least) {
            int chunks = (flatCount + FlatChunk - 1) / FlatChunk;
            long visible = 0;
            RowLoop.For(0, chunks, CoreParallelism.Options(), c => {
                long own = 0;
                for (int k = c * FlatChunk, end = Math.Min(flatCount, k + FlatChunk); k < end; k++) {
                    own += clear[k] ? 0 : area[k];
                }
                Interlocked.Add(ref visible, own);
            });
            long floor = least = Math.Max(1, (long)(WideFlatShare * visible));
            var wide = new List<(int flat, int area)>();
            RowLoop.For(0, chunks, CoreParallelism.Options(), c => {
                for (int k = c * FlatChunk, end = Math.Min(flatCount, k + FlatChunk); k < end; k++) {
                    if (area[k] >= floor && !clear[k]) {
                        lock (wide) {
                            wide.Add((k, area[k]));
                        }
                    }
                }
            });
            wide.Sort();
            return wide;
        }

        // 台紙の塊の印(塊の番号で引く。1 = 台紙)を作る。台紙が無ければ null。tones = 台紙の色。
        // 台紙の色は、広い塊が合わせて 4 辺すべてに届く色のうち、ふちでいちばん多い色と、それに近い濃さ(DefaultStepMax 以内)の、同じ条件を満たす色(濃さの違う 2 色で塗り分けた背景がある)。
        // その色の広い塊のうち、輪郭の過半が目に見える物が台紙。部品に囲まれた塊は、輪郭のほとんど(SheetEnclosedShare。線の縁は数えない)が、すぐそばで見えるときだけ(部品の穴。布の中の、背景と同じくらい明るい所は、陰がなだらかに消えていく)。
        // 台紙と決めた塊が、画像のふちの過半を占めなければ、台紙は無いとみる。
        // colorOf は塊ごとの色(PackRgb)、wide は広い塊(WideFlats)。spare = 返す配列を、塊の数より余分に取る数。
        private static int* SheetFlats(int* labels, int w, int h, int flatCount, int* colorOf, List<(int flat, int area)> wide, WorkScratch scratch, out int[] tones, int spare = 0) {
            tones = null;
            HashSet<int> tone = TonesOnRim(labels, w, h, colorOf, wide);
            if (tone == null) {
                return null;
            }
            int* block = scratch.Int(flatCount + spare, clear: true);     // 塊 → 台紙の候補の番号(1 から)
            int blocks = 0;
            foreach ((int k, _) in wide) {
                block[k] = tone.Contains(colorOf[k]) ? ++blocks : 0;
            }
            var atRim = new bool[blocks + 1];
            AlongRim(labels, w, h, (k, side) => atRim[block[k]] = true);
            MeasureOutlines(labels, w, h, colorOf, block, blocks, atRim, out long[] outline, out long[] seen, out bool[] facing);
            // 輪郭が、台紙のほかの候補とだけ接している塊は、台紙の中の濃さの違う所。
            bool IsSheet(int b) => b > 0 && (atRim[b] && outline[b] > 0 ? seen[b] >= (double)MajorityShare * outline[b] : IsHole(outline[b], seen[b], facing[b]));
            long onRim = 0;
            AlongRim(labels, w, h, (k, side) => onRim += IsSheet(block[k]) ? 1 : 0);
            if (onRim < (double)MajorityShare * (2L * (w + h))) {
                return null;
            }
            foreach ((int k, _) in wide) {
                block[k] = IsSheet(block[k]) ? 1 : 0;
            }
            tones = new int[tone.Count];
            tone.CopyTo(tones);
            Array.Sort(tones);
            return block;
        }

        // 部品に囲まれた、台紙の色の塊が、部品の穴(台紙)か。outline・seen・facing は MeasureOutlines の答え。
        private static bool IsHole(long outline, long seen, bool facing) => outline == 0 ? facing : seen >= (double)SheetEnclosedShare * outline;

        // 画像の 4 辺の印がそろった値(辺 0〜3 のビット)。
        private const int AllSides = 15;

        // 台紙の色(PackRgb)。無ければ null。
        private static HashSet<int> TonesOnRim(int* labels, int w, int h, int* colorOf, List<(int flat, int area)> wide) {
            Dictionary<int, (long pixels, int sides)> rim = WideOnRim(labels, w, h, colorOf, wide);
            int ground = MostOnRim(rim, AllSides);
            if (ground == NoColor) {
                return null;
            }
            var tones = new HashSet<int>();
            foreach (var kv in rim) {
                if (kv.Value.sides == AllSides && PackedStep(kv.Key, ground) <= DefaultStepMax) {
                    tones.Add(kv.Key);
                }
            }
            return tones;
        }

        /// <summary>
        /// ふちの背景の色(<see cref="PackRgb"/>。昇順): 画像のふちに届く、広くて平らな 1 色の塊の色のうち、ふちでいちばん多い色。濃さの違う色(<see cref="DefaultStepMax"/> 以内)で塗り分けた背景では、4 辺すべてに
        /// 届くほかの濃さも。無ければ null。それが背景か、ふちまで描いた布かは、絵だけからは言えないことがある(言える所だけを台紙とするのが <see cref="Sheet"/>)。布の場所が分かるときに、島の外から背景を探す
        /// 手掛かりにする(<see cref="BareGround"/>)。
        /// </summary>
        internal int[] GroundTones { get; private set; }

        private static int[] GroundTonesOf(int* labels, int w, int h, int* colorOf, List<(int flat, int area)> wide) {
            Dictionary<int, (long pixels, int sides)> rim = WideOnRim(labels, w, h, colorOf, wide);
            int ground = MostOnRim(rim, 0);
            if (ground == NoColor) {
                return null;
            }
            var tones = new List<int>();
            foreach (var kv in rim) {
                if (kv.Key == ground || (kv.Value.sides == AllSides && PackedStep(kv.Key, ground) <= DefaultStepMax)) {
                    tones.Add(kv.Key);
                }
            }
            tones.Sort();
            return tones.ToArray();
        }

        // 画像のふちに届く広い塊の色 → ふちの画素の数と、届いた辺。
        private static Dictionary<int, (long pixels, int sides)> WideOnRim(int* labels, int w, int h, int* colorOf, List<(int flat, int area)> wide) {
            var isWide = new HashSet<int>();
            foreach ((int k, _) in wide) {
                isWide.Add(k);
            }
            var rim = new Dictionary<int, (long pixels, int sides)>();
            AlongRim(labels, w, h, (k, side) => {
                if (isWide.Contains(k)) {
                    rim.TryGetValue(colorOf[k], out (long pixels, int sides) at);
                    rim[colorOf[k]] = (at.pixels + 1, at.sides | 1 << side);
                }
            });
            return rim;
        }

        // ふちでいちばん多い色のうち、辺 sides(ビット)の全部に届く物。無ければ NoColor。同じ数なら色の値で決める(塊の番号 = 走査の順に依らない)。
        private static int MostOnRim(Dictionary<int, (long pixels, int sides)> rim, int sides) {
            int ground = NoColor;
            long most = 0;
            foreach (var kv in rim) {
                if ((kv.Value.sides & sides) == sides && (kv.Value.pixels > most || (kv.Value.pixels == most && kv.Key < ground))) {
                    ground = kv.Key;
                    most = kv.Value.pixels;
                }
            }
            return ground;
        }

        /// <summary>色 color(<see cref="PackRgb"/>)が、ふちの背景の色(<see cref="GroundTones"/>)のどれかと、目では見分けの付かない濃さか。</summary>
        internal bool LooksLikeGround(int color) {
            foreach (int tone in GroundTones) {
                if (PackedStep(color, tone) < SheetSeenStep) {
                    return true;
                }
            }
            return false;
        }

        // 画像の 4 辺の画素の塊を順に見る(look の引数は塊の番号と辺の番号。透明な塗りつぶしは飛ばす。角の画素は 2 回)。
        private static void AlongRim(int* labels, int w, int h, Action<int, int> look) {
            for (int side = 0; side < 4; side++) {
                int i = side == 1 ? (h - 1) * w : side == 3 ? w - 1 : 0, step = side < 2 ? 1 : w;
                for (int k = side < 2 ? w : h; k > 0; k--, i += step) {
                    if (labels[i] >= 0) {
                        look(labels[i], side);
                    }
                }
            }
        }

        // 輪郭の外側で色の差を探す幅(画素)。
        internal static int SeenReach(int w, int h) => Math.Max(MixtureWindowRadius, (int)Math.Round(Math.Max(w, h) / (double)SheetSeenReach));

        // 台紙の候補の塊の画素から見た、外側を向いた辺の種類。
        private enum Outline { None, Seen, Unseen, OtherSheet }

        // 候補の塊の画素 row[x] から、向き side(0〜3 = 左・右・下・上)の辺。塊の内側・画像の端・透明な所との境は None。
        // 見える(Seen)のは、外側へまっすぐ reach 画素進む間に、塊の色から SheetSeenStep 以上離れた色があるとき。先にほかの候補(block が 0 でない塊)に当たる辺は、部品との輪郭ではない。
        private static Outline LookOut(int* row, int x, int y, int w, int h, int side, int reach, int* colorOf, int* block) {
            int a = row[x], room = RoomAt(x, y, w, h, side);
            long step = StepTo(side, w);
            if (room == 0 || row[x + step] < 0 || row[x + step] == a) {
                return Outline.None;
            }
            for (int t = 1; t <= Math.Min(reach, room) && row[x + t * step] >= 0; t++) {
                int b = row[x + t * step];
                if (block[b] > 0 && b != a) {
                    return Outline.OtherSheet;
                }
                if (PackedStep(colorOf[b], colorOf[a]) >= SheetSeenStep) {
                    return Outline.Seen;
                }
            }
            return Outline.Unseen;
        }

        // 画素 row[x] から向き step へ、reach 画素の間に最初に当たる、ほかの台紙の塊の色。先に、台紙どうしの色の差(DefaultStepMax)より離れた色に当たれば、間に部品があるので無し。
        private static int ToneAhead(int* row, int x, long step, int reach, int* colorOf, int* sheet) {
            for (int t = 1; t <= reach && row[x + t * step] >= 0; t++) {
                int k = row[x + t * step];
                if (sheet[k] > 0 && k != row[x]) {
                    return colorOf[k];
                }
                if (PackedStep(colorOf[k], colorOf[row[x]]) > DefaultStepMax) {
                    break;
                }
            }
            return NoColor;
        }

        // 台紙の画素 i の色から、向き step へ、なだらかに始まるか: 縁のにじみの幅(MixtureWindowRadius)まで進んでも、差が BackgroundStep 以内のまま。くっきりした輪郭でも、縁をなめらかに描くと最初の 1 画素は
        // 1 階調しか違わないことがあるので、隣の 1 画素だけでは決めない。room は、その向きの画像の端までの画素の数。
        private static bool StartsGently(Color32* px, long i, long step, int room) {
            for (int t = 1; t <= Math.Min(MixtureWindowRadius, room); t++) {
                if (RgbDistance(px[i], px[i + t * step]) > BackgroundStep) {
                    return false;
                }
            }
            return true;
        }

        // 台紙の画素 i から向き step へ、輪郭の無い境か: reach 画素進む間、隣どうしの差が 1 階調(BackgroundStep)以内のまま続き、目に見える差にもならない(余白の面と同じ見方)。
        // StartsGently と違い、1 階調ずつ濃くなっていく陰も輪郭が無いとみる。その代わり、ごく淡い部品のなめらかな縁も入るので、1 か所ずつではなく、境の全体での割合に使う。
        private static bool HasNoOutline(Color32* px, long i, long step, int room, int reach) {
            for (int t = 1; t <= Math.Min(reach, room); t++) {
                if (RgbDistance(px[i + (t - 1) * step], px[i + t * step]) > BackgroundStep || RgbDistance(px[i], px[i + t * step]) >= SheetSeenStep) {
                    return false;
                }
            }
            return true;
        }

        // 画素 row[x] の上下左右が、どれも同じ番号か(輪郭の画素ではない)。ほとんどの画素はここで済むので、向きごとに見る前に確かめる。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsInside(int* row, int x, int y, int w, int h) {
            int a = row[x];
            return x > 0 && x + 1 < w && y > 0 && y + 1 < h && row[x - 1] == a && row[x + 1] == a && row[x - (long)w] == a && row[x + (long)w] == a;
        }

        // 向き side(0〜3 = 左・右・下・上)へ、画像の端まで進める画素の数と、1 画素進むときの番号の差。
        internal static int RoomAt(int x, int y, int w, int h, int side) => side == 0 ? x : side == 1 ? w - 1 - x : side == 2 ? y : h - 1 - y;
        internal static long StepTo(int side, int w) => side == 0 ? -1 : side == 1 ? 1 : side == 2 ? -(long)w : w;

        // 台紙の候補の塊(block の番号 1〜blocks)ごとの、輪郭の辺の数 outline と、そのうち目に見える辺の数 seen、ほかの候補と向き合うか facing。
        // 画像のふちに届かない塊(atRim が偽)では、すぐそば(縁のにじみの幅と、見る幅 SeenReach の真ん中まで)で見える辺だけを seen に数える。線(IsLine)に接する辺は、ほかに辺があれば、どちらにも数えない。
        private static void MeasureOutlines(int* labels, int w, int h, int* colorOf, int* block, int blocks, bool[] atRim, out long[] outline, out long[] seen, out bool[] facing) {
            long[] allOutline = new long[blocks + 1], allSeen = new long[blocks + 1], allLine = new long[blocks + 1], allSeenLine = new long[blocks + 1];
            var allFacing = new bool[blocks + 1];
            int reach = SeenReach(w, h), near = (MixtureWindowRadius + reach) / 2, thin = LineReach(w, h);
            RowLoop.For(0, h, CoreParallelism.Options(), () => (outline: new long[blocks + 1], seen: new long[blocks + 1], line: new long[blocks + 1], seenLine: new long[blocks + 1], facing: new bool[blocks + 1]), (y, found) => {
                int* row = labels + (long)y * w;
                int last = -1, own = 0;     // 直前に見た画素の塊と、その候補の番号
                for (int x = 0; x < w; x++) {
                    int a = row[x];
                    if (a != last) {
                        last = a;
                        own = a < 0 ? 0 : block[a];
                    }
                    if (own == 0 || IsInside(row, x, y, w, h)) {
                        continue;
                    }
                    for (int side = 0; side < 4; side++) {
                        Outline kind = LookOut(row, x, y, w, h, side, reach, colorOf, block);
                        if (kind == Outline.None) {
                            continue;
                        }
                        int seenHere = kind == Outline.Seen && (atRim[own] || LookOut(row, x, y, w, h, side, near, colorOf, block) == Outline.Seen) ? 1 : 0;
                        found.outline[own] += kind == Outline.OtherSheet ? 0 : 1;
                        found.seen[own] += seenHere;
                        found.facing[own] |= kind == Outline.OtherSheet;
                        if (!atRim[own] && kind == Outline.Seen && IsLine(labels, x, y, w, h, side, thin, block)) {
                            found.line[own]++;
                            found.seenLine[own] += seenHere;
                        }
                    }
                }
                return found;
            }, found => {
                lock (allOutline) {
                    for (int b = 1; b <= blocks; b++) {
                        allOutline[b] += found.outline[b];
                        allSeen[b] += found.seen[b];
                        allLine[b] += found.line[b];
                        allSeenLine[b] += found.seenLine[b];
                        allFacing[b] |= found.facing[b];
                    }
                }
            });
            for (int b = 1; b <= blocks; b++) {
                if (allOutline[b] > allLine[b]) {
                    allOutline[b] -= allLine[b];
                    allSeen[b] -= allSeenLine[b];
                }
            }
            outline = allOutline;
            seen = allSeen;
            facing = allFacing;
        }

        // 台紙が、輪郭の切れ目から、台紙とちょうど同じ色の布の中へ続いている所(肌の絵の、上の端に輪郭の無い脚など)を、切れ目で分けて新しい塊にし、labels を書き換える。戻り値は塊の数。
        // 人は、途切れた輪郭をつないで見る。線に開いた切れ目は、先に PartInsideLines で閉じる。線でない輪郭の切れ目は、台紙を升に区切った片を、「布の中らしい縁」の側と「背景らしい縁」の側へ、切り口の長さと、反対の側に入った縁の長さの合計がいちばん短くなるように
        // 分けて行う(BorderCut)。布の中らしい縁 = 目に見える差が近くに無く、なだらかに始まる縁(StartsGently)か、向こう側にも同じ台紙の色が続く細い線の縁(白い毛並みの線など。何かが描いてある)。
        private static int CloseOutlines(Color32* px, int w, int h, int* labels, int flatCount) {
            if (flatCount == 0) {
                return 0;
            }
            using var work = new WorkScratch();
            // colorOf と sheet は、PartInsideLines が作る塊の分だけ余分に取る。
            int* area = work.Int(flatCount, clear: true), colorOf = work.Int(flatCount + MostWideFlats, clear: false);
            bool* clear = work.Bool(flatCount, clear: false);
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                int* row = labels + (long)y * w;
                for (int x = 0, start = 0; x < w; x++) {
                    if (x + 1 < w && row[x + 1] == row[x]) {
                        continue;
                    }
                    if (row[x] >= 0) {
                        Interlocked.Add(ref area[row[x]], x + 1 - start);
                        colorOf[row[x]] = PackRgb(px[(long)y * w + x]);
                        clear[row[x]] = px[(long)y * w + x].a == 0;
                    }
                    start = x + 1;
                }
            });
            int* sheet = SheetFlats(labels, w, h, flatCount, colorOf, WideFlats(area, clear, flatCount, out long least), work, out _, MostWideFlats);
            if (sheet == null) {
                return flatCount;
            }
            flatCount = PartInsideLines(labels, w, h, flatCount, sheet, colorOf, least, work);
            int size = SeenReach(w, h);
            int* part = work.Int(checked(w * h), clear: true);      // 画素 → 片の番号(1 から。0 は台紙でない)
            int parts = PartsOfSheet(labels, w, h, size, sheet, part);
            int* lean = LeanOfParts(px, labels, w, h, size, sheet, colorOf, part, parts, work, out bool inside);
            return inside ? CutParts(labels, w, h, size, part, parts, lean, flatCount, work) : flatCount;
        }

        // 台紙(印 sheet の付いた塊)を、size 画素四方の升ごとの、つながった片に分け、画素ごとの片の番号を part に書く。戻り値は片の数。
        private static int PartsOfSheet(int* labels, int w, int h, int size, int* sheet, int* part) {
            int across = (w + size - 1) / size, down = (h + size - 1) / size;
            var before = new int[down + 1];     // 升の行 → 前の行までの片の数
            RowLoop.For(0, down, CoreParallelism.Options(), v => {
                int* stack = stackalloc int[size * size];
                int y0 = v * size, y1 = Math.Min(h, y0 + size), parts = 0;
                for (int u = 0; u < across; u++) {
                    int x0 = u * size, x1 = Math.Min(w, x0 + size);
                    for (int i = 0; i < size * size; i++) {
                        int x = x0 + i % size, y = y0 + i / size, top = 0;
                        if (x >= x1 || y >= y1 || part[(long)y * w + x] != 0 || labels[(long)y * w + x] < 0 || sheet[labels[(long)y * w + x]] == 0) {
                            continue;
                        }
                        part[(long)y * w + x] = ++parts;
                        stack[top++] = i;
                        while (top > 0) {
                            int at = stack[--top], xx = x0 + at % size, yy = y0 + at / size;
                            for (int side = 0; side < 4; side++) {
                                int nx = xx + (side == 0 ? -1 : side == 1 ? 1 : 0), ny = yy + (side == 2 ? -1 : side == 3 ? 1 : 0);
                                long beside = (long)ny * w + nx;
                                if (nx >= x0 && nx < x1 && ny >= y0 && ny < y1 && part[beside] == 0 && labels[beside] == labels[(long)y * w + x]) {
                                    part[beside] = parts;
                                    stack[top++] = (ny - y0) * size + nx - x0;
                                }
                            }
                        }
                    }
                }
                before[v + 1] = parts;
            });
            for (int v = 0; v < down; v++) {
                before[v + 1] += before[v];
            }
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                int* row = part + (long)y * w;
                for (int x = 0; x < w; x++) {
                    row[x] += row[x] > 0 ? before[y / size] : 0;
                }
            });
            return before[down];
        }

        // 片ごとの、布の中らしい縁の長さ − 背景らしい縁の長さ(片の番号で引く)。画像の端は、背景らしい縁とみる。目に見える細い線は、どちらとも言えない(布に描いた線か、細い部品)。
        // 濃さの違う台紙と直に接する縁は、布の中には無いので、升 1 つ分(reach)の長さに数える。
        // inside = 布の中らしい縁の方が長い片があるか。
        private static int* LeanOfParts(Color32* px, int* labels, int w, int h, int reach, int* sheet, int* colorOf, int* part, int parts, WorkScratch work, out bool inside) {
            int* lean = work.Int(parts + 1, clear: true);
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                int* row = labels + (long)y * w;
                for (int x = 0; x < w; x++) {
                    int own = part[(long)y * w + x];
                    if (own == 0 || IsInside(row, x, y, w, h)) {
                        continue;
                    }
                    for (int side = 0; side < 4; side++) {
                        int room = RoomAt(x, y, w, h, side);
                        long step = StepTo(side, w);
                        if (room > 0 && row[x + step] == row[x]) {
                            continue;
                        }
                        Outline kind = LookOut(row, x, y, w, h, side, reach, colorOf, sheet);
                        if (kind == Outline.None && room > 0) {
                            continue;
                        }
                        if (kind == Outline.OtherSheet) {
                            Interlocked.Add(ref lean[own], colorOf[labels[(long)y * w + x]] == ToneAhead(row, x, step, Math.Min(reach, room), colorOf, sheet) ? 0 : -reach);
                            continue;
                        }
                        bool line = false;
                        for (int t = 2; t <= Math.Min(reach, room) && row[x + t * step] >= 0 && !line; t++) {
                            line = row[x + t * step] == row[x];
                        }
                        if (kind == Outline.Unseen && (line || StartsGently(px, (long)y * w + x, step, room))) {
                            Interlocked.Increment(ref lean[own]);
                        } else if (!line) {
                            Interlocked.Decrement(ref lean[own]);
                        }
                    }
                }
            });
            inside = false;
            for (int p = 1; p <= parts; p++) {
                inside |= lean[p] > 0;
            }
            return lean;
        }

        // 片を 2 つの側に分け、側ごとのつながりを、それぞれ新しい塊(番号は flatCount から)として labels に書く。戻り値は塊の数。
        // 台紙の側も分けるので、布の側に囲まれて残った小さな切れ端は、後で台紙を探すとき(SheetFlats)に、広い塊でないので外れる。
        private static int CutParts(int* labels, int w, int h, int size, int* part, int parts, int* lean, int flatCount, WorkScratch work) {
            // 升の境をはさんで同じ塊が続く、片どうしのつながりと、その長さ。
            int down = (h + size - 1) / size;
            var links = new List<(int a, int b, int length)>[down];
            RowLoop.For(0, down, CoreParallelism.Options(), v => {
                var own = links[v] = new List<(int a, int b, int length)>();
                int y0 = v * size, y1 = Math.Min(h, y0 + size);
                for (int x = size; x < w; x += size) {
                    Along((long)y0 * w + x - 1, w, 1, y1 - y0);
                }
                for (int x = 0; x < w && y1 < h; x += size) {
                    Along((long)(y1 - 1) * w + x, 1, w, Math.Min(size, w - x));
                }
                // 画素 at から step ずつ count 個と、その向こう(over 先)の画素。
                void Along(long at, int step, int over, int count) {
                    int a = 0, b = 0, length = 0;
                    for (int k = 0; k <= count; k++, at += step) {
                        bool joined = k < count && part[at] > 0 && labels[at] == labels[at + over];
                        if (length > 0 && !(joined && part[at] == a && part[at + over] == b)) {
                            own.Add((a, b, length));
                            length = 0;
                        }
                        if (joined) {
                            (a, b) = (part[at], part[at + over]);
                            length++;
                        }
                    }
                }
            });
            int total = parts;
            foreach (List<(int a, int b, int length)> row in links) {
                total += row.Count;
            }
            // 始めの側 = 布の側。布の中らしい縁は少ないので、そこから近所だけを探せば済む(逆にすると、毎回、台紙の全部をたどる)。どちらとも決まらない所は、台紙のまま。
            var cut = new BorderCut(parts, total, work);
            for (int p = 1; p <= parts; p++) {
                if (lean[p] > 0) {
                    cut.LinkStart(p, lean[p]);
                } else {
                    cut.LinkEnd(p, -lean[p]);
                }
            }
            foreach (List<(int a, int b, int length)> row in links) {
                foreach ((int a, int b, int length) in row) {
                    cut.Link(a, b, length);
                }
            }
            cut.Solve();
            int* root = work.Int(parts + 1, clear: false);
            for (int p = 0; p <= parts; p++) {
                root[p] = p;
            }
            foreach (List<(int a, int b, int length)> row in links) {
                foreach ((int a, int b, _) in row) {
                    if (cut.IsStartSide(a) == cut.IsStartSide(b)) {
                        Union(root, a, b);
                    }
                }
            }
            int count = flatCount;
            int* flat = work.Int(parts + 1, clear: false);      // 片 → 新しい塊
            for (int p = 1; p <= parts; p++) {
                int r = Find(root, p);      // 根は、まとまりの中でいちばん小さい番号
                flat[p] = r == p ? count++ : flat[r];
            }
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                int* row = labels + (long)y * w, own = part + (long)y * w;
                for (int x = 0; x < w; x++) {
                    row[x] = own[x] > 0 ? flat[own[x]] : row[x];
                }
            });
            return count;
        }

        // 領域ごとの、台紙と接する辺(SheetContact・GentleContact・GuessedContact・VagueContact)と、台紙とちょうど同じ色の画素(PlainPixels に足す)を数える。
        private void MeasureSheetContact(Color32* px) {
            int w = Width, h = Height, reach = SeenReach(w, h);
            int* labels = Labels;
            bool[] sheet = Sheet;
            int[] contact = new int[RegionCount + 1], gentle = new int[RegionCount + 1], guessed = new int[RegionCount + 1], vague = new int[RegionCount + 1];
            int[] tones = SheetTones, plain = PlainPixels;
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                int* row = labels + (long)y * w;
                // 同じ領域の続きごとに見る(数は、続きの終わりで 1 度に足す)。
                for (int start = 0, end = 0; start < w; start = end) {
                    int own = row[start];
                    while (end < w && row[end] == own) {
                        end++;
                    }
                    if (own <= 0) {
                        continue;
                    }
                    if (!sheet[own]) {
                        int same = 0;
                        for (long i = (long)y * w + start; i < (long)y * w + end; i++) {
                            int color = PackRgb(px[i]);
                            for (int t = 0; t < tones.Length; t++) {
                                same += tones[t] == color ? 1 : 0;
                            }
                        }
                        if (same > 0) {
                            Interlocked.Add(ref plain[own], same);
                        }
                        continue;
                    }
                    for (int x = start; x < end; x++) {
                        for (int side = 0; side < 4 && !IsInside(row, x, y, w, h); side++) {
                            int room = RoomAt(x, y, w, h, side), beside = room > 0 ? row[x + StepTo(side, w)] : 0;
                            if (beside == own || beside <= 0 || sheet[beside]) {
                                continue;
                            }
                            long i = (long)y * w + x, step = StepTo(side, w);
                            Interlocked.Increment(ref contact[beside]);
                            if (StartsGently(px, i, step, room)) {
                                Interlocked.Increment(ref gentle[beside]);
                            }
                            if (RgbDistance(px[i], px[i + step]) == 0) {
                                Interlocked.Increment(ref guessed[beside]);
                            }
                            if (HasNoOutline(px, i, step, room, reach)) {
                                Interlocked.Increment(ref vague[beside]);
                            }
                        }
                    }
                }
            });
            SheetContact = contact;
            GentleContact = gentle;
            GuessedContact = guessed;
            VagueContact = vague;
        }

        // 濃さの違う色(tones)で塗り分けた台紙の、境目の小さな塊を、台紙(印 sheet)に足す。足さないと、境目に沿った細い線や切れ端が、台紙から外れて残る。次の順に足す。
        // 1. 台紙とちょうど同じ色で、輪郭の辺の過半が、近く(SeenReach)の台紙へ向いている塊(広い塊(WideFlats)の下限に届かない切れ端)。布の中の、台紙とちょうど同じ色の明るい所は、
        //    縁のひと所が淡い輪郭ごしに台紙へ向くだけなので、入らない。
        // 2. 画素の過半が、なめらかな縁の塊。縁の画素 = 縦か横の両側の近くに違う色の台紙があり、色がその間の物。
        private static void AddToneEdges(int* labels, int w, int h, int flatCount, int* colorOf, int* sheet, int[] tones, WorkScratch scratch) {
            bool* other = scratch.Bool(flatCount, clear: false);    // 今の回では見ない塊
            int* votes = scratch.Int(flatCount, clear: false);      // 塊ごとの、当てはまる辺(2 では画素)の数 − 当てはまらない数
            int reach = SeenReach(w, h), widest = 0;        // widest = 台紙の色どうしの、いちばん大きい差
            foreach (int a in tones) {
                foreach (int b in tones) {
                    widest = Math.Max(widest, PackedStep(a, b));
                }
            }
            foreach (bool pieces in new[] { true, false }) {
                bool any = false;
                for (int k = 0; k < flatCount; k++) {
                    votes[k] = 0;
                    other[k] = sheet[k] != 0 || PackedStep(colorOf[k], tones[0]) > widest || Array.IndexOf(tones, colorOf[k]) >= 0 != pieces;
                    any |= !other[k];
                }
                if (!any) {
                    continue;
                }
                RowLoop.For(0, h, CoreParallelism.Options(), y => {
                    int* row = labels + (long)y * w;
                    for (int x = 0; x < w; x++) {
                        int own = row[x];
                        if (own < 0 || other[own]) {
                            continue;
                        }
                        int color = colorOf[own], net = 0;
                        if (pieces) {
                            for (int side = 0; side < 4; side++) {
                                int room = RoomAt(x, y, w, h, side);
                                long step = StepTo(side, w);
                                if (room > 0 && row[x + step] != own) {
                                    net += ToneAhead(row, x, step, Math.Min(reach, room), colorOf, sheet) != NoColor ? 1 : -1;
                                }
                            }
                        } else {
                            net = -1;
                            for (int side = 0; side < 4 && net < 0; side += 2) {
                                int a = ToneAhead(row, x, StepTo(side, w), Math.Min(reach, RoomAt(x, y, w, h, side)), colorOf, sheet);
                                int b = ToneAhead(row, x, StepTo(side + 1, w), Math.Min(reach, RoomAt(x, y, w, h, side + 1)), colorOf, sheet);
                                net = a != NoColor && b != NoColor && a != b && PackedStep(color, a) <= PackedStep(a, b) && PackedStep(color, b) <= PackedStep(a, b) ? 1 : -1;
                            }
                        }
                        if (net != 0) {
                            Interlocked.Add(ref votes[own], net);
                        }
                    }
                });
                for (int k = 0; k < flatCount; k++) {
                    sheet[k] = votes[k] > 0 ? 1 : sheet[k];
                }
            }
        }

        // 広い塊 wide のうち、くっきり塗り分けた 1 色の面だけを残す: 輪郭の過半で、隣の画素との差が BackgroundStep を超える物。台紙と同じ色(tones)の物は除く(MeasureSheetContact が画素ごとに数える)。
        // なめらかなグラデーションの中にも、同じ色の広い帯はできるが、隣とは 1 階調しか違わない(平塗りではない)。labels は塊の番号、colorOf は塊ごとの色。
        private static List<(int flat, int area)> KeepCrisp(Color32* px, int* labels, int w, int h, int flatCount, List<(int flat, int area)> wide, int* colorOf, int[] tones, WorkScratch scratch) {
            int* block = scratch.Int(flatCount, clear: true);       // 塊 → wide の中の順番(1 から)
            for (int i = 0; i < wide.Count; i++) {
                block[wide[i].flat] = i + 1;
            }
            var crisp = new long[wide.Count + 1];       // くっきりした辺の数 − なだらかな辺の数
            RowLoop.For(0, h, CoreParallelism.Options(), () => new long[wide.Count + 1], (y, found) => {
                int* row = labels + (long)y * w;
                for (int x = 0; x < w; x++) {
                    int own = row[x] < 0 ? 0 : block[row[x]];
                    if (own == 0 || IsInside(row, x, y, w, h)) {
                        continue;
                    }
                    for (int side = 0; side < 4; side++) {
                        long step = StepTo(side, w);
                        if (RoomAt(x, y, w, h, side) > 0 && row[x + step] >= 0 && row[x + step] != row[x]) {
                            long i = (long)y * w + x;
                            found[own] += RgbDistance(px[i], px[i + step]) > BackgroundStep ? 1 : -1;
                        }
                    }
                }
                return found;
            }, found => {
                lock (crisp) {
                    for (int i = 1; i < crisp.Length; i++) {
                        crisp[i] += found[i];
                    }
                }
            });
            var kept = new List<(int flat, int area)>();
            for (int i = 0; i < wide.Count; i++) {
                if (crisp[i + 1] > 0 && Array.IndexOf(tones, colorOf[wide[i].flat]) < 0) {
                    kept.Add(wide[i]);
                }
            }
            return kept;
        }

        // 塊の印から、領域の印を作る(regionOf = 塊 → 領域の番号。0 以下は領域になっていない塊)。
        private void MarkSheet(in FlatMarks marks, int* regionOf, int flatCount, int regions) {
            if (marks.Sheet == null) {
                return;
            }
            Sheet = new bool[regions + 1];
            SheetTones = marks.SheetTones;
            for (int k = 0; k < flatCount; k++) {
                Sheet[Math.Max(regionOf[k], 0)] |= regionOf[k] > 0 && marks.Sheet[k] != 0;
            }
            if (marks.Crisp == null) {
                return;
            }
            PlainPixels = new int[regions + 1];
            foreach ((int k, int area) in marks.Crisp) {
                PlainPixels[Math.Max(regionOf[k], 0)] += regionOf[k] > 0 ? area : 0;
            }
        }
    }
}
