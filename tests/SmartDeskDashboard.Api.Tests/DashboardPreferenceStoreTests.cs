using SmartDeskDashboard.Api;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class DashboardPreferenceStoreTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("smart-desk-preferences-");

    [Fact]
    public void MissingFileUsesDefaultsAndSavedValuesSurviveRestart()
    {
        var store = new DashboardPreferenceStore(directory.FullName);
        var defaults = store.Get();
        Assert.Null(defaults.Location);
        Assert.Equal("Australia/Melbourne", defaults.TimeZone);
        Assert.Equal(["spotify", "productivity"], defaults.EnabledModules);
        Assert.Equal(new AppearancePreferences("automatic", "carbon", "paper", "07:00", "carbon", "21:00"),
            defaults.Appearance);
        Assert.Empty(directory.GetFiles());

        Assert.Null(store.Save(new("Montréal, QC", "America/Toronto", ["productivity"]), out _));
        var restored = new DashboardPreferenceStore(directory.FullName).Get();
        Assert.Equal("Montréal, QC", restored.Location);
        Assert.Equal("America/Toronto", restored.TimeZone);
        Assert.Equal(["productivity"], restored.EnabledModules);
        Assert.Equal("preferences.json", Assert.Single(directory.GetFiles()).Name);
    }

    [Theory]
    [InlineData("paper")]
    [InlineData("carbon")]
    [InlineData("midnight")]
    public void EachFixedPaletteSurvivesRestart(string palette)
    {
        var appearance = AppearancePreferences.Defaults with { Mode = "fixed", FixedPalette = palette };
        var store = new DashboardPreferenceStore(directory.FullName);

        Assert.Null(store.Save(DashboardPreferences.Defaults with { Appearance = appearance }, out _));
        Assert.Equal(appearance, new DashboardPreferenceStore(directory.FullName).Get().Appearance);
    }

    [Fact]
    public void LegacyFileUsesDefaultAppearanceAndLegacyWritesPreserveCustomAppearance()
    {
        const string legacy = """{"location":"Example City","timeZone":"Pacific/Auckland","enabledModules":[]}""";
        var path = Path.Combine(directory.FullName, "preferences.json");
        File.WriteAllText(path, legacy);
        var store = new DashboardPreferenceStore(directory.FullName);

        var defaults = store.Get();
        Assert.Equal("Pacific/Auckland", defaults.TimeZone);
        Assert.Equal(AppearancePreferences.Defaults, defaults.Appearance);
        Assert.Equal(legacy, File.ReadAllText(path));

        var custom = new AppearancePreferences("automatic", "paper", "midnight", "22:00", "paper", "05:15");
        Assert.Null(store.Save(defaults with { Appearance = custom }, out _));
        Assert.Null(store.Save(new("Fixture City", "America/Toronto", ["spotify"]), out var saved));
        Assert.Equal(custom, saved.Appearance);
        var restored = new DashboardPreferenceStore(directory.FullName).Get();
        Assert.Equal(custom, restored.Appearance);
        Assert.Equal("America/Toronto", restored.TimeZone);
    }

    [Theory]
    [InlineData("", "Australia/Melbourne", "spotify", "productivity")]
    [InlineData("City\nName", "Australia/Melbourne", "spotify", "productivity")]
    [InlineData("  City", "Australia/Melbourne", "spotify", "productivity")]
    [InlineData(null, "Mars/Olympus", "spotify", "productivity")]
    [InlineData(null, "../../UTC", "spotify", "productivity")]
    [InlineData(null, "Eastern Standard Time", "spotify", "productivity")]
    [InlineData(null, "Australia/Melbourne", "spotify", "spotify")]
    [InlineData(null, "Australia/Melbourne", "spotify", "weather")]
    [InlineData(null, "Australia/Melbourne", "spotify", null)]
    public void InvalidValuesDoNotReplaceSavedData(string? location, string zone, string first, string? second)
    {
        var store = new DashboardPreferenceStore(directory.FullName);
        Assert.Null(store.Save(new("Example City", "Europe/Paris", []), out _));
        var path = Path.Combine(directory.FullName, "preferences.json");
        var saved = File.ReadAllBytes(path);

        Assert.NotNull(store.Save(new(location, zone, [first, second!]), out _));
        Assert.Equal(saved, File.ReadAllBytes(path));
        Assert.Single(directory.GetFiles());
    }

    [Theory]
    [InlineData("system", "paper", "carbon", "midnight", "07:00", "21:00", "mode")]
    [InlineData(null, "paper", "carbon", "midnight", "07:00", "21:00", "mode")]
    [InlineData("automatic", "blue", "carbon", "midnight", "07:00", "21:00", "palettes")]
    [InlineData("automatic", "paper", "Carbon", "midnight", "07:00", "21:00", "palettes")]
    [InlineData("automatic", "paper", "carbon", null, "07:00", "21:00", "palettes")]
    [InlineData("automatic", "paper", "carbon", "midnight", "7:00", "21:00", "HH:mm")]
    [InlineData("automatic", "paper", "carbon", "midnight", "07:00", "24:00", "HH:mm")]
    [InlineData("automatic", "paper", "carbon", "midnight", "07:00 ", "21:00", "HH:mm")]
    [InlineData("automatic", "paper", "carbon", "midnight", "07:00", "21:00:00", "HH:mm")]
    [InlineData("automatic", "paper", "carbon", "midnight", "07:00", "07:00", "Use fixed mode")]
    public void InvalidAppearanceDoesNotReplaceSavedData(
        string? mode, string fixedPalette, string dayPalette, string? nightPalette,
        string dayStart, string nightStart, string expectedError)
    {
        var store = new DashboardPreferenceStore(directory.FullName);
        Assert.Null(store.Save(DashboardPreferences.Defaults, out _));
        var path = Path.Combine(directory.FullName, "preferences.json");
        var saved = File.ReadAllBytes(path);
        var appearance = new AppearancePreferences(mode!, fixedPalette, dayPalette, dayStart, nightPalette!, nightStart);

        var error = store.Save(DashboardPreferences.Defaults with { Appearance = appearance }, out _);

        Assert.Contains(expectedError, error);
        Assert.Equal(saved, File.ReadAllBytes(path));
        Assert.Single(directory.GetFiles());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"location":null,"timeZone":"Mars/Olympus","enabledModules":[]}""")]
    [InlineData("""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":null}""")]
    [InlineData("""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":[],"token":"synthetic"}""")]
    [InlineData("""{"location":null,"timeZone":"UTC","timeZone":"Australia/Melbourne","enabledModules":[]}""")]
    [InlineData("""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":[],"appearance":null}""")]
    [InlineData("""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":[],"appearance":{}}""")]
    [InlineData("""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":[],"appearance":{"mode":"automatic","fixedPalette":"carbon","dayPalette":"paper","dayStart":"07:00","nightPalette":"carbon","nightStart":"07:00"}}""")]
    public void CorruptFilesArePreservedOnReadsAndWrites(string contents)
    {
        var path = Path.Combine(directory.FullName, "preferences.json");
        File.WriteAllText(path, contents);
        var store = new DashboardPreferenceStore(directory.FullName);

        Assert.Throws<PreferenceStorageCorruptedException>(store.Get);
        Assert.Throws<PreferenceStorageCorruptedException>(() => store.Save(DashboardPreferences.Defaults, out _));
        Assert.Equal(contents, File.ReadAllText(path));
        Assert.Single(directory.GetFiles());
    }

    public void Dispose() => directory.Delete(recursive: true);
}
