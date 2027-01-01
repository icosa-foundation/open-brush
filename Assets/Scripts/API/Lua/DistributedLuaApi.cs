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
            Register("App", typeof(AppApiWrapper));
            Register("Bounds", typeof(BoundsApiWrapper));
            Register("Brush", typeof(BrushApiWrapper));
            Register("CameraPath", typeof(CameraPathApiWrapper));
            Register("CameraPathKnot", typeof(CameraPathKnotApiWrapper));
            Register("CameraPathKnotList", typeof(CameraPathKnotListApiWrapper));
            Register("CameraPathList", typeof(CameraPathListApiWrapper));
            Register("CameraPathSample", typeof(CameraPathSampleApiWrapper));
            Register("Color", typeof(ColorApiWrapper));
            Register("ControlPoint", typeof(ControlPointApiWrapper));
            Register("ControlPointList", typeof(ControlPointListApiWrapper));
            Register("Easing", typeof(EasingApiWrapper));
            Register("Environment", typeof(EnvironmentApiWrapper));
            Register("EnvironmentList", typeof(EnvironmentListApiWrapper));
            Register("Group", typeof(GroupApiWrapper));
            Register("GroupList", typeof(GroupListApiWrapper));
            Register("Guide", typeof(GuideApiWrapper));
            Register("GuideList", typeof(GuideListApiWrapper));
            Register("Headset", typeof(HeadsetApiWrapper));
            Register("Image", typeof(ImageApiWrapper));
            Register("ImageList", typeof(ImageListApiWrapper));
            Register("Layer", typeof(LayerApiWrapper));
            Register("LayerList", typeof(LayerListApiWrapper));
            Register("Math", typeof(MathApiWrapper));
            Register("Matrix", typeof(MatrixApiWrapper));
            Register("MatrixList", typeof(MatrixListApiWrapper));
            Register("Model", typeof(ModelApiWrapper));
            Register("ModelList", typeof(ModelListApiWrapper));
            Register("Path", typeof(PathApiWrapper));
            Register("Path2d", typeof(Path2dApiWrapper));
            Register("PathList", typeof(PathListApiWrapper));
            Register("Pointer", typeof(PointerApiWrapper));
            Register("Random", typeof(RandomApiWrapper));
            Register("Rotation", typeof(RotationApiWrapper));
            Register("Selection", typeof(SelectionApiWrapper));
            Register("Sketch", typeof(SketchApiWrapper));
            Register("Spectator", typeof(SpectatorApiWrapper));
            Register("Stroke", typeof(StrokeApiWrapper));
            Register("StrokeList", typeof(StrokeListApiWrapper));
            Register("Svg", typeof(SvgApiWrapper));
            Register("Symmetry", typeof(SymmetryApiWrapper));
            Register("SymmetrySettings", typeof(SymmetrySettingsApiWrapper));
            Register("Timer", typeof(TimerApiWrapper));
            Register("Tool", typeof(ToolApiWrapper));
            Register("Transform", typeof(TransformApiWrapper));
            Register("Turtle", typeof(TurtleApiWrapper));
            Register("User", typeof(UserApiWrapper));
            Register("Vector2", typeof(Vector2ApiWrapper));
            Register("Vector3", typeof(Vector3ApiWrapper));
            Register("Vector4", typeof(Vector4ApiWrapper));
            Register("Video", typeof(VideoApiWrapper));
            Register("VideoList", typeof(VideoListApiWrapper));
            Register("Visualizer", typeof(VisualizerApiWrapper));
            Register("Vox", typeof(VoxApiWrapper));
            Register("VoxDocument", typeof(VoxDocumentApiWrapper));
            Register("VoxHit", typeof(VoxHitApiWrapper));
            Register("VoxMeshStats", typeof(VoxMeshStatsApiWrapper));
            Register("VoxModel", typeof(VoxModelApiWrapper));
            Register("VoxModelList", typeof(VoxModelListApiWrapper));
            Register("VoxRayHit", typeof(VoxRayHitApiWrapper));
            Register("Wand", typeof(WandApiWrapper));
            Register("Waveform", typeof(WaveformApiWrapper));
        }

        private static void Register(string name, Type type) =>
            Types.Add(type, new DistributedLuaApi(name, type));

        private DistributedLuaApi(string name, Type type)
        {
            Name = name;
            Type = type;
            const BindingFlags flags = BindingFlags.Public |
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

        private static readonly Type[] EnumTypes =
        {
            typeof(SymmetryMode), typeof(SymmetryLineFamily), typeof(SymmetryPenroseTiles),
            typeof(SymmetryPointType), typeof(SymmetryWallpaperType), typeof(SymmetryPointerPaintMode),
            typeof(ColorOverrideMode), typeof(ScriptCoordSpace)
        };

        public static void EnableScene(Script script)
        {
            // Registry entries are host-only and survive reassignment of Lua globals.
            script.Registry.Set(LuaTimer.TriggerOwner, DynValue.True);
            script.Options.DebugPrint = LuaManager.LogLuaMessage;
            foreach (var type in EnumTypes)
            {
                var constants = new Table(script);
                foreach (var name in Enum.GetNames(type))
                    constants.Set(name, Wrap(Enum.Parse(type, name)));
                script.Globals.Set(type.Name, DynValue.NewTable(constants));
            }
            foreach (var descriptor in Types.Values)
                script.Globals.Set(descriptor.Name, UserData.CreateStatic(descriptor));
        }

        // All return values, including parameters and nested objects, pass this boundary.
        // Do not fall back to DynValue.FromObject or the process-wide converter registry.
        public static DynValue Wrap(object value, Script script = null)
        {
            switch (value)
            {
                case null: return DynValue.Nil;
                case bool b: return DynValue.NewBoolean(b);
                case int i: return DynValue.NewNumber(i);
                case float f: return DynValue.NewNumber(f);
                case string s: return DynValue.NewString(s);
                case uint u: return DynValue.NewNumber(u);
                case Enum e when EnumTypes.Contains(e.GetType()): return DynValue.NewNumber(Convert.ToDouble(e));
                case System.Collections.IEnumerable list when script != null:
                    var table = new Table(script);
                    foreach (var entry in list) table.Append(Wrap(entry, script));
                    return DynValue.NewTable(table);
                case TrTransform tr: value = new TransformApiWrapper(tr); break;
                case Matrix4x4 m: value = new MatrixApiWrapper(m); break;
                case Vector2 v2: value = new Vector2ApiWrapper(v2); break;
                case Vector4 v4: value = new Vector4ApiWrapper(v4); break;
                case Vector3 v: value = new Vector3ApiWrapper(v); break;
                case Quaternion q: value = new RotationApiWrapper(q); break;
                case Color c: value = new ColorApiWrapper(c); break;
            }
            if (!Types.TryGetValue(value.GetType(), out var descriptor))
                throw new ScriptRuntimeException("Unsupported distributed script value");
            return UserData.Create(value, descriptor);
        }

        // Only copy dense sequences of explicitly supported API values. Do not run
        // MoonSharp converters or metatables on script-supplied collections.
        private static bool ReadList<T>(Table table, out object value)
        {
            value = null;
            var result = new List<T>();
            for (int i = 1; i <= table.Length; ++i)
            {
                if (!ConvertArgument(table.Get(i), typeof(T), out var element)) return false;
                result.Add((T)element);
            }
            value = result;
            return true;
        }

        private static bool ConvertArgument(DynValue arg, Type type, out object value)
        {
            value = null;
            if (arg.Type == DataType.Table)
            {
                if (type == typeof(List<TrTransform>)) return ReadList<TrTransform>(arg.Table, out value);
                if (type == typeof(List<Vector3>)) return ReadList<Vector3>(arg.Table, out value);
                if (type == typeof(List<Vector2>)) return ReadList<Vector2>(arg.Table, out value);
                if (type == typeof(List<PathApiWrapper>)) return ReadList<PathApiWrapper>(arg.Table, out value);
                if (type == typeof(List<string>)) return ReadList<string>(arg.Table, out value);
                if (type == typeof(List<Color>)) return ReadList<Color>(arg.Table, out value);
                if (type == typeof(List<SymmetryPointerPaintMode>))
                    return ReadList<SymmetryPointerPaintMode>(arg.Table, out value);
                if (type == typeof(float[]) && ReadList<float>(arg.Table, out var floats))
                    value = ((List<float>)floats).ToArray();
            }
            if (arg.Type == DataType.Boolean && type == typeof(bool)) value = arg.Boolean;
            if (arg.Type == DataType.String && type == typeof(string)) value = arg.String;
            if (arg.Type == DataType.Number)
            {
                if (type == typeof(float)) value = (float)arg.Number;
                if (EnumTypes.Contains(type) && arg.Number >= int.MinValue && arg.Number <= int.MaxValue &&
                    arg.Number == Math.Truncate(arg.Number))
                {
                    var constant = Enum.ToObject(type, (int)arg.Number);
                    if (Enum.IsDefined(type, constant)) value = constant;
                }
                if (type == typeof(int) && arg.Number >= int.MinValue && arg.Number <= int.MaxValue &&
                    arg.Number == Math.Truncate(arg.Number)) value = (int)arg.Number;
            }
            if (arg.Type == DataType.UserData && arg.UserData.Descriptor is DistributedLuaApi)
            {
                var obj = arg.UserData.Object;
                if (obj?.GetType() == type) value = obj;
                if (obj is TransformApiWrapper tr && type == typeof(TrTransform)) value = tr._TrTransform;
                if (obj is Vector2ApiWrapper v2 && type == typeof(Vector2)) value = v2._Vector2;
                if (obj is Vector4ApiWrapper v4 && type == typeof(Vector4)) value = v4._Vector4;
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
                    if (parameters.Length == 1 && parameters[0].IsDefined(typeof(ParamArrayAttribute), false)
                        && args.Count > 0 && args[0].Type == DataType.Number)
                    {
                        var numbers = new float[args.Count];
                        for (int j = 0; j < numbers.Length; ++j)
                        {
                            if (args[j].Type != DataType.Number) throw new ScriptRuntimeException("Expected numbers");
                            numbers[j] = (float)args[j].Number;
                        }
                        return Wrap(method.Invoke(target, new object[] { numbers }), context.GetScript());
                    }
                    if (args.Count > parameters.Length) continue;
                    var values = new object[parameters.Length];
                    int i = 0;
                    for (; i < parameters.Length; i++)
                    {
                        var p = parameters[i];
                        if (p.IsOptional && (i >= args.Count || args[i].IsNil())) values[i] = p.DefaultValue;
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
                    if (i == parameters.Length) return Wrap(method.Invoke(target, values), context.GetScript());
                }
                throw new ScriptRuntimeException($"Invalid arguments for {Name}.{overloads[0].Name}");
            });

        public DynValue Index(Script script, object obj, DynValue index, bool direct)
        {
            if (index.Type == DataType.String)
            {
                var name = index.String;
                if (m_Properties.TryGetValue(name, out var property) && property.GetMethod.IsStatic == (obj == null))
                    return Wrap(property.GetValue(obj), script);
                if (m_Methods.TryGetValue(name, out var methods) && methods.Any(m => m.IsStatic == (obj == null)))
                    return Bind(obj, methods);
            }
            if (obj != null && !direct)
            {
                foreach (var property in m_Indexers)
                {
                    if (IndexKeys(property, index, out var keys))
                        return Wrap(property.GetValue(obj, keys), script);
                }
            }
            throw new ScriptRuntimeException($"Member unavailable in distributed scripts on {Name}");
        }

        private static bool IndexKeys(PropertyInfo property, DynValue index, out object[] keys)
        {
            var parameters = property.GetIndexParameters();
            keys = new object[parameters.Length];
            if (parameters.Length == 1) return ConvertArgument(index, parameters[0].ParameterType, out keys[0]);
            if (index.Type != DataType.Tuple || index.Tuple.Length != parameters.Length) return false;
            for (int i = 0; i < parameters.Length; ++i)
                if (!ConvertArgument(index.Tuple[i], parameters[i].ParameterType, out keys[i])) return false;
            return true;
        }

        public bool SetIndex(Script script, object obj, DynValue index, DynValue value, bool direct)
        {
            if (obj != null && !direct)
            {
                foreach (var item in m_Indexers)
                {
                    if (item.SetMethod == null || !item.SetMethod.IsDefined(typeof(LuaSafeAttribute), false) ||
                        !IndexKeys(item, index, out var keys) ||
                        !ConvertArgument(value, item.PropertyType, out var element)) continue;
                    item.SetValue(obj, element, keys);
                    return true;
                }
            }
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
                "__mul" => "op_Multiply",
                "__div" => "op_Division",
                "__add" => "op_Addition",
                "__sub" => "op_Subtraction",
                _ => null
            };
            return op != null && m_Methods.TryGetValue(op, out var methods) ? Bind(null, methods) : null;
        }

        public bool IsTypeCompatible(Type type, object obj) => type == Type && obj?.GetType() == Type;
        public string AsString(object obj) => Name;
    }
}
