using EngineNS.Editor.Forms;
using EngineNS.Graphics.Pipeline.Shader;
using EngineNS.NxRHI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;

namespace EngineNS.Editor.Forms
{
    public class TtSlateTextureViewerShading : Graphics.Pipeline.Shader.TtGraphicsShadingEnv
    {
        public TtPermutationItem IsTex3D
        {
            get;
            set;
        }
        public void SetIsTex3D(bool value)
        {
            IsTex3D.SetValue(value);
            UpdatePermutation().AddWaitTask();
        }
        public TtSlateTextureViewerShading()
        {
            CodeName = RName.GetRName("shaders/slate/Slate_TextureViewer.cginc", RName.ERNameType.Engine);

            this.BeginPermutaion();
            IsTex3D = this.PushPermutation<Graphics.Pipeline.Shader.EPermutation_Bool>("ENV_IS_TEX3D", (int)EPermutation_Bool.BitWidth);

            IsTex3D.SetValue((int)EPermutation_Bool.FalseValue);
            this.UpdatePermutation().AddWaitTask();
        }
        public override NxRHI.EVertexStreamType[] GetNeedStreams()
        {
            return new NxRHI.EVertexStreamType[] { NxRHI.EVertexStreamType.VST_Position,
                NxRHI.EVertexStreamType.VST_UV,};
        }
        public override EPixelShaderInput[] GetPSNeedInputs()
        {
            return new EPixelShaderInput[] {
                EPixelShaderInput.PST_Position,
                EPixelShaderInput.PST_UV,
                EPixelShaderInput.PST_Color,
            };
        }
    }

    public class TtSlateTextureCubeViewerShading : Graphics.Pipeline.Shader.TtGraphicsShadingEnv
    {
        public TtSlateTextureCubeViewerShading()
        {
            CodeName = RName.GetRName("shaders/slate/Slate_TextureCubeViewer.cginc", RName.ERNameType.Engine);
        }
        public override NxRHI.EVertexStreamType[] GetNeedStreams()
        {
            return new NxRHI.EVertexStreamType[] { NxRHI.EVertexStreamType.VST_Position,
                NxRHI.EVertexStreamType.VST_UV,};
        }
        public override EPixelShaderInput[] GetPSNeedInputs()
        {
            return new EPixelShaderInput[] {
                EPixelShaderInput.PST_Position,
                EPixelShaderInput.PST_UV,
                EPixelShaderInput.PST_Color,
            };
        }
    }


    public class TtTextureViewer : Editor.IAssetEditor, IRootForm
    {
        public RName AssetName 
        { 
            get
            {
                if (TextureSRV!=null && TextureSRV.AssetName!=null)
                    return TextureSRV.AssetName;
                return RName.GetRName("NoName", RName.ERNameType.Transient);
            }
            set
            {
                
            }
        }
        protected bool mVisible = true;
        public bool Visible { get => mVisible; set => mVisible = value; }
        public uint DockId { get; set; }
        ImGuiWindowClass mDockKeyClass;
        public ImGuiWindowClass DockKeyClass => mDockKeyClass;
        public ImGuiCond_ DockCond { get; set; } = ImGuiCond_.ImGuiCond_FirstUseEver;

        TtTextureViewerCmdParams CmdParameters;
        public Graphics.Pipeline.Shader.TtGraphicsEffect SlateEffect;
        public NxRHI.TtSrView TextureSRV;
        //public NxRHI.TtSrView ShowTextureSRV;
        /// <summary>.ntc 预览的底层纹理. SRV 不拥有纹理, 必须由编辑器自己持有并在 Dispose 里释放.</summary>
        public NxRHI.TtTexture NtcPreviewTexture;
        /// <summary>当前打开的 .ntc 资产, 仅 mIsNtcAsset 时非空.</summary>
        public Graphics.Pipeline.Common.Post.TtNtcAsset NtcAsset;
        /// <summary>true 表示 TextureSRV 是 .ntc 的 CPU 解码预览: 不能回写资产, 也不显示训练面板.</summary>
        bool mIsNtcAsset;
        public EGui.Controls.PropertyGrid.TtPropertyGrid TexturePropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        /// <summary>左侧 UV 叠层设置（选择 .vms 并把 UV/ExtraUV 画在纹理上）。</summary>
        public TtTextureViewerUvOverlaySettings UvOverlaySettings = new TtTextureViewerUvOverlaySettings();
        public EGui.Controls.PropertyGrid.TtPropertyGrid UvOverlayPropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        RName mOpenedAssetName;
        TtUvOverlayMeshData mUvOverlayData;
        RName mUvOverlayRequestedName;
        int mUvOverlayLoadVersion;
        bool mUvOverlayLoading;
        string mUvOverlayError;
        TtUvOverlayAtlasMeta mUvOverlayAtlasMeta;
        int[] mUvOverlayMatchedCells = Array.Empty<int>();
        const int MaxUvOverlayTriangles = TtTextureViewerUvOverlay.DefaultMaxDrawTriangles;

        #region 统一Undo/Redo(开门)
        // 控制门就是是否new出历史栈: 需回退旧流程时把mEditorHistory改为null即可
        public bool EnableUndoRedo => EditorHistory != null;
        public Infrastructure.TtEditorHistory EditorHistory => mEditorHistory;
        Infrastructure.TtEditorHistory mEditorHistory = new Infrastructure.TtEditorHistory();
        Infrastructure.TtEditorHistoryPanel mHistoryPanel = new Infrastructure.TtEditorHistoryPanel();
        #endregion

