# TJ Ritz's GT3 Save Editor

A free, open-source save editor for **Gran Turismo 3: A-Spec** (PlayStation 2), built around one headline feature:

## ADD ALL CARS TO GARAGE

One click adds a stock example of every car valid for your save's region — hidden NTSC cars (NOMAD Diablo GT-1, Porsche 911 GT3, both Lancia Stratos) included — respecting the game's 200-car garage cap. Cars you already own are skipped, never duplicated.

## Features

- **Garage** — browse your cars by name (not raw hex), search, duplicate, delete, export/import single cars as `.gt3car` files.
- **Career** — set credits or max them (99,999,999); gold all 48 license tests with one click, or set medals test by test.
- **Region-correct** — NTSC-U, PAL and NTSC-J car lists differ (NTSC Formula cars vs PAL's Polyphony pair, Vauxhall/Opel sets, hidden cars). The editor detects your region from the save folder and language, and only adds cars that exist in it.
- **Safety first** — automatic timestamped backup before every write; the save checksum is validated on open and rebuilt on save; untouched saves round-trip byte-identical; every edit is verified by re-parsing before anything is written.

## Supported save formats

| Format | Open | Save |
|---|---|---|
| PCSX2 memory card image (`.ps2` / `.mcd`) | ✅ | ✅ writes back into the card |
| PCSX2 folder memory card | ✅ | ✅ |
| Extracted save folder (`BASCUS-97102GAMEDATA` etc.) | ✅ | ✅ |
| EMS/uLaunchELF `.psu` | ✅ | ✅ |
| Raw `GAMEDATA` file | ✅ | ✅ |

Other wrappers (`.max`, `.cbs`, `.xps`, `.sps`, `.psv`) can be converted to `.psu` or a folder with PS2 Save Builder, then opened here.

## First time? (PCSX2)

1. Boot Gran Turismo 3 in PCSX2 and create a save (Simulation Mode → save to Memory Card 1).
2. Close PCSX2 (or pause it) so the card file is not locked.
3. In the editor, click **Find My PCSX2 Card**. PCSX2 keeps cards in `Documents\PCSX2\memcards` (`Mcd001.ps2`), or in a `memcards` folder next to PCSX2 itself. The finder checks those places (and your `PCSX2.ini` card folder) for you.
4. Open the card, hit **ADD ALL CARS TO GARAGE**, then **Save**. Your card is backed up automatically before anything is written.
5. Boot GT3 in PCSX2 again and check your garage.

## Known limits (v1)

- Three NTSC-U cars have no clean stock template yet (Eunos Roadster SR-Limited '97, Eunos Roadster V-Special II, and the extra Lancer Evolution VI Rally Car) — Add All Cars lists them as skipped until a clean sample containing them turns up. PAL/NTSC-J miss the same cars plus their regional S2000.
- If you delete or duplicate cars, the game's currently-selected car may change (the selection pointer couldn't be proven from samples). Add All Cars never moves existing cars, so your selection is untouched by it.
- Hybrid part mixing is not in v1 (invalid combos can freeze the game).

## Notes

- Added cars are **stock**. Hybrid part mixing is deliberately not in v1 — invalid part combinations can freeze the game. A guarded hybrid tab is planned for later.
- The editor refuses to guess: if a save's region can't be determined, car operations stop with a clear message instead of adding the wrong region's cars.
- Windows may warn that the exe is from an unknown publisher (it is unsigned). Choose **More info → Run anyway** if you trust the download from this repo's Releases/Actions.

## Building

Requires the .NET 8 SDK on Windows (or any OS with Windows targeting enabled):

```
dotnet build TJGT3SaveEditor.sln -c Release
dotnet run --project tests/TJGT3SaveEditor.Tests -c Release
dotnet publish src/TJGT3SaveEditor.App -c Release -r win-x64 --self-contained -o publish
```

## Credits

- Save-format facts cross-checked against real sample saves; layout research informed by the GT Modding Hub documentation and Ross Ridge's public-domain PS2 memory-card file-system description.
- Car catalog labels from the GT Modding Hub GT3 model car list; code hashes computed with GT3's documented label-hash algorithm and verified against sample garages.
- Stock car templates harvested from community sample saves and screened for hybrid parts.

## License

zlib — see [LICENSE](LICENSE). Free forever; donations welcome via the author's PayPal.
