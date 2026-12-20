// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    // Local references follow the Plugins folder. Published references are resolved
    // exclusively within the sketch, even if a local script has the same name.
    public sealed class TriggerScriptBinding
    {
        public string Name { get; }
        internal bool IsLocal { get; }
        private readonly string m_Source;
        private Script m_Script;
        private Dictionary<string, ScriptWidgetConfig> m_Configs;
        private bool m_Attempted;

        private TriggerScriptBinding(string name, string source, bool local)
        {
            Name = name;
            m_Source = source;
            IsLocal = local;
        }

        internal static TriggerScriptBinding Local(string name) =>
            string.IsNullOrEmpty(name) ? null : new TriggerScriptBinding(name, null, true);

        internal static TriggerScriptBinding Embedded(string name, string source) =>
            new TriggerScriptBinding(name, source, false);

        internal string Source => IsLocal ? LuaManager.Instance?.LocalTriggerSource(Name) : m_Source;

        internal string Description
        {
            get
            {
                if (IsLocal)
                {
                    var scripts = LuaManager.Instance?.Scripts;
                    return scripts != null && scripts.TryGetValue(LuaApiCategory.TriggerScript, out var triggers) &&
                           triggers.TryGetValue(Name, out var script) ? LuaManager.GetScriptDescription(script) : null;
                }
                InitializeEmbedded();
                return LuaManager.GetScriptDescription(m_Script);
            }
        }

        internal static Script Compile(string source, out Dictionary<string, ScriptWidgetConfig> configs)
        {
            var script = DistributedLuaApi.CreateScript();
            // Force text parsing. MoonSharp recognizes binary dumps by a header at offset zero.
            script.DoString($"\n{source}");
            if (script.Globals.Get(LuaNames.OnTrigger).Type != DataType.Function)
                throw new ScriptRuntimeException("Expected an OnTrigger function");
            configs = LuaManager.ReadWidgetConfigs(script, distributed: true);
            DistributedLuaApi.EnableScene(script);
            return script;
        }

        internal Dictionary<string, ScriptWidgetConfig> Configs
        {
            get
            {
                if (IsLocal) return LuaManager.Instance.GetTriggerConfigs(Name);
                InitializeEmbedded();
                return m_Configs;
            }
        }

        private void InitializeEmbedded()
        {
            if (m_Attempted || string.IsNullOrEmpty(m_Source)) return;
            m_Attempted = true;
            try
            {
                m_Script = Compile(m_Source, out m_Configs);
                m_Script.Globals.Set(LuaNames.ScriptNameString, DynValue.NewString(Name));
                m_Script.Globals.Set(LuaNames.IsExampleScriptBool, DynValue.False);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[EmbeddedTrigger] Cannot load {Name}: {e.Message}");
            }
        }

        internal bool Run(TriggerActionEntry entry)
        {
            if (IsLocal)
                return LuaManager.Instance.RunTriggerScript(Name, entry.ScriptParameters,
                    entry.ScriptLayerParameters, entry.ScriptLayerLists);

            InitializeEmbedded();
            if (m_Script == null)
            {
                var message = new UnityEngine.Localization.LocalizedString("Strings", "TRIGGER_SCRIPT_MISSING");
                ControllerConsoleScript.m_Instance.AddNewLine($"{message.GetLocalizedString()} {Name}");
                return false;
            }
            try
            {
                LuaManager.InvokeTrigger(m_Script, m_Configs, entry.ScriptParameters,
                    entry.ScriptLayerParameters, entry.ScriptLayerLists);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[EmbeddedTrigger] {Name}.OnTrigger: {e.Message}");
                return false;
            }
        }
    }
}
