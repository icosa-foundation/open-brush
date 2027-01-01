// Copyright 2023 The Open Brush Authors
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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using MoonSharp.Interpreter;
using MoonSharp.Interpreter.Loaders;
using MoonSharp.Interpreter.Platforms;
using UnityEngine.Networking;

#if UNITY_EDITOR
using System.Reflection;
using MoonSharp.Interpreter.Interop;
#endif

namespace TiltBrush
{
    public enum ScriptCoordSpace
    {
        Default,
        Pointer,
        Canvas,
        Polar,
        Widget,
    }

    public enum LuaApiCategory
    {
        PointerScript = 0,    // Modifies the pointer position on every frame
        ToolScript = 1,       // A scriptable tool that can create strokes based on click/drag/release
        SymmetryScript = 2,   // Generates copies of each new stroke with different transforms
        BackgroundScript = 3, // A general script that is called every frame
        TriggerScript = 4,    // Called by an explicitly assigned interaction in View Only
        // Scripts that modify brush settings for each new stroke (JitterScript?) Maybe combine with Pointerscript
        // Scripts that modify existing strokes (RepaintScript?)
        // Scriptable Brush mesh generation (BrushScript?)
        // Same as above but applies to the current selection with maybe some logic based on index within selection
    }

    public static class LuaNames
    {
        // By using properties instead of constants, it makes it easier to track down usages in the editor

        // Special Tables

        public static string Parameters => "Parameters";
        public static string Settings => "Settings";
        public static string Colors => "Colors";
        public static string Brushes => "Brushes";

        // Widget Types

        public static string widgetTypeFloat => "float";
        public static string widgetTypeInt => "int";
        public static string widgetTypeToggle => "toggle";
        public static string widgetTypeColor => "color";
        public static string widgetTypeText => "text";
        public static string widgetTypeList => "list";
        public static string widgetTypeLayer => "layer";
        public static string widgetTypeBrush => "brush";
        public static string widgetTypeImage => "image";
        public static string widgetTypeVideo => "video";
        public static string widgetTypeModel => "model";
        public static string widgetTypeEnum => "enum";

        // Special Methods

        public static string Main => "Main";
        public static string OnTrigger => "OnTrigger";
        public static string Start => "Start";
        public static string End => "End";
        public static string ScriptNameString => "_ScriptName";
        public static string IsExampleScriptBool => "_IsExampleScript";
        public static string ToolPreviewType => "previewType";
        public static string ToolPreviewAxis => "previewAxis";
        public static string ToolPreviewInterval => "previewInterval";

        // Injected Toolscript properties

        public static string ToolScriptStartPoint => "startPoint";
        public static string ToolScriptEndPoint => "endPoint";
        public static string ToolScriptVector => "vector";
        public static string ToolScriptRotation => "rotation";
        public static string ToolScriptIsPreview => "isPreview";
    }

    public struct ScriptWidgetConfig
    {
        public string label;
        public string type;
        public DynValue min;
        public DynValue max;
        public DynValue defaultVal;
        public bool allowMultiple;
        public List<DynValue> items;
        public Type enumType;
    }

    public class LuaManager : MonoBehaviour
    {
        private FileWatcher m_FileWatcher;
        private static LuaManager m_Instance;
        private ApiManager apiManager;
        private static readonly string LuaFileExtension = ".lua";
        private string m_UserPluginsPath;

        public string UserPluginsPath() { return m_UserPluginsPath; }

        public List<LuaApiCategory> ApiCategories => Enum.GetValues(typeof(LuaApiCategory)).Cast<LuaApiCategory>().ToList();

        public List<string> BackgroundScriptsToRun;
        public int ScriptedWaveformSampleRate = 16000;

        [NonSerialized] public Dictionary<LuaApiCategory, SortedDictionary<string, Script>> Scripts;
        [NonSerialized] public Dictionary<LuaApiCategory, int> ActiveScripts;
        [NonSerialized] public bool PointerScriptsEnabled;
        [NonSerialized] public bool VisualizerScriptingEnabled;
        [NonSerialized] public bool BackgroundScriptsEnabled;
        private List<string> m_ScriptPathsToUpdate;
        private Dictionary<string, Script> m_ActiveBackgroundScripts;
        private Dictionary<string, Dictionary<string, ScriptWidgetConfig>> m_WidgetConfigs;
        // A trigger and a tool may have the same short name.
        private readonly Dictionary<string, string> m_TriggerSources = new();
        internal string LocalTriggerSource(string name) =>
            name != null && m_TriggerSources.TryGetValue(name, out var source) ? source : null;

        private readonly Dictionary<string, Dictionary<string, ScriptWidgetConfig>> m_TriggerConfigs = new();

        private TransformBuffers m_TransformBuffers;
        private bool m_TriggerWasPressed;
        private static readonly List<LuaTimer> m_Timers = new();

        public static LuaManager Instance => m_Instance;

        private LinkedList<LuaWebRequest> m_WebRequests;
        private bool m_IsInitialized;
        public bool IsInitialized => m_IsInitialized;
        public int TriggerScriptsRevision { get; private set; }

        private readonly List<PointerManager.ControlPoint> m_LatestToolScriptControlPoints = new();
        public ScriptCoordSpace LatestToolScriptControlPointSpace { get; private set; } = ScriptCoordSpace.Default;

        public string LuaModulesPath => Path.Join(UserPluginsPath(), "LuaModules");

        public struct ScriptTrTransform
        {
            public TrTransform Transform;
            public ScriptCoordSpace Space;
            public Color32? Color;

            public ScriptTrTransform(TrTransform transform, ScriptCoordSpace space)
            {
                Transform = transform;
                Space = space;
                Color = null;
            }

            public ScriptTrTransform(TrTransform transform, ScriptCoordSpace space, Color32 color)
            {
                Transform = transform;
                Space = space;
                Color = color;
            }
        }

        public class ToolScriptExecutionResult
        {
            public ToolScriptExecutionResult(
                PathListApiWrapper pathList,
                ScriptCoordSpace space,
                TrTransform baseTransformCs,
                List<List<TrTransform>> canvasTransforms,
                List<PointerManager.ControlPoint> previewControlPoints,
                float previewStrokeScale,
                Color? previewColor)
            {
                PathList = pathList;
                Space = space;
                BaseTransformCs = baseTransformCs;
                CanvasTransforms = canvasTransforms;
                PreviewControlPoints = previewControlPoints ?? new List<PointerManager.ControlPoint>();
                PreviewStrokeScale = previewStrokeScale;
                PreviewColor = previewColor;
            }

            public PathListApiWrapper PathList { get; }
            public ScriptCoordSpace Space { get; }
            public TrTransform BaseTransformCs { get; }
            public List<List<TrTransform>> CanvasTransforms { get; }
            public List<PointerManager.ControlPoint> PreviewControlPoints { get; }
            public float PreviewStrokeScale { get; }
            public Color? PreviewColor { get; }
        }

        public IReadOnlyList<PointerManager.ControlPoint> GetLatestToolScriptControlPoints()
        {
            return m_LatestToolScriptControlPoints;
        }

        private void SetLatestToolScriptControlPoints(IEnumerable<PointerManager.ControlPoint> controlPoints, ScriptCoordSpace space)
        {
            m_LatestToolScriptControlPoints.Clear();
            if (controlPoints != null)
            {
                m_LatestToolScriptControlPoints.AddRange(controlPoints);
            }
            LatestToolScriptControlPointSpace = space;
        }

        void Awake()
        {
            m_Instance = this;
            m_UserPluginsPath = Path.Combine(App.UserPath(), "Plugins");
            if (!Directory.Exists(m_UserPluginsPath))
            {
                Directory.CreateDirectory(m_UserPluginsPath);
            }
        }

        void OnDestroy()
        {
            if (m_Instance == this)
            {
                m_Timers.Clear();
                m_Instance = null;
            }
        }

        private void OnScriptsDirectoryChanged(object sender, FileSystemEventArgs e)
        {
            m_ScriptPathsToUpdate.Add(e.FullPath);
        }

        public void Init(bool immediate = false)
        {
            if (m_IsInitialized) return;
            if (immediate)
            {
                _InitImpl();
            }
            else
            {
                StartCoroutine(
                    OverlayManager.m_Instance.RunInCompositor(
                        OverlayType.LoadGeneric,
                        _InitImpl,
                        0.25f
                    )
                );
            }
        }

