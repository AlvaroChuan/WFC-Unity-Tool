#!/usr/bin/env python3
"""Summarise a chunk-suite ahead-of-time run (design 002/003): worlds.csv -> one row per (tileset, world, method, strategy).

Usage: python Tools/benchmark/chunk_summary.py BenchmarkResults/<ChunkSuite_aot_...> [-o out.csv] [--by-method]
Medians over measured (non-warm-up) worlds. wave1 = batch 1 = free chunks: the clean throughput number (ADR-013
second-wave chunks are mostly unsatisfiable and return at once, which inflates whole-world chunks/s).
For multi-pass blocks (design 003) wave 1 is only the first batch of pass 1: compare strategies on whole-world chunks/s
(median_chunks_per_s), which is honest for both (multi-pass never returns early). Runs before the rename (2026-12-18)
call the strategy LayeredBlocks.
--by-method also prints, per world size, the median over tilesets of whole-world and wave-1 chunks/s per method+strategy.
Older worlds.csv files without a strategy column count as NeighbourEdges.
Standard library only.
"""
import argparse
import csv
import os
import statistics
from collections import defaultdict


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("folder")
    ap.add_argument("-o", "--output")
    ap.add_argument("--by-method", action="store_true")
    a = ap.parse_args()
    rows = list(csv.DictReader(open(os.path.join(a.folder, "worlds.csv"), encoding="utf-8")))
    groups = defaultdict(list)
    skipped = {}
    for r in rows:
        if r["warmup"] == "1":
            continue
        key = (r["tileset"], int(r["world_x"]), int(r["world_z"]), r["family"], r["method"], r.get("strategy") or "NeighbourEdges")
        if r["status"] != "Done":
            skipped[key] = r["status"]
            continue
        groups[key].append(r)

    def med(rs, col):
        return statistics.median(float(x[col]) for x in rs)

    def med_opt(rs, col):
        vals = [float(x[col]) for x in rs if x.get(col)]
        return round(statistics.median(vals), 3) if vals else ""

    cols = ["tileset", "world", "chunks", "family", "method", "strategy", "worlds", "median_total_ms", "median_main_thread_ms",
            "median_chunks_per_s", "median_wave1_ms", "median_wave1_chunks_per_s", "median_failed", "median_unsatisfiable",
            "seams_valid_all", "median_blocks_failed", "median_background_columns", "median_redo_factor"]
    out = []
    for key in sorted(groups):
        rs = groups[key]
        out.append([key[0], f"{key[1]}x{key[2]}", key[1] * key[2], key[3], key[4], key[5], len(rs),
                    round(med(rs, "total_ms"), 2), round(med(rs, "main_thread_ms"), 2), round(med(rs, "chunks_per_s"), 1),
                    round(med(rs, "wave1_ms"), 2), round(med(rs, "wave1_chunks_per_s"), 1), med(rs, "failed"), med(rs, "unsatisfiable"),
                    all(x["seams_valid"] == "1" for x in rs), med_opt(rs, "blocks_failed"), med_opt(rs, "background_columns"),
                    med_opt(rs, "redo_factor")])
    target = a.output or os.path.join(a.folder, "chunk_summary.csv")
    with open(target, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(cols)
        w.writerows(out)
    print(f"{len(out)} configurations -> {target}; skipped: {len(skipped)}")

    if a.by_method:
        for title, col in (("whole-world chunks/s", 9), ("wave-1 chunks/s", 11)):
            by = defaultdict(list)
            for row in out:
                by[(row[1], f"{row[4]} [{row[5]}]")].append(row[col])
            worlds = sorted({k[0] for k in by}, key=lambda s: int(s.split("x")[0]))
            methods = sorted({k[1] for k in by})
            print(f"{title}, median over tilesets of per-tileset medians")
            print("method [strategy]".ljust(58) + "".join(w.rjust(10) for w in worlds))
            for m in methods:
                print(m.ljust(58) + "".join((f"{statistics.median(by[(w, m)]):.0f}" if (w, m) in by else "-").rjust(10) for w in worlds))


if __name__ == "__main__":
    main()
