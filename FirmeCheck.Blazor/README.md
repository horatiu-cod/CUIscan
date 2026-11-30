# FirmeCheck Blazor

Interfață Blazor Web App cu interactivitate server-side, care partajează serviciile ANAF v9, istoricul financiar și ECRIS SOAP/XML cu proiectul Razor Pages `FirmeCheck`.

## Rulare

```powershell
dotnet run --project C:\VsWorkspace\CUIscan\FirmeCheck.Blazor\FirmeCheck.Blazor.csproj
```

Introdu CUI-ul companiei pentru a porni orchestrat interogările ANAF v9, istoricul financiar anual din 2014 până în prezent și căutarea ECRIS după confirmarea denumirii. Cererile către ANAF împart un limitator de maximum un request pe secundă; situațiile financiare afișează indicatorii sursă și scorul Altman Z′ numai când există date suficiente.

## Indexul ONRC

Importă separat seturile publice ONRC din directorul rădăcină al workspace-ului:

```powershell
dotnet run --project .\FirmeCheck.Import\FirmeCheck.Import.csproj
```

Procesarea descarcă în streaming CSV-urile oficiale mari și publică un snapshot SQLite local numai după finalizarea importului. Implicit, datele sunt în `%LOCALAPPDATA%\FirmeCheck\Onrc`; `FIRMECHECK_DATA_DIR` sau `Onrc:DataDirectory` poate configura aceeași cale pentru aplicația Blazor și importer. Importul nu rulează automat la pornirea site-ului.

Rezultatele ONRC reflectă ultima publicație importată, nu acces live la RECOM. Codurile brute de stare nu sunt interpretate ca activ/inactiv. BPI live nu este conectat fără un contract API oficial autentificat. În Development există numai un mock izolat pentru CUI `00000000`, etichetat vizibil ca simulare; în producție mock-ul este dezactivat și aplicația trimite utilizatorul la portalul oficial ONRC.
