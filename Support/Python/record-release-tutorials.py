"""Record the release tutorials from a dedicated, open Unity checkout in Edit mode."""

import argparse
import hashlib
import json
import platform
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from automation_client import AutomationClient
from tutorial_camera_path import place_media, prepare_camera_export


ROOT = Path(__file__).resolve().parents[2]
RECORDER = ROOT / "Support/Python/record-procedural-tutorial.py"
# Output name, scenario name (when different) and authored parameters.
DEMOS = {
    name: (name, [])
    for name in (
        "angle-snapping",
        "endpoint-snapping",
        "grid-snapping",
        "tint",
        "hand-tracking",
        "new-symmetry-brush-plugins",
        "darken",
        "crop-existing-strokes",
        "membrane",
        "tool-script-preview",
        "voxel-tool",
        "bloom-rendering",
        "exr-image-import",
        "symmetry-stroke-linking",
        "multi-mirror-modes",
        "gaussian-splat-import",
        "video-rendering",
        "gaussian-camera-path-capture",
    )
}
DEMOS.update(
    {
        "video-rendering": ("camera-path-export", ["result=video"]),
        "gaussian-camera-path-capture": ("camera-path-export", []),
        "reshape": ("reshape-modes", []),
        "tint": ("tint", ["panel=open"]),
        "tool-script-preview": ("tool-script-preview", ["panel=open"]),
        "multi-mirror-modes-new": ("multi-mirror-modes", ["edition=release"]),
    }
)


def editor(command, *arguments):
    process = subprocess.run(
        ["unity", "command", command, "--project-path", str(ROOT), *arguments, "--format", "json"],
        capture_output=True,
        text=True,
    )
    try:
        message = json.loads(process.stdout)
    except ValueError as error:
        raise RuntimeError(
            f"Unity {command}: {(process.stderr or process.stdout).strip()[:600]}"
        ) from error
    result = (message.get("data") or {}).get("result")
    if process.returncode or not message.get("success"):
        details = result.get("errorDetails") if isinstance(result, dict) else None
        details = details or ", ".join(
            item.get("message", "") for item in message.get("errors", [])
        )
        raise RuntimeError(f"Unity {command}: {details}")
    return result


def evaluate(code):
    try:
        result = editor("eval", "--code", code)
    except RuntimeError as error:
        operation = code.strip().splitlines()[0][:100]
        raise RuntimeError(f"{operation}: {error}") from error
    if not isinstance(result, dict) or not result.get("success"):
        raise RuntimeError(f"Unity evaluation failed: {result}")
    return result.get("result")


def read_editor(code):
    # During a domain reload the Pipeline can temporarily lose the main thread.
    # Retry read-only queries; never replay actions such as importing a widget.
    deadline = time.monotonic() + 60
    while True:
        try:
            return evaluate(code)
        except RuntimeError as error:
            transient = any(
                text in str(error).lower()
                for text in (
                    "main thread operation timed out",
                    "no pipeline instance",
                    "compiling or reloading scripts",
                    "connection refused",
                    "connection reset",
                    "connection was forcibly closed",
                )
            )
            if not transient or time.monotonic() >= deadline:
                raise
            time.sleep(0.5)


def wait_for(predicate, description, timeout=120):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.35)
    raise TimeoutError(f"Timed out waiting for {description}")


def sha256(path):
    with path.open("rb") as data:
        return hashlib.file_digest(data, "sha256").hexdigest()


