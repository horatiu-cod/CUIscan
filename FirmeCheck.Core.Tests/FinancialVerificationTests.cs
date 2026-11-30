using System.Globalization;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using FirmeCheck.Core;
using Xunit;

namespace FirmeCheck.Core.Tests;

public sealed class FinancialVerificationTests
{
    [Fact]
    public async Task GetHistoryAsync_MapsIndicatorsAndCalculatesAltmanWhenInputsAreComplete()
    {
        var currentYear = DateTime.Today.Year;
        var handler = new StubHttpMessageHandler(request =>
        {
            var year = ReadQueryValue(request.RequestUri!.Query, "an");
            var body = year == currentYear
                ? CreateFinancialReport(year)
                : $$"""{"cui":12345678,"an":{{year}},"i":[]}""";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };
        });
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://fixture.local/")
        };
        var service = new AnafFinancialHistoryService(
            httpClient,
            new AnafRequestThrottle(TimeSpan.Zero));

        var result = await service.GetHistoryAsync("12345678", CancellationToken.None);

        Assert.Null(result.ErrorMessage);
        Assert.Equal(2014, result.StartYear);
        Assert.Equal(currentYear, result.EndYear);
        Assert.Equal(currentYear - 2014 + 1, result.Years.Count);
        Assert.False(result.Years[0].HasData);

        var report = result.Years[^1];
        Assert.True(report.HasData);
        Assert.Equal(500m, report.Revenue);
        Assert.Equal(-30m, report.NetProfit);
        Assert.Equal(5m, report.EmployeeCount);
        Assert.Equal(100m, report.TotalDebt);
        Assert.Equal(150m, report.WorkingCapital);
        Assert.NotNull(report.AltmanZPrime);
        Assert.Equal("Risc redus", report.AltmanRiskCategory);
    }

    [Fact]
    public void CalculateAltmanZPrime_RequiresAllInputsAndPositiveDenominators()
    {
        var incomplete = AltmanZPrimeCalculator.Calculate(
            new AltmanZPrimeInputs(1m, null, 1m, 1m, 1m, 1m, 1m));
        Assert.Null(incomplete.Score);
        Assert.Contains("active totale", incomplete.UnavailableReason);

        var invalidDenominator = AltmanZPrimeCalculator.Calculate(
            new AltmanZPrimeInputs(1m, 0m, 1m, 1m, 1m, 1m, 1m));
        Assert.Null(invalidDenominator.Score);
        Assert.Contains("trebuie să fie pozitive", invalidDenominator.UnavailableReason);
    }

    [Fact]
    public async Task AnafRequestThrottle_SpacesConcurrentRequests()
    {
        var starts = new ConcurrentQueue<long>();
        var handler = new StubHttpMessageHandler(_ =>
        {
            starts.Enqueue(Stopwatch.GetTimestamp());
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://fixture.local/")
        };
        var throttle = new AnafRequestThrottle(TimeSpan.FromMilliseconds(50));
        using var firstRequest = new HttpRequestMessage(HttpMethod.Get, "first");
        using var secondRequest = new HttpRequestMessage(HttpMethod.Get, "second");

        var responses = await Task.WhenAll(
            throttle.SendAsync(httpClient, firstRequest, CancellationToken.None),
            throttle.SendAsync(httpClient, secondRequest, CancellationToken.None));

        foreach (var response in responses)
        {
            response.Dispose();
        }

        var requestStarts = starts.ToArray();
        Assert.Equal(2, requestStarts.Length);
        Assert.True(Stopwatch.GetElapsedTime(requestStarts[0], requestStarts[1]) >= TimeSpan.FromMilliseconds(40));
    }

    [Fact]
    public async Task BpiServices_KeepSimulationExplicitAndUnavailableModeEmpty()
    {
        var demoService = new BpiDemoLookupService();
        var demo = await demoService.SearchByCuiAsync(BpiDemoLookupService.DemonstrationCui, CancellationToken.None);
        var otherCui = await demoService.SearchByCuiAsync("12345678", CancellationToken.None);
        var unavailable = await new BpiUnavailableLookupService()
            .SearchByCuiAsync("12345678", CancellationToken.None);

        Assert.Equal(BpiLookupMode.Simulation, demo.Mode);
        Assert.Single(demo.Publications);
        Assert.Contains("demonstrative", demo.Message);
        Assert.Equal(BpiLookupMode.Simulation, otherCui.Mode);
        Assert.Empty(otherCui.Publications);
        Assert.Contains("nu confirmă absența", otherCui.Message);
        Assert.Equal(BpiLookupMode.NotConfigured, unavailable.Mode);
        Assert.Empty(unavailable.Publications);
    }

    [Fact]
    public async Task AnafLookup_MatchesCuiWhenResponseOmitsInputLeadingZeros()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {
                  "found": [{
                    "date_generale": {
                      "cui": 12345,
                      "denumire": "Firma test",
                      "adresa": "Adresa test",
                      "stare_inregistrare": "INREGISTRAT"
                    },
                    "inregistrare_scop_Tva": { "scpTVA": true },
                    "inregistrare_SplitTVA": { "statusSplitTVA": false },
                    "inregistrare_eFactura": { "status": true },
                    "stare_inactiv": { "status": false }
                  }]
                }
                """)
        });
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://fixture.local/")
        };
        var service = new AnafLookupService(httpClient, new AnafRequestThrottle(TimeSpan.Zero));

        var company = await service.LookupAsync("00012345", CancellationToken.None);

        Assert.NotNull(company);
        Assert.Equal("00012345", company.Cui);
        Assert.Equal("Firma test", company.Name);
    }

    private static string CreateFinancialReport(int year)
    {
        return $$"""
            {
              "cui": 12345678,
              "an": {{year}},
              "i": [
                { "indicator": "I1", "val_indicator": 500, "val_den_indicator": "Cifra de afaceri netă" },
                { "indicator": "I2", "val_indicator": 0, "val_den_indicator": "Profit net" },
                { "indicator": "I3", "val_indicator": 5, "val_den_indicator": "Număr mediu de salariați" },
                { "indicator": "I4", "val_indicator": 50, "val_den_indicator": "Datorii: sumele care trebuie plătite într-o perioadă de până la un an" },
                { "indicator": "I5", "val_indicator": 300, "val_den_indicator": "Active totale" },
                { "indicator": "I6", "val_indicator": 150, "val_den_indicator": "Capitaluri proprii - total" },
                { "indicator": "I7", "val_indicator": 200, "val_den_indicator": "Active circulante total" },
                { "indicator": "I8", "val_indicator": 50, "val_den_indicator": "Datorii curente" },
                { "indicator": "I9", "val_indicator": 40, "val_den_indicator": "Profit reportat" },
                { "indicator": "I10", "val_indicator": 35, "val_den_indicator": "Profit din exploatare" },
                { "indicator": "I12", "val_indicator": 30, "val_den_indicator": "Pierdere netă" },
                { "indicator": "I11", "val_indicator": 50, "val_den_indicator": "Datorii: sumele care trebuie plătite într-o perioadă mai mare de un an" }
              ]
            }
            """;
    }

    private static int ReadQueryValue(string query, string name)
    {
        var value = query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Single(part => part.StartsWith($"{name}=", StringComparison.Ordinal))
            .Split('=', 2)[1];
        return int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(send(request));
        }
    }
}
