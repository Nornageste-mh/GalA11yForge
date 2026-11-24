# Framework 探活修复（演示第二轮 AI 微调的唯一代码改动）

- 文件（Framework 仓库）：`Framework/platform/Nvda.cs`
- 本机生效副本：`tmp/real-machine/Framework/platform/Nvda.cs`（生成工程 Platform 的来源）
- 原因：本机 NVDA 2026.2 下 `nvdaController_testIfRunning()` 返回 1（非 0 = 旧接口认为未运行），
  但 `nvdaController_cancelSpeech()` 返回 0，且 `speakText` 返回 0 —— NVDA 实际可达。
- 修法：testIfRunning 非 0 时用 cancelSpeech 做无副作用探活，返回 0 即按已连接处理并写诊断日志。

```csharp
public static bool TestRunning()
        {
            Probe();
            if (!_dllOk) return false;
            try
            {
                int rc = nvdaController_testIfRunning();
                if (rc == 0) { _speakingOk = true; LastError = ""; return true; }
                // 实测兼容：部分 NVDA 版本/旧 controller client 在 NVDA 已运行时仍返回非 0
                // （例如 rc=1，但 speakText 返回 0）。用 cancelSpeech 做无副作用探活，
                // 能调用成功即视为已连接，避免把整条朗读链静默降级为“无后端”。
                try
                {
                    int probe = nvdaController_cancelSpeech();
                    if (probe == 0)
                    {
                        _speakingOk = true;
                        LastError = "";
                        A11yHost.Log.LogInfo("NVDA 探活：testIfRunning=" + rc + "，cancelSpeech=0，按已连接处理。");
                        return true;
                    }
                    LastError = "NVDA 未运行 (testIfRunning=" + rc + "，cancelSpeech=" + probe + ")";
                    return false;
                }
                catch (Exception probeEx)
                {
                    LastError = "NVDA 探活失败: " + probeEx.Message;
                    return false;
                }
            }
            catch (Exception e)
            {
                _dllOk = false;
                LastError = "调用 NVDA 失败: " + e.Message;
                return false;
            }
        }

        /// <summary>内部就绪检查。NVDA 可能后启动，故 5 秒重试一次。</summary>
        private static bool Ready()
        {
            if (_speakingOk) return true;
            if (UnityEngine.Time.realtimeSinceStartup < _nextProbe) return false;
            _nextProbe = UnityEngine.Time.realtimeSinceStartup + ProbeInterval;
            if (TestRunning())
            {
                A11yHost.Log.LogInfo("已连接到 NVDA。");
                return true;
            }
            return false;
        }

        /// <summary>朗读一段文本。interrupt=true 时先打断上一句。</summary>
        public static void Speak(string text, bool interrupt)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (!Ready()) return;

            try
            {
                if (interrupt) nvdaController_cancelSpeech();
                int rc = nvdaController_speakText(text);
                if (rc != 0)
                {
                    // 连接断了（例如 NVDA 退出），下次重新探测
                    _speakingOk = false;
                    _nextProbe = 0f;
                    LastError = "speakText 返回 " + rc;
                }
            }
            catch (Exception e)
            {
                _speakingOk = false;
                _dllOk = false;
                LastError = "speakText 异常: " + e.Message;
            }
        }

        /// <summary>打断当前朗读（例如切到有配音的台词时，避免和语音重叠）。</summary>
        public static void Stop()
        {
            if (!_speakingOk) return;
            try { nvdaController_cancelSpeech(); }
            catch { _speakingOk = false; }
        }
    }
```
