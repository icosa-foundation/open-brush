// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0 (the "License");
// You may obtain a copy at http://www.apache.org/licenses/LICENSE-2.0

using System;
using UnityEngine;

namespace TiltBrush
{
    public struct PopupRequest
    {
        public BasePanel Panel;
        public Transform Button;
        public SketchControlsScript.GlobalCommands Command;
        public int CommandParam;
        public int CommandParam2;
        public Vector3 Offset;
        public bool CenterOnButton;
        public string Text;
        public Action OnConfirm;

        public GameObject Prefab => Panel.PopupPrefab(Command);
    }
}
