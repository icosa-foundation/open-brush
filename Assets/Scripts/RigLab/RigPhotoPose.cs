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
    internal sealed partial class HumanRig
    {
        // Model-specific joint directions, expressed in the same right-handed body
        // coordinates as MotionData. Use the bind pose, never the last edited pose.
        readonly Vector3[] reference=new Vector3[Anatomy.Count];
        void ReadReference(Vector3[] p){
            for(int i=0;i<ids.Length;i++)if(ids[i]>=0){
                var v=Quaternion.Inverse(basis)*(p[ids[i]]-p[ids[0]]);
                reference[i]=new Vector3(v.x,v.y,-v.z);
            }
        }
        sealed class Points
        {
            readonly Vector3[] xyz;
            readonly bool[] usable;
            internal Vector3 this[int i]=>xyz[i];
            internal bool Has(params int[] keys)=>keys.All(i=>usable[i]);
            internal Points(JToken token,int n){
                xyz=new Vector3[n];usable=new bool[n];
                if(!(token is JArray a)||a.Count!=n)return;
                for(int i=0;i<n;i++){
                    var p=a[i].ToObject<float[]>();
                    if(p.Length<4||!p.All(f=>!float.IsNaN(f)&&!float.IsInfinity(f)))continue;
                    xyz[i]=new Vector3(p[0],p[1],p[2]);
                    usable[i]=p[3]>=(n==33?.44f:.1f);
                }
            }
        }
        // Map a bone direction plus a secondary axis (bend or palm plane) without
        // assuming any particular local bone axis or Euler order.
        static Quaternion Aim(Vector3 rest,Vector3 aim,Quaternion inherited){
            if(rest.sqrMagnitude<1e-12f||aim.sqrMagnitude<1e-10f)return inherited;
            return (Quaternion.FromToRotation(inherited*rest,aim)*inherited).normalized;
        }
        static Quaternion Orient(Vector3 rest,Vector3 side,Vector3 aim,Vector3 roll,Quaternion inherited){
            var q=Aim(rest,aim,inherited);
            var a=Vector3.ProjectOnPlane(q*side.normalized,aim);
            var b=Vector3.ProjectOnPlane(roll.normalized,aim);
            if(a.sqrMagnitude<.002f||b.sqrMagnitude<.002f)return q;
            return (Quaternion.AngleAxis(Vector3.SignedAngle(a,b,aim),aim)*q).normalized;
        }
        // Two-link IK preserves the target bone lengths. The photo supplies
        // relative reach and the pole (the side on which the joint bends).
        void SolveLimb(int start,ref Vector3 upper,ref Vector3 lower,float? targetY=null)
        {
            if(ids[start]<0||ids[start+1]<0||ids[start+2]<0)return;
            float a=(reference[start+1]-reference[start]).magnitude;
            float b=(reference[start+2]-reference[start+1]).magnitude;
            float span=upper.magnitude+lower.magnitude;
            if(a<1e-6f||b<1e-6f||span<1e-5f)return;
            Vector3 end=(upper+lower)*((a+b)/span);
            if(targetY.HasValue){
                // Keep the measured knee bend when levelling two planted feet.
                float reach=end.magnitude;
                float y=Mathf.Clamp(targetY.Value,-(a+b),a+b);
                var horizontal=new Vector3(end.x,0,end.z);
                if(horizontal.magnitude>reach*.3f&&Mathf.Abs(y)<reach){
                    end=horizontal.normalized*Mathf.Sqrt(Mathf.Max(0,reach*reach-y*y));
                }
                end.y=y;
            }
            if(end.sqrMagnitude<1e-12f)return;
            float d=Mathf.Clamp(end.magnitude,Mathf.Max(Mathf.Abs(a-b),(a+b)*.001f),a+b);
            var forward=end.normalized;
            var pole=Vector3.ProjectOnPlane(upper,forward);
            if(pole.sqrMagnitude<1e-9f)return;
            float along=(a*a-b*b+d*d)/(2*d);
            upper=forward*along+pole.normalized*Mathf.Sqrt(Mathf.Max(0,a*a-along*along));
            lower=forward*d-upper;
        }
        internal MotionData Photo(JObject data,out int hands,out bool body)
        {
            var p=new Points(data["body"],33);
            var active=new bool[Anatomy.Count];
            var clip=new MotionData(1,0,active);
            var row=clip.frames[0]=Enumerable.Repeat(Quaternion.identity,ids.Length).ToArray();

            void Set(int i,Quaternion q){
                if(ids[i]<0)return;
                active[i]=true;
                row[i]=(q*Anatomy.FlipZ(adjust[i])).normalized;
            }
            var up=Vector3.up;
            var x=Vector3.right;
            var z=Vector3.forward;
            body=p.Has(11,12);
            hands=0;
            var torso=Quaternion.identity;
            var hips=Quaternion.identity;
            if(body){
                var across=p[11]-p[12];
                var vertical=p.Has(23,24)?(p[11]+p[12]-p[23]-p[24])*.5f:up;
                torso=Orient(up,x,vertical,across,Quaternion.identity);
                if(p.Has(23,24)){
                    hips=Orient(x,up,p[23]-p[24],vertical,Quaternion.identity);
                    Set(0,hips);
                }
                Set(1,Quaternion.Slerp(hips,torso,.44f));
                Set(2,ids[3]<0?torso:Quaternion.Slerp(hips,torso,.78f));
                Set(3,torso);
                if(p.Has(0,7,8)){
                    var face=p[0]-(p[7]+p[8])*.5f;
                    // Ear centres usually sit a little above the nose tip.
                    face+=torso*up*.022f;
                    var ears=p[7]-p[8];
                    var head=Orient(x,z,ears,face,torso);
                    head=Quaternion.RotateTowards(torso,head,85);
                    Set(4,Quaternion.Slerp(torso,head,.38f));Set(5,head);
                }
            }
            float? ankleHeight=null;
            if(body&&r.ground&&p.Has(23,24,25,26,27,28,29,30,31,32)
                &&ids[11]>=0&&ids[12]>=0&&ids[34]>=0&&ids[35]>=0&&
                Mathf.Abs(p[29].y-p[30].y)<.065f&&Mathf.Abs(p[31].y-p[32].y)<.065f){
                float FootY(int k,int a){
                    var len=Vector3.Distance(reference[k],reference[k+1])+Vector3.Distance(reference[k+1],reference[k+2]);
                    float src=Vector3.Distance(p[a],p[a+2])+Vector3.Distance(p[a+2],p[a+4]);
                    return (hips*reference[k]).y+len*(p[a+4]-p[a]).y/Mathf.Max(.001f,src);
                }
                ankleHeight=(FootY(10,23)+FootY(33,24))*.5f;
            }
            for(int s=0;s<2;s++){
                int start=s==0?6:29,arm=start+1,fore=start+2,wrist=start+3,thigh=start+4;
                var palm=new Points(data[s==0?"left":"right"],21);
                bool seen=palm.Has(0,5,9,17);
                var armQ=torso;
                var aim=p[13+s]-p[11+s];
                var elbow=p[15+s]-p[13+s];
                if(p.Has(11+s,13+s,15+s))SolveLimb(arm,ref aim,ref elbow);
                if(body&&p.Has(11+s,13+s)&&ids[fore]>=0){
                    var rest=reference[fore]-reference[arm];
                    var clavicle=torso;
                    if(ids[start]>=0){
                        var lift=Quaternion.FromToRotation(torso*rest,aim);
                        clavicle=Quaternion.Slerp(Quaternion.identity,lift,.11f)*torso;
                        Set(start,clavicle);
                    }
                    armQ=Aim(rest,aim,clavicle);
                    if(p.Has(15+s)){
                        var bend=Vector3.ProjectOnPlane(elbow.normalized,aim);
                        // The inside of the elbow of a T-pose faces forward.
                        var solved=Orient(rest,z,aim,elbow,clavicle);
                        armQ=Quaternion.Slerp(armQ,solved,Mathf.InverseLerp(.16f,.58f,bend.magnitude));
                    }
                    Set(arm,armQ);
                }
                var foreQ=armQ;
                if(body&&p.Has(13+s,15+s)&&ids[fore]>=0&&ids[wrist]>=0){
                    var rest=reference[wrist]-reference[fore];
                    foreQ=Aim(rest,elbow,armQ);
                    if(seen&&ids[start+11]>=0&&ids[start+20]>=0){
                        var twist=Orient(rest,reference[start+11]-reference[start+20],elbow,palm[5]-palm[17],armQ);
                        foreQ=Quaternion.Slerp(foreQ,twist,.7f);
                    }
                    Set(fore,foreQ);
                }
                if(seen&&ids[wrist]>=0){
                    int mid=start+14,index=start+11,little=start+20;
                    Vector3 finger=ids[mid]>=0?reference[mid]-reference[wrist]:(s==0?x:-x);
                    Vector3 across=ids[index]>=0&&ids[little]>=0?reference[index]-reference[little]:z;
                    var hand=Orient(finger,across,palm[9]-palm[0],palm[5]-palm[17],foreQ);
                    // A hand-only image contains no reference for the arm. Use its
                    // relative finger angles, preserving the model's wrist direction.
                    if(body&&active[fore])Set(wrist,hand);
                    var handSpace=active[wrist]?Quaternion.identity:Quaternion.Inverse(hand);
                    int mapped=0;
                    for(int digit=0;digit<5;digit++){
                        var parent=handSpace*hand;
                        for(int k=0;k<3;k++){
                            int slot=start+8+digit*3+k,mp=1+digit*4+k;
                            if(ids[slot]<0||!palm.Has(mp,mp+1))continue;
                            var axis=k<2&&ids[slot+1]>=0?reference[slot+1]-reference[slot]:
                                k>0&&ids[slot-1]>=0?reference[slot]-reference[slot-1]:finger;
                            var direction=handSpace*(palm[mp+1]-palm[mp]);
                            var q=Aim(axis,direction,parent);
                            if(k>0)q=Quaternion.RotateTowards(parent,q,k==1?112:88);
                            Set(slot,q);parent=q;mapped++;
                        }
                    }
                    if(mapped>0)hands++;
                }else if(active[fore]&&p.Has(15+s,17+s,19+s)&&ids[wrist]>=0){
                    var finger=ids[start+14]>=0?reference[start+14]-reference[wrist]:(s==0?x:-x);
                    Set(wrist,Aim(finger,(p[17+s]+p[19+s])*.5f-p[15+s],foreQ));
                }
                if(!body||!p.Has(23+s,25+s)||ids[thigh+1]<0)continue;
                var upper=p[25+s]-p[23+s];
                var lower=p[27+s]-p[25+s];
                if(p.Has(27+s))SolveLimb(thigh,ref upper,ref lower,ankleHeight-(hips*reference[thigh]).y);
                var axisLeg=reference[thigh+1]-reference[thigh];
                var leg=Aim(axisLeg,upper,hips);
                if(p.Has(27+s)){
                    float bend=Vector3.ProjectOnPlane(lower.normalized,upper).magnitude;
                    leg=Quaternion.Slerp(leg,Orient(axisLeg,-z,upper,lower,hips),Mathf.InverseLerp(.25f,.65f,bend));
                    if(ids[thigh+2]>=0)Set(thigh+1,Aim(reference[thigh+2]-reference[thigh+1],lower,leg));
                    if(p.Has(29+s,31+s)){
                        var dir=p[31+s]-p[29+s];
                        if(ankleHeight.HasValue)dir.y=0;
                        Set(thigh+2,Orient(z,up,dir,up,hips));
                    }
                }
                Set(thigh,leg);
            }
            // Missing slots inherit their parent for re-basing partial poses.
            for(int i=1;i<row.Length;i++)if(!active[i])row[i]=row[Anatomy.Parent(i)];
            foreach(int wrist in new[]{9,32})
                if(!active[wrist]&&Enumerable.Range(wrist+5,15).Any(i=>active[i]))
                    row[wrist]=Anatomy.FlipZ(adjust[wrist]);
            return clip;
        }
    }
}
#endif
