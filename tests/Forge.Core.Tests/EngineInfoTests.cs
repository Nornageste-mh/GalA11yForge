using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Tests;

/// <summary>EngineInfo 与 EngineDetection 的同构映射（0.2.88 设计文档 §3 的对外 schema）。</summary>
public class EngineInfoTests
{
    [Fact]
    public void FromDetection_CopiesFields_AndDoesNotAliasEvidence()
    {
        var detection = new EngineDetection
        {
            SchemaVersion = 1,
            Family = "rpgmaker_mv",
            Version = "1.6.2",
            Bitness = 64,
            Confidence = 0.92,
            Evidence = { "file:www/js/rpg_core.js", "measured:version 1.6.2" },
        };

        var info = EngineInfo.FromDetection(detection);

        Assert.Equal("rpgmaker_mv", info.Family);
        Assert.Equal("1.6.2", info.Version);
        Assert.Equal(64, info.Bitness);
        Assert.Equal(0.92, info.Confidence, precision: 6);
        Assert.Equal(detection.Evidence, info.Evidence);

        // 证据列表不能共享引用：改 info 不能反向改检测结论。
        info.Evidence.Add("file:extra");
        Assert.DoesNotContain("file:extra", detection.Evidence);
    }

    [Fact]
    public void ToDetection_RoundTripsAndKeepsNullVersion()
    {
        var info = new EngineInfo
        {
            Family = "rpgmaker_mv_mz",
            Version = null,
            Bitness = 0,
            Confidence = 0.5,
            Evidence = { "conflict:rpgmaker_mv 与 rpgmaker_mz 的结构指纹同时成立" },
        };

        var detection = info.ToDetection();

        Assert.Equal(1, detection.SchemaVersion);
        Assert.Equal("rpgmaker_mv_mz", detection.Family);
        Assert.Null(detection.Version);
        Assert.Equal(0, detection.Bitness);
        Assert.Equal(0.5, detection.Confidence, precision: 6);
        Assert.Single(detection.Evidence);
        Assert.NotSame(info.Evidence, detection.Evidence);

        var back = EngineInfo.FromDetection(detection);
        Assert.Equal(info.Family, back.Family);
        Assert.Equal(info.Version, back.Version);
        Assert.Equal(info.Confidence, back.Confidence, precision: 6);
        Assert.Equal(info.Evidence, back.Evidence);
    }

    [Fact]
    public void Defaults_AreUnknownAndEmpty()
    {
        var info = new EngineInfo();

        Assert.Equal("unknown", info.Family);
        Assert.Null(info.Version);
        Assert.Equal(0, info.Bitness);
        Assert.Equal(0, info.Confidence);
        Assert.Empty(info.Evidence);
    }

    [Fact]
    public void FromDetection_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => EngineInfo.FromDetection(null!));
    }
}