        private void _InitImpl()
        {
            m_WebRequests = new LinkedList<LuaWebRequest>();
            m_TransformBuffers = new TransformBuffers(128);
            m_ScriptPathsToUpdate = new List<string>();
            m_ActiveBackgroundScripts = new Dictionary<string, Script>();
            m_TriggerConfigs.Clear();
            m_TriggerSources.Clear();
            m_WidgetConfigs = new Dictionary<string, Dictionary<string, ScriptWidgetConfig>>();
            LuaCustomConverters.RegisterAll();
            UserData.RegisterAssembly();
            Script.GlobalOptions.Platform = new StandardPlatformAccessor();
            Scripts = new Dictionary<LuaApiCategory, SortedDictionary<string, Script>>();
            ActiveScripts = new Dictionary<LuaApiCategory, int>();
            foreach (var category in ApiCategories)
            {
                Scripts[category] = new SortedDictionary<string, Script>();
                ActiveScripts[category] = 0;
            }

            if (!Directory.Exists(LuaModulesPath))
            {
                Directory.CreateDirectory(LuaModulesPath);
            }

            CopyLuaModules();

            // Allow includes from Scripts/LuaModules
            Script.DefaultOptions.ScriptLoader = new OpenBrushScriptLoader();
            ((ScriptLoaderBase)Script.DefaultOptions.ScriptLoader).ModulePaths = new[]
            {
                Path.Join(LuaModulesPath, "?.lua")
            };

            LoadExampleScripts();
            LoadUserScripts();

            if (Directory.Exists(UserPluginsPath()))
            {
                m_FileWatcher = new FileWatcher(UserPluginsPath(), "*.lua");
                m_FileWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName;
                m_FileWatcher.FileChanged += OnScriptsDirectoryChanged;
                m_FileWatcher.FileCreated += OnScriptsDirectoryChanged;
                m_FileWatcher.FileDeleted += (sender, args) =>
                {
                    if (Path.GetFileName(args.FullPath).StartsWith("TriggerScript.", StringComparison.Ordinal))
                    {
                        OnScriptsDirectoryChanged(sender, args);
                    }
                };
                m_FileWatcher.EnableRaisingEvents = true;
            }

            var panel = (ScriptsPanel)PanelManager.m_Instance.GetPanelByType(BasePanel.PanelType.Scripts);
            try
            {
                panel?.InitScriptUiNav();
            }
            catch (Exception e)
            {
                Console.WriteLine(e);
            }
            ConfigureScriptButton(LuaApiCategory.PointerScript);
            ConfigureScriptButton(LuaApiCategory.SymmetryScript);
            ConfigureScriptButton(LuaApiCategory.ToolScript);
            m_IsInitialized = true;
        }

        public void CopyLuaModules()
        {
            // Copy built-in Lua Libraries to User's LuaModules directory
            var libraries = Resources.LoadAll<TextAsset>("LuaModules");
            foreach (var library in libraries)
            {
                var newFilename = Path.Join(LuaModulesPath, $"{library.name}.lua");
                if (!File.Exists(newFilename) || library.name == "__autocomplete") // Always overwrite autocomplete
                {
                    FileUtils.WriteTextFromResources($"LuaModules/{library.name}", newFilename);
                }
            }
        }

        public void SetBrushBufferSize(int size)
        {
            if (m_TransformBuffers.BrushBufferSize != size) ResizeBrushBuffer(size);
        }

        public void SetWandBufferSize(int size)
        {
            if (m_TransformBuffers.WandBufferSize != size) ResizeWandBuffer(size);
        }

        public void SetHeadBufferSize(int size)
        {
            if (m_TransformBuffers.HeadBufferSize != size) ResizeHeadBuffer(size);
        }

        public void ResizeBrushBuffer(int size)
        {
            m_TransformBuffers.BrushBufferSize = size;
        }

        public void ResizeWandBuffer(int size)
        {
            m_TransformBuffers.WandBufferSize = size;
        }

        public void ResizeHeadBuffer(int size)
        {
            m_TransformBuffers.HeadBufferSize = size;
        }

        private void Update()
        {
            // Embedded playback does not initialize the local plugin catalog.
            if (!m_IsInitialized)
            {
                if (m_TransformBuffers != null && SketchControlsScript.m_Instance.IsViewOnly)
                    RecordTrackedPoses();
                UpdateTimers(Time.time);
                return;
            }

            bool sceneIsReady = App.CurrentState == App.AppState.Standard;
            if (BackgroundScriptsToRun.Count > 0 && sceneIsReady)
            {
                // Pop one of the initial scripts and run it
                var panel = (ScriptsPanel)PanelManager.m_Instance.GetPanelByType(BasePanel.PanelType.Scripts);
                panel.BackgroundScriptsButton.IsToggledOn = true;
                BackgroundScriptsEnabled = true;
                var scriptName = BackgroundScriptsToRun[0];
                ActivateBackgroundScript(scriptName, true);
                BackgroundScriptsToRun.RemoveAt(0);
            }

            // Operate on a copy in case we are modified while iterating
            var scriptsToProcess = m_ScriptPathsToUpdate.ToList();
            m_ScriptPathsToUpdate.Clear();
            // Consume the queue of scripts that the FileListener reports have changed
            foreach (var path in scriptsToProcess)
            {
                var scriptFilename = Path.GetFileNameWithoutExtension(Path.GetFileName(path));
                var catMatch = TryGetCategoryFromScriptName(scriptFilename);
                if (catMatch.HasValue)
                {
                    var category = catMatch.Value;
                    var scriptName = scriptFilename.Substring(category.ToString().Length + 1);
                    if (category == LuaApiCategory.TriggerScript)
                    {
                        if (Scripts[category].TryGetValue(scriptName, out var previous))
                        {
                            UnsetAllTimers(previous);
                        }
                        m_TriggerConfigs.Remove(scriptName);
                        m_TriggerSources.Remove(scriptName);
                        if (Scripts[category].Remove(scriptName)) { ++TriggerScriptsRevision; }
                        if (File.Exists(path)) { LoadScriptFromPath(path); }
                        continue;
                    }
                    LoadScriptFromPath(path);
                    if (catMatch == LuaApiCategory.BackgroundScript)
                    {
                        if (m_ActiveBackgroundScripts.ContainsKey(scriptName))
                        {
                            InitScript(m_ActiveBackgroundScripts[scriptName]);
                        }
                    }
                    else
                    {
                        var activeScriptName = GetActiveScriptName(category);
                        ActiveScripts[category] = GetScriptNames(category).IndexOf(activeScriptName);
                        if (activeScriptName == scriptName)
                        {
                            InitScript(GetActiveScript(category));
                        }
                    }
                }
            }

            UpdateTimers(Time.time);

            // Consume the queue of WebRequests that are still active
            for (var node = m_WebRequests.First; node != null;)
            {
                var nextNode = node.Next;
                var req = node.Value;
                bool scriptHasEnded = req.script.Globals.Get("_scriptHasEnded").Boolean;
                if (!scriptHasEnded && !req.request.isDone)
                {
                    node = nextNode;
                    continue; // The only case where we don't remove the item from the queue
                }
                // Callbacks can invoke native APIs that throw. Remove completed requests before
                // invoking them so an exception cannot cause the callback to run again next frame.
                m_WebRequests.Remove(node);
                if (!scriptHasEnded)
                {
                    switch (req.request.result)
                    {
                        case UnityWebRequest.Result.ConnectionError:
                        case UnityWebRequest.Result.DataProcessingError:
                        case UnityWebRequest.Result.ProtocolError:
                            try { req.onError?.Call(req.request.error, req.context); }
                            catch (InterpreterException e) { LogLuaInterpreterError(req.script, req.onError.ToString(), e); }
                            break;
                        case UnityWebRequest.Result.Success:
                            string contentType = req.request.GetResponseHeader("Content-Type");
                            if (!WebRequestApiWrapper.IsContentTypeAllowed(
                                contentType, req.allowedResponseFileTypes))
                            {
                                string error =
                                    $"[LuaNetworkPolicy] Response from '{req.request.url}' has disallowed Content-Type '{contentType ?? "<missing>"}'.";
                                if (req.onError != null)
                                {
                                    try { req.onError.Call(error, req.context); }
                                    catch (InterpreterException e) { LogLuaInterpreterError(req.script, req.onError.ToString(), e); }
                                }
                                else
                                {
                                    LogLuaError(new UnauthorizedAccessException(error));
                                }
                                break;
                            }
                            try { req.onSuccess?.Call(req.request.downloadHandler.text, req.context); }
                            catch (InterpreterException e) { LogLuaInterpreterError(req.script, req.onSuccess.ToString(), e); }
                            break;
                    }
                }
                node = nextNode;
            }

            if (BackgroundScriptsEnabled) CallActiveBackgroundScripts(LuaNames.Main);
        }

