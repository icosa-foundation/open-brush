# Rig Lab · Windows alpha

An independent community build by kudoalbus based on [Open Brush](https://github.com/icosa-foundation/open-brush). Report Rig Lab problems on the [riglab branch](https://github.com/kudoalbus/open-brush-space-pro/tree/riglab). The repository also hosts a separate PICO project.

1. Unzip into a new folder. Keep the executable, DLLs, data and Support together. Leave other installations untouched.
2. For VR, start your OpenXR runtime first, wake the controllers and run **RigLab.exe**. For mouse and keyboard run **Desktop.cmd**. The optional switches `--rig-en` and `--rig-zh` override the language of the Rig Lab controls.
3. In VR use Advanced Mode → Labs → the joint icon. Add HairSample or Fox from the RigLab folder in the model library. Toggle posing. Aim the sphere at a bone, tap the trigger for one segment or hold and sweep. Hold the same hand's grip and rotate the wrist. Releasing the grip keeps the selection. Tap empty space to clear it.
4. Move the wind globe to aim and the slider to adjust strength. Wind and body collisions have separate switches. Disabling collision allows clipping. Disable wind for a still pose.
5. On desktop, press **F8**, import a skinned GLB or VRM, or choose a sample. Select a joint and drag a ring or a rotation slider. Right drag orbits the model, middle drag pans and the wheel zooms.
6. Save the entire sketch. Each edited instance keeps its own pose and wind settings. Keep the source media under Documents → OB Rig Lab → Media Library → Models. Back up your sketch before editing it in a different version. A version that does not understand the pose metadata may discard it when saving.

The published alpha uses a self-signed test certificate. Windows may show an unknown publisher. Compare the ZIP hash with the published SHA-256 checksum. You do not need to install a certificate. Locally built copies are unsigned by default.

Open **Pose library** in the F8 window or tap the figure at the top right of the VR wind panel. Pick a body region, then select a thumbnail. Drag the timeline to pause or use the frame buttons. Save the sketch to freeze all the models at the current frame. Use **Save frame** for a reusable humanoid pose. Put custom files directly in Documents → OB Rig Lab → Media Library → Rig Poses and refresh the library.

**Photo pose** uses the bundled CPU models. Select a humanoid and a body region. On desktop choose **Photo** in the pose library. In VR, **Photo** opens a local picker with images from Media Library / Images and Media Library / Rig Poses. Choose **File** for the Windows picker. Use single-person JPG or PNG photos with clear hands. The reader returns landmarks locally. Only the resulting pose is saved with your sketch.

## 简体中文

这是 kudoalbus 基于 Open Brush 开发的独立社区实验版。仓库中的 PICO 版本使用另一个分支。

1. 解压到新目录，保留 EXE 旁的全部文件。启动 OpenXR 运行时并唤醒手柄后运行 **RigLab.exe**。键鼠版运行 **Desktop.cmd**。可加 `--rig-zh` 强制使用中文骨骼菜单，或用 `--rig-en` 切换英文。
2. VR 高级模式下打开 Labs，点击关节图标。在模型库 RigLab 目录添加人形或狐狸。开启骨骼摆姿，把选择球对准骨段，点按扳机选择单根，按住扫过可多选。握住同一手柄的侧键转动手腕。松开保留选区，点空白处清空。
3. 拖动球体调整风向，滑条调节强度。关闭碰撞允许穿模。要固定姿态请先关风。桌面按 **F8**，点选关节后拖转环或滑条。
4. 保存整个作品即可记住每个实例各自的姿态和风场。请保留“文档 → OB Rig Lab → Media Library → Models”里的原始模型。使用原版或旧版打开前请先备份作品，重新保存可能丢失这些额外数据。
5. 发布包使用测试自签名，Windows 可能提示未知发布者。核对发布页的 ZIP 校验值即可，无需安装证书。

### 姿势库和动作

双击 **PoseDemo.cmd** 可在桌面直接试用。空场景中会载入示例人物，停在舞蹈的第 0.37 秒。正常启动程序不会自动添加人物。

1. 桌面按 **F8 → 人形示例 → 姿势库**。已有角色时，用模型名称两侧的箭头切换。VR 中打开骨骼面板，点右上角的人形图标，弹出的姿势库可单独拿取。用顶行箭头切换分类，缩略图两侧的箭头翻页，点分类名称可直达收藏夹。
2. 先选全身、上身、下身或手势，再点缩略图。镜像会左右对调。落地按脚和脚趾的最低关节校正高度，跳跃、躺姿或需要保留原始高度变化时可关闭。体型、手指和关节轴不同的模型可能需要微调。
3. 进入 **动画** 选择动作，或点 **自带动画** 使用模型的默认片段。拖动时间轴即暂停，按 −1 或 +1 逐帧查看。分段调整时，先暂停再用骨骼工具微调。再次播放会按动作数据更新相应部位。
4. **保存作品** 会把每个角色当前的骨骼姿态和时间点写入同一个 .tilt。播放时也可直接保存。重新打开时动作定格，暂停风力以保留头发和衣摆。需要动态效果时重新打开风力。原始模型仍要保留在素材库中。即使删掉外部动作，存档也能保留这一帧。继续播放需要原动作文件。
5. **存当前帧** 单独保存可复用的人形姿势，在「我的」里调用。点击星号可收藏或取消收藏。自己的姿势、收藏和导入的动作位于「文档 → OB Rig Lab → Media Library → Rig Poses」。把文件直接放在这一层，再点刷新。软件只扫描这一层。骨骼工具的专用姿态文件也存放在这里。
6. 桌面点 **＋文件**，VR 点 **导入**，可选择 BVH、VRMA、VPD、含人形动画的 GLB 或本版姿势库的 JSON。文件上限 32 MB。VRMA 与 GLB 读取首个动画和内嵌数据，按每秒 30 帧采样，最长 5 分钟。VPD 支持常用日文骨名，不计算 MMD 的 IK、表情或物理效果。

内置 100 个姿势和 35 段动作，适用于可识别的人形骨架。非人形模型可使用自身动画、手动摆姿和作品存档。跨模型套用不会自动匹配道具、地形或解决关节穿插。

### 照片识别

1. 在场景里放入带骨骼的人形模型。打开姿势库，切换到目标模型，选择全身、上身、下身或手势。
2. VR 中点击 **照片识别**，用手柄点照片缩略图。照片可以放在「文档 → OB Rig Lab → Media Library → Images」或同级的「Rig Poses」中。点刷新重新扫描。点「选图」可在电脑上浏览其他文件夹。桌面版的「照片识别」直接弹出选图窗口。
3. 识别结果会应用到当前模型。点「撤销」退回，或用手柄微调。点「存帧」保存到「我的」。保存作品会保留姿势，重新打开不需要原图。

支持 JPG、JPEG 和 PNG，文件不超过 48 MiB，最多 6400 万像素，短边至少 48 像素。每次识别一人。全身照请尽量拍全肩、肘、手腕和脚踝。手指需要清晰可见，且目标模型有相应骨骼。单独的手部特写会保留手臂和手腕朝向。自拍镜像、遮挡、透视、衣服和道具可能需要手动修正。建议选清晰的单人照片，避免多人合照。

识别和预览均在 Windows 本机运行。请保留程序旁的 Support/RigPhoto 文件夹。无需安装 Python 或配置云服务。照片识别功能不会上传原图，也不会将图片或关键点数据写入存档。

## Credits and AI assistance / 署名与 AI 辅助说明

OpenAI Codex assisted with programming, debugging, localization, automated checks and documentation. kudoalbus provided the feature direction and VR feedback. This alpha is independent of the Icosa Foundation and Google. See LICENSE, NOTICE and THIRD_PARTY_NOTICES.md for component and model credits.

本项目使用 OpenAI Codex 辅助编程、调试、本地化、自动化测试和文档编写。kudoalbus 提出功能需求并反馈 VR 体验。感谢 Open Brush 社区和 Tilt Brush 原作者。
