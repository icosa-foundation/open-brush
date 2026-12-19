# Build Rig Lab for Windows

This branch tracks Open Brush 2.32.65 at `5f91eda037266301ab6211b5e9f5fecaf8c93f01`. Use the version in [ProjectVersion.txt](../../ProjectSettings/ProjectVersion.txt). The older setup notes in the upstream README describe earlier Unity versions.

## Prerequisites

- Windows x64, Git and PowerShell 7.
- Windows .NET Framework 4.x with the 64-bit C# compiler and System.Drawing for the photo reader. No Python installation is required.
- The photo build script retrieves a pinned MediaPipe wheel from PyPI and two Google model bundles at build time. It verifies SHA-256 before extracting the Windows runtime and license. For a cached build, put `0.10.30.whl`, `pose_landmarker_full.task` and `hand_landmarker.task` in `build/RigPhotoCache`. See [Build-Photo.ps1](Photo/Build-Photo.ps1) for the expected hashes and [asset register](../../RIGLAB-ASSETS.md) for sources.
- Unity **6000.6.0f1** with an activated license and Windows Standalone (Mono) support.
- Network access for the Git and registry dependencies pinned by the Unity project. The first import and shader compilation can take some time.
- For VR, an OpenXR runtime and tracked controllers. Desktop mode also works without a headset.

## Build a release player

Clone **this branch**. The repository default points to the PICO project.

```powershell
git clone --branch riglab --single-branch https://github.com/kudoalbus/open-brush-space-pro.git rig-lab
Set-Location rig-lab
./Support/RigLab/Build-Windows.ps1
```

The script uses the editor under the standard Unity Hub location. Pass `-Unity "D:\Unity\Editor\Unity.exe"` for a different location. Use a short local path if Windows reports path length errors. Close the project in Unity before running a batch build.

The script calls the upstream `BuildTiltBrush.CommandLine` method with the OpenXR and StandaloneWindows64 targets, builds the local photo reader, and adds the license, notices, asset register and launchers. The generated player lives in `build/RigLab-v0.2.0-alpha`. The main build log is `Logs/RigLab-v0.2.0-alpha-build.log`. If the first import encounters an obsolete API in a dependency, allow Unity's API updater to finish, inspect the log, then retry after closing the project. Keep generated caches, build outputs and local configuration outside commits.

The build uses the full Unity project and C# sources. No prebuilt Open Brush installation, standalone assembly patcher, signing key, cloud deployment credentials or Photon credentials are needed for the Rig Lab tools. The public ZIP includes a local test signature on the EXE. Local builds are unsigned.

## Developer checks

```powershell
./Support/RigLab/Build-Windows.ps1 -Development
./Support/RigLab/Test-Windows.ps1
```

Development builds define `RIGLAB_CHECKS`. The standard release excludes those test entry points. Use a test Windows profile if you want to keep sample media, preferences and autosaves separate. Exit other Rig Lab instances, leave the desktop visible for screenshot tests, and close your VR runtime if you do not want headset initialization in the background. The test suite launches a sequence of short-lived windowed players.

- VR panel simulation exercises native panel buttons, the globe, trigger selection, multi-joint FK, direct leg rotation, garment isolation, mirrored transforms and wrist calibration.
- Desktop checks cover importing, posing, undo/redo, the wind solver, collision and animation playback.
- Library checks decode the bundled assets, verify partial poses and time controls, then reopen a sketch in another process. Set the optional `RIGLAB_CHECK_MODEL` environment variable to a local humanoid GLB to exercise a second skeleton. Tests otherwise use the bundled avatar. Private test images and model files are excluded from source and release assets.
- The sketch round trip uses separate processes to write, read, edit and re-read two instances of one character and a fox. A separate legacy fixture omits pose data. Joint reports are comparison output and are never used to restore a pose.
- A real headset pass is still useful. Verify menu grabbing, wrist direction on each side, sketch save/reopen and returning to normal painting with your own controllers.

For style checks see [CONTRIBUTING.md](../../CONTRIBUTING.md). Use `prek` and `dotnet format whitespace`. Check changes against the `riglab` branch and keep credentials, personal sketches and media outside commits.
