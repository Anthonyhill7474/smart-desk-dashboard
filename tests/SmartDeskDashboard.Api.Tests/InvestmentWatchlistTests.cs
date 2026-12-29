using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class InvestmentWatchlistTests
{
    [Fact]
    public void DefaultWatchlistHasSyntheticEtfAndEquityQuotes()
    {
        var snapshot = MockInvestmentData.Create(null);

        Assert.Equal("available", snapshot.Status);
        Assert.Equal("synthetic", snapshot.Source);
        Assert.Equal(new DateTimeOffset(2026, 3, 11, 4, 0, 0, TimeSpan.Zero), snapshot.AsOf);
        Assert.Collection(snapshot.Instruments, etf =>
        {
            Assert.Equal("SYNTHETF", etf.Symbol);
            Assert.Equal("etf", etf.Kind);
            Assert.Equal("AUD", etf.Currency);
            Assert.Equal("open", etf.MarketStatus);
            Assert.Equal(102.50m, etf.Quote.Price);
            Assert.Equal(100m, etf.Quote.PreviousClose);
            Assert.True(etf.Quote.IsDelayed);
            Assert.Equal(15, etf.Quote.DelayMinutes);
            Assert.Equal(snapshot.AsOf.AddMinutes(-15), etf.Quote.QuotedAt);
            Assert.Equal(TimeSpan.Zero, etf.Quote.QuotedAt.Offset);
            Assert.Equal(2.50m, etf.Quote.DailyChange);
            Assert.Equal(2.50m, etf.Quote.DailyChangePercent);
        }, equity =>
        {
            Assert.Equal("SYNTHEQ", equity.Symbol);
            Assert.Equal("equity", equity.Kind);
            Assert.Equal("USD", equity.Currency);
            Assert.Equal("closed", equity.MarketStatus);
            Assert.Equal(48.75m, equity.Quote.Price);
            Assert.False(equity.Quote.IsDelayed);
            Assert.Equal(0, equity.Quote.DelayMinutes);
            Assert.Equal(new DateTimeOffset(2026, 3, 10, 20, 0, 0, TimeSpan.Zero), equity.Quote.QuotedAt);
            Assert.Equal(TimeSpan.Zero, equity.Quote.QuotedAt.Offset);
            Assert.Equal(-1.25m, equity.Quote.DailyChange);
            Assert.Equal(-2.50m, equity.Quote.DailyChangePercent);
        });
    }

    [Fact]
    public void HistoryContainsOrderedClosingPricesAndPreservesMissingData()
    {
        var snapshot = MockInvestmentData.Create(null);
        var etf = snapshot.Instruments[0];
        var equity = snapshot.Instruments[1];
        DateOnly[] dates = [new(2026, 3, 5), new(2026, 3, 6), new(2026, 3, 9), new(2026, 3, 10)];

        Assert.Equal(dates, etf.History.Select(point => point.Date));
        Assert.Equal(dates, equity.History.Select(point => point.Date));
        Assert.Equal<decimal?>([97.80m, null, 99.20m, etf.Quote.PreviousClose], etf.History.Select(point => point.Close));
        Assert.Equal<decimal?>([51.25m, 50.10m, equity.Quote.PreviousClose, equity.Quote.Price],
            equity.History.Select(point => point.Close));
    }

    [Theory]
    [InlineData("  syntheq  , synthetf ", "SYNTHEQ,SYNTHETF")]
    [InlineData("SynthEtf", "SYNTHETF")]
    [InlineData("SYNTHEQ", "SYNTHEQ")]
    public void ConfiguredWatchlistUsesCanonicalSymbolsInConfiguredOrder(string configuration, string expected)
    {
        var snapshot = MockInvestmentData.Create(configuration);

        Assert.Equal("available", snapshot.Status);
        Assert.Equal(expected, string.Join(',', snapshot.Instruments.Select(instrument => instrument.Symbol)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void BlankConfigurationCreatesEmptyWatchlist(string configuration)
    {
        var snapshot = MockInvestmentData.Create(configuration);

        Assert.Equal("empty", snapshot.Status);
        Assert.Empty(snapshot.Instruments);
    }

    [Theory]
    [InlineData("UNKNOWN")]
    [InlineData("SYNTHETF,SYNTH-ETF")]
    [InlineData("SYNTHETF,synthetf")]
    [InlineData("SYNTHEQ,")]
    [InlineData(",SYNTHEQ")]
    [InlineData("SYNTHETF,,SYNTHEQ")]
    public void InvalidWatchlistDoesNotReturnPartialData(string configuration)
    {
        var snapshot = MockInvestmentData.Create(configuration);

        Assert.Equal("invalidConfiguration", snapshot.Status);
        Assert.Empty(snapshot.Instruments);
    }
}
