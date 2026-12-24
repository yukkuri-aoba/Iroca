// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    /// <summary>
    /// AI に見せるツール（iroca_inspect・iroca_recolor・iroca_open）の説明文。MCP for Unity の連携（Code/McpIntegration）と
    /// 公式の Unity CLI の連携（Code/PipelineIntegration）が、同じ文をここから参照する（AI とマニュアルで書き方を 1 つにするため）。
    /// 属性の引数に使うので const。AI が読むので英語。
    /// </summary>
    internal static class AutomationToolText {
        public const string InspectDescription =
            "Iroca (avatar texture recolor tool), step 1: find what to recolor. No target: lists the scene's avatars (root objects "
            + "with renderers). A scene object ('Avatar/Body', a unique name or '#instanceID'): lists the main textures under it with "
            + "their materials and Iroca recipes. A texture, material or recipe asset path: returns its main colors (hex, coverage), a click "
            + "position 'uv' (bottom-left origin) inside each, 'thumbnail' (a PNG with a ring at each uv), the current zones and masks, and "
            + "the meshes that use it. Open the thumbnail, then pass the uv of the part to change as 'at' to iroca_recolor. Every result also "
            + "reports whether NDMF and the AI can be used, and the preset names. To check a result, pass 'points' ([[u,v],...]): for each spot it "
            + "returns the color before and after, the zone painting it, each zone's selection strength and masks, and its mesh and UV island. "
            + "'points' or coverage=true runs the recolor once, which takes a moment on a large texture. 'outdatedRecipes' lists recipes made "
            + "with an earlier Iroca whose result can look different in this version (recoloring and registering again marks them current).";

        public const string InspectTarget =
            "Scene object path/name/'#instanceID', or a texture/material asset path (Assets/...). Omit to list the scene.";

        public const string InspectMaxColors = "Maximum number of main colors to return for a texture (1-16, default 8).";

        public const string InspectPoints = "Spots to examine on a texture: [[u,v],...] (bottom-left origin, up to 32).";

        public const string InspectCoverage = "true = also return each zone's approximate share of the opaque pixels ('approxCoverage').";

        public const string RecolorDescription =
            "Iroca step 2: recolor parts of a texture like the Iroca window does. Each 'changes' entry becomes one zone "
            + "{name, at:[u,v] or from:'#RRGGBB', to:'#RRGGBB'} and changes every pixel of that color (with its shading), not only "
            + "the clicked spot; send the same name to redo a zone. Existing zones are kept unless reset=true. To limit a zone like the "
            + "window's right-click menu, add 'masks': {op:'dont_paint' (keep this part unpainted), 'only' (paint only this part), 'paint' "
            + "(also paint this part), at:[u,v], zone:name} applies to the part the AI finds at that spot; "
            + "by:'island' uses the mesh's UV island instead, and size:'fine'/'coarse' picks a smaller or larger AI part. "
            + "op:'clear' removes the mask at that spot exactly as the operation that put it there painted it (no AI; "
            + "by:'ai'/'island' clears only inside that part instead). Masks are applied "
            + "after 'changes' and before auto-tune. apply='avatar' "
            + "(default) registers it on the avatar non-destructively (shows in the Scene view, applied at upload; needs NDMF, not in "
            + "Play mode; this tool cannot unregister it: to take it back, the user presses Ctrl+Z (Cmd+Z on Mac) or removes the recipe from the "
            + "Iroca Recolor component, while 'remove'/'reset' only change the zones); 'png' writes a PNG under Assets/ (an existing file is replaced only with overwrite=true); "
            + "'preview' saves nothing. New zones are auto-tuned (uses the AI; the first run on a texture can take a minute). Open the "
            + "returned 'preview' image (left=before, middle=after, right=changed pixels in magenta) to check. Call it one at a time: "
            + "a call made while another is running is refused.";

        public const string RecolorTexture = "Texture or material asset path (Assets/...).";

        public const string RecolorChanges =
            "[{\"name\":\"skirt\",\"at\":[u,v],\"to\":\"#1A2B5C\"}]. 'from':'#RRGGBB' instead of 'at' picks by color. Unity color names like \"navy\" also work.";

        public const string RecolorMasks =
            "[{\"op\":\"dont_paint\",\"at\":[u,v],\"zone\":\"skirt\"}]. op: dont_paint, only, paint or clear. zone can be omitted if there is one zone; common:true targets all zones (dont_paint, clear). by: ai (default), island, other_meshes (dont_paint only) or mask (clear only, its default: what the earlier operation painted there, no AI). size (ai): auto, fine or coarse.";

        public const string RecolorRemove = "Zone names to remove.";

        public const string RecolorReset = "true = discard the existing zones and masks first.";

        public const string RecolorPreset = "Start from this Iroca preset (file path, name or JSON) instead of the existing zones.";

        public const string RecolorApply =
            "'avatar' (default): register on the avatar (needs NDMF; not in Play mode); 'png': write a PNG; 'preview': save nothing.";

        public const string RecolorAvatar = "Scene object to register on (default: the one that uses the texture).";

        public const string RecolorOutput = "PNG path under Assets/ for apply='png' (default: <texture>_recolored.png next to it).";

        public const string RecolorOverwrite = "true = replace an existing file at the PNG path (default: refuse). Ask the user first.";

        public const string RecolorAutoTune = "false = skip auto-tune (default true).";

        public const string OpenDescription =
            "Iroca step 3 (optional): open a texture in the Iroca window so the user can fine-tune it by hand. "
            + "Target: a recipe, texture or material asset path, or a scene object that has one Iroca recipe.";

        public const string OpenTarget = "Recipe/texture/material asset path, or a scene object with an Iroca recipe.";
    }
}
