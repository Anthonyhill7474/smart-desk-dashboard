using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SmartDeskDashboard.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed partial record DashboardPreferences(
    [property: JsonRequired] string? Location,
    [property: JsonRequired] string TimeZone,
    [property: JsonRequired] IReadOnlyList<string> EnabledModules)
{
    private readonly AppearancePreferences? appearance;

    // A missing member is supported for existing files and clients.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AppearancePreferences? Appearance
    {
        get => appearance;
        init => appearance = value ?? throw new JsonException("Appearance must be an object.");
    }

    public static DashboardPreferences Defaults => new(null, "Australia/Melbourne", ["spotify", "productivity"])
    {
        Appearance = AppearancePreferences.Defaults
    };

    public string? GetValidationError()
    {
        if (Location is not null && (Location.Length > 100 || Location != Location.Trim() ||
            !LocationPattern().IsMatch(Location)))
            return "Location must be null or a place name of at most 100 characters.";

        if (string.IsNullOrEmpty(TimeZone) || TimeZone.Length > 100 || !TimeZonePattern().IsMatch(TimeZone) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out var zone) || !zone.HasIanaId)
            return "Time zone must be an available IANA identifier such as Australia/Melbourne.";

        if (EnabledModules is null || EnabledModules.Count > 2 ||
            EnabledModules.Any(module => module is not ("spotify" or "productivity")) ||
            EnabledModules.Distinct(StringComparer.Ordinal).Count() != EnabledModules.Count)
            return "Enabled modules must be a list of unique IDs chosen from spotify and productivity.";

        return Appearance?.GetValidationError();
    }

    [GeneratedRegex(@"\A\p{L}[\p{L}\p{M}\p{Nd} .,'’()-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex LocationPattern();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_+-]*(/[A-Za-z0-9_+-]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex TimeZonePattern();
}

internal sealed class PreferenceStorageCorruptedException(JsonException cause)
    : Exception("The preferences file contains invalid data.", cause);

internal sealed class DashboardPreferenceStore(string dataDirectory)
{
    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false
    };

    private readonly string filePath = Path.Combine(dataDirectory, "preferences.json");
    private readonly Lock gate = new();

    public DashboardPreferences Get()
    {
        lock (gate)
            return Read();
    }

    public string? Save(DashboardPreferences preferences, out DashboardPreferences saved)
    {
        saved = preferences;
        var error = preferences.GetValidationError();
        if (error is not null)
            return error;

        lock (gate)
        {
            // Validate existing data before replacement so the operator can recover a damaged file.
            var existing = Read();
            saved = preferences with { Appearance = preferences.Appearance ?? existing.Appearance ?? AppearancePreferences.Defaults };
            Write(saved);
        }

        return null;
    }

    public string? SaveAppearance(AppearancePreferences appearance, out DashboardPreferences? saved)
    {
        saved = null;
        var error = appearance.GetValidationError();
        if (error is not null)
            return error;

        lock (gate)
        {
            var updated = Read() with { Appearance = appearance };
            Write(updated);
            saved = updated;
        }

        return null;
    }

    private void Write(DashboardPreferences preferences)
    {
        Directory.CreateDirectory(dataDirectory);
        var temporaryPath = Path.Combine(dataDirectory, $"preferences-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = File.Open(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, preferences, FileJson);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private DashboardPreferences Read()
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            var preferences = JsonSerializer.Deserialize<DashboardPreferences>(stream, FileJson);
            if (preferences is null || preferences.GetValidationError() is not null)
                throw new JsonException("Expected a valid dashboard preference object.");

            return preferences.Appearance is null
                ? preferences with { Appearance = AppearancePreferences.Defaults }
                : preferences;
        }
        catch (FileNotFoundException)
        {
            return DashboardPreferences.Defaults;
        }
        catch (DirectoryNotFoundException)
        {
            return DashboardPreferences.Defaults;
        }
        catch (JsonException exception)
        {
            throw new PreferenceStorageCorruptedException(exception);
        }
    }
}
