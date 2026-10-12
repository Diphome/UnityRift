using System;

namespace UnityRift
{
    /// <summary>
    /// Managed port of the FBX SDK rotation helpers (FbxAMatrix::SetQ/GetR and SetR/GetQ, XYZ Euler order, degrees),
    /// replacing the former AsUtilQuaternionToEuler / AsUtilEulerToQuaternion native calls. QuaternionToEuler matches
    /// the native result exactly; EulerToQuaternion gives the same rotation (see the sign note below).
    /// Kept apart from <see cref="Fbx"/> so the glTF/animation paths never touch UnityRiftFBXNative.
    /// </summary>
    public static class FbxRotation
    {
        private const double Rad2Deg = 180.0 / Math.PI;
        private const double Deg2Rad = Math.PI / 180.0;
        // FbxAMatrix::GetR treats cos(Y) below 16 * FLT_EPSILON as gimbal lock and folds Z into X.
        private const double GimbalEpsilon = 16 * 1.192092896e-07;

        public static Vector3 QuaternionToEuler(Quaternion q)
        {
            double qx = q.X, qy = q.Y, qz = q.Z, qw = q.W;
            // SetQ normalizes the quaternion.
            var norm = qx * qx + qy * qy + qz * qz + qw * qw;
            var s = norm > 0 ? 2.0 / norm : 0.0;

            // Rotation matrix R = Rz * Ry * Rx (column vectors), only the cells the decomposition needs.
            var r00 = 1 - s * (qy * qy + qz * qz);
            var r10 = s * (qx * qy + qz * qw);
            var r20 = s * (qx * qz - qy * qw);
            var r11 = 1 - s * (qx * qx + qz * qz);
            var r12 = s * (qy * qz - qx * qw);
            var r21 = s * (qy * qz + qx * qw);
            var r22 = 1 - s * (qx * qx + qy * qy);

            var cy = Math.Sqrt(r00 * r00 + r10 * r10);
            var y = Math.Atan2(-r20, cy);
            double x, z;
            if (cy > GimbalEpsilon)
            {
                x = Math.Atan2(r21, r22);
                z = Math.Atan2(r10, r00);
            }
            else
            {
                x = Math.Atan2(-r12, r11);
                z = 0;
            }
            return new Vector3((float)(x * Rad2Deg), (float)(y * Rad2Deg), (float)(z * Rad2Deg));
        }

        public static Quaternion EulerToQuaternion(Vector3 v)
        {
            double hx = v.X * Deg2Rad * 0.5, hy = v.Y * Deg2Rad * 0.5, hz = v.Z * Deg2Rad * 0.5;
            double cx = Math.Cos(hx), sx = Math.Sin(hx);
            double cy = Math.Cos(hy), sy = Math.Sin(hy);
            double cz = Math.Cos(hz), sz = Math.Sin(hz);

            // q = qz * qy * qx
            var qx = sx * cy * cz - cx * sy * sz;
            var qy = cx * sy * cz + sx * cy * sz;
            var qz = cx * cy * sz - sx * sy * cz;
            var qw = cx * cy * cz + sx * sy * sz;

            // GetQ extracts the quaternion from the matrix (Shepperd), which fixes its sign: the component of the chosen
            // branch is positive. Follow the same rule so signs match the native output in general. At exact ties
            // (several angles at multiples of 90 degrees) the SDK's own rounding decides and the sign may differ;
            // q and -q are the same rotation, so this only affects the stored sign, never the orientation.
            var m00 = 1 - 2 * (qy * qy + qz * qz);
            var m11 = 1 - 2 * (qx * qx + qz * qz);
            var m22 = 1 - 2 * (qx * qx + qy * qy);
            bool flip;
            if (m00 + m11 + m22 > 0)
                flip = qw < 0;
            else if (m00 > m11 && m00 > m22)
                flip = qx < 0;
            else if (m11 > m22)
                flip = qy < 0;
            else
                flip = qz < 0;

            return flip
                ? new Quaternion((float)-qx, (float)-qy, (float)-qz, (float)-qw)
                : new Quaternion((float)qx, (float)qy, (float)qz, (float)qw);
        }
    }
}
