using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ARRB.Tracking;
using UnityEditor;
using UnityEngine;

namespace ARRB.EditorTools
{
    /// <summary>
    /// Writes a print-ready A4 PDF of the tracking tags (vector, exact millimetres, no dependencies):
    ///   page 1 — e-puck tags: robot 1 and robot 2, two copies each (spares), each on an 80 x 80 mm cut card;
    ///   page 2 — the arena marker.
    /// Every page has a 100 mm ruler to check the print scale. Tag codes come from the same native AprilTag
    /// library the app detects with (tagStandard41h12).
    /// Batch: -executeMethod ARRB.EditorTools.TagSheetPdf.ExportBatch (writes docs/tags/ARRB_tags_A4.pdf).
    /// </summary>
    public static class TagSheetPdf
    {
        public const float RobotTagMm = 40f;     // black border square; must match RobotTracker TagSize
        public const float ArenaTagMm = 100f;    // must match RobotTracker arenaTagSize
        const float PageW = 210f, PageH = 297f, Pt = 72f / 25.4f;

        [MenuItem("AR Robot Battle/Tracking/Export Printable Tag Sheet (A4 PDF)")]
        static void ExportMenu()
        {
            var path = ExportTo(Path.GetFullPath("docs/tags/ARRB_tags_A4.pdf"));
            EditorUtility.RevealInFinder(path);
        }

        public static void ExportBatch() => ExportTo(Path.GetFullPath("docs/tags/ARRB_tags_A4.pdf"));

        public static string ExportTo(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var pages = new List<string> { RobotPage(), ArenaPage() };
            File.WriteAllBytes(path, BuildPdf(pages));
            Debug.Log("[ARRB] Wrote " + path);
            return path;
        }

        // ------------------------------------------------------------ pages (millimetres, origin top-left)
        static string RobotPage()
        {
            var c = new Canvas();
            c.Text(PageW / 2, 14, 13, "AR Robot Battle - e-puck tracking tags", center: true, bold: true);
            c.Text(PageW / 2, 21, 8.5f, "Print at 100% / \"Actual size\" (no fit-to-page). Check the 100 mm ruler, then measure: black square = 40 mm.", center: true);
            c.Text(PageW / 2, 26, 8.5f, "Cut along the dashed lines. Glue each card FLAT on top of its e-puck, grey arrow towards the robot's front.", center: true);

            const float card = 80f, gapX = 20f, x0 = (PageW - 2 * card - gapX) / 2;
            float[] rows = { 36f, 136f };
            int[] ids = { 1, 2 };
            string[] names = { "e-puck 1 - Red (robot 1)", "e-puck 2 - Blue (robot 2)" };
            for (int r = 0; r < 2; r++)
                for (int k = 0; k < 2; k++)
                {
                    float x = x0 + k * (card + gapX), y = rows[r];
                    TagCard(c, ids[r], RobotTagMm, x, y, card);
                    c.Text(x + card / 2, y + card + 6, 8.5f, k == 0 ? names[r] : names[r] + " - spare", center: true, bold: k == 0);
                    c.Text(x + card / 2, y + card + 10.5f, 7f, $"tag {ids[r]}  ·  tagStandard41h12  ·  black square {RobotTagMm:0} mm", center: true);
                }
            Ruler(c, 245f);
            c.Text(15, 268, 7.5f, "In the app (Tracking > RobotTracker > Robots): Tag Size 0.04 m, Tag Height = height of the card above the play surface");
            c.Text(15, 272.5f, 7.5f, "(default 0.055 m). Use matte paper: glossy prints and lamination cause glare. Keep the white border around each tag.");
            return c.ToString();
        }

        static string ArenaPage()
        {
            var c = new Canvas();
            c.Text(PageW / 2, 14, 13, "AR Robot Battle - arena marker", center: true, bold: true);
            c.Text(PageW / 2, 21, 8.5f, $"Print at 100% / \"Actual size\". Check the 100 mm ruler, then measure: black square = {ArenaTagMm:0} mm.", center: true);
            c.Text(PageW / 2, 26, 8.5f, "Tape flat where you'll play - floor or table (e.g. arena centre). The arrow is the arena's forward direction.", center: true);

            var bits = AprilTagDetector.RenderTag(0, out int cells, out int border);
            float cell = ArenaTagMm / border, total = cells * cell;
            float x = (PageW - total) / 2, y = 44f;
            Arrow(c, PageW / 2, y - 9f, 3.5f, 0f);
            c.Text(PageW / 2 + 6, y - 7.8f, 8, "FRONT");
            Tag(c, bits, cells, x, y, cell);
            c.Dashed(x - 4, y - 4, total + 8, total + 8);
            c.Text(PageW / 2, y + total + 8, 8.5f, $"tag 0 (arena)  ·  tagStandard41h12  ·  black square {ArenaTagMm:0} mm", center: true);
            Ruler(c, 250f);
            string size = (ArenaTagMm / 1000f).ToString("0.00", CultureInfo.InvariantCulture);
            c.Text(15, 272, 7.5f, $"In the app (Tracking > RobotTracker): Arena Tag Size {size} m. Keep the white border visible; matte paper.");
            return c.ToString();
        }

