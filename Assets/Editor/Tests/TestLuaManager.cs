// Copyright 2026 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestLuaManager
    {
        [Test]
        public void TriggerScriptsExposeOnlyApprovedMembersAndNoHostModules()
        {
            var script = TriggerScriptBinding.Compile(@"
                assert(not io and not os and not debug and not package and not require)
                assert(not load and not loadfile and not dofile and not loadstring)
                assert(not App and not WebRequest and not Timer)
                assert(not Sketch) -- no scene access during initialization
                function OnTrigger()
                    assert(Timer and not pcall(function() Timer:After(0, Timer.After) end))
                    local v = Vector3:New(1, 2, 3)
                    assert((v + v).x == 2)
                    assert(not pcall(function() return Sketch.Save end))
                    assert(not pcall(function() return Sketch.Open end))
                    assert(not pcall(function() return v.GetType end))
                    assert(not pcall(function() return v._Vector3 end))
                    v.magnitude = 5
                    assert(math.abs(v.magnitude - 5) < 0.001)
                    assert(not WebRequest)
                    assert(not pcall(function() return App.ReadFile end))
                    assert(not pcall(function() return App.clipboardText end))
                    assert(not pcall(function() App.physics = false end))
                    assert(not pcall(function() return App.AddListener end))
                    assert(not pcall(function() return Stroke.MergeFrom end))
                    assert(not pcall(function() return CameraPath.RecordActivePath end))
                    assert(not pcall(function() return Image.Import end))
                    assert(not pcall(function() return App.TakeSnapshot end))
                    assert(not pcall(function() return Sketch.ImportSkybox end))
                    local path = Path:New({Vector3.zero, Vector3.up})
                    assert(path.count == 2 and path[1].position.y == 1)
                    path[0] = Transform:New(Vector3.right)
                    assert(path[0].position.x == 1)
                    assert(not pcall(function() return path[0]._TrTransform end))
                    assert(not pcall(function() return path[0].GetType end))
                    assert(Math:Max(1, 3, 2) == 3)
                    assert(not pcall(function() return Parameters.tint._Color end))
                end
                Parameters = { tint = { type = 'color', default = Color.red } }
            ", out var configs);
            LuaManager.InvokeTrigger(script, configs, new Dictionary<string, string> { ["tint"] = "#00FF00" }, null);
        }

        [Test]
        public void TriggerTimersKeepEachActionsParameters()
        {
            var script = TriggerScriptBinding.Compile(@"
                Parameters = { n = { type = 'int', min = 1, max = 10, default = 1 } }
                total = 0
                function later() total = total + Parameters.n end
                function OnTrigger() Timer:After(0.5, later) end
            ", out var configs);
            try
            {
                var original = script.Globals.Get("Parameters");
                foreach (var n in new[] { "3", "7" })
                {
                    LuaManager.InvokeTrigger(script, configs, new Dictionary<string, string> { ["n"] = n }, null);
                }
                var now = Time.time;
                LuaManager.UpdateTimers(now);
                Assert.AreEqual(0, script.Globals.Get("total").Number);
                LuaManager.UpdateTimers(now + 1);
                LuaManager.UpdateTimers(now + 2);
                Assert.AreEqual(10, script.Globals.Get("total").Number);
                Assert.AreSame(original, script.Globals.Get("Parameters"));
            }
            finally { LuaManager.UnsetAllTimers(script); }
        }

        [Test]
        public void TriggerTimersCanCancelAndScheduleDuringCallbacks()
        {
            var script = TriggerScriptBinding.Compile(@"
                total = 0
                function tick()
                    total = total + 1
                    Timer:Unset(tick)
                    Timer:After(0, function() total = total + 10 end)
                end
                function OnTrigger() Timer:Set(tick, 0) end
            ", out var configs);
            var plugin = new MoonSharp.Interpreter.Script();
            try
            {
                LuaManager.InvokeTrigger(script, configs, null, null);
                var now = Time.time;
                LuaManager.UpdateTimers(now);
                Assert.AreEqual(1, script.Globals.Get("total").Number);
                LuaManager.UpdateTimers(now);
                Assert.AreEqual(11, script.Globals.Get("total").Number);
                LuaManager.InvokeTrigger(script, configs, null, null);
                LuaManager.SetTimer(plugin.DoString("return function() ran = true end").Function, 0, 0, 1);
                LuaManager.CancelTriggerTimers();
                LuaManager.UpdateTimers(now + 1);
                Assert.AreEqual(11, script.Globals.Get("total").Number);
                Assert.IsTrue(plugin.Globals.Get("ran").Boolean);
            }
            finally
            {
                LuaManager.UnsetAllTimers(script);
                LuaManager.UnsetAllTimers(plugin);
            }
        }

        [Test]
        public void AdditiveImportClearsOnlyLayerArgumentsOnAllTriggerActions()
        {
            var extra = new TiltTriggerActionEntry
            {
                Action = TriggerAction.RunScript,
                ScriptLayerParameters = new() { ["layer"] = 0 },
                ScriptLayerLists = new() { ["layers"] = new[] { 0, 1 } },
                ScriptParameters = new() { ["speed"] = "2" }
            };
            var portal = new TiltPortal
            {
                Action = TriggerAction.RunScript,
                ScriptLayerParameters = new() { ["layer"] = 1 },
                ScriptLayerLists = new() { ["layers"] = new[] { 1, 2 } },
                ScriptParameters = new() { ["speed"] = "3" },
                AdditionalActions = new[] { extra }
            };
            var metadata = new SketchMetadata { Portals = new[] { portal } };
            SaveLoadScript.RemapImportedWidgets(metadata, 4, new Dictionary<int, int>());
            Assert.AreEqual(4, portal.LayerId);
            Assert.IsNull(portal.ScriptLayerParameters);
            Assert.IsNull(portal.ScriptLayerLists);
            Assert.AreEqual("3", portal.ScriptParameters["speed"]);
            Assert.IsNull(extra.ScriptLayerParameters);
            Assert.IsNull(extra.ScriptLayerLists);
            Assert.AreEqual("2", extra.ScriptParameters["speed"]);
        }

        [Test]
        public void LocalSavePreservesMixedTriggerBindingsWithTheSameName()
        {
            const string source = "function OnTrigger() end";
            var embedded = TriggerScriptBinding.Embedded("A", source);
            TiltTriggerActionEntry Action(TriggerScriptBinding script) => new TiltTriggerActionEntry
            {
                Action = TriggerAction.RunScript, ScriptName = script.Name, Script = script
            };
            var portal = new TiltPortal
            {
                Action = TriggerAction.RunScript, ScriptName = embedded.Name, Script = embedded,
                AdditionalActions = new[] { Action(TriggerScriptBinding.Local("A")), Action(embedded),
                    Action(TriggerScriptBinding.Embedded("Missing", null)) }
            };
            var metadata = new SketchMetadata { Portals = new[] { portal } };
            metadata.PreserveEmbeddedScripts();
            var serializer = new Newtonsoft.Json.JsonSerializer { ContractResolver = new CustomJsonContractResolver() };
            var text = new System.IO.StringWriter();
            using (var writer = new CustomJsonWriter(text)) { serializer.Serialize(writer, metadata); }
            using var reader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(text.ToString()));
            var loaded = serializer.Deserialize<SketchMetadata>(reader);
            loaded.BindTriggerScripts();
            var result = loaded.Portals[0];
            Assert.AreEqual(source, result.Script.Source);
            Assert.IsTrue(result.AdditionalActions[0].Script.IsLocal);
            Assert.AreSame(result.Script, result.AdditionalActions[1].Script);
            Assert.IsFalse(result.AdditionalActions[2].Script.IsLocal);
            Assert.IsNull(result.AdditionalActions[2].Script.Source);
        }

        [Test]
        public void PublishedActionsShareOneScriptAndNeverResolveMissingSourceLocally()
        {
            const string source = "function OnTrigger() end";
            var second = new TiltTriggerActionEntry { Action = TriggerAction.RunScript, ScriptName = "A" };
            var missing = new TiltTriggerActionEntry { Action = TriggerAction.RunScript, ScriptName = "Hello" };
            var portal = new TiltPortal
            {
                Action = TriggerAction.RunScript, ScriptName = "A", AdditionalActions = new[] { second, missing }
            };
            var metadata = new SketchMetadata
            {
                Portals = new[] { portal },
                TriggerScripts = new Dictionary<string, string> { ["A"] = source }
            };
            metadata.BindTriggerScripts();
            Assert.AreSame(portal.Script, second.Script);
            Assert.IsFalse(missing.Script.IsLocal);
            Assert.IsNull(missing.Script.Source);
            Assert.Throws<System.InvalidOperationException>(() => metadata.ForIcosaUpload());
            portal.AdditionalActions = new[] { second };
            metadata.TriggerScripts = null;
            var upload = metadata.ForIcosaUpload();
            Assert.IsNull(metadata.TriggerScripts);
            Assert.AreEqual(1, upload.TriggerScripts.Count);
            Assert.AreEqual(source, upload.TriggerScripts["A"]);
        }

        [Test]
        public void VoxelCrossStamp_PaintsSevenCellsOncePerTriggerAndSkipsPreview()
        {
            var script = new MoonSharp.Interpreter.Script();
            script.DoString(@"
                Brush = { triggerIsPressed = false, position = {}, colorRgb = {} }
                Tool = { isPreview = false }
                Vector3 = { New = function(self, x, y, z) return { x=x, y=y, z=z } end }
                painted = 0
                visualUpdates = 0
                hitAvailable = true
                local doc = { SetAutoVisuals = function(self, enabled)
                    if enabled then visualUpdates = visualUpdates + 1 end
                end }
                local model = {
                    isValid = true, document = doc,
                    VoxelToCanvas = function(self, cell) return cell end,
                    PaintAt = function(self, position, color)
                        assert(color == Brush.colorRgb)
                        painted = painted + 1
                        return true
                    end
                }
                Vox = { FindHit = function(self, position, radius)
                    if hitAvailable then return { model=model, cell={ x=1, y=1, z=1 } } end
                end }");
            script.DoString(System.IO.File.ReadAllText(
                "Assets/Resources/LuaScriptExamples/ToolScript.VoxelCrossStamp.lua"));
            script.DoString(@"
                Start()
                Main()
                assert(painted == 0)
                Brush.triggerIsPressed = true
                Tool.isPreview = true
                Main()
                assert(painted == 0)
                Tool.isPreview = false
                Main()
                Main()
                assert(painted == 7 and visualUpdates == 1)
                Brush.triggerIsPressed = false
                Main()
                Brush.triggerIsPressed = true
                hitAvailable = false
                Main()
                assert(painted == 7)
                hitAvailable = true
                Main()
                assert(painted == 14 and visualUpdates == 2)");
        }

        [Test]
        public void VoxelScriptPreviewCannotChangeCellsPaletteOrModelStructure()
        {
            var document = new RuntimeVoxDocument();
            var model = document.CreateModel("preview", UnityEngine.Vector3Int.one);
            var wrapper = new VoxDocumentApiWrapper(document);
            var voxel = wrapper.Model();
            var originalColor = document.Palette[0];

            using (VoxScriptEditGroup.BeginExecution(preview: true))
            {
                Assert.IsFalse(voxel.SetVoxel(0, 0, 0, 1));
                Assert.IsFalse(wrapper.SetPalette(1, 12, 34, 56));
                Assert.IsNull(wrapper.AddModel(2, 2, 2));
                Assert.IsFalse(voxel.Remove());
                // A nested final invocation must not escape an outer preview.
                using (VoxScriptEditGroup.BeginExecution(preview: false))
                    Assert.IsFalse(voxel.SetVoxel(0, 0, 0, 1));
            }

            Assert.AreEqual(0, model.Voxels.Count);
            Assert.AreEqual(1, document.Models.Count);
            Assert.AreEqual(originalColor, document.Palette[0]);
            Assert.IsTrue(voxel.SetVoxel(0, 0, 0, 1));
            Assert.AreEqual(1, model.Voxels.Count);
        }

        [Test]
        public void CopiedPenroseSettingsMapSourceTileToOtherTiles()
        {
            var settings = new SymmetrySettingsApiWrapper(false)
            {
                mode = SymmetryMode.Penrose,
                penroseSubdivisions = 2,
                penroseRadius = 1.7f,
                penroseTiles = SymmetryPenroseTiles.Thin
            };
            var native = new PenroseTiling(2, 1.7f, PenroseTiling.TileSelection.Thin);
            var matrices = settings.Duplicate().matrices._Matrices;
            Assert.AreEqual(native.matrices.Count, matrices.Count);
            Assert.AreEqual(Matrix4x4.identity, matrices[0]);
            var sourceCenter = native.matrices[0].MultiplyPoint3x4(Vector3.zero);
            var targetCenter = native.matrices[1].MultiplyPoint3x4(Vector3.zero);
            Assert.Less((matrices[1].MultiplyPoint3x4(sourceCenter) - targetCenter).sqrMagnitude, 1e-8f);
        }

        [Test]
        public void CopiedLineSettingsAdvanceAlongWidgetYAxis()
        {
            var settings = new SymmetrySettingsApiWrapper(false)
            {
                mode = SymmetryMode.LineGroup,
                lineFamily = SymmetryLineFamily.ScrewRotations,
                lineOrder = 3,
                lineRepeats = 2,
                lineAdvance = 0.7f,
                lineAngle = 25f
            };
            var matrices = settings.Duplicate().matrices._Matrices;
            Assert.AreEqual(6, matrices.Count);
            Assert.Less((matrices[3].MultiplyPoint3x4(Vector3.zero) - Vector3.up * 0.7f).sqrMagnitude, 1e-8f);
        }

        [Test]
        public void CopiedSpaceGroupSettingsIncludeRepeatedCells()
        {
            var settings = new SymmetrySettingsApiWrapper(false)
            {
                mode = SymmetryMode.SpaceGroup,
                spaceGroup = 19,
                spaceRepeatX = 2,
                spaceRepeatY = 1,
                spaceRepeatZ = 1,
                spaceCellSize = 1.3f
            };
            var matrices = settings.Duplicate().matrices._Matrices;
            Assert.AreEqual(8, matrices.Count);
            Assert.AreEqual(Matrix4x4.identity, matrices[0]);
            Assert.Less((matrices[4].MultiplyPoint3x4(Vector3.zero) - Vector3.right * 1.3f).sqrMagnitude, 1e-8f);
        }

        [Test]
        public void FindFirstDrawableToolScriptPathIndexSkipsShortPaths()
        {
            var paths = new List<List<TrTransform>>
            {
                null,
                new(),
                new() { TrTransform.identity },
                new() { TrTransform.identity, TrTransform.identity },
                new() { TrTransform.identity, TrTransform.identity, TrTransform.identity }
            };

            Assert.AreEqual(4, LuaManager.FindFirstDrawableToolScriptPathIndex(paths));
        }

        [Test]
        public void FindFirstDrawableToolScriptPathIndexReturnsMinusOneWithoutDrawablePath()
        {
            var paths = new List<List<TrTransform>>
            {
                new(),
                new() { TrTransform.identity, TrTransform.identity }
            };

            Assert.AreEqual(-1, LuaManager.FindFirstDrawableToolScriptPathIndex(paths));
            Assert.AreEqual(-1, LuaManager.FindFirstDrawableToolScriptPathIndex(null));
        }

        [Test]
        public void ToolScriptFinalExecutionIsNeverThrottled()
        {
            Assert.IsTrue(ScriptedTool.ShouldExecuteToolScript(
                isPreviewExecution: false, previewInterval: 1f,
                currentTime: 0f, nextPreviewTime: 1f));
        }

        [Test]
        public void ToolScriptPreviewWithoutIntervalIsNeverThrottled()
        {
            Assert.IsTrue(ScriptedTool.ShouldExecuteToolScript(
                isPreviewExecution: true, previewInterval: 0f,
                currentTime: 0f, nextPreviewTime: 1f));
        }

        [Test]
        public void ToolScriptPreviewWaitsUntilItsNextUpdate()
        {
            Assert.IsFalse(ScriptedTool.ShouldExecuteToolScript(
                isPreviewExecution: true, previewInterval: 0.1f,
                currentTime: 0.99f, nextPreviewTime: 1f));
            Assert.IsTrue(ScriptedTool.ShouldExecuteToolScript(
                isPreviewExecution: true, previewInterval: 0.1f,
                currentTime: 1f, nextPreviewTime: 1f));
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        public void ToolScriptStrokePreviewRejectsNonPositiveScale(float strokeScale)
        {
            Assert.IsFalse(PointerScript.IsValidToolScriptPreviewScale(strokeScale));
        }

        [Test]
        public void ToolScriptStrokePreviewRejectsNonFiniteScale()
        {
            Assert.IsFalse(PointerScript.IsValidToolScriptPreviewScale(float.NaN));
            Assert.IsFalse(PointerScript.IsValidToolScriptPreviewScale(float.PositiveInfinity));
            Assert.IsFalse(PointerScript.IsValidToolScriptPreviewScale(float.NegativeInfinity));
        }

        [Test]
        public void ToolScriptStrokePreviewAcceptsPositiveScale()
        {
            Assert.IsTrue(PointerScript.IsValidToolScriptPreviewScale(0.000001f));
            Assert.IsTrue(PointerScript.IsValidToolScriptPreviewScale(1f));
        }

        [Test]
        public void ToolScriptStrokePreviewIsIdleOutsideGesture()
        {
            Assert.AreEqual(
                ScriptedTool.StrokePreviewExecutionPhase.Idle,
                ScriptedTool.GetStrokePreviewExecutionPhase(
                    strokePreviewRequested: true, gestureIsActive: false,
                    triggerIsHeld: false));
        }

        [Test]
        public void ToolScriptStrokePreviewUsesPreviewPhaseWhileHeld()
        {
            Assert.AreEqual(
                ScriptedTool.StrokePreviewExecutionPhase.Preview,
                ScriptedTool.GetStrokePreviewExecutionPhase(
                    strokePreviewRequested: true, gestureIsActive: true,
                    triggerIsHeld: true));
        }

        [Test]
        public void ToolScriptStrokePreviewUsesFinalPhaseWhenGestureEnds()
        {
            Assert.AreEqual(
                ScriptedTool.StrokePreviewExecutionPhase.Final,
                ScriptedTool.GetStrokePreviewExecutionPhase(
                    strokePreviewRequested: true, gestureIsActive: true,
                    triggerIsHeld: false));
        }

        [TestCase(ScriptCoordSpace.Default, true)]
        [TestCase(ScriptCoordSpace.Pointer, true)]
        [TestCase(ScriptCoordSpace.Canvas, false)]
        public void ToolScriptAngleSnapOnlyAppliesToPlacedSpaces(
            ScriptCoordSpace space, bool expected)
        {
            Assert.AreEqual(
                expected,
                LuaManager.ShouldApplyToolScriptAngleSnap(
                    angleSnapEnabled: true, space: space));
        }
    }
}
