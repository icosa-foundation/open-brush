// SPDX-License-Identifier: Apache-2.0
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        static FieldInfo Field<T>(string name) => typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(typeof(T).Name, name);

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
        internal bool IsOn(int k) => k == 0 ? poseEnabled : k == 1 ? (rig?.WindOn ?? pendingSim) : (rig?.Collision ?? pendingCollision);
        internal void Change(int k)
        {
            if (k == 0)
            {
                if (rig == null)
                    Cycle(1);
                if (rig == null)
                {
                    ControllerConsoleScript.m_Instance.AddNewLine(RigText.Get("RIGLAB_ADD_A_RIGGED_MODEL_FROM_THE_LIBRARY_FIRST"));
                    return;
                }
                if (poseEnabled)
                    EndPose();
                else
                    BeginPose();
            }
            else if (k == 1)
            {
                pendingSim = !IsOn(k);
                if (rig != null)
                {
                    rig.WindOn = pendingSim;
                    rig.ResetMotion();
                }
            }
            else
            {
                pendingCollision = !IsOn(k);
                if (rig != null)
                {
                    rig.Collision = pendingCollision;
                    rig.ResetMotion();
                }
            }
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
            TogglePanel(BasePanel.PanelType.RigPosing, from);
        }

        internal void TogglePanel(BasePanel.PanelType type, Transform from)
        {
            var pm = PanelManager.m_Instance;
            if (pm.IsPanelOpen(type))
            {
                pm.DismissNonCorePanel(type);
                return;
            }
            if (rig == null)
                FindVrRig();
            SketchControlsScript.m_Instance.OpenPanelOfType(type, TrTransform.FromTransform(from));
        }
    }
}
