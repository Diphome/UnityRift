using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace UnityRift.Tests
{
    public class AnimationClipJsonTests
    {
        private const uint SpriteAttribute = 2015549526; // CRC32("m_Sprite")
        private const uint AlphaAttribute = 304273561; // CRC32("m_Color.a")

        // Unity 6 layout seen in Angel Under: continuous curves first, the sprite (discrete) curve last, its first key
        // only in the -FLT_MAX sentinel frame, and one pptrCurveMapping entry per key (value = index into it).
        [Fact]
        public void SpriteCurve_FromStreamedClip_KeepsSentinelStartKey()
        {
            var frames = new List<(float time, (int index, float value)[] keys)>
            {
                (float.MinValue, new[] { (0, 1f), (1, 0f) }),
                (0f, new[] { (0, 1f) }),
                (0.25f, new[] { (0, 0.5f), (1, 1f) }),
                (0.5f, new[] { (1, 2f) }),
                (float.PositiveInfinity, Array.Empty<(int, float)>()),
            };
            var clip = Clip(frames, constants: new[] { 3.5f },
                new GenericBinding { path = AnimationClipJson.Crc("Body"), attribute = AlphaAttribute, typeID = ClassIDType.SpriteRenderer },
                new GenericBinding { path = AnimationClipJson.Crc("Body"), attribute = SpriteAttribute, typeID = ClassIDType.SpriteRenderer, isPPtrCurve = 1 },
                new GenericBinding { path = 0, attribute = AnimationClipJson.Crc("m_AnchoredPosition.y"), typeID = ClassIDType.RectTransform });

            var json = AnimationClipJson.Build(clip, "assets/walk.anim", hash => hash == AnimationClipJson.Crc("Body") ? "Body" : null);

            Assert.True(json.Loop);
            Assert.Equal(0.75f, json.StopTime);
            var sprite = Assert.Single(json.SpriteCurves);
            Assert.Equal(("Body", "m_Sprite", 212), (sprite.Path, sprite.Attribute, sprite.ClassId));
            Assert.Equal(new[] { 0f, 0.25f, 0.5f }, sprite.Keys.Select(k => k.Time));
            Assert.Equal(new long[] { 100, 101, 102 }, sprite.Keys.Select(k => k.Sprite.PathId));

            var alpha = json.FloatCurves.Single(c => c.Attribute == "m_Color.a");
            Assert.Equal(new[] { 1f, 0.5f }, alpha.Keys.Select(k => k.Value));
            var constant = json.FloatCurves.Single(c => c.Attribute == "m_AnchoredPosition.y");
            Assert.Equal("", constant.Path);
            Assert.Equal(new[] { (0f, 3.5f), (0.75f, 3.5f) }, constant.Keys.Select(k => (k.Time, k.Value)));
        }

        [Fact]
        public void GenericBinding_TypeTreeClassIdField_FillsTypeId()
        {
            // Before 5.6 the type tree calls the field "classID"; reading it as typeID = 0 broke the curve widths.
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, IncludeFields = true };
            var binding = JsonSerializer.Deserialize<GenericBinding>("{\"path\":0,\"attribute\":1,\"classID\":4}", options);
            Assert.Equal(ClassIDType.Transform, binding.typeID);
        }

        private static AnimationClip Clip(List<(float time, (int index, float value)[] keys)> frames, float[] constants, params GenericBinding[] bindings)
        {
            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream))
            {
                foreach (var (time, keys) in frames)
                {
                    writer.Write(time);
                    writer.Write(keys.Length);
                    foreach (var (index, value) in keys)
                    {
                        writer.Write(index);
                        writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(value); // stepped
                    }
                }
            }
            var bytes = stream.ToArray();
            var data = new uint[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);

            return new AnimationClip
            {
                m_Name = "Walk",
                m_SampleRate = 4,
                m_MuscleClip = new ClipMuscleConstant
                {
                    m_StopTime = 0.75f,
                    m_LoopTime = true,
                    m_Clip = new OffsetPtr
                    {
                        data = new UnityRift.Clip
                        {
                            m_StreamedClip = new StreamedClip { data = data, curveCount = 1, discreteCurveCount = 1 },
                            m_DenseClip = new DenseClip(),
                            m_ConstantClip = new ConstantClip { data = constants },
                        },
                    },
                },
                m_ClipBindingConstant = new AnimationClipBindingConstant
                {
                    genericBindings = bindings.ToList(),
                    pptrCurveMapping = Enumerable.Range(0, 3).Select(i => new PPtr<Object> { m_PathID = 100 + i }).ToList(),
                },
            };
        }
    }
}
