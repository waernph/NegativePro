# NegativePro

Desktop-app för att konvertera filmnegativ som fotats av med digitalkamera (t.ex. Canon EOS R6, `.CR3`) till positiv,
och för vanlig bildkorrigering av digitala bilder.
.NET 10 + Avalonia 12, körs på Windows, macOS och Linux.

## Två delar

Flikarna överst i fönstret växlar mellan två arbetsytor (Ctrl+Alt+1 / Ctrl+Alt+2). Var och en har sin egen katalog,
filmremsa och sitt eget val av bild, och appen öppnar den du senast använde. Filmremsan och justeringspanelen ändrar
bredd när man drar i kanten (dubbelklick på kanten = standardbredd); bredderna sparas separat för varje del.

| Del | Till för | Katalog (standard) |
|---|---|---|
| **Negativ** | Filmnegativ och dia: filmbas, invertering, autonivåer, filmprofiler | `Bilder/NegativePro` |
| **Foto** | Vanliga digitala bilder (RAW, TIFF, JPEG, PNG): klassisk bildkorrigering | `Bilder/NegativePro Foto` |

Foto-delen använder samma renderare men utan invertering och utan autonivåer: RAW-filer avkodas med kamerans vitbalans,
och standardinställningarna återger en JPEG, PNG eller TIFF exakt. RAW-filer vänds upprätt och framkallas med en tonkurva
som liknar kamerans egen (*Framkallning av RAW: Standard* i Ton, uppmätt på Canon EOS R6); **Neutral** visar de råa värdena.
Foton som redigerats innan detta fanns behåller sitt utseende. Exponering är en ren förstärkning av linjärt ljus, kontrast vrids runt
18 % grått i log-rymd, och Gråpunkt sätter vitbalansen. Ton, kurvor, färg, skärpa/brus, beskärning, betyg och export
fungerar som i Negativ-delen. Varje bild börjar från sina egna standardvärden (ärver inte föregående bild som en filmrulle gör).

Foto har dessutom:

- **Svartpunkt och vitpunkt** (i Ton) – nivåer på 0–255-skalan som histogrammet visar: toner vid svartpunkten och
  mörkare blir helt svarta, vid vitpunkten och ljusare helt vita, och tonerna däremellan sträcks ut. Svartpunkt under 0
  lyfter i stället det svarta (−30 → svart blir 30) och vitpunkt över 255 dämpar det vita (280 → vitt blir 230), för en
  mattare look.
- **Färgbalans** – tre färghjul för skuggor, mellantoner och högdagrar (riktning = nyans, avstånd från mitten = styrka),
  med ett ljushetsreglage under varje hjul. Shift finjusterar, dubbelklick nollställer. Svart och vitt ligger fast.
- **Selektiv färg (HSL)** – färgområden som väljs med färgrutorna eller med **Pipett** direkt i bilden. Varje område har
  mitt, bredd och mjukhet (i grader på färgcirkeln) och justerar nyans, mättnad och ljushet. Nästan grå bildpunkter
  påverkas inte. **Visa urval** gör allt utom de valda färgerna grått, så att du ser vad området träffar.

Båda verkar på visningsvärdena efter ton och färg och före kurvorna, och följer med vid export och *Kopiera till alla*.

- **Lager** – justeringslager ovanpå bakgrunden. Varje lager har egen exponering, kontrast, högdagrar, skuggor,
  temperatur, nyans, mättnad och opacitet, och verkar bara där dess mask är målad. Måla med **Pensel** (B), sudda med
  *Sudda* eller genom att hålla Alt. Storlek (`,` / `.` eller Alt + scrollhjul), hårdhet och flöde ställs i panelen.
  *Fyll*, *Töm* och *Invertera* ändrar hela masken, Ctrl+Z ångrar senaste penseldraget och **Visa mask** (M) visar masken
  i rött. Penseldragen sparas som linjer i bildens egna koordinater, så masken stämmer i alla upplösningar och följer med
  när bilden roteras. Masken kan också byggas av gradienter: **Linjär** (dra från full effekt till ingen), **Radial** och
  **Ellips** (dra från mitten och utåt). Dra i handtagen för att flytta, ändra storlek eller vrida dem efteråt; Skift ger
  45°-steg för linjär, cirkel när en ellips dras upp och låst vinkel när dess handtag dras. *Mjuk kant* och *Styrka*
  gäller den markerade gradienten. Gradienter och penseldrag läggs i den ordning de görs, så en gradient kan suddas med penseln. Lagren läggs på efter skärpa och brus, före filmkornet. *Kopiera till alla* kopierar inte lagren,
  eftersom en målad mask hör till en viss bild.

- **Filmkorn** – lägger korn på den färdiga bilden, ovanpå lagren. *Mängd* är styrkan, *Kornstorlek* anges i pixlar i full
  upplösning och *Färg i kornet* går från svartvitt korn till eget korn i rött, grönt och blått. Kornet är starkast i
  mellantonerna. Mönstret hör till platsen i bilden, så zoom, lupp och export visar samma korn; i en förminskad
  förhandsvisning blir det svagare, precis som när en färdig bild förminskas.

## Struktur

| Projekt | Innehåll |
|---|---|
| `src/NegativePro.Core` | RAW-avkodning (Magick.NET/LibRaw), konverteringsalgoritm, export, sidecar-filer |
| `src/NegativePro.App` | Avalonia-gränssnitt (MVVM, CommunityToolkit.Mvvm) |
| `tests/NegativePro.Core.Tests` | xUnit-tester mot syntetiska negativ |
| `tools/make-sample.cs` | Skapar en syntetisk testnegativ: `dotnet run tools/make-sample.cs -- sample.tif` |

