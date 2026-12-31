using GalA11yForge.Adapters.KiriKiriZ.Dialogue;
using GalA11yForge.Adapters.KiriKiriZ.Prism;
using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Speech;

namespace GalA11yForge.Adapters.KiriKiriZ.Tests;

/// <summary>
/// M2 合成测试：覆盖全部朗读与键盘用例 F01–F15、附录 A3.2、附录 A5.3 脱敏对账、
/// 以及 Prism 专项验收用例 PR01–PR08。
/// </summary>
public sealed class M2_PrismAndDialogueTests
{
    private sealed class FakePrismNative : IPrismNative
    {
        public bool IsLoaded { get; set; } = true;
        public string? LoadError { get; set; }
        public string BestBackendName { get; set; } = "nvda";
        public Dictionary<string, PrismError> BackendInitResults { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["nvda"] = PrismError.Ok,
            ["zdsr"] = PrismError.Ok,
            ["sapi"] = PrismError.Ok,
        };
        public Func<string, int, PrismError>? SpeakHandler { get; set; }

        public int ContextsCreated { get; private set; }
        public int ActiveBackends { get; private set; }
        public int TotalBackendsCreated { get; private set; }
        public List<(string Backend, string Text, bool Interrupt)> Spoken { get; } = new();

        private int _nextHandle = 100;
        private readonly Dictionary<nint, string> _backendNames = new();
        private readonly Dictionary<ulong, string> _idToName = new();
        private ulong _nextId = 1;
        private int _speakCallIndex;

        public nint InitContext()
        {
            if (!IsLoaded) return 0;
            ContextsCreated++;
            return new nint(++_nextHandle);
        }

        public void ShutdownContext(nint ctx) { }

        public ulong ResolveBackendId(nint ctx, string backendName)
        {
            if (!BackendInitResults.ContainsKey(backendName)) return 0;
            var id = _nextId++;
            _idToName[id] = backendName;
            return id;
        }

        public nint CreateBestBackend(nint ctx)
        {
            if (string.IsNullOrWhiteSpace(BestBackendName)) return 0;
            if (BackendInitResults.TryGetValue(BestBackendName, out var rc) && rc != PrismError.Ok) return 0;
            var h = new nint(++_nextHandle);
            _backendNames[h] = BestBackendName;
            ActiveBackends++;
            TotalBackendsCreated++;
            return h;
        }

        public nint CreateBackendById(nint ctx, ulong backendId)
        {
            if (!_idToName.TryGetValue(backendId, out var name)) return 0;
            var h = new nint(++_nextHandle);
            _backendNames[h] = name;
            ActiveBackends++;
            TotalBackendsCreated++;
            return h;
        }

        public void FreeBackend(nint backend)
        {
            if (_backendNames.Remove(backend)) ActiveBackends--;
        }

        public string GetBackendName(nint backend) => _backendNames.TryGetValue(backend, out var n) ? n : string.Empty;

        public PrismError InitializeBackend(nint backend)
        {
            var name = GetBackendName(backend);
            return BackendInitResults.TryGetValue(name, out var rc) ? rc : PrismError.BackendNotAvailable;
        }

        public PrismError Speak(nint backend, string text, bool interrupt)
        {
            var callIdx = ++_speakCallIndex;
            var name = GetBackendName(backend);
            var rc = SpeakHandler is not null ? SpeakHandler(text, callIdx) : PrismError.Ok;
            if (rc == PrismError.Ok)
            {
                Spoken.Add((name, text, interrupt));
            }
            return rc;
        }

        public PrismError Stop(nint backend) => PrismError.Ok;
        public void Dispose() { }
    }

    // ==================== F01–F15 & A3.2 ====================

    [Fact]
    public void A3_2_FullReferenceSequence_MatchesF01_F02_F03_F05_F07_F10_F11_F13()
    {
        var fake = new FakePrismNative();
        using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { RunId = "A3", Mode = PrismSelectionMode.Auto });
        var session = new KiriKiriSpeechSession(gw);

        // 第 1 段：逐字更新 + 背面层更新 + 停在行等待 → 只提交一次（F01/F10）
        session.OnTextUpdate("甲", "请", KiriKiriLayerSide.Foreground);
        session.OnTextUpdate("甲", "请进。", KiriKiriLayerSide.Background); // 背面忽略
        session.OnTextUpdate("甲", "进。", KiriKiriLayerSide.Foreground);
        var r1 = session.CommitOnWait(KiriKiriWaitKind.LineWait);
        Assert.True(r1!.Accepted);
        Assert.Equal(1, session.CommittedSequence);
        Assert.Equal("甲：请进。", fake.Spoken.Last().Text);

