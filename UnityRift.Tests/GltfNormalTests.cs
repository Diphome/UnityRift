using System;
using System.IO;
using System.Linq;
using SharpGLTF.Schema2;
using Xunit;

namespace UnityRift.Tests
{
    public class GltfNormalTests
    {
        [Fact]
        public void EnsureNormals_RenormalizesAndReplacesUnusableNormals()
        {
            var model = TestModel.Quad(null,
                new Vector3(0, 0, 0),            // zero (static-batched chunks)
                new Vector3(float.NaN, 0, 1),    // NaN
                new Vector3(0, 0, 5),            // non-unit
                new Vector3(0, 0, 1));           // fine
            var normals = GltfExporterContext.EnsureNormals(model.MeshList[0]);

            foreach (var n in normals)
            {
                Assert.Equal(1f, n.Length(), 4);
                // The quad lies in the XY plane, wound counter-clockwise: its face normal is +Z.
                Assert.Equal(1f, n.Z, 4);
            }
        }

        [Fact]
        public void InvalidNormals_ExportValidGlb()
        {
            var model = TestModel.Quad(TestModel.Material("rock", new Color(0.5f, 0.5f, 0.5f, 1f)),
                new Vector3(0, 0, 0), new Vector3(float.NaN, float.NaN, float.NaN), new Vector3(0, 3, 4), new Vector3(0, 0, 1));
            var path = Path.Combine(Path.GetTempPath(), $"uw_normals_{Guid.NewGuid():N}.glb");
            try
            {
                // Before the fix: SharpGLTF.Validation.DataException "Accessor[1] NORMAL[0]: Invalid Normal".
                Gltf.Exporter.Export(path, model, new Gltf.Settings());
                var loaded = ModelRoot.Load(path); // validates
                var normals = loaded.LogicalMeshes.Single().Primitives.Single().GetVertexAccessor("NORMAL").AsVector3Array();
                Assert.All(normals, n => Assert.Equal(1f, n.Length(), 4));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void DegenerateGeometryWithoutNormals_FallsBackToUp()
        {
            var model = TestModel.Quad(null);
            model.MeshList[0].hasNormal = false;
            foreach (var v in model.MeshList[0].VertexList)
                v.Vertex = new Vector3(1, 1, 1); // every triangle collapses to a point
            var normals = GltfExporterContext.EnsureNormals(model.MeshList[0]);
            Assert.All(normals, n => Assert.Equal(System.Numerics.Vector3.UnitY, n));
        }
    }
}
