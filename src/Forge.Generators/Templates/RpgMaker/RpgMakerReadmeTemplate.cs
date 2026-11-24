namespace GalA11yForge.Generators.Templates;

/// <summary>
/// README-A11Y.txt 模板。面向玩家/汉化组：怎么装、怎么确认在朗读、怎么退出/卸载、已知限制。
/// 只写实际验证过的命令与副作用，不写“万能”“全自动全兼容”。
/// 占位符由生成器替换：{{ENGINE_LABEL}}、{{PLUGIN_FILE}}、{{PLUGIN_DIR}}、{{REGISTER_FILE}}、{{GAME_DIR}}、{{VERSION}}。
/// </summary>
internal static class RpgMakerReadmeTemplate
{
    public const string Text = """
GalA11y RPG Maker 无障碍插件（{{ENGINE_LABEL}}）
================================================
生成器版本：{{VERSION}}
生成时间以 forge.manifest.json 为准；本文件由生成器写出，重新生成会覆盖。

这是什么
--------
一个单文件 JS 插件（{{PLUGIN_FILE}}），给 {{ENGINE_LABEL}} 游戏加一个
隐藏的 aria-live 公告层：对话、选项、菜单/列表、名字框、地图名、存档列表、
战斗文字、滚动文本会通过读屏软件播报。
不上 BepInEx、不编译 DLL、不改 data/ 里的游戏数据。

推荐安装（一条命令）
--------------------
在 GalA11y Forge 发布包根目录执行（PowerShell）：

    .\app\forge.exe install --game "{{GAME_DIR}}"

它会按安装清单做这些事：
  1) 备份 {{REGISTER_FILE}}；
  2) 把 {{PLUGIN_FILE}} 复制到 {{PLUGIN_DIR}}；
  3) 在 {{REGISTER_FILE}} 的插件列表末尾注册 GalA11y_RPGMaker；
  4) 写安装清单，失败可回滚。
如果命令提示找不到 BepInEx，那是 Unity 游戏的提示；本游戏不需要 BepInEx，直接忽略即可。

也可以双击本目录的 install.ps1：先看它是否找到 forge.exe；找不到时按提示用
-ForgeExe 指定发布包里的 app\forge.exe。

怎么确认它真的在朗读
--------------------
1) 启动游戏，触发一段对话或打开菜单；
2) 看游戏根目录的 {{GAME_DIR}}\GalA11ySpeech.log：
   每行形如 [A11ySpeech] t=<时间> len=<字数> hash=<sha1 前 8 位> seq=<序号>，
   有新增行说明公告层正在工作（默认日志不含台词，只有字数与哈希）；
3) 可运行：

    .\app\forge.exe verify --game "{{GAME_DIR}}" --speech-log "{{GAME_DIR}}\GalA11ySpeech.log"

   没有提供日志时 verify 会如实报“朗读未验证”，不会假通过。
4) 本插件默认只写 aria-live（给运行中的读屏软件）；如果你没有开读屏软件，
   aria-live 不会自己发声，这是预期行为。

配置
----
用文本编辑器打开 {{PLUGIN_FILE}} 顶部的 config（或插件管理器参数 / 在其它插件里设置
window.GalA11yConfig）：
  - lang：朗读语言提示，默认 'zh-CN'；
  - useSpeechSynthesis：默认 false（只走 aria-live）；改成 true 可改用系统语音合成，
    此时不再写 aria-live，避免双读；
  - textLog：默认 false；改成 true 会把朗读原文写入 GalA11ySpeech.text.log（含剧透，
    只在排查问题/开发时开）；
  - typewriterFallback：默认 false；逐字显示时等整句显示完再补播一次，默认关闭以免重复。
改完不需要重新生成插件；重新运行 install 也不会覆盖你自己改的配置，除非你删掉插件后重装。

怎么卸载 / 回滚
--------------
本目录里没有 app\，不要直接双击 uninstall.ps1 等它自己找 forge.exe。
请回到 GalA11y Forge 发布包根目录执行：

    .\app\forge.exe verify --rollback --game "{{GAME_DIR}}"

如果已经双击了 uninstall.ps1，它会提示找不到 forge.exe；这时在 PowerShell 里用
-ForgeExe 指定发布包里的 exe：

    .\uninstall.ps1 -Game "{{GAME_DIR}}" -ForgeExe "<发布包>\app\forge.exe"

回滚会按安装清单恢复 {{REGISTER_FILE}} 并删除本插件，不会删除你的存档、data/ 或别的插件。
重复回滚是安全的。

已知限制（如实说明）
--------------------
- 本插件尚未在真实 RPG Maker MV/MZ 游戏上做盲人真机听辨；请把实际遇到的问题反馈回来。
- 其它插件（Yanfly/VisuStella 等）如果重写了同一个窗口函数，可能覆盖本插件的钩子，
  导致部分文本不朗读；本插件只做“最后加载 + wrapper + 失败只 console.warn”，不保证全兼容。
- 图片里的文字、画面内绘制文字、插件注入的自定义窗口不在覆盖范围内。
- 逐字显示时，整句朗读通常在消息开始后 30ms 播报；极长文本可能被读屏截断。
- 默认日志不含台词（隐私）；需要原文请开 textLog，但那会泄露剧情。
- 本插件只通过窗口/文本钩子工作，不能替代读屏软件本身；请先确认读屏软件可用。

许可
----
MIT。生成物参考并改编自 aefren/fear-and-hunger-accessibility 与
craigbrett17/rpgmaker-mv-access；完整版权与 MIT 全文见 NOTICE-A11Y.txt。
""";
}
