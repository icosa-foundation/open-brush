"""Frame an EXR reference after it has been imported into the sketch."""

from automation_sections import reveal_result


def build_plan(args):
    return {
        "version": 1,
        "name": "Reveal the imported EXR reference",
        "framing": {"enabled": False, "rotation": [20, 0, 0]},
        "steps": reveal_result(seconds=5.0),
    }
