// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        bool poseEnabled;
        BasePanel vrPanel;
        float nextScan;
        RigLines skeleton, chain, selection, contour;
        public static bool Posing => Instance != null && Instance.poseEnabled && Instance.rig != null &&
            Instance.rig.Live && Instance.vrPanel && Instance.vrPanel.gameObject.activeInHierarchy;
        void InitVr()
        {
            RefreshVrPanel();
            if (!vrPanel)
            {
                Debug.LogError("[RigLab] Missing native wind panel");
                return;
            }
            Debug.Log("[RigLab] Native PanelWidget=" + vrPanel.WidgetSibling + " headset=" + App.VrSdk.IsHmdInitialized());
            // Seed both demos without adding permanent model selectors to the VR panel.
            try
            {
                CopyToLibrary(Demo(true));
                CopyToLibrary(Demo(false));
                ModelCatalog.m_Instance.ForceCatalogScan();
            }
            catch (Exception ex) { Debug.LogWarning("[RigLab] sample library " + ex.Message); }
#if RIGLAB_CHECKS
            if (!PreviewVR)
                StartCoroutine(ReportDevices());
#endif
        }
        bool advanced;
        void RefreshVrPanel()
        {
            var manager = PanelManager.m_Instance;
            advanced = manager.AdvancedModeActive();
            libraryPanel=manager.GetAllPanels().FirstOrDefault(p=>p.m_Panel.Type==LibraryPanel&&p.AvailableInCurrentMode)?.m_Panel;
            vrPanel = manager.GetAllPanels().FirstOrDefault(p => p.m_Panel.Type == WindPanel &&
                p.AvailableInCurrentMode)?.m_Panel;
        }
#if RIGLAB_CHECKS
        IEnumerator ReportDevices()
        {
            for (int n = 0; n < 8; n++)
            {
                var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
                var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
                var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                head.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked, out var tracked);
                Debug.Log($"[RigLab] OpenXR HMD={head.name} valid={head.isValid} tracked={tracked} left={left.name} right={right.name} stereo={Eye.stereoEnabled}");
                if (tracked && left.isValid && right.isValid && Eye.stereoEnabled)
                    yield break;
                yield return new WaitForSecondsRealtime(2);
            }
        }
#endif
        void FindVrRig()
        {
            var widgets = Object.FindObjectsByType<ModelWidget>();
            foreach (var w in widgets)
            {
                if (w.Model == null || rigs.Any(r => r.widget == w && r.Live))
                    continue;
                if (!w.GetComponentsInChildren<SkinnedMeshRenderer>().Any(s => s.bones.Length > 0))
                    continue;
                var model = new RigModel(w) { WindOn = pendingSim, Collision = pendingCollision, Direction = pendingWind, Wind = pendingPower };
                if (!model.Live)
                    continue;
                rigs.Add(model);
                if (!poseEnabled || rig == null)
                    SelectRig(model);
                Debug.Log("[RigLab] Attached VR controls to " + model.joints.Count + " joints");
            }
            if (rig == null)
                SelectRig(rigs.LastOrDefault(r => r.Live));
        }
        void UpdateVr()
        {
            if (!PreviewVR && PanelManager.m_Instance && PanelManager.m_Instance.AdvancedModeActive() != advanced)
            {
                EndPose();
                RefreshVrPanel();
            }
            if (!vrPanel || App.CurrentState != App.AppState.Standard)
            {
                EndPose();
                return;
            }
            if (!PreviewVR && Keyboard.current != null && Keyboard.current.f8Key.wasPressedThisFrame)
            {
                if (vrPanel.gameObject.activeInHierarchy)
                    PanelManager.m_Instance.HidePanel(WindPanel);
                else
                {
                    var head = Eye.transform;
                    SketchControlsScript.m_Instance.OpenPanelOfType(WindPanel,
                        TrTransform.TRS(head.position + head.forward * 3.7f - head.right * 1.8f, head.rotation, 1));
                }
            }
            if ((!vrPanel.gameObject.activeInHierarchy || !vrPanel.WidgetSibling.Showing) && !(libraryPanel&&libraryPanel.gameObject.activeInHierarchy&&libraryPanel.WidgetSibling.Showing))
            {
                EndPose();
                return;
            }
            if (!PreviewVR && Time.unscaledTime > nextScan)
            {
                nextScan = Time.unscaledTime + .65f;
                FindVrRig();
            }
            if (rig == null || !rig.Live)
            {
                EndPose();
                return;
            }
            if (!vrPanel.gameObject.activeInHierarchy||!vrPanel.WidgetSibling.Showing)EndPose();
            if (!Posing || PreviewVR)
                return;
            UpdateSweep();
        }
        void DrawVrBones()
        {
            if (!Posing)
            {
                if (skeleton != null && skeleton.obj.activeSelf)
                {
                    skeleton.obj.SetActive(false);
                    chain.obj.SetActive(false);
                    selection.obj.SetActive(false);
                    contour.obj.SetActive(false);
                }
                return;
            }
            SilenceTool();
            if (skeleton == null)
            {
                contour = new RigLines(transform, "Rig outline", new Color(0, 0, 0, .92f), true);
                contour.material.renderQueue = 3969;
                skeleton = new RigLines(transform, "Rig skeleton", new Color(.88f, .88f, .88f, .94f), true);
                chain = new RigLines(transform, "Dynamic joints", new Color(.46f, .46f, .46f, .93f), true);
                selection = new RigLines(transform, "Selected joints", Color.white, true);
                selection.material.renderQueue = 3973;
            }
            skeleton.obj.SetActive(true);
            chain.obj.SetActive(true);
            selection.obj.SetActive(true);
            contour.obj.SetActive(true);
            foreach (var r in rigs)
            {
                if (!r.Live)
                    continue;
                float radius = Mathf.Clamp((Eye.transform.position - r.widget.transform.position).magnitude * .0047f, .012f, .07f);
                for (int i = 0; i < r.joints.Count; i++)
                {
                    var j = r.joints[i];
                    if (!j.bone)
                        continue;
                    bool marked = r == pickedModel && picked.Contains(i);
                    bool hover = r == hoverModel && hovered.Contains(i);
                    var lines = marked ? selection : j.dynamic ? chain : skeleton;
                    float dot = radius * (marked ? 1.75f : hover ? 1.25f : 1);
                    contour.Dot(j.bone.position, dot + radius * .5f);
                    lines.Dot(j.bone.position, dot);
                    if (j.parent >= 0 && j.skirt == r.joints[j.parent].skirt)
                    {
                        bool lit = r == pickedModel && picked.Contains(j.parent);
                        var shaft = lit ? selection : j.dynamic ? chain : skeleton;
                        float width = radius * (lit ? .64f : .25f);
                        contour.Tube(r.joints[j.parent].bone.position, j.bone.position, width + radius * .28f);
                        shaft.Tube(r.joints[j.parent].bone.position, j.bone.position, width);
                    }
                    if (marked || hover)
                    {
                        var eye = Eye.transform;
                        float ring = radius * (marked ? 2.9f : 1.95f);
                        contour.Ring(j.bone.position, eye.right, eye.up, ring, radius * .55f);
                        selection.Ring(j.bone.position, eye.right, eye.up, ring, radius * .25f);
                    }
                }
            }
            contour.Flush();
            skeleton.Flush();
            chain.Flush();
            selection.Flush();
        }
    }
}
#endif