        // 重绘、隐藏后原样恢复、打开菜单 → 不重复提交正文（F01/F05/F13）
        Assert.Null(session.CommitOnWait(KiriKiriWaitKind.LineWait));
        session.SetHidden(true);
        session.SetHidden(false);
        Assert.Null(session.CommitOnWait(KiriKiriWaitKind.LineWait));
        session.AnnounceMenuFocus("保存");
        Assert.Equal(1, session.CommittedSequence);

        // 第 2 段：同文不同句 + 页等待 → 仍提交一次，不按字符串去重（F02/F11）
        session.OnTextUpdate("甲", "请进。", KiriKiriLayerSide.Foreground);
        var r2 = session.CommitOnWait(KiriKiriWaitKind.PageWait);
        Assert.True(r2!.Accepted);
        Assert.Equal(2, session.CommittedSequence);

        // 第 3 段：旁白 + 换行折行 → 合并为一次旁白，不沿用甲（F03/F04/F11）
        session.OnTextUpdate(null, "灯亮了，", KiriKiriLayerSide.Foreground);
        session.OnTextUpdate(null, "门开了。", KiriKiriLayerSide.Foreground, isLineBreak: true);
        var r3 = session.CommitOnWait(KiriKiriWaitKind.LineWait);
        Assert.True(r3!.Accepted);
        Assert.Equal(3, session.CommittedSequence);
        Assert.Equal("灯亮了， 门开了。", fake.Spoken.Last().Text);

        // F04：纯空白不播报、不清空上一句
        session.OnTextUpdate(null, "   \u3000  ", KiriKiriLayerSide.Foreground);
        Assert.Null(session.CommitOnWait(KiriKiriWaitKind.LineWait));
        Assert.Equal("灯亮了， 门开了。", session.LastCommittedDialogue);

        // F07 + F05：二选一移动到第 2 项并重读，焦点不覆盖正文缓存
        session.EnterChoices([
            new KiriKiriChoiceItem { Id = "c1", AccessibleLabel = "进门" },
            new KiriKiriChoiceItem { Id = "c2", AccessibleLabel = "等候" },
        ]);
        var cf = session.ObserveChoiceFocus(1);
        Assert.True(cf!.Accepted);
        Assert.Equal("等候，2/2", fake.Spoken.Last().Text);
        // 焦点未变不重复提示
        Assert.Null(session.ObserveChoiceFocus(1));

        var rep = session.RepeatLastDialogue();
        Assert.True(rep.Accepted);
        Assert.Equal("灯亮了， 门开了。", fake.Spoken.Last().Text);
        Assert.Equal(3, session.CommittedSequence); // 重读不算新正文

        // F07：确认只触发一次
        Assert.True(session.TryConfirmFocusedChoice(out var chosen));
        Assert.Equal("c2", chosen!.Id);
        Assert.False(session.TryConfirmFocusedChoice(out _));

