using System.Net.Http.Headers;
using System.Text.Json;
using CsvHelper;
using FirmeCheck.Core;
using Microsoft.Data.Sqlite;

if (args.Contains("--help", StringComparer.OrdinalIgnoreCase)
    || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
{
    PrintUsage();
    return 0;
}

string? configuredDataDirectory;
try
{
    ValidateArguments(args);
    configuredDataDirectory = GetOption(args, "--data-dir");
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine(exception.Message);
    PrintUsage();
    return 2;
}

var discoverOnly = args.Contains("--discover-only", StringComparer.OrdinalIgnoreCase);
var dataDirectory = OnrcDataPaths.Resolve(configuredDataDirectory);
using var cancellationSource = new CancellationTokenSource();
using var httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FirmeCheck.Import", "1.0"));
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellationSource.Cancel();
};

Console.WriteLine("Import ONRC streaming din catalogul oficial data.gov.ro.");
Console.WriteLine($"Directorul indexului: {dataDirectory}");
Console.WriteLine("Importul poate descărca peste 1 GB. Apasă Ctrl+C pentru anulare.");

try
{
    var importer = new OnrcDataImporter(httpClient, dataDirectory);
    if (discoverOnly)
    {
        var package = await importer.DiscoverLatestPackageAsync(cancellationSource.Token);
        Console.WriteLine($"Set: {package.Title} ({package.Name})");
        foreach (var resource in package.Resources)
        {
            var size = resource.Size.HasValue ? $"{resource.Size.Value:N0} bytes" : "dimensiune necunoscută";
            Console.WriteLine($"{resource.Name}: {size}");
        }

        return 0;
    }

    var progress = new InlineProgress<OnrcImportProgress>(update =>
    {
        var size = update.TotalBytes.HasValue ? $" (dimensiunea fișierului: {update.TotalBytes.Value:N0} bytes)" : string.Empty;
        Console.WriteLine($"{update.Dataset}: {update.RowsImported:N0} rânduri procesate{size}");
    });
    var result = await importer.ImportLatestAsync(progress, cancellationSource.Token);
    Console.WriteLine($"Snapshot ONRC {result.Snapshot} publicat cu succes.");
    Console.WriteLine($"Firme: {result.CompaniesImported:N0}; reprezentanți: {result.RepresentativesImported:N0}; stări: {result.StatusRowsImported:N0}");
    Console.WriteLine($"Baza SQLite: {result.DatabasePath}");
    Console.WriteLine($"Indexul curent: {Path.Combine(dataDirectory, "current.json")}");
    return 0;
}
catch (OperationCanceledException) when (cancellationSource.IsCancellationRequested)
{
    Console.Error.WriteLine("Import anulat. Snapshotul anterior, dacă există, rămâne activ.");
    return 130;
}
catch (Exception exception) when (exception is HttpRequestException
    or IOException
    or JsonException
    or SqliteException
    or CsvFormatException
    or CsvValidationException)
{
    Console.Error.WriteLine($"Importul ONRC a eșuat: {exception.Message}");
    return 1;
}

static string? GetOption(string[] arguments, string option)
{
    var index = Array.FindIndex(arguments, argument => string.Equals(argument, option, StringComparison.OrdinalIgnoreCase));
    if (index < 0)
    {
        return null;
    }

    if (index + 1 >= arguments.Length || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
    {
        throw new ArgumentException($"Opțiunea {option} necesită o cale.");
    }

    return arguments[index + 1];
}

static void ValidateArguments(string[] arguments)
{
    var dataDirectorySeen = false;
    for (var index = 0; index < arguments.Length; index++)
    {
        if (string.Equals(arguments[index], "--discover-only", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        if (!string.Equals(arguments[index], "--data-dir", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Opțiune necunoscută: {arguments[index]}");
        }

        if (dataDirectorySeen || index + 1 >= arguments.Length
            || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("Opțiunea --data-dir necesită o singură cale.");
        }

        dataDirectorySeen = true;
        index++;
    }
}

static void PrintUsage()
{
    Console.WriteLine("Utilizare: dotnet run --project FirmeCheck.Import [--data-dir <cale>] [--discover-only]");
    Console.WriteLine("Descarcă și indexează snapshotul ONRC cel mai recent din data.gov.ro.");
    Console.WriteLine("--discover-only afișează setul și dimensiunile fără a descărca fișierele CSV.");
    Console.WriteLine("Implicit, datele sunt stocate în %LOCALAPPDATA%\\FirmeCheck\\Onrc.");
}

internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
