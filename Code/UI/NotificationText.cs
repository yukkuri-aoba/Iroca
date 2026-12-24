// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Text;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// ウィンドウの通知(<see cref="UnityEditor.EditorWindow.ShowNotification(GUIContent)"/>)の文を、ウィンドウの幅に合わせて折り返す。
    /// Unity の通知は、いちばん長い行がウィンドウの幅に収まるまで文字を縮める(狭いウィンドウでは読めない大きさになる)。
    /// 少し縮むのは前からの見た目なのでそのままにし、読めないほど縮む長い行だけを先に折る。元の改行は残す。
    /// </summary>
    internal static class NotificationText {
        // 通知の文字を縮めてよい下限(読める最小の文字の大きさ。通知はふだん 24px、UI の文字は 12px)。
        // 1 行がこの大きさの全角でウィンドウに収まる長さを超えるときだけ折る。
        internal const float MinReadablePx = 15f;
        // ウィンドウの幅のうち文字に使えない分: 枠の外の余白(左右 30)と枠の内の余白(左右 40)。
        internal const float FramePx = 140f;
        // 半角の文字の数え方のずれ(大文字・数字は 0.6 より広い)を受ける余り。
        internal const float SlackPx = 12f;
        // 半角(ASCII)1 文字の幅(全角を 1 として)。英文の平均は約 0.52、数字は 0.63。
        internal const float HalfWidthUnits = 0.6f;
        // 1 行の上限(全角の文字数)。狭すぎるウィンドウでも 1 行を数文字にしない／広いウィンドウでも長すぎて読みにくい行にしない。
        internal const int MinLineUnits = 8;
        internal const int MaxLineUnits = 60;
        // 句読点で折るとき、行がこれより短くなるなら句読点を待たずに上限の近くで折る(上限に対する割合)。
        const float MinPunctuationFill = 0.5f;

        // 行の先頭に来てはいけない文字。
        const string NoLineStart = "、。，．）」』！？：；…)],.!?:;";
        // 行の終わりに来てはいけない文字。
        const string NoLineEnd = "（「『([";
        // この文字の後で折るのがよい。
        const string BreakAfter = "、。）！？";
        // この文字の前で折るのがよい。
        const string BreakBefore = "（「";

        // 出しておく長さ。短い知らせは Unity の既定と同じ 4 秒。長い知らせは 1 秒に 10 文字(半角は半分)で読める長さにする。プレビューの上に
        // 重なるので、上限を置く。
        internal const double MinReadSeconds = 4.0;
        internal const double MaxReadSeconds = 9.0;
        const float ReadUnitsPerSecond = 10f;
        // 読む長さとして数えるときの、半角 1 文字(英語は同じ内容で文字数が約 2 倍になる)。
        const float ReadHalfWidthUnits = 0.5f;

        /// <summary>通知の文を読むのに要る長さ(秒)。折り返す前の文で数える。</summary>
        internal static double ReadSeconds(string text) {
            float units = 0f;
            foreach (char c in text ?? "") {
                units += c < 0x80 ? ReadHalfWidthUnits : Units(c);
            }
            return System.Math.Min(MaxReadSeconds, System.Math.Max(MinReadSeconds, units / ReadUnitsPerSecond));
        }

        /// <summary>幅 <paramref name="windowWidth"/> のウィンドウで、縮んでも読める大きさ(<see cref="MinReadablePx"/>)で出る 1 行の長さ(全角の文字数)。</summary>
        internal static float LineUnits(float windowWidth) {
            float units = Mathf.Floor((windowWidth - FramePx - SlackPx) / MinReadablePx);
            return Mathf.Clamp(units, MinLineUnits, MaxLineUnits);
        }

        /// <summary>通知の文を、幅 <paramref name="windowWidth"/> のウィンドウで読めないほど縮まないよう折り返す。</summary>
        internal static string Wrap(string text, float windowWidth) {
            if (string.IsNullOrEmpty(text)) {
                return text;
            }
            float max = LineUnits(windowWidth);
            var lines = text.Split('\n');
            var sb = new StringBuilder(text.Length + 16);
            for (int i = 0; i < lines.Length; i++) {
                if (i > 0) {
                    sb.Append('\n');
                }
                WrapLine(lines[i], max, sb);
            }
            return sb.ToString();
        }

        /// <summary>折り返した文の GUIContent(画像とツールチップはそのまま)。</summary>
        internal static GUIContent Wrap(GUIContent content, float windowWidth) {
            if (content == null) {
                return null;
            }
            return new GUIContent(Wrap(content.text, windowWidth), content.image, content.tooltip);
        }

        static float Units(char c) {
            if (c < 0x80) {
                return HalfWidthUnits;
            }
            // 半角カナ
            if (c >= '｡' && c <= 'ﾟ') {
                return 0.5f;
            }
            return 1f;
        }

        // line[k] の前で折ってよいか(行の先頭に句読点・閉じかっこ、行の終わりに開きかっこを置かない)。
        static bool CanBreakAt(string line, int k)
            => NoLineStart.IndexOf(line[k]) < 0 && NoLineEnd.IndexOf(line[k - 1]) < 0;

        static bool IsAsciiWordChar(char c) => c < 0x80 && c != ' ';

        static void WrapLine(string line, float max, StringBuilder sb) {
            int start = 0;
            bool first = true;
            while (start < line.Length) {
                // 収まるだけ取る。
                float used = 0f;
                int end = start;
                while (end < line.Length && used + Units(line[end]) <= max) {
                    used += Units(line[end]);
                    end++;
                }
                if (end == start) {
                    end = start + 1;
                }
                if (!first) {
                    sb.Append('\n');
                }
                first = false;
                if (end >= line.Length) {
                    sb.Append(line, start, line.Length - start);
                    return;
                }
                int brk = FindBreak(line, start, end, max);
                sb.Append(line.Substring(start, brk - start).TrimEnd(' '));
                start = brk;
                while (start < line.Length && line[start] == ' ') {
                    start++;
                }
            }
        }

        // line[start..end) が収まる所。次の行の始まりを返す(start より後、end + 1 以下)。
        static int FindBreak(string line, int start, int end, float max) {
            // 1. 句読点・かっこの切れ目(行が短くなりすぎない所で、いちばん後ろ)。
            float minFill = max * MinPunctuationFill;
            float used = 0f;
            int best = -1;
            for (int k = start + 1; k <= end; k++) {
                used += Units(line[k - 1]);
                if (used < minFill || !CanBreakAt(line, k)) {
                    continue;
                }
                if (BreakAfter.IndexOf(line[k - 1]) >= 0 || BreakBefore.IndexOf(line[k]) >= 0) {
                    best = k;
                }
            }
            if (best > 0) {
                return best;
            }
            // 2. 空白(英語は単語の途中で折らない)。日本語の中の「AI 提案」の空白で短い行にしないよう、短すぎる所は使わない。
            used = 0f;
            int space = -1;
            for (int k = start + 1; k <= end; k++) {
                used += Units(line[k - 1]);
                if (used >= minFill && line[k] == ' ') {
                    space = k;
                }
            }
            if (space > 0) {
                return space;
            }
            // 3. 上限で折る。行の先頭に句読点を置かず、英単語の途中で折らない。
            for (int k = end; k > start; k--) {
                if (!CanBreakAt(line, k)) {
                    continue;
                }
                if (IsAsciiWordChar(line[k - 1]) && IsAsciiWordChar(line[k])) {
                    continue;
                }
                return k;
            }
            // 折れる所が無い(長い英単語など)。上限で折る。
            return end;
        }
    }
}
