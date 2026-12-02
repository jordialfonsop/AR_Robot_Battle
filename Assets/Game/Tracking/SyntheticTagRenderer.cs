using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// Renders AprilTags lying on horizontal planes into a grayscale pinhole-camera image (row 0 = top).
    /// Used by tests to check the whole detection → geometry chain without a headset, and usable later
    /// for simulated tracking in the Editor.
    /// </summary>
    public sealed class SyntheticTagRenderer
    {
        public struct PlacedTag
        {
            public int Id;
            public Vector3 Center;      // on its plane
            public float YawDegrees;    // printed top edge direction
            public float BorderSize;    // edge of the black border square, metres
        }

        public byte Background = 170;   // floor
        public byte Paper = 245;        // white margin around each tag
        public int Supersample = 2;

        public byte[] Render(in PinholeCamera cam, PlacedTag[] tags)
        {
            var bitmaps = new byte[tags.Length][,];
            var cellSizes = new float[tags.Length];
            var halfTotals = new float[tags.Length];
            for (int i = 0; i < tags.Length; i++)
            {
                bitmaps[i] = AprilTagDetector.RenderTag(tags[i].Id, out int cells, out int border);
                cellSizes[i] = tags[i].BorderSize / border;
                halfTotals[i] = cells * cellSizes[i] * 0.5f;
            }

            var img = new byte[cam.Width * cam.Height];
            int ss = Mathf.Max(1, Supersample);
            for (int y = 0; y < cam.Height; y++)
            for (int x = 0; x < cam.Width; x++)
            {
                int sum = 0;
                for (int sy = 0; sy < ss; sy++)
                for (int sx = 0; sx < ss; sx++)
                {
                    var px = new Vector2(x + (sx + 0.5f) / ss, y + (sy + 0.5f) / ss);
                    sum += Sample(cam.PixelToRay(px), tags, bitmaps, cellSizes, halfTotals);
                }
                img[y * cam.Width + x] = (byte)(sum / (ss * ss));
            }
            return img;
        }

        int Sample(Ray ray, PlacedTag[] tags, byte[][,] bitmaps, float[] cellSizes, float[] halfTotals)
        {
            for (int i = 0; i < tags.Length; i++)
            {
                if (!TagGeometry.IntersectHorizontal(ray, tags[i].Center.y, out var hit, out _)) continue;
                Vector3 fwd = TagGeometry.ForwardFromYaw(tags[i].YawDegrees);
                Vector3 right = new Vector3(fwd.z, 0, -fwd.x);
                Vector3 d = hit - tags[i].Center;
                float u = Vector3.Dot(d, right), v = Vector3.Dot(d, fwd);
                float half = halfTotals[i];
                float margin = cellSizes[i];
                if (Mathf.Abs(u) > half + margin || Mathf.Abs(v) > half + margin) continue;
                if (Mathf.Abs(u) > half || Mathf.Abs(v) > half) return Paper;
                var bmp = bitmaps[i];
                int n = bmp.GetLength(0);
                int col = Mathf.Clamp((int)((u + half) / cellSizes[i]), 0, n - 1);
                int row = Mathf.Clamp((int)((half - v) / cellSizes[i]), 0, n - 1);   // row 0 = printed top = forward
                return bmp[row, col] < 128 ? 20 : Paper;
            }
            return Background;
        }
    }
}
