# Rig Lab · Windows alpha

An independent community build by kudoalbus based on [Open Brush](https://github.com/icosa-foundation/open-brush). Report Rig Lab problems on the [riglab branch](https://github.com/kudoalbus/open-brush-space-pro/tree/riglab). The repository also hosts a separate PICO project.

1. Unzip into a new folder. Keep the executable, DLLs, data and Support together. Leave other installations untouched.
2. For VR, start your OpenXR runtime first, wake the controllers and run **RigLab.exe**. For mouse and keyboard run **Desktop.cmd**. The optional switches `--rig-en` and `--rig-zh` override the language of the Rig Lab controls.
3. In VR use Advanced Mode → Labs → the joint icon. Add HairSample or Fox from the RigLab folder in the model library. Toggle posing. Aim the sphere at a bone, tap the trigger for one segment or hold and sweep. Hold the same hand's grip and rotate the wrist. Releasing the grip keeps the selection. Tap empty space to clear it.
4. Move the wind globe to aim and the slider to adjust strength. Wind and body collisions have separate switches. Disabling collision allows clipping. Disable wind for a still pose.
5. On desktop, press **F8**, import a skinned GLB or VRM, or choose a sample. Select a joint and drag a ring or a rotation slider. Right drag orbits the model, middle drag pans and the wheel zooms.
6. Save the entire sketch. Each edited instance keeps its own pose and wind settings. Keep the source media under Documents → OB Rig Lab → Media Library → Models. Back up your sketch before editing it in a different version. A version that does not understand the pose metadata may discard it when saving.

The published alpha uses a self-signed test certificate. Windows may show an unknown publisher. Compare the ZIP hash with the published SHA-256 checksum. You do not need to install a certificate. Locally built copies are unsigned by default.

## 简体中文

这是 kudoalbus 基于 Open Brush 开发的独立社区实验版。仓库中的 PICO 版本使用另一个分支。

1. 解压到新目录，保留 EXE 旁的全部文件。启动 OpenXR 运行时并唤醒手柄后运行 **RigLab.exe**。键鼠版运行 **Desktop.cmd**。可加 `--rig-zh` 强制使用中文骨骼菜单，或用 `--rig-en` 切换英文。
2. VR 高级模式下打开 Labs，点击关节图标。在模型库 RigLab 目录添加人形或狐狸。开启骨骼摆姿，把选择球对准骨段，点按扳机选择单根，按住扫过可多选。握住同一手柄的侧键转动手腕。松开保留选区，点空白处清空。
3. 拖动球体调整风向，滑条调节强度。关闭碰撞允许穿模。要固定姿态请先关风。桌面按 **F8**，点选关节后拖转环或滑条。
4. 保存整个作品即可记住每个实例各自的姿态和风场。请保留“文档 → OB Rig Lab → Media Library → Models”里的原始模型。使用原版或旧版打开前请先备份作品，重新保存可能丢失这些额外数据。
5. 发布包使用测试自签名，Windows 可能提示未知发布者。核对发布页的 ZIP 校验值即可，无需安装证书。

## Credits and AI assistance / 署名与 AI 辅助说明

OpenAI Codex assisted with programming, debugging, localization, automated checks and documentation. kudoalbus provided the feature direction and VR feedback. This alpha is independent of the Icosa Foundation and Google. See LICENSE, NOTICE and THIRD_PARTY_NOTICES.md for component and model credits.

本项目使用 OpenAI Codex 辅助编程、调试、本地化、自动化测试和文档编写。kudoalbus 提出功能需求并反馈 VR 体验。感谢 Open Brush 社区和 Tilt Brush 原作者。
