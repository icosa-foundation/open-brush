//// Copyright 2020 The Tilt Brush Authors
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
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace TiltBrush
{

    // These names are used in our save format, so they must be protected from obfuscation
    // Do not change the names of any of them, unless they've never been released.
    [Serializable]
    public enum StencilType
    {
        Plane = 0,
        Cube = 1,
        Sphere = 2,
        Capsule = 3,
        Cone = 4,
        Cylinder = 5,
        InteriorDome = 6,
        Pyramid = 7,
        Ellipsoid = 8,
        Custom = 9,
    }

    [Serializable]
    public struct StencilMapKey
    {
        public StencilType m_Type;
        public StencilWidget m_StencilPrefab;
    }

    public struct StencilContactInfo
    {
        public StencilWidget widget;
        public Vector3 pos;
        public Vector3 normal;
    }

    public class GrabWidgetData
    {
        public readonly GameObject m_WidgetObject;
        public readonly GrabWidget m_WidgetScript;

        // These fields are only valid during a call to GetNearestGrabWidget,
        // and are undefined afterwards. Do not use them.

        public bool m_NearController;
        // only valid if m_NearController == true
        public float m_ControllerScore;

        public GrabWidgetData(GrabWidget widget)
        {
            m_WidgetScript = widget;
            m_WidgetObject = widget.gameObject;
        }
        // Could maybe get by without this since all users of Clone() don't care if they
        // receive a plain old GrabWidgetData or not.
        public virtual GrabWidgetData Clone()
        {
            return new GrabWidgetData(m_WidgetScript)
            {
                m_NearController = m_NearController,
                m_ControllerScore = m_ControllerScore
            };
        }
    }

    public class TypedWidgetData<T> : GrabWidgetData where T : GrabWidget
    {
        private readonly T m_typedWidget;
        public T WidgetScript => m_typedWidget;
        public TypedWidgetData(T widget) : base(widget)
        {
            m_typedWidget = widget;
        }
        public override GrabWidgetData Clone()
        {
            return new TypedWidgetData<T>(m_typedWidget)
            {
                m_NearController = m_NearController,
                m_ControllerScore = m_ControllerScore
            };
        }
    }

    public class WidgetManager : MonoBehaviour
    {
        static public WidgetManager m_Instance;

        [SerializeField] ModelWidget m_ModelWidgetPrefab;
        [SerializeField] EditableModelWidget m_EditableModelWidgetPrefab;
        [SerializeField] GameObject m_WidgetPinPrefab;
        [SerializeField] ImageWidget m_ImageWidgetPrefab;
        [SerializeField] VideoWidget m_VideoWidgetPrefab;
        [SerializeField] TextWidget m_TextWidgetPrefab;
        [SerializeField] SoundClipWidget m_SoundClipWidgetPrefab;
        [SerializeField] LightWidget m_LightWidgetPrefab;
        [SerializeField] TriggerSphereWidget m_PortalWidgetPrefab;
        [SerializeField] TriggerBoxWidget m_PortalBoxWidgetPrefab;
        [SerializeField] GaussianCaptureSphereWidget m_GaussianCaptureSphereWidgetPrefab;
        [SerializeField] GaussianCaptureEllipsoidWidget m_GaussianCaptureEllipsoidWidgetPrefab;
        [SerializeField] GaussianCaptureHemisphereWidget m_GaussianCaptureHemisphereWidgetPrefab;
        [SerializeField] GaussianCaptureBoxWidget m_GaussianCaptureBoxWidgetPrefab;
        [SerializeField] SceneLightGizmo m_SceneLightGizmoPrefab;
        [SerializeField] CameraPathWidget m_CameraPathWidgetPrefab;
        [SerializeField] private GameObject m_CameraPathPositionKnotPrefab;
        [SerializeField] private GameObject m_CameraPathRotationKnotPrefab;
        [SerializeField] private GameObject m_CameraPathSpeedKnotPrefab;
        [SerializeField] private GameObject m_CameraPathFovKnotPrefab;
        [SerializeField] private GameObject m_CameraPathKnotSegmentPrefab;
        [SerializeField] private GrabWidgetHome m_Home;
        [SerializeField] private GameObject m_HomeHintLinePrefab;
        [SerializeField] float m_WidgetSnapAngle = 15.0f;
        [SerializeField] float m_GazeMaxAngleFromFacing = 70.0f;
        [SerializeField] private float m_PanelFocusActivationScore;
        [SerializeField] private float m_ModelVertCountScalar = 1.0f;

        [Header("Stencils")]
        [SerializeField] StencilMapKey[] m_StencilMap;
        [SerializeField] private float m_StencilAttractDist = 0.5f;
        [SerializeField] private float m_StencilAttachHysteresis = 0.1f;
        [SerializeField] private string m_StencilLayerName;
        [SerializeField] private string m_PinnedStencilLayerName;

        private bool m_WidgetsDormant;
        private bool m_InhibitGrabWhileLoading;

        private GameObject m_HomeHintLine;
        private MeshFilter m_HomeHintLineMeshFilter;
        private Vector3 m_HomeHintLineBaseScale;

        private StencilContactInfo[] m_StencilContactInfos;
        private const int m_StencilBucketSize = 16;
        private StencilWidget m_ActiveStencil;
        private bool m_StencilsDisabled;

        // All grabbable widgets should be in exactly one of these lists.
        // Widgets will be in the most specific list.
        private List<GrabWidgetData> m_GrabWidgets;
        private List<TypedWidgetData<ModelWidget>> m_ModelWidgets;
        private List<TypedWidgetData<EditableModelWidget>> m_EditableModelWidgets;
        private List<TypedWidgetData<LightWidget>> m_LightWidgets;
        private List<TypedWidgetData<TriggerWidgetBase>> m_PortalWidgets;
        private List<TypedWidgetData<GaussianCaptureWidgetBase>> m_GaussianCaptureWidgets;
        private List<TypedWidgetData<StencilWidget>> m_StencilWidgets;
        private List<TypedWidgetData<ImageWidget>> m_ImageWidgets;
        private List<TypedWidgetData<TextWidget>> m_TextWidgets;
        private List<TypedWidgetData<VideoWidget>> m_VideoWidgets;
        private List<TypedWidgetData<SoundClipWidget>> m_SoundClipWidgets;
        private List<TypedWidgetData<CameraPathWidget>> m_CameraPathWidgets;

        // These lists are used by the PinTool.  They're kept in sync by the
        // widget manager, but the PinTool is responsible for their coherency.
        private List<GrabWidget> m_CanBePinnedWidgets;
        private List<GrabWidget> m_CanBeUnpinnedWidgets;
        public event Action RefreshPinAndUnpinAction;

        private readonly Queue<(TiltModels75[] models, SceneFileInfo source)> m_LoadingModelBatches = new();
        private TiltLights[] m_loadingTiltLights;
        private TiltImages75[] m_loadingTiltImages75;
        private TiltVideo[] m_loadingTiltVideos;
        private TiltSoundClip[] m_loadingTiltSoundClips;

        private List<GrabWidgetData> m_WidgetsNearBrush;
        private List<GrabWidgetData> m_WidgetsNearWand;

        // This value is used by SketchMemoryScript to check the sketch against memory limits.
        // It's incremented when a model is registered, and decremented when a model is
        // unregistered.
        private int m_ModelVertCount;
        // Similar to above, this value is used to check against memory limits.  Images are always
        // the same number of verts, however, so this number is scaled by texture size.  It's a
        // hand-wavey calculation.
        private int m_ImageVertCount;

        // Camera path.
        [NonSerialized] public bool FollowingPath;
        private TypedWidgetData<CameraPathWidget> m_CurrentCameraPath;
        private bool m_CreatingCameraPath;
        private bool m_CameraPathsVisible;
        private CameraPathTinter m_CameraPathTinter;

        static private Dictionary<ushort, GrabWidget> sm_BatchMap = new Dictionary<ushort, GrabWidget>();
        public bool m_EnableSnapToGuides;

        public StencilWidget ActiveStencil
        {
            get { return m_ActiveStencil; }
        }

        public void ResetActiveStencil()
        {
            m_ActiveStencil = null;
        }

        public int StencilLayerIndex
        {
            get { return LayerMask.NameToLayer(m_StencilLayerName); }
        }

        public int PinnedStencilLayerIndex
        {
            get { return LayerMask.NameToLayer(m_PinnedStencilLayerName); }
        }

        public LayerMask PinnedStencilLayerMask
        {
            get { return LayerMask.GetMask(m_PinnedStencilLayerName); }
        }

        public LayerMask StencilLayerMask
        {
            get { return LayerMask.GetMask(m_StencilLayerName); }
        }

        public float StencilAttractDist
        {
            get => m_StencilAttractDist;
            set
            {
                m_StencilAttractDist = value;
                App.Switchboard.TriggerStencilAttractDistChanged();
            }
        }

        public List<GrabWidgetData> WidgetsNearBrush
        {
            get { return m_WidgetsNearBrush; }
        }

        public List<GrabWidgetData> WidgetsNearWand
        {
            get { return m_WidgetsNearWand; }
        }

        public bool AnyWidgetsToPin
        {
            get { return m_CanBePinnedWidgets.Count > 0; }
        }

        public bool AnyWidgetsToUnpin
        {
            get { return m_CanBeUnpinnedWidgets.Count > 0; }
        }

        public float ModelVertCountScalar
        {
            get { return m_ModelVertCountScalar; }
        }

        public int ImageVertCount
        {
            get { return m_ImageVertCount; }
        }

        public void AdjustModelVertCount(int amount)
        {
            m_ModelVertCount += amount;
        }

        public void AdjustImageVertCount(int amount)
        {
            m_ImageVertCount += amount;
        }

        public int WidgetsVertCount
        {
            get { return m_ModelVertCount + m_ImageVertCount; }
        }

        public bool AnyVideoWidgetActive => m_VideoWidgets.Any(IsWidgetObjectActive);

        public bool AnySoundClipWidgetActive => m_SoundClipWidgets.Any(IsWidgetObjectActive);

        public bool AnyCameraPathWidgetsActive =>
            m_CameraPathWidgets.Any(IsWidgetObjectActive);

        public CameraPathTinter PathTinter { get => m_CameraPathTinter; }

        // Returns the associated widget for the given batchId.
        // Returns null if key doesn't exist.
        public GrabWidget GetBatch(ushort batchId)
        {
            if (sm_BatchMap.ContainsKey(batchId))
            {
                return sm_BatchMap[batchId];
            }
            return null;
        }

        public void AddWidgetToBatchMap(GrabWidget widget, ushort batchId)
        {
            Debug.Assert(!sm_BatchMap.ContainsKey(batchId));
            sm_BatchMap.Add(batchId, widget);
        }

        void Awake()
        {
            m_Instance = this;
        }

        /// True once Init has created the widget lists. Awake only assigns m_Instance,
        /// so widgets registering from their own Awake must check this as well.
        public bool IsInitialized => m_GrabWidgets != null;

        public void Init()
        {
            m_CameraPathTinter = gameObject.AddComponent<CameraPathTinter>();

            m_GrabWidgets = new List<GrabWidgetData>();
            m_ModelWidgets = new List<TypedWidgetData<ModelWidget>>();
            m_EditableModelWidgets = new List<TypedWidgetData<EditableModelWidget>>();
            m_LightWidgets = new List<TypedWidgetData<LightWidget>>();
            m_PortalWidgets = new List<TypedWidgetData<TriggerWidgetBase>>();
            m_GaussianCaptureWidgets = new List<TypedWidgetData<GaussianCaptureWidgetBase>>();
            m_StencilWidgets = new List<TypedWidgetData<StencilWidget>>();
            m_ImageWidgets = new List<TypedWidgetData<ImageWidget>>();
            m_TextWidgets = new List<TypedWidgetData<TextWidget>>();
            m_VideoWidgets = new List<TypedWidgetData<VideoWidget>>();
            m_SoundClipWidgets = new List<TypedWidgetData<SoundClipWidget>>();
            m_CameraPathWidgets = new List<TypedWidgetData<CameraPathWidget>>();

            m_CanBePinnedWidgets = new List<GrabWidget>();
            m_CanBeUnpinnedWidgets = new List<GrabWidget>();

            m_WidgetsNearBrush = new List<GrabWidgetData>();
            m_WidgetsNearWand = new List<GrabWidgetData>();

            m_Home.Init();
            m_Home.SetFixedPosition(Vector3.zero);
            m_HomeHintLine = (GameObject)Instantiate(m_HomeHintLinePrefab);
            m_HomeHintLineMeshFilter = m_HomeHintLine.GetComponent<MeshFilter>();
            m_HomeHintLineBaseScale = m_HomeHintLine.transform.localScale;
            m_HomeHintLine.transform.parent = transform;
            m_HomeHintLine.SetActive(false);

            m_StencilContactInfos = new StencilContactInfo[m_StencilBucketSize];
            m_StencilsDisabled = false;

            FollowingPath = false;
            m_CameraPathsVisible = false;

            App.Scene.ActiveCanvasChanged += OnActiveCanvasChanged;
        }

        private void OnDestroy()
        {
            App.Scene.ActiveCanvasChanged -= OnActiveCanvasChanged;
        }

        private void OnActiveCanvasChanged(CanvasScript previous, CanvasScript current)
        {
            RefreshPinAndUnpinLists();
        }

        public ModelWidget ModelWidgetPrefab { get { return m_ModelWidgetPrefab; } }
        public EditableModelWidget EditableModelWidgetPrefab => m_EditableModelWidgetPrefab ??=
            Resources.Load<EditableModelWidget>("EditableModelWidget");
        public ImageWidget ImageWidgetPrefab { get { return m_ImageWidgetPrefab; } }
        public VideoWidget VideoWidgetPrefab { get { return m_VideoWidgetPrefab; } }
        public TextWidget TextWidgetPrefab { get { return m_TextWidgetPrefab; } }
        public SoundClipWidget SoundClipWidgetPrefab { get { return m_SoundClipWidgetPrefab; } }
        public LightWidget LightWidgetPrefab { get { return m_LightWidgetPrefab; } }
        public TriggerSphereWidget PortalWidgetPrefab { get { return m_PortalWidgetPrefab; } }
        public TriggerBoxWidget PortalBoxWidgetPrefab { get { return m_PortalBoxWidgetPrefab; } }
        public GaussianCaptureSphereWidget GaussianCaptureSphereWidgetPrefab { get { return m_GaussianCaptureSphereWidgetPrefab; } }
        public GaussianCaptureEllipsoidWidget GaussianCaptureEllipsoidWidgetPrefab { get { return m_GaussianCaptureEllipsoidWidgetPrefab; } }
        public GaussianCaptureHemisphereWidget GaussianCaptureHemisphereWidgetPrefab { get { return m_GaussianCaptureHemisphereWidgetPrefab; } }
        public GaussianCaptureBoxWidget GaussianCaptureBoxWidgetPrefab { get { return m_GaussianCaptureBoxWidgetPrefab; } }
        public SceneLightGizmo SceneLightGizmoPrefab { get { return m_SceneLightGizmoPrefab; } }
        public CameraPathWidget CameraPathWidgetPrefab { get { return m_CameraPathWidgetPrefab; } }
        public GameObject CameraPathPositionKnotPrefab { get { return m_CameraPathPositionKnotPrefab; } }
        public GameObject CameraPathRotationKnotPrefab { get { return m_CameraPathRotationKnotPrefab; } }
        public GameObject CameraPathSpeedKnotPrefab { get { return m_CameraPathSpeedKnotPrefab; } }
        public GameObject CameraPathFovKnotPrefab { get { return m_CameraPathFovKnotPrefab; } }
        public GameObject CameraPathKnotSegmentPrefab { get { return m_CameraPathKnotSegmentPrefab; } }

        public TriggerSphereWidget CreatePortalWidget(TrTransform spawnXf, string destination)
        {
            var createCommand = new CreateWidgetCommand(m_PortalWidgetPrefab, spawnXf, forceTransform: true);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(createCommand);
            var portalWidget = createCommand.Widget as TriggerSphereWidget;
            if (portalWidget != null)
            {
                portalWidget.Destination = destination;
            }
            return portalWidget;
        }

        public void CreateGaussianCaptureWidget(TrTransform spawnXf, StencilType stencilType)
        {
            GrabWidget prefab = stencilType switch
            {
                StencilType.Cube => m_GaussianCaptureBoxWidgetPrefab,
                StencilType.InteriorDome => m_GaussianCaptureHemisphereWidgetPrefab,
                StencilType.Sphere => m_GaussianCaptureSphereWidgetPrefab,
                StencilType.Ellipsoid => m_GaussianCaptureEllipsoidWidgetPrefab,
                _ => throw new ArgumentOutOfRangeException(nameof(stencilType), stencilType, null)
            };
            var createCommand = new CreateWidgetCommand(prefab, spawnXf, forceTransform: true);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(createCommand);
        }

        public IEnumerable<GrabWidgetData> ActiveGrabWidgets
        {
            get
            {
                if (m_InhibitGrabWhileLoading)
                {
                    // Returns only widgets that are not part of the sketch
                    return m_GrabWidgets.Where(IsWidgetObjectActive);
                }
                return GetAllActiveGrabWidgets();
            }
        }

        private static bool IsWidgetObjectActive(GrabWidgetData data)
        {
            return data != null && data.m_WidgetObject != null && data.m_WidgetObject.activeSelf;
        }

        private static bool IsWidgetObjectActiveInHierarchy(GrabWidgetData data)
        {
            return data != null &&
                   data.m_WidgetObject != null &&
                   data.m_WidgetObject.activeInHierarchy;
        }

        private IEnumerable<GrabWidgetData> GetAllActiveGrabWidgets()
        {
            for (int i = 0; i < m_GrabWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_GrabWidgets[i]))
                {
                    yield return m_GrabWidgets[i];
                }
            }
            for (int i = 0; i < m_ModelWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_ModelWidgets[i]))
                {
                    yield return m_ModelWidgets[i];
                }
            }
            for (int i = 0; i < m_EditableModelWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_EditableModelWidgets[i]))
                {
                    yield return m_EditableModelWidgets[i];
                }
            }
            for (int i = 0; i < m_LightWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_LightWidgets[i]))
                {
                    yield return m_LightWidgets[i];
                }
            }
            for (int i = 0; i < m_PortalWidgets.Count; ++i)
            {
                if (m_PortalWidgets[i].m_WidgetObject.activeSelf)
                {
                    yield return m_PortalWidgets[i];
                }
            }
            for (int i = 0; i < m_GaussianCaptureWidgets.Count; ++i)
            {
                if (m_GaussianCaptureWidgets[i].m_WidgetObject.activeSelf)
                {
                    yield return m_GaussianCaptureWidgets[i];
                }
            }
            for (int i = 0; i < m_StencilWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_StencilWidgets[i]))
                {
                    yield return m_StencilWidgets[i];
                }
            }
            for (int i = 0; i < m_ImageWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_ImageWidgets[i]))
                {
                    yield return m_ImageWidgets[i];
                }
            }
            for (int i = 0; i < m_TextWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_TextWidgets[i]))
                {
                    yield return m_TextWidgets[i];
                }
            }
            for (int i = 0; i < m_VideoWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_VideoWidgets[i]))
                {
                    yield return m_VideoWidgets[i];
                }
            }
            for (int i = 0; i < m_SoundClipWidgets.Count; ++i)
            {
                if (IsWidgetObjectActive(m_SoundClipWidgets[i]))
                {
                    yield return m_SoundClipWidgets[i];
                }
            }
            for (int i = 0; i < m_CameraPathWidgets.Count; ++i)
            {
                if (IsWidgetObjectActiveInHierarchy(m_CameraPathWidgets[i]))
                {
                    yield return m_CameraPathWidgets[i];
                }
            }
        }

        public IEnumerable<GrabWidgetData> MediaWidgets
        {
            get
            {
                IEnumerable<GrabWidgetData> ret = m_ModelWidgets;
                return ret.Concat(m_EditableModelWidgets).Concat(m_ImageWidgets)
                    .Concat(m_VideoWidgets)
                    .Concat(m_TextWidgets)
                    .Concat(m_SoundClipWidgets)
                    .Concat(m_LightWidgets);
            }
        }

        // Keep save availability aligned with the widget collections written to sketch metadata.
        // MediaWidgets includes procedural models, text and audio as well as imported media.
        public bool HasSaveableWidgets => MediaWidgets.Concat(m_PortalWidgets)
            .Concat(m_GaussianCaptureWidgets).Concat(m_StencilWidgets).Concat(m_CameraPathWidgets)
            .Any(IsWidgetObjectActive);

        // Include hidden widgets retained by undo, so unlinking cannot leave dormant groups.
        internal IEnumerable<SymmetryWidgetGroup> LinkedWidgetGroups => MediaWidgets
            .Concat(m_PortalWidgets).Concat(m_GaussianCaptureWidgets)
            .Where(data => data != null && data.m_WidgetScript != null)
            .Select(data => data.m_WidgetScript.SymmetryPeerGroup)
            .Where(group => group != null).Distinct();

        public IEnumerable<TypedWidgetData<CameraPathWidget>> CameraPathWidgets =>
            m_CameraPathWidgets.Where(IsWidgetObjectActive);

        public TypedWidgetData<CameraPathWidget> GetCurrentCameraPath() => m_CurrentCameraPath;

        public bool CreatingCameraPath => m_CreatingCameraPath;

        public void BeginCreatingCameraPath()
        {
            FollowingPath = false;
            m_CreatingCameraPath = true;
            SetCurrentCameraPath_Internal(null);
            App.Switchboard.TriggerCurrentCameraPathChanged();
        }

        public void SetCurrentCameraPath(CameraPathWidget path)
        {
            // Early out if we're trying to set the path to the already current path.
            if (m_CurrentCameraPath != null && m_CurrentCameraPath.WidgetScript == path)
            {
                return;
            }

            for (int i = 0; i < m_CameraPathWidgets.Count; ++i)
            {
                if (m_CameraPathWidgets[i].m_WidgetScript == path)
                {
                    FollowingPath = false;
                    m_CreatingCameraPath = false;
                    SetCurrentCameraPath_Internal(m_CameraPathWidgets[i]);
                    App.Switchboard.TriggerCurrentCameraPathChanged();
                    return;
                }
            }
        }

        public void ValidateCurrentCameraPath()
        {
            if (m_CreatingCameraPath)
            {
                return;
            }

            if (m_CurrentCameraPath == null ||
                m_CurrentCameraPath.WidgetScript == null ||
                !IsWidgetObjectActive(m_CurrentCameraPath))
            {
                var prevPath = m_CurrentCameraPath;
                for (int i = 0; i < m_CameraPathWidgets.Count; ++i)
                {
                    if (m_CameraPathWidgets[i] != prevPath &&
                        IsWidgetObjectActive(m_CameraPathWidgets[i]))
                    {
                        SetCurrentCameraPath_Internal(m_CameraPathWidgets[i]);
                        return;
                    }
                }
            }
        }

        void SetCurrentCameraPath_Internal(TypedWidgetData<CameraPathWidget> cp)
        {
            if (m_CurrentCameraPath != null && m_CurrentCameraPath.WidgetScript != null)
            {
                m_CurrentCameraPath.WidgetScript.SetAsActivePath(false);
            }
            m_CurrentCameraPath = cp;
            if (m_CurrentCameraPath != null && m_CurrentCameraPath.WidgetScript != null)
            {
                m_CurrentCameraPath.WidgetScript.SetAsActivePath(true);
            }
        }

        public bool CanRecordCurrentCameraPath()
        {
            if (SketchSurfacePanel.m_Instance.GetCurrentToolType() != BaseTool.ToolType.MultiCamTool)
            {
                if (m_CameraPathsVisible && m_CurrentCameraPath != null)
                {
                    CameraPathWidget cpw = m_CurrentCameraPath.WidgetScript;
                    return (cpw != null) && cpw.gameObject.activeSelf && cpw.Path.NumPositionKnots > 1;
                }
            }
            return false;
        }

        // The following methods use indexes to reference camera paths.  Because the list of
        // camera path widgets can have inactive paths (if they're deleted), these lists may
        // have holes.  Use caution when using these methods.
        // The reason we need these methods is because our UI buttons work with SketchControls
        // global commands, which can be modified with generic integer parameters.  In those
        // cases, we can't pass a CameraPathWidget object.
        public CameraPathWidget GetNthActiveCameraPath(int nth)
        {
            var activeCameraPathWidgets = m_CameraPathWidgets.Where(IsWidgetObjectActive);
            foreach (var cpw in activeCameraPathWidgets)
            {
                if (nth == 0)
                {
                    return cpw.WidgetScript;
                }
                --nth;
            }
            return null;
        }

        public bool IsCameraPathAtIndexCurrent(int pathIndex)
        {
            CameraPathWidget cpw = (m_CurrentCameraPath != null) ? cpw = m_CurrentCameraPath.WidgetScript :
                null;
            if (cpw == null) { return false; }
            return GetNthActiveCameraPath(pathIndex) == m_CurrentCameraPath.WidgetScript;
        }

        public CameraPathWidget CreatePathWidget()
        {
            CreateWidgetCommand command =
                new CreateWidgetCommand(m_CameraPathWidgetPrefab, TrTransform.identity);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
            return m_CameraPathWidgets.Last().WidgetScript;
        }

        public bool AnyActivePathHasAKnot()
        {
            var datas = CameraPathWidgets;
            foreach (TypedWidgetData<CameraPathWidget> data in datas)
            {
                if (data.WidgetScript.Path.NumPositionKnots > 0)
                {
                    return true;
                }
            }
            return false;
        }

        public void DeleteCameraPath(GrabWidget cameraPathWidgetScript)
        {
            if (cameraPathWidgetScript != null)
            {
                // We don't *really* delete it, we just hide it.
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new HideWidgetCommand(cameraPathWidgetScript));
                FollowingPath = false;
            }

            // If our current path is null or inactive, it means we have no camera paths.  In that
            // instance, if the camera path tool is active, reset back to our default tool.
            // I'm doing this because if we leave the camera path tool active, the camera path
            // panel shows the button highlighted, which affects the user's flow for being
            // invited to start a path.  It looks weird.
            if (m_CurrentCameraPath == null || !IsWidgetObjectActive(m_CurrentCameraPath))
            {
                if (SketchSurfacePanel.m_Instance.ActiveToolType == BaseTool.ToolType.CameraPathTool)
                {
                    SketchSurfacePanel.m_Instance.EnableDefaultTool();
                }
            }
        }

        public bool CameraPathsVisible
        {
            get { return m_CameraPathsVisible; }
            set
            {
                if (value != m_CameraPathsVisible)
                {
                    m_CameraPathsVisible = value;

                    // Camera paths.
                    for (int i = 0; i < m_CameraPathWidgets.Count; ++i)
                    {
                        CameraPathWidget cpw = m_CameraPathWidgets[i].m_WidgetScript as CameraPathWidget;
                        if (cpw.gameObject.activeSelf)
                        {
                            cpw.Path.SetKnotsActive(m_CameraPathsVisible);
                        }
                    }

                    if (!m_CameraPathsVisible)
                    {
                        // Flip back to default tool if we turned off paths.
                        if (SketchSurfacePanel.m_Instance.ActiveToolType == BaseTool.ToolType.CameraPathTool)
                        {
                            SketchSurfacePanel.m_Instance.EnableDefaultTool();
                        }
                        FollowingPath = false;
                    }

                    App.Switchboard.TriggerCameraPathVisibilityChanged();
                }
            }
        }

        public bool HasSelectableWidgets()
        {
            return m_ModelWidgets.Count > 0 || m_EditableModelWidgets.Count > 0 ||
                m_ImageWidgets.Count > 0 ||
                m_TextWidgets.Count > 0 ||
                m_VideoWidgets.Count > 0 ||
                m_SoundClipWidgets.Count > 0 ||
                (m_LightWidgets.Count > 0) ||
                (!m_StencilsDisabled && m_StencilWidgets.Count > 0);
        }

        public bool HasExportableContent(Cloud cloud)
        {
            switch (cloud)
            {
                case Cloud.Sketchfab:
                    return SketchMemoryScript.m_Instance.HasVisibleObjects() ||
                        ExportableModelWidgets.Any(w => w.gameObject.activeSelf) ||
                        ImageWidgets.Any(w => w.gameObject.activeSelf);
                default:
                    return SketchMemoryScript.m_Instance.HasVisibleObjects() ||
                        App.Config.m_EnableReferenceModelExport &&
                        ExportableModelWidgets.Any(
                            w => w.gameObject.activeSelf &&
                                w.Model.GetLocation().GetLocationType() == Model.Location.Type.IcosaAssetId);
            }
        }

        public bool HasNonExportableContent(Cloud cloud)
        {
            switch (cloud)
            {
                case Cloud.Sketchfab:
                    return VideoWidgets.Any(w => w.gameObject.activeSelf);
                default:
                    return NonExportableModelWidgets.Any(w => w.gameObject.activeSelf) ||
                        ImageWidgets.Any(w => w.gameObject.activeSelf) ||
                        VideoWidgets.Any(w => w.gameObject.activeSelf);
            }
        }

        public bool StencilsDisabled
        {
            get { return m_StencilsDisabled; }
            set
            {
                if (value != m_StencilsDisabled)
                {
                    // Flip flag and visuals for all stencils.
                    for (int i = 0; i < m_StencilWidgets.Count; ++i)
                    {
                        StencilWidget sw = m_StencilWidgets[i].WidgetScript;
                        if (sw)
                        {
                            sw.RefreshVisibility(value);
                        }
                    }
                    m_ActiveStencil = null;
                }
                m_StencilsDisabled = value;
                RefreshPinAndUnpinLists();
            }
        }

        private static string CanonicalizeForCompare(string path)
        {
            return path.ToLower().Replace("\\", "/");
        }

        // Shortens full file paths to "Media Library/[Models | Images]/thing"
        // Input: absolute path
        // Returns: path starting from Media Library/ (e.g. "Media Library/[Models | Images]/thing")
        //          or null if path does not lead to Media Library
        // Throws: ArgumentException if path is not full
        public static string GetPathRootedAtMedia(string path)
        {
            if (!System.IO.Path.IsPathRooted(path))
            {
                throw new ArgumentException("Path is not rooted");
            }
            var media = App.MediaLibraryPath();
            if (CanonicalizeForCompare(path).StartsWith(CanonicalizeForCompare(media)))
            {
                return "Media Library" + path.Substring(media.Length);
            }
            return null;
        }

        public static string GetPathRootedAtBlocks(string path)
        {
            if (!System.IO.Path.IsPathRooted(path))
            {
                throw new ArgumentException("Path is not rooted");
            }
            var blocks = App.BlocksModelLibraryPath();
            if (string.IsNullOrEmpty(blocks))
            {
                return null;
            }
            if (CanonicalizeForCompare(path).StartsWith(CanonicalizeForCompare(blocks)))
            {
                // Derive the prefix from the actual BlocksModelLibraryPath
                // e.g., if blocks = "C:/Users/.../Blocks/OfflineModels", prefix = "Blocks/OfflineModels"
                var userPath = App.UserPath();
                var userParent = System.IO.Directory.GetParent(userPath);
                var blocksRoot = userParent != null ? userParent.FullName : userPath;
                var relativePrefix = blocks.Substring(blocksRoot.Length).TrimStart('\\', '/').Replace('\\', '/');
                return relativePrefix + path.Substring(blocks.Length);
            }
            return null;
        }

        // Returns path after Media Library/Models for models only
        // Input: absolute path
        // Returns: path starting after Models/ or null if the path is not to the Models directory
        public static string GetModelSubpath(string fullPath)
        {
            fullPath = fullPath.Replace('\\', '/');
            string media = GetPathRootedAtMedia(fullPath);
            string blocks = GetPathRootedAtBlocks(fullPath);
            string modelPath = "Media Library/Models/";

            if (media != null && media.StartsWith(modelPath))
            {
                return media.Substring(modelPath.Length);
            }

            if (media != null && media.StartsWith("Media Library/Quill/", StringComparison.OrdinalIgnoreCase))
            {
                return System.IO.Path.GetRelativePath(App.ModelLibraryPath(), fullPath).Replace('\\', '/');
            }

            if (blocks != null)
            {
                // Derive the blocks model path prefix dynamically
                var blocksLibPath = App.BlocksModelLibraryPath();
                if (!string.IsNullOrEmpty(blocksLibPath))
                {
                    var userPath = App.UserPath();
                    var userParent = System.IO.Directory.GetParent(userPath);
                    var blocksRoot = userParent != null ? userParent.FullName : userPath;
                    var blocksModelPath = blocksLibPath.Substring(blocksRoot.Length).TrimStart('\\', '/').Replace('\\', '/') + "/";

                    if (blocks.StartsWith(blocksModelPath))
                    {
                        return blocks.Substring(blocksModelPath.Length);
                    }
                }
            }
            return null;
        }

        // Used only at .tilt-loading time
        public void SetModelDataFromTilt(TiltModels75[] value, SceneFileInfo fileInfo)
        {
            if (value != null && value.Length > 0) m_LoadingModelBatches.Enqueue((value, fileInfo));
        }

        // Used only at .tilt-loading time
        public void SetImageDataFromTilt(TiltImages75[] value)
        {
            m_loadingTiltImages75 = m_loadingTiltImages75 == null ? value : m_loadingTiltImages75.Concat(value).ToArray();
        }

        // Used only at .tilt-loading time
        public void SetLightDataFromTilt(TiltLights[] value)
        {
            m_loadingTiltLights = m_loadingTiltLights == null ? value : m_loadingTiltLights.Concat(value).ToArray();
        }

        public void SetCameraPathDataFromTilt(CameraPathMetadata[] cameraPaths)
        {
            for (int i = 0; i < cameraPaths.Length; ++i)
            {
                CameraPathWidget.CreateFromSaveData(cameraPaths[i]);
            }
        }

        public void SetTextDataFromTilt(TiltText[] tiltText)
        {
            for (int i = 0; i < tiltText.Length; ++i)
            {
                TextWidget.FromTiltText(tiltText[i]);
            }
        }

        public void SetPortalDataFromTilt(TiltPortal[] tiltPortals)
        {
            for (int i = 0; i < tiltPortals.Length; ++i)
            {
                switch (tiltPortals[i].ShapeType)
                {
                    case StencilType.Sphere:
                        TriggerSphereWidget.FromTiltPortal(tiltPortals[i]);
                        break;
                    case StencilType.Cube:
                        TriggerBoxWidget.FromTiltPortal(tiltPortals[i]);
                        break;
                    default:
                        Debug.LogWarning($"Unsupported portal shape '{tiltPortals[i].ShapeType}' while loading portal destination '{tiltPortals[i].Destination}'");
                        break;
                }
            }
        }

        public void SetGaussianCaptureDataFromTilt(TiltGaussianCapture[] captures)
        {
            foreach (var capture in captures)
            {
                if (capture.ShapeType == StencilType.Sphere)
                    GaussianCaptureSphereWidget.FromTiltGaussianCapture(capture);
                else if (capture.ShapeType == StencilType.Ellipsoid)
                    GaussianCaptureEllipsoidWidget.FromTiltGaussianCapture(capture);
                else if (capture.ShapeType == StencilType.InteriorDome)
                    GaussianCaptureHemisphereWidget.FromTiltGaussianCapture(capture);
                else if (capture.ShapeType == StencilType.Cube)
                    GaussianCaptureBoxWidget.FromTiltGaussianCapture(capture);
            }
        }


        public void SetSoundDataFromTilt(TiltSoundClip[] tiltSoundClip)
        {
            for (int i = 0; i < tiltSoundClip.Length; ++i)
            {
                SoundClipWidget.FromTiltSoundClip(tiltSoundClip[i]);
            }
        }

        public void SetVideoDataFromTilt(TiltVideo[] value)
        {
            m_loadingTiltVideos = m_loadingTiltVideos == null ? value : m_loadingTiltVideos.Concat(value).ToArray();
        }

        public WidgetPinScript GetWidgetPin()
        {
            GameObject pinObj = Instantiate(m_WidgetPinPrefab);
            pinObj.transform.parent = transform;
            return pinObj.GetComponent<WidgetPinScript>();
        }

        public void DestroyWidgetPin(WidgetPinScript pin)
        {
            if (pin != null)
            {
                Destroy(pin.gameObject);
            }
        }

        // Set the position that widgets can snap to in the current environment
        public void SetHomePosition(Vector3 position)
        {
            m_Home.SetFixedPosition(position);
        }

        // Dormant models are still grabbable but visuals/haptics are disabled
        public bool WidgetsDormant
        {
            get { return m_WidgetsDormant; }
            set
            {
                m_WidgetsDormant = value;
                Shader.SetGlobalFloat("_WidgetsDormant", value ? 0 : 1);
            }
        }

        public float WidgetSnapAngle
        {
            get { return m_WidgetSnapAngle; }
        }

        public bool IsOriginHomeWithinSnapRange(Vector3 pos)
        {
            return m_Home.WithinRange(pos);
        }

        public Transform GetHomeXf()
        {
            return m_Home.transform;
        }

        public void SetHomeOwner(Transform owner)
        {
            m_Home.SetOwner(owner);
            m_Home.Reset();
        }

        public void ClearHomeOwner()
        {
            m_Home.SetOwner(null);
            m_Home.gameObject.SetActive(false);
            m_HomeHintLine.SetActive(false);
        }

        public void EnableHome(bool bEnable)
        {
            m_Home.gameObject.SetActive(bEnable);
            if (!bEnable)
            {
                m_HomeHintLine.SetActive(false);
            }
        }

        public void LoadingState(bool bEnter)
        {
            m_InhibitGrabWhileLoading = bEnter;
        }

        public void UpdateHomeHintLine(Vector3 vModelSnapPos)
        {
            if (!m_Home.WithinRange(vModelSnapPos) && m_Home.WithinHintRange(vModelSnapPos))
            {
                // Enable, position, and scale hint line.
                m_HomeHintLine.SetActive(true);
                Vector3 vHomeToModel = vModelSnapPos - m_Home.transform.position;
                m_HomeHintLine.transform.position = m_Home.transform.position +
                    (vHomeToModel * 0.5f);
                m_HomeHintLine.transform.up = vHomeToModel.normalized;

                Vector3 vScale = m_HomeHintLineBaseScale;
                vScale.y = vHomeToModel.magnitude * 0.5f;
                m_HomeHintLine.transform.localScale = vScale;

                App.Instance.SelectionEffect.RegisterMesh(m_HomeHintLineMeshFilter);
                m_Home.RenderHighlight();
            }
            else
            {
                // Disable the line.
                m_HomeHintLine.SetActive(false);
            }
        }

        public bool MagnetizeToStencils(ref Vector3 pos, ref Quaternion rot, IEnumerable<StencilWidget> stencilsToIgnore = null)
        {
            // Early out if stencils are disabled.
            if (m_StencilsDisabled && !App.UserConfig.Flags.GuideToggleVisiblityOnly)
            {
                return false;
            }

            Vector3 samplePos = pos;

            bool stencilWasUsed = false;

            // If we're painting, we have a different path for magnetization that relies on the
            // previous frame.
            if (PointerManager.m_Instance.IsLineEnabled())
            {
                // If we don't have an active stencil, we're done here.
                if (m_ActiveStencil == null)
                {
                    m_ActiveStencil = null;
                    return false;
                }

                // Using the 0 index of m_StencilContactInfos as a shortcut.
                m_StencilContactInfos[0].widget = m_ActiveStencil;
                FindClosestPointOnWidgetSurface(pos, ref m_StencilContactInfos[0]);

                m_ActiveStencil.SetInUse(true);
                pos = m_StencilContactInfos[0].pos;
                rot = Quaternion.LookRotation(m_StencilContactInfos[0].normal);
                stencilWasUsed = true;
            }
            else
            {
                StencilWidget prevStencil = m_ActiveStencil;
                float fPrevScore = -m_StencilAttachHysteresis;
                int iPrevIndex = -1;
                m_ActiveStencil = null;

                // Run through the overlap list and find the best stencil to stick to.
                int iPrimaryIndex = -1;
                float fBestScore = 0;
                int sIndex = 0;

                IEnumerable<StencilWidget> widgetsToCheck = m_StencilWidgets
                    .Select(w => w.WidgetScript);
                if (stencilsToIgnore != null) widgetsToCheck = widgetsToCheck.Except(stencilsToIgnore);
                foreach (var sw in widgetsToCheck)
                {
                    Debug.Assert(sw != null);

                    // Reset tint
                    sw.SetInUse(false);

                    // Does a rough check to see if the stencil might overlap. OverlapSphereNonAlloc is
                    // shockingly slow, which is why we don't use it.
                    Collider collider = sw.GrabCollider;
                    float centerDist = (collider.bounds.center - samplePos).sqrMagnitude;
                    if (centerDist >
                        (StencilAttractDist * StencilAttractDist + collider.bounds.extents.sqrMagnitude))
                    {
                        continue;
                    }

                    m_StencilContactInfos[sIndex].widget = sw;

                    FindClosestPointOnWidgetSurface(samplePos, ref m_StencilContactInfos[sIndex]);

                    // Find out how far we are from this point and save it as a score.
                    float distToSurfactPoint = (m_StencilContactInfos[sIndex].pos - samplePos).magnitude;
                    float score = 1.0f - (distToSurfactPoint / StencilAttractDist);
                    if (score > fBestScore)
                    {
                        iPrimaryIndex = sIndex;
                        fBestScore = score;
                        m_ActiveStencil = m_StencilContactInfos[sIndex].widget;
                    }

                    if (m_StencilContactInfos[sIndex].widget == prevStencil)
                    {
                        fPrevScore = score;
                        iPrevIndex = sIndex;
                    }

                    if (++sIndex == m_StencilBucketSize)
                    {
                        break;
                    }
                }

                // If we are switching between stencils, check to see if we're switching "enough".
                if (iPrevIndex != -1 && m_ActiveStencil != null && prevStencil != m_ActiveStencil)
                {
                    if (fPrevScore + m_StencilAttachHysteresis > fBestScore)
                    {
                        m_ActiveStencil = prevStencil;
                        iPrimaryIndex = iPrevIndex;
                    }
                }

                // If we found a good stencil, return the surface collision transform.
                if (m_ActiveStencil != null)
                {
                    m_ActiveStencil.SetInUse(true);
                    pos = m_StencilContactInfos[iPrimaryIndex].pos;
                    var up = rot * Vector3.up;
                    rot = Quaternion.LookRotation(m_StencilContactInfos[iPrimaryIndex].normal, up);
                    stencilWasUsed = true;
                }

                if (prevStencil != m_ActiveStencil)
                {
                    PointerManager.m_Instance.DisablePointerPreviewLine();
                }
            }

            return stencilWasUsed;
        }

        bool FindClosestPointOnCollider(
            Ray rRay, Collider collider, out RaycastHit rHitInfo, float fDist)
        {
            rHitInfo = new RaycastHit();
            return collider.Raycast(rRay, out rHitInfo, fDist);
        }

        void FindClosestPointOnWidgetSurface(Vector3 pos, ref StencilContactInfo info)
        {
            info.widget.FindClosestPointOnSurface(pos, out info.pos, out info.normal);
        }

        public bool ShouldUpdateCollisions()
        {
            return ActiveGrabWidgets.Any(elt => elt.m_WidgetScript.IsCollisionEnabled());
        }

        public IEnumerable<EditableModelWidget> EditableModelWidgets =>
            m_EditableModelWidgets.Select(widget => widget.WidgetScript).Where(widget => widget != null);

        public IEnumerable<ModelWidget> ModelWidgets
        {
            get
            {
                return m_ModelWidgets
                    .Select(w => w == null ? null : w.WidgetScript)
                    .Where(w => w != null);
            }
        }

        public IEnumerable<LightWidget> LightWidgets
        {
            get
            {
                return m_LightWidgets
                    .Select(w => w == null ? null : w.WidgetScript)
                    .Where(w => w != null);
            }
        }

        public IEnumerable<VideoWidget> VideoWidgets
        {
            get
            {
                return m_VideoWidgets
                    .Select(w => w == null ? null : w.WidgetScript)
                    .Where(w => w != null);
            }
        }

        public IEnumerable<TextWidget> TextWidgets
        {
            get
            {
                return m_TextWidgets
                    .Select(w => w == null ? null : w.WidgetScript)
                    .Where(w => w != null);
            }
        }

        public IEnumerable<SoundClipWidget> SoundClipWidgets
        {
            get
            {
                return m_SoundClipWidgets
                    .Select(w => w == null ? null : w.WidgetScript)
                    .Where(w => w != null);
            }
        }

        public IEnumerable<ModelWidget> NonExportableModelWidgets
        {
            get
            {
                return ModelWidgets.Concat(EditableModelWidgets).Where(widget => widget.Model != null && !widget.Model.AllowExport);
            }
        }

        public IEnumerable<ModelWidget> ExportableModelWidgets
        {
            get
            {
                return ModelWidgets.Concat(EditableModelWidgets).Where(widget => widget.Model != null && widget.Model.AllowExport);
            }
        }

        public IEnumerable<StencilWidget> StencilWidgets
        {
            get
            {
                return m_StencilWidgets
                    .Select(d => d == null ? null : d.WidgetScript)
                    .Where(w => w != null);
            }
        }

        public StencilWidget GetStencilPrefab(StencilType type)
        {
            for (int i = 0; i < m_StencilMap.Length; ++i)
            {
                if (m_StencilMap[i].m_Type == type)
                {
                    return m_StencilMap[i].m_StencilPrefab;
                }
            }
            throw new ArgumentException(type.ToString());
        }

        public IEnumerable<ImageWidget> ImageWidgets
        {
            get
            {
                return m_ImageWidgets
                    .Select(d => d == null ? null : d.m_WidgetScript as ImageWidget)
                    .Where(w => w != null);
            }
        }

        // If canvas is null then return all widgets
        public List<GrabWidget> GetAllUnselectedActiveWidgets(CanvasScript canvas)
        {
            List<GrabWidget> widgets = new List<GrabWidget>();
            if (canvas == null) return widgets; // Return empty list
            GetUnselectedActiveWidgetsInList(m_ModelWidgets);
            GetUnselectedActiveWidgetsInList(m_EditableModelWidgets);
            GetUnselectedActiveWidgetsInList(m_LightWidgets);
            GetUnselectedActiveWidgetsInList(m_PortalWidgets);
            GetUnselectedActiveWidgetsInList(m_GaussianCaptureWidgets);
            GetUnselectedActiveWidgetsInList(m_ImageWidgets);
            GetUnselectedActiveWidgetsInList(m_TextWidgets);
            GetUnselectedActiveWidgetsInList(m_VideoWidgets);
            GetUnselectedActiveWidgetsInList(m_SoundClipWidgets);
            if (!m_StencilsDisabled)
            {
                GetUnselectedActiveWidgetsInList(m_StencilWidgets);
            }
            return widgets;

            void GetUnselectedActiveWidgetsInList<T>(List<TypedWidgetData<T>> list) where T : GrabWidget
            {
                for (int i = 0; i < list.Count; ++i)
                {
                    if (!IsWidgetObjectActive(list[i]))
                    {
                        continue;
                    }
                    GrabWidget w = list[i].m_WidgetScript;
                    if (w != null && !w.Pinned)
                    {
                        if (w.transform.parent != canvas.transform) continue;
                        widgets.Add(w);
                    }
                }
            }
        }

        public void RefreshPinAndUnpinLists()
        {
            if (RefreshPinAndUnpinAction != null)
            {
                m_CanBePinnedWidgets.Clear();
                m_CanBeUnpinnedWidgets.Clear();

                RefreshPinUnpinWidgetList(m_ModelWidgets);
                RefreshPinUnpinWidgetList(m_EditableModelWidgets);
                RefreshPinUnpinWidgetList(m_LightWidgets);
                RefreshPinUnpinWidgetList(m_PortalWidgets);
                RefreshPinUnpinWidgetList(m_GaussianCaptureWidgets);
                RefreshPinUnpinWidgetList(m_ImageWidgets);
                RefreshPinUnpinWidgetList(m_TextWidgets);
                RefreshPinUnpinWidgetList(m_VideoWidgets);
                RefreshPinUnpinWidgetList(m_SoundClipWidgets);
                RefreshPinUnpinWidgetList(m_StencilWidgets);

                RefreshPinAndUnpinAction();
            }

            // New in C# 7 - local functions!
            void RefreshPinUnpinWidgetList<T>(List<TypedWidgetData<T>> widgetList) where T : GrabWidget
            {
                foreach (var widgetData in widgetList)
                {
                    var widget = widgetData.WidgetScript;
                    if (widget.gameObject.activeSelf &&
                        widget.AllowPinning &&
                        widget.Canvas == App.ActiveCanvas)
                    {
                        if (widget.Pinned)
                        {
                            m_CanBeUnpinnedWidgets.Add(widget);
                        }
                        else
                        {
                            m_CanBePinnedWidgets.Add(widget);
                        }
                    }
                }
            }
        }

        public void RegisterHighlightsForPinnableWidgets(bool pinnable)
        {
            List<GrabWidget> widgets = pinnable ? m_CanBePinnedWidgets : m_CanBeUnpinnedWidgets;
            for (int i = 0; i < widgets.Count; ++i)
            {
                GrabWidget w = widgets[i];
                // If stencils are disabled, don't highlight them, cause we can interact with 'em.
                if (WidgetManager.m_Instance.StencilsDisabled)
                {
                    if (w is StencilWidget)
                    {
                        continue;
                    }
                }
                w.RegisterHighlight();
            }
        }

        public void RegisterGrabWidget(GameObject rWidget)
        {
            // Find b/29514616
            if (ReferenceEquals(rWidget, null))
            {
                throw new ArgumentNullException("rWidget");
            }
            else if (rWidget == null)
            {
                throw new ArgumentNullException("rWidget(2)");
            }
            GrabWidget generic = rWidget.GetComponent<GrabWidget>();
            if (generic == null)
            {
                throw new InvalidOperationException($"Object {rWidget.name} is not a GrabWidget");
            }

            if (generic is EditableModelWidget editable)
            {
                m_EditableModelWidgets.Add(new TypedWidgetData<EditableModelWidget>(editable));
            }
            else if (generic is ModelWidget mw)
            {
                m_ModelWidgets.Add(new TypedWidgetData<ModelWidget>(mw));
            }
            else if (generic is LightWidget light)
            {
                m_LightWidgets.Add(new TypedWidgetData<LightWidget>(light));
            }
            else if (generic is TriggerWidgetBase portal)
            {
                m_PortalWidgets.Add(new TypedWidgetData<TriggerWidgetBase>(portal));
            }
            else if (generic is GaussianCaptureWidgetBase gcWidget)
            {
                m_GaussianCaptureWidgets.Add(new TypedWidgetData<GaussianCaptureWidgetBase>(gcWidget));
            }
            else if (generic is StencilWidget stencil)
            {
                m_StencilWidgets.Add(new TypedWidgetData<StencilWidget>(stencil));
            }
            else if (generic is ImageWidget image)
            {
                m_ImageWidgets.Add(new TypedWidgetData<ImageWidget>(image));
            }
            else if (generic is TextWidget textWidget)
            {
                m_TextWidgets.Add(new TypedWidgetData<TextWidget>(textWidget));
            }
            else if (generic is VideoWidget video)
            {
                m_VideoWidgets.Add(new TypedWidgetData<VideoWidget>(video));
            }
            else if (generic is SoundClipWidget soundClip)
            {
                m_SoundClipWidgets.Add(new TypedWidgetData<SoundClipWidget>(soundClip));
            }
            else if (generic is CameraPathWidget cpw)
            {
                m_CameraPathWidgets.Add(new TypedWidgetData<CameraPathWidget>(cpw));
            }
            else
            {
                m_GrabWidgets.Add(new GrabWidgetData(generic));
            }

            RefreshPinAndUnpinLists();
        }

        // Returns true if a widget was removed
        static bool RemoveFrom<T>(List<T> list, GameObject rWidget)
            where T : GrabWidgetData
        {
            int idx = list.FindIndex((data) => data.m_WidgetObject == rWidget);
            if (idx != -1)
            {
                list.RemoveAt(idx);
                return true;
            }
            return false;
        }

        public void UnregisterGrabWidget(GameObject rWidget)
        {
            // Get this widget's batchId out of the map.
            sm_BatchMap.Remove(rWidget.GetComponent<GrabWidget>().BatchId);

            // Pull out of pin tool lists.
            RefreshPinAndUnpinLists();

            // Decrement model vert count if we're a model widget.
            ModelWidget mw = rWidget.GetComponent<GrabWidget>() as ModelWidget;
            if (mw != null)
            {
                m_ModelVertCount -= mw.NumVertsTrackedByWidgetManager;
            }
            // Same with image widget.
            ImageWidget iw = rWidget.GetComponent<GrabWidget>() as ImageWidget;
            if (iw != null)
            {
                m_ImageVertCount -= iw.NumVertsTrackedByWidgetManager;
            }

            if (RemoveFrom(m_ModelWidgets, rWidget)) { return; }
            if (RemoveFrom(m_EditableModelWidgets, rWidget)) { return; }
            if (RemoveFrom(m_LightWidgets, rWidget)) { return; }
            if (RemoveFrom(m_PortalWidgets, rWidget)) { return; }
            if (RemoveFrom(m_GaussianCaptureWidgets, rWidget)) { return; }
            if (RemoveFrom(m_StencilWidgets, rWidget)) { return; }
            if (RemoveFrom(m_ImageWidgets, rWidget)) { return; }
            if (RemoveFrom(m_TextWidgets, rWidget)) { return; }
            if (RemoveFrom(m_VideoWidgets, rWidget)) { return; }
            if (RemoveFrom(m_SoundClipWidgets, rWidget)) { return; }
            if (RemoveFrom(m_CameraPathWidgets, rWidget)) { return; }
            RemoveFrom(m_GrabWidgets, rWidget);
        }

        public TextWidget GetNearestTextWidget(Vector3 pos, float maxDepth)
        {
            var widgetList = ActiveTextWidgets.Select(x => x.m_WidgetScript);
            return GetNearestGrabWidget(pos, maxDepth, widgetList) as TextWidget;
        }

        public GrabWidget GetNearestGrabWidget(Vector3 pos, float maxDepth, IEnumerable<GrabWidget> widgetList)
        {
            GrabWidget bestWidget = null;
            float leastDistance = float.MaxValue;
            foreach (var widget in widgetList)
            {
                Vector3 dropper_QS;
                Vector3 dropper_GS = pos;
                Matrix4x4 xfQuadFromGlobal = widget.transform.worldToLocalMatrix;
                dropper_QS = xfQuadFromGlobal.MultiplyPoint3x4(dropper_GS);
                if (Mathf.Abs(dropper_QS.z) < leastDistance
                    && Mathf.Abs(dropper_QS.x) <= 0.5f
                    && Mathf.Abs(dropper_QS.y) <= 0.5f
                    && Mathf.Abs(dropper_QS.z) <= maxDepth / Mathf.Abs(widget.GetSignedWidgetSize()))
                {
                    bestWidget = widget;
                    leastDistance = Mathf.Abs(dropper_QS.z);
                }
            }
            return bestWidget;
        }

        public ImageWidget GetNearestImage(Vector3 pos, float maxDepth, ref Vector3 sampleLoc)
        {
            ImageWidget bestImage = null;
            float leastDistance = float.MaxValue;
            foreach (var im in ImageWidgets.Where(i => i.gameObject.activeSelf))
            {
                Vector3 dropper_QS;
                Vector3 dropper_GS = pos;
                Matrix4x4 xfQuadFromGlobal = im.m_ImageQuad.transform.worldToLocalMatrix;
                dropper_QS = xfQuadFromGlobal.MultiplyPoint3x4(dropper_GS);
                if (Mathf.Abs(dropper_QS.z) < leastDistance
                    && Mathf.Abs(dropper_QS.x) <= 0.5f
                    && Mathf.Abs(dropper_QS.y) <= 0.5f
                    && Mathf.Abs(dropper_QS.z) <= maxDepth / Mathf.Abs(im.GetSignedWidgetSize()))
                {
                    bestImage = im;
                    leastDistance = Mathf.Abs(dropper_QS.z);
                    sampleLoc = dropper_QS;
                }
            }
            return bestImage;
        }

        public void RefreshNearestWidgetLists(Ray currentGazeRay, int currentGazeObject)
        {
            m_WidgetsNearBrush.Clear();
            UpdateNearestGrabsFor(InputManager.ControllerName.Brush, currentGazeRay, currentGazeObject);
            foreach (GrabWidgetData widget in ActiveGrabWidgets)
            {
                if (widget.m_NearController)
                {
                    // Deep copy.
                    m_WidgetsNearBrush.Add(widget.Clone());
                }
            }

            m_WidgetsNearWand.Clear();
            UpdateNearestGrabsFor(InputManager.ControllerName.Wand, currentGazeRay, currentGazeObject);
            foreach (GrabWidgetData widget in ActiveGrabWidgets)
            {
                if (widget.m_NearController)
                {
                    m_WidgetsNearWand.Add(widget.Clone());
                }
            }
        }

        // Non-spatial eligibility also applies to a hand's latched pinch target.
        public bool CanGrabWidget(GrabWidget widget)
        {
            return widget != null && widget.isActiveAndEnabled &&
                (!SketchControlsScript.m_Instance.IsViewOnly || widget is PanelWidget) &&
                !(m_StencilsDisabled && widget is StencilWidget) &&
                (!SelectionManager.m_Instance.ShouldRemoveFromSelection() ||
                    widget.CanGrabDuringDeselection()) &&
                !SelectionManager.m_Instance.IsWidgetSelected(widget);
        }

        // Helper for RefreshNearestWidgetLists
        void UpdateNearestGrabsFor(
            InputManager.ControllerName name, Ray currentGazeRay, int currentGazeObject)
        {
            // Reset hit flags.
            foreach (var elt in ActiveGrabWidgets)
            {
                elt.m_NearController = false;
                elt.m_ControllerScore = -1.0f;
            }

            Vector3 controllerPos = Vector3.zero;
            if (name == InputManager.ControllerName.Brush)
            {
                controllerPos = InputManager.m_Instance.GetBrushControllerAttachPoint().position;
            }
            else if (name == InputManager.ControllerName.Wand)
            {
                controllerPos = InputManager.m_Instance.GetWandControllerAttachPoint().position;
            }
            else
            {
                Debug.LogError("UpdateNearestGrabsFor() only supports Brush and Wand controller types.");
            }

            // Figure out if controller is in view frustum.  If it isn't, don't allow widget grabs.
            Vector3 vToController = controllerPos - currentGazeRay.origin;
            vToController.Normalize();
            if (Vector3.Angle(vToController, currentGazeRay.direction) > m_GazeMaxAngleFromFacing)
            {
                return;
            }

            BasePanel gazePanel = null;
            if (currentGazeObject > -1)
            {
                gazePanel = PanelManager.m_Instance.GetPanel(currentGazeObject);
            }

            foreach (var data in ActiveGrabWidgets)
            {
                if (!CanGrabWidget(data.m_WidgetScript))
                {
                    continue;
                }
                float score = data.m_WidgetScript.GetActivationScore(controllerPos, name);
                if (score < m_PanelFocusActivationScore && name == InputManager.ControllerName.Brush &&
                    gazePanel && data.m_WidgetObject == gazePanel.gameObject)
                {
                    // If the brush is pointing at a panel, make sure that the panel will be the widget grabbed
                    score = m_PanelFocusActivationScore;
                }
                if (score < 0)
                {
                    continue;
                }

                data.m_NearController = true;
                data.m_ControllerScore = score;
            }
        }

        public float DistanceToNearestWidget(Ray ray)
        {
            // If we're in controller mode, find the nearest colliding widget that might get in our way.
            float fNearestWidget = 99999.0f;
            foreach (var elt in ActiveGrabWidgets)
            {
                float fWidgetDist = 0.0f;
                if (elt.m_WidgetScript.DistanceToCollider(ray, out fWidgetDist))
                {
                    fNearestWidget = Mathf.Min(fNearestWidget, fWidgetDist);
                }
            }
            return fNearestWidget;
        }

        private Vector3? m_PreviousBrush, m_PreviousWand;
        private int m_LastGestureFrame = -1;
        private const double kLookAtIntervalSeconds = 0.5;
        private double m_NextLookAtCheck;

        internal void ResetTriggerContacts()
        {
            m_PreviousBrush = m_PreviousWand = null;
            m_NextLookAtCheck = 0;
            foreach (var item in m_PortalWidgets)
                if (item.WidgetScript != null) item.WidgetScript.ResetContact();
        }

        // Collect matches first. An action can hide a layer, delete a widget or start loading a sketch.
        internal bool UpdateTriggerGestures(Ray head, GrabWidget pointed, Vector3? brush, Vector3? wand,
            bool brushDown, bool wandDown)
        {
            if (m_PortalWidgets.Count == 0) return false;
            // Never turn a pause for world grabbing or loading into a high-speed swing.
            float seconds = m_LastGestureFrame == Time.frameCount - 1 ? Time.unscaledDeltaTime : 0;
            var brushHand = new TriggerHand(brush, brushDown, m_PreviousBrush, seconds);
            var wandHand = new TriggerHand(wand, wandDown, m_PreviousWand, seconds);
            m_PreviousBrush = brush;
            m_PreviousWand = wand;
            m_LastGestureFrame = Time.frameCount;

            double now = Time.unscaledTimeAsDouble;
            bool checkLookAt = now >= m_NextLookAtCheck;
            TriggerWidgetBase lookedAt = null;
            if (checkLookAt)
            {
                m_NextLookAtCheck = now + kLookAtIntervalSeconds;
                float nearest = float.MaxValue;
                foreach (var item in m_PortalWidgets)
                {
                    var trigger = item.WidgetScript;
                    if (trigger == null || !trigger.isActiveAndEnabled || trigger.Settings.Gesture != TriggerGesture.LookAt)
                        continue;
                    if (trigger.LookHit(head, out var hit) && hit.distance < nearest)
                    {
                        nearest = hit.distance;
                        lookedAt = trigger;
                    }
                }
            }

            List<TriggerWidgetBase> matches = null;
            bool usedBrush = false;
            foreach (var item in m_PortalWidgets)
            {
                var trigger = item.WidgetScript;
                if (trigger == null || trigger.Settings.Gesture == TriggerGesture.PointAndClick) continue;
                if (!trigger.isActiveAndEnabled)
                {
                    trigger.ResetContact();
                    continue;
                }
                // Preserve focus between samples so a sustained look only fires once.
                if (trigger.Settings.Gesture == TriggerGesture.LookAt && !checkLookAt) continue;
                bool focused = trigger.Settings.Gesture == TriggerGesture.LookAt ? trigger == lookedAt : trigger == pointed;
                if (!trigger.UpdateGesture(brushHand, wandHand, head.origin, focused)) continue;
                (matches ??= new List<TriggerWidgetBase>()).Add(trigger);
                usedBrush |= brushDown && trigger.BrushInside;
            }
            if (matches != null)
            {
                foreach (var trigger in matches)
                    if (trigger != null) trigger.FireTrigger();
            }
            return usedBrush;
        }

        public bool TryGetNearestPointableWidget(Ray ray, out GrabWidget widget, out RaycastHit hitInfo)
        {
            widget = null;
            hitInfo = default;
            float nearestDistance = float.MaxValue;

            if (!SketchControlsScript.m_Instance.IsViewOnly) { return false; }
            foreach (var elt in m_PortalWidgets)
            {
                GrabWidget candidate = elt.m_WidgetScript;
                if (candidate == null || !candidate.isActiveAndEnabled)
                {
                    continue;
                }

                if (!candidate.DistanceToCollider(ray, out float distance) || distance >= nearestDistance)
                {
                    continue;
                }

                nearestDistance = distance;
                widget = candidate;
                hitInfo = new RaycastHit
                {
                    distance = distance,
                    point = ray.GetPoint(distance),
                    normal = -ray.direction
                };
            }

            return widget != null;
        }

        public void DestroyAllWidgets()
        {
            DestroyWidgetList(m_ModelWidgets);
            DestroyWidgetList(m_EditableModelWidgets);
            DestroyWidgetList(m_LightWidgets);
            DestroyWidgetList(m_PortalWidgets);
            DestroyWidgetList(m_GaussianCaptureWidgets);
            DestroyWidgetList(m_ImageWidgets);
            DestroyWidgetList(m_TextWidgets);
            DestroyWidgetList(m_VideoWidgets);
            DestroyWidgetList(m_SoundClipWidgets);
            DestroyWidgetList(m_StencilWidgets);
            DestroyWidgetList(m_CameraPathWidgets, false);
            m_CreatingCameraPath = false;
            SetCurrentCameraPath_Internal(null);
            App.Switchboard.TriggerAllWidgetsDestroyed();

            void DestroyWidgetList<T>(List<TypedWidgetData<T>> widgetList,
                                      bool hideBeforeDestroy = true) where T : GrabWidget
            {
                while (widgetList.Count > 0)
                {
                    GrabWidget widget = widgetList[0].m_WidgetScript;
                    GameObject obj = widgetList[0].m_WidgetObject;
                    if (hideBeforeDestroy) { widget.Hide(); }
                    widget.OnPreDestroy();
                    UnregisterGrabWidget(obj);
                    Destroy(obj);
                }
            }
        }

        /// Upon return:
        /// - ImageWidgets have at least an icon-sized Texture2D; it will be mutated with
        ///   the fullres texture data some time later.
        /// - ModelWidgets may have a dummy, invisible Model instead of the actual Model they want;
        ///   the Model will be automatically replaced with the loaded Model some time later.
        private bool m_LoadingMedia;

        public IEnumerator<Null> CreateMediaWidgetsFromLoadDataCoroutine()
        {
            if (m_LoadingMedia) { yield break; }
            m_LoadingMedia = true;
            try
            {
                while (HasPendingMediaWidgets)
                {

                    // TODO reduce code duplication with the next two if blocks
                    if (m_LoadingModelBatches.Count > 0)
                    {
                        var (models, source) = m_LoadingModelBatches.Dequeue();
                        OverlayManager.m_Instance.RefuseProgressBarChanges(true);

                        if (App.Config.kModelWidgetsWaitForLoad)
                        {
                            var requests = GetModelLoadRequests(models);
                            // Kick off a bunch of loads...
                            foreach (var request in requests)
                            {
                                if (App.IcosaAssetCatalog.GetAssetLoadState(request.AssetId, request.Format)
                                    != IcosaAssetCatalog.AssetLoadState.Loaded)
                                {
                                    App.IcosaAssetCatalog.RequestModelLoad(request.AssetId, "tiltload", request.Format);
                                }
                            }
                            // ... and wait for them to complete
                            // No widgets have been created yet, so we can't use AreMediaWidgetsStillLoading.
                            bool IsLoading(IcosaAssetCatalog.ModelCacheKey request)
                            {
                                var state = App.IcosaAssetCatalog.GetAssetLoadState(request.AssetId, request.Format);
                                return (state == IcosaAssetCatalog.AssetLoadState.Downloading ||
                                    state == IcosaAssetCatalog.AssetLoadState.Loading);
                            }
                            while (requests.Any(IsLoading))
                            {
                                yield return null;
                            }
                        }

                        for (int i = 0; i < models.Length; i++)
                        {
                            Task createTask = ModelWidget.CreateModelFromSaveData(models[i], source);
                            using (IEnumerator<Null> createCoroutine = createTask.AsIeNull())
                            {
                                while (createCoroutine.MoveNext())
                                {
                                    yield return createCoroutine.Current;
                                }
                            }
                            OverlayManager.m_Instance.UpdateProgress(
                                (float)(i + 1) / models.Length, true);
                        }
                        OverlayManager.m_Instance.RefuseProgressBarChanges(false);

                    }

                    ModelCatalog.m_Instance.PrintMissingModelWarnings();

                    if (m_loadingTiltLights != null)
                    {
                        var lights = m_loadingTiltLights;
                        m_loadingTiltLights = null;
                        foreach (var light in lights)
                        {
                            LightWidget.FromTiltLight(light);
                        }

                    }
                    if (m_loadingTiltImages75 != null)
                    {
                        var images = m_loadingTiltImages75;
                        m_loadingTiltImages75 = null;
                        foreach (TiltImages75 import in images)
                        {
                            // TODO: FromTiltImage should take advantage of being called by a coroutine
                            // so it can avoid calling ReferenceImage.SynchronousLoad()
                            ImageWidget.FromTiltImage(import);
                        }

                    }
                    if (m_loadingTiltVideos != null)
                    {
                        var videos = m_loadingTiltVideos;
                        m_loadingTiltVideos = null;
                        foreach (var video in videos)
                        {
                            VideoWidget.FromTiltVideo(video);
                        }

                    }
                }
            }
            finally { m_LoadingMedia = false; }
            yield break;
        }

        // An empty array is not pending work. Native imports share the loading
        // state but do not run the .tilt coroutine that clears these fields.
        private bool HasPendingMediaWidgets =>
            m_LoadingModelBatches.Count > 0 ||
            m_loadingTiltLights?.Length > 0 ||
            m_loadingTiltImages75?.Length > 0 ||
            m_loadingTiltVideos?.Length > 0;

        /// True while media widgets are queued or being created. Their images
        /// and models may still be loading after widget creation completes.
        public bool CreatingMediaWidgets => m_LoadingMedia || HasPendingMediaWidgets;

        private static bool TryGetGalleryLoadRequest(string assetId, string assetFormat,
            out IcosaAssetCatalog.ModelCacheKey request)
        {
            request = default;
            if (assetId == null) return false;
            var format = VrAssetFormat.Unknown;
            // Missing formats use ordinary selection; unsupported explicit formats never fall back.
            if (assetFormat != null && !Model.TryParseGalleryFormat(assetFormat, out format)) return false;
            request = new IcosaAssetCatalog.ModelCacheKey(assetId, format);
            return true;
        }

        private static HashSet<IcosaAssetCatalog.ModelCacheKey> GetModelLoadRequests(IEnumerable<TiltModels75> models)
        {
            var requests = new HashSet<IcosaAssetCatalog.ModelCacheKey>();
            foreach (var model in models)
            {
                // Embedded VOX widgets restore their payload from the sketch, not the gallery.
                // Widget restoration waits for the native IMM loader, which checks its disk cache.
                // Ordinary preload can download an already cached IMM after restart. Skipping it
                // means a missing IMM starts downloading when restoration reaches its widget.
                if (model.EditableVoxPaths == null &&
                    TryGetGalleryLoadRequest(model.AssetId, model.AssetFormat, out var request) &&
                    request.Format != VrAssetFormat.IMM)
                    requests.Add(request);
            }
            return requests;
        }

        /// Returns true if any widgets are still waiting for their data.
        public bool AreMediaWidgetsStillLoading()
        {
            if (CreatingMediaWidgets) { return true; }
            // Widgets have been created, but some may not have their data yet
            IcosaAssetCatalog pac = App.IcosaAssetCatalog;
            foreach (var gwd in m_ModelWidgets)
            {
                var playback = gwd.WidgetScript.GetComponent<ModelPlaybackController>();
                // Hidden layers retain pending restoration until their controllers can update.
                if (IsWidgetObjectActiveInHierarchy(gwd) && playback != null && playback.IsRestoring) return true;
                var nativeReference = gwd.WidgetScript.GetComponentInChildren<NativeImmReference>();
                if (nativeReference != null && nativeReference.IsLoading) return true;
                Model model = gwd.WidgetScript.Model;
                Model.Location loc = model.GetLocation();
                if (loc.GetLocationType() == Model.Location.Type.IcosaAssetId &&
                    TryGetGalleryLoadRequest(loc.AssetId, model.AssetFormat, out var request))
                {
                    switch (pac.GetAssetLoadState(request.AssetId, request.Format))
                    {
                        case IcosaAssetCatalog.AssetLoadState.Downloading:
                        case IcosaAssetCatalog.AssetLoadState.Loading:
                            return true;
                    }
                }
            }
            return false;
        }

        // Smaller is better. Invalid objects get negative values.
        static float ScoreByAngleAndDistance(GrabWidgetData data)
        {
            if (!data.m_WidgetScript.Showing) { return -1; }
            Transform source = ViewpointScript.Head;
            Transform dest = data.m_WidgetObject.transform;
            Vector3 delta = (dest.position - source.position);
            float dist = delta.magnitude;
            return dist / Vector3.Dot(delta.normalized, source.forward);
        }

        // Simulate a grab and toss. Use for debugging in monoscopic only.
        public void TossNearestWidget()
        {
            var widget = MediaWidgets.Where(w => w.m_WidgetScript.Showing)
                .Select(w => new { score = ScoreByAngleAndDistance(w), widget = w.m_WidgetScript })
                .Where(data => data.score > 0)
                .OrderBy(data => data.score)
                .FirstOrDefault().widget;

            if (widget != null)
            {
                if (widget.Pinned)
                {
                    SketchMemoryScript.m_Instance.PerformAndRecordCommand(new PinWidgetCommand(widget, false));
                }
                // All media widgets record their movements.
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new MoveWidgetCommand(widget, widget.LocalTransform, widget.CustomDimension));
                float speed = (App.METERS_TO_UNITS * SketchControlsScript.m_Instance.m_TossThresholdMeters);
                Vector3 vLinVel = ViewpointScript.Head.forward * speed;
                Vector3 vAngVel = Quaternion.AngleAxis(UnityEngine.Random.Range(0, 360), Vector3.forward)
                    * ViewpointScript.Head.up * 500;
                widget.SetVelocities(vLinVel, vAngVel, widget.transform.position);
            }
            else
            {
                Debug.Log("No media in sketch");
            }
        }

        public List<TypedWidgetData<ImageWidget>> ActiveImageWidgets =>
            m_ImageWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<TextWidget>> ActiveTextWidgets =>
            m_TextWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<LightWidget>> ActiveLightWidgets =>
            m_LightWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<TriggerWidgetBase>> ActivePortalWidgets =>
            m_PortalWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<GaussianCaptureWidgetBase>> ActiveGaussianCaptureWidgets =>
            m_GaussianCaptureWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<EditableModelWidget>> ActiveEditableModelWidgets =>
            m_EditableModelWidgets.Where(IsWidgetObjectActive).ToList();

        public List<TypedWidgetData<ModelWidget>> ActiveModelWidgets =>
            m_ModelWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<VideoWidget>> ActiveVideoWidgets =>
            m_VideoWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<SoundClipWidget>> ActiveSoundClipWidgets =>
            m_SoundClipWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<CameraPathWidget>> ActiveCameraPathWidgets =>
            m_CameraPathWidgets.Where(IsWidgetObjectActive).ToList();
        public List<TypedWidgetData<StencilWidget>> ActiveStencilWidgets =>
            m_StencilWidgets.Where(IsWidgetObjectActive).ToList();

        public int GetActiveWidgetIndex(ImageWidget widget) => ActiveImageWidgets.WithIndex().First(x => x.item.WidgetScript == widget).index;
        public int GetActiveWidgetIndex(ModelWidget widget) => ActiveModelWidgets.WithIndex().First(x => x.item.WidgetScript == widget).index;
        public int GetActiveWidgetIndex(VideoWidget widget) => ActiveVideoWidgets.WithIndex().First(x => x.item.WidgetScript == widget).index;
        public int GetActiveWidgetIndex(CameraPathWidget widget) => ActiveCameraPathWidgets.WithIndex().First(x => x.item.WidgetScript == widget).index;
        public int GetActiveWidgetIndex(StencilWidget widget) => ActiveStencilWidgets.WithIndex().First(x => x.item.WidgetScript == widget).index;

    }
}
