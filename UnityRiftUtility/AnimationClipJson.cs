using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace UnityRift
{
    /// <summary>
    /// "-t animationClip": one JSON per AnimationClip with its sprite-swap (PPtr) curves resolved to the sprites
    /// (name, PathID, file, pivot) and its float curves. Built clips keep their curves in the muscle clip
    /// (streamed / dense / constant blocks, one value per curve in m_ClipBindingConstant order; a PPtr curve's value
    /// is an index into pptrCurveMapping); legacy clips keep m_PPtrCurves / m_FloatCurves as authored.
    /// </summary>
    public static class AnimationClipJson
    {
        public sealed class Clip
        {
            [JsonProperty("name")] public string Name;
            [JsonProperty("pathId")] public long PathId;
            [JsonProperty("container")] public string Container;
            [JsonProperty("sampleRate")] public float SampleRate;
            [JsonProperty("stopTime")] public float StopTime;
            [JsonProperty("loop")] public bool Loop;
            [JsonProperty("spriteCurves")] public List<SpriteCurve> SpriteCurves = new List<SpriteCurve>();
            [JsonProperty("floatCurves")] public List<FloatCurve> FloatCurves = new List<FloatCurve>();
        }

        public sealed class SpriteCurve
        {
            [JsonProperty("path")] public string Path;
            [JsonProperty("attribute")] public string Attribute;
            [JsonProperty("classId")] public int ClassId;
            [JsonProperty("keys")] public List<SpriteKey> Keys = new List<SpriteKey>();
        }

        public sealed class SpriteKey
        {
            [JsonProperty("time")] public float Time;
            [JsonProperty("sprite")] public SpriteRef Sprite;
        }

        public sealed class SpriteRef
        {
            /// <summary>Null when the sprite's file isn't loaded (name and pivot unknown, PathID and file still set).</summary>
            [JsonProperty("name")] public string Name;
            [JsonProperty("pathId")] public long PathId;
            [JsonProperty("file")] public string File;
            [JsonProperty("pivot")] public float[] Pivot;
        }

        public sealed class FloatCurve
        {
            [JsonProperty("path")] public string Path;
            [JsonProperty("attribute")] public string Attribute;
            [JsonProperty("classId")] public int ClassId;
            [JsonProperty("keys")] public List<FloatKey> Keys = new List<FloatKey>();
        }

        public sealed class FloatKey
        {
            [JsonProperty("time")] public float Time;
            [JsonProperty("value")] public float Value;
        }

        // Non-Transform bindings store the CRC32 of the property name; these are the ones 2D/UI clips animate.
        private static readonly string[] KnownAttributes =
        {
            "m_Sprite", "m_IsActive", "m_Enabled", "m_FlipX", "m_FlipY", "m_SortingOrder", "m_Alpha", "m_FillAmount",
            "m_Color.r", "m_Color.g", "m_Color.b", "m_Color.a",
            "m_AnchoredPosition.x", "m_AnchoredPosition.y", "m_SizeDelta.x", "m_SizeDelta.y",
            "m_AnchorMin.x", "m_AnchorMin.y", "m_AnchorMax.x", "m_AnchorMax.y", "m_Pivot.x", "m_Pivot.y",
            "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z",
            "m_LocalScale.x", "m_LocalScale.y", "m_LocalScale.z",
            "localEulerAnglesRaw.x", "localEulerAnglesRaw.y", "localEulerAnglesRaw.z",
            "m_Size.x", "m_Size.y", "m_FontSize", "m_fontSize", "m_Volume", "m_Intensity", "m_Range",
            "m_text", "m_Text", "m_Material", "m_Texture",
        };
        private static readonly Dictionary<uint, string> AttributeNames = KnownAttributes
            .GroupBy(Crc)
            .ToDictionary(g => g.Key, g => g.First());

        public static uint Crc(string str)
        {
            var bytes = Encoding.UTF8.GetBytes(str);
            return SevenZip.CRC.CalculateDigest(bytes, 0, (uint)bytes.Length);
        }

        /// <param name="pathResolver">Binding path CRC to transform path; null or a miss writes the CRC as a string.</param>
        public static Clip Build(AnimationClip clip, string container, Func<uint, string> pathResolver)
        {
            var result = new Clip
            {
                Name = clip.m_Name,
                PathId = clip.m_PathID,
                Container = container ?? "",
                SampleRate = clip.m_SampleRate,
            };
            if (clip.m_MuscleClip != null)
            {
                result.StopTime = clip.m_MuscleClip.m_StopTime;
                result.Loop = clip.m_MuscleClip.m_LoopTime;
            }
            else
            {
                result.Loop = clip.m_WrapMode == 2; //WrapMode.Loop
            }

            // Legacy / editor-style curves, stored as authored.
            foreach (var curve in clip.m_PPtrCurves ?? new List<PPtrCurve>())
            {
                var spriteCurve = new SpriteCurve { Path = curve.path, Attribute = curve.attribute, ClassId = curve.classID };
                foreach (var key in curve.curve)
                    spriteCurve.Keys.Add(new SpriteKey { Time = key.time, Sprite = ResolveSprite(key.value, out _) });
                AddSpriteCurve(result, spriteCurve, curve.curve.Select(x => x.value));
            }
            foreach (var curve in clip.m_FloatCurves ?? new List<UnityRift.FloatCurve>())
            {
                var floatCurve = new FloatCurve { Path = curve.path, Attribute = curve.attribute, ClassId = (int)curve.classID };
                floatCurve.Keys.AddRange(curve.curve.m_Curve.Select(x => new FloatKey { Time = x.time, Value = x.value }));
                result.FloatCurves.Add(floatCurve);
            }

            var muscleClip = clip.m_MuscleClip?.m_Clip?.data;
            if (muscleClip != null)
            {
                var bindings = clip.m_ClipBindingConstant ?? muscleClip.ConvertValueArrayToGenericBinding();
                ReadMuscleClip(clip, muscleClip, bindings, result, pathResolver);
            }

            if (result.StopTime <= 0)
            {
                var times = result.SpriteCurves.SelectMany(x => x.Keys.Select(k => k.Time))
                    .Concat(result.FloatCurves.SelectMany(x => x.Keys.Select(k => k.Time)));
                result.StopTime = times.DefaultIfEmpty(0f).Max();
            }
            return result;
        }

        private static void ReadMuscleClip(AnimationClip clip, UnityRift.Clip muscleClip, AnimationClipBindingConstant bindings, Clip result, Func<uint, string> pathResolver)
        {
            // Curve index -> (binding, component). Transform bindings span 3 or 4 curves, the others one.
            var curveMap = new List<(GenericBinding binding, int component)>();
            foreach (var binding in bindings.genericBindings)
            {
                var width = CurveWidth(binding);
                for (var i = 0; i < width; i++)
                    curveMap.Add((binding, i));
            }
            var keys = new Dictionary<int, List<FloatKey>>();
            void Add(int index, float time, float value)
            {
                if (!keys.TryGetValue(index, out var list))
                    keys[index] = list = new List<FloatKey>();
                list.Add(new FloatKey { Time = time, Value = value });
            }

            // Streamed: the first and last frames are the -FLT_MAX / +inf sentinels of the curve evaluator. The first one
            // holds each curve's value at the clip start; a discrete (sprite) curve's first key is only stored there.
            var startTime = clip.m_MuscleClip.m_StartTime;
            var streamedFrames = muscleClip.m_StreamedClip?.ReadData() ?? new List<StreamedClip.StreamedFrame>();
            var startValues = new Dictionary<int, float>();
            foreach (var frame in streamedFrames)
            {
                if (float.IsInfinity(frame.time) || frame.time < -1e30f || frame.time > 1e30f)
                {
                    if (frame.time < 0)
                        foreach (var key in frame.keyList)
                            startValues[key.index] = key.value;
                    continue;
                }
                foreach (var key in frame.keyList)
                    Add(key.index, frame.time, key.value);
            }
            foreach (var start in startValues)
            {
                if (!keys.TryGetValue(start.Key, out var list) || list.Min(x => x.Time) > startTime)
                    Add(start.Key, startTime, start.Value);
            }
            // A clip in 2022.3.19+ counts its stepped (discrete) streamed curves apart from the continuous ones.
            var streamCount = (int)(muscleClip.m_StreamedClip?.curveCount ?? 0) + (int)(muscleClip.m_StreamedClip?.discreteCurveCount ?? 0);
            var dense = muscleClip.m_DenseClip;
            var denseCount = 0;
            if (dense != null && dense.m_CurveCount > 0)
            {
                denseCount = (int)dense.m_CurveCount;
                for (var frameIndex = 0; frameIndex < dense.m_FrameCount; frameIndex++)
                {
                    var time = dense.m_BeginTime + frameIndex / dense.m_SampleRate;
                    var offset = frameIndex * denseCount;
                    for (var i = 0; i < denseCount && offset + i < dense.m_SampleArray.Length; i++)
                        Add(streamCount + i, time, dense.m_SampleArray[offset + i]);
                }
            }
            // Constant: one value held over the whole clip, written as a key at its start and one at its end.
            var constant = muscleClip.m_ConstantClip;
            if (constant?.data != null)
            {
                var stopTime = clip.m_MuscleClip.m_StopTime;
                for (var i = 0; i < constant.data.Length; i++)
                {
                    Add(streamCount + denseCount + i, startTime, constant.data[i]);
                    if (stopTime > startTime)
                        Add(streamCount + denseCount + i, stopTime, constant.data[i]);
                }
            }

            foreach (var group in keys.Where(x => x.Key >= 0 && x.Key < curveMap.Count).OrderBy(x => x.Key))
            {
                var (binding, component) = curveMap[group.Key];
                var path = ResolvePath(binding.path, pathResolver);
                var curveKeys = group.Value.OrderBy(x => x.Time).ToList();
                if (binding.isPPtrCurve != 0)
                {
                    var spriteCurve = new SpriteCurve { Path = path, Attribute = AttributeName(binding, component), ClassId = (int)binding.typeID };
                    var pptrs = new List<PPtr<Object>>();
                    foreach (var key in curveKeys)
                    {
                        var index = (int)Math.Round(key.Value);
                        if (index < 0 || index >= bindings.pptrCurveMapping.Count)
                            continue;
                        var pptr = bindings.pptrCurveMapping[index];
                        pptr.AssetsFile = pptr.AssetsFile ?? clip.assetsFile;
                        pptrs.Add(pptr);
                        spriteCurve.Keys.Add(new SpriteKey { Time = key.Time, Sprite = ResolveSprite(pptr, out _) });
                    }
                    AddSpriteCurve(result, spriteCurve, pptrs);
                }
                else
                {
                    var floatCurve = new FloatCurve { Path = path, Attribute = AttributeName(binding, component), ClassId = (int)binding.typeID };
                    floatCurve.Keys.AddRange(curveKeys);
                    result.FloatCurves.Add(floatCurve);
                }
            }
        }

        // Only PPtr curves that swap sprites are sprite curves; one with no loaded target is kept (as long as none
        // of its targets is known to be something else) so a sprite in a file that wasn't loaded isn't lost.
        private static void AddSpriteCurve(Clip result, SpriteCurve curve, IEnumerable<PPtr<Object>> targets)
        {
            var anySprite = false;
            foreach (var pptr in targets)
            {
                if (pptr == null || pptr.IsNull || pptr.AssetsFile == null || !pptr.TryGet(out Object obj))
                    continue;
                if (obj is Sprite || (obj is LazyObject lazy && lazy.type == ClassIDType.Sprite))
                    anySprite = true;
                else
                    return;
            }
            if (anySprite || curve.Attribute == "m_Sprite")
                result.SpriteCurves.Add(curve);
        }

        private static SpriteRef ResolveSprite(PPtr<Object> pptr, out Sprite sprite)
        {
            sprite = null;
            if (pptr == null || pptr.IsNull)
                return null;
            var spriteRef = new SpriteRef { PathId = pptr.m_PathID, File = ExternalFileName(pptr) };
            if (pptr.AssetsFile != null && pptr.TryGet(out sprite))
            {
                spriteRef.Name = sprite.m_Name;
                spriteRef.File = sprite.assetsFile.fileName;
                spriteRef.Pivot = new[] { sprite.m_Pivot.X, sprite.m_Pivot.Y };
            }
            return spriteRef;
        }

        private static string ExternalFileName(PPtr<Object> pptr)
        {
            var file = pptr.AssetsFile;
            if (file == null)
                return null;
            if (pptr.m_FileID == 0)
                return file.fileName;
            var index = pptr.m_FileID - 1;
            return index < file.m_Externals.Count ? file.m_Externals[index].fileName : null;
        }

        private static string ResolvePath(uint hash, Func<uint, string> pathResolver)
        {
            if (hash == 0)
                return "";
            return pathResolver?.Invoke(hash) ?? hash.ToString();
        }

        private static string AttributeName(GenericBinding binding, int component)
        {
            if (binding.typeID == ClassIDType.Transform)
            {
                var axis = "xyzw"[component].ToString();
                switch (binding.attribute)
                {
                    case 1: return "m_LocalPosition." + axis;
                    case 2: return "m_LocalRotation." + axis;
                    case 3: return "m_LocalScale." + axis;
                    case 4: return "localEulerAnglesRaw." + axis;
                }
            }
            if (binding.customType == 23 && binding.attribute == 0) //kBindSpriteRendererSprite
                return "m_Sprite";
            return AttributeNames.TryGetValue(binding.attribute, out var name) ? name : binding.attribute.ToString();
        }

        // Must match AnimationClipBindingConstant.FindBinding.
        private static int CurveWidth(GenericBinding binding)
        {
            if (binding.typeID != ClassIDType.Transform)
                return 1;
            switch (binding.attribute)
            {
                case 1:
                case 3:
                case 4:
                    return 3;
                case 2:
                    return 4;
                default:
                    return 1;
            }
        }

        /// <summary>
        /// Binding path CRC -> transform path, for every loaded transform relative to each of its ancestors
        /// (an Animator's bindings are relative to its own GameObject, which can sit anywhere in the hierarchy).
        /// </summary>
        public static Dictionary<uint, string> BuildPathTable(IEnumerable<Transform> transforms)
        {
            var table = new Dictionary<uint, string>();
            foreach (var transform in transforms)
            {
                var names = new List<string>();
                var current = transform;
                var guard = 0;
                while (current != null && guard++ < 256)
                {
                    if (!current.m_GameObject.TryGet(out var gameObject))
                        break;
                    names.Insert(0, gameObject.m_Name);
                    if (!current.m_Father.TryGet(out var father))
                        break;
                    current = father;
                }
                for (var start = 0; start < names.Count; start++)
                {
                    var path = string.Join("/", names.Skip(start));
                    var crc = Crc(path);
                    if (!table.ContainsKey(crc))
                        table[crc] = path;
                }
            }
            return table;
        }
    }
}
