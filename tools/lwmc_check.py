#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Validate a LoveWMC chart file.

usage: python lwmc_check.py data_01.txt
"""
import sys

HEADERS = {"name", "composer", "chart", "lv", "difficulty", "music", "plot"}


def main(path):
    errors, warnings = [], []
    header = {}
    notes = 0
    holds = 0
    speeds = 0
    last_t = -1.0
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        for lineno, raw in enumerate(f, 1):
            line = raw.strip()
            if not line or line.startswith("//"):
                continue
            if line.startswith("&"):
                if ":" not in line:
                    errors.append(f"{lineno}: header without ':' -> {line}")
                    continue
                k, v = line[1:].split(":", 1)
                if k not in HEADERS:
                    warnings.append(f"{lineno}: unknown header &{k}")
                header[k] = v
                continue
            if line.upper().startswith("SPEED"):
                parts = line.split(",")
                if len(parts) not in (3, 4):
                    errors.append(f"{lineno}: SPEED needs 3 or 4 fields -> {line}")
                    continue
                try:
                    t = float(parts[1]); float(parts[2])
                except ValueError:
                    errors.append(f"{lineno}: SPEED numbers invalid -> {line}")
                    continue
                if len(parts) == 4 and parts[3].strip().upper() != "L":
                    warnings.append(f"{lineno}: SPEED flag '{parts[3]}' not L")
                speeds += 1
                continue
            parts = [p.strip() for p in line.split(",")]
            try:
                if len(parts) == 2:
                    t = float(parts[0]); lane = int(parts[1])
                    if not 1 <= lane <= 4:
                        errors.append(f"{lineno}: lane {lane} out of 1..4")
                    if t < last_t:
                        warnings.append(f"{lineno}: time goes backwards ({t} < {last_t})")
                    last_t = t
                    notes += 1
                elif len(parts) == 3:
                    a = float(parts[0]); b = float(parts[1]); lane = int(parts[2])
                    if not 1 <= lane <= 4:
                        errors.append(f"{lineno}: lane {lane} out of 1..4")
                    if b <= a:
                        errors.append(f"{lineno}: hold end {b} <= start {a}")
                    notes += 1; holds += 1
                else:
                    if not line.isdigit():
                        errors.append(f"{lineno}: cannot parse -> {line}")
            except ValueError:
                errors.append(f"{lineno}: cannot parse -> {line}")
    for req in ("name", "composer", "chart", "lv", "difficulty"):
        if req not in header:
            warnings.append(f"missing header &{req}")
    print(f"{path}: {notes} notes ({holds} holds), {speeds} speed points")
    for e in errors:
        print("ERROR  ", e)
    for w in warnings:
        print("warn   ", w)
    return 1 if errors else 0


if __name__ == "__main__":
    if len(sys.argv) != 2:
        print(__doc__)
        sys.exit(2)
    sys.exit(main(sys.argv[1]))
