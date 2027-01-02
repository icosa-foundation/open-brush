using System;
using UnityEditor;
using UnityEngine;

public static class ProbeBlend
{
    public static void AddSurfaceControls(MeshRenderer target)
    {
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        const string path = "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders/5_StandardCommon/Paper/Paper.mat";
        var source = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!lit || !source || !source.GetTexture("_Albedo") || !source.GetTexture("_Bump"))
            throw new Exception("[OBSurface] Missing Paper inputs");

        Material Save(Material mat, string name)
        {
            AssetDatabase.CreateAsset(mat, AssetDatabase.GenerateUniqueAssetPath($"Assets/Scenes/{name}.mat"));
            return mat;
        }

        var background = target.sharedMaterial;
        var tube = new Material(lit);
        tube.SetFloat("_Smoothness", .5f);
        target.sharedMaterial = Save(tube, "LitWire");
        var board = GameObject.CreatePrimitive(PrimitiveType.Cube);
        board.transform.SetParent(target.transform, false);
        board.transform.localPosition = new Vector3(0, -.19f, .04f);
        board.transform.localScale = new Vector3(.39f, .155f, .005f);
        board.GetComponent<MeshRenderer>().sharedMaterial = background;
        for (int i = 0; i < 3; ++i)
        {
            var mat = new Material(lit);
            mat.SetTexture("_BaseMap", source.GetTexture("_Albedo"));
            if (i > 0)
            {
                mat.SetFloat("_AlphaClip", 1f);
                mat.SetFloat("_Cutoff", source.GetFloat("_Alpha_Cutoff"));
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.renderQueue = 2450;
                mat.SetOverrideTag("RenderType", "TransparentCutout");
            }
            if (i == 2)
            {
                mat.SetTexture("_BumpMap", source.GetTexture("_Bump"));
                mat.EnableKeyword("_NORMALMAP");
            }
            var swatch = GameObject.CreatePrimitive(PrimitiveType.Quad);
            swatch.name = $"Paper {i}";
            swatch.transform.SetParent(target.transform, false);
            swatch.transform.localPosition = new Vector3((i-1)*.126f, -.19f, 0);
            swatch.transform.localScale = Vector3.one * .118f;
            swatch.GetComponent<MeshRenderer>().sharedMaterial = Save(mat, $"Surface{i}");
        }
        UnityEditor.SceneManagement.EditorSceneManager.SaveScene(target.gameObject.scene);
        Debug.Log("[OBSurface] Lit tube, Paper baseline, cutout and normal map");
    }

    public static void Add(Transform root, Material reference)
    {
        void Plate(string name, Material mat, float x, float y, float z, float w, float h)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.name = name;
            obj.transform.SetParent(root, false);
            obj.transform.localPosition = new Vector3(x, y, z);
            obj.transform.localScale = new Vector3(w, h, .003f);
            obj.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }

        Material Background(string name, Color color)
        {
            var mat = new Material(reference);
            mat.SetColor("_BaseColor", color);
            AssetDatabase.CreateAsset(mat, AssetDatabase.GenerateUniqueAssetPath($"Assets/Scenes/{name}.mat"));
            return mat;
        }

        Plate("Black", Background("Black", Color.black), 0, .045f, .035f, .36f, .25f);
        Plate("Blue", Background("Blue", Color.blue), 0, -.205f, .035f, .36f, .25f);
        var labels = new[] { "Solid", "Alpha", "Add", "AddHalf" };
        for (int i = 0; i < labels.Length; i++)
        {
            string label = labels[i];
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"Assets/ProbeVariants/Blend_{label}.shadergraph");
            if (!shader || ShaderUtil.ShaderHasError(shader)) throw new Exception($"[OBBlend] Invalid {label}");
            var mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, AssetDatabase.GenerateUniqueAssetPath($"Assets/Scenes/Blend_{label}.mat"));
            Plate(label, mat, (i - 1.5f) * .083f, -.085f, .01f, .064f, .4f);
        }
        Plate("Occluder", reference, 0, -.145f, -.035f, .34f, .012f);
        Debug.Log("[OBBlend] Built 4 blend controls and cyan occluder");
    }
}
