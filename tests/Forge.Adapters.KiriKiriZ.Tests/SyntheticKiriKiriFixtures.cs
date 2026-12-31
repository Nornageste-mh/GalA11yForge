using System.Security.Cryptography;
using System.Text;

namespace GalA11yForge.Adapters.KiriKiriZ.Tests;

/// <summary>
/// M0 合成样本夹具（S1 正例 + S2 反例集）：
/// 纯合成字节构造（不含任何商业游戏资源或台词），用于 M0–M3 全流程隔离测试。
/// </summary>
internal static class SyntheticKiriKiriFixtures
{
    private static readonly byte[] Xp3Magic = [0x58, 0x50, 0x33, 0x0D, 0x0A, 0x20, 0x0A, 0x1A, 0x8B, 0x67, 0x01];

    public static string CreateTempRoot(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"gala11y-kkz-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>S1 合成正例：32 位 x86 exe + XP3 魔数 + .xp3.sig + 既有 plugin/。</summary>
    public static string CreateS1Positive(string parentDir)
    {
        var dir = Path.Combine(parentDir, "S1_KiriKiriZ_x86");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "plugin"));
        WriteMinimalPe(Path.Combine(dir, "game.exe"), is64Bit: false);
        WriteXp3(Path.Combine(dir, "data.xp3"));
        File.WriteAllText(Path.Combine(dir, "data.xp3.sig"), "synthetic-sig");
        return dir;
    }

    /// <summary>S2 反例：KiriKiri 2（无 .xp3.sig，PE 含 TVP(KIRIKIRI)）。</summary>
    public static string CreateS2KiriKiri2(string parentDir)
    {
        var dir = Path.Combine(parentDir, "S2_KiriKiri2");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "plugin"));
        WriteMinimalPe(Path.Combine(dir, "game.exe"), is64Bit: false, extraAscii: "TVP(KIRIKIRI)");
        WriteXp3(Path.Combine(dir, "data.xp3"));
        return dir;
    }

    /// <summary>S2 反例：64 位 x64 进程。</summary>
    public static string CreateS2X64(string parentDir)
    {
        var dir = Path.Combine(parentDir, "S2_KiriKiriZ_x64");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "plugin"));
        WriteMinimalPe(Path.Combine(dir, "game64.exe"), is64Bit: true);
        WriteXp3(Path.Combine(dir, "data.xp3"));
        File.WriteAllText(Path.Combine(dir, "data.xp3.sig"), "synthetic-sig");
        return dir;
    }

    /// <summary>S2 反例：缺少既有 plugin/ 目录。</summary>
    public static string CreateS2MissingPluginDir(string parentDir)
    {
        var dir = Path.Combine(parentDir, "S2_NoPluginDir");
        Directory.CreateDirectory(dir);
        WriteMinimalPe(Path.Combine(dir, "game.exe"), is64Bit: false);
        WriteXp3(Path.Combine(dir, "data.xp3"));
        File.WriteAllText(Path.Combine(dir, "data.xp3.sig"), "synthetic-sig");
        return dir;
    }

    /// <summary>S2 反例：已存在同名独立插件。</summary>
    public static string CreateS2NameConflict(string parentDir)
    {
        var dir = CreateS1Positive(parentDir);
        WriteMinimalPe(Path.Combine(dir, "plugin", KiriKiriZConstants.PluginFileName), is64Bit: false);
        return dir;
    }

    /// <summary>S2 反例：已有外部补丁 plugin/a11y.dll。</summary>
    public static string CreateS2ExternalPatch(string parentDir)
    {
        var dir = CreateS1Positive(parentDir);
        File.WriteAllBytes(Path.Combine(dir, "plugin", "a11y.dll"), [0x4D, 0x5A, 0x00, 0x00]);
        return dir;
    }

    public static void WriteMinimalPe(string path, bool is64Bit, string? extraAscii = null)
    {
        var extra = string.IsNullOrEmpty(extraAscii) ? [] : Encoding.ASCII.GetBytes(extraAscii);
        var buf = new byte[0x80 + extra.Length];
        buf[0] = 0x4D; // 'M'
        buf[1] = 0x5A; // 'Z'
        buf[0x3C] = 0x40; // PE header offset = 0x40
        buf[0x40] = 0x50; // 'P'
        buf[0x41] = 0x45; // 'E'
        buf[0x42] = 0x00;
        buf[0x43] = 0x00;
        ushort machine = is64Bit ? (ushort)0x8664 : (ushort)0x014C;
        buf[0x44] = (byte)(machine & 0xFF);
        buf[0x45] = (byte)(machine >> 8);
        if (extra.Length > 0)
        {
            Array.Copy(extra, 0, buf, 0x80, extra.Length);
        }
        File.WriteAllBytes(path, buf);
    }

    private static void WriteXp3(string path)
    {
        var data = new byte[64];
        Array.Copy(Xp3Magic, data, Xp3Magic.Length);
        File.WriteAllBytes(path, data);
    }

    public static Dictionary<string, string> SnapshotDirectory(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            using var fs = File.OpenRead(file);
            map[rel] = Convert.ToHexString(SHA256.HashData(fs));
        }
        return map;
    }

    public static void SafeDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch { }
    }
}
