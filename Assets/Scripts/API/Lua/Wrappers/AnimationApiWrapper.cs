using MoonSharp.Interpreter;

namespace TiltBrush
{
    [LuaDocsDescription("The sketch timeline. Stop playback before selecting or editing frames.")]
    [MoonSharpUserData]
    public static class AnimationApiWrapper
    {
        [LuaDocsDescription("Names in the current Quill library view, including the .imm extension for IMM files. The list follows the library source and search filter.")]
        public static string[] quillFiles
        {
            get
            {
                var catalog = QuillFileCatalog.Instance;
                if (catalog == null || catalog.IsScanning) return System.Array.Empty<string>();
                var names = new string[catalog.ItemCount];
                for (int i = 0; i < names.Length; ++i)
                    names[i] = System.IO.Path.GetFileName(catalog.GetFileAtIndex(i).FullPath);
                return names;
            }
        }

        [LuaDocsDescription("Import an editable animation from the current Quill library into a stopped timeline. Undo restores the sketch in one step.")]
        [LuaDocsParameter("name", "Exact name from Animation.quillFiles")]
        [LuaDocsParameter("maxStrokes", "Optional stroke limit. Zero uses the normal importer limits.")]
        [LuaDocsParameter("layerName", "Optional layer or group to import")]
        [LuaDocsParameter("sampleAtSketchRate", "Keep cycle timing by skipping or repeating paint frames. Defaults to keeping all source frames.")]
        [LuaDocsExample("Animation:ImportQuill('sample1.imm')")]
        public static void ImportQuill(string name, int maxStrokes = 0, string layerName = null,
            bool sampleAtSketchRate = false)
        {
            if (maxStrokes < 0) throw new ScriptRuntimeException("The stroke limit cannot be negative.");
            var catalog = QuillFileCatalog.Instance;
            if (catalog == null || catalog.IsScanning)
                throw new ScriptRuntimeException("The Quill library is not ready.");
            // Resolve against the live catalog. Never turn a script argument into
            // a filesystem path or change the chapter selected in the native UI.
            for (int i = 0; i < catalog.ItemCount; ++i)
            {
                var file = catalog.GetFileAtIndex(i);
                if (System.IO.Path.GetFileName(file.FullPath) != name) continue;
                ApiMethods.LoadQuill(file.FullPath, maxStrokes, loadAnimations: true, layerName: layerName,
                    sampleAtSketchRate: sampleAtSketchRate);
                return;
            }
            throw new ScriptRuntimeException("Choose a name from Animation.quillFiles.");
        }

        [LuaDocsDescription("The zero-based playhead frame, or -1 when no sketch is open")]
        public static int frame => ApiMethods.CurrentAnimationTimeline?.FrameOn ?? -1;

        [LuaDocsDescription("The motion path on the active hold, or nil if it has no path")]
        public static CameraPathApiWrapper path
        {
            get
            {
                var widget = ApiMethods.CurrentAnimationTimeline?.GetActiveMotionPath();
                return widget == null ? null : new CameraPathApiWrapper(widget);
            }
        }

        [LuaDocsDescription("The first frame of this hold, or -1 if no track is active")]
        public static int holdStart
        {
            get
            {
                var manager = ApiMethods.CurrentAnimationTimeline;
                if (manager == null) return -1;
                var (track, span) = manager.GetActiveHold();
                return track < 0 ? -1 : span.StartFrame;
            }
        }

        [LuaDocsDescription("The length of this hold in frames, including blank holds")]
        public static int holdDuration => ApiMethods.CurrentAnimationTimeline?.GetActiveHold().Span.Duration ?? 0;

        [LuaDocsDescription("The total number of frames, including holds")]
        public static int frameCount => ApiMethods.CurrentAnimationTimeline?.GetTimelineLength() ?? 0;

        [LuaDocsDescription("The playback rate in frames per second")]
        public static int framesPerSecond => ApiMethods.CurrentAnimationTimeline?.PlaybackFrameRate ?? 0;

        [LuaDocsDescription("The active track in Sketch.layers order, or -1 if none is active")]
        public static int activeTrack
        {
            get
            {
                var manager = ApiMethods.CurrentAnimationTimeline;
                if (manager == null) return -1;
                return manager.GetSerializableTimelineLocation(manager.GetActiveFrameLocation()).Item1;
            }
        }

        [LuaDocsDescription("Enable or disable IMM preview for this timeline while stopped. Unsupported tracks keep using Open Brush.")]
        public static bool immEnabled
        {
            get => ApiMethods.CurrentAnimationTimeline?.ImmPlaybackEnabled ?? false;
            set => ApiMethods.SetAnimationImmPlayback(value);
        }

        [LuaDocsDescription("Restore configured IMM preview while stopped")]
        public static void ResetImmPlayback() => ApiMethods.ResetAnimationImmPlayback();

        [LuaDocsDescription("Whether IMM presented the current timeline frame. Other tracks can still use Open Brush playback.")]
        public static bool immFramePresented => ApiMethods.CurrentAnimationTimeline?.ImmFramePresented ?? false;

        [LuaDocsDescription("IMM player failure, or nil. Set Animation.immEnabled = true while stopped to retry.")]
        public static string immPlaybackError => ApiMethods.CurrentAnimationTimeline?.ImmPlaybackError;

