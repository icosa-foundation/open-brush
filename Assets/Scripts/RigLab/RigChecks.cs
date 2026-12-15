// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN && RIGLAB_CHECKS
using System;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
namespace TiltBrush
{
    public sealed partial class RigLab
    {
        void Check(bool pass, string label)
        {
            Debug.Log("[RigLab] " + (pass ? "PASS " : "FAIL ") + label);
        }
        static Vector3[] Skin(RigModel r)
        {
            var mesh = new Mesh();
            var values = new System.Collections.Generic.List<Vector3>();
            foreach (var skin in r.skins)
            {
                skin.BakeMesh(mesh);
                values.AddRange(mesh.vertices);
            }
            Destroy(mesh);
            return values.ToArray();
        }
        IEnumerator Capture(string name)
        {
            yield return new WaitForSecondsRealtime(1);
            yield return new WaitForEndOfFrame();
            var tex = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            tex.Apply();
            string output = Path.Combine(Path.GetDirectoryName(Application.consoleLogPath), "lab-" + name);
            File.WriteAllBytes(output + ".png", tex.EncodeToPNG());
            Destroy(tex);
        }
        IEnumerator Verify()
        {
            yield return new WaitForSecondsRealtime(2);
            var panelManager = PanelManager.m_Instance;
            panelManager.OpenPanel(BasePanel.PanelType.Labs, TrTransform.TRS(Eye.transform.position + Eye.transform.forward * 4 + Eye.transform.right * 1.25f, Eye.transform.rotation, 1), true);
            yield return Capture("labs");
            var button = Resources.FindObjectsOfTypeAll<RigLabButton>().FirstOrDefault();
            Check(button != null, "Labs");
            if (button)
                Debug.Log("[RigLab] Labs shader=" + button.GetComponent<MeshRenderer>().sharedMaterial.shader.name + " texture=" + button.GetComponent<MeshRenderer>().sharedMaterial.mainTexture + " at " + button.transform.position);
            if (button && button.isActiveAndEnabled)
            {
                button.ButtonPressed(default);
                button.ButtonReleased();
            }
            Check(open, "Labs button opens popup");
            Check(System.Runtime.InteropServices.Marshal.SizeOf(typeof(FileDialog)) == 152, "Windows x64 file dialog layout");
            if (!open)
                Toggle();
            panelManager.HidePanel(BasePanel.PanelType.Labs);
            yield return Capture("empty");
            foreach (bool human in new[] { true, false })
            {
                yield return LoadRig(Demo(human));
                Check(rig != null && rig.Live, "model loaded " + human);
                if (rig == null)
                    continue;
                var r = rig;
                Check(human ? r.HasMetadata && r.joints.Count > 100 : !r.HasMetadata && r.joints.Count(j => j.dynamic) == 3, "automatic dynamic bones");
                r.Chain(r.Selected, false);
                Check(!r.Current.dynamic && !r.joints.Any(j => j.parent == r.Selected && j.dynamic), "disable chain");
                foreach (var j in r.joints)
                    j.dynamic = j.auto;
                Remember();
                r.Current.offset = new Vector3(12, 22, 31);
                Restore(false);
                Check(r.Current.offset == Vector3.zero, "pose undo");
                Restore(true);
                Check(r.Current.offset.x == 12, "pose redo");
                Restore(false);
                r.WindOn = false;
                r.Step(.016f, 0);
                yield return new WaitForSecondsRealtime(.5f);
                var child = r.joints.First(j => j.parent >= 0 && j.bone.localPosition.sqrMagnitude > 1e-6f &&
                    (human ? j.label.Contains("LowerArm") : j.label.Contains("Tail02")));
                var parent = r.joints[child.parent];
                var before = child.bone.position;
                var len = Vector3.Distance(before, parent.bone.position);
                var loc = child.bone.localPosition;
                var original = Skin(r);
                parent.offset = new Vector3(25, 30, 20);
                r.Step(.016f, 0);
                int count = Skin(r).Where((v, i) => (v - original[i]).sqrMagnitude > 1e-8f).Count();
                Check(count > 0, "deformed vertices=" + count);
                Check(Vector3.Distance(before, child.bone.position) > .0001f && Vector3.Distance(loc, child.bone.localPosition) < .0001f &&
                    Mathf.Abs(len - Vector3.Distance(child.bone.position, parent.bone.position)) < .00025f, "FK length and follow");
                parent.offset = Vector3.zero;
                r.ResetMotion();
                Check(Vector3.Distance(before, child.bone.position) < .00025f, "rest pose");
                r.WindOn = true;
                r.Collision = false;
                r.Direction = Vector3.right;
                for (int k = 0; k < 120; k++)
                    r.Step(.016f, k * .016f);
                var right = r.Current.bone.localRotation;
                r.Direction = Vector3.left;
                for (int k = 0; k < 120; k++)
                    r.Step(.016f, k * .016f);
                float angle = Quaternion.Angle(right, r.Current.bone.localRotation);
                Debug.Log("[RigLab] " + r.Current.label + " dir1=" + right.ToString("F5") + " dir2=" + r.Current.bone.localRotation.ToString("F5") + " tail=" + r.Current.localTail + " tip=" + r.Current.tip + " dyn=" + r.Current.dynamic + " primed=" + r.Current.primed);
                Check(angle > 1 && r.Hits == 0, "reverse wind, collision off " + angle);
                r.Collision = true;
                r.Direction = new Vector3(.95f, .16f, -.25f).normalized;
                int hits = 0;
                for (int k = 0; k < 60; k++)
                {
                    r.Step(.016f, k * .016f);
                    hits += r.Hits;
                }
                Check(r.ColliderCount > 0 && (!human || hits > 0) && r.joints.All(j => !float.IsNaN(j.bone.position.x)), "colliders, contacts=" + hits);
                var tip = new Vector3(1, 0, 0);
                var center = new Vector3(.9f, .1f, 0);
                Check(RigModel.Project(ref tip, Vector3.zero, 1, center, center, .3f) && Vector3.Distance(tip, center) > .2999f && Mathf.Abs(tip.magnitude - 1) < .001f, "contact projection");
                noticeUntil = 0;
                yield return Capture(human ? "human" : "fox");
                if (human)
                {
                    showBones = false;
                    yield return Capture("clean");
                    showBones = true;
                }
                else
                {
                    r.Play();
                    yield return null;
                    Check(r.Playing && r.widget.GetComponentsInChildren<Animation>().Any(a => a.enabled && a.isPlaying), "animation playback");
                    r.Pause();
                    Check(!r.Playing && r.widget.GetComponentsInChildren<Animation>().All(a => !a.enabled), "return to FK");
                }
            }
            if (rig != null)
            {
                Cycle(1);
                Check(rig != null && rig.HasMetadata, "switch model");
                if (rig != null)
                {
                    rig.WindOn = false;
                    rig.Step(.016f, 0);
                    var id = rig.joints.FindIndex(j => j.label.Contains("UpperArm"));
                    if (id >= 0)
                    {
                        SelectJoint(id);
                        rig.Current.offset = new Vector3(0, 0, -46);
                    }
                    var saved = Newtonsoft.Json.JsonConvert.SerializeObject(new Pose(rig));
                    rig.Current.offset = Vector3.zero;
                    Newtonsoft.Json.JsonConvert.DeserializeObject<Pose>(saved).Apply(rig);
                    Check(id >= 0 && Mathf.Abs(rig.Current.offset.z + 46) < .01f, "pose serialization");
                    yield return Capture("pose");
                }
            }
            Debug.Log("[RigLab] test complete");
            Application.Quit();
        }
    }
}
#endif
