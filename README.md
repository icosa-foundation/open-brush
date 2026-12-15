<!-- Modified for Rig Lab by kudoalbus. The original is preserved in README.upstream.md. -->
<img src="Assets/Textures/RigLabIcon.png" alt="Rig Lab joint icon" width="82">

# Rig Lab

**Pose a character with your wrist, direct the wind and save the result in your sketch.**

[Windows alpha](https://github.com/kudoalbus/open-brush-space-pro/releases/tag/riglab-v0.1.0-alpha) · [简体中文](README.zh-CN.md) · [Controls](Support/RigLab/START-HERE.md) · [Build and test](Support/RigLab/BUILD.md) · [Changes](RIGLAB-CHANGES.md)

Rig Lab is an independent experimental branch of [Open Brush](https://github.com/icosa-foundation/open-brush). It targets Windows x64, OpenXR and desktop input. This repository also hosts a separate PICO project on its default branch. **Use the `riglab` branch and releases prefixed with `riglab-` for this project.**

![Two instances of the same character keep different arm and leg poses after the sketch is reopened, alongside the Fox sample](Support/RigLab/Images/poses.png)

*One sketch, two poses of the same avatar and a fox with a simulated tail. The scene was reopened in the desktop test player.*

## Try it in VR

1. Download the [Rig Lab pre-release](https://github.com/kudoalbus/open-brush-space-pro/releases/tag/riglab-v0.1.0-alpha). Extract the ZIP into its own folder. Start SteamVR or your OpenXR runtime, then run **RigLab.exe**.
2. In Advanced Mode, open **Labs** and select the joint icon. Grab and position the panel. In the model library, open **RigLab** and add **HairSample** or **Fox**.
3. Enable posing. Tap the trigger over a segment or sweep across several bones while holding it. Squeeze the grip and turn your wrist. Turn the controller tip up to raise an arm or finger. Twist it to roll the selected chain. A selected parent moves its descendants once.
4. Drag the wind globe to aim and use the slider to change strength. Toggle body collision to compare the motion. Disable wind to hold a fixed pose.

![The floating monochrome posing controls, directional wind globe and strength slider in the VR panel simulator](Support/RigLab/Images/panel.png)

**Desktop** — Run **Desktop.cmd**, press **F8**, choose a demo or import a skinned GLB or VRM. Drag a joint ring or adjust the XYZ sliders. The rig controls follow the app language, with English and Simplified Chinese available. Override with `--rig-en` or `--rig-zh`.

<details>
<summary>View the desktop editor</summary>

![Desktop bone selection, rotation handles and wind controls](Support/RigLab/Images/desktop-en.png)

</details>

## Save and reopen

Use the standard sketch save command. Each model instance keeps its own pose, dynamic chain flags, wind and collision settings. Keep the original media files in **Documents → OB Rig Lab → Media Library → Models**. You can continue editing after reopening the sketch without loading a separate pose preset.

**Back up sketches before saving them in other editions.** The optional `RigLabPoses` data can be lost on resave. Legacy sketches have no stored Rig Lab pose. An active simulation keeps moving after load.

## What to expect from this alpha

- Forward kinematics with skinned meshes. Models need an existing rig. Custom constraints, inverse kinematics, full VRM material support and automatic rig creation are outside this alpha.
- VRM spring metadata and name-based detection for features such as hair and tails. Collision uses approximate body shapes. Mesh clipping remains possible.
- Calibration uses the direction of each bone at grip time. Near-vertical bones retain direct rotation. Missing endpoints, unusual scales, custom skins and nonstandard garment weights can affect results.
- The first release is self-signed for testing. You may see an unknown publisher warning. Check the attached SHA-256 file before use. No certificate installation is required.

## Development and feedback

Start with [build and test instructions](Support/RigLab/BUILD.md). For code style see [CONTRIBUTING.md](CONTRIBUTING.md). When reporting a problem, include the Rig Lab tag, runtime, controller, model format and minimum reproduction steps. Please use models you are allowed to share. Direct Rig Lab fixes to this repository's `riglab` branch.

**AI-assisted development.** OpenAI Codex helped implement and debug the C# features, write automated checks, localize the controls and prepare documentation and builds. kudoalbus directed the feature design and provided hands-on VR feedback. The automated checks simulate controller inputs. They do not cover every headset or rig.

## Credits and licensing

Thank you to the Icosa Foundation, Open Brush contributors and the original Tilt Brush developers. Rig Lab builds on [Open Brush 2.32.65](https://github.com/icosa-foundation/open-brush/commit/5f91eda037266301ab6211b5e9f5fecaf8c93f01). This community build has no official endorsement from the Icosa Foundation or Google. See the [upstream README](README.upstream.md) for the original project and credits.

Code is released under [Apache 2.0](LICENSE). The VRoid avatar, Khronos Fox and separately licensed components retain their own terms. See [model credits and third-party notices](THIRD_PARTY_NOTICES.md).
