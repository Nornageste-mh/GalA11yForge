namespace GalA11yForge.Generators.Templates;

/// <summary>
/// NOTICE-A11Y.txt 模板：本补丁的 MIT 许可证全文 + 来源/边界声明。
/// 明确：TyranoScript 引擎本体不随包分发；未复制第三方插件代码。
/// </summary>
internal static class TyranoNoticeTemplate
{
    public const string Text = """
GalA11y TyranoScript 无障碍注入补丁 — NOTICE / LICENSES
=======================================================

生成工具：GalA11y Forge {{VERSION}}（https://github.com/ 由发布者提供）

1) 本补丁的许可证（MIT）
------------------------
MIT License

Copyright (c) 2026 GalA11y Forge contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

2) 来源与边界
-------------
- 本补丁是 GalA11y Forge 的原创实现：只使用公开的 DOM 结构（#root_layer_system、
  .message_inner、span.current_span、.chara_name_area、div.glink_button、.backlog_text）
  与标准 aria-live 无障碍能力；未复制任何第三方插件源码。
- TyranoScript 引擎本体不在本包内，也不得由本包再分发；使用游戏自带的引擎运行时。
- 本补丁与游戏作者/发行商无隶属关系；安装前请先备份 index.html（安装脚本会自动备份）。
- 已知限制与未验证项见 README-A11Y.txt；本补丁不保证对魔改主题/自定义 UI 生效。

3) 第三方提及
-------------
- TyranoScript（https://tyrano.jp/）为其 respective 作者的软件；本项目仅生成注入脚本，
  不包含其代码或资源。
- 若你的游戏或其它插件带有各自的许可，请一并遵守；本补丁不改变它们的许可。
""";
}
