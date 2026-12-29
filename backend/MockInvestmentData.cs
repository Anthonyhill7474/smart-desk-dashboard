using System.Collections.Immutable;

namespace SmartDeskDashboard.Api;

internal static class MockInvestmentData
{
    private static readonly DateTimeOffset AsOf = new(2026, 3, 11, 4, 0, 0, TimeSpan.Zero);

    private static readonly ImmutableArray<InvestmentInstrument> Catalog =
    [
        new("SYNTHETF", "Synthetic Broad Market ETF", "etf", "AUD", "open",
            new(102.50m, 100m, AsOf.AddMinutes(-15), 15),
            [
                new(new(2026, 3, 5), 97.80m),
                new(new(2026, 3, 6), null),
                new(new(2026, 3, 9), 99.20m),
                new(new(2026, 3, 10), 100m)
            ]),
        new("SYNTHEQ", "Synthetic Industries", "equity", "USD", "closed",
            new(48.75m, 50m, new(2026, 3, 10, 20, 0, 0, TimeSpan.Zero), 0),
            [
                new(new(2026, 3, 5), 51.25m),
                new(new(2026, 3, 6), 50.10m),
                new(new(2026, 3, 9), 50m),
                new(new(2026, 3, 10), 48.75m)
            ])
    ];

    public static InvestmentWatchlist Create(string? configuredSymbols)
    {
        if (configuredSymbols is null)
            return Snapshot("available", Catalog);
        if (string.IsNullOrWhiteSpace(configuredSymbols))
            return Snapshot("empty", []);

        var instruments = ImmutableArray.CreateBuilder<InvestmentInstrument>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var symbol in configuredSymbols.Split(',', StringSplitOptions.TrimEntries))
        {
            var instrument = Catalog.FirstOrDefault(item => item.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            if (instrument is null || !seen.Add(instrument.Symbol))
                return Snapshot("invalidConfiguration", []);

            instruments.Add(instrument);
        }

        return Snapshot("available", instruments.ToImmutable());
    }

    private static InvestmentWatchlist Snapshot(string status, ImmutableArray<InvestmentInstrument> instruments) =>
        new(status, "synthetic", AsOf, instruments);
}