def copy_fixtures(profile, name, splats):
    (profile / "Open Brush.cfg").write_text(
        json.dumps({"Flags": {"SkipIntro": True}}), encoding="utf-8"
    )
    models = profile / "Media Library/Models"
    images = profile / "Media Library/Images"
    models.mkdir(parents=True)
    images.mkdir(parents=True)
    if name == "voxel-tool":
        shutil.copyfile(
            ROOT / "Support/Automation/Fixtures/Tutorial Mallard.vox",
            models / "Tutorial Mallard.vox",
        )
    if name == "exr-image-import":
        shutil.copyfile(
            ROOT / "Assets/Resources/Cubemaps/overhead_reflection.exr",
            images / "overhead_reflection.exr",
        )
    if name == "gaussian-splat-import":
        # Model buttons spawn at the tile position. Keep Angel and the robot on the
        # calibrated second and sixth tiles, independent of the default media library.
        models = models / "Tutorial"
        models.mkdir()
        for asset in (
            "Assets/Models/Andy/Andy.obj",
            "Assets/Models/InteriorDome.obj",
            "Assets/Environments/Space/MirrorBall.obj",
            "Assets/Models/Patrick/patrick_mesh.obj",
        ):
            shutil.copyfile(ROOT / asset, models / Path(asset).name)
        for filename, digest in SPLATS.items():
            path = splats / filename if splats else None
            if path is None or not path.is_file():
                raise FileNotFoundError(
                    f"Supply {filename} with --splats-dir, or use --without-splats"
                )
            if sha256(path) != digest:
                raise ValueError(f"{filename} does not match the reference fixture")
            shutil.copyfile(path, models / filename)


def start(profile, client):
    # The marker is required by the editor. Never attach to somebody else's running sketch.
    (profile / ".open-brush-tutorial").touch()
    evaluate(
        f"TiltBrush.ProceduralAutomationWindow.StartTutorialSession({json.dumps(str(profile))}); return true;"
    )

    def available():
        try:
            status = client.status()
        except (OSError, ValueError, RuntimeError):
            return False
        return (
            status.get("Mode") == "VirtualInput"
            and status.get("TutorialProfile")
            and Path(status["TutorialProfile"]) == profile
        )

    wait_for(available, "Virtual Input with the requested tutorial profile")
    wait_for(
        lambda: read_editor("return TiltBrush.App.CurrentState.ToString();") == "Standard",
        "the sketch to finish loading",
    )


def reset(client):
    wait_for(
        lambda: read_editor("return TiltBrush.App.CurrentState.ToString();") == "Standard",
        "a blank sketch",
    )
    client.command("automation.head", "0,1.65,0,0,0,0")
    evaluate(
        "TiltBrush.PanelManager.m_Instance.SetInIntroSketchbookMode(false); "
        "TiltBrush.PanelManager.m_Instance.ResetPanelsForAutomation(); "
        "TiltBrush.CustomColorPaletteStorage.m_Instance.Mode=TiltBrush.ColorPickerMode.HS_L_Polar; "
        "UnityEngine.Random.InitState(233); return true;"
    )


def setup(name, client, profile):
    if name in ("video-rendering", "gaussian-camera-path-capture"):
        prepare_camera_export(name, profile, client, evaluate, wait_for)
    if name == "gaussian-splat-import":
        return prepare_splats(client)
    if name == "tint":
        client.command("panel.open", "Labs,0.55,17.0,4.7")
    elif name == "tool-script-preview":
        client.command("panel.open", "Scripts,-1.55,15.5,4.75")
    elif name == "symmetry-stroke-linking":
        client.command("symmetry.pointfamily", "C6")
    elif name.startswith("multi-mirror-modes"):
        for key, value in (
            ("symmetry.pointfamily", "C6v"),
            ("symmetry.wallpapergroup", "p4g"),
            ("symmetry.wallpaperrepeats", "2,2"),
            ("symmetry.wallpaperscale", "0.63,0.63"),
            ("symmetry.linegroup", "1,1,14,0.39,50"),
            ("symmetry.spacegroup", "19,2,2,2,1.45"),
        ):
            client.command(key, value)
    elif name == "bloom-rendering":
        client.command("bloom.threshold", "0.5")
    elif name == "exr-image-import":
        client.command("image.import", "overhead_reflection.exr")
        place_media("Image", [(0.65, 14.2, 4.8, 3.4)], evaluate, wait_for)
    elif name == "voxel-tool":
        evaluate(
            "var tool=(TiltBrush.VoxelTool)TiltBrush.SketchSurfacePanel.m_Instance.GetToolOfType("
            "TiltBrush.BaseTool.ToolType.VoxelTool); tool.Mode=TiltBrush.VoxelTool.EditMode.Paint; return true;"
        )
        client.command("model.import", "Tutorial Mallard.vox")
        wait_for(
            lambda: evaluate(
                "return TiltBrush.WidgetManager.m_Instance.ActiveModelWidgets.Any("
                "w => w.WidgetScript.Model != null && w.WidgetScript.IsExternalVox);"
            ),
            "the mallard model to load",
        )
        for key, value in (
            ("model.scale", "0,0.25"),
            ("model.rotation", "0,0,-24,0"),
            ("model.position", "0,0.50,14.3,3.9"),
        ):
            client.command(key, value)


