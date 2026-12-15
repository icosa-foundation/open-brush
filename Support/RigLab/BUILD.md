# Build Rig Lab for Windows

This branch tracks Open Brush 2.32.65 at `5f91eda037266301ab6211b5e9f5fecaf8c93f01`. Use the version in [ProjectVersion.txt](../../ProjectSettings/ProjectVersion.txt). The older setup notes in the upstream README describe earlier Unity versions.

## Prerequisites

- Windows x64, Git and PowerShell 7.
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

The script calls the upstream `BuildTiltBrush.CommandLine` method with the OpenXR and StandaloneWindows64 targets, and adds the license, notices and desktop launcher. The generated player lives in `build/RigLab`. The main build log is `Logs/RigLab-build.log`. If the first import encounters an obsolete API in a dependency, allow Unity's API updater to finish, inspect the log, then retry after closing the project. Do not check in generated caches, build outputs or local configuration.

The build uses the full Unity project and C# sources. No prebuilt Open Brush installation, standalone assembly patcher, signing key, cloud deployment credentials or Photon credentials are needed for the Rig Lab tools. The public ZIP includes a local test signature on the EXE. Local builds are unsigned.

## Developer checks

```powershell
./Support/RigLab/Build-Windows.ps1 -Development
./Support/RigLab/Test-Windows.ps1
```

Development builds define `RIGLAB_CHECKS`. The standard release excludes those test entry points. Use a test Windows profile if you want to keep sample media, preferences and autosaves separate. Exit other Rig Lab instances, leave the desktop visible for screenshot tests, and close your VR runtime if you do not want headset initialization in the background. The test suite launches a sequence of short-lived windowed players.

- VR panel simulation exercises native panel buttons, the globe, trigger selection, multi-joint FK, direct leg rotation, garment isolation, mirrored transforms and wrist calibration.
- Desktop checks cover importing, posing, undo/redo, the wind solver, collision and animation playback.
- The sketch round trip uses separate processes to write, read, edit and re-read two instances of one character and a fox. A separate legacy fixture omits pose data. Joint reports are comparison output and are never used to restore a pose.
- A real headset pass is still useful. Verify menu grabbing, wrist direction on each side, sketch save/reopen and returning to normal painting with your own controllers.

For style checks see [CONTRIBUTING.md](../../CONTRIBUTING.md). Use `prek` and `dotnet format whitespace`. Check changes against the `riglab` branch and keep credentials, personal sketches and media outside commits.
