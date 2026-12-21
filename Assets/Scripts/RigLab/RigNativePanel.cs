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
        // Use a distinct, stable panel ID. AdvancedPanelDiskLayout accepts numeric enum values.
        internal const BasePanel.PanelType WindPanel = (BasePanel.PanelType)20303;
        static FieldInfo Field<T>(string name) => typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(typeof(T).Name, name);

        // Called before the stock PanelManager builds its panel list and its gaze arrays.
        public static void PreparePanels(PanelManager manager)
        {
            if (App.Config.m_SdkMode != SdkMode.UnityXR)
                return;
            var mapField = Field<PanelManager>("m_PanelMap");
            var keys = (PanelMapKey[])mapField.GetValue(manager);
            if (keys.Any(k => k.m_PanelPrefab && k.m_PanelPrefab.GetComponent<BasePanel>()?.Type == WindPanel))
                return;
            // Both runtime panels reuse the desktop Labs slider, absent from LabsMobile.
            var key = keys.First(k => k.m_PanelPrefab && k.m_PanelPrefab.GetComponent<BasePanel>()?.Type == BasePanel.PanelType.Labs);
            var staging = new GameObject("RigLab runtime template");
            staging.SetActive(false);
            staging.transform.SetParent(manager.transform, false);
            var obj = Instantiate(key.m_PanelPrefab, staging.transform, false);
            obj.name = "RigWind";
            obj.SetActive(false);
            var panel = obj.GetComponent<BasePanel>();
            Field<BasePanel>("m_PanelType").SetValue(panel, WindPanel);
            Field<BasePanel>("m_PanelDescription").SetValue(panel, "Rig Lab");
            Field<BasePanel>("m_LocalizedPanelDescription").SetValue(panel, new UnityEngine.Localization.LocalizedString("Strings", "RIGLAB_PANEL_TITLE"));
            // Keep the original baked outline instead of the optional cyan tutorial border.
            Field<BasePanel>("m_PromoBorders").SetValue(panel, Array.Empty<MeshRenderer>());
            panel.ClearBeginFixed();
            var mesh = panel.m_Mesh.transform;
            for (int i = mesh.childCount - 1; i >= 0; i--)
            {
                var t = mesh.GetChild(i);
                if (t.name == "Border" || t.name == "MeshCollider" || t.name == "HighlightMesh" || t.name == "Slider_CameraMode")
                    continue;
                Object.DestroyImmediate(t.gameObject);
            }
            var book=Instantiate(obj,staging.transform,false);
            book.name="RigLibrary";
            var bp=book.GetComponent<BasePanel>();
            Field<BasePanel>("m_PanelType").SetValue(bp,LibraryPanel);
            Field<BasePanel>("m_PanelDescription").SetValue(bp, "Pose Library");
            Field<BasePanel>("m_LocalizedPanelDescription").SetValue(bp, new UnityEngine.Localization.LocalizedString("Strings", "RIGLAB_POSE_LIBRARY"));
            var bookMesh=bp.m_Mesh.transform;
            Object.DestroyImmediate(bookMesh.Find("Slider_CameraMode").gameObject);
            MakeLibraryPanel(bookMesh);
            // Retain the stock knob, rails, end caps, hit box, PanelWidget and border.
            var slider = mesh.Find("Slider_CameraMode");
            var previous = slider.GetComponent<BaseSlider>();
            var knob = previous.m_Nob;
            var rail = Field<BaseSlider>("m_Mesh").GetValue(previous);
            var desc = Field<UIComponent>("m_DescriptionType").GetValue(previous);
            Object.DestroyImmediate(previous);
            slider.name = "Wind strength";
            slider.localPosition = new Vector3(0, -.613f, .047f);
            slider.localScale = new Vector3(3.95f, 2.7f, 2.7f);
            var strength = slider.gameObject.AddComponent<RigStrength>();
            strength.m_Nob = knob;
            Field<BaseSlider>("m_Mesh").SetValue(strength, rail);
            Field<UIComponent>("m_DescriptionType").SetValue(strength, desc);
            foreach (var cap in slider.GetComponentsInChildren<SliderEndCapScript>(true))
            {
                bool plus = cap.transform.localPosition.x > 0;
                cap.transform.localPosition = new Vector3(plus ? .135f : -.135f, 0, 0);
                cap.transform.localScale = new Vector3(.19f, .28f, .25f);
                cap.m_Icon = Glyph(plus ? 4 : 3);
            }
            for (int k = 0; k < 3; k++)
            {
                var button = Element(mesh, "Rig toggle " + k, new Vector3((k - 1.5f) * .333f, .585f, .043f));
                button.transform.localScale = Vector3.one * .297f;
                button.AddComponent<MeshFilter>().sharedMesh = IconQuad();
                button.AddComponent<MeshRenderer>().sharedMaterial = Flat(Color.white);
                button.AddComponent<BoxCollider>().size = new Vector3(1, 1, .07f);
                button.AddComponent<RigSwitch>().kind = k;
            }
            BookQuad(mesh,"Pose library",.5f,.585f,.297f,.297f).AddComponent<RigOpenBook>();
            var globe = Element(mesh, "Wind direction", new Vector3(0, -.012f, .04f));
            globe.AddComponent<BoxCollider>().size = new Vector3(.83f, .785f, .055f);
            globe.AddComponent<RigBall>();
            key.m_PanelPrefab = obj;
            key.m_Basic = true;
            key.m_Advanced = true;
            key.m_ModeVr = true;
            key.m_ModeQuest = true;
            Array.Resize(ref keys, keys.Length + 1);
            keys[keys.Length - 1] = key;
            var bookKey = key;
            bookKey.m_PanelPrefab = book;
            Array.Resize(ref keys, keys.Length + 1);
            keys[keys.Length - 1] = bookKey;
            mapField.SetValue(manager, keys);
        }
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
        static Mesh IconQuad()
        {
            var q = new Mesh { name = "Rig control face" };
            q.vertices = new[] { new Vector3(-.5f, -.5f, -.04f), new Vector3(-.5f, .5f, -.04f), new Vector3(.5f, .5f, -.04f), new Vector3(.5f, -.5f, -.04f) };
            q.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            q.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            q.RecalculateBounds();
            return q;
        }
        static readonly Texture2D[] glyphs = new Texture2D[5];
        internal static Texture2D Glyph(int kind)
        {
            if (glyphs[kind])
                return glyphs[kind];
            var tex = new Texture2D(128, 128, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 128; x++)
                {
                    var p = new Vector2(x, y);
                    bool Stroke(float a, float b, float c, float d, float r = 4) => Segment(p, new Vector2(a, b), new Vector2(c, d)) < r;
                    bool Circle(float a, float b, float radius, float line) => Mathf.Abs((p - new Vector2(a, b)).magnitude - radius) < line;
                    bool mark;
                    switch (kind)
                    {
                        case 0:
                            mark = Circle(33, 28, 11, 4) || Circle(48, 77, 11, 4) || Circle(96, 100, 11, 4) ||
                                Stroke(36, 39, 44, 65) || Stroke(59, 82, 85, 95);
                            break;
                        case 1:
                            mark = Stroke(22, 65, 98, 65) || Stroke(32, 84, 68, 84) || Stroke(30, 46, 78, 46) ||
                                (Circle(68, 96, 12, 4) && (x > 68 || y > 95)) || (Circle(98, 78, 13, 4) && (x > 98 || y > 78)) ||
                                (Circle(78, 33, 13, 4) && (x > 78 || y < 33));
                            break;
                        case 2:
                            mark = Stroke(64, 108, 100, 95) || Stroke(64, 108, 28, 95) || Stroke(28, 95, 30, 61) || Stroke(100, 95, 98, 61) ||
                                Stroke(30, 61, 41, 38) || Stroke(98, 61, 87, 38) || Stroke(41, 38, 64, 20) || Stroke(87, 38, 64, 20) ||
                                Stroke(46, 67, 59, 54) || Stroke(59, 54, 83, 79);
                            break;
                        default:
                            mark = Stroke(28, 64, 100, 64, 6) || (kind == 4 && Stroke(64, 28, 64, 100, 6));
                            break;
                    }
                    var color = mark ? Color.white : Color.black;
                    if (kind < 3 && new Vector2(Mathf.Max(0, Mathf.Abs(x - 64) - 48), Mathf.Max(0, Mathf.Abs(y - 64) - 48)).magnitude > 15)
                        color = Color.clear;
                    tex.SetPixel(x, y, color);
                }
            tex.Apply();
            glyphs[kind] = tex;
            return tex;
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
            var pm = PanelManager.m_Instance;
            if (pm.IsPanelOpen(WindPanel))
            {
                pm.DismissNonCorePanel(WindPanel);
                EndPose();
                return;
            }
            if (rig == null)
                FindVrRig();
            SketchControlsScript.m_Instance.OpenPanelOfType(WindPanel, TrTransform.FromTransform(from));
        }
    }

    public sealed class RigSwitch : BaseButton
    {
        public int kind;
        int state = -1;
        UnityEngine.Localization.Locale lastLocale;
        protected override void Awake()
        {
            m_AtlasTexture = false;
            m_DescriptionText = kind == 0 ? RigText.Get("RIGLAB_CONTROLLER_POSING") : kind == 1 ? RigText.Get("RIGLAB_WIND_SIMULATION") : RigText.Get("RIGLAB_BODY_COLLISION");
            m_ToggleButton = true;
            m_ButtonTexture = RigLab.Glyph(kind);
            base.Awake();
        }
        protected override void OnButtonPressed()
        {
            RigLab.Instance.Change(kind);
            Sync();
        }
        void LateUpdate()
        {
            Sync();
        }
        void Sync()
        {
            var lab = RigLab.Instance;
            if (!lab)
                return;
            int now = lab.IsOn(kind) ? 1 : 0;
            if (state == now && lastLocale == RigText.Locale)
                return;
            lastLocale = RigText.Locale;
            state = now;
            m_ToggleActive = now == 1;
            SetButtonSelected(m_ToggleActive);
            SetDescriptionText((kind == 0 ? RigText.Get("RIGLAB_BONE_POSING") : kind == 1 ? RigText.Get("RIGLAB_WIND_SIMULATION") : RigText.Get("RIGLAB_BODY_COLLISION")) + (now == 1 ? RigText.Get("RIGLAB_ON") : RigText.Get("RIGLAB_OFF")),
                kind == 0 ? RigText.Get("RIGLAB_TRIGGER_TO_SELECT_GRIP_TO_ROTATE") : kind == 1 ? RigText.Get("RIGLAB_DRAG_THE_GLOBE_TO_AIM") : RigText.Get("RIGLAB_TURN_OFF_TO_ALLOW_CLIPPING"));
        }
    }
    public sealed class RigStrength : BaseSlider
    {
        protected override void Awake()
        {
            m_DescriptionText = RigText.Get("RIGLAB_WIND_STRENGTH");
            base.Awake();
            Display(.55f);
        }
        UnityEngine.Localization.Locale lastLocale;
        void Display(float v)
        {
            lastLocale = RigText.Locale;
            base.UpdateValue(v);
            SetSliderPositionToReflectValue();
            SetDescriptionText(RigText.Get("RIGLAB_WIND_STRENGTH"), Mathf.RoundToInt(v * 100) + "%");
        }
        public override void UpdateValue(float v)
        {
            if (RigLab.Instance)
                RigLab.Instance.SetPower(v);
            Display(v);
        }
        void LateUpdate()
        {
            if (RigLab.Instance && (lastLocale != RigText.Locale ||
                Mathf.Abs(RigLab.Instance.Strength - m_CurrentValue) > .0001f))
                Display(RigLab.Instance.Strength);
        }
    }
}
