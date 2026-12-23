// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
//
// iroca recolor の構造の引数（changes・masks の 1 件）。欄は色替えの依頼の型（IrocaAutomation の ChangeRequest・MaskRequest）と
// 同じ名前にする（MCP for Unity のツールと同じ書き方で呼べるように）。パイプラインはこの型から入れ子の JSON の schema を作り、
// 知らない欄を断る。省いた欄は null のまま残し、依頼の JSON には入れない（いろかの既定のまま）。
#if IROCA_PIPELINE_PRESENT
using Unity.Pipeline.Commands;

namespace Iroca.PipelineIntegration {
    /// <summary>changes の 1 件（1 ゾーン）。</summary>
    public sealed class PipelineChangeArgs : IStructuredCommandInput {
        [CliArg("name", "Zone name. A zone with the same name is redone in place.")]
        public string Name { get; set; }

        [CliArg("at", "Spot to pick the color at: [u, v] (bottom-left origin, 0..1), such as a 'uv' from iroca_inspect.")]
        public float[] At { get; set; }

        [CliArg("from", "Instead of 'at': the color to change, '#RRGGBB' (Unity color names like \"navy\" also work).")]
        public string From { get; set; }

        [CliArg("to", "New color, '#RRGGBB' (Unity color names like \"navy\" also work).")]
        public string To { get; set; }
    }

    /// <summary>masks の 1 件（ウィンドウの右クリックと同じマスク操作）。</summary>
    public sealed class PipelineMaskArgs : IStructuredCommandInput {
        [CliArg("op", "dont_paint (keep this part unpainted), only (paint only this part), paint (also paint this part) or clear (remove the mask here).")]
        public string Op { get; set; }

        [CliArg("at", "Spot that picks the part: [u, v] (bottom-left origin, 0..1).")]
        public float[] At { get; set; }

        [CliArg("zone", "Zone to apply it to. Can be omitted if there is one zone.")]
        public string Zone { get; set; }

        [CliArg("common", "true = all zones instead of 'zone' (dont_paint and clear only).")]
        public bool? Common { get; set; }

        [CliArg("by", "ai (default), island, other_meshes (dont_paint only) or mask (clear only, its default).")]
        public string By { get; set; }

        [CliArg("size", "Size of the AI part (by=ai): auto (default), fine or coarse.")]
        public string Size { get; set; }
    }
}
#endif
