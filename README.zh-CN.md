# Rig Lab · 骨骼工作室

[Windows 测试版](https://github.com/kudoalbus/open-brush-space-pro/releases/tag/riglab-v0.1.0-alpha) · [English](README.md) · [操作指南](Support/RigLab/START-HERE.md) · [源码构建与检查](Support/RigLab/BUILD.md)

Rig Lab 是基于 [Open Brush](https://github.com/icosa-foundation/open-brush) 的独立实验分支。当前支持 Windows x64、OpenXR 和桌面键鼠。同一仓库的默认分支维护另一个 PICO 项目。请从 **riglab 分支**查看本项目，下载时选择名称带 `riglab-` 的预发布版本。

![同一角色的两个实例保留各自的姿态，狐狸尾巴继续受风力影响](Support/RigLab/Images/poses.png)

## 在 VR 中摆姿

1. 解压到独立目录，启动 SteamVR 或其他 OpenXR 运行时，再运行 **RigLab.exe**。
2. 在高级模式打开 Labs，点关节图标，抓起面板放到手边。从模型库的 RigLab 目录添加人形或狐狸。
3. 开启骨骼摆姿。手柄前端的选择球对准骨段，轻按扳机选一根，按住扫过可多选。按住侧握键，抬起、压下或扭转手腕。松开再握能接着调整，点空白处清空选区。选中父骨时后代跟随，整条手臂一起选择时不会重复旋转。
4. 拖球调节风向，用滑条调强度。风力和身体碰撞可以分别关闭。要固定造型请关风。

![VR 模拟测试中的原生面板、风向球和风力滑条](Support/RigLab/Images/panel.png)

**键鼠操作**　运行 **Desktop.cmd**，按 **F8** 导入带蒙皮的 GLB、VRM 或选择示例。通过关节旋转环和三轴滑条精调姿态。骨骼菜单跟随应用语言，可使用 `--rig-zh` 或 `--rig-en` 指定语言。

<details>
<summary>查看中文版桌面界面</summary>

![中文版桌面关节列表、旋转环和风力面板](Support/RigLab/Images/desktop-zh.png)

</details>

## 作品存档与限制

用原有的保存作品功能即可。每个模型实例独立保存骨骼姿态、动态链、风向、风力和碰撞设置。重开作品时自动恢复，风力开启时会继续模拟。请保留“文档 → OB Rig Lab → Media Library → Models”里的原始模型。**用原版或旧版另存前请备份作品**，其他版本可能舍弃扩展数据，旧作品中从未保存过的姿态也无法恢复。

本版使用正向运动学，依赖模型已有的蒙皮和骨架。近乎竖直的骨段保留空间旋转方式。自定义约束、缺失末端、异常缩放及特殊裙装权重会影响效果。动态链使用 VRM 弹簧骨和名称推断，身体碰撞为近似计算，仍可能穿模。

发布包的 EXE 使用本地测试自签名。Windows 可能显示未知发布者，请核对发布页的 SHA-256 校验文件，无需安装证书。

## 开发说明与致谢

**AI 辅助编程**　kudoalbus 负责功能设计方向、VR 体验测试与反馈。OpenAI Codex 参与 C# 开发、调试、自动化检查、界面本地化、构建和文档编写。模拟手柄测试无法覆盖所有头显和骨架。

感谢 Icosa Foundation、Open Brush 社区和 Tilt Brush 原开发者。本项目独立维护，未获 Icosa Foundation 或 Google 官方背书。代码采用 [Apache 2.0](LICENSE)，示例模型及第三方组件的许可和来源见[署名说明](THIRD_PARTY_NOTICES.md)。
