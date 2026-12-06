using EngineNS.Graphics.Mesh;
using EngineNS.Graphics.Pipeline.Shader;
using EngineNS.NxRHI;
using System;

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    public class TtOutlineShading : Shader.TtGraphicsShadingEnv
    {
        public TtOutlineShading()
        {
            CodeName = RName.GetRName("shaders/ShadingEnv/Post/Outline.cginc", RName.ERNameType.Engine);

            this.UpdatePermutation().AddWaitTask();
        }
        public override NxRHI.EVertexStreamType[] GetNeedStreams()
        {
            return new NxRHI.EVertexStreamType[] { NxRHI.EVertexStreamType.VST_Position,
                NxRHI.EVertexStreamType.VST_UV,};
        }
        public override void OnDrawCall(NxRHI.ICommandList cmd, TtGraphicDraw drawcall, TtRenderPolicy policy, TtRenderMesh.TtAtom atom)
        {
            var node = drawcall.TagObject as TtOutlineNode;
            if (node == null)
                return;

            // Point sampling everywhere: any filtering would smear the edge test across
            // neighbouring pixels and make the outline width view-dependent.
            var index = drawcall.FindBinder("ColorBuffer");
            if (index.IsValidPointer)
            {
                var attachBuffer = node.GetAttachBuffer(node.ColorPinIn);
                if (attachBuffer != null)
                    drawcall.BindSRV(index, attachBuffer.Srv);
            }
            index = drawcall.FindBinder("Samp_ColorBuffer");
            if (index.IsValidPointer)
                drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.PointState);

            index = drawcall.FindBinder("DepthBuffer");
            if (index.IsValidPointer)
            {
                var attachBuffer = node.GetAttachBuffer(node.DepthPinIn);
                if (attachBuffer != null)
                    drawcall.BindSRV(index, attachBuffer.Srv);
            }
            index = drawcall.FindBinder("Samp_DepthBuffer");
            if (index.IsValidPointer)
                drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.PointState);

            index = drawcall.FindBinder("NormalBuffer");
            if (index.IsValidPointer)
            {
                var attachBuffer = node.GetAttachBuffer(node.NormalPinIn);
                if (attachBuffer != null)
                    drawcall.BindSRV(index, attachBuffer.Srv);
            }
            index = drawcall.FindBinder("Samp_NormalBuffer");
            if (index.IsValidPointer)
                drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.PointState);

            index = drawcall.FindBinder("FlagBuffer");
            if (index.IsValidPointer)
            {
                var attachBuffer = node.GetAttachBuffer(node.FlagPinIn);
                if (attachBuffer != null)
                    drawcall.BindSRV(index, attachBuffer.Srv);
            }
            index = drawcall.FindBinder("Samp_FlagBuffer");
            if (index.IsValidPointer)
                drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.PointState);

            index = drawcall.FindBinder("cbOutline");
            if (index.IsValidPointer)
            {
                drawcall.BindCBV(index, node.GetOrCreateOutlineCBuffer(index));
            }

            base.OnDrawCall(cmd, drawcall, policy, atom);
        }
    }
    [Bricks.CodeBuilder.ContextMenu("Outline", "Post\\Outline", Bricks.RenderPolicyEditor.TtPolicyGraph.RGDEditorKeyword)]
    [Rtti.Meta("", NameAlias = new string[] { "EngineNS.Graphics.Pipeline.Common.Post.UOutlineNode@EngineCore", "EngineNS.Graphics.Pipeline.Common.Post.UOutlineNode" })]
    public class TtOutlineNode : TAuxSceenSpaceNode<TtOutlineNode>
    {
        public TtRenderGraphPin ColorPinIn = TtRenderGraphPin.CreateInput("Color", NxRHI.EBufferType.BFT_SRV);
        public TtRenderGraphPin DepthPinIn = TtRenderGraphPin.CreateInput("Depth", NxRHI.EBufferType.BFT_SRV);
        public TtRenderGraphPin NormalPinIn = TtRenderGraphPin.CreateInput("Normal", NxRHI.EBufferType.BFT_SRV);
        public TtRenderGraphPin FlagPinIn = TtRenderGraphPin.CreateInput("Flag", NxRHI.EBufferType.BFT_SRV);
        public TtOutlineNode()
        {
            Name = "OutlineNode";

            mOutlineParams.SetDefault();
        }
        public override void InitNodePins()
        {
            AddInput(ColorPinIn);
            AddInput(DepthPinIn);
            AddInput(NormalPinIn);
            AddInput(FlagPinIn);

            base.InitNodePins();
        }
        public TtOutlineShading mBasePassShading;
        public override TtGraphicsShadingEnv GetPassShading(TtRenderMesh.TtAtom atom = null)
        {
            return mBasePassShading;
        }
        public override async Thread.Async.TtTask Initialize(TtRenderPolicy policy, string debugName)
        {
            await base.Initialize(policy, debugName);
            mBasePassShading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtOutlineShading>();
        }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 16)]
        internal struct FOutlineParams
        {
            public void SetDefault()
            {
                Color = new Vector4(0, 0, 0, 1);
                Thickness = 1.0f;
                DepthThreshold = 0.02f;
                NormalThreshold = 0.85f;
                OnlyToon = 1;
            }
            public Vector4 Color;
            public float Thickness;
            public float DepthThreshold;
            public float NormalThreshold;
            public int OnlyToon;
        }
        internal FOutlineParams mOutlineParams = new FOutlineParams();
        [System.ComponentModel.Category("Outline")]
        [Rtti.Meta("")]
        public Vector4 OutlineColor
        {
            get => mOutlineParams.Color;
            set => mOutlineParams.Color = value;
        }
        [System.ComponentModel.Category("Outline")]
        [Rtti.Meta("")]
        [EGui.Controls.PropertyGrid.TtValueRange(1, 8)]
        [EGui.Controls.PropertyGrid.TtValueChangeStep(0.1f)]
        public float Thickness
        {
            get => mOutlineParams.Thickness;
            set => mOutlineParams.Thickness = value;
        }
        [System.ComponentModel.Category("Outline")]
        [Rtti.Meta("")]
        [EGui.Controls.PropertyGrid.TtValueRange(0, 1)]
        [EGui.Controls.PropertyGrid.TtValueChangeStep(0.001f)]
        public float DepthThreshold
        {
            get => mOutlineParams.DepthThreshold;
            set => mOutlineParams.DepthThreshold = value;
        }
        [System.ComponentModel.Category("Outline")]
        [Rtti.Meta("")]
        [EGui.Controls.PropertyGrid.TtValueRange(-1, 1)]
        [EGui.Controls.PropertyGrid.TtValueChangeStep(0.01f)]
        public float NormalThreshold
        {
            get => mOutlineParams.NormalThreshold;
            set => mOutlineParams.NormalThreshold = value;
        }
        [System.ComponentModel.Category("Outline")]
        [Rtti.Meta("")]
        public bool OnlyToon
        {
            get => mOutlineParams.OnlyToon != 0;
            set => mOutlineParams.OnlyToon = value ? 1 : 0;
        }
        public NxRHI.TtCbView CBOutline;
        public NxRHI.TtCbView GetOrCreateOutlineCBuffer(FEffectBinder binder)
        {
            if (CBOutline == null)
            {
                CBOutline = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(binder);
                CBOutline.SetValue("OutlineParams", in mOutlineParams);
                CBOutline.MarkDirty();
                CBOutline.FlushDirty();
                return CBOutline;
            }
            CBOutline.SetValue("OutlineParams", in mOutlineParams);
            return CBOutline;
        }
        public override void BeforeTick(TtRenderPolicy policy)
        {
            var buffer = this.FindAttachBuffer(ColorPinIn);
            if (buffer != null)
            {
                if (ResultPinOut.Attachement.Format != buffer.BufferDesc.Format)
                {
                    this.CreateGBuffers(policy, buffer.BufferDesc.Format);
                    ResultPinOut.Attachement.Format = buffer.BufferDesc.Format;
                }
            }
        }
        public override void Dispose()
        {
            CoreSDK.DisposeObject(ref CBOutline);
            base.Dispose();
        }
    }
}
