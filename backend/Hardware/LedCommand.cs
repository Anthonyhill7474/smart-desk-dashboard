namespace SmartDeskDashboard.Api.Hardware;

internal readonly record struct LedCommand(LedId Led, RgbColor Color);

internal readonly record struct RgbColor(byte Red, byte Green, byte Blue)
{
    public static RgbColor Off => new(0, 0, 0);
}

internal enum LedId
{
    Led1 = 1,
    Led2 = 2,
    Led3 = 3
}
