namespace TiltBrush
{
    // Panel and script edits share Undo keys, symmetry propagation and the controller's
    // notification to IMM when the widget is attached to an animation drawing.
    internal static class MediaPlaybackCommands
    {
        internal static void SetPlaying(SoundClipWidget widget, bool value)
        {
            // A finished one-shot can still be scheduled for the next pass.
            // Pausing it is an edit. Auditioning it again changes only transport.
            var controller = widget.SoundClipController;
            bool replay = value && widget.IsAnimationCue && widget.isActiveAndEnabled &&
                controller.Initialized && controller.PlaybackRequested && !controller.Playing;
            WidgetPropertyCommand.Set(widget, "SoundPlaying", value,
                w => w.SoundClipController.PlaybackRequested, (w, v) => w.SoundClipController.Playing = v);
            if (replay && !controller.Playing) controller.TriggerAnimationCue(0f);
        }

        internal static void SetVolume(SoundClipWidget widget, float value) =>
            WidgetPropertyCommand.Set(widget, "SoundVolume", value,
                w => w.SoundClipController.Volume, (w, v) => w.SoundClipController.Volume = v);

        internal static void SetAnimationCue(SoundClipWidget widget, bool value) =>
            WidgetPropertyCommand.Set(widget, "SoundAnimationCue", value, w => w.IsAnimationCue,
                (w, v) =>
                {
                    w.IsAnimationCue = v;
                    w.NotifyAudioSettingChanged();
                });

        internal static void SetLoop(SoundClipWidget widget, bool value) =>
            WidgetPropertyCommand.Set(widget, "SoundLoop", value,
                w => w.SoundClipController.Loop, (w, v) => w.SoundClipController.Loop = v);

        internal static void SetSpatialBlend(SoundClipWidget widget, float value) =>
            WidgetPropertyCommand.Set(widget, "SoundSpatialBlend", value,
                w => w.SoundClipController.SpatialBlend, (w, v) => w.SoundClipController.SpatialBlend = v);

        internal static void SetMinDistance(SoundClipWidget widget, float value) =>
            WidgetPropertyCommand.Set(widget, "SoundMinDistance", value,
                w => w.SoundClipController.MinDistance, (w, v) => w.SoundClipController.MinDistance = v);

        internal static void SetMaxDistance(SoundClipWidget widget, float value) =>
            WidgetPropertyCommand.Set(widget, "SoundMaxDistance", value,
                w => w.SoundClipController.MaxDistance, (w, v) => w.SoundClipController.MaxDistance = v);

        internal static void SetPlaying(VideoWidget widget, bool value) =>
            WidgetPropertyCommand.Set(widget, "VideoPlaying", value,
                w => w.VideoController.Playing, (w, v) => w.VideoController.Playing = v);

        internal static void SetVolume(VideoWidget widget, float value) =>
            WidgetPropertyCommand.Set(widget, "VideoVolume", value,
                w => w.VideoController.Volume, (w, v) => w.VideoController.Volume = v);

        internal static void SetLoop(VideoWidget widget, bool value) =>
            WidgetPropertyCommand.Set(widget, "VideoLoop", value,
                w => w.VideoController.Loop, (w, v) => w.VideoController.Loop = v);
    }
}
