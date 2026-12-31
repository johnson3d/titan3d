using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace EngineNS.EGui.UIProxy
{
    public enum ETitanThemePreset
    {
        StudioDark,
        GraphiteDark,
        TitanSlateDark,
    }

    [Rtti.Meta("")]
    public class StyleConfig
    {
        public static StyleConfig Instance { get; } = new StyleConfig();

        public UInt32 TransparentColor = 0x000000FF;

        /// <summary>
        /// Converts standard 0xRRGGBB hex and optional alpha to ImGui ABGR (0xAABBGGRR).
        /// </summary>
        public static UInt32 Rgb(uint hexRgb, byte alpha = 255)
        {
            uint r = (hexRgb >> 16) & 0xFF;
            uint g = (hexRgb >> 8) & 0xFF;
            uint b = hexRgb & 0xFF;
            return ((uint)alpha << 24) | (b << 16) | (g << 8) | r;
        }

        public static UInt32 Rgba(byte r, byte g, byte b, byte a = 255)
        {
            return ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
        }

        public static Vector4 ToColor4(UInt32 abgr)
        {
            const float inv = 1.0f / 255.0f;
            return new Vector4(
                (abgr & 0xFF) * inv,
                ((abgr >> 8) & 0xFF) * inv,
                ((abgr >> 16) & 0xFF) * inv,
                ((abgr >> 24) & 0xFF) * inv);
        }

        public void PushPopupStyle()
        {
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_PopupBg, PopupColor);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Border, BorderColor);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Header, MenuHeaderColor);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderHovered, PopupHoverColor);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderActive, MenuHeaderActiveColor);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_WindowPadding, in PopupWindowsPadding);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_ItemSpacing, in PopupItemSpacing);
        }

        public void PopPopupStyle()
        {
            ImGuiAPI.PopStyleVar(2);
            ImGuiAPI.PopStyleColor(5);
        }

        public void PushPanelChildStyle(UInt32 background)
        {
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_ChildBg, background);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Border, BorderColor);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_ChildRounding, 4.0f);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_ItemSpacing, in ItemSpacing);
        }

        public void PopPanelChildStyle()
        {
            ImGuiAPI.PopStyleVar(2);
            ImGuiAPI.PopStyleColor(2);
        }

        ETitanThemePreset mThemePreset = ETitanThemePreset.StudioDark;
        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public ETitanThemePreset ThemePreset
        {
            get => mThemePreset;
            set
            {
                if (mThemePreset == value)
                    return;
                ApplyPreset(value);
                ResetStyle();
            }
        }

        public void CycleThemePreset()
        {
            var next = mThemePreset switch
            {
                ETitanThemePreset.StudioDark => ETitanThemePreset.GraphiteDark,
                ETitanThemePreset.GraphiteDark => ETitanThemePreset.TitanSlateDark,
                _ => ETitanThemePreset.StudioDark,
            };
            ApplyPreset(next);
            ResetStyle();
        }

        // Studio Dark default tokens (neutral dark charcoal hierarchy, disciplined semantic accents).
        // Colors are stored in ImGui ABGR order (use Rgb(0xRRGGBB) helper for clarity).
        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AccentColor = Rgb(0x1668B8);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AccentHoveredColor = Rgb(0x2B82D9);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AccentActiveColor = Rgb(0x0E5296);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AccentSubtleBg = Rgb(0x163554);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 BorderColor = Rgb(0x2B2B2B);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 BorderActiveColor = Rgb(0x454545);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 FrameBackground = Rgb(0x252525);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 FrameBackgroundHovered = Rgb(0x303030);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 FrameBackgroundActive = Rgb(0x3A3A3A);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TableRowColor = Rgb(0x181818);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TableRowAltColor = Rgb(0x1C1C1C);

        // Common
        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 ItemSpacing = new Vector2(7, 5);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 WindowBackground = Rgb(0x111111);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PanelBackground = Rgb(0x181818);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 SecondPanelBackground = Rgb(0x141414);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 StatusBarBackground = Rgb(0x141414);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ViewportHudBg = Rgba(20, 20, 20, 220);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ViewportHudBorder = Rgba(64, 64, 64, 225);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PanelFramePadding = new Vector2(8, 5);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGNormalItemSpacing = new Vector2(0, 3);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 GridColor = Rgb(0x2F2F2F);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 SeparatorColor = Rgb(0x2B2B2B);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 WindowsPadding = new Vector2(6, 6);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PopupColor = Rgb(0x1F1F1F);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PopupWindowsPadding = new Vector2(8, 7);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PopupItemSpacing = new Vector2(6, 4);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float PopupBordersize = 1.0f;

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PopupHoverColor = Rgb(0x2E2E2E);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TextColor = Rgb(0xDCDCDC);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TextSecondaryColor = Rgb(0x989898);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TextHoveredColor = 0xFFFFFFFF;

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TextSelectedColor = 0xFFFFFFFF;

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TextDisableColor = Rgb(0x6E6E6E);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ItemHightlightHoveredColor = Rgb(0x333333);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 WarningStringColor = Rgb(0xE0B044);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ErrorStringColor = Rgb(0xE55858);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PassStringColor = Rgb(0x52B86A);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 LinkStringColor = Rgb(0x58A6FF);

        [System.ComponentModel.Category("Common")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 FolderIconColor = Rgb(0xD9A243);

        // Menu
        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 NamedMenuSeparatorColor = Rgb(0x7A7A7A);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public float NamedMenuSeparatorThickness = 1.0f;// new Vector4(0.42f, 0.42f, 0.42f, 1.00f);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 MenuHeaderColor = Rgb(0x262626);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 MenuHeaderHoveredColor = Rgb(0x313131);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 MenuHeaderActiveColor = Rgb(0x184F86);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 MenuBG = Rgb(0x1D1D1D);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 WindowPadding = new Vector2(0, 0);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 MenuPadding = new Vector2(32, 7);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 TopMenuWindowPadding = new Vector2(4, 5);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 TopMenuFramePadding = new Vector2(8, 5);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 TopMenuItemSpacing = new Vector2(8, 6);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 MenuItemFramePadding = new Vector2(8, 5);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 MenuItemSpacing = new Vector2(8, 5);

        [System.ComponentModel.Category("Menu")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float MenuItemIndent = 12;

        // Tab
        [System.ComponentModel.Category("Tab")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 MainTabFramePadding = new Vector2(10, 6);

        // Toolbar
        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float ToolbarButtonIconTextSpacing = 6;

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarButtonTextColor = Rgb(0xCCCCCC);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarButtonTextColor_Hover = 0xFFFFFFFF;

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarButtonTextColor_Press = 0xFFFFFFFF;

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarButtonTextColor_Disable = Rgb(0x747474);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float ToolbarHeight = 36;

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarBG = Rgb(0x1E1E1E);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarButtonBg = Rgb(0x272727);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarButtonHoveredBg = Rgb(0x323232);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolbarButtonActiveBg = Rgb(0x3D3D3D);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToggleActiveBg = Rgb(0x13538F);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToggleActiveHoveredBg = Rgb(0x1C68B0);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToggleActiveBorder = Rgb(0x348CE0);

        [System.ComponentModel.Category("Toolbar")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float ToolbarSeparatorThickness = 1;

        // Content Browser
        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserFolderBg = Rgb(0x151515);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserAssetPaneBg = Rgb(0x131313);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 ContentBrowserFolderItemSpacing = new Vector2(4, 5);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 ContentBrowserFolderFramePadding = new Vector2(5, 5);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float ContentBrowserFolderIconSize = 18.0f;

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float ContentBrowserFolderIconIndent = 5.0f;

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float ContentBrowserFolderTextSpacing = 5.0f;

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserAssetTileBg = Rgb(0x1E1E1E);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserAssetTileHoveredBg = Rgb(0x272727);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserAssetTileSelectedBg = Rgb(0x143A5E);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserAssetTileBorder = Rgb(0x2D2D2D);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserAssetTileSelectedBorder = Rgb(0x348CE0);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserStatusBg = Rgb(0x232323);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ContentBrowserStatusBorder = Rgb(0x343434);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 ContentBrowserChipPadding = new Vector2(8, 3);

        [System.ComponentModel.Category("ContentBrowser")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float ContentBrowserTileRounding = 6.0f;

        // Asset Editor
        [System.ComponentModel.Category("AssetEditor")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AssetEditorActiveBorder = Rgb(0x2B82D9);

        [System.ComponentModel.Category("AssetEditor")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AssetEditorInactiveBorder = Rgb(0x2B2B2B);

        [System.ComponentModel.Category("AssetEditor")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AssetEditorProgressBg = Rgb(0x222222);

        [System.ComponentModel.Category("AssetEditor")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 AssetEditorProgressFill = Rgb(0x52B86A);

        // Button
        [System.ComponentModel.Category("Button")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolButtonTextColor = Rgb(0xD0D0D0);

        [System.ComponentModel.Category("Button")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolButtonTextColor_Hover = 0xFFFFFFFF;

        [System.ComponentModel.Category("Button")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 ToolButtonTextColor_Press = Rgb(0x58A6FF);

        // PropertyGrid
        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGWindowPadding = new Vector2(6, 6);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGNormalFramePadding = new Vector2(6, 5);


        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGCheckboxFramePadding = new Vector2(2, 2);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGItemHoveredColor = Rgb(0x232323);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGInputFramePadding = new Vector2(8, 5);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGCategoryBG = Rgb(0x212121);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGCategoryPadding = new Vector2(8, 6);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float PGNormalFrameBorderSize = 1.0f;

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float PGNormalFrameRounding = 4.0f;

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGSearchBoxFramePadding = new Vector2(28, 5);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGSearchBoxFocusBorderColor = Rgb(0x2B82D9);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGSearchBoxInfoTextColor = Rgb(0x747474);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGHeadColor = Rgb(0x1E1E1E);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGCellBorderInnerColor = Rgb(0x262626);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGCellBorderOutterColor = Rgb(0x2B2B2B);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGCellPadding = new Vector2(8, 5);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public Vector2 PGColorBoxSize = new Vector2(34, 18);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float PGColorBoxRound = 3.0f;

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        public float PGItemBorderThickness = 3.0f;

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGItemBorderNormalColor = Rgb(0x2C2C2C);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGItemBorderHoveredColor = Rgb(0x4A4A4A);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGCreateButtonBGColor = Rgb(0x246B43);
        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGCreateButtonBGHoverColor = Rgb(0x2D8453);
        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGCreateButtonBGActiveColor = Rgb(0x1C5535);

        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGDeleteButtonBGColor = Rgb(0x9E3535);
        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGDeleteButtonBGHoverColor = Rgb(0xBA4141);
        [System.ComponentModel.Category("PropertyGrid")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 PGDeleteButtonBGActiveColor = Rgb(0x822A2A);

        [System.ComponentModel.Category("TreeView")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TVHeader = Rgb(0x154473);
        [System.ComponentModel.Category("TreeView")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TVHeaderHovered = Rgb(0x282828);
        [System.ComponentModel.Category("TreeView")]
        [Controls.PropertyGrid.TtShowInPropertyGrid]
        [Controls.PropertyGrid.TtByte4ToColor4PickerEditor(IsABGR = true)]
        public UInt32 TVHeaderActive = Rgb(0x19538C);

        public void ApplyPreset(ETitanThemePreset preset)
        {
            mThemePreset = preset;
            switch (preset)
            {
                case ETitanThemePreset.GraphiteDark:
                    AccentColor = Rgb(0x2B7DE9);
                    AccentHoveredColor = Rgb(0x4794F5);
                    AccentActiveColor = Rgb(0x1D62BD);
                    AccentSubtleBg = Rgb(0x1B314C);
                    WindowBackground = Rgb(0x16171A);
                    PanelBackground = Rgb(0x1E2024);
                    SecondPanelBackground = Rgb(0x191B1E);
                    StatusBarBackground = Rgb(0x18191D);
                    ToolbarBG = Rgb(0x24262B);
                    MenuBG = Rgb(0x23252A);
                    PopupColor = Rgb(0x25282E);
                    FrameBackground = Rgb(0x2B2E35);
                    FrameBackgroundHovered = Rgb(0x363A43);
                    FrameBackgroundActive = Rgb(0x424752);
                    BorderColor = Rgb(0x32353D);
                    BorderActiveColor = Rgb(0x4C515E);
                    SeparatorColor = Rgb(0x30333B);
                    GridColor = Rgb(0x353942);
                    TableRowColor = Rgb(0x1E2024);
                    TableRowAltColor = Rgb(0x22252A);
                    TextColor = Rgb(0xE2E5EB);
                    TextSecondaryColor = Rgb(0x9BA2AE);
                    TextDisableColor = Rgb(0x6C727F);
                    MenuHeaderColor = Rgb(0x2B2E35);
                    MenuHeaderHoveredColor = Rgb(0x363A43);
                    MenuHeaderActiveColor = Rgb(0x21528C);
                    PopupHoverColor = Rgb(0x353942);
                    ToolbarButtonBg = Rgb(0x2D3038);
                    ToolbarButtonHoveredBg = Rgb(0x383C46);
                    ToolbarButtonActiveBg = Rgb(0x434854);
                    ToggleActiveBg = Rgb(0x1F5CA8);
                    ToggleActiveHoveredBg = Rgb(0x2970C7);
                    ToggleActiveBorder = Rgb(0x4D94EB);
                    ContentBrowserFolderBg = Rgb(0x1A1C20);
                    ContentBrowserAssetPaneBg = Rgb(0x17191D);
                    ContentBrowserAssetTileBg = Rgb(0x23262C);
                    ContentBrowserAssetTileHoveredBg = Rgb(0x2C3038);
                    ContentBrowserAssetTileSelectedBg = Rgb(0x1B3E66);
                    ContentBrowserAssetTileBorder = Rgb(0x333740);
                    ContentBrowserAssetTileSelectedBorder = Rgb(0x4794F5);
                    ContentBrowserStatusBg = Rgb(0x292C33);
                    ContentBrowserStatusBorder = Rgb(0x3B404A);
                    AssetEditorActiveBorder = Rgb(0x4794F5);
                    AssetEditorInactiveBorder = Rgb(0x32353D);
                    PGItemHoveredColor = Rgb(0x292C33);
                    PGCategoryBG = Rgb(0x262930);
                    PGHeadColor = Rgb(0x23262C);
                    PGCellBorderInnerColor = Rgb(0x2D3038);
                    PGCellBorderOutterColor = Rgb(0x32353D);
                    PGItemBorderNormalColor = Rgb(0x333740);
                    PGItemBorderHoveredColor = Rgb(0x4F5563);
                    PGSearchBoxFocusBorderColor = Rgb(0x4794F5);
                    TVHeader = Rgb(0x1B4678);
                    TVHeaderHovered = Rgb(0x2E323A);
                    TVHeaderActive = Rgb(0x215591);
                    break;

                case ETitanThemePreset.TitanSlateDark:
                    AccentColor = 0xFFCEA34F;
                    AccentHoveredColor = 0xFFE2BD6C;
                    AccentActiveColor = 0xFFB8882F;
                    AccentSubtleBg = 0xFF392E22;
                    WindowBackground = 0xFF15110F;
                    PanelBackground = 0xFF221C18;
                    SecondPanelBackground = 0xFF1B1511;
                    StatusBarBackground = 0xFF181310;
                    ToolbarBG = 0xFF1F1914;
                    MenuBG = 0xFF211A15;
                    PopupColor = 0xFF211A15;
                    FrameBackground = 0xFF261F18;
                    FrameBackgroundHovered = 0xFF332A20;
                    FrameBackgroundActive = 0xFF433627;
                    BorderColor = 0xFF332920;
                    BorderActiveColor = 0xFF76624A;
                    SeparatorColor = 0xFF30261F;
                    GridColor = 0xFF40332A;
                    TableRowColor = 0xFF17130F;
                    TableRowAltColor = 0xFF1D1812;
                    TextColor = 0xFFE8DED6;
                    TextSecondaryColor = 0xFFB0A398;
                    TextDisableColor = 0xFF998A7F;
                    MenuHeaderColor = 0xFF2D251D;
                    MenuHeaderHoveredColor = 0xFF3A3025;
                    MenuHeaderActiveColor = 0xFF4A3B2B;
                    PopupHoverColor = 0xFF332A20;
                    ToolbarButtonBg = 0xFF282019;
                    ToolbarButtonHoveredBg = 0xFF352B21;
                    ToolbarButtonActiveBg = 0xFF45382B;
                    ToggleActiveBg = 0xFF785B2A;
                    ToggleActiveHoveredBg = 0xFF947034;
                    ToggleActiveBorder = 0xFFE2BD6C;
                    ContentBrowserFolderBg = 0xFF19130F;
                    ContentBrowserAssetPaneBg = 0xFF16110D;
                    ContentBrowserAssetTileBg = 0xFF211A15;
                    ContentBrowserAssetTileHoveredBg = 0xFF2C241B;
                    ContentBrowserAssetTileSelectedBg = 0xFF392E22;
                    ContentBrowserAssetTileBorder = 0xFF30261F;
                    ContentBrowserAssetTileSelectedBorder = 0xFFE2BD6C;
                    ContentBrowserStatusBg = 0xFF211A15;
                    ContentBrowserStatusBorder = 0xFF3E3226;
                    AssetEditorActiveBorder = 0xFFE2BD6C;
                    AssetEditorInactiveBorder = 0xFF30261F;
                    PGItemHoveredColor = 0xFF2E251D;
                    PGCategoryBG = 0xFF261F18;
                    PGHeadColor = 0xFF211A15;
                    PGCellBorderInnerColor = 0xFF30261F;
                    PGCellBorderOutterColor = 0xFF30261F;
                    PGItemBorderNormalColor = 0xFF30261F;
                    PGItemBorderHoveredColor = 0xFF76624A;
                    PGSearchBoxFocusBorderColor = 0xFFE2BD6C;
                    TVHeader = 0xFF2D251D;
                    TVHeaderHovered = 0xFF3A3025;
                    TVHeaderActive = 0xFF4A3B2B;
                    break;

                case ETitanThemePreset.StudioDark:
                default:
                    AccentColor = Rgb(0x1668B8);
                    AccentHoveredColor = Rgb(0x2B82D9);
                    AccentActiveColor = Rgb(0x0E5296);
                    AccentSubtleBg = Rgb(0x163554);
                    WindowBackground = Rgb(0x111111);
                    PanelBackground = Rgb(0x181818);
                    SecondPanelBackground = Rgb(0x141414);
                    StatusBarBackground = Rgb(0x141414);
                    ToolbarBG = Rgb(0x1E1E1E);
                    MenuBG = Rgb(0x1D1D1D);
                    PopupColor = Rgb(0x1F1F1F);
                    FrameBackground = Rgb(0x252525);
                    FrameBackgroundHovered = Rgb(0x303030);
                    FrameBackgroundActive = Rgb(0x3A3A3A);
                    BorderColor = Rgb(0x2B2B2B);
                    BorderActiveColor = Rgb(0x454545);
                    SeparatorColor = Rgb(0x2B2B2B);
                    GridColor = Rgb(0x2F2F2F);
                    TableRowColor = Rgb(0x181818);
                    TableRowAltColor = Rgb(0x1C1C1C);
                    TextColor = Rgb(0xDCDCDC);
                    TextSecondaryColor = Rgb(0x989898);
                    TextDisableColor = Rgb(0x6E6E6E);
                    MenuHeaderColor = Rgb(0x262626);
                    MenuHeaderHoveredColor = Rgb(0x313131);
                    MenuHeaderActiveColor = Rgb(0x184F86);
                    PopupHoverColor = Rgb(0x2E2E2E);
                    ToolbarButtonBg = Rgb(0x272727);
                    ToolbarButtonHoveredBg = Rgb(0x323232);
                    ToolbarButtonActiveBg = Rgb(0x3D3D3D);
                    ToggleActiveBg = Rgb(0x13538F);
                    ToggleActiveHoveredBg = Rgb(0x1C68B0);
                    ToggleActiveBorder = Rgb(0x348CE0);
                    ContentBrowserFolderBg = Rgb(0x151515);
                    ContentBrowserAssetPaneBg = Rgb(0x131313);
                    ContentBrowserAssetTileBg = Rgb(0x1E1E1E);
                    ContentBrowserAssetTileHoveredBg = Rgb(0x272727);
                    ContentBrowserAssetTileSelectedBg = Rgb(0x143A5E);
                    ContentBrowserAssetTileBorder = Rgb(0x2D2D2D);
                    ContentBrowserAssetTileSelectedBorder = Rgb(0x348CE0);
                    ContentBrowserStatusBg = Rgb(0x232323);
                    ContentBrowserStatusBorder = Rgb(0x343434);
                    AssetEditorActiveBorder = Rgb(0x2B82D9);
                    AssetEditorInactiveBorder = Rgb(0x2B2B2B);
                    PGItemHoveredColor = Rgb(0x232323);
                    PGCategoryBG = Rgb(0x212121);
                    PGHeadColor = Rgb(0x1E1E1E);
                    PGCellBorderInnerColor = Rgb(0x262626);
                    PGCellBorderOutterColor = Rgb(0x2B2B2B);
                    PGItemBorderNormalColor = Rgb(0x2C2C2C);
                    PGItemBorderHoveredColor = Rgb(0x4A4A4A);
                    PGSearchBoxFocusBorderColor = Rgb(0x2B82D9);
                    TVHeader = Rgb(0x154473);
                    TVHeaderHovered = Rgb(0x282828);
                    TVHeaderActive = Rgb(0x19538C);
                    break;
            }
        }

        public unsafe void ResetStyle()
        {
            var style = ImGuiAPI.GetStyle();
            var colors = style->Colors;

            colors[(int)ImGuiCol_.ImGuiCol_Text] = ToColor4(TextColor);
            colors[(int)ImGuiCol_.ImGuiCol_TextDisabled] = ToColor4(TextDisableColor);
            colors[(int)ImGuiCol_.ImGuiCol_WindowBg] = ToColor4(WindowBackground);
            colors[(int)ImGuiCol_.ImGuiCol_ChildBg] = ToColor4(PanelBackground);
            colors[(int)ImGuiCol_.ImGuiCol_PopupBg] = ToColor4(PopupColor);
            colors[(int)ImGuiCol_.ImGuiCol_Border] = ToColor4(BorderColor);
            colors[(int)ImGuiCol_.ImGuiCol_BorderShadow] = new Vector4(0, 0, 0, 0);
            colors[(int)ImGuiCol_.ImGuiCol_FrameBg] = ToColor4(FrameBackground);
            colors[(int)ImGuiCol_.ImGuiCol_FrameBgHovered] = ToColor4(FrameBackgroundHovered);
            colors[(int)ImGuiCol_.ImGuiCol_FrameBgActive] = ToColor4(FrameBackgroundActive);
            colors[(int)ImGuiCol_.ImGuiCol_TitleBg] = ToColor4(WindowBackground);
            colors[(int)ImGuiCol_.ImGuiCol_TitleBgActive] = ToColor4(ToolbarBG);
            colors[(int)ImGuiCol_.ImGuiCol_TitleBgCollapsed] = ToColor4(WindowBackground);
            colors[(int)ImGuiCol_.ImGuiCol_MenuBarBg] = ToColor4(MenuBG);
            colors[(int)ImGuiCol_.ImGuiCol_ScrollbarBg] = ToColor4(WindowBackground);
            colors[(int)ImGuiCol_.ImGuiCol_ScrollbarGrab] = ToColor4(FrameBackgroundHovered);
            colors[(int)ImGuiCol_.ImGuiCol_ScrollbarGrabHovered] = ToColor4(BorderActiveColor);
            colors[(int)ImGuiCol_.ImGuiCol_ScrollbarGrabActive] = ToColor4(AccentColor);
            colors[(int)ImGuiCol_.ImGuiCol_CheckMark] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_SliderGrab] = ToColor4(AccentColor);
            colors[(int)ImGuiCol_.ImGuiCol_SliderGrabActive] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_Button] = ToColor4(FrameBackground);
            colors[(int)ImGuiCol_.ImGuiCol_ButtonHovered] = ToColor4(FrameBackgroundHovered);
            colors[(int)ImGuiCol_.ImGuiCol_ButtonActive] = ToColor4(FrameBackgroundActive);
            colors[(int)ImGuiCol_.ImGuiCol_Header] = ToColor4(MenuHeaderColor);
            colors[(int)ImGuiCol_.ImGuiCol_HeaderHovered] = ToColor4(MenuHeaderHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_HeaderActive] = ToColor4(MenuHeaderActiveColor);
            colors[(int)ImGuiCol_.ImGuiCol_Separator] = ToColor4(SeparatorColor);
            colors[(int)ImGuiCol_.ImGuiCol_SeparatorHovered] = ToColor4(BorderActiveColor);
            colors[(int)ImGuiCol_.ImGuiCol_SeparatorActive] = ToColor4(AccentColor);
            colors[(int)ImGuiCol_.ImGuiCol_ResizeGrip] = ToColor4(BorderColor);
            colors[(int)ImGuiCol_.ImGuiCol_ResizeGripHovered] = ToColor4(AccentColor);
            colors[(int)ImGuiCol_.ImGuiCol_ResizeGripActive] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_Tab] = ToColor4(WindowBackground);
            colors[(int)ImGuiCol_.ImGuiCol_TabHovered] = ToColor4(MenuHeaderHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_TabActive] = ToColor4(ToolbarBG);
            colors[(int)ImGuiCol_.ImGuiCol_TabSelectedOverline] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_TabUnfocused] = ToColor4(WindowBackground);
            colors[(int)ImGuiCol_.ImGuiCol_TabUnfocusedActive] = ToColor4(PanelBackground);
            colors[(int)ImGuiCol_.ImGuiCol_TabDimmedSelectedOverline] = ToColor4(BorderActiveColor);
            colors[(int)ImGuiCol_.ImGuiCol_DockingPreview] = ToColor4(AccentColor);
            colors[(int)ImGuiCol_.ImGuiCol_DockingEmptyBg] = ToColor4(WindowBackground);
            colors[(int)ImGuiCol_.ImGuiCol_PlotLines] = ToColor4(AccentColor);
            colors[(int)ImGuiCol_.ImGuiCol_PlotLinesHovered] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_PlotHistogram] = ToColor4(PassStringColor);
            colors[(int)ImGuiCol_.ImGuiCol_PlotHistogramHovered] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_TableHeaderBg] = ToColor4(PGHeadColor);
            colors[(int)ImGuiCol_.ImGuiCol_TableBorderStrong] = ToColor4(BorderColor);
            colors[(int)ImGuiCol_.ImGuiCol_TableBorderLight] = ToColor4(SeparatorColor);
            colors[(int)ImGuiCol_.ImGuiCol_TableRowBg] = ToColor4(TableRowColor);
            colors[(int)ImGuiCol_.ImGuiCol_TableRowBgAlt] = ToColor4(TableRowAltColor);
            colors[(int)ImGuiCol_.ImGuiCol_TextSelectedBg] = ToColor4(AccentActiveColor);
            colors[(int)ImGuiCol_.ImGuiCol_DragDropTarget] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_NavHighlight] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_NavWindowingHighlight] = ToColor4(AccentHoveredColor);
            colors[(int)ImGuiCol_.ImGuiCol_NavWindowingDimBg] = new Vector4(0.05f, 0.07f, 0.09f, 0.70f);
            colors[(int)ImGuiCol_.ImGuiCol_ModalWindowDimBg] = new Vector4(0.02f, 0.03f, 0.04f, 0.72f);

            style->Alpha = 1.0f;
            style->WindowPadding = WindowsPadding;
            style->WindowRounding = 5.0f;
            style->WindowBorderSize = 1.0f;
            style->WindowMinSize = new Vector2(32, 32);
            style->WindowTitleAlign = new Vector2(0, 0.5f);
            style->WindowMenuButtonPosition = ImGuiDir.ImGuiDir_None;
            style->ChildRounding = 4.0f;
            style->ChildBorderSize = 1.0f;
            style->PopupRounding = 6.0f;
            style->PopupBorderSize = PopupBordersize;
            style->FramePadding = new Vector2(8.0f, 4.5f);
            style->FrameRounding = 4.0f;
            style->FrameBorderSize = 1.0f;
            style->ItemSpacing = ItemSpacing;
            style->ItemInnerSpacing = new Vector2(6.0f, 4.0f);
            style->CellPadding = new Vector2(6.0f, 4.0f);
            style->TouchExtraPadding = new Vector2(0, 0);
            style->IndentSpacing = 18.0f;
            style->ColumnsMinSpacing = 8.0f;
            style->ScrollbarSize = 10.0f;
            style->ScrollbarRounding = 6.0f;
            style->GrabMinSize = 10.0f;
            style->GrabRounding = 4.0f;
            style->TabRounding = 4.0f;
            style->TabBorderSize = 0.0f;
            style->TabBarBorderSize = 1.0f;
            style->TabBarOverlineSize = 2.0f;
            style->ColorButtonPosition = ImGuiDir.ImGuiDir_Right;
            style->ButtonTextAlign = new Vector2(0.5f, 0.5f);
            style->SelectableTextAlign = new Vector2(0.0f, 0.0f);
            style->DisplayWindowPadding = new Vector2(16.0f, 16.0f);
            style->DisplaySafeAreaPadding = new Vector2(4.0f, 4.0f);
            style->MouseCursorScale = 1.0f;
            style->AntiAliasedLines = true;
            style->AntiAliasedFill = true;
            style->CurveTessellationTol = 1.25f;
        }
    }
}
