using Xunit;

namespace GvRv.Tests;

public class SmokeTests
{
    [Fact]
    public void CoreAssembly_IsLoadable()
    {
        var coreAssembly = typeof(GvRv.Core.Placeholder).Assembly;
        Assert.Equal("gv-rv.Core", coreAssembly.GetName().Name);
    }
}