        [LuaDocsDescription("Active audio source channels in the IMM document, excluding canvas audio. Zero means no active channels. Returns nil when unavailable.")]
        public static int? immActiveSourceChannels => ApiMethods.CurrentAnimationTimeline?.ImmActiveSourceChannels;

        [LuaDocsDescription("True while the timeline is playing")]
        public static bool playing => ApiMethods.CurrentAnimationTimeline?.IsPlaying ?? false;

        [LuaDocsDescription("True while moving the playhead with the timeline scrubber")]
        public static bool scrubbing => ApiMethods.CurrentAnimationTimeline?.IsScrubbing ?? false;

        [LuaDocsDescription("Recolors the nearest stroke on a stopped IMM paint track with the current brush color. Returns changed, unchanged, miss, pending or unavailable. Retry pending on a later update. No edit is queued.")]
        [LuaDocsParameter("frame", "Zero-based frame. Editing a hold affects the entire drawing.")]
        [LuaDocsParameter("point", "Position in the drawing's local Open Brush coordinates")]
        [LuaDocsParameter("radius", "Maximum distance from the stroke surface in the same units")]
        [LuaDocsParameter("track", "Optional zero-based track in Sketch.layers order. Defaults to the active track.")]
        public static string RecolorAt(int frame, UnityEngine.Vector3 point, float radius, int track = -1) =>
            ApiMethods.RecolorAnimationAt(frame, point, radius, track);

        [LuaDocsDescription("Applies the brush color to one stroke without moving the playhead. Changes the whole hold. Returns true when an edit was recorded. Requires a visible track and an unselected, unlinked stroke.")]
        [LuaDocsExample("Animation:RecolorStroke(3, 0, 1)")]
        [LuaDocsParameter("frame", "Zero-based frame number")]
        [LuaDocsParameter("stroke", "Zero-based stroke within the drawing, ordered by start time then sketch order")]
        [LuaDocsParameter("track", "Optional zero-based track in Sketch.layers order. Defaults to the active track.")]
        public static bool RecolorStroke(int frame, int stroke, int track = -1) =>
            ApiMethods.RecolorAnimationStroke(frame, stroke, track);

        [LuaDocsDescription("Selects a frame for editing")]
        [LuaDocsExample("Animation:SelectFrame(3, 1)")]
        [LuaDocsParameter("frame", "Zero-based frame number")]
        [LuaDocsParameter("track", "Optional zero-based track in Sketch.layers order. Defaults to the active track.")]
        public static void SelectFrame(int frame, int track = -1) => ApiMethods.SelectAnimationFrame(frame, track);

        [LuaDocsDescription("Selects an adjacent key on the active track, including blanks. Stops at the ends.")]
        [LuaDocsParameter("direction", "Use -1 for the previous key or 1 for the next key")]
        public static void StepKey(int direction) => ApiMethods.StepAnimationKey(direction);

        [LuaDocsDescription("Starts playback from the beginning")]
        public static void Play() => ApiMethods.PlayAnimation();

        [LuaDocsDescription("Stops playback at the current frame")]
        public static void Stop() => ApiMethods.StopAnimation();

        [LuaDocsDescription("Opens a blank frame after the current hold")]
        public static void Add() => ApiMethods.AddAnimationFrame();

        [LuaDocsDescription("Copies the drawing after the current hold, including an independent copy of its motion path")]
        public static void Duplicate() => ApiMethods.DuplicateAnimationFrame();

        [LuaDocsDescription("Splits a hold at the playhead into two independently editable drawings")]
        public static void Split() => ApiMethods.SplitAnimationFrame();

        [LuaDocsDescription("Copies a path onto the current drawing for its whole hold. The source stays independent.")]
        [LuaDocsParameter("source", "A camera or drawing path with at least two position knots")]
        [LuaDocsExample("Animation:SetPath(Sketch.cameraPaths[0])")]
        public static void SetPath(CameraPathApiWrapper source) => ApiMethods.CopyAnimationPath(source?._CameraPathWidget);

        [LuaDocsDescription("Removes motion from the current drawing for its whole hold")]
        [LuaDocsExample("Animation:ClearPath()")]
        public static void ClearPath() => ApiMethods.ClearAnimationPath();

        [LuaDocsDescription("Sets the total length of the current drawing in one edit. Uses blank frames before inserting time across tracks.")]
        [LuaDocsParameter("frames", "Total duration in frames, including the first frame")]
        [LuaDocsExample("Animation:SetHold(24)")]
        public static void SetHold(int frames) => ApiMethods.SetAnimationHold(frames);

        [LuaDocsDescription("Extends the current hold by one frame")]
        public static void Extend() => ApiMethods.ExtendAnimationFrame();

        [LuaDocsDescription("Shortens the current hold by one frame, keeping at least one")]
        public static void Reduce() => ApiMethods.ReduceAnimationFrame();

        [LuaDocsDescription("Moves the drawing and its hold by one frame")]
        [LuaDocsParameter("direction", "Use -1 for earlier or 1 for later")]
        public static void Move(int direction) => ApiMethods.MoveAnimationFrame(direction);

        [LuaDocsDescription("Deletes the drawing and its hold. The first drawing on the main track is protected.")]
        public static void Delete() => ApiMethods.DeleteAnimationFrame();
    }
}
