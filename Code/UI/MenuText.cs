// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    /// <summary>
    /// メニューの項目に、利用者の付けた名前を入れるときの書き方(プレビューの右クリックと、マスク編集の「編集対象」)。
    /// </summary>
    internal static class MenuText {
        /// <summary>GenericMenu は "/" をサブメニューの区切りとして読むので、名前の "/" は全角に置き換える。</summary>
        public static string MenuSafe(string s) => string.IsNullOrEmpty(s) ? s : s.Replace('/', '／');

        /// <summary>ゾーンの項目(「番号. 名前」。同じ名前のゾーンがあっても、項目が 1 つに潰れず見分けられる)。</summary>
        public static string ZoneItem(int index, string name) => (index + 1) + ". " + MenuSafe(name);
    }
}
