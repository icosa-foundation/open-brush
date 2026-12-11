"""Draw four differently finished wings in four separate quadrants."""

import math

from automation_sections import apply_path, prepare_brush, select_control


WINGS = {
    "MatteMembrane": (-1, 1, (0.95, 0.28, 0.32)),
    "ShinyMembrane": (1, 1, (1.0, 0.69, 0.14)),
    "DiamondMembrane": (-1, -1, (0.36, 0.82, 0.68)),
    "OutlinedMembrane": (1, -1, (0.76, 0.36, 0.90)),
}


def folded_wing(brush):
    side, vertical, _ = WINGS[brush]
    width = 0.050 if vertical == 1 else 0.043
    points = []
    for i in range(121):
        angle = 2 * math.pi * i / 120
        distance = (1 - math.cos(angle)) / 2
        x = 0.078 + side * (0.048 + 0.151 * distance + width * math.sin(angle))
        y = -0.23 + vertical * (0.040 + 0.104 * distance - width * math.sin(angle))
        # Lift opposite edges towards the viewer to twist the membrane.
        # Displace along the viewing ray to preserve the gap between wings.
        z = 0.45 + 0.060 * math.sin(2 * angle) + 0.022 * math.sin(angle) - 0.045 * distance
        points.append([x * z / 0.45, y * z / 0.45, z])
    return points


def build_plan(args):
    brushes = [args.parameters["brush"]] if "brush" in args.parameters else list(WINGS)
    steps = []
    for count, brush in enumerate(brushes, start=1):
        steps.append({"op": "color", "colorRgb": WINGS[brush][2]})
        controls = select_control({"brush": brush}, present=count == 1)
        for step in controls:
            step["seconds"] = 0.42
            if step["op"] == "click":
                step.update(buttonPauseSeconds=0.20, brush=brush)
        steps.extend(controls)
        steps.extend(apply_path(
            folded_wing(brush), label=f"Draw {brush}", seconds=2.55,
            attachment="tip", lower_wand=False, approach_seconds=0.4,
            contact_pause=0.12, inspect_pause=0.12,
        ))
        steps.append({"op": "assert", "strokeCountDelta": count})

    steps.extend([
        {"op": "rest", "seconds": 0.4},
        {"op": "view", "points": [[0.15, -0.015, 0.02]], "rotation": [24, -18, 0], "seconds": 1.8},
        {"op": "wait", "seconds": 1.1},
    ])
    return {
        "version": 1,
        "name": "Four Membrane brush finishes" if len(brushes) > 1 else f"Draw the {brushes[0]} wing",
        "panelPosition": [-0.22, -0.075, 0.38],
        "framing": {"enabled": False, "rotation": [24, 0, 0]},
        "prepare": [
            {"op": "drawing"},
            prepare_brush(palette_brush=brushes[0]),
        ],
        "steps": steps,
    }
