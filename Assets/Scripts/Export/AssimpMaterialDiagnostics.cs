// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Slot = TiltBrush.AssimpNative.MaterialSlot;
using Source = TiltBrush.AssimpMaterialReader.Source;
using TextureInfo = TiltBrush.AssimpNative.MaterialTextureInfo;

namespace TiltBrush
{
    // Bounded, deterministic material readbacks; no Main scene, player build or headset needed.
    public static class AssimpMaterialDiagnostics
    {
        static readonly List<UnityEngine.Object> s_Objects = new List<UnityEngine.Object>();
        static int s_Checks, s_Variants;
        public static string LastResult { get; private set; } = "Not run";
        static T Own<T>(T value) where T : UnityEngine.Object { s_Objects.Add(value); return value; }
        static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException($"[AssimpMaterialBridge] {message}"); }
        static AssimpNative.MaterialInfo DefaultInfo() => new AssimpNative.MaterialInfo
        {
            R = 1, G = 1, B = 1, A = 1, Roughness = 1, Shininess = 30,
            NormalScale = 1, BumpScale = 1, OcclusionStrength = 1, SpecularStrength = 1, AlphaMode = -1, AlphaCutoff = 0.5f
        };
        static Texture2D Image(params Color[] colors)
        {
            var image = Own(new Texture2D(colors.Length == 1 ? 1 : 2, colors.Length == 1 ? 1 : 2, TextureFormat.RGBAFloat, false, true));
            image.filterMode = FilterMode.Point; image.SetPixels(colors); image.Apply(); return image;
        }
        static Source Map(Texture2D texture, int uv = 0, float rotation = 0, int flags = 0, float strength = 1,
            int wrap = 0, float offsetX = 0, int operation = 0) => new Source
        {
            Texture = texture, Info = new TextureInfo { UvChannel = uv, ScaleX = 1, ScaleY = 1,
                Rotation = rotation, Flags = flags, Strength = strength, WrapU = wrap, WrapV = wrap, OffsetX = offsetX, Operation = operation }
        };
        static Material Material(AssimpNative.MaterialInfo info, params (Slot, Source)[] maps)
        {
            var material=Own(AssimpMaterialReader.MakeDisplayMaterial(info,maps.ToDictionary(pair=>pair.Item1,pair=>pair.Item2)));
            foreach(string property in material.GetTexturePropertyNames()) {
                var texture=material.GetTexture(property);
                if(texture is Texture2DArray || texture!=null && texture.name=="Assimp layer metadata") Own(texture);
            }
            return material;
        }
        static Material Advanced(AssimpNative.MaterialInfo info,AssimpNative.MaterialExtensions extension,params (Slot,Source)[] maps) {
            var material=Own(AssimpMaterialReader.MakeDisplayMaterial(info,maps.ToDictionary(pair=>pair.Item1,pair=>pair.Item2),extensions:extension));
            foreach(string property in material.GetTexturePropertyNames()) {
                var texture=material.GetTexture(property);
                if(texture is Texture2DArray || texture!=null && texture.name=="Assimp layer metadata") Own(texture);
            }
            return material;
        }
        static Mesh Quad(bool varyingUv = false)
        {
            var mesh = Own(new Mesh());
            mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1,1,0), Vector3.up };
            mesh.triangles = new[] { 0,1,2, 0,2,3 };
            mesh.normals = Enumerable.Repeat(Vector3.forward, 4).ToArray();
            mesh.tangents = Enumerable.Repeat(new Vector4(1,0,0,1), 4).ToArray();
            mesh.colors = Enumerable.Repeat(Color.white, 4).ToArray();
            mesh.SetUVs(0, varyingUv ? new List<Vector4> { new Vector4(0,0,0,0), new Vector4(1,0,1,0), new Vector4(1,1,1,1), new Vector4(0,1,0,1) } :
                Enumerable.Repeat(new Vector4(0.25f,0.25f,0.75f,0.25f), 4).ToList());
            mesh.SetUVs(1, Enumerable.Repeat(new Vector4(0.25f,0.75f,0.75f,0.75f), 4).ToList());
            mesh.SetUVs(2,Enumerable.Repeat(new Vector4(.25f,.25f,.75f,.25f),4).ToList());
            mesh.SetUVs(3,Enumerable.Repeat(new Vector4(.25f,.75f,.75f,.25f),4).ToList());
            return mesh;
        }
        static Color Read(Material material, int output, bool varyingUv = false, string pass = "MaterialData", Texture scene = null)
        {
            material.SetFloat("_AssimpDebug", output);
            var rt = RenderTexture.GetTemporary(16, 16, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            var previousScene = Shader.GetGlobalTexture("_CameraOpaqueTexture");
            var previousSize = Shader.GetGlobalVector("_CameraOpaqueTexture_TexelSize");
            var previousCamera = Shader.GetGlobalVector("_WorldSpaceCameraPos");
            var commands = new CommandBuffer { name = "AssimpMaterialBridgeReadback" };
            var readback = new Texture2D(16,16,TextureFormat.RGBAFloat,false,true);
            try
            {
                commands.SetRenderTarget(rt); commands.ClearRenderTarget(true, true, Color.magenta);
                if (scene != null) {
                    commands.SetGlobalTexture("_CameraOpaqueTexture", scene);
                    commands.SetGlobalVector("_CameraOpaqueTexture_TexelSize", new Vector4(1f/scene.width,1f/scene.height,scene.width,scene.height));
                    commands.SetGlobalVector("_WorldSpaceCameraPos", new Vector4(.5f,.5f,10,1));
                }
                commands.SetViewProjectionMatrices(Matrix4x4.identity, GL.GetGPUProjectionMatrix(Matrix4x4.Ortho(0,1,0,1,-1,1), true));
                int passIndex=material.FindPass(pass);
                ShaderUtil.CompilePass(material,passIndex,true);
                ShaderUtil.SetAsyncCompilation(commands,false);
                commands.DrawMesh(Quad(varyingUv), Matrix4x4.identity, material, 0, passIndex);
                ShaderUtil.RestoreAsyncCompilation(commands);
                Graphics.ExecuteCommandBuffer(commands);
                RenderTexture.active = rt;
                readback.ReadPixels(new Rect(0,0,16,16),0,0); readback.Apply();
                return readback.GetPixel(8,8);
            }
            finally
            {
                RenderTexture.active = previous; commands.Release();
                if (scene != null) {
                    Shader.SetGlobalTexture("_CameraOpaqueTexture", previousScene);
                    Shader.SetGlobalVector("_CameraOpaqueTexture_TexelSize", previousSize);
                    Shader.SetGlobalVector("_WorldSpaceCameraPos", previousCamera);
                }
                UnityEngine.Object.DestroyImmediate(readback); RenderTexture.ReleaseTemporary(rt);
            }
        }
        static void Pixel(string name, Color actual, Color expected, float tolerance = 0.006f)
        {
            float error = Mathf.Max(Mathf.Abs(actual.r-expected.r), Mathf.Abs(actual.g-expected.g), Mathf.Abs(actual.b-expected.b), Mathf.Abs(actual.a-expected.a));
            Require(error < tolerance, $"{name}: got {actual}, expected {expected}"); s_Checks++;
        }
        public static void Batch()
        {
            LastResult = "Running";
            s_Checks = s_Variants = 0;
            try
            {
                Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "Run with graphics enabled for GPU readbacks");
                var shader = Resources.Load<Shader>("Assimp/ImportedModel");
                Require(shader != null, "Imported material shader missing");
                var pattern = Image(Color.red, Color.green, Color.blue, Color.white);
                Pixel("centre rotation", Read(Material(DefaultInfo(), (Slot.BaseColor, Map(pattern, rotation: Mathf.PI/2))), 1), Color.green);
                Pixel("negative rotation", Read(Material(DefaultInfo(), (Slot.BaseColor, Map(pattern, rotation: -Mathf.PI/2))), 1), Color.blue);
                var gray = Image(new Color(.1f,.1f,.1f,1), new Color(.3f,.3f,.3f,1), new Color(.6f,.6f,.6f,1), new Color(.9f,.9f,.9f,1));
                var info = DefaultInfo(); info.Metallic = 1;
                Pixel("independent metal/roughness UVs", Read(Material(info, (Slot.Metallic, Map(gray,1)), (Slot.Roughness, Map(gray,2))),2), new Color(.3f,.6f,1,1));
                Pixel("independent opacity UV3", Read(Material(DefaultInfo(), (Slot.BaseColor, Map(pattern)), (Slot.Opacity, Map(gray,3))),1), new Color(1,0,0,.9f));
                var color = Image(new Color(.2f,.4f,.6f,.25f));
                Pixel("inversion, ignore alpha and strength", Read(Material(DefaultInfo(), (Slot.BaseColor, Map(color, flags:5, strength:.5f))),1), new Color(.9f,.8f,.7f,1));
                var alpha = Material(DefaultInfo(), (Slot.BaseColor,Map(color,flags:2)));
                Require(alpha.renderQueue == (int)RenderQueue.Transparent && alpha.GetFloat("_ZWrite") == 0, "Explicit texture alpha did not select blending");
                Pixel("texture alpha",Read(alpha,1),new Color(.2f,.4f,.6f,.25f));
                Pixel("decal outside", Read(Material(DefaultInfo(), (Slot.BaseColor,Map(pattern,wrap:3,offsetX:2))),1),Color.white);
                Pixel("repeat wrapping", Read(Material(DefaultInfo(), (Slot.BaseColor,Map(pattern,offsetX:1))),1),Color.red);
                Pixel("clamp wrapping", Read(Material(DefaultInfo(), (Slot.BaseColor,Map(pattern,wrap:1,offsetX:1))),1),Color.green);
                Pixel("mirror wrapping", Read(Material(DefaultInfo(), (Slot.BaseColor,Map(pattern,wrap:2,offsetX:1))),1),Color.green);
                var operationTexture = Image(new Color(.25f,.25f,.25f,1));
                float[] expected = { .25f,1.25f,.75f,4,1,.75f };
                for(int operation=0;operation<expected.Length;operation++)
                    Pixel($"texture operation {operation}",Read(Material(DefaultInfo(),(Slot.BaseColor,Map(operationTexture,operation:operation))),1),new Color(expected[operation],expected[operation],expected[operation],1),.007f);
                info = DefaultInfo(); info.Properties = 9; info.SpecularR=.8f;info.SpecularG=.4f;info.SpecularB=.2f;info.SpecularStrength=.5f;
                var legacy = Material(info, (Slot.Specular,Map(Image(new Color(.5f,.25f,.75f,1)))),(Slot.Shininess,Map(Image(new Color(.5f,.5f,.5f,1)))));
                Require(legacy.IsKeywordEnabled("_SPECULAR_SETUP"),"Legacy specular workflow not selected");
                Pixel("legacy specular and exponent map",Read(legacy,3),new Color(.2f,.05f,.075f,1-Mathf.Sqrt(2f/17)));
                Pixel("normal map rotation frame",Read(Material(DefaultInfo(),(Slot.Normal,Map(Image(new Color(1,.5f,.5f,1)),rotation:Mathf.PI/2))),4,true),new Color(.5f,0,.5f,1));
                info = DefaultInfo(); info.EmissionR=info.EmissionG=info.EmissionB=1;
                Pixel("emission UV2",Read(Material(info,(Slot.Emission,Map(pattern,2))),5),Color.blue);
                Pixel("occlusion UV1",Read(Material(DefaultInfo(),(Slot.Occlusion,Map(gray,1))),2),new Color(0,1,.3f,1));
                var transform = Map(pattern).Info;transform.ScaleX=2;transform.ScaleY=3;transform.OffsetX=.1f;transform.OffsetY=-.2f;transform.Rotation=Mathf.PI/2;
                AssimpMaterialReader.UvRows(transform,out var r0,out var r1);
                var uv = new Vector3(.7f,.3f,1);
                Require(Mathf.Abs(Vector3.Dot(r0,uv)-1.3f)<1e-5f && Mathf.Abs(Vector3.Dot(r1,uv)-1.4f)<1e-5f,"Nonuniform texture transform order mismatch");
                info = DefaultInfo(); info.NormalScale = 0;
                Pixel("zero normal scale", Read(Material(info, (Slot.Normal, Map(Image(new Color(1,.5f,.5f,1))))),4,true),new Color(.5f,.5f,1,1));
                info = DefaultInfo(); info.Properties = 9; info.Shininess = 0;
                Pixel("authored zero shininess",Read(Material(info,(Slot.Shininess,Map(gray))),2),new Color(0,1,1,1));
                info = DefaultInfo();info.AlphaMode=1;info.AlphaCutoff=.5f;
                Pixel("masked independent opacity", Read(Material(info,(Slot.Opacity,Map(gray,1))),1),Color.magenta);
                info = DefaultInfo();info.R=info.G=info.B=0;info.Properties=1;
                info.EmissionR=.2f;info.EmissionG=.4f;info.EmissionB=.6f;
                Pixel("forward emission pass", Read(Material(info),1,pass:"ForwardLit"),new Color(.2f,.4f,.6f,1));
                Pixel("UV channel 7",Read(Material(DefaultInfo(),(Slot.BaseColor,Map(pattern,7))),1),Color.green);
                foreach(int mapping in new[] {1,2,3,4}) {
                    var projected=Map(pattern);var metadata=projected.Info;metadata.Mapping=mapping;metadata.AxisZ=1;projected.Info=metadata;
                    Pixel($"projection {mapping}",Read(Material(DefaultInfo(),(Slot.BaseColor,projected)),1,true),Color.red);
                }
                var heights=Own(new Texture2D(64,64,TextureFormat.RGBAFloat,false,true));
                var heightPixels=new Color[64*64];
                for(int y=0;y<64;y++)for(int x=0;x<64;x++)heightPixels[y*64+x]=new Color((x+.5f)/64,(x+.5f)/64,(x+.5f)/64,1);
                heights.SetPixels(heightPixels);heights.Apply();heights.filterMode=FilterMode.Bilinear;
                info=DefaultInfo();info.BumpScale=.5f;
                Pixel("height gradient normal",Read(Material(info,(Slot.Height,Map(heights))),4,true),new Color(.2763932f,.5f,.9472136f,1));
                var stack=Map(pattern);
                stack.Additional.Add(Map(gray,7));
                stack.Additional.Add(Map(Image(new Color(.2f,.3f,.4f,1)),operation:1));
                Pixel("ordered colour layers",Read(Material(DefaultInfo(),(Slot.BaseColor,stack)),1),new Color(.5f,.3f,.4f,1));
                var opacityStack=Map(Image(Color.white));opacityStack.Additional.Add(Map(gray,7));
                Pixel("layered opacity",Read(Material(DefaultInfo(),(Slot.Opacity,opacityStack)),1),new Color(1,1,1,.3f));
                var metalStack=Map(Image(Color.white));metalStack.Additional.Add(Map(gray,1));
                var roughStack=Map(Image(Color.white));roughStack.Additional.Add(Map(gray,2));
                info=DefaultInfo();info.Metallic=1;
                Pixel("layered independent metal roughness",Read(Material(info,(Slot.Metallic,metalStack),(Slot.Roughness,roughStack)),2),new Color(.3f,.6f,1,1));
                var many=Map(Image(Color.white));
                for(int layer=0;layer<12;layer++)many.Additional.Add(Map(Image(new Color(.05f,.05f,.05f,1)),operation:1));
                Pixel("thirteen colour layers",Read(Material(DefaultInfo(),(Slot.BaseColor,many)),1),new Color(1.6f,1.6f,1.6f,1));
                for(int wrapping=0;wrapping<3;wrapping++) {
                    var wrapped=Map(Image(Color.white));wrapped.Additional.Add(Map(pattern,wrap:wrapping,offsetX:1));
                    Pixel($"layer wrapping {wrapping}",Read(Material(DefaultInfo(),(Slot.BaseColor,wrapped)),1),wrapping==0?Color.red:Color.green);
                }
                var normals=Map(Image(new Color(.5f,.5f,1,1)));normals.Additional.Add(Map(Image(new Color(1,.5f,.5f,1)),rotation:Mathf.PI/2));
                Pixel("normal layers with different frames",Read(Material(DefaultInfo(),(Slot.Normal,normals)),4,true),new Color(.5f,0,.5f,1));
                var alphaLayers=Map(Image(Color.white));alphaLayers.Additional.Add(Map(Image(new Color(1,1,1,.25f)),flags:2));
                var alphaMaterial=Material(DefaultInfo(),(Slot.BaseColor,alphaLayers));
                Require(alphaMaterial.renderQueue==(int)RenderQueue.Transparent,"Layer alpha flag did not select blending");
                Pixel("layer alpha coverage",Read(alphaMaterial,1),new Color(1,1,1,.25f));
                var extension=AssimpNative.MaterialExtensions.Default;
                extension.Clearcoat=.8f;extension.ClearcoatRoughness=.6f;extension.SheenR=.4f;extension.SheenG=.2f;extension.SheenB=.1f;extension.SheenRoughness=.7f;
                extension.Transmission=.9f;extension.Thickness=.5f;extension.Anisotropy=.8f;extension.Ior=1.33f;
                extension.AttenuationR=.25f;extension.AttenuationG=.5f;extension.AttenuationB=1;extension.AttenuationDistance=.5f;
                var advanced=Advanced(DefaultInfo(),extension,
                    (Slot.Clearcoat,Map(Image(new Color(.5f,1,1,1)))),
                    (Slot.ClearcoatRoughness,Map(Image(new Color(1,.5f,1,1)))),
                    (Slot.SheenColor,Map(Image(new Color(.5f,1,1,1)))),
                    (Slot.SheenRoughness,Map(Image(new Color(1,1,1,.5f)))),
                    (Slot.Transmission,Map(Image(new Color(.5f,1,1,1)))),
                    (Slot.Thickness,Map(Image(new Color(1,.5f,1,1)))),
                    (Slot.Anisotropy,Map(Image(new Color(1,.5f,.5f,1)))));
                Pixel("advanced channel factors",Read(advanced,6),new Color(.4f,.3f,.2f,.45f));
                Pixel("sheen channels",Read(advanced,7),new Color(.2f,.2f,.1f,.35f));
                Pixel("volume and anisotropy channels",Read(advanced,8),new Color(.25f,1.33f,.4f,0));
                Pixel("volume attenuation",Read(advanced,9),new Color(.5f,Mathf.Sqrt(.5f),1,1));
                Require(advanced.renderQueue==(int)RenderQueue.Transparent,"Transmission did not select transparent rendering");
                extension=AssimpNative.MaterialExtensions.Default;extension.Flags=3;extension.Ior=1.5f;extension.SpecularWeight=.8f;
                info=DefaultInfo();info.SpecularR=info.SpecularG=info.SpecularB=1;info.Properties=1;
                var physical=Advanced(info,extension,(Slot.SpecularWeight,Map(Image(new Color(1,1,1,.5f)))));
                Pixel("physical specular weight",Read(physical,3),new Color(.016f,.016f,.016f,0));
                extension=AssimpNative.MaterialExtensions.Default;extension.Flags=1;extension.Ior=1;extension.Transmission=1;
                extension.Thickness=.5f;extension.AttenuationR=.25f;extension.AttenuationG=.5f;extension.AttenuationB=1;extension.AttenuationDistance=.5f;
                Pixel("refracted scene with volume absorption",Read(Advanced(DefaultInfo(),extension),1,pass:"ForwardLit",scene:Image(Color.white)),new Color(.25f,.5f,1,1));
                extension=AssimpNative.MaterialExtensions.Default;extension.Flags=4;
                info=DefaultInfo();info.R=.2f;info.G=.4f;info.B=.6f;
                Pixel("unlit forward",Read(Advanced(info,extension),1,pass:"ForwardLit"),new Color(.2f,.4f,.6f,1));
                var srgb=Own(new Texture2D(1,1,TextureFormat.RGBA32,false,false));srgb.SetPixel(0,0,new Color(.5f,.25f,.75f,1));srgb.Apply();
                var directColor=Read(Material(DefaultInfo(),(Slot.BaseColor,Map(srgb))),1);
                var srgbStack=Map(Image(Color.white));srgbStack.Additional.Add(Map(srgb));
                Pixel("array colour space matches direct map",Read(Material(DefaultInfo(),(Slot.BaseColor,srgbStack)),1),directColor);
                CompilePlatforms(shader);
                AssimpFbxDiagnostics.BatchStaticSmoke();
                LastResult = $"PASS: {s_Checks} GPU readbacks, {s_Variants} shader variants, static imports and FBX regression";
                Debug.Log($"[AssimpMaterialBridge] PASS: {s_Checks} GPU readbacks, {s_Variants} platform shader variants; static import and FBX regression passed; {SystemInfo.graphicsDeviceType}");
            }
            catch (Exception ex)
            {
                LastResult = $"FAIL: {ex.Message}";
                throw;
            }
            finally
            {
                foreach(var item in s_Objects) if(item != null) UnityEngine.Object.DestroyImmediate(item);
                s_Objects.Clear();
            }
        }
        static void CompilePlatforms(Shader shader)
        {
            var data = ShaderUtil.GetShaderData(shader).GetSubshader(0);
            foreach(var platform in new[] { ShaderCompilerPlatform.D3D, ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan })
            {
                var target = platform == ShaderCompilerPlatform.D3D ? BuildTarget.StandaloneWindows64 : BuildTarget.Android;
                for(int passIndex=0;passIndex<5;passIndex++)
                {
                    foreach(var keywords in passIndex == 0 ? new[] {
                        Array.Empty<string>(),new[] {"_SPECULAR_SETUP"},
                        new[] {"_MAIN_LIGHT_SHADOWS","_ADDITIONAL_LIGHTS","_ADDITIONAL_LIGHT_SHADOWS","_SHADOWS_SOFT"},
                        platform == ShaderCompilerPlatform.D3D ? new[] {"INSTANCING_ON","STEREO_INSTANCING_ON"} : new[] {"INSTANCING_ON","STEREO_MULTIVIEW_ON"}
                    } : new[] {Array.Empty<string>()})
                    {
                        foreach(var type in platform == ShaderCompilerPlatform.D3D ? new[] {ShaderType.Vertex,ShaderType.Fragment} : new[] {ShaderType.Vertex})
                        {
                            var compiled = data.GetPass(passIndex).CompileVariant(type,keywords,platform,target);
                            Require(compiled.Success,$"Shader compile failed: {platform}/{passIndex}/{type}: {string.Join("; ",compiled.Messages.Select(m=>m.message))}");
                            s_Variants++;
                        }
                    }
                }
            }
        }
    }
}
#endif