        public void LoadUserScripts()
        {
            string[] files = AndroidDirectStorage.GetFilesWithExtension(
                UserPluginsPath(), LuaFileExtension, SearchOption.AllDirectories);
            foreach (string scriptPath in files)
            {
                LoadScriptFromPath(scriptPath);
            }
        }

        private void LoadExampleScripts()
        {
            var exampleScripts = Resources.LoadAll("LuaScriptExamples", typeof(TextAsset));
            foreach (var asset in exampleScripts)
            {
                var luaFile = (TextAsset)asset;
                LoadScriptFromString(luaFile.name, luaFile.text, isExampleScript: true);
            }
        }

        private LuaApiCategory? TryGetCategoryFromScriptName(string scriptFilename)
        {
            foreach (LuaApiCategory category in ApiCategories)
            {
                var categoryName = category.ToString();
                if (category == LuaApiCategory.TriggerScript)
                {
                    if (scriptFilename.StartsWith($"{categoryName}.", StringComparison.Ordinal) &&
                        scriptFilename.Length > categoryName.Length + 1) { return category; }
                    continue;
                }
                if (scriptFilename.StartsWith(categoryName)) return category;
            }
            return null;
        }

        public void LogLuaErrorRaisedByScript(string msg)
        {
            Debug.LogError($"Lua error: {msg}");
            ControllerConsoleScript.m_Instance.AddNewLine(msg, true, true);
        }

        public void LogLuaInterpreterError(Script script, string fnName, InterpreterException e)
        {
            string msg = e.DecoratedMessage ?? e.Message;
            _FormatAndLogLuaError(script, fnName, e, msg);
        }

        public void LogLuaCastError(Script script, string fnName, InvalidCastException e)
        {
            _FormatAndLogLuaError(script, fnName, e, e.Message);
        }

        public void LogGenericLuaError(Script script, string fnName, Exception e)
        {
            if (e is ScriptRuntimeException runtimeException)
            {
                LogLuaInterpreterError(script, fnName, runtimeException);
            }
            else if (e is InvalidCastException castException)
            {
                LogLuaCastError(script, fnName, castException);
            }
        }

        public static string ReformatLuaError(Script script, string fnName, string msg)
        {
            // Make the message more user friendly
            msg = msg.Replace("chunk_1:", "on line: ");
            // Replace the (line, char range) with just the line number itself
            msg = Regex.Replace(msg, @"(.+)\((\d+),.+\)(.+)", @"$1$2$3");
            return $"Error in {script.Globals.Get(LuaNames.ScriptNameString).String}.{fnName} {msg}";
        }

        private static void _FormatAndLogLuaError(Script script, string fnName, Exception e, string msg)
        {
            string errorMsg = ReformatLuaError(script, fnName, msg);
            LogLuaError(errorMsg, e);
        }

        public static void LogLuaError(string errorMsg, Exception e)
        {
            ControllerConsoleScript.m_Instance.AddNewLine(errorMsg, true, true);
            Debug.LogError($"{errorMsg}\n\n{e.StackTrace}\n\n");
        }

        public static void LogLuaError(Exception e)
        {
            LogLuaError(e.Message, e);
        }

        public static void LogLuaMessage(string s)
        {
            ControllerConsoleScript.m_Instance.AddNewLine(s, false, true);
            Debug.Log(s);
        }

        private string LoadScriptFromPath(string path)
        {
            Stream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            string contents;
            using (var sr = new StreamReader(fileStream)) contents = sr.ReadToEnd();
            fileStream.Close();
            string filename = Path.GetFileName(path);
            if (filename.StartsWith("__")) return null;
            return LoadScriptFromString(Path.GetFileNameWithoutExtension(filename), contents);
        }

        private string LoadScriptFromString(string scriptFilename, string contents, bool isExampleScript = false)
        {
            var catMatch = TryGetCategoryFromScriptName(scriptFilename);
            // Decide before running any Lua, including top-level parameter definitions.
            if (catMatch == LuaApiCategory.TriggerScript)
            {
                string name = scriptFilename.Substring(nameof(LuaApiCategory.TriggerScript).Length + 1);
                try
                {
                    var trigger = TriggerScriptBinding.Compile(contents, out var configs);
                    trigger.Globals[LuaNames.ScriptNameString] = name;
                    trigger.Globals[LuaNames.IsExampleScriptBool] = isExampleScript;
                    m_TriggerConfigs[name] = configs;
                    m_TriggerSources[name] = contents;
                    Scripts[LuaApiCategory.TriggerScript][name] = trigger;
                    ++TriggerScriptsRevision;
                    return name;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[TriggerScript] Cannot load {name}: {e.Message}");
                    return null;
                }
            }

            Script script = CreatePluginScript();
            InitScriptOnce(script); // Needs to be done early so Parameters can reference API classes
            string scriptName = null;

            try
            {
                script.DoString(contents);
            }
            catch (ScriptRuntimeException e)
            {
                LogLuaInterpreterError(script, $"(Runtime Error loading: {scriptFilename})", e);
                return null;
            }
            catch (SyntaxErrorException e)
            {
                LogLuaInterpreterError(script, $"(Syntax Error loading: {scriptFilename})", e);
                return null;
            }
            if (catMatch.HasValue)
            {
                var category = catMatch.Value;
                scriptName = scriptFilename.Substring(category.ToString().Length + 1);

                script.Globals[LuaNames.ScriptNameString] = scriptName;
                script.Globals[LuaNames.IsExampleScriptBool] = isExampleScript;

                Scripts[category][scriptName] = script;
                if (m_ActiveBackgroundScripts.ContainsKey(scriptName))
                {
                    m_ActiveBackgroundScripts[scriptName] = script;
                }
                try
                {
                    InitWidgetConfigs(script, scriptName);
                }
                catch (ScriptRuntimeException e)
                {
                    LogLuaInterpreterError(script, $"(ScriptRuntimeException InitScriptOnce: {scriptFilename})", e);
                    return null;
                }
            }
            return scriptName;
        }

        internal static Script CreatePluginScript()
        {
            Script script = new Script(CoreModules.Preset_SoftSandbox | CoreModules.LoadMethods);
            script.Globals["io"] = DynValue.Nil;
            script.Globals["load"] = DynValue.Nil;
            script.Globals["loadsafe"] = DynValue.Nil;
            script.Globals["loadfile"] = DynValue.Nil;
            script.Globals["loadfilesafe"] = DynValue.Nil;
            script.Globals["dofile"] = DynValue.Nil;
            return script;
        }

        // Embedded triggers can read controller history without loading local plugins.
        private TransformBuffers TrackedPoses
        {
            get
            {
                if (m_TransformBuffers == null)
                {
                    m_TransformBuffers = new TransformBuffers(128);
                    RecordTrackedPoses();
                }
                return m_TransformBuffers;
            }
        }

        private void RecordTrackedPoses()
        {
            var brush = InputManager.m_Instance.GetBrushControllerAttachPoint();
            var wand = InputManager.m_Instance.GetWandControllerAttachPoint();
            var head = ViewpointScript.Head;
            RecordPointerPositions(brush.position, brush.rotation, wand.position, wand.rotation,
                head.position, head.rotation);
        }

        public Vector3 GetPastBrushPos(int back)
        {
            return TrackedPoses.PastBrushTr(back).translation;
        }

        public Quaternion GetPastBrushRot(int back)
        {
            return TrackedPoses.PastBrushTr(back).rotation;
        }

        public Vector3 GetPastWandPos(int back)
        {
            return TrackedPoses.PastWandTr(back).translation;
        }

        public Quaternion GetPastWandRot(int back)
        {
            return TrackedPoses.PastWandTr(back).rotation;
        }

        public Vector3 GetPastHeadPos(int back)
        {
            return TrackedPoses.PastHeadTr(back).translation;
        }

        public Quaternion GetPastHeadRot(int back)
        {
            return TrackedPoses.PastHeadTr(back).rotation;
        }

