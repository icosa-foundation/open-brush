using IsoMesh;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush.Tests
{
    public class TestSdfProjectionFailure
    {
        private static Mapper Sphere(bool subtractLargerSphere)
        {
            var mapper = new Mapper();
            var sphere = new SDFGPUData
            {
                Type = (int)SDFPrimitiveType.Sphere + 1, Data = new Vector4(2, 0, 0, 0),
                Transform = Matrix4x4.identity, Flip = 1, Smoothing = 0.0001f,
            };
            var subtractor = sphere;
            subtractor.Data.x = 3;
            subtractor.CombineType = (int)SDFCombineType.SmoothSubtract;
            mapper.SetData(subtractLargerSphere ? new[] { sphere, subtractor } : new[] { sphere },
                new SDFMaterialGPU[0]);
            mapper.SetSettings(new SDFGroup.Settings { NormalSmoothing = 0.002f });
            return mapper;
        }

        [Test]
        public void ErasedSolidDoesNotProduceASurfacePoint()
        {
            Mapper mapper = Sphere(true);
            foreach (Vector3 query in new[] { Vector3.zero, Vector3.right, Vector3.one * 5 })
            {
                Assert.That(SdfStencil.TryProjectToSurface(mapper, query, 6, 20, out _), Is.False);
                Assert.That(SdfStencil.TryProjectStationaryPointToSurface(mapper, query, 6, 20, out _), Is.False);
            }
        }

        [Test]
        public void SphereCenterCanStillRecoverThroughFallbackProbes()
        {
            Mapper mapper = Sphere(false);
            Assert.That(SdfStencil.TryProjectStationaryPointToSurface(
                mapper, Vector3.zero, 3, 10, out Vector3 point), Is.True);
            Assert.That(point.magnitude, Is.EqualTo(2).Within(0.001f));
        }
    }
}
