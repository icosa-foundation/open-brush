// SPDX-License-Identifier: Apache-2.0
using UnityEngine.Localization;
using System.IO;
using TMPro;
using UnityEngine;

namespace TiltBrush
{

    public sealed partial class RigLab
    {
        internal const BasePanel.PanelType LibraryPanel=(BasePanel.PanelType)20304;
        static GameObject BookQuad(Transform mesh,string title,float x,float y,float width,float height){
            var g=Element(mesh,title,new Vector3(x,y,.043f));
            g.transform.localScale=new Vector3(width,height,.30f);
            g.AddComponent<MeshFilter>().sharedMesh=IconQuad();
            g.AddComponent<MeshRenderer>().sharedMaterial=Flat(Color.white);
            g.AddComponent<BoxCollider>().size=new Vector3(1,1,.07f);
            return g;
        }
        static void MakeLibraryPanel(Transform mesh)
        {
            void ButtonAt(int id,float x,float y,float w,float h){
                BookQuad(mesh,"Library "+id,x,y,w,h).AddComponent<RigCardButton>().slot=id;
            }
            void Row(float y,params int[] row){
                float dx=1.34f/row.Length;
                for(int i=0;i<row.Length;i++)ButtonAt(row[i],(i-(row.Length-1)*.5f)*dx,y,dx-.018f,.137f);
            }
            ButtonAt(6,-.565f,.68f,.20f,.14f);
            ButtonAt(27,-.178f,.68f,.53f,.14f);
            ButtonAt(7,.204f,.68f,.20f,.14f);
            ButtonAt(10,.492f,.68f,.324f,.14f);
            for(int i=0;i<6;i++)ButtonAt(i,(i%3-1)*.312f,.437f-(i/3)*.308f,.294f,.294f);
            ButtonAt(8,-.576f,.285f,.155f,.24f);
            ButtonAt(9,.576f,.285f,.155f,.24f);
            Row(-.112f,17,18,19,15,23);
            if (HasNativePicker) Row(-.276f, 11, 13, 16, 14, 22);
            else Row(-.276f, 13, 16, 14, 22);
            Row(-.44f,24,25,20,26,21);
            var rail=Element(mesh,"Clip timeline",new Vector3(0,-.64f,.04f));
            rail.AddComponent<BoxCollider>().size=new Vector3(1.31f,.158f,.055f);
            rail.AddComponent<RigTimeline>();
        }
        internal void ShowLibrary(Transform source)
        {
            if(!NativePanels){if(!open)Toggle();bookOpen=true;OpenBook();return;}
            var pm=PanelManager.m_Instance;
            if(pm.IsPanelOpen(LibraryPanel)){pm.DismissNonCorePanel(LibraryPanel);return;}
            if(rig==null)FindVrRig();
            OpenBook();
            SketchControlsScript.m_Instance.OpenPanelOfType(LibraryPanel,TrTransform.FromTransform(source));
        }
        static readonly string[] actionKeys =
        {
                "RIGLAB_PREVIOUS_CATEGORY",
                "RIGLAB_NEXT_CATEGORY",
                "RIGLAB_PREVIOUS_PAGE",
                "RIGLAB_NEXT_PAGE",
                "RIGLAB_SWITCH_MODEL",
                "RIGLAB_IMPORT_BVH_VRMA_VPD_GLB",
                "RIGLAB_FAVORITES_TOOLTIP",
                "RIGLAB_SCAN_MEDIA_LIBRARY_RIG_POSES",
                "RIGLAB_MY_POSES",
                "RIGLAB_FAVORITE_SELECTION",
                "RIGLAB_SAVE_CURRENT_FRAME",
                "RIGLAB_APPLY_REGION",
                "RIGLAB_MIRROR",
                "RIGLAB_ALIGN_FEET",
                "RIGLAB_PLAY_PAUSE",
                "RIGLAB_LOOP",
                "RIGLAB_RESET_POSE",
                "RIGLAB_UNDO",
                "RIGLAB_EMBEDDED_ANIMATION",
                "RIGLAB_PREVIOUS_FRAME",
                "RIGLAB_NEXT_FRAME"
        };
        internal Texture2D Face(int id, out string tip, out string caption, out bool chosen)
        {
            chosen = false;
            caption = "";
            if (id < PageSize)
            {
                var entry = Card(id);
                if (entry == null)
                {
                    tip = RigText.Get("RIGLAB_EMPTY");
                    return Texture2D.blackTexture;
                }
                tip = entry.Name + (stars.Contains(entry.id) ? " ★" : "");
                chosen = entry.id == rig?.motionId;
                return Thumb(entry) ?? Texture2D.blackTexture;
            }
            if (id == 27)
            {
                caption = GroupName;
                tip = $"{caption}  {page + 1} / {Pages}";
                return Texture2D.blackTexture;
            }
            tip = RigText.Get(actionKeys[id - 6]);
            caption = id switch
            {
                6 or 8 => "‹",
                7 or 9 => "›",
                10 => RigText.Get("RIGLAB_MODEL"),
                11 => RigText.Get("RIGLAB_IMPORT"),
                13 => RigText.Get("RIGLAB_REFRESH"),
                15 => "★",
                16 => RigText.Get("RIGLAB_SAVE_FRAME"),
                17 => PartName,
                20 => Rolling ? RigText.Get("RIGLAB_PAUSE") : RigText.Get("RIGLAB_PLAY"),
                24 => RigText.Get("RIGLAB_CLIP"),
                25 => "-1",
                26 => "+1",
                _ => tip
            };
            if (id == 10 && rig != null) tip += $" · {Path.GetFileNameWithoutExtension(rig.file)}";
            if (id == 8 || id == 9) tip += $"  {page + 1} / {Pages}";
            if (id == 17) tip += $" · {PartName}";
            chosen = id == 15 && Starred || id == 18 && rig?.mirror == true ||
                     id == 19 && rig?.ground == true || id == 21 && rig?.loop == true;
            return Texture2D.blackTexture;
        }

