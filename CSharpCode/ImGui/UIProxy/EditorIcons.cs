using System;

namespace EngineNS.EGui.UIProxy
{
    /// <summary>
    /// Unified icon glyphs (FontAwesome 6 Solid PUA merged into editor fonts) and
    /// crisp DPI-aware procedural vector icons drawn through ImDrawList.
    /// </summary>
    public static class EditorIcons
    {
        // FontAwesome 6 Solid glyph codepoints (within BaseRenderer 0xE005..0xF8FF range)
        public const string Save = "\uf0c7";
        public const string Folder = "\uf07b";
        public const string FolderOpen = "\uf07c";
        public const string Undo = "\uf0e2";
        public const string Redo = "\uf01e";
        public const string Reload = "\uf2f1";
        public const string Play = "\uf04b";
        public const string Pause = "\uf04c";
        public const string Stop = "\uf04d";
        public const string StepForward = "\uf051";
        public const string StepBackward = "\uf048";
        public const string Camera = "\uf030";
        public const string Sun = "\uf185";
        public const string Code = "\uf121";
        public const string Search = "\uf002";
        public const string Filter = "\uf0b0";
        public const string Gear = "\uf013";
        public const string Sliders = "\uf1de";
        public const string Cube = "\uf1b2";
        public const string Film = "\uf008";
        public const string Image = "\uf03e";
        public const string Eye = "\uf06e";
        public const string EyeSlash = "\uf070";
        public const string Trash = "\uf1f8";
        public const string Plus = "\uf067";
        public const string Terminal = "\uf120";
        public const string CheckCircle = "\uf058";
        public const string Warning = "\uf071";
        public const string ErrorCircle = "\uf06a";
        public const string InfoCircle = "\uf05a";
        public const string Layers = "\uf5fd";
        public const string Grid = "\uf00a";
        public const string List = "\uf03a";
        public const string Sitemap = "\uf0e8";
        public const string Palette = "\uf53f";
        public const string File = "\uf15b";
        public const string Times = "\uf00d";
        public const string Lock = "\uf023";
        public const string Unlock = "\uf3c1";
        public const string Bolt = "\uf0e7";
        public const string Crosshairs = "\uf05b";

        public static string WithIcon(string icon, string label)
        {
            if (string.IsNullOrEmpty(icon))
                return label ?? string.Empty;
            if (string.IsNullOrEmpty(label))
                return icon;
            return icon + "  " + label;
        }

        public static float GetStroke(float baseStroke = 1.4f)
        {
            var dpi = ImGuiAPI.GetWindowDpiScale();
            if (dpi <= 0.0f)
                dpi = 1.0f;
            return baseStroke * dpi;
        }

        public static void DrawSearchIcon(in ImDrawList drawList, in Vector2 center, float size, uint color)
        {
            var stroke = GetStroke(1.35f);
            var r = size * 0.31f;
            var circleCenter = new Vector2(center.X - size * 0.10f, center.Y - size * 0.10f);
            drawList.AddCircle(in circleCenter, r, color, 16, stroke);
            var handleStart = circleCenter + new Vector2(r * 0.72f, r * 0.72f);
            var handleEnd = center + new Vector2(size * 0.42f, size * 0.42f);
            drawList.AddLine(in handleStart, in handleEnd, color, stroke);
        }

        public static void DrawClearIcon(in ImDrawList drawList, in Vector2 center, float size, uint color)
        {
            var stroke = GetStroke(1.35f);
            var half = size * 0.30f;
            var p0 = new Vector2(center.X - half, center.Y - half);
            var p1 = new Vector2(center.X + half, center.Y + half);
            var p2 = new Vector2(center.X + half, center.Y - half);
            var p3 = new Vector2(center.X - half, center.Y + half);
            drawList.AddLine(in p0, in p1, color, stroke);
            drawList.AddLine(in p2, in p3, color, stroke);
        }

