"""Film a visible Multi Mirror tab and its pattern in a clean sketch per take."""

import math

from automation_sections import apply_path, prepare_brush, reveal_result, sample_cubic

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


def build_plan(args):
    mode = args.parameters.get("mode", "line")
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
        "name": f"Multi Mirror – {label}",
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
