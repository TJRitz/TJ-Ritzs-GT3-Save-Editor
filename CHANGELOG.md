# Changelog

All notable changes to TJ Ritz's GT3 Save Editor. This file is the single
source of truth for what's new; the README and the in-app Updates tab copy
from here.

## Unreleased

### Added
- **Add All Cars to Garage** — one click adds a stock example of every car
  valid for the save's region (hidden NTSC cars included, toggleable),
  skipping cars already owned and respecting the 200-car cap.
- Garage browsing by car name with search, duplicate, delete, and
  export/import of single cars (`.gt3car`).
- Career editing: set credits, one-click Max Credits (99,999,999), gold all
  48 license tests, or set license medals per test.
- Save containers: PCSX2 `.ps2`/`.mcd` memory-card images (read/write with
  FAT-safe file replacement), PCSX2 folder cards, extracted save folders,
  `.psu` files, and raw `GAMEDATA`.
- **Find My PCSX2 Card** first-run helper: checks `Documents\PCSX2\memcards`,
  the `PCSX2.ini` card folder, and common install folders.
- Region detection (NTSC-U / PAL / NTSC-J) from save folder + language byte,
  with region-correct car lists (202-car catalog verified against sample
  garages).
- Safety: automatic timestamped backup before every write; checksum
  validated on open, rebuilt on save; untouched saves round-trip
  byte-identical; edits verified by re-parsing before writing.

### Notes
- GT3 payloads are stored byte-inverted (XOR 0xFF) under a plain 64-byte
  header; the editor handles this transparently and the CRC covers the
  stored payload.
- Stock templates only in v1 — hybrid part mixing is planned as a later,
  guarded advanced tab.
- 197 of 202 catalog cars carry a screened stock template (NTSC-U 193/196);
  the rest are reported as skipped by Add All Cars until a clean sample
  containing them turns up.
- Deleting garage car #1 warns first: GT3 appears to keep the currently
  selected car in slot 1 (no pointer field exists in samples).
