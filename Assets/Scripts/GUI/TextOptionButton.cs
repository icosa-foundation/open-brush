using TMPro;
using UnityEngine;
namespace TiltBrush
{
    public class TextOptionButton : OptionButton
    {
        public GameObject m_Highlight;
        public string m_ButtonLabel;
        public Color m_ColorSelected;
        public Color m_ColorDeselected;

        public string ButtonLabel
        {
            get => m_ButtonLabel;
            set
            {
                m_ButtonLabel = value;
                SetTextLabel();
            }
        }


        protected override void Awake()
        {
            base.Awake();
            SetTextLabel();
            SetButtonSelected(false);
        }

        public override void UpdateVisuals()
        {
            bool wasActive = m_ToggleActive;
            base.UpdateVisuals();
            if (m_ToggleButton && wasActive != m_ToggleActive)
            {
                SetTextLabel();
            }
        }

        [ContextMenu("Set Text Label")]
        private void SetTextLabel()
        {
            GetComponentInChildren<TextMeshPro>().text = m_ToggleButton
                ? $"{m_ButtonLabel}: {(m_ToggleActive ? "On" : "Off")}"
                : m_ButtonLabel;
        }

        public override void SetButtonSelected(bool bSelected)
        {
            base.SetButtonSelected(bSelected);
            m_Highlight.SetActive(bSelected);
            var color = bSelected ? m_ColorSelected : m_ColorDeselected;
            m_Highlight.GetComponent<MeshRenderer>().material.color = color;
        }
    }
}
