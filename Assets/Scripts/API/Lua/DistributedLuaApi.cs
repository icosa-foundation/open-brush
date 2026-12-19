// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MoonSharp.Interpreter;
using MoonSharp.Interpreter.Interop;
using UnityEngine;
using UnityEngine.Scripting;

namespace TiltBrush
{
    // A property annotation grants read access only. Annotate its setter separately.
    // Each overload, indexer and operator requires its own review.
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, Inherited = false)]
    public sealed class LuaSafeAttribute : PreserveAttribute { }

    // Never register this descriptor globally. Local plugins use MoonSharp's standard
    // descriptors, which expose a much larger surface, including inherited CLR methods.
    internal sealed class DistributedLuaApi : IUserDataDescriptor
    {
        private static readonly Dictionary<Type, DistributedLuaApi> Types = new();
        private readonly Dictionary<string, List<MethodInfo>> m_Methods = new();
        private readonly Dictionary<string, PropertyInfo> m_Properties = new();
        private readonly List<PropertyInfo> m_Indexers = new();
        public Type Type { get; }
        public string Name { get; }

        static DistributedLuaApi()
        {
            // These roots supply Lua names. No member is exposed by registering its type.
            Register("Timer", typeof(TimerApiWrapper));
            Register("Sketch", typeof(SketchApiWrapper));
            Register("Layer", typeof(LayerApiWrapper));
            Register("LayerList", typeof(LayerListApiWrapper));
            Register("Stroke", typeof(StrokeApiWrapper));
            Register("StrokeList", typeof(StrokeListApiWrapper));
            Register("User", typeof(UserApiWrapper));
            Register("Vector3", typeof(Vector3ApiWrapper));
            Register("Rotation", typeof(RotationApiWrapper));
            Register("Color", typeof(ColorApiWrapper));
        }

        private static void Register(string name, Type type) =>
            Types.Add(type, new DistributedLuaApi(name, type));

        private DistributedLuaApi(string name, Type type)
        {
            Name = name;
            Type = type;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.DeclaredOnly |
                BindingFlags.Instance | BindingFlags.Static;
            foreach (var property in type.GetProperties(flags))
            {
                if (!property.IsDefined(typeof(LuaSafeAttribute), false) || property.GetMethod == null) continue;
                if (property.GetIndexParameters().Length == 0) m_Properties.Add(property.Name, property);
                else m_Indexers.Add(property);
            }
            foreach (var method in type.GetMethods(flags))
            {
                if (!method.IsDefined(typeof(LuaSafeAttribute), false)) continue;
                if (method.IsSpecialName && !method.Name.StartsWith("op_", StringComparison.Ordinal)) continue;
                if (!m_Methods.TryGetValue(method.Name, out var overloads))
                    m_Methods.Add(method.Name, overloads = new());
                overloads.Add(method);
            }
        }

        public static Script CreateScript()
        {
            var script = new Script(CoreModules.Basic | CoreModules.TableIterators | CoreModules.String |
                CoreModules.Table | CoreModules.Math | CoreModules.Bit32 | CoreModules.ErrorHandling);
            script.Globals.Set("collectgarbage", DynValue.Nil);
            script.Globals.Set("package", DynValue.Nil);
            // Reading parameter definitions must not modify the scene.
            script.Options.DebugPrint = _ => { };
            foreach (var type in new[] { typeof(Vector3ApiWrapper), typeof(RotationApiWrapper), typeof(ColorApiWrapper) })
                script.Globals.Set(Types[type].Name, UserData.CreateStatic(Types[type]));
            return script;
        }

        public static void EnableScene(Script script)
        {
            // Registry entries are host-only and survive reassignment of Lua globals.
            script.Registry.Set(LuaTimer.TriggerOwner, DynValue.True);
            script.Options.DebugPrint = LuaManager.LogLuaMessage;
            foreach (var descriptor in Types.Values)
                script.Globals.Set(descriptor.Name, UserData.CreateStatic(descriptor));
        }

        // All return values, including parameters and nested objects, pass this boundary.
        // Do not fall back to DynValue.FromObject or the process-wide converter registry.
        public static DynValue Wrap(object value)
        {
            switch (value)
            {
                case null: return DynValue.Nil;
                case bool b: return DynValue.NewBoolean(b);
                case int i: return DynValue.NewNumber(i);
                case float f: return DynValue.NewNumber(f);
                case string s: return DynValue.NewString(s);
                case Vector3 v: value = new Vector3ApiWrapper(v); break;
                case Quaternion q: value = new RotationApiWrapper(q); break;
                case Color c: value = new ColorApiWrapper(c); break;
            }
            if (!Types.TryGetValue(value.GetType(), out var descriptor))
                throw new ScriptRuntimeException("Unsupported distributed script value");
            return UserData.Create(value, descriptor);
        }

        private static bool ConvertArgument(DynValue arg, Type type, out object value)
        {
            value = null;
            if (arg.Type == DataType.Boolean && type == typeof(bool)) value = arg.Boolean;
            if (arg.Type == DataType.String && type == typeof(string)) value = arg.String;
            if (arg.Type == DataType.Number)
            {
                if (type == typeof(float)) value = (float)arg.Number;
                if (type == typeof(int) && arg.Number >= int.MinValue && arg.Number <= int.MaxValue &&
                    arg.Number == Math.Truncate(arg.Number)) value = (int)arg.Number;
            }
            if (arg.Type == DataType.UserData && arg.UserData.Descriptor is DistributedLuaApi)
            {
                var obj = arg.UserData.Object;
                if (obj?.GetType() == type) value = obj;
                if (obj is Vector3ApiWrapper v && type == typeof(Vector3)) value = v._Vector3;
                if (obj is RotationApiWrapper q && type == typeof(Quaternion)) value = q._Quaternion;
                if (obj is ColorApiWrapper c && type == typeof(Color)) value = c._Color;
            }
            return value != null;
        }

        private DynValue Bind(object target, List<MethodInfo> overloads) =>
            DynValue.NewCallback((context, args) =>
            {
                args = args.SkipMethodCall();
                foreach (var method in overloads)
                {
                    if (method.IsStatic != (target == null)) continue;
                    var parameters = method.GetParameters();
                    if (args.Count > parameters.Length) continue;
                    var values = new object[parameters.Length];
                    int i = 0;
                    for (; i < parameters.Length; i++)
                    {
                        var p = parameters[i];
                        if (i >= args.Count && p.IsOptional) values[i] = p.DefaultValue;
                        else if (i >= args.Count) break;
                        else if (p.ParameterType == typeof(Closure))
                        {
                            // Accept only Lua functions from this VM, never host callbacks.
                            if (args[i].Type != DataType.Function || args[i].Function.OwnerScript != context.GetScript())
                                break;
                            values[i] = args[i].Function;
                        }
                        else if (!ConvertArgument(args[i], p.ParameterType, out values[i])) break;
                    }
                    if (i == parameters.Length) return Wrap(method.Invoke(target, values));
                }
                throw new ScriptRuntimeException($"Invalid arguments for {Name}.{overloads[0].Name}");
            });

        public DynValue Index(Script script, object obj, DynValue index, bool direct)
        {
            if (index.Type == DataType.String)
            {
                var name = index.String;
                if (m_Properties.TryGetValue(name, out var property) && property.GetMethod.IsStatic == (obj == null))
                    return Wrap(property.GetValue(obj));
                if (m_Methods.TryGetValue(name, out var methods) && methods.Any(m => m.IsStatic == (obj == null)))
                    return Bind(obj, methods);
            }
            if (obj != null && !direct)
            {
                foreach (var property in m_Indexers)
                {
                    if (ConvertArgument(index, property.GetIndexParameters()[0].ParameterType, out var key))
                        return Wrap(property.GetValue(obj, new[] { key }));
                }
            }
            throw new ScriptRuntimeException($"Member unavailable in distributed scripts on {Name}");
        }

        public bool SetIndex(Script script, object obj, DynValue index, DynValue value, bool direct)
        {
            if (index.Type != DataType.String || !m_Properties.TryGetValue(index.String, out var property) ||
                property.SetMethod == null || property.SetMethod.IsStatic != (obj == null) ||
                !property.SetMethod.IsDefined(typeof(LuaSafeAttribute), false) ||
                !ConvertArgument(value, property.PropertyType, out var converted))
                throw new ScriptRuntimeException($"Invalid or unavailable assignment on {Name}");
            property.SetValue(obj, converted);
            return true;
        }

        public DynValue MetaIndex(Script script, object obj, string name)
        {
            string op = name switch
            {
                "__mul" => "op_Multiply", "__div" => "op_Division",
                "__add" => "op_Addition", "__sub" => "op_Subtraction", _ => null
            };
            return op != null && m_Methods.TryGetValue(op, out var methods) ? Bind(null, methods) : null;
        }

        public bool IsTypeCompatible(Type type, object obj) => type == Type && obj?.GetType() == Type;
        public string AsString(object obj) => Name;
    }
}
