// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using UnityEngine;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using ControllerName = TiltBrush.InputManager.ControllerName;
using Random = UnityEngine.Random;

namespace TiltBrush
{

    //TODO: Separate basic pointer management (e.g. enumeration, global operations)
    //from higher-level symmetry code.
    public partial class PointerManager : MonoBehaviour
    {
        static public PointerManager m_Instance;
        const float STRAIGHTEDGE_PRESSURE = 1f;
        const int STRAIGHTEDGE_DRAWIN_FRAMES = 16;
        const int DEBUG_MULTIPLE_NUM_POINTERS = 3;
        const string PLAYER_PREFS_POINTER_ANGLE_OLD = "Pointer_Angle";
        const string PLAYER_PREFS_POINTER_ANGLE = "Pointer_Angle2";

        // ---- Public types

        public enum SymmetryMode
        {
            None,
            SinglePlane,
            MultiMirror,
            DebugMultiple,
            CustomSymmetryMode = 5000,
            ScriptedSymmetryMode = 6000,
            TwoHanded = 6001
        }

        public enum PointerPaintingOverride
        {
            Inherit,
            ForcedOn,
            ForcedOff,
        }

        [Serializable]
        public enum CustomSymmetryType
        {
            Point,
            Wallpaper,
            Polyhedra,
            Helical,
            SpaceGroup,
            LineGroup,
            Penrose
        }

        public enum ColorShiftComponent
        {
            Hue,
            Saturation,
            Brightness
        }

        [NonSerialized] public CustomSymmetryType m_CustomSymmetryType = CustomSymmetryType.Point;
        [NonSerialized] public PointSymmetry.Family m_PointSymmetryFamily = PointSymmetry.Family.Cn;
        [NonSerialized] public SymmetryGroup.R m_WallpaperSymmetryGroup = SymmetryGroup.R.p1;
        [NonSerialized] public int m_PointSymmetryOrder = 6;

        [NonSerialized] public int m_PenroseSubdivisions = 4;
        [NonSerialized] public float m_PenroseRadius = 2f;
        [NonSerialized] public PenroseTiling.TileSelection m_PenroseTiles = PenroseTiling.TileSelection.Both;

        [NonSerialized] public LineGroupSymmetry.Family m_LineFamily = LineGroupSymmetry.Family.ScrewRotations;
        [NonSerialized] public int m_LineOrder = 2;
        [NonSerialized] public int m_LineRepeats = 6;
        [NonSerialized] public float m_LineAdvance = 1.5f;
        [NonSerialized] public float m_LineAngle = 18f;

        [NonSerialized] public int m_SpaceGroupNumber = 1;
        [NonSerialized] public Vector3Int m_SpaceGroupRepeats = new Vector3Int(2, 2, 2);
        [NonSerialized] public float m_SpaceGroupCellSize = 2f;

        [NonSerialized] public int m_HelicalCopies = 8;
        [NonSerialized] public float m_HelicalAngle = 30f;
        [NonSerialized] public float m_HelicalAdvance = 0.5f;

        [NonSerialized] public int m_WallpaperSymmetryX = 3;
        [NonSerialized] public int m_WallpaperSymmetryY = 2;
        [NonSerialized] public float m_WallpaperSymmetryScale = 1f;
        [NonSerialized] public float m_WallpaperSymmetryScaleX = 1f;
        [NonSerialized] public float m_WallpaperSymmetryScaleY = 1f;
        [NonSerialized] public float m_WallpaperSymmetrySkewX = 0;
        [NonSerialized] public float m_WallpaperSymmetrySkewY = 0;

        [NonSerialized] public bool m_SymmetryLockedToController = false;
        // Red tool. Stroke stays on the tangent through the stroke start.
        [NonSerialized] public bool m_RingTangentLock = false;
        // Purple tool. Stroke stays on the ring plane through the widget origin.
        [NonSerialized] public bool m_RingPlaneLock = false;
        bool m_HasPerpAnchor;
        Vector3 m_PerpAnchor;
        Vector3 m_PerpTangent;

        [Serializable]
        public struct ColorShiftComponentSetting
        {
            public WaveGenerator.Mode mode;
            public float amp;
            public float freq;
        }

        private static readonly ColorShiftComponentSetting m_defaultColorShiftComponentSetting = new()
        {
            mode = WaveGenerator.Mode.SineWave,
            amp = 0,
            freq = 1
        };

        [NonSerialized] public ColorShiftComponentSetting m_SymmetryColorShiftSettingHue = m_defaultColorShiftComponentSetting;
        [NonSerialized] public ColorShiftComponentSetting m_SymmetryColorShiftSettingSaturation = m_defaultColorShiftComponentSetting;
        [NonSerialized] public ColorShiftComponentSetting m_SymmetryColorShiftSettingBrightness = m_defaultColorShiftComponentSetting;

        // Modifying this struct has implications for binary compatibility.
        // The layout should match the most commonly-seen layout in the binary file.
        // See SketchMemoryScript.ReadMemory.
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        [System.Serializable]
        public struct ControlPoint
        {
            public Vector3 m_Pos;
            public Quaternion m_Orient;

            public const uint EXTENSIONS = (uint)(
                SketchWriter.ControlPointExtension.Pressure |
                SketchWriter.ControlPointExtension.Timestamp);
            public float m_Pressure;
            public uint m_TimestampMs; // CurrentSketchTime of creation, in milliseconds
        }

        // TODO: all this should be stored in the PointerScript instead of kept alongside
        protected class PointerData
        {
            public PointerScript m_Script;
            // The start of a straightedge stroke.
            public TrTransform m_StraightEdgeXf_CS;
            public bool m_UiEnabled;
        }

        // ---- Private types

        private enum LineCreationState
        {
            // Not drawing a straightedge line.
            WaitingForInput,
            // Have first endpoint but not second endpoint.
            RecordingInput,
            // Have both endpoints; drawing the line over multiple frames.
            // Used for brushes that use straightedge proxies, usually because they
            // need to be drawn over time (like particles)
            ProcessingStraightEdge,
        }

        // ---- Private inspector data

        [SerializeField] private int m_MaxPointers = 1;
        [SerializeField] private GameObject m_MainPointerPrefab;
        [SerializeField] private GameObject m_AuxPointerPrefab;
        [SerializeField] private GameObject m_DummyPointerPrefab;
        [SerializeField] private float m_DefaultPointerAngle = 25.0f;
        [SerializeField] private bool m_DebugViewControlPoints = false;
        [SerializeField] private StraightEdgeGuideScript m_StraightEdgeGuide;
        [SerializeField] private BrushDescriptor m_StraightEdgeProxyBrush;
        [SerializeField] private Transform m_SymmetryWidget;
        [SerializeField] private Vector3 m_SymmetryDebugMultipleOffset = new Vector3(2, 0, 2);
        [SerializeField] private float m_SymmetryPointerStencilBoost = 0.001f;

        [SerializeField] private float m_GestureMinCircleSize;
        [SerializeField] private float m_GestureBeginDist;
        [SerializeField] private float m_GestureCloseLoopDist;
        [SerializeField] private float m_GestureStepDist;
        [SerializeField] private float m_GestureMaxAngle;

        [NonSerialized] public TrTransform m_SymmetryTransformEach = TrTransform.identity;
        [NonSerialized] public bool m_SymmetryTransformEachAfter;
        Vector3 m_LastLoggedMultiMirrorCenterPos;
        Vector3 m_LastLoggedMultiMirrorCenterEuler;
        bool m_LoggedMultiMirrorCenter;

        // ---- Private member data

        private int m_NumActivePointers = 1;
        public int ActiveSymmetryPointerCount => m_NumActivePointers;
        public int SymmetryPointerCapacity => m_MaxPointers;

        // Count complete repeat units before generating the full set of transforms.
        // Use the package's own groups so centering and family multiplicities stay authoritative.
        public long GetCustomSymmetryPointerCount()
        {
            long units;
            int placements;
            switch (m_CustomSymmetryType)
            {
                case CustomSymmetryType.SpaceGroup:
                    placements = new SpaceGroupSymmetry(m_SpaceGroupNumber, Vector3Int.one, 1f, compact: true).matrices.Count;
                    units = (long)m_SpaceGroupRepeats.x * m_SpaceGroupRepeats.y * m_SpaceGroupRepeats.z;
                    return units * placements;
                case CustomSymmetryType.Wallpaper:
                    placements = new WallpaperSymmetry(m_WallpaperSymmetryGroup, 1, 1, 1f,
                        m_WallpaperSymmetryScaleX, m_WallpaperSymmetryScaleY,
                        m_WallpaperSymmetrySkewX, m_WallpaperSymmetrySkewY, compact: true).matrices.Count;
                    units = (long)m_WallpaperSymmetryX * m_WallpaperSymmetryY;
                    return units * placements;
                case CustomSymmetryType.LineGroup:
                    placements = new LineGroupSymmetry(m_LineFamily, 1, 1, m_LineAdvance, m_LineAngle).matrices.Count;
                    return (long)m_LineRepeats * m_LineOrder * placements;
                case CustomSymmetryType.Helical:
                    return Mathf.Max(1, m_HelicalCopies);
                case CustomSymmetryType.Penrose:
                    var tiling = new PenroseTiling(m_PenroseSubdivisions, m_PenroseRadius, m_PenroseTiles);
                    return tiling.matrices.Count;
                default:
                    var point = new PointSymmetry(m_PointSymmetryFamily, m_PointSymmetryOrder);
                    return point.matrices.Count;
            }
        }

        private bool m_PointersRenderingRequested;
        private bool m_PointersRenderingActive;
        private bool m_PointersHideOnControllerLoss;

        private float m_FreePaintPointerAngle;

        private LineCreationState m_CurrentLineCreationState;
        private bool m_HasStrokeSpinAnchor;
        private bool m_StrokeSpinActive;
        private Quaternion m_StrokeMirrorRotation_CS;
        private TrTransform m_AppliedPointerSpin = TrTransform.identity;
        private bool m_LineEnabled = false;
        private int m_EatLineEnabledInputFrames;

        public SymmetryWidget SymmetryWidget => m_SymmetryWidget.GetComponent<SymmetryWidget>();

        /// This array is horrible. It is sort-of a preallocated pool of pointers,
        /// but different ranges are used for different purposes, and the ranges overlap.
        ///
        ///   0       Brush pointer
        ///   1       2-way symmetry for Brush pointer
        ///   1-3     4-way symmetry for Brush pointer
        ///   2-N     (where 2 == NumUserPointers) Playback for timeline-edit sketches
        ///
        /// The only reason we don't have a ton of bugs stemming from systems stomping
        /// over each others' pointers is that we prevent those systems from being
        /// active simultaneously. eg, 4-way symmetry is not allowed during timeline edit mode;
        /// floating-panel mode doesn't actually _use_ the Wand's pointer, etc.
        private PointerData[] m_Pointers;

        private List<PointerScript> m_RemoteUserPointers;

        private List<PointerScript> m_ScriptedPointers;
        private List<TrTransform> m_ScriptedTransforms;
        private List<TrTransform> m_ScriptedTrFixes; // Fixes for reflection transforms

        private List<PointerPaintingOverride> m_ScriptedPointerPaintOverrides;
        private List<PointerPaintingOverride> m_ScriptedPointerRequestedPaintModes;
        private List<bool> m_ScriptedPointerHasRecordedStrokeThisLine;
        private HashSet<int> m_ScriptedPointerForceNewStrokeRequests;
        private bool m_ScriptedPointersNeedMainStrokeMerge;

        private bool m_InPlaybackMode;

        private PointerData m_MainPointerData;
        struct StoredBrushInfo
        {
            public BrushDescriptor brush;
            public float size01;
            public Color color;
        }
        private StoredBrushInfo? m_StoredBrushInfo;

        private bool m_StraightEdgeEnabled; // whether the mode is enabled
        internal bool VoxelStraightEdgeGuideActive { get; set; }
        // Brushes which return true for NeedsStraightEdgeProxy() use a proxy brush when displaying the
        // initial straight edge and redraw the line with the real brush at the end. This specifies
        // whether that proxy is currently active:
        private bool m_StraightEdgeProxyActive;
        private CircleGesture m_StraightEdgeGesture;

        private List<ControlPoint> m_StraightEdgeControlPoints_CS;
        private int m_StraightEdgeControlPointIndex;

        private SymmetryMode m_CurrentSymmetryMode;
        // The mirror shared by the strokes of the current line.
        private SymmetryMirror m_ActiveStrokeMirror;
        // The group the strokes of the current line join as they are recorded. Created lazily so
        // that discarded lines don't leave empty groups behind.
        private SymmetryStrokeGroup m_ActiveSymmetryStrokeGroup;
        private SymmetryWidget m_SymmetryWidgetScript;
        private bool m_UseSymmetryWidget = false;
        public Color m_lastChosenColor
        {
            get; private set;
        }
        public Vector3 colorJitter
        {
            get; set;
        }
        public float sizeJitter
        {
            get; set;
        }
        public float positionJitter
        {
            get; set;
        }

        [NonSerialized] public bool RecolorOn = true;
        [NonSerialized] public bool RebrushOn = false;
        [NonSerialized] public bool ResizeOn = false;
        [NonSerialized] public bool JitterOn = false;

        // These variables are legacy for supporting z-fighting control on the sketch surface
        // panel in monoscopic mode.
        private float m_SketchSurfaceLineDepthVarianceBase = 0.0001f;
        private float m_SketchSurfaceLineDepthVariance = 0.01f;
        private float m_SketchSurfaceLineDepthIncrement = 0.0001f;
        private float m_SketchSurfaceLineDepth;
        private bool m_SketchSurfaceLineWasEnabled;
        private List<Matrix4x4> m_CustomMirrorMatrices;
        private List<Color> m_SymmetryPointerColors;
        private List<BrushDescriptor> m_SymmetryPointerBrushes;
        private Vector2[] m_CustomMirrorDomain;
        public PenroseTiling PenrosePattern { get; private set; }
        public Matrix4x4 PenroseSourcePlacement { get; private set; }
        public int PenroseReferenceTile { get; private set; }
        public List<Vector3[]> SpaceGroupDomainPaths { get; private set; }

