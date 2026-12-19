using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A sampled point on a camera path")]
    [MoonSharpUserData]
    public class CameraPathSampleApiWrapper
    {
        [MoonSharpHidden] public TrTransform _Transform;

        [LuaDocsDescription("The time used to sample the camera path")]
        [LuaSafe]
        public float time { get; }

        [LuaDocsDescription("The sampled transform")]
        [LuaSafe]
        public TrTransform transform => _Transform;

        [LuaDocsDescription("The sampled position")]
        [LuaSafe]
        public Vector3 position => _Transform.translation;

        [LuaDocsDescription("The sampled rotation")]
        [LuaSafe]
        public Quaternion rotation => _Transform.rotation;

        [LuaDocsDescription("The sampled camera speed")]
        [LuaSafe]
        public float speed { get; }

        [LuaDocsDescription("The sampled camera field of view")]
        [LuaSafe]
        public float fov { get; }

        [LuaDocsDescription("The sampled position along the path as a ratio from 0 to 1")]
        [LuaSafe]
        public float pathRatio { get; }

        public CameraPathSampleApiWrapper(float time, TrTransform transform, float speed, float fov, float pathRatio)
        {
            this.time = time;
            _Transform = transform;
            this.speed = speed;
            this.fov = fov;
            this.pathRatio = pathRatio;
        }
    }
}
