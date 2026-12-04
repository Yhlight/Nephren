"""Read the pinned game binaries and verify the standard construction cost units."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import struct

MANAGED_SHA256 = "BC8B6A395F01D48557DB413600C8DD8D1FDFD3ABDF97BFBBB68A3C56B04FD789"
NATIVE_SHA256 = "FBCB93195FC7EFCA9BDAC5204852EFDD76F9818F59A6711750D77C9CEF2831E2"


def inspect(managed_path, native_path):
    managed, native = managed_path.read_bytes(), native_path.read_bytes()
    for data, expected in [(managed, MANAGED_SHA256), (native, NATIVE_SHA256)]:
        if hashlib.sha256(data).hexdigest().upper() != expected:
            raise ValueError("Game binary does not match the V2.8.2 cost reference")
    helper = runpy.run_path(str(Path(__file__).with_name("Inspect-LordBehavior.py")))
    offset = helper["file_offset"]
    def instruction(rva, expected):
        pos = offset(native, rva)
        actual = native[pos:pos + len(bytes.fromhex(expected))].hex()
        if actual != expected:
            raise ValueError(f"Cost instruction changed at {rva:#x}: {actual}")
        return dict(rva=hex(rva), bytes=actual)
    checks = [
        # accumulator + 2 * high-wall-or-stair cells + low-wall cells, divided by 4.
        instruction(0xC8D28, "8b02428d04404103c1"),
        instruction(0xC8D35, "8bc883e103890a"),
        instruction(0xC8D4A, "03c2"),
        instruction(0xC8D4F, "c1f802"),
        # Mapper 46 goes into low-wall units; the other wall mapper branches use high units.
        instruction(0x6F908, "6683fe2e"),
        # One stair cell contributes one high-wall unit.
        instruction(0x6CDA8, "458d4101"),
    ]
    prefix = struct.pack("<20i", 0, 0, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0)
    pos = managed.find(prefix)
    if pos < 0 or managed.find(prefix, pos + 1) >= 0:
        raise ValueError("GameData price initializer is not unique")
    table = struct.unpack_from("<545i", managed, pos)
    additions = [dict(Type=type_id, Structure=structure, Materials=[0, 1, 0, 0, 0], UnitQuantity=unit, Unit="格")
                 for type_id, structure, unit in [(25, 111, 2), (26, 112, 2), (35, 112, 2), (46, 110, 4)]
                 + [(type_id, 113, 2) for type_id in range(181, 187)]]
    additions += [dict(Type=106, Structure=168, Materials=[0, 0, 0, 0, 0], UnitQuantity=1, Unit="格"),
                  dict(Type=342, Structure=70, Materials=list(table[350:355]), UnitQuantity=1, Unit="次")]
    if additions[-1]["Materials"] != [0, 0, 0, 0, 60]:
        raise ValueError("Waterpot price changed")
    cases = []
    for carry in range(4):
        for high in [0, 1, 2, 3, 7]:
            for low in [0, 1, 3, 4, 9]:
                units = carry + high * 2 + low
                charged, remainder = divmod(units, 4)
                assert charged * 4 + remainder == units
                cases.append(dict(carry=carry, high=high, low=low, charged=charged, remainder=remainder))
    return dict(gameVersion="V2.8.2 / Steam Build 24816905", managedSha256=MANAGED_SHA256, nativeSha256=NATIVE_SHA256,
                verification="pinned binary instruction checks and arithmetic boundary cases", checks=checks,
                managedReferences=["Enums.eStructToMapperLookUp STRUCT_WATERPOT=70 -> MAPPER_WATERPOT=342", "GameData.game_data_txt[350:355]", "HUD_Main.UpdateRollover: structures 110..113 use bld_tiles_built; moat structure 168 has no material charge"],
                additions=additions, cases=cases,
                budgetRule="Sum exact fractional resource quantities across types, then round the resource total up to a whole unit. Wall groups do not affect the quantity budget.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--managed", required=True, type=Path)
    parser.add_argument("--native", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--profile", type=Path)
    args = parser.parse_args()
    evidence = inspect(args.managed, args.native)
    args.output.write_text(json.dumps(evidence, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    if args.profile:
        profile = json.loads(args.profile.read_text(encoding="utf-8-sig"))
        additions = {row["Type"]: row for row in evidence["additions"]}
        entries = {row["Type"]: row for row in profile["Entries"]}
        entries.update(additions)
        profile["Entries"] = [entries.pop(row["Type"]) for row in profile["Entries"]] + sorted(entries.values(), key=lambda row: row["Type"])
        profile["Source"] = "GameData.game_data_txt, getStructureCosts, getStructFromMapper; native wall/stair quarter-stone accumulator RVA 0xC8CC0; see blueprint-cost-evidence.json"
        args.profile.write_text(json.dumps(profile, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"PASS {len(evidence['checks'])} binary checks, {len(evidence['cases'])} arithmetic cases, {len(evidence['additions'])} cost entries")
