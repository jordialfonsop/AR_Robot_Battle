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

    /// <summary>
    /// Single monotonic clock for all tracking timestamps (seconds). Thread-safe: robot telemetry is stamped on
    /// the network thread with the same clock as camera frames on the main thread.
    /// </summary>
    public static class TrackingClock
    {
        static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        public static double Now => Clock.Elapsed.TotalSeconds;

        /// <summary>Converts a UTC capture timestamp (e.g. PassthroughCameraAccess.Timestamp) to <see cref="Now"/>'s time base.</summary>
        public static double FromUtc(DateTime utc) => Now - (DateTime.UtcNow - utc).TotalSeconds;
    }
}
