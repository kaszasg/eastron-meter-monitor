- A feladat egy .NET alkalmazás fejlesztése, ami MODBUS TCP protokollon keresztül kiolvassa egy EASTRON SDM630 energiamérő regisztereit és az OpenHAB
  REST API-n keresztül lementi.
- Az EASTRON SDM630 Modbus regiszterek leírása a @reference/SDM630_MODBUS_Protocol.pdf fájlban, de fontos hogy a rendszerben van egy MODBUS TCP - RTU converter,
  tehát az alkalmazásnak már MODBUS TCP-t kell használnia.
- Minta alkalmazást találsz ../mpp-solar-monitor könyvtárban, részletek a @../mpp-solar-monitor/SUMMARY.md fájlban.
- A kővetkező regisztereket kell menteni:
  - Voltage 1,2,3 (3 különböző regiszter a 3 fázisnak)
  - Current 1,2,3 (3 különböző regiszter a 3 fázisnak)
  - Power 1,2,3 (3 különböző regiszter a 3 fázisnak)
  - Total Power
  - Import Energy
  - Export Energy
  - Total Energy
- Jelenleg az adatokat egy Node-RED alkalmazás olvassa ki, ehhez tartozó flow a @reference/flows.json fájlban.
- A működéshez megfelelő OpenHAB konfigurációt is készíts, ehhez találsz mintákat a @reference/solar.items és @reference/solar.sitemap fájlokban.
  Az OpenHAB konfigurációs fájlokat az openhab/power.items és openhab/power.sitemap fájlba készítsd el.
- Az adatokat 10 másodpercenként kell kiolvasni és elküldeni az OpenHAB-nak.
- Az adatokat az alkalmazás egy SQLite adatbázisba is mentse el, ehhez tartozó fájlnév az appsettings.json fájlban is állítható legyen.
- A fejlesztést követően minden fontos tudnivalót írj le egy SUMMARY.md fájlba.
- A forráskódokban lévő kommentek, log-ok, elnevezések angol nyelvűek legyenek.
