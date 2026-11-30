using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace FirmeCheck.Core;

public sealed class AnafLookupService(
    HttpClient httpClient,
    AnafRequestThrottle requestThrottle)
{
    private const string Endpoint = "api/PlatitorTvaRest/v9/tva";

    public async Task<AnafCompany?> LookupAsync(string cui, CancellationToken cancellationToken)
    {
        var numericCui = long.Parse(cui, CultureInfo.InvariantCulture);
        var payload = new[]
        {
            new
            {
                cui = numericCui,
                data = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(payload)
        };
        using var response = await requestThrottle.SendAsync(httpClient, request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;

        if (!TryGetProperty(root, "found", out var found) || found.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in found.EnumerateArray())
        {
            var general = GetPath(item, "date_generale");
            var returnedCui = ReadValue(GetProperty(general, "cui"));
            if (string.IsNullOrWhiteSpace(returnedCui))
            {
                returnedCui = ReadValue(GetProperty(item, "cui"));
            }

            if (!long.TryParse(returnedCui, NumberStyles.None, CultureInfo.InvariantCulture, out var returnedNumericCui)
                || returnedNumericCui != numericCui)
            {
                continue;
            }

            var vat = GetPath(item, "inregistrare_scop_Tva");
            var splitVat = GetPath(item, "inregistrare_SplitTVA");
            var inactive = GetPath(item, "stare_inactiv");
            var eFactura = GetPath(item, "inregistrare_eFactura");
            var periods = new List<string>();
            var vatPeriods = GetProperty(vat, "perioade_TVA");
            if (vatPeriods.ValueKind == JsonValueKind.Array)
            {
                foreach (var period in vatPeriods.EnumerateArray())
                {
                    var start = FirstValue(period, "data_inceput_ScpTVA", "data_inceput", "dataInceput");
                    var end = FirstValue(period, "data_sfarsit_ScpTVA", "data_sfarsit", "dataSfarsit");
                    if (!string.IsNullOrWhiteSpace(start))
                    {
                        periods.Add(string.IsNullOrWhiteSpace(end) ? start : $"{start} – {end}");
                    }
                }
            }

            var status = FirstValue(general, "stare_inregistrare", "status");
            if (string.IsNullOrWhiteSpace(status))
            {
                status = FirstValue(item, "stare_inregistrare", "status");
            }

            return new AnafCompany(
                cui,
                FirstValue(general, "denumire") ?? FirstValue(item, "denumire") ?? "Denumire indisponibilă",
                FirstValue(general, "adresa") ?? FirstValue(item, "adresa") ?? "Adresă indisponibilă",
                status ?? "Stare neprecizată în răspuns",
                ToYesNo(GetProperty(vat, "scpTVA")),
                ToYesNo(FirstProperty(splitVat, "statusSplitTVA", "status")),
                ToYesNo(FirstProperty(eFactura, "status", "statusRO_e_Factura")),
                IsInactive(inactive, general, item),
                periods);
        }

        return null;
    }

    private static bool IsInactive(JsonElement inactive, JsonElement general, JsonElement item)
    {
        var status = FirstProperty(inactive, "status", "statusInactivi", "inactiv");
        if (status.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return status.GetBoolean();
        }

        var statusText = ReadValue(status) ?? FirstValue(general, "stare_inregistrare") ?? FirstValue(item, "stare_inregistrare");
        return statusText?.Contains("inactiv", StringComparison.OrdinalIgnoreCase) == true
            && statusText.Contains("neinactiv", StringComparison.OrdinalIgnoreCase) == false;
    }

    private static string ToYesNo(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.True => "Da",
            JsonValueKind.False => "Nu",
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed ? "Da" : "Nu",
            _ => "Nefurnizat de endpoint"
        };
    }

    private static string? FirstValue(JsonElement element, params string[] names)
    {
        return ReadValue(FirstProperty(element, names));
    }

    private static JsonElement FirstProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            var value = GetProperty(element, name);
            if (value.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
            {
                return value;
            }
        }

        return default;
    }

    private static string? ReadValue(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.True => "Da",
            JsonValueKind.False => "Nu",
            JsonValueKind.Number => value.ToString(),
            _ => null
        };
    }

    private static JsonElement GetPath(JsonElement element, string property)
    {
        return GetProperty(element, property);
    }

    private static JsonElement GetProperty(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object && TryGetProperty(element, property, out var value)
            ? value
            : default;
    }

    private static bool TryGetProperty(JsonElement element, string property, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var candidate in element.EnumerateObject())
            {
                if (string.Equals(candidate.Name, property, StringComparison.OrdinalIgnoreCase))
                {
                    value = candidate.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}

public sealed record AnafCompany(
    string Cui,
    string Name,
    string Address,
    string ActivityStatus,
    string VatPayer,
    string SplitVat,
    string EFactura,
    bool IsInactive,
    IReadOnlyList<string> VatPeriods);