        internal static TextMeshPro CreateCaption(Transform button)
        {
            // Cancel the non-uniform scale of the button quad so glyphs retain their aspect.
            float aspect = button.localScale.x / button.localScale.y;
            var label = new GameObject("Label", typeof(RectTransform)) { layer = button.gameObject.layer };
            var rect = (RectTransform)label.transform;
            rect.SetParent(button, false);
            rect.localPosition = new Vector3(0, 0, -.06f);
            rect.localScale = new Vector3(.01f / aspect, .01f, .01f);
            rect.sizeDelta = new Vector2(94 * aspect, 88);
            var text = label.AddComponent<TextMeshPro>();
            text.alignment = TextAlignmentOptions.Center;
            text.enableAutoSizing = true;
            text.fontSizeMin = 60;
            text.fontSizeMax = 380;
            text.richText = false;
            return text;
        }
        internal bool Rolling => rig?.Running == true;
        internal string ClockLabel=>rig==null?"":$"{rig.cursor:0.00} / {rig.Duration:0.00} s";
    }
    public sealed class RigOpenBook:BaseButton
    {
        TextMeshPro caption;
        Locale locale;
        protected override void Awake()
        {
            m_AtlasTexture = false;
            m_ButtonTexture = Texture2D.blackTexture;
            caption = RigLab.CreateCaption(transform);
            RefreshLabel();
            base.Awake();
        }
        void RefreshLabel()
        {
            locale = RigText.Locale;
            caption.text = RigText.Get("RIGLAB_POSES");
            m_DescriptionText = RigText.Get("RIGLAB_POSE_LIBRARY_TOOLTIP");
        }
        void LateUpdate()
        {
            if (locale == RigText.Locale) return;
            RefreshLabel();
            SetDescriptionText(m_DescriptionText);
        }
        protected override void OnButtonPressed(){RigLab.Instance.ShowLibrary(transform);}
    }
    public sealed class RigCardButton:BaseButton
    {
        public int slot;
        int revision=-1; bool rolling;
        Locale locale;
        TextMeshPro caption;
        protected override void Awake(){
            m_AtlasTexture=false;m_ButtonTexture=Texture2D.blackTexture;m_DescriptionText=RigText.Get("RIGLAB_POSE_LIBRARY");base.Awake();
        }
        protected override void OnButtonPressed(){RigLab.Instance.BookAction(slot==27?12:slot);}
        void LateUpdate(){
            var lab=RigLab.Instance;
            if(!lab||revision==lab.revision&&locale==RigText.Locale&&rolling==lab.Rolling)return;
            revision=lab.revision;locale=RigText.Locale;rolling=lab.Rolling;
            var tex=lab.Face(slot,out var label,out var text,out var selected);
            if (slot >= RigLab.PageSize)
            {
                if (!caption) caption = RigLab.CreateCaption(transform);
                caption.text = text;
            }
            SetButtonTexture(tex);SetDescriptionText(label);SetButtonSelected(selected);
        }
    }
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
        public override void ButtonPressed(RaycastHit hit){ButtonHeld(hit);}
        public override void ButtonHeld(RaycastHit hit){RigLab.Instance.Seek(Mathf.Clamp01(transform.InverseTransformPoint(hit.point).x/1.2f+.5f));}
        public override void ButtonReleased(){}
        public override void ResetState(){LostFocus();}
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
