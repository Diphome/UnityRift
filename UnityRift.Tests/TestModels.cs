using System.Collections.Generic;

namespace UnityRift.Tests
{
    internal sealed class TestModel : IImported
    {
        public ImportedFrame RootFrame { get; set; }
        public List<ImportedMesh> MeshList { get; set; } = new List<ImportedMesh>();
        public List<ImportedMaterial> MaterialList { get; set; } = new List<ImportedMaterial>();
        public List<ImportedTexture> TextureList { get; set; } = new List<ImportedTexture>();
        public List<ImportedKeyframedAnimation> AnimationList { get; set; } = new List<ImportedKeyframedAnimation>();
        public List<ImportedMorph> MorphList { get; set; } = new List<ImportedMorph>();

        // One rigid mesh "Root/Quad": two triangles with the given normals and material.
        public static TestModel Quad(ImportedMaterial material, params Vector3[] normals)
        {
            var root = new ImportedFrame(1) { Name = "Root", LocalScale = new Vector3(1, 1, 1) };
            var quad = new ImportedFrame { Name = "Quad", LocalScale = new Vector3(1, 1, 1) };
            root.AddChild(quad);

            var positions = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };
            var vertices = new List<ImportedVertex>();
            for (var i = 0; i < positions.Length; i++)
            {
                vertices.Add(new ImportedVertex
                {
                    Vertex = positions[i],
                    Normal = normals.Length > i ? normals[i] : new Vector3(0, 0, 1),
                    UV = new[] { new[] { positions[i].X, positions[i].Y } },
                });
            }

            var mesh = new ImportedMesh
            {
                Path = quad.Path,
                VertexList = vertices,
                hasNormal = true,
                hasUV = new[] { true },
                SubmeshList = new List<ImportedSubmesh>
                {
                    new ImportedSubmesh
                    {
                        Material = material?.Name,
                        FaceList = new List<ImportedFace>
                        {
                            new ImportedFace { VertexIndices = new[] { 0, 1, 2 } },
                            new ImportedFace { VertexIndices = new[] { 0, 2, 3 } },
                        },
                    },
                },
            };

            var model = new TestModel { RootFrame = root };
            model.MeshList.Add(mesh);
            if (material != null)
                model.MaterialList.Add(material);
            return model;
        }

        // The quad skinned to two bones (Root, Root/Quad) with the given bind poses (row-major, 16 floats each).
        public static TestModel SkinnedQuad(float[] rootBindPose, float[] quadBindPose)
        {
            var model = Quad(null);
            var mesh = model.MeshList[0];
            mesh.BoneList = new List<ImportedBone>
            {
                new ImportedBone { Path = "Root", Matrix = new Matrix4x4(rootBindPose) },
                new ImportedBone { Path = "Root/Quad", Matrix = new Matrix4x4(quadBindPose) },
            };
            foreach (var v in mesh.VertexList)
            {
                v.BoneIndices = new[] { 1, 0, 0, 0 };
                v.Weights = new[] { 1f, 0f, 0f, 0f };
            }
            return model;
        }

        public static readonly float[] Identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

        public static ImportedMaterial Material(string name, Color diffuse) => new ImportedMaterial
        {
            Name = name,
            Diffuse = diffuse,
            Ambient = new Color(0, 0, 0, 1),
            Specular = new Color(0, 0, 0, 1),
            Emissive = new Color(0, 0, 0, 1),
            Reflection = new Color(0, 0, 0, 1),
            Textures = new List<ImportedMaterialTexture>(),
        };
    }
}
