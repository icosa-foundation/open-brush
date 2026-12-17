"""Move from the authored camera path to the media it exported, in one continuous shot."""


def build_plan(args):
    end_z = 0.05 if args.parameters.get("result") == "video" else -0.10
    return {
        "version": 1,
        "name": "Camera path and exported result",
        "resetPanels": False,
        "framing": {"enabled": False, "rotation": [21, 4, 0]},
        "steps": [
            {"op": "rest", "seconds": 0.45},
            {"op": "rest", "hand": "wand", "seconds": 0.45},
            {"op": "wait", "seconds": 2.1},
            {
                "op": "view",
                "points": [[0.13, -0.03, -0.04]],
                "rotation": [20, -4, 0],
                "seconds": 2.1,
            },
            {"op": "wait", "seconds": 1.1},
            {"op": "view", "points": [[0.66, -0.15, end_z]], "rotation": [7, 4, 0], "seconds": 3.1},
            {"op": "wait", "seconds": 5.0},
        ],
    }