        static void TagCard(Canvas c, int id, float borderMm, float x, float y, float card)
        {
            var bits = AprilTagDetector.RenderTag(id, out int cells, out int border);
            float cell = borderMm / border, total = cells * cell;
            float tx = x + (card - total) / 2, ty = y + (card - total) / 2;
            c.Dashed(x, y, card, card);
            Tag(c, bits, cells, tx, ty, cell);
            // light-grey "front" arrow in the white margin: low contrast, so it can't disturb detection
            c.Gray(0.72f);
            Arrow(c, x + card / 2, y + (card - total) / 4 + 0.2f, 2.2f, 0.72f);
            c.Gray(0f);
        }

        static void Tag(Canvas c, byte[,] bits, int cells, float x, float y, float cell)
        {
            for (int r = 0; r < cells; r++)
                for (int col = 0; col < cells; col++)
                    if (bits[r, col] < 128)
                        c.Rect(x + col * cell, y + r * cell, cell + 0.02f, cell + 0.02f);   // tiny overlap: no hairline gaps
        }

        static void Arrow(Canvas c, float cx, float cy, float size, float gray)
        {
            c.Triangle(cx - size, cy + size * 0.8f, cx, cy - size * 0.8f, cx + size, cy + size * 0.8f);
        }

        static void Ruler(Canvas c, float y)
        {
            float x = (PageW - 100f) / 2;
            c.Line(x, y, x + 100, y, 0.4f);
            for (int i = 0; i <= 10; i++) c.Line(x + i * 10, y - (i % 5 == 0 ? 4 : 2), x + i * 10, y, 0.3f);
            c.Text(PageW / 2, y + 5, 7.5f, "this line must measure exactly 100 mm", center: true);
        }

        // ------------------------------------------------------------ tiny PDF writer
        sealed class Canvas
        {
            readonly StringBuilder _s = new StringBuilder();
            static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            static float X(float mm) => mm * Pt;
            static float Y(float mm) => (PageH - mm) * Pt;

            public void Gray(float g) => _s.Append($"{F(g)} g {F(g)} G\n");

            public void Rect(float x, float y, float w, float h) =>
                _s.Append($"{F(X(x))} {F(Y(y + h))} {F(w * Pt)} {F(h * Pt)} re f\n");

            public void Triangle(float x1, float y1, float x2, float y2, float x3, float y3) =>
                _s.Append($"{F(X(x1))} {F(Y(y1))} m {F(X(x2))} {F(Y(y2))} l {F(X(x3))} {F(Y(y3))} l h f\n");

            public void Line(float x1, float y1, float x2, float y2, float widthMm) =>
                _s.Append($"{F(widthMm * Pt)} w {F(X(x1))} {F(Y(y1))} m {F(X(x2))} {F(Y(y2))} l S\n");

            public void Dashed(float x, float y, float w, float h) =>
                _s.Append($"q 0.6 G 0.25 w [3 2] 0 d {F(X(x))} {F(Y(y + h))} {F(w * Pt)} {F(h * Pt)} re S Q\n");

            public void Text(float x, float y, float sizePt, string text, bool center = false, bool bold = false)
            {
                // Helvetica average glyph width ~0.5 em: good enough to centre short lines
                float widthMm = text.Length * sizePt * 0.5f / Pt;
                if (center) x -= widthMm / 2;
                string esc = text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)").Replace("·", "\xB7");
                _s.Append($"BT /{(bold ? "F2" : "F1")} {F(sizePt)} Tf {F(X(x))} {F(Y(y))} Td ({esc}) Tj ET\n");
            }

            public override string ToString() => _s.ToString();
        }

        static byte[] BuildPdf(List<string> pageContents)
        {
            var enc = Encoding.GetEncoding("ISO-8859-1");
            var objs = new List<string>();
            int n = pageContents.Count;
            // 1 catalog, 2 pages, 3 font regular, 4 font bold, then per page: page obj + content obj
            var kids = new StringBuilder();
            for (int i = 0; i < n; i++) kids.Append($"{5 + 2 * i} 0 R ");
            objs.Add("<< /Type /Catalog /Pages 2 0 R >>");
            objs.Add($"<< /Type /Pages /Kids [{kids}] /Count {n} >>");
            objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
            objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
            string box = $"[0 0 {(PageW * Pt).ToString("0.###", CultureInfo.InvariantCulture)} {(PageH * Pt).ToString("0.###", CultureInfo.InvariantCulture)}]";
            for (int i = 0; i < n; i++)
            {
                objs.Add($"<< /Type /Page /Parent 2 0 R /MediaBox {box} /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {6 + 2 * i} 0 R >>");
                string content = pageContents[i];
                objs.Add($"<< /Length {enc.GetByteCount(content)} >>\nstream\n{content}endstream");
            }

            var ms = new MemoryStream();
            void W(string s) { var b = enc.GetBytes(s); ms.Write(b, 0, b.Length); }
            W("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
            var offsets = new long[objs.Count];
            for (int i = 0; i < objs.Count; i++)
            {
                offsets[i] = ms.Position;
                W($"{i + 1} 0 obj\n{objs[i]}\nendobj\n");
            }
            long xref = ms.Position;
            W($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
            foreach (var o in offsets) W($"{o:D10} 00000 n \n");
            W($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }
    }
}
