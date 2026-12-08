"""Use the built-in Crop tool plugin to trim a group of strokes to a sphere."""

from automation_sections import (apply_path, open_panel, prepare_brush, prepare_script,
                                 prepare_stroke, reveal_result, sample_cubic, select_script,
                                 select_tool)


def build_plan(args):
    center = [0.10, -0.24, 0.44]
    colors = [[0.12, 0.70, 0.95], [0.95, 0.28, 0.14], [0.97, 0.77, 0.19]]
    curves = [
        ((-0.085, -0.30, 0.44), (0.02, -0.12, 0.44),
         (0.20, -0.12, 0.44), (0.285, -0.30, 0.44)),
        ((-0.085, -0.24, 0.44), (0.02, -0.38, 0.44),
         (0.20, -0.10, 0.44), (0.285, -0.24, 0.44)),
        ((-0.085, -0.18, 0.44), (0.02, -0.36, 0.44),
         (0.20, -0.36, 0.44), (0.285, -0.18, 0.44)),
    ]
    strokes = [
        prepare_stroke(f"ribbon-{index}", points=sample_cubic(curve),
                       brush=args.brush or "Icing", color=color, size=0.009)
        for index, (curve, color) in enumerate(zip(curves, colors))
    ]
    return {
        "version": 1,
        "name": "Crop existing strokes to a sphere",
        "prepare": [{"op": "drawing"}, prepare_brush(args.brush or "Icing", size=0.009),
                    prepare_script("Crop", category="ToolScript"), *strokes],
        "subjects": [{"name": "Uncropped ribbons",
                      "min": [-0.10, -0.35, 0.41], "max": [0.30, -0.13, 0.47]}],
        "steps": [
            {"op": "wait", "seconds": 1.5},
            *open_panel("Scripts", via_more=False, park=True),
            *select_script("Crop", category="ToolScript"),
            *select_tool("ScriptedTool"),
            *apply_path([center, [0.21, -0.24, 0.44]], label="Set the crop sphere radius",
                        rotation=(15, -15, 0), seconds=2.2, lower_wand=False,
                        before_release=[{"op": "wait", "seconds": 1.2}]),
            *reveal_result(seconds=3.0),
        ],
    }
