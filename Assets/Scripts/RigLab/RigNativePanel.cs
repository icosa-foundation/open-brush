// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        internal static GameObject Element(Transform parent, string name, Vector3 pos)
        {
            var g = new GameObject(name) { layer = parent.gameObject.layer };
            g.transform.SetParent(parent, false);
            g.transform.localPosition = pos;
            return g;
        }
        internal static Material Flat(Color tint)
        {
            var mat = new Material(Shader.Find("Custom/PanelButton"));
            mat.mainTexture = Texture2D.whiteTexture;
            mat.color = tint;
            return mat;
        }
        internal float Strength => rig?.Wind ?? pendingPower;
        internal Vector3 Breeze => rig?.Direction ?? pendingWind;
        float pendingPower = .55f;
        Vector3 pendingWind = new Vector3(.95f, .16f, -.25f).normalized;
        bool pendingCollision = true, pendingSim;
        internal event System.Action BoneSettingsChanged;
        internal bool PoseToolEnabled => poseEnabled;
        internal bool WindEnabled => rig?.WindOn ?? pendingSim;
        internal bool CollisionEnabled => rig?.Collision ?? pendingCollision;
        internal bool MirrorEnabled => rig?.mirror == true;
        internal bool GroundEnabled => rig?.ground == true;

        internal void SetPoseTool(bool enabled)
        {
            if (rig == null)
            {
                ControllerConsoleScript.m_Instance.AddNewLine(RigText.Get("RIGLAB_ADD_A_RIGGED_MODEL_FROM_THE_LIBRARY_FIRST"));
                return;
            }
            if (enabled) BeginPose();
            else EndPose();
        }

        internal void SetWindEnabled(bool enabled)
        {
            pendingSim = enabled;
            if (rig == null) return;
            PauseForEdit();
            rig.WindOn = enabled;
            rig.ResetMotion();
        }

        internal void SetCollisionEnabled(bool enabled)
        {
            pendingCollision = enabled;
            if (rig == null) return;
            PauseForEdit();
            rig.Collision = enabled;
            rig.ResetMotion();
        }

        internal void SetPower(float strength)
        {
            pendingPower = Mathf.Clamp01(strength);
            if (rig != null)
                rig.Wind = pendingPower;
        }
        internal void SetWind(Vector3 direction)
        {
            pendingWind = direction.normalized;
            if (rig != null)
                rig.Direction = pendingWind;
        }
        internal void OpenFromLab(Transform from)
        {
            if (!NativePanels)
            {
                Toggle();
                return;
            }
            var manager = PanelManager.m_Instance;
            foreach (var entry in manager.GetAllPanels())
            {
                if (!entry.AvailableInCurrentMode || !(entry.m_Panel is ReferencePanel panel)) continue;
                if (!manager.IsPanelOpen(panel.Type))
                    SketchControlsScript.m_Instance.OpenPanelOfType(panel.Type, TrTransform.FromTransform(from));
                panel.ButtonPressed(ReferenceButton.Type.Models);
                var tab = panel.GetComponentInChildren<ReferencePanelModelTab>(true);
                if (tab) tab.ShowPoses(false);
                return;
            }
        }
    }
}
