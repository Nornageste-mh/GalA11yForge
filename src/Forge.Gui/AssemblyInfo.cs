using System.Runtime.CompilerServices;

// GUI 单测要直接验证「按了被禁用的 Alt+字母 会把原因播报出来」，为此暴露个别 internal 入口给测试程序集。
[assembly: InternalsVisibleTo("Forge.Gui.Tests")]
