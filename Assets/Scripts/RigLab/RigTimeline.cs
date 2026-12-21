// SPDX-License-Identifier: Apache-2.0
using UnityEngine.Localization;
using System.IO;
using TMPro;
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigTimeline:UIComponent
    {
        RigLines lines,knob;
        protected override void Awake(){
            m_DescriptionText=RigText.Get("RIGLAB_SCRUB_TO_PAUSE");m_HoldFocus=true;base.Awake();
            lines=new RigLines(transform,"Timeline",Color.gray);
            knob=new RigLines(transform,"Frame",Color.white);
            lines.Tube(new Vector3(-.60f,0,-.026f),new Vector3(.60f,0,-.026f),.009f);
            lines.Flush();knob.Dot(new Vector3(0,0,-.035f),.032f);knob.Flush();
        }
        public override void GainFocus(){SetDescriptionActive(true);}
        public override void LostFocus(){SetDescriptionActive(false);}
        public override void ButtonPressed(RaycastHit hit)
        {
            RigLab.Instance.BeginControlEdit(this);
            ButtonHeld(hit);
        }
        public override void ButtonHeld(RaycastHit hit){RigLab.Instance.Seek(Mathf.Clamp01(transform.InverseTransformPoint(hit.point).x/1.2f+.5f));}
        public override void ButtonReleased()
        {
            if (RigLab.Instance) RigLab.Instance.EndControlEdit(this);
        }
        protected override void OnDisable()
        {
            ButtonReleased();
            base.OnDisable();
        }
        public override void ResetState(){ButtonReleased(); LostFocus();}
        float last=-1;
        int revision=-1;
        Locale locale;
        float position=-1;
        void LateUpdate(){
            var lab=RigLab.Instance;if(!lab)return;
            knob.obj.transform.localPosition=Vector3.right*((lab.Progress-.5f)*1.2f);
            if(Time.unscaledTime-last>.16f&&(revision!=lab.revision||position!=lab.Progress||locale!=RigText.Locale)){
                last=Time.unscaledTime;
                locale=RigText.Locale;
                revision=lab.revision;position=lab.Progress;
                SetDescriptionText(lab.CurrentTitle,lab.ClockLabel);
            }
        }
    }
}
