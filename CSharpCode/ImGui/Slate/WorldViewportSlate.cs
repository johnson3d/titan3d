using System;
using System.Collections.Generic;
using EngineNS.Editor.Forms;
using EngineNS.GamePlay.Scene;
using EngineNS.Graphics.Pipeline;

namespace EngineNS.EGui.Slate
{
    public class TtWorldViewportSlate : Graphics.Pipeline.TtViewportSlate
    {
        public NxRHI.TtRenderPass SwapChainPassDesc;

        protected GamePlay.TtAxis mAxis;
        public GamePlay.TtAxis Axis
        {
            get => mAxis;
        }

        public Graphics.Pipeline.ICameraController CameraController { get; set; }
        static TtWorldViewportSlate()
        {
            TtEngine.Instance.InteractiveModeManager.RegisterMode<TtWorldViewportSlate, TtWorldViewportInteractiveMode>();
        }
        public TtWorldViewportSlate()
        {
            CameraController = new Editor.Controller.EditorCameraController();
        }
        public override void Dispose()
        {
            PresentWindow?.UnregEventProcessor(this);
            World?.Dispose();
            World = null;
            RenderPolicy?.Dispose();
            RenderPolicy = null;

            base.Dispose();
        }
        public async Thread.Async.TtTask<bool> Initialize()
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }
        public async Thread.Async.TtTask<bool> Initialize_Default(Graphics.Pipeline.TtViewportSlate viewport, TtSlateApplication application, Graphics.Pipeline.TtRenderPolicy policy, float zMin, float zMax)
        {
            RenderPolicy = policy;

            CameraController.ControlCamera(RenderPolicy.DefaultCamera);
            return true;
        }
        public override async Thread.Async.TtTask<bool> Initialize(TtSlateApplication application, RName policyName, float zMin, float zMax)
        {
            var policy = Bricks.RenderPolicyEditor.TtRenderPolicyAsset.CreateRenderPolicy(policyName, this);
            if (false == await InitializeImpl(application, policy, zMin, zMax))
                return false;

            await ReCreateInteractiveModes();
            await InitParticlePolicy();

            IsInlitialized = true;
            return true;
        }
        private async Thread.Async.TtTask<bool> InitializeImpl(TtSlateApplication application, Graphics.Pipeline.TtRenderPolicy policy, float zMin, float zMax)
        {
            await InitWorld();

            await Initialize();

            await policy.Initialize(null);
            if (Viewport.Width > 1 && Viewport.Height > 1)
                policy.OnResize(Viewport.Width, Viewport.Height);

            if (OnInitialize == null)
            {
                OnInitialize = this.Initialize_Default;
            }
            if (false == await OnInitialize(this, application, policy, zMin, zMax))
                return false;

            World.SetCameraOffset(in DVector3.Zero, this.RenderPolicy.DefaultCamera);

            //mDefaultHUD.RenderCamera = this.RenderPolicy.DefaultCamera;
            //this.PushHUD(mDefaultHUD);
            //SetCameraOffset(new DVector3(-300, 0, 0));

            mAxis = new GamePlay.TtAxis();
            await mAxis.Initialize(this.World, CameraController);

            return true;
        }
        #region CameraControl
        float mCameraMoveSpeed = 1.0f;
        public float CameraMoveSpeed 
        {
            get => mCameraMoveSpeed;
            set
            {
                mCameraMoveSpeed = value;
            }
        }
        float mCameraMouseWheelSpeed = 1.0f;
        public float CameraMouseWheelSpeed 
        {
            get => mCameraMouseWheelSpeed;
            set
            {
                mCameraMouseWheelSpeed = value;
            }
        }
        float mCameraMouseRotSpeed = 1.0f;
        public float CameraMouseRotSpeed
        {
            get => mCameraMouseRotSpeed;
            set
            {
                mCameraMouseRotSpeed = value;
            }
        }
        public bool CameralWheelMoveWithLookAt { get; set; } = false;
        #endregion

