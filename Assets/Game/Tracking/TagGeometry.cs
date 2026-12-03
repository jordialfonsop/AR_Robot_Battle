using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// Pose of a horizontal tag recovered by intersecting the four corner rays with a horizontal plane.
    /// Robots drive on a flat play surface, so a 2D pose (position + yaw) on a known plane is all we need and is
    /// far more stable than a full 6-DoF PnP solve from a small tag.
    /// </summary>
    public struct TagPlaneSolution
    {
        /// <summary>Tag centre on the plane, world space.</summary>
        public Vector3 Center;
        /// <summary>Horizontal unit vector pointing to the tag's printed top edge ("front").</summary>
        public Vector3 Forward;
        /// <summary>Yaw of <see cref="Forward"/> in degrees, Unity convention (0 = +Z, clockwise seen from above).</summary>
        public float YawDegrees;
        /// <summary>Plane height that was used.</summary>
        public float PlaneY;
        /// <summary>Mean edge length measured on <see cref="PlaneY"/>.</summary>
        public float MeasuredSize;
        /// <summary>MeasuredSize / known size. 1 = the plane height is consistent with the known tag size.</summary>
        public float SizeRatio;
        /// <summary>Plane height at which the measured size would equal the known size (assumes a horizontal tag).</summary>
        public float EstimatedPlaneY;
        /// <summary>Ratio between the longest and shortest edge (1 = perfect square). Large values mean a bad detection or a tilted tag.</summary>
        public float Squareness;
        public Vector3 C0, C1, C2, C3;
    }

    public static class TagGeometry
    {
        /// <summary>Intersects a ray with the horizontal plane y = <paramref name="planeY"/>. Only hits in front of the ray count.</summary>
        public static bool IntersectHorizontal(Ray ray, float planeY, out Vector3 hit, out float distance)
        {
            hit = default;
            distance = 0;
            float dy = ray.direction.y;
            if (Mathf.Abs(dy) < 1e-6f) return false;
            float t = (planeY - ray.origin.y) / dy;
            if (t <= 0) return false;
            distance = t;
            hit = ray.origin + ray.direction * t;
            return true;
        }

        /// <summary>
        /// Solves a tag's pose on a horizontal plane.
        /// Corner order follows AprilTag: 0 bottom-left, 1 bottom-right, 2 top-right, 3 top-left (of the printed tag).
        /// All rays must come from the same camera (same origin).
        /// </summary>
        public static bool SolveOnHorizontalPlane(Ray r0, Ray r1, Ray r2, Ray r3, float planeY, float knownSize,
            out TagPlaneSolution s)
        {
            s = default;
            if (!IntersectHorizontal(r0, planeY, out var p0, out _) ||
                !IntersectHorizontal(r1, planeY, out var p1, out _) ||
                !IntersectHorizontal(r2, planeY, out var p2, out _) ||
                !IntersectHorizontal(r3, planeY, out var p3, out _))
                return false;

            float e0 = Vector3.Distance(p0, p1), e1 = Vector3.Distance(p1, p2);
            float e2 = Vector3.Distance(p2, p3), e3 = Vector3.Distance(p3, p0);
            float measured = (e0 + e1 + e2 + e3) * 0.25f;
            if (measured < 1e-5f) return false;
            float minE = Mathf.Min(Mathf.Min(e0, e1), Mathf.Min(e2, e3));
            float maxE = Mathf.Max(Mathf.Max(e0, e1), Mathf.Max(e2, e3));

            Vector3 forward = (p2 + p3) - (p0 + p1);
            forward.y = 0;
            if (forward.sqrMagnitude < 1e-10f) return false;
            forward.Normalize();

            // Points on the plane scale linearly with (cameraY - planeY) around the camera, so the
            // plane height that makes the measured size match the known size has a closed form.
            float camY = r0.origin.y;
            float estimatedY = knownSize > 0 ? camY - (camY - planeY) * (knownSize / measured) : planeY;

            s = new TagPlaneSolution
            {
                Center = (p0 + p1 + p2 + p3) * 0.25f,
                Forward = forward,
                YawDegrees = YawFromForward(forward),
                PlaneY = planeY,
                MeasuredSize = measured,
                SizeRatio = knownSize > 0 ? measured / knownSize : 1f,
                EstimatedPlaneY = estimatedY,
                Squareness = maxE / Mathf.Max(minE, 1e-6f),
                C0 = p0, C1 = p1, C2 = p2, C3 = p3,
            };
            return true;
        }

        static readonly Vector3[] TiltCorners = new Vector3[4];

        /// <summary>
        /// How far the tag's face is from horizontal (0 = lying flat, facing up or down), from its full 3D pose.
        /// Coarse (a few degrees of noise for small tags) but enough to reject a marker held up or leaning.
        /// Main thread only (shared buffer).
        /// </summary>
        public static bool TryGetTilt(Ray r0, Ray r1, Ray r2, Ray r3, float size, out float tiltDegrees)
        {
            tiltDegrees = 90f;
            if (!TrySolveTagPose(r0, r1, r2, r3, size, TiltCorners)) return false;
            Vector3 n = Vector3.Cross(TiltCorners[1] - TiltCorners[0], TiltCorners[3] - TiltCorners[0]);
            if (n.sqrMagnitude < 1e-12f) return false;
            tiltDegrees = Mathf.Acos(Mathf.Clamp01(Mathf.Abs(n.normalized.y))) * Mathf.Rad2Deg;
            return true;
        }

        /// <summary>
        /// Full 3D pose of a square tag of known size, from its four corner rays (any orientation: floor, wall,
        /// screen). Planar homography from tag coordinates to normalised image coordinates, decomposed into
        /// rotation + translation. Less precise than <see cref="SolveOnHorizontalPlane"/> for flat tags, but it puts
        /// a debug outline on the tag wherever it is. Returns the four world-space corners (AprilTag order).
        /// </summary>
        public static bool TrySolveTagPose(Ray r0, Ray r1, Ray r2, Ray r3, float size, Vector3[] corners)
        {
            Vector3 c = r0.origin;
            Vector3[] d = { r0.direction.normalized, r1.direction.normalized, r2.direction.normalized, r3.direction.normalized };
            Vector3 z = (d[0] + d[1] + d[2] + d[3]).normalized;
            Vector3 x = Vector3.Cross(Vector3.up, z);
            if (x.sqrMagnitude < 1e-6f) x = Vector3.Cross(Vector3.forward, z);
            x.Normalize();
            Vector3 y = Vector3.Cross(z, x);

            float h = size * 0.5f;
            double[,] model = { { -h, -h }, { h, -h }, { h, h }, { -h, h } };   // BL, BR, TR, TL; tag x right, y up
            var A = new double[8, 9];
            for (int i = 0; i < 4; i++)
            {
                float dz = Vector3.Dot(d[i], z);
                if (dz <= 1e-4f) return false;
                double u = Vector3.Dot(d[i], x) / dz, v = Vector3.Dot(d[i], y) / dz;
                double X = model[i, 0], Y = model[i, 1];
                // u = (h0 X + h1 Y + h2) / (h6 X + h7 Y + 1), likewise v with h3..h5
                A[2 * i, 0] = X; A[2 * i, 1] = Y; A[2 * i, 2] = 1; A[2 * i, 6] = -u * X; A[2 * i, 7] = -u * Y; A[2 * i, 8] = u;
                A[2 * i + 1, 3] = X; A[2 * i + 1, 4] = Y; A[2 * i + 1, 5] = 1; A[2 * i + 1, 6] = -v * X; A[2 * i + 1, 7] = -v * Y; A[2 * i + 1, 8] = v;
            }
            if (!SolveLinear8(A, out var hv)) return false;

            var h1 = new Vector3((float)hv[0], (float)hv[3], (float)hv[6]);
            var h2 = new Vector3((float)hv[1], (float)hv[4], (float)hv[7]);
            var h3 = new Vector3((float)hv[2], (float)hv[5], 1f);
            float lambda = 2f / (h1.magnitude + h2.magnitude);
            if (h3.z * lambda < 0) lambda = -lambda;      // tag must be in front of the camera
            Vector3 ax = (h1 * lambda).normalized;
            Vector3 ay = h2 * lambda;
            ay = (ay - Vector3.Dot(ay, ax) * ax).normalized;
            Vector3 t = h3 * lambda;

            for (int i = 0; i < 4; i++)
            {
                Vector3 p = t + ax * (float)model[i, 0] + ay * (float)model[i, 1];   // camera-basis coordinates
                corners[i] = c + x * p.x + y * p.y + z * p.z;
            }
            return true;
        }

        /// <summary>Solves an 8x8 linear system given as an augmented 8x9 matrix (Gaussian elimination, partial pivoting).</summary>
        static bool SolveLinear8(double[,] a, out double[] result)
        {
            result = new double[8];
            for (int col = 0; col < 8; col++)
            {
                int pivot = col;
                for (int r = col + 1; r < 8; r++)
                    if (System.Math.Abs(a[r, col]) > System.Math.Abs(a[pivot, col])) pivot = r;
                if (System.Math.Abs(a[pivot, col]) < 1e-12) return false;
                if (pivot != col)
                    for (int k = 0; k < 9; k++) (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
                for (int r = 0; r < 8; r++)
                {
                    if (r == col) continue;
                    double f = a[r, col] / a[col, col];
                    if (f == 0) continue;
                    for (int k = col; k < 9; k++) a[r, k] -= f * a[col, k];
                }
            }
            for (int i = 0; i < 8; i++) result[i] = a[i, 8] / a[i, i];
            return true;
        }

        public static float YawFromForward(Vector3 forward) => Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;

        public static Vector3 ForwardFromYaw(float yawDegrees)
        {
            float r = yawDegrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(r), 0, Mathf.Cos(r));
        }

        /// <summary>Wraps an angle in degrees to (-180, 180].</summary>
        public static float WrapDegrees(float a)
        {
            a %= 360f;
            if (a > 180f) a -= 360f;
            else if (a <= -180f) a += 360f;
            return a;
        }
    }

    /// <summary>
    /// Ideal pinhole camera with image coordinates in pixels, origin top-left, y down (AprilTag convention).
    /// Used by tests and the synthetic renderer. Unity camera space: +Z forward, +Y up, +X right.
    /// </summary>
    public struct PinholeCamera
    {
        public float Fx, Fy, Cx, Cy;
        public int Width, Height;
        public Pose Pose;

        public static PinholeCamera FromFov(int width, int height, float horizontalFovDeg, Pose pose)
        {
            float fx = width * 0.5f / Mathf.Tan(horizontalFovDeg * 0.5f * Mathf.Deg2Rad);
            return new PinholeCamera
            {
                Fx = fx, Fy = fx, Cx = width * 0.5f, Cy = height * 0.5f, Width = width, Height = height, Pose = pose,
            };
        }

        public Vector2 Project(Vector3 world)
        {
            Vector3 c = Quaternion.Inverse(Pose.rotation) * (world - Pose.position);
            return new Vector2(Cx + Fx * c.x / c.z, Cy - Fy * c.y / c.z);
        }

        public bool InFront(Vector3 world) => (Quaternion.Inverse(Pose.rotation) * (world - Pose.position)).z > 0;

        public Ray PixelToRay(Vector2 px)
        {
            var dir = new Vector3((px.x - Cx) / Fx, -(px.y - Cy) / Fy, 1f);
            return new Ray(Pose.position, Pose.rotation * dir.normalized);
        }
    }
}
