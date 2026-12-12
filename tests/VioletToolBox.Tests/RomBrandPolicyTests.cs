using WpfApp1.Rom;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Brand gate coverage for ROM-05: 魅族 is an allowed after-sales brand (upstream
/// RomSelectAfterSalesSeriesUrlMap), unknown brands are rejected, and an empty brand
/// (catalog listing) stays allowed.
/// </summary>
public sealed class RomBrandPolicyTests
{
    [Theory]
    [InlineData("afterSales", "魅族")]
    [InlineData("afterSales", "OPPO")]
    [InlineData("afterSales", "OnePlus")]
    [InlineData("afterSales", "Realme")]
    [InlineData("afterSales", "Xiaomi")]
    [InlineData("afterSales", "Redmi")]
    [InlineData("full", "魅族")]
    [InlineData("full", "OPPO")]
    public void KnownBrandsAreAllowed(string packageType, string brand)
    {
        Assert.True(RomBrandPolicy.IsKnown(packageType, brand));
        RomBrandPolicy.RequireKnown(packageType, brand);
    }

    [Fact]
    public void EmptyBrandIsAllowedForCatalogListing()
    {
        Assert.True(RomBrandPolicy.IsKnown("afterSales", ""));
        Assert.True(RomBrandPolicy.IsKnown("full", null));
        RomBrandPolicy.RequireKnown("afterSales", "");
    }

    [Theory]
    [InlineData("afterSales", "vivo")]
    [InlineData("full", "huawei")]
    [InlineData("afterSales", "Meizu")]
    public void UnknownBrandsAreRejected(string packageType, string brand)
    {
        Assert.False(RomBrandPolicy.IsKnown(packageType, brand));
        Assert.Throws<InvalidOperationException>(() => RomBrandPolicy.RequireKnown(packageType, brand));
    }
}
