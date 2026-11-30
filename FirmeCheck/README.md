# FirmeCheck

Aplicație ASP.NET Core Razor Pages pentru verificarea unui CUI prin API-ul oficial ANAF și prezentarea transparentă a surselor de date. Interfața Blazor echivalentă se află în `FirmeCheck.Blazor`; ambele aplicații folosesc clientul comun din `FirmeCheck.Core`.

## Rulare

Din directorul `FirmeCheck`:

```powershell
dotnet run
```

Aplicația folosește .NET 10 și are nevoie de acces la internet pentru interogarea ANAF. Introdu CUI-ul fără prefix sau cu prefixul `RO`; datele sunt cerute la momentul căutării, nu sunt stocate.

## Integrarea ANAF

Serviciul server-side trimite o cerere POST către `https://webservicesp.anaf.ro/api/PlatitorTvaRest/v9/tva`, cu CUI-ul și data curentă, și afișează numai datele găsite în răspunsul ANAF. Detaliile lipsă din răspuns sunt marcate ca nefurnizate; aplicația nu le deduce.

## Orchestrarea ANAF și ECRIS

La verificare, ANAF v9 și istoricul financiar sunt pornite asincron. După ce ANAF v9 confirmă denumirea firmei, aplicația pornește automat căutarea în serviciul SOAP/XML `http://portalquery.just.ro/Query.asmx`, operația `CautareDosare` (SOAP 1.1, contract WSDL oficial). ECRIS rulează în paralel cu obținerea situațiilor financiare; rezultatele sunt filtrate local astfel încât dosarul să fie afișat doar dacă numele firmei apare între părți. Interogarea transmite doar denumirea publică a firmei; endpointul SOAP public documentează transport HTTP.

## Situații financiare și scor Altman Z′

Serviciul oficial de bilanț ANAF este interogat pentru fiecare an din 2014 până în anul curent. Cererile ANAF v9 și de bilanț folosesc același limitator cu un interval minim de 1,1 secunde, iar anii bilanțurilor sunt procesați secvențial. La o eroare, anii deja obținuți rămân afișați și se prezintă mesajul sursei; un an fără indicatori apare ca lipsă de date.

Tabelul prezintă cifra de afaceri, profitul net, numărul mediu de angajați și datoriile, precum și indicatorii originali returnați de ANAF. Scorul Altman Z′ pentru companii private este afișat numai dacă datele includ toate componentele necesare. Dacă lipsesc indicatori sau numitorii nu sunt valizi, interfața explică de ce scorul nu poate fi calculat în loc să estimeze valori.

## Index local din seturile deschise ONRC

Importul ONRC se lansează explicit; aplicațiile web nu descarcă fișiere mari la pornire:

```powershell
dotnet run --project .\FirmeCheck.Import\FirmeCheck.Import.csproj
```

Importerul găsește cel mai recent set relevant în catalogul CKAN `data.gov.ro`, descarcă `OD_FIRME.CSV`, `OD_REPREZENTANTI_LEGALI.CSV` și `OD_STARE_FIRMA.CSV` în streaming și le procesează cu separatorul `^`, fără a păstra fișierele integrale în memorie. Baza SQLite este construită într-un snapshot separat, cu WAL și tranzacții în loturi; manifestul `current.json` este înlocuit atomic numai după un import reușit. `Ctrl+C` anulează operația fără să înlocuiască snapshotul activ.

Implicit, indexul este salvat în `%LOCALAPPDATA%\FirmeCheck\Onrc`. Pentru alt director:

```powershell
dotnet run --project .\FirmeCheck.Import\FirmeCheck.Import.csproj -- --data-dir D:\Date\FirmeCheck\Onrc
```

Poți verifica setul identificat fără a descărca datele cu `--discover-only`. Același director poate fi configurat pentru aplicațiile web prin variabila de mediu `FIRMECHECK_DATA_DIR` sau setarea `Onrc:DataDirectory`; dacă folosești setarea din configurația aplicației, transmite aceeași cale CLI-ului cu `--data-dir`. Indexul conține CUI, denumire, EUID, formă juridică, sediul disponibil în export, codul brut al stării și reprezentanții legali. Căutarea firmelor asociate folosește un identificator SHA-256 derivat din numele normalizat și data nașterii; data nașterii nu este stocată în clar. Dacă exportul nu conține data nașterii, asocierea se face doar după nume și poate avea coliziuni.

Seturile publice sunt snapshoturi, nu acces live la RECOM; istoricul sediilor, administratorii/împuterniciții din surse cu acces restricționat și interpretarea codurilor de stare nu sunt deduse. Codul stării este afișat brut până când există un codebook oficial. Datele se păstrează local și trebuie folosite conform licenței setului și obligațiilor aplicabile privind protecția datelor. Indexurile SQLite sunt create pentru căutări rapide; pragul sub 5 ms nu este garantat și trebuie măsurat pe hardware-ul și snapshotul utilizat.

Rezervă spațiu suplimentar pentru baza SQLite, pe lângă transferul de peste 1 GB. Fișierele snapshoturilor anterioare nu sunt șterse automat; le poți elimina manual din directorul indexului după ce confirmi că nu mai ai nevoie de ele.

BPI live nu este încă integrat: serviciile ONRC pentru „Persoane publicate în BPI” cer cont autentificat și nu este configurat un contract API. Portalul oficial poate fi deschis din aplicație. În Development este disponibil doar un mock izolat pentru CUI-ul `00000000`; fiecare rezultat este marcat drept simulare și nu reprezintă o verificare de insolvență. În medii non-Development nu se folosește mock-ul, iar căutarea este raportată explicit ca neconfigurată.
