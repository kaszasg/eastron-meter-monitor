# SDM630 Power Meter Monitor - .NET 8

EASTRON SDM630 háromfázisú energiamérő monitorozó alkalmazás .NET 8 platformra.
A mérő regisztereit **MODBUS TCP** protokollon keresztül olvassa ki (egy MODBUS
TCP↔RTU átalakítón át), az értékeket egy helyi **SQLite** adatbázisba menti, és
az **OpenHAB REST API**-n keresztül is továbbítja. Az olvasás 10 másodpercenként
ismétlődik.

A korábbi (Node-RED alapú) megoldást váltja ki; a regiszter-leképezés a
`reference/flows.json` flow-ból származik és a `reference/SDM630_MODBUS_Protocol.pdf`
dokumentummal egyezik. A felépítés a `../mpp-solar-monitor` minta alkalmazást követi.

## Architektúra

| Fájl | Szerep |
|---|---|
| `Program.cs` | Host konfiguráció, DI, HTTP resilience, logolás beállítása |
| `PowerOptions.cs` | Konfigurációs osztály (`appsettings.json` → `Power` szekció) |
| `ModbusTcpClient.cs` | Minimális MODBUS TCP kliens (csak 0x04 – Read Input Registers) |
| `MeterRegister.cs` | Egy mérési érték leírása (regisztercím, OpenHAB item, SQLite oszlop, formátum) |
| `MeterDatabase.cs` | SQLite perzisztencia (tábla létrehozás + sor beszúrás ciklusonként) |
| `OpenHabClient.cs` | OpenHAB REST API kliens |
| `PowerWorker.cs` | `BackgroundService` – fő lekérdezési ciklus + regisztertérkép |
| `appsettings.json` | Futásidejű konfiguráció |
| `power.service` | systemd service unit fájl |
| `openhab/power.items` | OpenHAB item definíciók |
| `openhab/power.sitemap` | OpenHAB sitemap (érték + grafikonok) |

## MODBUS kommunikáció (`ModbusTcpClient`)

- TCP kapcsolat a MODBUS TCP↔RTU átalakítóhoz (alapértelmezett: `192.168.17.23:4196`,
  unit id `1`). Az átalakító szabványos MODBUS TCP (MBAP) kéréseket fogad, és azokat
  továbbítja a soros (RTU) oldalra – ezért az alkalmazás MODBUS TCP keretezést használ
  (ugyanúgy, ahogy a működő Node-RED flow `DEFAULT` típusú TCP kliense).
- Csak a **0x04 – Read Input Registers** funkciókódot implementálja, ennyi kell a mérőhöz.
- A kapcsolat **perzisztens**: olvasások között nyitva marad, hiba/időtúllépés esetén
  automatikusan bontja és újranyitja (`Reset` + `EnsureConnected`).
- A hozzáférés sorosított (`SemaphoreSlim`), és a tranzakciók között minimális
  szünet (`CommandDelayMs`, alapértelmezetten 100 ms) van, hogy a gateway RTU oldala
  bírja a tempót.
- Robusztusság: tranzakció-azonosító egyeztetés, MODBUS exception (0x80 bit) kezelés,
  visszhangzott funkciókód ellenőrzése, bájtszám-ellenőrzés, pontos hosszúságú
  (`ReadExact`) olvasás, és tranzakciónkénti olvasási időtúllépés (`ReadTimeoutSeconds`).

### Float dekódolás (bájtsorrend)

Minden mért érték **32 bites IEEE-754 float**, két egymást követő input regiszterben,
**big-endian** (magas szó elöl) elrendezésben – ahogy az SDM630 küldi. A MODBUS válasz
regiszterbájtjai már big-endian sorrendben érkeznek, ezért külön szó-/bájtcsere nem kell:
a dekódolás `BinaryPrimitives.ReadSingleBigEndian`-nel történik. Ez bitre azonos a
Node-RED flow `floatbe` (swap nélküli) buffer-parser beállításával.

### Regisztertérkép (Input Registers, FC 0x04)

