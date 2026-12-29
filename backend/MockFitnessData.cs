namespace SmartDeskDashboard.Api;

internal static class MockFitnessData
{
    public static FitnessSnapshot Create()
    {
        var schema = new FitnessSchema(
            new(new("Fixture weights", "Measured on", "yyyy-MM-dd"), "kg"),
            new(new("Fixture intake", "Logged on", "dd/MM/yyyy"), "kcal", "protein g", "carbs g", "fat g"),
            new(new("Fixture sessions", "Session date", "MM-dd-yyyy"), "Session name"));

        var worksheets = new Dictionary<string, IReadOnlyList<FitnessRow>>(StringComparer.Ordinal)
        {
            ["Fixture weights"] =
            [
                Row(2, ("Measured on", "2026-03-09"), ("kg", "72.5")),
                Row(3, ("Measured on", "2026-03-08"), ("kg", "73")),
                Row(4, ("Measured on", "2026-03-06"), ("kg", "74"))
            ],
            ["Fixture intake"] =
            [
                Row(2, ("Logged on", "09/03/2026"), ("kcal", "520"), ("protein g", "35"), ("carbs g", "55"), ("fat g", "18")),
                Row(3, ("Logged on", "09/03/2026"), ("kcal", "640"), ("protein g", "40"), ("carbs g", "73"), ("fat g", "21")),
                Row(4, ("Logged on", "10/03/2026"), ("kcal", "480"), ("protein g", "30"), ("carbs g", "52"), ("fat g", "16"))
            ],
            ["Fixture sessions"] =
            [
                Row(2, ("Session date", "03-08-2026"), ("Session name", "Fixture mobility")),
                Row(3, ("Session date", "03-09-2026"), ("Session name", "Fixture strength")),
                Row(4, ("Session date", "03-11-2026"), ("Session name", "Fixture intervals"))
            ]
        };

        return FitnessMapper.Map(schema, worksheets);
    }

    private static FitnessRow Row(int number, params (string Column, string Value)[] cells) =>
        new(number, cells.ToDictionary(cell => cell.Column, cell => (string?)cell.Value, StringComparer.Ordinal));
}