def prepare_splats(client):
    evaluate("""
        var catalog = TiltBrush.ModelCatalog.m_Instance;
        catalog.ChangeDirectory(System.IO.Path.Combine(catalog.HomeDirectory, "Tutorial"));
        return catalog.ItemCount;
    """)
    client.command("panel.open", "Reference,-1.35,15.3,5.15")
    evaluate("""
        var panels=TiltBrush.PanelManager.m_Instance;
        var layers=panels.GetPanelByType(TiltBrush.BasePanel.PanelType.LayersPanel);
        var brushes=panels.GetAllPanels().First(x=>x.m_Panel.name=="BrushesPanel(Clone)_Advanced").m_Panel;
        brushes.m_Fixed=false;
        panels.HidePanel(brushes.Type);
        layers.m_WandAttachAngle=120;
        layers.m_WandAttachYOffset=0;
        layers.m_WandAttachYOffset_Target=0;
        layers.m_WandAttachYOffset_Stable=0;
        layers.AttachToWand();
        return layers.m_Fixed;
    """)
    slots = []
    for parameter, filename in zip(("scene_slot", "robot_slot"), SPLATS):
        slot = int(
            evaluate(f"""
            var catalog=TiltBrush.ModelCatalog.m_Instance;
            return 1+System.Linq.Enumerable.Range(0,catalog.ItemCount).First(i=>
                System.IO.Path.GetFileName(catalog.GetModelAtIndex(i).RelativePath)=={json.dumps(filename)});
        """)
        )
        if not 1 <= slot <= 9:
            raise RuntimeError(f"{filename} must be on the first model page")
        # ModelButton invokes this same loader on its first click. Preload the assets
        # so disk I/O cannot change the recording length. The filmed click still spawns
        # the widget at the tile through the normal controller/UI path.
        evaluate(f"""
            var model=TiltBrush.ModelCatalog.m_Instance.GetModelAtIndex({slot}-1);
            TiltBrush.App.Instance.StartCoroutine(model.LoadFullyCoroutine("tutorial preview"));
            return true;
        """)
        wait_for(
            lambda: evaluate(
                f"return TiltBrush.ModelCatalog.m_Instance.GetModelAtIndex({slot}-1).m_Valid;"
            ),
            f"{filename} to load",
            timeout=180,
        )
        slots.append(f"{parameter}={slot}")
    return [*slots, "loaded=true"]


def release_encoder():
    directory = ROOT / "Support/ThirdParty/ffmpeg/bin"
    if sys.platform == "win32":
        return str(directory / "ffmpeg.exe")
    if sys.platform == "darwin":
        return str(directory / f"ffmpeg-{platform.machine()}")
    return "ffmpeg"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("demos", nargs="*", metavar="DEMO")
    parser.add_argument("--list", action="store_true")
    parser.add_argument("--output-dir", type=Path, default=ROOT / "Library/TutorialVideos")
    parser.add_argument("--url", default="http://127.0.0.1:40074")
    parser.add_argument("--splats-dir", type=Path)
    parser.add_argument("--without-splats", action="store_true")
    parser.add_argument(
        "--keep-going",
        action="store_true",
        help="Continue with independent demos after a failed take",
    )
    args = parser.parse_args()
    if args.list:
        print("\n".join(DEMOS))
        return
    names = list(dict.fromkeys(args.demos or DEMOS))
    if args.without_splats and "gaussian-splat-import" in names:
        names.remove("gaussian-splat-import")
    for name in names:
        if name not in DEMOS:
            parser.error(f"Unknown demo {name}; see --list")
    for tool in ("unity", release_encoder(), "ffprobe"):
        if not shutil.which(tool):
            parser.error(f"{tool} is required on PATH")
    client = AutomationClient(args.url)
    args.output_dir = args.output_dir.resolve()
    args.output_dir.mkdir(parents=True, exist_ok=True)
    failures = []
    for name in names:
        try:
            record_one(name, args, client)
        except (OSError, ValueError, RuntimeError, TimeoutError) as error:
            if not args.keep_going:
                raise
            print(f"{name}: {error}", file=sys.stderr, flush=True)
            failures.append(name)
    if failures:
        raise RuntimeError(f"Failed recordings: {failures}")


