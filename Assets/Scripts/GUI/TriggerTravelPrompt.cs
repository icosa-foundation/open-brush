// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using UnityEngine;

namespace TiltBrush
{
    [RequireComponent(typeof(PopUpWindow))]
    public sealed class TriggerTravelPrompt : MonoBehaviour
    {
        public TriggerWidgetBase Trigger { private get; set; }

        public void Save() => Continue(true);
        public void Discard() => Continue(false);
        public void Cancel() => GetComponent<PopUpWindow>().RequestClose(true);

        private void Continue(bool save)
        {
            Cancel();
            if (Trigger != null) { Trigger.ContinueTravel(save); }
        }
    }
}
