namespace NetworkDiagnostic.Core.Utils;

public static class Guard
{
    public static string NotNullOrWhiteSpace(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{name} is required.", name) : value.Trim();

    public static int InRange(int value, int min, int max, string name) =>
        value >= min && value <= max ? value : throw new ArgumentOutOfRangeException(name, $"{name} must be {min}..{max}.");
}

public static class Format
{
    public static string Ms(double? v) => v.HasValue ? $"{v.Value:F1} ms" : "N/A";
    public static string Percent(double? v) => v.HasValue ? $"{v.Value:F1}%" : "N/A";
    public static string Mbps(double? v) => v.HasValue ? $"{v.Value:F2} Mbps" : "N/A";
    public static string Bytes(long v) => v switch
    {
        >= 1_073_741_824 => $"{v / 1_073_741_824.0:F2} GB",
        >= 1_048_576 => $"{v / 1_048_576.0:F2} MB",
        >= 1024 => $"{v / 1024.0:F1} KB",
        _ => $"{v} B"
    };
}
