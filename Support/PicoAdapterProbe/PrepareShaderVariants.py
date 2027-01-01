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
        target = output / f"Probe_{path.name}"
        target.write_text("\n\n".join(json.dumps(obj, indent=4) for obj in derived), encoding="utf-8")
