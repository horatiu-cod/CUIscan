using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CsvHelper;
using Microsoft.Data.Sqlite;

namespace FirmeCheck.Core;

public sealed class OnrcDataImporter(HttpClient httpClient, string dataDirectory)
{
    private const int TransactionBatchSize = 10_000;
    private const int ProgressInterval = 20_000;
    private const string CatalogUrl = "https://data.gov.ro/api/3/action/package_search";

    public async Task<OnrcImportResult> ImportLatestAsync(
        IProgress<OnrcImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var package = await DiscoverLatestPackageAsync(cancellationToken);
        return await ImportPackageAsync(package, progress, cancellationToken);
    }

    public async Task<OnrcImportResult> ImportPackageAsync(
        OnrcDatasetPackage package,
        IProgress<OnrcImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        EnsureRequiredResources(package);
        Directory.CreateDirectory(dataDirectory);
        var stagingPath = Path.Combine(dataDirectory, $"onrc-import-{Guid.NewGuid():N}.sqlite");
        var publishedFileName = $"onrc-{SanitizePackageName(package.Name)}-{Guid.NewGuid():N}.sqlite";
        var publishedPath = Path.Combine(dataDirectory, publishedFileName);
        var importedAtUtc = DateTime.UtcNow;
        var manifestPublished = false;
        long companyCount = 0;
        long representativeCount = 0;
        long statusCount = 0;

        try
        {
            await CreateAndImportDatabaseAsync(
                stagingPath,
                package,
                value => companyCount = value,
                value => representativeCount = value,
                value => statusCount = value,
                progress,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagingPath, publishedPath);

            var manifest = new OnrcIndexManifest(
                package.SnapshotDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? package.Title,
                package.Title,
                publishedFileName,
                importedAtUtc,
                companyCount,
                representativeCount,
                statusCount);
            await PublishManifestAsync(manifest, cancellationToken);
            manifestPublished = true;

            return new OnrcImportResult(
                manifest.Snapshot,
                publishedPath,
                companyCount,
                representativeCount,
                statusCount,
                importedAtUtc);
        }
        finally
        {
            DeleteIfExists(stagingPath);
            DeleteIfExists(stagingPath + "-wal");
            DeleteIfExists(stagingPath + "-shm");
            if (!manifestPublished)
            {
                DeleteIfExists(publishedPath);
                DeleteIfExists(publishedPath + "-wal");
                DeleteIfExists(publishedPath + "-shm");
            }
        }
    }

