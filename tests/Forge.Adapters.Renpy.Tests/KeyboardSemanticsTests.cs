using GalA11yForge.Adapters.Renpy.Internal;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Renpy.Tests;

/// <summary>
/// 0.2.45 P1：键盘焦点导航 + 图片按钮语义 + 键盘菜单/退出。
/// 真机依据：TheWhisperingGodBoundGirl 主菜单无默认焦点、imagebutton 无名称、
/// Esc 打不开菜单、Alt+F4 退不出（docs/155）。
/// 这里只断言生成物里有通用实现，且不出现针对某部作品的硬编码。
/// </summary>
public sealed class KeyboardSemanticsTests
{
    [Fact]
    public async Task Generated_Overlay_HasGenericKeyboardNavigationAndActionLabels()
    {
        using var fixture = new RenpyFixture("8.5");
        var context = fixture.Context();
        var plan = await PlanAsync(context);

        var result = await new RenpyAdapter().GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Message);

        var platform = Path.Combine(fixture.GeneratedDirectory, "game", "a11y_platform");
        var menu = File.ReadAllText(Path.Combine(platform, "03_menu.rpy"));
        var focus = File.ReadAllText(Path.Combine(platform, "04_focus.rpy"));
        var keys = File.ReadAllText(Path.Combine(platform, "05_keys.rpy"));
        var speech = File.ReadAllText(Path.Combine(platform, "01_speech.rpy"));

        // 图片按钮语义：按 action 的引擎语义取通用名称
        Assert.Contains("def _a11y_action_label(d, screen_name=u\"\"):", menu, StringComparison.Ordinal);
        Assert.Contains("_A11Y_ACTION_SCREEN_LABELS", menu, StringComparison.Ordinal);
        Assert.Contains("u\"save\": u\"保存游戏\"", menu, StringComparison.Ordinal);
        Assert.Contains("u\"load\": u\"读取存档\"", menu, StringComparison.Ordinal);
        Assert.Contains("u\"preferences\": u\"系统设置\"", menu, StringComparison.Ordinal);
        Assert.Contains("cls == u\"Start\"", menu, StringComparison.Ordinal);
        Assert.Contains("cls == u\"Quit\"", menu, StringComparison.Ordinal);
        Assert.Contains("_a11y_action_label(node, screen_name)", menu, StringComparison.Ordinal);
        Assert.Contains("_a11y_focus_screen_name(widget)", menu, StringComparison.Ordinal);
        Assert.Contains("def _a11y_focus_entries(prefix=u\"\", include_actions=True):", menu, StringComparison.Ordinal);
        Assert.Contains("include_actions=False", menu, StringComparison.Ordinal);

        // 焦点播报也要走后缀：先文本/滑杆字段名，再 action 语义，最后才是无名称提示
        Assert.Contains("text = _a11y_control_text(widget)", focus, StringComparison.Ordinal);
        var actionFallback = focus.IndexOf("text = _a11y_control_text(widget)", StringComparison.Ordinal);
        var generic = focus.IndexOf("（没有可读文字，按 Tab 换一个，回车执行）", StringComparison.Ordinal);
        Assert.True(actionFallback >= 0 && generic > actionFallback, $"action={actionFallback} generic={generic}");
        Assert.Contains("def _a11y_control_text(w, include_actions=True):", menu, StringComparison.Ordinal);
        Assert.Contains("def _a11y_bar_label(d):", menu, StringComparison.Ordinal);
        Assert.Contains("t = _a11y_control_text(w)", focus, StringComparison.Ordinal);

        // 焦点对象失效时不许继续播旧界面控件
        Assert.Contains("alive = False", focus, StringComparison.Ordinal);
        Assert.Contains("renpy.display.focus.focus_list", focus, StringComparison.Ordinal);

