"""Probe industry predicates in an isolated process against the pinned game DLL.

No running game is opened. Only this process's private runtime data is populated;
the library's code, game files, configuration and saves remain unchanged.
"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import runpy

helpers = runpy.run_path(str(Path(__file__).with_name("Inspect-LordBehavior.py")))
FUNCTIONS = [
    ("wood", 0x2E1E0, 0xC5, 20, 26, 3),
    ("quarry", 0x2E0D0, 0xB4, 21, 24, 20),
    ("iron", 0x2DC80, 0xA2, 22, 25, 5),
    ("pitch", 0x2DF10, 0xA2, 23, 27, 6),
]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("native_library", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    path = args.native_library.resolve(strict=True)
    binary = path.read_bytes()
    digest = hashlib.sha256(binary).hexdigest().upper()
    if digest != helpers["EXPECTED_SHA256"]:
        raise ValueError("Unverified native library: refusing to use runtime offsets")
    if os.name != "nt" or ctypes.sizeof(ctypes.c_void_p) != 8:
        raise RuntimeError("Requires Windows x64")
    module = ctypes.WinDLL(str(path))
    base = module._handle
    table = base + 0x404C950
    record = table + 0x5E4
    player = base + 0x366C210 + 0x583C
    buildings = base + 0x64CCBB0

    def put(address, value):
        ctypes.c_int32.from_address(address).value = value

    def short(address, value):
        ctypes.c_int16.from_address(address).value = value

    put(player + 0x130EC0, 2)
    count_buildings = ctypes.WINFUNCTYPE(ctypes.c_int, ctypes.c_void_p, ctypes.c_int,
                                        ctypes.c_int, ctypes.c_int)(base + 0xB8270)
    results = []
    evidence = []
    for name, rva, length, threshold_word, cap_word, building_type in FUNCTIONS:
        offset = helpers["file_offset"](binary, rva)
        evidence.append(dict(industry=name, predicateRva=hex(rva), length=length,
                             codeSha256=hashlib.sha256(binary[offset:offset + length]).hexdigest().upper(),
                             thresholdWord=threshold_word, capWord=cap_word, buildingType=building_type))
        predicate = ctypes.WINFUNCTYPE(ctypes.c_int, ctypes.c_void_p, ctypes.c_int)(base + rva)
        # Expected values come from the branch analysis, including first-build exceptions.
        cases = [(0, 0, 100, 0, 100, 0), (-1, 10, 100, 0, 100, 0),
                 (10, 0, 9, 0, 100, 0), (10, 0, 10, 0, 100, 1),
                 (10, 1, 10, 0, 100, 1), (10, 0, 100, 1, 100, 0),
                 (10, 1, 100, 1, 100, 0), (10, 2, 9, 1, 100, 0),
                 (10, 2, 10, 1, 100, 1), (10, 3, 19, 2, 100, 0),
                 (10, 3, 20, 2, 100, 1), (10, 2, 100, 2, 100, 0),
                 (10, 4, 29, 3, 100, 0), (10, 4, 30, 3, 100, 1),
                 (25, 0, 15, 0, 100, 0), (25, 0, 16, 0, 100, int(name == "quarry")),
                 (25, 0, 24, 0, 100, int(name == "quarry")), (25, 0, 25, 0, 100, 1),
                 (25, 2, 24, 1, 100, 0), (25, 2, 25, 1, 100, 1)]
        if name == "wood":
            cases += [(10, 0, 10, 0, 0, 0), (10, 0, 10, 0, 1, 1),
                      (10, 3, 20, 2, 1, 1), (10, 4, 30, 3, 30, 0),
                      (10, 4, 30, 3, 31, 1), (10, 6, 50, 5, 30, 0),
                      (10, 6, 50, 5, 31, 1), (10, 7, 60, 6, 90, 0),
                      (10, 7, 60, 6, 91, 1)]
        for threshold, cap, population, count, wood_condition, expected in cases:
            put(record + threshold_word * 4, threshold)
            put(record + cap_word * 4, cap)
            put(player + 0x130D40, population)
            put(base + 0x3505470, wood_condition)
            put(buildings + 0x50, count + 1)
            for index in range(count):
                row = buildings + 0x45E + index * 0x32C
                short(row - 6, 2)
                short(row - 4, building_type)
                short(row, 1)
                short(row + 0x1F2, 0)
            actual_count = count_buildings(buildings, 1, building_type, 1)
            if actual_count != count:
                raise AssertionError(f"Invalid building fixture: {actual_count} != {count}")
            actual = predicate(table, 1)
            if actual != expected:
                raise AssertionError(f"{name}: {(threshold, cap, population, count, wood_condition)} => {actual}, expected {expected}")
            results.append(dict(industry=name, threshold=threshold, cap=cap, population=population,
                                existing=count, woodCondition=wood_condition, allowsBuilding=bool(actual)))
    output = dict(gameVersion="V2.8.2", gameSteamBuild="24816905", nativeSha256=digest,
                  method="Isolated calls to unchanged native predicates with private runtime fixtures",
                  evidence=evidence, cases=results, actualGameMatchTested=False,
                  woodConditionMeaning="Internal map resource condition; not asserted to be a tree count")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(output, indent=2) + "\n", encoding="utf-8")
    print(f"PASS Industry native predicates: {len(results)} boundary cases, real building counter, no code patch")


if __name__ == "__main__":
    main()
