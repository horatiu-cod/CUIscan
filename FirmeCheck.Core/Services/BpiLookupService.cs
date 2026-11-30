namespace FirmeCheck.Core;

public enum BpiLookupMode
{
    NotConfigured,
    Simulation
}

public sealed record BpiPublication(
    string BulletinNumber,
    DateOnly PublishedOn,
    string DocumentType,
    string CaseNumber,
    string Court,
    string ProcedureStatus);

public sealed record BpiLookupResult(
    BpiLookupMode Mode,
    IReadOnlyList<BpiPublication> Publications,
    string Message);

public interface IBpiLookupService
{
    Task<BpiLookupResult> SearchByCuiAsync(string cui, CancellationToken cancellationToken);
}

public sealed class BpiUnavailableLookupService : IBpiLookupService
{
    public Task<BpiLookupResult> SearchByCuiAsync(string cui, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new BpiLookupResult(
            BpiLookupMode.NotConfigured,
            [],
            "Nu s-a efectuat o căutare live. Serviciul oficial ONRC necesită autentificare; verifică firma în portalul BPI."));
    }
}

public sealed class BpiDemoLookupService : IBpiLookupService
{
    public const string DemonstrationCui = "00000000";

    public Task<BpiLookupResult> SearchByCuiAsync(string cui, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<BpiPublication> publications = cui == DemonstrationCui
            ?
            [
                new BpiPublication(
                    "DEMO-01/2026",
                    new DateOnly(2026, 1, 15),
                    "Publicație simulată",
                    "DEMO-123/1/2026",
                    "Instanță demonstrativă",
                    "Procedură de insolvență simulată")
            ]
            : [];
        var message = cui == DemonstrationCui
            ? "Date exclusiv demonstrative. Nicio cerere nu a fost trimisă către ONRC."
            : $"Mod simulare locală. Pentru un rezultat demonstrativ folosește CUI-ul rezervat {DemonstrationCui}; lipsa unui rezultat demo nu confirmă absența din BPI.";

        return Task.FromResult(new BpiLookupResult(BpiLookupMode.Simulation, publications, message));
    }
}
