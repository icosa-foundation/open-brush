"""Complete the bill and paint the wing on the staged Tutorial Mallard VOX fixture."""

import math

from automation_sections import apply_path, open_panel, secondary_button


# The 12 x 5 x 7 fixture is placed at (0.95, 14.3, 3.9) canvas units,
# at scale 0.25 with -24 degrees of yaw. The camera is at 1.65 metres.
def cell(x, y, z):
    yaw = math.radians(-24)
    dx, dz = (x - 6) * 0.025, (2 - y) * 0.025
    return [
        0.095 + dx * math.cos(yaw) + dz * math.sin(yaw),
        -0.22 + (z - 3) * 0.025,
        0.39 - dx * math.sin(yaw) + dz * math.cos(yaw),
    ]


def gesture(points, label, seconds):
    return apply_path(
        [cell(*p) for p in points],
        label=label,
        seconds=seconds,
        attachment="tool",
        tool="VoxelTool",
        rotation=(25, -15, 0),
        lower_wand=False,
        approach_seconds=0.42,
        contact_pause=0.22,
        inspect_pause=0.40,
    )


def cycle(point):
    return secondary_button(
        cell(*point),
        attachment="tool",
        rotation=(25, -15, 0),
        before_seconds=0.12,
        after_seconds=0.28,
    )


def section(part):
    if part == "reveal":
        return {
            "version": 1,
            "name": "View the finished mallard",
            "resetPanels": False,
            "framing": {"enabled": False, "rotation": [24, 0, 0]},
            "prepare": [],
            "steps": [
                {
                    "op": "view",
                    "points": [[0.31, -0.075, 0.09]],
                    "rotation": [22, -36, 0],
                    "seconds": 2.6,
                },
                {"op": "wait", "seconds": 1.6},
            ],
        }
    if part not in ("bill", "wing"):
        raise ValueError(f"Unknown voxel demo part: {part}")
    painting = part == "wing"
    if painting:
        steps = [
            {"op": "present", "target": {"tool": "VoxelTool"}, "seconds": 0.4},
            {"op": "click", "target": {"tool": "VoxelTool"}, "tool": "VoxelTool", "seconds": 0.48},
            *cycle((4, 4, 4)),
            *gesture([(3, 4, 4), (4, 4, 4), (5, 4, 4)], "Paint the wing stripe", 1.45),
        ]
        color = [0.20, 0.57, 0.96]
    else:
        steps = [
            *open_panel("Labs"),
            {"op": "present", "target": {"tool": "VoxelTool"}, "seconds": 0.4},
            {"op": "click", "target": {"tool": "VoxelTool"}, "tool": "VoxelTool", "seconds": 0.48},
            *gesture(
                [(9, 3, 5), (10, 3, 5), (10, 2, 5), (10, 1, 5), (11, 1, 5), (11, 2, 5), (11, 3, 5)],
                "Add the yellow bill",
                2.1,
            ),
            *cycle((11, 3, 5)),
            *gesture([(11, 3, 5), (11, 3, 5)], "Round the corner with Erase", 0.75),
        ]
        color = [1.0, 0.79, 0.25]
    steps += [
        {"op": "rest", "seconds": 0.5},
        {"op": "rest", "hand": "wand", "seconds": 0.45},
        {"op": "wait", "seconds": 1.7},
    ]
    return {
        "version": 1,
        "name": "Finish a voxel mallard",
        "resetPanels": not painting,
        "framing": {"enabled": False, "rotation": [24, 0, 0]},
        "panelPosition": [-0.22, -0.065, 0.41],
        "prepare": [{"op": "color", "colorRgb": color}],
        "steps": steps,
    }


def build_plan(args):
    if "part" in args.parameters:
        return section(args.parameters["part"])
    plan = section("bill")
    steps = plan["steps"]
    # The same active native tool continues from Erase to Paint.
    del steps[-3:]
    steps.append({"op": "color", "colorRgb": [0.20, 0.57, 0.96]})
    steps.extend(section("wing")["steps"][2:-1])
    steps.extend(section("reveal")["steps"])
    for step in steps:
        if step["op"] == "click":
            step.update(seconds=0.40, buttonPauseSeconds=0.22)
        if step["op"] == "present":
            step["seconds"] = 0.45
    return plan