        // 键盘导航：Tab/Shift+Tab/方向键 + 打开菜单/退出
        Assert.Contains("def _a11y_key_focus_cycle(delta):", keys, StringComparison.Ordinal);
        Assert.Contains("def _a11y_key_focus_move(dx, dy):", keys, StringComparison.Ordinal);
        Assert.Contains("renpy.display.focus.change_focus(f)", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yFocusNext\", \"K_TAB\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yFocusPrev\", \"shift_K_TAB\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yFocusLeft\", \"K_LEFT\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yFocusRight\", \"K_RIGHT\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yFocusUp\", \"K_UP\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yFocusDown\", \"K_DOWN\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yMenu\", \"alt_K_m\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yMenuF6\", \"K_F6\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yQuit\", \"alt_K_q\"", keys, StringComparison.Ordinal);
        Assert.Contains("(\"A11yQuitF7\", \"K_F7\"", keys, StringComparison.Ordinal);
        Assert.Contains("def _a11y_key_open_menu():", keys, StringComparison.Ordinal);
        Assert.Contains("globals().get(\"_invoke_game_menu\")", keys, StringComparison.Ordinal);
        // 控制流异常必须放行，不能被 try/except 吞掉（实测吞掉后菜单打不开）
        Assert.Contains("不能吞控制流异常", keys, StringComparison.Ordinal);
        Assert.Contains("def _a11y_key_quit():", keys, StringComparison.Ordinal);
        Assert.Contains("Quit(confirm=True)", keys, StringComparison.Ordinal);
        Assert.Contains("已把 Esc 补回 game_menu", keys, StringComparison.Ordinal);
        Assert.Contains("config.underlay.append", keys, StringComparison.Ordinal);

