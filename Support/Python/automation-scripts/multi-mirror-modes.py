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
        angle = math.radians(50)
        gesture = [
            [
                center[0] + 0.022 * t,
                center[1] + 0.052 * math.cos(angle * t),
                center[2] + 0.052 * math.sin(angle * t),
            ]
            for t in (i / 64 for i in range(65))
        ]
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
            prepare_brush("Icing", size=0.007),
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
    center = [0.04, -0.245, 0.46]
    # Tip the common axis towards the viewer. The circle reads as a circle
    # in Point, and axial advance remains visible from the side in Line.
    rotation = [0, -39, -90]
    yaw = math.radians(-rotation[1])
    axis = [math.cos(yaw), 0, math.sin(yaw)]
    radial = [-axis[2], 0, axis[0]]
    plan = example(modes[0])
    plan["prepare"][-1].update(points=[center], rotation=rotation)
    steps = plan["steps"][:2]
    for index, mode in enumerate(modes):
        label, button, color = MODES[mode]
        if index:
            steps.extend(undo_gesture())
            steps.append({"op": "assert", "visibleStrokeCountDelta": 0})
        steps.append({"op": "color", "colorRgb": color})
        if mode == "line":
            # The four real Next clicks take Screw to Screw + half-turns.
            for _ in range(4):
                steps.append({"op": "click", "target": {"path": POPUP + "Line Group Controls/Line Family Selector/Next"},
                              "seconds": 0.16, "buttonPauseSeconds": 0.12})
        else:
            steps.append({"op": "click", "target": {"path": POPUP + button},
                          "seconds": 0.48, "buttonPauseSeconds": 0.23, "label": f"Select {label}"})
        if mode in ("screw", "line"):
            gesture=[]
            for i in range(65):
                t = i / 64
                theta = math.radians(50) * t
                gesture.append([center[j] + axis[j] * 0.022 * t +
                                radial[j] * 0.055 * math.sin(theta) +
                                (0.055 * math.cos(theta) if j == 1 else 0) for j in range(3)])
        else:
            width = 0.052 if mode == "space" else 0.093
            gesture = sample_cubic([(center[0] + a * width, center[1] + b * width, center[2] + c * width)
                                    for a,b,c in ((0.18,0.12,0),(1.10,1.42,0.3),(1.45,-0.7,-0.3),(0.27,0.08,0))])
        steps.extend(apply_path(gesture, label=f"Draw with {label}", attachment="tip",
                                rotation=(25,-15,0), seconds=2.35, lower_wand=False,
                                approach_seconds=0.52, contact_pause=0.18, inspect_pause=0.42))
        steps.extend(reveal_result(1.15))
    plan.update(name="New Multi Mirror modes" if release else "All Multi Mirror modes", steps=steps)
    return plan
