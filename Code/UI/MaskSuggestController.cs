// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// AI マスク提案の入力→反映を仲介するコントローラ。
    ///
    /// UX は「メニューで選ぶ 1 回 = 1 反映」:
    ///   プレビューを右クリック → メニューの「ここも塗る / ここは塗らない / この部分だけ塗る」→ SAM が領域を推定 →
    ///   その領域に、選んだ時点の宛先(ゾーン × 操作)を即当てる(= 1 つの Undo
    ///   ストローク)。積み上げ・確定ボタンは無く、間違えたら Ctrl+Z で 1 手ずつ戻す。
    ///   複数の島に分かれたパーツは、島ごとに右クリックすればそれぞれ別ストロークで足される。
    ///
    /// 2026-09-30 まではマスク編集パレットの「AI 提案」ツール(モード)を ON にして右クリックする
    /// 方式だった。よく使う操作がパレットの奥に隠れるので、モードを廃して右クリックメニューへ移した
    /// (メニューは PreviewView.ShowPreviewContextMenu)。
    ///
    /// サービス(Sentis 側)へ求めるのも、提案を受け取るのも <see cref="AiSuggestBroker"/> を通す(待ち行列の持ち主は
    /// そこだけ。自動調整の証拠も同じ待ち行列に並ぶ)。Sentis 不在時はインスタンスも作られない(MaskSuggestSection 参照)。
    /// </summary>
    internal sealed class MaskSuggestController {
        IrocaWindow _host;
        MaskPaintView _maskView;
        bool _subscribed;

        // 反映待ちのクリック 1 件(受理した時刻は E2E 計測用、宛先はメニューで選んだ時点の対象ゾーン × 操作)。
        sealed class PendingClick {
            public Vector2 uv;
            public long at;
            public MaskPaintView.MaskDestination dest;
            // この 1 回の粒度(「ここも塗る」で色で絞るかの決め手の 1 つ。PaintHereNarrowing.Applies)。
            public MaskSuggestGranularity granularity;
        }
        readonly List<PendingClick> _pending = new List<PendingClick>();

        // 反映待ちクリックの UV(古い順。_pending と同じ並び)。プレビュー上の待機マーカー表示に使う(可視化しないと
        // 推論が追いつくまで「押したのに無反応」に見えて二度押しを誘う)。要素の増減は必ず _pending と同じ箇所で行う。
        readonly List<Vector2> _pendingClicks = new List<Vector2>();

        /// <summary>反映待ちクリックの UV(古い順・先頭が処理中)。プレビューの待機マーカー用。</summary>
        public IReadOnlyList<Vector2> PendingClicks => _pendingClicks;

        /// <summary>提案の粒度(次のクリックから適用)。</summary>
        public MaskSuggestGranularity Granularity = MaskSuggestGranularity.Auto;

        /// <summary>直近のクリックが背景まで広がった可能性(粒度を下げる/やり直しの誘導に使う)。</summary>
        public bool LastClickFloodWarning { get; private set; }

        /// <summary>
        /// 直近のクリックでマスクへ 1 画素も追加されなかった。推論が完走しても何も足されないと
        /// 画面上は「何も起きない」としか見えないので、UI で明示するために持つ。
        /// </summary>
        public bool LastCommitEmpty { get; private set; }

        /// <summary>
        /// 直近のクリックで AI が領域を 1 画素も返さなかった(= 追加済みだったのではなく推論が空)。
        /// 「すでに塗ってある所を押しただけ」と「推論エンジンが動いていない」を UI で区別するために持つ。
        /// </summary>
        public bool LastProposalEmpty { get; private set; }

        /// <summary>直近のクリックの提案が届かなかった(エラー・待ちが捨てられた。取り消しは含まない)。</summary>
        public bool LastProposalFailed { get; private set; }

        /// <summary>
        /// 直近の「ここも塗る」で、右クリックした所の色に近い所がもう全部塗れていて、色の違う所は足さなかった
        /// (<see cref="LastCommitEmpty"/> も立つ)。色の違う所を足す方法(小さめ・大きめの部分で)を案内するのに使う。
        /// </summary>
        public bool LastCommitNearColorDone { get; private set; }

        public void Initialize(IrocaWindow host, MaskPaintView maskView) {
            _host = host;
            _maskView = maskView;
            if (!_subscribed) {
                AiSuggestBroker.StateChanged += OnServiceStateChanged;
                AiSuggestBroker.EnsureSubscribed();
                _subscribed = true;
            }
        }

        /// <summary>
        /// ウィンドウ破棄時の後始末。描き直しの購読を外し、このウィンドウの要求を取り消す。
        /// 購読は静的(<see cref="AiSuggestBroker.StateChanged"/>)なので、外さないと閉じたウィンドウの
        /// コントローラがイベント経由で生き続ける。
        /// </summary>
        public void Shutdown() {
            if (_subscribed) {
                AiSuggestBroker.StateChanged -= OnServiceStateChanged;
            }
            _subscribed = false;
            OnSourceChangedOrClosing();
        }

        /// <summary>
        /// 処理待ちの提案を取り消す(Esc)。進行中の 1 件はサービス側が完走後に捨てる。
        /// 戻り値 true = 取り消すものがあった。
        /// </summary>
        public bool CancelPending() {
            if (_pending.Count == 0) {
                return false;
            }
            ClearQueues();
            _host?.RequestRepaint();
            return true;
        }

        // 待ちの要求を取り消し、手元の列を空にする。列を先に空にする(取り消すと待ちへ「来ない」が返る。列に残っていると
        // 失敗として知らせてしまう)。
        void ClearQueues() {
            _pending.Clear();
            _pendingClicks.Clear();
            AiSuggestBroker.Cancel(this);
        }

        /// <summary>
        /// クリックを待たずにソース画像の解析(埋め込み計算)を先行させる。
        ///
        /// Unity 起動後の初回はモデルのロードと推論カーネル(Burst / コンピュートシェーダ)の
        /// コンパイルで時間がかかる。クリック後にそれを始めると「押しても無反応」に見えるため、
        /// 右クリックメニューを開いた時点(PreviewView.ShowPreviewContextMenu)で走らせて進捗を出す。
        /// メニューを開くたびに呼ばれるが、同一ソースならサービス側で no-op になる。
        /// zoneId = メニューの操作を当てる先のゾーン(null = 全ゾーン共通)。
        /// </summary>
        public void PrepareSource(NativePixels pixelsBottomUp, string sourceKey, string zoneId) {
            // 待機中だけ先行させる。モデルのロードは同期で重いのでここでは開始せず(それはメニュー
            // 項目を選んだときの RequestProposal の仕事)、エラー中も再試行しない(原因が直らないまま
            // メニューを開くたびに走る。復帰はメニューから選び直す = RequestProposal が止めてやり直す)。
            AiSuggestBroker.Prepare(sourceKey, pixelsBottomUp, MethodOf(zoneId));
        }

        // 当てる先のゾーンの選び方(全ゾーン共通・ゾーンが無いときは、新しく作るゾーンの既定)。
        SelectionMethod MethodOf(string zoneId) =>
            SelectionDefaults.Of(_host != null ? _host.FindZoneById(zoneId) : null);

        /// <summary>
        /// 右クリックメニューからの提案要求。pixels は実フル解像度ソース(下原点)。
        /// 推論は非同期で、結果は <see cref="OnServiceStateChanged"/> が dest のマスクへ直接反映する。
        /// 推論中の要求も FIFO で受理され順に反映される(受理された分だけマーカーを積む)。
        /// 戻り値 false = 受理できなかった(モデルのロード失敗など)。
        /// granularity = この 1 回だけの粒度(右クリックの「小さめの部分で」など)。null = <see cref="Granularity"/>。
        /// </summary>
        public bool RequestProposal(float u, float v, MaskPaintView.MaskDestination dest,
                                    NativePixels pixelsBottomUp, string sourceKey,
                                    MaskSuggestGranularity? granularity = null) {
            var click = new PendingClick {
                uv = new Vector2(u, v), at = MaskSuggestPerf.Now, dest = dest, granularity = granularity ?? Granularity,
            };
            // 手元の列には先に積む(受理されなかったら外す)。結果が null(取り消し・破棄・エラー)なら
            // マーカーだけ消す。残ると「処理中」に見え続ける。
            _pending.Add(click);
            _pendingClicks.Add(click.uv);
            if (!AiSuggestBroker.Enqueue(this, sourceKey, pixelsBottomUp, u, v, click.granularity,
                    proposal => OnProposal(click, proposal), MethodOf(dest.zoneId))) {
                RemovePending(click);
                return false;
            }
            _host?.RequestRepaint();
            return true;
        }

        void OnProposal(PendingClick click, MaskSuggestProposal proposal) {
            // 取り消し後(手元の列から外した後)に届いたものは反映しない。
            if (!RemovePending(click)) {
                return;
            }
            // 破棄済みウィンドウ(fake-null)には触れない。Unity の破棄済みオブジェクトは参照自体は非 null のため
            // `?.` をすり抜けるので、判定には Unity がオーバーロードした `==` を使うこと。
            if (_host == null) {
                return;
            }
            // 失敗・空の提案はウィンドウの通知でも知らせる(エラーの文と再起動の案内を描くのはマスク編集ウィンドウだけで、右クリックは
            // そのウィンドウを開かずに使うので、閉じていると「押したのに何も起きない」になる)。例外の文は通知に入れない。
            if (proposal != null) {
                LastProposalFailed = false;
                CommitProposalToMask(proposal, click, click.at);
                if (LastProposalEmpty) {
                    _host.ShowNotification(new GUIContent(Localization.NotifyAiSuggestEmpty));
                }
            } else {
                // 取り消し(Esc・Undo・切り替え)は先に手元の列から外すのでここへ来ない。来るのはエラーと、ほかの要求が
                // 元を切り替えて待ちが捨てられたとき。
                LastProposalFailed = true;
                var svc = MaskSuggestBridge.Service;
                bool error = svc != null && svc.Phase == MaskSuggestPhase.Error;
                _host.ShowNotification(new GUIContent(error ? Localization.NotifyAiSuggestFailed : Localization.NotifyAiSuggestNotReceived));
            }
            _host.RequestRepaint();
        }

        bool RemovePending(PendingClick click) {
            int i = _pending.IndexOf(click);
            if (i < 0) {
                return false;
            }
            _pending.RemoveAt(i);
            _pendingClicks.RemoveAt(i);
            return true;
        }

        // 最後に本体を描き直したときのサービスの状態と待ちの数(-1 = まだ描き直していない)。
        MaskSuggestPhase _drawnPhase;
        int _drawnPending = -1;

        // サービスの状態の変化(読み込み・埋め込みの計算の進み)を描き直す。
        void OnServiceStateChanged() {
            // 破棄済みウィンドウに紐づく購読者(= Shutdown を取りこぼした残骸)は自己解除する。
            if (_host == null) {
                AiSuggestBroker.StateChanged -= OnServiceStateChanged;
                _subscribed = false;
                return;
            }
            var svc = MaskSuggestBridge.Service;
            var phase = svc != null ? svc.Phase : MaskSuggestPhase.NoModel;
            int pending = svc != null ? svc.PendingClickCount : 0;
            if (phase == _drawnPhase && pending == _drawnPending) {
                // 状態も待ちの数も同じ = 埋め込みの計算の進みだけが変わった。進みが出るのはマスク編集ウィンドウの棒と
                // プレビューの見出しの文(PreviewView.AiWaitText)なので、全ウィンドウの描き直しは頼まない。本体の状態の版だけを
                // 進めると、見出しは殻の見回りが写し、マスク編集ウィンドウは自分の監視(約 10 回/秒)で気づいて描き直す。
                _host.BumpUiState();
                return;
            }
            _drawnPhase = phase;
            _drawnPending = pending;
            _host.RequestRepaint();
        }

        /// <summary>
        /// 提案領域をマスク解像度の範囲にし、宛先の操作(ここも塗る / ここは塗らない / この部分だけ塗る)を
        /// 1 つの Undo ストロークとして当てる(規則は MaskRegionEdit、当てるのは MaskPaintView.ApplyRegion)。
        /// 反映後は通常のマスクとしてブラシ修正・Ctrl+Z(1 ストローク扱い)が効く。
        /// </summary>
        unsafe void CommitProposalToMask(MaskSuggestProposal proposal, PendingClick click, long clickStartedAt = 0) {
            var dest = click.dest;
            // 反映できなかったときは何も知らせずに戻るのではなく、「空だった」と UI に出す。画面上は
            // どのルートも「クリックしたのに何も起きない」に見えてしまうため。
            LastProposalEmpty = true;
            LastCommitEmpty = true;
            LastCommitNearColorDone = false;
            if (_maskView == null) {
                return;
            }
            var src = proposal.mask;
            int sw = proposal.width, sh = proposal.height;
            if (src == null || sw <= 0 || sh <= 0 || src.Width != sw || src.Height != sh) {
                return;
            }

            _maskView.EnsureMasks();
            int mw = _maskView.maskWidth, mh = _maskView.maskHeight;
            if (mw <= 0 || mh <= 0) {
                return;
            }

            long tCommit = MaskSuggestPerf.Now;
            double applyMs;
            long t;
            // 「ここも塗る」(粒度 自動)は、押した所が塗れていた・押した色が足す画素の少数派なら、範囲を押した所の色に近い画素へ
            // 絞る(PaintHereNarrowing。自動化・ハーネスと同じ規則。強さはプレビューが覚えている選択から読む)。絞ったら新しい範囲。
            var narrowing = default(PaintHereNarrowing.Outcome);
            bool ownSrc = false;
            if (_host?.Preview != null && PaintHereNarrowing.Applies(dest.op, click.granularity == MaskSuggestGranularity.Auto)) {
                // 覚えている選択に、今のマスク(含める・除外)を重ねて読む(自動化・ハーネスと同じ「塗れている」)。
                var masks = _maskView.Workspace.ToSnapshot();
                try {
                    src = _host.Preview.NarrowPaintHere(src, click.uv, dest, click.granularity, masks, out ownSrc,
                        out narrowing);
                } finally {
                    masks.Release();
                }
            }
            // 範囲はマスクの寸法(ヒープの外)。提案のまま使うときは提案のもの、転写したときは自分で作って手放す。
            NativeBools region = null;
            bool ownRegion = false;
            try {
                region = ProposalMaskRegion.ToMaskSize(src, mw, mh, _host?.SourceTexture, out ownRegion, out var timing);
                // 提案が空か(推論が領域を返していない)。要るのは空かどうかだけなので、全画素を数えずに最初の 1 画素で止める
                // (以前は CountTrue でメインスレッドが 4K で 1600 万画素を毎回数えていた)。
                bool proposedAny = AnyTrue(region);
                LastClickFloodWarning = proposal.floodWarning;
                LastProposalEmpty = !proposedAny && !narrowing.Narrowed;
                // 空の提案で「この部分だけ」を当てると全体が除外になるので、当てずに止める。色で絞って空になったのは推論が空なのでは
                // ないので、近い色の所はもう塗れている(足す所が無い)と知らせる。
                if (!proposedAny) {
                    if (narrowing.Narrowed) {
                        LastCommitNearColorDone = true;
                        _host?.ShowNotification(new GUIContent(Localization.NotifyPaintHereNearColorDone));
                    }
                    return;
                }

                // 色で絞った結果、残った所がもう全部塗れていると、当てても見た目は変わらない。当て方は変えず(ハーネス・自動化と
                // 同じ経路)、知らせだけ替える。
                bool nearColorDone = narrowing.NothingLeftToAdd;

                t = MaskSuggestPerf.Now;
                bool ok = false;
                MaskRegionEditResult result = default;
                // 提案は推論を待ってから届くので、待っている間の別の操作とは別の「元に戻す」1 回分にする。
                SeparateUndo.Record(Localization.UndoAiMaskSuggestion,
                    () => ok = _maskView.ApplyRegion(region, dest, out result));
                applyMs = MaskSuggestPerf.MsSince(t);
                LastCommitNearColorDone = ok && nearColorDone;
                LastCommitEmpty = !ok || result.changed == 0 || LastCommitNearColorDone;
                // 何をしたか(と、指示どおりに塗られない理由)を知らせる。結果は推論待ちの後に届くので、
                // 知らせないと右クリックの操作と結び付かない。
                string message = LastCommitNearColorDone
                    ? Localization.NotifyPaintHereNearColorDone
                    : _maskView.DescribeRegionEdit(dest, ok, result);
                // 塗り残しを押したのに一部しか足さなかった(押した色が少数派)ときは、なぜ一部だけか・丸ごと足す方法を添える。
                if (!LastCommitNearColorDone && ok && result.changed > 0 && narrowing.dropped > 0
                    && narrowing.reason == PaintHereNarrowing.Reason.Minority) {
                    message += "\n" + Localization.NotifyPaintHereNearColorOnly;
                }
                // 背景まで広がったかもしれない(マスク編集ウィンドウの注意書きは、閉じていると見えない)。色で絞ったときは、広がった
                // 範囲をそのまま足していないので出さない。
                if (ok && result.changed > 0 && proposal.floodWarning && !narrowing.Narrowed) {
                    message += "\n" + Localization.NotifyAiSuggestSpread;
                }
                _host?.ShowNotification(new GUIContent(message));
                if (MaskSuggestPerf.Enabled) {
                    MaskSuggestPerf.Log(
                        $"コミット: 転写 {timing.transferMs:F0}ms / GetPixels32 {timing.getPixelsMs:F0}ms / AA包含 {timing.aaMs:F0}ms" +
                        $" / 反映(Undo 込み) {applyMs:F0}ms / 合計 {MaskSuggestPerf.MsSince(tCommit):F0}ms");
                }
                if (clickStartedAt != 0) {
                    MaskSuggestPerf.Log($"クリック→コミット完了 {MaskSuggestPerf.MsSince(clickStartedAt):F0}ms");
                }
                // プロキシ段なしの再生成: 確定表示中のプレビューが低解像度へ一瞬戻る「ちらつき」を
                // 防ぐ(キューで連続コミットすると毎回プロキシが挟まり点滅に見える)。
                if (clickStartedAt != 0) {
                    MaskSuggestPerf.ArmE2EWatch(clickStartedAt);
                }
                _host?.NotifyMasksEditedFullRefine();
                _host?.RequestRepaint();
            } finally {
                if (ownRegion) {
                    region.Release();
                }
                if (ownSrc) {
                    src.Release();
                }
            }
        }

        // 1 画素でも入っているか。8 画素(バイト)ずつ見て、最初に見つかったところで止める。
        private static unsafe bool AnyTrue(NativeBools m) {
            byte* p = (byte*)m.Ptr;
            long len = m.Length, i = 0;
            for (; i + 8 <= len; i += 8) {
                if (*(ulong*)(p + i) != 0UL) {
                    return true;
                }
            }
            for (; i < len; i++) {
                if (p[i] != 0) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Unity Undo/Redo 実行時: ユーザーは巻き戻し中なので、処理待ち・処理中のクリックを
        /// まとめて破棄する(進行中の 1 件は完走後にサービス側が提案を捨てる)。
        /// 戻り値 = 破棄した件数。知らせるのは呼び出し側(同じ Undo のほかの知らせを上書きしないように)。
        /// </summary>
        public int OnUndoRedoPerformed() {
            int dropped = _pending.Count;
            if (dropped > 0) {
                ClearQueues();
            }
            ForgetLastClick();
            return dropped;
        }

        /// <summary>
        /// 直前のクリックの結果(マスク編集ウィンドウの注意書き)だけを忘れる。ブラシ・クリアなど AI 以外の操作でマスクを変えた後に
        /// 残ると、いま直した所の話に読める。待っているクリックには触らない。
        /// </summary>
        public void ForgetLastClick() {
            LastClickFloodWarning = false;
            LastCommitEmpty = false;
            LastProposalEmpty = false;
            LastProposalFailed = false;
            LastCommitNearColorDone = false;
        }

        /// <summary>テクスチャ切替・ウィンドウ破棄時の後始末。</summary>
        public void OnSourceChangedOrClosing() {
            // 手元の列を先に空にする(手放すと待ちへ「来ない」が返る。列に残っていると失敗として知らせてしまう)。
            _pending.Clear();
            _pendingClicks.Clear();
            // ほかの要求(別のウィンドウ・自動化)が無ければ、サービスの処理も止めて元の参照を手放させる。
            AiSuggestBroker.Release(this);
            ForgetLastClick();
        }
    }
}
