"""Film a visible Multi Mirror tab and its pattern in a clean sketch per take."""

import math

from automation_sections import apply_path, prepare_brush, reveal_result, sample_cubic, undo_gesture

POPUP = (
    "SketchControls/AdvancedToolsPanel(Clone)_Advanced/Mesh/PopupWindow_MultimirrorOptions(Clone)/"
)
# The names on the five enabled mode tabs in the English UI.
MODES = {
    "simple": ("Simple", "Button Show Simple", (0.99, 0.42, 0.27)),
    "point": ("Point", "Button Show Point Symmetry", (1.0, 0.71, 0.18)),
    "wallpaper": ("Wallpaper", "Button Show Wallpaper Symmetry", (0.36, 0.83, 0.65)),
    "screw": ("Line", "Button Show Line Groups", (1.0, 0.39, 0.25)),
    "line": ("Line", "Button Show Line Groups", (0.91, 0.45, 0.82)),
    "space": ("Space", "Button Show Space Groups", (0.35, 0.87, 0.79)),
}


def line_gesture(center, yaw_degrees):
    # Draw out along the radius and curl back. Keep the mark narrow along
    # the axis so neighboring hooks stay separate as the copies turn.
    yaw = math.radians(yaw_degrees)
    axis_x, axis_z = math.cos(yaw), math.sin(yaw)
    controls = []
    for axial, height, tangent in ((0.006, 0.045, 0.018), (0.006, 0.119, 0.018),
                                   (0.010, 0.195, 0.019), (0.014, 0.130, 0.068)):
        controls.append([center[0] + axis_x * axial - axis_z * tangent,
                         center[1] + height,
                         center[2] + axis_z * axial + axis_x * tangent])
    return sample_cubic(controls)


def example(mode):
    label, button, color = MODES[mode]
    center = [0.085, -0.23, 0.51]
    rotation = [75, 0, 0]
    gesture = sample_cubic(
        ((0.11, -0.24, 0.49), (0.22, -0.14, 0.49), (0.21, -0.34, 0.46), (0.135, -0.23, 0.49))
    )
    if mode == "screw":
        # Local Y is the helix axis. Lay it across the image, tipped away in depth.
        center = [-0.05, -0.245, 0.49]
        rotation = [0, 0, -90]
        gesture = line_gesture(center, 0)
    elif mode == "line":
        # The Open Brush widget maps the package Z axis to local Y.
        center = [0.09, -0.25, 0.49]
        rotation = [0, 74, 12]
        gesture = sample_cubic(
            ((0.085, -0.21, 0.50), (0.12, -0.18, 0.53), (0.15, -0.24, 0.53), (0.105, -0.21, 0.50))
        )
    elif mode == "space":
        rotation = [21, 28, 9]
        gesture = sample_cubic(
            ((0.098, -0.23, 0.49), (0.14, -0.17, 0.52), (0.16, -0.23, 0.55), (0.11, -0.215, 0.50))
        )
    return {
        "version": 1,
        "name": f"Multi Mirror â€“ {label}",
        "framing": {"enabled": False, "rotation": [24, 0, 0]},
        "panelPosition": [-0.21, -0.065, 0.40],
        "prepare": [
            {"op": "drawing"},
            prepare_brush("Icing", size=0.013),
            {"op": "color", "colorRgb": color},
            {
                "op": "symmetry",
                "symmetry": "MultiMirror" if mode == "simple" else "SinglePlane",
                "points": [center],
                "rotation": rotation,
            },
        ],
        "steps": [
            {"op": "present", "target": {"command": "MultiMirror"}, "seconds": 0.42},
            {
                "op": "click",
                "target": {"command": "MultiMirror"},
                "longPress": True,
                "seconds": 0.42,
            },
            {
                "op": "click",
                "target": {"path": POPUP + button},
                "seconds": 0.42,
                "label": f"Select {label}",
            },
            {"op": "assert", "symmetry": "SinglePlane" if mode == "simple" else "MultiMirror"},
            *apply_path(
                gesture,
                label=f"Draw with {label}",
                attachment="tip",
                rotation=(25, -15, 0),
                seconds=2.3,
                lower_wand=False,
                approach_seconds=0.45,
                contact_pause=0.14,
                inspect_pause=0.35,
            ),
            *reveal_result(1.55),
        ],
    }


def build_plan(args):
    if "mode" in args.parameters:
        return example(args.parameters["mode"])
    release = args.parameters.get("edition") == "release"
    modes = ["screw", "line", "space"] if release else list(MODES)
    center = [0.105, -0.22, 0.47]
    # Tip the common axis towards the viewer. The circle reads as a circle
    # in Point, and axial advance remains visible from the side in Line.
    rotation = [0, -39, -90]
    plan = example(modes[0])
    plan["prepare"][-1].update(points=[center], rotation=rotation)
    steps = plan["steps"][:2]
    for index, mode in enumerate(modes):
        label, button, color = MODES[mode]
        if index:
            steps.extend(undo_gesture())
            steps.append({"op": "assert", "visibleStrokeCountDelta": 0})
        steps.append({"op": "color", "colorRgb": color})
        if mode == "screw" and index:
            steps.append({"op": "view", "points": [[0, 0, 0]],
                          "rotation": [24, 0, 0], "seconds": 0.8})
        if mode == "line":
            # The four real Next clicks take Screw to Screw + half-turns.
            for _ in range(4):
                steps.append({"op": "click", "target": {"path": POPUP + "Line Group Controls/Line Family Selector/Next"},
                              "seconds": 0.16, "buttonPauseSeconds": 0.12})
        else:
            steps.append({"op": "click", "target": {"path": POPUP + button},
                          "seconds": 0.48, "buttonPauseSeconds": 0.23, "label": f"Select {label}"})
        if mode == "wallpaper":
            # After selecting the tab, lean back to include the full lattice.
            steps.append({"op": "view", "points": [[0.015, -0.018, -0.11]],
                          "rotation": [24, 0, 0], "seconds": 0.8})
        if mode in ("screw", "line"):
            gesture = line_gesture(center, -rotation[1])
        else:
            width = {"simple": 0.205, "point": 0.165, "wallpaper": 0.140, "space": 0.105}[mode]
            gesture = sample_cubic([(center[0] + a * width, center[1] + b * width, center[2] + c * width)
                                    for a,b,c in ((0.12, 0.08, 0), (0.90, 1.70, 0.30), (1.45, -0.95, -0.30), (0.24, 0.04, 0))])
        steps.extend(apply_path(gesture, label=f"Draw with {label}", attachment="tip",
                                seconds=2.35, lower_wand=False,
                                approach_seconds=0.52, contact_pause=0.18, inspect_pause=0.42))
        steps.extend(reveal_result(1.15))
    plan.update(name="New Multi Mirror modes" if release else "All Multi Mirror modes", steps=steps)
    return plan
