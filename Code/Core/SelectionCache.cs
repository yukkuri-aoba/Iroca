// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>
    /// 選択結果(マスクを掛ける直前の strength=「生の選択」と後段の bbox)をゾーン別にキャッシュする。
    /// 「ターゲット色/再着色パラメータだけ変えた」プレビュー再生成では、選択フェーズ
    /// (Match/Highlight/FloodFill/穴埋め/境界/ブラー)の結果は不変なので、再計算せず
    /// キャッシュした strength を復元し、マスクを掛け直して再着色フェーズ以降だけを走らせる(=「1回の変更ごと」の高速化)。
    ///
    /// キーは **選択に影響する入力だけ** から作る(<see cref="PixelProcessor.BuildSelectionKey"/>)。
    /// 出力彩度・シャドウ脱彩・wash・再着色アンカーは含めない(=これらの変更ではヒットして選択を再利用する)。
    /// ターゲット色・valueBlend もそのものは含めないが、選択を変える派生の bool(白へ抜ける途中のほぼ白を戻すか)は
    /// 含めるので、その bool が変わる変更ではミスする。tolerance・サンプル色・edgeSoftness・各しきいなどが
    /// 変われば別キー=ミス=再計算。曖昧なものは安全側で「選択影響」に含める(ミスが増えるだけ)。
    /// マスクの中身はキーに入れない。含めるマスクは保存する strength に効かない(掛けるのは復元の後)。
    /// 除外マスク(共通・ゾーン)は保存時の配列を持ち、別の配列なら呼び出し側の判定(<see cref="MaskReuseCheck"/>)で
    /// 使えるかを決める。判定が通るのは中身が同じとき(Undo で戻した・同じ中身に作り直した)だけ。除外は連結成分の直前にも
    /// 掛け直す(線の向こうの成分を切る)ので、除外が 1 画素でも変われば、照合が変わらなくても選択は変わりうる。
    ///
    /// strength は作業配列のプールから借りた領域で後段が破壊的に書き換えるため、Store では必ずコピーを取る。
    /// 復元結果が「同一入力でフル計算した strength」と完全一致するので出力はビット不変。
    /// テクスチャ/寸法変更時は呼び出し側(PreviewPipeline)が Clear する。
    ///
    /// strength のコピーは Mono のヒープの外に、行ごとのランレングス(<see cref="NativeRunLengthFloats"/>。可逆でビットまで同じに
    /// 戻る)で置く。選択の強さは 0 と 1 の長い連なりが大半なので、全画素の float(1 ゾーン 4K で 64MB・8K で 256MB)より
    /// 小さく畳める。全部ばらばらの値でも、全画素の float に行の表とヘッダを足した大きさで収まる。標本だけを控える作り
    /// (<see cref="ForSamples"/>)は、標本の並びのまま <see cref="NativeFloatBuffer"/> に置く。
    /// Mono のヒープは縮まないので、ヒープに置くとテクスチャを替えてもウィンドウを閉じても OS へ戻らない。
    /// 配列は外へ渡さず、中身を戻して写す。写すのは lock の外(全画素を戻す間、メインスレッドの Clear・RetainOnly を
    /// 待たせない)で、写している間は写す側が強さの参照を 1 つ持つ(NativeBuffer と同じ参照の数)。辞書から外すときは
    /// 辞書の分の参照を返すので、写している途中なら、写し終えて返した時点で解放される。
    /// Clear・Dispose の後に、それより前に始まった Store が終わっても保存しない(世代で見分ける)。Clear の後に始まった
    /// Store でも、取り消した計算のもの(Clear の前の画素で作った選択)は保存しない(Store に渡す ct で見分ける)。
    /// ウィンドウを閉じるときは <see cref="Dispose"/> で全部解放し、以後の Store は保存しない。
    ///
    /// 選択の項目には、再着色の段の控え(<see cref="Attachment"/>。0.5.0 の E1。中身は PixelProcessor の段の控え)を 1 つ
    /// 添えられる。控えは項目と同じ寿命で、項目を外す・差し替える(選択の鍵が変わった・Clear・RetainOnly・Dispose)ときに
    /// 一緒に手放す。使う側は <see cref="TakeAttachment"/> で項目から取り出し、使い終えたら <see cref="PutAttachment"/> で
    /// 戻す(鍵が合わなければ戻さずにその場で手放す)。
    /// </summary>
    internal sealed unsafe class SelectionCache : IDisposable {
        /// <summary>
        /// 選択の項目に添えるもの(段の控え)。持ち主は項目で、項目を外すときに <see cref="Release"/> する。
        /// </summary>
        internal abstract class Attachment {
            internal abstract void Release();

            /// <summary>中身が持つヒープの外のバイト数(計測用)。</summary>
            internal abstract long Bytes { get; }
        }

        // 段の控えを持つかの既定(環境変数 IROCA_STAGE_MEMO=0 で持たない。計測で使い回しの有無を比べるため)。
        private static readonly bool s_keepAttachmentsDefault =
            Environment.GetEnvironmentVariable("IROCA_STAGE_MEMO") != "0";

        /// <summary>
        /// 段の控えを持つか(既定は持つ)。持たないと、色だけ変えた手でも再着色の段を毎回やり直す(出力は同じ)。
        /// 鍵の漏れを確かめる検査(ハーネスの --stagememo-audit)が、持つときと持たないときの出力を比べるのに使う。
        /// </summary>
        internal bool KeepAttachments { get; set; } = s_keepAttachmentsDefault;

        private int _attachmentHits;

        /// <summary>段の控えを使い回した回数(検証用。<see cref="NoteAttachmentHit"/> が数える)。</summary>
        internal int AttachmentHits => Volatile.Read(ref _attachmentHits);

        internal void NoteAttachmentHit() => Interlocked.Increment(ref _attachmentHits);

        private int _statsHits;

        /// <summary>除外・含めるマスクだけが変わった手で、段の控えのマスクに依らない部分を引き取った回数(検証用。<see cref="NoteStatsHit"/> が数える)。</summary>
        internal int StatsHits => Volatile.Read(ref _statsHits);

        internal void NoteStatsHit() => Interlocked.Increment(ref _statsHits);

        /// <summary>添えている段の控えのバイト数の合計(計測用)。</summary>
        internal long AttachmentBytes {
            get {
                long sum = 0;
                lock (_gate) {
                    foreach (var e in _byZone.Values) {
                        sum += e.Memo?.Bytes ?? 0;
                    }
                }
                return sum;
            }
        }

        // 項目の番号(作るたびに進める。控えを、作った時の項目にだけ戻すため)。
        private static long s_nextEntryId;

        /// <summary>
        /// 選択を決めた材料の控え。鍵が違っても、これが同じ(<see cref="SameAs"/>)なら選択の強さは 1 ビットも違わない、という物だけを入れる。
        /// 許容範囲を 1 段動かしても選ぶ領域が変わらなかった手で、項目の鍵だけを付け替えて使い回す(<see cref="TryRekey"/>)。
        /// </summary>
        internal abstract class DecisionNote {
            internal abstract bool SameAs(DecisionNote other);
        }

        private int _decisionHits;
        /// <summary>材料が同じで鍵を付け替えた数(検査用)。</summary>
        internal int DecisionHits => Volatile.Read(ref _decisionHits);
        /// <summary>
        /// 保存時の除外マスク(共通・ゾーン。null は除外なし)のままでも、今の除外マスクで計算し直したのと同じ選択に
        /// なるか(中身が同じか)。true なら保存した選択を使う。
        /// </summary>
        internal delegate bool MaskReuseCheck(ulong* storedCommon, ulong* storedZone);

        /// <summary>後段(穴埋め・境界回復・ブラー・デコンタミ・統計)が走査する範囲。余白を足した後の値で、Has=false は空。</summary>
        internal struct PostBox {
            public bool Has;
            public int MinX, MinY, MaxX, MaxY;
        }

        private sealed class Entry {
            public string Key;
            // 項目の番号(TryCopy が返す。控えを戻すときに同じ項目かを見る)。
            public long Id;
            // 添えた段の控え(無ければ null)。項目が持ち主。
            public Attachment Memo;
            // 選択を決めた材料(無ければ null)。
            public DecisionNote Decision;
            // マスクを掛ける直前の strength のコピー(w×h。通常の作り)。辞書が参照を 1 つ持つ
            public NativeRunLengthFloats Strength;
            // 標本だけを控える作り(ForSamples)の、標本の並びの strength(長さは標本の数)。辞書が参照を 1 つ持つ。
            // Strength と SampleValues は、どちらか一方だけを持つ。
            public NativeFloatBuffer SampleValues;
            public PostBox Box;
            // この選択が正しい除外マスク(MaskSnapshot の層。参照を 1 つ持つ。編集側は書く前に写すので中身は変わらない)。
            // 判定を通って使い回したら、そのときのマスクに差し替える(次の判定の差分を小さくする)。
            public NativeBitMask Common, ZoneMask;
            public int MaskW, MaskH;   // Common・ZoneMask の寸法(マスクの寸法は選択の鍵に入るので、使い回しても変わらない)
            public int W, H;
        }

        private readonly Dictionary<string, Entry> _byZone = new Dictionary<string, Entry>();
        // 標本だけを控える作り(ForSamples)のときの、控える画素の添字。null なら全画素を控える通常の作り。
        private readonly int[] _samples;

        public SelectionCache() { }

        private SelectionCache(int[] samples) {
            _samples = samples;
        }

        /// <summary>
        /// 選択の強さを、画素 <paramref name="indices"/>(作業座標の y*w+x)の値だけ控える作り。全画素の控え(ランレングスで
        /// 畳んだもの。大きさは選択の形しだいで、最悪は 1 ゾーン 4K で 64MB・8K で 256MB 余り)を持たずに、決まった画素の強さを知りたいときに使う(自動化の調査が、粗い格子と聞かれた場所だけを読む)。
        /// 控えるのは計算した強さそのものなので、<see cref="TryReadSamples"/> が返す値は、全画素を控えて
        /// <see cref="TryReadLatest"/> で同じ画素を読んだ値とビットまで同じ。
        /// この作りでは選択を使い回せない(<see cref="TryCopy"/> はいつも外れ、選択は毎回計算する)。<see cref="TryReadLatest"/> も使えない。
        /// </summary>
        public static SelectionCache ForSamples(int[] indices) {
            if (indices == null) {
                throw new ArgumentNullException(nameof(indices));
            }
            return new SelectionCache(indices);
        }
        /// <summary>全画素の選択を控える通常の作りか(<see cref="ForSamples"/> で作ったものは false)。</summary>
        internal bool KeepsWholeSelection => _samples == null;

        // 計算はバックグラウンドスレッドで走り、Clear・RetainOnly・Dispose はメインスレッドから来る。
        // 辞書・世代はこの lock の中でだけ触る。写す側が参照を足すのも lock の中(辞書にある間に足す)。
        private readonly object _gate = new object();
        private int _epoch;            // Clear・Dispose のたびに進める
        private bool _disposed;
        private int _maskReuseCount;
        // 原本(入力スナップショット)の画素のハッシュ(色の表のキャッシュの鍵。PixelProcessor.Palette.cs)。選択と同じく
        // 原本が替われば呼び出し側が Clear するので、覚えたハッシュも同じ決まりで捨てる。毎回全画素を読み直さないため
        // (4K で 21〜29ms・8K で 59〜79ms)。寸法ごとに 1 つ(プレビューは縮小段と確定段で別の選択キャッシュを持つ)。
        private bool _hasSourceHash;
        private int _sourceW, _sourceH;
        private ulong _sourceHash;
        // 新しい選択(T5)の領域と素材の地図(テクスチャの色だけで決まる)。原本が替われば呼び出し側が Clear するので、寸法だけで
        // 見分ける(覚えたハッシュと同じ決まり)。Clear・Dispose で手放す。
        private ISharedScene _scene;
        // 地図を背景で作っている途中(BeginSceneBuild)。持ち主は作っているタスク(出来たら _scene へ置く)。Clear・Dispose で外す
        // (待っていた側は、外された物の完了を待ってから、地図が無ければ自分で作る)。
        private PendingScene _pending;
        // 自動調整の流れ専用のキャッシュが、塗る側のキャッシュ(_lentDonor)の作りかけを借りる約束(ShareSceneFrom)。
        // AcquireScene が作りかけの完了を待ち、出来た地図を donor から借りる。メインスレッドでは待たない。
        private PendingScene _lentPending;
        private SelectionCache _lentDonor;

        private sealed class PendingScene {
            public int W, H;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        /// <summary>除外マスクが保存時と違っていたが、判定を通って使い回した回数(検証用)。</summary>
        internal int MaskReuseCount => Volatile.Read(ref _maskReuseCount);

        /// <summary>
        /// 除外マスクなしで保存したものを引く(<see cref="TryCopy"/> の配列版)。キャッシュにあれば true を返し、
        /// strengthDst があればそこへ strength を写す(長さ w*h 以上)。strengthDst が null なら有無だけを見る。
        /// 製品は呼ばない。<see cref="Store"/> と組で、検証(ハーネスの自己検査と、出力の不変を確かめる道具。後者は反射で
        /// 名前を引く)が、選択キャッシュの入れ替え・残す規則を画素なしで確かめるのに使う口なので、消さない。
        /// </summary>
        public bool TryGet(string zoneId, string key, int w, int h, float[] strengthDst = null) {
            if (strengthDst == null) {
                return TryCopy(zoneId, key, w, h, null, null, null, null, out _);
            }
            if (strengthDst.Length < w * h) {
                throw new ArgumentException("strengthDst が w*h より短い", nameof(strengthDst));
            }
            fixed (float* p = strengthDst) {
                return TryCopy(zoneId, key, w, h, p, null, null, null, out _);
            }
        }

        /// <summary>
        /// キャッシュにあれば true と box を返し、strengthDst があればそこへ strength を写す(長さ w*h 以上)。
        /// strengthDst が null なら有無だけを見る。除外マスク(common・zoneMask)が保存時の配列と違えば、reusable が
        /// true を返したときだけ使う(reusable が null なら使わない)。reusable は lock の外で呼ぶ。
        /// </summary>
        public bool TryCopy(string zoneId, string key, int w, int h, float* strengthDst,
            NativeBitMask common, NativeBitMask zoneMask, MaskReuseCheck reusable, out PostBox box)
            => TryCopy(zoneId, key, w, h, strengthDst, common, zoneMask, reusable, out box, out _);

        /// <summary>
        /// <see cref="TryCopy(string, string, int, int, float*, NativeBitMask, NativeBitMask, MaskReuseCheck, out PostBox)"/> に、
        /// 使った項目の番号(<paramref name="entryId"/>。外れたら 0)を足したもの。番号は段の控えを取り出す・戻すときに渡す。
        /// </summary>
        public bool TryCopy(string zoneId, string key, int w, int h, float* strengthDst,
            NativeBitMask common, NativeBitMask zoneMask, MaskReuseCheck reusable, out PostBox box, out long entryId)
            => TryRead(zoneId, key, w, h, strength => {
                if (strengthDst != null) {
                    strength.CopyTo(strengthDst, w, h);
                }
            }, common, zoneMask, reusable, out box, out entryId);

        /// <summary>
        /// <see cref="TryCopy(string, string, int, int, float*, NativeBitMask, NativeBitMask, MaskReuseCheck, out PostBox, out long)"/> の、全画素へ
        /// 広げずに畳んだままの強さを read へ渡す形(read の間だけ読める。操作中のコマが 1 行ずつ広げて縮めるため)。
        /// </summary>
        internal bool TryRead(string zoneId, string key, int w, int h, Action<NativeRunLengthFloats> read,
            NativeBitMask common, NativeBitMask zoneMask, MaskReuseCheck reusable, out PostBox box, out long entryId) {
            box = default;
            entryId = 0;
            if (string.IsNullOrEmpty(zoneId) || _samples != null) {
                return false;   // 標本だけの控えからは選択を復元できない
            }
            Entry e;
            NativeBitMask storedCommon, storedZone;
            lock (_gate) {
                if (!_byZone.TryGetValue(zoneId, out e) || e.Key != key || e.W != w || e.H != h) {
                    return false;
                }
                // 判定は lock の外なので、その間に辞書から外されても読めるよう参照を足す。
                storedCommon = e.Common?.AddRef();
                storedZone = e.ZoneMask?.AddRef();
                e.Strength.AddRef();
            }
            bool reused = false;
            try {
                if (!ReferenceEquals(storedCommon, common) || !ReferenceEquals(storedZone, zoneMask)) {
                    if (reusable == null || !reusable(NativeBitMask.BitsOf(storedCommon), NativeBitMask.BitsOf(storedZone))) {
                        return false;
                    }
                    reused = true;
                }
                read(e.Strength);
            } finally {
                if (reused) {
                    lock (_gate) {
                        if (_byZone.TryGetValue(zoneId, out var cur) && ReferenceEquals(cur, e)) {
                            ReleaseMasks(e);
                            e.Common = common?.AddRef();
                            e.ZoneMask = zoneMask?.AddRef();
                        }
                    }
                }
                storedCommon?.Release();
                storedZone?.Release();
                // 中断中に最後の参照だった場合は NativeBuffer が解放せずにアンロードまで持つ。
                e.Strength.Release();
            }
            if (reused) {
                Interlocked.Increment(ref _maskReuseCount);
            }
            box = e.Box;   // 作った後は変えない項目
            entryId = e.Id;
            return true;
        }

        /// <summary>
        /// ゾーンの今の項目が番号 entryId(<see cref="TryRead"/> が返した番号)のものなら、その選択を決めた材料。項目が替わった・材料を添えずに
        /// 保存した、なら null。選択を取り出した手が、決め直さずに同じ決定を使うために引く。
        /// </summary>
        internal DecisionNote DecisionOf(string zoneId, long entryId) {
            if (string.IsNullOrEmpty(zoneId) || entryId == 0) {
                return null;
            }
            lock (_gate) {
                return _byZone.TryGetValue(zoneId, out var e) && e.Id == entryId ? e.Decision : null;
            }
        }

        /// <summary>
        /// ゾーンの項目が、鍵は違っても同じ材料 decision から決めた選択なら、鍵を key へ付け替えて true を返す。項目の番号と、添えた段の控えは
        /// そのまま残る。除外マスクは見ない(呼ぶ側は、続けて <see cref="TryCopy(string, string, int, int, float*, NativeBitMask, NativeBitMask, MaskReuseCheck, out PostBox, out long)"/>
        /// で取り出し、そこで比べる)。控えを持たない作り(<see cref="KeepAttachments"/> が偽)と、
        /// 取り消された処理(<see cref="Clear"/> の後の項目は新しい原本のもの。<see cref="StoreFrom"/> と同じ約束)では、いつも false。
        /// </summary>
        internal bool TryRekey(string zoneId, string key, DecisionNote decision, int w, int h, CancellationToken ct) {
            if (!KeepAttachments || decision == null || string.IsNullOrEmpty(zoneId)) {
                return false;
            }
            lock (_gate) {
                if (_disposed || ct.IsCancellationRequested || _samples != null || !_byZone.TryGetValue(zoneId, out var e) || e.W != w || e.H != h
                    || e.Decision == null || !decision.SameAs(e.Decision)) {
                    return false;
                }
                e.Key = key;
            }
            Interlocked.Increment(ref _decisionHits);
            return true;
        }

        /// <summary>
        /// 除外マスクなし・bbox なしで保存する(<see cref="StoreFrom"/> の配列版)。製品は呼ばない。
        /// <see cref="TryGet"/> と組の、検証だけが使う口(消さない理由はそちらに書いた)。
        /// </summary>
        public void Store(string zoneId, string key, float[] strength, int w, int h,
            CancellationToken ct = default) {
            if (strength.Length < w * h) {
                throw new ArgumentException("strength が w*h より短い", nameof(strength));
            }
            fixed (float* p = strength) {
                StoreFrom(zoneId, key, p, default, null, null, 0, 0, w, h, ct);
            }
        }

        /// <summary>
        /// strength(長さ w*h 以上)を写して保存する。common・zoneMask は、この選択を計算したときの除外マスク
        /// (MaskSnapshot の層。参照を足して持つ)で、寸法は maskW×maskH。ct が取り消されていたら保存しない: 取り消した計算(テクスチャの
        /// 読み直しの前の画素で作った選択)を、Clear の後に保存させないため。呼び出し側は Clear の前に必ず取り消す。
        /// 戻り値は保存した項目の番号(<see cref="TryCopy"/> が返すのと同じ番号。計算し直した手でも、終わった段の控えをこの項目に添えられる)。
        /// 保存しなかったときと、標本だけを控える作り(取り出しがいつも外れるので、控えを添えても使われない)では 0。
        /// </summary>
        public long StoreFrom(string zoneId, string key, float* strength,
            in PostBox box, NativeBitMask common, NativeBitMask zoneMask, int maskW, int maskH, int w, int h,
            CancellationToken ct = default, DecisionNote decision = null) {
            if (string.IsNullOrEmpty(zoneId) || (_samples != null && _samples.Length == 0)) {
                return 0;
            }
            // 標本だけを控える作りでは、控える長さは標本の数。
            int len = _samples != null ? _samples.Length : w * h;
            // 通常の作りは、畳んだ大きさを先に数える(1 回目の走査)。lock の外で、前のエントリを辞書に置いたまま数える
            // (数えている間も前の選択を読める。前の領域を持ったまま数える山も作らない)。
            NativeRunLengthFloats.Layout layout = null;
            if (_samples == null) {
                if (ct.IsCancellationRequested) {
                    return 0;
                }
                layout = NativeRunLengthFloats.Measure(strength, w, h);
            }
            int epoch;
            NativeFloatBuffer sampleBuf = null;
            NativeRunLengthFloats runBuf = null;
            lock (_gate) {
                if (_disposed || ct.IsCancellationRequested) {
                    return 0;
                }
                epoch = _epoch;
                // 同じゾーンの前のエントリを外す。誰も写していなくて(参照が辞書の分だけ)大きさが合えば、辞書の分の
                // 参照ごと領域を使い回す。そうでなければ先に返す(古いのと新しいのを同時に持つ山を作らない)。
                // 辞書から外した後は誰も参照を足さない(足すのは辞書にある間だけ)。
                if (_byZone.TryGetValue(zoneId, out var old)) {
                    _byZone.Remove(zoneId);
                    ReleaseMasks(old);
                    ReleaseMemo(old);
                    if (old.SampleValues != null) {
                        if (_samples != null && old.SampleValues.RefCount == 1 && old.SampleValues.Length == len) {
                            sampleBuf = old.SampleValues;
                        } else {
                            old.SampleValues.Release();
                        }
                    }
                    if (old.Strength != null) {
                        if (layout != null && old.Strength.RefCount == 1 && FitsForReuse(old.Strength.CapacityWords, layout.TotalWords)) {
                            runBuf = old.Strength;
                        } else {
                            old.Strength.Release();
                        }
                    }
                }
            }
            bool published = false;
            Entry pending = null;
            try {
                if (_samples != null) {
                    sampleBuf ??= new NativeFloatBuffer(len);
                    sampleBuf.GatherFrom(strength, (long)w * h, _samples);
                } else {
                    runBuf ??= new NativeRunLengthFloats(layout.TotalWords);
                    runBuf.Write(strength, layout);
                }
                var entry = new Entry {
                    Key = key,
                    Decision = decision,
                    Id = Interlocked.Increment(ref s_nextEntryId),
                    Strength = runBuf,
                    SampleValues = sampleBuf,
                    Box = box,
                    Common = common?.AddRef(),
                    ZoneMask = zoneMask?.AddRef(),
                    MaskW = maskW,
                    MaskH = maskH,
                    W = w,
                    H = h,
                };
                pending = entry;
                lock (_gate) {
                    // 取り消しは lock の外でも起きるが、呼び出し側は「取り消し → Clear」の順なので、Clear の後に
                    // ここへ来た計算は必ず取り消し済みとして見える。
                    if (_disposed || epoch != _epoch || ct.IsCancellationRequested) {
                        return 0;
                    }
                    // 写している間に別の Store が同じゾーンへ入れていたら、そちらを外す(後から来た方を残す)。
                    // 外すのは差し替えた後(差し替えで例外が出ても、解放済みの項目を辞書に残さない)。
                    _byZone.TryGetValue(zoneId, out var other);
                    _byZone[zoneId] = entry;
                    published = true;
                    if (other != null) {
                        Detach(other);
                    }
                }
                return _samples != null ? 0 : entry.Id;
            } finally {
                // 載せなかった領域を返す(中断中は NativeBuffer が解放せずにアンロードまで持つ。並列で写している途中の
                // 領域を、ほかのスレッドがまだ書いていることがある)。
                if (!published) {
                    sampleBuf?.Release();
                    runBuf?.Release();
                    if (pending != null) {
                        ReleaseMasks(pending);
                    }
                }
            }
        }

        /// <summary>
        /// ゾーンの最後に保存した選択の強さのうち、画素 indices の値を dst へ写す。キーは問わない(表示中の
        /// プレビューを作った選択か、作り直しの途中ならその新しいほう)。寸法が w×h でなければ false。
        /// 右クリックの宛先を、クリックした場所を塗っているゾーンに合わせるのに使う(PreviewView.ContextMenu)。
        /// lock の中で読むので、Store が同じ領域へ書いている最中の値は読まない(Store は辞書から外してから書く)。
        /// 辞書にあるエントリは lock の中では解放されない(解放は Detach で、これも lock の中)。
        /// 保存しているのは除外マスクを掛ける前の選択なので、表示中の選択に合わせて除外の画素は 0 にして返す
        /// (含めるマスクは掛けない。表示では除外の後に掛ける)。
        /// </summary>
        public bool TryReadLatest(string zoneId, int w, int h, int[] indices, float[] dst) {
            if (string.IsNullOrEmpty(zoneId) || indices == null || dst == null) {
                return false;
            }
            lock (_gate) {
                if (_samples != null || _disposed || !_byZone.TryGetValue(zoneId, out var e) || e.W != w || e.H != h
                    || e.Strength == null) {
                    return false;
                }
                e.Strength.ReadAt(indices, dst);
                ZeroExcluded(e, indices, dst, w, h);
                return true;
            }
        }

        // 前の領域を使い回すか。足りて、かつ要る大きさの 2 倍以下のときだけ(大きく余らせた領域を持ち続けない。
        // 選択の形で大きさが毎回変わるので、ぴったりの一致は求めない)。
        private static bool FitsForReuse(long capacityWords, long neededWords) {
            return capacityWords >= neededWords && capacityWords <= 2 * neededWords;
        }

        /// <summary>
        /// 標本だけを控える作り(<see cref="ForSamples"/>)で、ゾーンの最後に保存した選択の強さを、標本の並びのまま dst へ写す
        /// (dst の長さは標本の数以上)。<see cref="TryReadLatest"/> と同じく、除外の画素は 0 にして返す(含めるマスクは掛けない)。
        /// 通常の作り・寸法が w×h でない・まだ保存が無いときは false。
        /// </summary>
        public bool TryReadSamples(string zoneId, int w, int h, float[] dst) {
            if (string.IsNullOrEmpty(zoneId) || dst == null || _samples == null) {
                return false;
            }
            lock (_gate) {
                if (_disposed || !_byZone.TryGetValue(zoneId, out var e) || e.W != w || e.H != h || e.SampleValues == null) {
                    return false;
                }
                e.SampleValues.CopyTo(dst, _samples.Length);
                ZeroExcluded(e, _samples, dst, w, h);
                return true;
            }
        }

        // 保存したときの除外マスク(共通 ∪ ゾーン)の画素を 0 にする。indices[k] が dst[k] の画素。lock の中で呼ぶ。
        private static void ZeroExcluded(Entry e, int[] indices, float[] dst, int w, int h) {
            if ((e.Common == null && e.ZoneMask == null) || e.MaskW <= 0 || e.MaskH <= 0) {
                return;
            }
            // 座標の対応は PixelProcessor.BuildMaskIndexMap と同じ
            for (int k = 0; k < indices.Length; k++) {
                int x = indices[k] % w, y = indices[k] / w;
                int mi = Math.Min(Math.Max(y * e.MaskH / h, 0), e.MaskH - 1) * e.MaskW
                       + Math.Min(Math.Max(x * e.MaskW / w, 0), e.MaskW - 1);
                if (MaskSnapshot.GetBit(NativeBitMask.BitsOf(e.Common), mi) || MaskSnapshot.GetBit(NativeBitMask.BitsOf(e.ZoneMask), mi)) {
                    dst[k] = 0f;
                }
            }
        }

        /// <summary>
        /// 覚えている原本のハッシュ(寸法が w×h のときだけ)。無ければ false で、<paramref name="epoch"/> に今の世代を返す
        /// (ハッシュを取ってから <see cref="StoreSourceHash"/> へ渡す)。世代を読むのは画素を読む前なので、読んでいる間に
        /// Clear されたら保存しない。
        /// </summary>
        internal bool TryGetSourceHash(int w, int h, out ulong hash, out int epoch) {
            lock (_gate) {
                epoch = _epoch;
                if (!_disposed && _hasSourceHash && _sourceW == w && _sourceH == h) {
                    hash = _sourceHash;
                    return true;
                }
                hash = 0;
                return false;
            }
        }

        /// <summary>
        /// 原本のハッシュを覚える。<paramref name="epoch"/> は <see cref="TryGetSourceHash"/> が返した世代で、その後に Clear・Dispose
        /// されていたら覚えない。ct が取り消されていても覚えない(<see cref="StoreFrom"/> と同じ。呼び出し側は「取り消し → Clear」の順)。
        /// </summary>
        internal void StoreSourceHash(int w, int h, ulong hash, int epoch, CancellationToken ct = default) {
            lock (_gate) {
                if (_disposed || epoch != _epoch || ct.IsCancellationRequested) {
                    return;
                }
                _hasSourceHash = true;
                _sourceW = w;
                _sourceH = h;
                _sourceHash = hash;
            }
        }

        /// <summary>
        /// 今の世代(<see cref="Clear"/>・<see cref="Dispose"/> のたびに進む)。<see cref="TryAdopt"/> の expectedEpoch に、引き取る
        /// 選択を作り始める前に読んだ値を渡す(その後に Clear された = 原本が替わったかもしれないなら引き取らない)。
        /// </summary>
        internal int Epoch {
            get {
                lock (_gate) {
                    return _epoch;
                }
            }
        }

        /// <summary>
        /// <paramref name="from"/> が保存した選択(寸法が w×h のもの)を、写さずに持ち主ごと引き取る(自動調整の漏れの確かめが
        /// 回した選択を、後の塗りで使う。<see cref="AutoTuneFlow.HandOverSelection"/>)。引き取った項目は from から消え、同じゾーンの
        /// 項目があれば差し替える。引き取らないとき(false): どちらかが標本だけの作り・引き取る側が破棄済みか世代が
        /// <paramref name="expectedEpoch"/> と違う(Clear された)・from が破棄済み・どちらかが覚えた原本のハッシュが w×h 以外の
        /// 寸法のもの・両方がハッシュを覚えていて値が違う・引き取る項目が無い。引き取った項目を使うかは、今までどおり塗る側の鍵と
        /// 除外の比べ直し(<see cref="TryCopy"/>)が決めるので、項目の中身の正しさは保存したときと同じ契約。
        /// lock は 1 つずつ取る(両方を同時に持たない)ので、互いに引き取り合ってもデッドロックしない。
        /// 引き取らなかった項目は from に残り、from の <see cref="Dispose"/> で解放される。
        /// </summary>
        internal bool TryAdopt(SelectionCache from, int expectedEpoch, int w, int h) {
            if (from == null || ReferenceEquals(from, this) || _samples != null || from._samples != null) {
                return false;
            }
            bool hasHash;
            ulong hash;
            lock (_gate) {
                if (_disposed || _epoch != expectedEpoch) {
                    return false;
                }
                if (_hasSourceHash && (_sourceW != w || _sourceH != h)) {
                    return false;
                }
                hasHash = _hasSourceHash;
                hash = _sourceHash;
            }
            List<KeyValuePair<string, Entry>> taken = null;
            lock (from._gate) {
                if (from._disposed) {
                    return false;
                }
                if (from._hasSourceHash && (from._sourceW != w || from._sourceH != h)) {
                    return false;
                }
                if (hasHash && from._hasSourceHash && from._sourceHash != hash) {
                    return false;
                }
                foreach (var kv in from._byZone) {
                    if (kv.Value.W == w && kv.Value.H == h) {
                        (taken ??= new List<KeyValuePair<string, Entry>>()).Add(kv);
                    }
                }
                if (taken == null) {
                    return false;
                }
                // 辞書から外すだけ(辞書の分の参照は、そのまま引き取る側の辞書の分になる)。
                foreach (var kv in taken) {
                    from._byZone.Remove(kv.Key);
                }
            }
            lock (_gate) {
                // 引き取る間に Clear・Dispose されていたら、引き取った項目を返して何もしない。
                if (_disposed || _epoch != expectedEpoch) {
                    foreach (var kv in taken) {
                        Detach(kv.Value);
                    }
                    return false;
                }
                foreach (var kv in taken) {
                    if (_byZone.TryGetValue(kv.Key, out var old)) {
                        Detach(old);
                    }
                    _byZone[kv.Key] = kv.Value;
                }
            }
            return true;
        }

        public void Clear() {
            lock (_gate) {
                _epoch++;
                _hasSourceHash = false;
                foreach (var e in _byZone.Values) {
                    Detach(e);
                }
                _byZone.Clear();
                ReleaseScene();
                _pending = null;
                _lentPending = null;
                _lentDonor = null;
            }
        }

        /// <summary>
        /// 寸法が w×h の領域・素材の地図を今持っているか(作らない・参照も足さない)。操作中の処理が、元の解像度の地図で選ぶか
        /// (<see cref="PixelProcessor.TryCreateProxyFromFull"/>)を決めるのに使う。
        /// </summary>
        internal bool HasScene(int w, int h) {
            lock (_gate) {
                return !_disposed && _scene != null && _scene.Width == w && _scene.Height == h;
            }
        }

        /// <summary>
        /// ゾーン zoneId の、寸法が w×h の選択を一度でも控えたか(鍵は問わない。作らない・参照も足さない)。操作中の処理が、
        /// そのゾーンを元の解像度で選ぶか(一度も選んでいない最初の 1 回は縮小の道。<see cref="PixelProcessor.TryCreateProxyFromFull"/>)を決めるのに使う。
        /// </summary>
        internal bool HasZoneSelection(string zoneId, int w, int h) {
            if (string.IsNullOrEmpty(zoneId)) {
                return false;
            }
            lock (_gate) {
                return !_disposed && _byZone.TryGetValue(zoneId, out var e) && e.W == w && e.H == h;
            }
        }

        /// <summary>
        /// 新しい選択(T5)の領域と素材の地図を、原本が替わるまで使い回す。無ければ build で作る。返した物の参照は呼び出し側が持つ
        /// (使い終わったら Dispose)。Clear の前に始まった計算の地図は保存しない(Clear の前の画素で作ったものなので)。
        /// 見分けは 2 つ: ここへ来た後の Clear は世代で、来る前の Clear は ct で分かる(<see cref="StoreFrom"/> と同じ。呼び出し側は
        /// 「取り消し → Clear」の順)。ct が取り消されたら、作りかけを待つのもやめる(OperationCanceledException)。
        /// </summary>
        internal T AcquireScene<T>(int w, int h, Func<T> build, CancellationToken ct = default) where T : class, ISharedScene {
            int epoch;
            PendingScene wait = null;
            SelectionCache lentDonor = null;
            lock (_gate) {
                if (_scene is T held && held.Width == w && held.Height == h) {
                    held.AddRef();
                    return held;
                }
                // 待つ前に読む。待っている間に Clear されたら、この後に自分で作る地図は古い画素のもの。
                epoch = _epoch;
                if (_pending != null && _pending.W == w && _pending.H == h) {
                    wait = _pending;
                } else if (_lentPending != null && _lentPending.W == w && _lentPending.H == h) {
                    wait = _lentPending;
                    lentDonor = _lentDonor;
                }
            }
            if (wait != null) {
                // 背景で作っている途中の地図を、重複して作らずに待って使う(作るのは数秒。待つのは呼び出し側のワーカーのスレッド)。
                wait.Done.Wait(ct);
                if (lentDonor != null) {
                    ShareSceneFrom(lentDonor, w, h);
                }
            }
            lock (_gate) {
                if (ReferenceEquals(_lentPending, wait) && wait != null) {
                    _lentPending = null;
                    _lentDonor = null;
                }
                // 世代が替わっていれば、持っている地図は新しい原本のもの(こちらの画素とは別)なので使わない。
                if (epoch == _epoch && _scene is T held2 && held2.Width == w && held2.Height == h) {
                    held2.AddRef();
                    return held2;
                }
            }
            T built = build();
            lock (_gate) {
                if (_disposed || epoch != _epoch || ct.IsCancellationRequested) {
                    return built;
                }
                ReleaseScene();
                built.AddRef();
                _scene = built;
                return built;
            }
        }

        /// <summary>
        /// 寸法が w×h の地図を背景のスレッドで作り始め、出来たら自分(塗る側のキャッシュ)へ置く(スポイトを構えた時点の先読み)。
        /// 既に同じ寸法の地図を持つ・作っている途中・破棄済みなら何もせず false(build は呼ばない)。true を返したら build は
        /// ちょうど 1 回、背景で呼ばれる(build の中で、元の画素の参照を足して持ち・終わりに返すのは呼び出し側。
        /// <see cref="PixelProcessor.PrefetchMaterialScene"/>)。作っている間に <see cref="AcquireScene{T}"/> が来たら、それを待って使う
        /// (重複して作らない)。作っている間に Clear・Dispose が来たら、出来た地図は置かずに手放す(古い画素の地図を新しい原本に
        /// 使わない)。作る処理の取り消しは無い(要らなくなった地図は、出来た後で捨てるだけ)。
        /// </summary>
        internal bool BeginSceneBuild<T>(int w, int h, Func<T> build) where T : class, ISharedScene {
            PendingScene p;
            int epoch;
            lock (_gate) {
                if (_disposed || (_scene != null && _scene.Width == w && _scene.Height == h)
                    || (_pending != null && _pending.W == w && _pending.H == h)) {
                    return false;
                }
                p = new PendingScene { W = w, H = h };
                _pending = p;
                epoch = _epoch;
            }
            try {
                Task.Run(() => {
                    T built = null;
                    try {
                        built = build();
                    } catch {
                        built = null;   // 作れなかった。待っていた側は自分で作り直す(同じ失敗はそちらで出る)
                    } finally {
                        bool kept = false;
                        lock (_gate) {
                            if (ReferenceEquals(_pending, p)) {
                                _pending = null;
                            }
                            if (built != null && !_disposed && epoch == _epoch
                                && !(_scene != null && _scene.Width == w && _scene.Height == h)) {
                                ReleaseScene();
                                _scene = built;   // 作った側の参照 1 つをそのままキャッシュの持ち分にする
                                kept = true;
                            }
                        }
                        if (!kept && built != null) {
                            built.Dispose();
                        }
                        p.Done.Set();
                    }
                });
            } catch {
                lock (_gate) {
                    if (ReferenceEquals(_pending, p)) {
                        _pending = null;
                    }
                }
                p.Done.Set();
                throw;
            }
            return true;
        }

        /// <summary>寸法が w×h の地図を背景で作っている途中か(テスト・確認用)。</summary>
        internal bool IsBuildingScene(int w, int h) {
            lock (_gate) {
                return _pending != null && _pending.W == w && _pending.H == h;
            }
        }

        /// <summary>
        /// <paramref name="donor"/>(塗る側のキャッシュ)が持つ地図(寸法が w×h のもの)を、自分(自動調整の流れ専用のキャッシュ)が
        /// 持っていなければ、参照を足して借りる(自動調整が地図を作り直さない)。メインスレッドで、流れを始める前に呼ぶ。
        /// 原本が替われば呼び出し側が Clear する決まりなので、donor の地図は今の原本から作ったもの。
        /// </summary>
        internal void ShareSceneFrom(SelectionCache donor, int w, int h) {
            if (donor == null || ReferenceEquals(donor, this)) {
                return;
            }
            ISharedScene s = null;
            PendingScene pending = null;
            lock (donor._gate) {
                if (!donor._disposed && donor._scene != null && donor._scene.Width == w && donor._scene.Height == h) {
                    donor._scene.AddRef();
                    s = donor._scene;
                } else if (!donor._disposed && donor._pending != null && donor._pending.W == w && donor._pending.H == h) {
                    pending = donor._pending;
                }
            }
            if (s == null) {
                if (pending != null) {
                    // donor が背景で作っている途中。待たずに約束だけ控え、地図が要る時点(AcquireScene。ワーカーのスレッド)で待つ。
                    lock (_gate) {
                        if (!_disposed && _scene == null) {
                            _lentPending = pending;
                            _lentDonor = donor;
                        }
                    }
                }
                return;
            }
            lock (_gate) {
                if (_disposed || _scene != null) {
                    s.Dispose();
                    return;
                }
                _scene = s;
            }
        }

        /// <summary>
        /// <paramref name="from"/> が持つ地図(寸法が w×h のもの)を、参照を足して引き取る(自動調整の流れ専用のキャッシュが作った地図を、
        /// 塗る側へ渡す。<see cref="AutoTuneFlow.HandOverSelection"/>)。引き取る側が同じ寸法の地図を既に持つときは、そのまま残す
        /// (原本が替われば呼び出し側が Clear する決まりなので、同じ寸法の地図は同じ原本から作ったもの)。引き取る側が破棄済みか
        /// 世代が <paramref name="expectedEpoch"/> と違う(Clear された)ときは引き取らない。引き取ったら true。
        /// </summary>
        internal bool TryAdoptScene(SelectionCache from, int expectedEpoch, int w, int h) {
            if (from == null || ReferenceEquals(from, this)) {
                return false;
            }
            ISharedScene s = null;
            lock (from._gate) {
                if (!from._disposed && from._scene != null && from._scene.Width == w && from._scene.Height == h) {
                    from._scene.AddRef();
                    s = from._scene;
                }
            }
            if (s == null) {
                return false;
            }
            lock (_gate) {
                if (_disposed || _epoch != expectedEpoch || (_scene != null && _scene.Width == w && _scene.Height == h)) {
                    s.Dispose();
                    return false;
                }
                ReleaseScene();
                _scene = s;
                return true;
            }
        }

        // _gate の中で呼ぶ。
        private void ReleaseScene() {
            _scene?.Dispose();
            _scene = null;
        }

        /// <summary>
        /// <see cref="AcquireScene{T}"/> で使い回す地図の持ち方(参照の数)。選択キャッシュは中身を知らない
        /// (新しい選択の地図 PixelProcessor.MaterialScene が実装する。単体テストのビルドに選択の本体を入れないため)。
        /// </summary>
        internal interface ISharedScene : IDisposable {
            int Width { get; }
            int Height { get; }
            void AddRef();
            /// <summary>地図がゾーンごとに持つ物のうち、liveZoneIds に無いゾーンの分を手放す(<see cref="RetainOnly"/> と一緒に呼ばれる)。</summary>
            void RetainZones(ICollection<string> liveZoneIds);
            /// <summary>動かしている間だけ持つ控えを、ゾーンの 1 つだけにする(<see cref="SettleZone"/> から)。残すのは材料 used の選択の物。null か、もう持っていなければ一番新しい物。</summary>
            void KeepNewest(string zoneId, DecisionNote used);
        }

        /// <summary>
        /// ゾーンの操作が終わった(離した後の確定)ことを地図へ伝える。動かしている間の控えを、確定した選択(決めた材料 used)の 1 つだけにする。
        /// 前の値へ戻して離したときは、確定した選択の控えが一番新しいとは限らない。
        /// </summary>
        internal void SettleZone(string zoneId, DecisionNote used) {
            lock (_gate) {
                _scene?.KeepNewest(zoneId, used);
            }
        }

        /// <summary>liveZoneIds に含まれない zoneId のエントリを一括破棄する。
        /// ゾーン削除後もエントリ(畳んだ選択。最悪は 4K で 64MB 余り)が恒久残留するのを防ぐ。
        /// プレビュー生成のたびにセッションの全ゾーン id を渡して呼ぶ。</summary>
        public void RetainOnly(ICollection<string> liveZoneIds) {
            if (liveZoneIds == null) {
                return;
            }
            lock (_gate) {
                _scene?.RetainZones(liveZoneIds);
                if (_byZone.Count == 0) {
                    return;
                }
                List<string> stale = null;
                foreach (var id in _byZone.Keys) {
                    if (!liveZoneIds.Contains(id)) {
                        (stale ??= new List<string>()).Add(id);
                    }
                }
                if (stale == null) {
                    return;
                }
                foreach (var id in stale) {
                    Detach(_byZone[id]);
                    _byZone.Remove(id);
                }
            }
        }

        /// <summary>全部解放し、以後は保存しない(ウィンドウを閉じるとき・リロードの前)。写している最中の分は、写し終えた時点で解放する。</summary>
        public void Dispose() {
            lock (_gate) {
                _disposed = true;
                _epoch++;
                _hasSourceHash = false;
                foreach (var e in _byZone.Values) {
                    Detach(e);
                }
                _byZone.Clear();
                ReleaseScene();
                _pending = null;
                _lentPending = null;
                _lentDonor = null;
            }
        }

        // 辞書から外したエントリの、辞書の分の参照を返す(_gate の中で呼ぶ)。写している途中の読み手がいれば、
        // その読み手が返した時点で解放される。
        private static void Detach(Entry e) {
            ReleaseMasks(e);
            ReleaseMemo(e);
            e.Strength?.Release();
            e.SampleValues?.Release();
        }

        private static void ReleaseMemo(Entry e) {
            var m = e.Memo;
            e.Memo = null;
            m?.Release();
        }

        /// <summary>
        /// ゾーンの今の項目が番号 <paramref name="entryId"/> のもの(TryCopy が返した番号)なら、添えた段の控えを項目から外して返す(持ち主は呼んだ側に移る)。無ければ null。
        /// 控えを持たない作り(<see cref="KeepAttachments"/> が偽)では、いつも null。
        /// </summary>
        internal Attachment TakeAttachment(string zoneId, long entryId) {
            if (!KeepAttachments || string.IsNullOrEmpty(zoneId) || entryId == 0) {
                return null;
            }
            lock (_gate) {
                if (_disposed || !_byZone.TryGetValue(zoneId, out var e) || e.Id != entryId) {
                    return null;
                }
                var m = e.Memo;
                e.Memo = null;
                return m;
            }
        }

        /// <summary>
        /// 段の控え <paramref name="memo"/>(持ち主は呼んだ側)を、ゾーンの今の項目が番号 <paramref name="entryId"/> のものなら
        /// 添える(持ち主は項目に移る)。項目が替わった・外された・Clear・Dispose の後・ct が取り消された・控えを持たない作り・
        /// すでに別の控えがある、のどれかなら添えずにその場で手放す。
        /// </summary>
        internal void PutAttachment(string zoneId, long entryId, Attachment memo, CancellationToken ct = default) {
            if (memo == null) {
                return;
            }
            bool kept = false;
            try {
                if (!KeepAttachments || string.IsNullOrEmpty(zoneId) || entryId == 0) {
                    return;
                }
                lock (_gate) {
                    if (_disposed || ct.IsCancellationRequested || !_byZone.TryGetValue(zoneId, out var e)
                        || e.Id != entryId || e.Memo != null) {
                        return;
                    }
                    e.Memo = memo;
                    kept = true;
                }
            } finally {
                if (!kept) {
                    memo.Release();
                }
            }
        }

        private static void ReleaseMasks(Entry e) {
            e.Common?.Release();
            e.ZoneMask?.Release();
            e.Common = e.ZoneMask = null;
        }
    }
}
