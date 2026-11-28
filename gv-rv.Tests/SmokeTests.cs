using GvRv.Core.Models;
using Xunit;

namespace GvRv.Tests;

public class SmokeTests
{
    [Fact]
    public void CoreAssembly_IsLoadable()
    {
        var coreAssembly = typeof(ArchiveSegment).Assembly;
        Assert.Equal("gv-rv.Core", coreAssembly.GetName().Name);
    }
}