        // Skips most error checking. Use for repeated redefinition.
        public void SetApiProperty(Script script, string cmd, object action)
        {
            var parts = cmd.Split(".");
            var tbl = script.Globals.Get(parts[0]);
            if (Equals(tbl, DynValue.Nil))
            {
                script.Globals.Set(parts[0], DynValue.NewTable(new Table(script)));
                tbl = script.Globals.Get(parts[0]);
            }
            tbl.Table[parts[1]] = action;
        }

        public void RegisterApiClass(Script script, string fnName, Type t, string prefix = null)
        {
            var target = script.Globals;
            if (prefix != null)
            {
                var container = script.Globals.Get(prefix).Table;
                if (container == null)
                {
                    script.Globals.Set(prefix, DynValue.NewTable(new Table(script)));
                    container = script.Globals.Get(prefix).Table;
                }
                target = container;
            }
            target[fnName] = t;

#if UNITY_EDITOR
            LuaDocsRegistration.RegisterForDocs(t);
#endif
        }

        private void RegisterApiClassOnTable(Script script, string tableName, Type t)
        {
            UserData.RegisterType(t);
            var api = UserData.CreateStatic(t).UserData;
            var tableValue = script.Globals.Get(tableName);
            if (tableValue.Type != DataType.Table)
            {
                tableValue = DynValue.NewTable(new Table(script));
                script.Globals.Set(tableName, tableValue);
            }

            var metaTable = tableValue.Table.MetaTable ?? new Table(script);
            metaTable.Set("__index", DynValue.NewCallback((context, args) =>
                api.Descriptor.Index(script, api.Object, args[1], false)));
            tableValue.Table.MetaTable = metaTable;

#if UNITY_EDITOR
            LuaDocsRegistration.RegisterForDocs(t);
#endif
        }

        public string GetActiveScriptName(LuaApiCategory category)
        {
            return GetScriptNames(category)[ActiveScripts[category]];
        }

        public Script GetActiveScript(LuaApiCategory category)
        {
            return Scripts[category][GetActiveScriptName(category)];
        }

        // Sketch metadata can only select a registered trigger by name. It never supplies
        // source, a filename to open or the name of a function to invoke.
        public Dictionary<string, ScriptWidgetConfig> GetTriggerConfigs(string name) =>
            name != null && m_TriggerConfigs.TryGetValue(name, out var configs) ? configs : null;

        internal string GetTriggerDescription(string name) =>
            name != null && Scripts != null && Scripts.TryGetValue(LuaApiCategory.TriggerScript, out var triggers) &&
            triggers.TryGetValue(name, out var script) ? GetScriptDescription(script) : null;

        internal static string GetScriptDescription(Script script)
        {
            var settings = script?.Globals.Get(LuaNames.Settings);
            var description = settings?.Type == DataType.Table ? settings.Table.Get("description") : null;
            return description?.Type == DataType.String && !string.IsNullOrWhiteSpace(description.String)
                ? description.String : null;
        }

        // Persist plain values only. The locally installed script supplies the schema and defaults.
        internal static string EncodeTriggerParameter(DynValue value)
        {
            if (value.Type == DataType.Number)
                return value.Number.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            if (value.Type == DataType.Boolean) return value.Boolean.ToString();
            if (value.Type == DataType.UserData)
            {
                var obj = value.UserData.Object;
                if (obj is ColorApiWrapper color) return $"#{ColorUtility.ToHtmlStringRGBA(color._Color)}";
                if (obj is Enum) return obj.ToString();
            }
            return value.String;
        }

        internal static DynValue TriggerParameterValue(ScriptWidgetConfig config,
            Dictionary<string, string> parameters, Dictionary<string, CanvasScript> layers, string key,
            Dictionary<string, CanvasScript[]> layerLists = null)
        {
            if (string.Equals(config.type, LuaNames.widgetTypeLayer, StringComparison.OrdinalIgnoreCase))
            {
                if (config.allowMultiple)
                {
                    if (layerLists == null || !layerLists.TryGetValue(key, out var selected))
                        return config.defaultVal;
                    var ordered = App.Scene.LayerCanvases.Where(selected.Contains).ToList();
                    return DistributedLuaApi.Wrap(new LayerListApiWrapper(ordered));
                }
                // Never interpret an old untyped string as a live layer index.
                return layers != null && layers.TryGetValue(key, out var layer) && layer != null
                    ? DistributedLuaApi.Wrap(new LayerApiWrapper(layer)) : config.defaultVal;
            }
            if (parameters == null || !parameters.TryGetValue(key, out var text) || text == null)
                return config.defaultVal;

            // A sketch can outlive a version of its script.
            switch (config.type.ToLowerInvariant())
            {
                case "float":
                case "int":
                    if (float.TryParse(text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float number) &&
                        !float.IsNaN(number) && !float.IsInfinity(number))
                    {
                        number = Mathf.Clamp(number, (float)config.min.Number, (float)config.max.Number);
                        return DynValue.NewNumber(config.type == "int" ? Mathf.Round(number) : number);
                    }
                    break;
                case "toggle":
                    if (bool.TryParse(text, out bool flag)) return DynValue.NewBoolean(flag);
                    break;
                case "color":
                    if (ColorUtility.TryParseHtmlString(text, out var color))
                        return DistributedLuaApi.Wrap(new ColorApiWrapper(color));
                    break;
                case "list":
                    if (config.items.Any(item => item.String == text)) return DynValue.NewString(text);
                    break;
                default:
                    return DynValue.NewString(text);
            }
            return config.defaultVal;
        }

        public bool RunTriggerScript(string name, Dictionary<string, string> parameters = null,
            Dictionary<string, CanvasScript> layers = null, Dictionary<string, CanvasScript[]> layerLists = null)
        {
            if (string.IsNullOrEmpty(name)) { return false; }
            try
            {
                Init(immediate: true);
                if (!Scripts[LuaApiCategory.TriggerScript].TryGetValue(name, out var script))
                {
                    var label = new UnityEngine.Localization.LocalizedString("Strings", "TRIGGER_SCRIPT_MISSING");
                    ControllerConsoleScript.m_Instance.AddNewLine($"{label.GetLocalizedString()} {name}");
                    return false;
                }
                InvokeTrigger(script, GetTriggerConfigs(name), parameters, layers, layerLists);
                return true;
            }
            catch (Exception e)
            {
                LogLuaError($"[TriggerScript] {name}.OnTrigger: {e.Message}", e);
                return false;
            }
        }

        internal static void InvokeTrigger(Script script, Dictionary<string, ScriptWidgetConfig> configs,
            Dictionary<string, string> parameters, Dictionary<string, CanvasScript> layers,
            Dictionary<string, CanvasScript[]> layerLists = null)
        {
            var callback = script.Globals.Get(LuaNames.OnTrigger).Function;
            if (configs.Count == 0)
            {
                callback.Call();
                return;
            }
            var values = new Table(script);
            foreach (var pair in configs)
            {
                values.Set(pair.Key, TriggerParameterValue(pair.Value, parameters, layers, pair.Key, layerLists));
            }
            CallWithParameters(callback, DynValue.NewTable(values));
        }

        internal static void CallWithParameters(Closure callback, DynValue parameters)
        {
            var script = callback.OwnerScript;
            var previous = script.Globals.Get(LuaNames.Parameters);
            script.Globals.Set(LuaNames.Parameters, parameters);
            try { callback.Call(); }
            finally { script.Globals.Set(LuaNames.Parameters, previous); }
        }

        private DynValue _CallScript(Script script, string fnName)
        {
            Closure activeFunction = script.Globals.Get(fnName).Function;
            DynValue result = DynValue.Nil;
            if (activeFunction != null)
            {
                try
                {
                    result = activeFunction.Call();
                }
                catch (InterpreterException e)
                {
                    LogLuaInterpreterError(script, fnName, e);
                }
                catch (InvalidCastException e)
                {
                    LogLuaCastError(script, fnName, e);
                }
            }
            return result;
        }

        public void EndActiveScript(LuaApiCategory category)
        {
            var script = GetActiveScript(category);
            EndScript(script);
        }

        public void EndScript(Script script)
        {
            if (script.Globals.Get("_scriptHasBeenInitialized").Boolean)
            {
                _CallScript(script, LuaNames.End);
                if (Scripts[LuaApiCategory.SymmetryScript].Values.Contains(script))
                {
                    PointerManager.m_Instance.SymmetryWidget.ClearScriptedGuideBeams();
                }
                ApiMethods.ForcePaintingOn(false);
                ApiMethods.ForcePaintingOff(false);
                UnsetAllTimers(script);
                script.Globals.Set("_scriptHasBeenInitialized", DynValue.False);
                script.Globals.Set("_scriptHasEnded", DynValue.True);
            }
        }

