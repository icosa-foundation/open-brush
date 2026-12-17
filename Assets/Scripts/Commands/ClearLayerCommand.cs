using System.Linq;

namespace TiltBrush
{
    public class ClearLayerCommand : BaseCommand
    {
        private CanvasScript m_Layer;
        internal CanvasScript TargetCanvas => m_Layer;
        private Stroke[] m_Strokes;
        private GrabWidget[] m_Widgets;

        public ClearLayerCommand(int layerIndex, BaseCommand parent = null) : base(parent)
        {
            m_Layer = App.Scene.GetCanvasByLayerIndex(layerIndex);
            Init();
        }

        public ClearLayerCommand(CanvasScript canvas)
        {
            m_Layer = canvas;
            Init();
        }

        private void Init()
        {
            // A drawing may contain both solitary brushes and batches. Retain strokes
            // because editing a hidden stroke can replace its batch before Undo.
            m_Strokes = SketchMemoryScript.m_Instance.GetAllActiveStrokes(m_Layer).ToArray();
            // A hidden track disables its canvas. Clear the drawing's own widgets
            // while leaving individually hidden widgets in their Undo state.
            m_Widgets = m_Layer.GetComponentsInChildren<GrabWidget>(true)
                .Where(widget => widget.gameObject.activeSelf).ToArray();
        }

        private void SetStrokesHidden(bool hidden)
        {
            foreach (var stroke in m_Strokes)
            {
                if (stroke.m_Type != Stroke.Type.NotCreated && stroke.Canvas == m_Layer &&
                    stroke.IsGeometryEnabled == hidden)
                {
                    stroke.Hide(hidden);
                }
            }
        }

        public override bool NeedsSave { get { return true; } }

        protected override void OnRedo()
        {
            AudioManager.m_Instance.PlayRedoSound(m_Layer.transform.position);
            SetStrokesHidden(true);

            foreach (var widget in m_Widgets)
            {
                widget.Hide();
            }
        }

        protected override void OnUndo()
        {
            AudioManager.m_Instance.PlayUndoSound(m_Layer.transform.position);
            SetStrokesHidden(false);

            foreach (var widget in m_Widgets)
            {
                widget.RestoreFromToss();
                widget.gameObject.SetActive(true);
            }
        }
    }
}
