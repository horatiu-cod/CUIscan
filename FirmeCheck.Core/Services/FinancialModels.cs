namespace FirmeCheck.Core;

public sealed record FinancialIndicator(string Code, string Name, decimal Value);

public sealed record FinancialYearReport(
    int Year,
    bool HasData,
    decimal? Revenue,
    decimal? NetProfit,
    decimal? EmployeeCount,
    decimal? TotalDebt,
    decimal? TotalAssets,
    decimal? Equity,
    decimal? CurrentAssets,
    decimal? CurrentLiabilities,
    decimal? WorkingCapital,
    decimal? RetainedEarnings,
    decimal? Ebit,
    decimal? AltmanZPrime,
    string? AltmanRiskCategory,
    string? AltmanUnavailableReason,
    IReadOnlyList<FinancialIndicator> Indicators);

public sealed record FinancialHistoryResult(
    int StartYear,
    int EndYear,
    DateTime RetrievedAtUtc,
    IReadOnlyList<FinancialYearReport> Years,
    string? ErrorMessage);

public sealed record AltmanZPrimeInputs(
    decimal? WorkingCapital,
    decimal? TotalAssets,
    decimal? RetainedEarnings,
    decimal? Ebit,
    decimal? Equity,
    decimal? TotalLiabilities,
    decimal? Sales);

public sealed record AltmanZPrimeResult(decimal? Score, string? RiskCategory, string? UnavailableReason);
