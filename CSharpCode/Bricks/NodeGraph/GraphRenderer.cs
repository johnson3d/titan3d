using EngineNS.Bricks.CodeBuilder.MacrossNode;
using EngineNS.EGui.Controls;
using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.Bricks.NodeGraph
{
    public class TtGraphRenderer : IGuiModule
    {
        public TtGraphRenderer()
        {
            var styles = UNodeGraphStyles.DefaultStyles;

            if (TtEngine.Instance.UIProxyManager[styles.NodeBodyImg] == null)
                TtEngine.Instance.UIProxyManager[styles.NodeBodyImg] = new EGui.UIProxy.BoxImageProxy(RName.GetRName(styles.NodeBodyImg, RName.ERNameType.Engine), new Thickness(16.0f / 64.0f, 25.0f / 64.0f, 16.0f / 64.0f, 16.0f / 64.0f));
            if (TtEngine.Instance.UIProxyManager[styles.NodeTitleImg] == null)
                TtEngine.Instance.UIProxyManager[styles.NodeTitleImg] = new EGui.UIProxy.BoxImageProxy(RName.GetRName(styles.NodeTitleImg, RName.ERNameType.Engine), new Thickness(12.0f / 64.0f));
            if (TtEngine.Instance.UIProxyManager[styles.NodeColorSpillImg] == null)
                TtEngine.Instance.UIProxyManager[styles.NodeColorSpillImg] = new EGui.UIProxy.BoxImageProxy(RName.GetRName(styles.NodeColorSpillImg, RName.ERNameType.Engine), new Thickness(8.0f / 64.0f, 3.0f / 32.0f, 0, 0));
            if (TtEngine.Instance.UIProxyManager[styles.NodeTitleHighlightImg] == null)
                TtEngine.Instance.UIProxyManager[styles.NodeTitleHighlightImg] = new EGui.UIProxy.BoxImageProxy(RName.GetRName(styles.NodeTitleHighlightImg, RName.ERNameType.Engine), new Thickness(16.0f / 64.0f, 1.0f, 16.0f / 64.0f, 0.0f));
            if (TtEngine.Instance.UIProxyManager[styles.NodeShadowImg] == null)
                TtEngine.Instance.UIProxyManager[styles.NodeShadowImg] = new EGui.UIProxy.BoxImageProxy(RName.GetRName(styles.NodeShadowImg, RName.ERNameType.Engine), new Thickness(18.0f / 64.0f));
            if (TtEngine.Instance.UIProxyManager[styles.NodeShadowSelectedImg] == null)
                TtEngine.Instance.UIProxyManager[styles.NodeShadowSelectedImg] = new EGui.UIProxy.BoxImageProxy(RName.GetRName(styles.NodeShadowSelectedImg, RName.ERNameType.Engine), new Thickness(18.0f / 64.0f));

            if (TtEngine.Instance.UIProxyManager[styles.PinConnectedVarImg] == null)
                TtEngine.Instance.UIProxyManager[styles.PinConnectedVarImg] = new EGui.UIProxy.ImageProxy(RName.GetRName(styles.PinConnectedVarImg, RName.ERNameType.Engine));
            if (TtEngine.Instance.UIProxyManager[styles.PinDisconnectedVarImg] == null)
                TtEngine.Instance.UIProxyManager[styles.PinDisconnectedVarImg] = new EGui.UIProxy.ImageProxy(RName.GetRName(styles.PinDisconnectedVarImg, RName.ERNameType.Engine));
            if (TtEngine.Instance.UIProxyManager[styles.PinConnectedExecImg] == null)
                TtEngine.Instance.UIProxyManager[styles.PinConnectedExecImg] = new EGui.UIProxy.ImageProxy(RName.GetRName(styles.PinConnectedExecImg, RName.ERNameType.Engine));
            if (TtEngine.Instance.UIProxyManager[styles.PinDisconnectedExecImg] == null)
                TtEngine.Instance.UIProxyManager[styles.PinDisconnectedExecImg] = new EGui.UIProxy.ImageProxy(RName.GetRName(styles.PinDisconnectedExecImg, RName.ERNameType.Engine));
            if (TtEngine.Instance.UIProxyManager[styles.PinHoverCueImg] == null)
                TtEngine.Instance.UIProxyManager[styles.PinHoverCueImg] = new EGui.UIProxy.ImageProxy(RName.GetRName(styles.PinHoverCueImg, RName.ERNameType.Engine));
            
            if (TtEngine.Instance.UIProxyManager[styles.BreakpointNodeImg] == null)
                TtEngine.Instance.UIProxyManager[styles.BreakpointNodeImg] = new EGui.UIProxy.ImageProxy(RName.GetRName(styles.BreakpointNodeImg, RName.ERNameType.Engine));
        }

        TtNodeGraph mGraph = null;
        public TtNodeGraph Graph => mGraph;
        List<TtNodeGraph> mGraphInherit { get; } = new List<TtNodeGraph>();
        Vector2 DrawOffset;
        public void SetGraph(TtNodeGraph graph)
        {
            if(mGraph != null)
            {
                mGraph.ResetButtonPress();
                mGraph.ClearSelected();
            }
            mGraph = graph;
            // Update inherit
            mGraphInherit.Clear();
            if (graph != null)
            {
                mGraphInherit.Add(graph);
                var parent = graph.ParentGraph;
                while (parent != null)
                {
                    mGraphInherit.Insert(0, parent);
                    parent = parent.ParentGraph;
                }
            }
        }
        protected Vector2 GraphSize;
        public bool DrawInherit = true;
        public Action<ImDrawList> DrawToolbarLeadingAction = null;
        public void OnDraw()
        {
            if (mGraph == null)
                return;
            var toolbarDrawList = ImGuiAPI.GetWindowDrawList();
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            EGui.UIProxy.Toolbar.BeginToolbar(toolbarDrawList);
            var btSize = Vector2.Zero;
            bool hasLeading = false;
            if (DrawToolbarLeadingAction != null)
            {
                DrawToolbarLeadingAction.Invoke(toolbarDrawList);
                hasLeading = true;
                EGui.UIProxy.ToolbarSeparator.DrawSeparator(in toolbarDrawList);
            }
            if (mGraph.AssetName != null)
            {
                if (hasLeading)
                    ImGuiAPI.SameLine(0, 4);
                if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Camera, TtLocalization.Tr("Snapshot"), in btSize, false, "##GraphSnap"))
                {
                    var presentWindow = ImGuiAPI.GetWindowViewportData();
                    if (presentWindow != null)
                    {
                        var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(mGraph.AssetName);
                        Editor.TtSnapshot.Save(mGraph.AssetName, ameta, presentWindow.SwapChain.mCoreObject.GetBackBuffer(0), 
                            (uint)DrawOffset.X, (uint)DrawOffset.Y, (uint)GraphSize.X, (uint)GraphSize.Y);
                    }
                }
                hasLeading = true;
            }
            if(DrawInherit)
            {
                for (int i = 0; i < mGraphInherit.Count; i++)
                {
                    if (hasLeading || i != 0)
                    {
                        ImGuiAPI.SameLine(0, 6);
                    }
                    if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Sitemap, mGraphInherit[i].GraphName, in btSize, false, $"##GraphInherit_{i}"))
                    {
                        //mGraph.ChangeGraph(mGraphInherit[i]);
                        SetGraph(mGraphInherit[i]);
                    }
                    hasLeading = true;
                    if (i < mGraphInherit.Count - 1)
                    {
                        ImGuiAPI.SameLine(0, 4);
                        var barTop = EGui.UIProxy.Toolbar.RectMin.Y;
                        var barH = EGui.UIProxy.Toolbar.RectMax.Y - barTop;
                        var slashSize = ImGuiAPI.CalcTextSize("/", false, -1);
                        var slashPos = new Vector2(ImGuiAPI.GetCursorScreenPos().X + 2.0f, barTop + (barH - slashSize.Y) * 0.5f);
                        toolbarDrawList.AddText(in slashPos, cfg.TextDisableColor, "/", null);
                        var dsz = new Vector2(slashSize.X + 4.0f, 1.0f);
                        ImGuiAPI.Dummy(in dsz);
                    }
                }
            }
            if (hasLeading)
                EGui.UIProxy.ToolbarSeparator.DrawSeparator(in toolbarDrawList);
            // 按名字模糊查找定位节点: 工具栏按钮打开弹窗, 搜索后点击将视图居中到该节点。
            if (hasLeading)
                ImGuiAPI.SameLine(0, 4);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Search, TtLocalization.Tr("Find Node"), in btSize, false, "##GraphFindNode"))
            {
                mFindNodeOpen = true;
                mFindNodeFirstOpen = true;
                mFindNodeStr = "";
            }
            // 依 DAG 结构自动分层排布整图节点(上游在左、下游在右), 一键整理混乱的图。
            ImGuiAPI.SameLine(0, 6);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Grid, TtLocalization.Tr("Tidy Up"), in btSize, false, "##GraphTidyAll"))
            {
                mGraph.AutoLayout();
            }
            // 仅整理选中节点; 最接近下游根节点的选中节点保持原位。
            ImGuiAPI.SameLine(0, 6);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Sliders, TtLocalization.Tr("Tidy Selected"), in btSize, false, "##GraphTidySel"))
            {
                mGraph.AutoLayoutSelected();
            }
            EGui.UIProxy.Toolbar.EndToolbar();
            if (ImGuiAPI.BeginChild("Graph", in Vector2.Zero, ImGuiChildFlags_.ImGuiChildFlags_None, ImGuiWindowFlags_.ImGuiWindowFlags_NoMove | ImGuiWindowFlags_.ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_.ImGuiWindowFlags_NoScrollWithMouse))
            {
                var vpMin = ImGuiAPI.GetWindowContentRegionMin();
                var vpMax = ImGuiAPI.GetWindowContentRegionMax();

                Vector2 sz = new Vector2(-1,-1);
                //ImGuiAPI.InvisibleButton("ClientContent", sz, ImGuiButtonFlags_.ImGuiButtonFlags_None);
                sz.X = vpMax.X - vpMin.X;
                sz.Y = vpMax.Y - vpMin.Y;
                GraphSize = sz;

                var winPos = ImGuiAPI.GetWindowPos();
                DrawOffset.SetValue(winPos.X + vpMin.X, winPos.Y + vpMin.Y);
                var pt = ImGuiAPI.GetMousePos();
                var delta = pt - DrawOffset;
                // ProcessKeyboard/ProcessMouse may be change mGraph, so store graph to make sure operation the same graph
                var tempGraph = mGraph;
                var screenPt = tempGraph.ToScreenPos(delta.X, delta.Y);
                ProcessKeyboard(in screenPt, tempGraph);
                ProcessMouse(in screenPt, in sz, tempGraph);

                var cmd = ImGuiAPI.GetWindowDrawList();
                if (tempGraph.PhysicalSizeVP.X != sz.X || tempGraph.PhysicalSizeVP.Y != sz.Y)
                {
                    tempGraph.SetPhysicalSizeVP(sz.X, sz.Y);
                }


                // draw grid
                var styles = UNodeGraphStyles.DefaultStyles;
                cmd.AddRectFilled(DrawOffset, DrawOffset + sz, styles.GridBackgroundColor, 0, ImDrawFlags_.ImDrawFlags_None);
                var step = styles.GridStep / tempGraph.ScaleVPWithDpiScale;
                var hCount = (int)(sz.X / step);
                var vCount = (int)(sz.Y / step);
                var gridStart = CanvasToDraw(new Vector2(0, 0));// - DrawOffset;
                var offSet = (winPos - gridStart) / step;
                for (int i=(int)offSet.X; i<hCount + offSet.X; i++)
                {
                    cmd.AddLine(
                        new Vector2(gridStart.X + i * step, winPos.Y),
                        new Vector2(gridStart.X + i * step, winPos.Y + sz.Y),
                        (i % 8 == 0) ? styles.GridSplitLineColor : styles.GridNormalLineColor, 1.0f);
                }
                for (int i = (int)offSet.Y; i < vCount + offSet.Y; i++)
                {
                    cmd.AddLine(
                        new Vector2(winPos.X, gridStart.Y + i * step),
                        new Vector2(winPos.X + sz.X, gridStart.Y + i * step),
                        (i % 8 == 0) ? styles.GridSplitLineColor : styles.GridNormalLineColor, 1.0f);
                }

                for (int i = 0; i < tempGraph.Linkers.Count;)
                {
                    var cur = tempGraph.Linkers[i];
                    if (cur.InPin == null || cur.OutPin == null || cur.InPin.HostNode == null || cur.OutPin.HostNode == null)
                    {
                        tempGraph.Linkers.RemoveAt(i);
                        break;
                    }
                    // Skip drawing if either pin is hidden
                    if (!cur.InPin.Visible || !cur.OutPin.Visible)
                    {
                        i++;
                        continue;
                    }
                    DrawLinker(cmd, cur);
                    i++;
                }

                foreach (var i in tempGraph.Nodes)
                {
                    if (tempGraph.IsInViewport(i))
                    {
                        DrawNode(cmd, i);
                    }
                }

                // 走向点手柄画在节点之后, 否则拖动中的点会被节点盖住看不到
                DrawLinkRoutePoints(cmd);

                //if (tempGraph.LinkingOp.StartPin != null)
                //{
                //    var mPos = ImGuiAPI.GetMousePos();
                //}

                // draw mouse drag rect
                if (tempGraph.MultiSelectionMode)
                {
                    var min = tempGraph.CanvasToViewport(Vector2.Minimize(tempGraph.PressPosition, tempGraph.DragPosition)) + DrawOffset;
                    var max = tempGraph.CanvasToViewport(Vector2.Maximize(tempGraph.PressPosition, tempGraph.DragPosition)) + DrawOffset;
                    var size = max - min;
                    if (size.X > MathHelper.Epsilon || size.Y > MathHelper.Epsilon)
                    {
                        cmd.AddRectFilled(in min, in max, EGui.UIProxy.StyleConfig.Rgba(43, 130, 217, 45), 3.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
                        cmd.AddRect(in min, in max, EGui.UIProxy.StyleConfig.Rgb(0x2B82D9), 3.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.5f);
                    }
                }

                tempGraph.OnDrawAfter(this, styles, cmd);
                DrawPopMenu();
            }
            ImGuiAPI.EndChild();
            DrawFindNodePopup();
        }

        void ProcessKeyboard(in Vector2 screenPt, TtNodeGraph graph)
        {
            if (!ImGuiAPI.IsWindowHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_ChildWindows))
                return;
            //if (ImGuiAPI.IsWindowFocused(ImGuiFocusedFlags_.ImGuiFocusedFlags_ChildWindows | ImGuiFocusedFlags_.ImGuiFocusedFlags_RootWindow) == false)
            //    return;

            if (TtEngine.Instance.InputSystem.IsKeyPressed(Input.Keycode.KEY_DELETE))
            {
                // 统一走DeleteSelectedNodes: 开门时整批删除包为一条可撤销事务
                graph.DeleteSelectedNodes();
            }
            if (TtEngine.Instance.InputSystem.IsKeyPressed(Input.Keycode.KEY_TAB))
            {
                graph.PopMenuPosition = graph.ViewportRateToCanvas(screenPt);
                graph.CurMenuType = TtNodeGraph.EGraphMenu.Canvas;
            }
            if(graph.IsKeydown(TtNodeGraph.EKey.Ctl))
            {
                if (TtEngine.Instance.InputSystem.IsKeyPressed(Input.Keycode.KEY_c))
                {
                    graph.Copy();
                }
                if(TtEngine.Instance.InputSystem.IsKeyPressed(Input.Keycode.KEY_v))
                {
                    graph.Paste(screenPt);
                }
            }
        }

        internal bool mIsLeftMouseFocusOnGraph = false;
        internal bool mIsRightMouseFocusOnGraph = false;
        internal bool mIsMiddleMouseFocusOnGraph = false;
        unsafe void ProcessMouse(in Vector2 screenPt, in Vector2 rectSize, TtNodeGraph graph)
        {
            //if (ImGuiAPI.IsWindowFocused(ImGuiFocusedFlags_.ImGuiFocusedFlags_ChildWindows | ImGuiFocusedFlags_.ImGuiFocusedFlags_RootWindow) == false)
            //    return;
            if (graph.CurMenuType != TtNodeGraph.EGraphMenu.None)
                return;
            bool isHovered = ImGuiAPI.IsWindowHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_ChildWindows);
            // 焦点/悬停丢失处理: 图既没被 hover, 也没有正在进行的、由图自己发起的鼠标
            // 交互时, 直接返回, 不读任何全局鼠标状态(Zoom/PressDrag/IsMouseDown/Released/
            // DoubleClicked)。否则模态对话框/属性面板等其它窗口里的点击会"点透"到图里
            // (旧逻辑直接读全局 IsMouseXXX, 没处理焦点丢失)。保留 owns-interaction 分支是为了
            // 让在图内发起的拖拽即使鼠标移出窗口也能正常结束。
            // owns-interaction: 必须"对应键确实还按着"才算图正在进行的交互。
            // 不能只看 mIs*MouseFocusOnGraph 标志 —— 它可能因双击等路径漏清而卡在 true,
            // 若仅凭标志判定, 卡死后 graphOwnsInteraction 永为真 → 下面两道 guard 全被旁路
            // → 右键到处点透。加上 IsMouseDown 后, 键已松开时即使标志卡死也不会认为"拥有交互"。
            bool graphOwnsInteraction =
                (mIsLeftMouseFocusOnGraph && ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left)) ||
                (mIsRightMouseFocusOnGraph && ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Right)) ||
                (mIsMiddleMouseFocusOnGraph && ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Middle));
            // 外部 popup/模态处理: 本引擎多 dock + viewport 下模态屏障(barrier)不可靠,
            // IsWindowHovered 可能仍返回 true → 光靠 hover 门控挡不住。只要有任意 popup/模态
            // 打开(图自己的右键菜单已在上面 CurMenuType 分支提前返回, 不受影响), 且当前
            // 不是图正在进行的交互, 就不读任何全局鼠标状态 —— 从根上杠除点透。
            if (!graphOwnsInteraction && ImGuiAPI.IsPopupOpen("", ImGuiPopupFlags_.ImGuiPopupFlags_AnyPopup))
                return;
            if (!isHovered && !graphOwnsInteraction)
                return;
            if (isHovered)
                graph.Zoom(screenPt, ImGuiAPI.GetIO().MouseWheel);
            graph.PressDrag(in screenPt);
            // 连线走向点编辑(Alt+左键加点/拖点, Alt+右键删点)。不按Alt时内部直接返回, 不做任何命中测试
            graph.UpdateLinkEdit(in screenPt);

            var clickPos = Vector2.Zero;
            if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left) || ImGuiAPI.IsMouseReleased(ImGuiMouseButton_.ImGuiMouseButton_Left))
                clickPos = ImGuiAPI.GetIO().MouseClickedPos[(int)ImGuiMouseButton_.ImGuiMouseButton_Left];
            if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Right) || ImGuiAPI.IsMouseReleased(ImGuiMouseButton_.ImGuiMouseButton_Right))
                clickPos = ImGuiAPI.GetIO().MouseClickedPos[(int)ImGuiMouseButton_.ImGuiMouseButton_Right];
            if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Middle) || ImGuiAPI.IsMouseReleased(ImGuiMouseButton_.ImGuiMouseButton_Middle))
                clickPos = ImGuiAPI.GetIO().MouseClickedPos[(int)ImGuiMouseButton_.ImGuiMouseButton_Middle];
            var delta = clickPos - DrawOffset;
            if (delta.X >= 0 && delta.X <= rectSize.X && delta.Y >= 0 && delta.Y <= rectSize.Y && isHovered)
            {
                if (graph.ButtonPress[(int)TtNodeGraph.EMouseButton.Middle] == false)
                {
                    if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Middle))
                    {
                        graph.MiddlePress(in screenPt);
                        mIsMiddleMouseFocusOnGraph = true;
                    }
                }
                if (ImGuiAPI.IsMouseDoubleClicked(ImGuiMouseButton_.ImGuiMouseButton_Middle))
                {
                    graph.MiddleDoubleClicked(in screenPt);
                }

                if (graph.ButtonPress[(int)TtNodeGraph.EMouseButton.Left] == false)
                {
                    if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left))
                    {
                        graph.LeftPress(in screenPt);
                        mIsLeftMouseFocusOnGraph = true;
                    }
                }
                if (ImGuiAPI.IsMouseDoubleClicked(ImGuiMouseButton_.ImGuiMouseButton_Left))
                {
                    graph.LeftRelease(in screenPt);
                    graph.LeftDoubleClicked(in screenPt);
                    // 双击路径已调 LeftRelease(内部清了 ButtonPress[Left]), 必须同步清掉 focus 标志,
                    // 否则下面 release 段因 ButtonPress[Left]==false 进不去, mIsLeftFocus 会卡在 true。
                    mIsLeftMouseFocusOnGraph = false;
                }

                if (graph.ButtonPress[(int)TtNodeGraph.EMouseButton.Right] == false)
                {
                    if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Right))
                    {
                        graph.RightPress(in screenPt);
                        mIsRightMouseFocusOnGraph = true;
                    }
                }                
                if (ImGuiAPI.IsMouseDoubleClicked(ImGuiMouseButton_.ImGuiMouseButton_Right))
                {
                    graph.RightRelease(in screenPt);
                    graph.RightDoubleClicked(screenPt);
                    // 同左键双击: RightRelease 内部清了 ButtonPress[Right], 这里同步清 focus 标志,
                    // 避免 mIsRightFocus 卡在 true 使 graphOwnsInteraction 永真、右键到处点透。
                    mIsRightMouseFocusOnGraph = false;
                }
            }
            if(graph.ButtonPress[(int)TtNodeGraph.EMouseButton.Middle] == true)
            {
                if (!ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Middle))
                {
                    graph.MiddleRelease(in screenPt);
                    mIsMiddleMouseFocusOnGraph = false;
                }
            }
            if (graph.ButtonPress[(int)TtNodeGraph.EMouseButton.Left] == true)
            {
                if (!ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left))
                {
                    graph.LeftRelease(in screenPt);
                    mIsLeftMouseFocusOnGraph = false;
                }
            }
            if (graph.ButtonPress[(int)TtNodeGraph.EMouseButton.Right] == true)
            {
                if (!ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Right))
                {
                    graph.RightRelease(in screenPt);
                    mIsRightMouseFocusOnGraph = false;
                }
            }
        }
        public void DrawImage(ImDrawList cmdlist, EGui.TtUVAnim icon, in Vector2 rcMin, in Vector2 rcMax)
        {
            var min = PixelSnap(rcMin);
            var max = PixelSnap(rcMax);
            icon.OnDraw(cmdlist, min, max, 0);
        }
        public Vector2 CanvasToDraw(in Vector2 pos)
        {
            return mGraph.CanvasToViewport(in pos) + DrawOffset;
        }

        private static float PixelSnap(float value)
        {
            return (float)Math.Floor(value) + 0.5f;
        }

        private static Vector2 PixelSnap(in Vector2 value)
        {
            return new Vector2(PixelSnap(value.X), PixelSnap(value.Y));
        }

        private static bool IsPinTexture(EGui.TtUVAnim icon, out bool isExec)
        {
            isExec = false;
            var textureName = icon?.TextureName?.Name;
            if (string.IsNullOrEmpty(textureName))
                return false;

            var styles = UNodeGraphStyles.DefaultStyles;
            if (string.Equals(textureName, styles.PinConnectedVarImg, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(textureName, styles.PinDisconnectedVarImg, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(textureName, styles.PinConnectedExecImg, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(textureName, styles.PinDisconnectedExecImg, StringComparison.OrdinalIgnoreCase))
            {
                isExec = true;
                return true;
            }

            return false;
        }

        private static float ClampPositive(float value, float min)
        {
            return value < min ? min : value;
        }

        private void DrawPinIcon(ImDrawList cmdlist, EGui.TtUVAnim icon, in Vector2 rcMin, in Vector2 rcMax, bool connected)
        {
            if (IsPinTexture(icon, out var isExec))
            {
                var min = PixelSnap(rcMin);
                var max = PixelSnap(rcMax);
                if (isExec)
                    DrawExecPinIcon(cmdlist, min, max, icon.Color, connected);
                else
                    DrawVarPinIcon(cmdlist, min, max, icon.Color, connected);
                return;
            }

            DrawImage(cmdlist, icon, in rcMin, in rcMax);
        }

        private void DrawVarPinIcon(ImDrawList cmdlist, in Vector2 min, in Vector2 max, uint color, bool connected)
        {
            var size = max - min;
            var height = ClampPositive(size.Y, 1.0f);
            var center = new Vector2(min.X + height * 0.5f, min.Y + height * 0.5f);
            var radius = Math.Max(2.0f, height * 0.42f);
            var tailStart = new Vector2(center.X + radius * 0.45f, center.Y);
            var tailEnd = new Vector2(max.X - 1.0f, center.Y);
            var borderColor = 0xFF000000;
            var segments = 24;

            if (connected)
            {
                cmdlist.AddLine(tailStart, tailEnd, borderColor, ClampPositive(height * 0.28f, 2.0f));
                cmdlist.AddLine(tailStart, tailEnd, color, ClampPositive(height * 0.18f, 1.0f));
                cmdlist.AddCircleFilled(in center, radius, color, segments);
                cmdlist.AddCircle(in center, radius, borderColor, segments, 1.0f);
            }
            else
            {
                var thickness = ClampPositive(height * 0.18f, 1.5f);
                cmdlist.AddLine(tailStart, tailEnd, borderColor, thickness + 1.0f);
                cmdlist.AddLine(tailStart, tailEnd, color, thickness);
                cmdlist.AddCircle(in center, radius, borderColor, segments, thickness + 1.0f);
                cmdlist.AddCircle(in center, radius, color, segments, thickness);
            }
        }

        private void DrawExecPinIcon(ImDrawList cmdlist, in Vector2 min, in Vector2 max, uint color, bool connected)
        {
            var size = max - min;
            var midY = PixelSnap(min.Y + size.Y * 0.5f);
            var left = new Vector2(min.X + 1.0f, midY);
            var top = new Vector2(min.X + size.X * 0.36f, min.Y + 1.0f);
            var right = new Vector2(max.X - 1.0f, midY);
            var bottom = new Vector2(min.X + size.X * 0.36f, max.Y - 1.0f);
            var borderColor = 0xFF000000;

            if (connected)
            {
                cmdlist.AddTriangleFilled(in left, in top, in right, borderColor);
                cmdlist.AddTriangleFilled(in left, in bottom, in right, borderColor);

                var innerLeft = new Vector2(left.X + 1.0f, left.Y);
                var innerTop = new Vector2(top.X + 0.5f, top.Y + 1.0f);
                var innerRight = new Vector2(right.X - 1.0f, right.Y);
                var innerBottom = new Vector2(bottom.X + 0.5f, bottom.Y - 1.0f);
                cmdlist.AddTriangleFilled(in innerLeft, in innerTop, in innerRight, color);
                cmdlist.AddTriangleFilled(in innerLeft, in innerBottom, in innerRight, color);
            }
            else
            {
                var thickness = 1.5f;
                cmdlist.AddTriangle(in left, in top, in right, borderColor, thickness + 1.0f);
                cmdlist.AddTriangle(in left, in bottom, in right, borderColor, thickness + 1.0f);
                cmdlist.AddTriangle(in left, in top, in right, color, thickness);
                cmdlist.AddTriangle(in left, in bottom, in right, color, thickness);
            }
        }

        static void DeriveNodeHeaderColors(uint rawAbgr, out uint headerBg, out uint accentTop)
        {
            byte r = (byte)(rawAbgr & 0xFF);
            byte g = (byte)((rawAbgr >> 8) & 0xFF);
            byte b = (byte)((rawAbgr >> 16) & 0xFF);
            float lum = (0.299f * r + 0.587f * g + 0.114f * b) / 255.0f;
            if (lum < 0.08f)
            {
                headerBg = EGui.UIProxy.StyleConfig.Rgb(0x263547);
                accentTop = EGui.UIProxy.StyleConfig.Rgb(0x3B82D6);
                return;
            }
            float bgScale = lum > 0.42f ? (0.30f / lum) : 0.72f;
            byte hr = (byte)Math.Clamp((int)(r * bgScale) + 18, 28, 110);
            byte hg = (byte)Math.Clamp((int)(g * bgScale) + 18, 28, 110);
            byte hb = (byte)Math.Clamp((int)(b * bgScale) + 18, 28, 115);
            headerBg = EGui.UIProxy.StyleConfig.Rgba(hr, hg, hb, 248);

            float accScale = lum < 0.35f ? (0.58f / MathF.Max(lum, 0.15f)) : 1.0f;
            byte ar = (byte)Math.Clamp((int)(r * accScale), 60, 230);
            byte ag = (byte)Math.Clamp((int)(g * accScale), 60, 230);
            byte ab = (byte)Math.Clamp((int)(b * accScale), 60, 235);
            accentTop = EGui.UIProxy.StyleConfig.Rgba(ar, ag, ab, 255);
        }

        public string BreakerName = "";
        public unsafe void DrawNode(ImDrawList cmdlist, TtNodeBase node)
        {
            var style = ImGuiAPI.GetStyle();
            var framePaddingStore = style->FramePadding;
            style->FramePadding = framePaddingStore / mGraph.ScaleVPWithDpiScale;

            if(node.LayoutDirty)
            {
                node.UpdateLayout();
                node.LayoutDirty = false;
            }
            var styles = UNodeGraphStyles.DefaultStyles;
            var nodePos = node.Position;// * ImGuiAPI.GetWindowViewport()->DpiScale;
            var nodeStart = CanvasToDraw(nodePos);
            var nodeEnd = CanvasToDraw(nodePos + node.Size);

            if (node.ParentGraph != null)
                ImGuiAPI.SetWindowFontScale(1.0f / node.ParentGraph.ScaleVPWithDpiScale);

            var font = ImGuiAPI.GetDrawListFont(cmdlist);

            var uiCfg = EGui.UIProxy.StyleConfig.Instance;
            var invScale = 1.0f / MathF.Max(0.25f, mGraph.ScaleVPWithDpiScale);
            var rounding = Math.Clamp(6.0f * invScale, 3.0f, 10.0f);

            var shadowOffset = new Vector2(0.0f, 4.0f * invScale);
            var shadowPad = new Vector2(4.0f * invScale, 4.0f * invScale);
            var shMin = nodeStart - shadowPad + shadowOffset;
            var shMax = nodeEnd + shadowPad + shadowOffset;
            cmdlist.AddRectFilled(in shMin, in shMax, EGui.UIProxy.StyleConfig.Rgba(0, 0, 0, 95), rounding + 2.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);

            if (node.Selected)
            {
                var glowPad = new Vector2(3.0f * invScale, 3.0f * invScale);
                var glowMin = nodeStart - glowPad;
                var glowMax = nodeEnd + glowPad;
                cmdlist.AddRectFilled(in glowMin, in glowMax, EGui.UIProxy.StyleConfig.Rgba(52, 140, 224, 55), rounding + 2.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            }

            var bodyBg = EGui.UIProxy.StyleConfig.Rgba(26, 26, 26, 244);
            cmdlist.AddRectFilled(in nodeStart, in nodeEnd, bodyBg, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll);

            var endTitle = mGraph.CanvasToViewport(nodePos + new Vector2(node.Size.X, node.TitleHeight)) + DrawOffset;
            {//DrawTitle
                DeriveNodeHeaderColors(node.TitleColor, out var headerBg, out var accentTop);
                if (node.HasError)
                {
                    headerBg = EGui.UIProxy.StyleConfig.Rgb(0x5A2222);
                    accentTop = uiCfg.ErrorStringColor;
                }
                cmdlist.AddRectFilled(in nodeStart, in endTitle, headerBg, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersTop);
                var stripMax = new Vector2(endTitle.X, nodeStart.Y + Math.Clamp(2.5f * invScale, 1.5f, 3.5f));
                cmdlist.AddRectFilled(in nodeStart, in stripMax, accentTop, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersTop);
                var divA = new Vector2(nodeStart.X, endTitle.Y);
                var divB = new Vector2(endTitle.X, endTitle.Y);
                cmdlist.AddLine(in divA, in divB, uiCfg.BorderColor, 1.0f);

                var borderCol = node.HasError ? uiCfg.ErrorStringColor : (node.Selected ? styles.SelectedColor : uiCfg.BorderActiveColor);
                var borderThickness = node.Selected ? Math.Clamp(2.0f * invScale, 1.5f, 2.5f) : 1.0f;
                cmdlist.AddRect(in nodeStart, in nodeEnd, borderCol, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll, borderThickness);
                //var curStart = nodePos;
                //{//Draw Node Icon

                //    curStart.X += styles.IconOffset.X;
                //    var drawStart = CanvasToDraw(curStart);
                //    var drawEnd = CanvasToDraw(curStart + node.Icon.Size);
                //    DrawImage(cmdlist, node.Icon, in drawStart, in drawEnd);

                //    curStart.X += node.Icon.Size.X;
                //}

                //Draw Node Name
                var drawStart = CanvasToDraw(nodePos + styles.TitlePadding);
                if (node.Name != node.Label && !string.IsNullOrEmpty(node.Label))
                {
                    cmdlist.AddText(font, font.FontSize / mGraph.ScaleVP, &drawStart, styles.TitleTextDarkColor, node.Label, null, 0.0f, null);
                    var textSize = ImGuiAPI.CalcTextSize(node.Label, false, 0.0f);
                    drawStart.Y += textSize.Y + styles.TitleTextOffset;
                }
                if (node.HasError)
                    cmdlist.AddText(font, font.FontSize / mGraph.ScaleVP, &drawStart, styles.TitleTextErrorColor, node.Name != null ? node.Name : "none", null, 0.0f, null);
                else
                    cmdlist.AddText(font, font.FontSize / mGraph.ScaleVP, &drawStart, styles.TitleTextColor, node.Name != null ? node.Name : "none", null, 0.0f, null);
            }

            {//Draw Preview
                Vector2 prevStart = node.PrevPos;
                //prevStart.X = nodePos.X + (node.Size.X - node.PrevSize.X) * 0.5f;
                //prevStart.Y = nodePos.Y + node.TitleHeight;
                var start1 = CanvasToDraw(in prevStart);
                var end1 = CanvasToDraw(prevStart + node.PrevSize);
                node.OnPreviewDraw(in start1, in end1, cmdlist);
            }

            if (mGraph.LinkingOp.HoverPin != null)
            {
                var min = mGraph.LinkingOp.HoverPin.Position;
                Vector2 max;
                max = min + mGraph.LinkingOp.HoverPin.Size;
                min = mGraph.CanvasToViewport(min) + DrawOffset;
                max = mGraph.CanvasToViewport(max) + DrawOffset;
                cmdlist.AddRect(in min, in max, styles.HighLightColor, 0, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 2 / mGraph.ScaleVPWithDpiScale);
            }

            string lastGroup = null;
            ImGuiAPI.PushID($"{node.NodeId.ToString()}");
            Vector2 groupStart = Vector2.Zero, groupEnd = Vector2.Zero;
            for(int i=0; i<node.Inputs.Count; i++)
            {
                var inPin = node.Inputs[i];
                if (!inPin.Visible)
                    continue;

                var start = CanvasToDraw(inPin.HotPosition);
                var end = CanvasToDraw(inPin.HotPosition + inPin.HotSize);
                var pinEnd = CanvasToDraw(inPin.Position + inPin.Size);
                groupEnd = new Vector2(Math.Max(pinEnd.X, groupEnd.X), Math.Max(pinEnd.Y, groupEnd.Y));
                if (!string.IsNullOrEmpty(inPin.GroupName) && (lastGroup != inPin.GroupName))
                {
                    if (!string.IsNullOrEmpty(lastGroup))
                    {
                        cmdlist.AddLine(groupStart, new Vector2(groupEnd.X, groupStart.Y), 0xFFFFFFFF, 1);
                        cmdlist.AddLine(new Vector2(groupStart.X, groupEnd.Y), groupEnd, 0xFFFFFFFF, 1);
                        //cmdlist.AddRect(groupStart, groupEnd, 0xFF0000FF, 0, ImDrawFlags_.ImDrawFlags_None, 1);
                    }
                    groupStart = CanvasToDraw(inPin.Position);
                    groupEnd = pinEnd;
                    lastGroup = inPin.GroupName;
                }
                if(i == (node.Inputs.Count - 1))
                {
                    if (!string.IsNullOrEmpty(lastGroup))
                    {
                        cmdlist.AddLine(groupStart, new Vector2(groupEnd.X, groupStart.Y), 0xFFFFFFFF, 1);
                        cmdlist.AddLine(new Vector2(groupStart.X, groupEnd.Y), groupEnd, 0xFFFFFFFF, 1);
                        //cmdlist.AddRect(groupStart, groupEnd, 0xFF0000FF, 0, ImDrawFlags_.ImDrawFlags_None, 1);
                    }
                }
                if(inPin.ShowIcon)
                {
                    if(mGraph.PinHasLinker(inPin))
                    {
                        if (inPin.LinkDesc != null && inPin.LinkDesc.Icon != null)
                            DrawPinIcon(cmdlist, inPin.LinkDesc.Icon, start, end, true);
                        else
                            DrawPinIcon(cmdlist, styles.PinInStyle.Image, start, end, true);
                    }
                    else
                    {
                        if (inPin.LinkDesc != null && inPin.LinkDesc.DisconnectIcon != null)
                            DrawPinIcon(cmdlist, inPin.LinkDesc.DisconnectIcon, start, end, false);
                        else
                            DrawPinIcon(cmdlist, styles.PinInStyle.DisconnectImage, start, end, false);
                    }
                }
                if(!string.IsNullOrEmpty(inPin.Name) && inPin.ShowName)
                {
                    start = CanvasToDraw(inPin.NamePosition);
                    if(node.CodeExcept != null && node.CodeExcept.ErrorPin == inPin)
                        cmdlist.AddText(font, font.FontSize / mGraph.ScaleVP, &start, styles.TitleTextErrorColor, inPin.Name, null, 0.0f, null);
                    else
                        cmdlist.AddText(font, font.FontSize / mGraph.ScaleVP, &start, styles.TitleTextColor, inPin.Name, null, 0.0f, null);
                }
				if (inPin.EditValue != null)
                {
                    //var p0 = CanvasToDraw(inPin.EditValuePosition) - ImGuiAPI.GetWindowPos();
                    //ImGuiAPI.SetCursorPos(p0);
                    //var p1 = ImGuiAPI.GetCursorPos();
                    //ImGuiAPI.Dummy(in Vector2.Zero);
                    //var p2 = ImGuiAPI.GetCursorPos();

                    //SetCursorPos在超出内容区域后，Dummy会强行修正，导致GetCursorPos对不上
                    //所以类似graph这种基本依靠自绘制的系统，SetCursorScreenPos才是最可靠的
                    var pos = CanvasToDraw(inPin.EditValuePosition);
                    ImGuiAPI.SetCursorScreenPos(pos);
                    pos.Y -= style->FramePadding.Y;
                    var pos1 = ImGuiAPI.GetCursorScreenPos();
                    inPin.EditValue.OnDraw(node, inPin, styles, 1/mGraph.ScaleVPWithDpiScale, false);
                }
            }
            ImGuiAPI.PopID();

            foreach (var i in node.Outputs)
            {
                if (!i.Visible)
                    continue;
                var start = CanvasToDraw(i.HotPosition);
                var end = CanvasToDraw(i.HotPosition + i.HotSize);
                if(i.ShowIcon)
                {
                    if (mGraph.PinHasLinker(i))
                    {
                        if (i.LinkDesc != null && i.LinkDesc.Icon != null)
                            DrawPinIcon(cmdlist, i.LinkDesc.Icon, start, end, true);
                        else
                            DrawPinIcon(cmdlist, styles.PinInStyle.Image, start, end, true);
                    }
                    else
                    {
                        if (i.LinkDesc != null && i.LinkDesc.DisconnectIcon != null)
                            DrawPinIcon(cmdlist, i.LinkDesc.DisconnectIcon, start, end, false);
                        else
                            DrawPinIcon(cmdlist, styles.PinInStyle.DisconnectImage, start, end, false);
                    }
                }
                if (!string.IsNullOrEmpty(i.Name) && i.ShowName)
                {
                    start = CanvasToDraw(i.NamePosition);
                    if(node.CodeExcept != null && node.CodeExcept.ErrorPin == i)
                        cmdlist.AddText(font, font.FontSize / mGraph.ScaleVP, &start, styles.TitleTextErrorColor, i.Name, null, 0.0f, null);
                    else
                        cmdlist.AddText(font, font.FontSize / mGraph.ScaleVP, &start, styles.TitleTextColor, i.Name, null, 0.0f, null);
                }
            }

            if (mGraph.LinkingOp.IsDraging)
            {
                DrawLinkingOp(cmdlist);
            }
            DrawPreorderLink(cmdlist);

            // breaker point
            if (node is IBreakableNode)
            {
                var breakableNode = node as IBreakableNode;
                int circleSegments = 36;
                uint circleBG = 0xFF0000FF;
                uint circleBorder = 0xFF000000;
                float borderThickness = 2 / mGraph.ScaleVPWithDpiScale;
                float circleRadius = 12 / mGraph.ScaleVPWithDpiScale;
                switch(breakableNode.BreakerState)
                {
                    case EBreakerState.Enable:
                        cmdlist.AddCircleFilled(in nodeStart, circleRadius, circleBG, circleSegments);
                        cmdlist.AddCircle(in nodeStart, circleRadius, circleBorder, circleSegments, borderThickness);
                        break;
                    case EBreakerState.Disable:
                        cmdlist.AddCircle(in nodeStart, circleRadius - 2, circleBG, circleSegments, borderThickness + 1);
                        cmdlist.AddCircle(in nodeStart, circleRadius - 4, circleBorder, circleSegments, 1);
                        cmdlist.AddCircle(in nodeStart, circleRadius, circleBorder, circleSegments, 1);
                        break;
                    case EBreakerState.Hidden:
                        break;
                }

                if(BreakerName == breakableNode.BreakerName)
                {
                    var breakpointImg = TtEngine.Instance.UIProxyManager[styles.BreakpointNodeImg] as EGui.UIProxy.ImageProxy;
                    if (breakpointImg != null)
                    {
                        var imgSize = new Vector2(50.0f, 50.0f) / mGraph.ScaleVPWithDpiScale;
                        var posStart = nodeStart + new Vector2((nodeEnd.X - nodeStart.X - imgSize.X) * 0.5f, -imgSize.Y);
                        var posEnd = posStart + imgSize;
                        breakpointImg.OnDraw(cmdlist, posStart, posEnd, 0xFFFFFFFF);
                    }

                    var execNode = node as IBeforeExecNode;
                    if(execNode != null)
                    {
                        execNode.LightDebuggerLine();
                    }
                }

                Vector2 circleStart = nodeStart - new Vector2(circleRadius, circleRadius);
                Vector2 circleEnd = nodeStart + new Vector2(circleRadius, circleRadius);
                if(ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Left, false) && ImGuiAPI.IsMouseHoveringRect(circleStart, circleEnd, true))
                {
                    switch(breakableNode.BreakerState)
                    {
                        case EBreakerState.Enable:
                            breakableNode.BreakerState = EBreakerState.Disable;
                            break;
                        case EBreakerState.Disable:
                            breakableNode.BreakerState = EBreakerState.Enable;
                            break;
                    }
                }
            }

            node.OnAfterDraw(styles, cmdlist);
            ImGuiAPI.SetWindowFontScale(1.0f);
            style->FramePadding = framePaddingStore;
        }
        public void DrawLinker(ImDrawList cmdlist, TtPinLinker linker)
        {
            var styles = UNodeGraphStyles.DefaultStyles;

            float thicknessDelta = 1.5f;
            var lineColor = styles.LinkerColor;
            var thinkness = styles.LinkerThinkness;
            if (linker.InDebuggerLine)
                lineColor = MacrossStyles.Instance.DebugLineColor;
            else if (linker.OutPin.LinkDesc != null)
            {
                if(mGraph.LinkingOp.HoverPin != null)
                {
                    if (mGraph.LinkingOp.HoverPin == linker.OutPin || mGraph.LinkingOp.HoverPin == linker.InPin)
                    {
                        lineColor = LinkDesc.GetHighlight(linker.OutPin.LinkDesc.LineColor);
                        thinkness = linker.OutPin.LinkDesc.LineThinkness * thicknessDelta;
                    }
                    else
                    {
                        lineColor = LinkDesc.GetLowLight(linker.OutPin.LinkDesc.LineColor);
                        thinkness = linker.OutPin.LinkDesc.LineThinkness * thicknessDelta;
                    }
                }
                else
                {
                    if (linker.ShowState == TtPinLinker.EShowState.Hide)
                    {
                        return;
                    }
                    lineColor = linker.OutPin.LinkDesc.LineColor;
                    thinkness = linker.OutPin.LinkDesc.LineThinkness;
                }
            }
            else if (linker.InPin.LinkDesc != null)
            {
                if(mGraph.LinkingOp.HoverPin != null)
                {
                    if (mGraph.LinkingOp.HoverPin == linker.OutPin || mGraph.LinkingOp.HoverPin == linker.InPin)
                    {
                        lineColor = LinkDesc.GetHighlight(linker.InPin.LinkDesc.LineColor);
                        thinkness = linker.InPin.LinkDesc.LineThinkness * thicknessDelta;
                    }
                    else
                    {
                        lineColor = LinkDesc.GetLowLight(linker.InPin.LinkDesc.LineColor);
                        thinkness = linker.InPin.LinkDesc.LineThinkness * thicknessDelta;
                    }
                }
                else
                {
                    lineColor = linker.InPin.LinkDesc.LineColor;
                    thinkness = linker.InPin.LinkDesc.LineThinkness;
                }
            }

            // Alt编辑模式下悬停的连线加亮, 提示"现在对这条线操作"
            if (mGraph.LinkEditHoverLinker == linker)
            {
                lineColor = LinkDesc.GetHighlight(lineColor);
                thinkness += 1.0f;
            }

            // 起点引脚 -> 走向点... -> 终点引脚 逐段画; 没有走向点时就是旧版的单段贝塞尔
            TtLinkRoute.BuildChain(linker, mLinkChainCache);
            for (int i = 0; i + 1 < mLinkChainCache.Count; i++)
            {
                var segStart = mLinkChainCache[i];
                var segEnd = mLinkChainCache[i + 1];
                TtLinkRoute.GetChainSegmentCtrl(mLinkChainCache, i, styles.LinkerMinDelta, styles.LinkerMaxDelta, out var ctStart, out var ctEnd);

                int num_segs = TtLinkRoute.CalcSegments(in segStart, in segEnd, styles.BezierPixelPerSegement);

                var pt1 = mGraph.CanvasToViewport(in segStart) + DrawOffset;
                var pt2 = mGraph.CanvasToViewport(in ctStart) + DrawOffset;
                var pt3 = mGraph.CanvasToViewport(in ctEnd) + DrawOffset;
                var pt4 = mGraph.CanvasToViewport(in segEnd) + DrawOffset;
                cmdlist.AddBezierCubic(in pt1, in pt2, in pt3, in pt4, lineColor, thinkness, num_segs);
            }
        }
        readonly List<Vector2> mLinkChainCache = new List<Vector2>();
        /// <summary>
        /// 连线走向点手柄: 已有走向点的连线平时只画一个小点(提示这条线是手工理过的),
        /// Alt悬停/在拖的那条线画完整手柄, 带线色空心圈为"点这里会加点"的插入预览。
        /// </summary>
        void DrawLinkRoutePoints(ImDrawList cmdlist)
        {
            var styles = UNodeGraphStyles.DefaultStyles;
            var hoverLinker = mGraph.LinkEditHoverLinker;
            for (int li = 0; li < mGraph.Linkers.Count; li++)
            {
                var linker = mGraph.Linkers[li];
                if (linker.RoutePoints.Count == 0 || linker.InPin == null || linker.OutPin == null)
                    continue;
                if (!linker.InPin.Visible || !linker.OutPin.Visible)
                    continue;

                bool hovered = linker == hoverLinker;
                TtLinkRoute.BuildChain(linker, mLinkChainCache);
                for (int i = 0; i < linker.RoutePoints.Count; i++)
                {
                    var pos = mGraph.CanvasToViewport(mLinkChainCache[i + 1]) + DrawOffset;
                    if (!hovered)
                    {
                        cmdlist.AddCircleFilled(in pos, 2.5f, 0x99FFFFFF, 8);
                        continue;
                    }
                    bool hot = i == mGraph.LinkEditHoverPoint;
                    cmdlist.AddCircleFilled(in pos, 4.5f, hot ? styles.SelectedColor : 0xFFFFFFFF, 12);
                    cmdlist.AddCircle(in pos, 6.0f, 0xCC000000, 12, 1.5f);
                }
            }
            if (hoverLinker != null && mGraph.LinkEditInsertPreview)
            {
                var pos = mGraph.CanvasToViewport(mGraph.LinkEditHitPos) + DrawOffset;
                cmdlist.AddCircle(in pos, 5.0f, styles.LinkerColor, 12, 1.5f);
            }
        }
        public void DrawLinkingOp(ImDrawList cmdlist)
        {
            var styles = UNodeGraphStyles.DefaultStyles;
            var LinkingOp = mGraph.LinkingOp;
            var p4 = mGraph.LinkingOp.BlockingEnd;
            if(mGraph.LinkingOp.HoverPin != null)
            {
                p4 = mGraph.LinkingOp.HoverPin.HotPosition + mGraph.LinkingOp.HoverPin.HotSize * 0.5f;
            }
            Vector2 p1;
            float ControlLength = 0;
            if (LinkingOp.StartPin.GetType() == typeof(PinIn))
            {
                p1 = LinkingOp.StartPin.HotPosition + LinkingOp.StartPin.HotSize * 0.5f;
                var delta = p4 - p1;
                delta.X = Math.Abs(delta.X);
                ControlLength = delta.X * 0.5f;
            }
            else
            {
                p1 = LinkingOp.StartPin.HotPosition + LinkingOp.StartPin.HotSize * 0.5f;
                var delta = p4 - p1;
                delta.X = Math.Abs(delta.X);
                ControlLength = delta.X * (-0.5f);
            }
            var p2 = new Vector2(p1.X - ControlLength, p1.Y);
            var p3 = new Vector2(p4.X + ControlLength, p4.Y);

            p1 = mGraph.CanvasToViewport(in p1);
            p2 = mGraph.CanvasToViewport(in p2);
            p3 = mGraph.CanvasToViewport(in p3);
            p4 = mGraph.CanvasToViewport(in p4);
            p1 += DrawOffset;
            p2 += DrawOffset;
            p3 += DrawOffset;
            p4 += DrawOffset;
            cmdlist.AddBezierCubic(in p1, in p2, in p3, in p4, styles.LinkerColor, 3, 30);
        }
        void DrawPreorderLink(ImDrawList cmdlist)
        {
            if (mGraph.PreOrderLinker == null)
                return;

            var styles = UNodeGraphStyles.DefaultStyles;
            if(mGraph.PreOrderPinIn != null)
            {
                var ptA = mGraph.PreOrderPinIn.HotPosition + mGraph.PreOrderPinIn.HotSize * 0.5f;
                var ptB = mGraph.PreOrderLinker.OutPin.HotPosition + mGraph.PreOrderLinker.OutPin.HotSize * 0.5f;
                ptA = mGraph.CanvasToViewport(ptA) + DrawOffset;
                ptB = mGraph.CanvasToViewport(ptB) + DrawOffset;
                cmdlist.AddLine(ptA, ptB, styles.PreOrderLinkerColor, 1);
            }
            if(mGraph.PreOrderPinOut != null)
            {
                var ptA = mGraph.PreOrderLinker.InPin.HotPosition + mGraph.PreOrderLinker.InPin.HotSize * 0.5f;
                var ptB = mGraph.PreOrderPinOut.HotPosition + mGraph.PreOrderPinOut.HotSize * 0.5f;
                ptA = mGraph.CanvasToViewport(ptA) + DrawOffset;
                ptB = mGraph.CanvasToViewport(ptB) + DrawOffset;
                cmdlist.AddLine(ptA, ptB, styles.PreOrderLinkerColor, 1);
            }
        }
        bool mCanvasMenuFilterFocused = false;
        List<Rect> mMouseInvalidAreas = new List<Rect>();
        public string CanvasMenuFilterStr = "";
        // 节点创建菜单(Canvas 菜单)自管尺寸与右下角拖拽状态:
        // 之前 child 用 ResizeX/ResizeY + popup 用 AlwaysAutoResize, 拖完 popup 自动尺寸滞后反馈,
        // 宽度涨不上去且背后残留一层旧窗口, 改为自己记录尺寸并绘制拖拽手柄.
        const float CanvasMenuMinWidth = 320.0f;
        const float CanvasMenuMinHeight = 400.0f;
        Vector2 mCanvasMenuSize = new Vector2(CanvasMenuMinWidth, CanvasMenuMinHeight);
        bool mCanvasMenuResizing = false;
        Vector2 mCanvasMenuDragStartMouse;
        Vector2 mCanvasMenuDragStartSize;

        // "Find Node" 弹窗状态: 按名字(Name/Label)模糊过滤, 点击结果 FocusToNode 居中+选中。
        bool mFindNodeOpen = false;
        bool mFindNodeFirstOpen = false;
        bool mFindNodeSearchFocused = false;
        string mFindNodeStr = "";
        void DrawFindNodePopup()
        {
            if (!mFindNodeOpen || mGraph == null)
                return;

            ImGuiAPI.OpenPopup("FindNodePopup", ImGuiPopupFlags_.ImGuiPopupFlags_None);
            if (ImGuiAPI.BeginPopup("FindNodePopup",
                ImGuiWindowFlags_.ImGuiWindowFlags_AlwaysAutoResize |
                ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar |
                ImGuiWindowFlags_.ImGuiWindowFlags_NoSavedSettings |
                ImGuiWindowFlags_.ImGuiWindowFlags_NoScrollbar))
            {
                var drawList = ImGuiAPI.GetWindowDrawList();
                if (mFindNodeFirstOpen)
                {
                    ImGuiAPI.SetKeyboardFocusHere(0);
                    mFindNodeFirstOpen = false;
                }
                EGui.UIProxy.SearchBarProxy.OnDraw(ref mFindNodeSearchFocused, in drawList, "node name", ref mFindNodeStr, 260);

                var filter = string.IsNullOrEmpty(mFindNodeStr) ? "" : mFindNodeStr.ToLower();
                TtNodeBase firstMatch = null;
                var wsize = new Vector2(260, 320);
                var id = ImGuiAPI.GetID("FindNodeList");
                if (ImGuiAPI.BeginChild(id, wsize, ImGuiChildFlags_.ImGuiChildFlags_None,
                    ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar |
                    ImGuiWindowFlags_.ImGuiWindowFlags_NoSavedSettings))
                {
                    for (int i = 0; i < mGraph.Nodes.Count; i++)
                    {
                        var n = mGraph.Nodes[i];
                        var name = n.Name ?? "";
                        var label = n.Label;
                        if (filter.Length > 0 &&
                            !name.ToLower().Contains(filter) &&
                            !(!string.IsNullOrEmpty(label) && label.ToLower().Contains(filter)))
                            continue;
                        if (firstMatch == null)
                            firstMatch = n;
                        var display = (string.IsNullOrEmpty(label) || label == name) ? name : $"{label} ({name})";
                        if (ImGuiAPI.Selectable($"{display}##findnode{n.NodeId}", false, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, in Vector2.Zero))
                        {
                            mGraph.FocusToNode(n);
                            mFindNodeOpen = false;
                            ImGuiAPI.CloseCurrentPopup();
                        }
                    }
                }
                ImGuiAPI.EndChild();

                // 回车直接定位到第一个匹配项
                if (firstMatch != null && ImGuiAPI.IsKeyPressed(ImGuiKey.ImGuiKey_Enter, false))
                {
                    mGraph.FocusToNode(firstMatch);
                    mFindNodeOpen = false;
                    ImGuiAPI.CloseCurrentPopup();
                }
                ImGuiAPI.EndPopup();
            }
            else
            {
                // 弹窗被点击外部等方式关闭, 同步标志
                mFindNodeOpen = false;
            }
        }

        public void DrawPopMenu()
        {
            if (mGraph.CurMenuType == TtNodeGraph.EGraphMenu.None)
                return;

            var styles = UNodeGraphStyles.DefaultStyles;
            // 只在"新按下"的点击落到菜单外时关闭菜单。
            // 不能用 IsMouseDown: 拖动菜单右下角/右边缘调整大小时, 鼠标移出上一帧
            // 的弹窗矩形就会判定为点到外面, 菜单被关掉且后续拖拽落到 graph 上。
            if (ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Left, false) ||
                ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Right, false))
            {
                var pos = ImGuiAPI.GetMousePos();
                bool contain = false;
                for(int i=0; i<mMouseInvalidAreas.Count; i++)
                {
                    contain |= mMouseInvalidAreas[i].Contains(pos);
                }
                if(!contain)
                {
                    mGraph.LinkingOp.StartPin = null;
                    mGraph.CurMenuType = TtNodeGraph.EGraphMenu.None;
                    return;
                }
            }
            //if (ImGuiAPI.BeginPopupContextWindow(null, ImGuiPopupFlags_.ImGuiPopupFlags_MouseButtonLeft) ||
            //    ImGuiAPI.BeginPopupContextWindow(null, ImGuiPopupFlags_.ImGuiPopupFlags_MouseButtonRight))
            ImGuiAPI.OpenPopup("GraphContextMenu", ImGuiPopupFlags_.ImGuiPopupFlags_None);
            bool isCanvasMenu = mGraph.CurMenuType == TtNodeGraph.EGraphMenu.Canvas;
            if (isCanvasMenu)
            {
                // Canvas 菜单尺寸由 mCanvasMenuSize 托管(最小 320x400), 允许拖右下角放大/缩小.
                ImGuiAPI.SetNextWindowSize(in mCanvasMenuSize, ImGuiCond_.ImGuiCond_Always);
            }
            var popupFlags = ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar |
                ImGuiWindowFlags_.ImGuiWindowFlags_NoSavedSettings |
                ImGuiWindowFlags_.ImGuiWindowFlags_NoScrollbar |
                ImGuiWindowFlags_.ImGuiWindowFlags_NoNav;
            if (isCanvasMenu)
                // NoMove: 拖右下角手柄改尺寸时鼠标落在 popup 背景上, 不加会触发 ImGui 自带的拖窗口移动,
                // 表现为一边变大一边跟着鼠标跑.
                popupFlags |= ImGuiWindowFlags_.ImGuiWindowFlags_NoResize | ImGuiWindowFlags_.ImGuiWindowFlags_NoMove;
            else
                popupFlags |= ImGuiWindowFlags_.ImGuiWindowFlags_AlwaysAutoResize;
            if(ImGuiAPI.BeginPopup("GraphContextMenu", popupFlags))
            {
                mGraph.OnBeforeDrawMenu(styles);

                if(mGraph.FirstSetCurMenuType)
                {
                    mSelectQuickMenuIdx = 0;
                }

                switch (mGraph.CurMenuType)
                {
                    case TtNodeGraph.EGraphMenu.Canvas:
                        {
                            if(mMouseInvalidAreas.Count != 2)
                            {
                                mMouseInvalidAreas.Clear();
                                mMouseInvalidAreas.Add(Rect.DefaultRect);
                                mMouseInvalidAreas.Add(Rect.DefaultRect);
                            }
                            {
                                var pos = ImGuiAPI.GetWindowPos();
                                var size = ImGuiAPI.GetWindowSize();
                                mMouseInvalidAreas[0] = new Rect(pos.X, pos.Y, size.X, size.Y);

                                var width = ImGuiAPI.GetWindowContentRegionWidth();//ImGuiAPI.GetWindowWidth();
                                var drawList = ImGuiAPI.GetWindowDrawList();
                                if(mGraph.FirstSetCurMenuType)
                                {
                                    ImGuiAPI.SetKeyboardFocusHere(0);
                                    mGraph.CanvasMenus.SetIsExpanded(false, true);
                                    CanvasMenuFilterStr = "";
                                    mCanvasMenuResizing = false;
                                }

                                EGui.UIProxy.SearchBarProxy.OnDraw(ref mCanvasMenuFilterFocused, in drawList, "search item", ref CanvasMenuFilterStr, width);
                                // 菜单尺寸由 mCanvasMenuSize 托管(最小 320x400), popup 侧 SetNextWindowSize 在拖拽后下一帧生效.
                                // 内部 child 只负责占满内容区并滚动(超出部分横向/纵向滚动条), 不再使用 ImGui 自带的 ResizeX/ResizeY.
                                var id = ImGuiAPI.GetID("GraphContextMenu");
                                if(ImGuiAPI.BeginChild(id, Vector2.Zero, ImGuiChildFlags_.ImGuiChildFlags_Borders,
                                    ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar |
                                    ImGuiWindowFlags_.ImGuiWindowFlags_NoSavedSettings |
                                    ImGuiWindowFlags_.ImGuiWindowFlags_HorizontalScrollbar))
                                {
                                    if (mGraph.CanvasMenuDirty)
                                    {
                                        mGraph.UpdateCanvasMenus();
                                        mGraph.CanvasMenuDirty = false;
                                    }
                                    var cmdList = ImGuiAPI.GetWindowDrawList();
                                    mCurrentQuickMenuIdx = 0;
                                    for(var childIdx = 0; childIdx < mGraph.CanvasMenus.SubMenuItems.Count; childIdx++)
                                        TtMenuItem.Draw(mGraph.CanvasMenus.SubMenuItems[childIdx], this, mGraph.PopMenuPressObject, CanvasMenuFilterStr.ToLower(), in cmdList, ref mSelectQuickMenuIdx, ref mCurrentQuickMenuIdx, MenuPostAction);
                                }
                                ImGuiAPI.EndChild();

                                // 右下角拖拽手柄: 手动调整菜单尺寸, 最小锁定初始值.
                                const float gripSize = 16.0f;
                                var gripMax = pos + size;
                                var gripMin = gripMax - new Vector2(gripSize, gripSize);
                                bool gripHovered = ImGuiAPI.IsMouseHoveringRect(in gripMin, in gripMax, false);
                                if (gripHovered && ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Left, false))
                                {
                                    mCanvasMenuResizing = true;
                                    mCanvasMenuDragStartMouse = ImGuiAPI.GetMousePos();
                                    mCanvasMenuDragStartSize = mCanvasMenuSize;
                                }
                                if (mCanvasMenuResizing)
                                {
                                    if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left))
                                    {
                                        var delta = ImGuiAPI.GetMousePos() - mCanvasMenuDragStartMouse;
                                        mCanvasMenuSize = new Vector2(MathF.Max(CanvasMenuMinWidth, mCanvasMenuDragStartSize.X + delta.X),
                                            MathF.Max(CanvasMenuMinHeight, mCanvasMenuDragStartSize.Y + delta.Y));
                                    }
                                    else
                                    {
                                        mCanvasMenuResizing = false;
                                    }
                                }
                                var cfg = EGui.UIProxy.StyleConfig.Instance;
                                var gripColor = (mCanvasMenuResizing || gripHovered) ? cfg.AccentHoveredColor : cfg.TextDisableColor;
                                for (int i = 0; i < 3; i++)
                                {
                                    float off = 4.0f + i * 4.0f;
                                    drawList.AddLine(new Vector2(gripMax.X - gripSize + off, gripMax.Y - 3.0f),
                                        new Vector2(gripMax.X - 3.0f, gripMax.Y - gripSize + off), gripColor, 1.5f);
                                }
                            }
                        }
                        break;
                    case TtNodeGraph.EGraphMenu.Node:
                        if (mMouseInvalidAreas.Count != 1)
                        {
                            mMouseInvalidAreas.Clear();
                            mMouseInvalidAreas.Add(Rect.DefaultRect);
                        }
                        {
                            var pos = ImGuiAPI.GetWindowPos();
                            var size = ImGuiAPI.GetWindowSize();
                            mMouseInvalidAreas[0] = new Rect(pos.X, pos.Y, size.X, size.Y);

                            if (mGraph.NodeMenuDirty)
                            {
                                mGraph.UpdateNodeMenus();
                                var node = mGraph.PopMenuPressObject as IBreakableNode;
                                if(node != null)
                                {
                                    node.AddMenuItems(mGraph.NodeMenus);
                                }
                                mGraph.NodeMenuDirty = false;
                            }
                            var cmdList = ImGuiAPI.GetWindowDrawList();
                            for (var childIdx = 0; childIdx < mGraph.NodeMenus.SubMenuItems.Count; childIdx++)
                                TtMenuItem.Draw(mGraph.NodeMenus.SubMenuItems[childIdx], this, mGraph.PopMenuPressObject, "".ToLower(), in cmdList, ref mSelectQuickMenuIdx, ref mCurrentQuickMenuIdx, MenuPostAction, TtMenuItem.EMenuStyle.Menu);
                        }
                        break;
                    case TtNodeGraph.EGraphMenu.Pin:
                        {
                            if (mMouseInvalidAreas.Count != 1)
                            {
                                mMouseInvalidAreas.Clear();
                                mMouseInvalidAreas.Add(Rect.DefaultRect);
                            }
                            {
                                var pos = ImGuiAPI.GetWindowPos();
                                var size = ImGuiAPI.GetWindowSize();
                                mMouseInvalidAreas[0] = new Rect(pos.X, pos.Y, size.X, size.Y);

                                if (mGraph.PinMenuDirty)
                                {
                                    mGraph.UpdatePinMenus();
                                    mGraph.PinMenuDirty = false;
                                }
                                var cmdList = ImGuiAPI.GetWindowDrawList();
                                for (var childIdx = 0; childIdx < mGraph.PinMenus.SubMenuItems.Count; childIdx++)
                                    TtMenuItem.Draw(mGraph.PinMenus.SubMenuItems[childIdx], this, mGraph.PopMenuPressObject, "".ToLower(), in cmdList, ref mSelectQuickMenuIdx, ref mCurrentQuickMenuIdx, MenuPostAction, TtMenuItem.EMenuStyle.Menu);
                                var pressPin = mGraph.PopMenuPressObject as NodePin;
                                if (pressPin != null && pressPin.HostNode != null)
                                {
                                    pressPin.HostNode.OnShowPinMenu(pressPin);
                                }
                            }
                        }
                        break;
                    case TtNodeGraph.EGraphMenu.Object:
                        {
                            if (mMouseInvalidAreas.Count != 2)
                            {
                                mMouseInvalidAreas.Clear();
                                mMouseInvalidAreas.Add(Rect.DefaultRect);
                                mMouseInvalidAreas.Add(Rect.DefaultRect);
                            }
                            {
                                var pos = ImGuiAPI.GetWindowPos();
                                var size = ImGuiAPI.GetWindowSize();
                                mMouseInvalidAreas[0] = new Rect(pos.X, pos.Y, size.X, size.Y);

                                if (mGraph.PinLinkMenuDirty)
                                {
                                    mGraph.UpdatePinLinkMenu();
                                    mGraph.PinLinkMenuDirty = false;
                                }
                                var width = ImGuiAPI.GetColumnWidth(0);
                                var drawList = ImGuiAPI.GetWindowDrawList();
                                if (mGraph.FirstSetCurMenuType)
                                {
                                    ImGuiAPI.SetKeyboardFocusHere(0);
                                    CanvasMenuFilterStr = "";
                                    mGraph.ObjectMenus.SetIsExpanded(false, true);
                                }

                                //var cmdList = ImGuiAPI.GetWindowDrawList();
                                EGui.UIProxy.SearchBarProxy.OnDraw(ref mCanvasMenuFilterFocused, in drawList, "search item", ref CanvasMenuFilterStr, width);
                                for (var childIdx = 0; childIdx < mGraph.ObjectMenus.SubMenuItems.Count; childIdx++)
                                    TtMenuItem.Draw(mGraph.ObjectMenus.SubMenuItems[childIdx], this, mGraph.PopMenuPressObject, CanvasMenuFilterStr.ToLower(), in drawList, ref mSelectQuickMenuIdx, ref mCurrentQuickMenuIdx, MenuPostAction);
                            }
                        }
                        break;
                    default:
                        break;
                };
                mGraph.OnAfterDrawMenu(styles);

                if (ImGuiAPI.IsKeyPressed(ImGuiKey.ImGuiKey_UpArrow, true))
                {
                    mSelectQuickMenuIdx--;
                    if (mSelectQuickMenuIdx < 0)
                        mSelectQuickMenuIdx = 0;
                }
                if (ImGuiAPI.IsKeyPressed(ImGuiKey.ImGuiKey_DownArrow, true))
                {
                    mSelectQuickMenuIdx++;
                    if (mSelectQuickMenuIdx >= mCurrentQuickMenuIdx)
                        mSelectQuickMenuIdx = mCurrentQuickMenuIdx - 1;
                }

                mGraph.FirstSetCurMenuType = false;
            }
            ImGuiAPI.EndPopup();
            //else
            //{
            //    mGraph.CurMenuType = UNodeGraph.EGraphMenu.None;
            //}
        }
        int mSelectQuickMenuIdx = 0;
        int mCurrentQuickMenuIdx = 0;
        void MenuPostAction(TtMenuItem menuItem)
        {
            mGraph.CurMenuType = TtNodeGraph.EGraphMenu.None;
            mGraph.LinkingOp.Reset();
        }
    }
}
