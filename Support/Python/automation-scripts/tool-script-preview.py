"""Hold, reshape and commit the real-brush previews of three tool scripts."""

from automation_sections import (
    apply_path,
    open_panel,
    prepare_brush,
    prepare_script,
    reveal_result,
    select_script,
    select_tool,
    undo_gesture,
)


TOOLS = {
    "Circle": (1.0, 0.45, 0.25),
    "SpiralSphere": (0.30, 0.85, 0.68),
    "TorusKnot": (0.89, 0.41, 0.81),
}


def preview(args, tool):
    color = TOOLS[tool]
    center = [0.105, -0.23, 0.45]
    gesture = [
        center,
        [0.16, -0.22, 0.45],
        [0.24, -0.20, 0.48],
        [0.178, -0.25, 0.41],
        [0.219, -0.21, 0.46],
    ]
    opened = args.parameters.get("panel") == "open"
    ui = [] if opened else open_panel("Scripts", via_more=False, park=True)
    ui += select_script(tool, category="ToolScript")
    ui += select_tool("ScriptedTool")
    for step in ui:
        if step["op"] in ("present", "click", "placePanel"):
            step["seconds"] = 0.48
    return {
        "version": 1,
        "name": f"Preview {tool} before committing",
        "resetPanels": not opened,
        "panelPosition": [-0.20, -0.06, 0.40],
        "framing": {"enabled": False, "rotation": [25, 0, 0]},
        "prepare": [
            {"op": "drawing"},
            prepare_brush(args.brush or "Icing", size=0.006),
            prepare_script(tool, category="ToolScript"),
            {"op": "color", "colorRgb": color},
        ],
        "steps": [
            *ui,
            *apply_path(
                gesture,
                label=f"Resize the live {tool} preview",
                attachment="tip",
                rotation=(15, -15, 0),
                seconds=3.75,
                lower_wand=False,
                approach_seconds=0.4,
                contact_pause=0.12,
                inspect_pause=0.22,
                before_release=[
                    {"op": "assert", "strokeCountDelta": 0},
                    {"op": "wait", "seconds": 0.55},
                ],
            ),
            {"op": "assert", "tool": "ScriptedTool", "strokeCountDelta": 1},
            *reveal_result(1.35),
        ],
    }


def build_plan(args):
    if "preset" in args.parameters:
        return preview(args, args.parameters["preset"])
    plan = preview(args, "Circle")
    steps = list(plan["steps"])
    for tool in ("SpiralSphere", "TorusKnot"):
        steps.extend(undo_gesture())
        steps.append({"op": "color", "colorRgb": TOOLS[tool]})
        steps.extend(select_script(tool, category="ToolScript"))
        section = preview(args, tool)["steps"]
        first_move = next(i for i, step in enumerate(section) if step.get("attachment") == "tip")
        # Undo hides a committed stroke but it remains in undo history. Verify
        # the number of visible strokes during the preview and after release.
        for step in section[first_move:]:
            if "strokeCountDelta" in step:
                step["visibleStrokeCountDelta"] = step.pop("strokeCountDelta")
            steps.append(step)
    for step in steps:
        if step["op"] == "click":
            step["buttonPauseSeconds"] = 0.20
        if step["op"] in ("selectScript", "present"):
            step["seconds"] = 0.40
    plan.update(name="Three live tool script previews", steps=steps)
    return plan