def verify_result(name, imported_voxel_id=None):
    if name == "voxel-tool":
        edited = evaluate("""
            var widgets=TiltBrush.WidgetManager.m_Instance.ActiveModelWidgets.Select(w=>w.WidgetScript).ToArray();
            var tool=(TiltBrush.VoxelTool)TiltBrush.SketchSurfacePanel.m_Instance.GetToolOfType(
                TiltBrush.BaseTool.ToolType.VoxelTool);
            if (widgets.Length!=1 || !tool.HasCurrentTarget || tool.CurrentTargetWidget!=widgets[0])
                throw new System.InvalidOperationException($"Expected the imported mallard as the sole target; found {widgets.Length} widgets.");
            var widget=widgets[0];
            var doc=widget.EditableVoxDocument;
            var fixture=System.IO.Path.Combine(TiltBrush.App.TutorialProfilePath, "Media Library", "Models", "Tutorial Mallard.vox");
            var source=TiltBrush.RuntimeVoxDocument.FromBytes(System.IO.File.ReadAllBytes(fixture));
            var before=source.Models.Single().Voxels;
            var after=doc.Models.Single().Voxels;
            int[][] Cells(System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<UnityEngine.Vector3Int,byte>> cells) =>
                cells.Select(v=>new int[]{v.Key.x,v.Key.y,v.Key.z,v.Value}).ToArray();
            return new { id=widget.GetEntityId().ToString(), before=Cells(before), after=Cells(after),
                palette=doc.Palette.Select(c=>new int[]{c.r,c.g,c.b}).ToArray() };
        """)
        if edited["id"] != imported_voxel_id:
            raise RuntimeError("The Voxel tool edited a different widget from the one imported.")
        def normalized(rows):
            origin = [min(row[i] for row in rows) for i in range(3)]
            return {tuple(row[i] - origin[i] for i in range(3)): row[3] for row in rows}
        # FitDrawingBounds can shift grid indices. Compare relative to the duck's
        # occupied bounds, whose lower corner is unchanged by these gestures.
        before, after = (normalized(edited[key]) for key in ("before", "after"))
        wing = {(x, 4, z) for x in (3, 4, 5) for z in (3, 4)}
        bill = {(10, y, 5) for y in (1, 2, 3)} | {(11, y, 5) for y in (1, 2)}
        added = after.keys() - before.keys()
        changed = {p for p in before.keys() & after.keys() if before[p] != after[p]}
        if added != bill or before.keys() - after.keys() or changed != wing:
            raise RuntimeError(f"Unexpected mallard edits: added {sorted(added)}, repainted {sorted(changed)}")
        for cells, rgb in ((bill, (255,203,67)), (wing, (51,145,245))):
            for point in cells:
                actual = edited["palette"][after[point] - 1]
                if any(abs(a-b) > 2 for a,b in zip(actual, rgb)):
                    raise RuntimeError(f"Mallard cell {point} has color {actual}, expected {rgb}.")
    elif name == "gaussian-splat-import":
        composed = evaluate("""
            var models=TiltBrush.WidgetManager.m_Instance.ActiveModelWidgets.Select(x=>x.WidgetScript).ToArray();
            return models.Length==2 && models.Select(w=>w.Canvas).Distinct().Count()==2 &&
                models.Select(w=>System.IO.Path.GetFileName(w.Model.RelativePath)).OrderBy(x=>x)
                      .SequenceEqual(new [] {"gs_angel.ply","robot.sog"});
        """)
        if not composed:
            raise RuntimeError("Expected Angel and the robot on separate layers")


