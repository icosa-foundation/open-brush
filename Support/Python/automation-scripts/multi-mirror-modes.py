"""Draw the same gesture in one configured Multi-Mirror mode."""

from automation_sections import apply_path, prepare_brush, reveal_result, sample_cubic


MODES = {
    "simple": ("Simple mirror", "SinglePlane", 2, [90, 0, 0]),
    "helical": ("Helical symmetry", "MultiMirror", 8, [90, 0, 0]),
    "line": ("Line symmetry", "MultiMirror", 6, [0, 0, 90]),
    "space": ("Three-dimensional space group", "MultiMirror", 8, [20, 25, 0]),
}


def build_plan(args):
    mode = args.parameters.get("mode", "simple")
    if mode not in MODES:
        raise ValueError(f"Unknown mirror mode {mode!r}. Choose from {', '.join(MODES)}.")
    label, symmetry, copies, rotation = MODES[mode]
    center = [0.07, -0.22, 0.51]
    gesture = sample_cubic(((0.12, -0.25, 0.53), (0.23, -0.23, 0.53),
                            (0.15, -0.15, 0.54), (0.11, -0.20, 0.52)))
    return {
        "version": 1,
        "name": label,
        "framing": {"enabled": False, "rotation": [20, 0, 0]},
        "prepare": [
            {"op": "drawing"},
            prepare_brush(args.brush or "Icing", size=0.009),
            {"op": "color", "colorRgb": [0.12, 0.70, 0.95]},
            {"op": "symmetry", "symmetry": symmetry, "points": [center], "rotation": rotation},
        ],
        "steps": [
            *apply_path(gesture, label=f"Draw using {label.lower()}", seconds=2.0),
            {"op": "assert", "visibleStrokeCountDelta": copies},
            *reveal_result(seconds=2.0),
        ],
    }
