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

using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace TiltBrush
{
    public class TestHttpApiCommandsPlayMode
    {
        private const string kSceneName = "Main";
        private const string kApiBaseUrl = "http://localhost:40074";
        private const float kEpsilon = 0.01f;
        private static bool s_Ready;

        private static Type GetTypeOrFail(string typeName)
        {
            var type = Type.GetType($"{typeName}, Assembly-CSharp");
            Assert.NotNull(type, $"Type not found: {typeName}");
            return type;
        }

        private static object GetStaticProperty(Type type, string name)
        {
            var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(prop, $"Static property not found: {type.FullName}.{name}");
            return prop.GetValue(null);
        }

        private static object GetStaticField(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(field, $"Static field not found: {type.FullName}.{name}");
            return field.GetValue(null);
        }

        private static object GetInstanceProperty(object instance, string name)
        {
            var prop = instance.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(prop, $"Property not found: {instance.GetType().FullName}.{name}");
            return prop.GetValue(instance);
        }

        private static void SetInstanceProperty(object instance, string name, object value)
        {
            var prop = instance.GetType().GetProperty(
                name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(prop, $"Property not found: {instance.GetType().FullName}.{name}");
            prop.SetValue(instance, value);
        }

        private static object GetInstanceField(object instance, string name)
        {
            var field = FindInstanceField(instance.GetType(), name);
            Assert.NotNull(field, $"Field not found: {instance.GetType().FullName}.{name}");
            return field.GetValue(instance);
        }

        private static void SetInstanceField(object instance, string name, object value)
        {
            var field = FindInstanceField(instance.GetType(), name);
            Assert.NotNull(field, $"Field not found: {instance.GetType().FullName}.{name}");
            field.SetValue(instance, value);
        }

        private static FieldInfo FindInstanceField(Type type, string name)
        {
            while (type != null)
            {
                var field = type.GetField(
                    name,
                    BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null)
                {
                    return field;
                }
                type = type.BaseType;
            }
            return null;
        }

        private static T GetStructField<T>(object boxedStruct, string name)
        {
            var field = boxedStruct.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field, $"Struct field not found: {boxedStruct.GetType().FullName}.{name}");
            return (T)field.GetValue(boxedStruct);
        }

        private static void SetStructField(object boxedStruct, string name, object value)
        {
            var field = boxedStruct.GetType().GetField(
                name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field, $"Struct field not found: {boxedStruct.GetType().FullName}.{name}");
            field.SetValue(boxedStruct, value);
        }

        private static bool IsVr()
        {
            var appType = GetTypeOrFail("TiltBrush.App");
            var vrSdk = GetStaticProperty(appType, "VrSdk");
            if (vrSdk == null)
            {
                return false;
            }
            var method = vrSdk.GetType().GetMethod("GetHmdDof", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (method == null)
            {
                return false;
            }
            var dof = method.Invoke(vrSdk, null);
            return !string.Equals(dof?.ToString(), "None", StringComparison.OrdinalIgnoreCase);
        }

        private static Vector3 GetBrushPosition()
        {
            var apiType = GetTypeOrFail("TiltBrush.ApiManager");
            var api = GetStaticProperty(apiType, "Instance");
            return (Vector3)GetInstanceField(api, "BrushPosition");
        }

        private static Quaternion GetBrushRotation()
        {
            var apiType = GetTypeOrFail("TiltBrush.ApiManager");
            var api = GetStaticProperty(apiType, "Instance");
            return (Quaternion)GetInstanceField(api, "BrushRotation");
        }

        private static int GetStrokeCount()
        {
            var sketchType = GetTypeOrFail("TiltBrush.SketchMemoryScript");
            var sketch = GetStaticField(sketchType, "m_Instance");
            return (int)GetInstanceProperty(sketch, "StrokeCount");
        }

        private static string GetForcePaintingMode(string fieldName)
        {
            var apiType = GetTypeOrFail("TiltBrush.ApiManager");
            var api = GetStaticProperty(apiType, "Instance");
            return GetInstanceField(api, fieldName).ToString();
        }

        private static object GetSceneScript()
        {
            var appType = GetTypeOrFail("TiltBrush.App");
            return GetStaticProperty(appType, "Scene");
        }

        private static object GetScenePose()
        {
            return GetInstanceProperty(GetSceneScript(), "Pose");
        }

        private static Vector3 GetSceneTranslation()
        {
            return GetStructField<Vector3>(GetScenePose(), "translation");
        }

        private static Quaternion GetSceneRotation()
        {
            return GetStructField<Quaternion>(GetScenePose(), "rotation");
        }

        private static float GetSceneScale()
        {
            return GetStructField<float>(GetScenePose(), "scale");
        }

        private static Transform GetHead()
        {
            var viewpointType = GetTypeOrFail("TiltBrush.ViewpointScript");
            return (Transform)GetStaticProperty(viewpointType, "Head");
        }

        private static Vector3 TransformScenePoint(Vector3 position)
        {
            return GetSceneTranslation() + GetSceneRotation() * (GetSceneScale() * position);
        }

        private static Vector3 InverseTransformScenePoint(Vector3 position)
        {
            return Quaternion.Inverse(GetSceneRotation()) *
                ((position - GetSceneTranslation()) / GetSceneScale());
        }

        private static Vector3 GetPointerPosition()
        {
            var pointerType = GetTypeOrFail("TiltBrush.PointerManager");
            var pointerManager = GetStaticField(pointerType, "m_Instance");
            var mainPointer = GetInstanceProperty(pointerManager, "MainPointer");
            var component = mainPointer as Component;
            Assert.NotNull(component, "MainPointer is not a Component");
            return component.transform.position;
        }

        private static GameObject GetDropCam()
        {
            var sketchControls = GameObject.Find("SketchControls");
            Assert.NotNull(sketchControls, "SketchControls not found");
            var dropCamTransform = sketchControls.transform.Find("DropCam");
            Assert.NotNull(dropCamTransform, "DropCam not found under SketchControls");
            return dropCamTransform.gameObject;
        }

        private static Component FindSceneComponent(Type type)
        {
            foreach (UnityEngine.Object candidate in Resources.FindObjectsOfTypeAll(type))
            {
                if (candidate is Component component && component.gameObject.scene.isLoaded)
                {
                    return component;
                }
            }
            Assert.Fail($"Scene component not found: {type.FullName}");
            return null;
        }

        private static string GetSnapshotPath()
        {
            var appType = GetTypeOrFail("TiltBrush.App");
            var method = appType.GetMethod(
                "SnapshotPath",
                BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(method, "App.SnapshotPath not found");
            return (string)method.Invoke(null, null);
        }

        private static IEnumerator WaitFrames(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                yield return null;
            }
        }

        private static IEnumerator PrepareStationarySpectator()
        {
            yield return SendCommand("spectator.on");
            yield return WaitForSpectatorVisible(2f);
            yield return SendCommand("spectator.mode", "stationary");
        }

        private static IEnumerator WaitForSpectatorVisible(float timeoutSeconds)
        {
            float start = Time.realtimeSinceStartup;
            var dropCamType = GetTypeOrFail("TiltBrush.DropCamWidget");
            var dropCam = GetDropCam().GetComponent(dropCamType);
            Assert.NotNull(dropCam, "DropCamWidget component not found");
            while (!(bool)GetInstanceProperty(dropCam, "isVisible"))
            {
                if (Time.realtimeSinceStartup - start > timeoutSeconds)
                {
                    Assert.Fail("Timed out waiting for the spectator camera to become visible.");
                }
                yield return null;
            }
        }

        private static IEnumerator HideSpectatorNormally(float timeoutSeconds)
        {
            var dropCamType = GetTypeOrFail("TiltBrush.DropCamWidget");
            var dropCamObject = GetDropCam();
            var dropCam = dropCamObject.GetComponent(dropCamType);
            Assert.NotNull(dropCam, "DropCamWidget component not found");
            var show = dropCamType.GetMethod(
                "Show",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(bool), typeof(bool) },
                null);
            Assert.NotNull(show, "DropCamWidget.Show(bool, bool) not found");
            show.Invoke(dropCam, new object[] { false, false });

            float start = Time.realtimeSinceStartup;
            while (dropCamObject.activeSelf)
            {
                if (Time.realtimeSinceStartup - start > timeoutSeconds)
                {
                    Assert.Fail("Timed out waiting for the spectator camera to hide.");
                }
                yield return null;
            }
        }

        private static IEnumerator WaitForSpectatorDisplacement(
            Vector3 initialPosition, string mode, float timeoutSeconds)
        {
            var dropCam = GetDropCam();
            float start = Time.realtimeSinceStartup;
            while (Vector3.Distance(initialPosition, dropCam.transform.position) <= kEpsilon)
            {
                if (Time.realtimeSinceStartup - start > timeoutSeconds)
                {
                    Assert.Fail($"Timed out waiting for {mode} mode movement.");
                }
                yield return null;
            }
        }

        private static IEnumerator WaitForServerReady(float timeoutSeconds)
        {
            float start = Time.realtimeSinceStartup;
            string url = $"{kApiBaseUrl}/help/commands?raw";
            while (true)
            {
                using (var request = UnityWebRequest.Get(url))
                {
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success &&
                        !string.IsNullOrEmpty(request.downloadHandler.text))
                    {
                        yield break;
                    }
                }

                if (Time.realtimeSinceStartup - start > timeoutSeconds)
                {
                    Assert.Fail("Timed out waiting for HTTP API server. Ensure the Main scene is running.");
                }
                yield return null;
            }
        }

        private static IEnumerator WaitForRuntimeReady(float timeoutSeconds)
        {
            float start = Time.realtimeSinceStartup;
            while (true)
            {
                var apiType = GetTypeOrFail("TiltBrush.ApiManager");
                var sketchType = GetTypeOrFail("TiltBrush.SketchMemoryScript");
                var controlsType = GetTypeOrFail("TiltBrush.SketchControlsScript");
                var appType = GetTypeOrFail("TiltBrush.App");
                var pointerType = GetTypeOrFail("TiltBrush.PointerManager");
                var widgetType = GetTypeOrFail("TiltBrush.WidgetManager");

                var api = GetStaticProperty(apiType, "Instance");
                var sketch = GetStaticField(sketchType, "m_Instance");
                var controls = GetStaticField(controlsType, "m_Instance");
                var scene = GetStaticProperty(appType, "Scene");
                var pointer = GetStaticField(pointerType, "m_Instance");
                var widget = GetStaticField(widgetType, "m_Instance");
                var currentState = GetStaticProperty(appType, "CurrentState");
                object currentBrush = null;
                if (pointer != null)
                {
                    var mainPointer = GetInstanceProperty(pointer, "MainPointer");
                    if (mainPointer != null)
                    {
                        currentBrush = GetInstanceProperty(mainPointer, "CurrentBrush");
                    }
                }

                if (api != null &&
                    sketch != null &&
                    controls != null &&
                    scene != null &&
                    pointer != null &&
                    widget != null &&
                    string.Equals(currentState?.ToString(), "Standard", StringComparison.Ordinal) &&
                    currentBrush != null)
                {
                    yield break;
                }

                if (Time.realtimeSinceStartup - start > timeoutSeconds)
                {
                    Assert.Fail("Timed out waiting for the application and active brush to become ready.");
                }
                yield return null;
            }
        }

        private static IEnumerator WaitForApiQueueEmpty(float timeoutSeconds)
        {
            float start = Time.realtimeSinceStartup;
            var apiType = GetTypeOrFail("TiltBrush.ApiManager");
            var queueField = apiType.GetField("m_RequestedCommandQueue",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(queueField, "ApiManager queue field not found");
            while (true)
            {
                var api = GetStaticProperty(apiType, "Instance");
                var queue = (Queue)queueField.GetValue(api);
                if (queue.Count == 0)
                {
                    yield break;
                }
                if (Time.realtimeSinceStartup - start > timeoutSeconds)
                {
                    Assert.Fail("Timed out waiting for API command queue to drain.");
                }
                yield return null;
            }
        }

        private static IEnumerator SendCommand(string command, string parameters = null)
        {
            string url = $"{kApiBaseUrl}/api/v1?{command}";
            if (!string.IsNullOrEmpty(parameters))
            {
                url += "=" + UnityWebRequest.EscapeURL(parameters);
            }

            using (var request = UnityWebRequest.Get(url))
            {
                yield return request.SendWebRequest();
                Assert.AreEqual(UnityWebRequest.Result.Success, request.result,
                    $"HTTP command failed: {command} ({request.error})");
                Assert.AreEqual("", request.downloadHandler.text,
                    $"Commands must not return HTTP result bodies: {command}");
            }
            yield return WaitForApiQueueEmpty(2f);
        }

        private static IEnumerator EnsureReady()
        {
            if (s_Ready)
            {
                yield break;
            }

            if (SceneManager.GetActiveScene().name != kSceneName)
            {
                SceneManager.LoadScene(kSceneName);
                yield return null;
            }

            yield return WaitForServerReady(30f);
            yield return WaitForRuntimeReady(30f);
            s_Ready = true;
        }

        private static void AssertVector3Approx(Vector3 expected, Vector3 actual, float eps = kEpsilon)
        {
            Assert.LessOrEqual(Vector3.Distance(expected, actual), eps,
                $"Expected {expected}, got {actual}");
        }

        private static void AssertQuaternionApprox(Quaternion expected, Quaternion actual, float maxAngle = 0.5f)
        {
            float angle = Quaternion.Angle(expected, actual);
            Assert.LessOrEqual(angle, maxAngle, $"Expected rotation within {maxAngle} deg, got {angle} deg");
        }

        [UnityTest] public IEnumerator Cmd_DebugBrush() { yield return EnsureReady(); yield return SendCommand("debug.brush"); }
        [UnityTest] public IEnumerator Cmd_StrokesDebug() { yield return EnsureReady(); yield return SendCommand("strokes.debug"); }

        [UnityTest]
        public IEnumerator Http_MixedGetAndPostReturnsOnlyQueryAnswers()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.move.to", "1,2,3");
            var quality = GetStaticField(GetTypeOrFail("TiltBrush.QualityControls"), "m_Instance");
            bool automatic = (bool)GetInstanceProperty(quality, "AutomaticQualityEnabled");
            try
            {
                // quality.auto has a non-void C# return type. It still contributes
                // no response line, and both GET and POST commands still execute.
                string url = $"{kApiBaseUrl}/api/v1?query.command={Guid.NewGuid()}&quality.auto=false";
                var form = new WWWForm();
                form.AddField("brush.move.to", "5,4,3");
                form.AddField("query.command", Guid.NewGuid().ToString());
                using (var request = UnityWebRequest.Post(url, form))
                {
                    yield return request.SendWebRequest();
                    Assert.AreEqual(UnityWebRequest.Result.Success, request.result, request.error);
                    Assert.AreEqual("pending\npending", request.downloadHandler.text);
                }
                yield return WaitForApiQueueEmpty(2f);
                Assert.IsFalse((bool)GetInstanceProperty(quality, "AutomaticQualityEnabled"));
                AssertVector3Approx(new Vector3(5, 4, 3), GetBrushPosition());
            }
            finally
            {
                SetInstanceProperty(quality, "AutomaticQualityEnabled", automatic);
            }
        }

        [UnityTest]
        public IEnumerator Http_RejectedCommandReturnsEmptyBodyAndLogsFailure()
        {
            yield return EnsureReady();
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                "^model.pause: error: Model index 2147483647 is out of range"));
            yield return SendCommand("model.pause", "2147483647");
        }

        [UnityTest]
        public IEnumerator Http_ModelQueriesReturnImmediateAnswers()
        {
            yield return EnsureReady();
            foreach (var query in new[] { "query.model.playback", "query.model.viewpoints" })
            {
                foreach (var suffix in new[] { "", "=invalid", "=2147483647" })
                {
                    using (var request = UnityWebRequest.Get($"{kApiBaseUrl}/api/v1?{query}{suffix}"))
                    {
                        yield return request.SendWebRequest();
                        Assert.AreEqual(UnityWebRequest.Result.Success, request.result, request.error);
                        if (suffix == "=2147483647")
                            StringAssert.StartsWith("error: Model index 2147483647 is out of range", request.downloadHandler.text);
                        else
                            Assert.AreEqual("error: Expected a model index", request.downloadHandler.text);
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator ScriptedTool_DisablingActiveGestureClosesUndoGroup()
        {
            yield return EnsureReady();
            Type scriptedToolType = GetTypeOrFail("TiltBrush.ScriptedTool");
            Component scriptedTool = FindSceneComponent(scriptedToolType);
            bool wasActive = scriptedTool.gameObject.activeSelf;
            Type apiType = GetTypeOrFail("TiltBrush.ApiManager");
            object api = GetStaticProperty(apiType, "Instance");
            MethodInfo startUndo = apiType.GetMethod("StartUndo", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo endUndo = apiType.GetMethod("EndUndo", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo enableTool = scriptedToolType.GetMethod(
                "EnableTool", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(startUndo, "ApiManager.StartUndo not found");
            Assert.NotNull(endUndo, "ApiManager.EndUndo not found");
            Assert.NotNull(enableTool, "ScriptedTool.EnableTool not found");
            Type luaManagerType = GetTypeOrFail("TiltBrush.LuaManager");
            object luaManager = GetStaticProperty(luaManagerType, "Instance");
            if (!(bool)GetInstanceProperty(luaManager, "IsInitialized"))
            {
                MethodInfo initLua = luaManagerType.GetMethod(
                    "Init", BindingFlags.Public | BindingFlags.Instance);
                Assert.NotNull(initLua, "LuaManager.Init not found");
                initLua.Invoke(luaManager, new object[] { true });
            }

            try
            {
                startUndo.Invoke(api, null);
                SetInstanceField(scriptedTool, "m_WasClicked", true);

                enableTool.Invoke(scriptedTool, new object[] { false });

                Assert.IsFalse((bool)GetInstanceField(scriptedTool, "m_WasClicked"));
                Assert.IsNull(GetInstanceProperty(api, "ActiveUndo"));
            }
            finally
            {
                if (GetInstanceProperty(api, "ActiveUndo") != null)
                {
                    endUndo.Invoke(api, null);
                }
                SetInstanceField(scriptedTool, "m_WasClicked", false);
                if (wasActive)
                {
                    enableTool.Invoke(scriptedTool, new object[] { true });
                }
            }
        }

        [UnityTest]
        public IEnumerator Cmd_BrushMoveTo()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.move.to", "1,2,3");
            AssertVector3Approx(new Vector3(1, 2, 3), GetBrushPosition());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushMoveBy()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.home.reset");
            var origin = GetBrushPosition();
            yield return SendCommand("brush.move.by", "1,0,0");
            AssertVector3Approx(origin + new Vector3(1, 0, 0), GetBrushPosition());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushMoveForward()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.home.reset");
            var origin = GetBrushPosition();
            var originRot = GetBrushRotation();
            yield return SendCommand("brush.move", "1");
            AssertVector3Approx(origin + (originRot * Vector3.forward), GetBrushPosition());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushHomeSetReset()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.move.to", "2,2,2");
            yield return SendCommand("brush.home.set");
            yield return SendCommand("brush.move.by", "1,0,0");
            yield return SendCommand("brush.home.reset");
            AssertVector3Approx(new Vector3(2, 2, 2), GetBrushPosition());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushTransformStack()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.transform.push");
            var pushed = GetBrushPosition();
            yield return SendCommand("brush.move.by", "1,0,0");
            yield return SendCommand("brush.transform.pop");
            AssertVector3Approx(pushed, GetBrushPosition());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushTurnY()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.home.reset");
            var originRot = GetBrushRotation();
            yield return SendCommand("brush.turn.y", "45");
            AssertQuaternionApprox(originRot * Quaternion.AngleAxis(45, Vector3.up), GetBrushRotation());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushTurnX()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.home.reset");
            var originRot = GetBrushRotation();
            yield return SendCommand("brush.turn.x", "30");
            AssertQuaternionApprox(originRot * Quaternion.AngleAxis(30, Vector3.left), GetBrushRotation());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushTurnZ()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.home.reset");
            var originRot = GetBrushRotation();
            yield return SendCommand("brush.turn.z", "15");
            AssertQuaternionApprox(originRot * Quaternion.AngleAxis(15, Vector3.forward), GetBrushRotation());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushLookDirections()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.look.forwards");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.forward), 0.99f);
            yield return SendCommand("brush.look.up");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.up), 0.99f);
            yield return SendCommand("brush.look.down");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.down), 0.99f);
            yield return SendCommand("brush.look.left");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.left), 0.99f);
            yield return SendCommand("brush.look.right");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.right), 0.99f);
            yield return SendCommand("brush.look.backwards");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.back), 0.99f);
        }

        [UnityTest]
        public IEnumerator Cmd_BrushLookAt()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.move.to", "1,1,1");
            yield return SendCommand("brush.look.at", "2,1,1");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.right), 0.99f);
            yield return SendCommand("brush.look.at", "1,2,1");
            Assert.Greater(Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.up), 0.99f);

            Quaternion verticalRotation = GetBrushRotation();
            yield return SendCommand("brush.look.at", "1,1,1");
            AssertQuaternionApprox(verticalRotation, GetBrushRotation());

            object scenePose = GetScenePose();
            object activeCanvas = GetInstanceProperty(GetSceneScript(), "ActiveCanvas");
            object canvasLocalPose = GetInstanceProperty(activeCanvas, "LocalPose");
            var apiType = GetTypeOrFail("TiltBrush.ApiManager");
            var api = GetStaticProperty(apiType, "Instance");
            Quaternion brushRotation = GetBrushRotation();
            try
            {
                object scaledPose = GetScenePose();
                SetStructField(scaledPose, "scale", 1f);
                SetInstanceProperty(GetSceneScript(), "Pose", scaledPose);
                object scaledCanvasPose = GetInstanceProperty(activeCanvas, "LocalPose");
                SetStructField(scaledCanvasPose, "scale", 10000f);
                SetInstanceProperty(activeCanvas, "LocalPose", scaledCanvasPose);
                SetInstanceField(api, "BrushRotation", Quaternion.identity);

                var apiMethods = GetTypeOrFail("TiltBrush.ApiMethods");
                var brushLookAt = apiMethods.GetMethod(
                    "BrushLookAt",
                    BindingFlags.Public | BindingFlags.Static);
                Assert.NotNull(brushLookAt, "ApiMethods.BrushLookAt not found");
                brushLookAt.Invoke(
                    null,
                    new object[] { GetBrushPosition() + Vector3.right * 0.0005f });

                Assert.Greater(
                    Vector3.Dot(GetBrushRotation() * Vector3.forward, Vector3.right),
                    0.99f);
            }
            finally
            {
                SetInstanceProperty(GetSceneScript(), "Pose", scenePose);
                SetInstanceProperty(activeCanvas, "LocalPose", canvasLocalPose);
                SetInstanceField(api, "BrushRotation", brushRotation);
            }
        }

        [UnityTest]
        public IEnumerator Cmd_BrushLookAtKeepsRollForSameBearing()
        {
            yield return EnsureReady();
            var apiMethods = GetTypeOrFail("TiltBrush.ApiMethods");
            var brushLookAt = apiMethods.GetMethod(
                "BrushLookAt",
                BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(brushLookAt, "ApiMethods.BrushLookAt not found");
            Vector3 direction = new Vector3(0.0005f, 1, 0);

            brushLookAt.Invoke(null, new object[] { GetBrushPosition() + direction });
            Quaternion nearRotation = GetBrushRotation();
            brushLookAt.Invoke(null, new object[] { GetBrushPosition() + direction * 1000 });

            AssertQuaternionApprox(nearRotation, GetBrushRotation());
        }

        [UnityTest]
        public IEnumerator Cmd_BrushMoveToHand()
        {
            yield return EnsureReady();
            var pointerPos = GetPointerPosition();
            yield return SendCommand("brush.move.to.hand", "r");
            AssertVector3Approx(pointerPos, GetBrushPosition(), 0.1f);
        }

        [UnityTest]
        public IEnumerator Cmd_BrushDraw()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("brush.draw", "1");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 1);
        }

        [UnityTest]
        public IEnumerator Cmd_BrushNewStroke()
        {
            yield return EnsureReady();
            yield return SendCommand("brush.force.painting.on", "true");
            Assert.AreEqual("ForcedOn", GetForcePaintingMode("ForcePainting"));
            yield return SendCommand("brush.new.stroke");
            Assert.AreEqual("ForcedOn", GetForcePaintingMode("PreviousForcePaintingMode"));
            CollectionAssert.Contains(
                new[] { "ForceNewStroke", "WasForceNewStroke" },
                GetForcePaintingMode("ForcePainting"));
            yield return WaitFrames(2);
            Assert.AreEqual("ForcedOn", GetForcePaintingMode("ForcePainting"));
            yield return SendCommand("brush.force.painting.on", "false");
        }

        [UnityTest]
        public IEnumerator Cmd_DrawPath()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("draw.path", "[0,0,0],[1,0,0],[1,1,0],[0,1,0]");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 1);
        }

        [UnityTest]
        public IEnumerator Cmd_DrawStroke()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("draw.stroke", "[0,0,0,0,180,90,.75],[1,0,0,0,180,90,.75],[1,1,0,0,180,90,.75],[0,1,0,0,180,90,.75]");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 1);
        }

        [UnityTest]
        public IEnumerator Cmd_DrawPolygon()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("draw.polygon", "5,2.5,45");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 1);
        }

        [UnityTest]
        public IEnumerator Cmd_DrawText()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("draw.text", "hello");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 1);
        }

        [UnityTest]
        public IEnumerator Cmd_DrawPaths()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("draw.paths", "[[0,0,0],[1,0,0],[1,1,0]],[[0,0,-1],[-1,0,-1],[-1,1,-1]]");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 2);
        }

        [UnityTest]
        public IEnumerator Cmd_DrawSvgPath()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("draw.svg.path", "M 0 0 L 10 0 L 10 10 Z");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 1);
        }

        [UnityTest]
        public IEnumerator Cmd_DrawSvg()
        {
            yield return EnsureReady();
            int strokeCount = GetStrokeCount();
            yield return SendCommand("draw.svg", "<svg xmlns='http://www.w3.org/2000/svg'><path d='M 0 0 L 10 0 L 10 10 Z'/></svg>");
            Assert.GreaterOrEqual(GetStrokeCount(), strokeCount + 1);
        }

        [UnityTest]
        public IEnumerator Cmd_UserMoveTo()
        {
            yield return EnsureReady();
            yield return SendCommand("user.move.to", "1,1,1");
            AssertVector3Approx(new Vector3(-1, -1, -1), GetSceneTranslation());
        }

        [UnityTest]
        public IEnumerator Cmd_UserMoveBy()
        {
            yield return EnsureReady();
            yield return SendCommand("user.move.to", "1,1,1");
            yield return SendCommand("user.move.by", "1,0,0");
            AssertVector3Approx(new Vector3(-2, -1, -1), GetSceneTranslation());
        }

        [UnityTest]
        public IEnumerator Cmd_UserTurnY()
        {
            yield return EnsureReady();
            var initialRotation = GetSceneRotation();
            yield return SendCommand("user.turn.y", "45");
            AssertQuaternionApprox(
                initialRotation * Quaternion.AngleAxis(-45, Vector3.up), GetSceneRotation());
        }

        [UnityTest]
        public IEnumerator Cmd_UserDirection()
        {
            yield return EnsureReady();
            yield return SendCommand("user.move.to", "1,1,1");
            Vector3 userPosition = InverseTransformScenePoint(GetHead().position);
            var initialRotation = GetSceneRotation();
            yield return SendCommand("user.direction", "45,45,0");
            if (IsVr())
            {
                AssertQuaternionApprox(initialRotation, GetSceneRotation());
                yield break;
            }
            AssertQuaternionApprox(
                Quaternion.Euler(45, 45, 0),
                Quaternion.Inverse(GetSceneRotation()) * GetHead().rotation);
            AssertVector3Approx(userPosition, InverseTransformScenePoint(GetHead().position));
            yield return SendCommand("user.move.by", "0,0,0");
            AssertQuaternionApprox(
                Quaternion.Euler(45, 45, 0),
                Quaternion.Inverse(GetSceneRotation()) * GetHead().rotation);
        }

        [UnityTest]
        public IEnumerator Cmd_UserDirectionOnlyDisablesTiltProtectionWhenNeeded()
        {
            yield return EnsureReady();
            if (IsVr())
            {
                Assert.Ignore("User direction is a monoscopic-only command.");
            }

            object scene = GetSceneScript();
            object scenePose = GetScenePose();
            Transform head = GetHead();
            Quaternion previousHeadRotation = head.rotation;
            bool previousTiltProtection = (bool)GetInstanceField(scene, "disableTiltProtection");
            var apiMethods = GetTypeOrFail("TiltBrush.ApiMethods");
            var userDirection = apiMethods.GetMethod(
                "UserDirection",
                BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(userDirection, "ApiMethods.UserDirection not found");
            try
            {
                SetInstanceField(scene, "disableTiltProtection", false);
                yield return SendCommand("user.direction", "0,45,0");
                Assert.IsFalse((bool)GetInstanceField(scene, "disableTiltProtection"));

                yield return SendCommand("user.direction", "45,45,0");
                Assert.IsTrue((bool)GetInstanceField(scene, "disableTiltProtection"));

                SetInstanceProperty(scene, "Pose", scenePose);
                SetInstanceField(scene, "disableTiltProtection", false);
                head.rotation = Quaternion.Euler(30, 0, 0);
                userDirection.Invoke(null, new object[] { new Vector3(0, 45, 0) });
                Assert.IsTrue((bool)GetInstanceField(scene, "disableTiltProtection"));
            }
            finally
            {
                SetInstanceProperty(scene, "Pose", scenePose);
                head.rotation = previousHeadRotation;
                SetInstanceField(scene, "disableTiltProtection", previousTiltProtection);
            }
        }

        [UnityTest]
        public IEnumerator Cmd_UserLookAt()
        {
            yield return EnsureReady();
            yield return SendCommand("user.move.to", "1,1,1");
            var head = GetHead();
            var userPosition = InverseTransformScenePoint(head.position);
            var targetPosition = new Vector3(2, 1, 1);

            yield return SendCommand("user.look.at", "2,1,1");

            AssertVector3Approx(userPosition, InverseTransformScenePoint(head.position));
            var targetDirection = (TransformScenePoint(targetPosition) - head.position).normalized;
            var expectedDirection = head.forward;
            if (IsVr())
            {
                expectedDirection.y = 0;
                expectedDirection.Normalize();
                targetDirection.y = 0;
                targetDirection.Normalize();
            }
            Assert.Greater(Vector3.Dot(expectedDirection, targetDirection), 0.99f);

            object scenePose = GetScenePose();
            try
            {
                object scaledPose = GetScenePose();
                SetStructField(scaledPose, "scale", 10000f);
                SetInstanceProperty(GetSceneScript(), "Pose", scaledPose);

                userPosition = InverseTransformScenePoint(head.position);
                targetPosition = userPosition + Vector3.forward * 0.0005f;
                var apiMethods = GetTypeOrFail("TiltBrush.ApiMethods");
                var userLookAt = apiMethods.GetMethod(
                    "UserLookAt",
                    BindingFlags.Public | BindingFlags.Static);
                Assert.NotNull(userLookAt, "ApiMethods.UserLookAt not found");
                userLookAt.Invoke(null, new object[] { targetPosition });

                targetDirection = TransformScenePoint(targetPosition) - head.position;
                expectedDirection = head.forward;
                if (IsVr())
                {
                    expectedDirection.y = 0;
                    targetDirection.y = 0;
                }
                Assert.Greater(
                    Vector3.Dot(expectedDirection.normalized, targetDirection.normalized),
                    0.99f);
            }
            finally
            {
                SetInstanceProperty(GetSceneScript(), "Pose", scenePose);
            }
        }

        [UnityTest]
        public IEnumerator Cmd_UserLookAtOnlyDisablesTiltProtectionWhenNeeded()
        {
            yield return EnsureReady();
            if (IsVr())
            {
                Assert.Ignore("Monoscopic look-at tilt protection is not used in VR.");
            }

            object scene = GetSceneScript();
            object scenePose = GetScenePose();
            Transform head = GetHead();
            Quaternion previousHeadRotation = head.rotation;
            bool previousTiltProtection = (bool)GetInstanceField(scene, "disableTiltProtection");
            var apiMethods = GetTypeOrFail("TiltBrush.ApiMethods");
            var userLookAt = apiMethods.GetMethod(
                "UserLookAt",
                BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(userLookAt, "ApiMethods.UserLookAt not found");
            try
            {
                SetInstanceField(scene, "disableTiltProtection", false);
                Vector3 userPosition = InverseTransformScenePoint(GetHead().position);
                userLookAt.Invoke(null, new object[] { userPosition + Vector3.forward });
                Assert.IsFalse((bool)GetInstanceField(scene, "disableTiltProtection"));

                userPosition = InverseTransformScenePoint(GetHead().position);
                userLookAt.Invoke(null, new object[] {
                    userPosition + Vector3.forward + Vector3.up });
                Assert.IsTrue((bool)GetInstanceField(scene, "disableTiltProtection"));

                SetInstanceProperty(scene, "Pose", scenePose);
                SetInstanceField(scene, "disableTiltProtection", false);
                head.rotation = Quaternion.Euler(30, 0, 0);
                userPosition = InverseTransformScenePoint(head.position);
                userLookAt.Invoke(null, new object[] { userPosition + Vector3.forward });
                Assert.IsTrue((bool)GetInstanceField(scene, "disableTiltProtection"));
            }
            finally
            {
                SetInstanceProperty(scene, "Pose", scenePose);
                head.rotation = previousHeadRotation;
                SetInstanceField(scene, "disableTiltProtection", previousTiltProtection);
            }
        }

        [UnityTest]
        public IEnumerator Cmd_UserLookAtVerticalInVr()
        {
            yield return EnsureReady();
            if (!IsVr())
            {
                Assert.Ignore("Vertical user look-at is a VR-specific behavior.");
            }

            var userPosition = InverseTransformScenePoint(GetHead().position);
            var targetPosition = userPosition + Vector3.up;
            var sceneRotation = GetSceneRotation();
            var apiMethods = GetTypeOrFail("TiltBrush.ApiMethods");
            var userLookAt = apiMethods.GetMethod(
                "UserLookAt",
                BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(userLookAt, "ApiMethods.UserLookAt not found");

            userLookAt.Invoke(null, new object[] { targetPosition });

            AssertQuaternionApprox(sceneRotation, GetSceneRotation());

            var scenePose = GetScenePose();
            var head = GetHead();
            Quaternion headRotation = head.rotation;
            try
            {
                head.rotation = Quaternion.LookRotation(Vector3.up, Vector3.forward);
                Vector3 headBearing = Vector3.Cross(head.right, Vector3.up).normalized;
                userPosition = InverseTransformScenePoint(head.position);
                targetPosition = userPosition + Vector3.right;

                userLookAt.Invoke(null, new object[] { targetPosition });

                Vector3 targetDirection = TransformScenePoint(targetPosition) - head.position;
                targetDirection.y = 0;
                Assert.Greater(Vector3.Dot(headBearing, targetDirection.normalized), 0.99f);
            }
            finally
            {
                SetInstanceProperty(GetSceneScript(), "Pose", scenePose);
                head.rotation = headRotation;
            }
        }

        [UnityTest]
        public IEnumerator Cmd_SceneScaleTo()
        {
            yield return EnsureReady();
            yield return SendCommand("scene.scale.to", "0.5");
            Assert.AreEqual(0.5f, GetSceneScale(), kEpsilon);
        }

        [UnityTest]
        public IEnumerator Cmd_SceneScaleBy()
        {
            yield return EnsureReady();
            yield return SendCommand("scene.scale.to", "0.5");
            yield return SendCommand("scene.scale.by", "2");
            Assert.AreEqual(1.0f, GetSceneScale(), kEpsilon);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorOn()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            Assert.IsTrue(GetDropCam().activeSelf);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorOff()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            yield return SendCommand("spectator.off");
            Assert.IsFalse(GetDropCam().activeSelf);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorToggle()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            yield return SendCommand("spectator.mode", "stationary");
            yield return HideSpectatorNormally(2f);
            yield return SendCommand("spectator.toggle");
            var dropCamType = GetTypeOrFail("TiltBrush.DropCamWidget");
            var dropCam = GetDropCam().GetComponent(dropCamType);
            Assert.NotNull(dropCam, "DropCamWidget component not found");
            Assert.IsTrue((bool)GetInstanceProperty(dropCam, "isVisible"));
            Assert.IsTrue(Array.Exists(
                GetDropCam().GetComponentsInChildren<Renderer>(includeInactive: true),
                renderer => renderer.enabled));
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorToggleClearsVelocity()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var dropCamType = GetTypeOrFail("TiltBrush.DropCamWidget");
            var dropCam = GetDropCam().GetComponent(dropCamType);
            Assert.NotNull(dropCam, "DropCamWidget component not found");

            SetInstanceField(dropCam, "m_Velocity_LS", Vector3.one);
            SetInstanceField(dropCam, "m_AngularVelocity_LS", Vector3.one);
            yield return SendCommand("spectator.toggle");

            Assert.AreEqual(Vector3.zero, GetInstanceField(dropCam, "m_Velocity_LS"));
            Assert.AreEqual(Vector3.zero, GetInstanceField(dropCam, "m_AngularVelocity_LS"));
        }

        [UnityTest]
        public IEnumerator Cmd_CaptureDropCamRestoresState()
        {
            yield return EnsureReady();
            const string activeFilename = "http-api-test-dropcam-active.png";
            const string inactiveFilename = "http-api-test-dropcam-inactive.png";
            string activePath = Path.Combine(GetSnapshotPath(), activeFilename);
            string inactivePath = Path.Combine(GetSnapshotPath(), inactiveFilename);
            try
            {
                yield return PrepareStationarySpectator();
                var dropCam = GetDropCam();
                Vector3 position = dropCam.transform.position;
                Quaternion rotation = dropCam.transform.rotation;

                yield return SendCommand(
                    "capture.dropcam",
                    $"{activeFilename},64,64,false");

                Assert.IsTrue(dropCam.activeSelf);
                AssertVector3Approx(position, dropCam.transform.position);
                AssertQuaternionApprox(rotation, dropCam.transform.rotation);
                Assert.IsTrue(File.Exists(activePath));
                Assert.Greater(new FileInfo(activePath).Length, 0);

                yield return SendCommand("spectator.off");
                yield return SendCommand("spectator.mode", "slowFollow");
                dropCam.transform.SetPositionAndRotation(
                    dropCam.transform.position + new Vector3(1, 2, 3),
                    Quaternion.Euler(10, 20, 30));
                position = dropCam.transform.position;
                rotation = dropCam.transform.rotation;
                yield return SendCommand(
                    "capture.dropcam",
                    $"{inactiveFilename},64,64,false");

                Assert.IsFalse(dropCam.activeSelf);
                AssertVector3Approx(position, dropCam.transform.position);
                AssertQuaternionApprox(rotation, dropCam.transform.rotation);
                Assert.IsTrue(File.Exists(inactivePath));
                Assert.Greater(new FileInfo(inactivePath).Length, 0);
            }
            finally
            {
                if (File.Exists(activePath))
                {
                    File.Delete(activePath);
                }
                if (File.Exists(inactivePath))
                {
                    File.Delete(inactivePath);
                }
            }
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorMoveTo()
        {
            yield return EnsureReady();
            yield return PrepareStationarySpectator();
            yield return SendCommand("spectator.move.to", "5,5,5");
            AssertVector3Approx(new Vector3(5, 5, 5), GetDropCam().transform.position);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorMoveBy()
        {
            yield return EnsureReady();
            yield return PrepareStationarySpectator();
            yield return SendCommand("spectator.move.to", "5,5,5");
            yield return SendCommand("spectator.move.by", "1,0,-2");
            AssertVector3Approx(new Vector3(6, 5, 3), GetDropCam().transform.position);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorDirection()
        {
            yield return EnsureReady();
            yield return PrepareStationarySpectator();
            yield return SendCommand("spectator.direction", "45,45,0");
            AssertQuaternionApprox(Quaternion.Euler(45, 45, 0), GetDropCam().transform.rotation);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorTurnY()
        {
            yield return EnsureReady();
            yield return PrepareStationarySpectator();
            yield return SendCommand("spectator.direction", "0,0,0");
            yield return SendCommand("spectator.turn.y", "30");
            AssertQuaternionApprox(Quaternion.AngleAxis(30, Vector3.up), GetDropCam().transform.rotation);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorTurnX()
        {
            yield return EnsureReady();
            yield return PrepareStationarySpectator();
            yield return SendCommand("spectator.direction", "0,0,0");
            yield return SendCommand("spectator.turn.x", "15");
            AssertQuaternionApprox(Quaternion.AngleAxis(15, Vector3.left), GetDropCam().transform.rotation);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorTurnZ()
        {
            yield return EnsureReady();
            yield return PrepareStationarySpectator();
            yield return SendCommand("spectator.direction", "0,0,0");
            yield return SendCommand("spectator.turn.z", "10");
            AssertQuaternionApprox(Quaternion.AngleAxis(10, Vector3.forward), GetDropCam().transform.rotation);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorLookAt()
        {
            yield return EnsureReady();
            yield return PrepareStationarySpectator();
            yield return SendCommand("spectator.move.to", "1,2,3");
            yield return SendCommand("spectator.look.at", "0,0,0");
            yield return WaitFrames(2);
            var dropCam = GetDropCam();
            var expectedForward = (-dropCam.transform.position).normalized;
            Assert.Greater(Vector3.Dot(dropCam.transform.forward.normalized, expectedForward), 0.99f);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorModeStationary()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            yield return WaitForSpectatorVisible(2f);
            yield return SendCommand("spectator.mode", "wobble");
            var dropCam = GetDropCam();
            var movingPos = dropCam.transform.position;
            yield return WaitForSpectatorDisplacement(movingPos, "wobble", 2f);

            yield return SendCommand("spectator.mode", "stationary");
            var stationaryPos = dropCam.transform.position;
            yield return WaitFrames(2);
            AssertVector3Approx(stationaryPos, dropCam.transform.position);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorModeWobble()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            yield return WaitForSpectatorVisible(2f);
            yield return SendCommand("spectator.mode", "wobble");
            var dropCam = GetDropCam();
            var wobblePos = dropCam.transform.position;
            yield return WaitForSpectatorDisplacement(wobblePos, "wobble", 2f);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorModeCircular()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            yield return WaitForSpectatorVisible(2f);
            yield return SendCommand("spectator.mode", "circular");
            var dropCam = GetDropCam();
            var circularPos = dropCam.transform.position;
            yield return WaitForSpectatorDisplacement(circularPos, "circular", 2f);
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorModeSlowFollow()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            yield return WaitForSpectatorVisible(2f);
            yield return SendCommand("spectator.mode", "slowFollow");
            var dropCam = GetDropCam();
            var xrRig = GameObject.Find("Viewpoint/XRRig");
            Assert.NotNull(xrRig, "XRRig not found");
            var head = GetHead();
            var initialRigPosition = xrRig.transform.position;
            xrRig.transform.position += new Vector3(1, 0, 0);

            float start = Time.realtimeSinceStartup;
            while (Vector3.Distance(dropCam.transform.position, head.position) >= 0.5f &&
                Time.realtimeSinceStartup - start <= 5f)
            {
                yield return null;
            }
            bool converged = Vector3.Distance(dropCam.transform.position, head.position) < 0.5f;

            xrRig.transform.position = initialRigPosition;
            yield return SendCommand("spectator.mode", "stationary");
            Assert.IsTrue(converged, "Spectator camera did not converge on the head position.");
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorHidePanels()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var cam = GetDropCam().GetComponentInChildren<Camera>();
            Assert.NotNull(cam, "DropCam camera not found");
            yield return SendCommand("spectator.hide", "panels");
            Assert.AreEqual(0, cam.cullingMask & (1 << LayerMask.NameToLayer("Panels")));
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorHideWidgets()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var cam = GetDropCam().GetComponentInChildren<Camera>();
            Assert.NotNull(cam, "DropCam camera not found");
            yield return SendCommand("spectator.hide", "widgets");
            Assert.AreEqual(0, cam.cullingMask & (1 << LayerMask.NameToLayer("GrabWidgets")));
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorHideStrokes()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var cam = GetDropCam().GetComponentInChildren<Camera>();
            Assert.NotNull(cam, "DropCam camera not found");
            yield return SendCommand("spectator.hide", "strokes");
            Assert.AreEqual(0, cam.cullingMask & (1 << LayerMask.NameToLayer("MainCanvas")));
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorHideSelection()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var cam = GetDropCam().GetComponentInChildren<Camera>();
            Assert.NotNull(cam, "DropCam camera not found");
            yield return SendCommand("spectator.hide", "selection");
            Assert.AreEqual(0, cam.cullingMask & (1 << LayerMask.NameToLayer("SelectionCanvas")));
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorHideHeadset()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var cam = GetDropCam().GetComponentInChildren<Camera>();
            Assert.NotNull(cam, "DropCam camera not found");
            yield return SendCommand("spectator.hide", "headset");
            Assert.AreEqual(0, cam.cullingMask & (1 << LayerMask.NameToLayer("HeadMesh")));
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorHideUi()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var cam = GetDropCam().GetComponentInChildren<Camera>();
            Assert.NotNull(cam, "DropCam camera not found");
            yield return SendCommand("spectator.hide", "ui");
            Assert.AreEqual(0, cam.cullingMask & (1 << LayerMask.NameToLayer("UI")));
        }

        [UnityTest]
        public IEnumerator Cmd_SpectatorHideUserTools()
        {
            yield return EnsureReady();
            yield return SendCommand("spectator.on");
            var cam = GetDropCam().GetComponentInChildren<Camera>();
            Assert.NotNull(cam, "DropCam camera not found");
            yield return SendCommand("spectator.hide", "usertools");
            Assert.AreEqual(0, cam.cullingMask & (1 << LayerMask.NameToLayer("UserTools")));
        }
    }
}
