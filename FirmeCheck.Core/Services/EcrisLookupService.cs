using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FirmeCheck.Core;

public sealed class EcrisLookupService(HttpClient httpClient)
{
    private static readonly XNamespace SoapNamespace = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace ServiceNamespace = "portalquery.just.ro";
    private const int MaxResponseCharacters = 16_000_000;

    public async Task<IReadOnlyList<EcrisDossier>> SearchByPartyNameAsync(
        string partyName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partyName);
        if (partyName.Length > 200)
        {
            throw new ArgumentException("Numele părții nu poate depăși 200 de caractere.", nameof(partyName));
        }

        var envelope = new XDocument(
            new XElement(SoapNamespace + "Envelope",
                new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
                new XAttribute(XNamespace.Xmlns + "xsd", "http://www.w3.org/2001/XMLSchema"),
                new XElement(SoapNamespace + "Body",
                    new XElement(ServiceNamespace + "CautareDosare",
                        NilElement("numarDosar"),
                        NilElement("obiectDosar"),
                        new XElement(ServiceNamespace + "numeParte", partyName),
                        NilElement("institutie"),
                        NilElement("dataStart"),
                        NilElement("dataStop")))));

        using var request = new HttpRequestMessage(HttpMethod.Post, "Query.asmx");
        request.Headers.TryAddWithoutValidation("SOAPAction", "\"portalquery.just.ro/CautareDosare\"");
        request.Content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml");

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxResponseCharacters)
        {
            throw new InvalidDataException("Răspunsul ECRIS depășește limita acceptată.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxResponseCharacters
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);

        var fault = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "Fault");
        if (fault is not null)
        {
            var message = fault.Elements().FirstOrDefault(element => element.Name.LocalName is "faultstring" or "Text")?.Value;
            throw new HttpRequestException(string.IsNullOrWhiteSpace(message) ? "Serviciul ECRIS a returnat o eroare SOAP." : message);
        }

        var result = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "CautareDosareResult")
            ?? throw new InvalidDataException("Răspunsul ECRIS nu conține rezultatul căutării.");
        var normalizedSearchName = NormalizePartyName(partyName);
        var cases = new List<EcrisDossier>();

        foreach (var dossierElement in result.Elements().Where(element => element.Name.LocalName == "Dosar"))
        {
            var parties = dossierElement.Elements().FirstOrDefault(element => element.Name.LocalName == "parti")
                ?.Elements()
                .Where(element => element.Name.LocalName == "DosarParte")
                .Select(element => new EcrisParty(
                    ChildValue(element, "nume") ?? string.Empty,
                    ChildValue(element, "calitateParte") ?? string.Empty))
                .Where(party => !string.IsNullOrWhiteSpace(party.Name))
                .ToArray() ?? [];

            var matchingParties = parties
                .Where(party => MatchesPartyName(normalizedSearchName, NormalizePartyName(party.Name)))
                .ToArray();
            if (matchingParties.Length == 0)
            {
                continue;
            }

            cases.Add(new EcrisDossier(
                ChildValue(dossierElement, "numar") ?? "Număr dosar indisponibil",
                ChildValue(dossierElement, "numarVechi"),
                ParseDate(ChildValue(dossierElement, "data")),
                ChildValue(dossierElement, "institutie") ?? "Instanță neprecizată",
                ChildValue(dossierElement, "departament"),
                ChildValue(dossierElement, "categorieCazNume") ?? ChildValue(dossierElement, "categorieCaz"),
                ChildValue(dossierElement, "stadiuProcesualNume") ?? ChildValue(dossierElement, "stadiuProcesual"),
                ChildValue(dossierElement, "obiect"),
                parties,
                matchingParties));
        }

        return cases;
    }

    private static XElement NilElement(string name)
    {
        return new XElement(ServiceNamespace + name,
            new XAttribute(XNamespace.Get("http://www.w3.org/2001/XMLSchema-instance") + "nil", "true"));
    }

    private static string? ChildValue(XElement element, string name)
    {
        return element.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value;
    }

    private static DateTime? ParseDate(string? value)
    {
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
    }

    private static bool MatchesPartyName(string searchName, string partyName)
    {
        return searchName.Length > 0
            && string.Equals(searchName, partyName, StringComparison.Ordinal);
    }

    private static string NormalizePartyName(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var withoutDiacritics = new string(decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .Select(char.ToUpperInvariant)
            .ToArray());
        var withoutCompanyPrefix = Regex.Replace(
            withoutDiacritics,
            @"^\s*S[.\s]*C[.\s]*(?=[^\p{L}\p{N}]|$)",
            string.Empty);

        return new string(withoutCompanyPrefix.Where(char.IsLetterOrDigit).ToArray());
    }
}

public sealed record EcrisParty(string Name, string Role);

public sealed record EcrisDossier(
    string Number,
    string? OldNumber,
    DateTime? FiledDate,
    string Institution,
    string? Department,
    string? Category,
    string? Stage,
    string? Subject,
    IReadOnlyList<EcrisParty> Parties,
    IReadOnlyList<EcrisParty> MatchingParties);
