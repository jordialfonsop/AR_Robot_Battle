using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARRB.Tracking
{
    public struct ArenaCalibrationResult
    {
        public Vector3 Origin;          // arena centre, on the play surface
        public float YawDegrees;        // arena +Z = marker's printed top edge
        public float SurfaceY;          // height of the play surface (floor, table...) in world space
        public float PositionSpread;    // median absolute deviation, metres
        public float YawSpread;         // median absolute deviation, degrees
        public int Samples;             // marker sightings used (0 = placed by hand / from an anchor)
        public bool SurfaceFromMarker;  // SurfaceY was measured from the arena marker (then it can't be edited by hand)
    }

    /// <summary>
    /// Turns arena-marker sightings into the arena pose. The marker defines the play surface wherever it lies
    /// (floor, table, ...): nothing is assumed about the headset's floor.
    ///
    /// Each sighting is the marker's corner rays intersected with some horizontal reference plane below the
    /// camera. For a flat tag, the points on any such plane scale linearly around the camera, so the plane height
    /// at which the tag has its known printed size is exact (<see cref="TagPlaneSolution.EstimatedPlaneY"/>).
    /// The surface is the median of those heights; every sighting is then re-projected onto it and averaged.
    /// </summary>
    public sealed class ArenaCalibrator
    {
        /// <summary>The surface must be at least this far below the headset (it can't be above your eyes).</summary>
        public const float MinCameraClearance = 0.15f;

        struct Sample
        {
            public Vector3 Center, Camera;
            public float PlaneY, EstimatedPlaneY, Yaw;
        }

        readonly List<Sample> _samples = new List<Sample>();
        public int Count => _samples.Count;

        public void Clear() => _samples.Clear();

        /// <param name="s">The marker solved on any horizontal plane below the camera, with the marker's real size.</param>
        public void Add(in TagPlaneSolution s, Vector3 cameraPosition)
        {
            _samples.Add(new Sample
            {
                Center = s.Center, Camera = cameraPosition, PlaneY = s.PlaneY,
                EstimatedPlaneY = s.EstimatedPlaneY, Yaw = s.YawDegrees,
            });
        }

        public bool TryCompute(out ArenaCalibrationResult result, out string problem)
        {
            result = default;
            problem = null;
            if (_samples.Count == 0) { problem = "no samples"; return false; }

            var ys = new List<float>(_samples.Count);
            float lowestCamera = float.PositiveInfinity;
            foreach (var s in _samples)
            {
                ys.Add(s.EstimatedPlaneY);
                lowestCamera = Mathf.Min(lowestCamera, s.Camera.y);
            }
            float surfaceY = Median(ys);
            if (float.IsNaN(surfaceY) || surfaceY > lowestCamera - MinCameraClearance)
            {
                problem = "the marker must lie flat, below the headset (check it printed at its real size)";
                return false;
            }

            var xs = new List<float>(_samples.Count);
            var zs = new List<float>(_samples.Count);
            foreach (var s in _samples)
            {
                // Re-project the centre onto the surface: points scale linearly from the camera.
                float k = (s.Camera.y - surfaceY) / Mathf.Max(1e-4f, s.Camera.y - s.PlaneY);
                Vector3 c = s.Camera + (s.Center - s.Camera) * k;
                xs.Add(c.x);
                zs.Add(c.z);
            }
            float x = Median(xs), z = Median(zs);

            // Circular mean of yaw, then robust spread.
            float sx = 0, sz = 0;
            foreach (var s in _samples)
            {
                sx += Mathf.Sin(s.Yaw * Mathf.Deg2Rad);
                sz += Mathf.Cos(s.Yaw * Mathf.Deg2Rad);
            }
            float yaw = Mathf.Atan2(sx, sz) * Mathf.Rad2Deg;

            var dPos = new List<float>(_samples.Count);
            var dYaw = new List<float>(_samples.Count);
            for (int i = 0; i < _samples.Count; i++)
            {
                dPos.Add(new Vector2(xs[i] - x, zs[i] - z).magnitude);
                dYaw.Add(Mathf.Abs(TagGeometry.WrapDegrees(_samples[i].Yaw - yaw)));
            }

            result = new ArenaCalibrationResult
            {
                Origin = new Vector3(x, surfaceY, z),
                YawDegrees = yaw,
                SurfaceY = surfaceY,
                SurfaceFromMarker = true,
                PositionSpread = Median(dPos),
                YawSpread = Median(dYaw),
                Samples = _samples.Count,
            };
            return true;
        }

        static float Median(List<float> v)
        {
            if (v.Count == 0) return float.NaN;
            var a = v.ToArray();
            Array.Sort(a);
            int m = a.Length / 2;
            return a.Length % 2 == 1 ? a[m] : 0.5f * (a[m - 1] + a[m]);
        }
    }
}