| Cím (hex / dec) | Érték | OpenHAB item | SQLite oszlop | Egység |
|---|---|---|---|---|
| 0x0000 / 0   | Voltage L1   | `p_voltage_l1`   | `voltage_l1`   | V |
| 0x0002 / 2   | Voltage L2   | `p_voltage_l2`   | `voltage_l2`   | V |
| 0x0004 / 4   | Voltage L3   | `p_voltage_l3`   | `voltage_l3`   | V |
| 0x0006 / 6   | Current L1   | `p_current_l1`   | `current_l1`   | A |
| 0x0008 / 8   | Current L2   | `p_current_l2`   | `current_l2`   | A |
| 0x000A / 10  | Current L3   | `p_current_l3`   | `current_l3`   | A |
| 0x000C / 12  | Power L1     | `p_power_l1`     | `power_l1`     | W |
| 0x000E / 14  | Power L2     | `p_power_l2`     | `power_l2`     | W |
| 0x0010 / 16  | Power L3     | `p_power_l3`     | `power_l3`     | W |
| 0x0034 / 52  | Total Power  | `p_power_total`  | `power_total`  | W |
| 0x0048 / 72  | Import Energy| `p_energy_import`| `energy_import`| kWh |
| 0x004A / 74  | Export Energy| `p_energy_export`| `energy_export`| kWh |
| 0x0156 / 342 | Total Energy | `p_energy_total` | `energy_total` | kWh |

A regiszter-leképezés egy-az-egyben megegyezik a `reference/flows.json` Node-RED flow
által olvasott címekkel és címkékkel.

### Energia eltolások (offset)

Az eredeti Node-RED flow az Import és Export energiából egy fix alapértéket vont le
(Import: 48611.71, Export: 6375.4), hogy az érték egy választott nullponttól induljon.
Ez itt konfigurálható: `ImportEnergyOffset` és `ExportEnergyOffset`. Alapértelmezetten
**0** (azaz a mérő nyers, élettartam-összesített értéke kerül mentésre/továbbításra).
Ha a korábbi dashboard-dal megegyező, relatív értékekre van szükség, állítsd be ezeket
az `appsettings.json`-ban.

## SQLite perzisztencia (`MeterDatabase`)

- A `Power.DatabasePath` által megadott fájlba ír (alapértelmezett: `power.db`,
  a process munkakönyvtárához képest). A fájl és a `readings` tábla az első indításkor
  automatikusan létrejön.
- Tábla séma: `id` (autoincrement PK), `timestamp` (ISO-8601, helyi időzóna-eltolással),
  majd egy `REAL` oszlop minden mért értékre (lásd a regisztertérkép „SQLite oszlop”
  oszlopát). Az oszloplista a `PowerWorker` regisztertérképéből származik, így nem
  csúszhat el a kettő.
- Ciklusonként **egy sor** kerül beszúrásra paraméterezett `INSERT`-tel; a sikertelenül
  olvasott értékek `NULL`-ként tárolódnak. A tárolt értékek teljes `double` pontosságúak
  (a `F1`/`F2` formázás csak a logoláshoz/megjelenítéshez tartozik).
- Az adatbázis-hibák nem állítják le a szolgáltatást: ha az adatbázis nem nyitható meg
  induláskor, az alkalmazás degradált módban fut tovább (csak OpenHAB), és ezt naplózza.

## OpenHAB integráció (`OpenHabClient`)

- HTTP `POST` `text/plain` tartalommal az egyes itemekre (`{baseUrl}/{item}`).
- `Microsoft.Extensions.Http.Resilience` (`AddStandardResilienceHandler`):
  - max 3 újrapróbálkozás, 2 másodperces késleltetéssel;
  - circuit breaker 30 másodperces mintavételi ablakkal;
  - kérésenként 8 mp, összesen 30 mp időtúllépés.
- A `power.items` és `power.sitemap` fájlokat az OpenHAB konfigurációs könyvtárába
  (`conf/items`, `conf/sitemaps`) kell telepíteni. Amíg az itemek nincsenek létrehozva,
  a REST hívások `NotFound` (404) választ adnak – ez normális.

## Lekérdezési ciklus (`PowerWorker`)

```
Indulás → SQLite tábla inicializálása
  │
  ▼
Végtelen ciklus (10 mp-es, állandó ütemű):
  1. Mind a 13 regiszter kiolvasása (FC 0x04, floatbe)
  2. Offsetek alkalmazása (Import/Export)
  3. Összefoglaló log sor (METER ...)
  4. SQLite-ba mentés (1 sor)
  5. Beküldés OpenHAB-ba (párhuzamos POST-ok)
  6. Várakozás a ciklus hátralévő idejéig
```

A ciklus ideje `Stopwatch`-csal mért: a várakozás a 10 mp-ből levonja a lekérdezésre
fordított időt, így az ütem stabil marad.

