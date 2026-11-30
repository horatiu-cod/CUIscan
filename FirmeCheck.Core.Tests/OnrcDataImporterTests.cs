using System.Net;
using System.Text;
using FirmeCheck.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FirmeCheck.Core.Tests;

public sealed class OnrcDataImporterTests
{
    [Fact]
    public async Task ImportPackage_IndexesBOMCaretDelimitedFilesAndFindsAssociatedCompany()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            using var client = CreateClient(
                FirmsCsv,
                RepresentativesCsv,
                StatusCsv);
            var importer = new OnrcDataImporter(client, directory);

            var result = await importer.ImportPackageAsync(CreatePackage());
            var lookup = await new OnrcRegistrySearchService(directory)
                .SearchAsync("RO12345678", CancellationToken.None);

            Assert.Equal(2, result.CompaniesImported);
            Assert.Equal(2, result.RepresentativesImported);
            Assert.Equal(2, result.StatusRowsImported);
            Assert.True(lookup.IndexStatus.IsReady);
            Assert.NotNull(lookup.Company);
            Assert.Equal("ALFA^ BETA SRL", lookup.Company.Name);
            Assert.Equal("ROONRC.J12/1/2020", lookup.Company.Euid);
            Assert.Equal("01", lookup.Company.StatusCode);
            Assert.Single(lookup.Company.Representatives);
            Assert.Equal("Ștefan Popescu", lookup.Company.Representatives[0].Name);
            var associatedCompany = Assert.Single(lookup.Company.AssociatedCompanies);
            Assert.Equal("87654321", associatedCompany.Cui);
            Assert.Equal("J12/2/2020", associatedCompany.RegistrationCode);
            Assert.Equal("Stefan Popescu", associatedCompany.MatchingRepresentatives);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ImportPackage_WithMissingRequiredHeaderKeepsCurrentSnapshot()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            using (var initialClient = CreateClient(FirmsCsv, RepresentativesCsv, StatusCsv))
            {
                await new OnrcDataImporter(initialClient, directory).ImportPackageAsync(CreatePackage());
            }

            var manifestPath = Path.Combine(directory, "current.json");
            var currentManifest = await File.ReadAllTextAsync(manifestPath);
            using var failingClient = CreateClient(
                FirmsCsv,
                "COD_INMATRICULARE^PERSOANA_IMPUTERNICITA\r\nJ12/1/2020^Test Person\r\n",
                StatusCsv);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new OnrcDataImporter(failingClient, directory).ImportPackageAsync(CreatePackage()));

            Assert.Equal(currentManifest, await File.ReadAllTextAsync(manifestPath));
            Assert.Equal(2, Directory.GetFiles(directory).Length);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private const string FirmsCsv =
        "DENUMIRE^CUI^COD_INMATRICULARE^EUID^FORMA_JURIDICA^JUDET^LOCALITATE^ADRESA^WEB\r\n" +
        "\"ALFA^ BETA SRL\"^12345678^J12/1/2020^ROONRC.J12/1/2020^SRL^CLUJ^CLUJ-NAPOCA^Strada Test 1^alfa.example\r\n" +
        "BETA SRL^87654321^J12/2/2020^ROONRC.J12/2/2020^SRL^CLUJ^CLUJ-NAPOCA^Strada Test 2^beta.example\r\n";

    private const string RepresentativesCsv =
        "COD_INMATRICULARE^PERSOANA_IMPUTERNICITA^CALITATE^DATA_NASTERE\r\n" +
        "J12/1/2020^Ștefan Popescu^Administrator^01.02.1980\r\n" +
        "J12/2/2020^Stefan Popescu^Administrator^01.02.1980\r\n";

    private const string StatusCsv =
        "COD_INMATRICULARE^COD\r\n" +
        "J12/1/2020^01\r\n" +
        "J12/2/2020^07\r\n";

    private static HttpClient CreateClient(string firmsCsv, string representativesCsv, string statusCsv)
    {
        var responses = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/firms.csv"] = firmsCsv,
            ["/representatives.csv"] = representativesCsv,
            ["/status.csv"] = statusCsv
        };
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!responses.TryGetValue(path, out var contents))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(contents)).ToArray();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            };
        });
        return new HttpClient(handler);
    }

    private static OnrcDatasetPackage CreatePackage()
    {
        return new OnrcDatasetPackage(
            "firme-04-11-2026",
            "Set ONRC de test",
            "test-package",
            new DateOnly(2026, 11, 4),
            [
                new OnrcDatasetResource("OD_FIRME.CSV", new Uri("https://fixture.local/firms.csv"), null),
                new OnrcDatasetResource("OD_REPREZENTANTI_LEGALI.CSV", new Uri("https://fixture.local/representatives.csv"), null),
                new OnrcDatasetResource("OD_STARE_FIRMA.CSV", new Uri("https://fixture.local/status.csv"), null)
            ]);
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FirmeCheck.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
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
