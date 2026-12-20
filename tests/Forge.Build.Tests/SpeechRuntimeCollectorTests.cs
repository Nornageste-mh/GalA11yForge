using GalA11yForge.Build;

namespace GalA11yForge.Build.Tests;

public sealed class SpeechRuntimeCollectorTests
{
    private static byte[] MakeMinimalPe(ushort machine)
    {
        var bytes = new byte[128];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(64).CopyTo(bytes, 60);
        bytes[64] = (byte)'P';
        bytes[65] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(bytes, 68);
        return bytes;
    }

    [Fact]
    public void ReadPeBitness_DistinguishesX64X86AndInvalid()
    {
        Assert.Equal(64, SpeechRuntimeCollector.ReadPeBitness(MakeMinimalPe(0x8664)));
        Assert.Equal(32, SpeechRuntimeCollector.ReadPeBitness(MakeMinimalPe(0x014C)));
        Assert.Equal(0, SpeechRuntimeCollector.ReadPeBitness(new byte[] { 1, 2, 3, 4 }));
    }

    [Fact]
    public void Collect_ForUnity_AliasesNvda64ToNvdaControllerClient_AndFiltersUnknownDlls()
    {
        var temp = Path.Combine(Path.GetTempPath(), "gala11y-speech-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            File.WriteAllBytes(Path.Combine(temp, "nvdaControllerClient64.dll"), MakeMinimalPe(0x8664));
            File.WriteAllBytes(Path.Combine(temp, "RandomUnrelated.dll"), MakeMinimalPe(0x8664));
            File.WriteAllText(Path.Combine(temp, "readme.txt"), "ignore");

            var warnings = new List<string>();
            var res = SpeechRuntimeCollector.Collect(temp, targetBitness: 64, forRenpy: false, warnings);
            Assert.True(res.Ok);
            Assert.Empty(warnings);
            var names = res.Value!.Select(f => f.FileName).ToList();
            Assert.Contains("nvdaControllerClient64.dll", names);
            Assert.Contains("nvdaControllerClient.dll", names);
            Assert.DoesNotContain("RandomUnrelated.dll", names);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void Collect_ForRenpy_AliasesNvdaGenericToNvda64_AndSkipsTolk()
    {
        var temp = Path.Combine(Path.GetTempPath(), "gala11y-speech-rp-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            File.WriteAllBytes(Path.Combine(temp, "nvdaControllerClient.dll"), MakeMinimalPe(0x8664));
            File.WriteAllBytes(Path.Combine(temp, "Tolk.dll"), MakeMinimalPe(0x8664));

            var warnings = new List<string>();
            var res = SpeechRuntimeCollector.Collect(temp, targetBitness: 64, forRenpy: true, warnings);
            Assert.True(res.Ok);
            var names = res.Value!.Select(f => f.FileName).ToList();
            Assert.Contains("nvdaControllerClient.dll", names);
            Assert.Contains("nvdaControllerClient64.dll", names);
            Assert.DoesNotContain("Tolk.dll", names);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void Collect_BitnessMismatch_WarnsAndSkips()
    {
        var temp = Path.Combine(Path.GetTempPath(), "gala11y-speech-mm-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            File.WriteAllBytes(Path.Combine(temp, "nvdaControllerClient32.dll"), MakeMinimalPe(0x014C));

            var warnings = new List<string>();
            var res = SpeechRuntimeCollector.Collect(temp, targetBitness: 64, forRenpy: true, warnings);
            Assert.True(res.Ok);
            Assert.Empty(res.Value!);
            Assert.Single(warnings);
            Assert.Contains("64 位", warnings[0]);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
