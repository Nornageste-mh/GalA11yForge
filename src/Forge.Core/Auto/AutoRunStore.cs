using System.Text.Json;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Core.Auto;

/// <summary>
/// 一键流水线状态的持久化：state.json（断点续跑唯一依据）+ events.jsonl（结构化日志）。
/// 写入必须原子：先写同目录 tmp，再 File.Move 覆盖，避免断电留下半个 JSON。
/// </summary>
public interface IAutoRunStore
{
    string DirectoryPath { get; }

    string StatePath { get; }

    string EventsPath { get; }

    AutoRunState? Load();

    void Save(AutoRunState state);

    void Append(AutoEvent autoEvent);

    /// <summary>把当前状态归档到 runs/&lt;runId&gt;/state.json（新一次运行前调用）。</summary>
    void Archive(AutoRunState state);
}

public sealed class FileAutoRunStore : IAutoRunStore, IDisposable
{
    private readonly object _gate = new();
    private FileStream? _runLock;

    public FileAutoRunStore(string directoryPath)
    {
        DirectoryPath = Path.GetFullPath(directoryPath);
        System.IO.Directory.CreateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    public string StatePath => Path.Combine(DirectoryPath, "state.json");

    public string EventsPath => Path.Combine(DirectoryPath, "events.jsonl");

    public string LockPath => Path.Combine(DirectoryPath, ".run.lock");

    /// <summary>
    /// 进程级互斥：同一工作区的同一游戏同时只允许一个 auto。
    /// 文件句柄随进程退出自动释放（崩溃也不会留下死锁），因此不需要陈旧锁清理。
    /// </summary>
    public ForgeResult<bool> TryAcquireRunLock()
    {
        if (_runLock is not null)
        {
            return ForgeResult<bool>.Success(true);
        }

        try
        {
            _runLock = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return ForgeResult<bool>.Success(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<bool>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"另一个 forge auto 正在处理该游戏（运行锁被占用）：{ex.Message}",
                "等它结束；如果确认没有其他进程，删除 auto/.run.lock 后重试。"));
        }
    }

    public void Dispose()
    {
        var lockStream = _runLock;
        _runLock = null;
        try
        {
            lockStream?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    /// <summary>最近一次 Load 的告警（state.json 损坏时不为 null，调用方应提示并允许新开跑）。</summary>
    public string? LastLoadWarning { get; private set; }

    public AutoRunState? Load()
    {
        LastLoadWarning = null;
        if (!File.Exists(StatePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(StatePath);
            var state = ForgeJson.Deserialize<AutoRunState>(json);
            if (state is null)
            {
                LastLoadWarning = $"状态文件内容为空：{StatePath}";
                return null;
            }

            // 旧版本状态可能缺阶段（schema 升级）；补齐缺失阶段，保证 Runner 有完整记录。
            foreach (var stage in AutoStages.Ordered)
            {
                if (state.Stages.All(s => s.Stage != stage))
                {
                    state.Stages.Add(new AutoStageState { Stage = stage });
                }
            }

            state.Stages = state.Stages.OrderBy(s => s.Stage).ToList();
            return state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LastLoadWarning = $"读取状态文件失败（{ex.GetType().Name}: {ex.Message}）：{StatePath}";
            return null;
        }
    }

    public void Save(AutoRunState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(DirectoryPath);
            var tmp = StatePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                File.WriteAllText(tmp, ForgeJson.Serialize(state));
                File.Move(tmp, StatePath, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp))
                    {
                        File.Delete(tmp);
                    }
                }
                catch (IOException)
                {
                    // 清理失败不影响主写入；tmp 会在下次启动时被忽略。
                }
            }
        }
    }

    public void Append(AutoEvent autoEvent)
    {
        ArgumentNullException.ThrowIfNull(autoEvent);
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(DirectoryPath);
            File.AppendAllText(EventsPath, ForgeJson.SerializeCompact(autoEvent) + Environment.NewLine);
        }
    }

    public void Archive(AutoRunState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(state.RunId))
        {
            return;
        }

        lock (_gate)
        {
            var directory = Path.Combine(DirectoryPath, "runs", SafeToken(state.RunId));
            System.IO.Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "state.json");
            var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(tmp, ForgeJson.Serialize(state));
            File.Move(tmp, path, overwrite: true);
        }
    }

    private static string SafeToken(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-');
        }

        var token = builder.ToString().Trim('-', '.');
        return token.Length == 0 ? "run" : token[..Math.Min(64, token.Length)];
    }
}