        // 0.2.45 P2：确认框 Return(True/False)、滑杆/单选项 Preference、同名控件序号
        Assert.Contains("cls == u\"Return\"", menu, StringComparison.Ordinal);
        Assert.Contains("return u\"确认\"", menu, StringComparison.Ordinal);
        Assert.Contains("return u\"取消\"", menu, StringComparison.Ordinal);
        Assert.Contains("cls == u\"Preference\"", menu, StringComparison.Ordinal);
        // 真机：确认框按钮 action 是 [Hide("confirm"), Quit(False)] / [Hide("confirm")]，
        // 因此确认框按“是否含提交类动作”给出 确认/取消，且 action 列表优先具体动作。
        Assert.Contains("def _a11y_action_label(d, screen_name=u\"\")", menu, StringComparison.Ordinal);
        Assert.Contains("if _a11y_u(screen_name).lower() == u\"confirm\":", menu, StringComparison.Ordinal);
        Assert.Contains("committing = True", menu, StringComparison.Ordinal);
        Assert.Contains("u\"Rollback\"", menu, StringComparison.Ordinal);
        // 对话历史点击某句时的确认框：yes 动作是 RollbackToIdentifier，也要算“确认”
        Assert.Contains("u\"RollbackToIdentifier\"", menu, StringComparison.Ordinal);
        Assert.Contains("return u\"回退到该句\"", menu, StringComparison.Ordinal);
        Assert.Contains("interface_only = False", menu, StringComparison.Ordinal);
        Assert.Contains("if name not in (u\"界面\", u\"菜单\"):", menu, StringComparison.Ordinal);
        Assert.Contains("u\"窗口模式\" if value.lower() == u\"window\" else u\"全屏模式\"", menu, StringComparison.Ordinal);
        Assert.Contains("u\"音乐音量\"", menu, StringComparison.Ordinal);
        // 0.2.45：action 列表（存档/快进）逐项命名；ToggleField 按字段名命名；
        // If() 是构建期展开的函数，运行期动作可能是 Preference/ToggleField/列表。
        Assert.Contains("def _a11y_action_name(act, _depth=0):", menu, StringComparison.Ordinal);
        Assert.Contains("if isinstance(act, (list, tuple)):", menu, StringComparison.Ordinal);
        Assert.Contains("_A11Y_FIELD_LABELS", menu, StringComparison.Ordinal);
        Assert.Contains("u\"afm_enable\": u\"自动播放\"", menu, StringComparison.Ordinal);
        Assert.Contains("u\"skip_unseen\": u\"快进未读文本\"", menu, StringComparison.Ordinal);
        Assert.Contains("getattr(act, \"field\", u\"\")", menu, StringComparison.Ordinal);
        // 0.2.45：skip 的两个单选项共用字段 skip_unseen，按 value 区分已读/未读；
        // 引擎 Preference("display") 的包装类按语义叫“显示模式”。
        Assert.Contains("if fkey == u\"skip_unseen\":", menu, StringComparison.Ordinal);
        Assert.Contains("return u\"快进已读文本\"", menu, StringComparison.Ordinal);
        Assert.Contains("cls.endswith(u\"DisplayAction\")", menu, StringComparison.Ordinal);
        Assert.Contains("return u\"显示模式\"", menu, StringComparison.Ordinal);
        Assert.Contains("if text.strip().lower() in (u\"bar\", u\"滑杆\"):", menu, StringComparison.Ordinal);
        Assert.Contains("_A11Y_MIXER_LABELS", menu, StringComparison.Ordinal);
        Assert.Contains("def _a11y_bar_percent(d):", menu, StringComparison.Ordinal);
        Assert.Contains("u\"YScrollValue\"", menu, StringComparison.Ordinal);
        Assert.Contains("def _a11y_widget_alt(w):", menu, StringComparison.Ordinal);
        Assert.Contains("def _a11y_widget_tooltip(w):", menu, StringComparison.Ordinal);
        Assert.Contains("u\"滚动条\"", focus, StringComparison.Ordinal);
        Assert.Contains("u\"悬停提示：\"", focus, StringComparison.Ordinal);
        Assert.Contains("prism.dll", speech, StringComparison.Ordinal);
        Assert.Contains("prism_backend_speak", speech, StringComparison.Ordinal);
        Assert.DoesNotContain("nvdaControllerClient.dll", speech, StringComparison.Ordinal);
        Assert.Contains("u\"对话框透明度\"", menu, StringComparison.Ordinal);
        Assert.Contains("cls == u\"VoiceReplay\"", menu, StringComparison.Ordinal);
        Assert.Contains("return u\"重听语音\"", menu, StringComparison.Ordinal);
        Assert.Contains("return u\"快进模式\"", menu, StringComparison.Ordinal);
        Assert.Contains("text.strip().lower() in (u\"bar\", u\"滑杆\")", focus, StringComparison.Ordinal);
        Assert.Contains("（%d/%d）", focus, StringComparison.Ordinal);
        // 界面切换播报（P2）：存档/读档/设置/回顾
        Assert.Contains("_A11Y_SCREEN_TITLES", focus, StringComparison.Ordinal);
        Assert.Contains("u\"save\": u\"保存存档\"", focus, StringComparison.Ordinal);
        Assert.Contains("_a11y_say_screen_title()", focus, StringComparison.Ordinal);

        // F5 重读必须查 speaker 自己的 history，不是 A11yHost.history（真机空读）
        Assert.Contains("if not self.history:", speech, StringComparison.Ordinal);
        Assert.Contains("self.say(self.history[-1], kind=u\"重读\", dedupe=0)", speech, StringComparison.Ordinal);

        // 不许针对测试作品硬编码（P1 硬性要求）
        Assert.DoesNotContain("Whispering", menu, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Whispering", keys, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("诗萌", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("诗萌", keys, StringComparison.Ordinal);
    }

    private static async Task<PatchPlan> PlanAsync(GameContext context)
    {
        var adapter = new RenpyAdapter();
        var detection = await adapter.DetectAsync(context);
        Assert.True(detection.Ok, detection.Error?.Message);
        var analysis = await adapter.AnalyzeAsync(context, detection.Value!);
        Assert.True(analysis.Ok, analysis.Error?.Message);
        var plan = await adapter.PlanAsync(context, analysis.Value!);
        Assert.True(plan.Ok, plan.Error?.Message);
        return plan.Value!;
    }
}
