using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using EngineNS.EGui.Controls;
using EngineNS.GamePlay;
using EngineNS.GamePlay.Scene;
using EngineNS.Graphics.Mesh;
using EngineNS.Graphics.Pipeline;
using EngineNS.Rtti;
using EngineNS.Thread;
using EngineNS.Thread.Async;

namespace EngineNS.Editor.Forms
{
    public class TtSceneEditorOutliner : TtWorldOutliner
    {
        public TtSceneEditorOutliner(EGui.Slate.TtWorldViewportSlate viewport, bool regRoot)
            : base(viewport, regRoot)
        {

        }
    }
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public partial class TtSceneEditor : Editor.IAssetEditor, ITickable, IRootForm
    {
        public int GetTickOrder()
        {
            return 0;
        }
        public class TtSceneEditorViewport : EGui.Slate.TtWorldViewportSlate
        {
            static TtSceneEditorViewport()
            {
                // 注册 SceneEditor 专用的交互模式。
                // TtWorldViewportSlate.Initialize 末尾会调用 ReCreateInteractiveModes(),
                // QueryModeInfo 沿类型继承链收集所有注册的 mode, 这里注册的 mode
                // 会自动被实例化并设为 CurrentIntercativeMode。
                TtEngine.Instance.InteractiveModeManager
                    .RegisterMode<TtSceneEditorViewport, TtSceneEditorInteractiveMode>();
                // 地形高度笔刷模式。注册后自动出现在 Mode 下拉里 (DrawInteractiveModeCombo),
                // 切进去才接管左键, 不影响默认的选择/gizmo 操作。
                TtEngine.Instance.InteractiveModeManager
                    .RegisterMode<TtSceneEditorViewport, Bricks.Terrain.CDLOD.TtTerrainEditorInteractiveMode>();
            }

            public TtSceneEditor HostEditor;

            public TtSceneEditorViewport()
            {
                // SceneEditor 把 InteractiveMode 切换 Combo 画在自己的工具栏上
                // (TtSceneEditor.DrawInteractiveModeCombo), 所以禁用基类
                // 在视口 UI 区自动画的同款 Combo, 避免出现两个重复的下拉框。
                ShowInteractiveModeCombo = false;
            }

            public override void OnHitproxyDoubleClick(Graphics.Pipeline.IProxiable proxy)
            {
                if (proxy is TtBezierSplineNode.TtSplinePoint splineElement)
                {
                    var owner = splineElement.OwnerNode;
                    if (owner == null)
                        return;
                    // 单击控制点进入子元素编辑；双击则退出该编辑状态并恢复所属节点的
                    // Outliner、Inspector、描边与 Gizmo 选择。
                    OnHitproxySelectedMulti(true, owner);
                    owner.OnDoubleClick();
                    return;
                }
                base.OnHitproxyDoubleClick(proxy);
            }

            public override void OnHitproxySelected(Graphics.Pipeline.IProxiable proxy)
            {
                // 点击视口空白处 (proxy == null) 时, 拾取没命中任何对象。
                // 通行编辑器约定 (Unity / Unreal / Godot) 是: 空白处单击属于易误触操作,
                // 不应清空 outliner 里的当前选择, 否则用户在 outliner 里选了一个 node、
                // 不小心在视口空白点一下, 选中和 NodeDetail (NodeInspector.Target) 都会
                // 跟着丢失, 体验很差。
                //
                // 历史 bug: 这里直接把 null 传给后续的 OnHitproxySelectedMulti(clearPre=true, null)
                // 时, proxies 是 [null] 而不是空数组, 长度判 == 0 不成立 -> 走 else 分支
                // -> clearPre 把 mWorldOutliner.SelectedNodes 全部清掉 -> NodeInspector.Target
                // 也被赋成空列表, 这就是用户看到的 "点空白选中丢失" 的现象。
                //
                // 另外 Ctrl 路径下原代码会直接访问 proxy.Selected, proxy 为 null 时 NRE。
                // 在这里统一早返回, 保持当前选择不变。如果后续要加 "空白点击取消选择"
                // 的语义, 应另走显式路径 (Esc / 右键菜单), 不要再绑回易误触的左键空白点。
                if (proxy == null)
                    return;
                if (proxy is TtBezierSplineNode.TtSplinePoint)
                {
                    OnHitproxySelectedMulti(true, proxy);
                    return;
                }

                if(TtEngine.Instance.InputSystem.IsCtrlKeyDown())
                {
                    if (proxy.Selected)
                        OnHitproxyUnSelectedMulti(proxy);
                    else
                        OnHitproxySelectedMulti(false, proxy);
                }
                else
                {
                    OnHitproxySelectedMulti(true, proxy);
                }

                //var edtorPolicy = this.RenderPolicy as Graphics.Pipeline.URenderPolicy;
                //if (edtorPolicy != null)
                //{
                //    if (proxy == null)
                //    {
                //        //if (this.IsHoverGuiItem == false)
                //        edtorPolicy.PickedProxiableManager.ClearSelected();
                //    }
                //    else
                //    {
                //        edtorPolicy.PickedProxiableManager.Selected(proxy);
                //    }
                //}

                //var node = proxy as GamePlay.Scene.UNode;
                //mAxis.SetSelectedNodes(node);


                //if (proxy == null)
                //{
                //    this.ShowBoundVolumes(true, false, null);
                //    //return;
                //}
                //var node = proxy as GamePlay.Scene.UNode;
                //if (node != null)
                //{
                //    this.ShowBoundVolumes(true, true, node);
                //}

                //if(HostEditor.mWorldOutliner.SelectedNodes.Contains)
                //NodeInspector.Target = HostEditor.mWorldOutliner.SelectedNodes;// proxy;
            }
            public override void OnHitproxyUnSelectedMulti(params IProxiable[] proxies)
            {
                if (proxies != null)
                {
                    for (int i = 0; i < proxies.Length; i++)
                    {
                        if (proxies[i] is TtBezierSplineNode.TtSplinePoint)
                        {
                            HostEditor?.ClearSplineElementSelection(true);
                            return;
                        }
                    }
                }
                base.OnHitproxyUnSelectedMulti(proxies);

                foreach(var prox in proxies)
                {
                    var uNode = prox as TtNode;
                    if (uNode == null)
                        continue;
                    uNode.Selected = false;
                    HostEditor.mWorldOutliner.SelectedNodes.Remove(uNode);
                }
                Axis?.SetSelectedNodes(HostEditor.mWorldOutliner.SelectedNodes);
            }
            public override void OnHitproxySelectedMulti(bool clearPre, params IProxiable[] proxies)
            {
                if (proxies != null)
                {
                    for (int i = 0; i < proxies.Length; i++)
                    {
                        if (proxies[i] is TtBezierSplineNode.TtSplinePoint splineElement)
                        {
                            HostEditor?.SelectSplineElement(splineElement);
                            return;
                        }
                    }
                }
                HostEditor?.ClearSplineElementSelection(false);
                base.OnHitproxySelectedMulti(clearPre, proxies);

                if (proxies == null || proxies.Length == 0)
                    ShowBoundVolumes(true, false, null);
                else
                {
                    ShowBoundVolumes(true, false, null);
                    for(int i=0; i<proxies.Length; i++)
                    {
                        var node = proxies[i] as TtNode;
                        if (node == null)
                            continue;
                        if (node.Selected)
                            continue;

                        this.ShowBoundVolumes(false, true, node);
                    }
                }

                if(clearPre)
                {
                    for(int i=0; i<HostEditor.mWorldOutliner.SelectedNodes.Count; i++)
                    {
                        HostEditor.mWorldOutliner.SelectedNodes[i].Selected = false;
                    }
                    HostEditor.mWorldOutliner.SelectedNodes.Clear();
                    for(int i=0; i<proxies.Length; i++)
                    {
                        var uNode = proxies[i] as TtNode;
                        if (uNode == null)
                            continue;
                        uNode.Selected = true;
                        HostEditor.mWorldOutliner.SelectedNodes.Add(uNode);
                    }
                }
                else
                {
                    List<TtNode> needAddNodes = new List<TtNode>();
                    foreach(var i in proxies)
                    {
                        var n = i as TtNode;
                        if (n == null)
                            continue;
                        bool bFind = false;
                        foreach(var j in HostEditor.mWorldOutliner.SelectedNodes)
                        {
                            if (n == j)
                            {
                                bFind = true;
                                break;
                            }
                        }
                        if (bFind == false)
                        {
                            needAddNodes.Add(n);
                        }
                    }
                    var needDelNodes = new List<TtNode>();
                    foreach (var i in HostEditor.mWorldOutliner.SelectedNodes)
                    {
                        bool bFind = false;
                        foreach (var j in proxies)
                        {
                            var n = j as TtNode;
                            if (n == null)
                                continue;
                            if (n == j)
                            {
                                bFind = true;
                                break;
                            }
                        }
                        if (bFind == false)
                        {
                            needDelNodes.Add(i);
                        }
                    }
                    //var needDelNodes = HostEditor.mWorldOutliner.SelectedNodes.Except(proxies);
                    //System.Diagnostics.Debug.Assert(HostEditor.mWorldOutliner.SelectedNodes != needDelNodes);
                    
                    foreach (var node in needDelNodes)
                    {
                        var uNode = node as TtNode;
                        if (uNode == null)
                            continue;
                        uNode.Selected = false;
                        HostEditor.mWorldOutliner.SelectedNodes.Remove(uNode);
                    }
                    foreach(var node in needAddNodes)
                    {
                        var uNode = node as TtNode;
                        if (uNode == null)
                            continue;
                        uNode.Selected = true;
                        HostEditor.mWorldOutliner.SelectedNodes.Add(uNode);
                    }
                    //foreach(var node in proxies)
                    //{
                    //    var uNode = node as UNode;
                    //    if (uNode == null)
                    //        continue;
                    //    uNode.Selected = true;
                    //    HostEditor.mWorldOutliner.SelectedNodes.Add(uNode);
                    //}
                }
                HostEditor.NodeInspector.Target = HostEditor.mWorldOutliner.SelectedNodes; //proxies;
                Axis?.SetSelectedNodes(HostEditor.mWorldOutliner.SelectedNodes);
            }

            // 视口里按 Esc 清空选择 (Unity / Godot / Blender 通行约定)。
            // 同时清渲染层 PickedProxiableManager 让高亮也跟着去掉。
            // 走 HostEditor.DeselectAll 统一入口, 避免和 outliner 那侧的清空逻辑漂移。
            public override bool OnEvent(in Bricks.Input.Event e)
            {
                if (e.Type == Bricks.Input.EventType.KEYDOWN &&
                    e.Keyboard.Keysym.Sym == Bricks.Input.Keycode.KEY_ESCAPE &&
                    e.Keyboard.Repeat == 0 &&
                    IsViewportSlateFocused)
                {
                    HostEditor?.DeselectAll();
                    return true;
                }
                return base.OnEvent(in e);
            }
            public override bool FocusViewport()
            {
                if (HostEditor?.mWorldOutliner?.FocusSelectedNodesInViewport() == true)
                    return true;

                return base.FocusViewport();
            }
        }

        // 统一的"清空所有选择"入口: 同时清理
        //   1) outliner 选中列表 (mWorldOutliner.SelectedNodes) + 节点的 Selected 标记
        //   2) 渲染层高亮 (PickedProxiableManager.ClearSelected, 这样视口里的描边/Bound 也消失)
        //   3) 节点详情面板 (NodeInspector.Target = null, 否则面板还指着已经"逻辑取消选中"的旧列表)
        // 触发入口目前有两个: Esc 键 (TtSceneEditorViewport.OnEvent) 与 Outliner 树空白处单击
        // (TtWorldOutliner.DrawAsChildWindow / OnDraw)。
        public void DeselectAll()
        {
            ClearSplineElementSelection(false);
            if (mWorldOutliner != null)
            {
                var selected = mWorldOutliner.SelectedNodes;
                if (selected != null)
                {
                    for (int i = 0; i < selected.Count; i++)
                    {
                        if (selected[i] != null)
                            selected[i].Selected = false;
                    }
                    selected.Clear();
                }
            }

            var policy = PreviewViewport?.RenderPolicy as Graphics.Pipeline.TtRenderPolicy;
            if (policy != null && policy.PickedProxiableManager != null)
            {
                policy.PickedProxiableManager.ClearSelected();
            }

            // ShowBoundVolumes(true, false, null) 把所有节点上的 Bound 高亮关掉。
            // PreviewViewport 自身有这个方法 (基类 TtViewportSlate 提供)。
            PreviewViewport?.ShowBoundVolumes(true, false, null);

            if (NodeInspector != null)
                NodeInspector.Target = null;

            PreviewViewport?.Axis?.SetSelectedNodes(mWorldOutliner?.SelectedNodes);
        }
        [System.ComponentModel.Category("Option")]
        [ReadOnly(true)]
        public RName AssetName { get; set; }
        protected bool mVisible = true;
        public bool Visible 
        { 
            get => mVisible; 
            set => mVisible = value; 
        }
        public uint DockId { get; set; }
        ImGuiWindowClass mDockKeyClass;
        public ImGuiWindowClass DockKeyClass => mDockKeyClass;
        public ImGuiCond_ DockCond { get; set; } = ImGuiCond_.ImGuiCond_FirstUseEver;

        public virtual IO.IAsset GetAsset()
        {
            return Scene;
        }
        public GamePlay.Scene.TtScene Scene;
        public TtSceneEditorViewport PreviewViewport = new TtSceneEditorViewport();
        public TtWorldOutliner mWorldOutliner;
        EGui.Controls.TtContentBrowser mContentBrowser = new EGui.Controls.TtContentBrowser();

        public EGui.Controls.PropertyGrid.TtPropertyGrid NodeInspector = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        public EGui.Controls.PropertyGrid.TtPropertyGrid ScenePropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        public EGui.Controls.PropertyGrid.TtPropertyGrid EditorPropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();

        #region 统一Undo/Redo(开门)
        // 控制门就是是否new出历史栈: 需回退旧流程时把mEditorHistory改为null即可。
        // 属性修改由PropertyGrid拦截; gizmo拖动由TtAxis.HistoryHost封事务; 节点增删走下方helper
        public bool EnableUndoRedo => EditorHistory != null;
        public Infrastructure.TtEditorHistory EditorHistory => mEditorHistory;
        Infrastructure.TtEditorHistory mEditorHistory = new Infrastructure.TtEditorHistory();
        Infrastructure.TtEditorHistoryPanel mHistoryPanel = new Infrastructure.TtEditorHistoryPanel();

        /// <summary>
        /// 删除场景节点并记录可撤销命令; history为null时行为与直接DeleteFromScene一致。
        /// undo时恢复旧Parent并从PendingDeleteNodeFiles移除待删文件, 避免Save时误删磁盘节点文件
        /// </summary>
        public static void DeleteNodeWithHistory(Infrastructure.TtEditorHistory history, GamePlay.Scene.TtNode node)
        {
            if (node == null)
                return;
            var oldParent = node.Parent;
            var scene = node.GetNearestParentScene();
            var fileSuffix = node.NodeId.ToString() + GamePlay.Scene.TtNode.NodeExt;
            node.DeleteFromScene();
            if (history == null || history.IsApplying)
                return;
            history.PushCommand(new Infrastructure.TtDelegateCommand($"Delete Node {node.NodeName}",
                () => node.DeleteFromScene(),
                () =>
                {
                    node.Parent = oldParent;
                    scene?.PendingDeleteNodeFiles.RemoveAll((f) => f.EndsWith(fileSuffix));
                }));
        }
        /// <summary>
        /// 新建/克隆节点已挂到parent后调用, 记录可撤销命令
        /// </summary>
        public static void PushNodeCreateCommand(Infrastructure.TtEditorHistory history, GamePlay.Scene.TtNode node, string commandName)
        {
            if (history == null || history.IsApplying || node == null)
                return;
            var parent = node.Parent;
            var scene = node.GetNearestParentScene();
            var fileSuffix = node.NodeId.ToString() + GamePlay.Scene.TtNode.NodeExt;
            history.PushCommand(new Infrastructure.TtDelegateCommand($"{commandName} {node.NodeName}",
                () =>
                {
                    node.Parent = parent;
                    scene?.PendingDeleteNodeFiles.RemoveAll((f) => f.EndsWith(fileSuffix));
                },
                () => node.DeleteFromScene()));
        }
        #endregion

        #region 贝塞尔样条控制点编辑
        TtNode mSplineAxisProxyNode;
        TtBezierSplineNode.TtSplinePoint mActiveSplineElement;
        TtBezier3DSplineSnapshot mSplineDragBefore;
        TtAxis.enAxisOperationType mSplinePreviousAxisOperation;
        bool mEditingSplineElement;

        internal TtBezierSplineNode.TtSplinePoint ActiveSplineElement => mActiveSplineElement;

        async Thread.Async.TtTask InitializeSplineEditing()
        {
            if (mSplineAxisProxyNode != null || Scene == null)
                return;
            var nodeData = new TtNodeData
            {
                Name = "SplineAxisProxy",
                HitproxyType = TtHitProxy.EHitproxyType.None,
            };
            mSplineAxisProxyNode = await TtNode.SpawnNode<TtNode>(
                PreviewViewport.World.Root, null, nodeData, EBoundVolumeType.None, typeof(TtPlacement), PreviewViewport.World);
            mSplineAxisProxyNode.SetStyle(TtNode.ENodeStyles.SelfInvisible |
                TtNode.ENodeStyles.NoPickedDraw | TtNode.ENodeStyles.Transient);
            mSplineAxisProxyNode.SetRuntimeStyle(TtNode.ENodeRuntimeStyles.HideInOutliner);

            var axis = PreviewViewport?.Axis;
            if (axis != null)
            {
                axis.TransformStarted += OnSplineTransformStarted;
                axis.TransformEnded += OnSplineTransformEnded;
            }
        }

        void DisposeSplineEditing()
        {
            var axis = PreviewViewport?.Axis;
            if (axis != null)
            {
                axis.TransformStarted -= OnSplineTransformStarted;
                axis.TransformEnded -= OnSplineTransformEnded;
                axis.EnableTransformHistory = true;
            }
            mActiveSplineElement = null;
            mSplineDragBefore = null;
            if (mSplineAxisProxyNode != null)
            {
                mSplineAxisProxyNode.Parent = null;
                mSplineAxisProxyNode.Dispose();
                mSplineAxisProxyNode = null;
            }
        }

        internal void SelectSplineElement(TtBezierSplineNode.TtSplinePoint element)
        {
            var owner = element?.OwnerNode;
            if (owner == null || element.PointIndex < 0 || element.PointIndex >= owner.Spline.PointCount)
                return;

            if (mActiveSplineElement != null && mActiveSplineElement != element)
                mActiveSplineElement.Selected = false;
            mActiveSplineElement = element;

            var selected = mWorldOutliner.SelectedNodes;
            for (int i = 0; i < selected.Count; i++)
            {
                if (selected[i] != owner)
                    selected[i].Selected = false;
            }
            selected.Clear();
            owner.Selected = true;
            selected.Add(owner);
            NodeInspector.Target = selected;

            var pickedManager = (RenderPolicy as TtRenderPolicy)?.PickedProxiableManager;
            pickedManager?.ClearSelected();
            pickedManager?.Selected(element);
            owner.UpdateSplineMesh();

            if (mSplineAxisProxyNode == null)
                return;
            if (!mEditingSplineElement)
            {
                mSplinePreviousAxisOperation = PreviewViewport.Axis.AxisOperationType;
                mEditingSplineElement = true;
            }
            mSplineAxisProxyNode.Parent = PreviewViewport.World.Root;
            var localPosition = element.Position.AsDVector();
            mSplineAxisProxyNode.Placement.Position = owner.Placement.AbsTransform.TransformPosition(in localPosition);
            mSplineAxisProxyNode.Placement.Quat = Quaternion.Identity;
            mSplineAxisProxyNode.Placement.Scale = Vector3.One;
            PreviewViewport.Axis.EnableTransformHistory = false;
            // 先把选择集换成代理节点再切 Move: 上一个选中的可能是"位置无意义"的节点(平行光),
            // 那种状态下 SetAxisOperationType 会把 Move 拦住, 代理节点选上后锁定才解除
            PreviewViewport.Axis.SetSelectedNodes(new List<TtNode> { mSplineAxisProxyNode });
            PreviewViewport.Axis.SetAxisOperationType(TtAxis.enAxisOperationType.Move);
        }

        internal void ClearSplineElementSelection(bool restoreNodeAxis)
        {
            var oldOwner = mActiveSplineElement?.OwnerNode;
            if (mActiveSplineElement != null)
                mActiveSplineElement.Selected = false;
            mActiveSplineElement = null;
            mSplineDragBefore = null;

            if (mSplineAxisProxyNode != null && PreviewViewport?.World?.Root != null)
                mSplineAxisProxyNode.Parent = PreviewViewport.World.Root;
            var axis = PreviewViewport?.Axis;
            if (axis != null)
            {
                axis.EnableTransformHistory = true;
                if (mEditingSplineElement)
                    axis.SetAxisOperationType(mSplinePreviousAxisOperation);
                if (restoreNodeAxis)
                    axis.SetSelectedNodes(mWorldOutliner?.SelectedNodes);
            }
            mEditingSplineElement = false;
            oldOwner?.RequestVisualRefresh();
        }

        void OnSplineTransformStarted()
        {
            var owner = mActiveSplineElement?.OwnerNode;
            if (owner != null)
                mSplineDragBefore = owner.Spline.CreateSnapshot();
        }

        void OnSplineTransformEnded()
        {
            SyncSplineControlFromAxis();
            var owner = mActiveSplineElement?.OwnerNode;
            if (owner == null || mSplineDragBefore == null)
                return;
            var after = owner.Spline.CreateSnapshot();
            if (!SplineSnapshotsEqual(mSplineDragBefore, after))
            {
                RecordSplineSnapshotCommand(TtLocalization.Tr("Move Spline Control"), owner,
                    mSplineDragBefore, after,
                    mActiveSplineElement.PointIndex, mActiveSplineElement.ElementKind,
                    mActiveSplineElement.IsLeftTangent,
                    mActiveSplineElement.PointIndex, mActiveSplineElement.ElementKind,
                    mActiveSplineElement.IsLeftTangent);
            }
            mSplineDragBefore = null;
        }

        internal void SyncSplineControlFromAxis()
        {
            var element = mActiveSplineElement;
            var owner = element?.OwnerNode;
            if (owner == null || mSplineAxisProxyNode == null || !mEditingSplineElement)
                return;
            var worldPosition = mSplineAxisProxyNode.Placement.AbsTransform.mPosition;
            var localPosition = owner.Placement.AbsTransform.InverseTransformPosition(in worldPosition).ToSingleVector3();
            if ((localPosition - element.Position).LengthSquared() < 1e-12f)
                return;
            owner.SetControlPosition(element.PointIndex, element.ElementKind, element.IsLeftTangent, in localPosition);
        }

        internal TtBezierSplineNode GetSelectedSplineNode()
        {
            if (mActiveSplineElement?.OwnerNode != null)
                return mActiveSplineElement.OwnerNode;
            var selected = mWorldOutliner?.SelectedNodes;
            if (selected != null && selected.Count == 1)
                return selected[0] as TtBezierSplineNode;
            return null;
        }

        internal bool InsertSplinePointAfterSelection()
        {
            var element = mActiveSplineElement;
            return InsertSplinePointAfter(element?.OwnerNode, element?.PointIndex ?? -1,
                element?.ElementKind ?? TtBezierSplineNode.ESplineElementKind.Anchor,
                element?.IsLeftTangent ?? false);
        }

        internal bool InsertSplinePointAfter(TtBezierSplineNode owner, int pointIndex,
            TtBezierSplineNode.ESplineElementKind oldKind, bool oldIsLeftTangent)
        {
            if (owner?.Spline == null || pointIndex < 0 || pointIndex >= owner.Spline.PointCount)
                return false;
            var before = owner.Spline.CreateSnapshot();
            var newIndex = owner.InsertPointAfter(pointIndex);
            if (newIndex < 0)
                return false;
            var after = owner.Spline.CreateSnapshot();
            RecordSplineSnapshotCommand(TtLocalization.Tr("Insert Spline Point"), owner, before, after,
                pointIndex, oldKind, oldIsLeftTangent,
                newIndex, TtBezierSplineNode.ESplineElementKind.Anchor, false);
            SelectSplineElement(owner.FindControlProxy(newIndex, TtBezierSplineNode.ESplineElementKind.Anchor));
            return true;
        }

        internal bool AppendSplinePoint()
        {
            var owner = GetSelectedSplineNode();
            var element = mActiveSplineElement;
            if (element?.OwnerNode != owner)
                element = null;
            return AppendSplinePoint(owner,
                element?.PointIndex ?? Math.Max(0, (owner?.Spline?.PointCount ?? 1) - 1),
                element?.ElementKind ?? TtBezierSplineNode.ESplineElementKind.Anchor,
                element?.IsLeftTangent ?? false);
        }

        internal bool AppendSplinePoint(TtBezierSplineNode owner, int oldIndex,
            TtBezierSplineNode.ESplineElementKind oldKind, bool oldIsLeftTangent)
        {
            if (owner?.Spline == null)
                return false;
            oldIndex = Math.Max(0, Math.Min(oldIndex, owner.Spline.PointCount - 1));
            var before = owner.Spline.CreateSnapshot();
            var newIndex = owner.AppendLinearPoint();
            if (newIndex < 0)
                return false;
            var after = owner.Spline.CreateSnapshot();
            RecordSplineSnapshotCommand(TtLocalization.Tr("Append Spline Point"), owner, before, after,
                oldIndex, oldKind, oldIsLeftTangent,
                newIndex, TtBezierSplineNode.ESplineElementKind.Anchor, false);
            SelectSplineElement(owner.FindControlProxy(newIndex, TtBezierSplineNode.ESplineElementKind.Anchor));
            return true;
        }

        internal bool DeleteSelectedSplinePoint()
        {
            var element = mActiveSplineElement;
            if (element?.ElementKind != TtBezierSplineNode.ESplineElementKind.Anchor)
                return false;
            return DeleteSplinePoint(element.OwnerNode, element.PointIndex);
        }

        internal bool DeleteSplinePoint(TtBezierSplineNode owner, int pointIndex)
        {
            var minimumCount = owner?.Spline?.IsClosed == true ? 3 : 2;
            if (owner?.Spline == null || pointIndex < 0 || pointIndex >= owner.Spline.PointCount ||
                owner.Spline.PointCount <= minimumCount)
                return false;
            var before = owner.Spline.CreateSnapshot();
            if (!owner.RemovePoint(pointIndex))
                return false;
            var newIndex = Math.Min(pointIndex, owner.Spline.PointCount - 1);
            var after = owner.Spline.CreateSnapshot();
            RecordSplineSnapshotCommand(TtLocalization.Tr("Delete Spline Point"), owner, before, after,
                pointIndex, TtBezierSplineNode.ESplineElementKind.Anchor, false,
                newIndex, TtBezierSplineNode.ESplineElementKind.Anchor, false);
            SelectSplineElement(owner.FindControlProxy(newIndex, TtBezierSplineNode.ESplineElementKind.Anchor));
            return true;
        }

        internal bool ToggleSelectedSplineClosed()
        {
            var owner = GetSelectedSplineNode();
            return ToggleSplineClosed(owner, mActiveSplineElement?.PointIndex ?? 0);
        }

        internal bool ToggleSplineClosed(TtBezierSplineNode owner, int pointIndex)
        {
            if (owner?.Spline == null || (!owner.Spline.IsClosed && owner.Spline.PointCount < 3))
                return false;
            var before = owner.Spline.CreateSnapshot();
            owner.IsClosed = !owner.IsClosed;
            var after = owner.Spline.CreateSnapshot();
            pointIndex = Math.Max(0, Math.Min(pointIndex, owner.Spline.PointCount - 1));
            RecordSplineSnapshotCommand(owner.IsClosed ? TtLocalization.Tr("Close Spline") :
                TtLocalization.Tr("Open Spline"), owner, before, after,
                pointIndex, TtBezierSplineNode.ESplineElementKind.Anchor, false,
                pointIndex, TtBezierSplineNode.ESplineElementKind.Anchor, false);
            SelectSplineElement(owner.FindControlProxy(pointIndex, TtBezierSplineNode.ESplineElementKind.Anchor));
            return true;
        }

        void RecordSplineSnapshotCommand(string name, TtBezierSplineNode owner,
            TtBezier3DSplineSnapshot before, TtBezier3DSplineSnapshot after,
            int undoIndex, TtBezierSplineNode.ESplineElementKind undoKind, bool undoIsLeftTangent,
            int redoIndex, TtBezierSplineNode.ESplineElementKind redoKind, bool redoIsLeftTangent)
        {
            var history = EditorHistory;
            if (history == null || history.IsApplying || SplineSnapshotsEqual(before, after))
                return;
            history.PushCommand(new Infrastructure.TtDelegateCommand(name,
                () => ApplySplineSnapshot(owner, after, redoIndex, redoKind, redoIsLeftTangent),
                () => ApplySplineSnapshot(owner, before, undoIndex, undoKind, undoIsLeftTangent)));
        }

        void ApplySplineSnapshot(TtBezierSplineNode owner, TtBezier3DSplineSnapshot snapshot,
            int pointIndex, TtBezierSplineNode.ESplineElementKind kind, bool isLeftTangent)
        {
            if (owner == null)
                return;
            owner.RestoreSpline(snapshot);
            pointIndex = Math.Max(0, Math.Min(pointIndex, owner.Spline.PointCount - 1));
            var proxy = owner.FindControlProxy(pointIndex, kind, isLeftTangent) ??
                owner.FindControlProxy(pointIndex, TtBezierSplineNode.ESplineElementKind.Anchor);
            SelectSplineElement(proxy);
        }

        static bool SplineSnapshotsEqual(TtBezier3DSplineSnapshot left, TtBezier3DSplineSnapshot right)
        {
            if (ReferenceEquals(left, right))
                return true;
            if (left == null || right == null || left.IsClosed != right.IsClosed ||
                left.Segments != right.Segments || left.Points.Count != right.Points.Count)
                return false;
            for (int i = 0; i < left.Points.Count; i++)
            {
                if (left.Points[i].Position != right.Points[i].Position ||
                    left.Points[i].LeftControl != right.Points[i].LeftControl ||
                    left.Points[i].RightControl != right.Points[i].RightControl)
                    return false;
            }
            return true;
        }
        #endregion

        [System.ComponentModel.Category("Option")]
        public Graphics.Pipeline.TtRenderPolicy RenderPolicy { get => PreviewViewport.RenderPolicy; }
        [System.ComponentModel.Category("Option")]
        [System.ComponentModel.DisplayName("Editor UI Font Size")]
        [EGui.Controls.PropertyGrid.TtValueRange(TtEngineConfig.MinEditorUIFontSize, TtEngineConfig.MaxEditorUIFontSize)]
        [EGui.Controls.PropertyGrid.TtValueChangeStep(0.5f)]
        [EGui.Controls.PropertyGrid.TtValueFormat("%.1f")]
        public float EditorUIFontSize
        {
            get => TtEngine.Instance.Config.EditorUIFontSize;
            set => TtEngine.Instance.Config.EditorUIFontSize = value;
        }

        bool mIsDrawing = false;
        bool IsDrawing
        {
            get => mIsDrawing;
            set
            {
                //if(mIsDrawing && !value)
                //{
                //    var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
                //    mainEditor?.RemoveFromMainMenu(mMenuItems);
                //}
                //else if(!mIsDrawing && value)
                //{
                //    var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
                //    mainEditor?.AppendToMainMenu(mMenuItems);
                //}
                mIsDrawing = value;
            }
        }
        List<EGui.UIProxy.MenuItemProxy> mMenuItems = new List<EGui.UIProxy.MenuItemProxy>();
        public void InitMainMenu()
        {
            var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
            mMenuItems.Clear();
            mMenuItems.Add(new EGui.UIProxy.MenuItemProxy()
            {
                MenuName = TtLocalization.Tr("View"),
                IsTopMenuItem = true,
                SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                    {
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("EnableAO"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                PreviewViewport.RenderPolicy.EnableAO = !PreviewViewport.RenderPolicy.EnableAO;
                                item.Selected = PreviewViewport.RenderPolicy.EnableAO;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("EnableLocalLights"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                PreviewViewport.RenderPolicy.EnableLocalLights = !PreviewViewport.RenderPolicy.EnableLocalLights;
                                item.Selected = PreviewViewport.RenderPolicy.EnableLocalLights;
                            },
                        },
                    },
            });
            mMenuItems.Add(new EGui.UIProxy.MenuItemProxy()
            {
                MenuName = TtLocalization.Tr("Illumination"),
                IsTopMenuItem = true,
                SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                    {
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("VoxelDebugger"),
                            Selected = true,
                            //Action = (EGui.UIProxy.MenuItemProxy item, Support.UAnyPointer data)=>
                            //{
                            //    var vxNode = this.WorldViewportSlate.RenderPolicy.FindFirstNode<Bricks.VXGI.UVoxelsNode>();
                            //    if(vxNode!=null)
                            //    {
                            //        vxNode.DebugVoxels = !vxNode.DebugVoxels;
                            //        item.Selected = vxNode.DebugVoxels;
                            //    }
                            //},
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("ResetVoxels"),

                            //Action = (EGui.UIProxy.MenuItemProxy item, Support.UAnyPointer data)=>
                            //{
                            //    var vxNode = this.WorldViewportSlate.RenderPolicy.FindFirstNode<Bricks.VXGI.UVoxelsNode>();
                            //    if(vxNode!=null)
                            //    {
                            //        vxNode.SetEraseBox(in vxNode.VxSceneBox);
                            //    }
                            //},
                        },
                    },
            });
            mMenuItems.Add(new EGui.UIProxy.MenuItemProxy()
            {
                MenuName = TtLocalization.Tr("Bake"),
                IsTopMenuItem = true,
                SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                {
                    new EGui.UIProxy.MenuItemProxy()
                    {
                        MenuName = TtLocalization.Tr("Bake Lightmap"),
                        Selected = false,
                        Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
                        {
                            StartLightmapBake();
                        },
                    },
                    mBakeShow,
                },
            });
            mMenuItems.Add(new EGui.UIProxy.MenuItemProxy()
            {
                MenuName = TtLocalization.Tr("Windows"),
                IsTopMenuItem = true,
                SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                {
                    mDrawSceneDetailsShow,
                    mDrawNodeDetailsShow,
                    mEditorSettingsShow,
                    mCameraSettingsShow,
                    mOutlinerShow,
                    mTerrainBrushShow,
                    mPreviewShow,
                    //mMacrossShow,
                    mContentBrowserShow,
                    mPlaceItemPanelShow,
                    mBakeShow,
                }
            });
            //mainEditor.AppendToMainMenu(mMenuItems.ToArray());
        }

