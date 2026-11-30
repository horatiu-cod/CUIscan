namespace FirmeCheck.Core;

public sealed record OnrcIndexStatus(
    bool IsReady,
    string? Snapshot,
    DateTime? ImportedAtUtc,
    long CompanyCount,
    long RepresentativeCount,
    string? Message);

public sealed record OnrcRepresentative(string Name, string Role);

public sealed record OnrcAssociatedCompany(
    string Cui,
    string Name,
    string RegistrationCode,
    string? Euid,
    string? LegalForm,
    string? County,
    string? Locality,
    string? StatusCode,
    string MatchingRepresentatives);

public sealed record OnrcCompany(
    string Cui,
    string Name,
    string RegistrationCode,
    string? Euid,
    string? LegalForm,
    string Address,
    string? Website,
    string? StatusCode,
    IReadOnlyList<OnrcRepresentative> Representatives,
    IReadOnlyList<OnrcAssociatedCompany> AssociatedCompanies,
    bool AssociatedCompaniesTruncated);

public sealed record OnrcLookupResult(
    OnrcIndexStatus IndexStatus,
    OnrcCompany? Company);

public sealed record OnrcImportProgress(string Dataset, long RowsImported, long? TotalBytes);

public sealed record OnrcImportResult(
    string Snapshot,
    string DatabasePath,
    long CompaniesImported,
    long RepresentativesImported,
    long StatusRowsImported,
    DateTime ImportedAtUtc);

internal sealed record OnrcIndexManifest(
    string Snapshot,
    string PackageTitle,
    string DatabaseFile,
    DateTime ImportedAtUtc,
    long CompaniesImported,
    long RepresentativesImported,
    long StatusRowsImported);

public sealed record OnrcDatasetResource(string Name, Uri Url, long? Size);

public sealed record OnrcDatasetPackage(
    string Name,
    string Title,
    string Id,
    DateOnly? SnapshotDate,
    IReadOnlyList<OnrcDatasetResource> Resources);
