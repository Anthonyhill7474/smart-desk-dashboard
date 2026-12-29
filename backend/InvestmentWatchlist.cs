using System.Collections.Immutable;

namespace SmartDeskDashboard.Api;

internal sealed record InvestmentQuote(
    decimal Price, decimal PreviousClose, DateTimeOffset QuotedAt, int DelayMinutes)
{
    public bool IsDelayed => DelayMinutes > 0;
    public decimal DailyChange => Price - PreviousClose;
    public decimal DailyChangePercent => Math.Round(DailyChange / PreviousClose * 100, 2, MidpointRounding.AwayFromZero);
}

internal sealed record InvestmentHistoryPoint(DateOnly Date, decimal? Close);

internal sealed record InvestmentInstrument(
    string Symbol, string Name, string Kind, string Currency, string MarketStatus,
    InvestmentQuote Quote, ImmutableArray<InvestmentHistoryPoint> History);

internal sealed record InvestmentWatchlist(
    string Status, string Source, DateTimeOffset AsOf, ImmutableArray<InvestmentInstrument> Instruments);
