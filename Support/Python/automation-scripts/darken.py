"""Build progressively deeper shadows with six overlapping Darken strokes."""

import math

from automation_sections import (
    apply_path,
    prepare_brush,
    prepare_stroke,
    reveal_result,
    select_control,
)


def build_plan(args):
    colors = [
        (0.96, 0.24, 0.30),
        (1.0, 0.53, 0.13),
        (1.0, 0.84, 0.25),
        (0.25, 0.81, 0.57),
        (0.23, 0.62, 0.94),
        (0.79, 0.42, 0.90),
    ]
    bands = [
        prepare_stroke(
            f"ribbon-{i}",
            brush="DuctTape",
            size=0.065,
            color=color,
            points=[[x, -0.355 + j * 0.003, 0.465 + 0.003 * math.sin(j / 15)] for j in range(76)],
        )
        for i, (x, color) in enumerate(zip([-0.104, -0.042, 0.020, 0.082, 0.144, 0.206], colors))
    ]
    steps = select_control({"brush": "Dark"})
    for item in steps:
        item["seconds"] = 0.45
    steps[-1]["buttonPauseSeconds"] = 0.20
    steps.append({"op": "view", "points": [[0.04, -0.09, 0.14]],
                  "rotation": [26, 0, 0], "seconds": 0.9})
    for i in range(6):
        # Three crossing pairs leave single, double and repeated shadows visible.
        left, right = -0.12, 0.225
        slope = 0.060 if i % 2 == 0 else -0.060
        offset = (-0.036, 0.0, 0.0)[i // 2]
        path = []
        for j in range(73):
            t = j / 72
            path.append(
                [left + (right - left) * t, -0.24 + offset + slope * (2 * t - 1), 0.445 - i * 0.005]
            )
        if i % 2:
            path.reverse()
        steps += apply_path(
            path,
            label=f"Darken pass {i + 1}",
            attachment="tip",
            rotation=(25, -20, 0),
            seconds=1.55,
            padding=0.035,
            lower_wand=i == 0,
            approach_seconds=0.38,
            contact_pause=0.12,
            inspect_pause=0.23,
        )
        steps.append({"op": "assert", "strokeCountDelta": i + 1})
    return {
        "version": 1,
        "name": "Layer six Darken strokes",
        "framing": {"enabled": False, "rotation": [26, 0, 0]},
        "prepare": [
            {"op": "drawing"},
            *bands,
            prepare_brush("DuctTape", size=0.095, palette_brush="Dark"),
            {"op": "color", "colorRgb": [0.59, 0.59, 0.59]},
        ],
        "steps": [*steps, *reveal_result(1.8)],
    }
