using GalA11yForge.Core.Results;

namespace GalA11yForge.Cli.Tests;

public sealed class CliOptionsTests
{
    [Fact]
    public void FromError_MapsGenerateEditsToPartialSuccess()
    {
        var error = ForgeError.Create(ForgeErrorCodes.GenerateEdits, "被手改");

        Assert.Equal(ExitCodes.PartialSuccess, ExitCodes.FromError(error));
        Assert.Equal(5, ExitCodes.FromError(error));
    }

    [Fact]
    public void FromError_MapsGenerateStaleToPartialSuccess()
    {
        var error = ForgeError.Create(ForgeErrorCodes.GenerateStale, "计划变了");

        Assert.Equal(ExitCodes.PartialSuccess, ExitCodes.FromError(error));
    }

    [Fact]
    public void FromError_KeepsArgumentAndDependencyMappings()
    {
        Assert.Equal(ExitCodes.ArgumentError, ExitCodes.FromError(ForgeError.Create(ForgeErrorCodes.ArgumentInvalid, "参数")));
        Assert.Equal(ExitCodes.DependencyMissing, ExitCodes.FromError(ForgeError.Create(ForgeErrorCodes.DependencyMissing, "缺依赖")));
        Assert.Equal(ExitCodes.EngineUnsupported, ExitCodes.FromError(ForgeError.Create(ForgeErrorCodes.EngineUnsupported, "引擎")));
        Assert.Equal(ExitCodes.Success, ExitCodes.FromError(null));
    }
}
