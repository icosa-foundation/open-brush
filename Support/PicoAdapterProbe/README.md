# PICO Unity adapter RawMesh experiment

This local experiment uses PICO's Unity player, scene, volume, entity, material and backend scheduling. It needs the isolated PICO mesh benchmark project, the original PICO 6.3.0 Unity adapter and Unity's Android NDK. Keep generated SDK files and APKs private.

1. Use an isolated Unity Android test project with PICO XR, SpatialAdapter and their exporter dependencies installed. Copy Assets/Experiments/PicoSpatial and its meta file into the matching location, then place OBMeshBuild.cs and ProbeBlend.cs in Assets/Editor. Run OBMeshBuild.Configure with Android selected and enable PICO_MS_SDK before building. For Unity 6000.6.0f1 the test uses Input System 1.20.0, UGUI 2.6.0, URP 17.6.0, XR Core Utils 2.6.0, XR Management 4.7.0 and XR Interaction Toolkit 3.6.0. Resolve packages first so Unity has cached Mono.Cecil.
2. Close the benchmark Editor. Run `./Prepare.ps1 -Project <benchmark> -Adapter <original SpatialAdapter directory> -Ndk <Unity Android NDK directory>`. The script pins the SDK binary hashes, creates a patched copy inside that test project and points its local manifest at the copy. It modifies the test project's Android defines and copies the benchmark scripts and native plugin. It does not alter the original SDK.
3. Build with `-batchmode -nographics -buildTarget Android -executeMethod OBMeshBuild.Build -quit`. Install OBMesh.apk on the Space Pro. Select the device with ANDROID_SERIAL if necessary.
4. Run `Trial.ps1 -Raw` or `Trial.ps1` for stock. Use a fresh benchmark process for each trial. For two consecutive trials, use -Pair with -Raw to run raw first, or -Pair alone to run stock first. This stops only a successful test process whose PID still matches the launch. The script writes device logs to Builds/PicoAdapterTrials. Both paths set Unity mesh vertices once per frame. The test uses 9,984 positions, 29,640 constant indices and 32 changing positions. The raw path rewrites the entire position stream. It does not rely on bytes surviving between callbacks.
5. Reject runs with sleep, lost focus, a missing window, callback failure or incomplete frames. The bind verifies a full buffer update through ModelComponent.getMesh before timing begins. After initial binding and 12 warmup updates expect 36 samples and 49 total successful raw callbacks (one bind, 12 warmup updates, 36 measured updates). Compare process CPU time and frame intervals. The submission timer ends before the backend drains its queue. It cannot measure completed rendering or GPU time. Confirm visual output separately.

The native ABI declarations and application-to-UID-manager offset are specific to the pinned binaries. The 6.6 fixture also uses editor-only identifier hashes for legacy exporter fields. These are unsuitable for persistent asset IDs. The managed patch makes IFunctionCaller public and adds an enqueue method. It leaves SyncMesh intact for comparison. The ribbon control and Paper replay both use fixed capacities. The native stream contains positions and a white FLOAT4 color so the material tint is deterministic. Actual draw-count changes, capacity growth, other attributes, scene reload and full Open Brush integration are separate work.

## Paper geometry replay

1. Before Prepare.ps1, generate Builds/Paper.obmesh with the Open Brush editor method TiltBrush.PicoStrokeCapture.Run and OB_SPATIAL_BRUSH=Paper. Prepare.ps1 copies the capture into the test project as Resources/ProbePaper.bytes.
2. Install the resulting APK. With the benchmark stopped, run `python CaptureGrowth.py --capture` for the patched path. Repeat from a fresh process with `--stock --capture` for SyncMesh. Use ANDROID_SERIAL to select a device. Omit --capture to run without recording spatial screenshots.
3. Inspect the time-stamped log and images in Builds/PicoAdapterTrials. Expect one bind for the raw path and a full stroke, an empty interval and a second full stroke. Both paths clear unused triangles to vertex zero. The control material is cyan. This tests geometry independently of the Paper shader. Screenshot sampling cannot rule out individual corrupted frames.
## Shader Graph compiler probes

