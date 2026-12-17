"""Record the sections of the combined Reshape tutorial using the native tray."""

from pathlib import Path
import runpy

from automation_sections import apply_path, open_panel, prepare_stroke, secondary_button, select_tool


MODES = {
    "grab": ("grab", "Grab", [0.99, 0.51, 0.24]),
    "repel": ("push", "Repel", [0.21, 0.84, 0.66]),
    "attract": ("push", "Attract", [0.21, 0.84, 0.66]),
    "smooth": ("smooth", "Smooth", [0.87, 0.43, 0.86]),
    "planarize": ("flatten", "Planarize", [0.98, 0.76, 0.21]),
    "plane": ("flatten", "Planarize Ã¢â‚¬â€œ plane influence", [0.98, 0.76, 0.21]),
}


def individual(args, mode):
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

def build_plan(args):
    if "mode" in args.parameters:
        return individual(args, args.parameters["mode"])
    from math import sin, pi
    # Three colour-coded subjects are present from the first frame. Each
    # operation keeps a native stroke handle for its geometry assertion.
    t = [i / 96 for i in range(97)]
    x = [-0.075 + 0.32 * u for u in t]
    top = [[a, -0.122, 0.42] for a in x]
    middle = [[a,-0.26 + 0.04*sin(pi*u) + 0.012*sin(28*pi*u),0.43 + 0.011*sin(22*pi*u)]
              for a,u in zip(x,t)]
    bottom = [[a,-0.365+0.016*sin(4*pi*u),0.40+0.04*sin(6*pi*u)] for a,u in zip(x,t)]
    steps = [*open_panel("Labs"), *select_tool("ReshapeTool", subtool="Grab")]
    def apply(name, subject, path, seconds, minimum, *, toggle=False, sample=None, direction=None):
        if toggle:
            steps.extend(secondary_button([0.12,-0.19,0.42], attachment="tool",tool="ReshapeTool",
                                          before_seconds=0.16,after_seconds=0.30))
        steps.extend(apply_path(path,label=name,tool="ReshapeTool",attachment="tool",
                                rotation=(25,-12,0) if subject == "lower" else None,
                                rotation_constraint="forward" if subject == "lower" else "full",
                                seconds=seconds,lower_wand=False,
                                approach_seconds=0.55,contact_pause=0.16,inspect_pause=0.5))
        check = {"op": "assert", "stroke": subject, "minimumMovementMeters": minimum, "strokeCountDelta": 0}
        if sample is not None:
            check["movementPointT"] = sample
        if direction is not None:
            check["movementDirection"] = direction
        steps.append(check)
    def change(mode):
        steps.append({"op":"click","target":{"subtool":mode},"subtool":mode,"seconds":0.48})
    # Work left to right and preserve each bend for comparison.
    apply("Grab", "upper", [[x[12], -0.122, 0.42], [x[12], -0.061, 0.42]], 1.8, 0.030, sample=12/96)
    change("Push")
    for name, index, sign in (("Repel", 48, 1), ("Attract", 84, -1)):
        apply(name, "upper", [[x[index], -0.149, 0.42]], 0.45, 0.009,
              toggle=name == "Attract", sample=index/96, direction=[0, sign, 0])
    change("Smooth")
    apply("Smooth","middle",[[a,-0.26+0.04*sin(pi*u),0.43] for a,u in zip(x,t)],3.3,0.003)
    change("Flatten")
    def plane_segment(first, last):
        return [[x[first], -0.365, 0.40], [x[last], -0.365, 0.40]]
    apply("Planarize", "lower", plane_segment(0, 34), 1.8, 0.008, sample=24/96)
    apply("Planarize with plane influence", "lower", plane_segment(62, 96), 1.8, 0.008,
          toggle=True, sample=72/96)
    steps.extend([{"op":"rest","seconds":0.65},
                  {"op":"view","points":[[0.12,-0.08,0.06]],"rotation":[24,-6,0],"seconds":1.6},
                  {"op":"wait","seconds":1.5}])
    for step in steps:
        if step["op"] == "click":step.update(seconds=0.45,buttonPauseSeconds=0.23)
        if step["op"] == "present":step["seconds"]=0.48
    return {"version":1,"name":"Reshape existing strokes","framing":{"enabled":False,"rotation":[25,0,0]},
            "panelPosition":[-0.20,-0.065,0.40],
            "prepare":[{"op":"drawing"},prepare_stroke("upper",points=top,brush="Icing",size=0.009,color=MODES["grab"][2]),
                       prepare_stroke("middle",points=middle,brush="Icing",size=0.009,color=MODES["smooth"][2]),
                       prepare_stroke("lower",points=bottom,brush="Icing",size=0.009,color=MODES["plane"][2]),
                       {"op":"tool","tool":"ReshapeTool","radiusMeters":0.061,"subtool":"Push"}],"steps":steps}
