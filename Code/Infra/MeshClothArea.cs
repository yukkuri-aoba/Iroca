// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// メッシュの探索結果(<see cref="MeshUvLocator.Result"/>)から布の場所(<see cref="UvIslands"/>)を作る。窓(MeshPartController)と
    /// 自動化が同じ条件・同じ寸法で作るように、ここに 1 つ置く。
    /// </summary>
    internal static class MeshClothArea {
        /// <summary>
        /// 布の場所に使える探索結果か。読めないサブメッシュがある(欠けた島の布が塗られなくなる)・どのサブメッシュもこのテクスチャを
        /// 使っていない(手で指定した物の全部の部分を使う形)なら使わない。
        /// </summary>
        internal static bool Usable(MeshUvLocator.Result found) =>
            found != null && found.found.Count > 0 && found.unreadable == 0 && !found.NoneMatchedTexture;

        /// <summary>マスクの土台の寸法 w×h から、布の場所の寸法を決める(一辺が上限を超えれば、縦横の比を保って縮める)。</summary>
        internal static void SizeFor(ref int w, ref int h) {
            int side = Math.Max(w, h);
            if (side <= ClothAreaCodec.MaxSide) {
                return;
            }
            w = Math.Max(1, (int)((long)w * ClothAreaCodec.MaxSide / side));
            h = Math.Max(1, (int)((long)h * ClothAreaCodec.MaxSide / side));
        }

        /// <summary>
        /// テクスチャを使うメッシュから布の場所を作って、保存の文字列にする(今の状態に無いときに自動化が使う)。
        /// メインスレッドで呼ぶ。使えるメッシュが無ければ空文字列。
        /// </summary>
        internal static string EncodeFromMeshes(Texture2D texture) {
            if (texture == null) {
                return "";
            }
            var found = MeshUvLocator.FindForTexture(texture);
            if (!Usable(found)) {
                return "";
            }
            int fileW = 0, fileH = 0;
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) is TextureImporter ti) {
                ti.GetSourceTextureWidthAndHeight(out fileW, out fileH);
            }
            MaskRegionEdit.CanvasSize(fileW, fileH, texture.width, texture.height, out int w, out int h);
            if (w <= 0 || h <= 0) {
                return "";
            }
            SizeFor(ref w, ref h);
            var mask = UvIslands.Cover(w, h, found.Sources(), CancellationToken.None);
            if (mask == null) {
                return "";
            }
            try {
                return ClothAreaCodec.Encode(mask);
            } finally {
                mask.Release();
            }
        }
    }
}