        protected void DrawMainMenuBar()
        {
            if (ImGuiAPI.BeginMenuBar())
            {
                var cur = ImGuiAPI.GetCursorPos();
                ImGuiAPI.SetCursorPos(new Vector2(cur.X + 6.0f, cur.Y));
                var drawList = ImGuiAPI.GetWindowDrawList();
                for (int i = 0; i < mMenuItems.Count; i++)
                    mMenuItems[i].OnDraw(in drawList, in Support.TtAnyPointer.Default);
                ImGuiAPI.EndMenuBar();
            }
        }

        protected class PlaceItemData
        {
            public string Name;
            public string FilterStrings;
            public Rtti.TtClassMeta NodeClassMeta;

            public List<PlaceItemData> Children = new List<PlaceItemData>();

            public bool MatchFilter(string filter)
            {
                if (string.IsNullOrEmpty(filter))
                    return true;
                if (Name != null && Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (FilterStrings != null && FilterStrings.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                // 分类节点：只要有任一子节点匹配就显示
                for (int i = 0; i < Children.Count; i++)
                {
                    if (Children[i].MatchFilter(filter))
                        return true;
                }
                return false;
            }
        }

        // 按第一级菜单路径分类，key = 分类名, value = 该分类下所有可放置节点
        List<PlaceItemData> mPlaceCategories = new List<PlaceItemData>();
        // 扁平列表，搜索时使用
        List<PlaceItemData> mAllPlaceItems = new List<PlaceItemData>();

        void InitPlaceItems()
        {
            mPlaceCategories.Clear();
            mAllPlaceItems.Clear();

            var categoryMap = new Dictionary<string, PlaceItemData>();

            var typeDesc = Rtti.TtTypeDescGetter<TtNode>.TypeDesc;
            var meta = Rtti.TtClassMetaManager.Instance.GetMeta(typeDesc);
            var subClasses = meta.SubClasses;
            foreach (var classMeta in subClasses)
            {
                var atts = classMeta.ClassType.SystemType.GetCustomAttributes(typeof(Bricks.CodeBuilder.ContextMenuAttribute), inherit: false);
                if (atts.Length == 0)
                    continue;
                var att = atts[0] as Bricks.CodeBuilder.ContextMenuAttribute;
                if (!att.HasKeyString(TtNode.EditorKeyword))
                    continue;

                if (classMeta.ClassType.IsSubclassOf(typeof(TtLightWeightNodeBase)))
                    continue;

                // MenuPaths[0] 是分类（如 "Graphics"），最后一个是节点显示名
                string categoryName = att.MenuPaths.Length > 1 ? att.MenuPaths[0] : "General";
                string nodeName = att.MenuPaths[att.MenuPaths.Length - 1];

                if (!categoryMap.TryGetValue(categoryName, out var category))
                {
                    category = new PlaceItemData() { Name = categoryName };
                    categoryMap[categoryName] = category;
                    mPlaceCategories.Add(category);
                }

                var item = new PlaceItemData()
                {
                    Name = nodeName,
                    FilterStrings = att.FilterStrings,
                    NodeClassMeta = classMeta,
                };
                category.Children.Add(item);
                mAllPlaceItems.Add(item);
            }
        }
        public TtSceneEditor()
        {
            mWorldOutliner = new TtSceneEditorOutliner(PreviewViewport, false);
            PreviewViewport.HostEditor = this;
        }
        public TtWorldOutliner WorldOutliner => mWorldOutliner;
        ~TtSceneEditor()
        {
            Dispose();
        }
        public void Dispose()
        {
            DisposeSplineEditing();
            ReleaseBakePreview();
            Scene = null;
            CoreSDK.DisposeObject(ref PreviewViewport);
            ScenePropGrid.Target = null;
            EditorPropGrid.Target = null;
        }
        public async Thread.Async.TtTask<bool> Initialize()
        {
            await ScenePropGrid.Initialize();
            await EditorPropGrid.Initialize();
            await NodeInspector.Initialize();

            mContentBrowser.DrawInWindow = false;
            await mContentBrowser.Initialize();

            await mWorldOutliner.Initialize();

            InitMainMenu();
            InitPlaceItems();

            PreviewViewport.AssetEditor = this;
            return true;
        }
        public IRootForm GetRootForm()
        {
            return this;
        }
        protected async Thread.Async.TtTask<bool> Initialize_PreviewScene(Graphics.Pipeline.TtViewportSlate viewport, TtSlateApplication application, Graphics.Pipeline.TtRenderPolicy policy, float zMin, float zMax)
        {
            viewport.RenderPolicy = policy;

            //await viewport.RenderPolicy.Initialize(null);

            (viewport as EGui.Slate.TtWorldViewportSlate).CameraController.ControlCamera(viewport.RenderPolicy.DefaultCamera);

            var gridNode = await GamePlay.Scene.TtGridNode.AddGridNode(viewport.World, viewport.World.Root);
            gridNode.ViewportSlate = this.PreviewViewport;
            return true;
        }
        public float LoadingPercent { get; set; } = 1.0f;
        public string ProgressText { get; set; } = "Loading";
        public Graphics.Pipeline.TtCpuCullingNode CpuCullNode = null;
        public GamePlay.TtWorld.TtVisParameter.EVisCullFilter CullFilters 
        { 
            get
            {
                return CpuCullNode.VisParameter.CullFilters;
            }
            set
            {
                CpuCullNode.VisParameter.CullFilters = value;
            }
        }
        public async virtual Thread.Async.TtTask<bool> OpenEditor(TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            await PreviewViewport.InitWorld();

            AssetName = name;
            Scene = await name.GetAsset<TtScene>(PreviewViewport.World);// TtEngine.Instance.SceneManager.CreateScene(PreviewViewport.World, name);
            if (Scene == null)
                return false;
            Scene.NodeName = name.PureName;
            var rpolicy = Scene.RPolicyName;
            if (rpolicy == null)
                rpolicy = TtEngine.Instance.Config.MainRPolicyName;
            //PreviewViewport.PreviewAsset = name;
            PreviewViewport.Title = $"Scene:{name}";
            PreviewViewport.OnInitialize = Initialize_PreviewScene;
            // SceneEditor 走飞行式滚轮: 相机和 LookAt 同步推进,
            // 避免相机逼近 LookAt 点后滚轮被 EditorCameraController 卡住推不动。
            PreviewViewport.CameralWheelMoveWithLookAt = true;
            await PreviewViewport.Initialize(TtEngine.Instance.GfxDevice.SlateApplication, rpolicy, 0, 1);
            
            // ReCreateInteractiveModes 沿继承链收集 mode, 因为 TtWorldViewportSlate 自己
            // 也注册了 TtWorldViewportInteractiveMode, 所以列表里同时有它和我们注册的
            // TtSceneEditorInteractiveMode; 而基类 ReCreateInteractiveModes 默认把列表
            // 最后一个设为 CurrentIntercativeMode (顺序不可控)。这里显式把缺省 mode
            // 切回 SceneEditor 专属的 TtSceneEditorInteractiveMode。
            PreviewViewport.SetDefaultInteractiveMode<TtSceneEditorInteractiveMode>();

            ApplySavedCameraPose();

            PreviewViewport.Axis.RootNode.Parent = Scene;
            PreviewViewport.World.Root = Scene;

            var gridNode = await GamePlay.Scene.TtGridNode.AddGridNode(Scene.World, Scene);
            gridNode.ViewportSlate = this.PreviewViewport;

            ScenePropGrid.Target = Scene;
            EditorPropGrid.Target = this;

            mEditorHistory?.Clear();
            NodeInspector.HistoryHost = mEditorHistory;
            ScenePropGrid.HistoryHost = mEditorHistory;
            if (PreviewViewport.Axis != null)
                PreviewViewport.Axis.HistoryHost = mEditorHistory;
            await InitializeSplineEditing();
            if (mWorldOutliner != null)
                mWorldOutliner.HistoryHost = mEditorHistory;
            // 地形笔刷的 undo 也进同一个历史栈, 这样 History 面板和 Ctrl+Z 不需要任何改动。
            // 没有 GetInteractiveMode<T>() 这种辅助方法, 只能自己遍历一遍列表。
            mTerrainBrushMode = null;
            if (PreviewViewport.InteractiveModes != null)
            {
                foreach (var mode in PreviewViewport.InteractiveModes)
                {
                    var terrainMode = mode as Bricks.Terrain.CDLOD.TtTerrainEditorInteractiveMode;
                    if (terrainMode != null)
                    {
                        terrainMode.HistoryHost = mEditorHistory;
                        mTerrainBrushMode = terrainMode;
                    }
                }
            }

            mWorldOutliner.Title = $"Outliner:{name}";

            TtEngine.Instance.TickableManager.AddTickable(this);

            InitializeMacrossEditor();

            CpuCullNode = PreviewViewport.RenderPolicy.FindNode<Graphics.Pipeline.TtCpuCullingNode>("CpuCulling");

            if (CpuCullNode != null)
            {
                CpuCullNode.VisParameter.UseEditorVisibilityFilter = true;
                ApplySavedCullFilters();
            }
            //System.Diagnostics.Debug.Assert(CpuCullNode != null);
            return true;
        }
        void ApplySavedCameraPose()
        {
            var cam = PreviewViewport?.CameraController?.Camera;
            if (cam == null)
                return;
            if (Scene?.SceneData?.TryApplyCameraPose(cam) != true)
            {
                var camPos = new DVector3(10, 10, 10);
                var camLookAt = DVector3.Zero;
                cam.LookAtLH(in camPos, in camLookAt, in Vector3.Up);
            }
        }
        void ApplySavedCullFilters()
        {
            if (CpuCullNode == null)
                return;
            if (Scene?.SceneData != null && Scene.SceneData.HasSavedCullFilters)
                CullFilters = (TtWorld.TtVisParameter.EVisCullFilter)Scene.SceneData.SavedCullFilters;
            else
                CullFilters = TtWorld.TtVisParameter.EVisCullFilter.UtilityEditor | TtWorld.TtVisParameter.EVisCullFilter.LightDebug;
        }
        void CaptureViewportStateToSceneData()
        {
            if (Scene?.SceneData == null)
                return;
            Scene.SceneData.SaveCameraPose(PreviewViewport?.CameraController?.Camera);
            if (CpuCullNode != null)
            {
                Scene.SceneData.HasSavedCullFilters = true;
                Scene.SceneData.SavedCullFilters = (uint)CullFilters;
            }
        }
        public virtual void OnCloseEditor()
        {
            //TtEngine.Instance.EventProcessorManager.UnregProcessor(PreviewViewport);
            NodeInspector.Target = null;
            NodeInspector.HistoryHost = null;
            ScenePropGrid.HistoryHost = null;
            if (PreviewViewport?.Axis != null)
                PreviewViewport.Axis.HistoryHost = null;
            if (mWorldOutliner != null)
                mWorldOutliner.HistoryHost = null;
            mEditorHistory?.Clear();
            TtEngine.Instance.TickableManager.RemoveTickable(this);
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
            uint middleId = 0;
            uint downId = 0;
            uint leftId = 0;
            uint rightUpId = 0;
            uint rightDownId = 0;
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Left, 0.8f, ref middleId, ref rightId);
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Down, 0.5f, ref rightDownId, ref rightUpId);
            ImGuiAPI.DockBuilderSplitNode(middleId, ImGuiDir.ImGuiDir_Down, 0.3f, ref downId, ref middleId);
            ImGuiAPI.DockBuilderSplitNode(middleId, ImGuiDir.ImGuiDir_Left, 0.2f, ref leftId, ref middleId);

            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("SceneDetails", mDockKeyClass), rightDownId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("NodeDetails", mDockKeyClass), rightDownId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Editor Settings", mDockKeyClass), rightDownId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("History", mDockKeyClass), rightDownId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Bake", mDockKeyClass), rightDownId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Camera Settings", mDockKeyClass), rightUpId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Outliner", mDockKeyClass), rightUpId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Terrain Brush", mDockKeyClass), rightUpId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Preview", mDockKeyClass), middleId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Macross", mDockKeyClass), middleId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Content Browser", mDockKeyClass), downId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Place Items", mDockKeyClass), leftId);

            ImGuiAPI.DockBuilderFinish(id);
        }
        public Vector2 WindowPos;
        public Vector2 WindowSize = new Vector2(800, 600);
        public virtual bool IsAssetLoaed { get => Scene != null; }
        public unsafe void OnDraw()
        {
            if (Visible == false || IsAssetLoaed == false)
                return;

            var pivot = new Vector2(0);
            ImGuiAPI.SetNextWindowSize(in WindowSize, ImGuiCond_.ImGuiCond_FirstUseEver);
            IsDrawing = EGui.UIProxy.DockProxy.BeginMainForm(GetWindowsName(), this, ImGuiWindowFlags_.ImGuiWindowFlags_None | ImGuiWindowFlags_.ImGuiWindowFlags_MenuBar);
            if (IsDrawing)
            {
                if (ImGuiAPI.IsWindowFocused(ImGuiFocusedFlags_.ImGuiFocusedFlags_RootAndChildWindows))
                {
                    var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
                    if (mainEditor != null)
                        mainEditor.AssetEditorManager.CurrentActiveEditor = this;
                }
                WindowPos = ImGuiAPI.GetWindowPos();
                WindowSize = ImGuiAPI.GetWindowSize();
                DrawMainMenuBar();
                DrawToolBar();
                //var sz = new Vector2(-1);
                //ImGuiAPI.BeginChild("Client", ref sz, false, ImGuiWindowFlags_.)
                ImGuiAPI.Separator();

            }
            ResetDockspace();
            EGui.UIProxy.DockProxy.EndMainForm(IsDrawing);

            DrawOutliner();
            DrawTerrainBrush();

            DrawNodeDetails();
            DrawEditorSettings();
            DrawSceneDetails();
            
            DrawCameraSettings();

            DrawPreview();
            DrawContentBrowser();
            DrawPlaceItemPanel();
            DrawBakePanel();
            if (mEditorHistory != null)
            {
                mHistoryPanel.OnDraw(in mDockKeyClass, "History", mEditorHistory);
            }
        }
        protected virtual void Save()
        {
            CaptureViewportStateToSceneData();
            this.GetAsset().SaveAssetTo(AssetName);
            mEditorHistory?.SetSavePoint();
        }
        protected virtual void Snapshot()
        {
            TtSnapshot.Save(AssetName, GetAsset().GetAMeta(), PreviewViewport.RenderPolicy.GetFinalShowRSV());
        }
        protected virtual void Reload()
        {
            if (Scene != null)
                Scene.Parent = null;

            System.Action action = async () =>
            {
                var saved = Scene;
                Scene = await AssetName.GetAsset<TtScene>(PreviewViewport.World); // TtEngine.Instance.SceneManager.CreateScene(PreviewViewport.World, AssetName);
                if (Scene != null)
                {
                    PreviewViewport.Axis.RootNode.Parent = Scene;
                    PreviewViewport.World.Root = Scene;
                    var gridNode = await GamePlay.Scene.TtGridNode.AddGridNode(Scene.World, Scene);
                    gridNode.ViewportSlate = this.PreviewViewport;
                    ScenePropGrid.Target = Scene;
                    ApplySavedCameraPose();
                    ApplySavedCullFilters();
                }

                saved?.Dispose();
            };
            action();
        }
        protected virtual void DrawToolBar()
        {
            var drawList = ImGuiAPI.GetWindowDrawList();
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            EGui.UIProxy.Toolbar.BeginToolbar(drawList);
            var btSize = Vector2.Zero;
            if (EGui.UIProxy.CustomButton.AccentButton(
                EGui.UIProxy.EditorIcons.WithIcon(EGui.UIProxy.EditorIcons.Code, TtLocalization.Tr("Open Macross")),
                in btSize,
                cfg.PGCreateButtonBGColor,
                cfg.PGCreateButtonBGHoverColor,
                cfg.PGCreateButtonBGActiveColor,
                cfg.PassStringColor,
                "##SceneOpenMacross"))
            {
                Editor.TtAssetEditorManager.TryOpenEditor(Scene.MacrossEditor, AssetName, null, true).AddWaitTask();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Save, TtLocalization.Tr("Save"), in btSize, false, "##SceneSave"))
            {
                Save();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Camera, TtLocalization.Tr("Snapshot"), in btSize, false, "##SceneSnapshot"))
            {
                Snapshot();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Reload, TtLocalization.Tr("Reload"), in btSize, false, "##SceneReload"))
            {
                Reload();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Sun, TtLocalization.Tr("Bake Lightmap"), in btSize, false, "##SceneBake"))
            {
                StartLightmapBake();
            }
            ImGuiAPI.SameLine(0, -1);
            // mEditorHistory为null时按钮/快捷键均为空操作, 与旧行为一致
            Infrastructure.EditorUndoUtils.DrawUndoRedoButtons(mEditorHistory);
            Infrastructure.EditorUndoUtils.HandleUndoShortcut(mEditorHistory);
            //ImGuiAPI.SameLine(0, -1);
            //if (EGui.UIProxy.CustomButton.ToolButton("Test", in btSize))
            //{
            //    Scene.ClearChildren();
            //    var task = EngineNS.Editor.UMainEditorApplication.TestCreateScene(PreviewViewport, PreviewViewport.World, Scene);
            //}
            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);

            // InteractiveMode 切换下拉框: 与 TtViewportSlate.OnDrawViewportUI 内置的
            // ##InteractiveMode Combo 行为一致, 但显示在 SceneEditor 的工具栏上,
            // 让用户在编辑器主视图就能切换 mode。
            DrawInteractiveModeCombo();

            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
            //ImGuiAPI.BeginGroup();

            if (CpuCullNode != null)
            {
                DrawShowFlagsDropdown(in btSize);
            }
            else
            {
                ImGuiAPI.Text(TtLocalization.Tr("No CpuCullingNode!"));
            }
            //ImGuiAPI.EndGroup();
            EGui.UIProxy.Toolbar.EndToolbar();
        }
        static string GetShowFlagName(int i)
        {
            var type = (GamePlay.TtWorld.TtVisParameter.EVisCullFilter)(1 << i);
            var name = type.ToString();
            if (name == "FilterTypeCount")
                name = GamePlay.TtWorld.TtVisParameter.FilterTypeCountAs;
            return name;
        }
        unsafe void DrawShowFlagsDropdown(in Vector2 btSize)
        {
            const string showPopupId = "##SceneShowFlagsPopup";
            int filterCount = (int)GamePlay.TtWorld.TtVisParameter.EVisCullFilter.FilterTypeCount;
            int enabledCount = 0;
            for (int i = 0; i < filterCount; i++)
            {
                var type = (GamePlay.TtWorld.TtVisParameter.EVisCullFilter)(1 << i);
                if ((CullFilters & type) != 0)
                    enabledCount++;
            }

            // 按实际内容宽度计算弹窗宽度，避免长选项文字被固定宽度裁掉
            const float popupMinWidth = 224.0f;
            const float quickBtnW = 42.0f;
            const float totalQuickW = quickBtnW * 2.0f + 4.0f;
            var headerLabel = EGui.UIProxy.EditorIcons.WithIcon(EGui.UIProxy.EditorIcons.Eye, TtLocalization.Tr("Show Flags"));
            var style = ImGuiAPI.GetStyle();
            var checkboxOverhead = ImGuiAPI.GetFrameHeight() + style->ItemInnerSpacing.X;
            float contentWidth = ImGuiAPI.CalcTextSize(headerLabel, false, -1).X + totalQuickW;
            for (int i = 0; i < filterCount; i++)
            {
                contentWidth = Math.Max(contentWidth, checkboxOverhead + ImGuiAPI.CalcTextSize(GetShowFlagName(i), false, -1).X);
            }
            var popupPadding = EGui.UIProxy.StyleConfig.Instance.PopupWindowsPadding;
            var popupWidth = Math.Max(popupMinWidth, contentWidth + popupPadding.X * 2.0f + 2.0f);

            ImGuiAPI.SameLine(0, -1);
            bool popupOpen = ImGuiAPI.IsPopupOpen(showPopupId, ImGuiPopupFlags_.ImGuiPopupFlags_None);
            bool toggleState = popupOpen;
            string label = enabledCount > 0
                ? $"{TtLocalization.Tr("Show")} ({enabledCount})"
                : TtLocalization.Tr("Show");
            if (EGui.UIProxy.CustomButton.ToggleButton(EGui.UIProxy.EditorIcons.Eye, label, in btSize, ref toggleState, "##SceneShowFlagsBtn"))
            {
                if (!popupOpen)
                    ImGuiAPI.OpenPopup(showPopupId, ImGuiPopupFlags_.ImGuiPopupFlags_None);
            }
            var btnMin = ImGuiAPI.GetItemRectMin();
            var btnMax = ImGuiAPI.GetItemRectMax();
            if (ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None))
                ImGuiAPI.SetTooltip(TtLocalization.Tr("Viewport Visibility & Debug Show Flags"));

            var popupPos = new Vector2(btnMin.X, btnMax.Y + 5.0f);
            ImGuiAPI.SetNextWindowPos(in popupPos, ImGuiCond_.ImGuiCond_Always, in Vector2.Zero);
            ImGuiAPI.SetNextWindowSize(new Vector2(popupWidth, 0.0f), ImGuiCond_.ImGuiCond_Always);
            EGui.UIProxy.StyleConfig.Instance.PushPopupStyle();
            if (ImGuiAPI.BeginPopup(showPopupId,
                ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar |
                ImGuiWindowFlags_.ImGuiWindowFlags_AlwaysAutoResize |
                ImGuiWindowFlags_.ImGuiWindowFlags_NoMove))
            {
                ImGuiAPI.AlignTextToFramePadding();
                ImGuiAPI.Text(headerLabel);
                ImGuiAPI.SameLine(0, 0);
                var availX = ImGuiAPI.GetContentRegionAvail().X;
                if (availX > totalQuickW)
                    ImGuiAPI.SetCursorPosX(ImGuiAPI.GetCursorPosX() + availX - totalQuickW);
                if (EGui.UIProxy.CustomButton.ToolButton(TtLocalization.Tr("All"), new Vector2(quickBtnW, 0.0f), false, "##ShowFlagsAll"))
                {
                    GamePlay.TtWorld.TtVisParameter.EVisCullFilter all = 0;
                    for (int i = 0; i < filterCount; i++)
                        all |= (GamePlay.TtWorld.TtVisParameter.EVisCullFilter)(1 << i);
                    CullFilters = all;
                }
                ImGuiAPI.SameLine(0, 4);
                if (EGui.UIProxy.CustomButton.ToolButton(TtLocalization.Tr("None"), new Vector2(quickBtnW, 0.0f), false, "##ShowFlagsNone"))
                {
                    CullFilters = 0;
                }
                ImGuiAPI.Separator();
                ImGuiAPI.Dummy(new Vector2(0, 2));

                for (int i = 0; i < filterCount; i++)
                {
                    var type = (GamePlay.TtWorld.TtVisParameter.EVisCullFilter)(1 << i);
                    bool checkValue = (CullFilters & type) != 0;
                    var name = GetShowFlagName(i);
                    if (ImGuiAPI.Checkbox($"{name}##ShowFlag_{i}", ref checkValue))
                    {
                        if (checkValue)
                            CullFilters |= type;
                        else
                            CullFilters &= (~type);
                    }
                }
                ImGuiAPI.EndPopup();
            }
            EGui.UIProxy.StyleConfig.Instance.PopPopupStyle();
        }
        // 在工具栏画 InteractiveMode 切换下拉框。
        // 列表内容来自 PreviewViewport.InteractiveModes (由 ReCreateInteractiveModes 填充),
        // 选中项写回 PreviewViewport.CurrentIntercativeMode, 与 TtViewportSlate 内置的
        // 视口角 Combo 共享同一份状态, 任意一处切换都立即生效。
        protected virtual void DrawInteractiveModeCombo()
        {
            var modes = PreviewViewport?.InteractiveModes;
            if (modes == null || modes.Count == 0)
            {
                ImGuiAPI.SameLine(0, -1);
                ImGuiAPI.Text(TtLocalization.Tr("Mode: -"));
                return;
            }

            ImGuiAPI.SameLine(0, -1);
            var barTop = EGui.UIProxy.Toolbar.RectMin.Y;
            var barH = EGui.UIProxy.Toolbar.RectMax.Y - barTop;
            var comboH = ImGuiAPI.GetFrameHeight();
            var cur = ImGuiAPI.GetCursorScreenPos();
            var centeredY = barTop + MathF.Max(0.0f, (barH - comboH) * 0.5f);
            var labelPos = new Vector2(cur.X, centeredY);
            ImGuiAPI.SetCursorScreenPos(in labelPos);
            ImGuiAPI.AlignTextToFramePadding();
            var muted = EGui.UIProxy.StyleConfig.ToColor4(EGui.UIProxy.StyleConfig.Instance.TextSecondaryColor);
            ImGuiAPI.TextColored(in muted, TtLocalization.Tr("Mode:"));
            ImGuiAPI.SameLine(0, -1);
            var comboPos = new Vector2(ImGuiAPI.GetCursorScreenPos().X, centeredY);
            ImGuiAPI.SetCursorScreenPos(in comboPos);

            var current = PreviewViewport.CurrentIntercativeMode;
            var currentName = FormatInteractiveModeName(current);
            const float comboWidth = 170.0f;
            ImGuiAPI.SetNextItemWidth(comboWidth);
            if (ImGuiAPI.BeginCombo("##SceneEditorInteractiveMode", currentName, ImGuiComboFlags_.ImGuiComboFlags_None))
            {
                for (int i = 0; i < modes.Count; i++)
                {
                    var mode = modes[i];
                    var modeName = FormatInteractiveModeName(mode);
                    var isSelected = (mode == current);
                    if (ImGuiAPI.Selectable(modeName, isSelected, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, in Vector2.Zero))
                    {
                        PreviewViewport.CurrentIntercativeMode = mode;
                    }
                }
                ImGuiAPI.EndCombo();
            }
        }
        static string FormatInteractiveModeName(object mode)
        {
            if (mode == null)
                return "None";
            var name = mode.GetType().Name;
            if (name.StartsWith("Tt", StringComparison.Ordinal) && name.Length > 2 && char.IsUpper(name[2]))
                name = name.Substring(2);
            const string suffix = "InteractiveMode";
            if (name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length)
                name = name.Substring(0, name.Length - suffix.Length);
            return name;
        }
        EGui.UIProxy.MenuItemProxy mDrawSceneDetailsShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("SceneDetails"),
            Selected = true,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        EGui.UIProxy.MenuItemProxy mDrawNodeDetailsShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("NodeDetails"),
            Selected = true,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        EGui.UIProxy.MenuItemProxy mEditorSettingsShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Editor Settings"),
            Selected = true,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        EGui.UIProxy.MenuItemProxy mCameraSettingsShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Camera Settings"),
            Selected = false,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        EGui.UIProxy.MenuItemProxy mOutlinerShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Outliner"),
            Selected = true,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        EGui.UIProxy.MenuItemProxy mTerrainBrushShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Terrain Brush"),
            Selected = true,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        EGui.UIProxy.MenuItemProxy mPreviewShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Preview"),
            Selected = true,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        //EGui.UIProxy.MenuItemProxy mMacrossShow = new EGui.UIProxy.MenuItemProxy()
        //{
        //    MenuName = "Macross",
        //    Selected = true,
        //    Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
        //    {
        //        item.Selected = !item.Selected;
        //    },
        //};
        EGui.UIProxy.MenuItemProxy mContentBrowserShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Content Browser"),
            Selected = true,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        EGui.UIProxy.MenuItemProxy mPlaceItemPanelShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Place Items"),
            Selected = false,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };
        protected void DrawSceneDetails()
        {
            if (!mDrawSceneDetailsShow.Selected)
                return;
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "SceneDetails", ref mDrawSceneDetailsShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                ScenePropGrid.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        protected void DrawNodeDetails()
        {
            if (!mDrawNodeDetailsShow.Selected)
                return;
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "NodeDetails", ref mDrawNodeDetailsShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                DrawNodeDetailsBakeOutputs();
                NodeInspector.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        protected void DrawEditorSettings()
        {
            if (!mEditorSettingsShow.Selected)
                return;
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Editor Settings", ref mEditorSettingsShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                EditorPropGrid.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        protected void DrawCameraSettings()
        {
            if (!mCameraSettingsShow.Selected)
                return;
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Camera Settings", ref mCameraSettingsShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                float v = PreviewViewport.CameraMoveSpeed;
                ImGuiAPI.SliderFloat("KeyMove", ref v, 1.0f, 150.0f, "%.3f", ImGuiSliderFlags_.ImGuiSliderFlags_None);
                PreviewViewport.CameraMoveSpeed = v;

                v = PreviewViewport.CameraMouseWheelSpeed;
                ImGuiAPI.InputFloat("WheelMove", ref v, 0.1f, 1.0f, "%.3f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
                PreviewViewport.CameraMouseWheelSpeed = v;

                var zN = PreviewViewport.CameraController.Camera.mCoreObject.mZNear;
                var zF = PreviewViewport.CameraController.Camera.mCoreObject.mZFar;
                ImGuiAPI.SliderFloat("ZNear", ref zN, 0.1f, 100.0f, "%.1f", ImGuiSliderFlags_.ImGuiSliderFlags_None);
                ImGuiAPI.SliderFloat("ZFar", ref zF, 10.0f, 10000.0f, "%.1f", ImGuiSliderFlags_.ImGuiSliderFlags_None);
                if (zN != PreviewViewport.CameraController.Camera.mCoreObject.mZNear ||
                    zF != PreviewViewport.CameraController.Camera.mCoreObject.mZFar)
                {
                    PreviewViewport.CameraController.Camera.SetZRange(zN, zF);
                }

                var camPos = PreviewViewport.CameraController.Camera.GetPosition();
                var saved = camPos;
                ImGuiAPI.InputDouble($"X", ref camPos.X, 0.1, 10.0, "%.2f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
                ImGuiAPI.InputDouble($"Y", ref camPos.Y, 0.1, 10.0, "%.2f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
                ImGuiAPI.InputDouble($"Z", ref camPos.Z, 0.1, 10.0, "%.2f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
                if (saved != camPos)
                {
                    var lookAt = PreviewViewport.CameraController.Camera.GetLookAt();
                    var up = PreviewViewport.CameraController.Camera.GetUp();
                    PreviewViewport.CameraController.Camera.LookAtLH(in camPos, lookAt - saved + camPos, up);
                }
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        /// <summary>
        /// 地形笔刷模式实例。Terrain Brush 面板只是它的参数 UI 外壳, 场景里没地形时依然
        /// 存在 (笔刷参数是配置, 与场景内容无关), 所以不随场景重建。
        /// </summary>
        Bricks.Terrain.CDLOD.TtTerrainEditorInteractiveMode mTerrainBrushMode;
        /// <summary>
        /// 上一帧面板是否在画。从"没在画"转到"在画"的那一帧要主动抢一次焦点,
        /// 否则切进雕刻模式后 tab 虽然出现了却藏在 Outliner 后面, 还得手动点一下。
        /// </summary>
        bool mTerrainBrushDrawnLastFrame = false;
        protected void DrawTerrainBrush()
        {
            // 只在地形雕刻模式下出现。入口统一走工具栏的 Mode 下拉,
            // 避免一个只对单一模式生效的面板常驻在 Outliner 旁边当噪声。
            bool active = mTerrainBrushMode != null && PreviewViewport.CurrentIntercativeMode == mTerrainBrushMode;
            if (!active || !mTerrainBrushShow.Selected)
            {
                mTerrainBrushDrawnLastFrame = false;
                return;
            }

            if (mTerrainBrushDrawnLastFrame == false)
                ImGuiAPI.SetNextWindowFocus();
            mTerrainBrushDrawnLastFrame = true;

            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Terrain Brush", ref mTerrainBrushShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                if (ImGuiAPI.Button(TtLocalization.Tr("Stop Sculpting"), in Vector2.Zero))
                    PreviewViewport.SetDefaultInteractiveMode<TtSceneEditorInteractiveMode>();
                ImGuiAPI.SameLine(0, -1);
                ImGuiAPI.Text(TtLocalization.Tr("左键雕刻 / Shift+左键反向 / Alt+左键转视角"));
                ImGuiAPI.Separator();

                mTerrainBrushMode.DrawBrushParams();
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        protected void DrawOutliner()
        {
            if (!mOutlinerShow.Selected)
                return;
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Outliner", ref mOutlinerShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                mWorldOutliner.DrawAsChildWindow(in sz);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        unsafe void ContentBrowserDragDropPreview()
        {
            if (TtContentBrowser.IsInDragDropMode)
            {
                var payload = ImGuiAPI.GetDragDropPayload();
                if (payload == null)
                    return;
                if (!payload->IsDataType("ContentBrowserAssetDragDrop"))
                    return;

                var pos = ImGuiAPI.GetWindowPos();
                var min = ImGuiAPI.GetWindowContentRegionMin() + pos;
                var max = ImGuiAPI.GetWindowContentRegionMax() + pos;
                var draggingInViewport = ImGuiAPI.IsMouseHoveringRect(in min, in max, true);
                var handle = GCHandle.FromIntPtr((IntPtr)(payload->Data));
                var dragData = (TtContentBrowser.DragDropData)handle.Target;
                for (int i = 0; i < dragData.Metas.Length; i++)
                {
                    dragData.Metas[i].DraggingInViewport = draggingInViewport;
                    if (draggingInViewport)
                    {
                        dragData.Metas[i].OnDragging(PreviewViewport).AddWaitTask();
                    }
                }
            }
        }
        protected unsafe void DrawPreview()
        {
            if (!mPreviewShow.Selected)
                return;
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Preview", ref mPreviewShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                PreviewViewport.ViewportType = Graphics.Pipeline.TtViewportSlate.EViewportType.ChildWindow;
                PreviewViewport.OnDraw();

                ContentBrowserDragDropPreview();

                // dragdrop
                if (ImGuiAPI.BeginDragDropTarget())
                {
                    // Place Items 面板拖入
                    var payload = ImGuiAPI.AcceptDragDropPayload("PlaceItemNodeDragDrop", ImGuiDragDropFlags_.ImGuiDragDropFlags_None);
                    if (payload != null)
                    {
                        var handle = GCHandle.FromIntPtr((IntPtr)(payload->Data));
                        var dragData = handle.Target as PlaceItemData;
                        if (dragData != null)
                        {
                            PlaceNodeFromItem(dragData).AddWaitTask();
                        }
                    }
                    // Content Browser 拖入
                    payload = ImGuiAPI.AcceptDragDropPayload("ContentBrowserAssetDragDrop", ImGuiDragDropFlags_.ImGuiDragDropFlags_None);
                    if (payload != null)
                    {
                        var handle = GCHandle.FromIntPtr((IntPtr)(payload->Data));
                        var dragData = (TtContentBrowser.DragDropData)handle.Target;
                        for (int i = 0; i < dragData.Metas.Length; i++)
                        {
                            dragData.Metas[i].OnDragTo(PreviewViewport).AddWaitTask();
                        }
                    }
                    ImGuiAPI.EndDragDropTarget();
                }
            }
            this.PreviewViewport.Visible = show;
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        protected unsafe void DrawContentBrowser()
        {
            if (!mContentBrowserShow.Selected)
                return;
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Content Browser", ref mContentBrowserShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                mContentBrowser.OnDraw();
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        string mPlaceItemFilterStr = "";
        bool mPlaceItemFilterFocused = false;
        GCHandle mPlaceItemDragHandle;

        protected unsafe void DrawPlaceItemPanel()
        {
            if (!mPlaceItemPanelShow.Selected)
                return;
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Place Items", ref mPlaceItemPanelShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                // 搜索栏
                var drawList = ImGuiAPI.GetWindowDrawList();
                EGui.UIProxy.SearchBarProxy.OnDraw(ref mPlaceItemFilterFocused, in drawList, "Search...", ref mPlaceItemFilterStr, -1);

                var filterLower = mPlaceItemFilterStr.ToLower();
                bool hasFilter = !string.IsNullOrEmpty(filterLower);

                if (hasFilter)
                {
                    // 搜索模式：显示所有匹配的扁平列表
                    for (int i = 0; i < mAllPlaceItems.Count; i++)
                    {
                        var item = mAllPlaceItems[i];
                        if (!item.MatchFilter(filterLower))
                            continue;
                        DrawPlaceItemLeaf(item);
                    }
                }
                else
                {
                    // Tab 分类模式
                    if (ImGuiAPI.BeginTabBar("##PlaceItemTabs", ImGuiTabBarFlags_.ImGuiTabBarFlags_None))
                    {
                        // "All" 标签页
                        if (ImGuiAPI.BeginTabItem("All", null, ImGuiTabItemFlags_.ImGuiTabItemFlags_None))
                        {
                            for (int catIdx = 0; catIdx < mPlaceCategories.Count; catIdx++)
                            {
                                var category = mPlaceCategories[catIdx];
                                if (ImGuiAPI.CollapsingHeader(category.Name, ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_DefaultOpen))
                                {
                                    for (int j = 0; j < category.Children.Count; j++)
                                        DrawPlaceItemLeaf(category.Children[j]);
                                }
                            }
                            ImGuiAPI.EndTabItem();
                        }
                        // 每个分类一个 Tab
                        for (int catIdx = 0; catIdx < mPlaceCategories.Count; catIdx++)
                        {
                            var category = mPlaceCategories[catIdx];
                            if (ImGuiAPI.BeginTabItem(category.Name, null, ImGuiTabItemFlags_.ImGuiTabItemFlags_None))
                            {
                                for (int j = 0; j < category.Children.Count; j++)
                                    DrawPlaceItemLeaf(category.Children[j]);
                                ImGuiAPI.EndTabItem();
                            }
                        }
                        ImGuiAPI.EndTabBar();
                    }
                }
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        unsafe void DrawPlaceItemLeaf(PlaceItemData item)
        {
            var flags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf
                      | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_NoTreePushOnOpen
                      | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_SpanFullWidth;

            ImGuiAPI.TreeNodeEx(item.Name, flags);

            // 拖拽源
            if (ImGuiAPI.BeginDragDropSource(ImGuiDragDropFlags_.ImGuiDragDropFlags_None))
            {
                if (mPlaceItemDragHandle.IsAllocated)
                    mPlaceItemDragHandle.Free();
                mPlaceItemDragHandle = GCHandle.Alloc(item);
                ImGuiAPI.SetDragDropPayload("PlaceItemNodeDragDrop", GCHandle.ToIntPtr(mPlaceItemDragHandle).ToPointer(), (uint)sizeof(IntPtr), ImGuiCond_.ImGuiCond_None);
                ImGuiAPI.Text(item.Name);
                ImGuiAPI.EndDragDropSource();
            }
        }

        /// <summary>
        /// 获取放置节点时的 parent:
        /// 如果 Outliner 中选中了 TtHubNode 则作为 parent，否则使用 Scene
        /// </summary>
        TtNode GetPlaceNodeParent()
        {
            if (mWorldOutliner.SelectedNodes.Count > 0)
            {
                // 取最后选中的那个节点，如果它是 HubNode 就用它
                for (int i = mWorldOutliner.SelectedNodes.Count - 1; i >= 0; i--)
                {
                    if (mWorldOutliner.SelectedNodes[i] is TtHubNode hub)
                        return hub;
                }
            }
            return Scene;
        }

        /// <summary>
        /// 根据鼠标拖放位置做射线检测，计算放置坐标。
        /// 优先 LineCheck 场景几何体，fallback 到 Y=0 地面平面，最后 fallback 到相机前方。
        /// </summary>
        unsafe DVector3 CalcPlacePosition()
        {
            var camera = PreviewViewport.CameraController.Camera;
            if (camera == null)
                return DVector3.Zero;

            var start = camera.GetPosition();
            Vector3 dir = Vector3.Zero;

            // 屏幕鼠标坐标 → 视口局部坐标
            var mouseScreen = new Vector2(
                TtEngine.Instance.InputSystem.Mouse.EventMouseX,
                TtEngine.Instance.InputSystem.Mouse.EventMouseY) - PreviewViewport.ViewportPos;
            var mouseLocal = PreviewViewport.Window2Viewport(mouseScreen);

            camera.GetPickRay(ref dir, mouseLocal.X, mouseLocal.Y,
                PreviewViewport.ClientSize.X, PreviewViewport.ClientSize.Y);

            var end = start + dir.AsDVector() * 1000.0;

            // 1) 射线 vs 场景几何
            VHitResult hitResult = new VHitResult();
            List<TtNode> candidates = null;
            if (PreviewViewport.World.CollideOctree.OctreeHitTest(in start, in end, ref candidates, &hitResult))
                return hitResult.Position;

            // 2) 射线 vs Y=0 地面平面
            var ray = new DRay() { Position = start, Direction = dir };
            var groundPlane = new DPlane(DVector3.Zero, DVector3.Up);
            if (DRay.Intersects(in ray, in groundPlane, out double distance))
                return start + dir.AsDVector() * distance;

            // 3) fallback: 相机前方固定距离
            return start + dir.AsDVector() * 10.0;
        }

        /// <summary>
        /// 从 PlaceItemData 创建节点并放置到场景中
        /// </summary>
        async TtTask PlaceNodeFromItem(PlaceItemData item)
        {
            if (item?.NodeClassMeta == null || Scene == null)
                return;

            var parent = GetPlaceNodeParent();
            var nodeType = item.NodeClassMeta.ClassType.SystemType;
            var newNode = await TtNode.SpawnNode(parent, nodeType, null, null, EBoundVolumeType.Box, typeof(TtPlacement));
            if (newNode == null)
                return;

            string prefix = "Node";
            var attr = TtNode.GetNodeAttribute(nodeType);
            if (attr != null)
                prefix = attr.DefaultNamePrefix;
            newNode.NodeData.Name = $"{prefix}_{this.mWorldOutliner.NameSerialId++}";

            // 放置在相机前方
            newNode.Placement.Position = CalcPlacePosition();
            PushNodeCreateCommand(mEditorHistory, newNode, "Add Node");
        }

        public void OnEvent(in Bricks.Input.Event e)
        {
            //throw new NotImplementedException();
        }
        #region Tickable
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTick;
        private static Profiler.TimeScope ScopeTick
        {
            get
            {
                if (mScopeTick == null)
                    mScopeTick = new Profiler.TimeScope(typeof(TtSceneEditor), nameof(TickLogic));
                return mScopeTick;
            }
        }
        public void TickLogic(float ellapse)
        {
            using (new Profiler.TimeScopeHelper(ScopeTick))
            {
                PreviewViewport.TickLogic(ellapse);
            }
        }
        public void TickRender(float ellapse)
        {
            
        }
        public void TickBeginFrame(float ellapse)
        {

        }
        public void TickSync(float ellapse)
        {
            PreviewViewport.TickSync(ellapse);
        }

        public string GetWindowsName()
        {
            return AssetName.Name;
        }
        #endregion
    }

    public class TtPrefabEditorOutliner : TtWorldOutliner
    {
        public TtPrefabEditorOutliner(EGui.Slate.TtWorldViewportSlate viewport, bool regRoot)
            : base(viewport, regRoot)
        {

        }
        protected override void DrawBaseMenu(GamePlay.Scene.TtNode node)
        {
            base.DrawBaseMenu(node);
        }
        public override unsafe void DrawAsChildWindow(in Vector2 size)
        {
            base.DrawAsChildWindow(in size);
        }
    }
    public class TtPrefabEditor : TtSceneEditor
    {
        public GamePlay.Scene.TtPrefab Prefab;
        public override IO.IAsset GetAsset()
        {
            return Prefab;
        }
        public TtPrefabEditor()
        {
            mWorldOutliner = new TtPrefabEditorOutliner(PreviewViewport, false);
        }
        public override bool IsAssetLoaed { get => Prefab != null; }
        public async override Thread.Async.TtTask<bool> OpenEditor(TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            AssetName = name;
            //PreviewViewport.PreviewAsset = name;
            PreviewViewport.Title = $"Prefab:{name}";
            PreviewViewport.OnInitialize = Initialize_PreviewScene;
            // PrefabEditor 同 SceneEditor, 走飞行式滚轮 (同步推进 LookAt),
            // 避免相机逼近 LookAt 点后滚轮被 EditorCameraController 卡住推不动。
            PreviewViewport.CameralWheelMoveWithLookAt = true;
            await PreviewViewport.Initialize(TtEngine.Instance.GfxDevice.SlateApplication, TtEngine.Instance.Config.MainRPolicyName, 0, 1);

            Prefab = await name.GetAsset<TtPrefab>(PreviewViewport.World);// TtEngine.Instance.PrefabManager.CreatePrefab(PreviewViewport.World, name);
            if (Prefab == null)
                return false;
            var rpolicy = Prefab.RPolicyName;
            if (rpolicy == null)
                rpolicy = TtEngine.Instance.Config.MainRPolicyName;

            Prefab.Root.Parent = PreviewViewport.World.Root;
            Prefab.Root.NodeName = name.Name;

            ScenePropGrid.Target = Prefab;
            EditorPropGrid.Target = this;

            mWorldOutliner.Title = $"Outliner:{name}";

            TtEngine.Instance.TickableManager.AddTickable(this);

            CpuCullNode = PreviewViewport.RenderPolicy.FindNode<Graphics.Pipeline.TtCpuCullingNode>("CpuCulling");
            if (CpuCullNode != null)
            {
                CpuCullNode.VisParameter.UseEditorVisibilityFilter = true;
            }
            //System.Diagnostics.Debug.Assert(CpuCullNode != null);
            return true;
        }

        protected override void Save()
        {
            Prefab.SaveAssetTo(AssetName);
            //TtEngine.Instance.TaskCollector.AddWaitTask(TtEngine.Instance.PrefabManager.ReloadPrefab(AssetName));
        }
        protected override void Reload()
        {
            if (Prefab != null)
                Prefab.Root.Parent = null;

            System.Action action = async () =>
            {
                var saved = Prefab;
                Prefab = await AssetName.GetAsset<TtPrefab>(PreviewViewport.World);// TtEngine.Instance.PrefabManager.CreatePrefab(PreviewViewport.World,AssetName);
                Prefab.Root.Parent = PreviewViewport.World.Root;
            };
            action();
        }
    }
}

namespace EngineNS.GamePlay.Scene
{
    [Editor.TtAssetEditor(EditorType = typeof(Editor.Forms.TtSceneEditor))]
    public partial class TtScene
    {
    }

    [Editor.TtAssetEditor(EditorType = typeof(Editor.Forms.TtPrefabEditor))]
    public partial class TtPrefab
    {
    }
}
