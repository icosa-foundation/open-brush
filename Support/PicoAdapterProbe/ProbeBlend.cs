using System;
using UnityEditor;
using UnityEngine;

public static class ProbeBlend
{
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
