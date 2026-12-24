// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Text;

namespace Iroca {
    /// <summary>
    /// 折り返す日本語の文の、行頭・行末の体裁(禁則)。UI Toolkit の折り返しは日本語の禁則をしないので、狭い欄では「。」や「）」だけが
    /// 次の行の頭に来る。行頭に来てはいけない字は前の 1 字と、行末に来てはいけない字(括弧の始まり)は次の 1 字と、折り返さない
    /// 印(nobr)で囲んで、一緒に送らせる(2022.3 の実機で、囲んだ字がまとめて次の行へ行くことを確かめた)。
    ///
    /// 使うのは、折り返す文を入れる HelpBox・Label だけ。1 行で省略する文・ボタン・ツールチップ・確認画面には使わない
    /// (印を読まない所では、そのまま見えてしまう)。Unity に頼らない純関数で、単体テストは scripts/unit-run。
    /// </summary>
    internal static class JapaneseWrap {
        private const string Open = "<nobr>";
        private const string Close = "</nobr>";

        // 行頭に来てはいけない字(句読点・閉じ括弧・長音・繰り返し・小書きの仮名など)。
        private const string NoLineStart = "。、，．）」』】］｝〉》〕！？：；…‥ー・々ゝゞヽヾ％"
            + "ぁぃぅぇぉっゃゅょゎゕゖァィゥェォッャュョヮヵヶ";
        // 行末に来てはいけない字(括弧の始まり)。
        private const string NoLineEnd = "（「『【［｛〈《〔";

        // 欄は写すたび(0.25 秒ごとなど)に同じ文を渡すので、作った結果を覚えておく。いろかの文は数十種類で収まるが、名前や数の
        // 入る文が増え続けないよう、上限に来たら全部捨てる(次に使うときに作り直すだけ)。UI からしか呼ばないので排他はしない。
        internal const int CacheLimit = 256;
        private static readonly Dictionary<string, string> s_cache = new Dictionary<string, string>();
        internal static int CacheCount => s_cache.Count;

        /// <summary>折り返しの体裁を整えた文を返す。整える所が無ければ、渡した文をそのまま返す。</summary>
        public static string Apply(string text) {
#if UNITY_6000_3_OR_NEWER
            // 6.3 からエディタの文字の描き方が変わり、nobr が効くかを確かめていないので触らない。
            return text;
#else
            if (string.IsNullOrEmpty(text)) {
                return text;
            }
            if (s_cache.TryGetValue(text, out string made)) {
                return made;
            }
            made = Build(text);
            if (s_cache.Count >= CacheLimit) {
                s_cache.Clear();
            }
            s_cache[text] = made;
            return made;
#endif
        }

        private static string Build(string text) {
            // 「<」があるのは、利用者の名前や例外の文が入ったとき。印と混ざると表示が崩れうるので触らない。
            if (text.IndexOf('<') >= 0 || !HasJapanese(text)) {
                return text;
            }
            StringBuilder sb = null;
            int copied = 0;
            int start = 0;
            bool needed = false;
            for (int i = 1; i <= text.Length; i++) {
                if (i < text.Length) {
                    if (KeepTogether(text[i - 1], text[i])) {
                        needed = true;
                        continue;
                    }
                    // 絵文字など 2 つの値で 1 字になる字を、印で割らない。
                    if (char.IsLowSurrogate(text[i])) {
                        continue;
                    }
                }
                // ここで切れてよい。続けて囲む字は 1 つの囲みにまとまっている。
                if (needed) {
                    sb ??= new StringBuilder(text.Length + 64);
                    sb.Append(text, copied, start - copied).Append(Open).Append(text, start, i - start).Append(Close);
                    copied = i;
                }
                start = i;
                needed = false;
            }
            return sb == null ? text : sb.Append(text, copied, text.Length - copied).ToString();
        }

        // 隣り合う 2 字を同じ行に置くか。空白・改行の所では切れてよい(行頭の「・」は箇条書きの印)。
        private static bool KeepTogether(char before, char after) {
            if (char.IsWhiteSpace(before) || char.IsWhiteSpace(after)) {
                return false;
            }
            return NoLineStart.IndexOf(after) >= 0 || NoLineEnd.IndexOf(before) >= 0;
        }

        // 英語の文にも「…」があるので、日本語の字(約物・仮名・漢字・全角の形)があるときだけ整える。
        private static bool HasJapanese(string text) {
            foreach (char c in text) {
                if (c >= '\u3000' && c < '\uD800' || c >= '\uFF00' && c < '\uFFF0') {
                    return true;
                }
            }
            return false;
        }
    }
}
