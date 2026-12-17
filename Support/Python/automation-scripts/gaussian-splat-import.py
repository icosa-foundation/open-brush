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


def turn_scene(start, end, before, after, label, *, attachment="grip"):
    return [
        motion("brush", [start], 0.75, attachment=attachment, rotation=before), wait(),
        grip(), wait(),
        motion("brush", [start, end], 1.35, attachment=attachment,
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
            {"op": "click", "target": tile, "seconds": 0.60, "buttonPauseSeconds": 0.23, "label": f"Load {subject}"}, wait(1.5),
        ]),
        {"op": "click", "target": tile, "seconds": 0.60, "buttonPauseSeconds": 0.23, "label": f"Import {subject}"}, wait(1.2),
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


def scale_angel(center=(0.0300869, -0.208513, 0.3147449), pin_position=(0.07, -0.16, 0.32)):
    # Widen both grips around the statue's position to keep it within reach.
    x, y, z = center
    scale = two_hand_move([x - 0.04, y, z], [x + 0.04, y, z],
                          [x - 0.248, y, z], [x + 0.248, y, z], 1.5,
                          "Enlarge Angel with both hands")
    pin = [
        motion("brush", [pin_position], 0.75, attachment="grip"), wait(),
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


def continuous_demo(scene_slot, robot_slot, warm):
    models = {"path": f"{REFERENCE_MESH}/LibraryButtons/ReferencePanelLibrayButtonModel"}
    add_layer = {"path": "SketchControls/LayersPanel(Clone)_Advanced/Mesh/PanelButton_Add"}
    library_toggle = {"path": "SketchControls/ExtraPanel(Clone)_Advanced/Mesh/Local Media Library"}

    # The Model buttons spawn widgets at the pointing hand. These grip poses are
    # calibrated for the left-offset Media Library and the documented body pose.
    grab = [-0.027, -0.077, 0.383]
    center = [0.035, -0.202, 0.375]
    first_turn = turn_scene(grab, grab, [-52, -48, -45], [35, -75, 5], "Turn Angel")
    second_turn = turn_scene(grab, center, [-52, -48, -45], [20.238, -97.306, -1.177],
                             "Finish turning Angel toward the viewer")

    x, y, z = 0.00182, -0.13891, 0.36323
    tx, ty, tz = -0.074, -0.2135, 0.326
    placement = two_hand_move(
        [x - 0.055, y, z], [x + 0.055, y, z],
        [tx - 0.0175, ty + 0.006, tz], [tx + 0.0175, ty - 0.006, tz],
        1.8, "Place the robot by Angel",
    )
    return [
        {"op": "assert", "panel": "Reference", "panelOpen": True},
        {"op": "rest", "hand": "wand", "seconds": 0.55},
        motion("brush", [[0.25, -0.32, 0.24]], 0.55),
        {"op": "view", "points": [[-0.21, 0.085, 0.135]], "rotation": [28, 23, 0],
         "seconds": 0.8, "label": "Look at the Media Library"},
        {"op": "wait", "seconds": 0.55, "startCapture": True},
        {"op": "click", "target": models, "seconds": 0.7}, wait(0.7),
        *select_model(scene_slot, "Angel", warm),
        {"op": "view", "points": [[0, 0, 0]], "rotation": [13, 0, 0],
         "seconds": 1.1, "label": "Follow Angel into the scene"},
        *first_turn, *second_turn,
        *scale_angel(center, pin_position=[0.075, -0.202, 0.375]),
        {"op": "present", "target": add_layer, "seconds": 0.62},
        {"op": "click", "target": add_layer, "seconds": 0.48, "label": "Add a layer for the robot"},
        wait(0.38), {"op": "rest", "hand": "wand", "seconds": 0.52},
        *select_model(robot_slot, "the robot", warm),
        {"op": "present", "target": library_toggle, "seconds": 0.7},
        {"op": "click", "target": library_toggle, "seconds": 0.5, "label": "Close the Media Library"},
        {"op": "rest", "hand": "wand", "seconds": 0.6},
        {"op": "view", "points": [[-0.024, -0.095, 0.115]], "rotation": [12, 14, 0],
         "seconds": 2.4, "label": "Move into the front view"},
        *placement,
        {"op": "rest", "hand": "wand", "seconds": 0.55},
        *turn_scene([tx, ty, tz], [tx, ty, tz], [-15, 35, 0], [-46.131, -65.988, -0.113],
                    "Face the robot toward the viewer", attachment="root"),
        {"op": "rest", "hand": "brush", "seconds": 0.6}, wait(2.4),
    ]


def build_plan(args):
    shot = args.parameters.get("shot", "continuous")
    loaded = args.parameters.get("loaded", "false")
    if loaded not in ("true", "false"):
        raise ValueError("loaded must be true or false")

    if shot == "continuous":
        steps = continuous_demo(int(args.parameters.get("scene_slot", "2")),
                                int(args.parameters.get("robot_slot", "6")), loaded == "true")
    elif shot == "import":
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
        raise ValueError("shot must be continuous, import, scale, robot, or place")

    return {
        "version": 1,
        "name": f"Gaussian splat import demo - {shot}",
        "speed": 1.12 if shot == "continuous" else 1,
        "resetPanels": False,
        "panelPosition": [-0.085, -0.13, 0.36] if shot == "continuous" else [-0.06, -0.04, 0.34],
        "framing": {"enabled": False, "rotation": [{"place": 1, "continuous": 13}.get(shot, 14), 0, 0]},
        "steps": steps,
    }
