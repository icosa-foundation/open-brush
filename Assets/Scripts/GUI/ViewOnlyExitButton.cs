// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using UnityEngine;
using UnityEngine.Localization;

namespace TiltBrush
{
    public class ViewOnlyExitButton : BaseButton
    {
        [SerializeField] private Texture2D m_QuitTexture;

        protected override void Awake()
        {
            if (App.UserConfig.Flags.ForceViewOnly)
            {
                m_ButtonTexture = m_QuitTexture;
                m_LocalizedDescription = new LocalizedString("Strings", "VIEW_ONLY_QUIT");
            }
            base.Awake();
        }

        protected override void OnButtonPressed()
        {
            if (App.UserConfig.Flags.ForceViewOnly)
            {
                SketchControlsScript.m_Instance.QuitApp();
            }
            else
            {
                SketchControlsScript.m_Instance.ViewOnly(false);
            }
        }
    }
}
