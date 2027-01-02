// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    public enum LanguageMode { Auto, Japanese, English }

    // スクリプトの読み込みのときにメインスレッドで初期化する。文言はバックグラウンドの計算（自動調整が上書きした
    // 設定の名前など）からも読まれ、最初に読んだのがバックグラウンドのスレッドだと EditorPrefs が例外を投げて
    // 型の初期化に失敗し、ドメインのリロードまでいろかの文言がすべて使えなくなる（ウィンドウを開かずに AI から
    // 自動調整つきの色替えを頼んだときに起きる）。
    [UnityEditor.InitializeOnLoad]
    public static class Localization {
        private const string PrefsKey = IrocaPrefs.Language;
        public static LanguageMode CurrentLanguage;

        static Localization() {
            try {
                CurrentLanguage = (LanguageMode)UnityEditor.EditorPrefs.GetInt(PrefsKey, (int)LanguageMode.Auto);
            } catch (UnityEngine.UnityException) {
                // それでもメインスレッドの外で先に初期化されたときは、言語の設定を読めないので自動で始める。
                CurrentLanguage = LanguageMode.Auto;
            }
        }

        public static void SaveLanguagePreference()
            => UnityEditor.EditorPrefs.SetInt(PrefsKey, (int)CurrentLanguage);

        // キー操作を書いた文言は、どれもこれを通す(Mac では Cmd の書き方になる。ShortcutText)。
        private static string Keys(string text) => ShortcutText.For(text, ShortcutText.IsMac);

        private const string EnglishNoticeKey = IrocaPrefs.EnglishTranslationNoticeShown;
        // 閉じたかを覚えておく(描画のたびに EditorPrefs を読まない)。
        private static bool? s_englishNoticeClosed;

        /// <summary>
        /// 英語表示のとき（Auto 判定・手動選択どちらでも）、UI の英訳が AI 補助による機械翻訳であることを
        /// いろかのウィンドウ上部の帯で知らせるか。「閉じる」を押すまで出し、押したらこの PC ではもう出さない。
        /// 以前はエディタ全体を止めるダイアログで、MCP からウィンドウを開いた直後にも出て、OK を押すまで
        /// AI エージェントの次の操作が進まなかった。
        /// </summary>
        public static bool ShowEnglishTranslationNotice =>
            !IsJapanese && !(s_englishNoticeClosed ??= UnityEditor.EditorPrefs.GetBool(EnglishNoticeKey, false));

        public static void CloseEnglishTranslationNotice() {
            s_englishNoticeClosed = true;
            UnityEditor.EditorPrefs.SetBool(EnglishNoticeKey, true);
        }

        // 英語表示のときだけ出すので本文は英語。日本語の 1 行は以前のダイアログと同じく残す。
        public static string EnglishTranslationNotice =>
            "The English text in this tool is machine-translated with AI assistance. "
            + "It may contain unnatural or inaccurate wording. The Japanese text is authoritative.\n"
            + "この英語表示は AI による機械翻訳です。";
        public static string EnglishTranslationNoticeClose => IsJapanese ? "閉じる" : "Close";
        public static string EnglishTranslationNoticeCloseTooltip => IsJapanese
            ? "このお知らせを閉じます。次からは表示しません"
            : "Close this notice. It will not be shown again.";

        public static bool IsJapanese {
            get {
                switch (CurrentLanguage) {
                    case LanguageMode.Japanese: return true;
                    case LanguageMode.English: return false;
                    default: // Auto
                        return AutoIsJapanese;
                }
            }
        }

        // 自動のときの判定(OS の表示言語が日本語か)。文言を読むたびに CultureInfo を見ないよう、最初に読んだ結果を
        // 覚える(表示言語はエディタを起動し直さないと変わらない。言語の設定 CurrentLanguage を変えたときは、
        // Auto 以外ならここを通らないので、覚えた結果を捨てる必要もない)。どのスレッドから読んでもよい
        // (同時に初めて読んでも、同じ値を書くだけ)。-1 = まだ読んでいない、0 = 日本語でない、1 = 日本語。
        private static int s_autoJapanese = -1;

        private static bool AutoIsJapanese {
            get {
                int v = s_autoJapanese;
                if (v < 0) {
                    v = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? 1 : 0;
                    s_autoJapanese = v;
                }
                return v == 1;
            }
        }

        public static string WindowTitle => "いろか";

        // かっこは半角: 中身が英字の語なので、表記ルール(文中のかっこは全角)の例外にした(2026-11-12 ユーザー決定)。
        // 言語の切り替えボタンは両方の言語の文言で幅を決めるので(IrocaWindow.Toolbar が両方の言語で 3 つ並べた幅を測る)、
        // 片方の言語でしか表示しない文言もここから読めるようにしておく。
        public static string LangAutoJapanese => "自動 (Auto)";
        public static string LangAutoEnglish => "Auto";
        public static string LangAuto => IsJapanese ? LangAutoJapanese : LangAutoEnglish;
        public static string LangJapanese => "日本語";
        public static string LangEnglish => "English";
        public static string Credit => IsJapanese ? "クレジット" : "Credits";
        public static string Manual => IsJapanese ? "マニュアル" : "Manual";

        public static string CreditTitle => IsJapanese ? "クレジット" : "Credits";
        public static string CreditOpenList => IsJapanese ? "一覧を開く" : "Open Full List";
        public static string CreditClose => IsJapanese ? "閉じる" : "Close";
        // 開発に使わせていただいたモデル・テクスチャを含む全クレジットの公開ページ(リポジトリの CREDITS.md)。
        public const string CreditsUrl = "https://github.com/yukkuri-aoba/Iroca/blob/main/CREDITS.md";
        public static string CreditBody => IsJapanese
            ? "いろか\n\n制作: yukkuri__aoba\nAI 補助: Claude（Anthropic）\n\nAI マスク提案: MobileSAM（Apache License 2.0）を ONNX に変換して使用\n\n開発に使わせていただいたモデル・テクスチャの一覧は「一覧を開く」から\n\nCopyright (c) 2026 yukkuri__aoba\nPolyForm Shield License 1.0.0\nhttps://polyformproject.org/licenses/shield/1.0.0"
            : "Iroca\n\nDeveloper: yukkuri__aoba\nAI Assistance: Claude (Anthropic)\n\nAI Mask Suggestion: MobileSAM (Apache License 2.0), converted to ONNX\n\nModels and textures used in development: see \"Open Full List\"\n\nCopyright (c) 2026 yukkuri__aoba\nPolyForm Shield License 1.0.0\nhttps://polyformproject.org/licenses/shield/1.0.0";

        // 手順の見出し（下の WorkflowHint と同じ番号）。
        public static string StepTexture => IsJapanese ? "① 元テクスチャ" : "1. Source Texture";
        public static string StepZones => IsJapanese ? "② カラーゾーン" : "2. Color Zones";
        public static string StepPreview => IsJapanese ? "③ プレビュー" : "3. Preview";
        // ④ は NDMF があれば非破壊の登録、無ければテクスチャへの書き出し(書き出し欄の主ボタンと揃える)。
#if IROCA_NDMF_PRESENT
        public static string StepExport => IsJapanese ? "④ アバターに反映" : "4. Apply to Avatar";
        public static string WorkflowHint => IsJapanese
            ? "① 元テクスチャを選ぶ（このウィンドウへドラッグ＆ドロップ、または Scene でモデルをクリックしても開けます）→ ② 変えたい色をスポイトで選び、変更先の色を決める → ③ プレビューで確認 → ④ アバターに登録"
            : "1. Pick a source texture (or drop it onto this window, or click the model in the Scene view)  2. Pick the color to change with the eyedropper and choose the Target Color  3. Check the Preview  4. Register to Avatar (Non-Destructive)";
#else
        public static string StepExport => IsJapanese ? "④ 書き出し" : "4. Export";
        public static string WorkflowHint => IsJapanese
            ? "① 元テクスチャを選ぶ（このウィンドウへドラッグ＆ドロップ、または Scene でモデルをクリックしても開けます）→ ② 変えたい色をスポイトで選び、変更先の色を決める → ③ プレビューで確認 → ④ 適用して保存"
            : "1. Pick a source texture (or drop it onto this window, or click the model in the Scene view)  2. Pick the color to change with the eyedropper and choose the Target Color  3. Check the Preview  4. Apply & Save";
#endif

        public static string SourceTexture => IsJapanese ? "元テクスチャ" : "Source Texture";
        public static string Texture => IsJapanese ? "テクスチャ" : "Texture";
        public static string TextureTooltip => IsJapanese
            ? "色を変えたいテクスチャをここにドラッグ＆ドロップするか、右の◎から選びます。ウィンドウのどこへ落としても受け付けます（アバターの FBX・Prefab を落とすとメッシュとして使います）。\nゾーンとマスクはテクスチャごとに保存され、切り替えると読み戻されます。"
            : "Drag & drop the texture you want to recolor here, or pick it with the ◎ button. Dropping anywhere on this window works (an avatar FBX or prefab is used as the mesh).\nZones and masks are saved per texture and restored when you switch back.";
        public static string CloseTextureTooltip => IsJapanese
            ? "このテクスチャを閉じます。ゾーンとマスクは保存され、また開くと戻ります。\n閉じた後に Scene でモデルをクリックすると、クリックした部分のテクスチャが開きます。"
            : "Close this texture. Zones and masks are saved and come back when you open it again.\nAfter closing, click the model in the Scene view to open the texture of the clicked part.";
        public static string ReadWriteError => IsJapanese
            ? "Read/Write Enabled がオフです。\nインポート設定で有効にしてください。"
            : "Read/Write Enabled is off.\nPlease enable it in the import settings.";
        public static string EnableReadWrite => IsJapanese
            ? "Read/Write を有効にする"
            : "Enable Read/Write";
        // 元ファイルをほかのアプリがつかんでいるなどで開けないとき(ウィンドウの上の案内)。開けるようになると自動で読み直す。
        // 1 つ目は取り込み済みテクスチャ(Read/Write が有効)の画素で代えているとき、2 つ目は画素を取れていないとき。
        public static string SourceFileLockedUsingImported => IsJapanese
            ? "元ファイルを開けないため、取り込み済みテクスチャ（縮小・圧縮されたもの）の画素で表示しています。ほかのアプリがファイルを使っているか、同期サービスのオンライン専用ファイルかもしれません。開けるようになると、自動で読み直します。"
            : "The source file cannot be opened, so Iroca is showing the pixels of the imported texture (downscaled and compressed). Another app may be using the file, or it may be an online-only file of a sync service. Iroca reloads it automatically once it can be opened.";
        public static string SourceFileLockedNoPixels => IsJapanese
            ? "元ファイルを開けません。ほかのアプリがファイルを使っているか、同期サービスのオンライン専用ファイルかもしれません。開けるようになると、自動で読み直します。"
            : "The source file cannot be opened. Another app may be using the file, or it may be an online-only file of a sync service. Iroca reloads it automatically once it can be opened.";
        public static string SourceFileReload => IsJapanese ? "再読み込み" : "Reload";
        public static string SourceFileReloadTooltip => IsJapanese
            ? "元ファイルをいま読み直します（開けるようになったかは、数秒ごとに自動でも確かめています）。"
            : "Reload the source file now (Iroca also checks every few seconds whether it can be opened).";
        public static string SourceFileStillLocked => IsJapanese
            ? "元ファイルをまだ開けません"
            : "The source file still cannot be opened";
        public static string EnableReadWriteConfirm => IsJapanese
            ? "このテクスチャのインポート設定で Read/Write を有効にします。\n・このテクスチャを使うすべての場所に効きます。\n・実行時のメモリが増えます（いろかで色替えしたテクスチャも、読み書きできるままアップロードされます）。\n・不要になったら Inspector で Read/Write を外せます（外すと、いろかでは読めなくなります）。\nこの変更は Undo できません。続けますか？"
            : "This turns on Read/Write in the texture's import settings.\n- It applies everywhere this texture is used.\n- It uses more memory at runtime (textures recolored by Iroca are also uploaded with Read/Write on).\n- When you no longer need it, you can turn Read/Write off in the Inspector (Iroca then cannot read the texture).\nThis cannot be undone. Continue?";
        // 辺が 8192 を超え、取り込みでも小さくならないので元の解像度で処理するとき。{0}×{1} = 元画像、
        // {2} = 使うメモリの目安(GB)、{3} = この PC の搭載量(GB)。
        public static string LargeSourceNoticeFormat => IsJapanese
            ? "大きい画像です（{0}×{1}）。インポート設定の Max Size がこの大きさ以上なので元の解像度で処理し、メモリを {2:0} GB ほど使います（この PC は {3:0} GB）。足りないと Unity が重くなったり落ちたりします。そのときはほかのアプリを閉じるか、Max Size を下げてください（8192 を超える画像は、編集をその大きさで行い、書き出し（「適用して保存」）だけ元の解像度で行います）。"
            : "Large image ({0}×{1}). The import Max Size is at least this size, so Iroca works at the original resolution and uses about {2:0} GB of memory (this PC has {3:0} GB). If memory runs short, Unity may slow down or crash. Close other apps or lower the Max Size (for images over 8192, editing then happens at that size, and only exporting (\"Apply & Save\") uses the original resolution).";
        // 辺が 8192 を超えるので編集は取り込み後の寸法で、書き出しだけ元画像の解像度のとき。{0}×{1} = 元画像、
        // {2}×{3} = 編集の寸法、{4} = 書き出しで使うメモリの目安(GB)、{5} = この PC の搭載量(GB)。
        public static string LargeSourceExportNoticeFormat => IsJapanese
            ? "大きい画像です（{0}×{1}）。辺が 8192 を超えるので、編集・プレビュー・「アバターに登録」はインポート設定の大きさ（{2}×{3}）で処理します。書き出し（「適用して保存」）は元の解像度で処理するため、書き出した画像とは色がわずかに違うことがあります。また書き出すときにメモリを {4:0} GB ほど使います（この PC は {5:0} GB）。足りないと Unity が重くなったり落ちたりするので、書き出す前にほかのアプリを閉じてください。"
            : "Large image ({0}×{1}). Because a side exceeds 8192, editing, the preview, and \"Register to Avatar (Non-Destructive)\" are processed at the import size ({2}×{3}). Exporting (\"Apply & Save\") is processed at the original resolution, so the exported image may differ slightly in color. Exporting also uses about {4:0} GB of memory (this PC has {5:0} GB). If memory runs short, Unity may slow down or crash, so close other apps before exporting.";
        // PNG に gAMA があり、sRGB チャンクが無く、取り込みの「Ignore PNG file gamma」が切れているとき。{0} = gAMA の値(10 万分の 1 単位)。
        public static string PngGammaNoticeFormat => IsJapanese
            ? "この PNG には gAMA（{0}）があり、sRGB の印がありません。Unity の取り込みはこのガンマで色を補正しますが、いろかはファイルの色のまま色替えするため、アバターで見える色と少し違うことがあります。そろえるときは、インポート設定の「Ignore PNG file gamma」を入れるか、PNG を sRGB で保存し直してください。"
            : "This PNG has a gAMA chunk ({0}) and no sRGB chunk. Unity's import corrects the colors with this gamma, but Iroca recolors the colors as stored in the file, so the colors on the avatar may differ slightly. To match them, turn on \"Ignore PNG file gamma\" in the import settings, or save the PNG again as sRGB.";
        public static string PngGammaDismissTooltip => IsJapanese
            ? "このテクスチャではこの案内を表示しません。次に Unity を開いたときにまた出ます。"
            : "Hide this notice for this texture. It comes back the next time you open Unity.";
        public static string LargeSourceDismiss => IsJapanese ? "閉じる" : "Dismiss";
        public static string LargeSourceDismissTooltip => IsJapanese
            ? "このテクスチャではこの案内を表示しません。次に Unity を開いたときにまた出ます。"
            : "Hide this notice for this texture. It comes back the next time you open Unity.";

        // 閉じられるお知らせが 2 つ以上あり、縦が足りないときに 1 行へまとめた行。{0} = 件数、{1} = 短い名前の並び、{2} = ▸ か ▾。
        public static string TopNoticesRowFormat => IsJapanese ? "お知らせ {0} 件（{1}）{2}" : "{0} Notices ({1}) {2}";
        public static string TopNoticesNameSeparator => IsJapanese ? "・" : ", ";
        public static string TopNoticesRowTooltip => IsJapanese
            ? "閉じられるお知らせを全部出すか、この 1 行にまとめるかを切り替えます。まとめるのは、全部出すとプレビューが小さくなるときだけです。"
            : "Show all dismissible notices, or fold them into this one line. They are folded only when showing them all would make the preview smaller.";
        // まとめた行に並べる短い名前。
        public static string TopNoticeNameAiSetup => IsJapanese ? "AI の導入" : "AI Setup";
        public static string TopNoticeNameUpdate => IsJapanese ? "更新" : "Update";
        public static string TopNoticeNamePngGamma => IsJapanese ? "PNG のガンマ" : "PNG Gamma";
        public static string TopNoticeNameLargeSource => IsJapanese ? "大きい画像" : "Large Image";
        public static string TopNoticeNameTranslation => IsJapanese ? "英語の翻訳" : "Translation";

        // 名前未設定ゾーンの表示名（マスク対象プルダウン・ドラッグゴースト等で使用）。
        public static string UnnamedZone => IsJapanese ? "ゾーン" : "Zone";
        // 色を足すのに使うのは「スポイトで…」のボタン（StartWithEyedropper / AddColorWithEyedropper）。
        // こちらは色を決めていない空のゾーンを作る補助のボタンなので、その旨が分かる名前にしている。
        public static string AddZone => IsJapanese ? "空のゾーン" : "Empty Zone";
        public static string SampleColor => IsJapanese ? "元の色" : "Sample Color";

        // 色の欄(ColorSwatch)の、まだ色を決めていないときの文字。
        public static string ColorNotSet => IsJapanese ? "未設定" : "Not Set";

        // 色の欄の右に並べるための短い字（詳細説明は EyedropperTooltip が保持。構えている間はボタンをオンの色にし、使い方はプレビューの
        // 上の行に出す）。
        public static string Eyedropper => IsJapanese ? "スポイト" : "Eyedropper";
        // スポイトのカーソルの横の見本(クリックしたら取れる色)に添える文字。見本は元のテクスチャの画素の色で、プレビューは色替えの
        // 結果や「アバターの色」で描くので、カーソルの下と違って見えることがある。
        public static string EyedropperSwatchLabel => IsJapanese ? "テクスチャの色" : "Texture Color";
        public static string EyedropperSwatchTooltip => IsJapanese
            ? "スポイトが取るのは、元のテクスチャの画素の色です。\nプレビューは色替えの結果や「アバターの色」（マテリアルの色の設定を掛けた見た目）で描くので、カーソルの下の色と違って見えることがあります。"
            : "The eyedropper picks the color of the original texture pixel.\nThe preview shows the recolor result or the colors \"On Avatar\" (with the material's color settings applied), so it can look different from the color under the cursor.";
        public static string EyedropperTooltip => IsJapanese
            ? "押すとスポイトモードになり、プレビュー上をクリックするとそのピクセルの色を\nこのゾーンの「元の色」に取り込みます。\n実テクスチャの画素から直接取得するため、カラーピッカーのスポイトより正確です。\n調整の値を手で変えていなければ、取り直した色で自動調整もし直します（Preferences の「いろか」でオフにできます）。\nもう一度押すと解除します。"
            : "Enters eyedropper mode; click the preview to load that pixel's color into this zone's Sample Color.\nIt reads the actual texture pixel directly, so it is more accurate than the color picker's eyedropper.\nUnless you have changed the zone's settings by hand, it also auto-tunes again with the new color (can be turned off under Preferences > Iroca).\nClick again to cancel.";
        public static string Tolerance => IsJapanese ? "許容範囲" : "Tolerance";
        public static string TargetColor => IsJapanese ? "変更先" : "Target Color";
        public static string PatternPreserve => IsJapanese ? "模様保持" : "Pattern Preserve";
        public static string PatternPreserveTooltip => IsJapanese
            ? "0 = 変更先の明度に完全に合わせる（ベタ塗り風）\n1 = 元の明度を完全保持（模様が残りやすい）"
            : "0 = Match target brightness entirely (flat recolor)\n1 = Keep original brightness (preserves patterns)";
        public static string OutputSaturation => IsJapanese ? "出力彩度" : "Output Saturation";
        public static string OutputSaturationTooltip => IsJapanese
            ? "色替え後の鮮やかさ。1.0 = 変更先の色の鮮やかさのまま。\n真っ赤のように鮮やかさが最大の色は陰影がつぶれてベタ塗りに見えやすいので、少し下げる（0.7〜0.9）と立体感が戻ります。\n既定: 1.0"
            : "Saturation after recoloring. 1.0 = use the target color's full vividness.\nFully saturated colors (e.g. pure red) tend to flatten brightness gradients (a solid-fill look).\nLowering it (0.7-0.9) keeps the hue but restores the brightness gradient / shading.\nDefault: 1.0";
        public static string EdgeSoftness => IsJapanese ? "エッジ柔らかさ" : "Edge Softness";
        public static string EdgeSoftnessTooltip => IsJapanese
            ? "0 = くっきりした縁\n1 = 柔らかい縁（アンチエイリアスの境界をなめらかに）"
            : "0 = Hard edge\n1 = Soft edge (smooth anti-aliased boundaries)";
        public static string SaturationStrictness => IsJapanese ? "彩度制限（影の厳しさ）" : "Saturation Strictness";
        public static string SaturationStrictnessTooltip => IsJapanese
            ? "選んだ色の薄い影や AO（暗い陰り）を、どこまで同じ色として拾うかの厳しさです。\n上げる → はみ出しが減るが、境界に色の点が残りやすい\n下げる → 点は減るが、周りへはみ出しやすい\n「彩度ガード」は白・黒・灰色そのものを外す設定です。\n既定: 0.50"
            : "How strictly faint shadows / AO of the picked color count as part of the selection.\nHigher → less bleed, but color dots may remain at edges\nLower → fewer dots, but more bleed into surroundings\n'Saturation Guard' is the one that excludes white/black/gray pixels.\nDefault: 0.50";

        public static string SaturationGuard => IsJapanese ? "彩度ガード（無彩色よけ）" : "Saturation Guard";
        public static string SaturationGuardTooltip => IsJapanese
            ? "鮮やかな色を選んだとき、白・黒・灰色のような色味のない部分が混ざるのを防ぎます。\n0 = オフ、1 = 強く外す\n選んだ色が灰色寄りなら自動でオフになります。\n許容範囲を大きく上げたときに、関係ない白や黒の巻き込みを抑えるのに使います。\n既定: 0"
            : "Keeps colorless areas (white/black/gray) out of the result when you pick a vivid color.\n0 = off, 1 = strict\nTurns itself off when the picked color is grayish.\nUse it after raising Tolerance a lot, to keep unrelated white or black out.\nDefault: 0";

        public static string Processing => IsJapanese ? "加工設定" : "Processing";
        public static string ProcessingTooltip => IsJapanese
            ? "全部のゾーンに共通の、塗りの縁と隙間の処理です。ふつうは変えなくて構いません。"
            : "Edge and gap handling shared by all zones. You usually do not need to change these.";
        public static string EdgeFeather => IsJapanese ? "エッジぼかし" : "Edge Feather";
        public static string EdgeFeatherTooltip => IsJapanese
            ? "選択範囲の縁をぼかして、なめらかにつなぎます。\n0 = オフ"
            : "Blurs the edge of the selection for a smoother transition.\n0 = off";

        public static string AntiAliasCleanup => IsJapanese ? "縁のドット回収" : "AA Edge Cleanup";
        public static string AntiAliasCleanupTooltip => IsJapanese
            ? "アンチエイリアス境界の残りドットを除去するパス数。\n0 = オフ、3 = 既定（推奨）、5 = 最大\n値を大きくすると境界の回収範囲が広がります。\n初期設定（境界クリーンアップ ON・エッジぼかし 0）では、色のあるパーツには効きません。縁は境界クリーンアップが塗ります。"
            : "Number of passes to recover anti-alias boundary pixels.\n0 = off, 3 = default (recommended), 5 = max\nHigher values recover more edge pixels.\nWith the defaults (Edge Decontamination ON, Edge Feather 0) this has no effect on colored parts; Edge Decontamination paints their edges.";

        public static string UseDecontamination => IsJapanese ? "境界クリーンアップ" : "Edge Decontamination";
        public static string UseDecontaminationTooltip => IsJapanese
            ? "境界の混ざった色（アンチエイリアス・にじみ）を、パーツの色が混ざっている割合だけ色替えします。\n縁に元の色が残る、パーツの周りに輪が出る、境界が薄汚れた中間色になる、を防ぎます。\n推奨: ON"
            : "Recolors the mixed colors at the boundary (anti-aliasing, bleeding) only by the share of the part's color in them.\nPrevents leftover original color along edges, rings around parts, and a muddy halo.\nRecommended: ON";

        public static string DecontaminationRadius => IsJapanese ? "境界クリーンアップの半径" : "Decontamination Radius";
        public static string DecontaminationRadiusTooltip => IsJapanese
            ? "境界の画素について、パーツの色と背景の色を探す近傍の半径。\n小さい = シャープな境界に対応、大きい = ノイズの多い背景に対応\n既定: 4"
            : "Radius searched around a boundary pixel for the part's color and the background color.\nSmaller = sharper boundaries, larger = noisier backgrounds\nDefault: 4";
        // 境界クリーンアップがオフで半径が効かないとき(押せない理由と、使えるようにする方法)。
        public static string DecontaminationRadiusDisabledTooltip => IsJapanese
            ? "境界クリーンアップがオフなので効きません。\n上の「境界クリーンアップ」をオンにすると調整できます。"
            : "Has no effect because Edge Decontamination is off.\nTurn on Edge Decontamination above to adjust it.";

        // ゾーンカード内の詳細パラメータ折りたたみ見出し（既定で畳む）。
        public static string ZoneDetailFoldout => IsJapanese ? "詳細設定" : "Details";
        public static string ZoneDetailFoldoutTooltip => IsJapanese
            ? "連続領域モード・彩度制限・ハイライト・暗部などの詳細パラメータを開閉します。通常は自動調整に任せて閉じたままで構いません。"
            : "Show/hide advanced parameters (connected regions, saturation limits, highlights, shadows). Usually you can leave this closed and rely on auto-tune.";

        // 新しい選び方のゾーンは、彩度制限・ハイライトの欄が出ないので、挙げる中身を変える。
        public static string ZoneDetailFoldoutMaterialTooltip => IsJapanese
            ? "連続領域モード・暗部・色の写り方などの詳細パラメータを開閉します。通常は自動調整に任せて閉じたままで構いません。"
            : "Show/hide advanced parameters (connected regions, shadows, color mapping). Usually you can leave this closed and rely on auto-tune.";

        public static string ResetZoneTuning => IsJapanese ? "詳細を既定値に戻す" : "Reset Details to Default";
        public static string ResetZoneTuningTooltip => IsJapanese
            ? "このゾーンの詳細パラメータ（エッジ・彩度・暗部・ハイライトなど）と、模様保持・出力彩度を既定値に戻します。\nサンプル/変更先の色・許容範囲・名前・連続領域モード・シードは変わりません。試行錯誤で値を崩したときの復旧用です。"
            : "Resets this zone's detailed parameters (edge, saturation, shadow/highlight, etc.) and Pattern Preserve / Output Saturation to defaults.\nSample/target color, tolerance, name, Connected Region, and the seed are kept. Handy to recover after over-tweaking.";
        public static string ResetZoneTuningMaterialTooltip => IsJapanese
            ? "このゾーンの詳細パラメータ（暗部・色の写り方など）と、模様保持・出力彩度を既定値に戻します。\nサンプル/変更先の色・許容範囲・名前・連続領域モード・シードは変わりません。試行錯誤で値を崩したときの復旧用です。"
            : "Resets this zone's detailed parameters (shadows, color mapping, etc.) and Pattern Preserve / Output Saturation to defaults.\nSample/target color, tolerance, name, Connected Region, and the seed are kept. Handy to recover after over-tweaking.";

        public static string HoleFillPasses => IsJapanese ? "穴埋めパス数" : "Hole Fill Passes";
        public static string HoleFillPassesTooltip => IsJapanese
            ? "アンチエイリアス端の孤立ドットを除去するパス数。\n多いほど大きなギャップを埋めますが、過剰に埋める可能性があります。\n既定: 5\n初期設定（境界クリーンアップ ON・エッジぼかし 0）では、色のあるパーツには効きません。縁は境界クリーンアップが塗ります。"
            : "Passes to fill isolated dots at anti-aliased edges.\nMore passes fill larger gaps but may over-fill.\nDefault: 5\nWith the defaults (Edge Decontamination ON, Edge Feather 0) this has no effect on colored parts; Edge Decontamination paints their edges.";

        public static string HoleFillMinNeighbors => IsJapanese ? "穴埋め最小隣接数" : "Hole Fill Min Neighbors";
        public static string HoleFillMinNeighborsTooltip => IsJapanese
            ? "穴を埋めるために必要なマッチした隣接ピクセルの最小数。\n低い値 = より積極的に穴を埋める\n高い値 = より保守的\n既定: 4\n初期設定（境界クリーンアップ ON・エッジぼかし 0）では、色のあるパーツには効きません。縁は境界クリーンアップが塗ります。"
            : "Minimum matched neighbors required to fill a hole.\nLower = more aggressive filling\nHigher = more conservative\nDefault: 4\nWith the defaults (Edge Decontamination ON, Edge Feather 0) this has no effect on colored parts; Edge Decontamination paints their edges.";

        public static string RelaxedSatMin => IsJapanese ? "境界復元 彩度最小" : "Boundary Sat Min";
        public static string RelaxedSatMinTooltip => IsJapanese
            ? "境界復元時の彩度最小閾値。\n低い値 = より多くの境界ピクセルを回収\n高い値 = より厳格な回収\n既定: 0.02\n初期設定（境界クリーンアップ ON・エッジぼかし 0）では、色のあるパーツには効きません。縁は境界クリーンアップが塗ります。"
            : "Minimum saturation threshold for boundary recovery.\nLower = recover more boundary pixels\nHigher = stricter recovery\nDefault: 0.02\nWith the defaults (Edge Decontamination ON, Edge Feather 0) this has no effect on colored parts; Edge Decontamination paints their edges.";

        public static string ValueWeight => IsJapanese ? "明度重み" : "Value Weight";
        public static string ValueWeightTooltip => IsJapanese
            ? "距離式における明度（V）の重み。\n高い値 = 明度差に敏感（異なる素材を分離しやすい）\n低い値 = 明度差を許容（同じ素材の影/ハイライト変動を吸収）\n既定: 1.0"
            : "Weight of value (brightness) in the distance formula.\nHigher = sensitive to brightness differences (separates different materials)\nLower = tolerates brightness variation (absorbs shadow/highlight of same material)\nDefault: 1.0";

        public static string SatDistWeight => IsJapanese ? "彩度距離重み" : "Sat Distance Weight";
        public static string SatDistWeightTooltip => IsJapanese
            ? "距離式における彩度距離の重み。\n高い値 = 彩度差に敏感\n低い値 = 彩度差を許容\n既定: 0.15"
            : "Weight of saturation distance in the distance formula.\nHigher = sensitive to saturation differences\nLower = tolerates saturation differences\nDefault: 0.15";

        public static string SatRampScale => IsJapanese ? "彩度ランプスケール" : "Sat Ramp Scale";
        public static string SatRampScaleTooltip => IsJapanese
            ? "動的彩度ランプのスケール係数。\nsatRamp = Max(0.08, サンプル彩度 × この値)\n大きい値 = 彩度閾値付近で段階的なフェードイン\n小さい値 = より急激な閾値\n既定: 0.10"
            : "Scale factor for the dynamic saturation ramp.\nsatRamp = Max(0.08, sampleSat × this)\nLarger = more gradual fade near threshold\nSmaller = sharper threshold\nDefault: 0.10";

        public static string ShadowDesaturation => IsJapanese ? "暗部の彩度低下" : "Shadow Desaturation";
        public static string ShadowDesaturationTooltip => IsJapanese
            ? "この明るさより暗い画素は、色替え後の鮮やかさを少し落とします（暗い所が不自然に鮮やかになるのを防ぐため）。下げると暗い所も鮮やかに染まります。0 = オフ\n既定: 0.35"
            : "Pixels darker than this get slightly less saturation after recoloring, so dark areas don't look unnaturally vivid. Lower it to keep dark areas vivid. 0 = off\nDefault: 0.35";

        public static string ShadowForgivenessSatMin => IsJapanese ? "暗部に含める最低彩度" : "Shadow Min Saturation";
        public static string ShadowForgivenessSatMinTooltip => IsJapanese
            ? "グレーや黒のピクセルを同系色の影として巻き込むのを防ぐための最低彩度です。\n既定: 0.05"
            : "Minimum saturation required to include a dark pixel as part of the shadow. Prevents pure grays from being colorized.\nDefault: 0.05";

        public static string ShadowValueFloor => IsJapanese ? "暗部の明度下限" : "Shadow Value Floor";
        public static string ShadowValueFloorTooltip => IsJapanese
            ? "この明度以上のピクセルが半分に満たない離れた領域は、同系色でも同じ素材の陰影とみなさず選択から外します。\n同じ色相で暗いだけの別パーツ（上衣に対する暗いジャケット、肌に対する口の中など）の巻き込みを防ぎます。本体に地続きの影は残ります。\n自動調整（AI 提案あり）がクリックした部分に実在する暗さから導きます。連続領域モードでのみ効きます。0 = 無効\n既定: 0"
            : "Detached regions where fewer than half of the pixels are at or above this value are not treated as shading of the same material, even when the hue matches.\nStops darker parts of the same hue (a dark jacket next to a top, the inside of a mouth next to skin) from being included; shading connected to the body is kept.\nAuto-tune with an AI proposal derives it from the darkness actually present in the clicked part. Only in connected-region mode. 0 = off\nDefault: 0";

        public static string PartSatCeiling => IsJapanese ? "別パーツの彩度上限" : "Part Saturation Ceiling";
        public static string PartSatCeilingTooltip => IsJapanese
            ? "彩度がこの値以下のピクセルが半分に満たない離れた領域は、同系色でも別のパーツとみなして選択から外します。\n色の近い、より鮮やかな別パーツ（濃いグレーのパンツに対する焦げ茶のブーツなど）の巻き込みを防ぎます。本体に地続きの鮮やかな陰影や装飾は残ります。\n自動調整（AI 提案あり）がクリックした部分に実在する彩度の広がりから導きます。連続領域モードでのみ効きます。0 = 無効\n既定: 0"
            : "Detached regions where fewer than half of the pixels are at or below this saturation are treated as a different part, even when the color is close.\nStops more vivid parts of a similar color (dark brown boots next to dark gray trousers) from being included; vivid shading and trim connected to the body are kept.\nAuto-tune with an AI proposal derives it from the saturation range actually present in the clicked part. Only in connected-region mode. 0 = off\nDefault: 0";

        public static string PartHueBand => IsJapanese ? "別パーツの色相幅" : "Part Hue Band";
        public static string PartHueBandTooltip => IsJapanese
            ? "色相がスポイト色からこの幅に入るピクセルが 4 分の 1 に満たない離れた領域は、色が近くても別のパーツとみなして選択から外します。\n色相が少しずれた別パーツ（焦げ茶のブーツに対するグレーがかったパンツ、紺の瞳に対する紫の影など）の巻き込みを防ぎます。彩度の低いピクセルは色相が不安定なので判定に使いません。\n自動調整（AI 提案あり）がクリックした部分に実在する色相の広がりから導きます。連続領域モード・色のあるスポイトでのみ効きます。0 = 無効\n既定: 0"
            : "Detached regions where fewer than a quarter of the pixels fall within this hue distance from the sampled color are treated as a different part, even when the color is close.\nStops parts whose hue is slightly off (grayish trousers next to dark brown boots, a purple shadow next to a navy iris) from being included. Low-saturation pixels are not used because their hue is unstable.\nAuto-tune with an AI proposal derives it from the hue range actually present in the clicked part. Only in connected-region mode with a chromatic sample. 0 = off\nDefault: 0";

        // 「ハイライト」は独立した小見出しへ分けたので、ここは暗部と無彩色の扱いだけを指す
        // （2026-09-11 の詳細パラメータのグループ化。旧名は「シャドウ・ハイライト詳細設定」）。
        public static string ShadowHighlightSection => IsJapanese ? "暗部・無彩色" : "Shadows and Neutrals";

        public static string ChromaCeiling => IsJapanese ? "無彩色の彩度上限" : "Neutral Chroma Ceiling";
        public static string ChromaCeilingTooltip => IsJapanese
            ? "サンプルが無彩色（白/グレー/黒）のとき、この彩度を超える離れた領域は「染められた別素材」とみなして選択から外します。\n0 = 自動（サンプル彩度の 3 倍、最低 0.04）。白い布の青みがかった陰のように、素材自身の陰影が地色より強く色づく場合は上げます。\n自動調整（AI 提案あり）がクリックした部分に実在する彩度から導きます。\n既定: 0"
            : "When the sample is neutral (white/gray/black), detached regions more saturated than this are treated as a dyed, different material and excluded.\n0 = automatic (3x the sample saturation, at least 0.04). Raise it when the material's own shading is more tinted than its base, such as bluish shadows on white cloth.\nAuto-tune with an AI proposal derives it from the saturation actually present in the clicked part.\nDefault: 0";

        public static string HoleFillMargin => IsJapanese ? "穴埋めの余白" : "Hole Fill Margin";
        public static string HoleFillMarginTooltip => IsJapanese
            ? "選択に囲まれた小さな穴を埋めるとき、許容範囲をこの割合だけ広げて判定します。\n布の明るい面のように色が許容範囲の境目をまたぐ所で、元の色が点々と残るのを防ぎます。囲まれていない画素は広がりません。\n自動調整（AI 提案あり）が設定します。許容範囲を手で広く取ったときに上げると、別の部位が塊で塗られることがあります。0 = 余白なし\n既定: 0\n初期設定（境界クリーンアップ ON・エッジぼかし 0）では、色のあるパーツには効きません。"
            : "When filling small holes surrounded by the selection, the tolerance is widened by this fraction.\nStops dots of the original color from being left where the color straddles the tolerance edge, such as the lit side of cloth. Pixels that are not surrounded are not added.\nAuto-tune with an AI proposal sets it. Raising it with a wide manual tolerance can paint other parts in blocks. 0 = no margin\nDefault: 0\nWith the defaults (Edge Decontamination ON, Edge Feather 0) this has no effect on colored parts.";
        public static string HoleFillMarginMixtureBandTooltip => IsJapanese
            ? "このゾーンは、縁を混ざった色の割合で塗る方式（境界クリーンアップ ON・エッジぼかし 0・色のあるサンプル）なので、穴埋めをしません。そのため穴埋めの余白は効かず、変えられません。\n境界クリーンアップをオフにするか、エッジぼかしを入れると効きます。"
            : "This zone paints its edges by the share of mixed color (Edge Decontamination ON, Edge Feather 0, a colored sample), so it does not fill holes. The hole fill margin has no effect here and cannot be changed.\nIt takes effect when Edge Decontamination is off or Edge Feather is set.";

        public static string ChromaThreshold => IsJapanese ? "無彩色とみなす彩度" : "Neutral Threshold";
        public static string ChromaThresholdTooltip => IsJapanese
            ? "スポイトで取った色の彩度がこの値以下なら、無彩色（白・灰色・黒）として扱い、色相を見ずに選びます。"
            : "If the sampled color's saturation is at or below this value, it is treated as neutral (white/gray/black) and hue is ignored.";
        public static string ChromaThresholdMaterialTooltip => IsJapanese
            ? "スポイトで取った色の彩度がこの値以下なら、無彩色（白・灰色・黒）として扱い、縁を無彩色向けに塗ります。塗る範囲は変わりません。"
            : "If the sampled color's saturation is at or below this value, it is treated as neutral (white/gray/black) and edges are painted accordingly. The selected area does not change.";

        public static string HighlightRecovery => IsJapanese ? "ハイライト補助" : "Highlight Recovery";
        public static string HighlightRecoveryTooltip => IsJapanese
            ? "明るく色の薄いハイライトも同じ色として拾い、光沢のある素材の塗り残しを防ぎます。\n既定: ON"
            : "Also picks up bright, pale highlights as the same color, so glossy materials are not left unrecolored.\nDefault: ON";

        public static string HighlightBandExpand => IsJapanese ? "ハイライト帯の拡張" : "Highlight Band Expansion";
        public static string HighlightBandExpandTooltip => IsJapanese
            ? "本体から続くハイライト（同じ色が白っぽく明るくなった所）まで、色替えの範囲を広げます。許容範囲を上げずに、ハイライトの塗り残しを防ぎます。\n本体とつながった所だけ広げるので、別のパーツや白い素材には広がりません。\n「ハイライト補助」が ON のときだけ効きます。\n既定: ON"
            : "Extends the recolor from the body into connected highlights (the same color washed toward white), without raising Tolerance.\nOnly areas connected to the body are added, so it does not spread into other parts or white material.\nWorks only when Highlight Recovery is ON.\nDefault: ON";

        public static string ApplyHighlightWash => IsJapanese ? "ハイライト白寄せ合成" : "Highlight White Blend";
        public static string ApplyHighlightWashTooltip => IsJapanese
            ? "明部（サンプルより明るい部分）を白方向へ寄せて、鏡面ハイライトの白い反射を表現します。\n光沢・プラスチックなど、ハイライトが白く飛ぶ素材で効果的です。\nOFF のときは色相を変えるだけで、明部の明度・彩度はそのまま保たれます。\nON でも、別色の有彩な模様は「軸残差フェード」で保護され、本来の鏡面（地色が白く飛んだ部分）だけが白寄せされます。\n既定: OFF（必要なゾーンだけ ON）"
            : "Pushes bright areas (brighter than the sample) toward white to reproduce the white reflection of specular highlights.\nUseful for glossy/plastic materials where highlights blow out to white.\nWhen OFF, only the hue changes and the brightness/saturation structure of bright areas is preserved.\nEven when ON, off-hue colored patterns are protected by an axis-residual fade, so only genuine specular highlights (the base color washed to white) get the white blend.\nDefault: OFF (enable per zone as needed)";

        public static string AutoHighlightSample => IsJapanese ? "ハイライト自動補正" : "Auto Highlight Sample";
        public static string AutoHighlightSampleTooltip => IsJapanese
            ? "「ハイライト白寄せ合成」の配下オプション。ON のときのみ有効です。\n明るい光沢部をスポイトすると、中央ハイライトのグラデーションが潰れて「ベタ塗り」に見えることがあります。\nこの設定は、パーツの地色（同じ色相の中間トーン）をテクスチャから自動で見つけ、白寄せ合成がドーム全体に効くようにして鏡面の立体感を出します。色替えする範囲は変えず、見え方だけを補正します。\n髪など細い房が多いテクスチャでは白寄せが広がりすぎることがあるため、その場合は OFF にしてください。\n既定: OFF（必要なゾーンだけ ON）"
            : "A sub-option of \"Highlight White Blend\"; only active when that is ON.\nWhen you eyedrop a bright glossy spot, the central highlight gradient can collapse into a flat look.\nThis finds the part's base tone (same-hue mid tone) from the texture automatically so the white blend covers the whole dome, making specular shading appear. It does not change which pixels are recolored (matching), only how it looks.\nNote: on hair-like textures with many thin strands the white-ward blend can spread too much - turn this OFF there.\nDefault: OFF (enable per zone as needed)";

        public static string AutoRecolorAnchor => IsJapanese ? "基準色の自動補正" : "Auto Sample Anchor";
        public static string AutoRecolorAnchorTooltip => IsJapanese
            ? "パーツの地色が「変更先」と同じ色になるように、色の合わせ方を自動で補正します（地色がはっきりしたパーツではいちばん多い色、なだらかなグラデーションのパーツや、肌・白など明るい地色のパーツでは明るい面を合わせます）。影やツヤの所をスポイトしても、仕上がりの明るさは変わりません。\nOFF にすると、スポイトした画素そのものが変更先の色になります。\n色替えする範囲は変わりません。\n既定: ON"
            : "Adjusts how colors are mapped so the base color of the part matches the Target Color (its most common color when the part has a clear base color, or its lit side for smooth gradients and for light base colors such as skin or white), even if you sampled a shadow or a highlight.\nWhen OFF, the sampled pixel itself becomes the Target Color.\nIt does not change which pixels are recolored.\nDefault: ON";

        // 含めるマスク追加(2026-08)以降、このセクションは除外/含めるの両マスクを扱う。
        public static string ExclusionMask => IsJapanese ? "マスク" : "Masks";
        public static string ExclusionMaskTooltip => IsJapanese
            ? "塗る範囲を手で直します。塗らない所・必ず塗る所をブラシや右クリックで決めます。"
            : "Adjust by hand where the color is applied: mark places not to paint or always to paint with the brush or the right-click menu.";
        public static string BrushSize => IsJapanese ? "ブラシサイズ" : "Brush Size";
        public static string Exclude => IsJapanese ? "除外" : "Exclude";
        public static string Include => IsJapanese ? "含める" : "Include";
        public static string MaskLayerKind => IsJapanese ? "マスクの種類" : "Mask Type";
        public static string MaskLayerKindTooltip => IsJapanese
            ? "編集するマスクの種類を切り替えます\n・除外: 塗った領域を色替えから外す（色が合っていても変更しない）\n・含める: 塗った領域を必ず色替えに含める（色が合わなくても変更する）\n同じゾーンでは後から塗ったほうが勝ちます（含めるを塗るとその場所の除外が消え、除外を塗ると含めるが消えます）\n共通マスクの除外は、ゾーンの含めるより優先されます"
            : "Switch which kind of mask you edit\n- Exclude: painted areas are never recolored (even if the color matches)\n- Include: painted areas are always recolored (even if the color does not match)\nWithin a zone, the later paint wins (painting Include removes Exclude there, and painting Exclude removes Include)\nThe common mask's Exclude wins over a zone's Include.";
        public static string BrushPaint => IsJapanese ? "塗る" : "Paint";
        public static string BrushPaintTooltip => IsJapanese
            ? "ペイントモード: プレビューをドラッグして、いま選んでいる種類のマスクを塗ります\n同じボタンを再度押すとモードを解除"
            : "Paint mode: drag on the preview to paint the currently selected mask type\nClick again to exit paint mode.";
        public static string BrushErase => IsJapanese ? "消す" : "Erase";
        public static string BrushEraseTooltip => IsJapanese
            ? "消しゴムモード: プレビューをドラッグして、いま選んでいる種類のマスクを消します\n同じボタンを再度押すとモードを解除"
            : "Eraser mode: drag on the preview to erase the currently selected mask type\nClick again to exit paint mode.";
        public static string AiSuggestSectionHeader => IsJapanese ? "AI 提案（プレビューを右クリック）" : "AI Suggest (Right-Click the Preview)";
        public static string AiSuggestSectionHeaderTooltip => IsJapanese
            ? "AI 提案（実験的）: プレビューを右クリックして「ここも塗る / ここは塗らない / この部分だけ塗る」を選ぶと、\nクリックした場所の部分を AI が見分けて、メニューの見出しのゾーンに当てます\nここでは見分ける粒度を選べます。推論の進み具合も確認できます"
            : "AI Suggest (experimental): right-click the preview and choose \"Paint here too / Don't paint here / Paint only this part\";\nthe AI finds the part you clicked and applies it to the zone shown at the top of the menu\nHere you can set the granularity and see the inference status.";
        public static string AiSuggestNoModelInEditor => IsJapanese
            ? "AI モデルが未取得です。プレビューの右クリックの「AI を導入する…」から取得できます。"
            : "The AI model has not been downloaded yet. Right-click the preview and choose \"Set Up the AI…\" to get it.";
        public static string MaskHintContextMenu => Keys(IsJapanese
            ? "右クリックでは、AI が見分けた部分やメッシュの形ごとに、塗る・外すを選べます（Ctrl+Z で戻せます）。"
            : "Right-click to paint or skip a whole part, found by AI or by mesh shape (Ctrl+Z undoes).");

        // ─── プレビューの右クリックメニュー(項目にツールチップを付けられないので、文言だけで分かるようにする) ───
        // 「追加先」「除外」「含める」はマスクの仕組みを知らないと選べないので、メニューでは使わない(2026-10-06)。
        public static string CtxHeaderZoneFormat => IsJapanese ? "「{0}」を直す" : "Fix \"{0}\"";
        // 右クリックした場所を、いま直しているゾーンとは別のゾーンが塗っているとき(そのゾーンに当てる)。
        public static string CtxHeaderPaintingZoneFormat => IsJapanese
            ? "「{0}」を直す（ここを塗っているゾーン）" : "Fix \"{0}\" (The Zone Painting Here)";
        public static string CtxHeaderCommon => IsJapanese ? "全部のゾーンに共通で直す" : "Fix for All Zones";
        public static string CtxHeaderNoZone => IsJapanese
            ? "先に「スポイトで変えたい色を選ぶ」で色を選んでください"
            : "Pick a color first with \"Pick a Color\"";
        public static string CtxPaintHere => IsJapanese ? "ここも塗る" : "Paint Here Too";
        public static string CtxDontPaintHere => IsJapanese ? "ここは塗らない" : "Don't Paint Here";
        public static string CtxOnlyThisPart => IsJapanese ? "この部分だけ塗る" : "Paint Only This Part";
        public static string CtxDontPaintHereCommon => IsJapanese ? "ここはどのゾーンでも塗らない" : "Don't Paint Here in Any Zone";
        public static string CtxClearHere => IsJapanese ? "ここのマスクを消す" : "Clear the Mask Here";
        public static string CtxClearHereCommon => IsJapanese ? "ここの共通マスクを消す" : "Clear the All-Zones Mask Here";
        // 消したいマスクの持ち主が、見出しのゾーン(塗っているゾーン)と違うとき。
        public static string CtxClearHereZoneFormat => IsJapanese ? "ここの「{0}」のマスクを消す" : "Clear the \"{0}\" Mask Here";
        public static string CtxChangeZone => IsJapanese ? "直すゾーンを変える" : "Change the Zone to Fix";
        public static string CtxCommonTargetItem => IsJapanese ? "全部のゾーンに共通（塗らないだけ）" : "All Zones (Don't-Paint Only)";
        // AI の部分の大きさを、その 1 回だけ変えるサブメニュー(中身は「ここも塗る」などと同じ)。
        public static string CtxAiFineRoot => IsJapanese ? "小さめの部分で" : "As a Smaller Part";
        public static string CtxAiCoarseRoot => IsJapanese ? "大きめの部分で" : "As a Larger Part";
        // AI(Sentis かモデル)が無いときの項目。押すと導入・ダウンロードのダイアログを出す。
        public static string CtxAiSetup => IsJapanese ? "AI を導入する…" : "Set Up the AI…";
        public static string CtxAiSetupTooltip => IsJapanese
            ? "AI で部分を見分ける項目と自動調整に要る準備（Unity Sentis の導入か AI モデルのダウンロード）を始めます。メッシュの形の項目は AI が無くても使えます"
            : "Starts the setup needed by the AI part items and auto-tune (installing Unity Sentis or downloading the AI models). The mesh shape items work without the AI.";
        // AI が使えないときだけ出す。選ぶとマスク編集ウィンドウを開く。
        public static string CtxFixWithBrush => IsJapanese ? "ブラシで直す…" : "Fix with the Brush…";
        // 導入・ダウンロードの途中(終わるまで押せない)。
        public static string CtxAiSetupInProgress => IsJapanese ? "AI を導入しています…" : "Setting Up the AI…";
        // メッシュの形(UV の島)で当てるサブメニュー。{0} = ここも塗る 等、{1} = メッシュ名。
        public static string CtxMeshRoot => IsJapanese ? "メッシュの形で" : "By Mesh Shape";
        public static string CtxMeshIslandFormat => IsJapanese ? "{0}（{1} のこの島）" : "{0} (This Island of {1})";
        public static string CtxMeshOthersFormat => IsJapanese ? "{0} 以外のメッシュは塗らない" : "Don't Paint Meshes Other Than {0}";
        public static string CtxPartNoIsland => IsJapanese
            ? "メッシュの形で: この場所はどのメッシュの島にも乗っていません" : "By Mesh Shape: no mesh island at this spot";
        public static string CtxPartNoMesh => IsJapanese
            ? "メッシュの形で: このテクスチャを使うメッシュが見つかりません" : "By Mesh Shape: no mesh using this texture was found";
        public static string CtxPartUnreadableFormat => IsJapanese
            ? "メッシュの形で: メッシュを読めません（{0} 個。FBX の Read/Write を有効にして探し直してください）"
            : "By Mesh Shape: cannot read the meshes ({0}; enable Read/Write on the FBX and rescan)";
        public static string CtxPartUseSelectionFormat => IsJapanese
            ? "選択中の「{0}」のメッシュを使う" : "Use the Meshes of the Selected \"{0}\"";
        public static string CtxPartUseSelectionNone => IsJapanese
            ? "メッシュはマスク欄の「メッシュ」で指定できます（FBX・Prefab をドラッグ）"
            : "Choose meshes in the \"Mesh\" field of the mask section (drag an FBX or prefab)";
        public static string CtxPartResearch => IsJapanese ? "メッシュを探し直す" : "Rescan for Meshes";
        // 右クリックの操作の結果(MaskPaintView.DescribeRegionEdit)。{0} = ゾーン名。
        public static string NotifyPaintHereFormat => Keys(IsJapanese
            ? "「{0}」で、ここも塗るようにしました（Ctrl+Z で戻せます）" : "\"{0}\" now paints here too (Ctrl+Z to undo)");
        public static string NotifyDontPaintHereFormat => Keys(IsJapanese
            ? "「{0}」で、ここは塗らないようにしました（Ctrl+Z で戻せます）" : "\"{0}\" no longer paints here (Ctrl+Z to undo)");
        public static string NotifyDontPaintHereCommon => Keys(IsJapanese
            ? "どのゾーンでも、ここは塗らないようにしました（Ctrl+Z で戻せます）" : "No zone paints here now (Ctrl+Z to undo)");
        public static string NotifyClearHereFormat => Keys(IsJapanese
            ? "「{0}」の、ここの塗る・塗らないの手入れを消しました（Ctrl+Z で戻せます）" : "Cleared the manual paint / don't-paint edits here for \"{0}\" (Ctrl+Z to undo)");
        public static string NotifyClearHereCommon => Keys(IsJapanese
            ? "ここの共通の「塗らない」を消しました（Ctrl+Z で戻せます）" : "Cleared the all-zones don't-paint mask here (Ctrl+Z to undo)");
        public static string NotifyClearHereNothing => IsJapanese ? "ここに消すマスクはありません" : "There is no mask to clear here";
        // 「この部分だけ塗る」の部分の内側にはマスクが無い(外側だけが「塗らない」)。外側の「塗らない」を消したい人への案内。
        public static string NotifyClearHereOutsideHint => IsJapanese
            ? "このゾーンの「塗らない」は別の所（「この部分だけ塗る」の後なら、部分の外側）にあります。その場所を右クリックして消してください"
            : "This zone's \"don't paint\" is elsewhere (after \"Paint Only This Part\", outside the part). Right-click there to clear it";
        public static string NotifyOnlyThisPartAnotherHint => IsJapanese
            ? "ほかの部分も塗るときは、そこを右クリックして「ここも塗る」を選んでください（もう一度「この部分だけ塗る」を使うと置き換わります）"
            : "To paint another part too, right-click it and choose \"Paint Here Too\" (using \"Paint Only This Part\" again replaces the part)";
        public static string NotifyZoneDisabledHint => IsJapanese
            ? "このゾーンはオフなので、スイッチを入れるまで見た目は変わりません"
            : "This zone is off, so nothing changes until you turn it on";
        public static string NotifyOnlyThisPartFormat => Keys(IsJapanese
            ? "「{0}」は、この部分だけを塗るようにしました（Ctrl+Z で戻せます）" : "\"{0}\" now paints only this part (Ctrl+Z to undo)");
        public static string NotifyCommonOverlap => IsJapanese
            ? "全部のゾーンに共通の「塗らない」が重なる所は塗られません（マスク編集で消せます）"
            : "Where an all-zones \"don't paint\" overlaps, it stays unpainted (clear it in the mask editor)";
        public static string NotifyOnlyThisZeroTolerance => IsJapanese
            ? "許容範囲が 0 なので、この部分の中も色では選ばれません。許容範囲を上げるか「自動調整」を押してください"
            : "Tolerance is 0, so nothing inside this part is selected by color. Raise Tolerance or press Auto-tune";
        public static string NotifyOnlyThisAutoTuneHint => IsJapanese
            ? "「自動調整」を押すと、この部分の中だけを見て範囲を合わせます"
            : "Press Auto-tune to fit the range by looking only inside this part";
        public static string NotifyMaskUndoTooOld => IsJapanese
            ? "マスクはこれより前へ戻せません（履歴が残っていません）"
            : "Masks cannot go back further (no history is left)";
        // マスクを戻せないところまで Undo したあと、マスクを直すか戻せる所まで Redo するまで、ウィンドウの上の帯に出す。
        public static string MaskUndoTooOldBanner => Keys(IsJapanese
            ? "マスクだけは、ここまで前へ戻せませんでした（古い履歴は手放しています）。ゾーンと設定は戻りましたが、マスクは戻す前のままです（なくなったゾーンのマスクは外しました）。Ctrl+Y でやり直せば、マスクも合っている状態に戻せます。"
            : "The masks could not go back this far (older history has been released). Zones and settings went back, but the masks stay as they were (masks of zones that no longer exist were removed). Press Ctrl+Y to redo back to where the masks match.");
        public static string NotifyMaskNoChange => IsJapanese ? "変わりませんでした（すでにそうなっています）" : "Nothing changed (it was already that way)";
        // 「ここも塗る」が右クリックした所の色に近い所だけを足した結果、足す所が無かったとき(色の違う所は足していない)。
        public static string NotifyPaintHereNearColorDone => IsJapanese
            ? "右クリックした所と近い色の所は、もう塗られています（色の違う所は足していません。足すときは右クリックの「小さめの部分で」「大きめの部分で」から「ここも塗る」を選んでください）"
            : "The colors near where you right-clicked are already painted (other colors were not added; to add them, choose \"Paint Here Too\" under \"As a Smaller Part\" or \"As a Larger Part\" in the right-click menu)";
        // 「ここも塗る」をまだ塗れていない所で押したが、押した所の色がその部分のごく一部だったので、近い色の所だけを足したとき
        // (知らせの 2 行目に添える)。
        public static string NotifyPaintHereNearColorOnly => IsJapanese
            ? "右クリックした所と近い色の所だけを足しました（その部分のごく一部の色だったため。色の違う所も足すときは、右クリックの「小さめの部分で」「大きめの部分で」から「ここも塗る」を選んでください）"
            : "Only the colors near where you right-clicked were added (that color is only a small part of it; to add the other colors too, choose \"Paint Here Too\" under \"As a Smaller Part\" or \"As a Larger Part\" in the right-click menu)";
        // ブラシを使っている間に、カードを開いて直すゾーン(ブラシの塗り先)が替わったときの知らせ。{0} = ゾーン名、{1} = 除外 / 含める。
        public static string NotifyBrushTargetFormat => IsJapanese
            ? "ブラシの塗り先: {0}（{1}）"
            : "Brush now paints: {0} ({1})";
        public static string NotifyMaskNotAdded => IsJapanese
            ? "当てられませんでした（直すゾーンが無いか、この場所に島がありません）"
            : "Could not apply (the zone is gone, or there is no island here)";
        public static string NotifyMeshFoundFormat => IsJapanese ? "メッシュを {0} 個見つけました" : "Found {0} mesh(es)";
        public static string NotifyMeshNotFound => IsJapanese
            ? "このテクスチャを使うメッシュは見つかりませんでした（色での選択はそのまま使えます）"
            : "No mesh using this texture was found (color selection still works)";
        public static string NotifyMeshNotUsableFormat => IsJapanese
            ? "「{0}」に使えるメッシュがありませんでした" : "\"{0}\" has no usable mesh";

        // ─── マスク欄の「メッシュ」行(パーツ操作と UV の島の表示に使うメッシュ) ───
        public static string MeshSource => IsJapanese ? "メッシュ" : "Mesh";
        public static string MeshSourceTooltip => IsJapanese
            ? "このテクスチャを使っているメッシュ（FBX・Prefab）。右クリックメニューの「メッシュの形で」と、UV の島の表示に使います。\n"
              + "開いているシーン → テクスチャと同じ素材フォルダの Prefab の順に自動で探します。\n"
              + "見つからないときや違うものを拾ったときは、Project か Hierarchy から FBX・Prefab をここへ（ウィンドウのどこへ落としても可）ドラッグするか、◎ で選びます。\n"
              + "欄を空にする（選んで Delete）と自動に戻ります。\n"
              + "見つかったメッシュは、背景を塗らないためにも使います"
            : "The meshes (FBX or prefab) that use this texture. Used by the \"By Mesh Shape\" items of the right-click menu and to show the UV islands.\n"
              + "Searched automatically in the open scene, then in prefabs in the texture's asset folder.\n"
              + "If nothing is found or the wrong one is picked, drag an FBX or prefab here from the Project or Hierarchy, or pick one with ◎.\n"
              + "Clearing the field (select it and press Delete) goes back to automatic.\n"
              + "Found meshes are also used to keep the background from being painted.";
        public static string MeshResearch => IsJapanese ? "探し直す" : "Rescan";
        public static string MeshResearchTooltip => IsJapanese
            ? "メッシュを自動で探し直します（アバターをシーンに置いた・FBX の Read/Write を変えたあと。シーンを開き直したときは自動で探し直します）。手動の指定は外れます"
            : "Search for meshes again (after placing the avatar in the scene or changing Read/Write on the FBX; reopening a scene searches again automatically). Clears a manual choice.";
        public static string MeshStatusSceneFormat => IsJapanese
            ? "自動（シーンから）: メッシュ {0} 個" : "Automatic (from the scene): {0} mesh(es)";
        public static string MeshStatusProjectFormat => IsJapanese
            ? "自動（素材フォルダの Prefab から）: メッシュ {0} 個" : "Automatic (from a prefab in the asset folder): {0} mesh(es)";
        public static string MeshStatusManualFormat => IsJapanese
            ? "指定: メッシュ {0} 個" : "Chosen: {0} mesh(es)";
        public static string MeshStatusManualAllFormat => IsJapanese
            ? "指定: メッシュ {0} 個（このテクスチャを使う部分が見つからないので、全部の部分を使っています）"
            : "Chosen: {0} mesh(es) (no part uses this texture, so all parts are used)";
        public static string NotifyMeshAllSubmeshesSuffix => IsJapanese
            ? "\n指定したメッシュにこのテクスチャを使う部分が無いので、全部の部分の形を使いました"
            : "\nThe chosen mesh has no part using this texture, so the shapes of all its parts were used";
        public static string MeshStatusSearching => IsJapanese
            ? "メッシュを探しています…" : "Looking for meshes…";
        public static string MeshStatusNone => IsJapanese
            ? "見つかりません（色での選択はそのまま使えます）。FBX・Prefab をドラッグして指定できます"
            : "Not found (color selection still works). Drag an FBX or prefab here to choose one";
        public static string MeshStatusUnreadableFormat => IsJapanese
            ? "メッシュを読めません（{0} 個）。FBX の Read/Write を有効にして「探し直す」"
            : "Cannot read the meshes ({0}). Enable Read/Write on the FBX, then \"Rescan\"";
        public static string MeshListTooltipHeader => IsJapanese ? "使っているメッシュ:" : "Meshes in use:";
        public static string MeshShowIslands => IsJapanese ? "UV の島をプレビューに表示" : "Show UV Islands on the Preview";
        public static string MeshShowIslandsTooltip => IsJapanese
            ? "メッシュの UV の島の輪郭をプレビューに重ねます。右クリックの「メッシュの形で」で当てる範囲が、この線で囲まれた島（と線のすぐ外のにじみ）です。表示だけで、色替えの結果は変わりません"
            : "Overlay the outlines of the mesh's UV islands on the preview. The right-click \"By Mesh Shape\" items apply to the island enclosed by these lines (plus the bleed just outside them). Display only; the recolor result does not change.";
        // 島の表示・UV の詳しい表示が押せないとき(押せない理由と、使えるようにする方法)。
        public static string MeshShowIslandsSearchingTooltip => IsJapanese
            ? "メッシュを探している間は使えません。見つかると使えます"
            : "Not available while looking for meshes. Becomes available once meshes are found.";
        public static string MeshShowIslandsNoMeshTooltip => IsJapanese
            ? "メッシュが見つかっていないので使えません。\n上の「メッシュ」に FBX・Prefab をドラッグするか、アバターをシーンに置いて「探し直す」と使えます"
            : "Not available because no mesh was found.\nDrag an FBX or prefab onto \"Mesh\" above, or place the avatar in the scene and press \"Rescan\".";
        public static string UvDetailNeedsIslandsTooltip => IsJapanese
            ? "UV の島の表示がオフなので効きません。\n上の「UV の島をプレビューに表示」をオンにすると使えます"
            : "Has no effect because the UV islands are hidden.\nTurn on \"Show UV Islands on the Preview\" above to use it.";
        // UV の詳しい表示(開発者向け。「開発者向けの設定を表示」のときだけ出る)
        public static string UvDetailFill => IsJapanese ? "島を塗り分ける" : "Color Each Island";
        public static string UvDetailFillTooltip => IsJapanese
            ? "UV の島ごとに別の色で塗ります（開発者向け）。島の分かれ方を確かめられます。表示だけで、色替えの結果は変わりません"
            : "Fill each UV island with its own color (developer option). Shows how the islands are split. Display only.";
        public static string UvDetailWire => IsJapanese ? "三角形の線" : "Triangle Wireframe";
        public static string UvDetailWireTooltip => IsJapanese
            ? "メッシュの三角形の辺を線で重ねます（開発者向け）。表示だけで、色替えの結果は変わりません"
            : "Overlay the edges of the mesh triangles (developer option). Display only.";
        public static string UvDetailOverlap => IsJapanese ? "UV の重なり" : "UV Overlaps";
        public static string UvDetailOverlapTooltip => IsJapanese
            ? "2 つ以上の三角形が同じ場所を使っている所を、紫の縞で示します（開発者向け）。左右対称のパーツが UV を共有している所などです。表示だけで、色替えの結果は変わりません"
            : "Mark texels used by two or more triangles with purple stripes (developer option), such as mirrored parts sharing UVs. Display only.";
        public static string UvDetailHoverInfo => IsJapanese ? "カーソルの下の島を表示" : "Show Island Under Cursor";
        public static string UvDetailHoverInfoTooltip => IsJapanese
            ? "プレビューの上のカーソルの位置にあるメッシュの名前・島の番号・重なっている三角形の数を、カーソルのそばに出します（開発者向け）"
            : "Show the mesh name, island number, and number of overlapping triangles at the cursor on the preview (developer option).";
        public static string UvDetailHoverFormat => IsJapanese ? "{0}\n島 {1}・三角形 {2} 枚" : "{0}\nIsland {1} · {2} triangle(s)";
        public static string UvDetailHoverNone => IsJapanese ? "島の外" : "Outside islands";
        public static string NotifyAiNotStarted => IsJapanese
            ? "AI 提案を開始できませんでした（マスク編集ウィンドウの AI 提案欄を確認してください）"
            : "Could not start AI suggest (see the AI section of the mask edit window)";
        public static string MaskHint => IsJapanese
            ? "プレビューをドラッグします。同じボタンをもう一度押すと終わります。"
            : "Drag on the preview. Click the same button again to stop.";

        public static string Preview => IsJapanese ? "プレビュー" : "Preview";
        // プレビューの計算が失敗したとき。見出しのモードの行に短い文、ツールチップと(絵がまだ無ければ)枠の中に対処を出す。
        public static string PreviewFailed => IsJapanese ? "プレビューを作れませんでした" : "Couldn't update the preview";
        public static string PreviewFailedHelp => IsJapanese
            ? "メモリが足りない可能性があります。ほかのアプリを閉じてから、ゾーンの色かスライダーをもう一度動かしてください。直らないときは、いろかのウィンドウを開き直してください（詳しくは Console）。"
            : "You may be running out of memory. Close other apps, then change a zone's color or slider again. If it still fails, reopen the Iroca window (details in the Console).";
        public static string GeneratingPreview => IsJapanese ? "⟳ プレビュー生成中…" : "⟳ Generating preview…";
        public static string SetTexture => IsJapanese
            ? "テクスチャを設定してください。"
            : "Please set a texture.";
        // Play を始めた直後は、ウィンドウが操作されるまでプレビューを作らない(PreviewView.SourceLoadDeferred)。
        public static string PreviewDeferredInPlayMode => IsJapanese
            ? "再生中は、このウィンドウにマウスを乗せるとプレビューを表示します。"
            : "During Play mode, the preview appears when you move the mouse over this window.";
        // 原本を別スレッドで読んでいる間のプレビューの案内(PreviewView.Draw)。
        public static string PreviewLoadingSource => IsJapanese ? "画像を読み込み中…" : "Loading the image…";

        public static string PreviewWindowTitle => IsJapanese ? "いろか プレビュー" : "Iroca Preview";
        public static string OpenPreviewWindow => IsJapanese
            ? "プレビューを別ウィンドウで開く"
            : "Open Preview in a Separate Window";
        public static string FocusPreviewWindow => IsJapanese
            ? "プレビューウィンドウを前面に表示"
            : "Bring the Preview Window to Front";
        public static string OpenPreviewWindowTooltip => IsJapanese
            ? "プレビューを独立したウィンドウで開きます\nズーム・比較/差分・スポイト・マスクのブラシ/AI 操作はそのウィンドウ上で行えます\n開いている間は同じプレビューの二重表示を避けるため、本体ウィンドウ側には表示しません"
            : "Opens the preview in its own window.\nZoom, comparison/diff, the eyedropper, and brush/AI mask editing all work there.\nWhile it is open the main window does not draw the preview, to avoid showing the same preview twice.";
        public static string PreviewDetachedNarrowHint => IsJapanese
            ? "ウィンドウが小さいため、本体にはプレビューを表示していません。別ウィンドウで開くか、ウィンドウを広げてください。"
            : "The window is too small, so the preview is not shown here. Open it in a separate window, or enlarge this window.";
        public static string PreviewDetachedActive => IsJapanese
            ? "プレビューは別ウィンドウで表示中です。"
            : "The preview is currently shown in a separate window.";
        public static string ReattachPreview => IsJapanese
            ? "プレビューを本体に戻す"
            : "Show the Preview in the Main Window";
        public static string ReattachPreviewTooltip => IsJapanese
            ? "プレビューウィンドウを閉じて、本体ウィンドウ内の表示に戻します"
            : "Closes the preview window and shows the preview inside the main window again.";

        public static string Export => IsJapanese ? "書き出し" : "Export";
        public static string NoEnabledZones => IsJapanese
            ? "変更するゾーンがありません。カラーゾーンを追加・有効化してください"
            : "No zones to apply. Add or enable a color zone first.";
        // 原本ファイル（PSD/TGA/EXR 等）を直接デコードできず、取り込み済みテクスチャの画素で
        // 書き出したときの注意。取り込み側は maxTextureSize の縮小・圧縮を受けているので、
        // 出力が原本と同じ解像度・画質とは限らない。何も知らせずに書き出さないための表示。
        public static string ExportInterruptedByReload => IsJapanese
            ? "スクリプトの読み込みが始まったので書き出しを中止しました。ファイルは書かれていません。もう一度「適用して保存」を押してください。"
            : "The export was stopped because scripts started to reload. No file was written. Press \"Apply & Save\" again.";
        public static string ExportDiscardedByClose => IsJapanese
            ? "書き出しの途中でいろかのウィンドウを閉じたので、書き出しを中止しました。ファイルは書かれていません。"
            : "The export was stopped because the Iroca window was closed during it. No file was written.";
        public static string ExportFromImportedTexture(int w, int h) => IsJapanese
            ? $"元ファイルを直接読めないため、取り込み済みテクスチャ（{w}×{h}）から書き出しました。インポート設定の縮小・圧縮が反映されます。"
            : $"The source file could not be read directly, so the output came from the imported texture ({w}×{h}). Import downscaling and compression apply.";
        public static string ExportSourceUnavailable => IsJapanese
            ? "元ファイルを読めず、テクスチャからも画素を取れません。インポート設定で Read/Write を有効にするか、PNG / JPG のテクスチャを使ってください。"
            : "The source file could not be read, and pixels are not available from the texture either. Turn on Read/Write in the import settings, or use a PNG/JPG texture.";
        // 原本は PNG/JPG だが、壊れているか扱えない形式で読めない(取り込み済みのテクスチャも Read/Write が無く読めない)。
        public static string ExportSourceUndecodable => IsJapanese
            ? "元の画像ファイルが壊れているか、扱えない形式なので読めません。画像を編集ソフトで開いて PNG で保存し直してください。Unity がこのテクスチャを取り込めているなら、インポート設定で Read/Write を有効にすると、取り込み済みの画素から書き出せます。"
            : "The source image file is broken or in a format that cannot be read. Open it in an image editor and save it again as PNG. If Unity has imported this texture, turning on Read/Write in the import settings lets the export use the imported pixels.";
        public static string SaveAsNewFile => IsJapanese ? "新規ファイルとして保存" : "Save as New File";
        public static string FileName => IsJapanese ? "ファイル名" : "File Name";
        // ファイル名の欄の下。入れた名前を作り替えて保存するときだけ出す。
        public static string SavedFileName(string fileName) => IsJapanese
            ? $"保存される名前: {fileName}"
            : $"Saved as: {fileName}";
        // 「新規ファイルとして保存」の名前が元のテクスチャと同じになったとき(止めて、何もしない)。
        public static string ExportNewFileIsSource(string fileName) => IsJapanese
            ? $"「{fileName}」は元のテクスチャと同じ名前なので、保存しませんでした。元を残すなら別の名前にしてください。元を上書きするなら「新規ファイルとして保存」を外してください。"
            : $"\"{fileName}\" is the same name as the source texture, so nothing was saved. To keep the original, use another name. To overwrite the original, turn off \"Save as New File\".";
        public static string ApplyAndSave => IsJapanese ? "適用して保存" : "Apply & Save";
        // ソロ表示の間のボタン。見えているゾーンだけでなく、全部のゾーンが保存される。
        public static string ApplyAndSaveAllZones => IsJapanese ? "適用して保存（全ゾーン）" : "Apply & Save (All Zones)";
        public static string ExportPngEncodeEmpty => IsJapanese
            ? "PNG への変換結果が空でした" : "PNG encoding returned no data";
        public static string OpenFolder => IsJapanese ? "フォルダを開く" : "Open Folder";

        public static string Confirm => IsJapanese ? "確認" : "Confirm";
        public static string Complete => IsJapanese ? "完了" : "Complete";
        public static string ExportCompleteWithTime(string fileName, double seconds) => IsJapanese
            ? $"完了: {fileName}（{seconds:F1} 秒）"
            : $"Complete: {fileName} ({seconds:F1} s)";
        // 上の知らせの続き(ソロ表示のまま書き出したとき)。
        public static string ExportCompleteSolo => IsJapanese
            ? "ソロ表示中でしたが、有効なすべてのゾーンを適用しました。"
            : "A zone was soloed for preview, but every enabled zone was applied.";
        // 上の知らせの続き(元と別の画像が Assets の中に新しくできたとき。マテリアルは自動では替わらない)。
        public static string ExportAssignHint => IsJapanese
            ? "アバターで使うには、マテリアルのテクスチャをこの画像に差し替えます。"
            : "To use it on your avatar, switch the material's texture to this image.";
        // 書き出しの帯に添える、いま何をしているか。
        public static string ExportStageRecoloring => IsJapanese ? "色替え中…" : "Recoloring…";
        public static string OK => "OK";
        public static string Overwrite => IsJapanese ? "上書き" : "Overwrite";
        public static string Cancel => IsJapanese ? "キャンセル" : "Cancel";
        public static string TextureReadError => IsJapanese
            ? "テクスチャが読み込めません。Read/Write Enabled を確認してください。"
            : "Cannot read texture. Please check Read/Write Enabled.";
        public static string PathNotFound => IsJapanese
            ? "テクスチャのパスが見つかりません。"
            : "Texture path not found.";
        public static string FileExistsConfirm(string path) => IsJapanese
            ? $"{path} は既に存在します。上書きしますか？"
            : $"{path} already exists. Overwrite?";
        // 元が PNG のときの上書き。戻せないことと、ゾーンが残るのでプレビューでは二重にかかって見えることを先に伝える。
        public static string OverwriteConfirm => Keys(IsJapanese
            ? "元のテクスチャファイルを、色替えした画像で上書きします。\n\nこの上書きは Ctrl+Z で戻せません。元の画像が要るなら、先に別の場所へ写しておいてください。\n今のゾーンはかかったままなので、上書きした画像にもう一度色替えがかかって見えます（要らなければ、上書きの後にゾーンを外してください）。\n\n上書きしますか？"
            : "This overwrites the original texture file with the recolored image.\n\nThis cannot be undone with Ctrl+Z. If you need the original image, copy it somewhere else first.\nThe current zones stay on, so the overwritten image is shown recolored once more (remove the zones after overwriting if you do not want that).\n\nOverwrite?");
        // レシピのあるテクスチャ(非破壊で登録したことがある)では、元の PNG への上書きを断る。
        public static string OverwriteRefusedRecipe => IsJapanese
            ? "このテクスチャにはレシピがあります（アバターに登録したことがあります）。元の画像を上書きすると、アバターのビルドのときに色替えがもう一度かかるので、上書きしませんでした。書き出すなら「新規ファイルとして保存」で別のファイルにしてください。"
            : "This texture has a recipe (it has been registered to an avatar non-destructively). Overwriting the original image would recolor it once more when the avatar is built, so it was not overwritten. To export, use \"Save as New File\" to write another file.";
        // ソースが PNG でない（.jpg/.tga 等）ときの上書きは、元ファイルを上書きせず隣に .png を
        // 新規作成する挙動になる。マテリアルは自動で切り替わらない旨を明示して誤解を防ぐ。
        public static string OverwriteNonPngConfirm(string newFileName) => IsJapanese
            ? $"元のテクスチャは PNG ではないため上書きできません。\n代わりに同じ場所へ「{newFileName}」を新規作成します。\nマテリアルの参照は自動で切り替わりません（手動で差し替えてください）。続けますか？"
            : $"The source texture is not a PNG, so it cannot be overwritten.\nInstead, a new file \"{newFileName}\" will be created in the same folder.\nThe material reference will NOT switch automatically (re-assign it manually). Proceed?";

        public static string ZoneDragHandleTooltip => IsJapanese
            ? "ドラッグで並べ替えます。重なった所は、上にあるゾーンだけが色替えします。"
            : "Drag to reorder. Where zones overlap, only the upper one recolors.";
        public static string ZoneHeaderSwatchTooltip => IsJapanese
            ? "左が変えたい色（元の色）、右が変更先の色です。枠だけのときはまだ決めていません。\nカードが設定列に収まらないときは、いま直しているゾーンのカードだけを開きます。ほかのカードはどこかを押すと開きます。"
            : "Left: the color to change (Sample Color). Right: the Target Color. An empty frame means it is not set yet.\nWhen the cards do not fit in this column, only the card of the zone you are working on is expanded. Click anywhere on another card to expand it.";
        // ピンチで拡大できるのは Windows のタッチパッドだけ(ZoomGesture)。
#if UNITY_EDITOR_WIN
        private static string ZoomPinchNote => IsJapanese ? "（タッチパッドはピンチも可）" : " (or pinch on a touchpad)";
#else
        private const string ZoomPinchNote = "";
#endif
        public static string ZoomHint => Keys(IsJapanese
            ? "Ctrl+スクロール" + ZoomPinchNote + "で拡大・縮小します。100% はテクスチャ全体が枠に収まる大きさで、1 画素が見えるところまで拡大できます。拡大中は、スクロールか中ボタンドラッグで表示を動かせます。"
            : "Ctrl+scroll" + ZoomPinchNote + " to zoom. 100% fits the whole texture in the frame; you can zoom in until single pixels are visible. While zoomed in, scroll or middle-drag to move the view.");
        // ── プレビューの見せ方(見出しの並びと、「広げる」の道具) ──
        // どのボタンも、オンのときにもう一度押すと結果だけの表示に戻る（PreviewView.ToggleMode）。
        private static string ModeOffNote => IsJapanese ? "もう一度押すと、結果だけの表示に戻ります。" : "Click again to show only the result.";
        public static string SplitModeTooltip => IsJapanese
            ? "線の左に元、右に結果を表示します。線をドラッグして見比べます。\n" + ModeOffNote
            : "Show the original left of the line and the result right of it. Drag the line to compare.\n" + ModeOffNote;
        public static string SideBySideMode => IsJapanese ? "横並び" : "Side by Side";
        // どちらの画像かの札（前後比較の線の左右と、横並びの 2 枚。線の札に並べて入る長さにする）。
        public static string PreviewBeforeTag => IsJapanese ? "元" : "Old";
        public static string PreviewAfterTag => IsJapanese ? "結果" : "New";
        // 「広げる」の道具の短い名前（全文はツールチップ）。
        public static string SideBySideShort => IsJapanese ? SideBySideMode : "Side";
        public static string DiffModeShort => IsJapanese ? "差分" : "Diff";
        public static string PeekOriginalShort => IsJapanese ? "元" : "Original";
        public static string ExpandPreview => IsJapanese ? "広げる" : "Expand";
        public static string ExpandPreviewTooltip => IsJapanese
            ? "設定の列と上下の帯を隠して、画像をウィンドウいっぱいに広げます。ゾーンの設定と見比べの道具は、画像の上に浮かべて出します"
            : "Hide the settings column and the bars, and fill the window with the image. Zone settings and compare tools float over it";
        public static string CollapsePreview => IsJapanese ? "戻す" : "Back";
        public static string CollapsePreviewTooltip => IsJapanese ? "設定の列と上下の帯を戻します（Esc）" : "Bring back the settings column and the bars (Esc)";
        public static string ZoneRowSelectTooltip => IsJapanese ? "押すと、このゾーンに切り替えます" : "Click to switch to this zone";
        public static string ZoneRowOpenTooltip => IsJapanese ? "押すと、設定を開きます" : "Click to show its settings";
        public static string ZoneRowCloseTooltip => IsJapanese ? "押すと、設定を畳みます" : "Click to hide its settings";

        // ── 仕上がりから選ぶ ──
        public static string CandidatesTitle => IsJapanese ? "仕上がりから選ぶ" : "Pick from Results";
        public static string CandidatesTitleFormat => IsJapanese ? "「{0}」の仕上がりから選ぶ" : "Pick a Result for \"{0}\"";
        public static string CandidatesTooltipFormat => IsJapanese
            ? "押すと、色ごとの仕上がりの列を開閉します。列の色を押すと、「{0}」の変更先になります"
            : "Show or hide results in several colors. Click one to use it as the Target Color of \"{0}\"";
        public static string CandidatesDisabledTooltip => IsJapanese
            ? "ゾーンが無いか、プレビューがまだ出ていないので使えません。設定の列でゾーンを足すと使えます"
            : "Not available without a zone or before the preview appears. Add a zone in the settings column to use this";
        public static string CandidatesTool => IsJapanese ? "仕上がり" : "Pick";
        public static string CandidatesToolTooltip => IsJapanese
            ? "色ごとの仕上がりを画像の下に並べて、そこから変更先を選びます。もう一度押すとしまいます"
            : "Line up results in several colors below the image and pick the Target Color from them. Click again to hide";
        public static string CandidateTooltipFormat => IsJapanese
            ? "「{0}」の変更先を{1}にします（ゾーンがオフならオンにします）"
            : "Set the Target Color of \"{0}\" to {1} (turns the zone on if it is off)";
        // 候補の色の名前（CandidateStrip.Colors と同じ順。一般的な色の名前だけを使う）。
        public static string CandidateColorName(int index) {
            switch (index) {
                case 0: return IsJapanese ? "赤" : "Red";
                case 1: return IsJapanese ? "オレンジ" : "Orange";
                case 2: return IsJapanese ? "黄" : "Yellow";
                case 3: return IsJapanese ? "緑" : "Green";
                case 4: return IsJapanese ? "水色" : "Light Blue";
                case 5: return IsJapanese ? "紫" : "Purple";
                default: return IsJapanese ? "ピンク" : "Pink";
            }
        }

        // ── 上の行の「…」 ──
        public static string MoreMenuTooltip => IsJapanese
            ? "言語の切り替え・編集内容のリセット・クレジット"
            : "Language, reset edits, credits";
        public static string MenuLanguage => IsJapanese ? "言語 (Language)" : "Language";
        public static string MenuReset => IsJapanese ? "編集内容をリセット…" : "Reset Edits…";
        public static string MenuResetNeedsTexture => IsJapanese
            ? "編集内容をリセット（テクスチャを開くと使えます）"
            : "Reset Edits (open a texture to use this)";
        public static string MenuResetDuringJob => IsJapanese
            ? "編集内容をリセット（処理が終わると使えます）"
            : "Reset Edits (available when the current job finishes)";

        // ── 下の帯 ──
        public static string RegisterKeepsOriginalNote => IsJapanese ? "登録しても元の画像は変わりません" : "Registering keeps the original image";
        public static string ExportKeepsOriginalNote => IsJapanese ? "元の画像は残ります" : "The original image is kept";
        public static string ExportOverwritesOriginalNote => IsJapanese ? "元の画像に上書きします" : "Overwrites the original image";

        // プレビューの見出しのズームの表示（操作方法はツールチップ ZoomHint にある。段 6 で、括弧書きの付いた長い表記はやめた）。
        public static string ZoomLabelShort => IsJapanese
            ? "ズーム: {0}%"
            : "Zoom: {0}%";

        public static string ComparisonMode => IsJapanese ? "前後比較" : "Compare";
        public static string DiffMode => IsJapanese ? "差分表示" : "Diff";

        // 実装は Unity 標準 Undo（Undo.PerformUndo）の薄いショートカットで、対象は「直前の操作」。
        // 直前がマスク編集とは限らない（スライダー変更やシーン編集かもしれない）ため、
        // 「マスクを元に戻す」という名前にはしない。その名前だと、マスク以外が巻き戻ったとき、
        // 利用者が予期しない破壊的な結果になる。
        public static string UndoMask => Keys(IsJapanese ? "直前の操作を元に戻す（Ctrl+Z）" : "Undo Last Action (Ctrl+Z)");

        public static string MaskHintPaintOff => IsJapanese
            ? "「塗る」か「消す」を押してから、プレビューをドラッグします。"
            : "Click Paint or Erase, then drag on the preview.";

        public static string GeneratingDetailPreview => IsJapanese ? "⟳ 詳細プレビュー生成中…" : "⟳ Generating detail preview…";

        public static string Presets => IsJapanese ? "プリセット" : "Presets";
        public static string PresetForeignMaskConfirm => Keys(IsJapanese
            ? "このプリセットのマスクは別のテクスチャで作られたものです。読み込むと、今のマスクが置き換わります（塗らない範囲がこのテクスチャの場所に合わないことがあります。Ctrl+Z で戻せます）。\n\nゾーンと加工設定だけ読み込むこともできます。"
            : "This preset's masks were made on another texture. Loading them replaces the current masks (the areas may not fit this texture; Ctrl+Z brings them back).\n\nYou can also load only the zones and processing settings.");
        public static string PresetForeignMaskSkip => IsJapanese ? "マスクは読まない" : "Without Masks";
        public static string PresetForeignMaskApply => IsJapanese ? "マスクも読む" : "Load Masks Too";
        public static string PresetsTooltip => IsJapanese
            ? "ゾーンと加工設定に名前を付けて保存し、ほかのテクスチャでも読み込めます。"
            : "Save the zones and processing settings under a name and load them on other textures.";
        public static string PresetName => IsJapanese ? "プリセット名" : "Preset Name";
        public static string SavePreset => IsJapanese ? "保存" : "Save";
        public static string LoadPreset => IsJapanese ? "読込" : "Load";
        public static string NoPresets => IsJapanese ? "プリセットがありません" : "No presets saved yet";
        public static string ExportJson => IsJapanese ? "JSON 書き出し" : "Export JSON";
        public static string ImportJson => IsJapanese ? "JSON 読み込み" : "Import JSON";
        public static string PresetStorageProject => IsJapanese ? "プロジェクト内" : "In Project";
        public static string PresetStorageUser => IsJapanese ? "全プロジェクト共通" : "All Projects";
        public static string PresetSaveDestination => IsJapanese ? "保存先" : "Save To";
        public static string PresetSaveDestinationTooltip => IsJapanese
            ? "「保存」でプリセットを書き込む場所です。一覧には両方の場所のプリセットが出ます"
            : "Where Save writes the preset. The list shows presets from both places.";
        public static string PresetGroupProject => IsJapanese ? "このプロジェクト" : "This Project";
        public static string PresetGroupProjectTooltip => IsJapanese
            ? "このプロジェクトの Assets/Iroca/Presets にあるプリセットです。このプロジェクトでだけ使えます"
            : "Presets in this project's Assets/Iroca/Presets. Available only in this project.";
        public static string PresetGroupUser => IsJapanese ? "全プロジェクト共通" : "All Projects";
        public static string PresetGroupUserTooltip => IsJapanese
            ? "OS のユーザーフォルダにあるプリセットです。この PC のどのプロジェクトでも使えます"
            : "Presets in the OS user folder. Available in every project on this PC.";
        public static string PresetGroupEmpty => IsJapanese ? "なし" : "None";
        public static string PresetForThisTexture => IsJapanese ? "このテクスチャ" : "This Texture";
        public static string PresetForThisTextureTooltip => IsJapanese
            ? "いま開いているテクスチャで作ったプリセットです。マスクも同じ場所にそのまま合います"
            : "Made on the texture that is open now. Its masks fit this texture as they are.";
        public static string DeletePresetConfirm(string name) => IsJapanese
            ? $"プリセット「{name}」を削除しますか？"
            : $"Delete preset '{name}'?";
        public static string PresetOverwriteConfirm(string name) => IsJapanese
            ? $"プリセット「{name}」は既に存在します。上書きしますか？"
            : $"Preset '{name}' already exists. Overwrite?";

        public static string PresetSaved => IsJapanese ? "プリセットを保存しました" : "Preset saved";
        public static string PresetSaveFailed => IsJapanese ? "プリセットの保存に失敗しました" : "Failed to save preset";
        public static string PresetJsonExportedFormat => IsJapanese ? "JSON を書き出しました: {0}" : "Exported JSON: {0}";
        public static string PresetJsonExportFailed => IsJapanese ? "JSON の書き出しに失敗しました" : "Failed to export JSON";
        public static string PresetLoaded => Keys(IsJapanese ? "プリセットを読み込みました（Ctrl+Z で戻せます）" : "Preset loaded (Ctrl+Z to undo)");
        public static string NotifyZoneRemovedFormat => Keys(IsJapanese
            ? "ゾーン「{0}」を消しました（Ctrl+Z で戻せます）" : "Removed zone \"{0}\" (Ctrl+Z to undo)");
        public static string PresetLoadFailed => IsJapanese ? "プリセットの読み込みに失敗しました" : "Failed to load preset";
        public static string PresetDeleted => IsJapanese ? "プリセットを削除しました" : "Preset deleted";
        public static string PresetDeleteFailed => IsJapanese ? "プリセットの削除に失敗しました" : "Failed to delete preset";
        public static string ExportCannotOverwritePackage => IsJapanese
            ? "パッケージの中のテクスチャは上書きできません。「新規ファイルとして保存」を選んでください（Assets の下に書き出します）。"
            : "A texture inside a package cannot be overwritten. Choose to save as a new file (it is written under Assets).";
        // {0} = OS の理由。
        public static string ExportSourceReadFailedFormat => IsJapanese
            ? "元の画像を読めませんでした（{0}）。ほかのソフトで開いていれば閉じ、同期サービスのオンライン専用ファイルならこの PC に保存してから、もう一度試してください。"
            : "The source image could not be read ({0}). If another app has it open, close it; if it is an online-only file of a sync service, keep it on this PC; then try again.";
        public static string EditSaveFailed => IsJapanese ? "編集内容の保存に失敗しました" : "Failed to save your edits";
        // ウィンドウの上の帯。保存の失敗は Console だけでは気づけない。
        public static string EditSaveFailedBanner => IsJapanese
            ? "編集内容をファイルに保存できていません。ディスクの空きと、プロジェクトの UserSettings フォルダの権限を確かめてください（直れば次の保存で書き込みます）。ウィンドウか Unity を閉じる・テクスチャを切り替えると、保存していない編集は消えます（その前に確かめます）。"
            : "Your edits could not be saved to a file. Check the free disk space and the permissions of the project's UserSettings folder (they are written at the next save once fixed). Edits that are not saved are lost when you close the window or Unity, or switch textures (you are asked first).";
        // 保存に失敗したままウィンドウを閉じるときの、Unity 標準の確認(保存/破棄/キャンセル)の文。
        public static string EditSaveFailedCloseMessage => Keys(IsJapanese
            ? "いろか: 編集内容をファイルに保存できていません。「保存」でもう一度保存を試します（失敗したら閉じません）。「破棄」で閉じると、保存していない編集は消え、Ctrl+Z でも戻せません。"
            : "Iroca: Your edits could not be saved to a file. Choose Save to try again (the window stays open if it fails). If you discard, the unsaved edits are lost and cannot be undone.");
        // 保存に失敗したままテクスチャを切り替えるときの確認。{0} = 今のテクスチャの名前。
        public static string SwitchAfterSaveFailedFormat => Keys(IsJapanese
            ? "「{0}」の編集内容をファイルに保存できませんでした（ほかのソフトが使っている・ディスクの空きが無いなど）。保存せずに切り替えると、その編集は Ctrl+Z で戻ったときにしか残らず、ウィンドウか Unity を閉じると消えます。"
            : "The edits of '{0}' could not be saved to a file (another app may be using it, or the disk may be full). If you switch without saving, they remain only in Ctrl+Z, and are lost when the window or Unity closes.");
        public static string Retry => IsJapanese ? "再試行" : "Retry";

        // ウィンドウへのドラッグ＆ドロップ(テクスチャ・アバターの FBX / Prefab)。{0} = 今開いているテクスチャ、{1} = 落とされたテクスチャ。
        public static string DropSwitchConfirmFormat => IsJapanese
            ? "「{0}」を開いています。「{1}」に切り替えますか？\n「{0}」の編集内容は保存され、また開くと戻ります。"
            : "'{0}' is open. Switch to '{1}'?\nThe edits of '{0}' are saved and come back when you open it again.";
        public static string DropSwitch => IsJapanese ? "切り替える" : "Switch";
        public static string DropMeshNeedsTexture => IsJapanese
            ? "先にテクスチャを開いてください（メッシュはテクスチャごとに探します）"
            : "Open a texture first (meshes are matched per texture)";
        // Unity の外(エクスプローラーなど)から画像ファイルを落としたとき。
        public static string DropExternalImage => IsJapanese
            ? "画像ファイルは直接開けません。Unity の Project ウィンドウに入れてから、そこからここへドラッグしてください"
            : "Image files cannot be opened directly. Add the file to Unity's Project window, then drag it here from there";
        public static string SwitchWithoutSaving => IsJapanese ? "保存せずに切り替える" : "Switch Without Saving";
        public static string EditLoadFailedBanner => IsJapanese
            ? "保存してあった編集内容のファイルを読めなかったので、読めた分だけで開いています（ほかのソフトが使っていた・壊れているなど）。元のファイルは残してあり、上書きするときは .bak に残します（場所: プロジェクトの UserSettings/Iroca）。読めるようになっていれば、テクスチャを選び直すと読み込めます。"
            : "A saved file with your edits could not be read, so this opened with only what could be read (another program may have had it open, or it may be broken). The file is kept, and a .bak copy is made before it is overwritten (under UserSettings/Iroca in the project). If it becomes readable, select the texture again to load it.";

        public static string ResetSession => IsJapanese ? "リセット" : "Reset";
        public static string DisabledDuringJob => IsJapanese
            ? "処理の途中なので使えません。終わるまで待つか、下の帯のボタンで止めてください。"
            : "Not available while processing. Wait until it finishes, or stop it with the button in the bar at the bottom.";
        // マスク編集ウィンドウ用。止める帯はいろかのウィンドウにしか無い(ボタンの名前は処理によって違うので書かない)。
        public static string BrushPaletteDisabledDuringJob => IsJapanese
            ? "処理の途中なので使えません。終わるまで待つか、いろかのウィンドウの下端の帯で止めてください。"
            : "Not available while processing. Wait until it finishes, or stop it in the bar at the bottom of the Iroca window.";
        public static string ExportDisabledNoTexture => IsJapanese
            ? "テクスチャを開いていないので使えません。上のテクスチャの欄で選んでください。"
            : "Not available because no texture is open. Pick one in the texture field above.";
        public static string FileNameDisabledTooltip => IsJapanese
            ? "「新規ファイルとして保存」がオフなので、名前は付けられません（元のテクスチャと同じ名前で保存します）。名前を付けて保存するときは、上の「新規ファイルとして保存」をオンにしてください。"
            : "\"Save as New File\" is off, so a name cannot be set (it is saved under the original texture's name). To save under a name, turn on \"Save as New File\" above.";
        public static string RevealInProjectDisabledTooltip => IsJapanese
            ? "表示できる保存済みのテクスチャがありません。「適用して保存」で保存すると使えます。"
            : "There is no saved texture to show. Save with \"Apply & Save\" to use this.";
        // 「Project で表示」を押したが、書き出したファイルが無くなっていたとき。
        public static string RevealInProjectMissing => IsJapanese
            ? "書き出したファイルが見つかりません（消したか、移動した可能性があります）"
            : "The exported file was not found (it may have been deleted or moved).";
        // テクスチャを開く前のウィンドウの見出し(その下に WorkflowHint の手順を出す)。
        public static string EmptyStateTitle => IsJapanese
            ? "いろかは、アバターのテクスチャの色を、塗った陰影を残したまま替えます。まず、色を替えたいテクスチャを選んでください。"
            : "Iroca changes the colors of an avatar texture while keeping its shading. Start by picking the texture to recolor.";
        // ウィンドウの見た目(USS)のファイルが見つからないとき(Console に 1 回だけ出す)。
        internal static string StyleSheetMissing(string file) => IsJapanese
            ? $"いろかのウィンドウの見た目のファイル（{file}）が見つからないため、既定の見た目で表示しています。いろかの入れ方が崩れているかもしれません。VCC か ALCOM でいろかを入れ直してください。"
            : $"The Iroca window style file ({file}) was not found, so the window uses the default look. The Iroca installation may be broken. Reinstall Iroca with VCC or ALCOM.";
        public static string ResetSessionConfirm => Keys(IsJapanese
            ? "今のテクスチャのゾーン・色・加工設定・マスクをすべて消して、最初の状態に戻します。よろしいですか？\n（Ctrl+Z で戻せます）"
            : "This clears all zones, colors, processing settings and masks for the current texture. Continue?\n(You can undo this.)");
        // リセットの確認に、レシピに結び付いているときだけ足す。{0} = レシピの名前。
        public static string ResetSessionBoundRecipeFormat => Keys(IsJapanese
            ? "レシピ「{0}」に結び付いています。登録したアバターの色替えも消えます（ウィンドウか Unity を閉じるまで Ctrl+Z で戻せます）。"
            : "This texture is linked to the recipe '{0}'. The recoloring of the avatars it is registered to is cleared too (you can undo this with Ctrl+Z until the window or Unity closes).");

        // 一括書き出しの計画(ExportPipeline.PlanBatch)が見つけた、書き出し先の重なりの 1 行ずつ(ExportPipeline.DescribeConflicts)。
        // 一括適用の画面は外してあり、いまは使う画面が無い。
        public static string BatchSharedOutput(string sources, string output) => IsJapanese
            ? $"・{sources} は、どれも {output} に書き出します"
            : $"- {sources} would all be written to {output}";
        public static string BatchOutputIsSource(string source, string output) => IsJapanese
            ? $"・{source} の書き出し先 {output} は、一覧にある別のテクスチャの元です（先に書くと、色替えした後の画像をもう一度色替えします）"
            : $"- The output of {source} ({output}) is the source of another texture in the list (it would be recolored twice)";

        public static string ZoneEnabledTooltip => IsJapanese
            ? "このゾーンを有効/無効にします"
            : "Enable or disable this zone.";
        public static string ZoneNameTooltip => IsJapanese
            ? "ゾーンの識別名（処理には影響しません）"
            : "Zone name for identification (does not affect processing).";
        public static string RemoveZoneTooltip => IsJapanese
            ? "このゾーンを消します"
            : "Remove this zone.";
        public static string SampleColorTooltip => IsJapanese
            ? "選択する基準色。右の「スポイト」を押してプレビューをクリックすると、テクスチャの色を正確に取れます"
            : "Reference color for selection. Press Eyedropper next to it and click the preview to sample the exact texture color.";
        public static string SampleColorMaterialTooltip => IsJapanese
            ? "塗る布や部品を決める色。右の「スポイト」を押してプレビューをクリックすると、その場所の布や部品を選びます"
            : "The color that decides which cloth or part is painted. Press Eyedropper next to it and click the preview to select the cloth or part there.";
        public static string ToleranceTooltip => IsJapanese
            ? "色の許容範囲。値が大きいほど基準色から離れた色も選択されます（0〜1）"
            : "Color matching tolerance. Higher values select colors further from the sample (0-1).";
        // 新しい選び方のゾーンのツールチップ(…MaterialTooltip)。画素の色の近さでなく、クリックした布や部品を選ぶので、説明が変わる。
        public static string ToleranceMaterialTooltip => IsJapanese
            ? "塗る範囲の広さ（0〜1）。下げると、選んだ部分のうち、クリックした色から遠い色の部分が外れます。上げると、同じ布や部品の、外れていた部分が加わります"
            : "How much of the clicked cloth or part is painted (0-1). Lower it to drop the areas whose color is furthest from the clicked color; raise it to add areas of the same cloth or part that were left out.";
        public static string TargetColorTooltip => IsJapanese
            ? "色替え後の色。選んだ部分がこの色になります"
            : "The new color. The selected area is recolored to this color.";

        public static string BrushSizeTooltip => IsJapanese
            ? "ブラシの半径。画面上の大きさは拡大しても変わらないので、細かく塗るときはプレビューを拡大します（拡大して小さいブラシにすると 1 画素ずつ塗れます）。"
            : "Brush radius. It keeps its size on screen when you zoom, so zoom in to paint finer detail (zoom in with a small brush to paint single pixels).";
        public static string ExcludeTooltip => IsJapanese
            ? "除外マスクを編集対象にします（赤系の表示）\n塗った領域は色が合っていても色替えされません"
            : "Edit the exclusion mask (shown in red)\nPainted areas are never recolored, even if their color matches.";
        public static string IncludeLayerTooltip => IsJapanese
            ? "「含める」マスクを編集します（緑で表示）\n塗った所は、色が合わなくても必ず色替えされます（色で拾えなかった所を足すとき）\n共通マスクには「含める」はありません（どのゾーンの色にするか決まらないため）"
            : "Edit the Include mask (shown in green)\nPainted areas are always recolored, even if the color does not match (use it to add areas the color match missed)\nThe common mask has no Include (there would be no way to know which zone's color to use).";
        // 「含める」を押せないとき(編集対象が全ゾーン共通のマスク)。
        public static string IncludeLayerDisabledCommon => IsJapanese
            ? "全ゾーン共通のマスクには「含める」がありません（どのゾーンの色にするか決まらないため）。上の「編集対象」でゾーンを選ぶと使えます。"
            : "The common mask has no Include (there would be no way to know which zone's color to use). Pick a zone in \"Edit Target\" above to use this.";
        public static string ClearMaskTooltip => IsJapanese
            ? "いま「編集対象」と「マスクの種類」に選ばれているマスク 1 枚を、まるごと消します。\nほかのマスクはそのまま残ります。"
            : "Erases only the mask currently selected by \"Edit Target\" and \"Mask Type\".\nOther masks are left untouched.";
        // 「マスクを消す」を押せないとき(選んでいるマスクに塗った所が無い)。
        public static string ClearMaskDisabledEmpty => IsJapanese
            ? "このマスクには、まだ塗った所がありません。塗ると消せるようになります。\n別のマスクを消すときは、上の「編集対象」と「マスクの種類」で選びます。"
            : "Nothing is painted on this mask yet. You can clear it once you paint something.\nTo clear another mask, pick it with \"Edit Target\" and \"Mask Type\" above.";
        public static string UndoMaskTooltip => Keys(IsJapanese
            ? "直前の操作を 1 ステップ前に戻します（Unity 標準の Ctrl+Z と同じ）。"
              + "マスク専用ではないため、直前がマスク以外の操作ならそちらが戻ります"
            : "Undo the last action, same as Unity's Ctrl+Z. This is not mask-specific: "
              + "if your last action was not a mask edit, that action is undone instead.");

        public static string MaskEditOpen => IsJapanese ? "マスクを編集…" : "Edit Masks…";
        public static string MaskEditOpenTooltip => IsJapanese
            ? "マスク編集ウィンドウを開いて、塗れる状態にします\n編集するゾーン・マスクの種類（除外/含める）・塗る/消すは、そのウィンドウで切り替えます\nウィンドウを閉じると編集は終わります"
            : "Opens the mask editing window, ready to paint\nSwitch the zone, the mask type (Exclude/Include) and Paint/Erase in that window\nClosing the window ends mask editing.";
        public static string MaskEditWindowTitle => IsJapanese ? "いろか マスク編集" : "Iroca Masks";
        public static string MaskCurrentTargetFormat => IsJapanese
            ? "編集対象: {0} / {1}" : "Edit target: {0} / {1}";
        public static string MaskCurrentTargetTooltip => IsJapanese
            ? "「マスクを編集…」で開くウィンドウが、いまどのマスクを対象にしているかの表示です\n切り替えはそのウィンドウの「編集対象」「マスクの種類」で行います"
            : "Shows which mask the editing window currently targets\nSwitch it with \"Edit Target\" and \"Mask Type\" in that window.";
        // {0} = 対象(ゾーンの名前か共通)、{1} = 種類(除外 / 含める)。長い名前は末尾を省略するので、種類を先に書く。
        public static string ClearMaskTargetFormat => IsJapanese
            ? "{1}マスクを消す（{0}）" : "Clear {1} Mask ({0})";
        public static string BrushPaletteNoHost => IsJapanese
            ? "いろかウィンドウが開いていません。"
            : "The Iroca window is not open.";
        public static string OpenIrocaWindow => IsJapanese ? "いろかを開く" : "Open Iroca";
        public static string OpenIrocaWindowTooltip => IsJapanese
            ? "いろか本体ウィンドウを開きます"
            : "Opens the main Iroca window.";

        public static string AiSuggest => IsJapanese ? "AI マスク提案（実験的）" : "AI Mask Suggestion (Experimental)";
        public static string AiSuggestInstallSentis => IsJapanese ? "AI 機能を有効化（Sentis を導入）" : "Enable AI Feature (Install Sentis)";
        // AI の準備を求めるダイアログ(MaskSuggestSetupPrompt。自動調整を押したのに AI が無いときに出る)。
        public static string AiSetupTitle => IsJapanese ? "いろか — AI の準備" : "Iroca — AI Setup";
        public static string AiSetupSentisBody => IsJapanese
            ? "自動調整と AI マスク提案には、Unity Sentis {0} と AI モデル（約 44 MB）が必要です。\n\n今すぐ Sentis を Package Manager から導入しますか？\n導入後に Unity が再コンパイルし、続けて AI モデルのダウンロードを案内します。\nSentis と一緒に、VRChat SDK も使う Burst と Collections が新しい版に上がります。Unity から再起動の案内が出たら、再起動してください。\n\n「あとで」を選ぶと自動調整は使えません（ウィンドウ上部の案内からいつでも導入できます）。"
            : "Auto-tune and AI Mask Suggestion require Unity Sentis {0} and the AI models (about 44 MB).\n\nInstall Sentis via the Package Manager now?\nUnity will recompile, then you will be asked to download the models.\nBurst and Collections, which the VRChat SDK also uses, are updated to newer versions along with Sentis. If Unity asks you to restart, please do.\n\nIf you choose \u201cLater\u201d, Auto-tune stays unavailable (you can install any time from the notice at the top of the window).";
        public static string AiSetupModelBody => IsJapanese
            ? "自動調整と AI マスク提案に必要な AI モデル（MobileSAM、約 44 MB）をダウンロードします。\n\n保存先: {0}\n取得元: {1}\n\n「あとで」を選ぶと自動調整は使えません（ウィンドウ上部の案内からいつでもダウンロードできます）。"
            : "Download the AI models (MobileSAM, about 44 MB) required by Auto-tune and AI Mask Suggestion.\n\nSave to: {0}\nSource: {1}\n\nIf you choose \u201cLater\u201d, Auto-tune stays unavailable (you can download any time from the notice at the top of the window).";
        public static string AiSetupInstall => IsJapanese ? "導入する" : "Install";
        public static string AiSetupDownload => IsJapanese ? "ダウンロード" : "Download";
        public static string AiSetupLater => IsJapanese ? "あとで" : "Later";
        public static string AiSuggestInstallSentisTooltip => IsJapanese
            ? "Unity Package Manager 経由で {0}（バージョン {1}）を導入します\n導入後 Unity が自動で再コンパイルし、続けて AI モデルのダウンロードを案内します\n一緒に、VRChat SDK も使う Burst と Collections が新しい版に上がります（Unity から再起動の案内が出ることがあります）\n（Package Manager から手動で「Add package by name」しても同じです）"
            : "Installs {0} (version {1}) via the Unity Package Manager.\nUnity recompiles automatically afterward, then you will be asked to download the AI models.\nBurst and Collections, which the VRChat SDK also uses, are updated to newer versions along with it (Unity may ask you to restart).\n(Equivalent to adding it manually via 'Add package by name'.)";
        public static string AiSuggestInstalling => IsJapanese
            ? "Sentis を導入中… 完了すると Unity が自動で再コンパイルします。"
            : "Installing Sentis… Unity will recompile automatically when it finishes.";
        public static string AiSuggestSentisVersionReplace => IsJapanese
            ? "このプロジェクトには Sentis {0} が導入済みですが、AI マスク提案は {1} でのみ動作確認しています。\n下のボタンを押すと {1} に差し替わります。他のツールが Sentis {0} を使っている場合は、そちらへの影響をご確認ください。"
            : "Sentis {0} is already installed in this project, but AI mask suggestion is verified only with {1}.\nThe button below will replace it with {1}. If another tool depends on Sentis {0}, please check the impact on it first.";
        public static string AiSuggestReplaceSentis => IsJapanese ? "AI 機能を有効化（Sentis を {0} に差し替え）" : "Enable AI Feature (Replace Sentis with {0})";
        // .onnx を取り込む別のパッケージ（Barracuda など）が入っているとき。Unity は 1 つの拡張子を受け持つインポーターが
        // 2 つあると両方とも使わなくなるので、Sentis を足すと両方の AI が動かなくなる（MaskSuggestInstall.OnnxImporterConflicts）。
        public static string AiSuggestOnnxConflict => IsJapanese
            ? "このプロジェクトには、.onnx ファイルを取り込む別のパッケージ（{0}）が入っています。Sentis を導入すると .onnx の取り込みがぶつかり、そのパッケージの AI モデルも、いろかの AI も使えなくなります。"
            : "This project already has another package that imports .onnx files ({0}). Installing Sentis makes the two .onnx importers conflict, and neither that package's AI models nor Iroca's AI will work.";
        public static string AiSetupOnnxConflictBody => IsJapanese
            ? "自動調整と AI マスク提案には Unity Sentis {1} が必要ですが、このプロジェクトには .onnx ファイルを取り込む別のパッケージ（{0}）が入っています。Sentis を導入すると .onnx の取り込みがぶつかり、そのパッケージの AI モデルも、いろかの AI も使えなくなります。\n\nそのパッケージを使っていなければ、Package Manager で外してから導入してください。導入した後でも、Sentis を外せば元に戻ります。\n\nそれでも導入しますか？"
            : "Auto-tune and AI Mask Suggestion need Unity Sentis {1}, but this project already has another package that imports .onnx files ({0}). Installing Sentis makes the two .onnx importers conflict, and neither that package's AI models nor Iroca's AI will work.\n\nIf you do not use that package, remove it in the Package Manager before installing. Removing Sentis afterwards also restores it.\n\nInstall anyway?";
        // Sentis を入れた後で、.onnx を取り込む別のパッケージが入った(または「それでも導入する」を選んだ)とき。モデルの変換
        // (.onnx の取り込み)が失敗するので、モデルのファイルの異常と案内すると、取り直しても直らない。
        public static string AiSuggestOnnxConflictBlocksModel => IsJapanese
            ? "このプロジェクトには、.onnx ファイルを取り込むパッケージが 2 つ以上入っています（Sentis のほかに {0}）。Unity はこのとき .onnx をどのパッケージでも取り込まなくなるので、いろかは AI のモデルを読み込めません（モデルのファイルは壊れていません。取り直しても直りません）。\n{0} を使っていなければ、Package Manager で外してください。使っている場合は、いろかの AI（自動調整・AI マスク提案）と同時には使えません。"
            : "This project has more than one package that imports .onnx files (Sentis and {0}). Unity then imports .onnx files with none of them, so Iroca cannot load its AI models (the model files are not broken, and downloading them again does not help).\nIf you do not use {0}, remove it in the Package Manager. If you do, it cannot be used together with Iroca's AI (auto-tune and AI Mask Suggestion).";
        public static string AiSetupDontInstall => IsJapanese ? "導入しない" : "Don't Install";
        public static string AiSetupInstallAnyway => IsJapanese ? "それでも導入する" : "Install Anyway";
        public static string AiOnnxConflictSeparator => IsJapanese ? "、" : ", ";
        public static string AiSuggestInstallFailed => IsJapanese
            ? "Sentis の導入に失敗しました: {0}\nPackage Manager から手動で「com.unity.sentis」を追加することもできます（手順はマニュアル参照）。"
            : "Failed to install Sentis: {0}\nYou can also add 'com.unity.sentis' manually via the Package Manager (see the manual).";
        public static string AiSuggestRestartRecommended => IsJapanese
            ? "AI 機能を導入しました。Unity を再起動すると確実に使えます（再起動しないと、まれに最初だけ AI が動かないことがあります）。"
            : "The AI feature is installed. Restart Unity to make sure it works (without a restart, the AI occasionally does not run the first time).";
        public static string AiSuggestRestartNow => IsJapanese ? "Unity を再起動" : "Restart Unity";
        public static string AiSuggestRestartNowTooltip => IsJapanese
            ? "現在のプロジェクトを開き直して Unity を再起動します（未保存の変更は先に保存してください）"
            : "Reopens the current project to restart Unity (save any unsaved changes first).";
        public static string AiSuggestRestartLater => IsJapanese ? "あとで" : "Later";
        public static string AiSuggestRestartLaterTooltip => IsJapanese
            ? "この案内を閉じます（このまま使えることが多いですが、AI が動かないときは Unity を再起動してください）"
            : "Dismiss this notice (it usually works as-is; if the AI doesn't run, restart Unity).";
        public static string AiSuggestLoadingModel => IsJapanese ? "モデルを読み込み中…" : "Loading model…";
        public static string AiSuggestEncoding => IsJapanese ? "画像を解析中…" : "Analyzing image…";
        public static string AiSuggestDecoding => IsJapanese ? "提案を生成中…" : "Generating proposal…";
        // 状態の文のすぐ後ろへ続ける(英語は空白で始める)。狭い帯の 1 行に入れるので短くし、説明はツールチップに出す。
        public static string AiSuggestPendingClicksFormat => IsJapanese
            ? "（待ち {0} 件）"
            : " ({0} queued)";
        public static string AiSuggestPendingClicksTooltip => IsJapanese
            ? "AI が処理しています。「待ち」はこれから反映する右クリックの数で、押した順に反映します"
            : "The AI is working. \"queued\" is the number of right-clicks still to be applied; they are applied in order.";
        public static string AiSuggestOpenModelFolder => IsJapanese ? "モデルフォルダを開く" : "Open Model Folder";
        public static string AiSuggestOpenModelFolderTooltip => IsJapanese
            ? "モデルファイル（.onnx）を配置するフォルダをエクスプローラーで開きます"
            : "Open the folder where the model files (.onnx) should be placed.";
        public static string AiSuggestDownload => IsJapanese ? "モデルをダウンロード" : "Download Models";
        public static string AiSuggestDownloadTooltip => IsJapanese
            ? "MobileSAM の AI モデル 2 ファイル（合計約 44 MB、Apache-2.0 ライセンス）を\n{0}\nからダウンロードし、モデルフォルダへ自動配置します（sha256 検証つき。ライセンスの全文と NOTICE も一緒に置きます）"
            : "Download the two MobileSAM model files (about 44 MB total, Apache-2.0 license) from\n{0}\nand place them into the model folder automatically (with sha256 verification, together with the license text and NOTICE).";
        // Unity の Background Tasks のウィンドウとステータスバーに出す名前(BackgroundProgress)。
        public static string ProgressExportName => IsJapanese ? "いろか: テクスチャの書き出し" : "Iroca: Export Texture";
        public static string ProgressModelDownloadName => IsJapanese ? "いろか: AI モデルのダウンロード" : "Iroca: Download AI Models";
        public static string ProgressScenePreviewName => IsJapanese ? "いろか: シーンの色替えを準備中" : "Iroca: Preparing Scene Preview";
        // 再生・アップロードで色替えを計算する間の進み具合の窓。
        public static string ProgressBuildTitle => IsJapanese ? "いろか" : "Iroca";
        public static string ProgressBuildRecolorFormat => IsJapanese ? "「{0}」を色替え中…" : "Recoloring \"{0}\"…";
        public static string AiSuggestDownloading => IsJapanese ? "モデルをダウンロード中…" : "Downloading models…";
        public static string AiSuggestDownloadCancel => IsJapanese ? "中止" : "Cancel";
        public static string AiSuggestDownloadCancelTooltip => IsJapanese
            ? "ダウンロードを中止します（ダウンロード済みの部分ファイルは削除されます）"
            : "Cancel the download (partially downloaded files are deleted).";
        public static string AiSuggestDownloadFailed => IsJapanese
            ? "ダウンロードに失敗しました: {0}\n手動でダウンロードしてモデルフォルダへ配置することもできます（手順はマニュアル参照）"
            : "Download failed: {0}\nYou can also download manually and place the files into the model folder (see the manual).";
        public static string AiSuggestAreaWarning => Keys(IsJapanese
            ? "直前のクリックが背景まで広がった可能性があります。Ctrl+Z で戻して、右クリックの「小さめの部分で」から選び直すか、パーツのより内側を右クリックし直してください。"
            : "The last click may have spread into the background. Undo with Ctrl+Z, then choose from \"As a Smaller Part\" in the right-click menu, or right-click again further inside the part.");
        public static string AiSuggestEmptyCommit => IsJapanese
            ? "直前のクリックではマスクが変わりませんでした（その部分はすでにそうなっています）。"
            : "The last click did not change the mask (that part was already that way).";
        public static string AiSuggestEmptyProposal => IsJapanese
            ? "AI が領域を返しませんでした。別の場所を右クリックするか、右クリックの「小さめの部分で」「大きめの部分で」も試してください。\nどこを右クリックしても同じ場合は、内部コンパイル（Burst）の初期化に失敗している可能性があります。Unity を再起動すると直ります。"
            : "The AI returned no region. Try right-clicking elsewhere, or try \"As a Smaller Part\" / \"As a Larger Part\" in the right-click menu.\nIf every click behaves this way, the internal compiler (Burst) may have failed to initialize — restarting Unity fixes it.";
        // 右クリックの AI 提案の結果をウィンドウの通知で知らせる(マスク編集ウィンドウを閉じていても気づけるように)。英語の例外の文は入れない。
        public static string NotifyAiSuggestFailed => IsJapanese
            ? "AI 提案に失敗しました（マスクは変わっていません）。右クリックからもう一度選ぶとやり直します。直らないときは Unity を再起動してください（詳しくはマスク編集ウィンドウ）"
            : "The AI suggestion failed (the mask is unchanged). Choose it again from the right-click menu to retry. If it keeps failing, restart Unity (details in the mask editing window).";
        public static string NotifyAiSuggestNotReceived => IsJapanese
            ? "AI 提案を受け取れませんでした（マスクは変わっていません）。右クリックからもう一度選んでください"
            : "The AI suggestion did not arrive (the mask is unchanged). Choose it again from the right-click menu.";
        // 何をしたかの知らせに続けて出す(背景まで広がったかもしれないとき)。
        public static string NotifyAiSuggestSpread => Keys(IsJapanese
            ? "背景まで広がったかもしれません。広すぎるときは戻して、右クリックの「小さめの部分で」から選び直してください"
            : "It may have spread into the background. If so, undo and choose from \"As a Smaller Part\" in the right-click menu");
        // 「元に戻す」「やり直す」で、待っていた右クリックを取り消したとき。{0} = 件数。
        public static string NotifyAiSuggestDroppedFormat => IsJapanese
            ? "待っていた AI 提案 {0} 件を取り消しました。要るときは、もう一度右クリックから選んでください"
            : "Waiting AI suggestions canceled: {0}. Choose them again from the right-click menu if you still need them";
        public static string NotifyAiSuggestEmpty => IsJapanese
            ? "AI がこの場所で部分を見つけられませんでした（マスクは変わっていません）。別の場所か、右クリックの「小さめの部分で」「大きめの部分で」を試してください"
            : "The AI found no part at this spot (the mask is unchanged). Try another spot, or \"As a Smaller Part\" / \"As a Larger Part\" in the right-click menu.";
        public static string AiSuggestBurstFailed => IsJapanese
            ? "この Unity では内部コンパイル（Burst）が失敗しているため、AI が部分を見分けられず、右クリックしてもマスクが変わりません。Unity を再起動すると直ります。"
            : "The internal compiler (Burst) failed in this Unity session, so the AI cannot find regions and right-clicks won't change the mask. Restarting Unity fixes it.";
        public static string AiSuggestErrorRestartHint => IsJapanese
            ? "推論エンジンの初期化に失敗している可能性があります（Unity 起動時の Burst コンパイル失敗など）。Unity を再起動すると直ることが多いです。プレビューの右クリックからもう一度選ぶと、準備をやり直します。"
            : "The inference engine may have failed to initialize (e.g. a Burst compile failure at Unity startup). Restarting Unity usually fixes it. Choosing an item from the preview's right-click menu again retries the setup.";
        // モデルのファイルを読めなかったとき(ONNX の取り込みの失敗・ファイルの欠け)。原因が分かっているので、
        // 再起動の案内(AiSuggestErrorRestartHint)は出さず、取り直しだけを案内する。
        public static string AiSuggestModelFileErrorHint => IsJapanese
            ? "AI モデルのファイルを読めませんでした。「モデルを確認して取り直す」を押すと、ファイルを確かめて、壊れていれば取り直します。"
            : "The AI model files could not be read. Click \"Check and Re-download Models\" to check the files and download them again if they are broken.";
        // 理由が返ってこなかった失敗(Package Manager・推論)。
        public static string AiUnknownError => IsJapanese ? "不明なエラー" : "unknown error";
        public static string AiSuggestRecheckModels => IsJapanese ? "モデルを確認して取り直す" : "Check and Re-download Models";
        public static string AiSuggestRecheckModelsTooltip => IsJapanese
            ? "置いてあるモデル 2 ファイルを配布物と照合し（sha256）、壊れていたり別物だったりしたら取り直します\n一致していれば取り直さず、その旨を表示します"
            : "Compare the two model files with the released ones (sha256) and re-download them if they are broken or different\nIf they match, nothing is downloaded and a note is shown.";
        public static string AiSuggestModelsVerifiedOk => IsJapanese
            ? "モデルファイルは配布物と一致しています。原因はモデル以外です（多くは Unity の再起動で直ります）。"
            : "The model files match the released ones, so the cause is elsewhere (restarting Unity usually fixes it).";
        public static string AiSuggestGranularity => IsJapanese ? "提案の粒度" : "Granularity";
        public static string AiSuggestGranularityTooltip => IsJapanese
            ? "AI はクリック 1 点に対して粒度の違う候補（模様・パーツ・全体）を同時に推定します\n右クリックの「ここも塗る」などがどの候補を使うかを、ここで選びます（次のクリックから適用）\n1 回だけ変えるときは、右クリックの「小さめの部分で」「大きめの部分で」から選べます"
            : "The AI estimates candidates of different granularity (pattern / part / whole) for one click.\nChoose which candidate \"Paint Here Too\" and the other right-click items use (applies from the next click).\nTo change it for one click only, use \"As a Smaller Part\" / \"As a Larger Part\" in the right-click menu.";
        public static string AiSuggestGranularityAuto => IsJapanese ? "自動" : "Auto";
        public static string AiSuggestGranularityAutoTooltip => IsJapanese
            ? "輪郭がはっきりした候補のうち、最も大きいものを採用します（既定）"
            : "Use the largest candidate among those with a crisp outline (default).";
        public static string AiSuggestGranularityFine => IsJapanese ? "小さめ" : "Fine";
        public static string AiSuggestGranularityFineTooltip => IsJapanese
            ? "輪郭がはっきりした候補のうち、最も小さいものを採用します。模様や小さなパーツ（例: バンダナの三角模様）だけを選びたいときに"
            : "Use the smallest candidate among those with a crisp outline. For selecting patterns or small pieces only.";
        public static string AiSuggestGranularityCoarse => IsJapanese ? "大きめ" : "Coarse";
        public static string AiSuggestGranularityCoarseTooltip => IsJapanese
            ? "輪郭のはっきりさを問わず、最も大きい候補を採用します。「自動」で足りないときに（周囲を巻き込むこともあります）"
            : "Use the largest candidate regardless of outline crispness. When Auto is not enough (may spill into surroundings).";
        public static string AiSuggestNoZoneWarning => IsJapanese
            ? "有効なゾーンがまだありません。マスクはゾーンの色替え範囲を直すものなので、先に「スポイトで変えたい色を選ぶ」で色を選んでください。"
            : "There is no enabled zone yet. Masks adjust where a zone recolors, so first pick a color with \"Pick a Color\".";

        // ─────────────────────────────────────────────────────────────
        // AI まわりのエラー文。帯・マスク編集ウィンドウの HelpBox にそのまま出るので、
        // 以前の日本語直書きだと英語 UI でも日本語が表示されていた。
        // ─────────────────────────────────────────────────────────────
        public static string AiErrModelDirFormat => IsJapanese
            ? "モデル置き場を作成できません: {0}"
            : "Cannot create the model folder: {0}";
        public static string AiErrDownloadOversizedFormat => IsJapanese
            ? "{0}: 配布サイズ（{1:N0} バイト）を超えたため中止しました（配布元が想定と異なります。時間をおいて再試行してください）"
            : "{0}: stopped because it exceeded the expected size ({1:N0} bytes). The download source is not as expected; try again later.";
        public static string AiErrDownloadStalledFormat => IsJapanese
            ? "{0}: {1:F0} 秒間応答がありません（接続を確認して再試行してください）"
            : "{0}: no response for {1:F0} seconds. Check your connection and try again.";
        public static string AiErrDownloadHashFormat => IsJapanese
            ? "{0}: sha256 が一致しません（{1}）"
            : "{0}: sha256 does not match ({1})";
        public static string AiErrWorkerCreateFormat => IsJapanese
            ? "推論ワーカーの作成に失敗しました（{0}）: {1}"
            : "Failed to create the inference worker ({0}): {1}";
        public static string AiErrPreprocessFormat => IsJapanese
            ? "前処理に失敗しました: {0}"
            : "Preprocessing failed: {0}";
        public static string AiErrEmbeddingSizeFormat => IsJapanese
            ? "埋め込みサイズが不正です: {0}"
            : "Unexpected embedding size: {0}";
        public static string AiErrCropEmbeddingSizeFormat => IsJapanese
            ? "クロップ埋め込みサイズが不正です: {0}"
            : "Unexpected crop embedding size: {0}";
        public static string AiErrEmptyResult => IsJapanese
            ? "推論結果が空です（バックエンドがカーネルを実行できていません）"
            : "The inference result is empty (the backend did not run its kernels).";
        public static string AiErrEncodeFormat => IsJapanese
            ? "画像の解析に失敗しました: {0}"
            : "Image analysis failed: {0}";
        public static string AiErrDecodeFormat => IsJapanese
            ? "提案の推論に失敗しました: {0}"
            : "Suggestion inference failed: {0}";
        public static string AiErrProposalFormat => IsJapanese
            ? "提案の生成に失敗しました: {0}"
            : "Failed to generate the suggestion: {0}";
        public static string AiErrModelMissingFormat => IsJapanese
            ? "モデルファイルがありません: {0}"
            : "Model file not found: {0}";
        public static string AiErrModelLoadFormat => IsJapanese
            ? "モデルのロードに失敗しました: {0}"
            : "Failed to load the model: {0}";
        public static string AiErrTempDirCollisionFormat => IsJapanese
            ? "一時フォルダ名が衝突しました: {0}"
            : "Temporary folder name collision: {0}";
        public static string AiErrOnnxImportFormat => IsJapanese
            ? "ONNX のインポートに失敗しました（Console のログを確認してください）: {0}"
            : "Failed to import the ONNX model (see the Console log): {0}";
        public static string AiErrReadbackTimeout => IsJapanese
            ? "GPU からの読み出しがタイムアウトしました"
            : "Reading back from the GPU timed out";

        public static string MaskTarget => IsJapanese ? "編集対象" : "Edit Target";
        public static string MaskTargetCommon => IsJapanese ? "共通マスク（全ゾーン）" : "Common Mask (All Zones)";
        // 幅の決まったボタンの中で使う、共通マスクの短い名前。
        public static string MaskTargetCommonShort => IsJapanese ? "共通" : "Common";
        public static string MaskTargetTooltip => IsJapanese
            ? "編集するマスクを選びます\n・共通マスク: どのゾーンでも塗らない所\n・各ゾーン: そのゾーンだけの「除外」と「含める」\n「含める」はゾーンを選んだときだけ編集できます\n「塗る／消す」とプレビューの右クリック操作は、ここで選んだマスクに働きます"
            : "Choose which mask to edit\n- Common: areas no zone paints\n- Per-zone: that zone's Exclude and Include areas\nInclude can only be edited when a zone is selected\nPaint / Erase and the preview's right-click actions apply to the mask selected here.";
        public static string PresetIncludeMasks => IsJapanese
            ? "マスクも保存する"
            : "Include Masks When Saving";
        public static string PresetIncludeMasksTooltip => IsJapanese
            ? "ON にすると、現在描かれている共通マスク・ゾーン別マスクもプリセットに同梱して保存します"
            : "When ON, currently painted common and per-zone masks are also saved into the preset.";
        public static string PresetApplyMasks => IsJapanese
            ? "マスクも読み込む"
            : "Apply Masks When Loading";
        public static string PresetApplyMasksTooltip => IsJapanese
            ? "ON にすると、プリセットに同梱されたマスクを読み込み時に適用します\nOFF の場合はマスクを無視して他のパラメータのみ読み込みます"
            : "When ON, masks embedded in the preset are applied on load\nWhen OFF, masks are ignored and only other parameters are loaded.";
        public static string PresetAdvanced => IsJapanese
            ? "詳細（マスク・JSON 入出力）"
            : "Advanced (Masks / JSON)";
        public static string PresetAdvancedTooltip => IsJapanese
            ? "マスクの保存/適用オプションと、設定を JSON ファイルとして書き出し/読み込みする機能です"
            : "Mask save/apply options and JSON export/import of settings.";

        public static string SaveAsNewFileTooltip => IsJapanese
            ? "オンにすると、元のファイルを残して新しいファイルに保存します。オフにすると、元のテクスチャに上書きします（元が PNG でないときは、同じ場所に PNG を新しく作ります）。"
            : "When on, saves to a new file and keeps the original. When off, overwrites the original texture (if the original is not a PNG, a new PNG is made in the same place).";
        public static string FileNameTooltip => IsJapanese
            ? "新規保存するファイルの名前です（拡張子なし）。"
            : "The name of the new file (without extension).";
        public static string ApplyAndSaveTooltip => IsJapanese
            ? "色替えをテクスチャに書き込んで保存します（新しいファイルにするか上書きするかは上の設定で決まります）"
            : "Writes the recolor into the texture and saves it (as a new file or over the original, per the setting above).";
        public static string OpenFolderTooltip => IsJapanese
            ? "元テクスチャのあるフォルダをエクスプローラーで開きます"
            : "Open the folder containing the source texture in Explorer.";
        public static string InheritImportSettings => IsJapanese
            ? "インポート設定を引き継ぐ"
            : "Inherit Import Settings";
        public static string InheritImportSettingsTooltip => IsJapanese
            ? "オンにすると、元テクスチャのインポート設定（テクスチャタイプ・圧縮・ミップマップなど）を出力ファイルに引き継ぎます。オフにすると、Unity の既定のインポート設定を使います。"
            : "When on, copies the import settings (texture type, compression, mipmaps, etc.) from the source texture to the output file. When off, uses Unity's default import settings.";

        public static string ComparisonModeTooltip => IsJapanese
            ? "元と結果を横に並べます。拡大しているときも、両方とも同じ解像度（既定はインポート設定の Max Size の大きさ。「元の解像度」がオンなら元の解像度）で細部まで表示します。\n" + ModeOffNote
            : "Show before and after side by side. When zoomed in, both are shown in full detail at the same resolution (the import Max Size by default, or the original resolution when \"Full Res\" is on).\n" + ModeOffNote;
        public static string DiffModeTooltip => IsJapanese
            ? "変更前後の差分（変化したピクセル）を強調表示します。変わっていない所を暗い灰色にし、変わった所は塗った色のまま見せます。\n" + ModeOffNote
            : "Highlight pixels that changed between before and after. Unchanged areas are dimmed to dark gray; changed areas keep their new colors.\n" + ModeOffNote;

        public static string PresetStorageProjectTooltip => IsJapanese
            ? "プリセットを Project の Assets フォルダ内に保存します。Git などでチームと共有できます"
            : "Save presets inside the project's Assets folder. Can be shared via Git.";
        public static string PresetStorageUserTooltip => IsJapanese
            ? "プリセットを OS のユーザーフォルダに保存します。この PC の全プロジェクトで共有されます"
            : "Save presets in the OS user folder. Shared across all projects on this machine.";
        public static string PresetNameTooltip => IsJapanese
            ? "保存するプリセットの名前を入力してください"
            : "Enter a name for the preset to save.";
        public static string SavePresetTooltip => IsJapanese
            ? "現在のゾーン設定と加工設定をプリセットとして保存します。「詳細」の「マスクも保存する」がオンなら、マスクも入れます"
            : "Save current zone and processing settings as a preset. Masks are included too when \"Include Masks When Saving\" under Advanced is on.";
        public static string ExportJsonTooltip => IsJapanese
            ? "現在のゾーン設定と加工設定を JSON ファイルに書き出します。上の「マスクも保存する」がオンなら、マスクも入れます"
            : "Export the current zone and processing settings to a JSON file. Masks are included too when \"Include Masks When Saving\" above is on.";
        public static string ImportJsonTooltip => Keys(IsJapanese
            ? "JSON ファイルを読み込み、現在のゾーン設定と加工設定を上書きします。マスクが入っていれば、マスクも置き換えます（上の「マスクも読み込む」をオフにすると置き換えません。Ctrl+Z で戻せます）"
            : "Load a JSON file and overwrite the current zone and processing settings. If it contains masks, the masks are replaced too (turn off \"Apply Masks When Loading\" above to keep yours; undoable with Ctrl+Z).");
        public static string LoadPresetTooltip => Keys(IsJapanese
            ? "このプリセットを読み込み、現在のゾーン設定と加工設定を上書きします。マスクが入っていれば、マスクも置き換えます（「詳細」の「マスクも読み込む」をオフにすると置き換えません。Ctrl+Z で戻せます）"
            : "Load this preset and overwrite the current zone and processing settings. If it contains masks, the masks are replaced too (turn off \"Apply Masks When Loading\" under Advanced to keep yours; undoable with Ctrl+Z).");
        public static string DeletePresetTooltip => IsJapanese
            ? "このプリセットを削除します"
            : "Delete this preset.";

        public static string EnableReadWriteTooltip => IsJapanese
            ? "元テクスチャのインポート設定で Read/Write を有効化します。プレビューと色替えに必要です"
            : "Enable Read/Write in the source texture's import settings. Required for preview and recoloring.";
        public static string AddZoneTooltip => IsJapanese
            ? "色を決めていない空のカラーゾーンを追加します（色はあとからゾーンの「スポイト」か色の欄で入れます）。\nふつうは左の「スポイトで…」ボタンで、色を選びながらゾーンを作るほうが手早くできます。"
            : "Add an empty color zone with no colors yet (set them later with the zone's \"Eyedropper\" or color fields).\nUsually the button on the left is quicker: it creates the zone as you pick the color.";
        // ゾーンが無いときの開始ボタン（押す → プレビューをクリック でゾーンができる）。
        public static string StartWithEyedropper => IsJapanese
            ? "スポイトで変えたい色を選ぶ"
            : "Pick a Color";
        // ゾーンがあるときの同じボタン（2 色目以降も 1 色目と同じ「押す → クリック」で足す）。
        public static string AddColorWithEyedropper => IsJapanese
            ? "スポイトで別の色を追加"
            : "Pick Another Color";
        // 半分の幅に入る長さにする(何をクリックするかは、プレビューの上のモードの行に出る)。
        public static string StartWithEyedropperActive => IsJapanese
            ? "プレビューをクリック"
            : "Click the Preview";
        public static string StartWithEyedropperTooltip => IsJapanese
            ? "押してからプレビュー上の変えたい色をクリックすると、カラーゾーンを作ってその色を元の色に入れ、自動調整までかけます（自動調整は Preferences の「いろか」でオフにできます）。\nもう一度押すか Esc で解除します。"
            : "Press, then click the color you want to change on the preview: a color zone is created with that color as its Sample Color and auto-tuned (auto-tune can be turned off under Preferences > Iroca).\nPress again or hit Esc to cancel.";
        public static string CancelActionTooltip => IsJapanese
            ? "実行中の処理を中止します"
            : "Cancel the running operation.";
        public static string ManualTooltip => IsJapanese
            ? "使い方のマニュアル（オンライン版）をブラウザで開きます。"
            : "Open the online user manual in your browser.";

        public static string UseFloodFill => IsJapanese ? "連続領域モード" : "Connected Region";
        public static string UseFloodFillTooltip => IsJapanese
            ? "色が合った所のうち、確実に合っている芯を含む、つながった塊だけを色替えします。\n離れた所にある同じ色のパーツや、背景へのにじみを自動で外します。\nふだんはシードは要りません。塊がいくつかあって 1 つだけ残したいときは、Shift+クリックでシードを置けます。"
            : "Restrict recoloring to connected regions that contain a high-confidence core.\nAutomatically removes bleed into physically separate same-color parts or the background.\nNo seed needed by default. To keep only one specific region, Shift+click the preview to set a seed.";
        public static string UseFloodFillMaterialTooltip => IsJapanese
            ? "シードを置いた所とつながっている部分だけを色替えし、離れた所にある同じ色の部品は塗りません。\nシードを置くまでは、範囲は変わりません。シードは Shift+クリックで置けます。"
            : "Recolors only the area connected to the seed, and leaves separate parts of the same color alone.\nNothing changes until you set a seed. Shift+click the preview to set one.";
        public static string FloodFillSeedPoint => IsJapanese ? "シード（任意）" : "Seed (Optional)";
        public static string FloodFillSeedNotSet => IsJapanese ? "自動（シードなし）" : "Auto (No Seed)";
        public static string FloodFillSeedNotSetMaterial => IsJapanese ? "未設定" : "Not Set";
        public static string FloodFillSeedHint => IsJapanese
            ? "Shift+クリックでシードを指定すると、その塊だけを残します（任意）"
            : "Shift+click to set a seed and keep only that region (optional)";
        public static string FloodFillClear => IsJapanese ? "消す" : "Clear";
        public static string FloodFillClearTooltip => IsJapanese
            ? "シードを消して、シードを置いていないときの範囲に戻します"
            : "Clear the seed and return to the area painted without one.";
        // ゾーンのカードの、押せないときのツールチップ(押せない理由と、押せるようにする方法)。
        public static string FloodFillClearDisabledTooltip => IsJapanese
            ? "シードを置いていないので、消すものがありません。「指定」を押してプレビューをクリックすると置けます。"
            : "No seed is set, so there is nothing to clear. Press \"Set\" and click the preview to place one.";
        public static string EyedropperDisabledNoSource => IsJapanese
            ? "テクスチャの画素を読めないので使えません。上のテクスチャの欄で選び、Read/Write の案内が出ていればそれに従ってください。"
            : "Not available because the texture's pixels cannot be read. Pick one in the texture field above, and follow the Read/Write notice if it is shown.";
        public static string EyedropperDisabledRectMode => IsJapanese
            ? "このゾーンは古いプリセットの「UV の矩形で選ぶ」ゾーンなので、スポイトで色を取れません。色を選ぶときは、スポイトで新しいゾーンを足してください。"
            : "This zone selects a UV rectangle (from an old preset), so the eyedropper cannot pick its color. To pick a color, add a new zone with the eyedropper.";
        public static string HighlightBandExpandDisabledTooltip => IsJapanese
            ? "「ハイライト補助」がオフなので効きません。上の「ハイライト補助」をオンにすると使えます。"
            : "Has no effect while Highlight Recovery is off. Turn on Highlight Recovery above to use this.";
        public static string AutoHighlightSampleDisabledTooltip => IsJapanese
            ? "「ハイライト白寄せ合成」がオフなので効きません。上の「ハイライト白寄せ合成」をオンにすると使えます。"
            : "Has no effect while Highlight White Blend is off. Turn on Highlight White Blend above to use this.";

        public static string AutoTune => IsJapanese ? "自動調整" : "Auto-tune";
        // 完了通知に使う。ボタン名と同じ「自動調整」だけを出すと、開始・完了・失敗の区別がつかない。
        public static string AutoTuneDone => IsJapanese ? "自動調整が完了しました" : "Auto-tune complete";
        // 証拠つき自動調整（スポイト位置の AI 提案セグメントを教師にした導出）が使われたとき。
        // 何が根拠になったかが分かるよう、通常の完了通知と文言を分ける。
        public static string AutoTuneDoneWithEvidence => IsJapanese
            ? "自動調整が完了しました（AI 提案を参照）"
            : "Auto-tune complete (used AI suggestion)";
        // 自動調整が、色の近い別の部品の陰やツヤだけが一緒に選ばれていた所を、AI で確かめて「塗らない」にしたとき、完了の知らせの
        // 2 行目に足す。{0} = か所の数。
        public static string AutoTuneLeakExcludedFormat => IsJapanese
            ? "別の部品の一部 {0} か所を、塗らない範囲にしました（「ここのマスクを消す」で戻せます）"
            : "Set {0} spot(s) on other parts not to be painted (\"Clear the Mask Here\" undoes it)";
        // 漏れの確かめで外した部品の中の、サンプルと同じ色の線を「ここも塗る」にしたとき(上の行の次に出す)。
        public static string AutoTuneLeakLinesKept => IsJapanese
            ? "その中の同じ色の線は、塗る範囲にしました"
            : "Same-colored lines inside them stay painted";
        // 線の段で「ここも塗る」にしたが、外した部品には「塗らない」を書かなかった(塗る選択がほとんど入らない)とき。上の 2 行の
        // 代わりに 1 行で出す(「その中の」が指す前の行が無いので)。
        public static string AutoTuneLeakLinesOnly => IsJapanese
            ? "色の近い別の部品の中の、同じ色の線を塗る範囲にしました（「ここのマスクを消す」で戻せます）"
            : "Same-colored lines inside nearby parts of similar color are now painted (\"Clear the Mask Here\" undoes it)";
        // 証拠（AI 提案セグメント）を待っている間の進捗表示。
        public static string AutoTuneEvidenceFetching => IsJapanese
            ? "AI 提案を取得中…"
            : "Fetching AI suggestion…";
        // AI の準備(モデルロード・埋め込み計算・別の提案処理)が終わるのを待っている間。
        public static string AutoTuneEvidencePreparing => IsJapanese
            ? "AI の準備を待っています…"
            : "Waiting for the AI to get ready…";
        // 自動調整は AI 提案を証拠にする。AI が無いときは従来の導出に切り替えず、中止して案内する。
        public static string AutoTuneNeedsAi => IsJapanese
            ? "自動調整には AI モデルが必要です。プレビューの右クリックの「AI を導入する…」から導入してください"
            : "Auto-tune requires the AI models. To set them up, right-click the preview and choose \"Set Up the AI…\"";
        // AI の導入・モデルのダウンロードの途中に、自動調整やスポイトを使ったとき。
        public static string AutoTuneAiPreparing => IsJapanese
            ? "AI を準備しています。終わると、ゾーンの「自動調整」が使えます"
            : "The AI is being set up. When it is done, you can use the zone's \"Auto-tune\"";
        // 文面は「問題 → 原因 → 解決」で、先頭に「エラー」を付けない(Editor Design System)。
        public static string AutoTuneAnalysisFailedFormat => IsJapanese
            ? "テクスチャの解析に失敗したため、自動調整を止めました（{0}）。もう一度押すか、許容範囲を手で合わせてください"
            : "Auto-tune stopped because analyzing the texture failed ({0}). Try again, or set Tolerance by hand";
        public static string AutoTuneAiError => IsJapanese
            ? "AI を利用できないため自動調整を中止しました: {0}"
            : "Auto-tune aborted because the AI is unavailable: {0}";
        public static string AutoTuneSourceNotShared => IsJapanese
            ? "元画像を AI に渡せなかったため、自動調整できません。テクスチャを開き直してください"
            : "Auto-tune could not pass the source image to the AI. Reopen the texture";
        public static string AutoTuneNoSamplePosition => IsJapanese
            ? "スポイトで取った位置がないため、AI 提案を参照せずに解析します（スポイトで色を取ると AI 提案を参照します）"
            : "No eyedropper position; analyzing without the AI suggestion (pick the color with the eyedropper to use it)";
        public static string AutoTuneEvidenceTimeout => IsJapanese
            ? "AI の準備が終わらなかったため自動調整を中止しました。しばらくしてからもう一度お試しください"
            : "Auto-tune aborted: the AI did not get ready in time. Please try again later";
        public static string AutoTuneCancelledByEdit => IsJapanese
            ? "編集内容が戻った・切り替わったので自動調整を中止しました"
            : "Auto-tune stopped because the edit was undone or replaced";
        public static string AutoTuneEvidenceCancelled => IsJapanese
            ? "AI 提案を取得できなかったため自動調整を中止しました"
            : "Auto-tune aborted: the AI suggestion could not be obtained";
        // スポイトのクリックで、AI が無いので自動調整しなかったとき(Unity を開いている間に 1 回だけ出す)。
        public static string PickAutoTuneNeedsAi => IsJapanese
            ? "AI が無いため、スポイトでは自動調整せずに塗ります（このお知らせは Unity を閉じるまで出しません。AI の導入はプレビューの右クリックの「AI を導入する…」から）"
            : "The AI is not set up, so picking a color paints without auto-tune (this notice is not shown again until Unity restarts; to set up the AI, right-click the preview and choose \"Set Up the AI…\")";
        // スポイトのクリックで自動調整できなかったとき(AI が無い・エラー・期限切れなど)、理由の次の行に足す。
        // 新しいゾーンは許容範囲の初期値で塗る。{0} = 許容範囲。
        public static string PickAutoTuneSkippedFormat => IsJapanese
            ? "自動調整せずに許容範囲 {0} で塗りました（あとでゾーンの「自動調整」を押せます）"
            : "Painted with tolerance {0} without auto-tune (you can press the zone's \"Auto-tune\" later)";
        // 同じく、既にあるゾーンでスポイトを取り直したとき(色だけを替える)。
        public static string PickAutoTuneSkippedRepick => IsJapanese
            ? "自動調整せずに色だけを取り直しました（あとでゾーンの「自動調整」を押せます）"
            : "Re-picked only the color without auto-tune (you can press the zone's \"Auto-tune\" later)";
        // スポイトで新しいゾーンを足した所を、もう上のゾーンが塗っているとき(ほかの知らせの次の行にも足す)。{0} = 塗っているゾーン。
        public static string PickPaintedAboveFormat => IsJapanese
            ? "ここは「{0}」が先に塗っているので、色は変わりません。新しいゾーンを「{0}」の上へ動かすと変わります"
            : "\"{0}\" already paints here, so its color stays. Drag the new zone above \"{0}\" to change it";
        // 既にあるゾーンのスポイトで取り直した所を、上のゾーンが先に塗っているとき。{0} = そのゾーンの名前。
        public static string RepickPaintedAboveFormat => IsJapanese
            ? "ここは「{0}」が先に塗っているので、色は変わりません。このゾーンを「{0}」の上へ動かすと変わります"
            : "\"{0}\" already paints here, so its color stays. Drag this zone above \"{0}\" to change it";
        // スポイトで取り直した所に、そのゾーンの「塗らない」が入っているとき(色を取っても塗られない)。
        public static string PickOnDontPaint => IsJapanese
            ? "ここは「塗らない」になっているので、塗られません。右クリックの「ここのマスクを消す」で戻せます"
            : "This spot is marked \"don't paint\", so it stays unpainted. To bring it back, right-click it and choose \"Clear the Mask Here\"";
        // スポイトのクリックの自動調整を待っている間に、Undo・テクスチャの切り替えなどで編集が変わったとき(何も当てない)。
        public static string PickAutoTuneCancelledByEdit => IsJapanese
            ? "編集内容が戻った・切り替わったので、スポイトで取った色を当てずに中止しました"
            : "Stopped without applying the picked color because the edit was undone or replaced";
        // スポイトのクリックの自動調整を待っている間の進み具合のボタン(「キャンセル」の代わり)。
        public static string PaintWithoutTune => IsJapanese ? "調整せずに塗る" : "Paint Without Tuning";
        public static string PaintWithoutTuneTooltip => Keys(IsJapanese
            ? "自動調整を待たずに、クリックした色で今すぐ塗ります（許容範囲は 0.20。あとでゾーンの「自動調整」を押せます）。Esc を押すと、塗らずにやめます。塗った後は Ctrl+Z で戻せます"
            : "Paint the clicked color right away without waiting for auto-tune (tolerance 0.20; you can press the zone's \"Auto-tune\" later). Press Esc to stop without painting. After painting, Ctrl+Z undoes it.");
        // Preferences の「いろか」の項目。
        public static string AutoTuneOnPickToggle => IsJapanese
            ? "スポイトで色を選んだら自動調整する"
            : "Auto-tune When Picking a Color";
        public static string AutoTuneOnPickToggleTooltip => IsJapanese
            ? "オンにすると、スポイトでプレビューをクリックしたとき、AI でそのパーツを見分けて許容範囲などを合わせてから塗ります（数秒かかります。待つ間に「調整せずに塗る」を押すと、待たずに許容範囲 0.20 で塗ります）。\n既にあるゾーンで色を取り直したときも、調整の値を手で変えていなければ合わせ直します。\nオフにすると、クリックしてすぐ許容範囲 0.20 で塗ります。どちらでも、ゾーンの「自動調整」でやり直せます。\nAI が使えないときは、オンでも自動調整せずに塗ります。"
            : "When on, clicking the preview with the eyedropper lets the AI find that part and fits the tolerance and related settings before painting (takes a few seconds; press \"Paint Without Tuning\" while waiting to paint right away with tolerance 0.20).\nRe-picking the color of an existing zone fits it again, unless you have changed its settings by hand.\nWhen off, the color is painted right away with tolerance 0.20. Either way, the zone's \"Auto-tune\" redoes the fitting.\nIf the AI is unavailable, the color is painted without auto-tune even when this is on.";
        public static string AnalyzingTexture => IsJapanese ? "テクスチャを解析中…" : "Analyzing texture…";
        public static string AutoTuneTooltip => IsJapanese
            ? "元の色と変更先の色から、テクスチャを解析して許容範囲・彩度制限などのパラメータを自動的に決定します。\nスポイトで色を選んだときにも自動でかかります（Preferences の「いろか」でオフにできます）。調整し直したいときに押してください。下の項目が結果で上書きされます。"
            : "Analyzes the texture using the sample and target colors and automatically sets tolerance, saturation strictness, and related parameters.\nIt also runs automatically when you pick a color with the eyedropper (can be turned off under Preferences > Iroca). Press it to tune again; the settings below are overwritten with the result.";
        public static string AutoTuneMaterialTooltip => IsJapanese
            ? "クリックした所の布や部品を調べて、塗る範囲を自動で決めます。許容範囲は既定に戻ります。\nスポイトで色を選んだときにも自動でかかります（Preferences の「いろか」でオフにできます）。調整し直したいときに押してください。"
            : "Examines the cloth or part you clicked and decides the painted area automatically. Tolerance goes back to its default.\nIt also runs automatically when you pick a color with the eyedropper (can be turned off under Preferences > Iroca). Press it to tune again.";
        public static string AutoTuneDisabledTooltip => IsJapanese
            ? "次のときは使えません:\n・元テクスチャを選んでいない\n・テクスチャを読めない（Read/Write の警告が出ているとき）\n・元の色をまだ選んでいない"
            : "Disabled when:\n- No source texture is selected\n- The texture cannot be read (the Read/Write warning is shown)\n- No sample color has been picked yet";
        public static string AutoTuneDisabledRectMode => IsJapanese
            ? "このゾーンは古いプリセットの「UV の矩形で選ぶ」ゾーンなので、自動調整は使えません。色で選ぶときは、スポイトで新しいゾーンを足してください。"
            : "This zone selects a UV rectangle (from an old preset), so auto-tune does not apply. To select by color, add a new zone with the eyedropper.";
        public static string AutoTuneConfirmTitle => IsJapanese ? "自動調整の確認" : "Confirm Auto-tune";
        // 自動調整が上書きする項目の名前(上書きの確認に並べる)。項目は Core の ZoneAutoTuner.TunedSetting。
        internal static string TunedSettingLabel(ZoneAutoTuner.TunedSetting setting) {
            switch (setting) {
                case ZoneAutoTuner.TunedSetting.Tolerance: return Tolerance;
                case ZoneAutoTuner.TunedSetting.SaturationStrictness: return SaturationStrictness;
                case ZoneAutoTuner.TunedSetting.SaturationGuard: return SaturationGuard;
                case ZoneAutoTuner.TunedSetting.ChromaThreshold: return ChromaThreshold;
                case ZoneAutoTuner.TunedSetting.HighlightRecovery: return HighlightRecovery;
                case ZoneAutoTuner.TunedSetting.PatternPreserve: return PatternPreserve;
                case ZoneAutoTuner.TunedSetting.EdgeSoftness: return EdgeSoftness;
                case ZoneAutoTuner.TunedSetting.ShadowDesaturation: return ShadowDesaturation;
                case ZoneAutoTuner.TunedSetting.ShadowForgivenessSatMin: return ShadowForgivenessSatMin;
                case ZoneAutoTuner.TunedSetting.ShadowValueFloor: return ShadowValueFloor;
                case ZoneAutoTuner.TunedSetting.PartSatCeiling: return PartSatCeiling;
                case ZoneAutoTuner.TunedSetting.PartHueBand: return PartHueBand;
                case ZoneAutoTuner.TunedSetting.ChromaCeiling: return ChromaCeiling;
                case ZoneAutoTuner.TunedSetting.HoleFillMargin: return HoleFillMargin;
                default: return setting.ToString();
            }
        }

        internal static string AutoTuneOverwriteBody(System.Collections.Generic.IList<ZoneAutoTuner.TunedSetting> settings) {
            var sb = new System.Text.StringBuilder();
            sb.Append(IsJapanese
                ? "以下のパラメータは既定値から変更されています。自動調整で上書きしますか？\n\n"
                : "The following parameters have been modified from defaults. Overwrite via Auto-tune?\n\n");
            for (int i = 0; i < settings.Count; i++) {
                sb.Append("・");
                sb.Append(TunedSettingLabel(settings[i]));
                sb.Append('\n');
            }
            return sb.ToString();
        }

        public static string NextStepAddZone => IsJapanese
            ? "次の手順: 「スポイトで変えたい色を選ぶ」を押して、プレビュー上の変えたい色をクリックします。"
            : "Next: press \"Pick a Color\", then click that color on the preview.";
        // スポイトのクリックの自動調整を待っている間(ゾーンは、終わってから足す)。
        public static string NextStepTuningPick => IsJapanese
            ? "クリックした色に合わせて、塗る範囲を調整しています…"
            : "Fitting the painted area to the color you clicked…";
        // 以下 3 つの {0} はゾーン名。2 色目を足したときに、どのゾーンの話かが分かるようにする。
        public static string NextStepPickColorFormat => IsJapanese
            ? "次の手順: 「{0}」の「スポイト」を押してから、プレビュー上の変えたい色をクリックします。"
            : "Next: press \"Eyedropper\" on \"{0}\", then click the color you want to change on the preview.";
        // 色を選んだ直後は変更先が既定の白なので、選んだ所が白っぽくなるだけで色替えは終わっていない。
        public static string NextStepPickTargetFormat => IsJapanese
            ? "次の手順: 「{0}」の「変更先」をクリックして、新しい色を選びます。"
            : "Next: click \"Target Color\" on \"{0}\" and choose the new color.";
        // 自動調整は変更先の明るさも使う（模様保持の導出）ので、変更先を決めた後に案内する。
        public static string NextStepAutoTuneFormat => IsJapanese
            ? "次の手順（任意）: 「{0}」の「自動調整」を押すと、そのパーツの暗い所から明るい所までに範囲を合わせます。"
            : "Next (optional): press \"Auto-tune\" on \"{0}\" to fit the range to the part from its shadows to its highlights.";
        // 新しい選び方の自動調整は、色の幅でなく、クリックした所の布や部品から範囲を決める(言い方は AutoTuneMaterialTooltip と同じ)。
        public static string NextStepAutoTuneMaterialFormat => IsJapanese
            ? "次の手順（任意）: 「{0}」の「自動調整」を押すと、クリックした所の布や部品を調べて、塗る範囲を合わせます。"
            : "Next (optional): press \"Auto-tune\" on \"{0}\" to examine the cloth or part you clicked and fit the painted area to it.";

        // ─────────────────────────────────────────────────────────────
        // AI 準備バナー（メインウィンドウ上部）
        // 以前はウィンドウを開いた瞬間にモーダルで導入・ダウンロードを求めていた。
        // Editor 全体をブロックするうえ「あとで」を選ぶと案内ごと消え、自動調整だけが
        // 何も知らせないまま使えない状態になっていたため、常に見える非モーダルの帯へ移した。
        // ─────────────────────────────────────────────────────────────
        public static string AiBannerSentis => IsJapanese
            ? "自動調整と AI マスク提案（実験的）を使うには Unity Sentis の導入が必要です（未導入でも色替えとマスクの手描きは使えます）。"
            : "Auto-tune and AI Mask Suggestion (experimental) need the Unity Sentis package (recoloring and hand-painted masks work without it).";
        public static string AiBannerModel => IsJapanese
            ? "自動調整と AI マスク提案を使うには AI モデル（約 44 MB・一度だけ）のダウンロードが必要です。"
            : "Auto-tune and AI Mask Suggestion need the AI models (about 44 MB, downloaded once).";
        public static string AiBannerDismiss => IsJapanese ? "閉じる" : "Dismiss";
        public static string AiBannerDismissTooltip => IsJapanese
            ? "この案内をこの Unity セッション中は表示しません。次に Unity を開いたときにまた出ます。"
            : "Hide this notice for this Unity session. It comes back the next time you open Unity.";
        public static string AiBannerHide => IsJapanese ? "今後表示しない" : "Don't Show Again";
        public static string AiBannerHideTooltip => IsJapanese
            ? "この案内を今後は表示しません。AI はあとからでも、プレビューの右クリックの「AI を導入する…」か、ゾーンの「自動調整」から導入できます。"
            : "Never show this notice again. You can still set up the AI later from \"Set Up the AI…\" in the preview's right-click menu, or from the zone's \"Auto-tune\".";

        // ─────────────────────────────────────────────────────────────
        // プレビューの操作モード表示（1 行）
        // クリックの意味がモードで変わるのに、状態はゾーンカードやマスク編集ウィンドウの
        // ボタン色にしか出ていなかった。プレビューを別ウィンドウへ切り出しているときや
        // 設定列をスクロールしているときは、その手掛かりが画面の外へ出る。
        // ─────────────────────────────────────────────────────────────
        public static string PreviewModeEyedropper => IsJapanese
            ? "スポイト: クリックで色を取得"
            : "Eyedropper: click to pick a color";
        public static string PreviewModeSeed => IsJapanese
            ? "シード指定: クリックで残す塊を指定"
            : "Seed: click the region to keep";
        public static string PreviewModePaintFormat => IsJapanese
            ? "マスクを塗る: {0} / {1}"
            : "Painting mask: {0} / {1}";
        public static string PreviewModeEraseFormat => IsJapanese
            ? "マスクを消す: {0} / {1}"
            : "Erasing mask: {0} / {1}";
        // ブラシ中に AI 提案の待ちがあるとき、モードの文の後ろに足す。{0} = 件数。
        public static string PreviewModeAiPendingFormat => IsJapanese ? "　・AI 待ち {0} 件" : "  · AI pending: {0}";
        public static string PreviewModeAi => IsJapanese
            ? "AI 提案を計算中（結果はマスクへ自動で入ります）"
            : "AI suggest is working (the result goes into the mask automatically)";
        // 画像の解析の間は進みを添える({0} = %)。
        public static string PreviewModeAiProgressFormat => IsJapanese
            ? "AI 提案を計算中 {0}%（結果はマスクへ自動で入ります）"
            : "AI suggest is working {0}% (the result goes into the mask automatically)";
        public static string PreviewModeEscHint => IsJapanese ? "（Esc で解除）" : "  (Esc to cancel)";
        public static string PreviewModeTooltip => IsJapanese
            ? "プレビュー上のクリックがいま何をするかを示します。Esc で解除できます。\nどのモードでも、スクロール（2 本指）・中ボタンドラッグ・Alt+ドラッグで表示を移動できます。"
            : "Shows what a click on the preview does right now. Press Esc to leave the mode.\nIn any mode you can pan the view by scrolling (two fingers), a middle-button drag or Alt+drag.";
        // ─── Scene でモデルをクリックした場所の表示(操作モード行が空いているときに出す) ───
        public static string SceneClickHint => IsJapanese
            ? "ヒント: Scene でモデルをクリックすると、その場所をここに表示します"
            : "Tip: click the model in the Scene view to show that spot here";
        public static string SceneClickHintTooltip => IsJapanese
            ? "Scene ビューでモデルをクリックすると、その部分がテクスチャのどこにあるかをプレビューに表示します（その UV の島を塗り、クリックした点に輪を付けます）。\n"
              + "Unity のふつうの選択はそのまま行われ、いろかの設定は何も変わりません。\n"
              + "いろかで何も開いていないときは、クリックした部分のテクスチャを開きます。"
            : "Click the model in the Scene view to see where that part is on the texture (its UV island is filled and the clicked point gets a ring).\n"
              + "Unity selects the object as usual, and none of the Iroca settings change.\n"
              + "If no texture is open in Iroca, the texture of the clicked part is opened.";
        public static string SceneClickOtherTextureFormat => IsJapanese
            ? "Scene でクリックした所は「{0}」のテクスチャです"
            : "The part clicked in the Scene uses \"{0}\"";
        public static string SceneClickOtherTextureTooltip => IsJapanese
            ? "Scene でクリックした部分は、いま開いているのとは別のテクスチャを使っています。"
            : "The part you clicked in the Scene view uses a different texture from the one open now.";
        public static string SceneClickOpen => IsJapanese ? "開く" : "Open";
        public static string SceneClickOpenTooltip => IsJapanese
            ? "このテクスチャをいろかで開き、クリックした場所を表示します（今のテクスチャの編集内容は保存されます）"
            : "Open this texture in Iroca and show the clicked spot (your edits to the current texture are saved).";
        public static string NotifySceneClickOpenedFormat => IsJapanese ? "「{0}」を開きました" : "Opened \"{0}\"";
        // ─── 右クリックの使い方(色替えが済んでから、右クリックメニューを一度開くまで操作モード行に出す) ───
        public static string ContextMenuHint => IsJapanese
            ? "ヒント: はみ出し・塗り残し・一部だけ変えたい所は、そこを右クリック"
            : "Tip: right-click a spot to fix spills or gaps, or recolor just that part";
        public static string ContextMenuHintTooltip => Keys(IsJapanese
            ? "プレビューの直したい場所を右クリックすると、「ここも塗る」「ここは塗らない」「この部分だけ塗る」から選べます（Ctrl+Z で戻せます）。\n"
              + "右クリックのメニューを一度開くと、このヒントは出なくなります。"
            : "Right-click the spot you want to fix in the preview and choose \"Paint Here Too\", \"Don't Paint Here\" or \"Paint Only This Part\" (Ctrl+Z undoes it).\n"
              + "This tip goes away once you have opened the right-click menu.");

        public static string PreviewSoloFormat => IsJapanese
            ? "ソロ表示中: {0}"
            : "Solo: {0}";
        public static string PreviewSoloTooltip => IsJapanese
            ? "1 つのゾーンだけをプレビューしています。保存される内容は変わりません（有効なゾーンがすべて適用されます）。"
            : "Only one zone is being previewed. This does not change what gets saved (every enabled zone is applied).";
        public static string EndSoloFormat => IsJapanese ? "「{0}」のソロ表示をやめる" : "End Solo of \"{0}\"";
        public static string EndSoloTooltip => IsJapanese
            ? "押すと、有効なゾーンをすべて塗った表示に戻します。"
            : "Click to show every enabled zone again.";

        // ─────────────────────────────────────────────────────────────
        // ズームを 100% へ戻すボタン（ズーム自体は Ctrl+スクロール。拡大後に初期表示へ戻す手段が無かった）。
        // 名前は「リセット」にしない。編集をすべて消すツールバーの「リセット」と見分けが付かないため。
        // ─────────────────────────────────────────────────────────────
        public static string ZoomReset => IsJapanese ? "リセット" : "Reset";
        public static string SmoothMagnify => IsJapanese ? "なめらか" : "Smooth";
        public static string SmoothMagnifyTooltip => IsJapanese
            ? "オン: 拡大したとき、画素の間をなめらかにつないで表示します（ゲームの中で近くから見たときの見え方に近くなります）。\nオフ: 1 画素ずつ四角く表示します（画素単位で確かめたいとき）。\n表示だけの設定で、色替えの結果は変わりません。"
            : "On: when zoomed in, pixels are blended smoothly (closer to how the texture looks up close in game).\nOff: each pixel is shown as a square (to check individual pixels).\nThis only changes the display, not the recolor result.";
        public static string DetailFullResolution => IsJapanese ? "元の解像度" : "Full Res";
        public static string DetailFullResolutionTooltip => IsJapanese
            ? "オン: 拡大したとき、色替えを計算している解像度（元の画像の解像度。辺が 8192 を超える画像はインポート後の大きさ）で表示します。\nオフ: インポート設定の Max Size の大きさ（ゲームに出る大きさ）に縮めて表示します。\n表示だけの設定で、色替えの結果・書き出し・アバターへの反映は変わりません。"
            : "On: when zoomed in, show the texture at the resolution the recolor is computed at (the original image resolution; images with a side over 8192 use the imported size).\nOff: show it shrunk to the import Max Size (the size used in game).\nThis only changes the display, not the recolor result, export, or what is applied to the avatar.";
        public static string ZoomResetTooltip => Keys(IsJapanese
            ? "ズームを 100%（テクスチャ全体が収まる大きさ）に戻し、位置も戻します（ズームは Ctrl+スクロールかピンチで変えられます）"
            : "Reset the zoom to 100% (the whole texture fits) and the position (zoom with Ctrl+Scroll or a pinch).");

        public static string PeekOriginal => IsJapanese ? "元を表示" : "Original";
        public static string PeekOriginalTooltip => IsJapanese
            ? "オンの間は元の画像を、オフにすると結果を表示します。\n拡大しているときも、結果と同じ解像度（既定はインポート設定の Max Size の大きさ。「元の解像度」がオンなら元の解像度）で表示します。"
            : "Shows the original texture while on, and the result when off.\nWhen zoomed in, it is shown at the same resolution as the result (the import Max Size by default, or the original resolution when \"Full Res\" is on).";
        public static string PreviewModeDisabledNoOriginal => IsJapanese
            ? "変更前の画像を用意している間は使えません。プレビューが出そろうと使えます。"
            : "Not available while the original image is being prepared. It becomes available once the preview is ready.";

        // ─────────────────────────────────────────────────────────────
        // マテリアルの色の設定（メインカラー・色調補正・重ね描きなど）とアバター上の色
        // ─────────────────────────────────────────────────────────────
        public static string AppearanceMode => IsJapanese ? "アバターの色" : "On Avatar";
        public static string AppearanceModeTooltip => IsJapanese
            ? "マテリアルの色の設定（メインカラー・色調補正・重ね描きなど）を掛けた、アバター上の色で表示します。光や影は入りません。\nオフにするとテクスチャそのものの色で表示します。表示だけの切り替えで、色替えの結果は変わりません。\nスポイトで拾う色と変更先の色は、どちらの表示でもテクスチャの色です。"
            : "Shows the colors as they appear on the avatar, with the material's color settings (Main Color, color adjustment, layers, etc.) applied. Lighting and shadows are not included.\nTurn it off to show the texture's own colors. This only changes the display, not the recolor result.\nThe eyedropper and the target color always use the texture's colors.";

        // {0} = マテリアル名、{1} = シェーダー名、{2} = 見つけた設定の並び(MaterialColorTint など)。
        public static string MaterialColorNoticeFormat => IsJapanese
            ? "マテリアル「{0}」（{1}）の色の設定で、アバター上の色はテクスチャと違って見えます: {2}。"
            : "The color settings of material \"{0}\" ({1}) make the colors on the avatar differ from the texture: {2}.";
        // 重ね描きの層として使われているとき。{0} = マテリアル名、{1} = 層の名前(MaterialColorLayer2nd など)。
        public static string MaterialColorLayerNoticeFormat => IsJapanese
            ? "このテクスチャはマテリアル「{0}」の{1}として、メインテクスチャの上に重ねて描かれます。"
            : "This texture is drawn over the main texture as the {1} of material \"{0}\".";
        public static string MaterialColorShownInPreview => IsJapanese
            ? "プレビューはこれを掛けた色で表示しています（「アバターの色」で切り替えられます）。"
            : "The preview shows the colors with these applied (toggle with \"On Avatar\").";
        public static string MaterialColorShownInPreviewLayer => IsJapanese
            ? "プレビューはこの層の色を掛けた色で表示しています（下のメインテクスチャは入っていません）。"
            : "The preview shows the colors with this layer's color applied (the main texture underneath is not included).";
        public static string MaterialColorPreviewOff => IsJapanese
            ? "「アバターの色」を押すと、これを掛けた色でプレビューできます。"
            : "Press \"On Avatar\" to preview the colors with these applied.";
        // {0} = プレビューに入っていない設定の並び。
        public static string MaterialColorNotPreviewedFormat => IsJapanese
            ? "{0}はプレビューに入っていません。シーンのアバターで確かめてください。"
            : "Not included in the preview: {0}. Check the avatar in the Scene view.";
        public static string MaterialColorGradationFull => IsJapanese
            ? "グラデーションマップの強さが 1 なので、色相を変えても見た目にはほとんど出ません。"
            : "The Gradation Map strength is 1, so hue changes barely show on the avatar.";
        // {0} = メインカラーの明るさ（%）。
        public static string MaterialColorDarkTintFormat => IsJapanese
            ? "メインカラーが暗め（{0}%）なので、明るい色にしても {0}% ほどの明るさまでにしかなりません。"
            : "The Main Color is dark ({0}%), so even bright colors only reach about {0}% brightness.";
        public static string MaterialColorChoice => IsJapanese ? "表示に使うマテリアル" : "Material for Preview";
        public static string MaterialColorChoiceTooltip => IsJapanese
            ? "このテクスチャを使うマテリアルで色の設定が違います。プレビューに使うものを選びます（色替えの結果は変わりません）。"
            : "Materials using this texture have different color settings. Choose the one used for the preview (the recolor result does not change).";
        // {0} = 最初のマテリアル名、{1} = ほかの数。
        public static string MaterialColorChoiceManyFormat => IsJapanese ? "{0} ほか {1} 個" : "{0} and {1} more";
        // 選択肢に同じ名前が並ぶとき、2 つ目からに付ける番号。{0} = 名前、{1} = 番号。
        public static string MaterialColorChoiceSameNameFormat => IsJapanese ? "{0}（{1}）" : "{0} ({1})";
        public static string MaterialColorDismissTooltip => IsJapanese
            ? "このテクスチャではこの案内を表示しません（プレビューの切り替えは「アバターの色」でできます）。次に Unity を開いたときにまた出ます。"
            : "Hide this notice for this texture (you can still toggle the preview with \"On Avatar\"). It comes back the next time you open Unity.";
        public static string MaterialColorTint => IsJapanese ? "メインカラー" : "Main Color";
        public static string MaterialColorToneCorrection => IsJapanese ? "色調補正" : "color adjustment (HSVG)";
        public static string MaterialColorGradation => IsJapanese ? "グラデーションマップ" : "Gradation Map";
        public static string MaterialColorLayer2nd => IsJapanese ? "メインカラー2nd" : "Main Color 2nd";
        public static string MaterialColorLayer3rd => IsJapanese ? "メインカラー3rd" : "Main Color 3rd";
        public static string MaterialColorLayerOtherUv => IsJapanese ? "UV0 以外で重ねる 2nd / 3rd" : "2nd / 3rd layers on another UV";
        public static string MaterialColorPoiColorAdjust => IsJapanese ? "Color Adjust" : "Color Adjust";
        public static string MaterialColorPoiDecal => IsJapanese ? "デカール" : "Decals";
        public static string MaterialColorPoiRgbMask => IsJapanese ? "RGBA Color Masking" : "RGBA Color Masking";
        public static string MaterialColorListSeparator => IsJapanese ? "・" : ", ";

        // ─────────────────────────────────────────────────────────────
        // ゾーンのソロ表示
        // ─────────────────────────────────────────────────────────────
        public static string ZoneSolo => IsJapanese ? "ソロ" : "Solo";
        public static string ZoneSoloTooltip => IsJapanese
            ? "このゾーンだけをプレビューに表示して、どこを拾えているかを確かめます。\n表示だけの機能で、保存される内容は変わりません。もう一度押すと解除します。"
            : "Preview only this zone to check what it selects.\nThis affects the preview only; what gets saved does not change. Press again to release.";
        public static string ExportSoloWarning => IsJapanese
            ? "ソロ表示中です。保存には有効なすべてのゾーンが適用されます。"
            : "A zone is soloed for preview. Saving still applies every enabled zone.";

        // ─────────────────────────────────────────────────────────────
        // 連続領域モードのシード指定（Shift+クリックだけでは対象ゾーンが分からなかった）
        // ─────────────────────────────────────────────────────────────
        public static string FloodFillSeedPick => IsJapanese ? "指定" : "Set";
        public static string FloodFillSeedPickActive => IsJapanese ? "クリックして指定" : "Click a Point";
        public static string FloodFillSeedPickTooltip => IsJapanese
            ? "押してからプレビューをクリックすると、このゾーンのシードを置きます（1 回で解除）。\nShift+クリックでも指定できます。"
            : "Press, then click the preview to place this zone's seed (disarms after one click).\nShift+click also works.";

        // ─────────────────────────────────────────────────────────────
        // スポイト位置が無いことの警告（自動調整が AI 提案を参照できるかが事前に分からなかった）。
        // 位置があるのは普通の状態なので、無いときだけ出す。
        // ─────────────────────────────────────────────────────────────
        public static string SampleUvMissing => IsJapanese
            ? "スポイト位置がありません。自動調整に AI 提案を使うには「スポイト」で色を取り直してください。"
            : "No sampled position. To let Auto-tune use the AI suggestion, sample the color again with \"Eyedropper\".";
        public static string SampleUvTooltip => IsJapanese
            ? "「スポイト」でプレビューをクリックすると位置が記録され、自動調整はその位置の AI マスク提案を手がかりにします。\nカラーフィールドで色を変えると位置は消えます。"
            : "Clicking the preview with the Eyedropper records the position, and Auto-tune uses the AI mask suggestion there as a hint.\nChanging the color from the color field clears the position.";

        // ─────────────────────────────────────────────────────────────
        // 詳細パラメータの小見出し（同じ「彩度」でも役割の違うものが区別なく並んでいた）
        // ─────────────────────────────────────────────────────────────
        public static string ZoneGroupSelection => IsJapanese ? "選択の範囲" : "Selection Range";
        public static string ZoneGroupHighlight => IsJapanese ? "ハイライト（光沢・明部）" : "Highlights";
        public static string ZoneGroupRecolor => IsJapanese ? "色の写り方" : "Color Mapping";
        public static string ZoneGroupMatching => IsJapanese ? "マッチング距離の重み" : "Matching Distance Weights";
        // ウィンドウのタブの「⋮」メニュー。白寄せ合成とマッチング距離の重みを詳細設定に出す。
        public static string ShowDeveloperSettings => IsJapanese ? "開発者向けの設定を表示" : "Show Developer Settings";
        // 同じメニューから Preferences の「いろか」の頁を開く項目。開くだけで追加の入力は要らないので「…」を付けない
        // (Editor Design System の設定のパターン)。隣の項目に合わせて操作の形で書く(場所の名前だけでは何が起きるか読めない)。
        public static string OpenIrocaPreferences => IsJapanese ? "いろかの設定を開く" : "Iroca Preferences";

        public static string ProcessingDetailFoldout => IsJapanese ? "詳細設定" : "Details";
        // 全部のゾーンが新しい選び方のときは、穴埋め・境界復元の欄が出ない。
        public static string ProcessingDetailFoldoutMaterialTooltip => IsJapanese
            ? "境界クリーンアップの半径を開閉します。通常は既定のままで構いません。"
            : "Show or hide the decontamination radius. The default is usually fine.";
        public static string ProcessingDetailFoldoutTooltip => IsJapanese
            ? "穴埋め・境界復元・境界クリーンアップの半径など、内部の細かいパラメータを開閉します。通常は既定のままで構いません。"
            : "Show or hide internal parameters such as hole filling, boundary recovery, and the decontamination radius. The defaults are usually fine.";

        // ─────────────────────────────────────────────────────────────
        // 書き出し
        // ─────────────────────────────────────────────────────────────
        public static string RevealInProject => IsJapanese ? "Project で表示" : "Show in Project";
        public static string RevealInProjectTooltip => IsJapanese
            ? "直前に保存したテクスチャを Unity の Project ウィンドウで選択して表示します。"
            : "Select and reveal the texture you just saved in Unity's Project window.";
        public static string DismissError => IsJapanese ? "閉じる" : "Dismiss";
        public static string DismissErrorTooltip => IsJapanese
            ? "このエラー表示を消します（内容は Console にも残ります）"
            : "Hide this error message (it is also logged to the Console).";

        // 新規ゾーンの既定名。同名が並ぶとマスク編集ウィンドウの「編集対象」で区別できない。
        public static string NewZoneNameFormat => IsJapanese ? "ゾーン {0}" : "Zone {0}";

        // ─────────────────────────────────────────────────────────────
        // 非破壊(NDMF)
        // ─────────────────────────────────────────────────────────────
        public static string RegisterNonDestructive => IsJapanese ? "アバターに登録" : "Register to Avatar (Non-Destructive)";
        // 狭いウィンドウのボタン用(英語は全文が入らない。全文はツールチップの 1 行目に出す)。
        public static string RegisterNonDestructiveShort => IsJapanese ? RegisterNonDestructive : "Register to Avatar";
        public static string ExportAsTexture => IsJapanese ? "テクスチャとして書き出す" : "Export as a Texture";
        public static string ExportAsTextureTooltip => IsJapanese
            ? "色替えを書き込んだ画像ファイル（PNG）を作ります。配布・販売する衣装のように、受け取る側にいろかや NDMF が無い場合に使います。自分のアバターには「アバターに登録」がおすすめです（元のテクスチャを残したまま、何度でも直せます）。"
            : "Creates an image file (PNG) with the recolor written into it. Use it when the people who receive the result may not have Iroca or NDMF, such as outfits you distribute or sell. For your own avatar, \"Register to Avatar (Non-Destructive)\" is recommended (the original texture stays as is and you can change it any time).";
        public static string RegisterNonDestructiveTooltip => IsJapanese
            ? "元のテクスチャとマテリアルを書き換えずに色替えします。Hierarchy で選んだ衣装やアバター（未選択なら、このテクスチャを使っている所の共通の親）に「Iroca Recolor」を付け、再生・アップロードのときだけ色替えしたテクスチャに差し替えます。コンポーネントを外せば元に戻ります。"
            : "Recolors without changing the original texture or materials. Adds \"Iroca Recolor\" to the outfit or avatar selected in the Hierarchy (or, if nothing is selected, the common parent of the objects using this texture) and swaps in the recolored texture only when entering Play mode or uploading. Remove the component to go back.";
        public static string RegisterNoTarget => IsJapanese
            ? "登録先が決まりません。Hierarchy で衣装かアバターを選んでから押してください（このテクスチャを使っているオブジェクトがシーンに無いか、複数のアバターにまたがっているか、アバターの外にあります）。"
            : "Could not decide where to register. Select the outfit or avatar in the Hierarchy and try again (no object in the scene uses this texture, several avatars do, or the objects are outside any avatar).";
        public static string RegisterNoZones => IsJapanese
            ? "有効なゾーンがありません。色替えするゾーンを作ってから登録してください。"
            : "There is no enabled zone. Create a zone to recolor before registering.";
        public static string RegisterOutsideAvatarFormat => IsJapanese
            ? "「{0}」はアバターの中にありません。ここに登録すると、シーンのプレビューでは色が変わりますが、アップロードでは変わりません。Hierarchy でアバターか衣装を選んでから押してください。"
            : "\"{0}\" is not inside an avatar. Registered there, the recolor shows in the scene preview but not in the upload. Select the avatar or outfit in the Hierarchy and try again.";
        public static string RegisterNotInScene => IsJapanese
            ? "選んでいるのはシーン上のオブジェクトではありません。Hierarchy で選び直してください。"
            : "The selection is not an object in the scene. Select one in the Hierarchy.";
        public static string RegisterInPlayMode => IsJapanese
            ? "Play 中は登録できません（Play を止めると、付けた「Iroca Recolor」が消えます）。Play を止めてから押してください。"
            : "You cannot register in Play mode (the added \"Iroca Recolor\" would be removed when Play mode ends). Stop Play mode and try again.";
        public static string RegisterConfirmFormat => IsJapanese
            ? "「{0}」とその子のマテリアルのうち「{1}」を使っている所を、再生・アップロード時に色替えします。元のテクスチャとマテリアルは変わりません。\n\nレシピ: {2}"
            : "Materials under \"{0}\" that use \"{1}\" will be recolored when entering Play mode or uploading. The original texture and materials are not changed.\n\nRecipe: {2}";
        // 書き出した画像を元のテクスチャへ戻すマテリアルがあるとき（マテリアルは変わる）。
        public static string RegisterConfirmSwitchFormat => IsJapanese
            ? "「{0}」とその子のマテリアルのうち「{1}」を使っている所を、再生・アップロード時に色替えします。元のテクスチャは変わりません。マテリアルは、下の書き出した画像を元のテクスチャへ戻す分だけ書き換えます。\n\nレシピ: {2}"
            : "Materials under \"{0}\" that use \"{1}\" will be recolored when entering Play mode or uploading. The original texture is not changed. Materials are changed only to switch the exported image back to the original texture (below).\n\nRecipe: {2}";
        public static string RegisterAddToExisting => IsJapanese
            ? "このオブジェクトにある「Iroca Recolor」にレシピを足します（コンポーネントは増えません）。"
            : "The recipe is added to the \"Iroca Recolor\" already on this object (no new component).";
        // 登録し直すとき(使うレシピが、もう登録先に付いている)。2 つめは、そのレシピがウィンドウと結び付いているときだけ。
        public static string RegisterAlreadyAttached => IsJapanese
            ? "このレシピは登録済みです。"
            : "This recipe is already registered on this object.";
        public static string RegisterEditsAlreadyApply => IsJapanese
            ? "ウィンドウで直した内容は、そのまま反映されます。"
            : "Changes you make in the window already apply to it.";
        public static string RegisterMergeFormat => IsJapanese
            ? "このオブジェクトに付いている「Iroca Recolor」{0} 個を 1 つにまとめます。"
            : "The {0} \"Iroca Recolor\" components on this object are merged into one.";
        public static string RegisterReplaceFormat => IsJapanese
            ? "このオブジェクトにある「{0}」の別のレシピ（{1}）は、このレシピに置き換えます。"
            : "The other recipe for \"{0}\" on this object ({1}) is replaced with this one.";
        public static string RegisterSwitchExportsFormat => Keys(IsJapanese
            ? "「適用して保存」で書き出した画像を使っているマテリアル {0} 個を、元のテクスチャ「{1}」に戻します（非破壊の色替えは元のテクスチャを探すため。Ctrl+Z で戻せます）。マテリアルのファイルを書き換えるので、ほかのシーンやプレハブで同じマテリアルを使っている所も元の色に戻ります。"
            : "{0} material(s) that use an image exported with \"Apply & Save\" are switched back to the original texture \"{1}\" (non-destructive recoloring looks for the original texture. Ctrl+Z restores them). The material files themselves are changed, so other scenes or prefabs that use the same materials also go back to the original colors.");
        // {0} = 登録先の外でも使われているマテリアルの数、{1} = それを使っている登録先の外の Renderer の数、{2} = 戻さないボタンの名前。
        public static string RegisterSharedExportsFormat => IsJapanese
            ? "このうち {0} 個は、開いているシーンで登録先の外の {1} か所でも使われていて、そちらも元の色に戻ります。戻さないときは「{2}」を押してください（そのマテリアルには非破壊の色替えが効きません）。"
            : "{0} of them are also used in {1} place(s) outside the target in the open scenes, which also go back to the original colors. To leave them as they are, press \"{2}\" (the non-destructive recolor does not apply to those materials).";
        public static string RegisterKeepShared => IsJapanese ? "共有の分は戻さずに登録" : "Register, Keep Shared";
        // {0} = 登録先の「Iroca Recolor」にある、消えたレシピ(Missing)の欄の数。
        public static string RegisterLostSlotsFormat => IsJapanese
            ? "このオブジェクトの「Iroca Recolor」に、消えたレシピ（Missing）の欄が {0} 個あります。登録すると外します（残すとアップロードが止まり続けます）。Git などでレシピを戻すときは、キャンセルしてください。"
            : "The \"Iroca Recolor\" on this object has {0} entr(ies) whose recipe no longer exists (Missing). Registering removes them (left as they are, they keep stopping the upload). To restore the recipes instead (for example with Git), press Cancel.";
        // {0} = レシピを使っているほかのオブジェクトの名前の並び（NameQuoteFormat で囲み、多ければ NameListMoreFormat）。
        public static string RegisterRecipeSharedFormat => IsJapanese
            ? "このレシピは、開いているシーンの{0}でも使われています。内容は共通なので、登録したあとの編集はそちらの色にも効きます。"
            : "This recipe is also used by {0} in the open scenes. The content is shared, so edits after registering also change their colors.";
        // 登録先の下にこのテクスチャを使う Renderer が無いとき。{0} = 登録先、{1} = テクスチャ。
        public static string RegisterNoUsersFormat => IsJapanese
            ? "「{0}」とその子には、「{1}」を使っているマテリアルがありません。このまま登録しても色は変わりません。"
            : "Nothing under \"{0}\" uses \"{1}\" in its materials. Registering there does not change any colors.";
        // 下の 2 つは RegisterNoUsersFormat の後ろへ続けるので、英語は空白で始める。
        // {0} = 選んでいなければ決まる登録先(このテクスチャを使っている所の共通の親)。
        public static string RegisterNoUsersSuggestFormat => IsJapanese
            ? "このテクスチャを使っているのは「{0}」です。Hierarchy で「{0}」を選ぶか、選択を外してから押してください。"
            : " This texture is used under \"{0}\". Select \"{0}\" in the Hierarchy, or clear the selection, and try again.";
        // {0} = 元のテクスチャ。
        public static string RegisterNoUsersRenamedFormat => IsJapanese
            ? "書き出した画像の名前を変えてマテリアルに差している場合は、いろかはそれを書き出した画像と見分けられません。マテリアルのテクスチャを元の「{0}」に差し替えてから登録してください。"
            : " If a material uses an exported image that you renamed, Iroca cannot tell it is an exported image. Set the material's texture back to the original \"{0}\" and register again.";
        // 2 体目のアバターに同じレシピを登録するとき。{0} = レシピのパス、{1} = 使っているほかのアバターの所の名前の並び、
        // {2} = 共有するボタンの名前、{3} = 新しく作るボタンの名前。
        public static string RegisterAnotherAvatarFormat => IsJapanese
            ? "このテクスチャのレシピ（{0}）は、ほかのアバターの{1}で使われています。\n\n「{2}」: レシピを共有します。登録したあとの編集は、両方の色を変えます。\n\n「{3}」: 今の色で別のレシピを作って登録します。これからの編集はこのアバターだけに効きます（いろかウィンドウは新しいレシピに切り替わります）。"
            : "The recipe for this texture ({0}) is used by {1} on another avatar.\n\n\"{2}\": share the recipe. Edits after registering change the colors of both.\n\n\"{3}\": make a separate recipe with the current colors and register it. From now on, edits apply only to this avatar (the Iroca window switches to the new recipe).";
        public static string RegisterSameRecipe => IsJapanese ? "同じ色で登録" : "Register with the Same Colors";
        public static string RegisterNewRecipeForAvatar => IsJapanese ? "このアバター用に新しいレシピを作る" : "Make a New Recipe for This Avatar";
        public static string NameQuoteFormat => IsJapanese ? "「{0}」" : "\"{0}\"";
        public static string NameListSeparator => IsJapanese ? "" : ", ";
        // {0} = 並べた名前、{1} = 残りの数。
        public static string NameListMoreRecipesFormat => IsJapanese ? "{0}ほか {1} 個" : "{0} and {1} more";
        public static string NameListMoreFormat => IsJapanese ? "{0}ほか {1} か所" : "{0} and {1} more";
        public static string RegisterLockedExportsFormat => IsJapanese
            ? "書き出した画像を使っているマテリアルのうち {0} 個は、書き換えられない場所（FBX の中・パッケージ）にあるのでそのままです。"
            : "{0} material(s) that use an exported image are in places that cannot be changed (inside an FBX or a package), so they are left as they are.";
        public static string ExportUsersHintFormat => IsJapanese
            ? "シーンに、このテクスチャを書き出した画像を使っているマテリアルが {0} 個あります。非破壊で色替えするには、「アバターに登録」で元のテクスチャに戻してください（登録のときにまとめて戻せます）。"
            : "{0} material(s) in the scene use an image exported from this texture. To recolor non-destructively, switch them back to the original texture with \"Register to Avatar (Non-Destructive)\" (it does this for you when registering).";
        public static string RegisterRecipeNew => IsJapanese ? "{0}（新しく作ります）" : "{0} (new)";
        // 結び付いていないウィンドウから、登録先などにある同じテクスチャのレシピを流用するとき、その中身がウィンドウと違えば出す。{0} = レシピのパス。
        public static string RegisterRecipeOverwriteFormat => Keys(IsJapanese
            ? "レシピ（{0}）の今の中身を、いろかウィンドウの今の内容で置き換えます（Ctrl+Z で戻せます）。"
            : "The current content of the recipe ({0}) is replaced with what is in the Iroca window now (Ctrl+Z restores it).");
        public static string RegisterDoneFormat => IsJapanese ? "「{0}」に登録しました" : "Registered to \"{0}\"";
        public static string RegisterOk => IsJapanese ? "登録" : "Register";
        // いろかウィンドウとインスペクタの警告。入っていない・古い・新しすぎるで直し方が違う。
        internal static string NdmfUnavailable(NdmfSupportState state) {
            string cause = NdmfCause(state);
            return IsJapanese
                ? cause + "ので、非破壊の色替えは使えません。画像の書き出しは使えます。" + NdmfFix(state)
                : char.ToUpperInvariant(cause[0]) + cause.Substring(1)
                  + ", so non-destructive recoloring is not available. Exporting images still works. " + NdmfFix(state);
        }
        // NDMF が使えない理由(「〜ので」「〜ためです」に続く形)と直し方。
        private static string NdmfCause(NdmfSupportState state) {
            switch (state) {
                case NdmfSupportState.TooOld:
                    return IsJapanese
                    ? "入っている NDMF（Non-Destructive Modular Framework）が古い（1.8.0 より前の版）"
                    : "the installed NDMF (Non-Destructive Modular Framework) is too old (before 1.8.0)";
                case NdmfSupportState.TooNew:
                    return IsJapanese
                    ? "入っている NDMF（Non-Destructive Modular Framework）が、このいろかの対応している版より新しい"
                    : "the installed NDMF (Non-Destructive Modular Framework) is newer than this version of Iroca supports";
                default:
                    return IsJapanese
                    ? "NDMF（Non-Destructive Modular Framework）が入っていない"
                    : "NDMF (Non-Destructive Modular Framework) is not installed";
            }
        }
        private static string NdmfFix(NdmfSupportState state) {
            switch (state) {
                case NdmfSupportState.TooOld:
                    return IsJapanese
                    ? "VCC / ALCOM で、NDMF を新しい版にしてください。"
                    : "Update NDMF in VCC / ALCOM.";
                case NdmfSupportState.TooNew:
                    return IsJapanese
                    ? "VCC / ALCOM で、いろかを最新の版にしてください。"
                    : "Update Iroca to the latest version in VCC / ALCOM.";
                default:
                    return IsJapanese
                    ? "VCC / ALCOM で、いろかと同じリポジトリから「Non-Destructive Modular Framework」を追加してください。"
                    : "Add \"Non-Destructive Modular Framework\" in VCC / ALCOM from the same repository as Iroca.";
            }
        }
        public static string UploadBlockedTitle => IsJapanese ? "いろか: アップロードを止めました" : "Iroca: Upload Stopped";
        internal static string UploadBlocked(NdmfSupportState state) => IsJapanese
            ? "「Iroca Recolor」で色替えできないので、アップロードを止めました（色替えされないまま上がらないように）。"
              + NdmfCause(state) + "ためです。" + NdmfFix(state)
              + "色替えせずにアップロードするときは、アバターから「Iroca Recolor」を外してください。"
            : "The upload was stopped because \"Iroca Recolor\" cannot recolor this avatar (so that it is not uploaded without the recolor): "
              + NdmfCause(state) + ". " + NdmfFix(state)
              + " To upload without the recolor, remove \"Iroca Recolor\" from the avatar.";
        public static string BoundRecipe => IsJapanese ? "保存先のレシピ" : "Recipe";
        public static string BoundRecipeTooltip => IsJapanese
            ? "このテクスチャの編集内容は、このレシピにも保存されます（アバターの「Iroca Recolor」がビルド時に使う内容）。"
            : "Edits to this texture are also saved to this recipe (what \"Iroca Recolor\" on the avatar uses at build time).";
        // このテクスチャのレシピが複数あって、どれにも結び付いていないとき。{0} = レシピの数。
        public static string UnboundRecipesFormat => Keys(IsJapanese
            ? "このテクスチャのレシピが {0} 個あり、どれに保存するか決まっていません。今の編集はレシピに入らず、アバターにも反映されません。使うレシピのインスペクタで「いろかで開く」を押してください（押すとそのレシピの内容に置き換わります。Ctrl+Z で戻せます）。"
            : "This texture has {0} recipes and none is chosen to save to. Your edits are not saved to a recipe and do not reach the avatar. Press \"Open in Iroca\" in the Inspector of the recipe to use (this replaces the current edits with the recipe's content; Ctrl+Z brings them back).");
        // このテクスチャのレシピが 1 つだけあるのに結び付いていない（結び付いていたレシピを消したなど）とき。{0} = レシピの名前。
        public static string UnboundSingleRecipeFormat => IsJapanese
            ? "このテクスチャはどのレシピにも結び付いていないので、今の編集はレシピに入らず、アバターにも反映されません。同じテクスチャのレシピ「{0}」があります（別のアバター用かもしれません）。このレシピで続けるときは右のボタンを押してください。"
            : "This texture is not linked to any recipe, so your edits are not saved to a recipe and do not reach the avatar. There is a recipe \"{0}\" for the same texture (it may be for another avatar). To continue with it, press the button on the right.";
        public static string BindToRecipe => IsJapanese ? "このレシピに結び付ける" : "Link to This Recipe";
        public static string BindToRecipeTooltip => Keys(IsJapanese
            ? "このレシピに結び付けて、その内容（アバターの色）を読み込みます。今の編集は置き換わりますが、Ctrl+Z で戻せます。以後の編集はこのレシピに保存されます。"
            : "Links to this recipe and loads its content (the avatar's colors). This replaces the current edits; Ctrl+Z brings them back. Later edits are saved to this recipe.");
        // 結び付いていたレシピが Project で消されたとき（ウィンドウの通知）。
        public static string BoundRecipeDeletedNotice => IsJapanese
            ? "結び付いていたレシピが消えました。今の編集はレシピに入らず、アバターにも反映されません。"
            : "The linked recipe was deleted. Your edits are no longer saved to a recipe and do not reach the avatar.";
        // 保存先のレシピが、いろかの外（Git の pull・バックアップからの復元など）で書き換わっていたとき。{0} = レシピの名前。
        public static string RecipeReloadedFormat => Keys(IsJapanese
            ? "レシピ「{0}」がいろかの外で変わっていたので、読み直しました。Ctrl+Z で読み直す前の内容に戻せます（戻すと、レシピもその内容になります）。"
            : "The recipe \"{0}\" was changed outside Iroca, so it was reloaded. Press Ctrl+Z to go back to what you had before (the recipe then gets that content).");
        // 保存先のレシピの中身を読めない（新しい版のいろかで作られた・壊れた）とき。ウィンドウの「保存先のレシピ」の下に出す。
        public static string BoundRecipeUnreadable => IsJapanese
            ? "このレシピは読めません（新しい版のいろかで作られたか、壊れています）。いろかでの編集はこのレシピに保存されず、登録もできません。いろかを最新の版に更新してください。"
            : "This recipe cannot be read (it was made with a newer version of Iroca, or it is broken). Edits in Iroca are not saved to it, and you cannot register with it. Update Iroca to the latest version.";
        // {0} = レシピのパス。
        public static string RegisterRecipeUnreadableFormat => IsJapanese
            ? "レシピ（{0}）を読めないので、登録をやめました（新しい版のいろかで作られたか、壊れています）。上書きすると元に戻せないため、このレシピは書き換えません。いろかを最新の版に更新してください。壊れているときは、Git などで前の状態に戻すか、レシピを消してから登録し直してください。"
            : "Registration was canceled because the recipe ({0}) cannot be read (it was made with a newer version of Iroca, or it is broken). It is not overwritten, because that cannot be undone. Update Iroca to the latest version. If the recipe is broken, restore it (for example with Git) or delete it and register again.";
        // {0} = レシピのパス。
        public static string RegisterRecipeChangedOutsideFormat => IsJapanese
            ? "保存先のレシピ（{0}）が、いろかの外（Git などでの更新）で変わっています。レシピから読み直すので、内容を確かめてから、もう一度登録してください。"
            : "The recipe ({0}) was changed outside Iroca (for example by Git). It will be reloaded; check the content and register again.";
        public static string OpenInIroca => IsJapanese ? "いろかで開く" : "Open in Iroca";
        public static string OpenInIrocaTooltip => IsJapanese
            ? "このレシピをいろかウィンドウで開いて編集します。編集内容はこのレシピに保存されます。"
            : "Open this recipe in the Iroca window to edit it. Edits are saved to this recipe.";
        // 「いろかで開く」を押せないとき(押せない理由と、押せるようにする方法)。
        public static string OpenInIrocaDisabledNoSource => IsJapanese
            ? "このレシピには元テクスチャが無いので開けません。レシピの「元テクスチャ」にテクスチャを入れると使えます。"
            : "This recipe has no source texture, so it cannot be opened. Set \"Source Texture\" on the recipe to use this.";
        public static string RecolorInspectorHelp => IsJapanese
            ? "このオブジェクトとその子のマテリアルのうち、各レシピの元テクスチャを使っている所を、再生・アップロード時だけ色替えします。レシピはテクスチャごとに 1 つです。元のアセットは変わりません。"
            : "Materials on this object and its children that use each recipe's source texture are recolored only when entering Play mode or uploading. There is one recipe per texture. The original assets are not changed.";
        public static string RecolorNoRecipe => IsJapanese
            ? "レシピが設定されていません。いろかウィンドウの「アバターに登録」で作れます。"
            : "No recipe is set. Create one with \"Register to Avatar (Non-Destructive)\" in the Iroca window.";
        public static string RecolorOutsideAvatar => IsJapanese
            ? "このオブジェクトはアバターの中にないので、アップロードでもシーンのプレビューでも色替えされません。アバター（VRChat の Avatar Descriptor が付いたオブジェクト）か、その下の衣装へ付け直してください。"
            : "This object is not inside an avatar, so it is recolored neither in the upload nor in the scene preview. Put the component on the avatar (the object with the VRChat Avatar Descriptor) or an outfit under it.";
        // 仕上がりの版(RecipeOutputVersion)。{0} = いろかのリリース。日本語の終わりは「前」で、続く文は空白を挟まずにつなぐ。
        public static string OutputVersionBeforeFormat => IsJapanese ? "{0} より前" : "before {0}";
        // {0} = その版になった最初のリリース、{1} = 次の版になった最初のリリース。
        public static string OutputVersionRangeFormat => IsJapanese ? "{0} 以降 {1} より前" : "from {0} to before {1}";
        // {0} = 作ったいろかのリリースの範囲(OutputVersionBeforeFormat など)。
        public static string RecipeOutdatedFormat => IsJapanese
            ? "いろかの {0}の版で作られたレシピです。今の版では仕上がりが変わることがあります。シーンのプレビューは今の版の仕上がりです。確かめたら「確かめた」を押してください（アップロードのときの確認も出なくなります）。"
            : "This recipe was made with a version of Iroca {0}. The result can look different in this version. The scene preview shows this version's result. When you have checked it, press \"Checked\" (the confirmation at upload will no longer appear either).";
        public static string OutputCheckedButton => IsJapanese ? "確かめた" : "Checked";
        public static string OutputCheckedButtonTooltip => Keys(IsJapanese
            ? "このレシピの今の版の仕上がりを確かめたことにします（シーンのプレビューや再生で色を見てから押します）。この案内とアップロードのときの確認が出なくなります。Ctrl+Z で戻せます。"
            : "Marks this recipe's result in this version as checked (press it after looking at the colors in the scene preview or in Play mode). This notice and the confirmation at upload no longer appear. Ctrl+Z restores it.");
        // いろかのウィンドウで開いたとき。{0} は RecipeOutdatedFormat と同じ。
        public static string RecipeOutdatedNoticeFormat => IsJapanese
            ? "このレシピは、いろかの {0}の版で作られました。今の版では仕上がりが変わることがあります"
            : "This recipe was made with a version of Iroca {0}. The result can look different in this version";
        public static string OutdatedUploadTitle => IsJapanese ? "いろか: 前の版で作ったレシピ" : "Iroca: Recipes from an Earlier Version";
        // {0} = レシピの数、{1} = いちばん古いものを作ったいろかのリリースの範囲、{2} = レシピの名前の並び(NameQuoteFormat)。
        public static string OutdatedUploadFormat => IsJapanese
            ? "このアバターの色替えのレシピ {0} 個（{2}）は、いろかの {1}の版で作られました。今の版では仕上がりが変わることがあります（シーンのプレビューは今の版の仕上がりです）。\n\nこのままアップロードすると、確かめたことにして、次からは聞きません。"
            : "{0} recolor recipe(s) on this avatar ({2}) were made with a version of Iroca {1}. The result can look different in this version (the scene preview shows this version's result).\n\nIf you upload now, they are marked as checked and you will not be asked again.";
        // 名前を省いたときに、全部の名前を Console に残す行。{0} = レシピの名前の並び(NameQuoteFormat)。
        public static string OutdatedUploadAllNamesFormat => IsJapanese
            ? "前の版で作ったレシピ: {0}" : "Recipes from an earlier version: {0}";
        public static string OutdatedUploadContinue => IsJapanese ? "このままアップロード（確かめたことにする）" : "Upload (Mark as Checked)";
        public static string OutdatedUploadStop => IsJapanese ? "やめる" : "Stop";
        public static string OutdatedUploadStopped => IsJapanese
            ? "前の版で作ったレシピを確かめるため、アップロードをやめました。シーンのプレビューで色を確かめてから、もう一度アップロードしてください。"
            : "Stopped the upload so you can check the recipes made with an earlier version. Check the colors in the scene preview, then upload again.";
        public static string RecolorNoSource => IsJapanese
            ? "レシピに元テクスチャが設定されていません。"
            : "The recipe has no source texture.";
        public static string RecolorUnreadable => IsJapanese
            ? "レシピの中身を読めません（空か、壊れているか、新しい版のいろかで作られています）。"
            : "Cannot read the recipe (empty, broken, or made with a newer version of Iroca).";
        public static string RecolorNoEnabledZones => IsJapanese
            ? "このレシピには有効なゾーンが無いので、何も色替えしません。外側の「Iroca Recolor」に同じテクスチャのレシピがあっても、この範囲は元の色のままです。色替えするときは、いろかウィンドウでゾーンを有効にしてください。"
            : "This recipe has no enabled zone, so nothing is recolored. This scope stays in the original colors even if an outer \"Iroca Recolor\" has a recipe for the same texture. To recolor, enable a zone in the Iroca window.";
        public static string RecolorNotUsedFormat => IsJapanese
            ? "この範囲の Renderer に「{0}」を使っているマテリアルがありません。衣装のトグルなどアニメーションで切り替えた先や、Modular Avatar などのツールで差し替えた先でだけ使うならこのままで構いません。そうでなければ、コンポーネントを衣装やアバターの親に置いてください。"
            : "No renderer in this scope uses \"{0}\". That is fine if it is only used by a material that an animation (such as an outfit toggle) switches to, or that a tool such as Modular Avatar swaps in. Otherwise, place the component on the outfit or avatar root.";
        public static string RecolorScopeFormat => IsJapanese
            ? "対象のマテリアル: {0} 個（Renderer {1} 個）"
            : "Target materials: {0} ({1} renderer(s))";
        // {0} = 内側の「Iroca Recolor」の付いたオブジェクトの名前、{1} = それが受け持つマテリアルの数。
        public static string RecolorInnerScopeFormat => IsJapanese
            ? "内側の「Iroca Recolor」（{0}）が、このテクスチャを使うマテリアル {1} 個を受け持っています。そこは内側のレシピに従います（内側のゾーンがすべて無効なら元の色のままです）。"
            : "The inner \"Iroca Recolor\" ({0}) handles {1} material(s) that use this texture. They follow the inner recipe (and stay in the original colors if all of its zones are disabled).";
        public static string RecipeInspectorZonesFormat => IsJapanese ? "ゾーン: {0} 個（有効 {1} 個）" : "Zones: {0} ({1} enabled)";
        public static string RecipeField => IsJapanese ? "レシピ" : "Recipes";
        public static string RecipeFieldTooltip => IsJapanese
            ? "色替えの内容（元テクスチャ・色・マスク）。テクスチャごとに 1 つ。いろかウィンドウの「アバターに登録」で足されます。同じテクスチャのレシピが重なったら上のものが使われます。"
            : "What to recolor (source texture, colors, masks), one per texture. Added by \"Register to Avatar (Non-Destructive)\" in the Iroca window. If two recipes use the same texture, the upper one is used.";
        public static string ShadowColorNoticeFormat => IsJapanese
            ? "マテリアル「{0}」の影の色は元の色に合わせた色のままです。アバターの影の部分に、元の色味が残って見えることがあります。"
            : "The shadow color of material \"{0}\" still matches the original color. The original tint can show in the shaded parts of the avatar.";
        // {0} = マテリアル、{1} = 影色テクスチャ(lilToon の _ShadowColorTex など。色替えする元テクスチャと別のもの)。
        public static string ShadowColorTextureNoticeFormat => IsJapanese
            ? "マテリアル「{0}」の影色テクスチャ「{1}」は色替えされないので、影の部分はその色のまま残ります。そのテクスチャも、いろかで同じ色へ塗ってください。"
            : "The shadow color texture \"{1}\" of material \"{0}\" is not recolored, so the shaded parts keep its colors. Recolor that texture to the same color in Iroca too.";
        public static string ShadowColorMatchButton => IsJapanese ? "影の色も合わせる" : "Match Shadow Color";
        public static string ShadowColorMatchButtonTooltip => IsJapanese
            ? "影の色を変更先の色に合わせる設定を「Iroca Recolor」に足します。シーンのプレビューと再生・アップロードにだけ効き、マテリアルそのものは変わりません。まだ登録していなければ、登録するまではシーンのプレビューにだけ効き、「アバターに登録」したときに設定に入ります。\n足した後は、ウィンドウの下の帯の「影の色を変更先の色に合わせる」で切り替えられます。"
            : "Adds a setting to \"Iroca Recolor\" that matches the shadow color to the target color. It only affects the scene preview and play/upload; the material itself is not changed. If not registered yet, it only affects the scene preview until you register, and is added to the setting when you use \"Register to Avatar (Non-Destructive)\".\nAfterwards, you can switch it with \"Match Shadow Color to Target Color\" in the bar at the bottom of the window.";
        public static string ShadowColorDismissTooltip => IsJapanese
            ? "このテクスチャではこの案内を表示しません。次に Unity を開いたときにまた出ます。"
            : "Hide this notice for this texture. It comes back the next time you open Unity.";
        public static string ShadowMatchHeader => IsJapanese ? "影の色を変更先の色に合わせる" : "Match Shadow Color to Target Color";
        public static string ShadowMatchToggleTooltip => IsJapanese
            ? "オンにすると、シーンのプレビューと再生・アップロードで、このマテリアルの影の色を変更先の色に合わせます。マテリアルそのものは変わりません。合わせる色は、このマテリアルが映す所を一番多く塗っているゾーンの色です（パーツごとにマテリアルを分けていれば、パーツごとの色になります）。色替えしていない所の方が広いとき、影の色がそのパーツの元の色に合わせた色でないとき（画風の紫・灰の影や、白・黒・灰のパーツの影）は、影の色は変えません。見本は左が元の 1 影の色、右が合わせた色です。"
            : "When on, the shadow color of this material follows the target color in the scene preview and in play/upload. The material itself is not changed. The color comes from the zone that paints the most of what this material shows (so materials split by part each follow their own part). If most of it is not recolored, or the shadow color was not made for the part's original color (a stylistic purple or gray shadow, or a shadow on a white, black, or gray part), the shadow color is kept. The swatches show the original first shadow color (left) and the matched color (right).";
        public static string ShadowMatchNotForThisPart => IsJapanese
            ? "このマテリアルの影の色は、塗ったパーツの元の色に合わせた色ではない（画風の紫・灰の影や、白・黒・灰のパーツの影）ので、そのまま残します。"
            : "This material's shadow color was not made for the original color of the recolored part (a stylistic purple or gray shadow, or a shadow on a white, black, or gray part), so it is kept.";
        public static string ShadowMatchNotRecoloredHere => IsJapanese
            ? "このマテリアルが映す所は、色替えしていない所の方が広いので、影の色は変えません。"
            : "Most of what this material shows is not recolored, so its shadow color is kept.";
        // いろかウィンドウの「アバターに反映」の切り替え。{0} = 対象のマテリアルの名前の並び。
        public static string ShadowMatchWindowTooltipFormat => IsJapanese
            ? "オンにすると、シーンのプレビューと再生・アップロードで、このテクスチャをメインに使う lilToon のマテリアル（{0}）の影の色を、変更先の色に合わせます。マテリアルそのものは変わりません。\n合わせる色はマテリアルごとに、そのマテリアルが映す所を一番多く塗っているゾーンの色です（パーツごとにマテリアルを分けていれば、パーツごとの色になります）。色替えしていないパーツのマテリアルと、影の色がそのパーツの元の色に合わせた色でないもの（画風の紫・灰の影や、白・黒・灰のパーツの影）は対象に入りません。\n設定は「Iroca Recolor」に入ります。まだ登録していなければ、登録するまではシーンのプレビューにだけ効き、「アバターに登録」したときに設定に入ります。\nマテリアルごとの切り替えと、合わせた後の色の見本は、「Iroca Recolor」のインスペクタにあります。"
            : "When on, the shadow color of the lilToon materials that use this texture as the main texture ({0}) follows the target color in the scene preview and in play/upload. The materials themselves are not changed.\nEach material follows the zone that paints the most of what it shows (so materials split by part each follow their own part). Materials of parts that are not recolored, and materials whose shadow color was not made for the part's original color (a stylistic purple or gray shadow, or a shadow on a white, black, or gray part), are not included.\nThe setting is stored in \"Iroca Recolor\". If not registered yet, it only affects the scene preview until you register, and is added to the setting when you use \"Register to Avatar (Non-Destructive)\".\nTo switch each material separately and to see the matched colors, use the \"Iroca Recolor\" inspector.";

        // 同じ切り替えを、いまの色替えに合わせる対象が無くて押せない間。
        public static string ShadowMatchWindowNoTargetTooltip => IsJapanese
            ? "いまの色替えには、影の色を合わせるマテリアルが無いので使えません。ゾーンを有効にするか、変更先の色を替えると、対象ができたときに使えるようになります。"
            : "Not available because no material needs its shadow color matched for the current recolor. It becomes available when enabling a zone or changing the target color makes one need it.";

        public static string RecolorEmptyEntry => IsJapanese
            ? "空の欄があります。レシピを設定するか、欄を消してください。"
            : "There is an empty entry. Set a recipe or remove the entry.";
        public static string RecolorLostEntry => IsJapanese
            ? "レシピが見つからない欄（Missing）があります。この欄があると、再生とアップロードのときの色替えがエラーで止まります。レシピを元に戻す（Git など）か、いろかのウィンドウで色替えし直して、同じオブジェクトへ「アバターに登録」してください（消えた欄は外れます）。この色替えなしでアップロードするときは、欄を消してください。"
            : "An entry points to a recipe that no longer exists (Missing). With it, recoloring on play and upload stops with an error. Restore the recipe (for example with Git), or recolor the texture again in the Iroca window and use \"Register to Avatar (Non-Destructive)\" on the same object (the missing entries are removed). To upload without this recolor, remove the entry.";
        public static string RecolorDuplicateSourceFormat => IsJapanese
            ? "「{0}」のレシピが複数あります。使われるのは上のものだけです。"
            : "There are several recipes for \"{0}\". Only the upper one is used.";
        public static string RecolorMergeFormat => IsJapanese
            ? "このオブジェクトに「Iroca Recolor」が {0} 個付いています。1 つにまとめられます。"
            : "This object has {0} \"Iroca Recolor\" components. They can be merged into one.";
        public static string RecolorMergeButton => IsJapanese ? "1 つにまとめる" : "Merge into One";
        public static string RecolorMergeButtonTooltip => IsJapanese
            ? "このオブジェクトの「Iroca Recolor」を先頭の 1 つにまとめます。レシピは付いていた順に並べ、同じテクスチャのレシピは先のもの（ビルドで使われていた方）だけ残すので、色替えの結果は変わりません。Undo で戻せます。"
            : "Merges the \"Iroca Recolor\" components on this object into the first one. Recipes keep their order, and for the same texture only the earlier one (the one the build used) is kept, so the result does not change. Undo restores it.";
        public static string RecipeSourceField => IsJapanese ? "元テクスチャ" : "Source Texture";
        public static string RecipeSourceFieldTooltip => IsJapanese
            ? "色替えの元になるテクスチャ。マテリアルがこのテクスチャを参照している所だけが差し替わります。"
            : "The texture to recolor. Only materials that reference this texture are swapped.";

        // 新しい版のお知らせ（UpdateNotice）。{0} は新しい版、{1} は入っている版。
        public static string UpdateNoticeFormat => IsJapanese
            ? "いろか {0} が出ています（入っているのは {1}）。VCC / ALCOM で、このプロジェクトの管理画面から更新できます。"
            : "Iroca {0} is available (installed: {1}). You can update it from this project's management page in VCC / ALCOM.";
        public static string UpdateNoticeChanges => IsJapanese ? "変更点" : "What's New";
        public static string UpdateNoticeChangesTooltip => IsJapanese
            ? "いろかの変更履歴をブラウザで開きます。"
            : "Opens the Iroca changelog in your browser.";
        public static string UpdateNoticeHowTo => IsJapanese ? "更新のしかた" : "How to Update";
        public static string UpdateNoticeHowToTooltip => IsJapanese
            ? "マニュアルの更新の手順をブラウザで開きます。"
            : "Opens the update steps in the manual in your browser.";
        public static string UpdateNoticeDismiss => IsJapanese ? "閉じる" : "Dismiss";
        public static string UpdateNoticeDismissTooltip => IsJapanese
            ? "この版のお知らせを閉じます。もっと新しい版が出たら、また知らせます。お知らせそのものは Preferences の「いろか」で止められます。"
            : "Hides the notice for this version. You will be notified again when a newer version comes out. To turn off these notices, use Preferences > Iroca.";
        public static string PreferencesLabel => IsJapanese ? "いろか" : "Iroca";
        public static string UpdateCheckToggle => IsJapanese ? "新しい版を知らせる" : "Notify Me of New Versions";
        public static string UpdateCheckToggleTooltip => IsJapanese
            ? "いろかのウィンドウを開いたときに（1 日 1 回まで）新しい版があるかを調べ、あればウィンドウの上部で知らせます。"
            : "When you open the Iroca window (at most once a day), checks for a new version and shows a notice at the top of the window if there is one.";
        public static string UpdateCheckPrivacy => IsJapanese
            ? "調べるときは、VCC / ALCOM が読むのと同じ公開リストを読むだけです。通信の仕組み上 GitHub に届く接続元の情報（IP アドレス・Unity の版）のほかは、何も送りません。更新は VCC / ALCOM で行います。\n読むリスト: " + UpdateCheck.ListingUrl
            : "The check only reads the same public listing that VCC / ALCOM reads. Apart from the connection details that reach GitHub with any request (your IP address and the Unity version), nothing is sent. Updating is done in VCC / ALCOM.\nListing: " + UpdateCheck.ListingUrl;

        // ─────────────────────────────────────────────────────────────
        // Undo の名前（Unity の Edit メニューの「元に戻す」「やり直し」に出る）。どれも先頭に製品名を付け、ほかの
        // ツールの操作と見分けられるようにする。名前は表示だけで、Undo のまとまり（CollapseUndoOperations）は
        // グループの番号で決まるので、言語を切り替えても動きは変わらない。
        // ─────────────────────────────────────────────────────────────
        private static string UndoLabel(string ja, string en) => IsJapanese ? "いろか: " + ja : "Iroca: " + en;
        public static string UndoEdit => UndoLabel("設定を変更", "Change Setting");
        public static string UndoAddZone => UndoLabel("ゾーンを追加", "Add Zone");
        public static string UndoRemoveZone => UndoLabel("ゾーンを消す", "Remove Zone");
        public static string UndoReorderZones => UndoLabel("ゾーンを並べ替え", "Reorder Zones");
        public static string UndoSampleColor => UndoLabel("元の色を取る", "Sample Color");
        public static string UndoSetSeed => UndoLabel("シードを指定", "Set Seed");
        public static string UndoClearSeed => UndoLabel("シードを消す", "Clear Seed");
        public static string UndoLoadPreset => UndoLabel("プリセットを読み込む", "Load Preset");
        public static string UndoResetZoneTuning => UndoLabel("詳細を既定値に戻す", "Reset Details to Default");
        public static string UndoAutoTune => UndoLabel("自動調整", "Auto-tune Zone");
        public static string UndoResetSession => UndoLabel("編集をリセット", "Reset Edits");
        public static string UndoChangeSourceTexture => UndoLabel("元テクスチャを切り替え", "Change Source Texture");
        public static string UndoReloadRecipe => UndoLabel("レシピを読み直す", "Reload Recipe");
        public static string UndoClearMask => UndoLabel("マスクを消す", "Clear Mask");
        public static string UndoPaintMask => UndoLabel("マスクを塗る", "Paint Mask");
        public static string UndoAiMaskSuggestion => UndoLabel("AI マスク提案を当てる", "Apply AI Mask Suggestion");
        public static string UndoRegister => UndoLabel("アバターに登録", "Register to Avatar");
        public static string UndoMergeRecolor => UndoLabel("Iroca Recolor をまとめる", "Merge Iroca Recolor");
        public static string UndoMatchShadowColor => UndoLabel("影の色を合わせる", "Match Shadow Color");
        public static string UndoUnmatchShadowColor => UndoLabel("影の色を合わせるのをやめる", "Stop Matching Shadow Color");
        public static string UndoToggleShadowMatch => UndoLabel("影の色を合わせる設定を切り替え", "Toggle Shadow Color Matching");
        public static string UndoSwitchToSource => UndoLabel("元テクスチャに戻す", "Switch to Source Texture");
        public static string UndoOutputChecked => UndoLabel("仕上がりを確かめた", "Mark Output as Checked");
        public static string UndoAutomationRecolor => UndoLabel("AI エージェントの色替え", "Recolor by AI Agent");
    }
}