## Logolás

- Formátum: `yyyy-MM-dd HH:mm:ss` időbélyeg, egysoros, színes konzol.
- `Information`: indulás, kapcsolódás, `METER` összefoglaló, SQLite készenlét.
- `Warning`: sikertelen regiszterolvasás, MODBUS exception/keret-hiba, REST hiba,
  adatbázis-írási hiba.
- `Error`: TCP/olvasási hiba, adatbázis inicializálási hiba.
- A `Microsoft.*`, `System.*`, `Polly.*` kategóriák `Warning` szintre szűrve.

## Konfiguráció (`appsettings.json`)

```json
{
  "Power": {
    "MeterHost": "192.168.17.23",
    "MeterPort": 4196,
    "UnitId": 1,
    "OpenHabBaseUrl": "http://admin:***@192.168.17.220:8888/rest/items",
    "DatabasePath": "power.db",
    "PollIntervalSeconds": 10,
    "ConnectTimeoutSeconds": 3,
    "ReadTimeoutSeconds": 2,
    "CommandDelayMs": 100,
    "ImportEnergyOffset": 0,
    "ExportEnergyOffset": 0
  }
}
```

> Az `OpenHabBaseUrl`-ben a `***` helyére a valós OpenHAB jelszót kell beírni
> (vagy basic auth nélküli URL-t megadni, ha az OpenHAB nem kér hitelesítést).

## systemd integráció

- `Microsoft.Extensions.Hosting.Systemd` csomag + `AddSystemd()` hívás.
- `Type=notify`: a .NET host automatikusan küld `sd_notify` jelzéseket (ready, stopping).
- `Restart=always`, `RestartSec=10`: hiba esetén 10 mp után újraindul.
- Telepítési könyvtár: `/opt/power` (külön a minta `solar` szolgáltatástól, hogy
  ne ütközzenek). A `WorkingDirectory=/opt/power` biztosítja, hogy az `appsettings.json`
  és a `power.db` is itt legyen.

### Telepítés

```bash
dotnet publish -c Release -r linux-x64 --self-contained -o /opt/power
cp power.service /etc/systemd/system/
systemctl daemon-reload
systemctl enable power
systemctl start power
```

OpenHAB oldalon:

```bash
cp openhab/power.items   /etc/openhab/items/
cp openhab/power.sitemap /etc/openhab/sitemaps/
```

### Szolgáltatás kezelése

```bash
systemctl status power
systemctl stop power
journalctl -u power -f
```

## Build és futtatás (fejlesztés)

```bash
dotnet build
dotnet run
```

## NuGet csomagok

- `Microsoft.Extensions.Hosting` 8.0.1
- `Microsoft.Extensions.Http` 8.0.1
- `Microsoft.Extensions.Hosting.Systemd` 8.0.1
- `Microsoft.Extensions.Http.Resilience` 9.0.0
- `Microsoft.Data.Sqlite` 8.0.10 (a natív `e_sqlite3` könyvtárat is tartalmazza)

## Ellenőrzés (élő teszt a valós mérővel szemben)

A fejlesztőgépről elérhető volt a valós gateway (`192.168.17.23:4196`), így az
alkalmazás éles SDM630 adatokkal lett tesztelve (~3 perc, 23 ciklus, hiba nélkül):

- A leolvasott értékek fizikailag értelmesek (≈236 V fázisfeszültségek, ~7 A áram L1-en,
  ~730 W terhelés).
- **Keresztellenőrzés 1:** a fázisteljesítmények összege megegyezik a Total Power
  regiszterrel (pl. `737,8 + 0,0 + (−4,3) ≈ 733 W`).
- **Keresztellenőrzés 2:** Import + Export = Total Energy
  (`50179,2 + 6375,5 = 56554,7 kWh`).
  Ez függetlenül igazolja a regisztertérkép és a float bájtsorrend helyességét.
- A 10 mp-es ütem pontosan tartott (`…:21`, `…:31`, `…:41`, …).
- A SQLite `readings` táblába 23 sor került, helyes sémával és teljes pontosságú értékekkel.

A kód egy többügynökös, ellenőrzött (adversarial) átvizsgáláson is átment; a megerősített
észrevételek beépültek (MODBUS keret-hossz alsó határ javítása, funkciókód-visszhang
ellenőrzése, valamint a kötelező SQLite perzisztencia megvalósítása).
