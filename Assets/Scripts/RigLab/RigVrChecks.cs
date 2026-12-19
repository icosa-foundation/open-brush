// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN && RIGLAB_CHECKS
using System.Collections;
using System.Linq;
using System.IO;
using UnityEngine;
namespace TiltBrush
{
    public sealed partial class RigLab
    {
        static Vector3[] GarmentSample(RigModel model, bool shoes = false)
        {
            var positions = new System.Collections.Generic.List<Vector3>();
            foreach (var skin in model.skins)
            {
                var part = new Mesh();
                skin.BakeMesh(part);
                var vertices = part.vertices;
                var mats = skin.sharedMaterials;
                for (int i = 0; i < part.subMeshCount && i < mats.Length; i++)
                {
                    if (!mats[i])
                        continue;
                    string material = mats[i].name.ToLowerInvariant();
                    if (!material.Contains("cloth") || material.Contains("shoes") != shoes)
                        continue;
                    foreach (int v in part.GetTriangles(i).Distinct())
                        positions.Add(vertices[v]);
                }
                Destroy(part);
            }
            return positions.ToArray();
        }
        IEnumerator VerifyVr()
        {
            yield return new WaitForSecondsRealtime(1);
            var pm = PanelManager.m_Instance;
            Check(vrPanel && vrPanel.GetComponent<PanelWidget>() && vrPanel.CanBeDetached, "VR PanelWidget and grab");
            var labs = pm.GetPanelByType(BasePanel.PanelType.Labs);
            var labButton = labs.GetComponentInChildren<RigLabButton>(true);
            var pose = TrTransform.TRS(Eye.transform.position + Eye.transform.forward * 4 + Eye.transform.right * 1.2f, Eye.transform.rotation, 1);
            pm.OpenPanel(BasePanel.PanelType.Labs, pose, true);
            yield return new WaitForSecondsRealtime(.75f);
            labButton.ButtonPressed(default);
            labButton.ButtonReleased();
            yield return new WaitForSecondsRealtime(1);
            Check(vrPanel.gameObject.activeInHierarchy && vrPanel.WidgetSibling.Showing, "Labs opened native panel");
            Check(Vector3.Distance(vrPanel.transform.position, labs.transform.position) > 1.1f, "separate native placement");
            pm.HidePanel(BasePanel.PanelType.Labs);
            vrPanel.transform.SetPositionAndRotation(pose.translation, pose.rotation);
            yield return new WaitForSecondsRealtime(1);
            var slider = vrPanel.GetComponentInChildren<RigStrength>();
            var ball = vrPanel.GetComponentInChildren<RigBall>();
            var buttons = vrPanel.GetComponentsInChildren<RigSwitch>();
            Check(buttons.Length == 3 && ball && slider, "native controls");
            Check(buttons.All(b => b.GetCollider() && b.GetComponentInParent<UIComponentManager>() != null), "button registration");
            Check(new Model("RigLab/Example.vrm").GetLocation().Extension == ".glb", "VRM import routing");
            var simpleRay = new Ray(ball.transform.position - ball.transform.forward * 2, ball.transform.forward);
            Check(ball.GetCollider().Raycast(simpleRay, out var hit, 4), "native globe ray hit");
            var sliderRay = new Ray(slider.transform.position - slider.transform.forward * 2, slider.transform.forward);
            Check(slider.GetCollider().Raycast(sliderRay, out _, 4), "native slider ray hit");
            yield return Capture("vr-panel");
            yield return LoadRig(Demo(true));
            Check(rig != null, "native test GLB");
            if (rig != null)
            {
                var wind = rig.Direction;
                ball.Turn(new Vector3(.19f, .14f, 0));
                Check(Vector3.Angle(wind, rig.Direction) > 5, "3D wind rotation");
                slider.UpdateValue(.73f);
                Check(Mathf.Abs(rig.Wind - .73f) < .001f, "strength from native slider");
                void Tap(int kind)
                {
                    var button = buttons.Single(b => b.kind == kind);
                    button.ButtonPressed(default);
                    button.ButtonReleased();
                }
                Tap(2);
                Check(!rig.Collision, "toggle collisions");
                Tap(2);
                Tap(1);
                Check(!rig.WindOn, "toggle wind");
                Tap(0);
                Check(Posing, "VR pose captures drawing input");
                Check(orbVisual && orbSkin && orbRotor && orbVisual.GetComponentsInChildren<SelectionTool>(true).Length == 0, "native mesh without selection behaviour");
                Check(ReserveGrip(InputManager.Brush) && !InputManager.Brush.GetControllerGrip(), "brush grip isolated");
                Check(FilterCandidate(new GrabWidgetData(rig.widget)) == null && FilterCandidate(new GrabWidgetData(vrPanel.WidgetSibling)) != null, "model blocked and panel retained");
                Check(!labs.IsAvailable() && BlockPanel(labs) && !BlockPanel(vrPanel), "non-rig UI blocked");
                Check(!WidgetManager.m_Instance.TryGetNearestPointableWidget(new Ray(Vector3.zero, Vector3.forward), out _, out _), "pointable media ignored");
                float initialRadius = radius;
                SketchSurfacePanel.m_Instance.UpdateToolSize(.21f);
                Check(radius > initialRadius, "adjustable sphere");
                radius = initialRadius;
                var id = rig.joints.FindIndex(j => j.label.Contains("UpperArm"));
                int elbow = rig.joints.FindIndex(j => j.parent == id && j.label.Contains("LowerArm"));
                int wrist = rig.joints.FindIndex(j => j.parent == elbow && j.label.EndsWith("_Hand"));
                var child = rig.joints[elbow];
                var hand = rig.joints[wrist];
                var shoulder = rig.joints[id];
                var root = rig.widget.transform;
                var rootPos = root.position;
                var rootRot = root.rotation;
                var basePoint = shoulder.bone.position;
                var initial = child.bone.position;
                float length = Vector3.Distance(initial, basePoint);
                var start = Quaternion.Euler(11, 17, 24);
                var turn = Quaternion.AngleAxis(-46, Vector3.forward);
                void InputAt(Vector3 pos, bool trigger, bool grip, Quaternion rotation)
                {
                    Gesture(pos, rotation, trigger, grip);
                    rig.Step(.016f, 0);
                }
                Check(rig.SkirtMounts == 4, "VRM front and back skirt mounts use hips");
                Check(rig.SkirtWeights > 0, "cloth leg weights isolated");
                int upper = rig.joints.FindIndex(j => j.label.EndsWith("L_UpperLeg"));
                var thigh = rig.joints[upper];
                var shin = rig.joints.First(j => j.parent == upper && j.label.EndsWith("LowerLeg"));
                var foot = rig.joints.First(j => j.label.EndsWith("L_Foot"));
                var opposite = rig.joints.First(j => j.label.EndsWith("R_Foot"));
                var skirt = rig.joints.Where(j => j.skirt).ToArray();
                var before = skirt.Select(j => j.bone.position).ToArray();
                var cloth = GarmentSample(rig);
                var shoesBefore = GarmentSample(rig, true);
                var knee = shin.bone.position;
                var ankle = foot.bone.position;
                var rightFoot = opposite.bone.position;
                var pivot = thigh.bone.position;
                var middle = (pivot + knee) * .5f;
                InputAt(middle, true, false, start);
                InputAt(middle, false, false, start);
                Check(picked.SetEquals(new[] { upper }), "thigh line selects one joint");
                InputAt(middle, false, true, start);
                var kick = Quaternion.AngleAxis(39, Vector3.forward);
                InputAt(middle, false, true, kick * start);
                Check((shin.bone.position - pivot - kick * (knee - pivot)).magnitude < .0005f && (foot.bone.position - pivot - kick * (ankle - pivot)).magnitude < .0005f, "shin and foot inherit thigh turn");
                Check((opposite.bone.position - rightFoot).magnitude < .0005f, "other leg unchanged");
                Check(skirt.Length > 0 && skirt.Select((j, i) => (j.bone.position - before[i]).magnitude).Max() < .0001f, "all skirt joints stay on pelvis");
                var after = GarmentSample(rig);
                float moved = cloth.Length == 0 ? -1 : after.Select((v, i) => (v - cloth[i]).magnitude).Max();
                Debug.Log("[RigLab] garment vertex count=" + cloth.Length + " maximum displacement=" + moved);
                Check(cloth.Length == 1251 && moved >= 0 && moved < .0001f, "skinned dress remains stationary");
                var shoesAfter = GarmentSample(rig, true);
                Check(shoesAfter.Length == 524 && shoesAfter.Where((v, i) => (v - shoesBefore[i]).sqrMagnitude > .001f).Count() > 120, "shoes follow moving foot");
                InputAt(middle, false, false, kick * start);
                PlaceOrb((pivot + shin.bone.position) * .5f + Vector3.right * .34f, Quaternion.identity, false);
                yield return Capture("thigh");
                thigh.offset = Vector3.zero;
                rig.ResetMotion();
                rig.WindOn = true;
                rig.Collision = false;
                for (int i = 0; i < 35; i++)
                    rig.Step(.016f, i * .016f);
                var flutter = skirt.Select(j => j.bone.position).ToArray();
                thigh.offset = new Vector3(30, 0, 0);
                rig.ResetMotion();
                for (int i = 0; i < 35; i++)
                    rig.Step(.016f, i * .016f);
                Check(skirt.Select((j, i) => (j.bone.position - flutter[i]).magnitude).Max() < .0005f, "same wind gives same hem position with raised thigh");
                Check(skirt.Select((j, i) => (j.bone.position - before[i]).magnitude).Max() > .001f, "independent skirt still responds to wind");
                thigh.offset = Vector3.zero;
                rig.WindOn = false;
                rig.Collision = true;
                rig.ResetMotion();
                float originalSize = radius;
                radius = 1.25f;
                InputAt(middle, true, false, start);
                InputAt(middle, false, false, start);
                Check(picked.SetEquals(new[] { upper }), "stationary large orb resolves the nearest leg line");
                radius = originalSize;
                InputAt(middle, true, false, start);
                InputAt(pivot, true, false, start);
                Check(!picked.Any(i => rig.joints[i].skirt), "leg sweep excludes skirt branches");
                InputAt(pivot, false, false, start);
                var hem = skirt.First(j => j.label.Contains("Front2") && !j.label.Contains("end"));
                InputAt(hem.bone.position, true, false, start);
                InputAt(hem.bone.position, false, false, start);
                Check(picked.Count > 0 && picked.All(i => rig.joints[i].skirt), "skirt still selectable separately");
                VerifyWrist();
                // With the tool aimed along the arm, the calibrated and world
                // frames coincide. Check exact FK and the bent-elbow sweep below.
                start = Quaternion.LookRotation(initial - basePoint, Vector3.up);
                InputAt(basePoint, true, false, start);
                InputAt(basePoint, false, false, start);
                Check(picked.Count == 1 && picked.Contains(id), "single parent selected");
                InputAt(basePoint, false, true, start);
                InputAt(basePoint + Vector3.one, false, true, turn * start);
                Check((child.bone.position - basePoint - turn * (initial - basePoint)).magnitude < .0005f && Mathf.Abs(length - Vector3.Distance(child.bone.position, basePoint)) < .0005f, "parent rotates unselected child");
                InputAt(basePoint, false, false, turn * start);
                shoulder.offset = Vector3.zero;
                child.offset = new Vector3(0, 0, -16);
                rig.Step(.016f, 0);
                var wristBefore = hand.bone.position;
                InputAt(basePoint, true, false, start);
                InputAt(wristBefore, true, false, turn * start);
                InputAt(wristBefore, false, false, start);
                Check(picked.Contains(id) && picked.Contains(elbow) && picked.Contains(wrist), "swept selection and release memory");
                Check(!picked.Any(i => rig.joints[i].label.StartsWith("Hair")), "ignore unrelated hanging hair during arm sweep");
                Check((child.bone.position - initial).magnitude < .0005f, "trigger alone does not pose");
                InputAt(wristBefore, false, true, start);
                Debug.Log("[RigLab] Turn roots: " + string.Join(", ", roots.Select(r => r.joint.label)));
                Check(roots.Count == 1 && roots[0].joint == shoulder, "ancestor reduction");
                InputAt(wristBefore + Vector3.one, false, true, turn * start);
                Check((hand.bone.position - basePoint - turn * (wristBefore - basePoint)).magnitude < .001f && Mathf.Abs(child.offset.z + 16) < .001f, "wrist follows once with bent elbow");
                Check(root.position == rootPos && Quaternion.Angle(root.rotation, rootRot) < .01f, "whole model stays fixed");
                InputAt(wristBefore, false, false, turn * start);
                Check(!heldBone && picked.Count >= 3 && rig.joints.All(j => !j.held), "release keeps group");
                PlaceOrb(hand.bone.position + Vector3.right * .28f, Quaternion.identity, true);
                Debug.Log("[RigLab] Sphere sizes " + orbSkin.bounds + " / " + orbRotor.bounds);
                Tap(1);
                yield return Capture("vr-pose");
                InputAt(new Vector3(-50, 0, 0), true, false, start);
                InputAt(new Vector3(-50, 0, 0), false, false, start);
                Check(picked.Count == 0, "empty press clears group");
                yield return LoadRig(Demo(false));
                int tail = rig.joints.FindIndex(j => j.label.Contains("Tail01"));
                int tailEnd = rig.joints.FindIndex(j => j.label.Contains("Tail03"));
                bool simulation = rig.WindOn;
                rig.WindOn = false;
                rig.ResetMotion();
                CheckPitch(tail, rig.joints.FindIndex(j => j.label.Contains("Tail02")), "fox tail");
                rig.WindOn = simulation;
                rig.ResetMotion();
                InputAt(rig.joints[tail].bone.position, true, false, start);
                InputAt(rig.joints[tailEnd].bone.position, true, false, start);
                InputAt(rig.joints[tailEnd].bone.position, false, true, start);
                Check(picked.Contains(tail) && picked.Contains(tailEnd) && roots.Count == 1 && rig.joints[tailEnd].held, "dynamic tail as one group");
                InputAt(rig.joints[tail].bone.position, false, true, turn * start);
                InputAt(rig.joints[tail].bone.position, false, false, turn * start);
                Check(rig.joints.All(j => !j.held) && rig.joints[tail].dynamic, "restore wind after grip");
                Tap(0);
                Check(!Posing && picked.Count == 0 && !orbVisual.gameObject.activeSelf && !BlockPanel(labs) && FilterCandidate(new GrabWidgetData(rig.widget)) != null, "exit restores standard tools");
                Tap(0);
                pm.HidePanel(WindPanel);
                yield return new WaitForSecondsRealtime(.8f);
                Check(!Posing, "panel close returns input");
                pm.OpenPanel(WindPanel,pose,true);
                yield return new WaitForSecondsRealtime(.8f);
                var book=vrPanel.GetComponentInChildren<RigOpenBook>();
                book.ButtonPressed(default);book.ButtonReleased();
                yield return new WaitForSecondsRealtime(1);
                Check(libraryPanel&&libraryPanel.CanBeDetached&&libraryPanel.WidgetSibling.Showing,"library grab");
                pm.HidePanel(WindPanel);
                libraryPanel.transform.SetPositionAndRotation(pose.translation,pose.rotation);
                yield return Capture("book-vr");
                var cards=libraryPanel.GetComponentsInChildren<RigCardButton>();
                Check(cards.Length==28&&cards.All(c=>c.GetCollider()),"native library controls "+cards.Length);
                Check(libraryPanel.GetComponentInChildren<RigTimeline>()?.GetCollider()!=null,"seek collider");
                var photos=cards.Single(c=>c.slot==28);
                photos.ButtonPressed(default);photos.ButtonReleased();
                yield return new WaitForSecondsRealtime(1.2f);
                Check(category==Photos&&Card(0).path==null,"native photo gallery");
                if(File.Exists(Path.Combine(ImageFolder,"人物.jpg"))){
                    Check(entries.Count>=4&&entries.Skip(1).Any(e=>e.thumb),"local photo previews");
                    yield return Capture("vr-photos");
                    SelectRig(rigs.First(r=>r.human?.Valid==true));
                    int slot=entries.FindIndex(e=>e.zh=="人物");
                    var card=cards.Single(c=>c.slot==slot);
                    card.ButtonPressed(default);card.ButtonReleased();
                    while(recognizing)yield return null;
                    Check(rig.libraryMotion!=null&&rig.libraryMotion.mapped[17],"photo from VR button");
                }
            }
            Debug.Log("[RigLab] Native VR checks complete");
            Application.Quit();
        }
    }
}
#endif