        public bool AutoZoomToNode(TtNode node, float zoomTimeInSecond = 0.0f)
        {
            if (node == null)
                return false;

            return AutoZoomToNodes(new TtNode[] { node }, zoomTimeInSecond);
        }
        static bool IsFinite(in DVector3 value)
        {
            return double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);
        }
        static bool IsValidFocusBox(in DBoundingBox box)
        {
            return IsFinite(in box.Minimum) && IsFinite(in box.Maximum) &&
                   box.Minimum.X < box.Maximum.X &&
                   box.Minimum.Y < box.Maximum.Y &&
                   box.Minimum.Z < box.Maximum.Z;
        }
        public bool AutoZoomToNodes(IList<TtNode> nodes, float zoomTimeInSecond = 0.0f)
        {
            var camera = CameraController?.Camera;
            if (nodes == null || nodes.Count == 0 || camera == null)
                return false;

            var box = DBoundingBox.EmptyBox();
            bool hasTarget = false;
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null || node.Placement == null)
                    continue;

                node.GetWorldSpaceBoundingBox(out var nodeBox);
                if (IsValidFocusBox(in nodeBox))
                {
                    box.Merge(in nodeBox);
                    hasTarget = true;
                    continue;
                }

                // 没有有效包围盒的逻辑节点按其位置聚焦；位置本身非法则跳过该节点。
                var position = node.Placement.AbsTransform.Position;
                if (IsFinite(in position))
                {
                    box.Merge(in position);
                    hasTarget = true;
                }
            }

            if (hasTarget == false || !IsFinite(in box.Minimum) || !IsFinite(in box.Maximum))
                return false;

            var size = box.Maximum - box.Minimum;
            if (!IsFinite(in size))
                return false;
            var maxSide = Math.Max(size.X, Math.Max(size.Y, size.Z));
            if (!double.IsFinite(maxSide) || maxSide > float.MaxValue)
                return false;

            // 分量分别乘 0.5，避免两个同号大坐标相加时溢出。
            var center = box.Minimum * 0.5 + box.Maximum * 0.5;
            if (!IsFinite(in center))
                return false;

            var radius = (float)Math.Max(maxSide, 1.0);
            var sphere = new DBoundingSphere(center, radius);
            camera.AutoZoom(in sphere, zoomTimeInSecond);
            return true;
        }
        public override bool FocusViewport()
        {
            return AutoZoomToNode(World?.Root);
        }
        /// <summary>
        /// 相机位移 (WASD 等) 在这一步逐帧轮询里推进, 而渲染 action 紧接着就入队了,
        /// 所以中心轴模式的 gizmo 原点要在这里跟上 —— 放到下面的 OnDrawViewportUI 就晚了一帧,
        /// 飞行期间 gizmo 会停在上一帧的屏幕中心。UI 阶段那次调用负责没聚焦时的选择集刷新。
        /// </summary>
        protected override void TickOnFocus()
        {
            base.TickOnFocus();
            mAxis?.UpdateShowForFrame(this);
        }
        

        #region Debug Assist
        public List<FVisibleMesh> WorldBoundShapes = new List<FVisibleMesh>();
        public void ShowBoundVolumes(bool bClear, bool bShow, params GamePlay.Scene.TtNode[] nodes)
        {
            if (bShow)
            {
                if (bClear)
                    WorldBoundShapes.Clear();
                for(int i=0; i<nodes.Length; i++)
                {
                    World.GatherBoundShapes(WorldBoundShapes, nodes[i]);
                }
            }
            else
            {
                WorldBoundShapes?.Clear();
            }
        }
        #endregion

        public override void OnHitproxySelected(IProxiable proxy)
        {
            base.OnHitproxySelected(proxy);
            var node = proxy as GamePlay.Scene.TtNode;
            mAxis.SetSelectedNodes(node);
        }

        public override void OnHitproxySelectedMulti(bool clearPre, params IProxiable[] proxies)
        {
            base.OnHitproxySelectedMulti(clearPre, proxies);
            if (proxies == null || proxies.Length == 0)
                mAxis.SetSelectedNodes((List<TtNode>)null);
            else
            {
                var nodes = new List<TtNode>(proxies.Length);
                for (int i = 0; i < proxies.Length; i++)
                {
                    var uNode = proxies[i] as TtNode;
                    nodes.Add(uNode);
                }
                mAxis.SetSelectedNodes(nodes);
            }
        }
        public override void OnHitproxyUnSelectedMulti(params IProxiable[] proxies)
        {
            base.OnHitproxyUnSelectedMulti(proxies);
            for(int i=0; i<proxies.Length; i++)
            {
                mAxis.UnSelectedNode(proxies[i] as TtNode);
            }
        }

        bool mUIOperated = false;
        public bool UIOperated
        {
            get => mUIOperated;
            internal set => mUIOperated = value;
        }
        public bool DrawAxisUI = true;
        public bool DrawCameraOPUI = true;

        public override Vector2 OnDrawViewportUI(in Vector2 startDrawPos)
        {
            var baseUsedSize = base.OnDrawViewportUI(in startDrawPos);
            var totalUsedSize = baseUsedSize;
            var adjustedStartPos = new Vector2(startDrawPos.X, startDrawPos.Y + baseUsedSize.Y);

            if (mAxis != null)
            {
                // 补一次 gizmo 原点: 中心轴模式下相机走了要跟上 (没聚焦时 TickOnFocus 不会跑),
                // 从 Outliner 选中节点时根本不会产生视口事件, 只靠输入事件驱动会停在旧位置。
                // 没东西要刷时这个调用会直接早退, 与下面的 DrawAxisUI 开关无关
                mAxis.UpdateShowForFrame(this);

                if (DrawAxisUI)
                    mUIOperated = mAxis.OnDrawUI(this, adjustedStartPos);
            }

            if(DrawCameraOPUI)
            {
                const string cameraPopupId = "ViewPortCameraOP";
                bool cameraPopupOpen = ImGuiAPI.IsPopupOpen(cameraPopupId, ImGuiPopupFlags_.ImGuiPopupFlags_None);
                var camCursor = ImGuiAPI.GetCursorPos();
                ImGuiAPI.SetCursorPos(new Vector2(camCursor.X + 8.0f, camCursor.Y + 6.0f));
                bool camToggleState = cameraPopupOpen;
                if(EGui.UIProxy.CustomButton.ToggleButton(EGui.UIProxy.EditorIcons.Camera, TtLocalization.Tr("Camera"), in Vector2.Zero, ref camToggleState, "##ViewportCameraBtn"))
                {
                    if (!cameraPopupOpen)
                        ImGuiAPI.OpenPopup(cameraPopupId, ImGuiPopupFlags_.ImGuiPopupFlags_None);
                }
                var camBtnMin = ImGuiAPI.GetItemRectMin();
                var camBtnMax = ImGuiAPI.GetItemRectMax();
                RegisterOverlappedArea("ViewportCameraBtn", new RectangleF(in camBtnMin, in camBtnMax));
                IsHoverGuiItem |= ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None);

                bool mRPolicyOPToggled = false;
                ImGuiAPI.SameLine(0, 6);
                if (EGui.UIProxy.CustomButton.ToggleButton(EGui.UIProxy.EditorIcons.Layers, TtLocalization.Tr("RPolicy"), in Vector2.Zero, ref mRPolicyOPToggled, "##ViewportRPolicyBtn"))
                {
                    var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as EngineNS.Editor.TtMainEditorApplication;
                    if (mainEditor != null)
                    {
                        mainEditor.mMainInspector.PropertyGrid.Target = this.RenderPolicy;
                    }
                }
                var rpMin = ImGuiAPI.GetItemRectMin();
                var rpMax = ImGuiAPI.GetItemRectMax();
                RegisterOverlappedArea("ViewportRPolicyBtn", new RectangleF(in rpMin, in rpMax));
                IsHoverGuiItem |= ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None);

                var popupPos = new Vector2(camBtnMin.X, camBtnMax.Y + 5.0f);
                ImGuiAPI.SetNextWindowPos(in popupPos, ImGuiCond_.ImGuiCond_Always, in Vector2.Zero);
                ImGuiAPI.SetNextWindowSize(new Vector2(CalcCameraSettingsPopupWidth(), 0.0f), ImGuiCond_.ImGuiCond_Always);
                EGui.UIProxy.StyleConfig.Instance.PushPopupStyle();
                if (ImGuiAPI.BeginPopup(cameraPopupId, ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_.ImGuiWindowFlags_AlwaysAutoResize | ImGuiWindowFlags_.ImGuiWindowFlags_NoMove))
                {
                    IsHoverGuiItem = true;
                    DrawCameraSettingsPopupContent();
                    ImGuiAPI.EndPopup();
                }
                EGui.UIProxy.StyleConfig.Instance.PopPopupStyle();
            }

            var currentPos = ImGuiAPI.GetCursorScreenPos();
            totalUsedSize.X = Math.Max(totalUsedSize.X, currentPos.X - startDrawPos.X);
            totalUsedSize.Y = currentPos.Y - startDrawPos.Y;

            if (ShowWorldAxis)
                DrawWorldAxis(this.CameraController.Camera);

            return totalUsedSize;
        }
        static readonly float[] sCameraPresetValues = { 0.25f, 0.5f, 1.0f, 2.0f, 5.0f };
        static readonly string[] sCameraPresetLabels = { "0.25x", "0.5x", "1x", "2x", "5x" };
        static float CalcCameraSpeedLabelColumnWidth()
        {
            float maxW = 0.0f;
            maxW = MathF.Max(maxW, ImGuiAPI.CalcTextSize(TtLocalization.Tr("Move Speed"), false, -1).X);
            maxW = MathF.Max(maxW, ImGuiAPI.CalcTextSize(TtLocalization.Tr("Wheel Speed"), false, -1).X);
            maxW = MathF.Max(maxW, ImGuiAPI.CalcTextSize(TtLocalization.Tr("Rot Speed"), false, -1).X);
            return maxW + 10.0f;
        }
        static float CalcCameraPresetMinWidth(string label)
        {
            return MathF.Max(36.0f, ImGuiAPI.CalcTextSize(label, false, -1).X + 16.0f);
        }
        static float CalcCameraSettingsPopupWidth()
        {
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            // 按内容实际宽度计算, 避免固定宽度裁剪标签与按钮文本
            var headerW = ImGuiAPI.CalcTextSize(
                EGui.UIProxy.EditorIcons.WithIcon(EGui.UIProxy.EditorIcons.Camera, TtLocalization.Tr("Camera Settings")), false, -1).X
                + 6.0f + 24.0f;
            var rowW = CalcCameraSpeedLabelColumnWidth() + 4.0f
                + MathF.Max(96.0f, ImGuiAPI.CalcTextSize("100.00", false, -1).X + 20.0f);
            float presetW = 0.0f;
            for (int i = 0; i < sCameraPresetLabels.Length; i++)
            {
                if (i > 0)
                    presetW += 4.0f;
                presetW += CalcCameraPresetMinWidth(sCameraPresetLabels[i]);
            }
            float contentW = MathF.Max(headerW, MathF.Max(rowW, presetW));
            return MathF.Max(224.0f, contentW + cfg.PopupWindowsPadding.X * 2.0f + 2.0f);
        }
        void DrawCameraSettingsPopupContent()
        {
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            var muted = EGui.UIProxy.StyleConfig.ToColor4(cfg.TextSecondaryColor);

            ImGuiAPI.AlignTextToFramePadding();
            ImGuiAPI.Text(EGui.UIProxy.EditorIcons.WithIcon(EGui.UIProxy.EditorIcons.Camera, TtLocalization.Tr("Camera Settings")));
            ImGuiAPI.SameLine(0, 6);
            var resetLabel = EGui.UIProxy.EditorIcons.Reload;
            var availX = ImGuiAPI.GetContentRegionAvail().X;
            var resetBtnW = 24.0f;
            if (availX > resetBtnW)
                ImGuiAPI.SetCursorPosX(ImGuiAPI.GetCursorPosX() + availX - resetBtnW);
            if (EGui.UIProxy.CustomButton.ToolButton(resetLabel, new Vector2(resetBtnW, 0.0f), false, "##CamResetSpeed"))
            {
                mCameraMoveSpeed = 1.0f;
                mCameraMouseWheelSpeed = 1.0f;
                mCameraMouseRotSpeed = 1.0f;
            }
            if (ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None))
                ImGuiAPI.SetTooltip(TtLocalization.Tr("Reset Camera Speeds to 1.0"));

            ImGuiAPI.Separator();
            ImGuiAPI.SetCursorPosY(ImGuiAPI.GetCursorPosY() + 2.0f);

            var labelColW = CalcCameraSpeedLabelColumnWidth();
            DrawCameraSpeedRow(TtLocalization.Tr("Move Speed"), "##CamMoveSpeed", ref mCameraMoveSpeed, 0.05f, 0.01f, 100.0f, labelColW, in muted);
            DrawCameraSpeedRow(TtLocalization.Tr("Wheel Speed"), "##CamWheelSpeed", ref mCameraMouseWheelSpeed, 0.05f, 0.01f, 100.0f, labelColW, in muted);
            DrawCameraSpeedRow(TtLocalization.Tr("Rot Speed"), "##CamRotSpeed", ref mCameraMouseRotSpeed, 0.02f, 0.05f, 20.0f, labelColW, in muted);

            ImGuiAPI.SetCursorPosY(ImGuiAPI.GetCursorPosY() + 3.0f);
            ImGuiAPI.Separator();
            ImGuiAPI.SetCursorPosY(ImGuiAPI.GetCursorPosY() + 3.0f);

            const float presetGap = 4.0f;
            int presetCount = sCameraPresetValues.Length;
            float totalW = ImGuiAPI.GetContentRegionAvail().X;
            float sumMinW = 0.0f;
            for (int i = 0; i < presetCount; i++)
            {
                if (i > 0)
                    sumMinW += presetGap;
                sumMinW += CalcCameraPresetMinWidth(sCameraPresetLabels[i]);
            }
            float extra = MathF.Max(0.0f, (totalW - sumMinW) / presetCount);
            for (int i = 0; i < presetCount; i++)
            {
                if (i > 0)
                    ImGuiAPI.SameLine(0, presetGap);
                var presetSz = new Vector2(CalcCameraPresetMinWidth(sCameraPresetLabels[i]) + extra, 0.0f);
                bool active = MathF.Abs(mCameraMoveSpeed - sCameraPresetValues[i]) < 0.01f;
                if (EGui.UIProxy.CustomButton.ToggleButton(sCameraPresetLabels[i], in presetSz, ref active, $"##CamPreset_{i}"))
                {
                    mCameraMoveSpeed = sCameraPresetValues[i];
                    mCameraMouseWheelSpeed = sCameraPresetValues[i];
                }
            }
        }
        static void DrawCameraSpeedRow(string label, string id, ref float value, float dragSpeed, float minVal, float maxVal, float labelColW, in Vector4 mutedColor)
        {
            var rowStartX = ImGuiAPI.GetCursorPosX();
            ImGuiAPI.AlignTextToFramePadding();
            ImGuiAPI.TextColored(in mutedColor, label);
            ImGuiAPI.SameLine(0, 0);
            ImGuiAPI.SetCursorPosX(rowStartX + labelColW);
            ImGuiAPI.SetNextItemWidth(-1.0f);
            ImGuiAPI.DragFloat(id, ref value, dragSpeed, minVal, maxVal, "%.2f", ImGuiSliderFlags_.ImGuiSliderFlags_AlwaysClamp);
        }
    }
}
