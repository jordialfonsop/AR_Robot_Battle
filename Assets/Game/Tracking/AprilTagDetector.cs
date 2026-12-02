using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using Interop = AprilTag.Interop;

namespace ARRB.Tracking
{
    /// <summary>One raw AprilTag detection, pixel coordinates (origin top-left, y down).</summary>
    public struct RawTagDetection
    {
        public int Id;
        public int Hamming;
        public float DecisionMargin;
        public Vector2 Center;
        /// <summary>0 bottom-left, 1 bottom-right, 2 top-right, 3 top-left of the printed tag.</summary>
        public Vector2 C0, C1, C2, C3;

        public Vector2 Corner(int i) => i switch { 0 => C0, 1 => C1, 2 => C2, _ => C3 };
    }

    [Serializable]
    public struct AprilTagSettings
    {
        [Tooltip("Quad detection runs on an image decimated by this factor. 2 = fast, 1 = longer range.")]
        [Range(1f, 4f)] public float QuadDecimate;
        [Tooltip("Gaussian blur sigma before quad detection (0 = off). Helps with noisy images.")]
        [Range(0f, 2f)] public float QuadSigma;
        public bool RefineEdges;
        [Range(0f, 1f)] public float DecodeSharpening;
        [Tooltip("Reject detections with more corrected bit errors than this.")]
        [Range(0, 2)] public int MaxHamming;
        [Tooltip("Reject weak detections (AprilTag decision margin).")]
        public float MinDecisionMargin;
        [Tooltip("0 = use all cores.")]
        public int Threads;

        public static AprilTagSettings Default => new AprilTagSettings
        {
            QuadDecimate = 2f, QuadSigma = 0f, RefineEdges = true, DecodeSharpening = 0.25f,
            MaxHamming = 1, MinDecisionMargin = 20f, Threads = 0,
        };
    }

    /// <summary>
    /// Thin wrapper over the native AprilTag detector (jp.keijiro.apriltag), tag family tagStandard41h12.
    /// Not thread-safe: use one instance per thread (see <see cref="AprilTagWorker"/>).
    /// </summary>
    public sealed class AprilTagDetector : IDisposable
    {
        public int Width { get; }
        public int Height { get; }

        Interop.Detector _detector;
        Interop.Family _family;
        Interop.ImageU8 _image;
        readonly AprilTagSettings _settings;

        public AprilTagDetector(int width, int height, AprilTagSettings settings)
        {
            Width = width;
            Height = height;
            _settings = settings;
            _detector = Interop.Detector.Create();
            _family = Interop.Family.CreateTagStandard41h12();
            _image = Interop.ImageU8.Create(width, height);
            // Environment (not SystemInfo): this constructor may run on a worker thread.
            _detector.ThreadCount = settings.Threads > 0 ? settings.Threads : Math.Max(1, Environment.ProcessorCount - 1);
            _detector.QuadDecimate = Mathf.Max(1f, settings.QuadDecimate);
            _detector.QuadSigma = settings.QuadSigma;
            _detector.RefineEdges = settings.RefineEdges ? 1 : 0;
            _detector.DecodeSharpening = settings.DecodeSharpening;
            _detector.AddFamily(_family);
        }

        /// <summary>Detects tags in an 8-bit grayscale image, row 0 = top, tightly packed (stride = width).</summary>
        public void Detect(ReadOnlySpan<byte> gray, List<RawTagDetection> results)
        {
            results.Clear();
            if (gray.Length < Width * Height) throw new ArgumentException("image too small", nameof(gray));
            var dst = _image.Buffer;
            int stride = _image.Stride;
            for (int y = 0; y < Height; y++)
                gray.Slice(y * Width, Width).CopyTo(dst.Slice(y * stride, Width));

            using var tags = _detector.Detect(_image);
            for (int i = 0; i < tags.Length; i++)
            {
                ref var d = ref tags[i];
                if (d.Hamming > _settings.MaxHamming || d.DecisionMargin < _settings.MinDecisionMargin) continue;
                results.Add(new RawTagDetection
                {
                    Id = d.ID,
                    Hamming = d.Hamming,
                    DecisionMargin = d.DecisionMargin,
                    Center = V(d.Center),
                    C0 = V(d.Corner1), C1 = V(d.Corner2), C2 = V(d.Corner3), C3 = V(d.Corner4),
                });
            }
        }