1. Use a disposable copy of the Android benchmark project with the 6.3 adapter. Copy the Open Brush Unity Tools package's `Runtime/Shaders` tree including metadata into an embedded fixture package with the same package name. Keep the fixtures out of version control.
2. Copy `ProbeShaderExport.cs` into that project's `Assets/Editor`. With the Editor closed, run `python PrepareShaderVariants.py <project>` from this directory. The derived controls bypass Brush Scripting, selected audio functions and time overrides. Electricity controls isolate its baked switch, bloom, displacement and UVs. The sine and packed-offset tests do not implement curl noise.
3. Run Unity with `-batchmode -nographics -quit -projectPath <project> -buildTarget Android -executeMethod ProbeShaderExport.Run`. Check `ShaderProbeOutput/results.tsv`. The geometry column records an output socket, which can be present even for a pass-through vertex stage.
4. Use PICO Spatial Editor 6.3 for Windows. The global Android Studio PICO Spatial plugin offers it under Spatial Tools. Place the editor's `spatialbundle.exe` with its adjacent DLLs, USD resources, configuration and `prebuilt/windows/amd64` toolchain under the isolated adapter's `SpatialAdapter/Tools~/SpatialBundle/win`. The executable depends on files outside the prebuilt directory.
5. Run `python PackShaderProbe.py <project>` using Python 3.14 for ZIP Zstandard support. This compiles five controls into `ShaderProbeFixed.bundle` using temporary USDA copies. The script repairs vector length inputs and indexed UV reads. It checks shader payloads and packed UV indices because the packer can exit successfully with invalid materials. Inspect `Logs/ShaderBundle.log` for compiler diagnostics.
6. Bundle compilation cannot confirm mesh attribute binding, texture assignment or rendering. The fixture uses placeholder texture references. Never ship the probe bundle or the private SDK copy.

## Device shader checks

1. For the vertex color test, pass `-VertexColorProbe` to Prepare.ps1, then set `OB_PROBE_GRAPH=Probe_UnlitVextexColorAdditive` for the Unity build. The native writer sends magenta instead of white. This alone cannot prove correct binding because the exporter also uses a magenta fallback.
2. For the vertex offset test, use `-PackedUVProbe -GraphPathProbe` and set `OB_PROBE_GRAPH=Opaque_Electricity` for the build. This uses a constant green fragment color and a cyan reference cube. The graph path workaround uses material defaults and skips V2 overrides. This pairs the UV writer with its C# entry point and patches the isolated adapter's UV converter. Both settings must match. Keep the original benchmark configuration for timing comparisons.
3. Run `CaptureGrowth.py --capture --inspect` with the UV build. Use `--offset X Y` to place the stroke within the visible area. With one cycle and no resize, the UV test replaces replay and holds the final positions and indices fixed. The five logged phases send a baseline of 0.5, then 0.95 in UV1.x, UV1.y and UV2.x in turn, then baseline again. The graph scales centered offsets by 0.1. Match device timestamps in `events.log` with `times.csv` to inspect each phase.
4. Run `python MeasureShaderProbe.py <trial-dir> --green` (Pillow required) for the control. Omit `--green` for magenta. Check the timing flags and background highlights before interpreting the color mask.

## Fire material probe

1. Run the main Unity project's `TiltBrush.PicoStrokeCapture.Run` in batch mode with `OB_SPATIAL_BRUSH=Fire`. Use the same isolated probe and shader fixtures as above. Pass `-FireProbe` to Prepare.ps1. It copies the capture, enables the attribute writer and patches the isolated graph exporter. Use the current OBMeshBuild.cs in the probe Editor folder.
2. Build with `OB_PROBE_GRAPH=Probe_Fire` and run `CaptureGrowth.py --capture --inspect`. It submits the last Fire frame once. The material uses the package texture, scroll, displacement and emission settings. This test assumes one material per graph. It skips audio, scripting and brush time overrides.
3. Pass `--opaque-fire` to PrepareShaderVariants.py before building to preserve full RGB output. The native probe binds Fire with ADD and disables depth writes. Omit the flag to test the zero-opacity conversion with the same native mode. This applies only to the Fire fixture with captured attributes.

## Blend and depth checks

Set `OB_BLEND_PROBE=1` when building the additive Fire fixture. ProbeBlend places four red strips across black and blue backgrounds. From left to right these use alpha 1, alpha 0.5, additive 1 and additive 0.5. A cyan bar sits in front of all four. The reference strips go through PICO's shader converter without native blend overrides.
## Indexed tube and surface controls

1. Capture `OB_SPATIAL_BRUSH=Wire` with the main project's `TiltBrush.PicoStrokeCapture.Run`. Prepare the isolated probe with `-WireProbe`. Keep the shader fixtures installed to resolve the Paper maps.
2. Build with `OB_PROBE_GRAPH=Wire` and run `CaptureGrowth.py --capture --inspect`. The captured Wire tube uses a lit material to test indexed geometry and shading. Wire normally uses an unlit material.
3. Three identical quads below the tube use Paper's texture over a cyan backing. From left to right they use albedo, albedo with cutoff, and albedo with cutoff and a normal map.

## Camera-facing particle diagnostic

1. Use the isolated Windows adapter project with PICO's bundle tools and Python 3.14 (Zstandard ZIP support). Run the packed UV and graph path preparation first. Generate the shader variants with `PrepareShaderVariants.py`, then run `PrepareParticles.ps1 -Project <probe>` on the private SDK copy.
2. Set `OB_PROBE_GRAPH=Probe_Particles` and set `OB_PARTICLE_SCRIPT` to the absolute path of `ParticleShader.py` for the Unity build only. Check for `[OBParticle] compile complete` and zero build errors. Clear both variables afterwards.
3. Run `CaptureGrowth.py --capture --inspect`. Six groups of coincident vertices encode corners and animation phases in UV1 and UV2. One submission should show two rows of three moving squares. The object rotates 55 degrees after 2.2 seconds. The current test shows animated quads but they narrow after rotation. The central triangle is a non-degenerate reference.