def record_one(name, args, client):
    # Each film starts with the same defaults whether recorded alone or in the full suite.
    if read_editor("return UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode;"):
        raise RuntimeError("The checkout is in Play mode. Finish that session before recording.")
    profile = Path(tempfile.mkdtemp(dir=ROOT / "Library", prefix="open-brush-tutorial-")).resolve()
    requested = False
    try:
        copy_fixtures(profile, name, args.splats_dir)
        print(f"Recording {name}", flush=True)
        requested = True
        start(profile, client)
        reset(client)
        extra_params = setup(name, client, profile) or []
        imported_voxel_id = None
        if name == "voxel-tool":
            imported_voxel_id = evaluate("""
                var widget=TiltBrush.WidgetManager.m_Instance.ActiveModelWidgets.Single().WidgetScript;
                if (!widget.IsExternalVox || System.IO.Path.GetFileName(widget.Model.RelativePath)!="Tutorial Mallard.vox")
                    throw new System.InvalidOperationException("Expected the imported Tutorial Mallard.vox widget.");
                return widget.GetEntityId().ToString();
            """)
        scenario, params = DEMOS[name]
        staging = profile / "Rendered"
        cmd = [
            sys.executable,
            "-B",
            "-u",
            str(RECORDER),
            "--url",
            args.url,
            "--name",
            name,
            "--scenario",
            scenario,
            "--output-dir",
            str(staging),
            "--width",
            "1440",
            "--height",
            "1080",
            "--fps",
            "30",
            "--ffmpeg",
            release_encoder(),
            "--timeout",
            "900",
        ]
        for param in [*params, *extra_params]:
            cmd += ["--param", param]
        if subprocess.run(cmd, cwd=ROOT).returncode:
            raise RuntimeError(f"Recording failed: {name}")
        verify_result(name, imported_voxel_id)
        video = args.output_dir / f"{name}.mp4"
        # Publish only a complete, validated file, including across filesystems.
        with tempfile.TemporaryDirectory(dir=args.output_dir) as destination_tmp:
            ready = Path(destination_tmp) / video.name
            shutil.copyfile(staging / video.name, ready)
            ready.replace(video)
        print(f"{video.name}  {sha256(video)}", flush=True)
    finally:
        recording_error = sys.exception()
        try:
            release_profile(profile, client, requested)
        except (OSError, RuntimeError, TimeoutError) as cleanup:
            if recording_error is None:
                raise
            raise RuntimeError(
                f"{recording_error}. Could not release {profile}: {cleanup}"
            ) from cleanup


def release_profile(profile, client, requested):
    # Keep the profile intact if the Editor has not released it.
    if requested:
        try:
            current = client.status().get("TutorialProfile")
        except (OSError, ValueError, RuntimeError):
            current = read_editor("return TiltBrush.App.TutorialProfilePath;")
        if current and Path(current) == profile:
            try:
                editor("editor_stop")
            except RuntimeError as error:
                if "timed out" not in str(error).lower():
                    raise
            wait_for(
                lambda: not read_editor("return UnityEditor.EditorApplication.isPlaying;"),
                f"Edit mode before removing {profile}",
                timeout=180,
            )
    if profile.resolve().parent != (ROOT / "Library").resolve():
        raise RuntimeError(f"Unexpected profile location: {profile}")
    shutil.rmtree(profile)


SPLATS = {
    "gs_angel.ply": "e62c359a26b24c1c9cbaba79834c8064e899dee55c4e79ded1b88a9d5644afa8",
    "robot.sog": "2b753803d85dd40809bdebdd7362a7e65b2e2510011c5fc9faa44dd9dfce3480",
}

if __name__ == "__main__":
    main()
