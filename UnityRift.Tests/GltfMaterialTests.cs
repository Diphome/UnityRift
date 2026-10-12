using System;
using System.IO;
using System.Linq;
using SharpGLTF.Schema2;
using Xunit;

namespace UnityRift.Tests
{
    public class GltfMaterialTests
    {
        [Fact]
        public void SplitHdrColor_LeavesLdrColorsAlone()
        {
            var s = GltfExporterContext.SplitHdrColor(0.2f, 0.5f, 1f, 0.75f);
            Assert.False(s.Adjusted);
            Assert.Equal(new System.Numerics.Vector4(0.2f, 0.5f, 1f, 0.75f), s.BaseColor);
            Assert.Equal(0f, s.EmissiveStrength);
        }

        [Fact]
        public void SplitHdrColor_KeepsHueAndMovesExcessToEmission()
        {
            // One of the Olden Era values that made SharpGLTF refuse the whole animator.
            var s = GltfExporterContext.SplitHdrColor(11.98431f, 5.992157f, 2.9960785f, 1f);
            Assert.True(s.Adjusted);
            Assert.Equal(1f, s.BaseColor.X, 5);
            Assert.Equal(0.5f, s.BaseColor.Y, 5);
            Assert.Equal(0.25f, s.BaseColor.Z, 5);
            Assert.Equal(1f, s.BaseColor.W);
            Assert.Equal(new System.Numerics.Vector3(s.BaseColor.X, s.BaseColor.Y, s.BaseColor.Z), s.Emissive);
            Assert.Equal(10.98431f, s.EmissiveStrength, 4);
        }

        [Fact]
        public void SplitHdrColor_SanitizesNegativeNanAndAlpha()
        {
            var s = GltfExporterContext.SplitHdrColor(-1f, float.NaN, 0.5f, 3f);
            Assert.True(s.Adjusted);
            Assert.Equal(new System.Numerics.Vector4(0f, 0f, 0.5f, 1f), s.BaseColor);
            Assert.Equal(0f, s.EmissiveStrength);
        }

        [Fact]
        public void HdrMaterial_ExportsValidGlb()
        {
            var material = TestModel.Material("Abyssal_envoy_body", new Color(11.98431f, 2f, 1.2705883f, 1f));
            var path = Path.Combine(Path.GetTempPath(), $"uw_hdr_{Guid.NewGuid():N}.glb");
            try
            {
                Gltf.Exporter.Export(path, TestModel.Quad(material), new Gltf.Settings());

                var model = ModelRoot.Load(path); // validates
                var m = model.LogicalMaterials.Single(x => x.Name == "Abyssal_envoy_body");
                var baseColor = m.FindChannel("BaseColor").Value.Color;
                Assert.True(baseColor.X <= 1f && baseColor.Y <= 1f && baseColor.Z <= 1f);
                var emissive = m.FindChannel("Emissive").Value;
                Assert.Equal(10.98431f, emissive.GetFactor("EmissiveStrength"), 3);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