        public static void DrawFolderIcon(in ImDrawList drawList, in Vector2 center, float size, uint color, bool open)
        {
            var stroke = GetStroke(1.3f);
            var halfW = size * 0.44f;
            var halfH = size * 0.34f;
            var left = center.X - halfW;
            var right = center.X + halfW;
            var top = center.Y - halfH;
            var bottom = center.Y + halfH;
            var tabRight = left + size * 0.36f;
            var bodyTop = top + size * 0.14f;

            var fillColor = (color & 0x00FFFFFFu) | 0x28000000u;
            var bodyMin = new Vector2(left, bodyTop);
            var bodyMax = new Vector2(right, bottom);
            drawList.AddRectFilled(in bodyMin, in bodyMax, fillColor, 2.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);

            var p0 = new Vector2(left, bottom);
            var p1 = new Vector2(left, top);
            var p2 = new Vector2(tabRight, top);
            var p3 = new Vector2(tabRight + size * 0.10f, bodyTop);
            var p4 = new Vector2(right, bodyTop);
            var p5 = new Vector2(right, bottom);

            drawList.AddLine(in p0, in p1, color, stroke);
            drawList.AddLine(in p1, in p2, color, stroke);
            drawList.AddLine(in p2, in p3, color, stroke);
            drawList.AddLine(in p3, in p4, color, stroke);
            drawList.AddLine(in p4, in p5, color, stroke);
            drawList.AddLine(in p5, in p0, color, stroke);

            if (open)
            {
                var flapL = new Vector2(left + size * 0.12f, center.Y + size * 0.04f);
                var flapR = new Vector2(right - size * 0.04f, center.Y + size * 0.04f);
                drawList.AddLine(in flapL, in flapR, color, stroke);
            }
        }

        public static void DrawFilterIcon(in ImDrawList drawList, in Vector2 center, float size, uint color)
        {
            var stroke = GetStroke(1.35f);
            var halfW = size * 0.40f;
            var halfH = size * 0.36f;
            var topL = new Vector2(center.X - halfW, center.Y - halfH);
            var topR = new Vector2(center.X + halfW, center.Y - halfH);
            var neckL = new Vector2(center.X - size * 0.11f, center.Y + size * 0.04f);
            var neckR = new Vector2(center.X + size * 0.11f, center.Y + size * 0.04f);
            var stemL = new Vector2(center.X - size * 0.11f, center.Y + halfH);
            var stemR = new Vector2(center.X + size * 0.11f, center.Y + halfH - size * 0.08f);

            drawList.AddLine(in topL, in topR, color, stroke);
            drawList.AddLine(in topL, in neckL, color, stroke);
            drawList.AddLine(in topR, in neckR, color, stroke);
            drawList.AddLine(in neckL, in stemL, color, stroke);
            drawList.AddLine(in neckR, in stemR, color, stroke);
            drawList.AddLine(in stemL, in stemR, color, stroke);
        }

        public static void DrawNavArrowIcon(in ImDrawList drawList, in Vector2 center, float size, uint color, bool left)
        {
            var stroke = GetStroke(1.45f);
            var dx = size * 0.20f;
            var dy = size * 0.30f;
            Vector2 tip, top, bottom;
            if (left)
            {
                tip = new Vector2(center.X - dx, center.Y);
                top = new Vector2(center.X + dx, center.Y - dy);
                bottom = new Vector2(center.X + dx, center.Y + dy);
            }
            else
            {
                tip = new Vector2(center.X + dx, center.Y);
                top = new Vector2(center.X - dx, center.Y - dy);
                bottom = new Vector2(center.X - dx, center.Y + dy);
            }
            drawList.AddLine(in top, in tip, color, stroke);
            drawList.AddLine(in tip, in bottom, color, stroke);
        }

        public static void DrawCheckCircleIcon(in ImDrawList drawList, in Vector2 center, float size, uint color)
        {
            var stroke = GetStroke(1.3f);
            var r = size * 0.42f;
            drawList.AddCircle(in center, r, color, 16, stroke);
            var p0 = new Vector2(center.X - r * 0.42f, center.Y + r * 0.02f);
            var p1 = new Vector2(center.X - r * 0.10f, center.Y + r * 0.36f);
            var p2 = new Vector2(center.X + r * 0.46f, center.Y - r * 0.30f);
            drawList.AddLine(in p0, in p1, color, stroke);
            drawList.AddLine(in p1, in p2, color, stroke);
        }

        public static void DrawStatusDot(in ImDrawList drawList, in Vector2 center, float radius, uint color)
        {
            drawList.AddCircleFilled(in center, radius, color, 12);
        }

        /// <summary>
        /// Truncates single-line text to fit maxWidth, appending "..." when needed.
        /// </summary>
        public static unsafe string TruncateToWidth(string text, float maxWidth)
        {
            if (string.IsNullOrEmpty(text) || maxWidth <= 4.0f)
                return string.Empty;
            var fullSize = ImGuiAPI.CalcTextSize(text, false, -1);
            if (fullSize.X <= maxWidth)
                return text;

            const string ellipsis = "...";
            var ellipsisWidth = ImGuiAPI.CalcTextSize(ellipsis, false, -1).X;
            if (ellipsisWidth >= maxWidth)
                return ellipsis;

            int lo = 0;
            int hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                var candidate = text.Substring(0, mid);
                var w = ImGuiAPI.CalcTextSize(candidate, false, -1).X + ellipsisWidth;
                if (w <= maxWidth)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            return lo > 0 ? text.Substring(0, lo) + ellipsis : ellipsis;
        }
    }
}
