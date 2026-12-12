namespace WpfApp1.SuperRepair;

public sealed record SuperRepairCloudPackage(
    string Brand,
    string Series,
    string Device,
    string Version,
    IReadOnlyList<string> DownloadUrls,
    IReadOnlyDictionary<string, string> RequestHeaders);
