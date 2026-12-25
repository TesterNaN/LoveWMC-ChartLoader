#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Malody V .mc -> LoveWMC chart text.

Malody beats are [a, b, c] = a + b/c quarter-note beats; BPM changes come from
`time`, scroll effects from `effect[].scroll` (absolute multiplier, negative /
zero allowed). LoveWMC SPEED lines are a direct scroll multiplier in px/s, so
by default the Malody effective speed (scroll * BPM / first BPM) is emitted;
pass --no-bpm-scale to emit raw scroll only.

usage: python mc2lwmc.py chart.mc -o data_01.txt [--name T] [--composer A]
       [--chart C] [--lv 24] [--difficulty 3] [--music test]
"""
import argparse, bisect, io, json, os, sys
from fractions import Fraction


def beat_val(b):
    a, n, d = b
    return Fraction(int(a)) + Fraction(int(n), int(d))


def parse_mc(path):
    return json.load(io.open(path, "r", encoding="utf-8-sig"))


def build_timeline(d):
    times = []
    for idx, e in enumerate(d.get("time", [])):
        b = beat_val(e["beat"])
        bpm = float(e["bpm"])
        if bpm <= 0:
            raise ValueError("invalid bpm at %r" % (e["beat"],))
        times.append((b, idx, bpm))
    times.sort(key=lambda x: (x[0], x[1]))
    # same beat: later entry wins
    dedup = []
    for b, idx, bpm in times:
        if dedup and dedup[-1][0] == b:
            dedup[-1] = (b, idx, bpm)
        else:
            dedup.append((b, idx, bpm))
    if not dedup:
        dedup = [(Fraction(0), 0, 100.0)]
    if dedup[0][0] != 0:
        dedup.insert(0, (Fraction(0), -1, dedup[0][2]))
    # absolute time of each BPM anchor
    anchors = []  # (beat, time, bpm)
    t = 0.0
    for i, (b, _idx, bpm) in enumerate(dedup):
        if i > 0:
            pb, _pi, pbpm = dedup[i - 1]
            t += float(b - pb) * 60.0 / pbpm
        anchors.append((b, t, bpm))
    return anchors


def beat_time(anchors, b):
    # last anchor with beat <= b
    lo, hi = 0, len(anchors)
    while lo < hi:
        mid = (lo + hi) // 2
        if anchors[mid][0] <= b:
            lo = mid + 1
        else:
            hi = mid
    i = max(0, lo - 1)
    ab, at, bpm = anchors[i]
    return at + float(b - ab) * 60.0 / bpm, bpm


def convert(d, args):
    meta = d.get("meta", {})
    song = meta.get("song", {})
    mode_ext = meta.get("mode_ext", {})
    cols = mode_ext.get("column")
    if cols is not None and int(cols) != 4:
        raise ValueError("only 4-key charts are supported (column=%s)" % cols)
    anchors = build_timeline(d)
    base_bpm = anchors[0][2]
    use_bpm = not args.no_bpm_scale

    # BGM note (type 1) offset: positive value delays the audio by offset ms in
    # Malody (audio event at beat + offset). LoveWMC starts audio at 0, so every
    # chart timestamp is moved earlier by offset to keep the same relation.
    offset_ms = args.offset
    if offset_ms is None:
        offset_ms = 0
        for n in d.get("note", []):
            if n.get("type") == 1 and "offset" in n:
                try:
                    offset_ms = float(n["offset"])
                except (TypeError, ValueError):
                    pass
                break
    off = -offset_ms / 1000.0
    if args.no_offset:
        off = 0.0

    # notes
    notes = []
    for n in d.get("note", []):
        if n.get("type") == 1:
            continue
        if "column" not in n or "beat" not in n:
            continue
        col = int(n["column"])
        if not (0 <= col <= 3):
            raise ValueError("bad column %r" % (col,))
        b = beat_val(n["beat"])
        t, _ = beat_time(anchors, b)
        t = max(0.0, t + off)
        if "endbeat" in n:
            eb = beat_val(n["endbeat"])
            if eb > b:
                et, _ = beat_time(anchors, eb)
                notes.append((t, max(t, et + off), col + 1))
                continue
        notes.append((t, col + 1))

    # helpers with note sorting: (time, lane) for taps vs (time, end, lane) holds
    def note_key(n):
        return (n[0], n[-1])
    notes.sort(key=note_key)

    # speed: scroll changes + BPM changes together
    scrolls = []
    for idx, e in enumerate(d.get("effect", [])):
        if "scroll" in e and "beat" in e:
            scrolls.append((beat_val(e["beat"]), idx, float(e["scroll"])))
    scrolls.sort(key=lambda x: (x[0], x[1]))
    # beat -> last scroll at or before beat
    s_beats = []
    for b, _idx, v in scrolls:
        if s_beats and s_beats[-1][0] == b:
            s_beats[-1] = (b, v)
        else:
            s_beats.append((b, v))
    s_bvals = [x[0] for x in s_beats]

    def scroll_at(b):
        i = bisect.bisect_right(s_bvals, b) - 1
        return s_beats[i][1] if i >= 0 else 1.0

    # points where effective speed can change: every BPM anchor + every scroll effect
    pts = set(a[0] for a in anchors)
    pts.update(s_bvals)
    speed_events = []
    last_v = None
    for b in sorted(pts):
        _, bpm = beat_time(anchors, b)
        sc = scroll_at(b)
        v = sc * bpm / base_bpm if use_bpm else sc
        if last_v is None or abs(v - last_v) > 1e-9:
            t, _ = beat_time(anchors, b)
            speed_events.append((max(0.0, t + off), v))
            last_v = v
    if not speed_events or speed_events[0][0] > 0:
        first_v = speed_events[0][1] if speed_events else 1.0
        speed_events.insert(0, (0.0, first_v))

    name = args.name or song.get("title") or "Unknown"
    composer = args.composer or song.get("artist") or "Unknown"
    charter = args.chart or meta.get("creator") or "Unknown"
    lv = args.lv or "0"
    diff = args.difficulty or "3"

    out = []
    out.append("&name:%s" % name)
    out.append("&composer:%s" % composer)
    out.append("&chart:%s" % charter)
    out.append("&lv:%s" % lv)
    out.append("&difficulty:%s" % diff)
    if args.music:
        out.append("&music:%s" % args.music)
    if args.plot:
        out.append("&plot:%s" % args.plot)
    for t, v in speed_events:
        out.append("SPEED,%.4f,%.6g" % (t, v))
    for n in notes:
        if len(n) == 3:
            out.append("%.3f,%.3f,%d" % (n[0], n[1], n[2]))
        else:
            out.append("%.3f,%d" % (n[0], n[1]))
    stats = {
        "notes": len(notes), "holds": sum(1 for n in notes if len(n) == 3),
        "speed_events": len(speed_events), "offset_ms": offset_ms,
        "base_bpm": base_bpm, "neg_speed": sum(1 for _, v in speed_events if v < 0),
        "zero_speed": sum(1 for _, v in speed_events if v == 0),
        "min_speed": min(v for _, v in speed_events), "max_speed": max(v for _, v in speed_events),
    }
    return "\n".join(out) + "\n", stats


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("input")
    ap.add_argument("-o", "--output")
    ap.add_argument("--name"); ap.add_argument("--composer"); ap.add_argument("--chart")
    ap.add_argument("--lv"); ap.add_argument("--difficulty")
    ap.add_argument("--music", default="test"); ap.add_argument("--plot")
    ap.add_argument("--offset", type=float, default=None,
                    help="override BGM offset in ms (positive delays audio; notes are moved earlier)")
    ap.add_argument("--no-offset", action="store_true", help="ignore BGM offset")
    ap.add_argument("--no-bpm-scale", action="store_true",
                    help="emit raw Malody scroll as SPEED instead of scroll * BPM / first_BPM")
    a = ap.parse_args()
    d = parse_mc(a.input)
    text, st = convert(d, a)
    out = a.output or os.path.splitext(a.input)[0] + ".lwmc.txt"
    with io.open(out, "w", encoding="utf-8", newline="\r\n") as f:
        f.write(text)
    print("%s: %d notes (%d holds), %d speed events (neg %d, zero %d, min %.4g, max %.4g), offset %+g ms, base BPM %g" % (
        out, st["notes"], st["holds"], st["speed_events"], st["neg_speed"], st["zero_speed"],
        st["min_speed"], st["max_speed"], st["offset_ms"], st["base_bpm"]))


if __name__ == "__main__":
    main()
