using System.Globalization;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class FitnessMapperTests
{
    private static readonly FitnessSchema Schema = new(
        new(new("Sample mass", "On", "dd/MM/yyyy"), "Reading"),
        new(new("Sample food", "Day", "yyyy-MM-dd"), "Energy", "Protein", "Carbs", "Fat"),
        new(new("Sample training", "When", "MM-dd-yyyy"), "Workout"));

    [Fact]
    public void MapsConfiguredNamesAndFormatsWithoutUsingProcessCulture()
    {
        var worksheets = Sheets(
            bodyweight: [Row(7, ("On", "04/03/2026"), ("Reading", "71.5"), ("kg", "99"))],
            nutrition: [Row(9, ("Day", "2026-03-04"), ("Energy", "400.5"), ("Protein", "20"),
                ("Carbs", "70"), ("Fat", "0"))],
            training: [Row(11, ("When", "03-04-2026"), ("Workout", "  Fixture session  "))]);
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var snapshot = FitnessMapper.Map(Schema, worksheets);
            var date = new DateOnly(2026, 3, 4);

            Assert.Equal("available", snapshot.Status);
            Assert.Empty(snapshot.Issues);
            Assert.Equal(new BodyweightReading(date, 71.5m), Assert.Single(snapshot.Bodyweight));
            Assert.Equal(new DailyNutrition(date, 400.5m, 20m, 70m, 0m, 1), Assert.Single(snapshot.DailyNutrition));
            Assert.Equal(new TrainingSession(date, "Fixture session"), Assert.Single(snapshot.TrainingSessions));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void ReportsAllInvalidFieldsAndExcludesWholeRowsFromSummaries()
    {
        var snapshot = FitnessMapper.Map(Schema, Sheets(
            bodyweight:
            [
                Row(5, ("On", "2026-03-08"), ("Other", "73")),
                Row(7, ("On", "08/03/2026"), ("Reading", "73"))
            ],
            nutrition:
            [
                Row(10, ("Day", "2026-03-08"), ("Energy", "500"), ("Protein", "30"),
                    ("Carbs", "52"), ("Fat", "18")),
                Row(14, ("Day", "2026-03-08"), ("Energy", "1000"), ("Protein", " "),
                    ("Carbs", "-1"), ("Fat", "arbitrary fixture text"))
            ],
            training: [Row(22, ("When", "02-29-2026"), ("Workout", null))]));

        Assert.Equal("partial", snapshot.Status);
        Assert.Equal(new FitnessIssue[]
        {
            new("bodyweight", 5, "date", "invalid"),
            new("bodyweight", 5, "kilograms", "missing"),
            new("nutrition", 14, "proteinGrams", "missing"),
            new("nutrition", 14, "carbohydratesGrams", "invalid"),
            new("nutrition", 14, "fatGrams", "invalid"),
            new("training", 22, "date", "invalid"),
            new("training", 22, "session", "missing")
        }, snapshot.Issues);
        Assert.Equal(73m, Assert.Single(snapshot.WeeklyBodyweight).AverageKilograms);
        Assert.Equal(500m, Assert.Single(snapshot.DailyNutrition).CaloriesKcal);
        Assert.Empty(snapshot.WeeklyTraining);
    }

    [Theory]
    [InlineData("dd/MM", "04/03", "invalidFormat")]
    [InlineData("dd/MM/yy", "04/03/26", "invalidFormat")]
    [InlineData("dd/MM/yyyy '", "04/03/2026", "invalidFormat")]
    [InlineData("dd/MM/yyyy", "4/3/2026", "invalid")]
    [InlineData("dd/MM/yyyy", "", "missing")]
    public void RejectsIncompleteFormatsAndDatesThatDoNotMatch(string format, string input, string code)
    {
        var schema = Schema with { Bodyweight = Schema.Bodyweight with { Sheet = Schema.Bodyweight.Sheet with { DateFormat = format } } };
        var snapshot = FitnessMapper.Map(schema, Sheets(
            bodyweight: [Row(12, ("On", input), ("Reading", "72"))]));

        Assert.Equal("invalid", snapshot.Status);
        Assert.Empty(snapshot.Bodyweight);
        Assert.Equal(new FitnessIssue("bodyweight", 12, "date", code), Assert.Single(snapshot.Issues));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-72")]
    [InlineData("72,4")]
    [InlineData("NaN")]
    [InlineData("2147483648")]
    public void RejectsInvalidBodyweightValues(string input)
    {
        var snapshot = FitnessMapper.Map(Schema, Sheets(
            bodyweight: [Row(2, ("On", "08/03/2026"), ("Reading", input))]));

        Assert.Equal("invalid", snapshot.Status);
        Assert.Empty(snapshot.WeeklyBodyweight);
        Assert.Equal(new FitnessIssue("bodyweight", 2, "kilograms", "invalid"), Assert.Single(snapshot.Issues));
    }

    [Fact]
    public void DistinguishesEmptyWorksheetsFromMissingWorksheet()
    {
        var worksheets = Sheets();
        var empty = FitnessMapper.Map(Schema, worksheets);
        Assert.Equal("empty", empty.Status);
        Assert.Empty(empty.Issues);

        worksheets.Remove(Schema.Nutrition.Sheet.Worksheet);
        var invalid = FitnessMapper.Map(Schema, worksheets);
        Assert.Equal("invalid", invalid.Status);
        Assert.Empty(invalid.DailyNutrition);
        Assert.Equal(new FitnessIssue("nutrition", null, "worksheet", "missing"), Assert.Single(invalid.Issues));
    }

    [Fact]
    public void ComputesChronologicalTrendsAndOnlyAggregatesRecordedDaysAndWeeks()
    {
        var snapshot = MockFitnessData.Create();
        var sunday = new DateOnly(2026, 3, 8);
        var monday = sunday.AddDays(1);

        Assert.Equal("available", snapshot.Status);
        Assert.Empty(snapshot.Issues);
        Assert.Equal(new BodyweightReading[]
        {
            new(sunday.AddDays(-2), 74m), new(sunday, 73m), new(monday, 72.5m)
        }, snapshot.Bodyweight);
        Assert.Equal(new WeeklyBodyweight[]
        {
            new(monday.AddDays(-7), 73.5m, 2), new(monday, 72.5m, 1)
        }, snapshot.WeeklyBodyweight);
        Assert.Equal(new DailyNutrition[]
        {
            new(monday, 1160m, 75m, 128m, 39m, 2), new(monday.AddDays(1), 480m, 30m, 52m, 16m, 1)
        }, snapshot.DailyNutrition);
        Assert.Equal(new TrainingSession[]
        {
            new(sunday, "Fixture mobility"), new(monday, "Fixture strength"), new(monday.AddDays(2), "Fixture intervals")
        }, snapshot.TrainingSessions);
        Assert.Equal(new WeeklyTraining[]
        {
            new(monday.AddDays(-7), 1), new(monday, 2)
        }, snapshot.WeeklyTraining);
    }

    private static Dictionary<string, IReadOnlyList<FitnessRow>> Sheets(
        FitnessRow[]? bodyweight = null, FitnessRow[]? nutrition = null, FitnessRow[]? training = null) =>
        new(StringComparer.Ordinal)
        {
            [Schema.Bodyweight.Sheet.Worksheet] = bodyweight ?? [],
            [Schema.Nutrition.Sheet.Worksheet] = nutrition ?? [],
            [Schema.Training.Sheet.Worksheet] = training ?? []
        };

    private static FitnessRow Row(int number, params (string Column, string? Value)[] cells) =>
        new(number, cells.ToDictionary(cell => cell.Column, cell => cell.Value, StringComparer.Ordinal));
}
