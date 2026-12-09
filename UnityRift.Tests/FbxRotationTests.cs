using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Xunit;

namespace UnityRift.Tests
{
    // Data/rotation_reference.txt was produced by calling the native AsUtilQuaternionToEuler /
    // AsUtilEulerToQuaternion (UnityRiftFBXNative, FBX SDK 2020.3) on random, axis-aligned and near-gimbal inputs.
    public class FbxRotationTests
    {
        private static readonly string[][] Rows = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Data", "rotation_reference.txt"))
            .Where(l => l.Length > 0 && l[0] != '#')
            .Select(l => l.Split(' '))
            .ToArray();

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        [Fact]
        public void QuaternionToEuler_MatchesNative()
        {
            var rows = Rows.Where(r => r[0] == "q2e").ToArray();
            Assert.True(rows.Length > 600);
            foreach (var r in rows)
            {
                var e = FbxRotation.QuaternionToEuler(new Quaternion(F(r[1]), F(r[2]), F(r[3]), F(r[4])));
                Assert.True(Math.Abs(e.X - F(r[5])) < 1e-3f && Math.Abs(e.Y - F(r[6])) < 1e-3f && Math.Abs(e.Z - F(r[7])) < 1e-3f,
                    $"{string.Join(" ", r)} -> got {e.X} {e.Y} {e.Z}");
            }
        }

        [Fact]
        public void EulerToQuaternion_MatchesNative()
        {
            var rows = Rows.Where(r => r[0] == "e2q").ToArray();
            Assert.True(rows.Length > 600);
            var sameSign = 0;
            foreach (var r in rows)
            {
                var q = FbxRotation.EulerToQuaternion(new Vector3(F(r[1]), F(r[2]), F(r[3])));
                // Same rotation: q and -q are equivalent, so compare |dot|.
                var dot = q.X * F(r[4]) + q.Y * F(r[5]) + q.Z * F(r[6]) + q.W * F(r[7]);
                Assert.True(Math.Abs(dot) > 1 - 1e-6, $"{string.Join(" ", r)} -> got {q.X} {q.Y} {q.Z} {q.W}");
                if (dot > 0)
                    sameSign++;
            }
            // Off exact 90-degree ties the sign follows the SDK's rule too (the random rows match all of them).
            Assert.Equal(rows.Length, sameSign);
        }

        [Fact]
        public void RoundTrip_PreservesRotation()
        {
            var rng = new Random(42);
            for (var i = 0; i < 1000; i++)
            {
                var e = new Vector3((float)(rng.NextDouble() * 360 - 180), (float)(rng.NextDouble() * 170 - 85), (float)(rng.NextDouble() * 360 - 180));
                var back = FbxRotation.QuaternionToEuler(FbxRotation.EulerToQuaternion(e));
                Assert.True(Math.Abs(back.X - e.X) < 1e-3f && Math.Abs(back.Y - e.Y) < 1e-3f && Math.Abs(back.Z - e.Z) < 1e-3f,
                    $"{e.X} {e.Y} {e.Z} -> {back.X} {back.Y} {back.Z}");
            }
        }
    }
}
