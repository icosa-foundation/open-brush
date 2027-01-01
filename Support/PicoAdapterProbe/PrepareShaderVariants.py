"""Generate disposable Shader Graph controls for the isolated Unity adapter probe."""
import json
import sys
from pathlib import Path


def read_graph(path):
    source = path.read_text(encoding="utf-8-sig").strip()
    decoder = json.JSONDecoder()
    objects = []
    while source:
        obj, end = decoder.raw_decode(source)
        objects.append(obj)
        source = source[end:].lstrip()
    return objects


def variant(objects):
    graph = objects[0]
    by_id = {obj["m_ObjectId"]: obj for obj in objects}
    nodes = {ref["m_Id"]: by_id[ref["m_Id"]] for ref in graph["m_Nodes"]}
    inputs = {}
    for edge in graph["m_Edges"]:
        target = edge["m_InputSlot"]
        inputs[target["m_Node"]["m_Id"], target["m_SlotId"]] = edge["m_OutputSlot"]

    bypass = {}
    for key, node in nodes.items():
        name = node.get("m_Name", "")
        if name == "Brush Scripting":
            bypass[key] = -1174405119
        elif name in ("FireAudioTex (Custom Function)", "ElectricityAudioPosition (Custom Function)",
                      "ElectricityAudioColor (Custom Function)"):
            bypass[key] = 0
        elif name == "BrushTime (Custom Function)":
            node["m_Type"] = "UnityEditor.ShaderGraph.TimeNode"
            node["m_Name"] = "Time"

    for edge in graph["m_Edges"]:
        source = edge["m_OutputSlot"]
        while source["m_Node"]["m_Id"] in bypass:
            key = source["m_Node"]["m_Id"]
            source = inputs[key, bypass[key]]
        edge["m_OutputSlot"] = source

    # Only remove the VertexID interpolator used by Brush Scripting.
    blocks = graph["m_VertexContext"]["m_Blocks"]
    for ref in blocks.copy():
        block = nodes[ref["m_Id"]]
        if (block["m_Name"] == "VertexDescription.CustomInterpolator" and
                by_id[block["m_Slots"][0]["m_Id"]]["m_DisplayName"] == "VertexID"):
            blocks.remove(ref)
    live = {ref["m_Id"] for ref in blocks + graph["m_FragmentContext"]["m_Blocks"]}
    while True:
        before = len(live)
        for edge in graph["m_Edges"]:
            if edge["m_InputSlot"]["m_Node"]["m_Id"] in live:
                live.add(edge["m_OutputSlot"]["m_Node"]["m_Id"])
        if len(live) == before:
            break
    graph["m_Nodes"] = [ref for ref in graph["m_Nodes"] if ref["m_Id"] in live]
    graph["m_Edges"] = [edge for edge in graph["m_Edges"]
                        if edge["m_InputSlot"]["m_Node"]["m_Id"] in live]
    return [obj for obj in objects if obj["m_ObjectId"] not in nodes or obj["m_ObjectId"] in live]


def packed_offset(objects):
    """Isolate XYZ using centered UV1.xy and UV2.x with bounded movement."""
    by_id = {obj["m_ObjectId"]: obj for obj in objects}
    function = next(obj for obj in objects if obj.get("m_FunctionName") == "displacement")
    uv1, uv2 = [obj for obj in objects if obj.get("m_OutputChannel") == 1][:2]
    uv2["m_OutputChannel"] = 2
    for ref, name in zip(function["m_Slots"], ("first", "second")):
        slot = by_id[ref["m_Id"]]
        slot.update(m_Type="UnityEditor.ShaderGraph.Vector2MaterialSlot",
                    m_DisplayName=name, m_ShaderOutputName=name,
                    m_DefaultValue=dict(x=0, y=0), m_Value=dict(x=0, y=0))
    edges = objects[0]["m_Edges"]
    for edge in edges:
        target = edge["m_InputSlot"]
        if target["m_Node"]["m_Id"] == function["m_ObjectId"]:
            uv = (uv1, uv2)[target["m_SlotId"]]
            edge["m_OutputSlot"] = {"m_Node": {"m_Id": uv["m_ObjectId"]}, "m_SlotId": 0}
    # Feed the offset directly to the final position add, retaining the original position.
    body = "disp = (float3(first.x, first.y, second.x) - float3(0.5, 0.5, 0.5)) * 0.1;"
    return specialize_electricity(objects, body,
                                  skip_bloom=True, offset_only=True)


