using System;
using System.IO;
using System.Linq;
using SharpGLTF.Schema2;
using Xunit;
using NMatrix4x4 = System.Numerics.Matrix4x4;

namespace UnityRift.Tests
{
    public class GltfSkinTests
    {
        [Fact]
        public void IsValidInverseBind_RejectsZeroSingularAndNonAffine()
        {
            Assert.True(GltfExporterContext.IsValidInverseBind(NMatrix4x4.Identity));
            Assert.True(GltfExporterContext.IsValidInverseBind(NMatrix4x4.CreateScale(0.01f) * NMatrix4x4.CreateTranslation(1, 2, 3)));
            Assert.False(GltfExporterContext.IsValidInverseBind(default)); // all zero: Unity's unused-bone bind pose
            Assert.False(GltfExporterContext.IsValidInverseBind(NMatrix4x4.CreateScale(1, 0, 1)));
            var projective = NMatrix4x4.Identity;
            projective.M14 = 0.5f;
            Assert.False(GltfExporterContext.IsValidInverseBind(projective));
            var nan = NMatrix4x4.Identity;
            nan.M22 = float.NaN;
            Assert.False(GltfExporterContext.IsValidInverseBind(nan));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // Olden Era's Death / Despair_skull_mesh: the bone is also scaled to 0 (a hidden part)
        public void ZeroBindPose_ExportsValidGlb(bool zeroScaleBone)
        {
            // Before the fix: ArgumentException "Invalid Matrix. Fail: NonZero (Parameter 'joints[1]')" for the whole model.
            var model = TestModel.SkinnedQuad(TestModel.Identity, new float[16]);
            if (zeroScaleBone)
                model.RootFrame[0].LocalScale = new Vector3(0, 0, 0);
            var path = Path.Combine(Path.GetTempPath(), $"uw_skin_{Guid.NewGuid():N}.glb");
            try
            {
                Gltf.Exporter.Export(path, model, new Gltf.Settings());
                var loaded = ModelRoot.Load(path); // validates
                var skin = loaded.LogicalSkins.Single();
                Assert.Equal(2, skin.JointsCount);
                for (var i = 0; i < skin.JointsCount; i++)
                    Assert.True(GltfExporterContext.IsValidInverseBind(skin.GetJoint(i).InverseBindMatrix));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
