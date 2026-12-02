using System;
using System.Collections.Generic;
using Meta.XR;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace ARRB.Tracking
{
    /// <summary>
    /// Detects AprilTags (tagStandard41h12) in the Quest 3 passthrough camera image.
    ///
    /// Pipeline per camera frame:
    ///   PassthroughCameraAccess texture ─AsyncGPUReadback(R8)─► grayscale (flipped to y-down)
    ///   ─► AprilTag on a worker thread ─► corner pixels ─► world rays using the camera pose
    ///   captured at exposure time ─► <see cref="TagSighting"/>s.
    /// Only one frame is in flight; new frames are skipped while the detector is busy.
    /// Also works in the Editor over Quest Link (PassthroughCameraAccess supports Link).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PassthroughTagTracker : MonoBehaviour, ITagSightingSource
    {
        [SerializeField] PassthroughCameraAccess cameraAccess;
        [SerializeField] AprilTagSettings detector = AprilTagSettings.Default;
        [Tooltip("Flip the camera image vertically before detection. Leave on; toggle only if no tag is ever decoded.")]
        [SerializeField] bool flipVertically = true;

        public event Action<IReadOnlyList<TagSighting>> SightingsReady;

        // ---- diagnostics
        public string Status { get; private set; } = "Starting";
        public float ProcessedFps { get; private set; }
        public float LastDetectMs { get; private set; }
        public float LastLatencyMs { get; private set; }
        public int LastTagCount { get; private set; }
        public Vector2Int Resolution { get; private set; }
        public IReadOnlyList<TagSighting> LastSightings => _sightings;

        struct FrameContext
        {
            public Pose CameraPose;
            public double CaptureTime;
            public int Width, Height;
            public bool Flipped;
        }

        AprilTagWorker _worker;
        bool _readbackPending;
        bool _useRgbaReadback;
        readonly Stack<byte[]> _bufferPool = new Stack<byte[]>();
        readonly List<TagSighting> _sightings = new List<TagSighting>();
        int _framesThisSecond;
        float _fpsWindowStart;

        void Reset() => cameraAccess = FindFirstObjectByType<PassthroughCameraAccess>();

        void OnEnable()
        {
            if (cameraAccess == null) cameraAccess = FindFirstObjectByType<PassthroughCameraAccess>();
            _worker = new AprilTagWorker(detector);
        }

        void OnDisable()
        {
            _worker?.Dispose();
            _worker = null;
            _readbackPending = false;
        }

        void Update()
        {
            ProcessResults();

            if (cameraAccess == null) { Status = "No PassthroughCameraAccess in scene"; return; }
            if (!cameraAccess.enabled) { Status = "PassthroughCameraAccess disabled"; return; }
            if (!cameraAccess.IsPlaying) { Status = "Waiting for camera (permission / Link?)"; return; }
            if (!cameraAccess.IsUpdatedThisFrame || _readbackPending || !_worker.IsIdle) return;

            var tex = cameraAccess.GetTexture();
            if (tex == null) return;

            var ctx = new FrameContext
            {
                CameraPose = cameraAccess.GetCameraPose(),
                CaptureTime = TrackingClock.FromUtc(cameraAccess.Timestamp),
                Width = tex.width,
                Height = tex.height,
                Flipped = flipVertically,
            };
            Resolution = new Vector2Int(tex.width, tex.height);
            _readbackPending = true;
            var format = _useRgbaReadback ? TextureFormat.RGBA32 : TextureFormat.R8;
            AsyncGPUReadback.Request(tex, 0, format, req => OnReadback(req, ctx, format));
        }

        void OnReadback(AsyncGPUReadbackRequest req, FrameContext ctx, TextureFormat format)
        {
            _readbackPending = false;
            if (_worker == null) return;
            if (req.hasError)
            {
                if (format == TextureFormat.R8)
                {
                    Debug.LogWarning("[ARRB] R8 camera readback unsupported here; falling back to RGBA32.");
                    _useRgbaReadback = true;
                }
                Status = "GPU readback error";
                return;
            }

            int w = ctx.Width, h = ctx.Height;
            byte[] gray = RentBuffer(w * h);
            if (format == TextureFormat.R8)
            {
                var src = req.GetData<byte>();
                for (int row = 0; row < h; row++)
                {
                    int dstRow = ctx.Flipped ? h - 1 - row : row;   // readback row 0 = bottom of the image
                    NativeArray<byte>.Copy(src, row * w, gray, dstRow * w, w);
                }
            }
            else
            {
                var src = req.GetData<Color32>();
                for (int row = 0; row < h; row++)
                {
                    int dstRow = ctx.Flipped ? h - 1 - row : row;
                    int s = row * w, d = dstRow * w;
                    for (int x = 0; x < w; x++) gray[d + x] = src[s + x].g;
                }
            }

            var job = new AprilTagWorker.Job { Gray = gray, Width = w, Height = h, Context = ctx };
            if (!_worker.TrySubmit(job)) ReturnBuffer(gray);
        }

        void ProcessResults()
        {
            if (_worker == null || !_worker.TryTakeResult(out var job)) return;
            ReturnBuffer(job.Gray);
            if (job.Error != null)
            {
                Status = "Detector error: " + job.Error;
                Debug.LogError("[ARRB] AprilTag detector: " + job.Error);
                return;
            }

            var ctx = (FrameContext)job.Context;
            double now = TrackingClock.Now;
            LastDetectMs = (float)job.DetectMs;
            LastLatencyMs = (float)((now - ctx.CaptureTime) * 1000.0);
            LastTagCount = job.Detections.Count;
            Status = "Running";

            _framesThisSecond++;
            if (Time.unscaledTime - _fpsWindowStart >= 1f)
            {
                ProcessedFps = _framesThisSecond / (Time.unscaledTime - _fpsWindowStart);
                _framesThisSecond = 0;
                _fpsWindowStart = Time.unscaledTime;
            }

            _sightings.Clear();
            if (cameraAccess != null && cameraAccess.IsPlaying)
            {
                foreach (var d in job.Detections)
                {
                    _sightings.Add(new TagSighting
                    {
                        TagId = d.Id,
                        Hamming = d.Hamming,
                        DecisionMargin = d.DecisionMargin,
                        R0 = PixelToRay(d.C0, ctx),
                        R1 = PixelToRay(d.C1, ctx),
                        R2 = PixelToRay(d.C2, ctx),
                        R3 = PixelToRay(d.C3, ctx),
                        CameraPosition = ctx.CameraPose.position,
                        CaptureTime = ctx.CaptureTime,
                        LatencyMs = LastLatencyMs,
                        PixelSize = 0.25f * (Vector2.Distance(d.C0, d.C1) + Vector2.Distance(d.C1, d.C2) +
                                             Vector2.Distance(d.C2, d.C3) + Vector2.Distance(d.C3, d.C0)),
                    });
                }
            }
            SightingsReady?.Invoke(_sightings);
        }

        Ray PixelToRay(Vector2 px, in FrameContext ctx)
        {
            // Detector pixels: origin top-left, y down. Viewport: origin bottom-left, y up.
            float vx = px.x / ctx.Width;
            float vy = ctx.Flipped ? 1f - px.y / ctx.Height : px.y / ctx.Height;
            return cameraAccess.ViewportPointToRay(new Vector2(vx, vy), ctx.CameraPose);
        }

        byte[] RentBuffer(int size)
        {
            while (_bufferPool.Count > 0)
            {
                var b = _bufferPool.Pop();
                if (b.Length == size) return b;
            }
            return new byte[size];
        }

        void ReturnBuffer(byte[] b)
        {
            if (b != null && _bufferPool.Count < 3) _bufferPool.Push(b);
        }
    }
}