def specialize_electricity(objects, body, skip_bloom=False, offset_only=False):
    """Exercise the live vertex path with fixed fragment tint and a test displacement."""
    graph = objects[0]
    by_id = {obj["m_ObjectId"]: obj for obj in objects}
    edges = graph["m_Edges"]
    for edge in edges.copy():
        source = by_id[edge["m_OutputSlot"]["m_Node"]["m_Id"]]
        if skip_bloom and source.get("m_Name") == "bloomColor":
            color = next(obj for obj in objects if obj.get("m_Name") == "Vertex Color")
            edge["m_OutputSlot"] = {"m_Node": {"m_Id": color["m_ObjectId"]}, "m_SlotId": 0}
        if source.get("m_Name") != "Branch":
            continue
        target = by_id[edge["m_InputSlot"]["m_Node"]["m_Id"]]
        if target["m_Name"] == "Add":
            if offset_only:
                other = next(e for e in edges if e["m_InputSlot"]["m_Node"]["m_Id"] == target["m_ObjectId"]
                             and e["m_InputSlot"]["m_SlotId"] == 1)
                function = next(obj for obj in objects if obj.get("m_FunctionName") == "displacement")
                other["m_OutputSlot"] = {"m_Node": {"m_Id": function["m_ObjectId"]}, "m_SlotId": 2}
            # The false input reconstructs the live ribbon instead of using baked vertices.
            edge["m_OutputSlot"] = next(e["m_OutputSlot"] for e in edges
                                        if e["m_InputSlot"]["m_Node"]["m_Id"] == source["m_ObjectId"]
                                        and e["m_InputSlot"]["m_SlotId"] == (1 if offset_only else 2))
        elif target["m_Name"] == "Multiply":
            # Hold the optional bright stripe constant for this converter diagnostic.
            slot = next(by_id[s["m_Id"]] for s in target["m_Slots"] if by_id[s["m_Id"]]["m_Id"] == 0)
            slot["m_Value"] = dict(x=2.0, y=1.0, z=1.0, w=1.0)
            edges.remove(edge)
        else:
            raise ValueError("Unexpected Electricity branch")
    function = next(obj for obj in objects if obj.get("m_FunctionName") == "displacement")
    if body:
        function.update(m_SourceType=1, m_FunctionSource="", m_FunctionBody=body)
    return variant(objects)


def particle_control(objects, shaders):
    """Expand a center point into a moving view-facing quad in the vertex shader."""
    import copy
    import uuid

    graph = objects[0]
    function = next(obj for obj in objects if obj.get("m_FunctionName") == "displacement")
    template = next(obj for obj in objects if obj["m_ObjectId"] == function["m_Slots"][0]["m_Id"])
    for index, name, source, node_type, slot_type in (
            (3, "eye", "BlocksGem", "ViewDirectionNode", "Vector3"),
            (4, "seconds", "Fire", "TimeNode", "Vector1")):
        fixture = read_graph(next(shaders.rglob(f"{source}.shadergraph")))
        if name == "eye":
            node = next(obj for obj in fixture if obj["m_Type"].endswith(".ViewDirectionNode"))
            node["m_Space"] = 0  # object space
        else:
            node = next(obj for obj in fixture if obj.get("m_FunctionName") == "BrushTime")
            node.update(m_Type="UnityEditor.ShaderGraph.TimeNode", m_Name="Time")
        node["m_Group"] = {"m_Id": ""}
        objects.append(node)
        graph["m_Nodes"].append({"m_Id": node["m_ObjectId"]})
        for ref in node["m_Slots"]:
            objects.append(next(obj for obj in fixture if obj["m_ObjectId"] == ref["m_Id"]))
        slot = copy.deepcopy(template)
        value = dict(x=0, y=0, z=1) if name == "eye" else 0.0
        slot.update(m_ObjectId=uuid.uuid5(uuid.NAMESPACE_URL, f"ob-particle-{name}").hex,
                    m_Id=index, m_DisplayName=name, m_ShaderOutputName=name,
                    m_Type=f"UnityEditor.ShaderGraph.{slot_type}MaterialSlot",
                    m_Value=value, m_DefaultValue=value)
        objects.append(slot)
        function["m_Slots"].insert(-1, {"m_Id": slot["m_ObjectId"]})
        graph["m_Edges"].append({
            "m_OutputSlot": {"m_Node": {"m_Id": node["m_ObjectId"]}, "m_SlotId": 0},
            "m_InputSlot": {"m_Node": {"m_Id": function["m_ObjectId"]}, "m_SlotId": index}})
    function["m_FunctionBody"] = """float3 side = normalize(float3(eye.z, 0.0, 0.0 - eye.x));
float3 vertical = normalize(float3(0.0 - eye.y * side.z, eye.z * side.x - eye.x * side.z, eye.y * side.x));
float drift = sin(seconds * 3.0 + second.x * 6.28) * 0.025;
disp = side * ((first.x - 0.5) * 0.035) + vertical * ((first.y - 0.5) * 0.035 + drift);"""
    return objects


