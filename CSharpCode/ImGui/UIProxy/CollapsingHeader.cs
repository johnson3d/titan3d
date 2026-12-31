using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.EGui.UIProxy
{
    public class CollapsingHeaderProxy
    {
        public static bool CollapsingHeader(string label, ref bool open, ImGuiTreeNodeFlags_ flags)
        {
            var cfg = StyleConfig.Instance;
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Header, cfg.PGCategoryBG);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderActive, cfg.FrameBackgroundHovered);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderHovered, cfg.FrameBackgroundHovered);
            var retValue = ImGuiAPI.CollapsingHeader(label, ref open, flags);
            DrawHeaderAccent(retValue);
            ImGuiAPI.PopStyleColor(3);
            return retValue;
        }
        public static bool CollapsingHeader(string label, ImGuiTreeNodeFlags_ flags)
        {
            var cfg = StyleConfig.Instance;
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Header, cfg.PGCategoryBG);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderActive, cfg.FrameBackgroundHovered);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderHovered, cfg.FrameBackgroundHovered);
            var retValue = ImGuiAPI.CollapsingHeader(label, flags);
            DrawHeaderAccent(retValue);
            ImGuiAPI.PopStyleColor(3);
            return retValue;
        }
        static void DrawHeaderAccent(bool expanded)
        {
            var cfg = StyleConfig.Instance;
            var drawList = ImGuiAPI.GetWindowDrawList();
            var min = ImGuiAPI.GetItemRectMin();
            var max = ImGuiAPI.GetItemRectMax();
            var bottomStart = new Vector2(min.X, max.Y - 1.0f);
            var bottomEnd = new Vector2(max.X, max.Y - 1.0f);
            drawList.AddLine(in bottomStart, in bottomEnd, cfg.BorderColor, 1.0f);
            if (expanded)
            {
                var accentMin = new Vector2(min.X, min.Y + 3.0f);
                var accentMax = new Vector2(min.X + 2.0f, max.Y - 3.0f);
                drawList.AddRectFilled(in accentMin, in accentMax, cfg.AccentColor, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            }
        }
    }
}
