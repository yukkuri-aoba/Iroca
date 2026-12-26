// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// いろかの「レシピ」: 1 枚の元テクスチャに対する色替えの編集内容(ゾーン・処理設定・マスク)。
    /// Assets にアセットとして置き、<see cref="IrocaRecolor"/> から参照する。中身はいろかウィンドウで
    /// 編集し、編集状態そのもの(Editor 側の IrocaSessionState)を JSON で持つ。
    /// アバターや衣装の prefab と一緒に持ち運べるよう、ユーザー個人のフォルダ(UserSettings)ではなく
    /// Assets に置く。
    /// <para>
    /// スクリプトの GUID は .meta を追跡して固定している(アセットが GUID で参照するため)。
    /// </para>
    /// </summary>
    public sealed class IrocaRecipe : ScriptableObject {
        /// <summary>
        /// 読める保存形式のうち、いちばん新しいバージョン。これより新しい形式のレシピは読まず、上書きもしない。読み書きの分岐が
        /// 要るように形式を変えたら上げる。2 = 素材の領域で選ぶゾーン(ColorZone.selectionMethod)を含む形。
        /// </summary>
        public const int CurrentFormatVersion = 2;
        /// <summary>
        /// 素材の領域で選ぶゾーンを含まないレシピに書くバージョン。0.4.x までのいろかでも、同じ塗り方で読める。
        /// </summary>
        internal const int BaseFormatVersion = 1;

        [Tooltip("色替えの元になるテクスチャ。マテリアルがこのテクスチャを参照している所だけが差し替わる。")]
        public Texture2D sourceTexture;

        // 編集状態(IrocaSessionState)の JSON。中身は Editor 側だけが解釈する。
        [SerializeField, HideInInspector] internal string sessionJson = "";
        [SerializeField, HideInInspector] internal int formatVersion = BaseFormatVersion;
        // どのバージョンのいろかの仕上がりで確かめたか(Editor 側の RecipeOutputVersion)。保存形式のバージョン(formatVersion)とは別で、
        // 計算が変わって仕上がりが変わるリリースごとに上がる。この欄の無い古いレシピは 0(0.3.x 以前)。古いいろかは知らない
        // 欄を読み飛ばすので、この欄を足しても古いバージョンで開ける。
        [SerializeField, HideInInspector] internal int outputVersion;
    }
}
