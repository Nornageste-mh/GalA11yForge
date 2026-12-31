using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace GalA11yForge.Core.Speech;

/// <summary>Prism 统一语音出口常量（ethindp/prism v0.18.4, MPL-2.0）。</summary>
public static class PrismConstants
{
    public const string PinnedVersion = "0.18.4";
    public const string License = "MPL-2.0";
    public const string DllFileName = "prism.dll";
    public const string EnvironmentVariable = "GALA11Y_PRISM_DLL";

    /// <summary>按显式路径 → 环境变量 GALA11Y_PRISM_DLL → 应用目录旁路查找 prism.dll。</summary>
    public static string? ResolveDllPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var trimmed = explicitPath.Trim();
            if (Directory.Exists(trimmed))
            {
                var inDir = Path.Combine(trimmed, DllFileName);
                return File.Exists(inDir) ? inDir : trimmed;
            }
            return trimmed;
        }

        var fromEnv = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            var trimmed = fromEnv.Trim();
            if (Directory.Exists(trimmed))
            {
                var inDir = Path.Combine(trimmed, DllFileName);
                if (File.Exists(inDir)) return inDir;
            }
            else if (File.Exists(trimmed))
            {
                return trimmed;
            }
        }

        var nextToApp = Path.Combine(AppContext.BaseDirectory, DllFileName);
        return File.Exists(nextToApp) ? nextToApp : null;
    }
}

/// <summary>
/// 与上游 ethindp/prism v0.18.4 (include/prism.h) 逐项对应的错误码。
/// </summary>
public enum PrismError
{
    Ok = 0,
    NotInitialized = 1,
    InvalidParam = 2,
    NotImplemented = 3,
    NoVoices = 4,
    VoiceNotFound = 5,
    SpeakFailure = 6,
    MemoryFailure = 7,
    RangeOutOfBounds = 8,
    Internal = 9,
    NotSpeaking = 10,
    NotPaused = 11,
    AlreadyPaused = 12,
    InvalidUtf8 = 13,
    InvalidOperation = 14,
    AlreadyInitialized = 15,
    BackendNotAvailable = 16,
    Unknown = 17,
    InvalidAudioFormat = 18,
    InternalBackendLimitExceeded = 19,
    BackendEnteredUndefinedState = 20,
    LibraryLoadFailed = 21,
    LibraryInvalid = 22,
    IncompatibleAbi = 23,
}

/// <summary>
/// Prism v0.18.4 C 接口最小抽象层。
/// 生产环境由 <see cref="PrismNativeLibrary"/> 动态加载与进程位数匹配的 <c>prism.dll</c>；
/// 单元测试可注入内存桩，绝不引入任何厂商直连（NVDA/ZDSR/SAPI）后端作为备用。
/// </summary>
public interface IPrismNative : IDisposable
{
    bool IsLoaded { get; }
    string? LoadError { get; }

    nint InitContext();
    void ShutdownContext(nint ctx);

    ulong ResolveBackendId(nint ctx, string backendName);
    nint CreateBestBackend(nint ctx);
    nint CreateBackendById(nint ctx, ulong backendId);
    void FreeBackend(nint backend);

    string GetBackendName(nint backend);
    PrismError InitializeBackend(nint backend);
    PrismError Speak(nint backend, string text, bool interrupt);
    PrismError Stop(nint backend);
}

