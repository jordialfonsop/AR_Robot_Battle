using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARRB.Tracking
{
    public struct ArenaCalibrationResult
    {
        public Vector3 Origin;          // arena marker centre, on the floor
        public float YawDegrees;        // arena +Z = marker's printed top edge
        public float FloorY;
        public float PositionSpread;    // median absolute deviation, metres
        public float YawSpread;         // median absolute deviation, degrees
        public int Samples;
    }

    /// <summary>
    /// Averages arena-marker sightings into a stable arena origin + floor height.
    /// Each sample is the marker solved on an assumed floor plane; the floor height is then
    /// re-estimated from the marker's apparent size and every sample is re-projected onto it.
    /// </summary>
    public sealed class ArenaCalibrator
    {
        struct Sample
        {
            public Vector3 Center, Camera;
            public float PlaneY, EstimatedPlaneY, Yaw;
        }

        readonly List<Sample> _samples = new List<Sample>();
        public int Count => _samples.Count;

        public void Clear() => _samples.Clear();

        public void Add(in TagPlaneSolution s, Vector3 cameraPosition)
        {
            _samples.Add(new Sample
            {
                Center = s.Center, Camera = cameraPosition, PlaneY = s.PlaneY,
                EstimatedPlaneY = s.EstimatedPlaneY, Yaw = s.YawDegrees,
            });
        }

        /// <param name="assumedFloorY">Floor height before calibration (e.g. 0 with a floor-level tracking origin).</param>
        /// <param name="maxFloorCorrection">Size-based floor estimates further than this from <paramref name="assumedFloorY"/> are ignored.</param>
        public bool TryCompute(float assumedFloorY, float maxFloorCorrection, out ArenaCalibrationResult result)
        {
            result = default;
            if (_samples.Count == 0) return false;

            var ys = new List<float>(_samples.Count);
            foreach (var s in _samples) ys.Add(s.EstimatedPlaneY);
            float floorY = Median(ys);
            if (float.IsNaN(floorY) || Mathf.Abs(floorY - assumedFloorY) > maxFloorCorrection) floorY = assumedFloorY;

            var xs = new List<float>(_samples.Count);
            var zs = new List<float>(_samples.Count);
            foreach (var s in _samples)
            {
                // Re-project the centre onto the estimated floor: points scale linearly from the camera.
                float k = (s.Camera.y - floorY) / Mathf.Max(1e-4f, s.Camera.y - s.PlaneY);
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
                Origin = new Vector3(x, floorY, z),
                YawDegrees = yaw,
                FloorY = floorY,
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
