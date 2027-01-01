"""Compile the five diagnostic materials with the Spatial Editor 6.3 Windows tools."""
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import zipfile


MATERIALS = ("Packed_Electricity", "Plain_Electricity", "Probe_Fire",
             "Probe_UnlitVextexColorAdditive", "Probe_UnlitTextureAdditiveCutoff")


def fix_export(source):
    """Repair only the known 6.3 exporter patterns in disposable USDA copies."""
    def length(match):
        # The exporter used the scalar output type for the input, swizzling XYZ to X.
        cast = re.escape(match[1])
        vector = re.search(rf'def Shader "{cast}"\s*\{{[^}}]*?float3 inputs:in.connect = <([^>]+)>', source)
        if not vector or "Swizzle" not in match[1]:
            raise ValueError(f"Unexpected length input {match[1]}")
        return f'ND_magnitude_vector3"\n                float3 inputs:in.connect = <{vector[1]}>'

    result = re.sub(r'ND_magnitude_float"\s*float inputs:in.connect = <.*/([^/.]+)\.outputs:out>',
                    length, source)
    if "ND_magnitude_float" in result:
        raise ValueError("Unrecognized scalar magnitude")
    # The vertex stage rejects UsdPrimvarReader. Preserve the index on a texcoord node.
    return re.sub(r'ND_UsdPrimvarReader_vector2"\s*string inputs:varname = "vertexUV([12])"',
                  r'ND_texcoord_vector2"\n                int inputs:index = \1', result)


def verify(bundle):
    # The packer can return success and emit just a scene for a failed shader.
    with zipfile.ZipFile(bundle) as archive:
        names = archive.namelist()
        compiled = [name for name in names if name.endswith(".shader.data")]
        graphs = [archive.read(name) for name in names if name.endswith(".shader_origin_mtlx.data")]
        for material in MATERIALS:
            graph = next((data for data in graphs if material.encode() in data), None)
            if not graph:
                raise ValueError(f"No compiled graph for {material}")
            if material == "Packed_Electricity":
                for index in (1, 2):
                    if f'name="index" type="integer" value="{index}"'.encode() not in graph:
                        raise ValueError(f"Lost UV{index}")
        if len(compiled) != len(MATERIALS) or not all(archive.read(f).startswith(b"MAT_VERS") for f in compiled):
            raise ValueError("Incomplete compiled shader payloads")
        print(f"[OBGraphProbe] Verified {len(compiled)} shader payloads in {bundle.name}")


def pack(project):
    binary = project / "AdapterProbe/SpatialAdapter/Tools~/SpatialBundle/win/spatialbundle.exe"
    output = project / "ShaderProbeOutput"
    log = project / "Logs/ShaderBundle.log"
    with tempfile.TemporaryDirectory(dir=project) as directory:
        work = Path(directory)
        inputs = work / "inputs"
        inputs.mkdir()
        for name in MATERIALS:
            source = (output / f"{name}.usda").read_text(encoding="utf-8-sig")
            (inputs / f"{name}.usda").write_text(fix_export(source), encoding="utf-8")
        bundle = work / "ShaderProbeFixed.bundle"
        with log.with_suffix(".stdout").open("wb") as stdout:
            subprocess.run([binary, "pack", "-s", inputs, "-o", bundle, "--formats", "usda",
                            "--force-build", "--recursive", "--texture-dir", inputs,
                            "--log-level", "warn", "--log-file", log],
                           cwd=binary.parent, check=True, stdout=stdout, stderr=subprocess.STDOUT)
        verify(bundle)
        bundle.replace(project / bundle.name)


if __name__ == "__main__":
    pack(Path(sys.argv[1]).resolve())
