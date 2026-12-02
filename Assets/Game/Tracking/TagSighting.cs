using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// A tag seen by a camera: four world-space rays through its corners (AprilTag order:
    /// bottom-left, bottom-right, top-right, top-left of the printed tag) plus timing and quality.
    /// Camera-agnostic: the passthrough camera, a synthetic renderer or (later) another headset can produce these.
    /// </summary>
    public struct TagSighting
    {
        public int TagId;
        public int Hamming;
        public float DecisionMargin;
        public Ray R0, R1, R2, R3;
        public Vector3 CameraPosition;
        /// <summary>Capture time on the <see cref="TrackingClock"/> time base.</summary>
        public double CaptureTime;
        /// <summary>Capture → result available, milliseconds.</summary>
        public float LatencyMs;
        /// <summary>Mean tag edge length in image pixels (small = far away / less accurate).</summary>
        public float PixelSize;
    }

    public interface ITagSightingSource
    {
        /// <summary>Raised on the main thread with every processed camera frame (the list may be empty).</summary>
        event Action<IReadOnlyList<TagSighting>> SightingsReady;
    }

    /// <summary>Single monotonic clock for all tracking timestamps.</summary>
    public static class TrackingClock
    {
        public static double Now => Time.realtimeSinceStartupAsDouble;

        /// <summary>Converts a UTC capture timestamp (e.g. PassthroughCameraAccess.Timestamp) to <see cref="Now"/>'s time base.</summary>
        public static double FromUtc(DateTime utc) => Now - (DateTime.UtcNow - utc).TotalSeconds;
    }
}
