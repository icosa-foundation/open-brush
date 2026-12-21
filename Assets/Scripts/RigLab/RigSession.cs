// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        // A VRM file uses the glTF 2.0 binary container. Preserve the actual library filename.
        public static string ImportExtension(string ext) => ext == ".vrm" ? ".glb" : ext;
        readonly List<RigModel> rigs = new List<RigModel>();
        RigModel rig;
        Camera Eye => App.VrSdk.GetVrCamera();
        bool busy;
        string status = "";
        float noticeUntil;
        void Notice(string s)
        {
            status = s;
            noticeUntil = Time.unscaledTime + 5;
            Debug.Log("[RigLab] " + s);
        }
        void Tick()
        {
            RestorePending();
            CheckPoseEdits();
            for (int i = rigs.Count - 1; i >= 0; i--)
            {
                var r = rigs[i];
                if (!r.widget || !r.joints[0].bone)
                {
                    rigs.RemoveAt(i);
                    continue;
                }
                if (r.Live) {
                    r.Advance(Time.unscaledDeltaTime);
                    r.Step(Time.unscaledDeltaTime, Time.unscaledTime);
                }
            }
            if (rig != null && !rig.Live)
                SelectRig(null);
        }
        void SelectRig(RigModel r)
        {
            CheckPoseEdits();
            if(rig!=r)photoRequest++;
            rig = r;
            OnRigChanged();
            TrackPose();
        }
        void Cycle(int delta)
        {
            var choices = Object.FindObjectsByType<ModelWidget>()
                .Where(w => w.Model != null && w.GetComponentsInChildren<SkinnedMeshRenderer>().Any(s => s.bones.Length > 0))
                .OrderBy(w => w.GetEntityId().ToString()).ToList();
            if (choices.Count == 0)
            {
                SelectRig(null);
                return;
            }
            int i = rig == null ? -1 : choices.IndexOf(rig.widget);
            var w = choices[i < 0 ? choices.Count - 1 : (i + choices.Count + delta) % choices.Count];
            if (rig != null && w == rig.widget)
                return;
            var r = rigs.Find(a => a.widget == w && a.Live);
            if (r == null)
            {
                r = new RigModel(w);
                if (!r.Live)
                {
                    Notice(RigText.Pick("No usable skin joints", "模型没有可用的蒙皮骨骼"));
                    return;
                }
                rigs.Add(r);
            }
            SelectRig(r);
        }
        void Enter()
        {
            if (rig == null)
                Cycle(1);
        }
        void Leave()
        {
            EndDrag();
        }
#if UNITY_ANDROID && !UNITY_EDITOR
        static readonly Dictionary<string, string> cachedAssets = new Dictionary<string, string>();
#endif
        static string RigAsset(string name)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (cachedAssets.TryGetValue(name, out var path) && File.Exists(path))
                return path;
            using var storage = new AndroidJavaClass("foundation.icosa.openbrush.DirectStorage");
            return cachedAssets[name] = storage.CallStatic<string>("cacheRigAsset", Application.buildGUID, name);
#else
            return Path.Combine(Application.streamingAssetsPath, "RigLab", name);
