using GalA11yForge.Core.Models;
using GalA11yForge.Generators;

namespace GalA11yForge.Generators.Tests;

public sealed class TypewriterAndUniversalNavTests : GeneratorTestBase
{
    [Fact]
    public async Task GeneratedPlugin_IncludesTypewriterStabilizer_AndUniversalHoverNav()
    {
        var plan = Plan(Hook(
            "dialogue",
            "DialogueManager:ShowText",
            description: "台词：完整签名（Cecil）：[Assembly-CSharp.dll] System.Void DialogueManager::ShowText(System.String text)。"));

        var result = await CreateGenerator().GenerateAsync(Context(), plan, OutDir);

        Assert.True(result.Ok, result.Error?.Message);

        var plugin = ReadText(Path.Combine(OutDir, "Plugin.cs"));
        var gate = ReadText(Path.Combine(OutDir, "Platform", "SpeechGate.cs"));
        var navPath = Path.Combine(OutDir, "Platform", "UniversalNav.cs");
        Assert.True(File.Exists(navPath), "应生成 Platform/UniversalNav.cs");
        var nav = ReadText(navPath);

        // Plugin.cs 接线与非提前返回修复
        Assert.Contains("UniversalNav.Configure(Config);", plugin, StringComparison.Ordinal);
        Assert.Contains("UniversalNav.Update();", plugin, StringComparison.Ordinal);
        Assert.Contains("A11yHost.TickUiNav = static () => UniversalNav.Update();", plugin, StringComparison.Ordinal);
        Assert.Contains("A11yHost.BlockGameAdvance = static () => UniversalNav.Active;", plugin, StringComparison.Ordinal);
        Assert.Contains("if (_repeatKeyReady)", plugin, StringComparison.Ordinal);

        // SpeechGate.cs：打字机防抖 + 增量只读 + 隐藏面板过滤 + 富文本清理 + Utage 说话人 + 悬停协作
        Assert.Contains("打字机防抖秒", gate, StringComparison.Ordinal);
        Assert.Contains("增量只读新增段", gate, StringComparison.Ordinal);
        Assert.Contains("忽略透明或隐藏面板", gate, StringComparison.Ordinal);
        Assert.Contains("FlushHookTypewriterIfReady()", gate, StringComparison.Ordinal);
        Assert.Contains("FlushSettledWatchEntries(now);", gate, StringComparison.Ordinal);
        Assert.Contains("maxVisibleCharacters", gate, StringComparison.Ordinal);
        Assert.Contains("CanvasGroup", gate, StringComparison.Ordinal);
        Assert.Contains("TryReadSiblingSpeakerName", gate, StringComparison.Ordinal);
        Assert.Contains("SnapshotVisibleTexts()", gate, StringComparison.Ordinal);
        Assert.Contains("MarkHoverSpoken(", gate, StringComparison.Ordinal);
        Assert.DoesNotContain("Speech.Speak(", gate, StringComparison.Ordinal);

        // UniversalNav.cs：三层控件发现 + 两阶段悬停揭示 + 被动焦点 + 滑杆 + 场景复位 + 平台纪律
        Assert.Contains("IPointerClickHandler", nav, StringComparison.Ordinal);
        Assert.Contains("IPointerEnterHandler", nav, StringComparison.Ordinal);
        Assert.Contains("OnMouseEnter", nav, StringComparison.Ordinal);
        Assert.Contains("OnMouseDown", nav, StringComparison.Ordinal);
        Assert.Contains("UnityEngine.Collider2D, UnityEngine.Physics2DModule", nav, StringComparison.Ordinal);
        Assert.Contains("ScheduleHoverProbe(", nav, StringComparison.Ordinal);
        Assert.Contains("TickHoverProbe()", nav, StringComparison.Ordinal);
        Assert.Contains("ExecuteEvents.pointerEnterHandler", nav, StringComparison.Ordinal);
        Assert.Contains("TickPassiveFocus()", nav, StringComparison.Ordinal);
        Assert.Contains("TryAdjustSlider(", nav, StringComparison.Ordinal);
        Assert.Contains("ReadFullScreen()", nav, StringComparison.Ordinal);
        Assert.Contains("CheckSceneChange()", nav, StringComparison.Ordinal);
        Assert.DoesNotContain("Speech.Speak(", nav, StringComparison.Ordinal);
        Assert.DoesNotContain("typeof(Assembly-CSharp", nav, StringComparison.Ordinal);

        // 运行期安全加固（0.2.91）：
        // 1) UniversalNav 禁止裸调 Input.GetKeyDown（New Input System 会每帧抛异常），统一走 KeyEdge.Pressed + 一次读 Tab 防 Shift+Tab 吞键
        Assert.DoesNotContain("Input.GetKeyDown(", nav, StringComparison.Ordinal);
        Assert.Contains("KeyEdge.Pressed(", nav, StringComparison.Ordinal);
        Assert.Contains("var tabPressed = KeyEdge.Pressed(KeyCode.Tab);", nav, StringComparison.Ordinal);
        // 2) 防回车/空格双触发 + 输入框打字保护 + F4 不覆盖活动 Entries
        Assert.Contains("ClearEventSystemSelection();", nav, StringComparison.Ordinal);
        Assert.Contains("IsTypingInInputField()", nav, StringComparison.Ordinal);
        Assert.Contains("ScanControls(snapshotEntries);", nav, StringComparison.Ordinal);
        // 3) SpeechGate 过滤 Prefab 资产，且仅在前缀增长时更新打字机缓冲
        Assert.Contains("component.gameObject.scene.IsValid()", gate, StringComparison.Ordinal);
        Assert.Contains("clean.Length > _hookPendingText.Length", gate, StringComparison.Ordinal);
        // 4) Plugin.OnDestroy 主动清理导航状态与按键闩锁
        Assert.Contains("UniversalNav.Exit(announce: false);", plugin, StringComparison.Ordinal);
        Assert.Contains("KeyEdge.Reset();", plugin, StringComparison.Ordinal);
    }
}
