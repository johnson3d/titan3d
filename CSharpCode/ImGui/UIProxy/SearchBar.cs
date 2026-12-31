using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.EGui.UIProxy
{
    public class SearchBarProxy : IUIProxyBase
    {
        // 不能留 null: 搜索框自己的 OnDraw 才回填这个字段, 没被画过的面板读它就是 null
        public string SearchText = "";
        public string InfoText = "";
        public float Width = 60;

        //ImageProxy mIcon;
        bool mFocused = false;

        public void Cleanup()
        {
            //mIcon?.Dispose();
            //mIcon = null;
        }

        static string SearchBarIconKey = "SearchBarIcon";

        public async System.Threading.Tasks.Task<bool> Initialize()
        {
            if(TtEngine.Instance.UIProxyManager[SearchBarIconKey] == null)
            {
                var icon = new ImageProxy()
                {
                    ImageFile = RName.GetRName("icons/icons.srv", RName.ERNameType.Engine),
                    ImageSize = new Vector2(16, 16),
                    UVMin = new Vector2(3.0f / 1024, 655.0f / 1024),
                    UVMax = new Vector2(19.0f / 1024, 671.0f / 1024),
                };
                await icon.Initialize();
                TtEngine.Instance.UIProxyManager[SearchBarIconKey] = icon;
            }

            return true;
        }

        public unsafe bool OnDraw(in ImDrawList drawList, in Support.TtAnyPointer drawData)
        {
            return OnDraw(ref mFocused, in drawList, InfoText, ref SearchText, Width);
        }

        public unsafe static bool OnDraw(ref bool focused, in ImDrawList drawList, string infoText, ref string searchText, float width)
        {
            if (searchText == null)
                searchText = "";
            bool retValue = false;
            var cfg = StyleConfig.Instance;
            var hasText = !string.IsNullOrEmpty(searchText);
            var padding = cfg.PGSearchBoxFramePadding;
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, in padding);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameBorderSize, 1.0f);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameRounding, 4.0f);

            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_FrameBg, cfg.SecondPanelBackground);
            if (focused)
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Border, cfg.PGSearchBoxFocusBorderColor);
            else
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Border, cfg.BorderColor);

            ImGuiAPI.SetNextItemWidth(width);
            retValue = ImGuiAPI.InputText("##PropertyGridFilterString", ref searchText);

            var itemMin = ImGuiAPI.GetItemRectMin();
            var itemMax = ImGuiAPI.GetItemRectMax();
            var itemHeight = itemMax.Y - itemMin.Y;

            var iconCenter = new Vector2(itemMin.X + 14.0f, itemMin.Y + itemHeight * 0.5f);
            var iconColor = focused ? cfg.AccentHoveredColor : cfg.TextSecondaryColor;
            EditorIcons.DrawSearchIcon(in drawList, in iconCenter, 12.0f, iconColor);

            ImGuiAPI.PopStyleColor(2);
            focused = ImGuiAPI.IsItemFocused();

            if (!hasText && !string.IsNullOrEmpty(infoText))
            {
                var textSize = ImGuiAPI.CalcTextSize(infoText, false, 0);
                var pos = new Vector2(itemMin.X + padding.X, itemMin.Y + (itemHeight - textSize.Y) * 0.5f);
                drawList.AddText(in pos, cfg.PGSearchBoxInfoTextColor, infoText, null);
            }
            else if (hasText && width > 56.0f)
            {
                var clearSize = Math.Min(16.0f, itemHeight - 4.0f);
                var clearMin = new Vector2(itemMax.X - clearSize - 6.0f, itemMin.Y + (itemHeight - clearSize) * 0.5f);
                var clearMax = clearMin + new Vector2(clearSize, clearSize);
                var clearHover = ImGuiAPI.IsMouseHoveringRect(in clearMin, in clearMax, true);
                var clearCenter = (clearMin + clearMax) * 0.5f;
                if (clearHover)
                {
                    drawList.AddCircleFilled(in clearCenter, clearSize * 0.5f, cfg.FrameBackgroundHovered, 14);
                }
                EditorIcons.DrawClearIcon(in drawList, in clearCenter, 10.0f, clearHover ? cfg.TextHoveredColor : cfg.TextSecondaryColor);
                if (clearHover && ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Left, false))
                {
                    searchText = "";
                    retValue = true;
                }
            }

            ImGuiAPI.PopStyleVar(3);
            return retValue;
        }
    }
}