        private void CallActiveBackgroundScripts(string fnName)
        {
            foreach (var script in m_ActiveBackgroundScripts.Values)
            {
                _CallScript(script, fnName);
            }
        }

        private bool CallActivePointerScript(string fnName, out ScriptTrTransform result)
        {
            var script = GetActiveScript(LuaApiCategory.PointerScript);
            DynValue luaReturnValue = _CallScript(script, fnName);
            var space = _GetSpaceForActiveScript(LuaApiCategory.PointerScript);
            try
            {
                Table tbl = luaReturnValue.Table;
                if (!luaReturnValue.IsNil())
                {
                    result = new ScriptTrTransform(
                        luaReturnValue.ToObject<TrTransform>(), space);
                    return true;
                }
            }
            catch (InvalidCastException e)
            {
                LogLuaCastError(script, fnName, e);
            }
            result = default;
            return false;
        }

        public PathListApiWrapper CallActiveToolScript(string fnName)
        {
            var script = GetActiveScript(LuaApiCategory.ToolScript);
            DynValue result = _CallScript(script, fnName);
            PathListApiWrapper pathListWrapper = null;

            if (result.Table != null)
            {
                // It's a lua array
                var trList = result.Table.Values.Select(v => v.ToObject<TrTransform>()).ToList();
                var path = new PathApiWrapper(trList);
                pathListWrapper = new PathListApiWrapper(path);
            }
            else
            {
                // It's either a multipath or path
                try
                {
                    // Try to cast to multipath first
                    pathListWrapper = result.ToObject<PathListApiWrapper>();
                }
                catch (Exception)
                {
                    try
                    {
                        // If that fails, try to cast to path
                        var pathWrapper = result.ToObject<PathApiWrapper>();
                        // and wrap it as a multipath
                        pathListWrapper = new PathListApiWrapper(pathWrapper);
                    }
                    catch (Exception e)
                    {
                        // If neither then log the error
                        LogGenericLuaError(script, fnName, e);
                    }
                }
            }
            if (pathListWrapper != null)
            {
                pathListWrapper._Space = _GetSpaceForActiveScript(LuaApiCategory.ToolScript);
            }
            return pathListWrapper;
        }

        public IPathApiWrapper CallActiveSymmetryScript(string fnName)
        {
            var script = GetActiveScript(LuaApiCategory.SymmetryScript);
            IPathApiWrapper wrapper = null;
            try
            {
                DynValue result = _CallScript(script, fnName);
                if (result.Table != null) // It's a lua array
                {
                    var trList = result.Table.Values.Select(v => v.ToObject<TrTransform>()).ToList();
                    wrapper = new PathApiWrapper(trList);
                }
                else // It's hopefully an IPathApiWrapper instance
                {
                    if (result.UserData?.Descriptor?.Type == typeof(MatrixListApiWrapper))
                    {
                        wrapper = result.ToObject<MatrixListApiWrapper>();
                    }
                    else if (result.UserData?.Descriptor?.Type == typeof(PathApiWrapper))
                    {
                        wrapper = result.ToObject<PathApiWrapper>();
                    }
                }
            }
            catch (InvalidCastException e)
            {
                LogLuaCastError(script, fnName, e);
            }

            if (wrapper == null)
            {
                wrapper = new PathApiWrapper();
            }

            wrapper._Space = _GetSpaceForActiveScript(LuaApiCategory.SymmetryScript);
            return wrapper;
        }

        public DynValue GetSettingForActiveScript(LuaApiCategory category, string key)
        {
            var script = GetActiveScript(category);
            var settings = script.Globals.Get(LuaNames.Settings);
            return settings?.Table?.Get(key);
        }

        private ScriptCoordSpace _GetSpaceForActiveScript(LuaApiCategory category)
        {
            ScriptCoordSpace space = ScriptCoordSpace.Default;
            var spaceVal = GetSettingForActiveScript(category, "space");
            if (spaceVal != null)
            {
                Enum.TryParse(spaceVal.String, true, out space);
            }
            return space;
        }

        public void SetActiveScriptByName(LuaApiCategory category, string scriptName)
        {
            int index = GetScriptNames(category).IndexOf(scriptName);
            if (index != -1)
            {
                _EndPreviousScript(category);
                _SetActiveScript(category, index);
            }
        }

        public void ChangeCurrentScript(LuaApiCategory category, int increment)
        {
            if (Scripts[category].Count == 0) return;
            _EndPreviousScript(category);
            int index = (int)Mathf.Repeat(ActiveScripts[category] + increment, Scripts[category].Count);
            _SetActiveScript(category, index);
        }

        private void _EndPreviousScript(LuaApiCategory category)
        {
            var previousScript = GetActiveScript(category);
            EndScript(previousScript);
            if (category == LuaApiCategory.SymmetryScript && IsCategoryActive(category))
            {
                PointerManager.m_Instance.MainPointer.transform.SetUniformScale(1);
            }
        }

        private void _SetActiveScript(LuaApiCategory category, int index)
        {
            ActiveScripts[category] = index;
            var script = GetActiveScript(category);
            if (IsCategoryActive(category)) InitScript(script);
            ConfigureScriptButton(category);
        }

        public bool IsAnyCategoryActive()
        {
            bool result = false;
            foreach (var category in Enum.GetValues(typeof(LuaApiCategory)).Cast<LuaApiCategory>())
            {
                result |= IsCategoryActive(category);
            }
            return result;
        }

        public bool IsCategoryActive(LuaApiCategory category)
        {
            // We have booleans for Background and Pointer scripts
            // For symmetry and tool scripts, the UI buttons bypass LuaManager to activate the mode
            // So we have to query their status more indirectly.
            switch (category)
            {
                case LuaApiCategory.BackgroundScript:
                    return BackgroundScriptsEnabled;
                case LuaApiCategory.PointerScript:
                    return PointerScriptsEnabled;
                case LuaApiCategory.SymmetryScript:
                    return PointerManager.m_Instance.CurrentSymmetryMode == PointerManager.SymmetryMode.ScriptedSymmetryMode;
                case LuaApiCategory.ToolScript:
                    return SketchSurfacePanel.m_Instance.GetCurrentToolType() == BaseTool.ToolType.ScriptedTool;
            }
            return false;
        }

        public void ConfigureScriptButton(LuaApiCategory category)
        {
            var script = GetActiveScript(category);
            var scriptName = script.Globals.Get(LuaNames.ScriptNameString).String;
            var panel = (ScriptsPanel)PanelManager.m_Instance.GetPanelByType(BasePanel.PanelType.Scripts);
            panel?.ConfigureScriptButton(category, scriptName, GetScriptDescription(script));
        }

        public void InitScriptOnce(Script script)
        {
            script.Options.DebugPrint = LogLuaMessage;

            // Ensure we don't trigger doc generation
            // (mainly if domain reload is disabled in the editor)
            LuaDocsRegistration.ApiDocClasses = null;

            RegisterApiClasses(script);
        }

        public void InitScript(Script script)
        {
            if (!script.Globals.Get("_scriptHasBeenInitialized").Boolean)
            {
                if (Scripts[LuaApiCategory.SymmetryScript].Values.Contains(script))
                {
                    PointerManager.m_Instance.SymmetryWidget.ClearScriptedGuideBeams();
                }
                var scriptName = script.Globals.Get(LuaNames.ScriptNameString).String;
                var configs = GetWidgetConfigs(scriptName);
                foreach (var config in configs)
                {
                    // Ensure the value is set
                    GetOrSetWidgetCurrentValue(script, config.Key, config.Value);
                }
                script.Globals.Set("_scriptHasBeenInitialized", DynValue.True); // Used by EndScript
                script.Globals.Set("_scriptHasEnded", DynValue.False);
                _CallScript(script, LuaNames.Start);
            }
        }

