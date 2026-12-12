using System;
using System.Collections.Generic;

namespace WpfApp1.Rom
{
    /// <summary>
    /// Pure brand gate for the ROM catalog / versions / download-link entries, mirroring the
    /// upstream <c>RomSelectAfterSalesSeriesUrlMap</c> / <c>RomSelectFullPackageSeriesUrlMap</c>
    /// brand sets (upstream <c>RomDownload.cs:459-560</c>). After-sales includes Meizu via the
    /// compact index; full packages cover OPPO / OnePlus / Realme / Xiaomi / Redmi, with Meizu
    /// resolved through its compact entry path. Unknown brands are rejected before the request
    /// leaves the bridge; an empty brand (catalog listing) stays allowed.
    /// </summary>
    public static class RomBrandPolicy
    {
        private static readonly HashSet<string> AfterSalesBrands = new(StringComparer.OrdinalIgnoreCase)
        {
            "OPPO", "OnePlus", "Realme", "Xiaomi", "Redmi", "魅族"
        };

        private static readonly HashSet<string> FullBrands = new(StringComparer.OrdinalIgnoreCase)
        {
            "OPPO", "OnePlus", "Realme", "Xiaomi", "Redmi", "魅族"
        };

        /// <summary>True when the brand is a known entry for the package type; empty brand is allowed.</summary>
        public static bool IsKnown(string packageType, string? brand)
        {
            if (string.IsNullOrWhiteSpace(brand)) return true;
            var set = IsAfterSales(packageType) ? AfterSalesBrands : FullBrands;
            return set.Contains(brand.Trim());
        }

        /// <summary>Throws <see cref="InvalidOperationException"/> when the brand is not a known entry.</summary>
        public static void RequireKnown(string packageType, string? brand)
        {
            if (IsKnown(packageType, brand)) return;
            var set = IsAfterSales(packageType) ? AfterSalesBrands : FullBrands;
            var supported = string.Join(" / ", set);
            throw new InvalidOperationException(
                $"不支持的品牌 {brand}；{packageType} 支持：{supported}。");
        }

        private static bool IsAfterSales(string packageType) =>
            string.Equals(packageType, "afterSales", StringComparison.OrdinalIgnoreCase);
    }
}
