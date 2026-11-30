using System.Text.Json;
using System.Xml;

namespace FirmeCheck.Core;

public sealed record CompanyVerificationResult(
    AnafCompany? Company,
    string? AnafError,
    IReadOnlyList<EcrisDossier> CourtCases,
    string? EcrisError,
    FinancialHistoryResult FinancialHistory,
    BpiLookupResult BpiLookup);

public sealed class CompanyVerificationOrchestrator(
    AnafLookupService anafLookupService,
    AnafFinancialHistoryService financialHistoryService,
    EcrisLookupService ecrisLookupService,
    IBpiLookupService bpiLookupService)
{
    public async Task<CompanyVerificationResult> VerifyAsync(
        string cui,
        CancellationToken cancellationToken)
    {
        var financialTask = financialHistoryService.GetHistoryAsync(cui, cancellationToken);
        var anafTask = QueryAnafAsync(cui, cancellationToken);
        var bpiTask = bpiLookupService.SearchByCuiAsync(cui, cancellationToken);
        var anafResult = await anafTask;

        Task<SourceResult<IReadOnlyList<EcrisDossier>>>? ecrisTask = anafResult.Data is null
            ? null
            : QueryEcrisAsync(anafResult.Data.Name, cancellationToken);
        var financialHistory = await financialTask;
        var ecrisResult = ecrisTask is null
            ? new SourceResult<IReadOnlyList<EcrisDossier>>(
                [],
                anafResult.Error ?? "ANAF nu a returnat denumirea firmei; căutarea ECRIS nu a fost pornită.")
            : await ecrisTask;
        var bpiResult = await bpiTask;

        return new CompanyVerificationResult(
            anafResult.Data,
            anafResult.Error,
            ecrisResult.Data ?? [],
            ecrisResult.Error,
            financialHistory,
            bpiResult);
    }

    private async Task<SourceResult<AnafCompany>> QueryAnafAsync(
        string cui,
        CancellationToken cancellationToken)
    {
        try
        {
            var company = await anafLookupService.LookupAsync(cui, cancellationToken);
            return company is null
                ? new SourceResult<AnafCompany>(null, "ANAF nu a returnat date pentru acest CUI.")
                : new SourceResult<AnafCompany>(company, null);
        }
        catch (HttpRequestException)
        {
            return new SourceResult<AnafCompany>(null, "Nu am putut contacta serviciul fiscal ANAF v9.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SourceResult<AnafCompany>(null, "Interogarea fiscală ANAF v9 a expirat.");
        }
        catch (JsonException)
        {
            return new SourceResult<AnafCompany>(null, "Răspunsul fiscal ANAF v9 nu este JSON valid.");
        }
        catch (InvalidDataException)
        {
            return new SourceResult<AnafCompany>(null, "Răspunsul fiscal ANAF v9 nu conține date valide.");
        }
    }

    private async Task<SourceResult<IReadOnlyList<EcrisDossier>>> QueryEcrisAsync(
        string companyName,
        CancellationToken cancellationToken)
    {
        try
        {
            var cases = await ecrisLookupService.SearchByPartyNameAsync(companyName, cancellationToken);
            return new SourceResult<IReadOnlyList<EcrisDossier>>(cases, null);
        }
        catch (HttpRequestException)
        {
            return new SourceResult<IReadOnlyList<EcrisDossier>>(
                null,
                "Nu am putut contacta serviciul SOAP ECRIS de pe portalquery.just.ro.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SourceResult<IReadOnlyList<EcrisDossier>>(null, "Interogarea ECRIS a expirat.");
        }
        catch (InvalidDataException)
        {
            return new SourceResult<IReadOnlyList<EcrisDossier>>(null, "Serviciul ECRIS a returnat un răspuns invalid.");
        }
        catch (XmlException)
        {
            return new SourceResult<IReadOnlyList<EcrisDossier>>(null, "Răspunsul ECRIS nu a putut fi interpretat ca XML.");
        }
    }

    private sealed record SourceResult<T>(T? Data, string? Error);
}
