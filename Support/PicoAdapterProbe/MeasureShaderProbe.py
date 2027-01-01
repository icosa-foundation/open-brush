"""Show per-shot stroke position and extent for the five UV holds."""
import csv
from pathlib import Path
import re
import sys
from PIL import Image


def measure(file, green):
    with Image.open(file) as image:
        rgb = image.convert("RGB")
    pixels = rgb.get_flattened_data() if hasattr(rgb, "get_flattened_data") else rgb.getdata()
    points = [(i % rgb.width, i // rgb.width) for i, (r, g, b) in enumerate(pixels)
              if (g - max(r, b) > 55 if green else min(r, b) - g > 40 and abs(r - b) < 45)]
    if len(points) < 500:
        return "no clear stroke"
    # Quantile bounds limit the effect of sparse background highlights.
    x, y = (sorted(axis) for axis in zip(*points))
    trim = len(points) // 100
    return (f"pixels={len(points)} center=({sum(x)/len(x):.1f},{sum(y)/len(y):.1f}) "
            f"extent=({x[-1-trim]-x[trim]},{y[-1-trim]-y[trim]})")


def report(folder, green):
    log = (folder / "events.log").read_text()
    phases = [(float(t), phase) for t, phase in re.findall(r"([\d.]+) .*?uvPhase=(\d+)", log)]
    if [phase for _, phase in phases] != list("01230"):
        raise ValueError("Incomplete phase log")
    with (folder / "times.csv").open() as timings:
        rows = list(csv.DictReader(timings))
    for i, (start, phase) in enumerate(phases):
        end = phases[i+1][0] if i+1 < len(phases) else start + 1.5
        print(f"Phase {phase}")
        for row in rows:
            a, b = float(row["start"]), float(row["end"])
            if start <= (a+b)/2 < end:
                boundary = "*" if a < start + .05 or b > end else " "
                print(f"{boundary} {row['file']} {measure(folder / row['file'], green)}")
    print("* timing overlaps a transition or initial settling interval")


if __name__ == "__main__":
    report(Path(sys.argv[1]), "--green" in sys.argv[2:])