if __name__ == "__main__":
    project = Path(sys.argv[1])
    shaders = project / "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders"
    output = project / "Assets/ProbeVariants"
    output.mkdir(exist_ok=True)
    for path in sorted(shaders.rglob("*.shadergraph")):
        try:
            derived = variant(read_graph(path))
        except KeyError as error:
            raise ValueError(f"Unsupported graph layout in {path.name}") from error
        if path.stem == "Fire" and "--opaque-fire" in sys.argv[2:]:
            for obj in derived:
                if obj.get("m_Type", "").split(".")[-1] in ("BuiltInTarget", "UniversalTarget"):
                    obj.update(m_SurfaceType=0, m_AlphaMode=0)
        target = output / f"Probe_{path.name}"
        target.write_text("\n\n".join(json.dumps(obj, indent=4) for obj in derived), encoding="utf-8")
        if path.stem == "Electricity":
            for label, body in (("Live", None), ("Inline", "disp = sin(pos * 0.1) * 0.01;"),
                                ("Plain", "disp = sin(pos * 0.1) * 0.01;"), ("Packed", None)):
                control = (packed_offset(read_graph(path)) if label == "Packed" else
                           specialize_electricity(read_graph(path), body, skip_bloom=label == "Plain"))
                target = output / f"{label}_{path.name}"
                target.write_text("\n\n".join(json.dumps(obj, indent=4) for obj in control), encoding="utf-8")

            # An independent fragment color distinguishes graph binding from fallback
            # vertex color on both stock and RawMesh paths.
            objects = read_graph(path)
            block = next(x for x in objects if x.get("m_Name") == "SurfaceDescription.BaseColor")
            slot = next(x for x in objects if x["m_ObjectId"] == block["m_Slots"][0]["m_Id"])
            slot["m_Value"] = dict(x=0.0, y=1.0, z=0.0)
            objects[0]["m_Edges"] = [
                e for e in objects[0]["m_Edges"]
                if e["m_InputSlot"]["m_Node"]["m_Id"] != block["m_ObjectId"]]
            control = packed_offset(objects)
            target = output / "Control_Electricity.shadergraph"
            target.write_text("\n\n".join(json.dumps(obj, indent=4) for obj in control), encoding="utf-8")
            for obj in control:
                if obj.get("m_Type", "").split(".")[-1] in ("BuiltInTarget", "UniversalTarget"):
                    obj.update(m_SurfaceType=0, m_AlphaMode=0)
            target = output / "Opaque_Electricity.shadergraph"
            target.write_text("\n\n".join(json.dumps(obj, indent=4) for obj in control), encoding="utf-8")

            particle = particle_control(control, shaders)
            (output / "Probe_Particles.shadergraph").write_text(
                "\n\n".join(json.dumps(obj, indent=4) for obj in particle), encoding="utf-8")

        if path.stem == "UnlitVextexColorAdditive":
            for label, mode, opacity in (("Solid", 0, 1.0), ("Alpha", 0, 0.5),
                                         ("Add", 2, 1.0), ("AddHalf", 2, 0.5)):
                objects = read_graph(path)
                slots = {x["m_ObjectId"]: x for x in objects}
                for obj in objects:
                    if obj.get("m_Type", "").split(".")[-1] in ("BuiltInTarget", "UniversalTarget"):
                        obj.update(m_SurfaceType=1, m_AlphaMode=mode, m_RenderFace=0)
                    if obj.get("m_Name") not in ("SurfaceDescription.BaseColor", "SurfaceDescription.Alpha"):
                        continue
                    slot = slots[obj["m_Slots"][0]["m_Id"]]
                    slot["m_Value"] = opacity if obj["m_Name"].endswith("Alpha") else dict(x=1.0, y=0.0, z=0.0)
                    objects[0]["m_Edges"] = [e for e in objects[0]["m_Edges"]
                                             if e["m_InputSlot"]["m_Node"]["m_Id"] != obj["m_ObjectId"]]
                target = output / f"Blend_{label}.shadergraph"
                target.write_text("\n\n".join(json.dumps(obj, indent=4) for obj in variant(objects)),
                                  encoding="utf-8")
