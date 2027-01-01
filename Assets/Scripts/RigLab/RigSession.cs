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
        }
        void Tick()
        {
            RestorePending();
            CheckPoseEdits();
            for (int i = rigs.Count - 1; i >= 0; i--)
            {
                var r = rigs[i];
                if (r.Live && App.CurrentState == App.AppState.Standard) r.strokeSkin?.RestoreWhenReady();
                if (!r.widget || !r.joints[0].bone)
                {
                    r.strokeSkin?.Detach();
                    rigs.RemoveAt(i);
                    continue;
                }
            }
            if (rig != null && !rig.Live)
                SelectRig(null);
        }
        static bool HasSkeleton(Transform root) => root &&
            (root.GetComponent<StandaloneRig>() ||
             root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s => s.bones.Length > 0));

        internal RigModel GetOrCreateRig(ModelWidget widget)
        {
            var model = rigs.Find(r => r.widget == widget && r.Live);
            if (model == null && widget && widget.Model != null &&
                HasSkeleton(widget.ExportModelRoot))
            {
                model = new RigModel(widget);
                if (model.Live)
                {
                    model.WindOn = pendingSim;
                    model.Collision = pendingCollision;
                    model.Direction = pendingWind;
                    model.Wind = pendingPower;
                    rigs.Add(model);
                }
            }
            return model != null && model.Live ? model : null;
        }

        internal bool TryGetRig(ModelWidget widget, out RigModel model)
        {
            model = GetOrCreateRig(widget);
            return model?.human?.Valid == true;
        }

        void SelectRig(RigModel r)
        {
            EndBonePick();
            CancelStrokePick();
            EndDrag();
            CheckPoseEdits(finish: true);
            editingControl = null;
            rig = r;
            OnRigChanged();
            TrackPose();
        }
        void Cycle(int delta)
        {
            var choices = Object.FindObjectsByType<ModelWidget>()
                .Where(w => w.Model != null && HasSkeleton(w.ExportModelRoot))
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
                    Notice(RigText.Get("RIGLAB_NO_USABLE_SKIN_JOINTS"));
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
            EndControlEdit(this);
        }
        static string Demo(bool human) => Path.Combine(App.ModelLibraryPath(), human ? "Dummy.glb" : "Fox.glb");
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
            string extension = Path.GetExtension(source);
            string file = Path.Combine(root, $"{stem}{extension}");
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
                file = Path.Combine(root, $"{stem}-{++n}{extension}");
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
            Notice(RigText.Get("RIGLAB_IMPORTING") + Path.GetFileNameWithoutExtension(source));
            yield return null;
            Model model = null;
            try
            {
                if (Path.GetExtension(source).ToLowerInvariant() is ".glb" or ".vrm" or ".vrma")
                    using (var f = new BinaryReader(File.OpenRead(source)))
                        if (f.ReadUInt32() != 0x46546C67 || f.ReadUInt32() != 2 || f.ReadUInt32() != f.BaseStream.Length)
                            throw new InvalidDataException(RigText.Get("RIGLAB_CHOOSE_A_COMPLETE_GLB_2_0_OR_VRM_FILE"));
                string relative = Path.GetRelativePath(App.ModelLibraryPath(), source).Replace('\\', '/');
                var path = Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal)
                    ? CopyToLibrary(source) : relative;
                model = ModelCatalog.m_Instance.GetModel(path) ?? new Model(path);
                if (!model.m_Valid)
                    model.LoadModel();
            }
            catch (Exception e) { Notice(RigText.Get("RIGLAB_IMPORT_FAILED") + e.Message); busy = false; yield break; }
            float deadline = Time.realtimeSinceStartup + 90;
            while (!model.m_Valid && !model.Error.HasValue && Time.realtimeSinceStartup < deadline)
                yield return null;
            if (!model.m_Valid)
            {
                Notice(RigText.Get("RIGLAB_LOAD_FAILED") + (model.Error?.message ?? RigText.Get("RIGLAB_TIMED_OUT")));
                busy = false;
                yield break;
            }
            try
            {
                if (!HasSkeleton(model.m_ModelParent))
                    throw new InvalidDataException(RigText.Get("RIGLAB_NO_SKIN_JOINTS_CHECK_EXPORT_SETTINGS"));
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
                    throw new InvalidDataException(RigText.Get("RIGLAB_NO_EDITABLE_JOINTS"));
                rigs.Add(r);
                SelectRig(r);
                FaceView();
                Notice(RigText.Get("RIGLAB_LOADED") + r.joints.Count + RigText.Get("RIGLAB_JOINTS") + r.joints.Count(j => j.dynamic) + RigText.Get("RIGLAB_DYNAMIC_BONES"));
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
                RecordMove(FinishMove(w, before));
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
            var move = FinishMove(w, before);
            RecordMove(FinishMove(other.widget, otherBefore, move));
        }
        Vector3 Pivot => rig.widget.transform.TransformPoint(rig.widget.MeshBounds.center);
        void CenterAt(Vector3 spot)
        {
            rig.widget.transform.position += spot - Pivot;
        }

        string[] importFiles;
        int importIndex;
        bool importingMotion;

