// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;
using System.Collections;
namespace TiltBrush
{
#if RIGLAB_CHECKS
    public sealed partial class RigLab
    {
        static float[] FrameValues(RigModel r){
            return r.joints.SelectMany(j=>{
                var p=j.bone.localPosition;var q=j.bone.localRotation;var s=j.bone.localScale;
                if(q.w<0)q=new Quaternion(-q.x,-q.y,-q.z,-q.w);
                return new[]{p.x,p.y,p.z,q.x,q.y,q.z,q.w,s.x,s.y,s.z};
            }).Concat(new[]{r.cursor}).ToArray();
        }
        static string ValuesFile(RigModel r)=>TestPath("sample-"+r.joints.Count+"-"+(r.cursor==.37f?"paused":"other")+".txt");
        static void RecordFrame(RigModel r)=>File.WriteAllText(ValuesFile(r),JArray.FromObject(FrameValues(r)).ToString());
        void CheckFrame(RigModel r){
            var a=JArray.Parse(File.ReadAllText(ValuesFile(r))).ToObject<float[]>();
            var b=FrameValues(r);
            float d=a.Zip(b,(x,y)=>Mathf.Abs(x-y)).Max();
            Check(!r.Running&&r.framePinned&&a.Length==b.Length&&d<.0001f,"frozen "+r.joints.Count+" joints, delta "+d+" t "+r.cursor);
        }
        IEnumerator VerifyBook()
        {
            yield return new WaitForSecondsRealtime(1);
            if(SketchTest=="--rig-reload-test"){
                Check(SaveLoadScript.m_Instance.Load(new DiskSceneFileInfo(TestPath("frames.tilt")),false,0,out _),"open frames");
                float end=Time.realtimeSinceStartup+24;
                while(rigs.Count<3&&Time.realtimeSinceStartup<end)yield return null;
                yield return new WaitForSecondsRealtime(.5f);
                Check(rigs.Count==3,"all instances restored");
                foreach(var r in rigs)CheckFrame(r);
                yield return new WaitForSecondsRealtime(1.5f);
                OpenBook();
                foreach(var r in rigs)CheckFrame(r);
                Check(rigs.Count(r=>r.libraryMotion!=null&&r.Duration>0)==2,"relinked clip after open");
                Check(stars.Count>0,"favorite persisted");
                Debug.Log("[RigLab] frame reload complete");
                Application.Quit();
                yield break;
            }
            yield return LoadRig(Demo(true));
            if(!open)Toggle();
            showBones=false;bookOpen=true;OpenBook();ListGroup(3);
            Check(BookDir==TestPath(Path.Combine("Sandbox","Media Library","Rig Poses"))&&Directory.Exists(BookDir),"media library pose folder");
            Preset(true);
            OpenBook();
            Check(File.Exists(Path.Combine(BookDir,Path.GetFileNameWithoutExtension(rig.file)+".pose.json"))&&
                !catalog.Any(e=>e.id.EndsWith(".pose.json")),"model presets share folder without duplicate cards");
            rig.WindOn=false;
            Check(rig.human.Valid,"demo humanoid");if(!rig.human.Valid){Application.Quit();yield break;}
            int poses=0,animations=0;
            foreach(var e in catalog.Where(e=>e.group<7)){
                try{
                    var m=Decode(e);
                    if(!Thumb(e)||m.frames.Any(f=>f.Any(q=>!(Mathf.Abs(Quaternion.Dot(q,q)-1)<.001f))))throw new Exception("bad preview or rotation");
                    if(m.Length>0)animations++;else poses++;
                }catch(Exception ex){Check(false,e.id+" "+ex.Message);}
            }
            Check(poses==100&&animations==35,"decoded "+poses+" + "+animations);
            var testPhoto=Path.Combine(ImageFolder,"人物.jpg");
            if(File.Exists(testPhoto)){
                BeginPhoto(testPhoto);while(recognizing)yield return null;
                Check(rig.libraryMotion!=null&&rig.libraryMotion.mapped.Count(v=>v)>=48,"body and two hands");
                Check(Arm(rig).offset.magnitude>10,"photo moved upper arm");
                var cmp=rig.joints.Select(j=>j.bone.localRotation).ToArray();
                yield return Capture("photo");
                SaveCard();
                Choose(Card(0));
                Check(Quaternion.Angle(cmp[rig.human.ids[17]],rig.joints[rig.human.ids[17]].bone.localRotation)<.1f,"finger pose preset");
                var armPose=Arm(rig).bone.localRotation;
                rig.part=3;
                BeginPhoto(Path.Combine(ImageFolder,"victory.jpg"));while(recognizing)yield return null;
                Check(rig.libraryMotion.mapped.Count(v=>v)==15,"single hand tracks fifteen finger bones");
                Check(Quaternion.Angle(armPose,Arm(rig).bone.localRotation)<.05f,"hands retain arm");
                var bent=rig.joints[rig.human.ids[49]].bone;
                Check(Quaternion.Angle(cmp[rig.human.ids[49]],bent.localRotation)>10,"gesture changes finger curl");
                Restore(false);
                Check(Quaternion.Angle(cmp[rig.human.ids[49]],bent.localRotation)<.2f,"undo photo fingers");
                rig.part=0;rig.ResetAll();
                BeginPhoto(Path.Combine(ImageFolder,"pose.jpg"));while(recognizing)yield return null;
                Check(rig.libraryMotion!=null&&rig.libraryMotion.mapped[10],"second photo bends leg");
                yield return Capture("photo-yoga");
                var stored=rig.human.Capture();
                var snapshot=new SketchPose(rig);
                rig.ResetAll();snapshot.RestoreOn(rig);
                var checkPhoto=rig.human.Capture();
                Check(stored.frames[0].Zip(checkPhoto.frames[0],(a,b)=>Mathf.Abs(Quaternion.Dot(a,b))).Min()>.99999f,"photo sketch keeps fingers and body");
                var copy=FrameValues(rig);
                BeginPhoto(Path.Combine(ImageFolder,"no-pose.png"));while(recognizing)yield return null;
                Check(copy.Zip(FrameValues(rig),(a,b)=>Math.Abs(a-b)).Max()<.0001f,"no pose retains previous edits");
                ListGroup(3);
            }
            Choose(Card(0));yield return Capture("book");
            var testArm=Arm(rig).bone.rotation;
            BookAction(18);BookAction(18);
            Check(Quaternion.Angle(testArm,Arm(rig).bone.rotation)<.1f,"double mirror");
            var leg=Leg(rig).offset;
            rig.part=1;ListGroup(1);Choose(Card(1));
            Check(Leg(rig).offset==leg,"upper isolation");
            rig.part=3;
            testArm=Arm(rig).bone.rotation;
            Choose(Card(0));
            Check(Quaternion.Angle(testArm,Arm(rig).bone.rotation)<.1f,"hand isolation");
            rig.part=0;
            foreach(string ext in new[]{"vpd","vrma","bvh"}){
                if(!File.Exists(TestPath("sample."+ext)))continue;
                try{ImportMotion(TestPath("sample."+ext));Check(rig.motionId.EndsWith(ext),"import "+ext);}
                catch(Exception e){Check(false,"import "+ext+" "+e);}
            }
            ListGroup(6);Choose(Card(0));Seek(.37f);
            Check(!rig.Running&&rig.cursor>0,"drag pause");
            BookAction(26);Check(Progress>.37f,"next frame");
            BookAction(25);Check(Mathf.Abs(Progress-.37f)<.001f,"previous frame");
            rig.loop=false;rig.TogglePlayback();rig.Advance(rig.Duration*2);
            Check(!rig.Running&&Progress>.99f,"stop at last sample");
            rig.loop=true;rig.TogglePlayback();rig.Advance(rig.Duration*1.2f);
            Check(rig.Running&&Mathf.Abs(Progress-.2f)<.001f,"loop at end");
            Seek(.37f);
            var before=Arm(rig).bone.rotation;
            SaveCard();Choose(Card(0));Check(Quaternion.Angle(before,Arm(rig).bone.rotation)<.1f,"saved card roundtrip");
            ListGroup(6);Choose(Card(0));Seek(.37f);
            if(!Starred)BookAction(15);
            yield return Capture("motion");
            var first=rig;
            first.WindOn=true;
            first.widget.transform.position-=Eye.transform.right*8;
            var path=System.Environment.GetEnvironmentVariable("RIGLAB_CHECK_MODEL");
            yield return LoadRig(File.Exists(path)?path:Demo(true));
            Check(rig!=first&&rig.human.Valid,"custom humanoid "+rig.joints.Count);
            Debug.Log("[RigLab] slots "+string.Join(",",rig.human.ids.Select(i=>i<0?"-":rig.joints[i].bone.name)));
            if(rig.human.Valid){
                rig.WindOn=false;
                if(File.Exists(testPhoto)){
                    BeginPhoto(testPhoto);while(recognizing)yield return null;
                    Check(rig.libraryMotion!=null&&rig.libraryMotion.mapped.Count(v=>v)>=48,"second rig photo");
                    rig.ResetAll();
                }
                ListGroup(3);Choose(Card(0));
                yield return Capture("custom");
                ListGroup(6);Choose(Card(0));Seek(.37f);
                yield return Capture("custom-motion");
                rig.TogglePlayback();
            }
            yield return LoadRig(Demo(false));
            Check(rig.HasAnimation,"embedded clip");
            rig.WindOn=false;
            rig.Timeline(.15f);
            var foxFrame=FrameValues(rig);
            rig.Timeline(.62f);
            Check(FrameValues(rig).Take(foxFrame.Length-1).Zip(foxFrame,(a,b)=>Math.Abs(a-b)).Max()>.01f,"embedded seek modifies bones");
            yield return new WaitForSecondsRealtime(.4f);
            Check(!first.Running&&rigs[1].Running&&!rig.Running,"pause, play and embedded");
            yield return WriteTestSketch("frames.tilt");
            Debug.Log("[RigLab] pose library complete");
            Application.Quit();
        }
    }
#endif
}
#endif
