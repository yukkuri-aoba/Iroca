// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEditor;

namespace Iroca {
    /// <summary>
    /// 背景で走る長い処理(書き出し・AI モデルのダウンロード・シーンの色替えの準備)を、Unity の Background Tasks のウィンドウとステータスバーにも出す
    /// (<see cref="Progress"/>。Editor Design System の進み具合のパターン)。いろかのウィンドウの中の帯はそのまま残し、
    /// これはウィンドウを別のタブに隠していても進みが見えるようにするだけ。
    /// <para>
    /// 項目はメインスレッドの更新(<see cref="EditorApplication.update"/>)で進みを写し、処理が終わったと分かった時点
    /// (<c>running</c> が false を返した時点)で消す。終わり・失敗・取り消し・ウィンドウを閉じた、のどの場合も「走っていない」に
    /// 行き着くので、場合ごとに消し忘れることがない(残すと Unity の右下で回り続ける)。ドメインの再読み込みの前にも
    /// 全部消す(再読み込みで項目の持ち主が消え、項目を消すものがなくなる)。
    /// </para>
    /// 名前・説明・進みの値はどれもメインスレッドで読む。背景のスレッドから Progress を呼ばない。
    /// </summary>
    internal sealed class BackgroundProgress : IDisposable {
        private static readonly List<BackgroundProgress> s_live = new List<BackgroundProgress>();

        private readonly Func<float> _progress;
        private readonly Func<bool> _running;
        private int _id;
        private float _reported = -1f;

        /// <summary>今 Progress に出している項目の数(テスト用)。</summary>
        internal static int LiveCount => s_live.Count;

        /// <summary>この項目の Progress の番号。消した後は -1。</summary>
        internal int Id => _id;

        private BackgroundProgress(int id, Func<float> progress, Func<bool> running) {
            _id = id;
            _progress = progress;
            _running = running;
        }

        /// <summary>
        /// 項目を出して追いかけ始める。<paramref name="progress"/> は 0〜1 の進み(分からなければ null で回る印)、
        /// <paramref name="running"/> は処理がまだ走っているか、<paramref name="cancel"/> は取り消しを行う関数(取り消せない処理は
        /// null。Background Tasks のウィンドウの取り消しのボタンが出ない)。どれもメインスレッドから呼ばれる。
        /// </summary>
        internal static BackgroundProgress Track(string name, string description, Func<float> progress, Func<bool> running,
            Action cancel) {
            var options = progress == null ? Progress.Options.Indefinite : Progress.Options.None;
            int id = Progress.Start(name, description, options);
            var item = new BackgroundProgress(id, progress, running);
            if (cancel != null) {
                Progress.RegisterCancelCallback(id, () => {
                    cancel();
                    return true;
                });
            }
            if (s_live.Count == 0) {
                EditorApplication.update += TickAll;
                AssemblyReloadEvents.beforeAssemblyReload += RemoveAll;
                EditorApplication.quitting += RemoveAll;
            }
            s_live.Add(item);
            item.Tick();
            return item;
        }

        /// <summary>項目を消す(何度呼んでもよい)。</summary>
        public void Dispose() {
            if (_id < 0) {
                return;
            }
            int id = _id;
            _id = -1;
            s_live.Remove(this);
            if (s_live.Count == 0) {
                EditorApplication.update -= TickAll;
                AssemblyReloadEvents.beforeAssemblyReload -= RemoveAll;
                EditorApplication.quitting -= RemoveAll;
            }
            if (Progress.Exists(id)) {
                Progress.Remove(id);
            }
        }

        private void Tick() {
            if (_id < 0) {
                return;
            }
            bool running;
            try {
                running = _running();
            } catch (Exception) {
                running = false;   // 持ち主が壊れていたら、残さない方を選ぶ
            }
            if (!running || !Progress.Exists(_id)) {
                Dispose();
                return;
            }
            if (_progress != null) {
                // 毎フレーム知らせるとステータスバーを描き直し続けるので、0.5% 以上動いたときだけ知らせる。
                float value = UnityEngine.Mathf.Clamp01(_progress());
                if (UnityEngine.Mathf.Abs(value - _reported) >= 0.005f) {
                    _reported = value;
                    Progress.Report(_id, value);
                }
            }
        }

        // エディタの更新ごとに呼ばれる(テストは直に呼ぶ。テストの中ではエディタの更新が回らない)。
        internal static void TickAll() {
            // Tick の中で消えると一覧が縮むので、コピーを回す。
            foreach (var item in s_live.ToArray()) {
                item.Tick();
            }
        }

        private static void RemoveAll() {
            foreach (var item in s_live.ToArray()) {
                item.Dispose();
            }
        }
    }
}
