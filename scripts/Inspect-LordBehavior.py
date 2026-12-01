"""Inspect the pinned game binary; optional purchase probe runs only in this process.

No game process is opened and no game/configuration file is written.
"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import struct
import sys

EXPECTED_SHA256 = "FBCB93195FC7EFCA9BDAC5204852EFDD76F9818F59A6711750D77C9CEF2831E2"
CHECKS = [
    ("apple_negative_skip", 0x2A448, "8b840a9cfaffff85c07819"),
    ("cheese_nonpositive_skip", 0x2A46C, "8b840aa0faffff85c07e19"),
    ("bread_nonpositive_skip", 0x2A490, "8b840aa4faffff85c07e19"),
    ("wheat_nonpositive_skip", 0x2A4B4, "8b840aa8faffff85c07e19"),
    ("hops_nonpositive_skip", 0x2A4D8, "8b840aacfaffff85c07e19"),
    ("defense_total_target_word_93", 0x40880, "8b942874010000"),
    ("defense_recruitment_stops_at_target", 0x408BE, "3bca0f8da3040000eb3c"),
    ("castle_allocation_threshold_word_97", 0x40C9F, "8b842884010000398416b8de79038bd37c07e87a87feffeb2c"),
    ("below_threshold_calls_castle_assignment", 0x40CB8, "e83385feff"),
]


def file_offset(binary, rva):
    pe = struct.unpack_from("<I", binary, 0x3C)[0]
    if binary[pe:pe + 4] != b"PE\0\0":
        raise ValueError("Expected a PE image")
    sections = struct.unpack_from("<H", binary, pe + 6)[0]
    optional_size = struct.unpack_from("<H", binary, pe + 20)[0]
    for index in range(sections):
        section = pe + 24 + optional_size + 40 * index
        virtual_size, address, raw_size, raw_offset = struct.unpack_from("<IIII", binary, section + 8)
        if address <= rva < address + min(virtual_size, raw_size):
            return raw_offset + rva - address
    raise ValueError(f"RVA is not backed by file bytes: {rva:#x}")


def probe_purchases(path):
    if os.name != "nt" or ctypes.sizeof(ctypes.c_void_p) != 8:
        raise RuntimeError("The native probe requires Windows x64")
    # This is the same read-only module load used by the existing template exporter.
    # All writes below affect only this short-lived Python process's private data.
    module = ctypes.WinDLL(str(path))
    base = module._handle
    native_table = base + 0x404C950
    record = native_table + 0x5E4  # First actual default lord, runtime identity 2.
    player = base + 0x366C210 + 0x583C  # Isolated runtime player slot 1.

    def put(address, value):
        ctypes.c_int32.from_address(address).value = value

    put(player + 0x130EC0, 2)
    put(record + 37 * 4, 7)  # buy_food_amount
    purchase = ctypes.WINFUNCTYPE(None, ctypes.c_void_p, ctypes.c_int)(base + 0x2A420)
    lanes = [
        ("buy_apples_at", 32, 0x12F0C4, 0x131664),
        ("buy_cheese_at", 33, 0x12F0BC, 0x13165C),
        ("buy_bread_at", 34, 0x12F0B8, 0x131658),
        ("buy_wheat_at", 35, 0x12F0B4, 0x131654),
        ("buy_hops_at", 36, 0x12F09C, 0x13163C),
    ]
    results = []
    for field, word, stock_offset, plan_offset in lanes:
        for threshold, stock, expected in [(-1, 0, 0), (-1, 4, 0), (0, 0, 0), (5, 4, 7), (5, 5, 0), (5, 6, 0)]:
            for _, other_word, other_stock, other_plan in lanes:
                put(record + other_word * 4, -1)
                put(player + other_stock, 0)
                put(player + other_plan, 0)
            put(record + word * 4, threshold)
            put(player + stock_offset, stock)
            purchase(native_table, 1)
            actual = ctypes.c_int32.from_address(player + plan_offset).value
            if actual != expected:
                raise AssertionError(f"{field}: threshold={threshold}, stock={stock}, plan={actual}, expected={expected}")
            results.append(dict(field=field, threshold=threshold, stock=stock, plannedPurchase=actual))
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("native_library", type=Path)
    parser.add_argument("--probe-purchases", action="store_true")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    path = args.native_library.resolve(strict=True)
    binary = path.read_bytes()
    digest = hashlib.sha256(binary).hexdigest().upper()
    if digest != EXPECTED_SHA256:
        raise ValueError("Unverified native library: refusing to interpret offsets or execute probes")
    checks = []
    for name, rva, expected in CHECKS:
        offset = file_offset(binary, rva)
        actual = binary[offset:offset + len(expected) // 2].hex()
        if actual != expected:
            raise AssertionError(f"Evidence mismatch at {rva:#x}: {name}")
        checks.append(dict(name=name, rva=hex(rva), bytes=actual))
    result = dict(gameSteamBuild="24816905", nativeSha256=digest, checks=checks,
                  purchaseProbe=probe_purchases(path) if args.probe_purchases else None,
                  actualGameMatchTested=False)
    serialized = json.dumps(result, ensure_ascii=False, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(serialized + "\n", encoding="utf-8")
    print(f"PASS Native evidence: {len(checks)} byte checks, {len(result['purchaseProbe'] or [])} isolated purchase cases")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
