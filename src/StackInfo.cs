namespace RipClipShip;

public static class StackInfo
{
    public const string Product = "Rip Clip & Ship";
    public static string Version =>
        typeof(StackInfo).Assembly.GetName().Version is { } version ? version.ToString(3) : "0.1.0";
}
