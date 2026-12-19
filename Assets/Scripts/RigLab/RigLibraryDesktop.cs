// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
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
        void DrawBook(Rect window)
        {
            Rect R(float x,float y,float w,float h)=>new Rect(window.x+x,window.y+y,w,h);
            void B(int id,float x,float y,float w,string name,bool selected=false)=>ActionButton(id,R(x,y,w,33),name,selected);
            string T(string a,string b)=>RigText.Pick(a,b);
            for(int i=0;i<9;i++){
                int group=new[]{3,1,2,4,5,6,0,7,8}[i];
                float x=18+(i%5)*73;
                if(Button(R(x,151+37*(i/5),68,32),T(groups[group],zhGroups[group]),category==group,false,12)){
                    if(group>=7)OpenBook();
                    ListGroup(group);
                }
            }
            B(11,310,188,68,T("+ File","＋文件"));
            for(int i=0;i<PageSize;i++){
                var e=Card(i);if(e==null)break;
                var r=R(18+i%3*122,232+i/3*135,115,128);
                bool active=rig.motionId==e.id;
                var thumb=Thumb(e);
                Box(r,active?Light:r.Contains(Event.current.mousePosition)?Raised:Deep,8);
                Box(new Rect(r.x+2,r.y+2,r.width-4,97),Surface,6);
                if(thumb)GUI.DrawTexture(new Rect(r.x+10,r.y+4,94,94),thumb,ScaleMode.ScaleToFit);
                if(stars.Contains(e.id))Label(new Rect(r.x+6,r.y+5,22,21),"★",16,Light);
                if(e.group==6||e.cache?.Length>0)Label(new Rect(r.x+91,r.y+5,22,21),"▶",13,Light);
                var name=e.Name;
                if(name.Length>15)name=name.Substring(0,13)+"…";
                Label(new Rect(r.x+4,r.y+99,r.width-8,28),name,13,active?Dark:Light,active,TextAnchor.MiddleCenter);
                if(GUI.Button(r,GUIContent.none,GUIStyle.none))BookAction(i);
            }
            if(entries.Count==0){
                Label(R(20,289,356,40),category==0?T("Choose a pose and tap the star","选中姿势后，点星号收藏"):category==7?T("Save a pose or a frame here","点击「存当前帧」保存姿势"):T("Add a BVH, VRMA, VPD or GLB","支持 BVH、VRMA、VPD、GLB"),15,Light,false,TextAnchor.MiddleCenter);
                B(11,120,345,156,T("Import motion","导入姿势或动画"));
            }
            B(8,18,506,45,"‹");B(9,159,506,45,"›");
            Label(R(65,506,90,33),(page+1)+" / "+Pages,15,Light,true,TextAnchor.MiddleCenter);
            B(15,212,506,59,Starred?"★":"☆",Starred);B(16,279,506,99,T("Save frame","存当前帧"));
            B(17,18,551,82,PartName,true);B(18,108,551,82,T("Mirror","镜像"),rig.mirror);
            B(19,198,551,86,T("Ground","落地"),rig.ground);B(23,292,551,86,T("Undo","撤销"));
            Label(R(18,592,218,32),CurrentTitle,14,Light,true);
            Label(R(236,592,142,32),$"{rig.cursor:0.00} / {rig.Duration:0.00} s",13,Muted,false,TextAnchor.MiddleRight);
            var rail=R(22,625,352,26);
            Box(new Rect(rail.x,rail.y+11,352,4),Raised,2);
            Box(new Rect(rail.x,rail.y+11,352*Progress,4),Light,2);
            Disc(new Vector2(rail.x+352*Progress,rail.y+13),7,Light);
            var ev=Event.current;
            int cid=GUIUtility.GetControlID(179820,FocusType.Passive);
            if(ev.type==EventType.MouseDown&&ev.button==0&&rail.Contains(ev.mousePosition))GUIUtility.hotControl=cid;
            if(GUIUtility.hotControl==cid&&(ev.type==EventType.MouseDrag||ev.type==EventType.MouseDown||ev.type==EventType.MouseUp)){
                Seek((ev.mousePosition.x-rail.x)/352);
                if(ev.type==EventType.MouseUp)GUIUtility.hotControl=0;
                ev.Use();
            }
            B(25,18,660,52,"-1");B(20,77,660,105,rig.Running?T("Pause","暂停"):T("Play","播放"),rig.Running);
            B(26,189,660,52,"+1");B(21,248,660,130,T("Loop","循环播放"),rig.loop);
            B(28,18,706,98,recognizing?T("Reading…","识别中"):T("Photo","照片识别"),true);
            B(24,122,706,82,T("Clip","自带动画"));B(22,210,706,68,T("Reset","重置"));
            if(Button(R(284,706,94,33),T("Bones","骨骼微调"),false,false)){
                if(rig.Running)rig.Pause();
                showBones=true;bookOpen=false;
            }
            Label(R(18,753,360,26),T("Set body region before selecting a pose.","先选全身、上身、下身或手势，再点缩略图。"),13,Light);
            Label(R(18,780,360,24),T("Scrub to pause. Sketches remember this frame.","拖动时间轴暂停，保存作品时记住当前帧。"),12,Muted);
        }
        void ActionButton(int id,Rect r,string name,bool active){if(Button(r,name,active))BookAction(id);}
    }
}
#endif
