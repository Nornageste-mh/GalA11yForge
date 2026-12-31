namespace GalA11yForge.TestFixtures;

/// <summary>仅测试生成器读取清单、替换命名空间和生成源码，不可用于编译、发布或安装。</summary>
internal static class SyntheticFramework
{
    public static string Create(string root)
    {
        var framework = Path.Combine(root, "Framework");
        Directory.CreateDirectory(Path.Combine(framework, "tools"));
        Directory.CreateDirectory(Path.Combine(framework, "platform"));
        Directory.CreateDirectory(Path.Combine(framework, "contract"));
        File.WriteAllText(Path.Combine(framework, "tools", "l1-files.txt"), "Speech.cs\n");
        File.WriteAllText(Path.Combine(framework, "platform", "Speech.cs"),
            "namespace A11yFramework\n{\n    internal static class Speech { }\n}\n");
        File.WriteAllText(Path.Combine(framework, "contract", "A11yHost.cs"),
            "namespace A11yFramework\n{\n    internal static class A11yHost { }\n}\n");
        return framework;
    }
}