#endif
        }

        static string Demo(bool human) => RigAsset(human ? "HairSample.glb" : "Fox.glb");
        void StartLoad(string path)
        {
            if (busy || string.IsNullOrEmpty(path))
                return;
            var old = rigs.Find(r => r.Live && r.IsDemo && r.DemoSource == path);
            if (old != null && (path == Demo(true) || path == Demo(false)))
            {
                SelectRig(old);
                FaceView();
                return;
            }
            StartCoroutine(LoadRig(path));
        }
        static string CopyToLibrary(string source)
        {
            var root = Path.Combine(App.ModelLibraryPath(), "RigLab");
            Directory.CreateDirectory(root);
            string stem = Path.GetFileNameWithoutExtension(source);
            string file = Path.Combine(root, stem + ".glb");
            // Preserve an existing asset if two files have the same name.
            int n = 1;
            while (File.Exists(file))
            {
                if (Path.GetFullPath(file).Equals(Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                    break;
                if (new FileInfo(file).Length == new FileInfo(source).Length)
                {
                    using (var hash = System.Security.Cryptography.SHA256.Create())
                    using (var a = File.OpenRead(file))
                    using (var b = File.OpenRead(source))
                        if (hash.ComputeHash(a).SequenceEqual(hash.ComputeHash(b)))
                            break;
                }
                file = Path.Combine(root, stem + "-" + (++n) + ".glb");
            }
            if (!File.Exists(file))
                File.Copy(source, file);
            return "RigLab/" + Path.GetFileName(file);
        }
        IEnumerator LoadRig(string source)
        {
            if (busy)
                yield break;
            busy = true;
            Notice(RigText.Pick("Importing  ", "正在导入  ") + Path.GetFileNameWithoutExtension(source));
            yield return null;
            Model model = null;
            try
            {
                using (var f = new BinaryReader(File.OpenRead(source)))
                    if (f.ReadUInt32() != 0x46546C67 || f.ReadUInt32() != 2 || f.ReadUInt32() != f.BaseStream.Length)
                        throw new InvalidDataException(RigText.Pick("Choose a complete GLB 2.0 or VRM file", "请选择完整的 GLB 2.0 或 VRM 文件"));
                var path = CopyToLibrary(source);
                model = ModelCatalog.m_Instance.GetModel(path) ?? new Model(path);
                if (!model.m_Valid)
                    model.LoadModel();
            }
            catch (Exception e) { Notice(RigText.Pick("Import failed · ", "导入失败 · ") + e.Message); busy = false; yield break; }
            float deadline = Time.realtimeSinceStartup + 90;
            while (!model.m_Valid && !model.Error.HasValue && Time.realtimeSinceStartup < deadline)
                yield return null;
            if (!model.m_Valid)
            {
                Notice(RigText.Pick("Load failed · ", "载入失败 · ") + (model.Error?.message ?? RigText.Pick("Timed out", "超时")));
                busy = false;
                yield break;
            }
            try
            {
                if (!model.m_ModelParent.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s => s.bones.Length > 0))
                    throw new InvalidDataException(RigText.Pick("No skin joints. Check export settings.", "没有蒙皮骨骼，请检查导出选项"));
                var cam = Eye;
                var spawn = TrTransform.TRS(cam.transform.position + cam.transform.forward * 8, cam.transform.rotation, 1);
                var cmd = new CreateWidgetCommand(WidgetManager.m_Instance.ModelWidgetPrefab, spawn, null, true);
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
                var w = (ModelWidget)cmd.Widget;
                w.Model = model;
                w.LoadingFromSketch = true;
                w.Show(true, false);
                w.SetSignedWidgetSize(w.InitSize_CS);
                cmd.SetWidgetCost(w.GetTiltMeterCost());
                WidgetManager.m_Instance.WidgetsDormant = false;
                var r = new RigModel(w) { DemoSource = source == Demo(true) || source == Demo(false) ? source : null };
                if (!r.Live)
                    throw new InvalidDataException(RigText.Pick("No editable joints", "没有可编辑的关节"));
                rigs.Add(r);
                SelectRig(r);
                FaceView();
                Notice(RigText.Pick("Loaded  ", "已载入  ") + r.joints.Count + RigText.Pick(" joints  ·  ", " 个关节  ·  ") + r.joints.Count(j => j.dynamic) + RigText.Pick(" dynamic bones", " 个动态骨"));
            }
            catch (Exception ex) { Debug.LogException(ex); Notice(ex.Message); }
            busy = false;
        }
        void FaceView()
        {
            if (rig == null)
                return;
            var cam = Eye;
            var w = rig.widget;
            var before = w.LocalTransform;
            w.transform.rotation = cam.transform.rotation *
                Quaternion.Euler(0, rig.DemoSource == Demo(false) ? -68 : 0, 0);
            float dist = Mathf.Max(8, cam.nearClipPlane * 5);
            float available = 1 - PanelWidth * Scale / Screen.width;
            var spot = cam.ViewportToWorldPoint(new Vector3(available * .5f, .51f, dist));
            float height = 2 * dist * Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad * .5f);
            float size = height * .75f * Mathf.Min(1, (Screen.width - PanelWidth * Scale) / Screen.height);
            w.SetSignedWidgetSize(size / rig.extent / Mathf.Max(.0001f, Mathf.Abs(w.transform.parent.lossyScale.x)));
            CenterAt(spot);
            // Only arrange this session's two bundled examples, never reposition unrelated assets.
            var other = rig.IsDemo ? rigs.FirstOrDefault(a => a != rig && a.Live && a.IsDemo) : null;
            if (other == null)
            {
                if (before != w.LocalTransform)
                    NotifySketchEdit();
                return;
            }
            var otherBefore = other.widget.LocalTransform;
            foreach (var r in new[] { other, rig })
            {
                var t = r.widget.transform;
                bool person = r.DemoSource == Demo(true);
                float max = height * Mathf.Min(.53f, available * cam.aspect * .43f);
                r.widget.SetSignedWidgetSize(max * (person ? 1 : .91f) / r.extent / Mathf.Max(.0001f, Mathf.Abs(t.parent.lossyScale.x)));
                t.position += cam.ViewportToWorldPoint(new Vector3(available * (person ? .27f : .74f), person ? .53f : .465f, dist)) - t.TransformPoint(r.widget.MeshBounds.center);
            }
            if (before != w.LocalTransform || otherBefore != other.widget.LocalTransform)
                NotifySketchEdit();
        }
        Vector3 Pivot => rig.widget.transform.TransformPoint(rig.widget.MeshBounds.center);
        void CenterAt(Vector3 spot)
        {
            rig.widget.transform.position += spot - Pivot;
        }

