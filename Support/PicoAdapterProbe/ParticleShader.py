"""Windows-only diagnostic for PICO 6.3 vertex view direction. Requires Python 3.14."""
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import zipfile


def prepare(root):
    # Allow the packer to allocate the normal material and binding metadata.
    source, = root.rglob("*Probe_Particles*.usda")
    text = source.read_text(encoding="utf-8")
    token = "ND_realitykit_viewdirection_vector3"
    if token not in text and re.search(r'def Shader "ViewDirection[^"]+"\s*\{\s*uniform token info:id = "ND_position_vector3"', text):
        return  # Unity can pack the same graph twice during a build.
    if text.count(token) != 1:
        raise ValueError(f"Expected one view input in {source}")
    source.write_text(text.replace(token, "ND_position_vector3"), encoding="utf-8")


def compile_vertex(root, bundle, tools):
    if bundle.suffix != '.bundle':
        bundle = bundle.with_suffix('.bundle')
    with zipfile.ZipFile(bundle) as archive:
        entries = [(entry, archive.read(entry)) for entry in archive.infolist()]
    files = sorted((root / ".CacheData/MaterialCache").glob("*.mat"), key=lambda p: p.stat().st_mtime, reverse=True)
    for file in files:
        text = file.read_text(encoding="utf-8")
        if "vec3 displacement_eyeNode_" not in text:
            continue
        name = re.search(r"\bm_[a-f0-9]{16}\b", text)
        if not name:
            continue
        key = name.group().encode() + b"\0"
        matches = [i for i, (entry, data) in enumerate(entries)
                   if entry.filename.endswith(".shader.data") and key in data[:100]]
        if matches:
            break
    else:
        raise ValueError(f"No packaged particle shader for {len(files)} generated materials")
    index, = matches
    text, count = re.subn(r"(vec3 displacement_eyeNode_\w+ = )[^;]+;",
        r"\1normalize(inverse(mat3(getWorldFromModelMatrix())) * "
        r"(getWorldCameraPosition() - material.worldPosition.xyz));", text)
    if count != 1:
        raise ValueError(f"Expected one eye input, found {count}")
    with tempfile.TemporaryDirectory() as tmp:
        src = Path(tmp) / "Particles.mat"
        dst = src.with_suffix(".filamat")
        src.write_text(text, encoding="utf-8")
        compiler, = tools.rglob("matc.exe")
        subprocess.run([compiler, "-z", tools / "resources/shader_sdk.db", "-p", "mobile",
                        "-a", "vulkan", "-o", dst, src], check=True)
        shader = dst.read_bytes()
        if not shader.startswith(b"MAT_VERS") or key not in shader[:100]:
            raise ValueError("Compiled shader name changed")
        entries[index] = entries[index][0], shader
    staged = bundle.with_suffix(".tmp")
    with zipfile.ZipFile(staged, "w") as archive:
        for entry, data in entries:
            archive.writestr(entry, data)
    staged.replace(bundle)


if __name__ == "__main__":
    mode, folder, output, tool_dir = sys.argv[1:]
    if mode == "prepare":
        prepare(Path(folder))
    elif mode == "compile":
        compile_vertex(Path(folder), Path(output), Path(tool_dir))
    else:
        raise ValueError(mode)
