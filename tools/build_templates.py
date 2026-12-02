#!/usr/bin/env python3
"""Build the editor's embedded car-templates.json from harvested sample records.

Inputs (research workspace):
  ~/workspace/gt3-editor-research/car-catalog.json
  ~/workspace/gt3-editor-research/samples/templates/index.json + *.bin

Selection rules:
  - Only records whose Code matches a catalog car (202-car catalog).
  - Hybrid-verdict records (cross-car parts) are excluded — they can freeze
    the game. Upgraded/tuned records keep that car's own legal parts.
  - TravelMeter (odometer) and PowerModifier are reset to 0 so added cars
    arrive as fresh stock examples.

Output: src/TJGT3SaveEditor.Core/Data/car-templates.json
"""
import base64
import json
import struct
import sys
from pathlib import Path

RESEARCH = Path.home() / "workspace" / "gt3-editor-research"
OUT = Path(__file__).resolve().parent.parent / "src" / "TJGT3SaveEditor.Core" / "Data" / "car-templates.json"

SETTINGS_OFFSET = 24 + 27 * 8  # Code/Color/Type (24) + 27 parts * 8
POWER_MODIFIER_OFFSET = SETTINGS_OFFSET + 50 * 4
TRAVEL_METER_OFFSET = SETTINGS_OFFSET + 59 * 4


def main() -> int:
    catalog = json.loads((RESEARCH / "car-catalog.json").read_text())
    index = json.loads((RESEARCH / "samples" / "templates" / "index.json").read_text())
    by_code = {int(c["codeHash"], 16): c for c in catalog}

    templates = []
    skipped_hybrid = []
    for entry in index:
        code = int(entry["code"], 16)
        car = by_code.get(code)
        if car is None:
            continue
        if entry["verdict"] == "hybrid":
            skipped_hybrid.append(car["name"])
            continue
        raw = bytearray((RESEARCH / "samples" / "templates" / entry["file"]).read_bytes())
        if len(raw) != 516:
            print(f"SKIP {car['name']}: record length {len(raw)}", file=sys.stderr)
            continue
        stored_code = struct.unpack_from("<Q", raw, 0)[0]
        if stored_code != code:
            print(f"SKIP {car['name']}: record Code {stored_code:#x} != index code {code:#x}", file=sys.stderr)
            continue
        struct.pack_into("<i", raw, POWER_MODIFIER_OFFSET, 0)
        struct.pack_into("<i", raw, TRAVEL_METER_OFFSET, 0)
        templates.append({
            "codeHash": car["codeHash"],
            "name": car["name"],
            "source": f"{entry['source_sample']}#{entry['source_index']}",
            "verdict": entry["verdict"],
            "recordBase64": base64.b64encode(bytes(raw)).decode(),
        })

    # Secondary source: gf_26919 (GameFAQs 197-car save) fills codes the
    # Apollo samples never contained. Same hybrid screening as the index:
    # Power Modifier 0, brake balance <= 1000, settings[67] == 1, and no
    # absent-gear sentinel (64537) in gears 1-6.
    covered_so_far = {int(t["codeHash"], 16) for t in templates}
    gf_path = RESEARCH / "samples" / "raw" / "gf_26919" / "BASCUS-97102GAMEDATA"
    if gf_path.exists():
        data = gf_path.read_bytes()
        end = struct.unpack_from("<i", data, 4)[0]
        payload = bytes(b ^ 0xFF for b in data[64:64 + end])
        car_count = struct.unpack_from("<i", payload, 112 - 64)[0]
        for i in range(car_count):
            off = 368 - 64 + i * 516
            rec = bytearray(payload[off:off + 516])
            code = struct.unpack_from("<Q", rec, 0)[0]
            car = by_code.get(code)
            if car is None or code in covered_so_far:
                continue
            settings = struct.unpack_from("<69i", rec, SETTINGS_OFFSET)
            hybrid = (
                settings[50] != 0
                or settings[11] > 1000 or settings[12] > 1000
                or settings[67] != 1
                or any(settings[g] == 64537 for g in range(6))
            )
            if hybrid:
                print(f"SKIP gf_26919 {car['name']}: hybrid flags", file=sys.stderr)
                continue
            struct.pack_into("<i", rec, POWER_MODIFIER_OFFSET, 0)
            struct.pack_into("<i", rec, TRAVEL_METER_OFFSET, 0)
            templates.append({
                "codeHash": car["codeHash"],
                "name": car["name"],
                "source": f"gf_26919#{i}",
                "verdict": "stock-plausible (gf_26919 fill)",
                "recordBase64": base64.b64encode(bytes(rec)).decode(),
            })
            covered_so_far.add(code)
            print(f"gf_26919 fill: {car['name']}")

    templates.sort(key=lambda t: t["name"])
    OUT.write_text(json.dumps(templates, indent=1))

    covered = {int(t["codeHash"], 16) for t in templates}
    print(f"templates embedded: {len(templates)}")
    if skipped_hybrid:
        print(f"hybrid-verdict excluded: {skipped_hybrid}")
    for region in ("NTSC-U", "PAL", "NTSC-J"):
        cars = [c for c in catalog if region in c["regions"]]
        have = [c for c in cars if int(c["codeHash"], 16) in covered]
        missing = [c["name"] for c in cars if int(c["codeHash"], 16) not in covered]
        print(f"{region}: {len(have)}/{len(cars)} with template; missing: {missing}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