        public void RegisterApiClasses(Script script)
        {
            RegisterApiClass(script, "App", typeof(AppApiWrapper));
            RegisterApiClass(script, "Bounds", typeof(BoundsApiWrapper));
            RegisterApiClass(script, "Brush", typeof(BrushApiWrapper));
            RegisterApiClass(script, "CameraPath", typeof(CameraPathApiWrapper));
            RegisterApiClass(script, "CameraPathKnot", typeof(CameraPathKnotApiWrapper));
            RegisterApiClass(script, "CameraPathKnotList", typeof(CameraPathKnotListApiWrapper));
            RegisterApiClass(script, "CameraPathList", typeof(CameraPathListApiWrapper));
            RegisterApiClass(script, "CameraPathSample", typeof(CameraPathSampleApiWrapper));
            RegisterApiClass(script, "Color", typeof(ColorApiWrapper));
            RegisterApiClass(script, "Environment", typeof(EnvironmentApiWrapper));
            RegisterApiClass(script, "EnvironmentList", typeof(EnvironmentListApiWrapper));
            RegisterApiClass(script, "Easing", typeof(EasingApiWrapper));
            RegisterApiClass(script, "Group", typeof(GroupApiWrapper));
            RegisterApiClass(script, "GroupList", typeof(GroupListApiWrapper));
            RegisterApiClass(script, "Guide", typeof(GuideApiWrapper));
            RegisterApiClass(script, "GuideList", typeof(GuideListApiWrapper));
            RegisterApiClass(script, "Headset", typeof(HeadsetApiWrapper));
            RegisterApiClass(script, "Image", typeof(ImageApiWrapper));
            RegisterApiClass(script, "ImageList", typeof(ImageListApiWrapper));
            RegisterApiClass(script, "Layer", typeof(LayerApiWrapper));
            RegisterApiClass(script, "LayerList", typeof(LayerListApiWrapper));
            RegisterApiClass(script, "Math", typeof(MathApiWrapper));
            RegisterApiClass(script, "Matrix", typeof(MatrixApiWrapper));
            RegisterApiClass(script, "MatrixList", typeof(MatrixListApiWrapper));
            RegisterApiClass(script, "Model", typeof(ModelApiWrapper));
            RegisterApiClass(script, "ModelList", typeof(ModelListApiWrapper));
            RegisterApiClass(script, "Path", typeof(PathApiWrapper));
            RegisterApiClass(script, "PathList", typeof(PathListApiWrapper));
            RegisterApiClass(script, "ControlPoint", typeof(ControlPointApiWrapper));
            RegisterApiClass(script, "ControlPointList", typeof(ControlPointListApiWrapper));
            RegisterApiClass(script, "Path2d", typeof(Path2dApiWrapper));
            RegisterApiClass(script, "Pointer", typeof(PointerApiWrapper));
            RegisterApiClass(script, "Random", typeof(RandomApiWrapper));
            RegisterApiClass(script, "Rotation", typeof(RotationApiWrapper));
            RegisterApiClass(script, "Selection", typeof(SelectionApiWrapper));
            RegisterApiClass(script, "Sketch", typeof(SketchApiWrapper));
            RegisterApiClass(script, "Spectator", typeof(SpectatorApiWrapper));
            RegisterApiClass(script, "Stroke", typeof(StrokeApiWrapper));
            RegisterApiClass(script, "StrokeList", typeof(StrokeListApiWrapper));
            RegisterApiClass(script, "Svg", typeof(SvgApiWrapper));
            RegisterApiClass(script, "Symmetry", typeof(SymmetryApiWrapper));
            RegisterApiClass(script, "SymmetrySettings", typeof(SymmetrySettingsApiWrapper));
            RegisterApiClass(script, "Timer", typeof(TimerApiWrapper));
            RegisterApiClass(script, "Transform", typeof(TransformApiWrapper));
            // RegisterApiClass(script, "Turtle", typeof(TurtleApiWrapper));
            RegisterApiClass(script, "User", typeof(UserApiWrapper));
            RegisterApiClass(script, "Vector2", typeof(Vector2ApiWrapper));
            RegisterApiClass(script, "Vector3", typeof(Vector3ApiWrapper));
            RegisterApiClass(script, "Vector4", typeof(Vector4ApiWrapper));
            RegisterApiClass(script, "Video", typeof(VideoApiWrapper));
            RegisterApiClass(script, "VideoList", typeof(VideoListApiWrapper));
            RegisterApiClass(script, "Visualizer", typeof(VisualizerApiWrapper));
            RegisterApiClass(script, "Vox", typeof(VoxApiWrapper));
            RegisterApiClass(script, "Wand", typeof(WandApiWrapper));
            RegisterApiClass(script, "Waveform", typeof(WaveformApiWrapper));
            RegisterApiClass(script, "WebRequest", typeof(WebRequestApiWrapper));
            // Tool is also populated with per-frame Tool Script state by SetApiProperty.
            // Keep it as a table and fall back to the static helper API for missing keys.
            RegisterApiClassOnTable(script, "Tool", typeof(ToolApiWrapper));

            // TODO Proxy this.
            UserData.RegisterType<Texture2D>();

            RegisterApiEnum(script, "SymmetryMode", typeof(SymmetryMode));
            RegisterApiEnum(script, "SymmetryLineFamily", typeof(SymmetryLineFamily));
            RegisterApiEnum(script, "SymmetryPenroseTiles", typeof(SymmetryPenroseTiles));
            RegisterApiEnum(script, "SymmetryPointType", typeof(SymmetryPointType));
            RegisterApiEnum(script, "SymmetryWallpaperType", typeof(SymmetryWallpaperType));
            RegisterApiEnum(script, "SymmetryPointerPaintMode", typeof(SymmetryPointerPaintMode));
            RegisterApiEnum(script, "ColorOverrideMode", typeof(ColorOverrideMode));

        }

        public void RegisterApiEnum(Script script, string name, Type t, string prefix = null)
        {
            UserData.RegisterType(t);
            script.Globals[name] = UserData.CreateStatic(t);
#if UNITY_EDITOR
            LuaDocsRegistration.RegisterForDocs(t);
#endif
        }

        public void EnablePointerScript(bool enable)
        {
            PointerScriptsEnabled = enable;
            if (enable)
            {
                InitScript(GetActiveScript(LuaApiCategory.PointerScript));
            }
            else
            {
                EndActiveScript(LuaApiCategory.PointerScript);
            }
        }

        public void EnableBackgroundScripts(bool enable)
        {
            BackgroundScriptsEnabled = enable;
            if (enable)
            {
                foreach (var script in m_ActiveBackgroundScripts.Values)
                {
                    InitScript(script);
                }
            }
            else
            {
                foreach (var script in m_ActiveBackgroundScripts.Values)
                {
                    EndScript(script);
                }
            }
        }

        public List<string> GetScriptNames(LuaApiCategory category)
        {
            if (Scripts != null && Scripts.Count > 0)
            {
                return Scripts[category].Keys.ToList();
            }
            else
            {
                return new List<string>();
            }
        }

        public void InitWidgetConfigs(Script script, string scriptName)
        {
            m_WidgetConfigs[scriptName] = ReadWidgetConfigs(script);
        }

        internal static Dictionary<string, ScriptWidgetConfig> ReadWidgetConfigs(Script script, bool distributed = false)
        {
            var configs = new Dictionary<string, ScriptWidgetConfig>();
            var paramsDynVal = script.Globals.Get(LuaNames.Parameters);
            if (!paramsDynVal.IsNil())
            {
                foreach (var pair in paramsDynVal.Table.Pairs)
                {
                    var config = new ScriptWidgetConfig();
                    config.label = pair.Value.Table.Get("label").String;
                    config.min = pair.Value.Table.Get("min").Clone();
                    config.max = pair.Value.Table.Get("max").Clone();
                    var typeDynVal = pair.Value.Table.Get("type");
                    if (distributed && typeDynVal.String is not ("int" or "float" or "toggle" or "text" or
                        "list" or "layer" or "color"))
                    {
                        throw new ScriptRuntimeException("Unsupported distributed parameter type");
                    }
                    if (typeDynVal.UserData != null)
                    {
                        // type can be an enum
                        config.type = "enum";
                        config.enumType = typeDynVal.UserData.Descriptor.Type;
                        config.defaultVal = UserData.Create(config.enumType.GetEnumValues().GetValue(0));
                    }
                    else
                    {
                        // If it's not an enu, then it's a string
                        config.type = typeDynVal.String;
                        config.items = pair.Value.Table.Get("items")?.Table?.Values?.ToList();
                        config.defaultVal = pair.Value.Table.Get("default").Clone();
                        config.allowMultiple = config.type == LuaNames.widgetTypeLayer &&
                            pair.Value.Table.Get("allowMultiple").Boolean;
                        if (config.allowMultiple && !(config.defaultVal.UserData?.Object is LayerListApiWrapper))
                        {
                            var empty = new LayerListApiWrapper();
                            config.defaultVal = distributed ? DistributedLuaApi.Wrap(empty) : UserData.Create(empty);
                        }
                    }
                    configs[pair.Key.String] = config;
                }
            }

            // Replace the config table with the default value
            foreach (var item in configs)
            {
                paramsDynVal.Table.Set(item.Key, item.Value.defaultVal);
            }
            return configs;
        }

