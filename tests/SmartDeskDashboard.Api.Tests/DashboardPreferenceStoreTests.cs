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
        Assert.Empty(directory.GetFiles());

        Assert.Null(store.Save(new("Montréal, QC", "America/Toronto", ["productivity"])));
        var restored = new DashboardPreferenceStore(directory.FullName).Get();
        Assert.Equal("Montréal, QC", restored.Location);
        Assert.Equal("America/Toronto", restored.TimeZone);
        Assert.Equal(["productivity"], restored.EnabledModules);
        Assert.Equal("preferences.json", Assert.Single(directory.GetFiles()).Name);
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
        Assert.Null(store.Save(new("Example City", "Europe/Paris", [])));
        var path = Path.Combine(directory.FullName, "preferences.json");
        var saved = File.ReadAllBytes(path);

        Assert.NotNull(store.Save(new(location, zone, [first, second!])));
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
    public void CorruptFilesArePreservedOnReadsAndWrites(string contents)
    {
        var path = Path.Combine(directory.FullName, "preferences.json");
        File.WriteAllText(path, contents);
        var store = new DashboardPreferenceStore(directory.FullName);

        Assert.Throws<PreferenceStorageCorruptedException>(store.Get);
        Assert.Throws<PreferenceStorageCorruptedException>(() => store.Save(DashboardPreferences.Defaults));
        Assert.Equal(contents, File.ReadAllText(path));
        Assert.Single(directory.GetFiles());
    }

    public void Dispose() => directory.Delete(recursive: true);
}
