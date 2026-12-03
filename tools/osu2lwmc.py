#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""osu!mania .osu  ->  LoveWMC chart text.

usage: python osu2lwmc.py chart.osu -o out.txt [--name T] [--composer A]
       [--chart C] [--lv 12] [--difficulty 3] [--music EVENT] [--plot plot]
"""
import argparse, os, sys

LANE_BY_X = {64: 1, 192: 2, 320: 3, 448: 4}


def parse_osu(path):
    sec = None
    info = {"General": {}, "Metadata": {}, "Difficulty": {}, "TimingPoints": [], "HitObjects": []}
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        for raw in f:
            line = raw.strip()
            if not line or line.startswith("//"):
                continue
            if line.startswith("[") and line.endswith("]"):
                sec = line[1:-1]
                continue
            if sec in ("General", "Metadata", "Difficulty"):
                if ":" in line:
                    k, v = line.split(":", 1)
                    info[sec][k.strip()] = v.strip()
            elif sec == "TimingPoints":
                info[sec].append(line)
            elif sec == "HitObjects":
                info[sec].append(line)
    return info


def lane_of(x):
    if x in LANE_BY_X:
        return LANE_BY_X[x]
    best = min(LANE_BY_X, key=lambda c: abs(c - x))
    return LANE_BY_X[best]


def convert(info, args):
    meta = info["Metadata"]
    name = args.name or meta.get("TitleUnicode") or meta.get("Title") or "Unknown"
    composer = args.composer or meta.get("ArtistUnicode") or meta.get("Artist") or "Unknown"
    charter = args.chart or meta.get("Creator") or "Unknown"
    lv = args.lv or "0"
    diff = args.difficulty or "3"
    music = args.music
    plot = args.plot

    # timing points -> SPEED lines
    #   uninherited (flag 1) = BPM anchor, scroll resets to 1x
    #   inherited   (flag 0) = slider velocity, beatLength is -100/SV
    speeds = []
    for idx, line in enumerate(info["TimingPoints"]):
        p = line.split(",")
        if len(p) < 2:
            continue
        try:
            t = float(p[0]) / 1000.0
            beat_len = float(p[1])
        except ValueError:
            continue
        uninherited = len(p) > 6 and p[6].strip() == "1"
        if uninherited or beat_len > 0:
            speeds.append((t, idx, 1.0))
        elif beat_len < 0:
            speeds.append((t, idx, -100.0 / beat_len))
        else:
            speeds.append((t, idx, 1.0))

    # stable by time, then drop earlier duplicates at the same timestamp
    # (the last one in the file wins, same as osu)
    speeds.sort(key=lambda x: (x[0], x[1]))
    dedup = []
    for item in speeds:
        if dedup and dedup[-1][0] == item[0]:
            dedup[-1] = item
        else:
            dedup.append(item)
    speeds = [(t, v) for t, _i, v in dedup]

    notes = []
    for line in info["HitObjects"]:
        p = line.split(",")
        if len(p) < 5:
            continue
        x = int(float(p[0]))
        t = float(p[2]) / 1000.0
        typ = int(p[3])
        lane = lane_of(x)
        if typ & 128:  # hold
            end = None
            for extra in p[5:]:
                if ":" in extra:
                    end = float(extra.split(":")[0]) / 1000.0
                    break
            if end is not None and end > t:
                notes.append((t, end, lane))
                continue
        if typ & 1:
            notes.append((t, lane))

    notes.sort(key=lambda n: (n[0], n[-1]))

    out = []
    out.append(f"&name:{name}")
    out.append(f"&composer:{composer}")
    out.append(f"&chart:{charter}")
    out.append(f"&lv:{lv}")
    out.append(f"&difficulty:{diff}")
    if music:
        out.append(f"&music:{music}")
    if plot:
        out.append(f"&plot:{plot}")
    if getattr(args, "speed", True):
        if speeds and speeds[0][0] > 0:
            out.append(f"SPEED,0.000,{speeds[0][1]:.4f}")
        for t, v in speeds:
            out.append(f"SPEED,{t:.3f},{v:.4f}")
    for n in notes:
        if len(n) == 3:
            out.append(f"{n[0]:.3f},{n[1]:.3f},{n[2]}")
        else:
            out.append(f"{n[0]:.3f},{n[1]}")
    return "\n".join(out) + "\n", len(notes)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("input")
    ap.add_argument("-o", "--output")
    ap.add_argument("--name"); ap.add_argument("--composer"); ap.add_argument("--chart")
    ap.add_argument("--lv"); ap.add_argument("--difficulty")
    ap.add_argument("--music"); ap.add_argument("--plot")
    a = ap.parse_args()
    info = parse_osu(a.input)
    text, n = convert(info, a)
    out = a.output or os.path.splitext(a.input)[0] + ".lwmc.txt"
    with open(out, "w", encoding="utf-8", newline="\r\n") as f:
        f.write(text)
    print(f"{out}: {n} notes")


if __name__ == "__main__":
    main()
