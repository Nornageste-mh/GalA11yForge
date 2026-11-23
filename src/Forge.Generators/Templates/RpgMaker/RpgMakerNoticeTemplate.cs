namespace GalA11yForge.Generators.Templates;

/// <summary>
/// NOTICE-A11Y.txt：生成物里必须原样保留两段上游 MIT 版权与许可全文（aefren 与 Craig Brett）。
/// 许可证文本是硬性要求，改生成器时不要删段、不要换许可证。
/// </summary>
internal static class RpgMakerNoticeTemplate
{
    /// <summary>aefren/fear-and-hunger-accessibility 的 MIT 许可段（含其改编声明）。</summary>
    public const string AefrenMitText = """
aefren/fear-and-hunger-accessibility
https://github.com/aefren/fear-and-hunger-accessibility

MIT License

Copyright (c) 2026 aefren (Fear & Hunger Accessibility Mod)

Portions of this project -- the ScreenReaderAccess, WallBump, and
InteractableElementsMenu plugins -- are adapted from rpgmaker-mv-access by
Craig Brett (https://github.com/craigbrett17/rpgmaker-mv-access),
Copyright (c) Craig Brett, and are used under the MIT License.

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
""";

    /// <summary>craigbrett17/rpgmaker-mv-access 的 MIT 许可段。</summary>
    public const string CraigBrettMitText = """
craigbrett17/rpgmaker-mv-access
https://github.com/craigbrett17/rpgmaker-mv-access

MIT License

Copyright (c) Craig Brett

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
""";

    private const string Header = """
GalA11y RPG Maker 插件（GalA11y_RPGMaker.js）— 许可证与署名
================================================================

本插件由 GalA11y Forge 生成，按 MIT 许可证发布：
Copyright (c) 2026 GalA11y Forge contributors
（MIT 全文见本文件末尾，与下列上游许可同一份文本。）

生成逻辑参考并改编自以下两个 MIT 上游项目；按 MIT 要求，以下两段版权与
许可全文随插件一起保留。上游的完整源码中没有复制本插件未覆盖的游戏专用逻辑。

----------------------------------------------------------------
上游 1
""";

    private const string Middle = """

----------------------------------------------------------------
上游 2
""";

    private const string Footer = """

----------------------------------------------------------------
我们自己的许可（MIT）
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

说明：上游 2（craigbrett17/rpgmaker-mv-access）的许可文本已完整保留在
「上游 2」段落中；本文件不涉及任何第三方二进制组件。
""";

    /// <summary>组合完整 NOTICE 文本（不渲染、无占位符）。</summary>
    public static string Render() => Header + AefrenMitText + Middle + CraigBrettMitText + Footer;
}
