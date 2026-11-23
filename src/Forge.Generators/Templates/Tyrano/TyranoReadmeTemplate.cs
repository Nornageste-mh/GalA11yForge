namespace GalA11yForge.Generators.Templates;

/// <summary>
/// README-A11Y.txt 模板：给玩家/汉化组看的安装、确认朗读、配置、卸载与已知限制。
/// 不写“万能/100% 兼容”，明确标注未真机验证与依赖的 DOM 结构。
/// 占位符由生成器按当前 plan 替换。
/// </summary>
internal static class TyranoReadmeTemplate
{
    public const string Text = """
GalA11y TyranoScript 无障碍注入补丁
====================================

版本：{{VERSION}}
引擎：{{ENGINE_LABEL}}
生成目录：{{GAME_DIR}}

这是什么
--------
本补丁只做一件事：把 TyranoScript 游戏当前显示的台词、名字、选项，
推送到页面里一个隐藏的 aria-live 区域，让屏幕阅读器（NVDA / 讲述人 / VoiceOver）
直接朗读出来。它不依赖 Tolk/SAPI，不改游戏剧本、图片、音频，也不替换游戏文件；
唯一的改动是在 index.html 里追加一行 script 标签（会先备份）。

文件清单（共 6 件）
-------------------
  {{PLUGIN_FILE}}       —— 注入到浏览器的单文件脚本（ES5，旧 Chromium 兼容）
  install.ps1           —— 独立安装脚本（备份并修改 index.html，复制插件）
  uninstall.ps1         —— 幂等回滚脚本（还原 index.html，删除插件目录）
  forge.manifest.json   —— 生成账本（文件 SHA256、planFingerprint，供 --reuse/防覆盖）
  README-A11Y.txt       —— 本文件
  NOTICE-A11Y.txt       —— MIT 许可与来源说明

1. 安装
-------
推荐（不依赖其它工具）：
  1) 打开 PowerShell，进入本目录；
  2) 执行：
       powershell -ExecutionPolicy Bypass -File .\install.ps1 -Game "{{GAME_DIR}}"
  3) 脚本会：
       - 把 index.html 备份为 index.html.gala11y.bak（已存在则不覆盖）；
       - 在 </body> 前插入
           <script src="./{{PLUGIN_DIR}}/{{PLUGIN_FILE}}"></script>
       - 把 {{PLUGIN_FILE}} 复制到 {{PLUGIN_DIR}}\；
       - index.html 已经有注入标记时跳过，不会重复插入。

如果你用的是 GalA11y Forge 发布包（0.2.89+ 且已接入 Tyrano 适配器），也可以：
       .\app\forge.exe install --game "{{GAME_DIR}}"
后者会走统一安装器：逐文件备份、写安装账本、支持 verify 与 rollback。

2. 确认它真的在朗读
-------------------
  1) 先备份/确认你开了屏幕阅读器（NVDA 等），并让浏览器/游戏窗口获得焦点；
  2) 进入游戏，让对话出现；正常时屏幕阅读器会读出整句台词。
  3) 看日志（默认不含台词，只有长度与哈希）：
       游戏目录\gala11y-speech.log
     每行形如：
       [A11ySpeech] t=1730000000000 len=18 hash=1a2b3c4d seq=3
     如果有行且 len>0，说明公告层在工作。
  4) 有 CLI 时可以运行：
       .\app\forge.exe verify --game "{{GAME_DIR}}"
     日志 0 行或没有 [A11ySpeech] 标记时，verify 会如实报“未验证”，不会假装通过。

3. 配置
-------
在游戏页面加载前（或控制台里）设置 window.GalA11yTyranoConfig，例如：
  window.GalA11yTyranoConfig = {
    lang: 'zh-CN',          // 写进 <html lang>
    dedupeMs: 500,          // 相同文本去重窗口（毫秒）
    debounceMs: 160,        // 消息聚合防抖（毫秒，120–200 之间较稳）
    textLog: false,         // true 时额外写 gala11y-speech.text.log（含台词，注意剧透！）
    announceName: true,     // 是否朗读名字框
    announceChoices: true,  // 是否朗读选项列表
    announceBacklog: true   // 是否允许 Ctrl+Alt+R 重读 backlog
  };

4. 热键
-------
  Ctrl+Alt+R  重读 backlog 最近一行（兜底用；不影响回车/方向键推进游戏）。
  本补丁不注册推进键、方向键或数字键，避免和游戏操作抢键。

5. 卸载 / 回滚
--------------
       powershell -ExecutionPolicy Bypass -File .\uninstall.ps1 -Game "{{GAME_DIR}}"
脚本幂等：优先用 index.html.gala11y.bak 还原，备份不在时按注入标记删除 script 标签，
最后删除 {{PLUGIN_DIR}} 目录；重复运行会提示 already clean。

6. 已知限制（如实说明）
---------------------
  - 未在真实 TyranoScript 游戏、NW.js 运行时与 NVDA/讲述人上做真机验证，属于 Demo 级；
  - 依赖以下页面结构：#root_layer_system、.message_inner、span.current_span、
    .chara_name_area、div.glink_button、.backlog_text；游戏换主题/魔改 DOM 后可能失效；
  - 图片、画面内文字、QTE 提示不会被朗读（没有 OCR）；
  - 不提供 RPG 式地图导航；
  - 逐字显示时按防抖聚合，朗读可能比画面晚半拍；
  - textLog=true 会把台词原文写进日志文件，分享日志前请先删除该文件。

7. 许可与来源
-------------
本补丁为 GalA11y Forge 原创实现，MIT 许可（全文见 NOTICE-A11Y.txt）。
TyranoScript 引擎本体不随本包分发；本补丁未复制任何第三方插件源码，
只使用公开的 DOM 结构与标准 aria-live 无障碍能力。
""";
}