#if (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
        // Use the native, Unicode Windows open dialog. A copy becomes the sketch's local media.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileDialog
        {
            public int size;
            public IntPtr owner, instance, filter, custom;
            public int customMax, filterIndex;
            public IntPtr file;
            public int fileMax;
            public IntPtr titleBuffer;
            public int titleMax;
            public IntPtr initialDir, title;
            public int flags;
            public short offset, extension;
            public IntPtr defExt, data, hook, template, reserved;
            public int reserved2, flagsEx;
        }
        [DllImport("comdlg32.dll", ExactSpelling = true, SetLastError = true)]
        static extern bool GetOpenFileNameW(ref FileDialog request);
        [DllImport("comdlg32.dll")] static extern uint CommDlgExtendedError();
        [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        void PickFile(bool motion=false,bool photo=false)
        {
            if (busy)
                return;
            var dlg = new FileDialog
            {
                owner = GetActiveWindow(), filterIndex = 1, fileMax = 32768,
                flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008
            };
            dlg.size = Marshal.SizeOf(dlg);
            try
            {
                dlg.file = Marshal.AllocHGlobal(dlg.fileMax * 2);
                Marshal.WriteInt16(dlg.file, 0);
                dlg.filter = Marshal.StringToHGlobalUni(photo?"Photo (*.jpg;*.jpeg;*.png)\0*.jpg;*.jpeg;*.png\0\0":motion?"Motion (*.bvh;*.vrma;*.vpd;*.glb;*.json)\0*.bvh;*.vrma;*.vpd;*.glb;*.json\0\0":"Rigged models (*.glb;*.vrm)\0*.glb;*.vrm\0\0");
                dlg.initialDir = Marshal.StringToHGlobalUni(photo?ImageFolder:motion?BookDir:App.ModelLibraryPath());
                dlg.title = Marshal.StringToHGlobalUni(photo?RigText.Pick("Photo pose · Local processing","照片识别 · 本机处理"):motion?RigText.Pick("Import motion","导入动作"):RigText.Pick("Rig Lab · Open a skinned GLB / VRM", "Rig Lab · 选择带蒙皮的 GLB / VRM"));
                if (GetOpenFileNameW(ref dlg))
                {
                    var file=Marshal.PtrToStringUni(dlg.file);
                    if(photo)BeginPhoto(file);else if(motion)ImportMotion(file);else StartLoad(file);
                }
                else if (CommDlgExtendedError() != 0)
                    Notice(RigText.Pick("File dialog unavailable. Use the library.", "文件窗口无法打开，请使用素材库"));
            }
            catch (Exception ex) { if(motion||photo)BookNotice(ex.Message);else Notice(ex.Message); }
            finally
            {
                Marshal.FreeHGlobal(dlg.file);
                Marshal.FreeHGlobal(dlg.filter);
                Marshal.FreeHGlobal(dlg.initialDir);
                Marshal.FreeHGlobal(dlg.title);
            }
        }
#else
        // Browse the same local media folders that Open Brush uses for import.
        string[] importFiles;
        int importIndex;
        bool importingMotion;

        void PickFile(bool motion = false, bool photo = false)
        {
            if (busy || photo) return;
            string root = motion ? BookDir : App.ModelLibraryPath();
            var extensions = motion ? new[] { ".bvh", ".vrma", ".vpd", ".glb", ".json" }
                                    : new[] { ".glb", ".vrm" };
            try
            {
                Directory.CreateDirectory(root);
                importFiles = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(path => extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                        && !path.EndsWith(".pose.json", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
                importingMotion = motion;
                importIndex = 0;
            }
            catch (Exception e) { Notice(e.Message); }
        }

        void DrawImportFiles(Rect window)
        {
            string root = importingMotion ? BookDir : App.ModelLibraryPath();
            Rect R(float x, float y, float w) => new Rect(window.x + x, window.y + y, w, 32);
            Label(R(18, 58, 360), root, 12, Muted);
            if (importFiles.Length == 0)
                Label(R(18, 98, 360), RigText.Pick("No compatible files in this folder", "此文件夹中没有可用文件"), 14, Light);
            int rows = Mathf.Max(1, (int)((window.height - 140) / 36));
            for (int i = 0; i < rows && importIndex + i < importFiles.Length; ++i)
            {
                var file = importFiles[importIndex + i];
                if (!Button(R(18, 94 + i * 36, 360), Path.GetRelativePath(root, file))) continue;
                importFiles = null;
                try
                {
                    if (importingMotion) ImportMotion(file);
                    else StartLoad(file);
                }
                catch (Exception ex) { Notice(ex.Message); }
                return;
            }
            float bottom = window.height - 42;
            if (importIndex > 0 && Button(R(18, bottom, 60), "‹")) importIndex -= rows;
            if (Button(R(100, bottom, 194), RigText.Pick("Cancel", "取消"))) importFiles = null;
            if (importFiles != null && importIndex + rows < importFiles.Length && Button(R(318, bottom, 60), "›"))
                importIndex += rows;
        }
#endif
    }
}