PICO's vertex compiler rejects the generated view-direction call in all three supported spaces. The diagnostic substitutes position during packing, then recompiles the generated material with the camera vector transformed into object space and replaces the matching Vulkan shader in the test bundle. This is specific to the probe and its compiler version. It tests vertex expansion and motion, without the full particle brushes' texture, fade or lifetime behavior.

## View-only volume fixture

1. In the Open Brush checkout, run the Editor batch method `TiltBrush.PicoStrokeCapture.Run` with `OB_SPATIAL_BRUSH=Wire` and `OB_SPATIAL_SKETCH` set to the absolute path of `Support/Sketches/PerfTest/Wire.tilt`. This uses the Open Brush reader and tessellator. Only a single Wire brush and one 16-bit mesh are supported.
2. Use `Prepare.ps1 -ViewerProbe` with the usual project, adapter and NDK arguments. Build with `OB_PROBE_GRAPH=Viewer`. Launch normally to display the centered sketch, or use `CaptureGrowth.py --capture --inspect` for the automated capture.
3. The APK loads precomputed geometry, fits it uniformly into the test cube and submits it once. This only tests volume presentation. It does not open arbitrary .tilt files on Android or manage multiple windows.

## Two full Unity players in one APK

1. After the Viewer build exits, run `./TwoPlayers.ps1 -Project <probe> -AndroidPlayer <Unity AndroidPlayer directory>` in a fresh PowerShell session. It copies the generated Gradle project to a new folder and builds an offline diagnostic APK. Keep the output private.
2. Install that APK on the test device. Launch each activity explicitly with the commands below. Both use the same saved mesh. Different local offsets help distinguish them.
3. Check `adb shell ps -A` for the package and its `:second` process, then `adb shell dumpsys activity activities` for two resumed, visible tasks while awake. Check each PID's log for the attached mesh and verify both volumes on the headset.

```text
adb shell am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n com.openbrush.spatialtwotest/com.unity3d.player.SpatialAdapterPlayerActivity --ef ob_x -0.16 --ef ob_y 0.20
adb shell am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n com.openbrush.spatialtwotest/com.unity3d.player.SecondViewerActivity --ef ob_x 0.16 --ef ob_y 0.20
```

This tests two predefined entry points. Reopening a single entry reuses its player. Both processes share app storage, so this experiment does not establish safe concurrent writes.

## Two volumes sharing one Unity player

1. Use the same Viewer project and add `-SharedPlayer` to the `TwoPlayers.ps1` command. Install the resulting private diagnostic APK. It has a separate package ID from the two-player control.
2. Launch A first. Wait for `OBVolumes: source=` in logcat, then launch B. The second Activity binds a distinct PICO scene root to a second volume on Unity's main thread. The child shares the first viewer's mesh and material, at 62% scale.
3. Check that both tasks are visible, both `AppFormBridge: bindEntity` lines have the same PID and distinct UUIDs, and no `ECS VALIDATION ERROR` appears. Move the two windows independently.

```text
adb shell am start -W -n com.openbrush.spatialvolumes/com.unity3d.player.SpatialAdapterPlayerActivity --ef ob_y 0.10
adb shell am start -W -n com.openbrush.spatialvolumes/com.unity3d.player.SecondVolumeActivity
```

This uses the private 6.3 adapter ABI. The second root is prepared during A's first mesh submission and retained for the test process lifetime. B requires A. Test separate files and closing A before relying on this approach for a viewer.

For comparable measurements launch both variants with the above offset on A, one variant at a time, after stopping the previous diagnostic. Record device time immediately before each launch and compare with that window's `AppFormBridge: bindEntity` timestamp. This excludes time to first visible frame. Sum TOTAL PSS from `adb shell dumpsys meminfo <pid>` once per distinct player PID while both windows are awake and visible.

## Sketchbook owns the player

1. Build the Viewer fixture from Wire.tilt. Run the same TwoPlayers.ps1 command with `-Sketchbook` instead of `-SharedPlayer`. Python 3 reads the embedded thumbnail. The APK replaces the shared-player diagnostic under `com.openbrush.spatialvolumes`.
2. Launch Open Brush Sketchbook and tap Wire. The planar Android activity owns the only Unity player. The artwork opens in a separate private task. Opening Wire again brings the same volume forward.
3. Close the artwork, then reopen it from the Sketchbook. The Unity PID should stay the same. Close the Sketchbook with Wire open. Both tasks should disappear.

This tests ownership and placement using one bundled sketch. The child detaches and reuses a prebuilt scene root, so closing it does not free its mesh. No service or additional launcher entry is required.