        static Vector2 V((double x, double y) p) => new Vector2((float)p.x, (float)p.y);

        public void Dispose()
        {
            _detector?.RemoveFamily(_family);
            _detector?.Dispose();
            _family?.Dispose();
            _image?.Dispose();
            _detector = null;
            _family = null;
            _image = null;
        }

        // ------------------------------------------------------------ tag images (printing / tests)
        [StructLayout(LayoutKind.Sequential)]
        struct NativeImageU8 { public int width, height, stride; public IntPtr buf; }

        [DllImport("AprilTag", EntryPoint = "apriltag_to_image")]
        static extern IntPtr _ToImage(IntPtr family, uint index);

        [DllImport("AprilTag", EntryPoint = "image_u8_destroy")]
        static extern void _DestroyImage(IntPtr image);

        /// <summary>
        /// Renders tag <paramref name="id"/> of tagStandard41h12 as a square bitmap (1 pixel per cell,
        /// row 0 = top, 0 = black, 255 = white). Also returns the width of the detected border square in cells
        /// (the corners AprilTag reports lie on this square).
        /// </summary>
        public static byte[,] RenderTag(int id, out int cells, out int borderCells)
        {
            using var family = Interop.Family.CreateTagStandard41h12();
            IntPtr famPtr = family.DangerousGetHandle();
            // apriltag_family_t: uint32 ncodes; uint64* codes; int width_at_border; int total_width; ...
            borderCells = Marshal.ReadInt32(famPtr, 16);
            IntPtr img = _ToImage(famPtr, (uint)id);
            if (img == IntPtr.Zero) throw new ArgumentOutOfRangeException(nameof(id));
            try
            {
                var info = Marshal.PtrToStructure<NativeImageU8>(img);
                cells = info.width;
                var row = new byte[info.width];
                var result = new byte[info.height, info.width];
                for (int y = 0; y < info.height; y++)
                {
                    Marshal.Copy(info.buf + y * info.stride, row, 0, info.width);
                    for (int x = 0; x < info.width; x++) result[y, x] = row[x];
                }
                return result;
            }
            finally { _DestroyImage(img); }
        }
    }

    /// <summary>
    /// Runs <see cref="AprilTagDetector"/> on a background thread, one frame at a time.
    /// Submit from the main thread when <see cref="IsIdle"/>; poll <see cref="TryTakeResult"/> from the main thread.
    /// </summary>
    public sealed class AprilTagWorker : IDisposable
    {
        public sealed class Job
        {
            public byte[] Gray;
            public int Width, Height;
            public object Context;
            public readonly List<RawTagDetection> Detections = new List<RawTagDetection>();
            public double DetectMs;
            public string Error;
        }

        readonly AprilTagSettings _settings;
        readonly Thread _thread;
        readonly AutoResetEvent _signal = new AutoResetEvent(false);
        readonly object _lock = new object();
        Job _pending, _done;
        volatile bool _busy, _running = true;
        AprilTagDetector _detector;

        public AprilTagWorker(AprilTagSettings settings)
        {
            _settings = settings;
            _thread = new Thread(Run) { IsBackground = true, Name = "ARRB.AprilTag" };
            _thread.Start();
        }

        public bool IsIdle => !_busy;

        public bool TrySubmit(Job job)
        {
            if (_busy) return false;
            lock (_lock) { _pending = job; _busy = true; }
            _signal.Set();
            return true;
        }

        public bool TryTakeResult(out Job job)
        {
            lock (_lock) { job = _done; _done = null; }
            return job != null;
        }

        void Run()
        {
            var sw = new Stopwatch();
            while (_running)
            {
                _signal.WaitOne(250);
                Job job;
                lock (_lock) { job = _pending; _pending = null; }
                if (job == null) continue;
                try
                {
                    if (_detector == null || _detector.Width != job.Width || _detector.Height != job.Height)
                    {
                        _detector?.Dispose();
                        _detector = new AprilTagDetector(job.Width, job.Height, _settings);
                    }
                    sw.Restart();
                    _detector.Detect(job.Gray, job.Detections);
                    job.DetectMs = sw.Elapsed.TotalMilliseconds;
                }
                catch (Exception e)
                {
                    job.Error = e.Message;
                }
                lock (_lock) { _done = job; }
                _busy = false;
            }
            _detector?.Dispose();
        }

        public void Dispose()
        {
            _running = false;
            _signal.Set();
            _thread.Join(1000);
        }
    }
}
