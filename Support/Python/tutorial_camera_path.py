"""Build a camera path and display its real exported media inside the tutorial sketch."""

import json
import runpy
import shutil
import subprocess
from pathlib import Path
from types import SimpleNamespace


def prepare_camera_export(name, profile, client, evaluate, wait_for):
    scenario = Path(__file__).with_name("automation-scripts") / "bloom-rendering.py"
    client.command("bloom.amount", "0")
    orbit = runpy.run_path(str(scenario))["build_plan"](
        SimpleNamespace(brush=None, existing_stroke=False)
    )
    orbit["steps"] = [{"op": "wait", "seconds": 0.1}]
    client.run(orbit)
    count = evaluate("""
        var body = TiltBrush.App.VrSdk.VirtualSimulation.BodyPose;
        var canvas = TiltBrush.App.ActiveCanvas.Pose;
        var target = body.position + body.rotation * new UnityEngine.Vector3(.8f,-2.3f,4.8f);
        var points = new [] { new UnityEngine.Vector3(-1.5f,-2f,1.6f),
            new UnityEngine.Vector3(-.4f,-1.7f,1.4f), new UnityEngine.Vector3(.8f,-1.6f,1.4f),
            new UnityEngine.Vector3(2f,-1.8f,1.6f) };
        var frames = new System.Collections.Generic.List<TiltBrush.FlyPathRecorder.RecordedFrame>();
        for (int i = 0; i < points.Length; ++i) {
            var pos = body.position + body.rotation * points[i];
            var aim = UnityEngine.Quaternion.LookRotation(target-pos, UnityEngine.Vector3.up);
            frames.Add(new TiltBrush.FlyPathRecorder.RecordedFrame(canvas.inverse.MultiplyPoint(pos),
                UnityEngine.Quaternion.Inverse(canvas.rotation) * aim, i, 1f));
        }
        var widget = TiltBrush.CameraPathFromFrames.CreateCameraPath(frames,.05f,20);
        TiltBrush.WidgetManager.m_Instance.SetCurrentCameraPath(widget);
        TiltBrush.WidgetManager.m_Instance.CameraPathsVisible = true;
        return widget.Path.NumPositionKnots;
    """)
    if int(count) < 2:
        raise RuntimeError("Camera export requires at least two path knots")
    if name == "video-rendering":
        output = Path(
            evaluate("""
            var cfg = TiltBrush.App.UserConfig;
            cfg.Video.Encoder="h.265"; cfg.Video.Preset="faster"; cfg.Video.Quality=18;
            cfg.Video.Resolution=1280; cfg.Video.FPS=30;
            TiltBrush.ApiMethods.RecordCameraPath(); return TiltBrush.App.VideosPath();
        """)
        )

        def rendered():
            for file in sorted(output.glob("*.mp4")):
                probe = subprocess.run(
                    [
                        "ffprobe",
                        "-v",
                        "error",
                        "-select_streams",
                        "v:0",
                        "-show_entries",
                        "stream=codec_name",
                        "-of",
                        "csv=p=0",
                        str(file),
                    ],
                    capture_output=True,
                    text=True,
                )
                if probe.returncode == 0 and probe.stdout.strip() == "hevc":
                    return file

        wait_for(rendered, "the completed H.265 camera-path export", timeout=240)
        library = profile / "Media Library/Videos"
        library.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(rendered(), library / "Camera path.mp4")
        evaluate('return TiltBrush.ApiMethods.ImportVideo("Camera path.mp4") != null;')
        place_media("Video", [(7, 14.3, 5.5, 4.4)], evaluate, wait_for)
        caption(evaluate, "H.265  |  Quality 18  |  Faster", 7, 15.85, 4.8)
    else:
        output = Path(
            evaluate("""
            var cap=CameraCaptureRuntime.m_Instance; cap.width=800; cap.height=600;
            cap.cameraPathSamplesPerKnot=1f; cap.raysPerView=80; cap.saveDepthDebugImages=true;
            cap.saveDepthDebugPreviewPng=true; TiltBrush.App.UserConfig.Export.ExportGaussianSplatDepth=true;
            UnityEditor.EditorApplication.delayCall += () => cap.StartAllCapture();
            return TiltBrush.App.SplatPosesPath();
        """)
        )

        def exported_views():
            poses = next(output.rglob("images.txt"), None)
            if poses is None:
                return []
            try:
                lines = poses.read_text(encoding="utf-8-sig").splitlines()
            except OSError:
                return []
            filenames = [line.split()[-1] for line in lines if line.rstrip().endswith(".png")]
            views = [path for name in filenames for path in output.glob(f"*/images/{name}")]
            if len(views) != len(filenames) or not all(
                next(output.rglob(f"{view.stem}_depth.png"), None) for view in views
            ):
                return []
            return views

        wait_for(
            exported_views, "written camera poses with matching RGB and depth views", timeout=240
        )
        views = exported_views()
        color = views[len(views) // 2]
        depth = next(output.rglob(f"{color.stem}_depth.png"))
        for i, source in enumerate([color, depth]):
            dest = profile / "Media Library/Images" / f"View-{i}.png"
            shutil.copyfile(source, dest)
            evaluate(f"return TiltBrush.ApiMethods.ImportImage({json.dumps(dest.name)}) != null;")
        place_media("Image", [(5.3, 14.3, 5.5, 3.1), (8.9, 14.3, 5.5, 3.1)], evaluate, wait_for)

        caption(evaluate, "RGB view", 5.3, 15.85, 2.8)
        caption(evaluate, "Depth preview", 8.9, 15.85, 2.8)


def caption(evaluate, text, x, y, width):
    # Scene text is filmed by the same moving camera as the actual exported media.
    evaluate(f"""
        var label=new UnityEngine.GameObject("Export caption").AddComponent<TMPro.TextMeshPro>();
        label.transform.position=new UnityEngine.Vector3({x}f,{y}f,5.49f);
        label.rectTransform.sizeDelta=new UnityEngine.Vector2({width}f,0.38f);
        label.alignment=TMPro.TextAlignmentOptions.Center;
        label.enableAutoSizing=true; label.fontSizeMin=.5f; label.fontSizeMax=4f;
        label.text={json.dumps(text)}; label.ForceMeshUpdate(); return true;
    """)


def place_media(kind, placements, evaluate, wait_for):
    # The widget introduction animates back to its spawn pose. Confirm its actual
    # pose on a later editor update before starting the recording.
    for index, (x, y, z, size) in enumerate(placements):

        def settled():
            return evaluate(f"""
                var widgets=TiltBrush.WidgetManager.m_Instance.Active{kind}Widgets.ToArray();
                if (widgets.Length <= {index}) return false;
                var w=widgets[{index}].WidgetScript;
                var pos=new UnityEngine.Vector3({x}f,{y}f,{z}f);
                var xf=w.LocalTransform;
                if (UnityEngine.Vector3.Distance(xf.translation,pos)<0.001f &&
                    UnityEngine.Quaternion.Angle(xf.rotation,UnityEngine.Quaternion.identity)<0.01f &&
                    UnityEngine.Mathf.Abs(w.GetSignedWidgetSize()-{size}f)<0.001f) return true;
                w.SetPreserveCustomSize(false);
                w.LocalTransform=TiltBrush.TrTransform.TRS(pos,UnityEngine.Quaternion.identity,{size}f);
                w.SetSignedWidgetSize({size}f);
                w.SetPreserveCustomSize(true);
                return false;
            """)

        wait_for(settled, f"{kind} widget {index} to settle at its presentation pose")
