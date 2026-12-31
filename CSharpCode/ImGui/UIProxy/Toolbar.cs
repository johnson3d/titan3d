using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.EGui.UIProxy
{
    public interface IToolbarItem : IUIProxyBase
    {
        public float NextItemOffset { get; }
        public float NextItemSpacing { get; }
    }

    public class Toolbar : IUIProxyBase
    {
        public List<IToolbarItem> ToolbarItems = new List<IToolbarItem>();
        public float ToolbarHeight
        {
            get => StyleConfig.Instance.ToolbarHeight;
        }

        public void Cleanup()
        {
            for(int i=0; i<ToolbarItems.Count; i++)
            {
                ToolbarItems[i].Cleanup();
            }
        }
        public async System.Threading.Tasks.Task<bool> Initialize()
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }

        public void AddToolbarItems(params IToolbarItem[] items)
        {
            ToolbarItems.AddRange(items);
        }
        public void RemoveToolbarItem(IToolbarItem item)
        {
            ToolbarItems.Remove(item);
        }

        public bool OnDraw(in ImDrawList drawList, in Support.TtAnyPointer drawData)
        {
            var cursorPos = ImGuiAPI.GetCursorScreenPos();
            var windowWidth = ImGuiAPI.GetWindowWidth();
            var rectMax = cursorPos + new Vector2(windowWidth, EGui.UIProxy.StyleConfig.Instance.ToolbarHeight);
            drawList.AddRectFilled(in cursorPos, in rectMax, EGui.UIProxy.StyleConfig.Instance.ToolbarBG, 0.0f, ImDrawFlags_.ImDrawFlags_None);
            //float itemOffset = 0;
            //float itemSpacing = -1;
            ImGuiAPI.BeginGroup();
            for (int i = 0; i < ToolbarItems.Count; ++i)
            {
                //ImGuiAPI.SameLine(itemOffset, itemSpacing);
                //ImGuiAPI.SameLine(0, -1);
                ToolbarItems[i].OnDraw(in drawList, in drawData);
                //itemOffset = ToolbarItems[i].NextItemOffset;
                //itemSpacing = ToolbarItems[i].NextItemSpacing;
            }
            ImGuiAPI.SetCursorScreenPos(in rectMax);
            ImGuiAPI.Dummy(in Vector2.Zero);
            ImGuiAPI.EndGroup();
            return true;
        }

        public static Vector2 RectMax;
        public static Vector2 RectMin;
        public static bool IsInToolbar;
        public static unsafe void BeginToolbar(in ImDrawList drawList, bool drawSplitline = true)
        {
            var style = ImGuiAPI.GetStyle();
            var cursorPos = ImGuiAPI.GetCursorScreenPos();
            var windowWidth = ImGuiAPI.GetWindowContentRegionWidth();
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            RectMin = cursorPos;
            RectMax = cursorPos + new Vector2(windowWidth, cfg.ToolbarHeight);
            IsInToolbar = true;
            drawList.AddRectFilled(in cursorPos, in RectMax, cfg.ToolbarBG, 0.0f, ImDrawFlags_.ImDrawFlags_None);
            if (drawSplitline)
            {
                var thickness = 1.0f;
                drawList.AddLine(new Vector2(cursorPos.X, RectMax.Y - thickness), new Vector2(RectMax.X, RectMax.Y - thickness), cfg.BorderColor, thickness);
            }
            var startCursor = new Vector2(cursorPos.X + 8.0f, cursorPos.Y);
            ImGuiAPI.SetCursorScreenPos(in startCursor);
            ImGuiAPI.BeginGroup();
        }
        public static void EndToolbar()
        {
            IsInToolbar = false;
            var endCursor = new Vector2(RectMin.X, RectMax.Y);
            ImGuiAPI.SetCursorScreenPos(in endCursor);
            ImGuiAPI.Dummy(in Vector2.Zero);
            ImGuiAPI.EndGroup();
        }
    }

    public class ToolbarIconButtonProxy : IToolbarItem
    {
        public string Name = "Unkonw";
        public ImageProxy Icon = null;
        public Action Action = null;

        public float NextItemOffset => 0;
        public float NextItemSpacing => -1;

        public bool IsMouseDown = false;
        public bool IsMouseHover = false;
        public bool IsDisable = false;

        public void Cleanup()
        {
            Icon?.Dispose();
            Icon = null;
        }
        public async System.Threading.Tasks.Task<bool> Initialize()
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }

        public bool OnDraw(in ImDrawList drawList, in Support.TtAnyPointer drawData)
        {
            if(DrawButton(drawList, ref IsMouseDown, ref IsMouseHover, Icon, Name, IsDisable, NextItemOffset, NextItemSpacing))
            {
                Action?.Invoke();
                return true;
            }
            return false;
        }
        public unsafe static bool DrawButton(in ImDrawList drawList, 
                                  ref bool isMouseDown, 
                                  ref bool isMouseHover,
                                  ImageProxy icon,
                                  string name,
                                  bool disable = false,
                                  float parentHeight = -1,
                                  float itemOffset = 0,
                                  float itemSpacing = -1
            )
        {
            ImGuiAPI.SameLine(itemOffset, itemSpacing);

            var cfg = StyleConfig.Instance;
            if (parentHeight < 0)
                parentHeight = cfg.ToolbarHeight;

            bool retValue = false;
            var cursorScrPos = ImGuiAPI.GetCursorScreenPos();
            if (Toolbar.IsInToolbar)
                cursorScrPos.Y = Toolbar.RectMin.Y;

            const float padX = 7.0f;
            const float padY = 4.0f;
            float contentWidth = 0.0f;
            float contentHeight = 0.0f;
            Vector2 textSize = Vector2.Zero;
            if (icon != null)
            {
                contentWidth += icon.ImageSize.X;
                contentHeight = Math.Max(contentHeight, icon.ImageSize.Y);
            }
            if (!string.IsNullOrEmpty(name))
            {
                textSize = ImGuiAPI.CalcTextSize(name, false, -1);
                if (icon != null)
                    contentWidth += cfg.ToolbarButtonIconTextSpacing;
                contentWidth += textSize.X;
                contentHeight = Math.Max(contentHeight, textSize.Y);
            }
            var pillHeight = Math.Min(parentHeight - 6.0f, contentHeight + padY * 2.0f);
            if (pillHeight < contentHeight + 2.0f)
                pillHeight = contentHeight + 2.0f;
            var pillWidth = Math.Max(contentWidth + padX * 2.0f, pillHeight);
            var pillMin = new Vector2(cursorScrPos.X, cursorScrPos.Y + (parentHeight - pillHeight) * 0.5f);
            var pillMax = new Vector2(pillMin.X + pillWidth, pillMin.Y + pillHeight);

            if (!disable && (isMouseDown || isMouseHover))
            {
                var bg = isMouseDown ? cfg.ToolbarButtonActiveBg : cfg.ToolbarButtonHoveredBg;
                drawList.AddRectFilled(in pillMin, in pillMax, bg, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
                drawList.AddRect(in pillMin, in pillMax, cfg.BorderActiveColor, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            }

            ImGuiAPI.BeginGroup(); 
            var tempScrPos = new Vector2(pillMin.X + (pillWidth - contentWidth) * 0.5f, cursorScrPos.Y);
            Vector4 color = ImGuiAPI.ColorConvertU32ToFloat4(cfg.ToolbarButtonTextColor);
            if (disable)
                color = ImGuiAPI.ColorConvertU32ToFloat4(cfg.ToolbarButtonTextColor_Disable);
            else if (isMouseDown)
                color = ImGuiAPI.ColorConvertU32ToFloat4(cfg.ToolbarButtonTextColor_Press);
            else if (isMouseHover)
                color = ImGuiAPI.ColorConvertU32ToFloat4(cfg.ToolbarButtonTextColor_Hover);

            if(icon != null)
            {
                icon.Color = ImGuiAPI.ColorConvertFloat4ToU32(in color);
                tempScrPos.Y = cursorScrPos.Y + (parentHeight - icon.ImageSize.Y) * 0.5f;
                icon.OnDraw(in drawList, in tempScrPos);
                tempScrPos.X += icon.ImageSize.X + cfg.ToolbarButtonIconTextSpacing;
            }

            if(!string.IsNullOrEmpty(name))
            {
                var textPos = new Vector2(tempScrPos.X, cursorScrPos.Y + (parentHeight - textSize.Y) * 0.5f);
                drawList.AddText(in textPos, ImGuiAPI.ColorConvertFloat4ToU32(in color), name, null);
            }
            ImGuiAPI.SetCursorScreenPos(in pillMin);
            var pillSize = new Vector2(pillWidth, pillHeight);
            ImGuiAPI.Dummy(in pillSize);

            ImGuiAPI.EndGroup();
            isMouseHover = ImGuiAPI.IsMouseHoveringRect(in pillMin, in pillMax, true);
            if (ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Left, false) && isMouseHover)
            {
                retValue = true;
            }
            isMouseDown = ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left) && isMouseHover;

            return retValue && !disable;
        }
        public static bool DrawCheckBox(in ImDrawList drawList,
                                  ImageProxy icon,
                                  string name, ref bool value, bool readOnly = false,
                                  bool disable = false,
                                  float parentHeight = -1,
                                  float itemOffset = 0,
                                  float itemSpacing = -1)
        {
            ImGuiAPI.SameLine(itemOffset, itemSpacing);

            if (parentHeight < 0)
                parentHeight = StyleConfig.Instance.ToolbarHeight;

            bool retValue = false;
            var cursorScrPos = ImGuiAPI.GetCursorScreenPos();
            ImGuiAPI.BeginGroup();
            var tempScrPos = cursorScrPos;
            var clickDelta = 0.0f;
            
            Vector2 hitRectMin = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 hitRectMax = new Vector2(float.MinValue, float.MinValue);
            if (icon != null)
            {
                tempScrPos.Y = cursorScrPos.Y + (parentHeight - icon.ImageSize.Y) * 0.5f + clickDelta;
                hitRectMin.X = cursorScrPos.X;
                hitRectMin.Y = tempScrPos.Y;
                icon.OnDraw(in drawList, in tempScrPos);

                tempScrPos.X = cursorScrPos.X + icon.ImageSize.X + StyleConfig.Instance.ToolbarButtonIconTextSpacing;
                hitRectMax.X = tempScrPos.X;
                hitRectMax.Y = tempScrPos.Y + icon.ImageSize.Y;
            }

            if (!string.IsNullOrEmpty(name))
            {
                var textSize = ImGuiAPI.CalcTextSize(name, false, -1);
                tempScrPos.Y = cursorScrPos.Y + (parentHeight - textSize.Y) * 0.5f + clickDelta;
                hitRectMin.X = System.Math.Min(hitRectMin.X, tempScrPos.X);
                hitRectMin.Y = System.Math.Min(hitRectMin.Y, tempScrPos.Y);
                hitRectMax.X = System.Math.Max(hitRectMax.X, tempScrPos.X + textSize.X);
                hitRectMax.Y = System.Math.Max(hitRectMax.Y, tempScrPos.Y + textSize.Y);
            }
            ImGuiAPI.SetCursorScreenPos(in tempScrPos);
            ImGuiAPI.Dummy(in Vector2.Zero);

            Vector4 color = ImGuiAPI.ColorConvertU32ToFloat4(StyleConfig.Instance.ToolbarButtonTextColor);

            retValue = EGui.UIProxy.CheckBox.DrawCheckBox(name, ref value, readOnly);

            if (icon != null)
                icon.Color = ImGuiAPI.ColorConvertFloat4ToU32(in color);

            ImGuiAPI.EndGroup();
            
            return retValue && !disable;
        }
    }

    public class ToolbarSeparator : IToolbarItem
    {
        public float NextItemOffset => 0;
        public float NextItemSpacing => StyleConfig.Instance.ToolbarSeparatorThickness + StyleConfig.Instance.ItemSpacing.X * 2;

        public void Cleanup() { }
        public async System.Threading.Tasks.Task<bool> Initialize()
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }

        public bool OnDraw(in ImDrawList drawList, in Support.TtAnyPointer drawData)
        {
            return DrawSeparator(drawList, drawData, NextItemOffset, NextItemSpacing);
        }
        public static bool DrawSeparator(in ImDrawList drawList, float itemOffset = 0, float itemSpacing = -1)
        {
            return DrawSeparator(in drawList, in Support.TtAnyPointer.Default, itemOffset, itemSpacing);
        }
        public static bool DrawSeparator(in ImDrawList drawList, in Support.TtAnyPointer drawData, float itemOffset = 0, float itemSpacing = -1)
        {
            ImGuiAPI.SameLine(itemOffset, itemSpacing);

            var cursorScrPos = ImGuiAPI.GetCursorScreenPos();
            var cfg = StyleConfig.Instance;
            var barTop = Toolbar.IsInToolbar ? Toolbar.RectMin.Y : cursorScrPos.Y;
            var barHeight = Toolbar.IsInToolbar ? (Toolbar.RectMax.Y - Toolbar.RectMin.Y) : cfg.ToolbarHeight;
            const float insetY = 8.0f;
            var lineX = cursorScrPos.X + 4.0f;
            var lineStart = new Vector2(lineX, barTop + insetY);
            var lineEnd = new Vector2(lineX, barTop + Math.Max(insetY + 4.0f, barHeight - insetY));
            drawList.AddLine(in lineStart, in lineEnd, cfg.BorderActiveColor, cfg.ToolbarSeparatorThickness);
            var dummySize = new Vector2(8.0f + cfg.ToolbarSeparatorThickness, 1.0f);
            ImGuiAPI.Dummy(in dummySize);
            return true;
        }
    }
}
