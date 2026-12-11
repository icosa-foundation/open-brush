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


def position_mallard():
    # Widget grabs use the pointer tip. Touch the exposed wing face before
    # squeezing the grip so the duck becomes the Voxel tool's edit target.
    finish = cell(4, 4.45, 4)
    start = [finish[0] - 0.045, finish[1], finish[2]]
    grip = {"hand": "brush", "attachment": "tip", "rotation": [20, -15, 0]}
    return [
        {"op": "move", **grip, "points": [start], "seconds": 0.5},
        {"op": "wait", "seconds": 0.32},
        {"op": "input", "buttons": ["Grip"]},
        {"op": "wait", "seconds": 0.22},
        {"op": "move", **grip, "points": [start, finish], "seconds": 0.65,
         "label": "Grab and position the imported mallard"},
        {"op": "wait", "seconds": 0.18}, {"op": "input", "buttons": []},
    ]


def finish_bill():
    return [
        *gesture([(10, 3, 5), (10, 2, 5), (10, 1, 5), (11, 1, 5), (11, 2, 5), (11, 3, 5)],
                 "Extend the mallard's bill", 2.1),
        *cycle((11, 3, 5)),
        *gesture([(11, 3, 5), (11, 3, 5)], "Round the corner with Erase", 0.75),
    ]


def build_plan(args):
    part = args.parameters.get("part", "all")
    if part not in ("all", "bill", "wing", "reveal"):
        raise ValueError(f"Unknown voxel demo part: {part}")
    reveal = [
        {"op": "view", "points": [[0.31, -0.075, 0.09]], "rotation": [22, -36, 0], "seconds": 2.6},
        {"op": "wait", "seconds": 1.6},
    ]
    plan = {
        "version": 1,
        "name": "Finish a voxel mallard",
        "resetPanels": part in ("all", "bill"),
        "framing": {"enabled": False, "rotation": [24, 0, 0]},
        "panelPosition": [-0.22, -0.065, 0.41],
        "prepare": [],
        "steps": [],
    }
    if part == "reveal":
        plan.update(name="View the finished mallard", steps=reveal)
        return plan

    wing_color = [0.20, 0.57, 0.96]
    bill_color = [1.0, 203 / 255, 67 / 255]
    plan["prepare"] = [{"op": "color", "colorRgb": bill_color if part == "bill" else wing_color}]
    steps = plan["steps"]
    if part == "all":
        steps.extend(position_mallard())
    if part != "wing":
        steps.extend(open_panel("Labs"))
    steps.extend([
        {"op": "present", "target": {"tool": "VoxelTool"}, "seconds": 0.45},
        {"op": "click", "target": {"tool": "VoxelTool"}, "tool": "VoxelTool", "seconds": 0.40,
         "buttonPauseSeconds": 0.22},
    ])
    if part == "all":
        steps.append({"op": "view", "points": [[0.045, -0.025, 0.095]],
                      "rotation": [26, -5, 0], "seconds": 0.70})
        wing = [(3, 4, 4), (5, 4, 4), (5, 4, 3), (3, 4, 3)]
        steps.extend(gesture(wing, "Repaint the existing wing feathers", 1.65))
        steps.extend(cycle(wing[-1]))
        steps.append({"op": "color", "colorRgb": bill_color})
    if part == "wing":
        steps.extend(cycle((4, 4, 4)))
        steps.extend(gesture([(3, 4, 4), (4, 4, 4), (5, 4, 4)], "Paint the wing stripe", 1.45))
    else:
        steps.extend(finish_bill())
    steps.extend([{"op": "rest", "seconds": 0.45}, {"op": "rest", "hand": "wand", "seconds": 0.45}])
    steps.extend(reveal if part == "all" else [{"op": "wait", "seconds": 1.7}])
    return plan
