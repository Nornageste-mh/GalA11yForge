namespace GalA11yForge.Adapters.RpgMaker;

/// <summary>RPG Maker MV/MZ 只读目录布局：MV 在 www/js，MZ 在 js（与现有适配器一致）。</summary>
internal static class RpgMakerScanLayout
{
    public static string JsRoot(string gameDirectory, bool isMz)
        => Path.Combine(gameDirectory, isMz ? "js" : Path.Combine("www", "js"));

    public static string CoreFileName(bool isMz) => isMz ? "rmmz_core.js" : "rpg_core.js";

    public static string CoreRelativePath(bool isMz) => isMz ? "js/rmmz_core.js" : "www/js/rpg_core.js";
}
