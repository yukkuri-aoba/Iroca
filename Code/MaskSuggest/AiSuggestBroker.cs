// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// AI 提案の待ち行列の唯一の持ち主(0.4.0 の計画の 4-3)。サービス(<see cref="MaskSuggestBridge.Service"/>)の状態の
    /// 変化を購読するのはここだけで、求めた順に受け取り先を積み(サービスは受理した順に 1 件ずつ返す)、届いた提案を
    /// その受け取り先へ返す。求めるのは、ウィンドウの右クリックの提案(<see cref="MaskSuggestController"/>)と、
    /// 自動調整の証拠(ウィンドウと自動化)。
    ///
    /// 以前はウィンドウごとのコントローラがそれぞれサービスを購読し、自動化(MCP)の自動調整はウィンドウのコントローラを
    /// 借りていた(ウィンドウが無ければサービスを直接使った)。購読が 2 つ並ぶと、先に購読した方が提案を取って捨てる
    /// (閉じたウィンドウの購読が残ったとき。自動化とウィンドウが同時に使うときは、自動化がウィンドウのコントローラを
    /// 探して借りていた)。
    ///
    /// 元(ソース画像)は 1 つだけ: サービスは元を切り替えると待ち行列を何も知らせずに捨てるので、切り替えるときは並んでいる
    /// 受け取り先にも「来ない」(null)を返してそろえる。同じ画像で向きのそろえ方(<see cref="CanonicalOrientation"/>)だけが
    /// 違う要求は、捨てずに、並んでいる要求が終わってから元を切り替えて渡す。メインスレッド専用。
    /// 計画では Application の層だったが、右クリックのコントローラ(この段)からも使うので、サービスの窓口
    /// (<see cref="MaskSuggestBridge"/>)と同じ段に置いた。
    /// </summary>
    internal static class AiSuggestBroker {
        private sealed class Ticket {
            public object owner;
            // null = 取り消した(届いたら捨てる。サービスの待ち行列からは選んで抜けないので、順番は残す)。
            public Action<MaskSuggestProposal> onResult;

            // まだサービスへ渡していない要求(前の要求と、元の向きのそろえ方が違う)。渡すときに要る物を持って待つ。
            public bool waiting;
            public NativePixels pixels;   // 参照を 1 つ持つ(渡したとき・来ないと決まったときに返す)
            public bool canonical;
            public float u, v;
            public MaskSuggestGranularity granularity;
            public MaskSuggestUse use;

            public void ReleasePixels() {
                pixels?.Release();
                pixels = null;
            }
        }

        // サービスの待ち行列(処理中の 1 件を含む)と同じ順。その後ろに、まだ渡していない要求(waiting)が求めた順に並ぶ。
        private static readonly List<Ticket> s_queue = new List<Ticket>();
        private static IMaskSuggestService s_subscribed;
        // ここが最後にサービスへ渡した元のキー(null = 渡していない・手放させた)。
        private static string s_sourceKey;
        // その元を、決まった向きにそろえて渡したか(CanonicalOrientation)。同じキーでも、違えば別の元として扱う。
        private static bool s_sourceCanonical;

        /// <summary>サービスの状態が変わった(描き直しに使う)。</summary>
        internal static event Action StateChanged;

        /// <summary>
        /// 元(ソース画像)のキー: アセットのパス + ファイルの更新時刻 + 読んだ画素の寸法。テクスチャの中身か寸法が変わると
        /// 別のキーになる。ウィンドウのプレビュー・自動調整の証拠・自動化(MCP)の自動調整とマスク操作は、どれもこの式で作る:
        /// キーが違うと、サービスは元が替わったとみなして埋め込みを捨てるので、式が食い違うと、ウィンドウと自動化が
        /// 埋め込みを作り直し合う(以前は同じ式が 2 か所に書いてあった)。
        /// </summary>
        internal static string SourceKey(Texture2D texture, int width, int height) {
            string path = texture != null ? AssetDatabase.GetAssetPath(texture) : null;
            long ticks = 0;
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) {
                ticks = File.GetLastWriteTimeUtc(path).Ticks;
            }
            return $"{path}|{ticks}|{width}x{height}";
        }

        /// <summary>
        /// 元の画像を決まった向きにそろえて AI に見せるか。頼む側のゾーンの選び方で決まる: 新しい選択のゾーンはそろえ(上下左右を
        /// 反転した同じ絵でも同じ提案になる)、旧い選択のゾーンはそのままの向きで見せる。method が null(ゾーンの決まっていない提案)なら、
        /// 新しく作るゾーンの既定。
        /// </summary>
        private static bool CanonicalOrientation(SelectionMethod? method) =>
            (method ?? SelectionDefaults.ForNewZones) == SelectionMethod.Material;

        private static bool IsCurrentSource(string sourceKey, bool canonical) =>
            sourceKey == s_sourceKey && canonical == s_sourceCanonical;

        /// <summary><see cref="RequestWhenIdle"/> の結果。</summary>
        internal enum Request {
            /// <summary>受理した。結果は onResult で 1 回だけ返る。</summary>
            Started,
            /// <summary>AI が準備中(モデルの読み込み・埋め込みの計算・ほかの提案の処理)。後で求め直す。</summary>
            Busy,
            /// <summary>AI が使えない(Sentis・モデルが無い・エラー)。</summary>
            Unavailable,
        }

        /// <summary>
        /// サービス(無ければ null)。登録し直されたら(ドメインリロード・テストの差し替え)、購読も付け替える。
        /// </summary>
        private static IMaskSuggestService Service {
            get {
                var svc = MaskSuggestBridge.Service;
                if (!ReferenceEquals(svc, s_subscribed)) {
                    if (s_subscribed != null) {
                        s_subscribed.StateChanged -= OnServiceStateChanged;
                    }
                    s_subscribed = svc;
                    if (svc != null) {
                        svc.StateChanged += OnServiceStateChanged;
                    }
                    // 前のサービスに並べた分はもう届かない。
                    FailAll();
                    s_sourceKey = null;
                }
                return svc;
            }
        }

        /// <summary>
        /// 提案を 1 件求める(右クリックの提案)。処理中の要求の後ろに並ぶ。元が今の元と違えば、並んでいる要求を
        /// 取り消して切り替える(ユーザーが今押したものを先にする)。同じ画像で向きのそろえ方だけが違うときは取り消さず、
        /// 並んでいる要求が終わるまで待たせる。結果は onResult で 1 回だけ返る
        /// (取り消し・破棄・エラーのときは null)。戻り値 false = 受理できなかった(モデルを読めないなど)。
        /// pixels は下原点。サービスは自分の参照を足して持つ。method = 提案を使うゾーンの選び方(<see cref="CanonicalOrientation"/>)。
        /// </summary>
        internal static bool Enqueue(object owner, string sourceKey, NativePixels pixels, float u, float v,
            MaskSuggestGranularity granularity, Action<MaskSuggestProposal> onResult, SelectionMethod? method = null) {
            var svc = Service;
            if (svc == null) {
                return false;
            }
            // エラー表示のまま選び直したときは、ここが再試行の導線になる
            // (自動再試行は原因が直らないまま走り続けるので入れない)。
            if (svc.Phase == MaskSuggestPhase.Error) {
                CancelAllOn(svc);
            }
            if (!svc.TryEnsureModels()) {
                return false;
            }
            bool canonical = CanonicalOrientation(method);
            if (sourceKey == s_sourceKey && HasLive && (canonical != s_sourceCanonical || HasWaiting)) {
                s_queue.Add(new Ticket {
                    owner = owner, onResult = onResult, waiting = true, pixels = pixels?.AddRef(), canonical = canonical,
                    u = u, v = v, granularity = granularity, use = MaskSuggestUse.Region,
                });
                return true;
            }
            UseSource(svc, sourceKey, pixels, canonical);
            return Submit(svc, owner, u, v, granularity, MaskSuggestUse.Region, onResult);
        }

        /// <summary>
        /// AI が待機中のときだけ提案を 1 件求める(自動調整の証拠)。準備中・ほかの元の要求が並んでいる間は
        /// <see cref="Request.Busy"/> で、呼ぶ側が後で求め直す(埋め込みの計算は、ここで元を渡したときに始まる)。
        /// 結果は onResult で 1 回だけ返る(取り消し・破棄のときは null)。
        /// 自動化のマスク操作(右クリックの代わり)も使うので、そのときは use に <see cref="MaskSuggestUse.Region"/> を渡す。
        /// method = 提案を使うゾーンの選び方(<see cref="CanonicalOrientation"/>)。
        /// </summary>
        internal static Request RequestWhenIdle(object owner, string sourceKey, NativePixels pixels, float u, float v,
            Action<MaskSuggestProposal> onResult, MaskSuggestGranularity granularity = MaskSuggestGranularity.Auto,
            MaskSuggestUse use = MaskSuggestUse.Evidence, SelectionMethod? method = null) {
            var svc = Service;
            if (svc == null || onResult == null) {
                return Request.Unavailable;
            }
            if (!svc.TryEnsureModels()) {
                return Request.Unavailable;
            }
            if (svc.Phase == MaskSuggestPhase.Error) {
                return Request.Unavailable;
            }
            // ほかの元の要求を、元を切り替えて捨てない。空くまで待つ。
            bool canonical = CanonicalOrientation(method);
            if (HasWaiting || (!IsCurrentSource(sourceKey, canonical) && HasLive)) {
                return Request.Busy;
            }
            // 同じ画像の、別の向きの埋め込みを計算している間は待つ。待っている 2 人の向きが違うと、互いに計算を取り消し合って
            // どちらも終わらない。
            if (sourceKey == s_sourceKey && canonical != s_sourceCanonical && svc.Phase == MaskSuggestPhase.Encoding) {
                return Request.Busy;
            }
            UseSource(svc, sourceKey, pixels, canonical);
            if (svc.Phase != MaskSuggestPhase.Idle) {
                return Request.Busy;
            }
            return Submit(svc, owner, u, v, granularity, use, onResult) ? Request.Started : Request.Unavailable;
        }

        /// <summary>
        /// 求める前に元の埋め込みの計算を始めておく(右クリックのメニューを開いたとき)。待機中だけ
        /// (モデルの読み込みは重いのでここでは始めない。エラー中も再試行しない)。
        /// method = 提案を使うゾーンの選び方(<see cref="CanonicalOrientation"/>)。
        /// </summary>
        internal static void Prepare(string sourceKey, NativePixels pixels, SelectionMethod? method = null) {
            var svc = Service;
            if (svc == null || svc.Phase != MaskSuggestPhase.Idle) {
                return;
            }
            bool canonical = CanonicalOrientation(method);
            if (!IsCurrentSource(sourceKey, canonical) && HasLive) {
                return;
            }
            UseSource(svc, sourceKey, pixels, canonical);
        }

        /// <summary>
        /// エラーのまま止まっているサービスを待機へ戻す(押し直した操作が再試行の導線。<see cref="Enqueue"/> と同じ)。
        /// 自動調整を始めるときに 1 回だけ呼ぶ(<see cref="RequestWhenIdle"/> は待つ間に何度も呼ばれるので、そこで戻すと
        /// 原因が直らないまま走り続ける)。
        /// </summary>
        internal static void RetryAfterError() {
            var svc = Service;
            if (svc != null && svc.Phase == MaskSuggestPhase.Error) {
                CancelAllOn(svc);
            }
        }

        /// <summary>サービスの状態の変化を受け取り始める(描き直しのために <see cref="StateChanged"/> を使う側が呼ぶ)。</summary>
        internal static void EnsureSubscribed() => _ = Service;

        /// <summary>
        /// 持ち主の要求を取り消す(Esc・Undo・期限切れ・中止)。受け取り先には「来ない」(null)を返す。並んでいるのが
        /// この持ち主の要求だけなら、サービスの待ち行列も捨てる(処理中の 1 件は完走後に捨てられる)。ほかの持ち主の
        /// 要求が混ざっているときは、届いた分を捨てる。戻り値 true = 取り消すものがあった。
        /// </summary>
        internal static bool Cancel(object owner) {
            List<Ticket> mine = null;
            bool others = false;
            foreach (var t in s_queue) {
                if (t.onResult == null) {
                    continue;
                }
                if (ReferenceEquals(t.owner, owner)) {
                    (mine ??= new List<Ticket>()).Add(t);
                } else {
                    others = true;
                }
            }
            if (!others && s_queue.Count > 0) {
                MaskSuggestBridge.Service?.FlushPendingClicks();
                s_queue.Clear();
            }
            if (mine == null) {
                return false;
            }
            // サービスへ渡していない要求は届かないので、列からも抜く。
            s_queue.RemoveAll(t => t.waiting && ReferenceEquals(t.owner, owner));
            foreach (var t in mine) {
                Deliver(t, null);
            }
            return true;
        }

        /// <summary>
        /// 持ち主が使うのをやめる(テクスチャの切り替え・ウィンドウを閉じる)。要求を取り消し(受け取り先には null)、ほかの
        /// 持ち主の要求が無ければサービスの処理も止めて、元の画素と埋め込みの参照を手放させる。
        /// </summary>
        internal static void Release(object owner) {
            Cancel(owner);
            if (HasLive) {
                return;
            }
            var svc = MaskSuggestBridge.Service;
            if (svc != null) {
                CancelAllOn(svc);
            }
        }

        /// <summary>
        /// ほかに要求が無ければ、推論のワーカー(GPU のメモリ)も手放させる(ウィンドウを閉じた・ウィンドウの無い自動化が
        /// 終わった)。次に使うときはサービスが作り直す。
        /// </summary>
        internal static void ReleaseGpuIfUnused() {
            if (HasLive) {
                return;
            }
            var svc = MaskSuggestBridge.Service;
            if (svc == null) {
                return;
            }
            s_queue.Clear();
            s_sourceKey = null;
            svc.ReleaseGpuResources();
        }

        /// <summary>まだ受け取り先のある要求があるか。</summary>
        internal static bool HasLive {
            get {
                foreach (var t in s_queue) {
                    if (t.onResult != null) {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>サービスへまだ渡していない要求があるか(列の末尾に並ぶ)。</summary>
        private static bool HasWaiting => s_queue.Count > 0 && s_queue[s_queue.Count - 1].waiting;

        // 渡した要求が全部終わり、渡していない要求だけが残ったら、次の tick で渡す。サービスの知らせの中では元を切り替えない
        // (サービスが次のクリックを次の tick へ回すのと同じ理由。delayCall は Unity が前面に無い間は回らないので使わない)。
        private static void ScheduleWaiting() {
            if (s_queue.Count > 0 && s_queue[0].waiting) {
                EditorApplication.update -= SendWaiting;
                EditorApplication.update += SendWaiting;
                EditorWake.Now();
            }
        }

        /// <summary>
        /// 待っている要求のうち、先頭と同じ向きで続く分を、元を切り替えてサービスへ渡す。渡した要求が残っていれば何もしない。
        /// internal はテストが tick を待たずに呼ぶため。
        /// </summary>
        internal static void SendWaiting() {
            EditorApplication.update -= SendWaiting;
            var svc = Service;
            if (svc == null || s_queue.Count == 0 || !s_queue[0].waiting) {
                return;
            }
            var first = s_queue[0];
            bool canonical = first.canonical;
            s_sourceCanonical = canonical;
            svc.SetSource(s_sourceKey, first.pixels, canonical);
            // 渡している途中で列が変わることがある(その場で提案が届く・エラーで全部が「来ない」になる)ので、毎回探し直す。
            for (;;) {
                var t = s_queue.Find(q => q.waiting);
                if (t == null || t.canonical != canonical) {
                    break;
                }
                t.waiting = false;
                t.ReleasePixels();   // サービスが自分の参照を持っている
                if (!svc.RequestProposal(t.u, t.v, t.granularity, t.use) && s_queue.Remove(t)) {
                    Deliver(t, null);
                }
            }
            ScheduleWaiting();
        }

        private static void UseSource(IMaskSuggestService svc, string sourceKey, NativePixels pixels, bool canonical) {
            if (!IsCurrentSource(sourceKey, canonical)) {
                // サービスは元を切り替えると待ち行列を何も知らせずに捨てる。受け取り先にも「来ない」を返してそろえる。
                FailAll();
                s_sourceKey = sourceKey;
                s_sourceCanonical = canonical;
            }
            svc.SetSource(sourceKey, pixels, canonical);   // 同じ元なら何もしない(埋め込みのキャッシュ)
        }

        private static bool Submit(IMaskSuggestService svc, object owner, float u, float v,
            MaskSuggestGranularity granularity, MaskSuggestUse use, Action<MaskSuggestProposal> onResult) {
            // 受け取り先を先に積む(サービスがその場で提案を出しても、誰のものか決まっているように)。
            var t = new Ticket { owner = owner, onResult = onResult };
            s_queue.Add(t);
            if (svc.RequestProposal(u, v, granularity, use)) {
                return true;
            }
            s_queue.Remove(t);
            return false;
        }

        private static void CancelAllOn(IMaskSuggestService svc) {
            FailAll();
            s_sourceKey = null;
            svc.CancelAll();
        }

        // 並んでいる受け取り先に「来ない」を返して空にする(サービスが待ち行列を捨てたときと同じ所で呼ぶ)。
        private static void FailAll() {
            if (s_queue.Count == 0) {
                return;
            }
            var pending = s_queue.ToArray();
            s_queue.Clear();
            foreach (var t in pending) {
                Deliver(t, null);
            }
        }

        private static void OnServiceStateChanged() {
            var svc = MaskSuggestBridge.Service;
            if (svc == null || !ReferenceEquals(svc, s_subscribed)) {
                return;
            }
            // 自分が求めた分だけを受け取る(並んでいないのに出ている提案は、サービスを直接使った誰かのもの)。
            if (svc.Phase == MaskSuggestPhase.ProposalReady && s_queue.Count > 0) {
                // 取り出すと、サービスは次の処理へ進む(状態の変化でここへ入り直すが、そのときは ProposalReady ではない)。
                if (svc.TryTakeProposal(out var proposal)) {
                    var t = s_queue[0];
                    s_queue.RemoveAt(0);
                    Deliver(t, proposal);
                }
            } else if (svc.Phase == MaskSuggestPhase.Error) {
                // エラーでは、処理待ちがサービス側で捨てられる(復帰は右クリックからの選び直し)。
                FailAll();
            }
            ScheduleWaiting();
            StateChanged?.Invoke();
        }

        // 提案の範囲(ヒープの外)は受け取り先を呼んだ後に返す(受け取り先が持ち続けるなら写すか参照を足す)。
        // 受け取り先は自分で例外を受け止め、自分の失敗として後始末する(AutomationMaskEdits・AutoTuneService.Run)。
        // ここの catch は最後の守りで、ログに出すだけ(受け取り先の待ちの状態は戻せない)。
        private static void Deliver(Ticket t, MaskSuggestProposal proposal) {
            var cb = t.onResult;
            t.onResult = null;
            t.ReleasePixels();
            try {
                if (cb == null) {
                    return;
                }
                // 受け取り先の例外で、待ち行列とサービスの対応を崩さない。
                try { cb(proposal); } catch (Exception e) { IrocaLog.Unexpected(e); }
            } finally { proposal?.Release(); }
        }
    }
}
