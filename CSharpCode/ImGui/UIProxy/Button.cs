using EngineNS.Graphics.Pipeline;
using EngineNS.Support;
using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.EGui.UIProxy
{
    public class ImageButtonProxy : IUIProxyBase
    {
        public RName ImageFile
        {
            get => mImage.ImageFile;
            set => mImage.ImageFile = value;
        }
        Vector2 mSize = new Vector2(32, 32);
        public Vector2 Size
        {
            get => mSize;
            set => mSize = value;
        }
        public Vector2 UVMin
        {
            get => mImage.UVMin;
            set => mImage.UVMin = value;
        }
        public Vector2 UVMax
        {
            get => mImage.UVMax;
            set => mImage.UVMax = value;
        }
        public Vector2 ImageSize
        {
            get => mImage.ImageSize;
            set => mImage.ImageSize = value;
        }
        public Action Action;
        public UInt32 ImageColor = 0xFFBFBFBF;
        public UInt32 ImageHoveredColor = 0xFFFFFFFF;
        public UInt32 ImageActiveColor = 0xFFFFFFFF;
        public bool ShowBG = false;

        //System.Threading.Tasks.Task<NxRHI.USrView> mTask;
        //IntPtr mImagePtr;

        ImageProxy mImage = new ImageProxy();

        public void Cleanup()
        {
            mImage?.Dispose();
        }
        public async System.Threading.Tasks.Task<bool> Initialize()
        {
            await mImage.Initialize();
            return true;
        }
        public unsafe bool OnDraw(in ImDrawList drawList, in Support.TtAnyPointer drawData)
        {
            bool retValue = false;
            var rectStart = ImGuiAPI.GetCursorScreenPos();

            var id = ImGuiAPI.GetID("#Button");
            var style = ImGuiAPI.GetStyle();
            var size = ImGuiAPI.CalcItemSize(ref mSize, ImageSize.X + style->FramePadding.X * 2.0f, ImageSize.Y + style->FramePadding.Y * 2.0f);
            var rectEnd = rectStart + size;

            bool hovered = false, held = false;
            var pressed = ImGuiAPI.ButtonBehavior(in rectStart, in rectEnd, id, ref hovered, ref held, false, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            if (pressed)
                mImage.Color = ImageActiveColor;
            else if (hovered)
                mImage.Color = ImageHoveredColor;
            else
                mImage.Color = ImageColor;
            if(ShowBG)
            {
                var col = ImGuiAPI.ColorConvertFloat4ToU32(&style->Colors[(int)((held && hovered) ? ImGuiCol_.ImGuiCol_ButtonActive : hovered ? ImGuiCol_.ImGuiCol_ButtonHovered : ImGuiCol_.ImGuiCol_Button)]);
                ImGuiAPI.RenderFrame(ref rectStart, ref rectEnd, col, true, style->FrameRounding);
            }

            if (pressed)
            {
                Action?.Invoke();
                retValue = true;
            }

            var imgPos = rectStart + (size - mImage.ImageSize) * 0.5f;
            mImage.OnDraw(in drawList, in imgPos);

            return retValue;
        }
    }

    public class ImageToggleButtonProxy : IUIProxyBase
    {
        RName mNormal;
        public RName Normal
        {
            get => mNormal;
            set
            {
                mNormal = value;
                if (value == null)
                    mNormalUVAnimTask = null;
                else
                    mNormalUVAnimTask = TtEngine.Instance.GfxDevice.UvAnimManager.GetUVAnim(value);
            }
        }
        RName mChecked;
        public RName Checked
        {
            get => mChecked;
            set
            {
                mChecked = value;
                if (value == null)
                    mCheckedUVAnimTask = null;
                else
                    mCheckedUVAnimTask = TtEngine.Instance.GfxDevice.UvAnimManager.GetUVAnim(value);
            }
        }

        public bool IsChecked = false;
        /// <summary>
        /// false = 灰化且不吃点击 (仍然走 ButtonBehavior, 所以上层能拿到 hover 出提示)。
        /// 默认 true, 不影响既有调用方。
        /// </summary>
        public bool IsEnabled = true;
        public string Name;
        public Vector2 Size = new Vector2(32, 32);
        public Action Action;

        Thread.Async.TtTask<TtUVAnim>? mNormalUVAnimTask;
        Thread.Async.TtTask<TtUVAnim>? mCheckedUVAnimTask;
        public EGui.TtUVAnim NormalUVAnim
        {
            get
            {
                if (mNormalUVAnimTask == null)
                    return null;
                if (mNormalUVAnimTask.Value.IsCompleted == false)
                    return null;
                return mNormalUVAnimTask.Value.DirectResult;
            }
        }
        public EGui.TtUVAnim CheckedUVAnim
        {
            get
            {
                if (mCheckedUVAnimTask == null)
                    return null;
                if (mCheckedUVAnimTask.Value.IsCompleted == false)
                    return null;
                return mCheckedUVAnimTask.Value.DirectResult;
            }
        }

        public void Cleanup()
        {

        }

        public async Task<bool> Initialize()
        {
            return true;
        }

        public bool IsReadToDraw()
        {
            if (mNormalUVAnimTask != null)
            {
                if (mNormalUVAnimTask.Value.IsCompleted == false)
                    return false;
                if (mNormalUVAnimTask.Value.DirectResult.IsReadyToDraw() == false)
                    return false;
            }
            if (mCheckedUVAnimTask != null)
            {
                if (mCheckedUVAnimTask.Value.IsCompleted == false)
                    return false;
                if (mCheckedUVAnimTask.Value.DirectResult.IsReadyToDraw() == false)
                    return false;
            }
            return true;
        }

        public unsafe bool OnDraw(in ImDrawList drawList, in TtAnyPointer drawData)
        {
            if (!IsReadToDraw())
                return false;

            var imViewPort = ImGuiAPI.GetWindowViewport();
            var dpiScale = imViewPort->DpiScale;

            bool retValue = false;
            var rectStart = ImGuiAPI.GetCursorScreenPos();

            var id = ImGuiAPI.GetID(Name);
            var style = ImGuiAPI.GetStyle();
            var sizeScaled = Size * dpiScale;
            var size = ImGuiAPI.CalcItemSize(ref sizeScaled, sizeScaled.X + style->FramePadding.X * 2.0f, sizeScaled.Y + style->FramePadding.Y * 2.0f);
            var rectEnd = rectStart + size;

            bool hovered = false, held = false;
            var pressed = ImGuiAPI.ButtonBehavior(in rectStart, in rectEnd, id, ref hovered, ref held, false, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            // 禁用态照样要一次 ButtonBehavior 才有 ItemRect/hover 可以给 tooltip, 只是不响应点击
            if (pressed && !IsEnabled)
                pressed = false;

            if (pressed)
            {
                IsChecked = !IsChecked;
                Action?.Invoke();
                retValue = true;
            }

            var imgPos = rectStart + (size - sizeScaled) * 0.5f;
            var imgEnd = imgPos + sizeScaled;
            if(IsChecked)
            {
                if(mCheckedUVAnimTask != null)
                {
                    mCheckedUVAnimTask.Value.DirectResult.OnDraw(in drawList, in imgPos, in imgEnd, 0);
                }
            }
            else
            {
                if(mNormalUVAnimTask != null)
                {
                    mNormalUVAnimTask.Value.DirectResult.OnDraw(in drawList, in imgPos, in imgEnd, 0);
                }
            }
            if (!IsEnabled)
            {
                // 图标素材没有着色入口, 压一层半透明黑表示不可用 (与 Panel 里遮罩同一手法)
                drawList.AddRectFilled(in rectStart, in rectEnd, 0x7f000000, 0.0f, ImDrawFlags_.ImDrawFlags_None);
            }

            return retValue;
        }
    }

    public class CustomButton
    {
        static unsafe void CalcButtonGeometry(string label, in Vector2 size_arg, out Vector2 label_size, out Vector2 rectStart, out Vector2 rectEnd, out Vector2 size)
        {
            rectStart = ImGuiAPI.GetCursorScreenPos();
            label_size = ImGuiAPI.CalcTextSize(label, false, 0);
            var style = ImGuiAPI.GetStyle();
            var padX = Math.Max(style->FramePadding.X, 9.0f);
            var padY = Math.Max(style->FramePadding.Y, 4.5f);
            size = size_arg;
            size = ImGuiAPI.CalcItemSize(ref size, label_size.X + padX * 2.0f, label_size.Y + padY * 2.0f);
            if (Toolbar.IsInToolbar && size_arg.Y <= 0.0f)
            {
                var barHeight = Toolbar.RectMax.Y - Toolbar.RectMin.Y;
                var offsetY = Math.Max(0.0f, (barHeight - size.Y) * 0.5f);
                rectStart.Y = Toolbar.RectMin.Y + offsetY;
                ImGuiAPI.SetCursorScreenPos(in rectStart);
            }
            rectEnd = rectStart + size;
        }

        public unsafe static bool ToolButton(string label, in Vector2 size_arg, string idStr = null)
        {
            return ToolButton(label, in size_arg, false, idStr);
        }

        public unsafe static bool ToolButton(string label, in Vector2 size_arg, bool disabled, string idStr = null)
        {
            CalcButtonGeometry(label, in size_arg, out var label_size, out var rectStart, out var rectEnd, out var size);
            uint id;
            if (string.IsNullOrEmpty(idStr))
                id = ImGuiAPI.GetID("#Button" + label);
            else
                id = ImGuiAPI.GetID(idStr);

            bool hovered = false, held = false;
            var pressed = ImGuiAPI.ButtonBehavior(in rectStart, in rectEnd, id, ref hovered, ref held, false, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            if (disabled)
                pressed = false;

            var cfg = StyleConfig.Instance;
            var bgColor = cfg.ToolbarButtonBg;
            var borderColor = cfg.BorderColor;
            var textColor = cfg.ToolButtonTextColor;
            if (disabled)
            {
                bgColor = cfg.ToolbarBG;
                borderColor = cfg.BorderColor;
                textColor = cfg.ToolbarButtonTextColor_Disable;
            }
            else if (held && hovered)
            {
                bgColor = cfg.ToolbarButtonActiveBg;
                borderColor = cfg.BorderActiveColor;
                textColor = cfg.ToolButtonTextColor_Hover;
            }
            else if (hovered)
            {
                bgColor = cfg.ToolbarButtonHoveredBg;
                borderColor = cfg.BorderActiveColor;
                textColor = cfg.ToolButtonTextColor_Hover;
            }

            var drawList = ImGuiAPI.GetWindowDrawList();
            const float rounding = 4.0f;
            drawList.AddRectFilled(in rectStart, in rectEnd, bgColor, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in rectStart, in rectEnd, borderColor, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            var pos = rectStart + (size - label_size) * 0.5f;
            drawList.AddText(in pos, textColor, label, null);

            return pressed;
        }

        public unsafe static bool ToolButton(string icon, string label, in Vector2 size_arg, bool disabled = false, string idStr = null)
        {
            var display = EditorIcons.WithIcon(icon, label);
            return ToolButton(display, in size_arg, disabled, string.IsNullOrEmpty(idStr) ? ("#Button" + label) : idStr);
        }

        public unsafe static bool AccentButton(string label, in Vector2 size_arg, uint bgColor, uint bgHoveredColor, uint bgActiveColor, uint borderColor, string idStr = null)
        {
            CalcButtonGeometry(label, in size_arg, out var label_size, out var rectStart, out var rectEnd, out var size);
            uint id = string.IsNullOrEmpty(idStr) ? ImGuiAPI.GetID("#AccentButton" + label) : ImGuiAPI.GetID(idStr);

            bool hovered = false, held = false;
            var pressed = ImGuiAPI.ButtonBehavior(in rectStart, in rectEnd, id, ref hovered, ref held, false, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            var bg = (held && hovered) ? bgActiveColor : (hovered ? bgHoveredColor : bgColor);

            var drawList = ImGuiAPI.GetWindowDrawList();
            const float rounding = 4.0f;
            drawList.AddRectFilled(in rectStart, in rectEnd, bg, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in rectStart, in rectEnd, borderColor, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            var pos = rectStart + (size - label_size) * 0.5f;
            drawList.AddText(in pos, 0xFFFFFFFFu, label, null);

            return pressed;
        }
        public unsafe static bool ToolButton(string label, in Vector2 size_arg, uint hightLightColor, string idStr = null)
        {
            CalcButtonGeometry(label, in size_arg, out var label_size, out var rectStart, out var rectEnd, out var size);
            uint id;
            if (string.IsNullOrEmpty(idStr))
                id = ImGuiAPI.GetID("#Button" + label);
            else
                id = ImGuiAPI.GetID(idStr);

            bool hovered = false, held = false;
            var pressed = ImGuiAPI.ButtonBehavior(in rectStart, in rectEnd, id, ref hovered, ref held, false, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            var cfg = StyleConfig.Instance;
            var color = cfg.ToolButtonTextColor;
            var bgColor = cfg.ToolbarButtonBg;
            var borderColor = cfg.BorderColor;
            if (pressed || (held && hovered))
            {
                color = hightLightColor;
                bgColor = cfg.ToolbarButtonActiveBg;
                borderColor = hightLightColor;
            }
            else if (hovered)
            {
                color = hightLightColor;
                bgColor = cfg.ToolbarButtonHoveredBg;
                borderColor = cfg.BorderActiveColor;
            }

            var drawList = ImGuiAPI.GetWindowDrawList();
            drawList.AddRectFilled(in rectStart, in rectEnd, bgColor, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in rectStart, in rectEnd, borderColor, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            var pos = rectStart + (size - label_size) * 0.5f;
            drawList.AddText(in pos, color, label, null);

            return pressed;
        }
        public unsafe static bool ToolButton(
            string label, 
            in Vector2 size_arg, 
            uint textColor,
            uint textPressedColor,
            uint textHoveredColor,
            uint backgroundColor, 
            uint backgroundPressedColor, 
            uint backgroundHoveredColor,
            float backgroundRounding = 5,
            ImDrawFlags_ backgroundDrawFlags = ImDrawFlags_.ImDrawFlags_None,
            string idStr = null)
        {
            CalcButtonGeometry(label, in size_arg, out var label_size, out var rectStart, out var rectEnd, out var size);
            uint id;
            if (string.IsNullOrEmpty(idStr))
                id = ImGuiAPI.GetID("#Button" + label);
            else
                id = ImGuiAPI.GetID(idStr);

            bool hovered = false, held = false;
            var pressed = ImGuiAPI.ButtonBehavior(in rectStart, in rectEnd, id, ref hovered, ref held, false, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            var color = textColor;
            var bgColor = backgroundColor;
            if (pressed || (held && hovered))
            {
                color = textPressedColor;
                bgColor = backgroundPressedColor;
            }
            else if (hovered)
            {
                color = textHoveredColor;
                bgColor = backgroundHoveredColor;
            }

            var drawList = ImGuiAPI.GetWindowDrawList();
            var drawFlags = backgroundDrawFlags == ImDrawFlags_.ImDrawFlags_None
                ? ImDrawFlags_.ImDrawFlags_RoundCornersAll
                : backgroundDrawFlags;
            drawList.AddRectFilled(rectStart, rectEnd, bgColor, backgroundRounding, drawFlags);
            drawList.AddRect(rectStart, rectEnd, StyleConfig.Instance.BorderActiveColor, backgroundRounding, drawFlags, 1.0f);
            var pos = rectStart + (size - label_size) * 0.5f;
            drawList.AddText(in pos, color, label, null);

            return pressed;
        }
        public unsafe static bool ToggleButton(string label, in Vector2 size_arg, ref bool toggle, string idStr = null)
        {
            CalcButtonGeometry(label, in size_arg, out var label_size, out var rectStart, out var rectEnd, out var size);
            uint id;
            if (string.IsNullOrEmpty(idStr))
                id = ImGuiAPI.GetID("#Button" + label);
            else
                id = ImGuiAPI.GetID(idStr);

            bool hovered = false, held = false;
            var pressed = ImGuiAPI.ButtonBehavior(in rectStart, in rectEnd, id, ref hovered, ref held, false, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            if(pressed)
                toggle = !toggle;

            var cfg = StyleConfig.Instance;
            uint bgColor;
            uint borderColor;
            uint textColor;
            if (toggle)
            {
                bgColor = hovered ? cfg.ToggleActiveHoveredBg : cfg.ToggleActiveBg;
                borderColor = cfg.ToggleActiveBorder;
                textColor = 0xFFFFFFFFu;
            }
            else
            {
                bgColor = (held && hovered) ? cfg.ToolbarButtonActiveBg : (hovered ? cfg.ToolbarButtonHoveredBg : cfg.ToolbarButtonBg);
                borderColor = hovered ? cfg.BorderActiveColor : cfg.BorderColor;
                textColor = hovered ? cfg.ToolButtonTextColor_Hover : cfg.ToolButtonTextColor;
            }

            var drawList = ImGuiAPI.GetWindowDrawList();
            const float rounding = 4.0f;
            drawList.AddRectFilled(in rectStart, in rectEnd, bgColor, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in rectStart, in rectEnd, borderColor, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            var pos = rectStart + (size - label_size) * 0.5f;
            drawList.AddText(in pos, textColor, label, null);

            return pressed;
        }

        public unsafe static bool ToggleButton(string icon, string label, in Vector2 size_arg, ref bool toggle, string idStr = null)
        {
            var display = EditorIcons.WithIcon(icon, label);
            return ToggleButton(display, in size_arg, ref toggle, string.IsNullOrEmpty(idStr) ? ("#Toggle" + label) : idStr);
        }
    }
}
