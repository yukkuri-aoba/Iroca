// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca.EditorTests {
    /// <summary>
    /// 折り返す案内(HelpBox・状態の文)の text と文言を比べるときの、期待する字。画面に出す字には、行頭・行末の体裁を整える印が
    /// 入る(<see cref="JapaneseWrap"/>)ので、文言をそのまま比べない。
    /// </summary>
    internal static class WrappedText {
        public static string Of(string text) => JapaneseWrap.Apply(text);

        /// <summary>画面に出す字から、体裁の印を外した文(文の一部を探すとき)。</summary>
        public static string Plain(string shown) => shown?.Replace("<nobr>", "").Replace("</nobr>", "");
    }
}