        public Dictionary<string, ScriptWidgetConfig> GetWidgetConfigs(string scriptName)
        {
            return m_WidgetConfigs[scriptName];
        }

        public void SetScriptFloatParamForActiveScript(LuaApiCategory category, string paramName, float paramValue)
        {
            var script = GetActiveScript(category);
            SetScriptParam(script, paramName, DynValue.NewNumber(paramValue));
        }

        public void SetScriptParam(Script script, string paramName, DynValue paramValue)
        {
            script.Globals.Get(LuaNames.Parameters).Table.Set(paramName, paramValue);
        }

        private DynValue GetScriptParam(Script script, string paramName)
        {
            return script.Globals.Get(LuaNames.Parameters).Table.Get(paramName);
        }

        public DynValue GetOrSetWidgetCurrentValue(Script script, string paramName, ScriptWidgetConfig config)
        {
            // Try and get the value from the script
            var dynVal = GetScriptParam(script, paramName);
            // If it isn't set...
            if (dynVal.IsNil())
            {
                // Get the default from the config entry
                dynVal = config.defaultVal;
                // Set the value in the script
                SetScriptParam(script, paramName, dynVal);
            }
            return dynVal;
        }

        public void RecordPointerPositions(
            Vector3 brushPos_GS, Quaternion brushRot_GS,
            Vector3 wandPos_GS, Quaternion wandRot_GS,
            Vector3 headPos_GS, Quaternion headRot_GS)
        {
            if (m_TransformBuffers == null) return;
            m_TransformBuffers.AddBrushTr(App.Scene.ActiveCanvas.Pose.inverse * TrTransform.TR(brushPos_GS, brushRot_GS));
            m_TransformBuffers.AddWandTr(App.Scene.ActiveCanvas.Pose.inverse * TrTransform.TR(wandPos_GS, wandRot_GS));
            m_TransformBuffers.AddHeadTr(App.Scene.ActiveCanvas.Pose.inverse * TrTransform.TR(headPos_GS, headRot_GS));
        }

        public void ApplyPointerScript(Quaternion pointerRot, ref Vector3 pos_GS, ref Quaternion rot_GS)
        {
            bool shouldEndUndo = false;

            if (InputManager.m_Instance.GetCommandDown(InputManager.SketchCommands.Activate))
            {
                ApiManager.Instance.StartUndo();
                m_TriggerWasPressed = true;
            }
            else if (InputManager.m_Instance.GetCommand(InputManager.SketchCommands.Activate))
            {
                m_TriggerWasPressed = true;
            }
            else if (m_TriggerWasPressed)
            {
                m_TriggerWasPressed = false;
                shouldEndUndo = true;
            }

            bool scriptHasRun = CallActivePointerScript(LuaNames.Main, out var scriptResult);
            if (shouldEndUndo) ApiManager.Instance.EndUndo();
            if (!scriptHasRun) return;

            switch (scriptResult.Space)
            {
                case ScriptCoordSpace.Default:
                case ScriptCoordSpace.Pointer:
                    var oldPos = pos_GS;
                    pos_GS = scriptResult.Transform.translation;
                    pos_GS = pointerRot * pos_GS;
                    pos_GS += oldPos;
                    rot_GS *= scriptResult.Transform.rotation;
                    break;
                case ScriptCoordSpace.Canvas:
                    var tr_CS = TrTransform.TR(
                        scriptResult.Transform.translation,
                        scriptResult.Transform.rotation
                    );
                    var tr_GS = App.Scene.Pose * tr_CS;
                    pos_GS = tr_GS.translation;
                    rot_GS = tr_GS.rotation;
                    break;
            }
        }

        // Callbacks can add, replace or cancel timers, including themselves. Only
        // visit the original entries and compact afterwards, so nested calls wait a frame.
        internal static void UpdateTimers(float now)
        {
            int count = m_Timers.Count;
            if (count == 0) { return; }
            for (int i = 0; i < count && i < m_Timers.Count; ++i)
            {
                var timer = m_Timers[i];
                try { timer.Tick(now); }
                catch (Exception e)
                {
                    timer.Cancelled = true;
                    Debug.LogWarning($"[LuaTimer] Callback stopped: {e.Message}");
                }
            }
            m_Timers.RemoveAll(timer => timer.Cancelled);
        }

        public static void SetTimer(Closure fn, float interval, float delay, int repeats)
        {
            // Set replaces a previous repeating schedule for this function. After
            // calls are independent, even when several actions use the same function.
            foreach (var timer in m_Timers)
            {
                if (!timer.OneShot && timer.Callback == fn) { timer.Cancelled = true; }
            }
            m_Timers.Add(new LuaTimer(fn, interval, delay, repeats, false));
        }

        internal static void After(float delay, Closure fn) =>
            m_Timers.Add(new LuaTimer(fn, 0, delay, 1, true));

        public static void UnsetTimer(Closure fn)
        {
            foreach (var timer in m_Timers)
            {
                if (timer.Callback == fn) { timer.Cancelled = true; }
            }
        }

        public static void UnsetAllTimers(Script script)
        {
            foreach (var timer in m_Timers)
            {
                if (timer.Callback.OwnerScript == script) { timer.Cancelled = true; }
            }
        }

        internal static void CancelTriggerTimers()
        {
            foreach (var timer in m_Timers)
            {
                if (timer.IsTrigger) { timer.Cancelled = true; }
            }
        }

        public void ToggleBackgroundScript(string scriptName)
        {
            bool isActive = m_ActiveBackgroundScripts.ContainsKey(scriptName);
            ActivateBackgroundScript(scriptName, !isActive);
        }

        public void ActivateBackgroundScript(string scriptName, bool active)
        {
            var script = Scripts[LuaApiCategory.BackgroundScript][scriptName];
            if (active)
            {
                m_ActiveBackgroundScripts[scriptName] = script;
                // Reinit if already present
                // Do we really want this or not?
                if (BackgroundScriptsEnabled) InitScript(script);
            }
            else
            {
                if (m_ActiveBackgroundScripts.ContainsKey(scriptName))
                {
                    m_ActiveBackgroundScripts.Remove(scriptName);
                    // Only call EndScript if background scripts are enabled globally
                    if (BackgroundScriptsEnabled) EndScript(script);
                }
            }
        }

        public bool CopyActiveScriptToUserScriptFolder(LuaApiCategory category)
        {
            var index = ActiveScripts[category];
            var scriptName = GetScriptNames(category)[index];
            return CopyScriptToUserScriptFolder(category, scriptName);
        }

        public bool CopyScriptToUserScriptFolder(LuaApiCategory category, string scriptName)
        {
            var originalFilename = $"{category}.{scriptName}";
            var newFilename = Path.Join(UserPluginsPath(), $"{originalFilename}.lua");
            if (!File.Exists(newFilename))
            {
                FileUtils.WriteTextFromResources($"LuaScriptExamples/{originalFilename}", newFilename);
                return true;
            }
            return false;
        }

        public bool IsBackgroundScriptActive(string scriptName)
        {
            return m_ActiveBackgroundScripts.ContainsKey(scriptName);
        }

        public void QueueWebRequest(
            UnityWebRequest request,
            Closure onSuccess,
            Closure onError,
            DynValue context,
            string[] allowedResponseFileTypes)
        {
            var req = new LuaWebRequest
            {
                script = onSuccess.OwnerScript,
                request = request,
                onSuccess = onSuccess,
                onError = onError,
                context = context,
                allowedResponseFileTypes = allowedResponseFileTypes
            };
            m_WebRequests.AddLast(req);
        }

        private class LuaWebRequest
        {
            public Script script;
            public UnityWebRequest request;
            public Closure onSuccess;
            public Closure onError;
            public DynValue context;
            public string[] allowedResponseFileTypes;
        }