    public async Task<OnrcDatasetPackage> DiscoverLatestPackageAsync(CancellationToken cancellationToken = default)
    {
        var query = Uri.EscapeDataString("Firme înregistrate la Registrul Comerțului până la");
        var url = $"{CatalogUrl}?q={query}&fq=organization:onrc&rows=100&sort=metadata_modified%20desc";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var root = document.RootElement;
        if (!root.TryGetProperty("success", out var success) || !success.GetBoolean()
            || !root.TryGetProperty("result", out var result)
            || !result.TryGetProperty("results", out var results)
            || results.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Catalogul data.gov.ro nu a returnat o listă validă de seturi ONRC.");
        }

        foreach (var item in results.EnumerateArray())
        {
            if (!item.TryGetProperty("resources", out var resources)
                || resources.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var datasetResources = new List<OnrcDatasetResource>();
            foreach (var resource in resources.EnumerateArray())
            {
                var name = GetJsonString(resource, "name");
                var urlValue = GetJsonString(resource, "url");
                if (name is null
                    || urlValue is null
                    || !Uri.TryCreate(urlValue, UriKind.Absolute, out var resourceUrl)
                    || resourceUrl.Scheme != Uri.UriSchemeHttps)
                {
                    continue;
                }

                var size = resource.TryGetProperty("size", out var sizeElement)
                    && sizeElement.TryGetInt64(out var parsedSize)
                    ? parsedSize
                    : (long?)null;
                datasetResources.Add(new OnrcDatasetResource(name, resourceUrl, size));
            }

            var requiredNames = new[] { "OD_FIRME.CSV", "OD_REPREZENTANTI_LEGALI.CSV", "OD_STARE_FIRMA.CSV" };
            if (requiredNames.Any(required => !datasetResources.Any(resource =>
                    string.Equals(resource.Name, required, StringComparison.OrdinalIgnoreCase))))
            {
                continue;
            }

            var nameValue = GetJsonString(item, "name");
            var title = GetJsonString(item, "title");
            var id = GetJsonString(item, "id");
            if (nameValue is null || title is null || id is null)
            {
                continue;
            }

            return new OnrcDatasetPackage(
                nameValue,
                title,
                id,
                ParseSnapshotDate(nameValue),
                requiredNames.Select(required => datasetResources.First(resource =>
                    string.Equals(resource.Name, required, StringComparison.OrdinalIgnoreCase))).ToArray());
        }

        throw new InvalidDataException("Nu a fost găsit un set ONRC care să conțină toate cele trei fișiere CSV necesare.");
    }

    private async Task CreateAndImportDatabaseAsync(
        string databasePath,
        OnrcDatasetPackage package,
        Action<long> companiesImported,
        Action<long> representativesImported,
        Action<long> statusRowsImported,
        IProgress<OnrcImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await ExecuteNonQueryAsync(connection, """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            PRAGMA temp_store=FILE;
            PRAGMA cache_size=-32768;
            PRAGMA busy_timeout=10000;
            CREATE TABLE Companies (
                Cui TEXT NOT NULL PRIMARY KEY,
                Name TEXT NOT NULL,
                RegistrationCode TEXT NOT NULL,
                Euid TEXT,
                LegalForm TEXT,
                Address TEXT NOT NULL,
                County TEXT,
                Locality TEXT,
                Website TEXT
            );
            CREATE TABLE CompanyStatus (
                RegistrationCode TEXT NOT NULL PRIMARY KEY,
                StatusCode TEXT NOT NULL
            );
            CREATE TABLE Representatives (
                Id INTEGER PRIMARY KEY,
                RegistrationCode TEXT NOT NULL,
                FullName TEXT NOT NULL,
                Role TEXT NOT NULL,
                PersonKey TEXT NOT NULL
            );
            """, cancellationToken);

        var companies = await ImportCsvAsync(
            connection,
            package.Resources.Single(resource => resource.Name.Equals("OD_FIRME.CSV", StringComparison.OrdinalIgnoreCase)),
            ["DENUMIRE", "CUI", "COD_INMATRICULARE"],
            """
            INSERT INTO Companies (Cui, Name, RegistrationCode, Euid, LegalForm, Address, County, Locality, Website)
            VALUES ($cui, $name, $registrationCode, $euid, $legalForm, $address, $county, $locality, $website)
            ON CONFLICT(Cui) DO UPDATE SET
                Name=excluded.Name, RegistrationCode=excluded.RegistrationCode, Euid=excluded.Euid,
                LegalForm=excluded.LegalForm, Address=excluded.Address, County=excluded.County,
                Locality=excluded.Locality, Website=excluded.Website
            """,
            (reader, headers, command) =>
            {
                var cui = OnrcRegistrySearchService.NormalizeCui(headers.Get(reader, "CUI"));
                var name = headers.Get(reader, "DENUMIRE");
                var registrationCode = headers.Get(reader, "COD_INMATRICULARE");
                if (cui.Length == 0 || name.Length == 0 || registrationCode.Length == 0)
                {
                    return false;
                }

                var county = headers.GetFirst(reader, "JUDET", "DENUMIRE_JUDET");
                var locality = headers.GetFirst(reader, "LOCALITATE", "DENUMIRE_LOCALITATE");
                var address = JoinNonEmpty(
                    headers.GetFirst(reader, "ADRESA", "SEDIU"),
                    headers.GetFirst(reader, "STRADA", "STR"),
                    headers.GetFirst(reader, "NUMAR", "NR"),
                    headers.GetFirst(reader, "BLOC"),
                    headers.GetFirst(reader, "SCARA"),
                    headers.GetFirst(reader, "ETAJ"),
                    headers.GetFirst(reader, "APARTAMENT"),
                    headers.GetFirst(reader, "COD_POSTAL"),
                    headers.GetFirst(reader, "SECTOR"));

                command.Parameters["$cui"].Value = cui;
                command.Parameters["$name"].Value = name;
                command.Parameters["$registrationCode"].Value = registrationCode;
                command.Parameters["$euid"].Value = NullIfEmpty(headers.Get(reader, "EUID"));
                command.Parameters["$legalForm"].Value = NullIfEmpty(headers.Get(reader, "FORMA_JURIDICA"));
                command.Parameters["$address"].Value = address;
                command.Parameters["$county"].Value = NullIfEmpty(county);
                command.Parameters["$locality"].Value = NullIfEmpty(locality);
                command.Parameters["$website"].Value = NullIfEmpty(headers.GetFirst(reader, "WEB", "WEBSITE"));
                return true;
            },
            progress,
            cancellationToken);
        companiesImported(companies);

        var representatives = await ImportCsvAsync(
            connection,
            package.Resources.Single(resource => resource.Name.Equals("OD_REPREZENTANTI_LEGALI.CSV", StringComparison.OrdinalIgnoreCase)),
            ["COD_INMATRICULARE", "PERSOANA_IMPUTERNICITA", "CALITATE"],
            """
            INSERT INTO Representatives (RegistrationCode, FullName, Role, PersonKey)
            VALUES ($registrationCode, $fullName, $role, $personKey)
            """,
            (reader, headers, command) =>
            {
                var registrationCode = headers.Get(reader, "COD_INMATRICULARE");
                var name = headers.Get(reader, "PERSOANA_IMPUTERNICITA");
                var role = headers.Get(reader, "CALITATE");
                if (registrationCode.Length == 0 || name.Length == 0)
                {
                    return false;
                }

                command.Parameters["$registrationCode"].Value = registrationCode;
                command.Parameters["$fullName"].Value = name;
                command.Parameters["$role"].Value = role;
                command.Parameters["$personKey"].Value =
                    OnrcRegistrySearchService.CreatePersonKey(name, headers.Get(reader, "DATA_NASTERE"));
                return true;
            },
            progress,
            cancellationToken);
        representativesImported(representatives);

        var statuses = await ImportCsvAsync(
            connection,
            package.Resources.Single(resource => resource.Name.Equals("OD_STARE_FIRMA.CSV", StringComparison.OrdinalIgnoreCase)),
            ["COD_INMATRICULARE", "COD"],
            """
            INSERT INTO CompanyStatus (RegistrationCode, StatusCode)
            VALUES ($registrationCode, $statusCode)
            ON CONFLICT(RegistrationCode) DO UPDATE SET StatusCode=excluded.StatusCode
            """,
            (reader, headers, command) =>
            {
                var registrationCode = headers.Get(reader, "COD_INMATRICULARE");
                var statusCode = headers.Get(reader, "COD");
                if (registrationCode.Length == 0 || statusCode.Length == 0)
                {
                    return false;
                }

                command.Parameters["$registrationCode"].Value = registrationCode;
                command.Parameters["$statusCode"].Value = statusCode;
                return true;
            },
            progress,
            cancellationToken);
        statusRowsImported(statuses);

        await ExecuteNonQueryAsync(connection, """
            CREATE INDEX IX_Companies_RegistrationCode ON Companies (RegistrationCode);
            CREATE INDEX IX_Representatives_RegistrationCode ON Representatives (RegistrationCode);
            CREATE INDEX IX_Representatives_PersonKey ON Representatives (PersonKey);
            PRAGMA optimize;
            PRAGMA wal_checkpoint(TRUNCATE);
            """, cancellationToken);

        if (companies == 0 || representatives == 0 || statuses == 0)
        {
            throw new InvalidDataException(
                $"Importul ONRC a produs un set incomplet: {companies} firme, {representatives} reprezentanți, {statuses} stări.");
        }
    }

    private async Task<long> ImportCsvAsync(
        SqliteConnection connection,
        OnrcDatasetResource resource,
        IReadOnlyCollection<string> requiredHeaders,
        string insertSql,
        Func<CsvReader, CsvHeaderMap, SqliteCommand, bool> bindRow,
        IProgress<OnrcImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(
            resource.Url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var options = CsvReaderOptions.Default with
        {
            Separator = '^',
            FormatProvider = CultureInfo.InvariantCulture
        };
        using var csv = CsvReader.Create(stream, options, leaveOpen: true);
        await csv.ReadHeaderAsync(cancellationToken);
        var headers = new CsvHeaderMap(csv.Headers.ToArray());
        headers.Require(requiredHeaders, resource.Name);

        await using var command = connection.CreateCommand();
        command.CommandText = insertSql;
        foreach (var parameter in ExtractParameters(insertSql))
        {
            command.Parameters.AddWithValue(parameter, DBNull.Value);
        }

        var totalBytes = response.Content.Headers.ContentLength ?? resource.Size;
        long imported = 0;
        var processed = 0;
        var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        try
        {
            while (await csv.ReadAsync(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                processed++;
                if (!bindRow(csv, headers, command))
                {
                    continue;
                }

                await command.ExecuteNonQueryAsync(cancellationToken);
                imported++;
                if (imported % ProgressInterval == 0)
                {
                    progress?.Report(new OnrcImportProgress(resource.Name, imported, totalBytes));
                }

                if (processed % TransactionBatchSize == 0)
                {
                    await transaction.CommitAsync(cancellationToken);
                    await transaction.DisposeAsync();
                    transaction = connection.BeginTransaction();
                    command.Transaction = transaction;
                }
            }

            await transaction.CommitAsync(cancellationToken);
            return imported;
        }
        finally
        {
            await transaction.DisposeAsync();
        }
    }

    private async Task PublishManifestAsync(OnrcIndexManifest manifest, CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(dataDirectory, "current.json");
        var temporaryPath = manifestPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken);
            File.Move(temporaryPath, manifestPath, overwrite: true);
        }
        finally
        {
            DeleteIfExists(temporaryPath);
        }
    }

    private static async Task ExecuteNonQueryAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static IEnumerable<string> ExtractParameters(string sql)
    {
        return sql.Split([' ', '\r', '\n', '(', ')', ',', '='], StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.StartsWith('$'))
            .Distinct(StringComparer.Ordinal);
    }

    private static string? GetJsonString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private static DateOnly? ParseSnapshotDate(string packageName)
    {
        var parts = packageName.Split('-');
        return parts.Length >= 4
            && DateOnly.TryParseExact(
                $"{parts[^1]}-{parts[^2]}-{parts[^3]}",
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date)
            ? date
            : null;
    }

    private static string SanitizePackageName(string packageName)
    {
        var sanitized = new string(packageName
            .Where(character => char.IsAsciiLetterOrDigit(character) || character == '-')
            .ToArray());
        return sanitized.Length == 0 ? "snapshot" : sanitized;
    }

    private static void EnsureRequiredResources(OnrcDatasetPackage package)
    {
        var requiredNames = new[] { "OD_FIRME.CSV", "OD_REPREZENTANTI_LEGALI.CSV", "OD_STARE_FIRMA.CSV" };
        var missing = requiredNames.Where(required => package.Resources.All(resource =>
            !string.Equals(resource.Name, required, StringComparison.OrdinalIgnoreCase)
            || resource.Url.Scheme != Uri.UriSchemeHttps)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidDataException(
                $"Setul ONRC nu conține resursele necesare: {string.Join(", ", missing)}.");
        }
    }

    private static string JoinNonEmpty(params string[] values)
    {
        return string.Join(", ", values.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static object NullIfEmpty(string value)
    {
        return value.Length == 0 ? DBNull.Value : value;
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private sealed class CsvHeaderMap
    {
        private readonly Dictionary<string, int> _positions;

        public CsvHeaderMap(string[]? headerRecord)
        {
            _positions = (headerRecord ?? [])
                .Select((name, index) => (Name: name.Trim().TrimStart('\uFEFF'), Index: index))
                .ToDictionary(item => item.Name, item => item.Index, StringComparer.OrdinalIgnoreCase);
        }

        public void Require(IEnumerable<string> requiredHeaders, string fileName)
        {
            var missing = requiredHeaders.Where(header => !_positions.ContainsKey(header)).ToArray();
            if (missing.Length > 0)
            {
                throw new InvalidDataException(
                    $"Fișierul ONRC {fileName} nu conține coloanele obligatorii: {string.Join(", ", missing)}.");
            }
        }

        public string Get(CsvReader reader, string header)
        {
            return _positions.TryGetValue(header, out var index)
                ? reader.GetString(index).Trim()
                : string.Empty;
        }

        public string GetFirst(CsvReader reader, params string[] headers)
        {
            foreach (var header in headers)
            {
                var value = Get(reader, header);
                if (value.Length > 0)
                {
                    return value;
                }
            }

            return string.Empty;
        }
    }
}
