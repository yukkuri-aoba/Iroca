// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Runtime.CompilerServices;

// パイプライン透明化（デバッグ）機能の asmdef だけに internal API を公開する。
// Code.Debug/ フォルダがプロジェクトに存在しない場合、このターゲットアセンブリは
// 単に存在しないだけで、本体のコンパイルには何の影響もない。
[assembly: InternalsVisibleTo("com.yukkuri-aoba.iroca.Editor.Debug")]
// Sentis・NDMF の連携(Iroca.SentisIntegration・Iroca.NdmfIntegration)へは公開しない。どちらもこのアセンブリ(UI・Automation)を
// 参照しておらず、Core と Services だけを使う(そちらへの公開は Code/Application/AssemblyInfo.cs と Code/Core/AssemblyInfo.cs)。
// MCP の連携は、依頼の欄の突き合わせ（AutomationRequestFields）を iroca_inspect の引数にも使い、
// ツールの説明文（AutomationToolText）を参照する。
[assembly: InternalsVisibleTo("Iroca.McpIntegration")]
// 公式の Unity CLI の連携は、ツールの説明文（AutomationToolText）・待っている依頼の取り消し（CancelRecolorJob）を使う。
[assembly: InternalsVisibleTo("Iroca.PipelineIntegration")]
// EditMode テスト（リポジトリの scripts/editor-tests。配布物には含まれない）。
[assembly: InternalsVisibleTo("Iroca.EditorTests")]
