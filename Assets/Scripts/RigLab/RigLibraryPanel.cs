// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace TiltBrush
{

    public sealed partial class RigLab
    {
        internal const BasePanel.PanelType LibraryPanel=(BasePanel.PanelType)20304;
        static readonly Dictionary<int,Texture2D> wordIcons=new Dictionary<int,Texture2D>();
        internal static Texture2D Word(int index)
        {
            int id=index*2+(RigText.Chinese?1:0);
            if(wordIcons.TryGetValue(id,out var found)&&found)return found;
            string path;
            try { path = RigAsset("BookLabels.bytes"); }
            catch (Exception e)
            {
                Debug.LogWarning($"[RigLab] Cannot load pose labels: {e.Message}");
                return MakeIcon();
            }
            if(!File.Exists(path))return MakeIcon();
            using var f=new BinaryReader(File.OpenRead(path));
            for(int i=0;i<id;i++){int skip=f.ReadInt32();f.BaseStream.Position+=skip;}
            var t=new Texture2D(2,2,TextureFormat.RGBA32,true){wrapMode=TextureWrapMode.Clamp};
            t.LoadImage(f.ReadBytes(f.ReadInt32()),true);
            return wordIcons[id]=t;
        }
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
#if (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
            if (PhotoAvailable) Row(-.276f, 28, 11, 13, 16, 14, 22);
            else Row(-.276f, 11, 13, 16, 14, 22);
#else
            Row(-.276f, 13, 16, 14, 22);
#endif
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
        internal Texture2D Face(int id,out string tip,out bool chosen){
            chosen=false;
            if(id<6){
                var e=Card(id);
                if(e==null){tip=RigText.Pick("Empty","空位");return Word(34);}
                tip=e.Name+(stars.Contains(e.id)?" ★":"");
                chosen=e.id==rig?.motionId;
                return Thumb(e)??Word(34);
            }
            if(id==28){
                tip=RigText.Pick("Photo pose · Local JPG / PNG","照片识别 · 本地 JPG / PNG");
                chosen=category==Photos||recognizing;
                return Word(recognizing?39:36);
            }
            if(category==Photos&&id==11){tip=RigText.Pick("Browse on PC","电脑选图");return Word(38);}
            if(id==27){tip=GroupName+"  "+(page+1)+" / "+Pages;return Word(category==Photos?37:25+category);}
            int key=id-6;
            string[] en={"Previous category","Next category","Previous page","Next page","Switch model","Import BVH / VRMA / VPD / GLB","Favorites","Scan Media Library / Rig Poses","My poses","Favorite selection","Save current frame","Apply region","Mirror","Align feet","Play / pause","Loop","Reset pose","Undo","Embedded animation","Previous frame","Next frame"};
            string[] zh={"上一分类","下一分类","上一页","下一页","切换模型","导入 BVH / VRMA / VPD / GLB","收藏夹","刷新 Media Library / Rig Poses","我的姿势","收藏当前姿势","保存当前帧","套用范围","左右镜像","脚底落地","播放或暂停","循环播放","姿势复位","撤销","模型自带动画","上一帧","下一帧"};
            tip=RigText.Pick(en[key],zh[key]);
            if(id==10&&rig!=null)tip+=" · "+Path.GetFileNameWithoutExtension(rig.file);
            if(id==8||id==9)tip+="  "+(page+1)+" / "+Pages;
            if(id==17){tip+=" · "+PartName;if(rig!=null&&rig.part>0)key=21+rig.part;}
            if(id==20&&rig?.Running==true)key=21;
            chosen=id==15&&Starred||id==18&&rig?.mirror==true||id==19&&rig?.ground==true||id==21&&rig?.loop==true;
            return Word(key);
        }
        internal bool Rolling=>rig?.Running==true;
        internal string ClockLabel=>rig==null?"":$"{rig.cursor:0.00} / {rig.Duration:0.00} s";
    }
    public sealed class RigOpenBook:BaseButton
    {
        protected override void Awake(){
            m_AtlasTexture=false;m_ButtonTexture=RigLab.Word(35);m_DescriptionText=RigText.Pick("Pose library","姿势与动作库");base.Awake();
        }
        protected override void OnButtonPressed(){RigLab.Instance.ShowLibrary(transform);}
    }
    public sealed class RigCardButton:BaseButton
    {
        public int slot;
        int revision=-1;bool zh,rolling;
        protected override void Awake(){
            m_AtlasTexture=false;m_ButtonTexture=Texture2D.blackTexture;m_DescriptionText=RigText.Pick("Pose library","姿势库");base.Awake();
        }
        protected override void OnButtonPressed(){RigLab.Instance.BookAction(slot==27?12:slot);}
        void LateUpdate(){
            var lab=RigLab.Instance;
            if(!lab||revision==lab.revision&&zh==RigText.Chinese&&rolling==lab.Rolling)return;
            revision=lab.revision;zh=RigText.Chinese;rolling=lab.Rolling;
            var tex=lab.Face(slot,out var label,out var selected);
            SetButtonTexture(tex);SetDescriptionText(label);SetButtonSelected(selected);
        }
    }
    public sealed class RigTimeline:UIComponent
    {
        RigLines lines,knob;
        protected override void Awake(){
            m_DescriptionText=RigText.Pick("Scrub to pause","拖动定位并暂停");m_HoldFocus=true;base.Awake();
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
        float position=-1;
        void LateUpdate(){
            var lab=RigLab.Instance;if(!lab)return;
            knob.obj.transform.localPosition=Vector3.right*((lab.Progress-.5f)*1.2f);
            if(Time.unscaledTime-last>.16f&&(revision!=lab.revision||position!=lab.Progress)){
                last=Time.unscaledTime;
                revision=lab.revision;position=lab.Progress;
                SetDescriptionText(lab.CurrentTitle,lab.ClockLabel);
            }
        }
    }
}
