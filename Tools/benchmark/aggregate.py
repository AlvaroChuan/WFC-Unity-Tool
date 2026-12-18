#!/usr/bin/env python3
"""Offline aggregation of WFC benchmark results (design 001: statistics happen outside Unity, from the raw CSV).

Usage:
    python Tools/benchmark/aggregate.py BenchmarkResults/<experiment> [more experiment folders...] [-o out.csv]
        [--bootstrap 10000] [--seed 1]

Reads runs.csv (+ tiles.csv and tile_counts.csv when present) of each folder, drops warm-up and Unsupported rows, and
writes one row per configuration (tileset, X, Y, Z, variant; plus its family, ADR-012) with:
    runs, skipped (ADR-009 early stop; counted as unsuccessful), success_rate, first_attempt_rate,
    median / q1 / q3 / 95 % bootstrap CI of the median of total_ms over successful runs,
    median attempts, local retries and contradictions over executed (non-skipped) runs,
    JSD between the observed tile distribution and the normalised tile weights (floor/ceiling tiles excluded).
Only the Python standard library is used.
"""
import argparse
import csv
import math
import os
import random
import statistics
from collections import defaultdict


def quantile(sorted_values, q):
    """Linear interpolation between order statistics (type 7, same as ResultWriter.Quantile and NumPy)."""
    h = (len(sorted_values) - 1) * q
    lo = math.floor(h)
    hi = min(lo + 1, len(sorted_values) - 1)
    return sorted_values[lo] + (h - lo) * (sorted_values[hi] - sorted_values[lo])


def bootstrap_median_ci(values, resamples, rng, alpha=0.05):
    if len(values) < 2:
        return (float("nan"), float("nan"))
    medians = sorted(statistics.median(rng.choices(values, k=len(values))) for _ in range(resamples))
    return quantile(medians, alpha / 2), quantile(medians, 1 - alpha / 2)


def jensen_shannon(p, q):
    """JSD in bits between two distributions given as dicts tile -> probability."""
    keys = set(p) | set(q)
    m = {k: 0.5 * (p.get(k, 0.0) + q.get(k, 0.0)) for k in keys}

    def kl(a):
        return sum(a[k] * math.log2(a[k] / m[k]) for k in a if a[k] > 0)

    return 0.5 * kl(p) + 0.5 * kl(q)


def read_csv(path):
    with open(path, newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("folders", nargs="+")
    ap.add_argument("-o", "--output", default="aggregate.csv")
    ap.add_argument("--bootstrap", type=int, default=10000)
    ap.add_argument("--seed", type=int, default=1)
    args = ap.parse_args()
    rng = random.Random(args.seed)

    groups = defaultdict(list)          # config -> run rows
    weights = {}                         # tileset -> {tile: weight} (floor/ceiling excluded)
    counts = defaultdict(lambda: defaultdict(int))  # config -> tile -> count (measured successful runs)
    family = {}                          # variant -> family (ADR-012; runs.csv before the family column: "")

    for folder in args.folders:
        runs = read_csv(os.path.join(folder, "runs.csv"))
        by_id = {}
        for r in runs:
            if r["warmup"] == "1" or r["status"] == "Unsupported":
                continue
            key = (r["tileset"], int(r["x"]), int(r["y"]), int(r["z"]), r["variant"])
            groups[key].append(r)
            if r.get("family"):
                family[r["variant"]] = r["family"]
            if r["success"] == "1":
                by_id[(folder, r["run_id"])] = key

        tiles_path = os.path.join(folder, "tiles.csv")
        if os.path.exists(tiles_path):
            for t in read_csv(tiles_path):
                if t["is_floor"] == "1" or t["is_ceiling"] == "1":
                    continue
                weights.setdefault(t["tileset"], {})[int(t["tile"])] = float(t["weight"])

        counts_path = os.path.join(folder, "tile_counts.csv")
        if os.path.exists(counts_path):
            for c in read_csv(counts_path):
                key = by_id.get((folder, c["run_id"]))
                if key is not None:
                    counts[key][int(c["tile"])] += int(c["count"])

    columns = ["tileset", "x", "y", "z", "cells", "family", "variant", "runs", "skipped", "success_rate", "first_attempt_rate",
               "median_total_ms", "q1_total_ms", "q3_total_ms", "ci95_low_ms", "ci95_high_ms",
               "median_attempts", "median_local_retries", "median_contradictions", "tile_jsd_bits"]
    with open(args.output, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(columns)
        for key in sorted(groups):
            rows = groups[key]
            ok = sorted(float(r["total_ms"]) for r in rows if r["success"] == "1")
            n = len(rows)
            lo, hi = bootstrap_median_ci(ok, args.bootstrap, rng) if ok else (float("nan"), float("nan"))

            jsd = ""
            wt = weights.get(key[0])
            obs = {t: c for t, c in counts.get(key, {}).items() if wt is not None and t in wt}
            if wt and obs and sum(wt.values()) > 0:
                tw, to = sum(wt.values()), sum(obs.values())
                jsd = jensen_shannon({t: c / to for t, c in obs.items()}, {t: v / tw for t, v in wt.items()})

            executed = [r for r in rows if r["status"] != "Skipped"]

            def med(col):
                return statistics.median(float(r[col]) for r in executed) if executed else ""

            w.writerow([*key[:4], key[1] * key[2] * key[3], family.get(key[4], ""), key[4], n, n - len(executed),
                        sum(r["success"] == "1" for r in rows) / n,
                        sum(r["first_attempt_success"] == "1" for r in rows) / n,
                        quantile(ok, 0.5) if ok else "", quantile(ok, 0.25) if ok else "", quantile(ok, 0.75) if ok else "",
                        lo if ok else "", hi if ok else "",
                        med("attempts"), med("local_retries"), med("contradictions"), jsd])
    print(f"{len(groups)} configurations -> {args.output}")


if __name__ == "__main__":
    main()
