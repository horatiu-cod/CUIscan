using System.Text.RegularExpressions;
using FirmeCheck.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;

namespace FirmeCheck.Pages;

public class IndexModel(
    CompanyVerificationOrchestrator verificationOrchestrator,
    OnrcRegistrySearchService onrcRegistrySearchService) : PageModel
{
    [BindProperty]
    public string Cui { get; set; } = string.Empty;

    public AnafCompany? Company { get; private set; }

    public string? ErrorMessage { get; private set; }

    public IReadOnlyList<EcrisDossier> CourtCases { get; private set; } = [];

    public bool CourtSearchPerformed { get; private set; }

    public string? CourtErrorMessage { get; private set; }

    public FinancialHistoryResult? FinancialHistory { get; private set; }

    public BpiLookupResult? BpiLookup { get; private set; }

    public OnrcIndexStatus? OnrcIndexStatus { get; private set; }

    public OnrcLookupResult? OnrcLookup { get; private set; }

    public string? OnrcErrorMessage { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadOnrcIndexStatusAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostSearchAsync(CancellationToken cancellationToken)
    {
        CourtCases = [];
        CourtSearchPerformed = false;
        CourtErrorMessage = null;
        FinancialHistory = null;
        BpiLookup = null;
        OnrcLookup = null;
        OnrcErrorMessage = null;
        var normalizedCui = Regex.Replace(Cui.Trim(), @"^(RO\s*)", string.Empty, RegexOptions.IgnoreCase)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        if (!Regex.IsMatch(normalizedCui, @"^\d{1,10}$"))
        {
            ErrorMessage = "Introdu un CUI valid, format din cel mult 10 cifre.";
            return Page();
        }

        Cui = normalizedCui;
        var verification = await verificationOrchestrator.VerifyAsync(normalizedCui, cancellationToken);
        Company = verification.Company;
        ErrorMessage = verification.AnafError;
        FinancialHistory = verification.FinancialHistory;
        BpiLookup = verification.BpiLookup;
        CourtCases = verification.CourtCases;
        CourtErrorMessage = verification.EcrisError;
        CourtSearchPerformed = Company is not null;

        if (Company is not null)
        {
            await LoadOnrcCompanyAsync(normalizedCui, cancellationToken);
        }
        else
        {
            await LoadOnrcIndexStatusAsync(cancellationToken);
        }

        return Page();
    }

    private async Task LoadOnrcCompanyAsync(string cui, CancellationToken cancellationToken)
    {
        try
        {
            OnrcIndexStatus = await onrcRegistrySearchService.GetIndexStatusAsync(cancellationToken);
            var lookup = await onrcRegistrySearchService.SearchAsync(cui, cancellationToken);
            OnrcLookup = lookup;
            OnrcIndexStatus = lookup.IndexStatus;
        }
        catch (SqliteException)
        {
            OnrcErrorMessage = "Indexul ONRC local nu a putut fi citit. Reexecută importul sau verifică fișierul SQLite.";
        }
        catch (IOException)
        {
            OnrcErrorMessage = "Fișierele indexului ONRC local nu au putut fi citite.";
        }
    }

    private async Task LoadOnrcIndexStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            OnrcIndexStatus = await onrcRegistrySearchService.GetIndexStatusAsync(cancellationToken);
        }
        catch (IOException)
        {
            OnrcErrorMessage = "Starea indexului ONRC local nu a putut fi citită.";
        }
    }
}