        ~TtTextureViewer()
        {
            Dispose();
        }
        public void Dispose()
        {
            TexturePropGrid.Target = null;
            TexturePropGrid.HistoryHost = null;
            NtcPropGrid.Target = null;
            NtcPropGrid.HistoryHost = null;
            NtcSettings.Owner = null;
            UvOverlayPropGrid.Target = null;
            UvOverlayPropGrid.HistoryHost = null;
            UvOverlaySettings.Owner = null;
            mOpenedAssetName = null;
            mUvOverlayData = null;
            mUvOverlayAtlasMeta = null;
            mUvOverlayMatchedCells = Array.Empty<int>();
            mEditorHistory?.Clear();
            if (TextureSRV != null)
            {
                TextureSRV.FreeTextureHandle();
                TextureSRV = null;
            }
            // SRV 不拥有纹理: .ntc 预览纹理只能在这里放
            if (NtcPreviewTexture != null)
            {
                CoreSDK.DisposeObject(ref NtcPreviewTexture);
            }
            NtcAsset = null;
            CoreSDK.DisposeObject(ref CmdParameters);
        }
        public async Thread.Async.TtTask<bool> Initialize()
        {
            NtcSettings.Owner = this;
            NtcPropGrid.PGName = "NTC Property Grid";
            NtcPropGrid.HostEditor = this;
            UvOverlaySettings.Owner = this;
            UvOverlayPropGrid.PGName = "UV Overlay Property Grid";
            UvOverlayPropGrid.HostEditor = this;
            var ret = await TexturePropGrid.Initialize();
            await NtcPropGrid.Initialize();
            await UvOverlayPropGrid.Initialize();
            return ret;
        }
        public IRootForm GetRootForm()
        {
            return this;
        }
        public TtGraphicsShadingEnv ShadingEnv;
        public float LoadingPercent { get; set; } = 1.0f;
        public string ProgressText { get; set; } = "Loading";
        public async Thread.Async.TtTask<bool> OpenEditor(TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            mSaveLayout = saveLayout;
            mOpenedAssetName = name;
            AssetName = name;
            // .ntc 没有可采样的显卡格式, 走 CPU 解码成一张普通纹理再复用查看器
            mIsNtcAsset = IO.TtFileManager.GetExtName(name.Name) == Graphics.Pipeline.Common.Post.TtNtcAsset.AssetExt;
            if (mIsNtcAsset)
            {
                TextureSRV = await LoadNtcPreview(name);
                if (TextureSRV == null)
                    return false;
                TexturePropGrid.Target = NtcAsset;
            }
            else
            {
                NtcAsset = null;
                TextureSRV = arg as TtSrView;
                if (TextureSRV == null)
                {
                    TextureSRV = await TtEngine.Instance.GfxDevice.TextureManager.GetOrNewTexture(name);
                    if (TextureSRV == null)
                        return false;
                }
                TexturePropGrid.Target = TextureSRV;
            }
            // NTC 生成要以源 .srv 为输入, 预览 .ntc 时没有源, 这块面板不该出现
            NtcPropGrid.Target = mIsNtcAsset ? null : NtcSettings;
            UvOverlayPropGrid.Target = UvOverlaySettings;
            mEditorHistory?.Clear();
            TexturePropGrid.HistoryHost = mEditorHistory;
            NtcPropGrid.HistoryHost = mEditorHistory;
            UvOverlayPropGrid.HistoryHost = mEditorHistory;
            ReloadUvOverlay();
            ImageSize.X = TextureSRV.Width;
            ImageSize.Y = TextureSRV.Height;
            if(Math.Min(ImageSize.X, ImageSize.Y) < 256)
            {
                ScaleFactor = (float)256 / Math.Min(ImageSize.X, ImageSize.Y);
                ScaleSpeed = 0.1f * ScaleFactor;
            }    

            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            if (TextureSRV.CubeFaces == 6)
            {
                ImageSize.X = ImageSize.X*4;
                ImageSize.Y = ImageSize.Y*3;
                ShadingEnv = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtSlateTextureCubeViewerShading>();
            }
            else
            {
                ShadingEnv = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtSlateTextureViewerShading>();
            }
            if (TextureSRV.GetTexture().Desc.Depth != 0)
            {
                var texShading = ShadingEnv as TtSlateTextureViewerShading;
                if (texShading != null)
                {
                    texShading.SetIsTex3D(true);
                }
            }
            else
            {
                var texShading = ShadingEnv as TtSlateTextureViewerShading;
                if (texShading != null)
                {
                    texShading.SetIsTex3D(false);
                }
            }
            SlateEffect = await TtEngine.Instance.GfxDevice.EffectManager.GetGraphicEffect(
                     ShadingEnv,
                     TtEngine.Instance.GfxDevice.MaterialManager.ScreenMaterial, new Graphics.Mesh.TtMdfStaticMesh());

            var iptDesc = new NxRHI.TtInputLayoutDesc();
            unsafe
            {
                iptDesc.mCoreObject.AddElement("POSITION", 0, EPixelFormat.PXF_R32G32_FLOAT, 0, 0, 0, 0);
                iptDesc.mCoreObject.AddElement("TEXCOORD", 0, EPixelFormat.PXF_R32G32_FLOAT, 0, (uint)sizeof(Vector2), 0, 0);
                iptDesc.mCoreObject.AddElement("COLOR", 0, EPixelFormat.PXF_R8G8B8A8_UNORM, 0, (uint)sizeof(Vector2) * 2, 0, 0);
                //iptDesc.SetShaderDesc(SlateEffect.GraphicsEffect);
            }
            iptDesc.mCoreObject.SetShaderDesc(SlateEffect.DescVS.mCoreObject);
            var InputLayout = rc.CreateInputLayout(iptDesc); //TtEngine.Instance.GfxDevice.InputLayoutManager.GetPipelineState(rc, iptDesc);
            SlateEffect.ShaderEffect.BindInputLayout(InputLayout);

            var cmdParams = EGui.TtImDrawCmdParameters.CreateInstance<TtTextureViewerCmdParams>();
            var cbBinder = SlateEffect.ShaderEffect.FindBinder("cbShadingEnv");
            cmdParams.CBuffer = rc.CreateCBV(cbBinder);
            cmdParams.Drawcall.BindShaderEffect(SlateEffect, SlateEffect.ShadingEnv);
            cmdParams.Drawcall.BindCBV(cbBinder.mCoreObject, cmdParams.CBuffer);
            cmdParams.Drawcall.BindSRV(TtNameTable.FontTexture, TextureSRV);
            cmdParams.Drawcall.BindSampler(TtNameTable.Samp_FontTexture, TtEngine.Instance.GfxDevice.SamplerStateManager.PointState);

            cmdParams.IsNormalMap = 0;
            if (TextureSRV.Format == EPixelFormat.PXF_BC5_UNORM || TextureSRV.Format == EPixelFormat.PXF_BC5_TYPELESS || TextureSRV.Format == EPixelFormat.PXF_BC5_SNORM)
                cmdParams.IsNormalMap = 1;

            cmdParams.TextureDepth = (int)TextureSRV.GetTexture().Desc.Depth;
            CmdParameters = cmdParams;

            
            return true;
        }
        /// <summary>
        /// .ntc 先在 CPU 上解成一张 R8G8B8A8 普通纹理, 之后的显示/缩放/RGB 拆分全部复用纹理查看器;
        /// 解码结果不进 TextureManager, 它是瞬态资源, 由本编辑器持有。
        /// </summary>
        private async Thread.Async.TtTask<NxRHI.TtSrView> LoadNtcPreview(RName name)
        {
            NtcAsset = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                return Graphics.Pipeline.Common.Post.TtNtcAsset.LoadAsset(name);
            }, Thread.Async.EAsyncTarget.AsyncIO);
            if (NtcAsset == null)
            {
                Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Error,
                    "[NTC] 加载失败: " + name.Name + ", " + Graphics.Pipeline.Common.Post.TtNtcAsset.LastLoadError);
                return null;
            }

            // 解码要读大块数组, 建纹理要碰 RHI, 只能在主线程串起来做
            var srv = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                try
                {
                    var rgba = Graphics.Pipeline.Common.Post.TtNtcCpuDecoder.DecodeRgba8(NtcAsset);
                    var result = Graphics.Pipeline.Common.Post.TtNtcCpuDecoder.CreateSrvFromRgba(
                        rgba, (int)NtcAsset.TexW, (int)NtcAsset.TexH, name, out var tex);
                    if (result != null)
                        NtcPreviewTexture = tex;
                    return result;
                }
                catch (Exception e)
                {
                    Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Error, "[NTC] 解码失败: " + e.Message);
                    return null;
                }
            }, Thread.Async.EAsyncTarget.Main);
            if (srv == null)
                return null;

            Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Info,
                $"[NTC] preview {name.Name} {NtcAsset.TexW}x{NtcAsset.TexH}x{NtcAsset.OutCh} " +
                $"levels=[{NtcAsset.LatentSummary}] hidden={NtcAsset.Hidden} bpp={NtcAsset.Bpp:F3}/ch");
            return srv;
        }
        public void OnCloseEditor()
        {
            Dispose();
        }
        bool mDockInitialized = false;
        protected void ResetDockspace(bool force = false)
        {
            var pos = ImGuiAPI.GetCursorPos();
            var id = ImGuiAPI.GetID(AssetName.Name + "_Dockspace");
            mDockKeyClass.ClassId = id;
            ImGuiAPI.DockSpace(id, Vector2.Zero, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_None, mDockKeyClass);
            if (mDockInitialized && !force)
                return;
            ImGuiAPI.DockBuilderRemoveNode(id);
            ImGuiAPI.DockBuilderAddNode(id, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_None);
            ImGuiAPI.DockBuilderSetNodePos(id, pos);
            ImGuiAPI.DockBuilderSetNodeSize(id, Vector2.One);
            mDockInitialized = true;

            var rightId = id;
            uint leftId = 0;
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Left, 0.2f, ref leftId, ref rightId);

            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Left", mDockKeyClass), leftId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("History", mDockKeyClass), leftId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("TextureView", mDockKeyClass), rightId);
            ImGuiAPI.DockBuilderFinish(id);
        }
        public Vector2 WindowSize = new Vector2(800, 600);
        public Vector2 ImageSize = new Vector2(512, 512);
        public float ScaleFactor = 1.0f;
        public float ScaleSpeed = 0.1f;
        public bool mSaveLayout = true;
        public unsafe void OnDraw()
        {
            if (Visible == false || TextureSRV == null)
                return;

            // 训练后的导入必须回到主线程做 (AssetMetaManager / xnd 不适合后台线程写)
            if (mNtcStage == ENtcStage.ImportPending)
                ImportNtcAsset();

            var pivot = new Vector2(0);
            ImGuiAPI.SetNextWindowSize(in WindowSize, ImGuiCond_.ImGuiCond_FirstUseEver);
            var result = EGui.UIProxy.DockProxy.BeginMainForm(GetWindowsName(), this, ImGuiWindowFlags_.ImGuiWindowFlags_None, 0, mSaveLayout);
            if (result)
            {
                DrawToolBar();
                ImGuiAPI.Separator();
            }
            ResetDockspace();
            EGui.UIProxy.DockProxy.EndMainForm(result);

            DrawLeft();
            DrawRight();
            if (mEditorHistory != null)
            {
                mHistoryPanel.OnDraw(in mDockKeyClass, "History", mEditorHistory);
            }
        }
        protected void DrawToolBar()
        {
            var drawList = ImGuiAPI.GetWindowDrawList();
            EGui.UIProxy.Toolbar.BeginToolbar(drawList);
            var btSize = Vector2.Zero;
            // .ntc 的 TextureSRV 是解码出的预览, 回写只会把 srv 写进 ntc 文件
            if (mIsNtcAsset == false && EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Save, TtLocalization.Tr("Save"), in btSize, false, "##TexViewSave"))
            {
                this.TextureSRV.SaveAssetTo(AssetName);
                mEditorHistory?.SetSavePoint();
            }
            ImGuiAPI.SameLine(0, -1);
            // mEditorHistory为null时按钮/快捷键均为空操作
            Infrastructure.EditorUndoUtils.DrawUndoRedoButtons(mEditorHistory);
            Infrastructure.EditorUndoUtils.HandleUndoShortcut(mEditorHistory);
            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
            ImGuiAPI.SameLine(0, -1);
            if (mIsNtcAsset == false && EGui.UIProxy.CustomButton.ToolButton("SaveOriginFile", in btSize))
            {
                TtSrView.SaveOriginImage(AssetName);
            }
            ImGuiAPI.SameLine(0, -1);
            if (mIsNtcAsset == false && EGui.UIProxy.CustomButton.ToolButton("OldSave", in btSize))
            {
                var imgType = NxRHI.TtSrView.GetOriginImageType(AssetName);

                switch (imgType)
                {
                    case EngineNS.Bricks.ImageDecoder.UImageType.PNG:
                        {
                            StbImageSharp.TtMemImage image = NxRHI.TtSrView.LoadOriginPng(AssetName);
                            using (var xnd = new IO.TtXndHolder("TtSrView", 0, 0))
                            {
                                NxRHI.TtSrView.CookTextureTo(AssetName, xnd.RootNode.mCoreObject, image, this.TextureSRV.PicDesc);
                                xnd.SaveXnd(AssetName.Address);
                            }
                        }
                        break;
                    case EngineNS.Bricks.ImageDecoder.UImageType.HDR:
                        {
                            StbImageSharp.ImageResultFloat imageFloat = new StbImageSharp.ImageResultFloat();
                            NxRHI.TtSrView.LoadOriginHdr(AssetName, ref imageFloat);
                            using (var xnd = new IO.TtXndHolder("TtSrView", 0, 0))
                            {
                                NxRHI.TtSrView.CookTextureTo(AssetName, xnd.RootNode.mCoreObject, imageFloat, this.TextureSRV.PicDesc);
                                xnd.SaveXnd(AssetName.Address);
                            }
                        }
                        break;
                    case EngineNS.Bricks.ImageDecoder.UImageType.EXR:
                        {
                            System.IO.Stream outStream = null;
                            var file = NxRHI.TtSrView.LoadOriginExr(AssetName, ref outStream);
                            using (var xnd = new IO.TtXndHolder("TtSrView", 0, 0))
                            {
                                NxRHI.TtSrView.SaveTexture(AssetName, xnd.RootNode.mCoreObject, file, this.TextureSRV.PicDesc);
                                xnd.SaveXnd(AssetName.Address);
                            }
                        }
                        break;
                }
            }
            ImGuiAPI.SameLine(0, -1);
            if (mIsNtcAsset == false && EGui.UIProxy.CustomButton.ToolButton("ToRawSource", in btSize))
            {
                ConvertToRawSourceFormat();
            }
            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToggleButton("R", in btSize, ref mShowR, "##TexShowR"))
            {
                CmdParameters.ColorMask.X = mShowR ? 1 : 0;
            }
            ImGuiAPI.SameLine(0, 4);
            if (EGui.UIProxy.CustomButton.ToggleButton("G", in btSize, ref mShowG, "##TexShowG"))
            {
                CmdParameters.ColorMask.Y = mShowG ? 1 : 0;
            }
            ImGuiAPI.SameLine(0, 4);
            if (EGui.UIProxy.CustomButton.ToggleButton("B", in btSize, ref mShowB, "##TexShowB"))
            {
                CmdParameters.ColorMask.Z = mShowB ? 1 : 0;
            }
            ImGuiAPI.SameLine(0, 4);
            if (EGui.UIProxy.CustomButton.ToggleButton("A", in btSize, ref mShowA, "##TexShowA"))
            {
                CmdParameters.ColorMask.W = mShowA ? 1 : 0;
            }
            if (CmdParameters != null)
            {
                EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
                ImGuiAPI.SameLine(0, 6);
                var barTop = EGui.UIProxy.Toolbar.RectMin.Y;
                var barH = EGui.UIProxy.Toolbar.RectMax.Y - barTop;
                var frameH = ImGuiAPI.GetFrameHeight();
                var centeredY = barTop + MathF.Max(0.0f, (barH - frameH) * 0.5f);
                var mipLblPos = new Vector2(ImGuiAPI.GetCursorScreenPos().X, centeredY);
                ImGuiAPI.SetCursorScreenPos(in mipLblPos);
                ImGuiAPI.AlignTextToFramePadding();
                ImGuiAPI.Text(TtLocalization.Tr("Mip:"));
                ImGuiAPI.SameLine(0, 4);
                var mipComboPos = new Vector2(ImGuiAPI.GetCursorScreenPos().X, centeredY);
                ImGuiAPI.SetCursorScreenPos(in mipComboPos);
                if (EGui.UIProxy.ComboBox.BeginCombo("##SelectMip", $"{CmdParameters.MipLevel}", 80))
                {
                    var desc = TextureSRV.GetTexture().Desc;
                    bool bSelected = true;
                    for (int i = 0; i< desc.MipLevels; i++)
                    {
                        if (ImGuiAPI.Selectable(TtLocalization.Format("{0}", i), ref bSelected, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, in Vector2.Zero))
                        {
                            CmdParameters.MipLevel = i;
                        }
                    }
                    EGui.UIProxy.ComboBox.EndCombo();
                }
            }
            if (CmdParameters.TextureDepth != 0)
            {
                ImGuiAPI.SameLine(0, 8);
                ImGuiAPI.Text(TtLocalization.Tr("Slice:"));
                ImGuiAPI.SameLine(0, 4);
                if (EGui.UIProxy.ComboBox.BeginCombo("##SelectSlice", $"{CmdParameters.Slice}", 80))
                {
                    var desc = TextureSRV.GetTexture().Desc;
                    bool bSelected = true;
                    for (int i = 0; i< desc.Depth; i++)
                    {
                        if (ImGuiAPI.Selectable(TtLocalization.Format("{0}", i), ref bSelected, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, in Vector2.Zero))
                        {
                            CmdParameters.Slice = i;
                        }
                    }
                    EGui.UIProxy.ComboBox.EndCombo();
                }
            }
            EGui.UIProxy.Toolbar.EndToolbar();
        }
        bool mShowR = true;
        bool mShowG = true;
        bool mShowB = true;
        bool mShowA = false;

        #region NTC 生成
        private enum ENtcStage { Idle, Running, ImportPending, Done, Failed }
        /// <summary>训练参数, 由属性网格直接编辑。</summary>
        public TtNtcGenSettings NtcSettings = new TtNtcGenSettings();
        /// <summary>只画 NTC 那组属性: 标签在左值在右, 不受面板宽度挤压。</summary>
        public EGui.Controls.PropertyGrid.TtPropertyGrid NtcPropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        private volatile ENtcStage mNtcStage = ENtcStage.Idle;
        private volatile string mNtcMessage = "";
        private string mNtcTempPng;
        private string mNtcTempBlob;
        #endregion

        /// <summary>
        /// Convert the current .srv asset to the new RawSource format.
        /// Reads the original image from the existing .srv (using LoadUncompressImage),
        /// then re-saves the .srv with only RawSource node + Desc, and triggers a cook.
        /// </summary>
        private void ConvertToRawSourceFormat()
        {
            var srv = TextureSRV;
            if (srv == null || srv.AssetName == null)
                return;

            var rn = srv.AssetName;
            var desc = srv.PicDesc;
            if (desc == null)
                return;

            bool isHdr = desc.IsHdr();
            bool success = false;

            using (var xnd = new IO.TtXndHolder("TtSrView", 0, 0))
            {
                if (isHdr)
                {
                    var imageFloat = srv.LoadUncompressImageHDR();
                    if (imageFloat != null)
                    {
                        NxRHI.TtTextureCookManager.SaveHdrToRawNode(xnd.RootNode.mCoreObject, imageFloat);
                        success = true;
                    }
                }
                else
                {
                    var ldrImage = srv.LoadUncompressImageLDR();
                    if (ldrImage != null)
                    {
                        NxRHI.TtTextureCookManager.SaveLdrToRawNode(xnd.RootNode.mCoreObject, ldrImage);
                        success = true;
                    }
                }

                if (success)
                {
                    NxRHI.TtTextureHelper.SaveDescToNode(xnd.RootNode.mCoreObject, desc);
                    xnd.SaveXnd(rn.Address);
                    TtEngine.Instance.SourceControlModule.AddFile(rn.Address);

                    // Trigger cook for current platform
                    NxRHI.TtTextureCookManager.Cook(rn);

                    Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Info,
                        $"Converted {rn} to RawSource format successfully.");
                }
                else
                {
                    Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Warning,
                        $"ConvertToRawSource({rn}): failed to load source image.");
                }
            }
        }

        #region NTC 生成
        internal RName GetNtcAssetName()
        {
            if (TextureSRV == null || TextureSRV.AssetName == null)
                return null;
            var srvName = TextureSRV.AssetName;
            // 不能用 GetPureName: 它只取最后一段文件名, 会把目录丢掉. RemoveExtName 保留全路径.
            var pure = IO.TtFileManager.RemoveExtName(srvName.Name);
            return RName.GetRName(pure + Graphics.Pipeline.Common.Post.TtNtcAsset.AssetExt, srvName.RNameType);
        }

        /// <summary>属性网格里 Status 行的内容: 训练阶段与错误信息都同步到这。</summary>
        internal string GetNtcStatusText()
        {
            if (mNtcStage == ENtcStage.Idle)
                return "";
            return mNtcMessage;
        }

        internal void StartNtcGenerate()
        {
            if (mNtcStage == ENtcStage.Running || mNtcStage == ENtcStage.ImportPending)
                return;
            var ntcName = GetNtcAssetName();
            if (ntcName == null)
            {
                mNtcMessage = "当前 srv 没有 AssetName";
                mNtcStage = ENtcStage.Failed;
                return;
            }
            // 先查环境再导 png: 没装 venv 时不该白跑一遍 GPU 回读
            if (GetNtcVenvPython() == null)
            {
                NtcFail("找不到 python 训练环境: " + GetNtcVenvDir() + ", " + NtcMissingEnvHint());
                return;
            }
            if (GetNtcScript() == null)
            {
                NtcFail("找不到 App/MachineLearning/NTC/train_ntc.py");
                return;
            }

            var cacheRoot = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Cache);
            var workDir = IO.TtFileManager.CombinePath(cacheRoot, "temp/ntc");
            IO.TtFileManager.SureDirectory(workDir);
            // 中间文件只用于跟 python 交换, 每次训练串行覆盖, 用文件名就够
            var pure = IO.TtFileManager.GetPureName(ntcName.Name);
            mNtcTempPng = IO.TtFileManager.CombinePath(workDir, pure + ".src.png");
            mNtcTempBlob = IO.TtFileManager.CombinePath(workDir, pure + ".train.ntc");

            try
            {
                ExportSrvToPng(mNtcTempPng);
            }
            catch (Exception e)
            {
                NtcFail("导出 srv 源图失败: " + e.Message);
                return;
            }

            mNtcStage = ENtcStage.Running;
            var png = mNtcTempPng;
            var blob = mNtcTempBlob;
            var size = NtcSettings.TexSize;
            var levels = NtcSettings.LatentLevels;
            var ch = NtcSettings.LatentCh;
            var hidden = NtcSettings.Hidden;
            var steps = NtcSettings.Steps;
            var batch = NtcSettings.Batch;
            // 实际尺寸只取决于 TexSize 规则与 srv 宽高: 先算出来写进状态, 否则 TexSize=0 配 4K 资产
            // 会默默训到一个多小时, 面板上看不出任何异常
            CalcTrainSize(TextureSRV != null ? TextureSRV.Width : 0,
                          TextureSRV != null ? TextureSRV.Height : 0, size, out var trainW, out var trainH);
            mNtcMessage = $"training {trainW}x{trainH} batch={batch}...";
            System.Threading.Tasks.Task.Run(() => RunNtcTraining(png, blob, size, levels, ch, hidden, steps, batch));
        }

        private void ExportSrvToPng(string path)
        {
            var img = TextureSRV.LoadUncompressImageLDR();
            if (img == null || img.Data == null)
                throw new InvalidOperationException("srv 里没有可用的源图像");
            StbImageWriteSharp.ColorComponents cc;
            switch (img.Comp)
            {
                case StbImageSharp.ColorComponents.Grey: cc = StbImageWriteSharp.ColorComponents.Grey; break;
                case StbImageSharp.ColorComponents.GreyAlpha: cc = StbImageWriteSharp.ColorComponents.GreyAlpha; break;
                case StbImageSharp.ColorComponents.RedGreenBlue: cc = StbImageWriteSharp.ColorComponents.RedGreenBlue; break;
                default: cc = StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha; break;
            }
            IO.TtFileManager.SureDirectory(IO.TtFileManager.GetParentPathName(path));
            using (var fs = System.IO.File.Create(path))
            {
                var writer = new StbImageWriteSharp.ImageWriter();
                writer.WritePng(img.Data, img.Width, img.Height, cc, fs);
            }
        }

        /// <summary>
        /// TexSize 与 srv 宽高换算成训练尺寸: 0 = 跟随 srv, N = 长边上限(等比缩小, 永不放大)。
        /// 与 train_ntc.py 的 resolve_target_size 同规则。
        /// </summary>
        internal static void CalcTrainSize(int srcW, int srcH, int texSize, out int w, out int h)
        {
            if (srcW <= 0 || srcH <= 0)
            {
                w = h = texSize > 0 ? texSize : 512;
                return;
            }
            if (texSize <= 0 || Math.Max(srcW, srcH) <= texSize)
            {
                w = srcW;
                h = srcH;
                return;
            }
            var scale = (double)texSize / Math.Max(srcW, srcH);
            w = Math.Max(1, (int)Math.Round(srcW * scale));
            h = Math.Max(1, (int)Math.Round(srcH * scale));
        }

        /// <summary>训练环境的 venv 固定在 cache 下(不入库), 由 BuildScript/setup_ml_python.ps1 安装。</summary>
        private static string GetNtcVenvDir()
        {
            var root = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource);
            return IO.TtFileManager.CombinePath(root, "cache/python/venv");
        }

        private static string GetNtcVenvPython()
        {
            var venv = GetNtcVenvDir();
            var exe = System.OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python3";
            var path = IO.TtFileManager.CombinePath(venv, exe);
            return System.IO.File.Exists(path) ? path : null;
        }

        private static string GetNtcScript()
        {
            var root = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource);
            var path = IO.TtFileManager.CombinePath(root, "App/MachineLearning/NTC/train_ntc.py");
            return System.IO.File.Exists(path) ? path : null;
        }

        /// <summary>环境缺失时统一提示入口, 免得用户只看到一句"训练异常"。</summary>
        private static string NtcMissingEnvHint()
        {
            return "先跑 BuildScript/setup_ml_python.ps1 安装训练环境";
        }

        private void RunNtcTraining(string png, string outBlob, int size, string levels, int ch, int hidden, int steps, int batch)
        {
            try
            {
                var python = GetNtcVenvPython();
                if (python == null)
                {
                    NtcFail("找不到 python: " + GetNtcVenvDir() + ", " + NtcMissingEnvHint());
                    return;
                }
                var script = GetNtcScript();
                if (script == null)
                {
                    NtcFail("找不到 App/MachineLearning/NTC/train_ntc.py");
                    return;
                }

                // 输入只有一张 srv, 输出通道数由它的分量数决定(RGB=3, 灰度=1);
                // 多通道材质集(9 通道)要同时给多张 --image, 目前没有对应的编辑器入口。
                var args = $"\"{script}\" --image \"{png}\" --out \"{outBlob}\"" +
                           $" --size {size} --latent-levels \"{levels}\" --latent-ch {ch}" +
                           $" --hidden {hidden} --steps {steps} --batch {batch}";
                // cwd 用源码根: train_ntc.py 里 resolve_path 遇到相对路径会按仓库根回退
                var root = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource);
                var psi = new System.Diagnostics.ProcessStartInfo(python, args)
                {
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var proc = System.Diagnostics.Process.Start(psi))
                {
                    // 两个流必须并发消费: 先读完 stdout 再读 stderr 会死锁(torch 的 stderr warning 能填满管道)
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    proc.WaitForExit();
                    var stdout = stdoutTask.GetAwaiter().GetResult();
                    var stderr = stderrTask.GetAwaiter().GetResult();
                    if (proc.ExitCode != 0)
                    {
                        NtcFail($"training exited {proc.ExitCode}: {NtcTail(stderr, 600)}");
                        return;
                    }
                    if (!System.IO.File.Exists(outBlob))
                    {
                        NtcFail("training 结束但没有产物: " + outBlob);
                        return;
                    }
                    Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Info,
                        "[NTC] train log tail: " + NtcTail(stdout, 800));
                }

                mNtcMessage = "importing...";
                mNtcStage = ENtcStage.ImportPending;
            }
            catch (Exception e)
            {
                NtcFail("training 异常: " + e.Message);
            }
        }

        private static string NtcTail(string text, int max)
        {
            if (string.IsNullOrEmpty(text))
                return "<empty>";
            return text.Length > max ? text.Substring(text.Length - max) : text;
        }

        private void NtcFail(string msg)
        {
            mNtcMessage = msg;
            mNtcStage = ENtcStage.Failed;
            Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Error, "[NTC] " + msg);
        }

        private void ImportNtcAsset()
        {
            mNtcStage = ENtcStage.Running;
            try
            {
                var ntcName = GetNtcAssetName();
                if (ntcName == null)
                {
                    NtcFail("srv 没有 AssetName, 无法算出 ntc 资产名");
                    return;
                }

                var bytes = System.IO.File.ReadAllBytes(mNtcTempBlob);
                var src = Graphics.Pipeline.Common.Post.TtNtcAsset.FromBlob(bytes);

                var asset = TtEngine.Instance.AssetMetaManager.NewAsset(ntcName, typeof(Graphics.Pipeline.Common.Post.TtNtcAsset))
                    as Graphics.Pipeline.Common.Post.TtNtcAsset;
                if (asset == null)
                    asset = Graphics.Pipeline.Common.Post.TtNtcAsset.LoadAsset(ntcName);
                if (asset == null)
                {
                    asset = new Graphics.Pipeline.Common.Post.TtNtcAsset();
                    asset.AssetName = ntcName;
                }

                // v2 的头是 15 个字段 + 级表, 逐个拷贝而不是整体替换: 资产实例可能是从磁盘加载的旧对象
                asset.FileVersion = src.FileVersion;
                asset.Flags = src.Flags;
                asset.TexW = src.TexW;
                asset.TexH = src.TexH;
                asset.OutCh = src.OutCh;
                asset.InCh = src.InCh;
                asset.KPadded = src.KPadded;
                asset.Hidden = src.Hidden;
                asset.LayerCount = src.LayerCount;
                asset.LevelCount = src.LevelCount;
                asset.LevelTableOff = src.LevelTableOff;
                asset.LatentOffset = src.LatentOffset;
                asset.LatentBytes = src.LatentBytes;
                asset.WeightOffset = src.WeightOffset;
                asset.WeightBytes = src.WeightBytes;
                asset.Desc = src.Desc;
                asset.Latent = src.Latent;
                asset.Weights = src.Weights;
                asset.LevelScales.Clear();
                asset.LevelScales.AddRange(src.LevelScales);
                asset.SaveAssetTo(ntcName);

                mNtcStage = ENtcStage.Done;
                mNtcMessage = $"done: {ntcName.Name} ({asset.Bpp:F3} bpp/ch)";
                Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Info,
                    $"[NTC] generated {ntcName} tex={asset.TexW}x{asset.TexH}x{asset.OutCh} " +
                    $"levels=[{asset.LatentSummary}] k={asset.KPadded} hidden={asset.Hidden} " +
                    $"latent={asset.LatentBytes}B w={asset.WeightBytes}B bpp={asset.Bpp:F3}/ch");
            }
            catch (Exception e)
            {
                NtcFail("导入失败: " + e.Message);
            }
        }
        #endregion

        bool mLeftShow = true;
        /// <summary>
        /// NTC 参数块。属性网格默认用 -1 高度填满父窗口, 直接叠两个会把纹理属性挤出可视区,
        /// 所以走 bKeepColums + AutoResizeY 让它只占自己内容的高度;
        /// 那条分支不 push 字体与间距, 这里手动补齐保持两块样式一致。
        /// </summary>
        private void DrawNtcPropBlock()
        {
            var style = EGui.UIProxy.StyleConfig.Instance;
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, in style.PGNormalFramePadding);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameBorderSize, style.PGNormalFrameBorderSize);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameRounding, style.PGNormalFrameRounding);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_ItemSpacing, in style.PGNormalItemSpacing);
            TtEngine.Instance.GfxDevice.SlateRenderer.PushFont((int)EGui.Slate.TtBaseRenderer.enFont.Font_15px);
            NtcPropGrid.OnDraw(false, false, true, ImGuiWindowFlags_.ImGuiWindowFlags_None, ImGuiChildFlags_.ImGuiChildFlags_AutoResizeY);
            ImGuiAPI.PopFont();
            ImGuiAPI.PopStyleVar(4);
        }

        #region UV Overlay
        private void DrawUvOverlayPropBlock()
        {
            if (UvOverlayPropGrid.Target == null)
                return;
            var style = EGui.UIProxy.StyleConfig.Instance;
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, in style.PGNormalFramePadding);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameBorderSize, style.PGNormalFrameBorderSize);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameRounding, style.PGNormalFrameRounding);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_ItemSpacing, in style.PGNormalItemSpacing);
            TtEngine.Instance.GfxDevice.SlateRenderer.PushFont((int)EGui.Slate.TtBaseRenderer.enFont.Font_15px);
            UvOverlayPropGrid.OnDraw(false, false, true, ImGuiWindowFlags_.ImGuiWindowFlags_None, ImGuiChildFlags_.ImGuiChildFlags_AutoResizeY);
            ImGuiAPI.PopFont();
            ImGuiAPI.PopStyleVar(4);
        }

        void UpdateUvOverlayState()
        {
            var wanted = UvOverlaySettings.MeshAsset;
            if (TtTextureViewerUvOverlay.IsSameRName(mUvOverlayRequestedName, wanted))
                return;
            mUvOverlayRequestedName = wanted;
            mUvOverlayLoadVersion++;
            mUvOverlayData = null;
            mUvOverlayError = null;
            mUvOverlayLoading = false;
            if (wanted == null)
                return;
            mUvOverlayLoading = true;
            LoadUvOverlayAsync(wanted, mUvOverlayLoadVersion).AddWaitTask();
        }

        public void ReloadUvOverlay()
        {
            mUvOverlayRequestedName = null;
            mUvOverlayLoadVersion++;
            mUvOverlayData = null;
            mUvOverlayError = null;
            mUvOverlayLoading = false;
            LoadUvOverlayAtlasMeta();
        }

        /// <summary>
        /// 若当前打开的是 lightmap atlas 资产（存在旁路 &lt;srv&gt;.atlas.json），解析其中每实例 cell 的 UV 仿射。
        /// 非 atlas 纹理会把 mUvOverlayAtlasMeta 置空，叠加行为回到 mesh UV 空间。
        /// </summary>
        void LoadUvOverlayAtlasMeta()
        {
            mUvOverlayAtlasMeta = null;
            mUvOverlayMatchedCells = Array.Empty<int>();
            var address = mOpenedAssetName != null && !string.IsNullOrEmpty(mOpenedAssetName.Address)
                ? mOpenedAssetName.Address
                : (TextureSRV != null && TextureSRV.AssetName != null ? TextureSRV.AssetName.Address : null);
            if (string.IsNullOrEmpty(address))
                return;
            var jsonPath = Bricks.Bake.BakerLightmapRuntimeAsset.GetAtlasJsonPath(address);
            if (string.IsNullOrEmpty(jsonPath) || !System.IO.File.Exists(jsonPath))
                return;
            try
            {
                mUvOverlayAtlasMeta = TtTextureViewerUvOverlay.ParseAtlasMeta(System.IO.File.ReadAllText(jsonPath));
            }
            catch (Exception e)
            {
                Profiler.Log.WriteException(e);
            }
            RefreshUvOverlayAtlasMatch();
        }

        void RefreshUvOverlayAtlasMatch()
        {
            if (mUvOverlayAtlasMeta == null || mUvOverlayData == null || !mUvOverlayData.HasExtraUVBounds)
            {
                mUvOverlayMatchedCells = Array.Empty<int>();
                return;
            }
            mUvOverlayMatchedCells = TtTextureViewerUvOverlay.MatchAtlasCells(mUvOverlayAtlasMeta, mUvOverlayData.ExtraUVMin, mUvOverlayData.ExtraUVMax);
        }

        async Thread.Async.TtTask LoadUvOverlayAsync(RName meshName, int version)
        {
            TtUvOverlayMeshData data = null;
            string error = null;
            try
            {
                data = await TtEngine.Instance.EventPoster.Post((Thread.Async.FPostEvent<TtUvOverlayMeshData>)((state) =>
                {
                    try
                    {
                        using (var xnd = IO.TtXndHolder.LoadXnd(meshName.Address))
                        {
                            if (xnd == null)
                                return null;
                            var provider = new Graphics.Mesh.TtMeshDataProvider();
                            try
                            {
                                if (!provider.mCoreObject.LoadFromMeshPrimitive(xnd.RootNode.mCoreObject, NxRHI.EVertexStreamType.VST_FullMask))
                                    return null;
                                return TtTextureViewerUvOverlay.Extract(provider);
                            }
                            finally
                            {
                                provider.Dispose();
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        Profiler.Log.WriteException(e);
                        return null;
                    }
                }), Thread.Async.EAsyncTarget.AsyncIO);
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            if (version != mUvOverlayLoadVersion)
                return;
            mUvOverlayLoading = false;
            mUvOverlayData = data;
            if (data == null && error == null)
                error = "load failed: " + meshName.Name;
            mUvOverlayError = error;
            RefreshUvOverlayAtlasMatch();
        }

        public string GetUvOverlayStatusText()
        {
            var wanted = UvOverlaySettings.MeshAsset;
            if (wanted == null)
                return "select a .vms asset";
            if (mUvOverlayLoading)
                return "loading " + wanted.Name + "...";
            if (!string.IsNullOrEmpty(mUvOverlayError))
                return mUvOverlayError;
            var data = mUvOverlayData;
            if (data == null)
                return "";
            var sb = new StringBuilder();
            sb.Append($"verts={data.VertexCount} tris={data.SourceTriangleCount}");
            if (data.HasUVStream)
                sb.Append($" | UV {TtTextureViewerUvOverlay.CalcDrawnTriangleCount(data.UVTriangleCount, MaxUvOverlayTriangles)}/{data.UVTriangleCount}");
            else
                sb.Append(" | UV missing");
            if (!data.HasExtraUVStream)
                return sb.Append(" | ExtraUV missing").ToString();
            bool useAtlas = UvOverlaySettings.UseAtlasExtraUV && mUvOverlayAtlasMeta != null;
            if (!useAtlas)
            {
                sb.Append($" | ExtraUV {TtTextureViewerUvOverlay.CalcDrawnTriangleCount(data.ExtraUVTriangleCount, MaxUvOverlayTriangles)}/{data.ExtraUVTriangleCount}");
                return sb.ToString();
            }
            var cellIndices = TtTextureViewerUvOverlay.ResolveAtlasCellIndices(mUvOverlayAtlasMeta, mUvOverlayMatchedCells, UvOverlaySettings.AtlasCellIndex);
            sb.Append($" | atlas cells={mUvOverlayAtlasMeta.Cells.Count} matched={mUvOverlayMatchedCells.Length}");
            if (mUvOverlayMatchedCells.Length > 0)
            {
                sb.Append(" [");
                int showCount = Math.Min(mUvOverlayMatchedCells.Length, 4);
                for (int i = 0; i < showCount; i++)
                {
                    if (i > 0)
                        sb.Append(", ");
                    int ci = mUvOverlayMatchedCells[i];
                    if (ci >= 0 && ci < mUvOverlayAtlasMeta.Cells.Count)
                        sb.Append(TtTextureViewerUvOverlay.FormatAtlasCellLabel(ci, mUvOverlayAtlasMeta.Cells[ci]));
                }
                if (mUvOverlayMatchedCells.Length > showCount)
                    sb.Append(", ...");
                sb.Append("]");
            }
            if (cellIndices.Length == 0)
                return sb.Append(" (no cell)").ToString();
            long drawn = TtTextureViewerUvOverlay.CalcAtlasDrawnTriangles(data.ExtraUVTriangleCount, cellIndices.Length, MaxUvOverlayTriangles);
            long total = TtTextureViewerUvOverlay.CalcAtlasTotalTriangles(data.ExtraUVTriangleCount, cellIndices.Length);
            var cellTag = UvOverlaySettings.AtlasCellIndex >= 0 ? UvOverlaySettings.AtlasCellIndex.ToString() : "all";
            sb.Append($" cell={cellTag} ExtraUV {drawn}/{total}");
            return sb.ToString();
        }

        private void DrawUvOverlay(ref ImDrawList drawlist, in Vector2 imgMin, in Vector2 imgMax)
        {
            var data = mUvOverlayData;
            if (data == null)
                return;
            var imgSize = imgMax - imgMin;
            if (imgSize.X <= 0 || imgSize.Y <= 0)
                return;
            float dpi = ImGuiAPI.GetWindowDpiScale();
            float thickness = dpi > 1.0f ? dpi : 1.0f;
            drawlist.PushClipRect(in imgMin, in imgMax, true);
            if (UvOverlaySettings.ShowUV && data.UVTriangles != null)
                DrawUvTriangleList(ref drawlist, data.UVTriangles, in imgMin, in imgSize, 0xC000FF00, thickness);
            if (UvOverlaySettings.ShowExtraUV && data.ExtraUVTriangles != null)
            {
                if (UvOverlaySettings.UseAtlasExtraUV && mUvOverlayAtlasMeta != null)
                {
                    var cellIndices = TtTextureViewerUvOverlay.ResolveAtlasCellIndices(mUvOverlayAtlasMeta, mUvOverlayMatchedCells, UvOverlaySettings.AtlasCellIndex);
                    if (cellIndices.Length > 0)
                    {
                        DrawAtlasUvTriangleList(ref drawlist, data.ExtraUVTriangles, cellIndices, in imgMin, in imgSize, thickness);
                        if (UvOverlaySettings.ShowAtlasCellRect)
                            DrawAtlasCellRects(ref drawlist, cellIndices, in imgMin, in imgSize);
                    }
                }
                else
                {
                    DrawUvTriangleList(ref drawlist, data.ExtraUVTriangles, in imgMin, in imgSize, 0xC000A0FF, thickness);
                }
            }
            drawlist.PopClipRect();
        }

        private void DrawAtlasUvTriangleList(ref ImDrawList drawlist, Vector2[] tris, int[] cellIndices, in Vector2 imgMin, in Vector2 imgSize, float thickness)
        {
            int triCount = tris.Length / 3;
            if (triCount <= 0 || cellIndices == null || cellIndices.Length == 0)
                return;
            var meta = mUvOverlayAtlasMeta;
            if (meta == null || meta.Cells == null)
                return;
            int stride = TtTextureViewerUvOverlay.CalcAtlasOverlayStride(triCount, cellIndices.Length, MaxUvOverlayTriangles);
            for (int ci = 0; ci < cellIndices.Length; ci++)
            {
                int cellIndex = cellIndices[ci];
                if (cellIndex < 0 || cellIndex >= meta.Cells.Count)
                    continue;
                var cell = meta.Cells[cellIndex];
                uint color = TtTextureViewerUvOverlay.GetAtlasCellColor(cellIndex, 0xC0);
                for (int t = 0; t < triCount; t += stride)
                {
                    int b = t * 3;
                    var uv0 = TtTextureViewerUvOverlay.TransformAtlasUv(tris[b], cell);
                    var uv1 = TtTextureViewerUvOverlay.TransformAtlasUv(tris[b + 1], cell);
                    var uv2 = TtTextureViewerUvOverlay.TransformAtlasUv(tris[b + 2], cell);
                    var p0 = TtTextureViewerUvOverlay.MapUvToScreen(in uv0, in imgMin, in imgSize);
                    var p1 = TtTextureViewerUvOverlay.MapUvToScreen(in uv1, in imgMin, in imgSize);
                    var p2 = TtTextureViewerUvOverlay.MapUvToScreen(in uv2, in imgMin, in imgSize);
                    drawlist.AddLine(in p0, in p1, color, thickness);
                    drawlist.AddLine(in p1, in p2, color, thickness);
                    drawlist.AddLine(in p2, in p0, color, thickness);
                }
            }
        }

        private void DrawAtlasCellRects(ref ImDrawList drawlist, int[] cellIndices, in Vector2 imgMin, in Vector2 imgSize)
        {
            var meta = mUvOverlayAtlasMeta;
            if (meta == null || meta.Cells == null || meta.Width == 0 || meta.Height == 0)
                return;
            TtEngine.Instance.GfxDevice.SlateRenderer.PushFont((int)EGui.Slate.TtBaseRenderer.enFont.Font_15px);
            try
            {
                for (int ci = 0; ci < cellIndices.Length; ci++)
                {
                    int cellIndex = cellIndices[ci];
                    if (cellIndex < 0 || cellIndex >= meta.Cells.Count)
                        continue;
                    var cell = meta.Cells[cellIndex];
                    var uvMin = new Vector2((float)cell.CellX / meta.Width, (float)cell.CellY / meta.Height);
                    var uvMax = new Vector2((float)(cell.CellX + cell.CellW) / meta.Width, (float)(cell.CellY + cell.CellH) / meta.Height);
                    var p0 = TtTextureViewerUvOverlay.MapUvToScreen(in uvMin, in imgMin, in imgSize);
                    var p1 = TtTextureViewerUvOverlay.MapUvToScreen(in uvMax, in imgMin, in imgSize);
                    uint color = TtTextureViewerUvOverlay.GetAtlasCellColor(cellIndex, 0xFF);
                    drawlist.AddRect(in p0, in p1, color, 0, ImDrawFlags_.ImDrawFlags_None, 0);
                    var label = TtTextureViewerUvOverlay.FormatAtlasCellLabel(cellIndex, cell);
                    if (!string.IsNullOrEmpty(label))
                    {
                        var textPos = new Vector2(p0.X + 4, p0.Y + 4);
                        drawlist.AddText(in textPos, color, label, null);
                    }
                }
            }
            finally
            {
                ImGuiAPI.PopFont();
            }
        }

        private static void DrawUvTriangleList(ref ImDrawList drawlist, Vector2[] tris, in Vector2 imgMin, in Vector2 imgSize, uint color, float thickness)
        {
            int triCount = tris.Length / 3;
            if (triCount <= 0)
                return;
            int stride = TtTextureViewerUvOverlay.CalcOverlaySampleStride(triCount, MaxUvOverlayTriangles);
            for (int t = 0; t < triCount; t += stride)
            {
                int b = t * 3;
                var p0 = TtTextureViewerUvOverlay.MapUvToScreen(in tris[b], in imgMin, in imgSize);
                var p1 = TtTextureViewerUvOverlay.MapUvToScreen(in tris[b + 1], in imgMin, in imgSize);
                var p2 = TtTextureViewerUvOverlay.MapUvToScreen(in tris[b + 2], in imgMin, in imgSize);
                drawlist.AddLine(in p0, in p1, color, thickness);
                drawlist.AddLine(in p1, in p2, color, thickness);
                drawlist.AddLine(in p2, in p0, color, thickness);
            }
        }
        #endregion

        protected unsafe void DrawLeft()
        {
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Left", ref mLeftShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                UpdateUvOverlayState();
                DrawUvOverlayPropBlock();
                // 参数区放最上面: 纹理属性展开后很长, 放下面会被挤到滚动区外
                // .ntc 预览没有源 srv, 不存在可训练的对象
                if (mIsNtcAsset == false)
                    DrawNtcPropBlock();
                TexturePropGrid.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        bool mTextureViewShow = true;
        protected unsafe void DrawRight()
        {
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "TextureView", ref mTextureViewShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                if (ImGuiAPI.IsWindowFocused(ImGuiFocusedFlags_.ImGuiFocusedFlags_ChildWindows))
                {
                    if (ImGuiAPI.GetIO().MouseWheel != 0)
                    {
                        ScaleFactor += ImGuiAPI.GetIO().MouseWheel * ScaleSpeed;

                        if (ScaleFactor <= 0.1f)
                            ScaleFactor = 0.1f;
                        if (ScaleFactor >= 256.0f)
                            ScaleFactor = 256.0f;
                    }
                }
                var pos = ImGuiAPI.GetWindowPos();
                var drawlist = new ImDrawList(ImGuiAPI.GetWindowDrawList());
                var uv1 = new Vector2(0, 0);
                var uv2 = new Vector2(1, 1);
                var min1 = ImGuiAPI.GetWindowContentRegionMin();
                var max1 = min1 + ImageSize * ScaleFactor;

                min1 = min1 + pos;
                max1 = max1 + pos;

                if (CmdParameters != null)
                {
                    ImTextureRef imTextureRef = new ImTextureRef();
                    imTextureRef.m__TexID = (ulong)CmdParameters.GetHandle();
                    drawlist.AddImage(imTextureRef, in min1, in max1, in uv1, in uv2, 0xFFFFFFFF);
                }
                // 叠加网格 UV 线框（绿色=UV，橙色=ExtraUV），先画在图像之上再用边框收口
                DrawUvOverlay(ref drawlist, in min1, in max1);
                //drawlist.AddImage(TextureSRV.GetTextureHandle().ToPointer(), in min1, in max1, in uv1, in uv2, 0xFFFFFFFF);
                drawlist.AddRect(in min1, in max1, 0xFF00FF00, 0, ImDrawFlags_.ImDrawFlags_None, 0);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        public void OnEvent(in Bricks.Input.Event e)
        {

        }

        public string GetWindowsName()
        {
            if (TextureSRV.AssetName!=null)
                return TextureSRV.AssetName.Name;
            return "NoName";
        }
    }

    public class TtTextureViewerCmdParams : EGui.TtImDrawCmdParameters
    {
        public NxRHI.TtCbView CBuffer;
        public Vector4i ColorMask = new Vector4i(1,1,1,0);
        public int IsNormalMap = 0;
        public int MipLevel = 0;
        public int Slice = 0;
        public int TextureDepth = 1;
        public override void OnDraw(in Matrix mvp)
        {
            CBuffer.SetValue("ProjectionMatrix", in mvp);
            CBuffer.SetValue("ColorMask", in ColorMask);
            CBuffer.SetValue("IsNormalMap", in IsNormalMap);
            CBuffer.SetValue("MipLevel", MipLevel);
            CBuffer.SetValue("Slice", Slice);
            CBuffer.SetValue("TextureDepth", TextureDepth);
        }
    }
}

namespace EngineNS.Editor.Forms
{
    /// <summary>
    /// NTC 生成参数。做成属性是为了走属性网格: 标签在左值在右,
    /// 不像手工 InputInt 那样被窄面板的输入框挤掉。
    /// </summary>
    public class TtNtcGenSettings
    {
        /// <summary>宿主编辑器, 自身不显示。</summary>
        [System.ComponentModel.Browsable(false)]
        public TtTextureViewer Owner = null;

        int mTexSize = 512;
        string mLatentLevels = "4,8,16,32";
        int mLatentCh = 4;
        int mHidden = 64;
        int mSteps = 8000;
        int mBatch = 16384;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public string Output
        {
            get
            {
                var name = Owner != null ? Owner.GetNtcAssetName() : null;
                return name != null ? name.Name : "<no srv>";
            }
        }

        /// <summary>
        /// 训练分辨率。0 = 跟随 srv 原始宽高; >0 = 长边上限。
        /// 非方形贴图按长宽比等比缩小(永不放大、不裁切), 否则训练只盖到中间方块而运行期
        /// 按全 UV 采样, 产物会拉伸失真。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public int TexSize
        {
            get => mTexSize;
            set => mTexSize = Math.Max(0, value);
        }

        /// <summary>
        /// latent 金字塔的降采样倍率, 从小到大用逗号分隔。
        /// 多级是本格式的主要收益来源: 单级 latent 要同时承担高频与低频, 实测 5 万步仍饱和;
        /// 加上 8/16/32 三级后码率只涨不到 5%, PSNR 提升 3 dB 以上。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public string LatentLevels
        {
            get => mLatentLevels;
            set => mLatentLevels = string.IsNullOrWhiteSpace(value) ? "4" : value.Trim();
        }

        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public int LatentCh
        {
            get => mLatentCh;
            // 每级通道数 x 级数 不能超过 matmul 的 K 对齐宽度(16)
            set => mLatentCh = Math.Clamp(value, 1, 16);
        }

        /// <summary>隐藏层宽度, 必须是 16 的倍数(matmul 对齐)。</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public int Hidden
        {
            get => mHidden;
            set => mHidden = Math.Clamp((value + 8) / 16 * 16, 16, 256);
        }

        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public int Steps
        {
            get => mSteps;
            set => mSteps = Math.Max(1, value);
        }

        /// <summary>
        /// 每步随机采样的像素数。训练耗时几乎完全由 batch x steps 决定, 与 TexSize 弱相关
        /// (实测 512² 100 步: batch 32768 = 12s, 16384 = 6s); 代价是同等步数下高频细节收敛稍慢。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public int Batch
        {
            get => mBatch;
            set => mBatch = Math.Clamp(value, 256, 262144);
        }

        /// <summary>预估每通道 bpp(含 decoder 权重)。以单张 srv 为前提(outCh=3), 训练完成后以资产头为准。</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public float Bpp
        {
            get
            {
                GetEstimateSize(out var w, out var h);
                return EstimateBpp(w, h, mLatentLevels, mLatentCh, mHidden, 3);
            }
        }

        /// <summary>训练尺寸的估算入口, 规则见 TtTextureViewer.CalcTrainSize。</summary>
        private void GetEstimateSize(out int w, out int h)
        {
            var srv = Owner != null ? Owner.TextureSRV : null;
            TtTextureViewer.CalcTrainSize(srv != null ? srv.Width : 0,
                                         srv != null ? srv.Height : 0, mTexSize, out w, out h);
        }

        private static float EstimateBpp(int texW, int texH, string levelsText, int ch, int hidden, int outCh)
        {
            var levels = new System.Collections.Generic.List<int>();
            foreach (var part in levelsText.Split(','))
            {
                if (int.TryParse(part.Trim(), out var v) && v >= 1)
                    levels.Add(v);
            }
            if (levels.Count == 0)
                levels.Add(4);

            long latentBytes = 0;
            foreach (var s in levels)
            {
                int lw = Math.Max(1, texW / s);
                int lh = Math.Max(1, texH / s);
                long blocks = (long)((lw + 3) / 4) * ((lh + 3) / 4);
                latentBytes += blocks * ch * 8;      // BC4: 8 字节/块/通道
            }

            int kPad = Math.Max(16, (ch * levels.Count + 15) / 16 * 16);
            int outPad = Math.Max(16, (outCh + 15) / 16 * 16);
            int Align(int v) => (v + 127) / 128 * 128;
            int w2 = Align(kPad * hidden * 2);
            int w3 = Align(w2 + hidden * hidden * 2);
            int b1 = Align(w3 + hidden * outPad * 2);
            int b2 = Align(b1 + hidden * 2);
            int b3 = Align(b2 + hidden * 2);
            long weightBytes = Align(b3 + outPad * 2);

            if (texW <= 0 || texH <= 0 || outCh <= 0)
                return 0;
            long bits = (latentBytes + weightBytes) * 8;
            return (float)(bits / (double)((long)texW * texH * outCh));
        }

        /// <summary>训练阶段与错误信息。</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public string Status => Owner != null ? Owner.GetNtcStatusText() : "";

        [TtNtcGenButton(ButtonText = "Generate NTC")]
        [System.ComponentModel.Category("NTC")]
        public bool Generate
        {
            get => false;
            set { }
        }
    }

    public class TtNtcGenButton : EGui.Controls.PropertyGrid.TtButtonAttribute
    {
        protected override void OnButtonClick(in EditorInfo info)
        {
            var settings = info.ObjectInstance as TtNtcGenSettings;
            settings?.Owner?.StartNtcGenerate();
        }
    }
}

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    /// <summary>NTC 资产本身只存 latent + 权重, 显示时 CPU 解成普通纹理, 所以直接复用纹理查看器。</summary>
    [Editor.TtAssetEditor(EditorType = typeof(Editor.Forms.TtTextureViewer))]
    public partial class TtNtcAsset
    {
    }
}

namespace EngineNS.NxRHI
{
    [Editor.TtAssetEditor(EditorType = typeof(Editor.Forms.TtTextureViewer))]
    public partial class TtSrView
    {
        public class TtViewTexture : EGui.Controls.PropertyGrid.TtButtonAttribute
        {
            protected override void OnButtonClick(in EditorInfo info)
            {
                if (info.ObjectInstance.GetType().GetInterface("IList")!=null)
                {
                    var lst = info.ObjectInstance as System.Collections.IList;
                    foreach (var i in lst)
                    {
                        var node = i as TtSrView;
                        if (node!=null)
                        {
                            Editor.TtAssetEditorManager.TryOpenEditor(typeof(TtTextureViewer), node.AssetName, node, true).AddWaitTask();
                        }
                    }
                }
                else
                {
                    var node = info.ObjectInstance as TtSrView;
                    if (node!=null)
                    {
                        Editor.TtAssetEditorManager.TryOpenEditor(typeof(TtTextureViewer), node.AssetName, node, true).AddWaitTask();
                    }
                }
            }
        }
        [TtViewTexture(ButtonText = "ViewTexture")]
        [System.ComponentModel.Category("Editor")]
        public bool ViewTexture
        {
            get
            {
                return false;
            }
            set
            {

            }
        }
    }
}
