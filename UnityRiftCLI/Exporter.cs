using UnityRift;
using UnityRiftCLI.Options;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace UnityRiftCLI
{
    internal static class Exporter
    {
        private static readonly HashSet<string> ExportPathHashSet = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        private static bool TryExportFile(string dir, AssetItem item, string extension, out string fullPath, string mode = "Export")
        {
            var fileName = FixFileName(item.Text);
            var filenameFormat = CLIOptions.o_filenameFormat.Value;
            var canOverwrite = CLIOptions.f_overwriteExisting.Value;
            switch (filenameFormat)
            {
                case FilenameFormat.AssetName_PathID:
                    fileName = $"{fileName} @{item.m_PathID}";
                    break;
                case FilenameFormat.PathID:
                    fileName = item.m_PathID.ToString();
                    break;
            }
            if (filenameFormat == FilenameFormat.AssetName)
            {
                fileName = ExportNames.BaseName(item, fileName);
            }
            fullPath = Path.Combine(dir, fileName + extension);
            if (ExportPathHashSet.Add(fullPath))
            {
                if (CanWrite(fullPath, dir, canOverwrite))
                {
                    return true;
                }
            }
            else if (filenameFormat == FilenameFormat.AssetName)
            {
                fullPath = Path.Combine(dir, ExportNames.CollisionName(item, FixFileName(item.Text)) + extension);
                if (CanWrite(fullPath, dir, canOverwrite))
                {
                    return true;
                }
            }
            Logger.Warning($"{mode}: file \"{fullPath.Color(ColorConsole.BrightYellow)}\" already exists, skipped (use -r to overwrite)");
            ExportReport.Skipped(item, "file already exists (use -r to overwrite)");
            return false;
        }

        private static bool CanWrite(string fullPath, string dir, bool canOverwrite)
        {
            if (!canOverwrite && File.Exists(fullPath))
                return false;
            Directory.CreateDirectory(dir);
            return true;
        }

        private static bool ExportVideoClip(AssetItem item, string exportPath)
        {
            var m_VideoClip = (VideoClip)item.Asset;
            if (m_VideoClip.m_ExternalResources.m_Size > 0)
            {
                if (!TryExportFile(exportPath, item, Path.GetExtension(m_VideoClip.m_OriginalPath), out var exportFullPath))
                    return false;

                if (CLIOptions.o_logLevel.Value <= LoggerEvent.Debug)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine($"VideoClip format: {m_VideoClip.m_Format}");
                    sb.AppendLine($"VideoClip width: {m_VideoClip.Width}");
                    sb.AppendLine($"VideoClip height: {m_VideoClip.Height}");
                    sb.AppendLine($"VideoClip frame rate: {m_VideoClip.m_FrameRate:.0##}");
                    sb.AppendLine($"VideoClip split alpha: {m_VideoClip.m_HasSplitAlpha}");
                    Logger.Debug(sb.ToString());
                }

                m_VideoClip.m_VideoData.WriteData(exportFullPath);
                Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
                return true;
            }
            return false;
        }

        private static bool ExportMovieTexture(AssetItem item, string exportPath)
        {
            var m_MovieTexture = (MovieTexture)item.Asset;
            if (!TryExportFile(exportPath, item, ".ogv", out var exportFullPath))
                return false;
            File.WriteAllBytes(exportFullPath, m_MovieTexture.m_MovieData);

            Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
            return true;
        }

        private static bool ExportShader(AssetItem item, string exportPath)
        {
            if (!TryExportFile(exportPath, item, ".shader", out var exportFullPath))
                return false;
            var m_Shader = (Shader)item.Asset;
            var str = m_Shader.Convert();
            File.WriteAllText(exportFullPath, str);

            Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
            return true;
        }

        private static bool ExportTextAsset(AssetItem item, string exportPath)
        {
            var m_TextAsset = (TextAsset)item.Asset;
            var extension = ".txt";
            if (!CLIOptions.f_notRestoreExtensionName.Value)
            {
                if (Path.HasExtension(m_TextAsset.m_Name))
                {
                    extension = "";
                }
                else
                {
                    var extFromContainer = Path.GetExtension(item.Container);
                    if (!string.IsNullOrEmpty(extFromContainer))
                    {
                        extension = extFromContainer;
                    }
                }
            }
            if (!TryExportFile(exportPath, item, extension, out var exportFullPath))
                return false;
            File.WriteAllBytes(exportFullPath, m_TextAsset.m_Script);

            Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
            return true;
        }

        private static bool ExportMonoBehaviour(AssetItem item, string exportPath)
        {
            if (!TryExportFile(exportPath, item, ".json", out var exportFullPath))
                return false;
            var m_MonoBehaviour = (MonoBehaviour)item.Asset;
            var type = m_MonoBehaviour.ToType();
            if (type == null)
            {
                var m_Type = m_MonoBehaviour.ConvertToTypeTree(Studio.assemblyLoader);
                type = m_MonoBehaviour.ToType(m_Type);
            }
            if (type != null)
            {
                // The asset's own PathID, so m_FileID/m_PathID references between exported JSON files can be resolved.
                if (!type.Contains("m_PathID"))
                    type.Insert(0, "m_PathID", m_MonoBehaviour.m_PathID);
                var str = JsonConvert.SerializeObject(type, Formatting.Indented);
                File.WriteAllText(exportFullPath, str);

                Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
                return true;
            }
            return false;
        }

        private static bool ExportAnimationClip(AssetItem item, string exportPath)
        {
            if (!TryExportFile(exportPath, item, ".json", out var exportFullPath))
                return false;
            var m_AnimationClip = (AnimationClip)item.Asset;
            var clip = AnimationClipJson.Build(m_AnimationClip, item.Container, Studio.ResolveBindingPath);
            File.WriteAllText(exportFullPath, JsonConvert.SerializeObject(clip, Formatting.Indented));

            Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\" ({clip.SpriteCurves.Count} sprite curve(s), {clip.FloatCurves.Count} float curve(s))");
            return true;
        }

        private static bool ExportFont(AssetItem item, string exportPath)
        {
            var m_Font = (Font)item.Asset;
            if (m_Font.m_FontData != null)
            {
                var extension = ".ttf";
                if (m_Font.m_FontData[0] == 79 && m_Font.m_FontData[1] == 84 && m_Font.m_FontData[2] == 84 && m_Font.m_FontData[3] == 79)
                {
                    extension = ".otf";
                }
                if (!TryExportFile(exportPath, item, extension, out var exportFullPath))
                    return false;
                File.WriteAllBytes(exportFullPath, m_Font.m_FontData);

                Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
                return true;
            }
            return false;
        }

        private static bool ExportMesh(AssetItem item, string exportPath)
        {
            var m_Mesh = (Mesh)item.Asset;
            m_Mesh.ProcessData();

            if (m_Mesh.m_VertexCount <= 0)
                return false;

            // Honor --model-format for standalone Mesh assets: FBX keeps the classic
            // Wavefront OBJ output; glTF/GLB route through the shared model exporter.
            if (CLIOptions.o_modelFormat.Value == ModelFormat.Gltf || CLIOptions.o_modelFormat.Value == ModelFormat.Glb)
            {
                if (!TryExportFile(exportPath, item, ModelExt(), out var modelPath))
                    return false;
                var convert = new ModelConverter(m_Mesh, CLIOptions.o_imageFormat.Value);
                ExportModel(convert, modelPath);
                Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{modelPath}\"");
                return true;
            }

            if (!TryExportFile(exportPath, item, ".obj", out var exportFullPath))
                return false;

            var sb = new StringBuilder();
            sb.AppendLine("g " + m_Mesh.m_Name);

            #region Vertices
            if (m_Mesh.m_Vertices == null || m_Mesh.m_Vertices.Length == 0)
            {
                return false;
            }

            int c = 3;
            if (m_Mesh.m_Vertices.Length == m_Mesh.m_VertexCount * 4)
            {
                c = 4;
            }

            for (int v = 0; v < m_Mesh.m_VertexCount; v++)
            {
                sb.Append($"v {-m_Mesh.m_Vertices[v * c]} {m_Mesh.m_Vertices[v * c + 1]} {m_Mesh.m_Vertices[v * c + 2]}\r\n");
            }
            #endregion

            #region UV
            if (m_Mesh.m_UV0?.Length > 0)
            {
                c = 4;
                if (m_Mesh.m_UV0.Length == m_Mesh.m_VertexCount * 2)
                {
                    c = 2;
                }
                else if (m_Mesh.m_UV0.Length == m_Mesh.m_VertexCount * 3)
                {
                    c = 3;
                }

                for (int v = 0; v < m_Mesh.m_VertexCount; v++)
                {
                    sb.AppendFormat("vt {0} {1}\r\n", m_Mesh.m_UV0[v * c], m_Mesh.m_UV0[v * c + 1]);
                }
            }
            #endregion

            #region Normals
            if (m_Mesh.m_Normals?.Length > 0)
            {
                if (m_Mesh.m_Normals.Length == m_Mesh.m_VertexCount * 3)
                {
                    c = 3;
                }
                else if (m_Mesh.m_Normals.Length == m_Mesh.m_VertexCount * 4)
                {
                    c = 4;
                }

                for (int v = 0; v < m_Mesh.m_VertexCount; v++)
                {
                    sb.AppendFormat("vn {0} {1} {2}\r\n", -m_Mesh.m_Normals[v * c], m_Mesh.m_Normals[v * c + 1], m_Mesh.m_Normals[v * c + 2]);
                }
            }
            #endregion

            #region Face
            int sum = 0;
            for (var i = 0; i < m_Mesh.m_SubMeshes.Count; i++)
            {
                sb.AppendLine($"g {m_Mesh.m_Name}_{i}");
                int indexCount = (int)m_Mesh.m_SubMeshes[i].indexCount;
                var end = sum + indexCount / 3;
                for (int f = sum; f < end; f++)
                {
                    sb.AppendFormat("f {0}/{0}/{0} {1}/{1}/{1} {2}/{2}/{2}\r\n", m_Mesh.m_Indices[f * 3 + 2] + 1, m_Mesh.m_Indices[f * 3 + 1] + 1, m_Mesh.m_Indices[f * 3] + 1);
                }

                sum = end;
            }
            #endregion

            sb.Replace("NaN", "0");
            File.WriteAllText(exportFullPath, sb.ToString());
            Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
            return true;
        }

        public static bool ExportAnimator(AssetItem item, string exportPath, List<AssetItem> animationList = null)
        {
            var ext = ModelExt();
            var m_Animator = (Animator)item.Asset;
            // glTF only writes nodes that carry a mesh, so a mesh-less Animator (2D sprite / UI rig) would come out as an
            // empty ~160-byte file with its animations dropped: skip those for glTF always, for FBX (which keeps the bare
            // node tree + animation) only with --skip-empty-animators. Checked before the clips are converted.
            var isGltf = CLIOptions.o_modelFormat.Value == ModelFormat.Gltf || CLIOptions.o_modelFormat.Value == ModelFormat.Glb;
            var skipEmpty = isGltf || CLIOptions.f_skipEmptyAnimators.Value;
            var convert = new ModelConverter(m_Animator, CLIOptions.o_imageFormat.Value, animationList?.Select(x => (AnimationClip)x.Asset).ToList(), skipEmpty);
            if (skipEmpty && (convert.MeshList == null || convert.MeshList.All(m => m.VertexList == null || m.VertexList.Count == 0)))
            {
                var reason = isGltf ? "no mesh (2D/UI animator): glTF output would be empty" : "no renderable mesh (--skip-empty-animators)";
                Logger.Debug($"Animator \"{item.Text}\": no renderable mesh, skipped");
                ExportReport.Skipped(item, reason);
                return false;
            }

            // A name already used in this run gets the duplicate suffix. This used to test File.Exists, so re-running with
            // -r moved every animator to a "<name>_#<index>" folder at the output root.
            var folder = Path.Combine(exportPath, ModelFolderPrefix() + "_Animator");
            var name = ExportNames.BaseName(item, item.Text);
            var exportFullPath = Path.Combine(folder, name, name + ext);
            if (!ExportPathHashSet.Add(exportFullPath))
            {
                name = ExportNames.CollisionName(item, item.Text);
                exportFullPath = Path.Combine(folder, name, item.Text + ext);
                ExportPathHashSet.Add(exportFullPath);
            }
            if (!CLIOptions.f_overwriteExisting.Value && File.Exists(exportFullPath))
            {
                Logger.Warning($"Animator: file \"{exportFullPath.Color(ColorConsole.BrightYellow)}\" already exists, skipped (use -r to overwrite)");
                ExportReport.Skipped(item, "file already exists (use -r to overwrite)");
                return false;
            }
            ExportModel(convert, exportFullPath);
            return true;
        }

        private static string ModelExt()
        {
            switch (CLIOptions.o_modelFormat.Value)
            {
                case ModelFormat.Gltf: return ".gltf";
                case ModelFormat.Glb: return ".glb";
                default: return ".fbx";
            }
        }

        private static string ModelFolderPrefix()
        {
            switch (CLIOptions.o_modelFormat.Value)
            {
                case ModelFormat.Gltf: return "GLTF";
                case ModelFormat.Glb: return "GLB";
                default: return "FBX";
            }
        }

        private static void ExportModel(IImported convert, string exportPath)
        {
            switch (CLIOptions.o_modelFormat.Value)
            {
                case ModelFormat.Gltf:
                    ExportGltf(convert, exportPath, Gltf.Format.Gltf);
                    break;
                case ModelFormat.Glb:
                    ExportGltf(convert, exportPath, Gltf.Format.Glb);
                    break;
                default:
                    ExportFbx(convert, exportPath);
                    break;
            }
        }

        private static void ExportFbx(IImported convert, string exportPath)
        {
            var fbxSettings = new Fbx.Settings
            {
                BoneSize = CLIOptions.o_fbxBoneSize.Value,
                ScaleFactor = CLIOptions.o_fbxScaleFactor.Value,
                ExportAllUvsAsDiffuseMaps = CLIOptions.f_fbxUvsAsDiffuseMaps.Value,
                ExportAnimations = CLIOptions.o_fbxAnimMode.Value != AnimationExportMode.Skip,
                FbxFormat = CLIOptions.f_fbxAsciiFormat.Value ? 1 : 0,
            };
            ModelExporter.ExportFbx(exportPath, convert, fbxSettings);
        }

        private static void ExportGltf(IImported convert, string exportPath, Gltf.Format format)
        {
            var gltfSettings = new Gltf.Settings
            {
                Format = format,
                ScaleFactor = CLIOptions.o_fbxScaleFactor.Value,
                ExportAnimations = CLIOptions.o_fbxAnimMode.Value != AnimationExportMode.Skip,
            };
            ModelExporter.ExportGltf(exportPath, convert, gltfSettings);
        }

        public static bool ExportRawFile(AssetItem item, string exportPath)
        {
            if (!TryExportFile(exportPath, item, ".dat", out var exportFullPath, mode: "ExportRaw"))
                return false;
            switch (item.Asset)
            {
                case Texture2D m_Texture2D:
                    if (!string.IsNullOrEmpty(m_Texture2D.m_StreamData?.path))
                    {
                        m_Texture2D.image_data.WriteData(exportFullPath.Replace(".dat", "_data.dat"));
                    }
                    break;
                case AudioClip m_AudioClip:
                    if (!string.IsNullOrEmpty(m_AudioClip.m_Source))
                    {
                        m_AudioClip.m_AudioData.WriteData(exportFullPath.Replace(".dat", "_data.dat"));
                    }
                    break;
                case VideoClip m_VideoClip:
                    if (!string.IsNullOrEmpty(m_VideoClip.m_ExternalResources.m_Source))
                    {
                        m_VideoClip.m_VideoData.WriteData(exportFullPath.Replace(".dat", "_data.dat"));
                    }
                    break;
                case MonoBehaviour m_MonoBehaviour when CLIOptions.f_rawByteArrayFromMono.Value:
                    var reader = m_MonoBehaviour.reader;
                    reader.Reset();
                    var assetData = reader.ReadBytes(28); //PPtr<GameObject> m_GameObject, m_Enabled, PPtr<MonoScript>
                    var assetNameLen = reader.ReadInt32();
                    reader.Position -= 4;
                    var assetNameBytes = reader.ReadBytes(assetNameLen + 4);
                    if (assetNameLen > 0)
                        reader.AlignStream();
                    var arrayLen = reader.ReadInt32();
                    if (arrayLen <= 0 || arrayLen > reader.Remaining)
                        break;
                    using (var outStream = new FileStream(exportFullPath.Replace(".dat", "_extracted.dat"), FileMode.Create))
                    {
                        reader.BaseStream.CopyTo(outStream, size: arrayLen);
                    }
                    using (var outStream = new FileStream(exportFullPath, FileMode.Create))
                    {
                        outStream.Write(assetData, 0, assetData.Length);
                        outStream.Write(assetNameBytes, 0, assetNameBytes.Length);
                        if (reader.Remaining > 0)
                            reader.BaseStream.CopyTo(outStream, size: reader.Remaining);
                    }
                    Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
                    return true;
            }
            File.WriteAllBytes(exportFullPath, item.Asset.GetRawData());

            Logger.Debug($"{item.TypeString} \"{item.Text}\" exported to \"{exportFullPath}\"");
            return true;
        }

        public static bool ExportDumpFile(AssetItem item, string exportPath)
        {
            if (!TryExportFile(exportPath, item, ".txt", out var exportFullPath, mode: "Dump"))
                return false;
            var str = item.Asset.Dump();
            if (str == null && item.Asset is MonoBehaviour m_MonoBehaviour)
            {
                var m_Type = m_MonoBehaviour.ConvertToTypeTree(Studio.assemblyLoader);
                str = m_MonoBehaviour.Dump(m_Type);
            }
            if (string.IsNullOrEmpty(str))
            {
                str = item.Asset.DumpObject();
            }
            if (str != null)
            {
                File.WriteAllText(exportFullPath, str);
                Logger.Debug($"{item.TypeString} \"{item.Text}\" saved to \"{exportFullPath}\"");
                return true;
            }
            return false;
        }

        public static bool ExportConvertFile(AssetItem item, string exportPath)
        {
            switch (item.Type)
            {
                case ClassIDType.Texture2D:
                case ClassIDType.Texture2DArray:
                case ClassIDType.Sprite:
                case ClassIDType.AudioClip:
                    throw new System.NotImplementedException();
                case ClassIDType.VideoClip:
                    return ExportVideoClip(item, exportPath);
                case ClassIDType.MovieTexture:
                    return ExportMovieTexture(item, exportPath);
                case ClassIDType.Shader:
                    return ExportShader(item, exportPath);
                case ClassIDType.TextAsset:
                    return ExportTextAsset(item, exportPath);
                case ClassIDType.MonoBehaviour:
                    return ExportMonoBehaviour(item, exportPath);
                case ClassIDType.Font:
                    return ExportFont(item, exportPath);
                case ClassIDType.Mesh:
                    return ExportMesh(item, exportPath);
                case ClassIDType.AnimationClip:
                    return ExportAnimationClip(item, exportPath);
                default:
                    return ExportRawFile(item, exportPath);
            }
        }

        public static void ExportGameObject(GameObject gameObject, string exportPath, List<AssetItem> animationList = null)
        {
            var convert = animationList != null
                ? new ModelConverter(gameObject, CLIOptions.o_imageFormat.Value, animationList.Select(x => (AnimationClip)x.Asset).ToList())
                : new ModelConverter(gameObject, CLIOptions.o_imageFormat.Value);
            var modelName = FixFileName(gameObject.m_Name);
            var ext = ModelExt();
            var exportFullPath = Path.Combine(exportPath, ModelFolderPrefix() + "_GameObjects", modelName, modelName + ext);
            if (File.Exists(exportFullPath))
            {
                exportFullPath = Path.Combine(exportPath, $"{modelName}_{gameObject.GetHashCode():X}", modelName + ext);
            }
            ExportModel(convert, exportFullPath);
        }

        public static string FixFileName(string str)
        {
            return str.Length >= 260
                ? Path.GetRandomFileName()
                : Path.GetInvalidFileNameChars().Aggregate(str, (current, c) => current.Replace(c, '_'));
        }

        public static void ClearHash()
        {
            ExportPathHashSet.Clear();
        }
    }
}