        // F13：读档清空旧正文与旧选项，新正文前重读提示暂无
        session.ResetSceneEpoch();
        Assert.Equal(2, session.Epoch);
        Assert.False(session.HasActiveChoices);
        var emptyRep = session.RepeatLastDialogue();
        Assert.True(emptyRep.Accepted);
        Assert.Contains("暂无", fake.Spoken.Last().Text);
    }

    [Fact]
    public void F06_F12_FastForwardAndChoiceStop_DoNotReplayStaleLinesOrMergeChoices()
    {
        var fake = new FakePrismNative();
        using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { RunId = "F06" });
        var session = new KiriKiriSpeechSession(gw);

        session.SetFastForward(true);
        session.OnTextUpdate("甲", "过期的第一句");
        Assert.Null(session.CommitOnWait(KiriKiriWaitKind.LineWait));
        session.OnTextUpdate("乙", "最后停住的一句");
        Assert.Null(session.CommitOnWait(KiriKiriWaitKind.LineWait));
        Assert.Empty(fake.Spoken);

        var stopped = session.OnFastForwardStopped();
        Assert.True(stopped!.Accepted);
        Assert.Single(fake.Spoken);
        Assert.Equal("乙：最后停住的一句", fake.Spoken[0].Text);

        // F12：停在选项界面的 [s] 通知不把选项拼入正文
        session.EnterChoices([new KiriKiriChoiceItem { Id = "x", AccessibleLabel = "选项甲" }]);
        session.OnTextUpdate(null, "残留文本");
        Assert.Null(session.CommitOnWait(KiriKiriWaitKind.Stop));
    }

    [Fact]
    public void F08_F14_HotkeyConflict_TextInput_NativeMenu_AndUnnamedChoices()
    {
        // F08：HotkeyAllocator 自动跳过游戏占用键
        var occupied = new KeyboardSurfaceReport { EngineDefaults = ["Backspace", "F8"] };
        var allocated = HotkeyAllocator.Allocate(
            occupied,
            [new HotkeyRequest { ActionId = "repeat", DisplayName = "重读", Candidates = ["Backspace", "F8", "Alt+R"] }]);
        Assert.Single(allocated);
        Assert.Equal("Alt+R", allocated[0].AssignedKey);
        Assert.Equal(2, allocated[0].SkippedKeys.Count);

        // F08 输入框内不抢键 + F14 原生菜单不双读 + 无名选项不猜文件名
        var fake = new FakePrismNative();
        using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { RunId = "F14" });
        var session = new KiriKiriSpeechSession(gw);

        session.SetTextInputActive(true);
        Assert.True(session.RepeatLastDialogue().Skipped);
        session.SetTextInputActive(false);

        session.SetNativeMenuSufficient(true);
        var menuOut = session.AnnounceMenuFocus("系统设置");
        Assert.True(menuOut.Skipped);
        Assert.Equal(0, fake.TotalBackendsCreated); // 原生菜单足够时不初始化 Prism

        session.EnterChoices([new KiriKiriChoiceItem { Id = "btn_01", AccessibleLabel = null, FallbackAssetName = "route_bad_end.png" }]);
        var unnamed = session.ObserveChoiceFocus(0);
        Assert.True(unnamed!.Accepted);
        Assert.Contains("选项名称缺失", fake.Spoken.Last().Text);
        Assert.DoesNotContain("route_bad_end", fake.Spoken.Last().Text);
    }

    [Fact]
    public void F10_ForegroundSourceUnavailable_ReportsExplicitStatus()
    {
        var fake = new FakePrismNative();
        using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { RunId = "F10" });
        var session = new KiriKiriSpeechSession(gw);

        var res = session.ReportForegroundSourceUnavailable();
        Assert.True(res.Accepted);
        Assert.Contains("正文来源不可用", fake.Spoken.Last().Text);
    }

    // ==================== PR01–PR08 & A5.3 ====================

    [Fact]
    public void PR01_DisabledOrNativeSufficient_CreatesZeroInstances()
    {
        var fake = new FakePrismNative();
        using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { Mode = PrismSelectionMode.Disabled });
        var res = gw.Submit("测试", "dialogue", 1, 1, true);
        Assert.True(res.Skipped);
        Assert.Equal(0, fake.TotalBackendsCreated);
        Assert.Equal(0, gw.ActiveInstanceCount);
    }

    [Fact]
    public void PR02_AutoMode_SelectsSingleBestBackend_AndReportsActualName()
    {
        var fake = new FakePrismNative { BestBackendName = "nvda" };
        using (var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { Mode = PrismSelectionMode.Auto }))
        {
            var r = gw.Submit("测试自动选择", "dialogue", 1, 1, true);
            Assert.True(r.Accepted);
            Assert.Equal("nvda", r.ActualBackend);
            Assert.Equal(1, gw.ActiveInstanceCount);
        }
        Assert.Equal(0, fake.ActiveBackends);

        // 仅保留系统语音时，如实上报 sapi
        var fakeSapi = new FakePrismNative { BestBackendName = "sapi" };
        using var gw2 = new PrismSpeechGateway(fakeSapi, new PrismGatewayOptions { Mode = PrismSelectionMode.Auto });
        var r2 = gw2.Submit("系统语音测试", "dialogue", 1, 1, true);
        Assert.True(r2.Accepted);
        Assert.Equal("sapi", r2.ActualBackend);
    }

    [Fact]
    public void PR03_PR04_PinnedNvdaOrZdsr_NeverSilentlyFallsBackToSapi_AndRebuildsOnReconnect()
    {
        var fake = new FakePrismNative();
        fake.BackendInitResults["nvda"] = PrismError.BackendNotAvailable; // NVDA 关闭
        using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions
        {
            RunId = "PR03",
            Mode = PrismSelectionMode.Pinned,
            PinnedBackendName = "nvda",
        });

        // NVDA 未运行：必须失败，绝不静默切 SAPI
        var fail = gw.Submit("第一句", "dialogue", 1, 1, true);
        Assert.False(fail.Accepted);
        Assert.Equal(PrismError.BackendNotAvailable, fail.Error);
        Assert.Empty(fake.Spoken);
        Assert.Equal(0, gw.ActiveInstanceCount);

        // NVDA 启动恢复后，重读通过同一入口重建实例且不重放旧队列
        fake.BackendInitResults["nvda"] = PrismError.Ok;
        var ok = gw.Submit("重读当前句", "repeat", 1, 1, true);
        Assert.True(ok.Accepted);
        Assert.Equal("nvda", ok.ActualBackend);
        Assert.Single(fake.Spoken);
        Assert.Equal("nvda", fake.Spoken[0].Backend);
    }

    [Fact]
    public void PR05_F15_UnfocusedSkipsWithoutBacklog_AndDisposeLeavesZeroResidual()
    {
        var fake = new FakePrismNative();
        using (var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { RunId = "PR05" }))
        {
            gw.SetForegroundAndUnlocked(false);
            var paused = gw.Submit("失焦期间台词", "dialogue", 1, 1, true);
            Assert.True(paused.Skipped);
            Assert.Empty(fake.Spoken);

            gw.SetForegroundAndUnlocked(true);
            var resumed = gw.Submit("回来后的新台词", "dialogue", 1, 2, true);
            Assert.True(resumed.Accepted);
            Assert.Single(fake.Spoken); // 不补读失焦期间的旧内容
        }
        Assert.Equal(0, fake.ActiveBackends);
    }

    [Fact]
    public void PR06_MissingOrInvalidPrismLibrary_FailsCleanlyWithoutVendorFallback()
    {
        var missing = PrismNativeLibrary.TryLoad(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.dll"));
        Assert.False(missing.IsLoaded);
        Assert.False(string.IsNullOrWhiteSpace(missing.LoadError));

        using var gw = new PrismSpeechGateway(missing, new PrismGatewayOptions { Mode = PrismSelectionMode.Auto });
        var res = gw.Submit("测试", "dialogue", 1, 1, true);
        Assert.False(res.Accepted);
        Assert.Equal(PrismError.LibraryLoadFailed, res.Error);
    }

    [Fact]
    public void PR07_LongSentencePartialSegmentFailure_FailsWholeSentence()
    {
        var fake = new FakePrismNative
        {
            SpeakHandler = (_, callIndex) => callIndex == 2 ? PrismError.SpeakFailure : PrismError.Ok,
        };
        using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { RunId = "PR07", MaxChunkLength = 20 });
        var longText = "第一段很长的测试句子用来触发分段。第二段在这里模拟提交失败。第三段不应继续。";

        var res = gw.Submit(longText, "dialogue", 1, 1, true);
        Assert.False(res.Accepted);
        Assert.Equal(PrismError.SpeakFailure, res.Error);
        Assert.Equal(1, res.SegmentsAccepted);
        Assert.Equal(2, res.SegmentsAttempted);
        Assert.Equal(0, gw.ActiveInstanceCount); // 失败后立即释放失效实例
    }

    [Fact]
    public void A5_3_DesensitizedLogVerification_RejectsCrossRunAndMockBackends()
    {
        // 精确复现附录 A5.3 测试向量：运行 A 有 2 段正文、1 受理、1 失败，B 的同号回执不能补 A 的缺口
        string[] vector =
        [
            """{"run":"A","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"dialogue_committed"}""",
            """{"run":"A","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"speech_accepted","backend":"nvda","rc":0}""",
            """{"run":"A","epoch":1,"seq":1,"request":"q2","kind":"repeat","event":"speech_accepted","backend":"nvda","rc":0}""",
            """{"run":"A","epoch":1,"seq":2,"request":"q3","kind":"dialogue","event":"dialogue_committed"}""",
            """{"run":"A","epoch":1,"seq":2,"request":"q3","kind":"dialogue","event":"speech_failed","backend":"nvda","rc":-1}""",
            """{"run":"B","epoch":1,"seq":2,"request":"q3","kind":"dialogue","event":"speech_accepted","backend":"nvda","rc":0}""",
        ];

        var summary = KiriKiriZAdapter.VerifyDesensitizedLog(vector, "A", 1, requiredDialogueCount: 2);
        Assert.False(summary.Passed);
        Assert.Equal(2, summary.CommittedDialogueCount);
        Assert.Equal(1, summary.AcceptedDialogueCount);
        Assert.Equal(1, summary.FailedDialogueCount);
        Assert.Equal(1, summary.RepeatCount);
        Assert.Equal(1, summary.RejectedStaleOrMockCount);

        // NullBackend / mock 后端同样不得计入真实受理
        string[] mockVector =
        [
            """{"run":"C","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"dialogue_committed"}""",
            """{"run":"C","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"speech_accepted","backend":"null","rc":0}""",
        ];
        var mockSummary = KiriKiriZAdapter.VerifyDesensitizedLog(mockVector, "C", 1, requiredDialogueCount: 1);
        Assert.False(mockSummary.Passed);
        Assert.Equal(0, mockSummary.AcceptedDialogueCount);

        // 重复回执（同 seq 同 request）只计一次；同段不同 request 多次实际提交须判重复不通过（A5.3）
        string[] dupReceiptVector =
        [
            """{"run":"D","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"dialogue_committed"}""",
            """{"run":"D","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"speech_accepted","backend":"nvda","rc":0}""",
            """{"run":"D","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"speech_accepted","backend":"nvda","rc":0}""",
        ];
        var dupReceipt = KiriKiriZAdapter.VerifyDesensitizedLog(dupReceiptVector, "D", 1, requiredDialogueCount: 1);
        Assert.True(dupReceipt.Passed);
        Assert.Equal(0, dupReceipt.DuplicateSubmissionCount);

        string[] dupSubmitVector =
        [
            """{"run":"E","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"dialogue_committed"}""",
            """{"run":"E","epoch":1,"seq":1,"request":"q1","kind":"dialogue","event":"speech_accepted","backend":"nvda","rc":0}""",
            """{"run":"E","epoch":1,"seq":1,"request":"q2","kind":"dialogue","event":"speech_accepted","backend":"nvda","rc":0}""",
        ];
        var dupSubmit = KiriKiriZAdapter.VerifyDesensitizedLog(dupSubmitVector, "E", 1, requiredDialogueCount: 1);
        Assert.False(dupSubmit.Passed);
        Assert.Equal(1, dupSubmit.DuplicateSubmissionCount);
    }

    [Fact]
    public async Task BridgeServer_ReceivesNamedPipeEvents_EmitsDesensitizedOnlyLog()
    {
        var fake = new FakePrismNative { BestBackendName = "nvda" };
        var pipeName = "GalA11y_KKZ_Test_" + Guid.NewGuid().ToString("N")[..8];
        var logFile = Path.Combine(Path.GetTempPath(), pipeName + ".jsonl");
        try
        {
            using var gw = new PrismSpeechGateway(fake, new PrismGatewayOptions { RunId = "PIPE1", Mode = PrismSelectionMode.Auto });
            using var server = new KiriKiriPrismBridgeServer(gw, pipeName, logFile);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var runTask = server.RunAsync(cts.Token);

            // 模拟 x86 .tpm 经 CurrentUserOnly 命名管道发送事件
            using (var client = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.Out))
            {
                await client.ConnectAsync(3000, cts.Token);
                using var writer = new StreamWriter(client, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                await writer.WriteLineAsync("""{"ev":"ready","pid":1234}""");
                await writer.WriteLineAsync("""{"ev":"ch","fore":true,"text":"第一句测试正文。"}""");
                await writer.WriteLineAsync("""{"ev":"wait","kind":"l"}""");
                await writer.WriteLineAsync("""{"ev":"ch","fore":true,"text":"第二句测试正文。"}""");
                await writer.WriteLineAsync("""{"ev":"wait","kind":"p"}""");
            }

            await Task.Delay(150);
            cts.Cancel();
            await runTask;

            Assert.True(server.PluginReadyObserved);
            Assert.Equal(2, fake.Spoken.Count);
            Assert.Equal("第一句测试正文。", fake.Spoken[0].Text);
            Assert.Equal("第二句测试正文。", fake.Spoken[1].Text);

            var lines = File.ReadAllLines(logFile);
            Assert.All(lines, l => Assert.DoesNotContain("测试正文", l));
            var summary = KiriKiriZAdapter.VerifyDesensitizedLog(lines, "PIPE1", 1, requiredDialogueCount: 2);
            Assert.True(summary.Passed);
        }
        finally
        {
            if (File.Exists(logFile)) File.Delete(logFile);
        }
    }
}
