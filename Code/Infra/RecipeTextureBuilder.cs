// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Iroca {
    /// <summary>
    /// レシピ(<see cref="IrocaRecipe"/>)から、非破壊ビルドで差し替える色替え済みテクスチャを作る。
    /// <list type="number">
    /// <item>原本の画素を「適用して保存」と同じ手順で読み、プレビューと同じ作業解像度(<see cref="WorkingResolution"/>。
    ///   既定は取り込み後の寸法)にそろえる(<see cref="ExportPipeline.ReadWorkingPixelsNative"/>)。</item>
    /// <item>保存済みの編集状態をそのまま当てる(<see cref="SessionRecolor.Apply"/>)。</item>
    /// <item>取り込み済みの元テクスチャと同じ寸法・圧縮形式・ミップ・色空間・サンプリング設定にそろえる。
    ///   そろえないと VRAM が増えてパフォーマンスランクが落ちる。形式はビルド対象(PC/Android)ごとに
    ///   Unity が取り込んだものに従うので、Android へ切り替えれば ASTC 等になる。</item>
    /// </list>
    /// 再生のたびに走るので、出来上がり(圧縮済みの生データ)を Library にキャッシュする。
    /// </summary>
    internal static class RecipeTextureBuilder {
        internal enum Failure {
            None,
            /// <summary>レシピに元テクスチャが設定されていない。</summary>
            NoSourceTexture,
            /// <summary>レシピの中身が空・壊れている・このバージョンより新しい。</summary>
            UnreadableRecipe,
            /// <summary>レシピに有効なゾーンが無い(色替えするものが無い)。</summary>
            NoEnabledZones,
            /// <summary>原本も取り込み済みテクスチャも読めない。</summary>
            SourceUnreadable,
            /// <summary>原本の PNG/JPG が壊れているか扱えない形式で、取り込み済みテクスチャも読めない(Read/Write が無い)。</summary>
            SourceUndecodable,
        }

        // キャッシュの中身の作り方を変えたら上げる(古いキャッシュを読まないため)。
        // 2: ミップ・圧縮・アルファを取り込みと同じ処理(TextureGenerator)で作るようにした(2026-11-11。中身が変わる)。
        // 3: ヘッダーに持ち主(コードの同一性・レシピ・元テクスチャ・中身・ビルド対象)を書き、無効になったものをすぐ消す
        //    ようにした(2026-12-06。それまでは合計が上限を超えるまで残していた)。
        private const int CacheFormatVersion = 3;
        // 合計の上限(最後の歯止め)。無効になったものは上限に関係なくすぐ消す(DeleteSuperseded・SweepCache)ので、
        // ふつうはレシピの数 × ビルド対象の数(PC と Android を行き来するとき)しか残らない。
        private const long CacheMaxBytes = 2L * 1024 * 1024 * 1024;

        internal static string CacheDir =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library/Iroca/RecipeTextureCache"));

        /// <summary>
        /// 差し替え用テクスチャを作る(キャッシュがあればそれを使う)。失敗したら null と理由を返す。
        /// <paramref name="beforeCompute"/> は、キャッシュに無くて色替えを計算するときだけ、始める直前に 1 回呼ぶ
        /// (呼び出し側が進み具合を出すため)。
        /// </summary>
        public static Texture2D Build(IrocaRecipe recipe, out Failure failure, Action beforeCompute = null) {
            failure = Failure.None;
            var like = recipe != null ? recipe.sourceTexture : null;
            if (like == null) { failure = Failure.NoSourceTexture; return null; }

            string key = CacheKey(recipe, like);
            var cached = TryLoadCache(key, like);
            if (cached != null) {
                return cached;
            }

            beforeCompute?.Invoke();
            BeginCompute();
            try {
                if (!TryRecolorNative(recipe, out var pixels, out bool fromFile, out var shares, out failure)) {
                    return null;
                }
                Texture2D tex;
                try {
                    tex = CreateMatching(pixels, like, fromFile);
                } finally {
                    pixels.Release();
                }
                TryStoreCache(key, tex, OwnerOf(recipe, like));
                RecipeZoneShares.Store(key, shares);
                FinishLike(tex, like);
                return tex;
            } finally {
                EndCompute();
            }
        }

        /// <summary>
        /// レシピの色替えで、どのゾーンがどこを塗るか(<see cref="ZoneShareGrid"/>)だけを求める(<see cref="RecipeZoneShares"/> が、
        /// 差し替えテクスチャをキャッシュから読んで計算しなかったときに使う)。色替えを 1 回走らせ、画素は捨てる。作れなければ null。
        /// メインスレッドで呼ぶ。
        /// </summary>
        internal static ZoneShareGrid ComputeZoneShares(IrocaRecipe recipe) {
            BeginCompute();
            try {
                if (!TryRecolorNative(recipe, out var pixels, out _, out var shares, out _)) {
                    return null;
                }
                pixels.Release();
                return shares;
            } finally {
                EndCompute();
            }
        }

        // 色替えの計算をしている数(作業配列を借りうる区間。続けて作る区間も含む)と、計算した後まだ手放していないか。
        // メインスレッドからしか触らない。
        private static int s_computing;
        private static bool s_releaseDue;

        // 計算を始める(メインスレッド)。終えたら必ず EndCompute を呼ぶ。
        private static void BeginCompute() {
            s_computing++;
            s_releaseDue = true;
            NativeMemoryLifecycle.WorkStarted();
        }

        // 計算を 1 つ終える(メインスレッド)。
        private static void EndCompute() {
            NativeMemoryLifecycle.WorkEnded();
            EndHold();
        }

        // 続けて投げた計算も全部終わったら、作業配列(ネイティブメモリ)と色の表を OS へ返す。いろかのウィンドウが
        // 開いていれば返さない(編集の次の 1 手が作業配列と色の表を作り直すことになる。ウィンドウを閉じたときに
        // まとめて返る)。ウィンドウを閉じるとシーンのプレビューが登録済みのレシピを作り直すので、ここで返さないと
        // 閉じたときの解放が打ち消され、4K で 600MB ほどがエディタを閉じるまで残っていた。
        private static void EndHold() {
            if (--s_computing > 0 || !s_releaseDue) {
                return;
            }
            if (EditingSessionRegistry.Any) {
                return;
            }
            s_releaseDue = false;
            NativeMemoryLifecycle.ReleaseWhenIdle();
        }

        /// <summary>
        /// 続けて何枚も作る間(非破壊ビルドの 1 段)は作業配列を手放さず、終わったときにまとめて手放す
        /// (1 枚ごとに手放すと、次の 1 枚が作業配列を確保し直す)。メインスレッドで使う。
        /// </summary>
        internal static IDisposable KeepWorkBuffers() {
            s_computing++;
            return new KeepScope();
        }

        private sealed class KeepScope : IDisposable {
            private bool _disposed;

            public void Dispose() {
                if (_disposed) {
                    return;
                }
                _disposed = true;
                EndHold();
            }
        }

        /// <summary>
        /// <see cref="Build"/> の非同期版(シーンのプレビュー用。初めて映すときにエディタを止めないため)。
        /// 重い色替えの計算と縮小はバックグラウンドで回す。原本の読み込みとテクスチャ作り(Unity の API)はメインスレッドで、
        /// 別の tick に分けて行う。元テクスチャに取り込み設定があれば(ほとんどの場合)、テクスチャ作り・ミップ・圧縮は
        /// 取り込みと同じ処理(TextureGenerator)が 1 回の tick でまとめて行う(メインスレッドでしか呼べず、分けられない。
        /// 2022.3 の実測で 4K BC7 が約 0.34 秒、8K が約 1.1 秒)。取り込み設定が無い・形が合わなかったときだけ、
        /// 画素の確定と圧縮を別の tick に分ける以前の作りになる。出来上がりとキャッシュは <see cref="Build"/> と同じ。
        /// <paramref name="done"/> は必ずメインスレッドで 1 回呼ぶ(作れなければ null)。キャッシュがあるときや
        /// 作れないと分かっているとき(レシピが空・壊れている)は、この呼び出しの中で呼ぶ。
        /// <para>
        /// 途中で例外が出ても null で呼ぶ。シーンのプレビューは NDMF が全部のノードの完了を待ってから切り替えるので、
        /// 呼ばれないままだと、ほかのツールの分も含めてシーンの NDMF のプレビュー全体が古い表示のまま止まる
        /// (作りかけは <see cref="RecipePreviewTextures"/> が共有するので、プレビューを入れ直しても直らない)。
        /// </para>
        /// </summary>
        internal static void BuildAsync(IrocaRecipe recipe, Action<Texture2D> done)
            => BuildAsync(recipe, CancellationToken.None, done);

        /// <summary>
        /// <see cref="BuildAsync(IrocaRecipe, Action{Texture2D})"/> の取り消せる版。<paramref name="cancellationToken"/> が
        /// 取り消されたら、計算の途中でも止まるのを待たずに(次の tick で)<paramref name="done"/> を null で呼ぶ
        /// (待っていたシーンのプレビューが、元のテクスチャのまま次の表示へ進めるように)。計算は作業配列をプールへ返して
        /// 止まり、途中の結果はテクスチャにもキャッシュにもしない。取り消しても、実行中の計算の数
        /// (作業配列の解放の判断に使う)はずれない。
        /// </summary>
        internal static void BuildAsync(IrocaRecipe recipe, CancellationToken cancellationToken, Action<Texture2D> done) {
            bool called = false;
            var registration = default(CancellationTokenRegistration);
            void Once(Texture2D tex) {
                if (called) {
                    if (tex != null) {
                        UnityEngine.Object.DestroyImmediate(tex);   // 受け取り手がいない
                    }
                    return;
                }
                called = true;
                registration.Dispose();
                done(tex);
            }

            // 取り消しはどのスレッドから来てもよいので、知らせるのはメインスレッドへ戻してから。
            if (cancellationToken.CanBeCanceled) {
                registration = cancellationToken.Register(() => PreviewJobMainThread.Post(() => Once(null)));
            }
            try {
                StartBuild(recipe, cancellationToken, Once);
            } catch (Exception ex) {
                IrocaLog.Unexpected(ex, recipe);
                Once(null);
            }
        }

        private static void StartBuild(IrocaRecipe recipe, CancellationToken ct, Action<Texture2D> done) {
            var like = recipe != null ? recipe.sourceTexture : null;
            if (like == null) { done(null); return; }

            string key = CacheKey(recipe, like);
            var cached = TryLoadCache(key, like);
            if (cached != null) { done(cached); return; }

            if (!TryLoadState(recipe, out var state, out _)) { done(null); return; }
            var build = new AsyncBuild { like = like, key = key, owner = OwnerOf(recipe, like), state = state, ct = ct, done = done };
            PostOrFail(done, () => {
                // 読む前に取り消された(待っていたプレビューがもう要らない)。
                if (ct.IsCancellationRequested) { done(null); return; }
                if (like == null) { done(null); return; }
                // PNG は順番が来てから計算のスレッドで読む(4K で 0.2 秒ほどメインスレッドを止めないように。待っている間、
                // 映すレシピの数だけ画素を持ち続けることもなくなる)。それ以外と扱わない PNG は LoadImage・GPU の展開が
                // 要るのでここで読む。
                string srcPath = AssetDatabase.GetAssetPath(like);
                NativePixels pixels = null;
                build.fromFile = true;   // 計算のスレッドで読むのは、原本ファイルの PNG
                if (!CanReadOffMainThread(srcPath) && !TryReadPixels(like, out pixels, out build.fromFile, out _)) { done(null); return; }
                QueueCompute(build, pixels, srcPath, like.width, like.height);
            });
        }

        // 非同期で作る 1 件の、計算の前後で使うもの(メインスレッドで作り、計算のスレッドは state を読むだけ)。
        private sealed class AsyncBuild {
            public Texture2D like;
            public string key;
            // キャッシュに書くときの持ち主(作り始めたときのもの)。
            public CacheOwner owner;
            public IrocaSessionState state;
            public CancellationToken ct;
            public Action<Texture2D> done;
            // 画素が原本ファイルを読んだものか(取り込み済みテクスチャの画素なら false。ApplyAlphaSource)。メインスレッドで書く。
            public bool fromFile;
            // 計算のときに記録した、どのゾーンがどこを塗るか(計算のスレッドで書き、計算の後にメインスレッドで読む)。
            public ZoneShareGrid shares;
        }

        // 色替えの計算を、前に投げた計算の後ろにつなぐ(メインスレッド)。pixels が null なら、計算のスレッドで PNG(srcPath)を
        // importW×importH の作業解像度で読む。
        // 計算は 1 本ずつ。シーンのプレビューは映すレシピの数だけ同時にここへ来るので、並べて走らせると作業配列のプールが
        // その組数ぶん膨らむ。計算そのものが全コアを使うので、順番にしても合計の時間はほぼ同じ。
        // 前の計算の成否は見ない(1 つが失敗しても後ろは作る)。
        private static void QueueCompute(AsyncBuild b, NativePixels pixels, string srcPath, int importW, int importH) {
            var ct = b.ct;
            var state = b.state;
            BeginCompute();
            var compute = s_lastCompute.ContinueWith(_ => {
                try {
                    // 順番を待つ間に取り消されたら計算しない。計算中に取り消されたら、PixelProcessor が作業配列を
                    // プールへ返して OperationCanceledException で抜ける(画素はここで手放す)。
                    ct.ThrowIfCancellationRequested();
                    if (pixels == null) {
                        try {
                            pixels = TextureIO.TryDecodePngOffMainThread(srcPath, importW, importH, ct);
                        } catch (Exception ex) when (ExportPipeline.IsOpenFailure(ex)) {
                            // 開けなかった(順番を待つ間に、ほかのアプリがつかんだ)。下と同じくメインスレッドで読み直し、そこでも
                            // 開けなければ、同期のビルドと同じ理由を記録して止める(TryReadPixels)。
                        }
                        if (pixels == null) {
                            // ヘッダーは読めたが、画素の途中で壊れている。ウィンドウ・同期のビルドと同じ画素にするため、メインスレッドで
                            // 読み直す(FinishAsync。LoadImage と取り込み済みテクスチャ)。
                            return null;
                        }
                    }
                    b.shares = Recolor(pixels, state, ct);
                    return pixels;
                } catch {
                    pixels?.Release();
                    throw;
                }
            }, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
            // compute そのものを持つと、結果の画素(4K で 64MB)まで static で持ち続けるので、結果を持たない
            // 後続のタスクをつなぎ目にする(後続は走り終えると前のタスクへの参照を手放す)。
            s_lastCompute = compute.ContinueWith(_ => { }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            compute.ContinueWith(t => PostOrFail(b.done, () => {
                try {
                    FinishAsync(t, b);
                } finally {
                    EndCompute();
                }
            }), TaskScheduler.Default);
        }

        // 最後に投げた計算(メインスレッドからしか触らない)。
        private static Task s_lastCompute = Task.CompletedTask;

        // 別スレッドで読める PNG か。ファイルが無い・開けないときは false(TryReadPixels が理由を記録して失敗にする)。
        private static bool CanReadOffMainThread(string srcPath) {
            if (string.IsNullOrEmpty(srcPath)) {
                return false;
            }
            try { return PngFileDecoder.CanDecode(srcPath); } catch (Exception ex) when (ExportPipeline.IsOpenFailure(ex)) {
                return false;
            }
        }

        // メインスレッドの次の tick で work を回す。例外で抜けたら記録して done(null)(done は 1 回目の呼び出しだけが有効)。
        private static void PostOrFail(Action<Texture2D> done, Action work) {
            PreviewJobMainThread.Post(() => {
                try {
                    work();
                } catch (Exception ex) {
                    IrocaLog.Unexpected(ex);
                    done(null);
                }
            });
        }

        // 計算が終わったあとのメインスレッドの仕事(テクスチャ作り。取り込みと同じ処理ならこの tick で圧縮まで済み、
        // 以前の作りなら次の tick で圧縮する。最後にキャッシュへ書く)。
        private static void FinishAsync(Task<NativePixels> t, AsyncBuild b) {
            var like = b.like;
            var key = b.key;
            var ct = b.ct;
            var done = b.done;
            // 計算している間に元テクスチャが消えたら作らない(取り込み直しで寸法が変わったなら合わせて縮める)。
            // 計算した画素はテクスチャへ写したらすぐ手放す(失敗した計算は自分で手放している)。
            var pixels = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
            // 取り消されたら作らない(計算し終えていても、もう要らないものに圧縮とキャッシュの書き込みで
            // メインスレッドを使わない。done は取り消したときに呼ばれる)。
            if (ct.IsCancellationRequested) {
                pixels?.Release();
                done(null);
                return;
            }
            if (t.Status == TaskStatus.RanToCompletion && pixels == null) {
                // 計算のスレッドで PNG の画素を読めなかった(ヘッダーは読めたが途中で壊れている・開けなかった)。同期のビルドと同じく
                // メインスレッドで読み直し(LoadImage・取り込み済みテクスチャ)、同じ計算の列へもう一度積む。読めなければ作らない。
                if (like == null || !TryReadPixels(like, out var reread, out b.fromFile, out _)) {
                    done(null);
                    return;
                }
                QueueCompute(b, reread, null, 0, 0);
                return;
            }
            Texture2D tex;
            bool compressed = false;
            try {
                tex = Step(() => pixels == null || like == null ? null : CreateMatchingUncompressedOrFull(pixels, like, out compressed), null);
            } finally {
                pixels?.Release();
            }
            if (tex == null) {
                if (t.IsFaulted && !(t.Exception.GetBaseException() is OperationCanceledException)) {
                    IrocaLog.Unexpected(t.Exception.GetBaseException());
                }
                done(null);
                return;
            }
            PostOrFail(done, () => {
                if (like == null || ct.IsCancellationRequested) {
                    UnityEngine.Object.DestroyImmediate(tex);
                    done(null);
                    return;
                }
                done(Step(() => {
                    if (!compressed) {
                        Compress(tex, like, b.fromFile);
                    }
                    TryStoreCache(key, tex, b.owner);
                    RecipeZoneShares.Store(key, b.shares);
                    FinishLike(tex, like);
                    return tex;
                }, tex));
            });
        }

        // 失敗したら記録して、作りかけを捨てて null を返す。
        private static Texture2D Step(Func<Texture2D> work, Texture2D partial) {
            try {
                return work();
            } catch (Exception ex) {
                IrocaLog.Unexpected(ex);
                if (partial != null) {
                    UnityEngine.Object.DestroyImmediate(partial);
                }
                return null;
            }
        }

        /// <summary>
        /// 原本を作業解像度(<see cref="WorkingResolution"/>)で読み、レシピの編集状態を当てた画素を返す。
        /// プレビューと同じ読み方・同じ処理なので、同じ編集状態ならいろかの画面の確定結果とバイト単位で一致する
        /// (作業解像度が元ファイルと同じときは「適用して保存」の書き出しとも一致する)。
        /// </summary>
        internal static bool TryRecolor(IrocaRecipe recipe, out Color32[] pixels, out int width, out int height,
            out Failure failure) {
            pixels = null; width = height = 0;
            if (!TryRecolorNative(recipe, out var native, out _, out _, out failure)) {
                return false;
            }
            try {
                pixels = native.ToArray();
                width = native.Width;
                height = native.Height;
            } finally {
                native.Release();
            }
            return true;
        }

        // TryRecolor と同じ画素を Mono のヒープの外に作る(ビルドが使う。参照 1 で返すので呼び出し側が Release する)。
        // 非破壊ビルド・シーンのプレビューはいろかのウィンドウを閉じた後にも走るので、管理配列で持つとその分
        // (4K で 64MB)Mono のヒープが広がったまま残る。
        // fromFile は、画素が原本ファイルを読んだものか(取り込み済みテクスチャの画素なら false)。
        // shares は、同じ計算で記録した、どのゾーンがどこを塗るか(影の色をマテリアルごとに合わせるのに使う)。
        private static bool TryRecolorNative(IrocaRecipe recipe, out NativePixels pixels, out bool fromFile,
            out ZoneShareGrid shares, out Failure failure) {
            pixels = null;
            fromFile = false;
            shares = null;
            if (!TryLoadState(recipe, out var state, out failure)) {
                return false;
            }
            if (!TryReadPixels(recipe.sourceTexture, out pixels, out fromFile, out failure)) {
                return false;
            }
            try {
                shares = Recolor(pixels, state);
            } catch {
                pixels.Release();
                pixels = null;
                throw;
            }
            return true;
        }

        /// <summary>
        /// 画素をその場で色替えする(バックグラウンドスレッドから呼んでよい)。<see cref="SessionRecolor.Apply(Color32*, int, int, IrocaSessionState, CancellationToken)"/>
        /// と同じ計算で、選択を格子の点だけ記録して(<see cref="SelectionCache.ForSamples"/>。記録しても計算は同じで、出力は変わらない)、
        /// どのゾーンがどこを塗るかを返す(有効なゾーンが無ければ null で、画素は変えない)。
        /// </summary>
        private static unsafe ZoneShareGrid Recolor(NativePixels pixels, IrocaSessionState state,
            CancellationToken cancellationToken = default) {
            var input = RecolorInput.FromSaved(state);
            if (input == null) {
                return null;
            }
            int w = pixels.Width, h = pixels.Height;
            try {
                int[] samples = ZoneShareGrid.Samples(w, h, out _, out _);
                bool[] counted = ZoneShareGrid.Opaque(pixels.Ptr, samples);
                using (var selection = SelectionCache.ForSamples(samples)) {
                    PixelProcessor.ProcessPixelsNative(pixels.Ptr, w, h, input.Masks, input.Zones, input.Settings,
                        cancellationToken, selectionCache: selection);
                    return ZoneShareGrid.Capture(selection, true, samples, w, h, input.Zones, input.Masks, counted);
                }
            } finally {
                input.ReleaseMasks();
            }
        }

        // レシピの編集状態を読み、色替えするものがあるか確かめる(軽い)。
        private static bool TryLoadState(IrocaRecipe recipe, out IrocaSessionState state, out Failure failure) {
            state = null; failure = Failure.None;
            var src = recipe != null ? recipe.sourceTexture : null;
            if (src == null) { failure = Failure.NoSourceTexture; return false; }
            state = RecipeStore.Load(recipe);
            if (state == null) { failure = Failure.UnreadableRecipe; return false; }
            if (RecolorInput.CountEnabled(state.zones) == 0) { failure = Failure.NoEnabledZones; return false; }
            return true;
        }

        // 原本の画素を作業解像度で読む(4K で 0.2 秒ほど)。Unity の API を使うのでメインスレッドで呼ぶ
        // (シーンのプレビューの PNG は計算のスレッドで読むので、ここを通らない)。
        // 読めたら参照 1 の画素を返す(呼び出し側が Release する)。fromFile は、原本ファイルを読んだか(取り込み済みテクスチャの
        // 画素なら false)。
        private static bool TryReadPixels(Texture2D src, out NativePixels pixels, out bool fromFile, out Failure failure) {
            failure = Failure.None;
            string srcPath = AssetDatabase.GetAssetPath(src);
            var kind = ExportPipeline.ReadSource(srcPath, src, workingSize: true, out pixels, out string openError);
            fromFile = kind == ExportPipeline.SourceKind.File;
            if (kind == ExportPipeline.SourceKind.Locked) {
                // 原本のファイルを開けない(ほかのアプリが掴んでいる・同期サービスのオンライン専用ファイル・
                // Unity の外で消した等)。取り込み済みテクスチャ(縮小・圧縮済み)では代えず、ビルドでは「元テクスチャを
                // 読めません」として報告する。
                IrocaLog.Warning(LogText.SourceUnreadableForRecolor(srcPath) + LogText.Cause(openError), context: src);
                failure = Failure.SourceUnreadable;
                return false;
            }
            if (!ExportPipeline.HasPixels(kind)) {
                failure = kind == ExportPipeline.SourceKind.Undecodable ? Failure.SourceUndecodable : Failure.SourceUnreadable;
                return false;
            }
            return true;
        }

        /// <summary>
        /// 取り込み済みの <paramref name="like"/> と同じ寸法・形式・ミップ有無・色空間のテクスチャを作る
        /// (読み書き可能のまま返す。サンプリング設定などは <see cref="FinishLike"/> でそろえる)。渡す画素は、原本ファイルを読んだもの
        /// (取り込み設定の Alpha Source がまだ当たっていない)として扱う。
        /// </summary>
        internal static unsafe Texture2D CreateMatching(Color32[] pixels, int width, int height, Texture2D like) {
            if (pixels.Length < (long)width * height) {
                throw new ArgumentException($"pixels.Length({pixels.Length}) < {width}x{height}", nameof(pixels));
            }
            fixed (Color32* p = pixels) {
                return CreateMatching(p, width, height, like, fromSourceFile: true);
            }
        }

        private static unsafe Texture2D CreateMatching(NativePixels pixels, Texture2D like, bool fromSourceFile)
            => CreateMatching(pixels.Ptr, pixels.Width, pixels.Height, like, fromSourceFile);

        // 取り込み設定(TextureImporter)があれば、取り込みと同じ処理(TextureGenerator)で作る。無ければ以前の作り。
        private static unsafe Texture2D CreateMatching(Color32* pixels, int width, int height, Texture2D like, bool fromSourceFile) {
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(like)) as TextureImporter;
            if (importer != null && GeneratesLikeImport(importer)) {
                var generated = GenerateLikeImport(pixels, width, height, like, importer);
                if (generated != null) {
                    return generated;
                }
            }
            var tex = CreateUncompressed(pixels, width, height, like);
            Compress(tex, like, fromSourceFile);
            return tex;
        }

        // 以前の作り(面積平均で取り込み後の寸法へ・Apply の単純なフィルタでミップ・CompressTexture)。製品は呼ばない
        // (取り込み設定の無い元テクスチャは、CreateMatching が同じ 2 段を自分で行う)。今の作りと比べる計測
        // (TextureGeneratorBenchTests)だけが、名前で呼ぶ(渡すのは PNG を読んだ画素)。
        private static Texture2D CreateMatchingByApply(NativePixels pixels, Texture2D like) {
            var tex = CreateUncompressed(pixels, like);
            Compress(tex, like, fromSourceFile: true);
            return tex;
        }

        // TextureGenerator で作れる種類か。色替えするのはふつうのテクスチャ(Default)とスプライト(画素は同じ作り)。
        // 法線マップなどは画素の意味が違うので以前の作りのまま。
        private static bool GeneratesLikeImport(TextureImporter importer)
            => importer.textureType == TextureImporterType.Default || importer.textureType == TextureImporterType.Sprite;

        /// <summary>
        /// 色替えした画素から、取り込みと同じ処理(<see cref="TextureGenerator.GenerateTexture"/>)で差し替えテクスチャを作る
        /// (2026-11-11、点検 D-8 段 2)。縮小・ミップのフィルタ(Kaiser・Preserve Coverage・Fadeout)・Alpha Source・圧縮が、
        /// 元テクスチャの取り込み設定とビルド対象のプラットフォーム設定どおりになる。以前は Apply の単純なフィルタでミップを作り、
        /// 遠くで見たときの見え方が Unity で普通に使ったときと違っていた。同じ画素なら取り込み済みのテクスチャと生データが
        /// 同じになることを確かめた(2022.3・6000.0、BC7・DXT5・Crunch・8K・縮小、Android の ASTC・ETC。dev_safe の
        /// Tests/Baselines/texgen-2026-11-11)。呼んでいる間だけ作業領域が増える(この呼び出しだけなら 4K で +0.36GB・8K で +1.7GB、
        /// ビルド全体のピークでは 4K で +0.13GB・8K で +0.8GB。終われば返り、後に残る量は増えない)。メインスレッドで呼ぶ。
        /// 読み書きできるまま返す(キャッシュへ書くため。読めなくするのは <see cref="FinishLike"/>)。
        /// 出来上がりが取り込み済みの <paramref name="like"/> と違う寸法・形式・ミップ数になったら null を返す(呼ぶ側が以前の作りで
        /// 作る。<see cref="SameShape"/>)。
        /// </summary>
        private static unsafe Texture2D GenerateLikeImport(Color32* pixels, int width, int height, Texture2D like,
            TextureImporter importer) {
            var tis = new TextureImporterSettings();
            importer.ReadTextureSettings(tis);
            tis.readable = true;
            tis.textureType = TextureImporterType.Default;   // スプライトの切り出しの情報は要らない(画素は同じ)
            var settings = new TextureGenerationSettings(TextureImporterType.Default) {
                textureImporterSettings = tis,
                platformSettings = PlatformSettingsForBuild(importer),
                sourceTextureInformation = new SourceTextureInformation {
                    width = width, height = height, containsAlpha = importer.DoesSourceTextureHaveAlpha(), hdr = false,
                },
                enablePostProcessor = false,
            };
            var input = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<Color32>(pixels, width * height, Allocator.None);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            var safety = AtomicSafetyHandle.Create();
            NativeArrayUnsafeUtility.SetAtomicSafetyHandle(ref input, safety);
#endif
            Texture2D tex;
            try {
                var output = TextureGenerator.GenerateTexture(settings, input);
                tex = output.texture as Texture2D;
                // 使うのは texture だけ。ほかに作られたもの(サムネイル、Texture2D でなかった texture)は、受け取った側が捨てないと
                // 次のスクリプトの読み直しまで残る。
                if (output.thumbNail != null) {
                    UnityEngine.Object.DestroyImmediate(output.thumbNail);
                }
                if (tex == null && output.texture != null) {
                    UnityEngine.Object.DestroyImmediate(output.texture);
                }
            } finally {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                AtomicSafetyHandle.Release(safety);
#endif
            }
            if (tex == null) {
                throw new InvalidOperationException($"TextureGenerator がテクスチャを返しませんでした: {like.name}");
            }
            // 取り込み済みと違う寸法・形式のものを、ビルドやプレビューへ入れない(入れるとキャッシュにも残る)。ここで渡す設定は取り込み設定と
            // ビルド対象のプラットフォーム設定だけで、取り込みの結果を変えるほかの仕組み(Build Settings の Asset Import Overrides の
            // 最大寸法・圧縮の上書きなど)は見ていない。違ったら捨てて、取り込み済みの寸法・形式に必ずそろえる以前の作りへ戻す。
            if (!SameShape(tex, like)) {
                WarnShapeMismatchOnce(tex, like);
                UnityEngine.Object.DestroyImmediate(tex);
                return null;
            }
            // TextureGenerator は Mipmap Limit Group を写さない(作った後には変えられない)。グループが元と違えば、同じ寸法・形式・
            // ミップ数で mipmap limit を写したテクスチャを作り(NewLike)、生データを写す(圧縮済みの大きさ。4K BC7 で 21MB)。
            if (tex.mipmapLimitGroup != like.mipmapLimitGroup) {
                var copy = NewLike(tex.width, tex.height, tex.format, tex.mipmapCount,
                    !GraphicsFormatUtility.IsSRGBFormat(tex.graphicsFormat), like);
                try {
                    copy.LoadRawTextureData(tex.GetRawTextureData<byte>());
                    copy.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                } catch {
                    UnityEngine.Object.DestroyImmediate(copy);
                    throw;
                } finally {
                    UnityEngine.Object.DestroyImmediate(tex);
                }
                tex = copy;
            }
            if (tex.ignoreMipmapLimit != like.ignoreMipmapLimit) {
                tex.ignoreMipmapLimit = like.ignoreMipmapLimit;
            }
            return tex;
        }

        /// <summary>
        /// 出来上がりが、取り込み済みのテクスチャと同じ寸法・形式・ミップ数・色空間か。色空間(sRGB か Linear か)は
        /// <see cref="TextureFormat"/> に出ないので graphicsFormat で比べる(違うと、同じ画素でも明るさが違って映る)。
        /// </summary>
        internal static bool SameShape(Texture2D tex, Texture2D like)
            => tex.width == like.width && tex.height == like.height && tex.format == like.format
                && tex.mipmapCount == like.mipmapCount && tex.graphicsFormat == like.graphicsFormat;

        // 同じテクスチャについては 1 回だけ知らせる(ビルド・プレビューのたびに出さない)。
        private static readonly HashSet<string> s_shapeMismatchWarned = new HashSet<string>();

        private static void WarnShapeMismatchOnce(Texture2D tex, Texture2D like) {
            string path = AssetDatabase.GetAssetPath(like);
            if (!s_shapeMismatchWarned.Add(path ?? like.name)) {
                return;
            }
            IrocaLog.Warning(LogText.RecoloredShapeAdjusted(path), context: like);
            IrocaLog.Detail(LogText.RecoloredShapeDetail(
                $"{tex.width}x{tex.height} {tex.graphicsFormat} (mips {tex.mipmapCount})",
                $"{like.width}x{like.height} {like.graphicsFormat} (mips {like.mipmapCount})"), context: like);
        }

        // 今のビルド対象のプラットフォーム設定(取り込みが使うもの)。上書きしていなければ既定の設定(Standalone の名前で
        // 引くと、上書きしていないときに形式が既定と違うものになる)。
        private static TextureImporterPlatformSettings PlatformSettingsForBuild(TextureImporter importer) {
            var group = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget);
            string platform = group == BuildTargetGroup.Android ? "Android"
                : group == BuildTargetGroup.iOS ? "iPhone"
                : "Standalone";
            var ps = importer.GetPlatformTextureSettings(platform);
            return ps.overridden ? ps : importer.GetDefaultPlatformTextureSettings();
        }

        // 非同期の 1 つ目の tick: 取り込みと同じ処理で作れるなら圧縮まで済ませる(compressed = true)。作れなければ以前と同じく
        // 圧縮の前まで(圧縮は次の tick)。
        private static unsafe Texture2D CreateMatchingUncompressedOrFull(NativePixels pixels, Texture2D like, out bool compressed) {
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(like)) as TextureImporter;
            if (importer != null && GeneratesLikeImport(importer)) {
                var generated = GenerateLikeImport(pixels.Ptr, pixels.Width, pixels.Height, like, importer);
                if (generated != null) {
                    compressed = true;
                    return generated;
                }
            }
            compressed = false;
            return CreateUncompressed(pixels, like);
        }

        private static unsafe Texture2D CreateUncompressed(NativePixels pixels, Texture2D like)
            => CreateUncompressed(pixels.Ptr, pixels.Width, pixels.Height, like);

        // 圧縮の前まで(寸法・ミップ有無・色空間を like にそろえた RGBA32)。画素(width*height)はテクスチャの
        // 一番上のミップへ直接書く(寸法が違えば縮めながら)。管理配列を経由しない。
        private static unsafe Texture2D CreateUncompressed(Color32* pixels, int width, int height, Texture2D like) {
            int dw = like.width, dh = like.height;
            bool linear = !GraphicsFormatUtility.IsSRGBFormat(like.graphicsFormat);
            bool mips = like.mipmapCount > 1;
            var tex = NewLike(dw, dh, TextureFormat.RGBA32, mips ? -1 : 1, linear, like);
            try {
                var top = (Color32*)NativeArrayUnsafeUtility.GetUnsafePtr(tex.GetPixelData<Color32>(0));
                if (dw == width && dh == height) {
                    long bytes = (long)dw * dh * sizeof(Color32);
                    Buffer.MemoryCopy(pixels, top, bytes, bytes);
                } else {
                    WorkingResolution.ResizeArea(pixels, width, height, dw, dh, top);
                }
                tex.Apply(updateMipmaps: mips, makeNoLongerReadable: false);
            } catch {
                UnityEngine.Object.DestroyImmediate(tex);
                throw;
            }
            return tex;
        }

        /// <summary>
        /// 差し替え用のテクスチャを作る。mipmap limit の設定(「Ignore Mipmap Limit」と Mipmap Limit Group)を
        /// <paramref name="like"/> から写す(利用者の画質設定の上限が元と同じように効く)。作るときにしか渡せない
        /// (グループは後から変えられない)ので、ここで作る。Unity 6 では既定の作り方だと上限を無視する
        /// (ignoreMipmapLimit = true)テクスチャになるので、写さないと低画質の設定が効かない(2022.3 は無視しない)。
        /// 画素は変わらないので、キャッシュの鍵には入れない。
        /// </summary>
        internal static Texture2D NewLike(int width, int height, TextureFormat format, int mipCount, bool linear,
            Texture2D like) {
#if UNITY_6000_0_OR_NEWER
            return new Texture2D(width, height, format, mipCount, linear, false,
                new MipmapLimitDescriptor(!like.ignoreMipmapLimit, like.mipmapLimitGroup));
#else
            return new Texture2D(width, height, format, mipCount, linear, false, like.ignoreMipmapLimit,
                like.mipmapLimitGroup);
#endif
        }

        // 取り込み時の形式へそろえる(アルファを取り込み設定どおりにしてから、圧縮形式なら圧縮、非圧縮なら同じ形式へ詰め替え)。
        // 形式を変える Reinitialize と CompressTexture は、2022.3 で「Ignore Mipmap Limit」を既定へ戻す(グループは残る。
        // NewLike で写したもの)ので、終わったら写し直す。
        private static void Compress(Texture2D tex, Texture2D like, bool fromSourceFile) {
            bool ignoreMipmapLimit = tex.ignoreMipmapLimit;
            try {
                ConvertFormat(tex, like, fromSourceFile);
            } finally {
                tex.ignoreMipmapLimit = ignoreMipmapLimit;
            }
        }

        private static void ConvertFormat(Texture2D tex, Texture2D like, bool fromSourceFile) {
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(like)) as TextureImporter;
            ApplyAlphaSource(tex, importer, fromSourceFile);
            var target = like.format;
            if (target == tex.format) {
                return;
            }
            if (!GraphicsFormatUtility.IsCompressedFormat(like.graphicsFormat)) {
                ConvertUncompressed(tex, target);
                return;
            }
            int quality = 50;
            if (importer != null) {
                quality = Mathf.Clamp(importer.compressionQuality, 0, 100);
            }
            try {
                EditorUtility.CompressTexture(tex, target, quality);
            } catch (Exception) when (CrunchFallback(target) != target) {
                // Crunch 圧縮をエディタ上で再現できない環境では、同じ VRAM 量の非 Crunch 形式にする
                // (Crunch が減らすのはダウンロードサイズで、VRAM は変わらない)。
                EditorUtility.CompressTexture(tex, CrunchFallback(target), quality);
            }
        }

        /// <summary>
        /// 原本ファイル(PNG・JPG)から読んだ画素に、取り込み設定の Alpha Source を取り込みと同じく当てる。原本ファイルは
        /// 取り込み設定を通さずに読む(<see cref="ExportPipeline.ReadSource"/>)ので、当てないと None でも PNG の
        /// アルファが戻り、アルファを使うシェーダーで元には無かった透けや穴が出る。None ならアルファを捨てて不透明に、
        /// From Gray Scale なら RGB の平均をアルファにする(Unity の説明どおり)。色替えはアルファも見て選ぶので、
        /// 色替えの後(出来上がり)に当てる。色替えした画像を同じ取り込み設定で取り込んだとき(書き出し)と同じになる。
        /// <paramref name="fromSourceFile"/> は、画素が原本ファイルを読んだものか(<see cref="ExportPipeline.SourceKind.File"/>)。
        /// 取り込み済みテクスチャの画素(PSD・TGA など。開けなかった PNG の代わりに読んだときも)は、Unity が当て済みなので何もしない。
        /// 読んだ経路で決める: 以前はここだけ拡張子で見分けていて、中身で見分ける読む側と食い違った(中身が PNG の .tga など)。
        /// <paramref name="apply"/> が false なら、GPU へは上げない(呼び出し側がすぐ後で上げるとき)。
        /// </summary>
        internal static unsafe void ApplyAlphaSource(Texture2D tex, TextureImporter importer, bool fromSourceFile,
            bool apply = true) {
            if (!fromSourceFile || importer == null || importer.alphaSource == TextureImporterAlphaSource.FromInput) {
                return;
            }
            if (tex.format != TextureFormat.RGBA32) {
                return;
            }
            bool gray = importer.alphaSource == TextureImporterAlphaSource.FromGrayScale;
            var top = (Color32*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility
                .GetUnsafePtr(tex.GetPixelData<Color32>(0));
            // シーンへ上げる前にメインスレッドで全画素を回すので、行の範囲に分けて並列に書く(画素ごとに独立)。
            int w = tex.width, h = tex.height;
            System.Threading.Tasks.Parallel.For(0, h,
                CoreParallelism.Options(), y => {
                    for (int i = y * w, end = i + w; i < end; i++) {
                        top[i].a = gray ? (byte)((top[i].r + top[i].g + top[i].b + 1) / 3) : (byte)255;
                    }
                });
            // ミップのアルファも作り直す(RGB は同じ一番上から作るので変わらない)。
            if (apply) {
                tex.Apply(updateMipmaps: tex.mipmapCount > 1, makeNoLongerReadable: false);
            }
        }

        /// <summary>
        /// 非圧縮の取り込み形式(アルファの無い画像なら RGB24 など)へ詰め替える。RGBA32 のまま渡すと、アップロードする
        /// 大きさが元より増える(RGB24 なら 1.33 倍)。各ミップの画素はそのまま写す(作り直さない)。
        /// 詰め替えられない形式なら RGBA32 のまま残す。
        /// </summary>
        private static unsafe void ConvertUncompressed(Texture2D tex, TextureFormat target) {
            if (tex.format != TextureFormat.RGBA32) {
                return;
            }
            int mips = tex.mipmapCount;
            bool srgb = GraphicsFormatUtility.IsSRGBFormat(tex.graphicsFormat);
            var original = tex.graphicsFormat;
            var levels = new Unity.Collections.NativeArray<Color32>[mips];
            try {
                for (int m = 0; m < mips; m++) {
                    levels[m] = new Unity.Collections.NativeArray<Color32>(tex.GetPixelData<Color32>(m),
                        Unity.Collections.Allocator.Persistent);
                }
                try {
                    tex.Reinitialize(tex.width, tex.height, GraphicsFormatUtility.GetGraphicsFormat(target, srgb), mips > 1);
                    for (int m = 0; m < mips; m++) {
                        if (target == TextureFormat.RGB24) {
                            // いちばん多い形(アルファの無い画像を圧縮なしで取り込んだもの)は、管理配列を作らずに詰める。
                            var dst = (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility
                                .GetUnsafePtr(tex.GetPixelData<byte>(m));
                            var src = (Color32*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility
                                .GetUnsafeReadOnlyPtr(levels[m]);
                            for (int i = 0, n = levels[m].Length; i < n; i++, dst += 3) {
                                dst[0] = src[i].r;
                                dst[1] = src[i].g;
                                dst[2] = src[i].b;
                            }
                        } else {
                            tex.SetPixels32(levels[m].ToArray(), m);   // まれな形式(RGB565 など)は Unity に変換させる
                        }
                    }
                    tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                } catch (Exception ex) {
                    // SetPixels32 が扱えない形式など。RGBA32 に戻して中身も戻す(大きさが増えるだけで、見た目は同じ)。
                    IrocaLog.Warning(LogText.RecoloredFormatKept(target.ToString()), ex);
                    tex.Reinitialize(tex.width, tex.height, original, mips > 1);
                    for (int m = 0; m < mips; m++) {
                        tex.GetPixelData<Color32>(m).CopyFrom(levels[m]);
                    }
                    tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                }
            } finally {
                foreach (var level in levels) {
                    if (level.IsCreated) {
                        level.Dispose();
                    }
                }
            }
        }

        private static TextureFormat CrunchFallback(TextureFormat f) {
            switch (f) {
                case TextureFormat.DXT1Crunched: return TextureFormat.DXT1;
                case TextureFormat.DXT5Crunched: return TextureFormat.DXT5;
                case TextureFormat.ETC_RGB4Crunched: return TextureFormat.ETC_RGB4;
                case TextureFormat.ETC2_RGBA8Crunched: return TextureFormat.ETC2_RGBA8;
                default: return f;
            }
        }

        /// <summary>
        /// サンプリング設定・mip streaming・読み書き可否を元テクスチャにそろえ、名前を付ける。
        /// 読み書き不可にするとそれ以降 GetPixels できないので最後に呼ぶ。
        /// </summary>
        internal static void FinishLike(Texture2D tex, Texture2D like) {
            tex.name = like.name + " (Iroca)";
            tex.filterMode = like.filterMode;
            tex.wrapModeU = like.wrapModeU;
            tex.wrapModeV = like.wrapModeV;
            tex.wrapModeW = like.wrapModeW;
            tex.anisoLevel = like.anisoLevel;
            tex.mipMapBias = like.mipMapBias;
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(like)) is TextureImporter importer
                && importer.streamingMipmaps) {
                // 実行時に作った Texture2D には mip streaming の公開 API が無いのでシリアライズ値を直接立てる。
                var so = new SerializedObject(tex);
                var streaming = so.FindProperty("m_StreamingMipmaps");
                var priority = so.FindProperty("m_StreamingMipmapsPriority");
                if (streaming != null) {
                    streaming.boolValue = true;
                }
                if (priority != null) {
                    priority.intValue = importer.streamingMipmapsPriority;
                }
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            if (!like.isReadable) {
                tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            }
        }

        // ───────────── キャッシュ(Library/Iroca/RecipeTextureCache) ─────────────
        // 鍵 = 入力の鍵(元テクスチャの取り込み結果(ファイル内容と取り込み設定) + レシピの中身 + 出来上がりの形式)
        //      + いろかのコードの同一性(Core と Services の MVID・Unity のバージョン)。どれかが変われば別の鍵になる。

        /// <summary>
        /// いろかのコードの同一性(キャッシュの鍵のうち、入力でない部分)。出来上がりは色替えの計算(Core)だけでなく、原本の
        /// 読み込み・縮小・Alpha Source・形式の詰め替え(Services の RecipeTextureBuilder・ExportPipeline・TextureIO・
        /// PngFileDecoder・WorkingResolution)でも変わりうるので、両方のアセンブリの MVID を入れる(再コンパイルのたびに変わる)。
        /// 圧縮(CompressTexture)の結果は Unity のバージョンで変わりうるのに Library/Iroca はバージョンを上げても消えないので、
        /// Unity のバージョンも入れる。
        /// </summary>
        internal static readonly string CodeIdentity =
            typeof(SessionRecolor).Assembly.ManifestModule.ModuleVersionId + "|"
            + typeof(RecipeTextureBuilder).Assembly.ManifestModule.ModuleVersionId + "|"
            + Application.unityVersion;

        /// <summary>キャッシュの鍵(<see cref="InputsKey"/> と今のコードの同一性 <see cref="CodeIdentity"/>)。</summary>
        internal static string CacheKey(IrocaRecipe recipe, Texture2D like) => CacheKey(recipe, like, CodeIdentity);

        /// <summary>
        /// コードの同一性を渡す版(テストが「コードが違えば鍵も変わる」を確かめる)。鍵 = 「キャッシュの形式 + コードの同一性 +
        /// 入力の鍵」の SHA256。
        /// </summary>
        internal static string CacheKey(IrocaRecipe recipe, Texture2D like, string codeIdentity) {
            var memo = InputsMemo(recipe, like);
            // 同じコードで前に求めた鍵があれば使う(シーンのプレビューは差し替え枠ごとに呼ぶ)。
            if (ReferenceEquals(memo.code, codeIdentity) && memo.key != null) {
                return memo.key;
            }
            string key = Sha256Hex(CacheFormatVersion + "|" + codeIdentity + "|" + memo.inputsKey, null);
            memo.code = codeIdentity;
            memo.key = key;
            return key;
        }

        /// <summary>
        /// 入力の鍵: 元テクスチャの取り込み結果(ファイル内容と取り込み設定のハッシュ)・寸法・形式・ミップ・作業解像度の規則と、
        /// 中身の鍵(レシピの formatVersion・元テクスチャの GUID・レシピの中身(sessionJson))の SHA256。いろかのコードは入れない
        /// (コードの同一性とは分けて持つ。「前のバージョンの仕上がりのままか」の判定は、いまは <see cref="RecipeOutputVersion"/> が
        /// バージョンの番号で行い、この鍵は使っていない。この鍵だけを読むのはテスト)。
        /// </summary>
        internal static string InputsKey(IrocaRecipe recipe, Texture2D like) => InputsMemo(recipe, like).inputsKey;

        private static KeyMemo InputsMemo(IrocaRecipe recipe, Texture2D like) {
            string srcPath = AssetDatabase.GetAssetPath(like);
            var depHash = AssetDatabase.GetAssetDependencyHash(srcPath);
            string sourceGuid = AssetDatabase.AssetPathToGUID(srcPath) ?? "";
            string json = recipe.sessionJson;
            int formatVersion = recipe.formatVersion;
            int w = like.width, h = like.height, mips = like.mipmapCount;
            var format = like.format;
            var graphicsFormat = like.graphicsFormat;

            // シーンのプレビューは差し替え枠ごと・入力が変わるたびにここを呼ぶ。sessionJson はマスクの base64 を含み
            // 4K で数 MB あるので、同じ入力なら前に求めた鍵を返す。sessionJson は文字列の参照で見分ける(同じ参照なら
            // 中身も同じ。弱い参照の表なので、レシピが文字列を手放せば覚えた分も消える)。ほかの入力(取り込み結果の
            // ハッシュ・寸法・形式・ミップ・formatVersion)は毎回読んで比べ、1 つでも違えば計算し直す。
            // 作業解像度の上限はドメインの中で変わらない(リロードで static ごと作り直す)。
            if (json != null && s_keyMemo.TryGetValue(json, out var memo)
                && memo.depHash == depHash && memo.sourceGuid == sourceGuid && memo.formatVersion == formatVersion
                && memo.width == w && memo.height == h && memo.mipmapCount == mips
                && memo.format == format && memo.graphicsFormat == graphicsFormat) {
                return memo;
            }

            var sb = new StringBuilder();
            sb.Append(depHash.ToString()).Append('|');
            sb.Append(w).Append('x').Append(h).Append('|');
            // 作業解像度の規則(WorkingResolution)。2026-10-25 に、元ファイルの辺が上限以下なら元の解像度で処理する
            // ように変えた(それまでの "src" / "work" と別の鍵にして、前の規則で作った出来上がりを使わない)。
            sb.Append("src").Append(WorkingResolution.MaxSourceSide).Append('|');
            sb.Append((int)format).Append('|').Append((int)graphicsFormat).Append('|');
            sb.Append(mips).Append('|');
            // 中身の鍵: レシピの formatVersion・元テクスチャの GUID・sessionJson。取り込み結果(ビルド対象で変わる)に依らないので、
            // 同じレシピの別のビルド対象の出来上がりが同じ中身のものか(まだ使うか)を見分けられる(DeleteSuperseded)。
            // 「前置き + sessionJson」をつないだ文字列の UTF-8 の SHA256。sessionJson をつないだ写し・UTF-8 のバイト列を
            // 丸ごと作らず、小さい作業配列で少しずつハッシュにかける(Sha256Hex)。
            string contentKey = Sha256Hex(formatVersion + "|" + sourceGuid + "|", json);
            sb.Append(contentKey);
            var fresh = new KeyMemo {
                depHash = depHash,
                sourceGuid = sourceGuid,
                formatVersion = formatVersion,
                width = w,
                height = h,
                mipmapCount = mips,
                format = format,
                graphicsFormat = graphicsFormat,
                contentKey = contentKey,
                inputsKey = Sha256Hex(sb.ToString(), null),
            };
            if (json != null) {
                s_keyMemo.Remove(json);
                s_keyMemo.Add(json, fresh);
            }
            return fresh;
        }

        // InputsMemo が覚える内容(sessionJson の文字列の参照 → そのとき使ったほかの入力と入力の鍵、最後に求めた鍵とそのコードの同一性)。
        // メインスレッドからしか触らないが、ConditionalWeakTable はスレッド安全なのでどこから触っても壊れない。
        private sealed class KeyMemo {
            public Hash128 depHash;
            public string sourceGuid;
            public int formatVersion, width, height, mipmapCount;
            public TextureFormat format;
            public GraphicsFormat graphicsFormat;
            public string contentKey, inputsKey;
            public string code, key;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, KeyMemo> s_keyMemo =
            new System.Runtime.CompilerServices.ConditionalWeakTable<string, KeyMemo>();

        // a と b(null は空)をつないだ文字列の UTF-8 の SHA256 を小文字の 16 進で返す
        // (= SHA256(Encoding.UTF8.GetBytes(a + b)))。4K 文字ずつ符号化してハッシュにかける。Encoder は区切りを
        // またぐサロゲートの組を持ち越し、組になっていないものは GetBytes と同じく置き換え文字にする。
        internal static string Sha256Hex(string a, string b) {
            const int CharChunk = 4096;
            var encoding = Encoding.UTF8;
            var encoder = encoding.GetEncoder();
            var bytes = new byte[encoding.GetMaxByteCount(CharChunk)];
            var chunk = new char[CharChunk];
            using (var sha = SHA256.Create()) {
                // 1 つの Encoder で続けて符号化し、最後だけ flush する(つないだ文字列を符号化するのと同じ)。
                void Feed(string s, bool flushAtEnd) {
                    if (s == null) {
                        s = string.Empty;
                    }
                    for (int i = 0; ;) {
                        int n = Math.Min(chunk.Length, s.Length - i);
                        s.CopyTo(i, chunk, 0, n);
                        i += n;
                        bool end = i >= s.Length;
                        int count = encoder.GetBytes(chunk, 0, n, bytes, 0, flushAtEnd && end);
                        if (count > 0) {
                            sha.TransformBlock(bytes, 0, count, null, 0);
                        }
                        if (end) {
                            break;
                        }
                    }
                }
                Feed(a, flushAtEnd: false);
                Feed(b, flushAtEnd: true);
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var hash = sha.Hash;
                var hex = new StringBuilder(hash.Length * 2);
                foreach (var x in hash) {
                    hex.Append(x.ToString("x2"));
                }
                return hex.ToString();
            }
        }

        // テストもこれでキャッシュファイルを特定する(ファイル名の規則を 1 か所に保つ)。
        internal static string CachePath(string key) => Path.Combine(CacheDir, key + ".tex");

        // 中身はテクスチャの CPU 側のデータとファイルの間で直接写す(管理配列を経由しない)。再生のたびに読むので、
        // 管理配列にすると 1 枚ごと(4K の BC7 で 21MB、非圧縮なら 85MB)の一時配列で Mono のヒープが広がる。
        private static unsafe Texture2D TryLoadCache(string key, Texture2D like) {
            WaitForPendingStore(key);
            string path = CachePath(key);
            if (!File.Exists(path)) {
                return null;
            }
            Texture2D tex = null;
            try {
                using (var fs = File.OpenRead(path))
                using (var br = new BinaryReader(fs)) {
                    if (br.ReadInt32() != CacheFormatVersion) {
                        return null;
                    }
                    ReadOwner(br, out _);   // 鍵が同じならコードも持ち主の中身も同じ(読み飛ばす)
                    int w = br.ReadInt32(), h = br.ReadInt32(), fmt = br.ReadInt32();
                    int mipCount = br.ReadInt32();
                    bool linear = br.ReadBoolean();
                    int len = br.ReadInt32();
                    if (len < 0 || fs.Length - fs.Position < len) {
                        return null;   // 書きかけ
                    }
                    // 計算の途中で元テクスチャの取り込み設定が変わる(ビルド対象の切り替えなど)と、前の設定の鍵で今の寸法・形式の
                    // 結果が入っていることがある。寸法・ミップ数だけでなく、形式と色空間も取り込み済みと同じものだけを使う。
                    bool likeLinear = !GraphicsFormatUtility.IsSRGBFormat(like.graphicsFormat);
                    if (w != like.width || h != like.height || mipCount != like.mipmapCount
                        || fmt != (int)like.format || linear != likeLinear) {
                        throw new InvalidDataException($"cache {w}x{h} {(TextureFormat)fmt} (mips {mipCount}, linear {linear}) != "
                            + $"texture {like.width}x{like.height} {like.format} (mips {like.mipmapCount}, linear {likeLinear})");
                    }
                    tex = NewLike(w, h, (TextureFormat)fmt, mipCount, linear, like);
                    var raw = tex.GetRawTextureData<byte>();
                    if (raw.Length != len) {
                        throw new InvalidDataException($"cache size {len} != texture data size {raw.Length}");
                    }
                    using (var dst = new UnmanagedMemoryStream((byte*)NativeArrayUnsafeUtility.GetUnsafePtr(raw), len, len, FileAccess.Write)) {
                        CopyExactly(fs, dst, len);
                    }
                }
                // GPU へ上げるのは 1 回だけ。元テクスチャが読み書き不可なら、FinishLike が読み書き不可にしながら上げるので、ここでは
                // 上げない(以前は続けて 2 回上げていた。4K の BC7 で 21MB を 2 回。再生のたび・プレビューの枠ごとに通る)。
                if (like.isReadable) {
                    tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                }
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);   // 使った時刻を更新して残りやすくする(古い順に消すため)
                FinishLike(tex, like);
                return tex;
            } catch (Exception ex) {
                if (tex != null) {
                    UnityEngine.Object.DestroyImmediate(tex);
                }
                IrocaLog.Detail(LogText.TextureCacheUnreadable, ex);
                try { File.Delete(path); } catch (Exception) { /* 次回また作り直すだけ */ }
                return null;
            }
        }

        // ちょうど count バイトを写す(小さい作業配列 1 つで。足りなければ投げる)。
        private static void CopyExactly(Stream from, Stream to, long count) {
            var buffer = new byte[64 * 1024];
            while (count > 0) {
                int n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
                if (n <= 0) {
                    throw new EndOfStreamException();
                }
                to.Write(buffer, 0, n);
                count -= n;
            }
        }

        // ───────────── キャッシュの書き込み(背景) ─────────────
        // 1 枚(4K の BC7 で 21MB)を書いてデバイスまで書き切る(AtomicFile の Flush(true))のは、メインスレッドで
        // 数十 ms 以上かかる(シーンのプレビューでは仕上げの tick がそのぶん止まる)。テクスチャの生データをヒープの外へ
        // 写したら(数 ms)、書き込みは背景で 1 本ずつ順に行う(同じ一時ファイル .tmp と TrimCache を取り合わない)。
        // ファイルは AtomicFile が書き切ってから置き換えるので、書きかけが見えることはない。書き終える前に同じ鍵を
        // 読みに来たら(TryLoadCache)、書き終えるのを待ってから読む(作り直さない)。リロードの前・エディタを
        // 閉じる前も書き終えるのを待つ。

        // 最後に投げた書き込みと、書いている途中の鍵(どちらもメインスレッドからしか触らない)。
        private static Task s_lastStore = Task.CompletedTask;
        private static readonly Dictionary<string, Task> s_pendingStores = new Dictionary<string, Task>();
        // リロード・終了の前に書き終えるのを待つ上限(ミリ秒)。
        private const int StoreDrainMilliseconds = 10_000;

        [InitializeOnLoadMethod]
        private static void InstallStoreDrain() {
            AssemblyReloadEvents.beforeAssemblyReload -= DrainStores;
            AssemblyReloadEvents.beforeAssemblyReload += DrainStores;
            EditorApplication.quitting -= DrainStores;
            EditorApplication.quitting += DrainStores;
            // 読み込み直しのたびに(いろかを更新した後も)、もう読まれない出来上がりを消す。
            ScheduleSweep();
        }

        // リロード・終了の前に呼ばれる。ここから例外を投げると他ツールの後始末が呼ばれないので、ここで捕まえる。
        private static void DrainStores() {
            try { WaitForCacheWrites(StoreDrainMilliseconds); } catch (Exception e) { IrocaLog.Unexpected(e); }
        }

        /// <summary>背景のキャッシュの書き込みが全部終わるまで待つ(メインスレッド。テストも使う)。終われば true。</summary>
        internal static bool WaitForCacheWrites(int milliseconds = Timeout.Infinite) {
            bool done = s_lastStore.Wait(milliseconds);
            if (done) {
                s_pendingStores.Clear();
            }
            return done;
        }

        // その鍵を書いている途中なら、書き終えるまで待つ(メインスレッド)。
        private static void WaitForPendingStore(string key) {
            if (!s_pendingStores.TryGetValue(key, out var pending)) {
                return;
            }
            pending.Wait();   // 書き込みの例外は中で受けるので、ここへは出ない
            s_pendingStores.Remove(key);
        }

        private static unsafe void TryStoreCache(string key, Texture2D tex, CacheOwner owner) {
            NativeBuffer data = null;
            try {
                // 書き終えた分を一覧から外す(ここと読むときにしか見ないので、溜めない)。
                if (s_pendingStores.Count > 0) {
                    var done = new List<string>();
                    foreach (var kv in s_pendingStores) {
                        if (kv.Value.IsCompleted) {
                            done.Add(kv.Key);
                        }
                    }
                    foreach (var k in done) {
                        s_pendingStores.Remove(k);
                    }
                }
                // FinishLike で読み書き不可にすると CPU 側のデータが消えるので、ここで写す。
                var raw = tex.GetRawTextureData<byte>();
                int len = raw.Length;
                data = new NativeBuffer(Math.Max(1, len), NativeUsage.Other);
                Buffer.MemoryCopy(NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(raw), (void*)data.Ptr, len, len);
                var header = new CacheHeader {
                    width = tex.width,
                    height = tex.height,
                    format = (int)tex.format,
                    mipCount = tex.mipmapCount,
                    linear = !GraphicsFormatUtility.IsSRGBFormat(tex.graphicsFormat),
                    length = len,
                };
                string dir = CacheDir, path = CachePath(key), sharesDir = RecipeZoneShares.CacheDir;
                var buffer = data;
                data = null;
                var store = s_lastStore.ContinueWith(_ => WriteCacheFile(dir, path, buffer, header, owner, sharesDir),
                    CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
                s_lastStore = store;
                s_pendingStores[key] = store;
            } catch (Exception ex) {
                data?.Release();
                // キャッシュは速さのためだけ。書けなくても出来上がりは正しい。
                IrocaLog.Detail(LogText.TextureCacheNotWritten, ex);
            }
        }

        private struct CacheHeader {
            public int width, height, format, mipCount, length;
            public bool linear;
        }

        // 背景のスレッド。中身(buffer)は書き終えたら手放す。失敗は内部の記録に残すだけ(IrocaLog はどのスレッドからでもよい)。
        // 書いたら、同じレシピの古い出来上がりなど、もう読まれないものを消す(DeleteSuperseded)。
        private static unsafe void WriteCacheFile(string dir, string path, NativeBuffer buffer, CacheHeader h,
            CacheOwner owner, string sharesDir) {
            try {
                Directory.CreateDirectory(dir);
                AtomicFile.WriteAll(path, fs => {
                    using (var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true)) {
                        bw.Write(CacheFormatVersion);
                        WriteOwner(bw, owner);
                        bw.Write(h.width); bw.Write(h.height); bw.Write(h.format);
                        bw.Write(h.mipCount);
                        bw.Write(h.linear);
                        bw.Write(h.length);
                    }
                    using (var src = new UnmanagedMemoryStream((byte*)buffer.Ptr, h.length)) {
                        CopyExactly(src, fs, h.length);
                    }
                });
                DeleteSuperseded(dir, path, owner, sharesDir);
                TrimCache(dir, sharesDir);
            } catch (Exception ex) {
                IrocaLog.Detail(LogText.TextureCacheNotWritten, ex);
            } finally {
                buffer.Release();
            }
        }

        /// <summary>
        /// 書きかけの一時ファイル(&lt;鍵&gt;.tex.tmp)を消す。書いている途中でエディタが落ちると残り(1 つ 21〜341MB)、合計の上限にも
        /// 数えられないので、誰も消さなかった。書き込みは 1 本ずつ順に行い、ここへ来るのは 1 つを書き終えた直後なので、
        /// このとき残っている一時ファイルはどれも前の残り。internal はテストが呼ぶため。
        /// </summary>
        internal static int DeleteLeftoverTempFiles(string dir) {
            int deleted = 0;
            foreach (var f in new DirectoryInfo(dir).GetFiles("*.tex.tmp")) {
                try {
                    f.Delete();
                    deleted++;
                } catch (Exception) { /* 使用中などは次回 */ }
            }
            return deleted;
        }

        // 合計が上限を超えたら、最後に使った時刻が古いものから消す(背景の書き込みのスレッドで呼ぶ。
        // メインスレッドが同時に読んでいるファイルは消せずに残るか、読む側が読めなかったものとして作り直す)。
        // 無効なものは先に DeleteSuperseded・SweepCache が消すので、ここは有効なものが多すぎるときの歯止め。
        private static void TrimCache(string dir, string sharesDir) {
            DeleteLeftoverTempFiles(dir);
            var files = new List<FileInfo>(new DirectoryInfo(dir).GetFiles("*.tex"));
            long total = 0;
            foreach (var f in files) {
                total += f.Length;
            }
            if (total <= CacheMaxBytes) {
                return;
            }
            files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            foreach (var f in files) {
                if (total <= CacheMaxBytes) {
                    break;
                }
                long length = f.Length;
                if (DeleteEntry(f.FullName, sharesDir)) {
                    total -= length;
                }
            }
        }

        // ───────────── 無効になったキャッシュを消す ─────────────
        // 鍵はハッシュなので、ファイル名からは何の出来上がりか分からない。ヘッダーに持ち主(CacheOwner)を書いておき、
        // もう読まれないもの(鍵が二度と求められないもの)を見分けてすぐ消す。合計の上限(CacheMaxBytes)まで待たない
        // (利用者のディスクを、使わないもので 2GB まで埋めていた)。

        /// <summary>キャッシュの 1 件の持ち主(ヘッダーに書く)。無効になった出来上がりを見分けるのに使う。</summary>
        internal struct CacheOwner {
            /// <summary>作ったいろかのコード(<see cref="CodeIdentity"/>)。</summary>
            public string code;
            /// <summary>レシピのアセットの GUID(アセットでなければ空)。</summary>
            public string recipeGuid;
            /// <summary>元テクスチャの GUID(アセットでなければ空)。</summary>
            public string sourceGuid;
            /// <summary>中身の鍵(レシピの中身と元テクスチャ。取り込み結果を含まない。<see cref="InputsMemo"/>)。</summary>
            public string contentKey;
            /// <summary>作ったときのビルド対象(<see cref="BuildTarget"/>)。取り込み結果の形式はこれで決まる。</summary>
            public int buildTarget;
        }

        // 今の持ち主(メインスレッド)。
        internal static CacheOwner OwnerOf(IrocaRecipe recipe, Texture2D like) {
            var memo = InputsMemo(recipe, like);
            string recipeGuid = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(recipe, out string guid, out long _) ? guid : null;
            return new CacheOwner {
                code = CodeIdentity,
                recipeGuid = recipeGuid ?? "",
                sourceGuid = memo.sourceGuid ?? "",
                contentKey = memo.contentKey ?? "",
                buildTarget = (int)EditorUserBuildSettings.activeBuildTarget,
            };
        }

        // ヘッダーの文字列は長さを先に書く。読むときは長さを確かめてから確保する(壊れたファイルの長さを信じて大きく確保しない)。
        private const int MaxOwnerStringBytes = 1024;

        private static void WriteOwner(BinaryWriter bw, CacheOwner o) {
            WriteShortString(bw, o.code);
            WriteShortString(bw, o.recipeGuid);
            WriteShortString(bw, o.sourceGuid);
            WriteShortString(bw, o.contentKey);
            bw.Write(o.buildTarget);
        }

        /// <summary>テスト用: ヘッダー(形式と持ち主)だけのキャッシュのファイルを書く(消すかどうかの判定はヘッダーしか読まない)。</summary>
        internal static void WriteOwnerOnlyForTest(string path, CacheOwner owner) {
            using (var fs = File.Create(path))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8)) {
                bw.Write(CacheFormatVersion);
                WriteOwner(bw, owner);
            }
        }

        private static void ReadOwner(BinaryReader br, out CacheOwner o) {
            o = new CacheOwner {
                code = ReadShortString(br),
                recipeGuid = ReadShortString(br),
                sourceGuid = ReadShortString(br),
                contentKey = ReadShortString(br),
                buildTarget = br.ReadInt32(),
            };
        }

        private static void WriteShortString(BinaryWriter bw, string s) {
            var bytes = Encoding.UTF8.GetBytes(s ?? "");
            if (bytes.Length > MaxOwnerStringBytes) {
                throw new InvalidDataException("cache owner string too long");
            }
            bw.Write(bytes.Length);
            bw.Write(bytes);
        }

        private static string ReadShortString(BinaryReader br) {
            int len = br.ReadInt32();
            if (len < 0 || len > MaxOwnerStringBytes) {
                throw new InvalidDataException($"cache owner string length {len}");
            }
            var bytes = br.ReadBytes(len);
            if (bytes.Length != len) {
                throw new EndOfStreamException();
            }
            return Encoding.UTF8.GetString(bytes);
        }

        private enum EntryState {
            /// <summary>今のコードで作ったもの(持ち主を読めた)。</summary>
            Current,
            /// <summary>形式が古い・壊れている・別のコードで作った。二度と読まれない。</summary>
            Obsolete,
            /// <summary>開けなかった(使用中など)。今回は触らない。</summary>
            Busy,
        }

        // ヘッダーを読んで持ち主を返す。
        private static EntryState ReadEntryOwner(string path, out CacheOwner owner) {
            owner = default;
            try {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var br = new BinaryReader(fs)) {
                    if (br.ReadInt32() != CacheFormatVersion) {
                        return EntryState.Obsolete;
                    }
                    ReadOwner(br, out owner);
                    return owner.code == CodeIdentity ? EntryState.Current : EntryState.Obsolete;
                }
            } catch (EndOfStreamException) {
                return EntryState.Obsolete;
            } catch (InvalidDataException) {
                return EntryState.Obsolete;
            } catch (IOException) {
                return EntryState.Busy;
            } catch (UnauthorizedAccessException) {
                return EntryState.Busy;
            }
        }

        // 出来上がりと、同じ鍵の影の色の記録(RecipeZoneShares)を消す。出来上がりを消せたら true。
        private static bool DeleteEntry(string texPath, string sharesDir) {
            try {
                File.Delete(texPath);
            } catch (Exception) {
                return false;   // 使用中などは次回
            }
            if (!string.IsNullOrEmpty(sharesDir)) {
                try {
                    File.Delete(Path.Combine(sharesDir, Path.GetFileNameWithoutExtension(texPath) + ".shares"));
                } catch (Exception) { /* 記録は数に上限がある。次回 */ }
            }
            return true;
        }

        /// <summary>
        /// 書いたもの(<paramref name="written"/>)のほかで、もう読まれない出来上がりを消す(背景の書き込みのスレッド)。
        /// <list type="bullet">
        /// <item>形式が古い・壊れている・別のいろかのコード(更新の前・Unity のバージョンを上げる前)で作ったもの。鍵にコードを含むので二度と読まれない。</item>
        /// <item>同じレシピの、中身が違うもの(レシピを編集した・元テクスチャを替えた)。</item>
        /// <item>同じレシピ・同じ中身・同じビルド対象で鍵が違うもの(元テクスチャを描き直した・取り込み設定を変えた)。
        ///   1 つのレシピの出来上がりは、ビルド対象ごとに今の 1 つしか読まれない。</item>
        /// </list>
        /// 同じ中身で別のビルド対象のもの(PC と Android を行き来するとき)は残す。Undo でレシピを前の中身へ戻したときは
        /// 作り直しになる(消さずに残すと、編集するたびに 1 枚ずつ溜まる)。消した数を返す(テスト用)。
        /// </summary>
        internal static int DeleteSuperseded(string dir, string written, CacheOwner owner, string sharesDir) {
            int deleted = 0;
            string keep = Path.GetFullPath(written);
            foreach (var f in new DirectoryInfo(dir).GetFiles("*.tex")) {
                if (string.Equals(f.FullName, keep, StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                var state = ReadEntryOwner(f.FullName, out var other);
                bool obsolete = state == EntryState.Obsolete
                    || (state == EntryState.Current && !string.IsNullOrEmpty(owner.recipeGuid)
                        && other.recipeGuid == owner.recipeGuid
                        && (other.contentKey != owner.contentKey || other.buildTarget == owner.buildTarget));
                if (obsolete && DeleteEntry(f.FullName, sharesDir)) {
                    deleted++;
                }
            }
            return deleted;
        }

        /// <summary>
        /// キャッシュ全体を点検して、もう読まれないものを消す(メインスレッド。読み込み直しの後と、アセットを消した後)。
        /// 形式が古い・壊れている・別のコードで作ったものに加えて、レシピか元テクスチャがプロジェクトから消えたもの。
        /// 影の色の記録(ZoneShareCache)は、対になる出来上がりが無いものを消す(記録は出来上がりと同じ計算で作るので、
        /// 出来上がりが消えたら、次に作るときにまた記録する)。書いている途中の鍵には触らない。消した数を返す(テスト用)。
        /// </summary>
        internal static int SweepCache() {
            string dir = CacheDir, sharesDir = RecipeZoneShares.CacheDir;
            int deleted = 0;
            if (Directory.Exists(dir)) {
                foreach (var f in new DirectoryInfo(dir).GetFiles("*.tex")) {
                    if (s_pendingStores.ContainsKey(Path.GetFileNameWithoutExtension(f.Name))) {
                        continue;
                    }
                    var state = ReadEntryOwner(f.FullName, out var o);
                    bool obsolete = state == EntryState.Obsolete
                        || (state == EntryState.Current && (IsMissingAsset(o.recipeGuid) || IsMissingAsset(o.sourceGuid)));
                    if (obsolete && DeleteEntry(f.FullName, sharesDir)) {
                        deleted++;
                    }
                }
            }
            if (Directory.Exists(sharesDir)) {
                foreach (var f in new DirectoryInfo(sharesDir).GetFiles("*.shares")) {
                    string key = Path.GetFileNameWithoutExtension(f.Name);
                    if (s_pendingStores.ContainsKey(key) || File.Exists(CachePath(key))) {
                        continue;
                    }
                    try {
                        f.Delete();
                        deleted++;
                    } catch (Exception) { /* 使用中などは次回 */ }
                }
            }
            return deleted;
        }

        // GUID のアセットがプロジェクトに無いか(空の GUID は「分からない」なので無いとしない)。
        private static bool IsMissingAsset(string guid) {
            if (string.IsNullOrEmpty(guid)) {
                return false;
            }
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) || AssetDatabase.GetMainAssetTypeAtPath(path) == null;
        }

        private static bool s_sweepScheduled;

        // 次のエディタの tick で 1 回点検する(続けて呼んでも 1 回)。
        private static void ScheduleSweep() {
            if (s_sweepScheduled) {
                return;
            }
            s_sweepScheduled = true;
            EditorApplication.delayCall += () => {
                s_sweepScheduled = false;
                try {
                    SweepCache();
                } catch (Exception ex) {
                    IrocaLog.Detail(LogText.TextureCacheNotCleaned, ex);
                }
            };
        }

        // アセットが消えたら点検する(消えたレシピ・元テクスチャの出来上がりを消す)。どのアセットの削除でも呼ばれるので、
        // ここでは予約するだけ(点検はキャッシュのフォルダが無ければすぐ終わる)。
        private sealed class SweepOnDelete : AssetPostprocessor {
            private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
                string[] movedAssets, string[] movedFromAssetPaths) {
                if (deletedAssets != null && deletedAssets.Length > 0) {
                    ScheduleSweep();
                }
            }
        }
    }
}
