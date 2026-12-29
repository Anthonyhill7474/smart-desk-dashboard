using System.Globalization;
using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AppearancePreferences(
    [property: JsonRequired] string Mode,
    [property: JsonRequired] string FixedPalette,
    [property: JsonRequired] string DayPalette,
    [property: JsonRequired] string DayStart,
    [property: JsonRequired] string NightPalette,
    [property: JsonRequired] string NightStart)
{
    public static AppearancePreferences Defaults { get; } =
        new("automatic", "carbon", "paper", "07:00", "carbon", "21:00");

    public string? GetValidationError()
    {
        if (Mode is not ("automatic" or "fixed"))
            return "Appearance mode must be automatic or fixed.";

        if (!IsPalette(FixedPalette) || !IsPalette(DayPalette) || !IsPalette(NightPalette))
            return "Appearance palettes must be paper, carbon or midnight.";

        if (!TimeOnly.TryParseExact(DayStart, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
            !TimeOnly.TryParseExact(NightStart, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var night))
            return "Appearance start times must use 24-hour HH:mm format.";

        if (day == night)
            return "Day and night start times must differ. Use fixed mode for a constant palette.";

        return null;
    }

    private static bool IsPalette(string palette) => palette is "paper" or "carbon" or "midnight";
}
