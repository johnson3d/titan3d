using System;
using System.Collections.Generic;
using EngineNS;

namespace EngineNS.Bricks.NodeGraph
{
    public class UNodeGraphStyles
    {
        public static UNodeGraphStyles DefaultStyles = new UNodeGraphStyles();
        public UNodeGraphStyles()
        {
            PinInStyle.Image.TextureName = RName.GetRName(PinConnectedVarImg, RName.ERNameType.Engine);
            PinInStyle.Image.Size = new Vector2(15, 11);
            PinInStyle.DisconnectImage.TextureName = RName.GetRName(PinDisconnectedVarImg, RName.ERNameType.Engine);
            PinInStyle.DisconnectImage.Size = new Vector2(15, 11);

            PinOutStyle.Image.TextureName = RName.GetRName(PinConnectedVarImg, RName.ERNameType.Engine);
            PinOutStyle.Image.Size = new Vector2(15, 11);
            PinOutStyle.DisconnectImage.TextureName = RName.GetRName(PinDisconnectedVarImg, RName.ERNameType.Engine);
            PinOutStyle.DisconnectImage.Size = new Vector2(15, 11);
            TtEngine.Instance.RegFinalCleanupAction(()=>
            {
                UNodeGraphStyles.DefaultStyles = null;
            });
        }
        public enum EFlowMode
        {
            Horizon,
            Vertical,
        }
        public EFlowMode FlowMode { get; set; } = EFlowMode.Horizon;
        public class PinStyle
        {
            public EGui.TtUVAnim Image { get; set; } = new EGui.TtUVAnim();
            public EGui.TtUVAnim DisconnectImage { get; set; } = new EGui.TtUVAnim();
            public float Offset { get; set; } = 3;
            public float TextOffset { get; set; } = 3;
        }
        public PinStyle PinInStyle { get; set; } = new PinStyle();
        public PinStyle PinOutStyle { get; set; } = new PinStyle();
        public float PinSpacing { get; set; } = 5;
        public float PinPadding { get; set; } = 8;
        public Vector2 IconOffset { get; set; } = new Vector2(2, 2);
        public float MinSpaceInOut { get; set; } = 20.0f;
        public UInt32 TitleTextColor { get; set; } = 0xFFFFFFFF;
        public UInt32 TitleTextDarkColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0xB8B8B8);
        public UInt32 TitleTextErrorColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0xE55858);
        public float TitleTextOffset { get; set; } = 5;
        public Vector2 TitlePadding = new Vector2(8, 6);
        public UInt32 PinTextColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0xDCDCDC);
        public UInt32 SelectedColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0x348CE0);
        public UInt32 LinkerColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0x4EA1F3);
        public UInt32 PreOrderLinkerColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0x3B7EC2);
        public float LinkerThinkness { get; set; } = 2.5f;
        public float LinkerMinDelta { get; set; } = 50;
        public float LinkerMaxDelta { get; set; } = 700;
        public UInt32 HighLightColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0x58A6FF);
        public float BezierPixelPerSegement { get; set; } = 10.0f;

        public UInt32 DefaultTitleColor = EGui.UIProxy.StyleConfig.Rgb(0x2B5B84);
        public UInt32 DefaultPinColor = EGui.UIProxy.StyleConfig.Rgb(0x6BA37C);
        public UInt32 ValuePinColor = EGui.UIProxy.StyleConfig.Rgb(0x52B86A);
        public UInt32 VectorPinColor = EGui.UIProxy.StyleConfig.Rgb(0xE0B044);
        public UInt32 ValueTitleColor = EGui.UIProxy.StyleConfig.Rgb(0x2C5E3F);
        public UInt32 EndingTitleColor = EGui.UIProxy.StyleConfig.Rgb(0x244A6E);
        public UInt32 FuncTitleColor = EGui.UIProxy.StyleConfig.Rgb(0x2A527A);
        public UInt32 VectorTitleColor = EGui.UIProxy.StyleConfig.Rgb(0x6E5322);

        public UInt32 GridStep = 16;
        public UInt32 GridNormalLineColor = EGui.UIProxy.StyleConfig.Rgb(0x1D1D1D);
        public UInt32 GridSplitLineColor = EGui.UIProxy.StyleConfig.Rgb(0x292929);
        public UInt32 GridBackgroundColor = EGui.UIProxy.StyleConfig.Rgb(0x141414);

        public string NodeBodyImg = "uestyle/graph/regularnode_body.srv";
        public string NodeTitleImg = "uestyle/graph/regularnode_title_gloss.srv";
        public string NodeColorSpillImg = "uestyle/graph/regularnode_color_spill.srv";
        public string NodeTitleHighlightImg = "uestyle/graph/regularnode_title_highlight.srv";
        public string NodeShadowImg = "uestyle/graph/regularnode_shadow.srv";
        public string NodeShadowSelectedImg = "uestyle/graph/regularnode_shadow_selected.srv";
        public string PinConnectedVarImg = "uestyle/graph/pin_connected_vara.srv";
        public string PinDisconnectedVarImg = "uestyle/graph/pin_disconnected_vara.srv";
        public string PinConnectedExecImg = "uestyle/graph/execpin_connected.srv";
        public string PinDisconnectedExecImg = "uestyle/graph/execpin_disconnected.srv";
        public string PinHoverCueImg = "uestyle/graph/pin_hover_cue.srv";
        public string BreakpointNodeImg = "uestyle/graph/ip_breakpoint.srv";
        public string AnimationFinalPosePin = "uestyle/graph/animationnode_result.srv";
        public string AnimationPosePinConnected = "uestyle/graph/posepin_connected_15x28.srv";
        public string AnimationPosePinDisConnected = "uestyle/graph/posepin_disconnected_15x28.srv";

    }
}
