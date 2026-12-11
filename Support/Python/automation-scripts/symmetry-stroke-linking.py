"""Change a linked mirror's settings, then move its widget to update existing strokes."""

from automation_sections import apply_path, prepare_brush, sample_cubic


POPUP = ("SketchControls/AdvancedToolsPanel(Clone)_Advanced/Mesh/"
         "PopupWindow_MultimirrorOptions(Clone)/")


def mirror_options():
    return [{"op": "present", "target": {"command": "MultiMirror"}, "seconds": 0.48},
            {"op": "click", "target": {"command": "MultiMirror"}, "longPress": True,
             "label": "Open symmetry options", "seconds": 0.34, "buttonPauseSeconds": 0.18}]


def click_control(selector, seconds, pause):
    return {"op": "click", "target": selector, "seconds": seconds, "buttonPauseSeconds": pause}


def build_plan(args):
    center = [0.08, -0.23, 0.44]
    wing = sample_cubic(((0.115, -0.32, 0.44), (0.29, -0.05, 0.44),
                         (0.28, -0.38, 0.44), (0.115, -0.32, 0.44)))
    second = sample_cubic(((0.27, -0.29, 0.45), (0.34, -0.26, 0.45),
                           (0.34, -0.16, 0.45), (0.27, -0.13, 0.45)))
    increment = {"path": POPUP + "Point Symmetry Controls/Slider PointSymmetryOrder/Cap/Increment"}
    contact = {"attachment": "tip", "rotation": [25, -15, 0]}
    return {
        "version": 1,
        "name": "Change a linked mirror and move its existing strokes",
        "framing": {"enabled": False, "rotation": [24, 0, 0]},
        "panelPosition": [-0.205, -0.075, 0.40],
        "prepare": [
            {"op": "drawing"},
            prepare_brush(args.brush or "Icing", size=0.009),
            {"op": "color", "colorRgb": [0.12, 0.95, 0.77]},
            {"op": "tool", "tool": "RepaintTool", "radiusMeters": 0.025},
            {"op": "symmetry", "symmetry": "SinglePlane", "points": [center],
             "rotation": [90, 0, 0]},
        ],
        "steps": [
            *mirror_options(),
            click_control({"command": "ToggleLinkedMirror"}, seconds=0.31, pause=0.16),
            *apply_path(wing, label="Draw linked mirror copies", seconds=2.02,
                        rotation=(25, -15, 0), approach_seconds=0.39,
                        contact_pause=0.08, inspect_pause=0.35, lower_wand=False),
            {"op": "assert", "visibleStrokeCountDelta": 2},
            click_control({"path": POPUP + "Button Show Point Symmetry"}, seconds=0.64, pause=0.40),
            {"op": "wait", "label": "Existing strokes follow the point symmetry setting", "seconds": 0.58},
            {"op": "assert", "symmetry": "MultiMirror", "visibleStrokeCountDelta": 6},
            click_control(increment, seconds=0.53, pause=0.40),
            {"op": "assert", "visibleStrokeCountDelta": 7},
            click_control(increment, seconds=0.16, pause=0.31),
            {"op": "assert", "visibleStrokeCountDelta": 8},
            {"op": "wait", "label": "See the eighth linked copy", "seconds": 0.66},
            click_control({"path": POPUP + "Button_ClosePopup"}, seconds=0.50, pause=0.34),
            {"op": "move", "points": [center], "seconds": 0.70, **contact},
            {"op": "wait", "seconds": 0.58},
            {"op": "input", "buttons": ["Grip"]},
            {"op": "wait", "seconds": 0.15},
            {"op": "move", "label": "Move and turn the linked mirror widget",
             "points": [center, [0.14, -0.18, 0.44]], "seconds": 2.21,
             "endRotation": [25, -15, 25], **contact},
            {"op": "input", "buttons": []},
            *apply_path(second, label="Draw another stroke with the mirror left in place",
                        seconds=2.04, rotation=(25, -15, 0), approach_seconds=0.56,
                        contact_pause=0.12, inspect_pause=0.10, lower_wand=False),
            {"op": "assert", "visibleStrokeCountDelta": 16},
            {"op": "present", "target": {"path": "SketchControls/ColorPickerPanel(Clone)_Advanced/Mesh/CustomColorPalette/Palette1"},
             "seconds": 0.22},
            {"op": "pickColor", "colorRgb": [0.95, 0.3, 0.12], "seconds": 0.22,
             "label": "Choose a contrasting warm color"},
            {"op": "present", "target": {"path": "SketchControls/AdvancedToolsPanel(Clone)_Advanced/Mesh/Button_Repaint"},
             "seconds": 0.25},
            {"op": "click", "target": {"path": "SketchControls/AdvancedToolsPanel(Clone)_Advanced/Mesh/Button_Repaint"},
             "seconds": 0.37, "buttonPauseSeconds": 0.23, "tool": "RepaintTool"},
            *apply_path(second[46:51], label="Recolor one stroke and its linked copies",
                        tool="RepaintTool", attachment="tool", seconds=0.5,
                        approach_seconds=0.80, contact_pause=0.15, inspect_pause=0.40,
                        lower_wand=False),
            {"op": "assert", "visibleStrokeCountDelta": 16},
            {"op": "rest", "seconds": 0.80},
            {"op": "wait", "seconds": 2.85},
        ],
    }
