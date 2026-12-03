using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui.Tests;

/// <summary>
/// 0.2.87 新增的两个命令与 Ren'Py 一键修复：
/// 契约是「GUI 的按钮 = CLI 的一条命令」，所以这里把 CliName、固定参数、
/// 是否写游戏目录、是否要二次确认全部钉死，防止 GUI 悄悄多传/少传参数。
/// </summary>
public sealed class CommandsTests
{
    [Fact]
    public void BuildReuse_IsBuildWithReuseFlag()
    {
        var descriptor = ForgeCommands.Of(ForgeCommandKind.BuildReuse);

        Assert.Equal("build", descriptor.CliName);
        Assert.Equal("复用构建", descriptor.Title);
        Assert.Equal(new[] { "--reuse" }, descriptor.FixedArguments);
        Assert.True(descriptor.RequiresGame);
        Assert.False(descriptor.WritesToGame);
        Assert.False(descriptor.RequiresConfirmation);
        Assert.False(descriptor.SupportsForce);
    }

    [Fact]
    public void Diagnose_IsItsOwnCliCommand()
    {
        var descriptor = ForgeCommands.Of(ForgeCommandKind.Diagnose);

        Assert.Equal("diagnose", descriptor.CliName);
        Assert.Equal("诊断/修复简报", descriptor.Title);
        Assert.Empty(descriptor.FixedArguments);
        Assert.True(descriptor.RequiresGame);
        Assert.False(descriptor.WritesToGame);
        Assert.False(descriptor.RequiresConfirmation);
        Assert.False(descriptor.SupportsForce);
    }

    [Fact]
    public void AllOrdered_FollowsVisualAndTabOrder()
    {
        var expected = new[]
        {
            ForgeCommandKind.Detect,
            ForgeCommandKind.Analyze,
            ForgeCommandKind.Generate,
            ForgeCommandKind.Build,
            ForgeCommandKind.BuildReuse,
            ForgeCommandKind.Report,
            ForgeCommandKind.Install,
            ForgeCommandKind.Verify,
            ForgeCommandKind.Diagnose,
            ForgeCommandKind.Doctor,
            ForgeCommandKind.Rollback,
            ForgeCommandKind.Auto,
            ForgeCommandKind.AutoResume,
        };

        Assert.Equal(expected, ForgeCommands.AllOrdered.Select(descriptor => descriptor.Kind));
        Assert.Equal(13, ForgeCommands.AllOrdered.Count);
    }

    [Fact]
    public void Auto_UsesAutoCliAndInstallsAfterConfirmation()
    {
        var descriptor = ForgeCommands.Of(ForgeCommandKind.Auto);

        Assert.Equal("auto", descriptor.CliName);
        Assert.Equal("一键流水线", descriptor.Title);
        Assert.Empty(descriptor.FixedArguments);
        Assert.True(descriptor.RequiresGame);
        Assert.True(descriptor.WritesToGame);
        Assert.True(descriptor.RequiresConfirmation);
        Assert.True(descriptor.SupportsForce);
        Assert.Contains("Alt 加 W", descriptor.AccessibleDescription, StringComparison.Ordinal);
        Assert.DoesNotContain("鼠标", descriptor.AccessibleDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void AutoResume_ReusesAutoCliWithResumeFlag()
    {
        var descriptor = ForgeCommands.Of(ForgeCommandKind.AutoResume);

        Assert.Equal("auto", descriptor.CliName);
        Assert.Equal("续跑流水线", descriptor.Title);
        Assert.Equal(new[] { "--resume" }, descriptor.FixedArguments);
        Assert.True(descriptor.WritesToGame);
        Assert.True(descriptor.RequiresConfirmation);
        Assert.Contains("Alt 加 Z", descriptor.AccessibleDescription, StringComparison.Ordinal);
        Assert.DoesNotContain("鼠标", descriptor.AccessibleDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void NewCommands_HaveReadableNameAndShortcutInWriting()
    {
        foreach (var descriptor in new[]
                 {
                     ForgeCommands.BuildReuse, ForgeCommands.Diagnose, ForgeCommands.Auto, ForgeCommands.AutoResume,
                 })
        {
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Title), descriptor.Kind.ToString());
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Description), descriptor.Title);
            Assert.False(string.IsNullOrWhiteSpace(descriptor.AccessibleDescription), descriptor.Title);
            // 盲人用户只有键盘：文案里不能出现需要鼠标的说法。
            Assert.DoesNotContain("鼠标", descriptor.AccessibleDescription, StringComparison.Ordinal);
            Assert.DoesNotContain("双击", descriptor.AccessibleDescription, StringComparison.Ordinal);
            // 可访问描述里要能听到快捷键。
            Assert.Contains($"Alt 加 {ForgeShortcuts.MnemonicOf(descriptor.Kind)}", descriptor.AccessibleDescription, StringComparison.Ordinal);
        }

        Assert.Equal('U', ForgeShortcuts.MnemonicOf(ForgeCommandKind.BuildReuse));
        Assert.Equal('K', ForgeShortcuts.MnemonicOf(ForgeCommandKind.Diagnose));
        Assert.Equal('W', ForgeShortcuts.MnemonicOf(ForgeCommandKind.Auto));
        Assert.Equal('Z', ForgeShortcuts.MnemonicOf(ForgeCommandKind.AutoResume));
    }

