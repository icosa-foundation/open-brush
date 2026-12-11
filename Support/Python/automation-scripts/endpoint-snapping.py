"""Enable endpoint snapping, then join three native straight-edge strokes into a triangle."""

from automation_sections import apply_path, open_panel, prepare_brush, reveal_result, select_control


def build_plan(args):
    a, b, c = [-0.055, -0.32, 0.43], [0.245, -0.32, 0.43], [0.095, -0.13, 0.43]
    near_b = [b[0] + 0.003, b[1] + 0.003, b[2]]
    near_c = [c[0] - 0.003, c[1] - 0.003, c[2]]
    near_a = [a[0] + 0.003, a[1] - 0.003, a[2]]
    toggle = "SketchControls/SnapSettingsPanel(Clone)_Advanced/Mesh/Stroke Snapping/Snap to Strokes"
    steps = [
        *open_panel("SnapSettings", via_more=False,
                    button_path="SketchControls/ExtraPanel(Clone)_Advanced/Mesh/SnapSettings"),
        *select_control({"path": toggle}),
        {"op": "assert", "endpointSnap": True},
        *select_control({"command": "StraightEdge"}),
        {"op": "assert", "straightEdge": True},
        {"op": "view", "points": [[0.075, -0.095, 0.12]], "rotation": [21, 4, 0], "seconds": 1.2},
    ]
    for i, (label, path, endpoints) in enumerate((
        ("Draw the first edge", [a, b], [a, b]),
        ("Snap to the previous endpoint", [near_b, c], [b, c]),
        ("Close the triangle with snapped endpoints", [near_c, near_a], [c, a]),
    )):
        steps.append({"op": "color", "colorRgb": [[1.0, 0.40, 0.24], [1.0, 0.78, 0.16], [0.28, 0.84, 0.68]][i]})
        steps += [*apply_path(path, label=label, attachment="tip", seconds=2.4,
                             lower_wand=i == 0, approach_seconds=1.2 if i == 0 else 0.25),
                  {"op": "assert", "lastStrokeEndpoints": endpoints, "endpointToleranceMeters": 0.001},
                  {"op": "wait", "seconds": 0.4}]
    return {
        "version": 1,
        "speed": 1.45,
        "name": "Connect straight edges with endpoint snapping",
        "panelPosition": [-0.12, -0.10, 0.40],
        "prepare": [{"op": "drawing"}, prepare_brush("Icing", size=0.012),
                    {"op": "color", "colorRgb": [1.0, 0.40, 0.24]}],
        "steps": [*steps, {"op": "assert", "strokeCountDelta": 3}, *reveal_result(seconds=2.0)],
    }