#if (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
        internal static bool HasNativePicker => true;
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
        void PickFile(bool motion=false)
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
                string patterns = string.Join(";", ModelCatalog.RigExtensions().Select(ext => $"*{ext}"));
                dlg.filter = Marshal.StringToHGlobalUni(motion
                    ? "Motion (*.bvh;*.vrma;*.vpd;*.glb;*.json)\0*.bvh;*.vrma;*.vpd;*.glb;*.json\0\0"
                    : $"Rigged models ({patterns})\0{patterns}\0\0");
                dlg.initialDir = Marshal.StringToHGlobalUni(motion?BookDir:App.ModelLibraryPath());
                dlg.title = Marshal.StringToHGlobalUni(motion?RigText.Get("RIGLAB_IMPORT_MOTION_DIALOG"):RigText.Get("RIGLAB_IMPORT_MODEL"));
                if (GetOpenFileNameW(ref dlg))
                {
                    var file=Marshal.PtrToStringUni(dlg.file);
                    if(motion)ImportMotion(file);else StartLoad(file);
                }
                else if (CommDlgExtendedError() != 0)
                    Notice(RigText.Get("RIGLAB_FILE_DIALOG_UNAVAILABLE_USE_THE_LIBRARY"));
            }
            catch (Exception ex) { if(motion)BookNotice(ex.Message);else Notice(ex.Message); }
            finally
            {
                Marshal.FreeHGlobal(dlg.file);
                Marshal.FreeHGlobal(dlg.filter);
                Marshal.FreeHGlobal(dlg.initialDir);
                Marshal.FreeHGlobal(dlg.title);
            }
        }
#else
        internal static bool HasNativePicker => false;

        void PickFile(bool motion = false)
        {
            if (busy) return;
            string root = motion ? BookDir : App.ModelLibraryPath();
            var extensions = motion ? new[] { ".bvh", ".vrma", ".vpd", ".glb", ".json" }
                                    : ModelCatalog.RigExtensions();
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

#endif

        void DrawImportFiles(Rect window)
        {
            string root = importingMotion ? BookDir : App.ModelLibraryPath();
            Rect R(float x, float y, float w) => new Rect(window.x + x, window.y + y, w, 32);
            Label(R(18, 58, 360), root, 12, Muted);
            if (importFiles.Length == 0)
                Label(R(18, 98, 360), RigText.Get("RIGLAB_NO_COMPATIBLE_FILES_IN_THIS_FOLDER"), 14, Light);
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
            if (Button(R(100, bottom, 194), RigText.Get("RIGLAB_CANCEL"))) importFiles = null;
            if (importFiles != null && importIndex + rows < importFiles.Length && Button(R(318, bottom, 60), "›"))
                importIndex += rows;
        }
    }
}