    [Fact]
    public void EveryDescriptorHasNonEmptyTitle()
    {
        Assert.All(ForgeCommands.AllOrdered, descriptor => Assert.False(string.IsNullOrWhiteSpace(descriptor.Title)));
    }

    [Fact]
    public void RenpyOneClick_SkipsBuildAndInstallsInstead()
    {
        var sequence = ForgeCommands.OneClickSequenceFor("renpy");

        Assert.Equal(
            new[]
            {
                ForgeCommandKind.Detect,
                ForgeCommandKind.Analyze,
                ForgeCommandKind.Generate,
                ForgeCommandKind.Install,
                ForgeCommandKind.Verify,
            },
            sequence);
        Assert.DoesNotContain(ForgeCommandKind.Build, sequence);
        Assert.Contains(ForgeCommandKind.Install, sequence);
        Assert.Equal(ForgeCommands.RenpyOneClickSequence, sequence);
    }

    [Fact]
    public void OtherEngines_KeepTheOriginalFourStepOneClick()
    {
        Assert.Equal(ForgeCommands.OneClickSequence, ForgeCommands.OneClickSequenceFor("unity_mono"));
        Assert.Equal(ForgeCommands.OneClickSequence, ForgeCommands.OneClickSequenceFor(null));
        Assert.Equal(ForgeCommands.OneClickSequence, ForgeCommands.OneClickSequenceFor("  "));

        Assert.False(ForgeCommands.IsRenpy("unity_il2cpp"));
        Assert.False(ForgeCommands.IsRenpy("unknown"));
        Assert.True(ForgeCommands.IsRenpy("renpy"));
        Assert.True(ForgeCommands.IsRenpy("RenPy"));
        Assert.True(ForgeCommands.IsRenpy(" renpy "));
    }

    [Fact]
    public void RenpyInstallStep_StillRequiresConfirmation()
    {
        // 默认一键仍然不写游戏目录；Ren'Py 路线会多出「安装」，但它必须带二次确认，不能静默改写游戏。
        Assert.All(
            ForgeCommands.OneClickSequence,
            kind => Assert.False(ForgeCommands.Of(kind).WritesToGame));

        foreach (var kind in ForgeCommands.RenpyOneClickSequence)
        {
            var descriptor = ForgeCommands.Of(kind);
            if (descriptor.WritesToGame)
            {
                Assert.True(descriptor.RequiresConfirmation, descriptor.Title);
            }
        }
    }

    [Theory]
    [InlineData("rpgmaker_mv")]
    [InlineData("rpgmaker_mz")]
    [InlineData("rpgmaker_mv_mz")]
    [InlineData(" RPGMAKER_MV ")]
    public void RpgMakerOneClick_SkipsBuildAndInstallsInstead(string family)
    {
        // RPG Maker 是纯 JS 插件：没有 dotnet 构建步，一键改成 生成 → 安装 → 自检。
        var sequence = ForgeCommands.OneClickSequenceFor(family);

        Assert.Equal(
            new[]
            {
                ForgeCommandKind.Detect,
                ForgeCommandKind.Analyze,
                ForgeCommandKind.Generate,
                ForgeCommandKind.Install,
                ForgeCommandKind.Verify,
            },
            sequence);
        Assert.DoesNotContain(ForgeCommandKind.Build, sequence);
        Assert.Equal(ForgeCommands.RpgMakerOneClickSequence, sequence);
        Assert.True(ForgeCommands.IsRpgMaker(family));
    }

    [Fact]
    public void RpgMakerInstallStep_StillRequiresConfirmation()
    {
        // 一键不弹安装确认就直接写游戏目录是不允许的；RPG Maker 路线同样要确认。
        foreach (var kind in ForgeCommands.RpgMakerOneClickSequence)
        {
            var descriptor = ForgeCommands.Of(kind);
            if (descriptor.WritesToGame)
            {
                Assert.True(descriptor.RequiresConfirmation, descriptor.Title);
            }
        }
    }

    [Theory]
    [InlineData("tyranoscript")]
    [InlineData(" TyranoScript ")]
    [InlineData("TYRANOSCRIPT")]
    public void TyranoOneClick_SkipsBuildAndInstallsInstead(string family)
    {
        // TyranoScript 是纯 JS 注入：没有 dotnet 构建步，一键改成 生成 → 安装 → 自检。
        var sequence = ForgeCommands.OneClickSequenceFor(family);

        Assert.Equal(
            new[]
            {
                ForgeCommandKind.Detect,
                ForgeCommandKind.Analyze,
                ForgeCommandKind.Generate,
                ForgeCommandKind.Install,
                ForgeCommandKind.Verify,
            },
            sequence);
        Assert.DoesNotContain(ForgeCommandKind.Build, sequence);
        Assert.Equal(ForgeCommands.TyranoOneClickSequence, sequence);
        Assert.True(ForgeCommands.IsTyrano(family));
        Assert.False(ForgeCommands.IsTyrano("renpy"));
        Assert.False(ForgeCommands.IsTyrano("rpgmaker_mv"));
    }

    [Fact]
    public void TyranoInstallStep_StillRequiresConfirmation()
    {
        // Tyrano 安装会改写 index.html；一键里必须仍是带确认的步骤，不能静默写游戏目录。
        foreach (var kind in ForgeCommands.TyranoOneClickSequence)
        {
            var descriptor = ForgeCommands.Of(kind);
            if (descriptor.WritesToGame)
            {
                Assert.True(descriptor.RequiresConfirmation, descriptor.Title);
            }
        }
    }
}
