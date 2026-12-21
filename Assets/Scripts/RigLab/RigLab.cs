// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    public sealed partial class RigLab : MonoBehaviour
    {
        public static RigLab Instance
        {
            get; private set;
        }
        static readonly bool PreviewVR = ChecksEnabled && System.Environment.GetCommandLineArgs().Contains("--rig-vr-test");
        static bool NativePanels => PreviewVR || (App.Config.m_SdkMode == SdkMode.UnityXR && App.VrSdk.IsHmdInitialized());
        public static void ConfigureDisplay()
        {
            var args = System.Environment.GetCommandLineArgs();
            bool flat = PreviewVR || TestMode || args.Contains("--EnableMonoscopicMode");
            App.UserConfig.Flags.EnableMonoscopicMode |= flat;
            App.UserConfig.Flags.DisableXrMode |= flat || args.Contains("--DisableXrMode");
        }
        public static void Install()
        {
            if (Instance == null)
                Instance = new GameObject("Rig Lab · Desktop").AddComponent<RigLab>();
        }
#if RIGLAB_CHECKS
        const bool ChecksEnabled = true;
#else
        const bool ChecksEnabled = false;
#endif
        static readonly string SketchTest = System.Environment.GetCommandLineArgs().FirstOrDefault(a =>
            a == "--rig-book-test" || a == "--rig-reload-test" || a == "--rig-save-test" || a == "--rig-read-test" || a == "--rig-repeat-test" || a == "--rig-legacy-test");
        static bool TestMode => ChecksEnabled && (SketchTest != null || System.Environment.GetCommandLineArgs().Contains("--rig-test"));
        bool open;
        int blockThrough;
        bool oldCursor;
        CursorLockMode oldLock;
        public static bool OwnsInput => Instance != null && !NativePanels && (Instance.open ||
            Time.frameCount <= Instance.blockThrough || Instance.OverLauncher());
        bool OverLauncher()
        {
            if (Mouse.current == null)
                return false;
            var m = Mouse.current.position.ReadValue();
            return Launcher.Contains(new Vector2(m.x, Screen.height - m.y) / Scale);
        }
        public void Toggle()
        {
            open = !open;
            blockThrough = Time.frameCount + 2;
            if (open)
            {
                oldLock = Cursor.lockState;
                oldCursor = Cursor.visible;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                Enter();
            }
            else
            {
                Cursor.lockState = oldLock;
                Cursor.visible = oldCursor;
                Leave();
            }
        }
        IEnumerator Start()
        {
            Debug.Log("[RigLab] Starting Rig Lab");
            Application.runInBackground = true;
            while (App.CurrentState != App.AppState.Standard)
                yield return null;
            yield return null;
            foreach (var panel in Resources.FindObjectsOfTypeAll<BasePanel>())
                if (panel && panel.gameObject.scene.IsValid() && panel.Type == BasePanel.PanelType.Labs)
                    InstallButton(panel);
            Debug.Log("[RigLab] Ready " + App.VrSdk.GetVrCamera() + " mode=" + App.Config.m_SdkMode);
            try {
                System.IO.Directory.CreateDirectory(BookDir);
                Debug.Log("[RigLab] Pose folder " + BookDir);
            }
            catch (Exception ex) { Debug.LogWarning("[RigLab] Pose folder unavailable " + ex.Message); }
            if (NativePanels)
                InitVr();
            else if(!TestMode && System.Environment.GetCommandLineArgs().Contains("--rig-demo-library"))
            {
                if(!open)Toggle();
                if(!UnityEngine.Object.FindObjectsByType<ModelWidget>().Any())
                    yield return LoadRig(Demo(true));
                bookOpen=true;
                OpenBook();
                if(rig!=null && rig.IsDemo && rig.human?.Valid==true){
                    ListGroup(6);
                    BookAction(0);
                    Seek(.37f);
                    rig.WindOn=false;
                    rig.ResetMotion();
                    Notice(RigText.Pick("Pose library ready","姿势库已打开，点播放或拖动时间轴"));
                }
            }
#if RIGLAB_CHECKS
            if (PreviewVR)
                yield return VerifyVr();
            else if (SketchTest == "--rig-book-test" || SketchTest == "--rig-reload-test")
                yield return VerifyBook();
            else if (SketchTest != null)
                yield return VerifySketch();
            else if (TestMode)
                yield return Verify();
#endif
        }
        public static Texture2D Icon
        {
            get; private set;
        }
        static void InstallButton(BasePanel panel)
        {
            var src = panel.GetComponentsInChildren<BaseButton>(true).FirstOrDefault(b => b.name == "Button_Voxel");
            if (!src)
            {
                Debug.LogWarning("[RigLab] Missing Labs grid");
                return;
            }
            var grid = src.transform.parent;
            if (grid.Find("Button_RigLab"))
                return;
            // Pack the first row into four equal hit targets. Leave every existing command present.
            foreach (Transform t in grid)
            {
                if (t.name != "QuillLibrary" && t.name != "OptionButton_Export" && t.name != "PanelButton_SaveStrokes")
                    continue;
                var p = t.localPosition;
                p.x = t.name == "QuillLibrary" ? -.48f : (t.name == "OptionButton_Export" ? -.16f : .16f);
                t.localPosition = p;
                t.localScale = Vector3.one * .292f;
                t.GetComponent<BaseButton>()?.RegisterComponent();
            }
            var go = new GameObject("Button_RigLab");
            go.SetActive(false);
            go.layer = src.gameObject.layer;
            go.transform.SetParent(grid, false);
            go.transform.localPosition = new Vector3(.48f, .60f, .05f);
            go.transform.localScale = Vector3.one * .292f;
            // An instantiated Labs button can already point at a small region of the icon atlas.
            // A dedicated unit quad keeps our standalone texture's full [0,1] UV range.
            var quad = new Mesh { name = "Rig Lab icon" };
            quad.vertices = new[]{new Vector3(-.5f,-.5f,-.08f),new Vector3(-.5f,.5f,-.08f),
                new Vector3(.5f,.5f,-.08f),new Vector3(.5f,-.5f,-.08f)};
            quad.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            quad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            quad.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = quad;
            var shader = Shader.Find("Custom/PanelButton");
            var mat = shader ? new Material(shader) : new Material(src.GetComponent<MeshRenderer>().sharedMaterial);
            mat.mainTexture = MakeIcon();
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(1, 1, .01f);
            box.center = new Vector3(0, 0, -.05f);
            go.AddComponent<RigLabButton>();
            go.SetActive(true);
            Debug.Log("[RigLab] Labs button installed on " + panel.name);
        }
        public static Texture2D MakeIcon()
        {
            if (Icon)
                return Icon;
            Icon = new Texture2D(128, 128, TextureFormat.RGBA32, false);
            Icon.wrapMode = TextureWrapMode.Clamp;
            Icon.name = "RigLab · articulated arm";
            var a = new Vector2(32, 27);
            var b = new Vector2(51, 79);
            var c = new Vector2(99, 100);
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 128; x++)
                {
                    var p = new Vector2(x, y);
                    float d = Mathf.Min(Vector2.Distance(p, a), Mathf.Min(Vector2.Distance(p, b), Vector2.Distance(p, c)));
                    float seg = Mathf.Min(Segment(p, a, b), Segment(p, b, c));
                    bool fill = d < 14 ? d > 6 : seg < 6;
                    Icon.SetPixel(x, y, fill ? Color.white : Color.clear);
                }
            Icon.Apply();
            return Icon;
        }
        static float Segment(Vector2 p, Vector2 a, Vector2 b) =>
            Vector2.Distance(p, a + (b - a) * Mathf.Clamp01(Vector2.Dot(p - a, b - a) / Mathf.Max(.0001f, (b - a).sqrMagnitude)));
        void Update()
        {
            if (NativePanels)
            {
                UpdateVr();
                return;
            }
            if (Keyboard.current != null && Keyboard.current.f8Key.wasPressedThisFrame && App.CurrentState == App.AppState.Standard)
                Toggle();
            if (open)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                HandleInput();
            }
        }
        void LateUpdate()
        {
            if (open)
                Cursor.visible = true;
            Tick();
            if (NativePanels)
                DrawVrBones();
        }
        void OnGUI()
        {
            if (!NativePanels && App.CurrentState == App.AppState.Standard)
                DrawLab();
        }
    }

    public sealed class RigLabButton : BaseButton
    {
        protected override void Awake()
        {
            m_DescriptionText = RigText.Pick("Rig Lab · Pose and wind", "骨骼与风力  /  Rig Lab");
            m_AtlasTexture = false;
            m_ButtonTexture = RigLab.MakeIcon();
            base.Awake();
        }
        protected override void OnButtonPressed()
        {
            RigLab.Instance.OpenFromLab(transform);
        }
    }
}
#endif
