"""Record the sections of the combined Reshape tutorial using the native tray."""

from pathlib import Path
import runpy

from automation_sections import secondary_button


MODES = {
    "grab": ("grab", "Grab", [0.99, 0.51, 0.24]),
    "repel": ("push", "Repel", [0.21, 0.84, 0.66]),
    "attract": ("push", "Attract", [0.21, 0.84, 0.66]),
    "smooth": ("smooth", "Smooth", [0.87, 0.43, 0.86]),
    "planarize": ("flatten", "Planarize", [0.98, 0.76, 0.21]),
    "plane": ("flatten", "Planarize – plane influence", [0.98, 0.76, 0.21]),
}


def build_plan(args):
    mode = args.parameters.get("mode", "grab")
    source, label, color = MODES[mode]
    # Reuse the same control points and geometry checks as the individual examples.
    scenario = runpy.run_path(str(Path(__file__).with_name(f"reshape-{source}.py")))
    plan = scenario["build_plan"](args)
    for prep in plan["prepare"]:
        if prep["op"] == "stroke":
            prep["colorRgb"] = color
    steps = plan["steps"]
    # Save the inspection orbit for the final plane-influence take.
    if mode == "planarize":
        end = next(i for i, s in enumerate(steps) if s.get("op") == "assert" and "stroke" in s)
        steps = steps[: end + 1] + [{"op": "rest", "seconds": 0.55}, {"op": "wait", "seconds": 1.0}]
    if mode in ("attract", "plane"):
        index = next(i for i, s in enumerate(steps) if s["op"] == "move")
        steps[index:index] = secondary_button(
            [0.15, -0.16, 0.41],
            attachment="tool",
            tool="ReshapeTool",
            before_seconds=0.15,
            after_seconds=0.35,
        )
    for step in steps:
        if step["op"] in ("present", "click", "rest"):
            step["seconds"] = 0.45
    plan.update(name=label, steps=steps)
    return plan
