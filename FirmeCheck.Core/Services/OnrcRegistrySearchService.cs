using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FirmeCheck.Core;

public sealed class OnrcRegistrySearchService(string dataDirectory)
{
    private const int MaxAssociatedCompanies = 500;
    private const string ManifestFileName = "current.json";

    public async Task<OnrcIndexStatus> GetIndexStatusAsync(CancellationToken cancellationToken = default)
    {
        var (_, status) = await ReadManifestAsync(cancellationToken);
        return status;
    }

    public async Task<OnrcLookupResult> SearchAsync(string cui, CancellationToken cancellationToken)
    {
        var (manifest, status) = await ReadManifestAsync(cancellationToken);
        if (manifest is null || !status.IsReady)
        {
            return new OnrcLookupResult(status, null);
        }

        var normalizedCui = NormalizeCui(cui);
        if (normalizedCui.Length == 0)
        {
            return new OnrcLookupResult(status, null);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(dataDirectory, manifest.DatabaseFile),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = true
        }.ToString();

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        string? name;
        string registrationCode;
        string? euid;
        string? legalForm;
        string address;
        string? website;
        string? statusCode;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT c.Cui, c.Name, c.RegistrationCode, c.Euid, c.LegalForm, c.Address, c.Website, s.StatusCode
                FROM Companies c
                LEFT JOIN CompanyStatus s ON s.RegistrationCode = c.RegistrationCode
                WHERE c.Cui = $cui
                """;
            command.Parameters.AddWithValue("$cui", normalizedCui);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return new OnrcLookupResult(status, null);
            }

            name = GetNullableString(reader, 1);
            registrationCode = reader.GetString(2);
            euid = GetNullableString(reader, 3);
            legalForm = GetNullableString(reader, 4);
            address = GetNullableString(reader, 5) ?? string.Empty;
            website = GetNullableString(reader, 6);
            statusCode = GetNullableString(reader, 7);
        }

        var representatives = new List<OnrcRepresentative>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT FullName, Role
                FROM Representatives
                WHERE RegistrationCode = $registrationCode
                ORDER BY FullName COLLATE NOCASE
                """;
            command.Parameters.AddWithValue("$registrationCode", registrationCode);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                representatives.Add(new OnrcRepresentative(reader.GetString(0), reader.GetString(1)));
            }
        }

        var associatedCompanies = new List<OnrcAssociatedCompany>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT c.Cui, c.Name, c.RegistrationCode, c.Euid, c.LegalForm, c.County, c.Locality, s.StatusCode,
                       GROUP_CONCAT(DISTINCT r.FullName)
                FROM Representatives target
                JOIN Representatives r ON r.PersonKey = target.PersonKey
                JOIN Companies c ON c.RegistrationCode = r.RegistrationCode
                LEFT JOIN CompanyStatus s ON s.RegistrationCode = c.RegistrationCode
                WHERE target.RegistrationCode = $registrationCode
                  AND target.PersonKey <> ''
                  AND c.Cui <> $cui
                GROUP BY c.Cui
                ORDER BY c.Name COLLATE NOCASE
                LIMIT $limit
                """;
            command.Parameters.AddWithValue("$registrationCode", registrationCode);
            command.Parameters.AddWithValue("$cui", normalizedCui);
            command.Parameters.AddWithValue("$limit", MaxAssociatedCompanies + 1);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                associatedCompanies.Add(new OnrcAssociatedCompany(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    GetNullableString(reader, 3),
                    GetNullableString(reader, 4),
                    GetNullableString(reader, 5),
                    GetNullableString(reader, 6),
                    GetNullableString(reader, 7),
                    GetNullableString(reader, 8) ?? string.Empty));
            }
        }

        var truncated = associatedCompanies.Count > MaxAssociatedCompanies;
        if (truncated)
        {
            associatedCompanies.RemoveAt(associatedCompanies.Count - 1);
        }

        return new OnrcLookupResult(
            status,
            new OnrcCompany(
                normalizedCui,
                name ?? "Denumire indisponibilă",
                registrationCode,
                euid,
                legalForm,
                address,
                website,
                statusCode,
                representatives,
                associatedCompanies,
                truncated));
    }

    public static string NormalizeCui(string value)
    {
        var normalized = value.Trim();
        if (normalized.StartsWith("RO", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..].Trim();
        }

        return normalized.Length is > 0 and <= 10 && normalized.All(char.IsAsciiDigit)
            ? normalized
            : string.Empty;
    }

    public static string NormalizePersonName(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        return new string(decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());
    }

    public static string CreatePersonKey(string name, string birthDate)
    {
        var normalizedName = NormalizePersonName(name);
        if (normalizedName.Length == 0)
        {
            return string.Empty;
        }

        var normalizedBirthDate = NormalizeBirthDate(birthDate);
        var bytes = Encoding.UTF8.GetBytes($"{normalizedName}\u001f{normalizedBirthDate}");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private async Task<(OnrcIndexManifest? Manifest, OnrcIndexStatus Status)> ReadManifestAsync(
        CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(dataDirectory, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return (null, new OnrcIndexStatus(
                false, null, null, 0, 0,
                "Indexul ONRC nu este instalat. Rulează proiectul FirmeCheck.Import pentru importul inițial."));
        }

        var json = await File.ReadAllTextAsync(manifestPath, cancellationToken);
        OnrcIndexManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<OnrcIndexManifest>(json);
        }
        catch (JsonException)
        {
            return (null, new OnrcIndexStatus(
                false, null, null, 0, 0,
                "Manifestul indexului ONRC este invalid. Rulează din nou importul pentru a-l repara."));
        }

        if (manifest is null
            || string.IsNullOrWhiteSpace(manifest.DatabaseFile)
            || Path.GetFileName(manifest.DatabaseFile) != manifest.DatabaseFile
            || !File.Exists(Path.Combine(dataDirectory, manifest.DatabaseFile)))
        {
            return (null, new OnrcIndexStatus(
                false, manifest?.Snapshot, manifest?.ImportedAtUtc, 0, 0,
                "Baza de date ONRC indicată de manifest nu este disponibilă."));
        }

        return (manifest, new OnrcIndexStatus(
            true,
            manifest.Snapshot,
            manifest.ImportedAtUtc,
            manifest.CompaniesImported,
            manifest.RepresentativesImported,
            null));
    }

    private static string? GetNullableString(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static string NormalizeBirthDate(string value)
    {
        var trimmed = value.Trim();
        if (DateTime.TryParse(trimmed, CultureInfo.GetCultureInfo("ro-RO"), DateTimeStyles.None, out var date)
            || DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        return new string(trimmed.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    }
}
