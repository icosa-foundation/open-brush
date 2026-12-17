using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A sound widget, including audio imported from Quill")]
    [MoonSharpUserData]
    public class SoundApiWrapper
    {
        private readonly SoundClipWidget m_Widget;
        internal SoundApiWrapper(SoundClipWidget widget) => m_Widget = widget;
        internal SoundClipWidget Widget => m_Widget != null && m_Widget.SoundClipController != null
            ? m_Widget : throw new ScriptRuntimeException("This sound is no longer available.");

        [LuaDocsDescription("Index in Sketch.sounds, or -1 if the sound is absent from the sketch")]
        public int index => WidgetManager.m_Instance.GetActiveWidgetIndex(m_Widget);

        public override string ToString() => $"Sound({m_Widget})";

        [LuaDocsDescription("True once the sound is prepared for playback")]
        public bool ready => Widget.SoundClipController.Initialized && !failed;

        [LuaDocsDescription("True if the file is unavailable or playback failed")]
        public bool failed => Widget.SoundClipController.Error != null;

        [LuaDocsDescription("Current playhead in seconds")]
        public float time => Widget.SoundClipController.Time;

        [LuaDocsDescription("Clip duration in seconds, or zero while loading")]
        public float length => Widget.SoundClipController.Length;

        private static float UnitValue(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                throw new ScriptRuntimeException("Expected a finite sound setting.");
            return Mathf.Clamp01(value);
        }

        [LuaDocsDescription("Plays or pauses this sound when its drawing is visible")]
        public bool playing
        {
            get => Widget.SoundClipController.Playing;
            set => MediaPlaybackCommands.SetPlaying(Widget, value);
        }

        [LuaDocsDescription("Playback volume from 0 to 1")]
        public float volume
        {
            get => Widget.SoundClipController.Volume;
            set => MediaPlaybackCommands.SetVolume(Widget, UnitValue(value));
        }

        [LuaDocsDescription("Restart this sound when the timeline enters its drawing, including on later passes. Explicitly paused cues stay paused.")]
        public bool animationCue
        {
            get => Widget.IsAnimationCue;
            set => MediaPlaybackCommands.SetAnimationCue(Widget, value);
        }

        [LuaDocsDescription("Whether the sound repeats")]
        public bool loop
        {
            get => Widget.SoundClipController.Loop;
            set => MediaPlaybackCommands.SetLoop(Widget, value);
        }

        [LuaDocsDescription("Mix between 2D (0) and spatial (1) audio")]
        public float spatialBlend
        {
            get => Widget.SoundClipController.SpatialBlend;
            set => MediaPlaybackCommands.SetSpatialBlend(Widget, UnitValue(value));
        }

        [LuaDocsDescription("Distance at which attenuation begins, in canvas units")]
        public float minDistance
        {
            get => Widget.SoundClipController.MinDistance;
            set => MediaPlaybackCommands.SetMinDistance(Widget, Distance(value));
        }

        [LuaDocsDescription("Distance at which attenuation ends, in canvas units")]
        public float maxDistance
        {
            get => Widget.SoundClipController.MaxDistance;
            set => MediaPlaybackCommands.SetMaxDistance(Widget, Distance(value));
        }

        private static float Distance(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
                throw new ScriptRuntimeException("Expected a finite non-negative distance.");
            return value;
        }

        [LuaDocsDescription("The layer the sound is on")]
        public LayerApiWrapper layer
        {
            get => new LayerApiWrapper(Widget.Canvas);
            set => ApiMethods.MoveWidgetToLayer(Widget, value._CanvasScript);
        }

        [LuaDocsDescription("The group this sound is part of")]
        public GroupApiWrapper group
        {
            get => new GroupApiWrapper(Widget.Group, Widget.Canvas);
            set => ApiMethods.SetWidgetGroup(Widget, value._Group);
        }

        [LuaDocsDescription("The Transform (position, rotation, scale) of the Sound Widget")]
        public TrTransform transform
        {
            get => ApiMethods.GetWidgetTransform(Widget);
            set => ApiMethods.SetWidgetTransform(Widget, value);
        }

        [LuaDocsDescription("The 3D position of the Sound Widget")]
        public Vector3 position
        {
            get => transform.translation;
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription("The 3D orientation of the Sound Widget")]
        public Quaternion rotation
        {
            get => transform.rotation;
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the Sound Widget")]
        public float scale
        {
            get => transform.scale;
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription("Adds this Sound Widget to the current selection")]
        [LuaDocsExample("mySound:Select()")]
        public void Select() => ApiMethods.SelectWidget(Widget);

        [LuaDocsDescription("Removes this Sound Widget from the current selection")]
        [LuaDocsExample("mySound:Deselect()")]
        public void Deselect() => ApiMethods.DeselectWidget(Widget);

        [LuaDocsDescription("Deletes this Sound Widget")]
        [LuaDocsExample("mySound:Delete()")]
        public void Delete() => ApiMethods.DeleteWidget(Widget);
    }
}