## Köra

```sh
dotnet run --project src/NegativePro.App
dotnet test
```

## Publicera

```sh
dotnet publish src/NegativePro.App -c Release -r win-x64     --self-contained
dotnet publish src/NegativePro.App -c Release -r osx-arm64   --self-contained   # osx-x64 för Intel-Mac
dotnet publish src/NegativePro.App -c Release -r linux-x64   --self-contained
```

### Färdiga paket att skicka till någon

```sh
dotnet run tools/package.cs              # alla, eller: windows / mac / linux
```

Hamnar i `artifacts/` – inget av dem kräver att .NET är installerat:

| Fil | Innehåll |
|---|---|
| `NegativePro-Windows.zip` | `NegativePro.exe` (en enda fil) |
| `NegativePro-macOS-AppleSilicon.zip` / `-Intel.zip` | `NegativePro.app` |
| `NegativePro-Linux.tar.gz` | `NegativePro` (en enda fil) + `installera.sh` som lägger in den i programmenyn |

Varje paket har en "Läs mig först.txt" som förklarar hur man kommer förbi varningen för
osignerade program. Packa med skriptet – inte med Utforskaren, som tappar körbehörigheten
för Mac/Linux.

## Algoritm

RAW-filen avkodas utan vitbalans och utan auto-ljusstyrka så att filmbasen inte klipps. Per kanal:

1. Linjärisera (LibRaw ger BT.709-kurva).
2. Transmittans relativt filmbasen, `T = värde / bas` → tar bort orangemasken.
3. Densitet `D = -log10(T)` (proportionell mot log-exponering).
4. Nivåer per kanal: percentiler inom beskärningen (kanter utesluts) → neutrala gråtoner.
5. Färgoffset (gråpunkt, temperatur, nyans) och kontrast i log-rymd, sedan tillbaka till linjärt ljus, mättnad och sRGB.
6. Högdagrar/skuggor: en global, monoton kurva på visningsvärdet (svart- och vitpunkt ligger fast).
7. Kurvor sist, på sRGB-värdena (monoton kubisk spline genom punkterna): luminanskurvan skalar
   R, G och B lika mycket så att nyansen behålls, därefter R-, G- och B-kurvorna var för sig.
8. Skärpa och brus på ljushet (Y) och färgskillnad (B−Y, R−Y): färgbrus = oskärpa på färgskillnaden,
   kornreducering = kantbevarande utjämning av Y, skärpa = oskarp mask på Y. Radier anges i full upplösning
   och skalas med bildens nedskalning, så förhandsvisning, zoom och export ser likadana ut.
9. I Foto-delen sist: justeringslager och därefter filmkorn.

## Katalog

Allt du importerar hamnar i en katalog (standard: `Bilder/NegativePro`):

- `catalog.json` – hänvisningar till filerna (sökväg, inga kopior) och inställningarna för varje bild.
- `thumbs/` – små JPEG-miniatyrer, så filremsan visas direkt även för bilder som inte öppnats.

Katalogen sparas automatiskt (strax efter varje ändring och när appen stängs) och öppnas igen vid nästa start,
med samma bild markerad. **Katalog…** byter till en annan katalogmapp eller skapar en ny (välj en tom mapp).
**Ta bort** tar bort bilden ur katalogen men raderar aldrig själva filen. En fil som har flyttats eller ligger på en
frånkopplad disk markeras med *Filen saknas*.

**Öppna mapp** importerar bilderna i mappen och bevakar den sedan: nya bilder läggs till automatiskt, även de som
tillkommit medan appen var stängd. En fil importeras först när den kopierats klart. **Uppdatera** (F5) letar direkt, t.ex. om
mappen ligger på en nätverksdisk som inte meddelar ändringar. *Bevakar … mappar* ovanför filmremsan visar mapparna och
kan sluta bevaka dem. Undermappar bevakas inte. Bilder som tagits bort ur katalogen, och bilder som exporteras till en
bevakad mapp, importeras inte av sig själva (de kan läggas till med **Öppna filer**). Bevakningen hör till katalogen.

Gamla `.negpro.json`-filer bredvid bilderna läses in vid import.
Kommandoraden: `NegativePro [--catalog <mapp>] [--photo] [filer att importera]`. `--catalog` gäller negativens
katalog; `--photo` öppnar Foto-delen och importerar filerna dit.

## Granska bilden

- **Zoom:** scrollhjul (runt muspekaren), dubbelklick växlar mellan anpassad och 100 %, Ctrl+0 / Ctrl+1 / Ctrl+plus/minus.
  Panorera genom att dra (eller med mittenknappen). Inzoomat renderas det synliga området från filen i full upplösning.
- **Lupp:** L eller knappen *Lupp*. Visar 100/200/400 % runt muspekaren, bra för att kolla skärpa och korn.

## Format

In: RAW via LibRaw (CR3, CR2, DNG, NEF, ARW, RAF, ORF, RW2, PEF) samt TIFF (8/16-bit, RGB eller gråskala), JPEG och PNG från skanner.
Ut: TIFF 16-bit, JPEG, PNG 16-bit.

Inställningar sparas bredvid originalet som `<fil>.negpro.json`.

## Arbetsflöde för en rulle

1. Öppna mappen med CR3-filer.
2. Rotera/spegla vid behov, **Beskär** bort filmkanten.
3. Valfritt: **Filmbas** (dra över oexponerad film) och **Gråpunkt**.
4. Bocka i **Lås nivåer** och klicka **Kopiera till alla** för jämn färg över rullen.
5. **Exportera alla** (TIFF 16-bit, JPEG eller PNG 16-bit).
