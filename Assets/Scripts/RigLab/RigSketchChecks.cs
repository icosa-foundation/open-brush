// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN && RIGLAB_CHECKS
using System;
using System.IO;
using System.Linq;
using System.Collections;
using Newtonsoft.Json;
using UnityEngine;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        // Invoke writer and reader in separate standalone players. Only the tilt file
        // is an input to the reader. The joint reports are for external comparison.
        static string TestPath(string file) => Path.Combine(Path.GetDirectoryName(Application.consoleLogPath), file);
        static RigModel.Joint Arm(RigModel r) => r.joints.First(j => j.label.Contains("UpperArm"));
        static RigModel.Joint Leg(RigModel r) => r.joints.First(j => j.label.EndsWith("L_UpperLeg"));
        void ReportJoints(string file)
        {
            var a = rigs.Where(r => r.Live && r.SkirtMounts > 0).OrderBy(r => r.widget.transform.localPosition.x)
                .SelectMany(r => r.joints.Select(j =>
                {
                    var root = r.widget.transform;
                    var p = root.InverseTransformPoint(j.bone.position);
                    var q = Quaternion.Inverse(root.rotation) * j.bone.rotation;
                    return new
                    {
                        j.bone.name,
                        v = new[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w }
                    };
                })).ToArray();
            File.WriteAllText(TestPath(file), JsonConvert.SerializeObject(a));
        }
        IEnumerator WriteTestSketch(string file)
        {
            var save = SaveLoadScript.m_Instance;
            var eye = Eye.transform;
            SketchControlsScript.m_Instance.GetSaveIconTool().ProgrammaticCaptureSaveIcon(
                eye.position - eye.forward * 3, eye.rotation);
            var snapshot = save.CreateSnapshotWithIcons(out var build, false);
            while (build.MoveNext())
                yield return null;
            var result = snapshot.WriteSnapshotToFile(TestPath(file));
            Check(string.IsNullOrEmpty(result) && File.Exists(TestPath(file)), "native snapshot " + file + " " + result);
        }
        IEnumerator VerifySketch()
        {
            yield return new WaitForSecondsRealtime(1);
            var memory = SketchMemoryScript.m_Instance;
            bool again = SketchTest == "--rig-repeat-test";
            bool legacy = SketchTest == "--rig-legacy-test";
            string file = legacy ? "rigLegacy.tilt" : again ? "rigAgain.tilt" : "rigSketch.tilt";
            if (SketchTest == "--rig-save-test")
            {
                yield return LoadRig(Demo(true));
                var right = rig;
                yield return LoadRig(Demo(true));
                var left = rig;
                yield return LoadRig(Demo(false));
                var fox = rig;
                Check(rigs.Count == 3 && left.widget != right.widget, "two independent avatars and an animal");
                int k = 0;
                foreach (var r in new[] { left, fox, right })
                {
                    var t = r.widget.transform;
                    t.position += Eye.ViewportToWorldPoint(new Vector3(.22f + .28f * k, k == 1 ? .39f : .53f, 8)) - t.TransformPoint(r.widget.MeshBounds.center);
                    k++;
                }
                SelectRig(right);
                memory.SetLastOperationStackCount();
                var revision = memory.UnrecordedChangesRevision;
                Arm(right).offset = new Vector3(0, 0, 38);
                yield return null;
                Check(memory.IsMemoryDirty() && memory.UnrecordedChangesRevision > revision, "pose-only edit sets native dirty flag");
                right.WindOn = false;
                right.Collision = false;
                right.Wind = .19f;
                right.ResetMotion();
                SelectRig(left);
                left.WindOn = false;
                left.Collision = true;
                left.Wind = .73f;
                Arm(left).offset = new Vector3(12, 9, -49);
                Leg(left).offset = new Vector3(32, -4, 5);
                left.joints.First(j => j.skirt).dynamic = false;
                left.joints[0].bone.localPosition += Vector3.up * .013f;
                left.ResetMotion();
                SelectRig(fox);
                fox.Direction = new Vector3(2, -1, 1).normalized;
                fox.Wind = .81f;
                fox.Stiffness = .27f;
                fox.Collision = false;
                fox.WindOn = true;
                fox.joints.First(j => j.dynamic).offset = new Vector3(0, -25, 0);
                yield return Capture("savebefore");
                ReportJoints("rigBefore.json");
                yield return WriteTestSketch(file);
                var keep = rigs.ToArray();
                rigs.Clear();
                yield return WriteTestSketch("rigLegacy.tilt");
                rigs.AddRange(keep);
            }
            else
            {
                var ok = SaveLoadScript.m_Instance.Load(new DiskSceneFileInfo(TestPath(file)), false, 0, out _);
                Check(ok, "native Load " + file);
                var limit = Time.realtimeSinceStartup + 25;
                while (Time.realtimeSinceStartup < limit && (WidgetManager.m_Instance.CreatingMediaWidgets ||
                    (!legacy && rigs.Count < 3)))
                    yield return null;
                yield return new WaitForSecondsRealtime(1);
                var count = UnityEngine.Object.FindObjectsByType<ModelWidget>().Length;
                Check(count == 3, "loaded model widgets " + count);
                Check(!open && rigs.Count == (legacy ? 0 : 3), "correct pose count without opening Labs " + rigs.Count);
                if (!legacy && rigs.Count == 3)
                {
                    var people = rigs.Where(r => r.SkirtMounts > 0).OrderBy(r => r.widget.transform.localPosition.x).ToArray();
                    var left = people.First();
                    var right = people.Last();
                    var fox = rigs.Single(r => r.SkirtMounts == 0);
                    Check(people.Length == 2 && Mathf.Abs(Arm(left).offset.z + 49) < .001f &&
                        Mathf.Abs(Arm(right).offset.z - (again ? 61 : 38)) < .001f, "same-file poses follow their own transforms");
                    Check(Mathf.Abs(Leg(left).offset.x - 32) < .001f && !left.joints.First(j => j.skirt).dynamic, "thigh and skirt independent");
                    Check(!left.WindOn && left.Collision && !right.WindOn && !right.Collision &&
                        left.Wind == .73f && right.Wind == .19f, "individual wind and collision");
                    Check(fox.WindOn && fox.Wind == .81f && fox.Stiffness == .27f && !fox.Collision &&
                        Vector3.Dot(fox.Direction, new Vector3(2, -1, 1).normalized) > .9999f &&
                        fox.joints.Any(j => j.primed && j.offset.y == -25), "fox tail simulation resumes");
                    var revision = memory.UnrecordedChangesRevision;
                    yield return Capture(again ? "resaved" : "saveafter");
                    Check(revision == memory.UnrecordedChangesRevision, "wind simulation does not dirty sketch");
                    ReportJoints(again ? "rigRepeat.json" : "rigAfter.json");
                    if (!again)
                    {
                        SelectRig(right);
                        Arm(right).offset.z = 61;
                        yield return null;
                        yield return new WaitForEndOfFrame();
                        Check(memory.UnrecordedChangesRevision > revision, "reopened pose remains editable");
                        yield return WriteTestSketch("rigAgain.tilt");
                    }
                }
            }
            Debug.Log("[RigLab] " + SketchTest + " complete");
            Application.Quit();
        }
    }
}
#endif
