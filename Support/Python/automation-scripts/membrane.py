"""Draw four differently finished wings in four separate quadrants."""

import math

from automation_sections import apply_path, prepare_brush, reveal_result, select_control


WINGS = {
    "MatteMembrane": (-1, 1, (0.95, 0.28, 0.32)),
    "ShinyMembrane": (1, 1, (1.0, 0.69, 0.14)),
    "DiamondMembrane": (-1, -1, (0.36, 0.82, 0.68)),
    "OutlinedMembrane": (1, -1, (0.76, 0.36, 0.90)),
}


def wing_plan(brush):
    side, vertical, color = WINGS[brush]
    points = []
    for i in range(121):
        angle = 2 * math.pi * i / 120
        distance = (1 - math.cos(angle)) / 2
        width = 0.050 if vertical == 1 else 0.043
        points.append(
            [
                0.078 + side * (0.048 + 0.151 * distance + width * math.sin(angle)),
                -0.23 + vertical * (0.040 + 0.104 * distance - width * math.sin(angle)),
                0.45 + 0.012 * math.sin(2 * angle),
            ]
        )
    controls = select_control({"brush": brush})
    for step in controls:
        step["seconds"] = 0.42
    return {
        "version": 1,
        "name": f"Draw the {brush} wing",
        "panelPosition": [-0.22, -0.075, 0.38],
        "framing": {"enabled": False, "rotation": [24, 0, 0]},
        "prepare": [
            {"op": "drawing"},
            prepare_brush(palette_brush=brush),
            {"op": "color", "colorRgb": color},
        ],
        "steps": [
            *controls,
            *apply_path(
                points,
                label=f"Draw {brush}",
                seconds=2.55,
                attachment="tip",
                rotation=(25, -40, -8),
                lower_wand=False,
                approach_seconds=0.4,
                contact_pause=0.12,
                inspect_pause=0.2,
            ),
            {"op": "assert", "strokeCountDelta": 1},
            *reveal_result(0.95),
        ],
    }


def build_plan(args):
    if "brush" in args.parameters:
        return wing_plan(args.parameters["brush"])
    plan = wing_plan("MatteMembrane")
    steps = []
    for count, brush in enumerate(WINGS, start=1):
        wing = wing_plan(brush)
        steps.append({"op": "color", "colorRgb": WINGS[brush][2]})
        for step in wing["steps"]:
            if step["op"] == "click":
                step.update(buttonPauseSeconds=0.20, brush=brush)
            if step["op"] == "assert":
                step["strokeCountDelta"] = count
            steps.append(step)
    plan.update(name="Four Membrane brush finishes", steps=steps)
    return plan
