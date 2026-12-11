"""Frame a luminous sketch for comparison at different URP bloom settings."""

from math import cos, pi, sin

from automation_sections import prepare_brush, prepare_stroke


def ring(center, width, height, tilt):
    points = []
    for index in range(129):
        angle = 2 * pi * index / 128
        x, y = width * cos(angle), height * sin(angle)
        points.append([center[0] + x * cos(tilt) - y * sin(tilt),
                       center[1] + x * sin(tilt) + y * cos(tilt),
                       center[2] + 0.025 * sin(angle)])
    return points


def build_plan(args):
    center = [0.08, -0.23, 0.48]
    rings = [
        prepare_stroke(f"orbit-{index}", brush=args.brush or "Light", size=0.009,
                       color=color, points=ring(center, 0.147, 0.056, tilt))
        for index, (tilt, color) in enumerate([
            (-0.85, [0.17, 0.83, 1.0]), (0.15, [1.0, 0.26, 0.10]),
            (1.20, [0.77, 0.19, 1.0]),
        ])
    ]
    return {
        "version": 1,
        "name": "Compare bloom on light strokes in URP",
        "framing": {"enabled": False, "rotation": [20, 0, 0]},
        "prepare": [{"op": "drawing"}, prepare_brush(size=0.009),
                    *([] if args.existing_stroke else rings)],
        "steps": [{"op": "bloom", "value": 0}, {"op": "rest", "seconds": 0.5},
                  {"op": "rest", "hand": "wand", "seconds": 0.5},
                  {"op": "view", "points": [[0.045, -0.085, 0.15]], "rotation": [24, 5, 0],
                   "seconds": 1.5},
                  {"op": "wait", "seconds": 2.6},
                  {"op": "bloom", "value": 1}, {"op": "wait", "seconds": 3.2},
                  {"op": "bloom", "value": 0}, {"op": "wait", "seconds": 1.3},
                  {"op": "bloom", "value": 1}, {"op": "wait", "seconds": 2.4}],
    }
