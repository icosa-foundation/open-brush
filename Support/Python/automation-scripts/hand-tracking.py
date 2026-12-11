"""Pinch to paint, then pinch with both hands to turn the sketch."""

from automation_sections import DEFAULT_CURVE, hand_gesture, prepare_brush, rotate_scene


def build_plan(args):
    if args.existing_stroke:
        raise ValueError("The hand-tracking demo draws a new stroke. Omit --existing-stroke.")

    brush = args.brush or "DuctTape"
    contact = {"attachment": "pinch", "rotation": [25, -28, 0]}
    return {
        "version": 1,
        "name": "Paint and turn a sketch with hand tracking",
        "inputMode": "hands",
        "framing": {"enabled": False, "rotation": [23, 7, 0]},
        "prepare": [
            {"op": "drawing"},
            prepare_brush(brush),
            {"op": "color", "colorRgb": [0.20, 0.75, 1.0]},
        ],
        "subjects": [
            {"name": "Stroke before and after the turn", "min": [-0.10, -0.34, 0.30],
             "max": [0.36, -0.09, 0.56]},
        ],
        "steps": [
            hand_gesture("open"),
            {"op": "move", "hand": "wand", "attachment": "palm", "points": [[-0.29, -0.34, 0.17]],
             "seconds": 0.55, "label": "Rest the panel hand beside the drawing"},
            {"op": "move", "label": "Reach to paint", "points": [DEFAULT_CURVE[0]],
             "seconds": 1.2, **contact},
            hand_gesture("pinch"),
            {"op": "move", "label": "Paint while pinching", "points": DEFAULT_CURVE,
             "curve": "bezier", "seconds": 2.4, **contact},
            hand_gesture("open"),
            {"op": "wait", "seconds": 0.6},
            {"op": "assert", "visibleStrokeCountDelta": 1},
            *rotate_scene(span=0.40, yaw_degrees=24, seconds=1.6, input_mode="hands"),
            {"op": "assert", "visibleStrokeCountDelta": 1},
        ],
    }
