using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace FirmeCheck.Core;

public sealed class AnafRequestThrottle(TimeSpan minimumInterval)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long? _lastRequestStarted;

    public async Task<HttpResponseMessage> SendAsync(
        HttpClient httpClient,
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_lastRequestStarted.HasValue)
            {
                var elapsed = Stopwatch.GetElapsedTime(_lastRequestStarted.Value);
                var remaining = minimumInterval - elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, cancellationToken);
                }
            }

            _lastRequestStarted = Stopwatch.GetTimestamp();
            return await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }
}

public sealed class AnafFinancialHistoryService(
    HttpClient httpClient,
    AnafRequestThrottle requestThrottle)
{
    private const int FirstFinancialYear = 2014;
    private const string Endpoint = "bilant";

    public async Task<FinancialHistoryResult> GetHistoryAsync(
        string cui,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(cui, NumberStyles.None, CultureInfo.InvariantCulture, out var numericCui))
        {
            throw new ArgumentException("CUI-ul trebuie să conțină doar cifre.", nameof(cui));
        }

        var currentYear = DateTime.Today.Year;
        var reports = new List<FinancialYearReport>(currentYear - FirstFinancialYear + 1);
        string? errorMessage = null;

        for (var year = FirstFinancialYear; year <= currentYear; year++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                reports.Add(await GetYearAsync(numericCui, year, cancellationToken));
            }
            catch (HttpRequestException exception)
            {
                errorMessage = $"ANAF nu a furnizat bilanțul pentru {year}: {exception.Message}";
                break;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                errorMessage = $"Interogarea bilanțului ANAF pentru {year} a expirat.";
                break;
            }
            catch (JsonException)
            {
                errorMessage = $"Răspunsul bilanțului ANAF pentru {year} nu este JSON valid.";
                break;
            }
            catch (InvalidDataException exception)
            {
                errorMessage = $"Răspunsul bilanțului ANAF pentru {year} este invalid: {exception.Message}";
                break;
            }
        }

        return new FinancialHistoryResult(
            FirstFinancialYear,
            currentYear,
            DateTime.UtcNow,
            reports,
            errorMessage);
    }

    private async Task<FinancialYearReport> GetYearAsync(
        long cui,
        int year,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{Endpoint}?an={year.ToString(CultureInfo.InvariantCulture)}&cui={cui.ToString(CultureInfo.InvariantCulture)}");
        using var response = await requestThrottle.SendAsync(httpClient, request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
        {
            return EmptyReport(year);
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return ParseReport(document.RootElement, cui, year);
    }

    private static FinancialYearReport ParseReport(JsonElement root, long requestedCui, int requestedYear)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Răspunsul nu este un obiect JSON.");
        }

        var returnedCui = ReadLong(root, "cui");
        var returnedYear = ReadLong(root, "an");
        if (returnedCui.HasValue && returnedCui.Value != requestedCui
            || returnedYear.HasValue && returnedYear.Value != requestedYear)
        {
            throw new InvalidDataException("CUI-ul sau anul din răspuns nu corespunde interogării.");
        }

        if (!TryGetProperty(root, "i", out var indicatorsElement)
            || indicatorsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Răspunsul nu conține lista de indicatori financiari.");
        }

        var indicators = new List<FinancialIndicator>();
        foreach (var item in indicatorsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Lista de indicatori conține un element invalid.");
            }

            var code = ReadString(item, "indicator") ?? string.Empty;
            var name = ReadString(item, "val_den_indicator") ?? string.Empty;
            if (!TryGetProperty(item, "val_indicator", out var indicatorValue)
                || indicatorValue.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            if (!TryReadDecimal(item, "val_indicator", out var value))
            {
                throw new InvalidDataException($"Valoarea indicatorului {code} nu este numerică.");
            }

            indicators.Add(new FinancialIndicator(code, name, value));
        }

        if (indicators.Count == 0)
        {
            return EmptyReport(requestedYear);
        }

        var fixedAssets = FindValue(indicators, "ACTIVEIMOBILIZATETOTAL");
        var currentAssets = FindValue(indicators, "ACTIVECIRCULANTETOTAL");
        var prepaidExpenses = FindValue(indicators, "CHELTUIELIINAVANS");
        decimal? totalAssets = FindValue(indicators, "ACTIVETOTAL", "TOTALACTIVE")
            ?? (fixedAssets.HasValue && currentAssets.HasValue && prepaidExpenses.HasValue
                ? fixedAssets.Value + currentAssets.Value + prepaidExpenses.Value
                : null);
        var netProfit = Difference(
            FindValue(indicators, "PROFITNET"),
            FindValue(indicators, "PIERDERENETA"));
        var retainedEarnings = Difference(
            FindValue(indicators, "PROFITREPORTAT"),
            FindValue(indicators, "PIERDEREAREPORTATA"))
            ?? FindValue(indicators, "REZULTATULREPORTAT");
        var ebit = Difference(
            FindValue(indicators, "PROFITDINEXPLOATARE", "REZULTATULDINEXPLOATARE"),
            FindValue(indicators, "PIERDEREADINEXPLOATARE"));
        var currentLiabilities = FindCurrentLiabilities(indicators);
        var totalDebt = FindTotalLiabilities(indicators, currentLiabilities);
        decimal? workingCapital = currentAssets.HasValue && currentLiabilities.HasValue
            ? currentAssets.Value - currentLiabilities.Value
            : null;
        var revenue = FindValue(indicators, "CIFRADEAFACERINETA", "CIFRADEAFACERE");
        var equity = FindValue(indicators, "CAPITALURITOTAL", "CAPITALURIPROPRII", "CAPITALSIREZERVETOTAL");
        var employeeCount = FindEmployees(indicators);

        var altman = AltmanZPrimeCalculator.Calculate(new AltmanZPrimeInputs(
            workingCapital,
            totalAssets,
            retainedEarnings,
            ebit,
            equity,
            totalDebt,
            revenue));

        return new FinancialYearReport(
            requestedYear,
            true,
            revenue,
            netProfit,
            employeeCount,
            totalDebt,
            totalAssets,
            equity,
            currentAssets,
            currentLiabilities,
            workingCapital,
            retainedEarnings,
            ebit,
            altman.Score,
            altman.RiskCategory,
            altman.UnavailableReason,
            indicators);
    }

    private static decimal? FindEmployees(IReadOnlyList<FinancialIndicator> indicators)
    {
        foreach (var indicator in indicators)
        {
            var name = NormalizeLabel(indicator.Name);
            if (name.Contains("NUMARMEDIU", StringComparison.Ordinal)
                || name.Contains("NUMARMIJLOC", StringComparison.Ordinal))
            {
                return indicator.Value;
            }
        }

        return null;
    }

    private static decimal? FindCurrentLiabilities(IReadOnlyList<FinancialIndicator> indicators)
    {
        foreach (var indicator in indicators)
        {
            var name = NormalizeLabel(indicator.Name);
            if (name.Contains("DATORIICURENTE", StringComparison.Ordinal)
                || name.Contains("DATORII", StringComparison.Ordinal)
                    && (name.Contains("PANALAUNAN", StringComparison.Ordinal)
                        || name.Contains("PANALA1AN", StringComparison.Ordinal)
                        || name.Contains("SUBUNAN", StringComparison.Ordinal)))
            {
                return indicator.Value;
            }
        }

        return null;
    }

    private static decimal? FindTotalLiabilities(
        IReadOnlyList<FinancialIndicator> indicators,
        decimal? currentLiabilities)
    {
        var reportedTotal = FindValue(indicators, "DATORIITOTAL");
        if (reportedTotal.HasValue)
        {
            return reportedTotal;
        }

        var longTermLiabilities = indicators
            .Where(indicator =>
            {
                var name = NormalizeLabel(indicator.Name);
                return name.Contains("DATORII", StringComparison.Ordinal)
                    && (name.Contains("MAIMAREDEUNAN", StringComparison.Ordinal)
                        || name.Contains("MAIMAREDE1AN", StringComparison.Ordinal)
                        || name.Contains("PESTEUNAN", StringComparison.Ordinal)
                        || name.Contains("PESTE1AN", StringComparison.Ordinal));
            })
            .Select(indicator => (decimal?)indicator.Value)
            .FirstOrDefault();

        return currentLiabilities.HasValue && longTermLiabilities.HasValue
            ? currentLiabilities.Value + longTermLiabilities.Value
            : null;
    }

    private static decimal? FindValue(IReadOnlyList<FinancialIndicator> indicators, params string[] labels)
    {
        foreach (var label in labels)
        {
            var match = indicators.FirstOrDefault(indicator =>
            {
                var normalized = NormalizeLabel(indicator.Name);
                return string.Equals(normalized, label, StringComparison.Ordinal)
                    || normalized.StartsWith(label, StringComparison.Ordinal);
            });
            if (match is not null)
            {
                return match.Value;
            }
        }

        return null;
    }

    private static decimal? Difference(decimal? profit, decimal? loss)
    {
        return profit.HasValue || loss.HasValue
            ? (profit ?? 0m) - (loss ?? 0m)
            : null;
    }

    private static string NormalizeLabel(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        return new string(decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());
    }

    private static FinancialYearReport EmptyReport(int year)
    {
        var altman = AltmanZPrimeCalculator.Calculate(new AltmanZPrimeInputs(null, null, null, null, null, null, null));
        return new FinancialYearReport(
            year,
            false,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            altman.Score,
            altman.RiskCategory,
            altman.UnavailableReason,
            []);
    }

    private static long? ReadLong(JsonElement element, string propertyName)
    {
        if (!TryGetProperty(element, propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number)
                ? number
                : null;
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        return TryGetProperty(element, propertyName, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    private static bool TryReadDecimal(JsonElement element, string propertyName, out decimal value)
    {
        value = 0;
        if (!TryGetProperty(element, propertyName, out var item))
        {
            return false;
        }

        return item.ValueKind == JsonValueKind.Number && item.TryGetDecimal(out value)
            || item.ValueKind == JsonValueKind.String
                && decimal.TryParse(item.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var candidate in element.EnumerateObject())
            {
                if (string.Equals(candidate.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = candidate.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