        // ---- events

        public event Action<TiltBrush.BrushDescriptor> OnMainPointerBrushChange
        {
            add
            {
                m_MainPointerData.m_Script.OnBrushChange += value;
            }
            remove
            {
                m_MainPointerData.m_Script.OnBrushChange -= value;
            }
        }

        public event Action OnPointerColorChange = delegate { };

        // ---- public properties

        public PointerScript MainPointer
        {
            get
            {
                return m_MainPointerData.m_Script;
            }
        }

        /// Only call this if you don't want to update m_lastChosenColor
        /// Used by color jitter on new stroke
        private void ChangeAllPointerColorsDirectly(Color value)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.SetColor(value);
            }
        }

        public Color PointerColor
        {
            get
            {
                return m_MainPointerData.m_Script.GetCurrentColor();
            }
            set
            {
                ChangeAllPointerColorsDirectly(value);
                m_lastChosenColor = value;
                CalculateMirrorColors();
                OnPointerColorChange();
            }
        }
        public float PointerPressure
        {
            set
            {
                for (int i = 0; i < m_NumActivePointers; ++i)
                {
                    m_Pointers[i].m_Script.SetPressure(value);
                }
            }
        }

        public bool IndicateBrushSize
        {
            set
            {
                for (int i = 0; i < m_NumActivePointers; ++i)
                {
                    m_Pointers[i].m_Script.ShowSizeIndicator(value);
                }
            }
        }

        /// The number of pointers available with GetTransientPointer()
        public int NumTransientPointers
        {
            get
            {
                return m_Pointers.Length - NumUserPointers;
            }
        }

        /// Number of pointers reserved for user (including symmetry)
        /// TODO: handle more intelligently.  Depends on user's access to e.g. 4-way symmetry.
        private int NumUserPointers
        {
            get
            {
                return m_NumActivePointers;
            }
        }

        public SymmetryMode CurrentSymmetryMode
        {
            set
            {
                SetSymmetryMode(value);
            }
            get
            {
                return m_CurrentSymmetryMode;
            }
        }

        /// The mode to resume from the mirror button, including Simple (single plane).
        public SymmetryMode LastMirrorMode { get; private set; } = SymmetryMode.SinglePlane;

        public bool MirrorModeEnabled => m_CurrentSymmetryMode == SymmetryMode.SinglePlane ||
            m_CurrentSymmetryMode == SymmetryMode.MultiMirror;

        /// Returns null if the mirror is not active
        public Plane? SymmetryPlane_RS => (m_CurrentSymmetryMode == SymmetryMode.SinglePlane)
            ? (Plane?)m_SymmetryWidgetScript.ReflectionPlane
            : null;

        public bool SymmetryModeEnabled
        {
            get
            {
                return m_CurrentSymmetryMode != SymmetryMode.None;
            }
        }

        public void SymmetryWidgetFromMirror(Mirror data)
        {
            m_SymmetryWidgetScript.FromMirror(data);
        }

        public Mirror SymmetryWidgetToMirror()
        {
            return m_SymmetryWidgetScript.ToMirror();
        }

        public StraightEdgeGuideScript StraightEdgeGuide
        {
            get
            {
                return m_StraightEdgeGuide;
            }
        }

        public bool StraightEdgeModeEnabled
        {
            get
            {
                return m_StraightEdgeEnabled;
            }
            set
            {
                m_StraightEdgeEnabled = value;
            }
        }

        public bool StraightEdgeGuideIsLine
        {
            get
            {
                return StraightEdgeGuide.CurrentShape == StraightEdgeGuideScript.Shape.Line;
            }
        }

        public float FreePaintPointerAngle
        {
            get
            {
                return m_FreePaintPointerAngle;
            }
            set
            {
                m_FreePaintPointerAngle = value;
                PlayerPrefs.SetFloat(PLAYER_PREFS_POINTER_ANGLE, m_FreePaintPointerAngle);
            }
        }
        public bool JitterEnabled => colorJitter.sqrMagnitude > 0 || sizeJitter > 0 || positionJitter > 0;

        public List<Matrix4x4> CustomMirrorMatrices => m_CustomMirrorMatrices.ToList(); // Ensure we return a clone
        public List<Vector2> CustomMirrorDomain => m_CustomMirrorDomain.ToList();
        public const float PointGroupDomainRadius = 2f;
        public List<Vector3[]> PointGroupDomainPaths { get; private set; }
        public List<Vector3[]> PointGroupArcPaths { get; private set; }
        public Vector3[] LineGroupDomainPath { get; private set; }
        public const float LineGroupDomainRadius = 2f;
        public Matrix4x4 SymmetryLatticeBasis { get; private set; } = Matrix4x4.identity;
        public bool SymmetryLatticeIsHexagonal { get; private set; }

        public List<Color> SymmetryPointerColors
        {
            get
            {
                return m_SymmetryPointerColors;
            }
            set
            {
                m_SymmetryPointerColors = value;
            }
        }

        public List<BrushDescriptor> SymmetryPointerBrushes
        {
            get
            {
                return m_SymmetryPointerBrushes;
            }
            set
            {
                m_SymmetryPointerBrushes = value;
            }
        }

        public List<Color32?> SymmetryPointerColorOverrides
        {
            get => m_Pointers.Select(p => p.m_Script.CurrentColorOverride).ToList();
            set
            {
                for (var i = 0; i < Math.Min(m_Pointers.Length, value.Count); i++)
                {
                    var p = m_Pointers[i];
                    p.m_Script.CurrentColorOverride = value[i];
                }
            }
        }

        public List<ColorOverrideMode> SymmetryPointerColorOverrideModes
        {
            get => m_Pointers.Select(p => p.m_Script.CurrentColorOverrideMode).ToList();
            set
            {
                for (var i = 0; i < Math.Min(m_Pointers.Length, value.Count); i++)
                {
                    var p = m_Pointers[i];
                    p.m_Script.CurrentColorOverrideMode = value[i];
                }
            }
        }

        static public void ClearPlayerPrefs()
        {
            PlayerPrefs.DeleteKey(PLAYER_PREFS_POINTER_ANGLE_OLD);
            PlayerPrefs.DeleteKey(PLAYER_PREFS_POINTER_ANGLE);
        }

        // ---- accessors

        public PointerScript GetPointer(ControllerName name)
        {
            return GetPointerData(name).m_Script;
        }

        // Return a pointer suitable for transient use (like for playback)
        // Guaranteed to be different from any non-null return value of GetPointer(ControllerName)
        // Raise exception if not enough pointers
        public PointerScript GetTransientPointer(int i)
        {
            return m_Pointers[NumUserPointers + i].m_Script;
        }

        public List<TrTransform> GetScriptedTransforms(bool update)
        {
            if (update)
            {
                UpdateScriptedTransforms(out _);
            }

            return m_ScriptedTransforms.ToList();
        }

        public PointerScript CreateRemotePointer()
        {
            GameObject obj = (GameObject)Instantiate(m_AuxPointerPrefab, transform, true);
            var script = obj.GetComponent<PointerScript>();
            script.ChildIndex = m_RemoteUserPointers.Count - 1;
            m_RemoteUserPointers.Add(script);
            return script;
        }

        public void RemoveRemotePointer(PointerScript pointer)
        {
            m_RemoteUserPointers.Remove(pointer);
            Destroy(pointer.gameObject);
        }

        /// The brush size, using "normalized" values in the range [0,1].
        /// Guaranteed to be in [0,1].
        public float GetPointerBrushSize01(InputManager.ControllerName controller)
        {
            return Mathf.Clamp01(GetPointer(controller).BrushSize01);
        }

        public bool IsStraightEdgeProxyActive()
        {
            return m_StraightEdgeProxyActive;
        }

        public bool IsMainPointerCreatingStroke()
        {
            return m_MainPointerData.m_Script.IsCreatingStroke();
        }

        public bool IsMainPointerProcessingLine()
        {
            return m_CurrentLineCreationState == LineCreationState.ProcessingStraightEdge;
        }

        public static bool MainPointerIsPainting()
        {
            if (
                m_Instance.IsMainPointerProcessingLine()
                || m_Instance.IsMainPointerCreatingStroke()
                || m_Instance.IsLineEnabled()
            )
                return true;

            return false;
        }

        public void SetInPlaybackMode(bool bInPlaybackMode)
        {
            m_InPlaybackMode = bInPlaybackMode;
        }

        public void EatLineEnabledInput()
        {
            m_EatLineEnabledInputFrames = 2;
        }

        /// Causes pointer manager to begin or end a stroke; takes effect next frame.
        public void EnableLine(bool bEnable)
        {
            // If we've been requested to eat input, discard any valid input until we've received
            //  some invalid input.
            if (m_EatLineEnabledInputFrames > 0)
            {
                if (!bEnable)
                {
                    --m_EatLineEnabledInputFrames;
                }
                m_LineEnabled = false;
            }
            else
            {
                m_LineEnabled = bEnable;
            }
        }

        public bool IsLineEnabled()
        {
            return m_LineEnabled;
        }

        public void UseSymmetryWidget(bool bUse)
        {
            Debug.LogError(
                "[PointerManager.UseSymmetryWidget] use=" + bUse +
                " mode=" + m_CurrentSymmetryMode);
            m_UseSymmetryWidget = bUse;
        }

        // ---- Unity events

        void Awake()
        {
            m_Instance = this;

            Debug.Assert(m_MaxPointers > 0);
            m_Pointers = new PointerData[m_MaxPointers];
            m_RemoteUserPointers = new List<PointerScript>();
            m_CustomMirrorMatrices = new List<Matrix4x4>();
            m_ScriptedPointers = new List<PointerScript>();
            m_ScriptedPointerPaintOverrides = new List<PointerPaintingOverride>();
            m_ScriptedPointerForceNewStrokeRequests = new HashSet<int>();

            for (int i = 0; i < m_Pointers.Length; ++i)
            {
                //set our main pointer as the zero index
                bool bMain = (i == 0);
                var data = new PointerData();
                GameObject obj = (GameObject)Instantiate(bMain ? m_MainPointerPrefab : m_AuxPointerPrefab);
                obj.transform.parent = transform;
                data.m_Script = obj.GetComponent<PointerScript>();
                data.m_Script.EnableDebugViewControlPoints(bMain && m_DebugViewControlPoints);
                data.m_Script.ChildIndex = i;
                data.m_UiEnabled = bMain;
                m_Pointers[i] = data;
                if (bMain)
                {
                    m_MainPointerData = data;
                }
            }

            m_CurrentLineCreationState = LineCreationState.WaitingForInput;
            m_StraightEdgeProxyActive = false;
            m_StraightEdgeGesture = new CircleGesture();
            App.Scene.MainCanvas.PoseChanged += OnActiveCanvasPoseChanged;


            if (m_SymmetryWidget)
            {
                m_SymmetryWidgetScript = m_SymmetryWidget.GetComponent<SymmetryWidget>();
            }

            //initialize rendering requests to default to hiding everything
            m_PointersRenderingRequested = false;
            m_PointersRenderingActive = true;

            m_FreePaintPointerAngle =
                PlayerPrefs.GetFloat(PLAYER_PREFS_POINTER_ANGLE, m_DefaultPointerAngle);

            App.Scene.MainCanvas.PoseChanged += OnPoseChanged;
        }
        private void OnPoseChanged(TrTransform prev, TrTransform current)
        {
            // Calculate differences
            Vector3 translationDiff = current.translation - prev.translation;
            Quaternion rotationDiff = current.rotation * Quaternion.Inverse(prev.rotation);

            // Scripted pointers should translate and rotate with the scene
            // Apply differences to target TrTransform
            foreach (var pointer in m_ScriptedPointers)
            {
                var tr = pointer.transform;
                tr.position += translationDiff;
                tr.rotation *= rotationDiff;
            }
        }

        protected void OnDestroy()
        {
            App.Scene.MainCanvas.PoseChanged -= OnPoseChanged;
        }

        private void OnActiveCanvasPoseChanged(TrTransform prev, TrTransform current)
        {
            CalculateMirrorMatrices();
        }

        public PointerScript CreateScriptedPointer()
        {
            GameObject obj = (GameObject)Instantiate(m_AuxPointerPrefab, transform, true);
            var script = obj.GetComponent<PointerScript>();
            script.ChildIndex = m_ScriptedPointers.Count - 1;
            m_ScriptedPointers.Add(script);
            return script;
        }

        void Start()
        {
            m_SymmetryPointerColors = new List<Color>();
            m_SymmetryPointerBrushes = new List<BrushDescriptor>();
            SetSymmetryMode(SymmetryMode.None, false);
            m_PointersHideOnControllerLoss = App.VrSdk.GetControllerDof() == VrSdk.DoF.Six;

            // Migrate setting, but only if it's non-zero
            if (PlayerPrefs.HasKey(PLAYER_PREFS_POINTER_ANGLE_OLD))
            {
                var prev = PlayerPrefs.GetFloat(PLAYER_PREFS_POINTER_ANGLE_OLD);
                PlayerPrefs.DeleteKey(PLAYER_PREFS_POINTER_ANGLE_OLD);
                if (prev != 0)
                {
                    PlayerPrefs.SetFloat(PLAYER_PREFS_POINTER_ANGLE, prev);
                }
            }

            RefreshFreePaintPointerAngle();
        }

        void Update()
        {
            bool endpointSnapActive = false;
            if (!VoxelStraightEdgeGuideActive && m_StraightEdgeEnabled && m_CurrentLineCreationState == LineCreationState.RecordingInput)
            {
                bool padSnap = InputManager.Brush.GetCommand(InputManager.SketchCommands.MenuContextClick) &&
                    SketchControlsScript.m_Instance.ShouldRespondToPadInput(InputManager.ControllerName.Num);
                bool allowEndpointSnap = !m_RingTangentLock && !m_RingPlaneLock;
                m_StraightEdgeGuide.SnapEnabled = padSnap && allowEndpointSnap;

                // Snap endpoint while actively drawing
                Vector3 pointerPosition = MainPointer.transform.position;
                bool endpointSnapped = false;
                if (allowEndpointSnap && StraightEdgeGuide.CurrentShape == StraightEdgeGuideScript.Shape.Line &&
                    m_StraightEdgeGuide.TryGetEndpointSnap(pointerPosition, out Vector3 snappedEndpoint))
                {
                    // Get the origin to avoid snapping to it (which would create degenerate strokes)
                    Vector3 origin = Coords.CanvasPose * m_StraightEdgeGuide.GetOriginPos();
                    if ((snappedEndpoint - origin).sqrMagnitude > 1e-6f)
                    {
                        SetMainPointerPosition(snappedEndpoint);
                        pointerPosition = snappedEndpoint;
                        endpointSnapped = true;
                    }
                }

                endpointSnapActive = m_StraightEdgeGuide.UpdateTarget(pointerPosition, endpointSnapped, allowEndpointSnap);
            }

            // Preview endpoint snapping when not actively drawing
            if (!VoxelStraightEdgeGuideActive && m_StraightEdgeEnabled &&
                m_CurrentLineCreationState == LineCreationState.WaitingForInput &&
                StraightEdgeGuide.CurrentShape == StraightEdgeGuideScript.Shape.Line)
            {
                Vector3 pointerPosition = m_MainPointerData.m_Script.transform.position;
                if (!m_RingTangentLock && !m_RingPlaneLock &&
                    m_StraightEdgeGuide.TryGetEndpointSnap(pointerPosition, out Vector3 snappedPosition))
                {
                    SetMainPointerPosition(snappedPosition);
                    endpointSnapActive = true;
                }
            }

            if (!VoxelStraightEdgeGuideActive) m_StraightEdgeGuide.UpdateEndpointSnapHaptics(endpointSnapActive);

            if (SymmetryModeEnabled)
            {
                //if we're not showing the symmetry widget, keep it locked where needed
                if (!m_UseSymmetryWidget)
                {
                    if (m_CurrentSymmetryMode == SymmetryMode.SinglePlane)
                    {
                        m_SymmetryWidget.position = Vector3.zero;
                        m_SymmetryWidget.rotation = Quaternion.identity;
                    }
                    else if (m_CurrentSymmetryMode == SymmetryMode.MultiMirror)
                    {
                        m_SymmetryWidget.position = SketchSurfacePanel.m_Instance.transform.position;
                        m_SymmetryWidget.rotation = SketchSurfacePanel.m_Instance.transform.rotation;
                    }
                    else if (m_CurrentSymmetryMode == SymmetryMode.CustomSymmetryMode)
                    {
                        m_SymmetryWidget.position = SketchSurfacePanel.m_Instance.transform.position;
                        m_SymmetryWidget.rotation = SketchSurfacePanel.m_Instance.transform.rotation;
                    }
                    else if (m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode)
                    {
                        m_SymmetryWidget.position = SketchSurfacePanel.m_Instance.transform.position;
                        m_SymmetryWidget.rotation = SketchSurfacePanel.m_Instance.transform.rotation;
                    }
                }
            }

            //update pointers
            if (!m_InPlaybackMode && !PanelManager.m_Instance.IntroSketchbookMode)
            {
                // This is special code to prevent z-fighting in monoscopic mode.
                float fPointerLift = 0.0f;
                if (App.VrSdk.GetHmdDof() == VrSdk.DoF.None)
                {
                    if (m_LineEnabled)
                    {
                        // If we just became enabled, randomize our pointer lift start point.
                        if (!m_SketchSurfaceLineWasEnabled)
                        {
                            m_SketchSurfaceLineDepth = m_SketchSurfaceLineDepthVarianceBase +
                                UnityEngine.Random.Range(0.0f, m_SketchSurfaceLineDepthVariance);
                        }

                        // While enabled, add depth as a function of distance moved.
                        m_SketchSurfaceLineDepth += m_MainPointerData.m_Script.GetMovementDelta() *
                            m_SketchSurfaceLineDepthIncrement;
                    }
                    else
                    {
                        m_SketchSurfaceLineDepth = m_SketchSurfaceLineDepthVarianceBase;
                    }

                    fPointerLift = m_SketchSurfaceLineDepth;
                    m_SketchSurfaceLineWasEnabled = m_LineEnabled;
                }

                // Update each pointer's line depth with the monoscopic sketch surface pointer lift.
                for (int i = 0; i < m_NumActivePointers; ++i)
                {
                    m_Pointers[i].m_Script.MonoscopicLineDepth = fPointerLift;
                    m_Pointers[i].m_Script.UpdatePointer();
                }
                for (int i = 0; i < m_ScriptedPointers.Count; ++i)
                {
                    m_ScriptedPointers[i].UpdatePointer();
                }
            }

            //update pointer rendering according to state
            if (!m_PointersHideOnControllerLoss || InputManager.Brush.IsTrackedObjectValid)
            {
                //show pointers according to requested visibility
                SetPointersRenderingEnabled(m_PointersRenderingRequested);
            }
            else
            {
                //turn off pointers
                SetPointersRenderingEnabled(false);
                DisablePointerPreviewLine();
            }

            for (int i = 0; i < m_RemoteUserPointers.Count; ++i)
            {
                m_RemoteUserPointers[i].UpdatePointer();
            }
        }

        public void StoreBrushInfo()
        {
            m_StoredBrushInfo = new StoredBrushInfo
            {
                brush = MainPointer.CurrentBrush,
                size01 = MainPointer.BrushSize01,
                color = PointerColor,
            };
        }

        public void RestoreBrushInfo()
        {
            if (m_StoredBrushInfo == null) { return; }
            var info = m_StoredBrushInfo.Value;
            SetBrushForAllPointers(info.brush);
            SetAllPointersBrushSize01(info.size01);
            MarkAllBrushSizeUsed();
            PointerColor = info.color;
        }

        public void RefreshFreePaintPointerAngle()
        {
            InputManager.m_Instance.SetControllersAttachAngle(m_FreePaintPointerAngle);
        }

        void SetPointersRenderingEnabled(bool bEnable)
        {
            if (m_PointersRenderingActive != bEnable)
            {
                foreach (PointerData rData in m_Pointers)
                {
                    rData.m_Script.EnableRendering(bEnable && rData.m_UiEnabled);
                }
                m_PointersRenderingActive = bEnable;
            }
        }

        public void EnablePointerStrokeGeneration(bool bActivate)
        {
            foreach (PointerData rData in m_Pointers)
            {
                // Note that pointers with m_UiEnabled=false may still be employed during scene playback.
                rData.m_Script.gameObject.SetActive(bActivate);
            }
        }

        public void EnablePointerLights(bool bEnable)
        {
            foreach (PointerData rData in m_Pointers)
            {
                rData.m_Script.AllowPreviewLight(bEnable && rData.m_UiEnabled);
            }
        }

        public void RequestPointerRendering(bool bEnable)
        {
            m_PointersRenderingRequested = bEnable;
        }

        public void SetPointersAudioForPlayback()
        {
            foreach (PointerData rData in m_Pointers)
            {
                rData.m_Script.SetAudioClipForPlayback();
            }
        }

        private PointerData GetPointerData(ControllerName name)
        {
            // TODO: replace with something better that handles multiple controllers
            switch (name)
            {
                case ControllerName.Brush:
                    return m_Pointers[0];
                default:
                    Debug.AssertFormat(false, "No pointer for controller {0}", name);
                    return null;
            }
        }

        public void AllowPointerPreviewLine(bool bAllow)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.AllowPreviewLine(bAllow);
            }
        }

        public void DisablePointerPreviewLine()
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.DisablePreviewLine();
            }
        }

        public void ResetPointerAudio()
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.ResetAudio();
            }
        }

        public void SetPointerPreviewLineDelayTimer()
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.SetPreviewLineDelayTimer();
            }
        }

        public void ExplicitlySetAllPointersBrushSize(float fSize)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.BrushSizeAbsolute = fSize;
            }
        }

        public void MarkAllBrushSizeUsed()
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.MarkBrushSizeUsed();
            }
        }

        public void SetAllPointersBrushSize01(float t)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.BrushSize01 = t;
            }
        }

        public void AdjustAllPointersBrushSize01(float dt)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.BrushSize01 += dt;
            }
        }

        public void SetBrushForAllPointers(BrushDescriptor desc)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.SetBrush(desc);
            }
        }

        public void SetPointerTransform(ControllerName name, Vector3 v, Quaternion q)
        {
            Transform pointer = GetPointer(name).transform;
            if (pointer == MainPointer.transform) RestoreUnspunMainPointer();
            pointer.position = v;
            pointer.rotation = q;
            UpdateSymmetryPointerTransforms();
        }

        public void SetMainPointerPosition(Vector3 vPos)
        {
            // Partial setters specify a displayed world pose (including snapping).
            var spin = GetStrokeSpinTransform();
            RestoreUnspunMainPointer();
            m_MainPointerData.m_Script.transform.position = spin.inverse * vPos;
            UpdateSymmetryPointerTransforms();
        }

        public void SetMainPointerRotation(Quaternion qRot)
        {
            var spin = GetStrokeSpinTransform();
            RestoreUnspunMainPointer();
            m_MainPointerData.m_Script.transform.rotation = Quaternion.Inverse(spin.rotation) * qRot;
            UpdateSymmetryPointerTransforms();
        }

        public void SetMainPointerPositionAndForward(Vector3 vPos, Vector3 vForward)
        {
            RestoreUnspunMainPointer();
            m_MainPointerData.m_Script.transform.position = vPos;
            m_MainPointerData.m_Script.transform.forward = vForward;
            if (App.Config.m_SdkMode == SdkMode.Monoscopic)
            {
                // Monoscopic has a different codepath so we need to do this here.
                // TODO figure out how to remove this conditional
                // without calling UpdateSymmetryPointerTransforms multiple times
                UpdateSymmetryPointerTransforms();
            }
        }

        private void EnsureScriptedPointerPaintData(int pointerCount)
        {
            if (m_ScriptedPointerPaintOverrides == null)
            {
                m_ScriptedPointerPaintOverrides = new List<PointerPaintingOverride>();
            }

            if (m_ScriptedPointerHasRecordedStrokeThisLine == null)
            {
                m_ScriptedPointerHasRecordedStrokeThisLine = new List<bool>();
            }

            if (m_ScriptedPointerForceNewStrokeRequests == null)
            {
                m_ScriptedPointerForceNewStrokeRequests = new HashSet<int>();
            }

            if (m_ScriptedPointerPaintOverrides.Count < pointerCount)
            {
                while (m_ScriptedPointerPaintOverrides.Count < pointerCount)
                {
                    m_ScriptedPointerPaintOverrides.Add(PointerPaintingOverride.Inherit);
                }
            }
            else if (m_ScriptedPointerPaintOverrides.Count > pointerCount)
            {
                m_ScriptedPointerPaintOverrides.RemoveRange(pointerCount,
                    m_ScriptedPointerPaintOverrides.Count - pointerCount);
            }

            if (m_ScriptedPointerHasRecordedStrokeThisLine.Count < pointerCount)
            {
                while (m_ScriptedPointerHasRecordedStrokeThisLine.Count < pointerCount)
                {
                    m_ScriptedPointerHasRecordedStrokeThisLine.Add(false);
                }
            }
            else if (m_ScriptedPointerHasRecordedStrokeThisLine.Count > pointerCount)
            {
                m_ScriptedPointerHasRecordedStrokeThisLine.RemoveRange(pointerCount,
                    m_ScriptedPointerHasRecordedStrokeThisLine.Count - pointerCount);
            }

            if (m_ScriptedPointerForceNewStrokeRequests.Count > 0)
            {
                m_ScriptedPointerForceNewStrokeRequests.RemoveWhere(i => i >= pointerCount);
            }
        }

        private void ResetScriptedPointerPaintData()
        {
            m_ScriptedPointerPaintOverrides?.Clear();
            m_ScriptedPointerRequestedPaintModes = null;
            m_ScriptedPointerHasRecordedStrokeThisLine?.Clear();
            m_ScriptedPointerForceNewStrokeRequests?.Clear();
            m_ScriptedPointersNeedMainStrokeMerge = false;
        }

        private void ResetScriptedPointerStrokeContinuationState()
        {
            if (m_ScriptedPointerHasRecordedStrokeThisLine != null)
            {
                for (int i = 0; i < m_ScriptedPointerHasRecordedStrokeThisLine.Count; ++i)
                {
                    m_ScriptedPointerHasRecordedStrokeThisLine[i] = false;
                }
            }

            m_ScriptedPointersNeedMainStrokeMerge = false;
        }

        private bool IsValidScriptedPointerIndex(int index, bool logModeWarning = true)
        {
            if (m_CurrentSymmetryMode != SymmetryMode.ScriptedSymmetryMode)
            {
                if (logModeWarning)
                {
                    Debug.LogWarning("Pointer paint overrides are only available in scripted symmetry mode.");
                }
                return false;
            }

            if (index < 0 || index >= m_NumActivePointers)
            {
                Debug.LogWarning($"Pointer index {index} is out of range for scripted overrides.");
                return false;
            }

            EnsureScriptedPointerPaintData(m_NumActivePointers);
            return true;
        }

        public PointerPaintingOverride GetScriptedPointerPaintOverride(int index)
        {
            if (!IsValidScriptedPointerIndex(index, logModeWarning: false))
            {
                return PointerPaintingOverride.Inherit;
            }

            return m_ScriptedPointerPaintOverrides[index];
        }

        public List<PointerPaintingOverride> GetScriptedPointerPaintOverridesSnapshot()
        {
            if (m_CurrentSymmetryMode != SymmetryMode.ScriptedSymmetryMode)
            {
                return new List<PointerPaintingOverride>();
            }

            EnsureScriptedPointerPaintData(m_NumActivePointers);
            return m_ScriptedPointerPaintOverrides.Take(m_NumActivePointers).ToList();
        }

        public void SetScriptedPointerPaintOverride(int index, PointerPaintingOverride mode)
        {
            if (!IsValidScriptedPointerIndex(index))
            {
                return;
            }

            m_ScriptedPointerPaintOverrides[index] = mode;

            if (mode != PointerPaintingOverride.ForcedOn)
            {
                m_ScriptedPointerForceNewStrokeRequests.Remove(index);
            }
        }

        public void SetScriptedPointerPaintModes(List<PointerPaintingOverride> modes)
        {
            if (m_CurrentSymmetryMode != SymmetryMode.ScriptedSymmetryMode)
            {
                return;
            }
            // Main() runs before its returned pointer count is applied. Keep the
            // requested modes until UpdateScriptedTransforms has resized the pool.
            m_ScriptedPointerRequestedPaintModes = modes;
        }

        public void ForceScriptedPointerNewStroke(int index)
        {
            if (!IsValidScriptedPointerIndex(index))
            {
                return;
            }

            m_ScriptedPointerForceNewStrokeRequests.Add(index);
        }

        private bool ShouldPointerPaint(int index)
        {
            bool shouldPaint = m_LineEnabled;

            if (m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode &&
                m_ScriptedPointerPaintOverrides != null &&
                index < m_ScriptedPointerPaintOverrides.Count)
            {
                switch (m_ScriptedPointerPaintOverrides[index])
                {
                    case PointerPaintingOverride.ForcedOn:
                        shouldPaint = true;
                        break;
                    case PointerPaintingOverride.ForcedOff:
                        shouldPaint = false;
                        break;
                }
            }

            return shouldPaint;
        }

        private bool IsLineRequested()
        {
            if (m_LineEnabled)
            {
                return true;
            }

            if (m_CurrentSymmetryMode != SymmetryMode.ScriptedSymmetryMode ||
                m_ScriptedPointerPaintOverrides == null)
            {
                return false;
            }

            int pointerCount = Mathf.Min(m_NumActivePointers, m_ScriptedPointerPaintOverrides.Count);
            for (int i = 0; i < pointerCount; ++i)
            {
                if (m_ScriptedPointerPaintOverrides[i] == PointerPaintingOverride.ForcedOn)
                {
                    return true;
                }
            }

            return false;
        }

        private void StartPointerStroke(int pointerIndex)
        {
            StartPointerStroke(pointerIndex, App.Scene.ActiveCanvas);
        }

        private void StartPointerStroke(int pointerIndex, CanvasScript canvas)
        {
            if (pointerIndex < 0 || pointerIndex >= m_NumActivePointers)
            {
                return;
            }

            if (!ShouldPointerPaint(pointerIndex))
            {
                return;
            }

            PointerData pointerData = m_Pointers[pointerIndex];
            PointerScript script = pointerData.m_Script;

            if (script.IsCreatingStroke())
            {
                return;
            }

            script.DisablePreviewLine();
            script.AllowPreviewLine(false);

            var xfPointer_CS = canvas.AsCanvas[script.transform];

            ParametricStrokeCreator currentCreator = null;
            if (m_StraightEdgeEnabled)
            {
                switch (StraightEdgeGuide.CurrentShape)
                {
                    case StraightEdgeGuideScript.Shape.Line:
                        currentCreator = new LineCreator(xfPointer_CS, flat: true);
                        break;
                    case StraightEdgeGuideScript.Shape.Circle:
                        currentCreator = new CircleCreator(xfPointer_CS);
                        break;
                    case StraightEdgeGuideScript.Shape.Sphere:
                        currentCreator = new SphereCreator(
                            xfPointer_CS,
                            script.BrushSizeAbsolute,
                            canvas.transform.GetUniformScale());
                        break;
                }
            }

            bool resetColors = true;
            bool resetBrushes = true;
            if (CurrentSymmetryMode is SymmetryMode.ScriptedSymmetryMode or SymmetryMode.MultiMirror)
            {
                if (m_SymmetryPointerColors != null && m_SymmetryPointerColors.Count > 0)
                {
                    script.SetColor(m_SymmetryPointerColors[pointerIndex % m_SymmetryPointerColors.Count]);
                    resetColors = false;
                }

                if (m_SymmetryPointerBrushes != null && m_SymmetryPointerBrushes.Count > 0)
                {
                    script.SetBrush(m_SymmetryPointerBrushes[pointerIndex % m_SymmetryPointerBrushes.Count]);
                    resetBrushes = false;
                }
            }

            if (resetBrushes)
            {
                script.CurrentBrush = MainPointer.CurrentBrush;
            }

            if (resetColors)
            {
                var color = JitterEnabled
                    ? GenerateJitteredColor(m_lastChosenColor, script.CurrentBrush.m_ColorLuminanceMin)
                    : m_lastChosenColor;
                script.SetColor(color);
            }

            script.CreateNewLine(
                canvas,
                xfPointer_CS,
                currentCreator,
                m_StraightEdgeProxyActive ? m_StraightEdgeProxyBrush : null);
            script.SetControlPoint(xfPointer_CS, isKeeper: true);
        }

        private void StopPointerStroke(int pointerIndex, bool discard, bool markGroupContinue = false)
        {
            if (pointerIndex < 0 || pointerIndex >= m_NumActivePointers)
            {
                return;
            }

            var pointer = m_Pointers[pointerIndex].m_Script;
            if (!pointer.IsCreatingStroke())
            {
                return;
            }

            PointerScript groupStart = null;
            uint groupStartTime = 0;
            DetachPointerStroke(pointerIndex, discard, ref groupStart, ref groupStartTime,
                isFinalStroke: true, forceGroupContinue: markGroupContinue);

            if (discard)
            {
                return;
            }

            bool duringRecording = m_CurrentLineCreationState == LineCreationState.RecordingInput;
            if (m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode && duringRecording)
            {
                EnsureScriptedPointerPaintData(m_NumActivePointers);
                if (pointerIndex < m_ScriptedPointerHasRecordedStrokeThisLine.Count)
                {
                    m_ScriptedPointersNeedMainStrokeMerge = true;
                    m_ScriptedPointerHasRecordedStrokeThisLine[pointerIndex] = true;
                }
            }
        }

        private void DetachPointerStroke(
            int pointerIndex,
            bool discard,
            ref PointerScript groupStart,
            ref uint groupStartTime,
            bool isFinalStroke,
            bool forceGroupContinue = false)
        {
            if (pointerIndex < 0 || pointerIndex >= m_NumActivePointers)
            {
                return;
            }

            var pointer = m_Pointers[pointerIndex].m_Script;
            if (!pointer.IsCreatingStroke())
            {
                return;
            }

            bool bDiscardLine = discard || pointer.ShouldDiscardCurrentLine();
            if (bDiscardLine)
            {
                pointer.DetachLine(true, null, SketchMemoryScript.StrokeFlags.None, false);
            }
            else
            {
                SketchMemoryScript.StrokeFlags flags = SketchMemoryScript.StrokeFlags.None;
                if (groupStart == null)
                {
                    groupStart = pointer;
                    groupStartTime = groupStart.TimestampMs;
                }
                else
                {
                    flags |= SketchMemoryScript.StrokeFlags.IsGroupContinue;
                    // Scripted branches may begin partway through the same gesture.
                    // Keep their real playback timestamps; flags define Undo grouping.
                    Debug.Assert(m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode ||
                        pointer.TimestampMs == groupStartTime);
                }

                if (forceGroupContinue)
                {
                    flags |= SketchMemoryScript.StrokeFlags.IsGroupContinue;
                }

                Stroke stroke = pointer.DetachLine(false, null, flags, isFinalStroke);
                AddStrokeToActiveSymmetryGroup(stroke, pointerIndex);
                if (m_StraightEdgeEnabled &&
                    m_StraightEdgeGuide.CurrentShape == StraightEdgeGuideScript.Shape.Line)
                {
                    m_StraightEdgeGuide.RegisterLineStroke(stroke);
                }
            }
        }

        private void UpdateScriptedPointerPaintingDuringRecording()
        {
            if (m_CurrentSymmetryMode != SymmetryMode.ScriptedSymmetryMode)
            {
                return;
            }

            EnsureScriptedPointerPaintData(m_NumActivePointers);
            var canvas = App.Scene.ActiveCanvas;

            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                var script = m_Pointers[i].m_Script;
                bool isPainting = script.IsCreatingStroke();

                if (m_ScriptedPointerForceNewStrokeRequests.Remove(i))
                {
                    if (isPainting)
                    {
                        bool markContinue =
                            m_ScriptedPointerHasRecordedStrokeThisLine[i];
                        StopPointerStroke(i, discard: false, markGroupContinue: markContinue);
                        isPainting = false;
                    }

                    if (ShouldPointerPaint(i) ||
                        m_ScriptedPointerPaintOverrides[i] == PointerPaintingOverride.ForcedOn)
                    {
                        StartPointerStroke(i, canvas);
                        continue;
                    }
                }

                bool shouldPaint = ShouldPointerPaint(i);
                if (shouldPaint)
                {
                    if (!isPainting)
                    {
                        StartPointerStroke(i, canvas);
                    }
                }
                else if (isPainting)
                {
                    bool markContinue =
                        m_ScriptedPointerHasRecordedStrokeThisLine[i];
                    StopPointerStroke(i, discard: false, markGroupContinue: markContinue);
                }
            }
        }

        private void UpdateScriptedTransforms(out bool bNeedsDummyPointer)
        {
            Transform rAttachPoint_GS = InputManager.m_Instance.GetBrushControllerAttachPoint();

            var result = LuaManager.Instance.CallActiveSymmetryScript(LuaNames.Main);

            if (result == null)
            {
                m_ScriptedTransforms = new List<TrTransform> { TrTransform.identity };
                ChangeNumActivePointers(0);
                ResetScriptedPointerPaintData();
                bNeedsDummyPointer = false;
                return;
            }

            List<TrTransform> transforms = result.AsSingleTrList();

            int prevCount = m_ScriptedTransforms != null ? m_ScriptedTransforms.Count : 0;
            if (transforms.Count != prevCount || m_ScriptedTransforms == null)
            {
                if (prevCount > transforms.Count)
                {
                    for (int i = transforms.Count; i < prevCount && i < m_NumActivePointers; ++i)
                    {
                        bool markContinue =
                            i < m_ScriptedPointerHasRecordedStrokeThisLine.Count &&
                            m_ScriptedPointerHasRecordedStrokeThisLine[i];
                        StopPointerStroke(i, discard: false, markGroupContinue: markContinue);
                    }
                }
                ChangeNumActivePointers(transforms.Count);
                EnsureScriptedPointerPaintData(transforms.Count);
                m_ScriptedTransforms = new List<TrTransform>(transforms.Count);
                m_ScriptedTrFixes = new List<TrTransform>(transforms.Count);
            }
            else
            {
                m_ScriptedTransforms.Clear();
                m_ScriptedTrFixes.Clear();
            }

            EnsureScriptedPointerPaintData(m_NumActivePointers);
            if (m_ScriptedPointerRequestedPaintModes != null)
            {
                for (int i = 0; i < m_NumActivePointers; ++i)
                {
                    m_ScriptedPointerPaintOverrides[i] =
                        i < m_ScriptedPointerRequestedPaintModes.Count
                            ? m_ScriptedPointerRequestedPaintModes[i]
                            : PointerPaintingOverride.Inherit;
                }
                m_ScriptedPointerRequestedPaintModes = null;
            }

            bNeedsDummyPointer = true;
            MatrixListApiWrapper matList = result as MatrixListApiWrapper;

            for (var i = 0; i < transforms.Count; i++)
            {
                var tr = transforms[i];
                TrTransform newTr_CS = TrTransform.identity;
                switch (result._Space)
                {
                    case ScriptCoordSpace.Default:
                    case ScriptCoordSpace.Polar:
                        {
                            // Check to see if any pointers have an unchanged position
                            if (tr.translation == SymmetryApiWrapper.brushOffset)
                            {
                                bNeedsDummyPointer = false;
                            }
                            var xfWidget_GS = TrTransform.FromTransform(m_SymmetryWidget);
                            var xfWidget_CS = App.Scene.MainCanvas.AsCanvas[m_SymmetryWidget];
                            var xfPointer_CS = TrTransform.T(LuaManager.Instance.GetPastBrushPos(0));
                            var brushToWidget_CS = xfWidget_CS.inverse * xfPointer_CS;
                            TrTransform pos = TrTransform.T(-brushToWidget_CS.translation + tr.translation);
                            newTr_CS = TrTransform.T(pos.translation);
                            TrTransform rot = TrTransform.R(tr.rotation);
                            newTr_CS = rot * newTr_CS;
                            newTr_CS = xfWidget_GS * newTr_CS * xfWidget_GS.inverse;
                            break;
                        }
                    case ScriptCoordSpace.Widget: // The only coordinate space that supports matrices
                        {
                            var mat = matList[i]._Matrix;

                            var xfCenter_GS = TrTransform.FromTransform(m_SymmetryWidget);
                            (TrTransform, TrTransform) trAndFix = TrFromMatrixWithFixedReflections(mat);
                            var newTr_GS = xfCenter_GS * trAndFix.Item1 * xfCenter_GS.inverse;
                            m_ScriptedTrFixes.Add(trAndFix.Item2);
                            newTr_CS = newTr_GS;
                        }
                        break;
                    case ScriptCoordSpace.Canvas:
                        {
                            if (matList == null)
                            {
                                // Existing Path results are world-space translation offsets.
                                bNeedsDummyPointer = false;
                                newTr_CS = TrTransform.T(tr.translation);
                                break;
                            }

                            // MatrixList results are actions in the active canvas frame.
                            // Apply them to the unscaled physical pointer pose so the
                            // previous frame's scripted pointer scale cannot accumulate.
                            var mat = matList[i]._Matrix;
                            var canvas_GS = App.Scene.ActiveCanvas.Pose;
                            var action_GS = canvas_GS * tr * canvas_GS.inverse;
                            var pointer0_GS = TrTransform.FromTransform(m_MainPointerData.m_Script.transform);
                            var basePointer_GS = pointer0_GS;
                            basePointer_GS.scale = 1;
                            var fixTr = TrTransform.identity;
                            if (mat.lossyScale.x < 0 || mat.lossyScale.y < 0 || mat.lossyScale.z < 0)
                            {
                                fixTr = new Plane(Vector3.right, 0).ToTrTransform();
                            }
                            var target_GS = action_GS * basePointer_GS * fixTr;
                            if ((target_GS.translation - basePointer_GS.translation).sqrMagnitude < 1e-8f)
                            {
                                bNeedsDummyPointer = false;
                            }
                            newTr_CS = target_GS * pointer0_GS.inverse;
                            break;
                        }
                    case ScriptCoordSpace.Pointer:
                        {
                            // Check to see if any pointers have an unchanged position
                            if (tr.translation == Vector3.zero)
                            {
                                bNeedsDummyPointer = false;
                            }
                            Quaternion pointerRot_GS = rAttachPoint_GS.rotation * FreePaintTool.sm_OrientationAdjust;
                            pointerRot_GS *= Quaternion.Euler(0, 180, 0);
                            newTr_CS.translation = pointerRot_GS * tr.translation;
                            break;
                        }
                }
                m_ScriptedTransforms.Add(newTr_CS);
            }
        }


        public void GenerateScriptedPointerTransforms()
        {
            UpdateScriptedTransforms(out var needsDummyPointer);
            Transform rAttachPoint_GS = InputManager.m_Instance.GetBrushControllerAttachPoint();

            // If none of the pointers match the normal pointer location then we need to show a dummy pointer
            var dummyPointer = rAttachPoint_GS.GetComponentInChildren<PointerScript>()?.gameObject;

            if (needsDummyPointer)
            {
                if (dummyPointer == null)
                {
                    dummyPointer = Instantiate(m_DummyPointerPrefab, rAttachPoint_GS);
                    dummyPointer.GetComponent<PointerScript>().BrushSize01 = 0.001f;
                }
                dummyPointer.SetActive(true);
            }
            else
            {
                if (dummyPointer != null)
                {
                    dummyPointer.SetActive(false);
                }
            }
        }

        public void SetSymmetryMode(SymmetryMode mode, bool recordCommand = true)
        {
            string caller = "none";
            var frame = new System.Diagnostics.StackTrace(1, false).GetFrame(0);
            if (frame != null && frame.GetMethod() != null)
            {
                var method = frame.GetMethod();
                caller = (method.DeclaringType != null ? method.DeclaringType.Name : "?") +
                    "." + method.Name;
            }
            Debug.LogError(
                "[PointerManager.SetSymmetryMode] from=" + m_CurrentSymmetryMode +
                " to=" + mode +
                " record=" + recordCommand +
                " useWidget=" + m_UseSymmetryWidget +
                " caller=" + caller);
            // Early out if we're already in the requested mode (but allow None for initial hide of widget)
            if (mode != SymmetryMode.None && m_CurrentSymmetryMode == mode) return;

            SymmetryMirrorMove.End();
            SymmetryPeerPreview.Hide();

            if (m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode)
            {
                LuaManager.Instance.EndActiveScript(LuaApiCategory.SymmetryScript);
                ResetScriptedPointerPaintData();
                // Scripted matrices may scale pointer 0. The physical pointer starts
                // subsequent symmetry modes at its normal room-space scale.
                m_MainPointerData.m_Script.transform.SetUniformScale(1);
            }

            int active = m_NumActivePointers;
            switch (mode)
            {
                case SymmetryMode.None:
                    active = 1;
                    break;
                case SymmetryMode.SinglePlane:
                case SymmetryMode.TwoHanded:
                    active = 2;
                    break;
                case SymmetryMode.MultiMirror:
                    // Don't call CalculateMirrorPointers
                    // as this is handled below
                    CalculateMirrorMatrices();
                    CalculateMirrorColors(m_CustomMirrorMatrices.Count);
                    active = m_CustomMirrorMatrices.Count;
                    break;
                case SymmetryMode.ScriptedSymmetryMode:
                    var script = LuaManager.Instance.GetActiveScript(LuaApiCategory.SymmetryScript);
                    LuaManager.Instance.InitScript(script);
                    GenerateScriptedPointerTransforms();
                    active = m_ScriptedTransforms.Count;
                    break;
                case SymmetryMode.DebugMultiple:
                    active = DEBUG_MULTIPLE_NUM_POINTERS;
                    break;
            }
            if (m_NumActivePointers != active)
            {
                ChangeNumActivePointers(active);
            }

            var previousMode = m_CurrentSymmetryMode;
            m_CurrentSymmetryMode = mode;
            if (MirrorModeEnabled) { LastMirrorMode = mode; }
            m_SymmetryWidgetScript.SetAppearance();
            bool showGlass = m_UseSymmetryWidget && SymmetryModeEnabled;
            if (!showGlass && MirrorControlsPanel.PanelIsOpen)
            {
                showGlass = true;
            }
            m_SymmetryWidgetScript.Show(showGlass);
            if (mode == SymmetryMode.MultiMirror)
            {
                m_SymmetryWidgetScript.ApplyMultiMirrorTunnelDefault();
            }
            if (recordCommand)
            {
                var command = new SymmetryWidgetVisibleCommand(mode, previousMode);
                // Simple and custom symmetry edit the same linked mirror. Non-mirror modes
                // leave it behind; turning symmetry off keeps it ready to resume.
                var linked = SymmetryMirrors.Active;
                if (linked != null && mode != SymmetryMode.None && !MirrorModeEnabled)
                {
                    new ActivateMirrorCommand(null, created: false, parent: command);
                    SymmetryMirrors.Active = null;
                }
                else if (linked != null && MirrorModeEnabled)
                {
                    SymmetryMirrors.NoteSettingsChanged(command);
                }
                SketchMemoryScript.m_Instance.RecordCommand(command);
            }

            // User-initiated mode change only. Undo/redo/Start pass recordCommand=false
            // and must not close the settings panel as a side effect off the stack.
            if (recordCommand && mode != SymmetryMode.MultiMirror)
            {
                MultiMirrorSettingsPanel.CloseAllOpenInstances();
            }

        }

        private void ChangeNumActivePointers(int num)
        {
            if (num > m_Pointers.Length)
            {
                Debug.LogWarning($"Not enough pointers for mode. {num} requested, {m_Pointers.Length} available");
                num = m_Pointers.Length;
            }
            m_NumActivePointers = num;
            for (int i = 1; i < m_Pointers.Length; ++i)
            {
                var pointer = m_Pointers[i];
                bool enabled = i < m_NumActivePointers;
                pointer.m_UiEnabled = enabled;
                pointer.m_Script.gameObject.SetActive(enabled);
                pointer.m_Script.EnableRendering(m_PointersRenderingActive && enabled);
                if (enabled)
                {
                    pointer.m_Script.CopyInternals(m_Pointers[0].m_Script);
                }
            }

            App.Switchboard.TriggerMirrorVisibilityChanged();
        }

        // The widget is the active mirror, so a linked mirror's strokes come with it.
        public void ResetSymmetryToHome()
        {
            SymmetryMirrorMove.Begin();
            m_SymmetryWidgetScript.ResetToHome();
            SymmetryMirrorMove.End();
        }

        public void BringSymmetryToUser()
        {
            // Summoning is only for plain symmetry; linked mirrors belong to the drawing.
            if (SymmetryMirrors.Showing != null) { return; }
            m_SymmetryWidgetScript.BringToUser();
        }

        /// Given the position of a main pointer, find a corresponding symmetry position.
        /// Results are undefined unless you pass MainPointer or one of its
        /// dedicated symmetry pointers.
        public TrTransform GetSymmetryTransformFor(PointerScript pointer, TrTransform xfMain)
        {
            int child = pointer.ChildIndex;
            // "active pointers" is the number of pointers the symmetry widget is using,
            // including the main pointer.
            // ScriptedSymmetryMode controls ALL pointers including the pointer 0
            if (child == 0 || m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode)
            {
                return xfMain;
            }

            // This needs to be kept in sync with UpdateSymmetryPointerTransforms
            switch (m_CurrentSymmetryMode)
            {
                case SymmetryMode.SinglePlane:
                    {
                        return m_SymmetryWidgetScript.ReflectionPlane.ReflectPoseKeepHandedness(xfMain);
                    }

                case SymmetryMode.MultiMirror:
                    {
                        // Same rule as UpdateSymmetryPointerTransforms:
                        // copies live in the live widget frame.
                        (TrTransform, TrTransform) trAndFix;
                        TrTransform tr;
                        {
                            var xfCenter = MultiMirrorCenter();

                            trAndFix = TrFromMatrixWithFixedReflections(m_CustomMirrorMatrices[child]);
                            tr = xfCenter * trAndFix.Item1 * xfCenter.inverse;
                            LogMultiMirrorCenterIfChanged(xfCenter);
                        }
                        return tr * xfMain * trAndFix.Item2;
                    }
                case SymmetryMode.ScriptedSymmetryMode:
                    {
                        TrTransform scriptedTr;
                        {
                            scriptedTr = m_ScriptedTransforms[child];
                            // convert from canvas to world coords
                            scriptedTr *= App.Scene.Pose.inverse;
                        }
                        return scriptedTr;
                    }

                case SymmetryMode.DebugMultiple:
                    {
                        var xfLift = TrTransform.T(m_SymmetryDebugMultipleOffset * child);
                        return xfLift * xfMain;
                    }

                case SymmetryMode.TwoHanded:
                    {
                        return TrTransform.T(xfMain.translation - InputManager.m_Instance.GetWandControllerAttachPoint().position);
                    }
                default:
                    return xfMain;
            }
        }

        public void CalculateMirrors()
        {
            CalculateMirrorMatrices();
            CalculateMirrorColors();
            CalculateMirrorPointers();
            m_SymmetryWidgetScript.SetAppearance();
            // Every symmetry setting is changed through here, so this is where the active mirror
            // finds out that what it stands for has changed.
            SymmetryMirrors.NoteSettingsChanged();
        }

        internal static List<Matrix4x4> CreateHelicalMatrices(int copies, float angle, float advance)
        {
            var matrices = new List<Matrix4x4>();
            for (int i = 0; i < Mathf.Max(1, copies); i++)
            {
                matrices.Add(Matrix4x4.TRS(Vector3.up * (i * advance),
                    Quaternion.AngleAxis(i * angle, Vector3.up), Vector3.one));
            }
            return matrices;
        }

        internal TrTransform MultiMirrorCenter()
        {
            var center = TrTransform.FromTransform(m_SymmetryLockedToController
                ? MainPointer.transform : SymmetryWidget.GrabTransform_GS);
            // Helical advance is independent of widget size. Lattices scale with the widget.
            if (m_CustomSymmetryType == CustomSymmetryType.Helical) { center.scale = 1f; }
            return center;
        }

        private void CalculateMirrorMatrices()
        {
            m_CustomMirrorDomain = null;
            SymmetryLatticeBasis = Matrix4x4.identity;
            SymmetryLatticeIsHexagonal = false;
            switch (m_CustomSymmetryType)
            {
                case CustomSymmetryType.Penrose:
                    PenrosePattern = new PenroseTiling(m_PenroseSubdivisions, m_PenroseRadius, m_PenroseTiles);
                    // Map the source tile to each copy without moving the tiling's origin.
                    PenroseSourcePlacement = PenrosePattern.matrices[0];
                    var penroseSourceInverse = PenroseSourcePlacement.inverse;
                    m_CustomMirrorMatrices = PenrosePattern.matrices.Select(m => m * penroseSourceInverse).ToList();
                    m_CustomMirrorMatrices[0] = Matrix4x4.identity;
                    PenroseReferenceTile = PenrosePattern.tiles.FindIndex(tile => UsesPenroseTile(tile.kind));
                    break;
                case CustomSymmetryType.LineGroup:
                    var lineGroup = new LineGroupSymmetry(m_LineFamily, m_LineOrder,
                        m_LineRepeats, m_LineAdvance, m_LineAngle);
                    // The package uses Z as its axis; Open Brush's axis widget uses Y.
                    var lineGroupFrame = Matrix4x4.Rotate(Quaternion.Euler(-90f, 0f, 0f));
                    var lineGroupFrameInverse = lineGroupFrame.inverse;
                    m_CustomMirrorMatrices = lineGroup.matrices
                        .Select(m => lineGroupFrame * m * lineGroupFrameInverse).ToList();
                    // Clip the radially unbounded domain to a fixed display radius.
                    // Step advance determines only its axial extent.
                    LineGroupDomainPath = lineGroup.CreateDomainOutline(LineGroupDomainRadius).GetWirePath()
                        .Select(point => lineGroupFrame.MultiplyPoint3x4(point)).ToArray();
                    break;
                case CustomSymmetryType.SpaceGroup:
                    var spaceGroup = new SpaceGroupSymmetry(m_SpaceGroupNumber,
                        m_SpaceGroupRepeats, m_SpaceGroupCellSize, compact: true);
                    m_CustomMirrorMatrices = spaceGroup.matrices;
                    SymmetryLatticeBasis = spaceGroup.cellBasis;
                    // Rhombohedral groups now repeat on primitive rhombohedral vectors,
                    // rather than the three-direction basal plane of their hexagonal setting.
                    SymmetryLatticeIsHexagonal = m_SpaceGroupNumber >= 143 && m_SpaceGroupNumber <= 194
                        && spaceGroup.name[0] == 'P';
                    var spaceDomain = spaceGroup.CreateDomainOutline();
                    SpaceGroupDomainPaths = CreateDomainPaths(spaceDomain.vertices, spaceDomain.edges);
                    break;
                case CustomSymmetryType.Wallpaper:
                    var wallpaperSym = new WallpaperSymmetry(
                        m_WallpaperSymmetryGroup,
                        m_WallpaperSymmetryX,
                        m_WallpaperSymmetryY,
                        1,
                        m_WallpaperSymmetryScaleX,
                        m_WallpaperSymmetryScaleY,
                        m_WallpaperSymmetrySkewX,
                        m_WallpaperSymmetrySkewY,
                        compact: true
                    );
                    m_CustomMirrorMatrices = wallpaperSym.matrices;
                    m_CustomMirrorDomain = wallpaperSym.groupProperties.fundamentalRegion.points;
                    // These are the same translation vectors used by WallpaperSymmetry.
                    var translationX = wallpaperSym.groupProperties.getTranslationX();
                    var translationY = wallpaperSym.groupProperties.getTranslationY();
                    var latticeBasis = Matrix4x4.identity;
                    latticeBasis.SetColumn(0, new Vector4((float)translationX[0], (float)translationY[0], 0, 0));
                    latticeBasis.SetColumn(1, new Vector4((float)translationX[1], (float)translationY[1], 0, 0));
                    SymmetryLatticeBasis = latticeBasis;
                    SymmetryLatticeIsHexagonal = m_WallpaperSymmetryGroup == SymmetryGroup.R.p3
                        || m_WallpaperSymmetryGroup == SymmetryGroup.R.p3m1
                        || m_WallpaperSymmetryGroup == SymmetryGroup.R.p31m
                        || m_WallpaperSymmetryGroup == SymmetryGroup.R.p6
                        || m_WallpaperSymmetryGroup == SymmetryGroup.R.p6m;
                    break;
                case CustomSymmetryType.Helical:
                    m_CustomMirrorMatrices = CreateHelicalMatrices(m_HelicalCopies, m_HelicalAngle, m_HelicalAdvance);
                    break;
                case CustomSymmetryType.Point:
                case CustomSymmetryType.Polyhedra:
                default:
                    var pointSym = new PointSymmetry(m_PointSymmetryFamily, m_PointSymmetryOrder, 0f);
                    m_CustomMirrorMatrices = pointSym.matrices;
                    var pointDomain = pointSym.CreateDomainOutline(PointGroupDomainRadius);
                    PointGroupDomainPaths = CreateDomainPaths(pointDomain.vertices,
                        pointDomain.edges.Except(pointDomain.arcEdges).ToArray());
                    PointGroupArcPaths = CreateDomainPaths(pointDomain.vertices,
                        pointDomain.arcEdges, retraceEdges: false);
                    break;
            }

            for (var i = 0; i < m_CustomMirrorMatrices.Count; i++)
            {
                float amount = i / (float)m_CustomMirrorMatrices.Count;
                var transformEach = m_SymmetryTransformEach;
                transformEach.translation *= amount;
                transformEach.rotation = Quaternion.Slerp(Quaternion.identity, transformEach.rotation, amount);
                transformEach.scale = Mathf.Lerp(1, transformEach.scale, amount);

                var m = m_CustomMirrorMatrices[i];
                if (m_SymmetryTransformEachAfter)
                {
                    m = transformEach.ToMatrix4x4() * m;
                }
                else
                {
                    m *= transformEach.ToMatrix4x4();
                }
                m_CustomMirrorMatrices[i] = m;
            }
        }

        // Build line-renderer walks only when settings change. Retrace existing
        // edges rather than connecting unrelated vertices through the domain.
        // Arcs are unbranched chains/cycles: walk them once to avoid double blending.
        private static List<Vector3[]> CreateDomainPaths(Vector3[] vertices, Vector2Int[] edges, bool retraceEdges = true)
        {
            var paths = new List<Vector3[]>();
            var visited = new bool[edges.Length];
            for (var first = 0; first < edges.Length; first++)
            {
                if (visited[first]) continue;
                var path = new List<Vector3>();
                void Walk(int vertex)
                {
                    path.Add(vertices[vertex]);
                    for (var edge = 0; edge < edges.Length; edge++)
                    {
                        if (visited[edge]) continue;
                        var ends = edges[edge];
                        if (ends.x != vertex && ends.y != vertex) continue;
                        visited[edge] = true;
                        Walk(ends.x == vertex ? ends.y : ends.x);
                        if (retraceEdges) path.Add(vertices[vertex]);
                    }
                }
                Walk(edges[first].x);
                paths.Add(path.ToArray());
            }
            return paths;
        }

        public void CalculateMirrorColors()
        {
            CalculateMirrorColors(m_NumActivePointers);
        }

        public void CalculateMirrorColors(int numPointers)
        {
            m_SymmetryPointerColors = new List<Color>();
            for (float i = 0; i < numPointers; i++)
            {
                m_SymmetryPointerColors.Add(CalcColorShift(m_lastChosenColor, i / numPointers));
            }
        }

        public void CalculateMirrorPointers()
        {
            ChangeNumActivePointers(m_CustomMirrorMatrices.Count);
        }

        // Mirror rotation is measured in canvas coordinates so moving the entire
        // scene does not add drawing motion. Only free spin activates this behavior.
        private TrTransform GetStrokeSpinTransform()
        {
            if (!m_HasStrokeSpinAnchor || IsMainPointerProcessingLine()
                || m_SymmetryLockedToController
                || (m_CurrentSymmetryMode != SymmetryMode.SinglePlane
                    && m_CurrentSymmetryMode != SymmetryMode.MultiMirror))
                return TrTransform.identity;

            m_StrokeSpinActive |= m_SymmetryWidgetScript.IsSpinningFreely;
            if (!m_StrokeSpinActive) return TrTransform.identity;

            var sceneRotation = App.Scene.Pose.rotation;
            var mirror = TrTransform.FromTransform(m_SymmetryWidgetScript.GrabTransform_GS);
            var currentRotation_CS = Quaternion.Inverse(sceneRotation) * mirror.rotation;
            var delta_CS = currentRotation_CS * Quaternion.Inverse(m_StrokeMirrorRotation_CS);
            var delta_GS = sceneRotation * delta_CS * Quaternion.Inverse(sceneRotation);
            return TrTransform.T(mirror.translation) * TrTransform.R(delta_GS)
                * TrTransform.T(-mirror.translation);
        }

        private void RestoreUnspunMainPointer()
        {
            if (m_AppliedPointerSpin == TrTransform.identity) return;
            var pointer = m_MainPointerData.m_Script.transform;
            var input = m_AppliedPointerSpin.inverse * TrTransform.FromTransform(pointer);
            input.ToTransform(pointer);
            m_AppliedPointerSpin = TrTransform.identity;
        }

        void LogMultiMirrorCenterIfChanged(TrTransform xfCenter)
        {
            Vector3 pos = xfCenter.translation;
            Vector3 euler = xfCenter.rotation.eulerAngles;
            if (m_LoggedMultiMirrorCenter
                && (pos - m_LastLoggedMultiMirrorCenterPos).sqrMagnitude < 1e-4f
                && (euler - m_LastLoggedMultiMirrorCenterEuler).sqrMagnitude < 0.25f)
            {
                return;
            }

            m_LoggedMultiMirrorCenter = true;
            m_LastLoggedMultiMirrorCenterPos = pos;
            m_LastLoggedMultiMirrorCenterEuler = euler;
            string align = m_SymmetryWidgetScript != null
                ? m_SymmetryWidgetScript.DescribeMirrorAlignment(pos)
                : "noWidget";
            Debug.LogError(
                "[PointerManager.LogMultiMirrorCenterIfChanged] MULTIMIRROR_FRAME pos=" + pos +
                " euler=" + euler +
                " lockedToController=" + m_SymmetryLockedToController +
                " family=" + m_PointSymmetryFamily +
                " order=" + m_PointSymmetryOrder +
                " " + align);
        }

        void UpdateSymmetryPointerTransforms()
        {
            // Always start from hand input: this method can run repeatedly per frame.
            RestoreUnspunMainPointer();
            m_AppliedPointerSpin = GetStrokeSpinTransform();
            if (m_AppliedPointerSpin != TrTransform.identity)
            {
                var pointer = m_MainPointerData.m_Script.transform;
                var spun = m_AppliedPointerSpin * TrTransform.FromTransform(pointer);
                spun.ToTransform(pointer);
            }
            switch (m_CurrentSymmetryMode)
            {
                case SymmetryMode.SinglePlane:
                    {
                        Plane plane = m_SymmetryWidgetScript.ReflectionPlane;
                        TrTransform xf0 = TrTransform.FromTransform(m_MainPointerData.m_Script.transform);
                        TrTransform xf1 = plane.ReflectPoseKeepHandedness(xf0);
                        xf1.ToTransform(m_Pointers[1].m_Script.transform);

                        // This is a hack.
                        // In the event that the user is painting on a plane stencil and that stencil is
                        // orthogonal to the symmetry plane, the main pointer and mirrored pointer will
                        // have the same depth and their strokes will overlap, causing z-fighting.
                        if (WidgetManager.m_Instance.ActiveStencil != null)
                        {
                            m_Pointers[1].m_Script.transform.position +=
                                m_Pointers[1].m_Script.transform.forward * m_SymmetryPointerStencilBoost;
                        }
                        break;
                    }

                case SymmetryMode.MultiMirror:
                    {
                        ApplyRingTangentLock();
                        TrTransform pointer0 = TrTransform.FromTransform(m_MainPointerData.m_Script.transform);
                        TrTransform tr;

                        var xfCenter = MultiMirrorCenter();

                        LogMultiMirrorCenterIfChanged(xfCenter);
                        for (int i = 0; i < m_NumActivePointers; i++)
                        {
                            (TrTransform, TrTransform) trAndFix = TrFromMatrixWithFixedReflections(m_CustomMirrorMatrices[i]);
                            tr = xfCenter * trAndFix.Item1 * xfCenter.inverse;
                            var tmp = tr * pointer0 * trAndFix.Item2; // Work around 2018.3.x Mono parse bug
                            tmp.ToTransform(m_Pointers[i].m_Script.transform);
                            float scaledSize = m_Pointers[0].m_Script.BrushSize01 * Mathf.Abs(m_CustomMirrorMatrices[i].lossyScale.x);
                            m_Pointers[i].m_Script.BrushSize01 = scaledSize;
                        }
                        break;
                    }
                case SymmetryMode.ScriptedSymmetryMode:
                    {
                        GenerateScriptedPointerTransforms();
                        TrTransform pointer0_GS = TrTransform.FromTransform(m_MainPointerData.m_Script.transform);
                        int pointerIndex = 0;
                        for (var i = 0; i < m_ScriptedTransforms.Count; i++)
                        {
                            var tr = m_ScriptedTransforms[i];
                            // convert from canvas to world coords
                            // tr *= App.Scene.Pose.inverse;
                            // Apply the transform to the pointer
                            TrTransform fixTr = i < m_ScriptedTrFixes.Count ? m_ScriptedTrFixes[i] : TrTransform.identity;
                            var tmp = tr * pointer0_GS * fixTr; // Work around 2018.3.x Mono parse bug
                            if (tmp.IsFinite())
                            {
                                tmp.ToTransform(m_Pointers[pointerIndex].m_Script.transform);
                            }
                            pointerIndex++;
                        }
                        break;
                    }

                case SymmetryMode.DebugMultiple:
                    {
                        var xf0 = m_Pointers[0].m_Script.transform;
                        for (int i = 1; i < m_NumActivePointers; ++i)
                        {
                            var xf = m_Pointers[i].m_Script.transform;
                            xf.position = xf0.position + m_SymmetryDebugMultipleOffset * i;
                            xf.rotation = xf0.rotation;
                        }
                        break;
                    }
                case SymmetryMode.TwoHanded:
                    {
                        var xf = m_Pointers[1].m_Script.transform;
                        xf.position = InputManager.m_Instance.GetWandControllerAttachPoint().position;
                        xf.rotation = InputManager.m_Instance.GetWandControllerAttachPoint().rotation;
                    }
                    break;
            }
        }


        public void ToggleRingTangentLock()
        {
            m_RingTangentLock = !m_RingTangentLock;
            m_HasPerpAnchor = false;
            Debug.LogError(
                "[PointerManager.ToggleRingTangentLock] on=" + m_RingTangentLock +
                " mode=" + m_CurrentSymmetryMode);
        }

        public void ToggleRingPlaneLock()
        {
            m_RingPlaneLock = !m_RingPlaneLock;
            Debug.LogError(
                "[PointerManager.ToggleRingPlaneLock] on=" + m_RingPlaneLock +
                " mode=" + m_CurrentSymmetryMode);
        }

        void ApplyRingTangentLock()
        {
            if (m_MainPointerData == null || m_SymmetryWidget == null)
            {
                m_HasPerpAnchor = false;
                return;
            }

            if (!m_RingTangentLock && !m_RingPlaneLock)
            {
                m_HasPerpAnchor = false;
                return;
            }

            if (m_CustomSymmetryType == CustomSymmetryType.Wallpaper)
            {
                return;
            }

            Transform centerXf = m_SymmetryLockedToController ? MainPointer.transform : m_SymmetryWidget;
            // Plane lock uses the copy spin axis. Tangent lock keeps the old forward axis.
            Vector3 axis = m_RingTangentLock ? centerXf.forward : centerXf.up;
            if (axis.sqrMagnitude < 1e-8f)
            {
                return;
            }

            axis.Normalize();
            Vector3 center = centerXf.position;
            Transform pointer = m_MainPointerData.m_Script.transform;
            Vector3 onPlane = pointer.position - axis * Vector3.Dot(pointer.position - center, axis);
            if (!m_RingTangentLock || !m_LineEnabled)
            {
                pointer.position = onPlane;
                m_HasPerpAnchor = false;
                return;
            }

            if (!m_HasPerpAnchor)
            {
                Vector3 radial = onPlane - center;
                if (radial.sqrMagnitude < 1e-6f)
                {
                    pointer.position = center;
                    return;
                }

                radial.Normalize();
                m_PerpTangent = Vector3.Cross(axis, radial).normalized;
                m_PerpAnchor = onPlane;
                m_HasPerpAnchor = true;
                Debug.LogError(
                    "[PointerManager.ApplyRingTangentLock] anchor=" + m_PerpAnchor +
                    " tangent=" + m_PerpTangent);
            }

            Vector3 delta = onPlane - m_PerpAnchor;
            pointer.position = m_PerpAnchor + m_PerpTangent * Vector3.Dot(delta, m_PerpTangent);
        }

        public bool DrawSingleSpan(Vector3 fromRoom, Vector3 toRoom)
        {
            if (m_MainPointerData == null || (toRoom - fromRoom).sqrMagnitude < 1e-6f)
            {
                Debug.LogError("[PointerManager.DrawSingleSpan] skip empty");
                return false;
            }

            BrushDescriptor brush = MainPointer.CurrentBrush;
            CanvasScript canvas = App.Scene.ActiveCanvas;
            if (brush == null || canvas == null)
            {
                Debug.LogError("[PointerManager.DrawSingleSpan] skip no brush");
                return false;
            }

            Vector3 fromCs = canvas.transform.InverseTransformPoint(fromRoom);
            Vector3 toCs = canvas.transform.InverseTransformPoint(toRoom);
            Vector3 dir = toCs - fromCs;
            Quaternion orient = dir.sqrMagnitude > 1e-8f
                ? Quaternion.LookRotation(dir.normalized, Vector3.up)
                : Quaternion.identity;
            TrTransform start = TrTransform.TRS(fromCs, orient, 1f);
            BaseBrushScript line = BaseBrushScript.Create(
                canvas.transform, start, brush, MainPointer.GetCurrentColor(), MainPointer.BrushSizeAbsolute);
            float step = Mathf.Max(line.GetSpawnInterval(1f), 0.01f);
            int steps = Mathf.Clamp(Mathf.CeilToInt(dir.magnitude / step), 8, 64);
            var points = new List<ControlPoint>(steps + 1);
            int solids = 0;
            for (int i = 0; i <= steps; ++i)
            {
                float t = i / (float)steps;
                Vector3 pos = Vector3.Lerp(fromCs, toCs, t);
                if (line.UpdatePosition_LS(TrTransform.TRS(pos, orient, 1f), 1f))
                {
                    solids++;
                }
                points.Add(new ControlPoint
                {
                    m_Pos = pos,
                    m_Orient = orient,
                    m_Pressure = 1f,
                    m_TimestampMs = (uint)i
                });
            }
            Debug.LogError("[PointerManager.DrawSingleSpan] samples=" + points.Count + " solids=" + solids + " size=" + MainPointer.BrushSizeAbsolute + " canvasScale=" + canvas.Pose.scale);
            line.ApplyChangesToVisuals();

            if (App.Config.m_UseBatchedBrushes && line.m_bCanBatch)
            {
                BatchSubset subset = line.FinalizeBatchedBrush();
                SketchMemoryScript.m_Instance.MemorizeBatchedBrushStroke(
                    subset, MainPointer.GetCurrentColor(), brush.m_Guid,
                    MainPointer.BrushSizeAbsolute, line.StrokeScale, points,
                    SketchMemoryScript.StrokeFlags.None, null,
                    dir.magnitude, line.RandomSeed, true);
            }
            else
            {
                SketchMemoryScript.m_Instance.MemorizeBrushStroke(
                    line, MainPointer.GetCurrentColor(), brush.m_Guid,
                    MainPointer.BrushSizeAbsolute, line.StrokeScale, points,
                    SketchMemoryScript.StrokeFlags.None, null, dir.magnitude);
                line.FinalizeSolitaryBrush();
                line = null;
            }

            if (line != null)
            {
                line.DestroyMesh();
                Destroy(line.gameObject);
            }

            Debug.LogError(
                "[PointerManager.DrawSingleSpan] room=" + Vector3.Distance(fromRoom, toRoom) +
                " canvas=" + dir.magnitude);
            if (m_SymmetryWidgetScript != null)
            {
                m_SymmetryWidgetScript.NoteArchitecturalStroke(SketchMemoryScript.m_Instance.MostRecentStroke);
            }
            return true;
        }
        public bool UsesPenroseTile(PenroseTiling.Kind kind)
            => m_PenroseTiles == PenroseTiling.TileSelection.Both ||
               m_PenroseTiles == PenroseTiling.TileSelection.Thin && kind == PenroseTiling.Kind.Thin ||
               m_PenroseTiles == PenroseTiling.TileSelection.Thick && kind == PenroseTiling.Kind.Thick;

        public float GetCustomMirrorScale()
        {
            float canvasScale = App.ActiveCanvas.Pose.scale;
            return canvasScale * (m_CustomSymmetryType == CustomSymmetryType.Helical ||
                m_CustomSymmetryType == CustomSymmetryType.SpaceGroup ||
                m_CustomSymmetryType == CustomSymmetryType.LineGroup ||
                m_CustomSymmetryType == CustomSymmetryType.Penrose ? 1f : m_WallpaperSymmetryScale);
        }

        // Volumetric tools need the actual reflection, before the extra handedness
        // fix used to orient stroke brushes. Preserve the same mirror frame/scale.
        internal void GetVoxelSymmetryMatrices(TrTransform primaryPose_GS, List<Matrix4x4> matrices)
        {
            matrices.Clear();
            if (m_CurrentSymmetryMode == SymmetryMode.MultiMirror && m_CustomMirrorMatrices.Count > 0)
            {
                var center = m_SymmetryLockedToController ? primaryPose_GS : TrTransform.FromTransform(m_SymmetryWidget);
                var toWorld = center.ToMatrix4x4();
                var fromWorld = center.inverse.ToMatrix4x4();
                foreach (var matrix in m_CustomMirrorMatrices)
                    matrices.Add(toWorld * TrFromMatrix(matrix).ToMatrix4x4() * fromWorld);
            }
            else
            {
                matrices.Add(Matrix4x4.identity);
                if (m_CurrentSymmetryMode == SymmetryMode.SinglePlane)
                    matrices.Add(m_SymmetryWidgetScript.ReflectionPlane.ToTrTransform().ToMatrix4x4());
            }
        }

        public TrTransform TrFromMatrix(Matrix4x4 m)
        {
            var tr = TrTransform.FromMatrix4x4(m);
            tr.translation *= GetCustomMirrorScale();
            return tr;
        }

        public (TrTransform, TrTransform) TrFromMatrixWithFixedReflections(Matrix4x4 m)
        {
            // See ReflectPoseKeepHandedness

            var tr = TrFromMatrix(m);
            var fixTr = TrTransform.identity;
            if (m.lossyScale.x < 0 || m.lossyScale.y < 0 || m.lossyScale.z < 0)
            {
                fixTr = new Plane(new Vector3(1, 0, 0), 0).ToTrTransform();
            }
            return (tr, fixTr);
        }

        /// Called every frame while Activate is disallowed
        void OnDrawDisallowed()
        {
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.1f);
        }

        int NumFreePlaybackPointers()
        {
            // TODO: Plumb this info from ScenePlayback so it can emulate pointer usage e.g. while
            // keeping all strokes visible.
            int count = 0;
            for (int i = NumUserPointers; i < m_Pointers.Length; ++i)
            {
                if (!m_Pointers[i].m_Script.IsCreatingStroke())
                {
                    ++count;
                }
            }
            return count;
        }

        /// State-machine update function; always called once per frame.
        public void UpdateLine()
        {
            bool playbackPointersAvailable = m_NumActivePointers <= NumFreePlaybackPointers();
            bool lineRequested = IsLineRequested();

            switch (m_CurrentLineCreationState)
            {
                case LineCreationState.WaitingForInput:
                    if (lineRequested)
                    {
                        if (playbackPointersAvailable)
                        {
                            Transition_WaitingForInput_RecordingInput();
                        }
                        else
                        {
                            OnDrawDisallowed();
                        }
                    }
                    break;

                // TODO: unique state for capturing straightedge 2nd point rather than overload RecordingInput
                case LineCreationState.RecordingInput:
                    if (lineRequested)
                    {
                        if (playbackPointersAvailable)
                        {
                            // Check straightedge gestures.
                            if (m_StraightEdgeEnabled)
                            {
                                CheckGestures();
                            }

                            // check to see if any pointer's line needs to end
                            // TODO: equivalent check during ProcessingStraightEdge
                            bool bStartNewLine = false;
                            for (int i = 0; i < m_NumActivePointers; ++i)
                            {
                                bStartNewLine = bStartNewLine || m_Pointers[i].m_Script.ShouldCurrentLineEnd();
                            }
                            if (bStartNewLine && !m_StraightEdgeEnabled)
                            {
                                //if it has, stop this line and start anew
                                FinalizeLine(isContinue: true);
                                InitiateLine(isContinue: true);
                            }
                        }
                        else if (!m_StraightEdgeEnabled)
                        {
                            OnDrawDisallowed();
                            Transition_RecordingInput_WaitingForInput();
                        }

                        if (m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode &&
                            m_CurrentLineCreationState == LineCreationState.RecordingInput)
                        {
                            UpdateScriptedPointerPaintingDuringRecording();
                        }
                    }
                    else
                    {
                        // Transition to either ProcessingStraightEdge or WaitingForInput
                        if (m_StraightEdgeProxyActive)
                        {
                            if (playbackPointersAvailable)
                            {
                                List<ControlPoint> cps = MainPointer.GetControlPoints();
                                FinalizeLine(discard: true);
                                Transition_RecordingInput_ProcessingStraightEdge(cps);
                            }
                            else
                            {
                                OnDrawDisallowed();
                                // cancel the straight edge
                                m_StraightEdgeProxyActive = false;
                                m_StraightEdgeGuide.HideGuide();
                                m_CurrentLineCreationState = LineCreationState.WaitingForInput;
                            }
                        }
                        else
                        {
                            m_StraightEdgeGuide.HideGuide();
                            var stencil = WidgetManager.m_Instance.ActiveStencil;
                            if (stencil != null)
                            {
                                stencil.AdjustLift(1);
                            }
                            Transition_RecordingInput_WaitingForInput();
                        }

                        // Eat up tool scale input for heavy grippers.
                        SketchControlsScript.m_Instance.EatToolScaleInput();
                    }
                    break;

                case LineCreationState.ProcessingStraightEdge:
                    State_ProcessingStraightEdge(terminate: !playbackPointersAvailable);
                    break;
            }
        }

        void CheckGestures()
        {
            m_StraightEdgeGesture.UpdateGesture(MainPointer.transform.position);
            if (m_StraightEdgeGesture.IsGestureComplete())
            {
                // If gesture succeeded, change the line creator.
                if (m_StraightEdgeGesture.DidGestureSucceed())
                {
                    FinalizeLine(discard: true);
                    StraightEdgeGuideScript.Shape nextShape = StraightEdgeGuide.CurrentShape;
                    switch (nextShape)
                    {
                        case StraightEdgeGuideScript.Shape.Line:
                            nextShape = StraightEdgeGuideScript.Shape.Circle;
                            break;
                        case StraightEdgeGuideScript.Shape.Circle:
                            nextShape = StraightEdgeGuideScript.Shape.Sphere;
                            break;
                        case StraightEdgeGuideScript.Shape.Sphere:
                            nextShape = StraightEdgeGuideScript.Shape.Line;
                            break;
                    }

                    StraightEdgeGuide.SetTempShape(nextShape);
                    StraightEdgeGuide.ResolveTempShape();
                    InitiateLineAt(m_MainPointerData.m_StraightEdgeXf_CS);
                }

                m_StraightEdgeGesture.ResetGesture();
            }
        }

        private void Transition_WaitingForInput_RecordingInput()
        {
            // Can't check for null as Color is a struct
            // But it's harmless to call this if the color really has been set to black
            if (m_lastChosenColor == Color.black)
            {
                m_lastChosenColor = PointerColor;
            }

            HandleColorJitter();

            if (m_StraightEdgeEnabled)
            {
                StraightEdgeGuide.SetTempShape(StraightEdgeGuideScript.Shape.Line);
                StraightEdgeGuide.ResolveTempShape();
                m_StraightEdgeGesture.InitGesture(MainPointer.transform.position,
                    m_GestureMinCircleSize, m_GestureBeginDist, m_GestureCloseLoopDist,
                    m_GestureStepDist, m_GestureMaxAngle);
            }

            InitiateLine();
            m_CurrentLineCreationState = LineCreationState.RecordingInput;
            WidgetManager.m_Instance.WidgetsDormant = true;
        }

        public Color GenerateJitteredColor(float colorLuminanceMin)
        {
            return GenerateJitteredColor(m_lastChosenColor, colorLuminanceMin);
        }

        public Color GenerateJitteredColor(Color currentColor, float colorLuminanceMin)
        {
            return ColorPickerUtils.ClampLuminance(CalculateJitteredColor(currentColor), colorLuminanceMin);
        }

        public Color CalculateJitteredColor(Color currentColor)
        {
            Color.RGBToHSV(currentColor, out var h, out var s, out var v);
            return Random.ColorHSV(
                h - colorJitter.x, h + colorJitter.x,
                s - colorJitter.y, s + colorJitter.y,
                v - colorJitter.z, v + colorJitter.z
            );
        }

        private float ActualMod(float x, float m) => (x % m + m) % m;

        public Color CalcColorShift(Color color, float mod)
        {
            Color.RGBToHSV(color, out float h, out float s, out float v);
            h = _CalcColorShiftH(h, mod, m_SymmetryColorShiftSettingHue);
            s = _CalcColorShiftSV(s, mod, m_SymmetryColorShiftSettingSaturation);
            v = _CalcColorShiftSV(v, mod, m_SymmetryColorShiftSettingBrightness);
            return Color.HSVToRGB(ActualMod(h, 1), s, v);
        }

        public static float _CalcColorShiftH(float x, float mod, ColorShiftComponentSetting settings)
        {
            // Expects x to vary from -1 to +1
            return Mathf.LerpUnclamped(
                x,
                x + settings.amp / 2,
                WaveGenerator.Sample(settings.mode, mod, settings.freq));
        }

        public static float _CalcColorShiftSV(float x, float mod, ColorShiftComponentSetting settings)
        {
            // Expects x to vary from -1 to +1
            return Mathf.LerpUnclamped(
                x,
                x + settings.amp / 2,
                WaveGenerator.Sample(settings.mode, mod, settings.freq)
            );
        }

        public float GenerateJitteredSize(BrushDescriptor desc, float currentSize)
        {
            float range = desc.m_BrushSizeRange.y - desc.m_BrushSizeRange.x;
            float jitterValue = Random.Range(-sizeJitter * range, sizeJitter * range) * 0.5f;
            float jitteredBrushSize = currentSize + jitterValue;
            jitteredBrushSize = Mathf.Clamp(jitteredBrushSize, desc.m_BrushSizeRange.x, desc.m_BrushSizeRange.y);
            return jitteredBrushSize;
        }

        public Vector3 GenerateJitteredPosition(Vector3 currentPos, float jitterAmount)
        {
            return currentPos + (Random.insideUnitSphere * jitterAmount);
        }

        private void Transition_RecordingInput_ProcessingStraightEdge(List<ControlPoint> cps)
        {
            Debug.Assert(m_StraightEdgeProxyActive);

            //create straight line
            m_StraightEdgeProxyActive = false;
            m_StraightEdgeGuide.HideGuide();

            m_StraightEdgeControlPoints_CS = cps;
            m_StraightEdgeControlPointIndex = 0;

            // Discarding the proxy ended its group; the real replacement strokes need a new one.
            BeginSymmetryStrokeGroup();

            // Reset pointer to first control point and init all active pointers.
            SetMainPointerPosition(Coords.CanvasPose * m_StraightEdgeControlPoints_CS[0].m_Pos);

            var canvas = App.Scene.ActiveCanvas;
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                var p = m_Pointers[i];
                TrTransform xf_CS = canvas.AsCanvas[p.m_Script.transform];

                p.m_Script.CreateNewLine(canvas, xf_CS, null);
                p.m_Script.SetPressure(STRAIGHTEDGE_PRESSURE);
                p.m_Script.SetControlPoint(xf_CS, isKeeper: true);
            }

            // Ensure that snap is disabled when we start the stroke.
            m_StraightEdgeGuide.ForceSnapDisabled();

            //do this operation over a series of frames
            m_CurrentLineCreationState = LineCreationState.ProcessingStraightEdge;
        }

        private void Transition_RecordingInput_WaitingForInput()
        {
            // standard mode, just finalize our line and get ready for the next one
            FinalizeLine();

            m_CurrentLineCreationState = LineCreationState.WaitingForInput;
        }

        private void State_ProcessingStraightEdge(bool terminate)
        {
            int cpPerFrame = Mathf.Max(
                m_StraightEdgeControlPoints_CS.Count / STRAIGHTEDGE_DRAWIN_FRAMES, 2);

            TrTransform xfCanvas = Coords.CanvasPose;
            for (int p = 0; p < cpPerFrame &&
                 m_StraightEdgeControlPointIndex < m_StraightEdgeControlPoints_CS.Count;
                 p++, m_StraightEdgeControlPointIndex++)
            {
                ControlPoint cp = m_StraightEdgeControlPoints_CS[m_StraightEdgeControlPointIndex];
                TrTransform xfPointer = xfCanvas * TrTransform.TR(cp.m_Pos, cp.m_Orient);
                SetMainPointerPosition(xfPointer.translation);
                SetMainPointerRotation(xfPointer.rotation);
                for (int i = 0; i < m_NumActivePointers; ++i)
                {
                    m_Pointers[i].m_Script.UpdateLineFromObject();
                }

                var stencil = WidgetManager.m_Instance.ActiveStencil;
                if (stencil != null)
                {
                    stencil.AdjustLift(1);
                }
            }

            // we reached the end!
            if (terminate || m_StraightEdgeControlPointIndex >= m_StraightEdgeControlPoints_CS.Count)
            {
                FinalizeLine();
                m_CurrentLineCreationState = LineCreationState.WaitingForInput;
            }
        }

        // Only called during interactive creation.
        // isContinue is true if the line is the logical (if not physical) continuation
        // of a previous line -- ie, previous line ran out of verts and we transparently
        // stopped and started a new one.
        void InitiateLine(bool isContinue = false)
        {
            if (!isContinue)
            {
                m_HasStrokeSpinAnchor = m_CurrentSymmetryMode == SymmetryMode.SinglePlane
                    || m_CurrentSymmetryMode == SymmetryMode.MultiMirror;
                m_StrokeSpinActive = false;
                if (m_HasStrokeSpinAnchor)
                {
                    m_StrokeMirrorRotation_CS = Quaternion.Inverse(App.Scene.Pose.rotation)
                        * m_SymmetryWidgetScript.GrabTransform_GS.rotation;
                }
            }
            BeginSymmetryStrokeGroup();

            if (!isContinue && m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode)
            {
                ResetScriptedPointerStrokeContinuationState();
            }

            // Turn off the preview when we start drawing
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.DisablePreviewLine();
                m_Pointers[i].m_Script.AllowPreviewLine(false);
            }

            if (m_StraightEdgeEnabled)
            {
                // This causes the line to be drawn with a proxy brush; and also to be
                // discarded and redrawn upon completion.
                m_StraightEdgeProxyActive = MainPointer.CurrentBrush.NeedsStraightEdgeProxy;
                // Turn on the straight edge and hold on to our start position
                Vector3 pointerPosition = m_MainPointerData.m_Script.transform.position;
                if (StraightEdgeGuide.CurrentShape == StraightEdgeGuideScript.Shape.Line &&
                    m_StraightEdgeGuide.TryGetEndpointSnap(pointerPosition, out Vector3 snappedOrigin))
                {
                    SetMainPointerPosition(snappedOrigin);
                    pointerPosition = m_MainPointerData.m_Script.transform.position;
                }

                m_StraightEdgeGuide.ShowGuide(pointerPosition);
                for (int i = 0; i < m_NumActivePointers; ++i)
                {
                    m_Pointers[i].m_StraightEdgeXf_CS = Coords.AsCanvas[m_Pointers[i].m_Script.transform];
                }
            }

            CanvasScript canvas = App.Scene.ActiveCanvas;
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                if (ShouldPointerPaint(i))
                {
                    StartPointerStroke(i, canvas);
                }
            }
        }

        void InitiateLineAt(TrTransform mainPointerXf_CS)
        {
            // Set Main Pointer to transform.
            CanvasScript canvas = App.Scene.ActiveCanvas;
            RestoreUnspunMainPointer();
            canvas.AsCanvas[m_MainPointerData.m_Script.transform] = mainPointerXf_CS;

            // Update other pointers.
            UpdateSymmetryPointerTransforms();
            InitiateLine(false);
        }

        // Detach and record lines for all active pointers.
        public void FinalizeLine(bool isContinue = false, bool discard = false)
        {
            PointerScript groupStart = null;
            uint groupStartTime = 0;
            int finalStrokeIndex = -1;
            if (!discard)
            {
                for (int i = 0; i < m_NumActivePointers; ++i)
                {
                    var pointer = m_Pointers[i].m_Script;
                    if (pointer.IsCreatingStroke() && !pointer.ShouldDiscardCurrentLine())
                    {
                        finalStrokeIndex = i;
                    }
                }
            }
            //discard or solidify every pointer's active line
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                bool isFinalStroke = (i == finalStrokeIndex);
                bool forceGroupContinue =
                    !discard &&
                    m_CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode &&
                    m_ScriptedPointersNeedMainStrokeMerge &&
                    i == 0;
                DetachPointerStroke(i, discard, ref groupStart, ref groupStartTime, isFinalStroke,
                    forceGroupContinue: forceGroupContinue);
            }

            EndSymmetryStrokeGroup();
            if (!isContinue)
            {
                m_HasStrokeSpinAnchor = false;
                m_StrokeSpinActive = false;
                if (m_AppliedPointerSpin != TrTransform.identity)
                    UpdateSymmetryPointerTransforms();
            }
        }

        /// When peer editing is enabled, finds the mirror shared by the line's strokes.
        private void BeginSymmetryStrokeGroup()
        {
            m_ActiveSymmetryStrokeGroup = null;
            m_ActiveStrokeMirror = SymmetryModeEnabled ? SymmetryMirrors.LinkingMirror : null;
        }

        /// Links a freshly-recorded stroke to the other strokes of the line it belongs to.
        private void AddStrokeToActiveSymmetryGroup(Stroke stroke, int pointerIndex)
        {
            if (stroke == null || m_ActiveStrokeMirror == null) { return; }
            m_ActiveSymmetryStrokeGroup ??=
                new SymmetryStrokeGroup(m_ActiveStrokeMirror);
            stroke.JoinSymmetryGroup(m_ActiveSymmetryStrokeGroup, pointerIndex);
        }

        /// Closes off the current line's symmetry group.
        private void EndSymmetryStrokeGroup()
        {
            // Each copy's colour and size relationship to the group, as drawn.
            m_ActiveSymmetryStrokeGroup?.CaptureInstances();
            m_ActiveSymmetryStrokeGroup = null;
            m_ActiveStrokeMirror = null;
        }

        public void HandleColorJitter()
        {
            if (JitterEnabled)
            {
                // Bypass the code in the PointerColor setter
                // Size is jittered in PointerScript. Should we also do color there?
                ChangeAllPointerColorsDirectly(GenerateJitteredColor(MainPointer.CurrentBrush.m_ColorLuminanceMin));
            }
        }

        /// The transforms that map the stroke drawn by the main pointer onto the stroke drawn by
        /// each symmetry pointer, indexed by pointer index, in the canvas space of the canvas
        /// being drawn into - the space a stroke's control points live in, and the space edits to
        /// them are expressed in. Empty for modes whose pointers have no fixed relationship to
        /// the main one, such as TwoHanded.
        ///
        /// This is what lets an edit to one stroke be mirrored onto its symmetry peers: peer j's
        /// version of a transform T applied to peer i is C * T * C.inverse, where C is
        /// Mj * Mi.inverse.
        public List<TrTransform> GetSymmetryTransforms_CS(CanvasScript canvas = null)
        {
            if (CurrentSymmetryMode == SymmetryMode.ScriptedSymmetryMode)
            {
                // Already canvas space. Re-running the script here would advance any state it
                // keeps, so take the transforms the current line is using.
                return GetScriptedTransforms(update: false);
            }

            // Unity's destroyed objects compare equal to null but are not CLR null, so ??
            // would retain a destroyed canvas and throw when accessing its transform.
            if (canvas == null) { canvas = App.Scene.ActiveCanvas; }
            var xfCanvas = canvas.Pose; // canvas -> global
            var xfCanvasInverse = xfCanvas.inverse;
            return GetSymmetriesForCurrentMode()
                .Select(xf_GS => xfCanvasInverse * xf_GS * xfCanvas)
                .ToList();
        }

        public List<TrTransform> GetSymmetriesForCurrentMode()
        {
            List<TrTransform> xfSymmetriesGS;

            switch (CurrentSymmetryMode)
            {
                case SymmetryMode.SinglePlane:
                    xfSymmetriesGS = new List<TrTransform>
                    {
                        TrTransform.identity,
                        SymmetryWidget.ReflectionPlane.ToTrTransform()
                    };
                    break;
                case SymmetryMode.MultiMirror:
                    xfSymmetriesGS = new List<TrTransform>();

                    var xfCenter = MultiMirrorCenter();

                    if (m_CustomSymmetryType == CustomSymmetryType.SpaceGroup ||
                        m_CustomSymmetryType == CustomSymmetryType.LineGroup ||
                        m_CustomSymmetryType == CustomSymmetryType.Penrose)
                    {
                        // Use the same translation scale as live pointers. Widget scale changes
                        // the lattice spacing; it does not resize each copy's content.
                        foreach (var m in CustomMirrorMatrices)
                        {
                            xfSymmetriesGS.Add(xfCenter * TrFromMatrix(m) * xfCenter.inverse);
                        }
                        break;
                    }
                    var appScale = TrTransform.S(m_CustomSymmetryType == CustomSymmetryType.Helical
                        ? App.ActiveCanvas.Pose.scale : App.Scene.Pose.scale);
                    var pre = xfCenter * appScale;
                    foreach (var m in CustomMirrorMatrices)
                    {
                        var tr = TrTransform.FromMatrix4x4(m);
                        xfSymmetriesGS.Add(pre * tr * pre.inverse);
                    }
                    break;
                case SymmetryMode.ScriptedSymmetryMode:
                    xfSymmetriesGS = GetScriptedTransforms(update: true);
                    break;
                // case PointerManager.SymmetryMode.CustomSymmetryMode:
                //     break;
                default:
                    xfSymmetriesGS = new List<TrTransform>();
                    break;
            }
            return xfSymmetriesGS;
        }

        public void SetAllPointerColorOverrides(Color color)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.CurrentColorOverride = color;
            }
        }

        public void SetAllPointerColorOverrideModes(ColorOverrideMode mode)
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.CurrentColorOverrideMode = mode;
            }
        }

        public void ClearSymmetryPointerColorOverrides()
        {
            for (int i = 0; i < m_NumActivePointers; ++i)
            {
                m_Pointers[i].m_Script.CurrentColorOverrideMode = ColorOverrideMode.None;
            }
        }
    }
} // namespace TiltBrush
