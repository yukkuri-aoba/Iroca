// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    /// <summary>
    /// 文言の中のキー操作の書き方を OS に合わせる。文言は Windows・Linux の書き方(Ctrl+Z)で書き、Mac では Cmd に替える。
    /// </summary>
    internal static class ShortcutText {
        // 文言はバックグラウンドの計算からも読まれるので、メインスレッドの外で呼べない API では調べない。
#if UNITY_EDITOR_OSX
        internal const bool IsMac = true;
#else
        internal const bool IsMac = false;
#endif

        internal static string For(string text, bool mac) {
            if (!mac || string.IsNullOrEmpty(text)) {
                return text;
            }
            // やり直しは Mac の Unity では Cmd+Shift+Z(Cmd+Y ではない)。
            return text.Replace("Ctrl+Y", "Cmd+Shift+Z").Replace("Ctrl+", "Cmd+");
        }
    }
}
