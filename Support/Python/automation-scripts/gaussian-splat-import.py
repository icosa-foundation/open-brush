"""Record Angel and the robot as separate splats using native controller input."""

import math

from automation_sections import reveal_result

REFERENCE_MESH = "SketchControls/ReferencePanel(Clone)_Advanced/Mesh"


def motion(hand, points, seconds, *, attachment="root", rotation=None, end_rotation=None, label=None):
    step = {"op": "move", "hand": hand, "attachment": attachment, "points": points, "seconds": seconds}
    if rotation is not None:
        step["rotation"] = rotation
        step["endRotation"] = end_rotation if end_rotation is not None else rotation
    if label is not None:
        step["label"] = label
    return step


def grip(hand="brush", held=True):
    return {"op": "input", "hand": hand, "buttons": ["Grip"] if held else []}


def wait(seconds=0.3):
    return {"op": "wait", "seconds": seconds}


def turn_scene(start, end, before, after, label):
    return [
        motion("brush", [start], 0.75, attachment="grip", rotation=before), wait(),
        grip(), wait(),
        motion("brush", [start, end], 1.35, attachment="grip",
               rotation=before, end_rotation=after, label=label),
        wait(), grip(held=False), wait(0.6),
    ]


def two_hand_move(start_left, start_right, end_left, end_right, seconds, label):
    move = motion("wand", [start_left, end_left], seconds, label=label)
    move["parallel"] = motion("brush", [start_right, end_right], seconds)
    return [
        motion("wand", [start_left], 0.75),
        motion("brush", [start_right], 0.75), wait(),
        grip(), wait(), grip("wand"), wait(),
        move, wait(), grip(held=False), grip("wand", False), wait(0.5),
    ]


def select_model(slot, subject, warm):
    if not 1 <= slot <= 9:
        raise ValueError("Model slots are numbered 1 to 9")
    tile = {"path": f"{REFERENCE_MESH}/Tabs/ReferencePanelTabModel/ReferencePanelIconModel{slot}"}
    return [
        *([] if warm else [
            {"op": "click", "target": tile, "label": f"Load {subject}"}, wait(1.5),
        ]),
        {"op": "click", "target": tile, "label": f"Import {subject}"}, wait(1.2),
    ]


EYE_POSITION_METRES = (-0.247038, 1.525, 0.474740)
EYE_YAW = 120


def body_point(world_units):
    """Translate a scene-space point into the eye-level shot's body frame."""
    x, y, z = (value / 10 - origin for value, origin in zip(world_units, EYE_POSITION_METRES))
    yaw = math.radians(EYE_YAW)
    cosine, sine = math.cos(yaw), math.sin(yaw)
    return cosine * x - sine * z, y, sine * x + cosine * z


def import_angel(slot, warm):
    models = {"path": f"{REFERENCE_MESH}/LibraryButtons/ReferencePanelLibrayButtonModel"}
    turn = turn_scene([0.12, -0.16, 0.32], [0.13, -0.16, 0.32],
                      [-45, -45, 0], [15, -45, 0], "Turn Angel upright")
    center = turn_scene([0.12, -0.16, 0.32], [-0.04, -0.12, 0.35],
                        [-15, -45, 0], [-21.7755, -41.0237, -12.5381],
                        "Center Angel for the two-handed resize")
    return [
        {"op": "assert", "panel": "Reference", "panelOpen": True},
        {"op": "click", "target": models}, wait(0.5),
        *select_model(slot, "Angel", warm),
        *turn, *turn, *turn, *center,
        *reveal_result(seconds=1.0),
    ]


def scale_angel():
    # Widen both grips around the statue's position to keep it within reach.
    x, y, z = 0.0300869, -0.208513, 0.3147449
    scale = two_hand_move([x - 0.04, y, z], [x + 0.04, y, z],
                          [x - 0.248, y, z], [x + 0.248, y, z], 1.5,
                          "Enlarge Angel with both hands")
    pin = [
        motion("brush", [[0.07, -0.16, 0.32]], 0.75, attachment="grip"), wait(),
        grip(), wait(), {"op": "input", "trigger": True, "label": "Pin Angel in place"}, wait(),
        {"op": "input", "trigger": False}, wait(), grip(held=False), wait(),
    ]
    return [*scale, *scale, *pin]


def place_robot():
    x, y, z = body_point((1.317111, 15.12632, 3.676343))
    target_x, target_y, target_z = body_point((0.15, 14.3, 4.33))
    placement = two_hand_move(
        [x - 0.055, y, z], [x + 0.055, y, z],
        [target_x - 0.0175, target_y + 0.006, target_z],
        [target_x + 0.0175, target_y - 0.006, target_z],
        1.65, "Size and place the robot beside Angel",
    )
    return [*placement, {"op": "rest", "hand": "wand"}, *reveal_result(seconds=2.8)]


def build_plan(args):
    shot = args.parameters.get("shot", "import")
    loaded = args.parameters.get("loaded", "false")
    if loaded not in ("true", "false"):
        raise ValueError("loaded must be true or false")

    if shot == "import":
        steps = import_angel(int(args.parameters.get("scene_slot", "2")), loaded == "true")
    elif shot == "scale":
        steps = scale_angel()
    elif shot == "robot":
        steps = [
            {"op": "assert", "panel": "Reference", "panelOpen": True},
            *select_model(int(args.parameters.get("robot_slot", "6")), "the robot", loaded == "true"),
            {"op": "rest", "hand": "wand"}, *reveal_result(seconds=1.3),
        ]
    elif shot == "place":
        steps = place_robot()
    else:
        raise ValueError("shot must be import, scale, robot, or place")

    return {
        "version": 1,
        "name": f"Gaussian splat import demo - {shot}",
        "resetPanels": False,
        "framing": {"enabled": False, "rotation": [1 if shot == "place" else 14, 0, 0]},
        "steps": steps,
    }
