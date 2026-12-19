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

    internal sealed partial class RigModel
    {
        internal MotionData libraryMotion;
        internal string motionId;
        internal bool rolling,loop=true,mirror,ground=true;
        internal int part;
        internal float cursor;
        internal bool Running=>Playing||rolling;
        internal float Duration
        {
            get {
                if(libraryMotion!=null)return libraryMotion.Length;
                if(motionId!=null)return 0;
                float length=0;
                foreach(var a in clips)if(a&&a.clip)length=Mathf.Max(length,a.clip.length);
                return length;
            }
        }
        internal void SampleLibrary()
        {
            human.Apply(libraryMotion,cursor,part,mirror,ground);
            framePinned=libraryMotion.Length>0;
        }
        internal void Timeline(float value)
        {
            float seconds=Mathf.Clamp01(value)*Duration;
            if(libraryMotion!=null){
                if(Playing)Pause();
                cursor=seconds;rolling=false;
                SampleLibrary();
                ResetMotion();
            }
            else if(HasAnimation){
                if(!Playing)Play();
                cursor=seconds;
                SampleEmbedded();
                Pause();
            }
        }
        internal void TogglePlayback()
        {
            if(Running){Pause();return;}
            if(Duration<=0)return;
            if(cursor>=Duration-.00001f)cursor=0;
            if(libraryMotion!=null)rolling=true;
            else Play();
        }
        void SampleEmbedded()
        {
            foreach(var a in clips){
                if(!a||!a.clip)continue;
                var state=a[a.clip.name]??a.Cast<AnimationState>().FirstOrDefault();
                if(state==null)continue;
                state.enabled=true;state.speed=0;state.weight=1;state.wrapMode=WrapMode.ClampForever;
                state.time=Mathf.Min(cursor,state.length);
                a.Sample();
            }
        }
        internal void Advance(float delta)
        {
            if(!Running)return;
            var len=Duration;
            if(len<=0)return;
            cursor+=delta;
            bool finish=cursor>=len&&!loop;
            if(cursor>=len)cursor=loop?cursor%len:len;
            if(rolling)SampleLibrary();
            else SampleEmbedded();
            if(finish)Pause();
        }
        internal void FreezeNative()
        {
            foreach(var j in joints){
                if(!j.bone)continue;
                var q=j.mount?Quaternion.Inverse(j.mount.rotation)*j.bone.rotation:j.bone.localRotation;
                if(j.mount)j.mountPosition=j.mount.InverseTransformPoint(j.bone.position);
                var v=(Quaternion.Inverse(j.rest)*q).eulerAngles;
                j.offset=new Vector3(Mathf.DeltaAngle(0,v.x),Mathf.DeltaAngle(0,v.y),Mathf.DeltaAngle(0,v.z));
            }
            framePinned=true;
        }
        internal Vector3[] basePositions;
        internal Vector3[] baseScales;
        internal void ResetAll()
        {
            Pause();
            rolling=framePinned=false;cursor=0;motionId=null;libraryMotion=null;mirror=false;
            for(int i=0;i<joints.Count;i++){
                var j=joints[i];
                j.offset=Vector3.zero;
                if(j.mount)j.mountPosition=basePositions[i];
                else j.bone.localPosition=basePositions[i];
                j.bone.localScale=baseScales[i];
            }
            ResetMotion();
        }
    }
}
#endif
