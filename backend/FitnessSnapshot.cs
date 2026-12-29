using System.Globalization;

namespace SmartDeskDashboard.Api;

internal sealed record FitnessSheetMapping(string Worksheet, string DateColumn, string DateFormat);
internal sealed record BodyweightMapping(FitnessSheetMapping Sheet, string KilogramsColumn);
internal sealed record NutritionMapping(
    FitnessSheetMapping Sheet, string CaloriesColumn, string ProteinColumn, string CarbohydratesColumn, string FatColumn);
internal sealed record TrainingMapping(FitnessSheetMapping Sheet, string SessionColumn);
internal sealed record FitnessSchema(BodyweightMapping Bodyweight, NutritionMapping Nutrition, TrainingMapping Training);

internal sealed record FitnessRow(int Number, IReadOnlyDictionary<string, string?> Cells);
internal sealed record FitnessIssue(string Dataset, int? Row, string Field, string Code);

internal sealed record BodyweightReading(DateOnly Date, decimal Kilograms);
internal sealed record WeeklyBodyweight(DateOnly WeekStart, decimal AverageKilograms, int ReadingCount);
internal sealed record DailyNutrition(
    DateOnly Date, decimal CaloriesKcal, decimal ProteinGrams, decimal CarbohydratesGrams, decimal FatGrams, int EntryCount);
internal sealed record TrainingSession(DateOnly Date, string Name);
internal sealed record WeeklyTraining(DateOnly WeekStart, int SessionCount);
internal sealed record FitnessSnapshot(
    string Status,
    IReadOnlyList<BodyweightReading> Bodyweight,
    IReadOnlyList<WeeklyBodyweight> WeeklyBodyweight,
    IReadOnlyList<DailyNutrition> DailyNutrition,
    IReadOnlyList<TrainingSession> TrainingSessions,
    IReadOnlyList<WeeklyTraining> WeeklyTraining,
    IReadOnlyList<FitnessIssue> Issues);

internal static class FitnessMapper
{
    public static FitnessSnapshot Map(FitnessSchema schema, IReadOnlyDictionary<string, IReadOnlyList<FitnessRow>> worksheets)
    {
        var issues = new List<FitnessIssue>();
        var bodyweight = MapRows(worksheets, schema.Bodyweight.Sheet, "bodyweight", issues, row =>
        {
            var kilograms = row.Number("kilograms", schema.Bodyweight.KilogramsColumn, mustBePositive: true);
            return kilograms is decimal value ? new BodyweightReading(row.Date, value) : null;
        }).OrderBy(reading => reading.Date).ToArray();
        var nutrition = MapRows(worksheets, schema.Nutrition.Sheet, "nutrition", issues, row =>
        {
            var calories = row.Number("caloriesKcal", schema.Nutrition.CaloriesColumn);
            var protein = row.Number("proteinGrams", schema.Nutrition.ProteinColumn);
            var carbohydrates = row.Number("carbohydratesGrams", schema.Nutrition.CarbohydratesColumn);
            var fat = row.Number("fatGrams", schema.Nutrition.FatColumn);
            return calories is decimal kcal && protein is decimal proteinGrams &&
                carbohydrates is decimal carbohydrateGrams && fat is decimal fatGrams
                ? new DailyNutrition(row.Date, kcal, proteinGrams, carbohydrateGrams, fatGrams, 1)
                : null;
        }).GroupBy(entry => entry.Date).OrderBy(day => day.Key).Select(day => new DailyNutrition(
            day.Key, day.Sum(entry => entry.CaloriesKcal), day.Sum(entry => entry.ProteinGrams),
            day.Sum(entry => entry.CarbohydratesGrams), day.Sum(entry => entry.FatGrams), day.Count())).ToArray();
        var training = MapRows(worksheets, schema.Training.Sheet, "training", issues, row =>
        {
            var name = row.Text("session", schema.Training.SessionColumn);
            return name is not null ? new TrainingSession(row.Date, name) : null;
        }).OrderBy(session => session.Date).ToArray();

        var weeklyBodyweight = bodyweight.GroupBy(reading => WeekStart(reading.Date)).Select(week =>
            new WeeklyBodyweight(week.Key, week.Average(reading => reading.Kilograms), week.Count())).ToArray();
        var weeklyTraining = training.GroupBy(session => WeekStart(session.Date)).Select(week =>
            new WeeklyTraining(week.Key, week.Count())).ToArray();

        var hasRecords = bodyweight.Length > 0 || nutrition.Length > 0 || training.Length > 0;
        var status = issues.Count == 0 ? (hasRecords ? "available" : "empty") : (hasRecords ? "partial" : "invalid");
        return new(status, bodyweight, weeklyBodyweight, nutrition, training, weeklyTraining, issues.ToArray());
    }

    private static List<T> MapRows<T>(
        IReadOnlyDictionary<string, IReadOnlyList<FitnessRow>> worksheets, FitnessSheetMapping mapping,
        string dataset, List<FitnessIssue> issues, Func<RowReader, T?> read) where T : class
    {
        var records = new List<T>();
        if (!worksheets.TryGetValue(mapping.Worksheet, out var rows))
        {
            issues.Add(new(dataset, null, "worksheet", "missing"));
            return records;
        }

        var validDateFormat = IsCompleteDateFormat(mapping.DateFormat);
        if (!validDateFormat && rows.Count == 0)
            issues.Add(new(dataset, null, "date", "invalidFormat"));

        foreach (var sourceRow in rows)
        {
            var row = new RowReader(sourceRow, dataset, issues);
            var dateText = row.Text("date", mapping.DateColumn);
            if (!validDateFormat)
                row.Report("date", "invalidFormat");
            else if (dateText is not null && !DateOnly.TryParseExact(
                dateText, mapping.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out row.Date))
                row.Report("date", "invalid");

            var record = read(row);
            if (row.IsValid && record is not null)
                records.Add(record);
        }

        return records;
    }

    private static bool IsCompleteDateFormat(string format)
    {
        // Round trips must preserve day, month and century without defaults from the current date.
        var first = new DateOnly(1998, 11, 23);
        var second = new DateOnly(2098, 2, 13);
        try
        {
            return RoundTrips(first, format) && RoundTrips(second, format);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool RoundTrips(DateOnly date, string format) =>
        DateOnly.TryParseExact(date.ToString(format, CultureInfo.InvariantCulture), format,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) && parsed == date;

    private static DateOnly WeekStart(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private sealed class RowReader(FitnessRow row, string dataset, List<FitnessIssue> issues)
    {
        public DateOnly Date;
        public bool IsValid { get; private set; } = true;

        public string? Text(string field, string column)
        {
            if (row.Cells.TryGetValue(column, out var raw) && !string.IsNullOrWhiteSpace(raw))
                return raw.Trim();

            Report(field, "missing");
            return null;
        }

        public decimal? Number(string field, string column, bool mustBePositive = false)
        {
            var text = Text(field, column);
            if (text is null)
                return null;

            // Keep values and their sums representable in decimal, even for very large sheets.
            if (decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) && value >= 0 && value <= int.MaxValue &&
                (!mustBePositive || value > 0))
                return value;

            Report(field, "invalid");
            return null;
        }

        public void Report(string field, string code)
        {
            IsValid = false;
            issues.Add(new(dataset, row.Number, field, code));
        }
    }
}