        public ToolScriptExecutionResult DoToolScript(
            string fnName, TrTransform firstTr_CS, TrTransform secondTr_CS,
            bool quickSnapPressed = false, bool isPreview = false)
        {
            PathListApiWrapper pathWrapper;
            using (VoxScriptEditGroup.BeginExecution(isPreview))
                pathWrapper = CallActiveToolScript(fnName);
            if (pathWrapper == null)
            {
                SetLatestToolScriptControlPoints(null, ScriptCoordSpace.Canvas);
                return null;
            }

            var selectionManager = SelectionManager.m_Instance;
            bool snapPanelSettingsActive = selectionManager.AngleOrPositionSnapEnabled();
            bool snappingOverriddenOff = quickSnapPressed && snapPanelSettingsActive;
            bool angleSnapEnabled = !snappingOverriddenOff &&
                (selectionManager.CurrentSnapAngleIndex != 0 || quickSnapPressed);
            bool gridSnapEnabled = !snappingOverriddenOff &&
                selectionManager.CurrentSnapGridIndex != 0;

            if (gridSnapEnabled)
            {
                firstTr_CS.translation = selectionManager.SnapToGrid_CS(firstTr_CS.translation);
                secondTr_CS.translation = selectionManager.SnapToGrid_CS(secondTr_CS.translation);
            }
            var quantizedVector_CS = secondTr_CS.translation - firstTr_CS.translation;

            var tr_CS = new TrTransform();
            float previewStrokeScale = 1f;
            List<List<TrTransform>> previewTransforms = new();

            switch (pathWrapper._Space)
            {
                case ScriptCoordSpace.Default:
                case ScriptCoordSpace.Pointer:
                    {
                        tr_CS.translation = firstTr_CS.translation;
                        tr_CS.rotation = secondTr_CS.rotation;
                        tr_CS.scale = quantizedVector_CS.magnitude;
                        previewStrokeScale = tr_CS.scale;
                        previewTransforms = pathWrapper.AsMultiTrList()
                            .Select(trList => trList.Select(tr => tr_CS * tr).ToList())
                            .ToList();
                        break;
                    }
                case ScriptCoordSpace.Canvas:
                    {
                        tr_CS = TrTransform.identity;
                        previewTransforms = pathWrapper.AsMultiTrList()
                            .Select(trList => trList.Select(tr => tr).ToList())
                            .ToList();
                        break;
                    }
                default:
                    previewTransforms = new List<List<TrTransform>>();
                    break;
            }

            if (ShouldApplyToolScriptAngleSnap(angleSnapEnabled, pathWrapper._Space))
            {
                tr_CS.rotation = selectionManager.CurrentSnapAngleIndex != 0
                    ? selectionManager.QuantizeAngle_CS(tr_CS.rotation)
                    : selectionManager.QuantizeAngle_CS(
                        tr_CS.rotation, 90f, useEnabledAxes: false);
            }

            List<PointerManager.ControlPoint> previewControlPoints = new();
            var rawPaths = pathWrapper.AsMultiTrList();
            // "stroke" deliberately previews one path. The future "strokes" mode owns
            // all-path preview behavior, so select only the first path that can render.
            int firstPathIndex = FindFirstDrawableToolScriptPathIndex(rawPaths);
            var firstPath = firstPathIndex >= 0 ? rawPaths[firstPathIndex] : null;
            Color? previewColor = pathWrapper._Colors != null &&
                firstPathIndex >= 0 && firstPathIndex < pathWrapper._Colors.Count
                ? pathWrapper._Colors[firstPathIndex]
                : null;
            if (firstPath != null)
            {
                // DrawNestedTrList treats the last transform as a terminal point and does
                // not emit it as a control point, so the preview must do the same.
                IEnumerable<TrTransform> previewPath = firstPath.Take(firstPath.Count - 1);
                if (pathWrapper._Space == ScriptCoordSpace.Default || pathWrapper._Space == ScriptCoordSpace.Pointer)
                {
                    previewPath = previewPath.Select(tr =>
                    {
                        var transformed = tr_CS * tr;
                        transformed.scale = tr.scale;
                        return transformed;
                    });
                }
                previewControlPoints = ConvertTransformsToControlPoints(previewPath);
            }

            SetLatestToolScriptControlPoints(previewControlPoints, ScriptCoordSpace.Canvas);

            return new ToolScriptExecutionResult(
                pathWrapper, pathWrapper._Space, tr_CS, previewTransforms,
                previewControlPoints, previewStrokeScale, previewColor);
        }

        internal static bool ShouldApplyToolScriptAngleSnap(
            bool angleSnapEnabled, ScriptCoordSpace space)
        {
            return angleSnapEnabled &&
                (space == ScriptCoordSpace.Default || space == ScriptCoordSpace.Pointer);
        }

        internal static int FindFirstDrawableToolScriptPathIndex(
            IReadOnlyList<List<TrTransform>> paths)
        {
            if (paths == null)
            {
                return -1;
            }

            // DrawNestedTrList reserves the final source transform as a terminal point.
            // Three transforms are therefore required to produce two drawable control points.
            for (int i = 0; i < paths.Count; ++i)
            {
                if (paths[i]?.Count >= 3)
                {
                    return i;
                }
            }
            return -1;
        }

        public void DrawToolScriptResult(ToolScriptExecutionResult executionResult)
        {
            if (executionResult?.PathList == null)
            {
                return;
            }

            var transforms = executionResult.PathList.AsMultiTrList();
            var tr_CS = executionResult.BaseTransformCs;
            float brushScale = 1f;

            if (transforms != null)
            {
                var xfSymmetriesGS = PointerManager.m_Instance.GetSymmetriesForCurrentMode();
                if (xfSymmetriesGS.Count == 0)
                {
                    DrawStrokes.DrawNestedTrList(transforms, tr_CS, executionResult.PathList._Colors, null, brushScale);
                }
                else
                {
                    var xfSymmetriesCS = new List<TrTransform>();
                    var xfCSfromGS = App.ActiveCanvas.Pose.inverse;
                    var xfGSfromCS = App.ActiveCanvas.Pose;
                    foreach (var sym in xfSymmetriesGS)
                    {
                        xfSymmetriesCS.Add(xfCSfromGS * sym * xfGSfromCS);
                    }

                    var newTransforms = new List<List<TrTransform>>();
                    foreach (var trList in transforms)
                    {
                        foreach (var sym in xfSymmetriesCS)
                        {
                            var newTrList = trList.Select(x =>
                            {
                                var transformedByTrCS = tr_CS * x;
                                var symmetriedTransform = sym * transformedByTrCS;

                                if (sym.scale < 0)
                                {
                                    var kReflectX = new Plane(new Vector3(1, 0, 0), 0).ToTrTransform();
                                    symmetriedTransform = symmetriedTransform * kReflectX;
                                }

                                return symmetriedTransform;
                            }).ToList();
                            newTransforms.Add(newTrList);
                        }
                    }
                    DrawStrokes.DrawNestedTrList(newTransforms, TrTransform.identity, executionResult.PathList._Colors, null, brushScale);
                }
            }

            if (executionResult.PathList._Colors == null)
            {
                LuaApiMethods.JitterColor();
            }
        }

        private static List<PointerManager.ControlPoint> ConvertTransformsToControlPoints(IEnumerable<TrTransform> transforms)
        {
            var controlPoints = new List<PointerManager.ControlPoint>();
            if (transforms == null)
            {
                return controlPoints;
            }

            uint baseTimestamp = (uint)(App.Instance.CurrentSketchTime * 1000);
            int index = 0;
            foreach (var tr in transforms)
            {
                var rotation = tr.rotation;
                if (rotation == Quaternion.identity)
                {
                    rotation = Quaternion.LookRotation(Vector3.forward);
                }

                float pressure = tr.scale;

                controlPoints.Add(new PointerManager.ControlPoint
                {
                    m_Pos = tr.translation,
                    m_Orient = rotation,
                    m_Pressure = pressure,
                    m_TimestampMs = (uint)(baseTimestamp + (uint)index)
                });
                index++;
            }

            return controlPoints;
        }

        // Stop scripts and clear data structures. Used when clearing the sketch
        public void DeInitialize()
        {
            CancelTriggerTimers();
            if (!m_IsInitialized) return;
            m_WebRequests.Clear();
            m_TransformBuffers = null;
            m_ScriptPathsToUpdate.Clear();
            m_Timers.Clear();
            m_WidgetConfigs.Clear();
            Scripts.Clear();
            ActiveScripts.Clear();
            m_ActiveBackgroundScripts.Clear();
            m_IsInitialized = false;
        }
    }
}
