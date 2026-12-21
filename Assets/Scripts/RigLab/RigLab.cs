// SPDX-License-Identifier: Apache-2.0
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
        static bool NativePanels => (App.Config.m_SdkMode == SdkMode.UnityXR && App.VrSdk.IsHmdInitialized());
        public static void Install()
        {
            if (Instance == null)
                Instance = new GameObject("Rig Lab").AddComponent<RigLab>();
        }
        bool open;
        int blockThrough;
        bool oldCursor;
        CursorLockMode oldLock;
        void OnEnable() => InputManager.RegisterDesktopCapture(OwnsInput);
        void OnDisable() => InputManager.UnregisterDesktopCapture(OwnsInput);
        bool OwnsInput() => !NativePanels && (open || Time.frameCount <= blockThrough || OverLauncher());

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
            while (App.CurrentState != App.AppState.Standard)
                yield return null;
            yield return null;
            if (NativePanels)
                InitVr();
        }
        Texture2D icon;
        Texture2D Icon => icon ? icon : icon = Resources.Load<Texture2D>("RigLabIcon");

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
}
