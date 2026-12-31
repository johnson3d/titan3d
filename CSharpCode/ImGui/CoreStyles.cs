using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.EGui
{
    public class UCoreStyles
    {
        public static UCoreStyles Instance { get; } = new UCoreStyles();
        public Color4b SnapBorderColor { get; set; } = Color4b.FromRgb(82, 168, 224);
        public int SnapRounding { get; set; } = 6;
        public int SnapThinkness { get; set; } = 1;
        public Color4b LogInfoColor { get; set; } = Color4b.FromRgb(96, 174, 240);
        public Color4b LogWarningColor { get; set; } = Color4b.FromRgb(224, 176, 68);
        public Color4b LogErrorColor { get; set; } = Color4b.FromRgb(235, 92, 92);
        public Color4b LogFatalColor { get; set; } = Color4b.FromRgb(244, 68, 68);
    }
}
