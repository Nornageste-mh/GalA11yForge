using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui.Tests;

/// <summary>
/// 助记符不唯一时，WinForms 会把「Alt+字母」分给第一个匹配控件，
/// 界面上写的字母就成了谎话；所以这里把唯一性钉死。
/// </summary>
public sealed class ShortcutTests
{
    [Fact]
    public void EveryCommandHasAShortcut()
    {
        var kinds = ForgeShortcuts.Buttons.Select(button => button.Kind).ToList();

        Assert.Equal(ForgeCommands.AllOrdered.Count, kinds.Count);
        Assert.Equal(kinds.Count, kinds.Distinct().Count());
        foreach (var descriptor in ForgeCommands.AllOrdered)
        {
            Assert.Contains(descriptor.Kind, kinds);
        }
    }

    [Fact]
    public void CommandMnemonicsAreUnique()
    {
        var mnemonics = ForgeShortcuts.Buttons.Select(button => char.ToUpperInvariant(button.Mnemonic)).ToList();

        Assert.Equal(mnemonics.Count, mnemonics.Distinct().Count());
    }

    [Fact]
    public void UiActionMnemonicsAreUniqueAndDoNotCollideWithCommands()
    {
        var all = ForgeShortcuts.AllMnemonics().Select(char.ToUpperInvariant).ToList();

        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Contains(ForgeShortcuts.OneClick, all);
        Assert.Contains(ForgeShortcuts.Stop, all);
        Assert.Contains(ForgeShortcuts.ClearResult, all);
        Assert.Contains(ForgeShortcuts.ReadResult, all);
    }

    [Fact]
    public void InputMnemonicsAreDigits()
    {
        Assert.Equal(9, ForgeShortcuts.InputMnemonics.Count);
        Assert.All(ForgeShortcuts.InputMnemonics, mnemonic => Assert.True(char.IsDigit(mnemonic)));
    }

    [Fact]
    public void MnemonicOf_MatchesDescriptorTitle()
    {
        Assert.Equal('D', ForgeShortcuts.MnemonicOf(ForgeCommandKind.Detect));
        Assert.Equal('R', ForgeShortcuts.MnemonicOf(ForgeCommandKind.Rollback));
    }

    [Fact]
    public void MnemonicOf_ThrowsForUnknownCommand()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ForgeShortcuts.MnemonicOf((ForgeCommandKind)99));
    }

    [Fact]
    public void OneClick_NeverWritesToGame()
    {
        Assert.NotEmpty(ForgeCommands.OneClickSequence);
        foreach (var kind in ForgeCommands.OneClickSequence)
        {
            var descriptor = ForgeCommands.Of(kind);
            Assert.False(descriptor.WritesToGame, descriptor.Title);
            Assert.False(descriptor.RequiresConfirmation, descriptor.Title);
        }
    }

    [Fact]
    public void WriteCommandsRequireConfirmation()
    {
        var writing = ForgeCommands.AllOrdered.Where(descriptor => descriptor.WritesToGame).ToList();

        // 0.2.90：一键流水线与续跑流水线会自动安装，也属于写游戏目录的命令。
        Assert.Equal(4, writing.Count);
        Assert.All(writing, descriptor => Assert.True(descriptor.RequiresConfirmation, descriptor.Title));
        Assert.Contains(ForgeCommands.Install, writing);
        Assert.Contains(ForgeCommands.Rollback, writing);
        Assert.Contains(ForgeCommands.Auto, writing);
        Assert.Contains(ForgeCommands.AutoResume, writing);
    }

    [Fact]
    public void Of_ThrowsForUnknownCommand()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ForgeCommands.Of((ForgeCommandKind)99));
    }

    [Fact]
    public void RollbackReusesVerifyCliName_ButKeepsItsOwnTitle()
    {
        Assert.Equal("verify", ForgeCommands.Rollback.CliName);
        Assert.Equal("回滚补丁", ForgeCommands.Rollback.Title);
        Assert.Equal(new[] { "--rollback" }, ForgeCommands.Rollback.FixedArguments);
        Assert.Empty(ForgeCommands.Verify.FixedArguments);
    }

    [Fact]
    public void NewCommands_UseUAndK()
    {
        Assert.Equal('U', ForgeShortcuts.MnemonicOf(ForgeCommandKind.BuildReuse));
        Assert.Equal('K', ForgeShortcuts.MnemonicOf(ForgeCommandKind.Diagnose));

        Assert.Contains(ForgeShortcuts.Buttons, shortcut => shortcut.Kind == ForgeCommandKind.BuildReuse && shortcut.Mnemonic == 'U');
        Assert.Contains(ForgeShortcuts.Buttons, shortcut => shortcut.Kind == ForgeCommandKind.Diagnose && shortcut.Mnemonic == 'K');
        // 新键必须真的空闲：在全部助记符里各只出现一次（唯一性检查的聚焦版）。
        var all = ForgeShortcuts.AllMnemonics();
        Assert.Equal(1, all.Count(mnemonic => mnemonic == 'U'));
        Assert.Equal(1, all.Count(mnemonic => mnemonic == 'K'));
        Assert.Equal(1, all.Count(mnemonic => mnemonic == 'W'));
        Assert.Equal(1, all.Count(mnemonic => mnemonic == 'Z'));
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void EveryShortcutHasReadableTooltipWithItsAltKey()
    {
        foreach (var shortcut in ForgeShortcuts.Buttons)
        {
            Assert.False(string.IsNullOrWhiteSpace(shortcut.Tooltip), shortcut.Kind.ToString());
            Assert.Contains($"Alt+{shortcut.Mnemonic}", shortcut.Tooltip, StringComparison.Ordinal);
        }
    }
}
