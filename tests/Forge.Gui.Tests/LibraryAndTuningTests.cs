using System.Runtime.ExceptionServices;
using GalA11yForge.Gui;
using GalA11yForge.Gui.Core;

namespace Forge.Gui.Tests;

public sealed class LibraryAndTuningTests
{
    [Fact]
    public void AutoProgressParser_ParsesRunningAndSucceededLines()
    {
        Assert.True(AutoProgressParser.TryParse("[forge:stage 1/13 detect running] 引擎识别：开始", out var start));
        Assert.Equal(1, start!.Index);
        Assert.Equal(13, start.Total);
        Assert.Equal(0, start.Percent);
        Assert.Contains("[1/13 · 0%]", start.FormatStatusLine());

        Assert.True(AutoProgressParser.TryParse("[forge:stage 13/13 report succeeded] 报告：完成", out var done));
        Assert.Equal(100, done!.Percent);

        Assert.False(AutoProgressParser.TryParse("普通日志行", out _));
    }

    [Fact]
    public void GameLibraryParser_And_Filter_WorkOnScanEnvelope()
    {
        const string json = """
{
  "ok": true,
  "command": "scan",
  "message": "扫描完成：共 2 个游戏",
  "data": {
    "workspace": "C:\\ws",
    "rootsScanned": ["F:\\Steam\\steamapps\\common"],
    "games": [
      {
        "name": "DDLC",
        "slug": "ddlc",
        "gamePath": "F:\\Steam\\steamapps\\common\\DDLC",
        "source": "steam",
        "engine": "renpy",
        "engineDisplay": "Ren'Py",
        "engineVersion": "6.99",
        "bitness": 32,
        "confidence": 0.95,
        "status": "ready_for_auto",
        "statusLabel": "可一键无障碍",
        "adapterAvailable": true,
        "summary": "支持一键无障碍化",
        "evidence": ["file:renpy"]
      },
      {
        "name": "NEEDY",
        "slug": "needy",
        "gamePath": "F:\\Steam\\steamapps\\common\\NEEDY",
        "source": "steam",
        "engine": "unity_mono",
        "engineDisplay": "Unity (Mono)",
        "bitness": 64,
        "confidence": 0.95,
        "status": "blocked",
        "statusLabel": "运行库受限",
        "adapterAvailable": true,
        "loaderVerdict": "unsupported",
        "loaderReason": "mscorlib 裁剪",
        "summary": "已拦截"
      }
    ]
  }
}
""";

        var parsed = GameLibraryParser.Parse(json);
        Assert.True(parsed.Succeeded);
        Assert.Equal(2, parsed.Snapshot!.Games.Count);

        var readyOnly = GameLibraryFilter.Apply(parsed.Snapshot.Games, LibraryStatusFilter.ReadyForAuto, null);
        Assert.Single(readyOnly);
        Assert.Equal("DDLC", readyOnly[0].Name);
        Assert.True(readyOnly[0].CanAutoPatch);

        var search = GameLibraryFilter.Apply(parsed.Snapshot.Games, LibraryStatusFilter.All, "needy");
        Assert.Single(search);
        Assert.True(search[0].IsBlocked);
        Assert.False(search[0].CanAutoPatch);
        Assert.Contains("mscorlib 裁剪", search[0].Describe());
    }

    [Fact]
    public void TuningEditorCodec_ParsesShowOutput_AndBuildsValidJson()
    {
        const string json = """
{
  "ok": true,
  "command": "tuning",
  "message": "已加载",
  "data": {
    "slug": "demo",
    "game": "D:\\Games\\Demo",
    "tuningPath": "C:\\ws\\games\\demo\\tuning.json",
    "exists": true,
    "hasPlan": true,
    "hasAnalysis": true,
    "tuning": {
      "schemaVersion": 1,
      "mainHook": { "pointId": "hook-001" },
      "dropPoints": ["hook-002"],
      "maxHooks": 8,
      "allowMissingHook": true,
      "addHooks": [{ "target": "Dlg:Show", "signature": "System.Void Dlg::Show(System.String)" }]
    },
    "patchPoints": [
      { "id": "hook-001", "kind": "Hook", "target": "Dlg:Say", "description": "主对话", "confidence": 0.9, "enabled": true, "isMain": true },
      { "id": "hook-002", "kind": "Hook", "target": "Ui:Noise", "description": "噪声", "confidence": 0.5, "enabled": false, "isMain": false }
    ],
    "candidates": [
      { "id": "tc-001", "kind": "Dialogue", "source": "assembly:Assembly-CSharp.dll!/Dlg::Say", "score": 92, "evidence": ["System.Void Dlg::Say(System.String)"] }
    ]
  }
}
""";

        var parsed = TuningEditorCodec.ParseShowOutput(json);
        Assert.True(parsed.Succeeded);
        var snap = parsed.Snapshot!;
        Assert.Equal("hook-001", snap.MainPointId);
        Assert.Equal(8, snap.MaxHooks);
        Assert.True(snap.AllowMissingHook);
        Assert.Equal(2, snap.PatchPoints.Count);
        Assert.Single(snap.CustomHooks);

        var rebuilt = TuningEditorCodec.BuildTuningJson(
            "hook-001",
            new[] { "hook-002" },
            snap.CustomHooks,
            8,
            allowMissingHook: true);
        Assert.Contains("\"schemaVersion\": 1", rebuilt);
        Assert.Contains("\"pointId\": \"hook-001\"", rebuilt);
        Assert.Contains("\"hook-002\"", rebuilt);
        Assert.Contains("\"maxHooks\": 8", rebuilt);
    }

    [Fact]
    public void TuningEditorDialog_HasUniqueAutomationIds_AndAccessibleNames()
    {
        RunSta(() =>
        {
            var snap = new TuningSnapshot(
                "demo",
                "D:\\Demo",
                "C:\\ws\\games\\demo\\tuning.json",
                false,
                true,
                true,
                "hook-001",
                null,
                6,
                false,
                Array.Empty<string>(),
                Array.Empty<TuningCustomHookItem>(),
                Array.Empty<string>(),
                new[] { new TuningPatchPointItem("hook-001", "Hook", "Dlg:Say", "主对话", 0.9, "tc-001", true, true) },
                Array.Empty<TuningCandidateItem>(),
                "ok");
            using var dlg = new TuningEditorDialog("DemoGame", snap);
            var interactive = Descendants(dlg)
                .Where(c => c is Button or TextBox or CheckBox or ComboBox or ListBox or NumericUpDown)
                .Where(c => c.Parent is not NumericUpDown)
                .ToList();
            Assert.True(interactive.Count >= 12);
            Assert.All(interactive, c => Assert.False(string.IsNullOrWhiteSpace(c.Name)));
            Assert.Equal(interactive.Count, interactive.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count());
        });
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var grand in Descendants(child))
            {
                yield return grand;
            }
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