/// <summary>
/// Prism v0.18.4 原生 DLL 加载器（仅加载与当前进程位数匹配的 prism.dll；
/// 缺失或校验失败时如实返回错误，绝不回退厂商直连 DLL）。
/// </summary>
public sealed class PrismNativeLibrary : IPrismNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PrismConfig
    {
        public byte Version;
        public nint Registry;
        public nint AvailabilityCallback;
        public nint AvailabilityUserdata;
        public uint AvailabilityPollIntervalMs;
        public uint AvailabilityDebounceSamples;
        public uint AvailabilityBackoffMaxMs;
        [MarshalAs(UnmanagedType.I1)]
        public bool AvailabilityAutoPowerManage;
        public nint AvailabilityBaselineCallback;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate PrismConfig PrismConfigInitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint PrismInitFn(ref PrismConfig cfg);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PrismShutdownFn(nint ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong PrismRegistryIdFn(nint ctx, nint utf8Name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint PrismRegistryCreateFn(nint ctx, ulong id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint PrismRegistryCreateBestFn(nint ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PrismBackendFreeFn(nint backend);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint PrismBackendNameFn(nint backend);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate PrismError PrismBackendInitFn(nint backend);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate PrismError PrismBackendSpeakFn(nint backend, nint utf8Text, [MarshalAs(UnmanagedType.I1)] bool interrupt);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate PrismError PrismBackendStopFn(nint backend);

    private nint _handle;
    private PrismConfigInitFn? _configInit;
    private PrismInitFn? _init;
    private PrismShutdownFn? _shutdown;
    private PrismRegistryIdFn? _registryId;
    private PrismRegistryCreateFn? _registryCreate;
    private PrismRegistryCreateBestFn? _registryCreateBest;
    private PrismBackendFreeFn? _backendFree;
    private PrismBackendNameFn? _backendName;
    private PrismBackendInitFn? _backendInit;
    private PrismBackendSpeakFn? _backendSpeak;
    private PrismBackendStopFn? _backendStop;

    public bool IsLoaded => _handle != 0;
    public string? LoadError { get; private set; }

    public static PrismNativeLibrary TryLoad(string? dllPath, string? expectedSha256 = null)
    {
        var lib = new PrismNativeLibrary();
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
        {
            lib.LoadError = $"找不到 Prism 运行库：{dllPath}";
            return lib;
        }

        var expectedBitness = Environment.Is64BitProcess ? 64 : 32;
        var actualBitness = ReadPeBitness(dllPath);
        if (actualBitness != expectedBitness)
        {
            lib.LoadError = $"Prism 位数不匹配：当前进程 {expectedBitness} 位，文件 {dllPath} 为 {(actualBitness?.ToString() ?? "无效 PE")} 位。";
            return lib;
        }

        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            var actualHash = ComputeSha256(dllPath);
            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                lib.LoadError = $"Prism 文件哈希校验失败：期望 {expectedSha256}，实际 {actualHash}。";
                return lib;
            }
        }

        if (!NativeLibrary.TryLoad(dllPath, out var h))
        {
            lib.LoadError = $"无法加载 Prism 动态库：{dllPath}";
            return lib;
        }

        try
        {
            lib._configInit = Bind<PrismConfigInitFn>(h, "prism_config_init");
            lib._init = Bind<PrismInitFn>(h, "prism_init");
            lib._shutdown = Bind<PrismShutdownFn>(h, "prism_shutdown");
            lib._registryId = Bind<PrismRegistryIdFn>(h, "prism_registry_id");
            lib._registryCreate = Bind<PrismRegistryCreateFn>(h, "prism_registry_create");
            lib._registryCreateBest = Bind<PrismRegistryCreateBestFn>(h, "prism_registry_create_best");
            lib._backendFree = Bind<PrismBackendFreeFn>(h, "prism_backend_free");
            lib._backendName = Bind<PrismBackendNameFn>(h, "prism_backend_name");
            lib._backendInit = Bind<PrismBackendInitFn>(h, "prism_backend_initialize");
            lib._backendSpeak = Bind<PrismBackendSpeakFn>(h, "prism_backend_speak");
            lib._backendStop = Bind<PrismBackendStopFn>(h, "prism_backend_stop");
            lib._handle = h;
        }
        catch (EntryPointNotFoundException ex)
        {
            NativeLibrary.Free(h);
            lib.LoadError = $"Prism 导出符号不兼容（需 v{PrismConstants.PinnedVersion}）：{ex.Message}";
        }

        return lib;
    }

    private static T Bind<T>(nint handle, string symbol) where T : Delegate
    {
        var ptr = NativeLibrary.GetExport(handle, symbol);
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    public nint InitContext()
    {
        if (!IsLoaded || _configInit is null || _init is null) return 0;
        var cfg = _configInit();
        return _init(ref cfg);
    }

    public void ShutdownContext(nint ctx)
    {
        if (IsLoaded && ctx != 0) _shutdown?.Invoke(ctx);
    }

    public ulong ResolveBackendId(nint ctx, string backendName)
    {
        if (!IsLoaded || ctx == 0 || _registryId is null || string.IsNullOrWhiteSpace(backendName)) return 0;
        var ptr = AllocUtf8(backendName);
        try { return _registryId(ctx, ptr); }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    public nint CreateBestBackend(nint ctx) =>
        IsLoaded && ctx != 0 && _registryCreateBest is not null ? _registryCreateBest(ctx) : 0;

    public nint CreateBackendById(nint ctx, ulong backendId) =>
        IsLoaded && ctx != 0 && backendId != 0 && _registryCreate is not null ? _registryCreate(ctx, backendId) : 0;

    public void FreeBackend(nint backend)
    {
        if (IsLoaded && backend != 0) _backendFree?.Invoke(backend);
    }

    public string GetBackendName(nint backend)
    {
        if (!IsLoaded || backend == 0 || _backendName is null) return string.Empty;
        var ptr = _backendName(backend);
        return ptr == 0 ? string.Empty : (Marshal.PtrToStringUTF8(ptr) ?? string.Empty);
    }

    public PrismError InitializeBackend(nint backend) =>
        IsLoaded && backend != 0 && _backendInit is not null ? _backendInit(backend) : PrismError.LibraryLoadFailed;

    public PrismError Speak(nint backend, string text, bool interrupt)
    {
        if (!IsLoaded || backend == 0 || _backendSpeak is null) return PrismError.LibraryLoadFailed;
        var ptr = AllocUtf8(text);
        try { return _backendSpeak(backend, ptr, interrupt); }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    public PrismError Stop(nint backend) =>
        IsLoaded && backend != 0 && _backendStop is not null ? _backendStop(backend) : PrismError.LibraryLoadFailed;

    private static nint AllocUtf8(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var ptr = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        Marshal.WriteByte(ptr, bytes.Length, 0);
        return ptr;
    }

    public static int? ReadPeBitness(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            if (fs.Length < 64) return null;
            Span<byte> dos = stackalloc byte[64];
            if (fs.Read(dos) < 64) return null;
            if (dos[0] != (byte)'M' || dos[1] != (byte)'Z') return null;
            var peOffset = BitConverter.ToInt32(dos[60..64]);
            if (peOffset < 0 || peOffset + 6 > fs.Length) return null;
            fs.Seek(peOffset, SeekOrigin.Begin);
            Span<byte> pe = stackalloc byte[6];
            if (fs.Read(pe) < 6) return null;
            if (pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0) return null;
            var machine = BitConverter.ToUInt16(pe[4..6]);
            return machine switch
            {
                0x014c => 32,
                0x8664 => 64,
                _ => null,
            };
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string ComputeSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            NativeLibrary.Free(_handle);
            _handle = 0;
        }
    }
}
