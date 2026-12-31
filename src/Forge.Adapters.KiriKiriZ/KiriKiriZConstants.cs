namespace GalA11yForge.Adapters.KiriKiriZ;

/// <summary>
/// KiriKiri Z 独立插件路线常量（仅新增本项目独有名称的 .tpm，不替换游戏原件，
/// 不在游戏目录放置 Prism / 厂商读屏 DLL / 账本 / 日志）。
/// </summary>
public static class KiriKiriZConstants
{
    public const string EngineId = "kirikiriz";
    public const string ResearchEngineId = "kirikiri_z";
    public const string AdapterVersion = "0.1.0.0";
    public const string DisplayName = "KiriKiri Z 独立插件适配器（x86 .tpm + x64 Prism 单一语音出口）";

    /// <summary>首批允许在既有 plugin/ 或程序根目录（当 plugin/ 含 .sig 签名约束时）新增本项目独有名称的独立插件。</summary>
    public const string PluginDirectoryName = "plugin";
    public const string PluginFileName = "GalA11y_KiriKiriZ.tpm";
    public const string PluginRelativePath = "plugin/GalA11y_KiriKiriZ.tpm";
    public const string RootPluginRelativePath = "GalA11y_KiriKiriZ.tpm";

    /// <summary>x86 独立插件到 x64 Prism 语音桥的当前用户本地命名管道名。</summary>
    public const string NamedPipeName = "GalA11y_KKZ";

    public static bool IsAllowedPluginRelativePath(string? relativePath) =>
        string.Equals(relativePath, PluginRelativePath, StringComparison.OrdinalIgnoreCase)
        || string.Equals(relativePath, RootPluginRelativePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>本提案核对的 Prism 上游固定版本（ethindp/prism v0.18.4，MPL-2.0）。</summary>
    public const string PrismPinnedVersion = "0.18.4";
    public const string PrismLicense = "MPL-2.0";
    public const string PrismDllName = "prism.dll";

    /// <summary>已知外部无障碍补丁标记（只读识别，绝不覆盖或叠加）。</summary>
    public static readonly string[] ExternalPatchMarkers =
    [
        "plugin/a11y.dll",
        "plugin/a11y6.dll",
        "plugin/a11y_speech.ini",
    ];
}
