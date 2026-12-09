using Kodemancer.Core;

namespace Kodemancer.Core.Tests;

public class ProductInfoTests
{
    [Fact]
    public void Banner_Always_NamesProductMakerAndVersion()
    {
        Assert.Equal("Kodemancer 0.1.0 by TM Dev Lab. The coding agent that proves what it delivered.",
            ProductInfo.Banner);
    }
}
