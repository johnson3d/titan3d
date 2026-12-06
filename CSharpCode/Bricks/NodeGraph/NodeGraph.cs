using EngineNS.EGui.Controls;
using EngineNS.EGui.Controls.PropertyGrid;
using Microsoft.Build.Framework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.Threading;

namespace EngineNS.Bricks.NodeGraph
{
    public struct BuildCodeStatementsData
    {
        public CodeBuilder.TtNamespaceDeclaration NsDec;
        public CodeBuilder.TtClassDeclaration ClassDec;
        public CodeBuilder.TtMethodDeclaration MethodDec;
        public CodeBuilder.TtCodeGeneratorBase CodeGen;
        public TtNodeGraph NodeGraph;
        public TtNodeBase GraphHostNode;
        public List<CodeBuilder.TtStatementBase> CurrentStatements;
        public object UserData;
        public List<CodeBuilder.TtExpressionBase> DelegatePinExps;
        
        public void CopyTo(ref BuildCodeStatementsData data)
        {
            data.NsDec = NsDec;
            data.ClassDec = ClassDec;
            data.MethodDec = MethodDec;
            data.NodeGraph = NodeGraph;
            data.GraphHostNode = GraphHostNode;
            data.CodeGen = CodeGen;
        }
    }

    public interface IGraphEditor
    {

    }
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Bricks.NodeGraph.UNodeGraph@EngineCore", "EngineNS.Bricks.NodeGraph.UNodeGraph" })]
    public partial class TtNodeGraph : IO.BaseSerializer, IO.ISerializerNotifyEx
    {
        public virtual unsafe void Initialize()
        {
            //UpdateCanvasMenus();
            //UpdateNodeMenus();
            //UpdatePinMenus();
            SetScaleVP(1.0f / ImGuiAPI.GetWindowDpiScale());
        }
        public void OnPropertyWrite(string prop, bool fromXml)
        {
            if (prop == "Linkers")
            {
                return;
            }
        }
        public override void OnPropertyRead(object tagObject, string prop, bool fromXml)
        {
            if (prop == "Linkers@")
            {
                return;
            }
            else if (prop == "Linkers")
            {
                return;
            }
        }
        public virtual void SetDefaultActionForNode(TtNodeBase node) { }
        public virtual TtGraphRenderer GetGraphRenderer() 
        {
            throw new MissingMethodException("Need override this method");
        }
        IGraphEditor mEditor;
        [Browsable(false)]
        public IGraphEditor Editor
        {
            get
            {
                if (mEditor == null && ParentGraph != null)
                    return ParentGraph.Editor;
                return mEditor;
            }
            set { mEditor = value; }
        }
        #region 统一Undo/Redo
        // 统一Undo/Redo接入点: 宿主编辑器开门时把自己的历史栈挂到这里,
        // 结构操作(增删节点/连线/移动)自动记录为命令; 为null时所有代码路径与旧行为完全一致。
        // 子图未单独设置时回退到父图的历史栈(与Editor属性同构)。
        EngineNS.Editor.Infrastructure.TtEditorHistory mHistoryHost;
        [Browsable(false)]
        public EngineNS.Editor.Infrastructure.TtEditorHistory HistoryHost
        {
            get
            {
                if (mHistoryHost == null && ParentGraph != null)
                    return ParentGraph.HistoryHost;
                return mHistoryHost;
            }
            set { mHistoryHost = value; }
        }
        // 连线删除命令: 命令回放时IsApplying=true, 内部调用的公开方法会自动走无记录路径
        void RecordRemoveLinkCommand(PinOut oPin, PinIn iPin)
        {
            var history = HistoryHost;
            if (history == null || history.IsApplying || oPin == null || iPin == null)
                return;
            history.PushCommand(new EngineNS.Editor.Infrastructure.TtDelegateCommand($"Break Link {oPin.HostNode?.Name}.{oPin.Name} -> {iPin.HostNode?.Name}.{iPin.Name}",
                () => RemoveLink(oPin, iPin),
                () => AddLink(oPin, iPin, true)));
        }
        #endregion
        #region 连线走向点(RoutePoints)
        // 交互设计: 只有按住 Alt 时才做“鼠标 vs 连线”的碰撞检测, 平时不搜线也不改变任何已有操作。
        //   Alt+左键点连线空闲 -> 在命中位置插入一个走向点并直接进入拖拽
        //   Alt+左键拖已有走向点 -> 移动该点
        //   Alt+右键点走向点 -> 删除该点
        // 三点以上均为一条可撤销命令。走向点存的是相对起点引脚的偏移(见 TtPinLinker.RoutePoints)。
        TtPinLinker mLinkEditHoverLinker;
        /// <summary>悬停/拖动中的走向点在 RoutePoints 里的下标, -1 表示没有</summary>
        public int LinkEditHoverPoint { get; private set; } = -1;
        public TtPinLinker LinkEditHoverLinker => mLinkEditHoverLinker;
        /// <summary>悬停在连线本体(而非已有走向点)上时为 true, 渲染器据此画插入预览圈</summary>
        public bool LinkEditInsertPreview { get; private set; }
        /// <summary>插入预览位置(Canvas空间)</summary>
        public Vector2 LinkEditHitPos { get; private set; }
        public bool IsLinkRouteDragging => mLinkEditDragLinker != null;

        TtPinLinker mLinkEditDragLinker;
        int mLinkEditDragPoint = -1;
        bool mLinkEditPressActive;
        bool mLinkEditRightPressConsumed;
        bool mLinkEditAddedPoint;
        int mLinkEditHitSegment = -1;
        List<Vector2> mLinkEditBefore;
        Vector2 mLinkEditPressCanvas;
        Vector2 mLinkEditDragStartOffset;
        readonly List<Vector2> mLinkEditChainCache = new List<Vector2>();

        bool IsLinkEditKeyDown() => IsKeydown(EKey.Alt);

        /// <summary>
        /// 每帧调用(在鼠标拖拽处理之后): 维护拖点位置与 Alt 模式下的悬停状态。
        /// </summary>
        public void UpdateLinkEdit(in Vector2 screenPos)
        {
            if (mLinkEditDragLinker != null)
            {
                // 左键已经松开却没收到 LeftRelease(在窗口外松手/失焦)时立刻收尾。
                // 否则残留的拖动会把这个走向点一直粘着鼠标: 不用按Alt, 鼠标划过哪里点就被拖到哪里,
                // 看起来就是凭空多出一个不在连线上的控制点, 而且以后还能被移动。
                if (ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left) == false)
                {
                    EndLinkEditPress();
                    return;
                }
                // 拖动中即使松开Alt也继续拖, 松左键时由 EndLinkEditPress 收尾
                if (mLinkEditDragPoint < 0 || mLinkEditDragPoint >= mLinkEditDragLinker.RoutePoints.Count)
                {
                    EndLinkEditPress();
                    return;
                }
                // 按相对按下时的位移移动: 插入瞬间点恰好落在命中点上, 鼠标不动点就不会跳离连线
                var delta = ViewportRateToCanvas(in screenPos) - mLinkEditPressCanvas;
                mLinkEditDragLinker.RoutePoints[mLinkEditDragPoint] = mLinkEditDragStartOffset + delta;
                return;
            }
            mLinkEditHoverLinker = null;
            LinkEditHoverPoint = -1;
            LinkEditInsertPreview = false;
            if (!IsLinkEditKeyDown())
                return;
            HitLinkForEdit(ViewportRateToCanvas(in screenPos));
        }

        /// <summary>
        /// Alt模式下的连线命中: 先查已有走向点(吸附加大), 再查曲线本体。
        /// </summary>
        void HitLinkForEdit(in Vector2 canvasPos)
        {
            // 每次命中都从空状态重算, 否则上一次的高亮点会在本次未命中时残留, 导致删/拖错点
            mLinkEditHoverLinker = null;
            LinkEditHoverPoint = -1;
            LinkEditInsertPreview = false;
            mLinkEditHitSegment = -1;

            var styles = UNodeGraphStyles.DefaultStyles;
            float pointRadius = 9.0f * ScaleVP;
            float lineRadius = 7.0f * ScaleVP;

            TtPinLinker bestLinker = null;
            var bestPointDis = pointRadius;
            foreach (var linker in Linkers)
            {
                if (linker.InPin == null || linker.OutPin == null)
                    continue;
                if (!linker.InPin.Visible || !linker.OutPin.Visible)
                    continue;
                if (linker.RoutePoints.Count == 0)
                    continue;
                var anchor = TtLinkRoute.GetOutAnchor(linker);
                for (int i = 0; i < linker.RoutePoints.Count; i++)
                {
                    var dis = (canvasPos - (anchor + linker.RoutePoints[i])).Length();
                    if (dis < bestPointDis)
                    {
                        bestPointDis = dis;
                        bestLinker = linker;
                        LinkEditHoverPoint = i;
                    }
                }
            }
            if (bestLinker != null)
            {
                mLinkEditHoverLinker = bestLinker;
                LinkEditInsertPreview = false;
                mLinkEditHitSegment = -1;
                return;
            }

            TtPinLinker curveLinker = null;
            var bestLineDis = lineRadius;
            Vector2 bestPos = Vector2.Zero;
            int bestSeg = -1;
            foreach (var linker in Linkers)
            {
                if (linker.InPin == null || linker.OutPin == null)
                    continue;
                if (!linker.InPin.Visible || !linker.OutPin.Visible)
                    continue;
                if (!TtLinkRoute.TryHit(linker, in canvasPos, lineRadius, styles.LinkerMinDelta, styles.LinkerMaxDelta,
                        styles.BezierPixelPerSegement, mLinkEditChainCache, out var segIndex, out var nearest))
                    continue;
                var dis = (canvasPos - nearest).Length();
                if (dis < bestLineDis)
                {
                    bestLineDis = dis;
                    curveLinker = linker;
                    bestPos = nearest;
                    bestSeg = segIndex;
                }
            }
            if (curveLinker != null)
            {
                mLinkEditHoverLinker = curveLinker;
                LinkEditHitPos = bestPos;
                mLinkEditHitSegment = bestSeg;
                LinkEditInsertPreview = true;
            }
        }

        /// <summary>
        /// Alt+左键按下: 命中走向点则开始拖, 命中曲线则插入新点并开始拖。返回 true 表示已消费本次按下。
        /// </summary>
        bool TryBeginLinkEditPress(in Vector2 canvasPos)
        {
            if (!IsLinkEditKeyDown())
                return false;
            HitLinkForEdit(in canvasPos);
            var linker = mLinkEditHoverLinker;
            if (linker == null)
                return false;

            mLinkEditBefore = new List<Vector2>(linker.RoutePoints);
            mLinkEditPressCanvas = canvasPos;
            if (LinkEditHoverPoint >= 0)
            {
                mLinkEditDragPoint = LinkEditHoverPoint;
                mLinkEditAddedPoint = false;
                mLinkEditDragStartOffset = linker.RoutePoints[mLinkEditDragPoint];
            }
            else
            {
                // 段下标 i 的起点是 chain[i](即 RoutePoints[i-1]), 所以新点插在 i 恰好落在命中段的末尾
                int index = mLinkEditHitSegment;
                if (index < 0)
                    index = 0;
                if (index > linker.RoutePoints.Count)
                    index = linker.RoutePoints.Count;
                var offset = LinkEditHitPos - TtLinkRoute.GetOutAnchor(linker);
                linker.RoutePoints.Insert(index, offset);
                mLinkEditDragPoint = index;
                mLinkEditAddedPoint = true;
                mLinkEditDragStartOffset = offset;
            }
            mLinkEditDragLinker = linker;
            LinkEditHoverPoint = mLinkEditDragPoint;
            LinkEditInsertPreview = false;
            return true;
        }

        /// <summary>
        /// 左键松开/交互结束: 拖点结束, 整体封为一条可撤销命令。
        /// </summary>
        void EndLinkEditPress()
        {
            var linker = mLinkEditDragLinker;
            var before = mLinkEditBefore;
            mLinkEditDragLinker = null;
            mLinkEditDragPoint = -1;
            mLinkEditBefore = null;
            mLinkEditHitSegment = -1;
            if (linker == null || before == null)
                return;
            RecordLinkRouteCommand(linker, before, mLinkEditAddedPoint ? "Add Link Point" : "Move Link Point");
            mLinkEditAddedPoint = false;
        }

        /// <summary>
        /// Alt+右键按下: 删除命中的走向点。返回 true 表示已消费本次按下(不再弹右键菜单)。
        /// </summary>
        bool TryDeleteLinkEditPoint(in Vector2 canvasPos)
        {
            if (!IsLinkEditKeyDown())
                return false;
            HitLinkForEdit(in canvasPos);
            if (mLinkEditHoverLinker == null || LinkEditHoverPoint < 0)
                return false;
            var linker = mLinkEditHoverLinker;
            var before = new List<Vector2>(linker.RoutePoints);
            linker.RoutePoints.RemoveAt(LinkEditHoverPoint);
            LinkEditHoverPoint = -1;
            LinkEditInsertPreview = false;
            RecordLinkRouteCommand(linker, before, "Remove Link Point");
            return true;
        }

        void RecordLinkRouteCommand(TtPinLinker linker, List<Vector2> before, string name)
        {
            var after = new List<Vector2>(linker.RoutePoints);
            if (before.Count == after.Count)
            {
                bool same = true;
                for (int i = 0; i < before.Count; i++)
                {
                    if (before[i] != after[i])
                    {
                        same = false;
                        break;
                    }
                }
                if (same)
                    return;
            }
            var history = HistoryHost;
            if (history == null || history.IsApplying)
                return;
            history.PushCommand(new EngineNS.Editor.Infrastructure.TtDelegateCommand(name,
                ()=> { linker.RoutePoints.Clear(); linker.RoutePoints.AddRange(after); },
                ()=> { linker.RoutePoints.Clear(); linker.RoutePoints.AddRange(before); }));
        }
        #endregion
        [Rtti.Meta("")]
        [Browsable(false)]
        public RName AssetName { get; set; }
        [Rtti.Meta("")]
        public string GraphName { get; set; } = "NodeGraph";
        [Rtti.Meta("")]
        [Browsable(false)]
        public List<TtNodeBase> Nodes { get; } = new List<TtNodeBase>();
        [Rtti.Meta("",Order = 1)]
        [Browsable(false)]
        public List<TtPinLinker> Linkers { get; } = new List<TtPinLinker>();
        
        [Browsable(false)]
        public TtLinkingLine LinkingOp { get; } = new TtLinkingLine();
        public class FSelNodeState : EGui.Controls.PropertyGrid.IPropertyCustomization
        {
            public TtNodeBase Node;
            public Vector2 MoveOffset;
            public override int GetHashCode()
            {
                return Node.GetHashCode();
            }
            [Browsable(false)]
            public bool IsPropertyVisibleDirty { get; set; } = false;

            public void GetProperties(ref CustomPropertyDescriptorCollection collection, bool parentIsValueType)
            {
                if (Node == null)
                    return;
                var proCustom = Node as EGui.Controls.PropertyGrid.IPropertyCustomization;
                if (proCustom != null)
                {
                    proCustom.GetProperties(ref collection, parentIsValueType);
                }
                else
                {
                    var pros = TypeDescriptor.GetProperties(Node);
                    collection.InitValue(Node, Rtti.TtTypeDesc.TypeOf(Node.GetType()), pros, parentIsValueType);
                }
            }

            public object GetPropertyValue(string propertyName)
            {
                if (Node == null)
                    return null;
                var proCustom = Node as EGui.Controls.PropertyGrid.IPropertyCustomization;
                if(proCustom != null)
                {
                    return proCustom.GetPropertyValue(propertyName);
                }
                else
                {
                    var pro = Node.GetType().GetProperty(propertyName);
                    if (pro == null)
                        return null;
                    return pro.GetValue(Node);
                }
            }

            public void SetPropertyValue(string propertyName, object value)
            {
                if (Node == null)
                    return;
                var proCustom = Node as EGui.Controls.PropertyGrid.IPropertyCustomization;
                if(proCustom != null)
                {
                    proCustom.SetPropertyValue(propertyName, value);
                }
                else
                {
                    var pro = Node.GetType().GetProperty(propertyName);
                    if (pro == null)
                        return;
                    pro.SetValue(Node, value);
                }
            }
        }
        public bool SelectedNodesDirty = false;
        [Browsable(false)]
        public List<FSelNodeState> SelectedNodes { get; } = new List<FSelNodeState>();

        public Dictionary<TtNodeBase, TtNodeGraph> SubGraphs;
        [Browsable(false)]
        public TtNodeGraph ParentGraph { get; set; }

        public delegate void FOnChangeGraph(TtNodeGraph graph);
        public FOnChangeGraph OnChangeGraph;
        public void ChangeGraph(TtNodeGraph graph)
        {
            if (OnChangeGraph != null)
            {
                OnChangeGraph(graph);
            }
        }

        #region DataOp
        public void ResetGraph()
        {
            Nodes.Clear();
            Linkers.Clear();
            PreOrderLinker = null;
            PreOrderPinIn = null;
            PreOrderPinOut = null;
        }
        [Rtti.Meta("")]
        public TtNodeBase FindFirstNode(string name, bool findInSubGraphs = true)
        {
            for(int i=0; i<Nodes.Count; i++)
            {
                if (Nodes[i].Name == name)
                    return Nodes[i];
            }
            if (findInSubGraphs == false || SubGraphs == null)
                return null;
            foreach(var subGraph in SubGraphs.Values)
            {
                var node = subGraph.FindFirstNode(name, findInSubGraphs);
                if(node != null) return node;
            }
            return null;
        }
        public T FindFirstTypedNode<T>(string name, bool findInSubGraphs = true) where T : TtNodeBase
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (Nodes[i].GetType() != typeof(T))
                    continue;
                if (Nodes[i].Name == name)
                    return Nodes[i] as T;
            }
            if (findInSubGraphs == false || SubGraphs == null)
                return null;
            foreach (var subGraph in SubGraphs.Values)
            {
                var node = subGraph.FindFirstTypedNode<T>(name, findInSubGraphs);
                if (node != null) 
                    return node;
            }
            return null;
        }
        public TtNodeBase FindNode(in Guid id, bool findInSubGraphs = true)
        {
            for(int i=0; i<Nodes.Count; i++)
            {
                if (Nodes[i].NodeId == id)
                    return Nodes[i];
            }
            if (findInSubGraphs == false || SubGraphs == null)
                return null;
            
            foreach (var subGraph in SubGraphs.Values)
            {
                var node = subGraph.FindNode(id, findInSubGraphs);
                if (node != null) return node;
            }

            return null;
        }
        public void AddLink(TtNodeBase OutNode, string OutPin,
            TtNodeBase InNode, string InPin, bool bCallLinked = true)
        {
            PinOut oPin = null;
            if (OutNode != null)
            {
                oPin = OutNode.FindPinOut(OutPin);
            }
            PinIn iPin = null;
            if (InNode != null)
            {
                iPin = InNode.FindPinIn(InPin);
            }
            AddLink(oPin, iPin, bCallLinked);
        }
        public bool CanLink(PinOut oPin, PinIn iPin)
        {
            if (oPin == null || iPin == null)
                return false;
            return (oPin.HostNode.CanLinkTo(oPin, iPin.HostNode, iPin) &&
                    iPin.HostNode.CanLinkFrom(iPin, oPin.HostNode, oPin));
        }
        public void AddLink(PinOut oPin, PinIn iPin, bool bCallLinked)
        {
            foreach (var i in Linkers)
            {
                if (i.InPin == iPin && i.OutPin == oPin)
                    return;
            }
            if (CanLink(oPin, iPin))
            {
                var history = HistoryHost;
                if (history != null && history.IsApplying == false)
                {
                    // 新建连线可能隐式断开旧连线(非MultiLinks), 整体包为一条事务
                    history.BeginTransaction($"Add Link {oPin.HostNode?.Name}.{oPin.Name} -> {iPin.HostNode?.Name}.{iPin.Name}");
                    if (!iPin.MultiLinks)
                        RemoveLink(iPin);
                    if (!oPin.MultiLinks)
                        RemoveLink(oPin);
                    history.ExecuteCommand(new EngineNS.Editor.Infrastructure.TtDelegateCommand($"Add Link {oPin.HostNode?.Name}.{oPin.Name} -> {iPin.HostNode?.Name}.{iPin.Name}",
                        () => AddLink(oPin, iPin, bCallLinked),
                        () => RemoveLink(oPin, iPin)));
                    history.EndTransaction();
                    return;
                }
                if(!iPin.MultiLinks)
                    RemoveLink(iPin);
                if (!oPin.MultiLinks)
                    RemoveLink(oPin);
                var result = new TtPinLinker();
                if (iPin != null)
                {
                    result.InPin = iPin;
                }
                if (oPin != null)
                {
                    result.OutPin = oPin;
                }
                Linkers.Add(result);
                if (bCallLinked)
                {
                    oPin.HostNode.OnLinkedTo(oPin, iPin.HostNode, iPin, result);
                    iPin.HostNode.OnLinkedFrom(iPin, oPin.HostNode, oPin, result);
                }
            }
        }
        public void RemoveLink(NodePin pin)
        {
            for (int i = 0; i < Linkers.Count; i++)
            {
                var linker = Linkers[i];
                if (linker.InPin == pin || linker.OutPin == pin)
                {
                    RecordRemoveLinkCommand(linker.OutPin, linker.InPin);
                    linker.InPin.HostNode.OnRemoveLinker(linker);
                    linker.OutPin.HostNode.OnRemoveLinker(linker);
                    linker.InPin = null;
                    linker.OutPin = null;
                    Linkers.RemoveAt(i);
                    i--;
                }
            }
        }
        public void RemoveLink(PinOut oPin, PinIn iPin)
        {
            for (int i = 0; i < Linkers.Count; i++)
            {
                if (Linkers[i].InPin == iPin && Linkers[i].OutPin == oPin)
                {
                    var saved = Linkers[i];
                    _RemoveLinker(i);
                    saved.InPin = null;
                    saved.OutPin = null;
                    return;
                }
            }
        }
        private void _RemoveLinker(int index)
        {
            var linker = Linkers[index];
            RecordRemoveLinkCommand(linker.OutPin, linker.InPin);
            linker.InPin.HostNode.OnRemoveLinker(linker);
            linker.OutPin.HostNode.OnRemoveLinker(linker);
            Linkers.RemoveAt(index);
        }
        public void RemoveLinkedIn(PinIn pin)
        {
            for (int i = 0; i < Linkers.Count; i++)
            {
                if (Linkers[i].InPin == pin)
                {
                    var saved = Linkers[i];
                    _RemoveLinker(i);
                    i--;
                    saved.InPin = null;
                    saved.OutPin = null;
                }
            }
        }
        public void RemoveLinkedInExcept(PinIn pin, TtNodeBase OutNode, string OutPin)
        {
            for (int i = 0; i < Linkers.Count; i++)
            {
                if (Linkers[i].InPin == pin)
                {
                    if (Linkers[i].OutPin.HostNode == OutNode && Linkers[i].OutPin.Name == OutPin)
                        continue;
                    var saved = Linkers[i];
                    _RemoveLinker(i);
                    i--;
                    saved.InPin = null;
                    saved.OutPin = null;
                }
            }
        }
        public void RemoveLinkedOut(PinOut pin)
        {
            for (int i = 0; i < Linkers.Count; i++)
            {
                if (Linkers[i].OutPin == pin)
                {
                    var saved = Linkers[i];
                    _RemoveLinker(i);
                    i--;
                    saved.InPin = null;
                    saved.OutPin = null;
                }
            }
        }
        public void RemoveLinkedOutExcept(PinOut pin, TtNodeBase InNode, string InPin)
        {
            for (int i = 0; i < Linkers.Count; i++)
            {
                if (Linkers[i].OutPin == pin)
                {
                    if (Linkers[i].InPin.HostNode == InNode && Linkers[i].InPin.Name == InPin)
                        continue;

                    var saved = Linkers[i];
                    _RemoveLinker(i);
                    i--;
                    saved.InPin = null;
                    saved.OutPin = null;
                }
            }
        }
        public int GetNumOfOutLinker(PinOut pin)
        {
            int num = 0;
            foreach (var i in Linkers)
            {
                if (i.OutPin == pin)
                {
                    num++;
                }
            }
            return num;
        }
        public void FindOutLinker(PinOut pin, List<TtPinLinker> linkers)
        {
            linkers.Clear();
            foreach (var i in Linkers)
            {
                if (i.OutPin == pin)
                {
                    linkers.Add(i);
                }
            }
        }
        public TtPinLinker GetFirstLinker(PinOut pin)
        {
            foreach (var i in Linkers)
            {
                if (i.OutPin == pin)
                {
                    return i;
                }
            }
            return null;
        }
        public bool PinHasLinker(NodePin pin)
        {
            foreach (var i in Linkers)
            {
                if (i.InPin == pin || i.OutPin == pin)
                {
                    return true;
                }
            }
            return false;
        }
        public TtPinLinker FindInLinkerSingle(PinIn pin)
        {
            foreach (var i in Linkers)
            {
                if (i.InPin == pin)
                {
                    return i;
                }
            }
            return null;
        }
        public TtPinLinker FindOutLinkerSingle(PinOut pin)
        {
            foreach (var i in Linkers)
            {
                if (i.OutPin == pin)
                {
                    return i;
                }
            }
            return null;
        }
        public void FindInLinker(PinIn pin, List<TtPinLinker> linkers)
        {
            linkers.Clear();
            foreach (var i in Linkers)
            {
                if (i.InPin == pin)
                {
                    linkers.Add(i);
                }
            }
        }
        public TtPinLinker GetFirstLinker(PinIn pin)
        {
            foreach (var i in Linkers)
            {
                if (i.InPin == pin)
                {
                    return i;
                }
            }
            return null;
        }
        public TtNodeBase GetOppositePinNode(PinIn pin)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
            {
                return null;
            }
            return linker.OutPin?.HostNode;
        }
        public TtNodeBase GetOppositePinNode(PinOut pin)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
            {
                return null;
            }
            return linker.InPin?.HostNode;
        }
        public CodeBuilder.TtExpressionBase GetOppositePinExpression(PinIn pin, ref BuildCodeStatementsData data)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
                return null;
            return linker.OutPin?.HostNode.GetExpression(linker.OutPin, ref data);
        }
        public CodeBuilder.TtExpressionBase GetOppositePinExpression(PinOut pin, ref BuildCodeStatementsData data)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
                return null;
            return linker.InPin?.HostNode.GetExpression(linker.InPin, ref data);
        }
        public PinOut GetOppositePin(PinIn pin)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
                return null;
            return linker.OutPin;
        }
        public PinIn GetOppositePin(PinOut pin)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
                return null;
            return linker.InPin;
        }
        public Rtti.TtTypeDesc GetOppositePinType(PinIn pin)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
                return null;
            return linker.OutPin?.HostNode.GetOutPinType(linker.OutPin);
        }
        public Rtti.TtTypeDesc GetOppositePinType(PinOut pin)
        {
            var linker = GetFirstLinker(pin);
            if (linker == null)
                return null;
            return linker.InPin?.HostNode.GetInPinType(linker.InPin);
        }

        public TtNodeBase AddNode(TtNodeBase node)
        {
            node.ParentGraph = this;
            foreach (var i in Nodes)
            {
                if (i == node)
                {
                    return i;
                }
            }
            Nodes.Add(node);
            var history = HistoryHost;
            if (history != null && history.IsApplying == false)
            {
                history.PushCommand(new EngineNS.Editor.Infrastructure.TtDelegateCommand($"Add Node {node.Name}",
                    () => AddNode(node),
                    () => RemoveNode(node)));
            }
            return node;
        }
        public void RemoveNode(TtNodeBase node)
        {
            var history = HistoryHost;
            if (history != null && history.IsApplying == false)
            {
                // 级联断线逐条记录为子命令, 与节点移除合为一条事务;
                // 命令Do回放时IsApplying=true, 递归调用自动走下方无记录路径(此时连线已被子命令断开)
                history.BeginTransaction($"Remove Node {node.Name}");
                foreach (var i in node.Inputs)
                {
                    RemoveLinkedIn(i);
                }
                foreach (var i in node.Outputs)
                {
                    RemoveLinkedOut(i);
                }
                history.ExecuteCommand(new EngineNS.Editor.Infrastructure.TtDelegateCommand($"Remove Node {node.Name}",
                    () => RemoveNode(node),
                    () => AddNode(node)));
                history.EndTransaction();
                return;
            }
            node.OnRemoveNode();
            foreach (var i in node.Inputs)
            {
                RemoveLinkedIn(i);
            }
            foreach (var i in node.Outputs)
            {
                RemoveLinkedOut(i);
            }
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (Nodes[i] == node)
                {
                    Nodes.RemoveAt(i);
                    break;
                }
            }
            node.ParentGraph = null;
        }

        public bool IsInViewport(TtNodeBase node)
        {
            if (node.Position.X > PositionVP.X + SizeVP.X ||
                node.Position.Y > PositionVP.Y + SizeVP.Y ||
                node.Position.X + node.Size.X < PositionVP.X ||
                node.Position.Y + node.Size.Y < PositionVP.Y)
            {
                return false;
            }
            return true;
        }
        public void AddSelected(TtNodeBase node)
        {
            node.Selected = true;
            FSelNodeState state = new FSelNodeState();
            state.Node = node;
            SelectedNodes.Add(state);
            SelectedNodesDirty = true;
        }
        public void RemoveSelected(TtNodeBase node)
        {
            node.Selected = false;
            for (int i = 0; i < SelectedNodes.Count; i++)
            {
                if (SelectedNodes[i].Node == node)
                {
                    SelectedNodes.RemoveAt(i);
                    SelectedNodesDirty = true;
                    i--;
                }
            }
        }
        public void ClearSelected()
        {
            foreach (var i in SelectedNodes)
            {
                i.Node.Selected = false;
            }
            SelectedNodes.Clear();
            SelectedNodesDirty = true;
        }
        #endregion

        #region Event
        public enum EKey
        {
            Alt,
            Ctl,
            Shift,
        }
        public enum EMouseButton : int
        {
            Left,
            Right,
            Middle,
            Number,
        };
        public bool[] ButtonPress = new bool[(int)EMouseButton.Number];
        public Vector2 PressPosition;
        public Vector2 DragPosition;

        protected Vector2 PositionVP;
        protected Vector2 SizeVP = new Vector2(1, 1);
        //Vector2 MoveVPOffset;

        public Vector2 PhysicalSizeVP;
        public float ScaleVP = 1.0f;
        public float ScaleVPWithDpiScale
        {
            get
            {
                unsafe
                {
                    return ScaleVP * ImGuiAPI.GetWindowDpiScale();
                }
            }
        }

        protected bool IsZooming;
        protected Vector2 ZoomCenter;
        protected bool mIsMovingSelNodes;
        [Browsable(false)]
        public bool IsMovingSelNodes => mIsMovingSelNodes;

        public enum EGraphMenu
        {
            None,
            Canvas,
            Node,
            Pin,
            Object,
        };

        EGraphMenu mCurMenuType;
        public bool FirstSetCurMenuType = false;
        [Browsable(false)]
        public EGraphMenu CurMenuType
        {
            get => mCurMenuType;
            set
            {
                if(mCurMenuType != value)
                    FirstSetCurMenuType = true;
                mCurMenuType = value;
            }
        }
        public object PopMenuPressObject;
        public Vector2 PopMenuPosition;
        public TtMenuItem CanvasMenus = new TtMenuItem();
        public TtMenuItem NodeMenus = new TtMenuItem();
        public TtMenuItem PinMenus = new TtMenuItem();
        public TtMenuItem ObjectMenus = new TtMenuItem();

        public bool CanvasMenuDirty = true;
        public virtual void UpdateCanvasMenus()
        {
            CanvasMenus.SubMenuItems.Clear();
            CanvasMenus.Text = "Canvas";
        }

        static List<TtNodeBase> mCopyedNodes = new List<TtNodeBase>();
        static Dictionary<NodePin, NodePin> mCopyedPins = new Dictionary<NodePin, NodePin>();
        static Dictionary<NodePin, NodePin> mCopyedLinkers = new Dictionary<NodePin, NodePin>();
        public void Copy()
        {
            mCopyedNodes.Clear();
            mCopyedLinkers.Clear();
            for (int i = 0; i < SelectedNodes.Count; i++)
            {
                mCopyedNodes.Add(SelectedNodes[i].Node);
            }
            for (int i = 0; i < Linkers.Count; i++)
            {
                if (mCopyedNodes.Contains(Linkers[i].InNode) &&
                   mCopyedNodes.Contains(Linkers[i].OutNode))
                {
                    mCopyedLinkers[Linkers[i].OutPin] = Linkers[i].InPin;
                }
            }
        }
        public void Paste(in Vector2 screenPt)
        {
            if (mCopyedNodes.Count <= 0)
                return;

            HistoryHost?.BeginTransaction("Paste Nodes");
            ClearSelected();
            mCopyedPins.Clear();
            var min = mCopyedNodes[0].Position;
            var max = mCopyedNodes[0].Size + min;
            for (int i = 0; i < mCopyedNodes.Count; i++)
            {
                var node = mCopyedNodes[i];
                var nodeMin = node.Position;
                var nodeMax = nodeMin + node.Size;
                if (min.X > nodeMin.X)
                    min.X = nodeMin.X;
                if (min.Y > nodeMin.Y)
                    min.Y = nodeMin.Y;
                if (max.X < nodeMax.X)
                    max.X = nodeMax.X;
                if (max.Y < nodeMax.Y)
                    max.Y = nodeMax.Y;

                var copyedNode = Rtti.TtTypeDescManager.CreateInstance(node.GetType()) as TtNodeBase;
                node.CopyTo(copyedNode);
                copyedNode.UserData = this;
                SetDefaultActionForNode(copyedNode);
                AddNode(copyedNode);
                AddSelected(copyedNode);

                for (int pinIdx = 0; pinIdx < node.Inputs.Count; pinIdx++)
                {
                    var srcPin = node.Inputs[pinIdx];
                    var tagPin = copyedNode.Inputs[pinIdx];
                    mCopyedPins[srcPin] = tagPin;
                }
                for (int pinIdx = 0; pinIdx < node.Outputs.Count; pinIdx++)
                {
                    var srcPin = node.Outputs[pinIdx];
                    var tagPin = copyedNode.Outputs[pinIdx];
                    mCopyedPins[srcPin] = tagPin;
                }
            }

            var center = (min + max) * 0.5f;
            var newCenter = ViewportRateToCanvas(screenPt);
            for (int i = 0; i < SelectedNodes.Count; i++)
            {
                var node = SelectedNodes[i].Node;
                node.Position += newCenter - center;
            }

            foreach (var linker in mCopyedLinkers)
            {
                var outPin = mCopyedPins[linker.Key] as PinOut;
                var inPin = mCopyedPins[linker.Value] as PinIn;
                AddLink(outPin, inPin, true);
            }
            HistoryHost?.EndTransaction();
        }

        public void DeleteSelectedNodes()
        {
            HistoryHost?.BeginTransaction(SelectedNodes.Count == 1 ? $"Remove Node {SelectedNodes[0].Node.Name}" : $"Remove {SelectedNodes.Count} Nodes");
            foreach (var i in SelectedNodes)
            {
                RemoveNode(i.Node);
            }
            HistoryHost?.EndTransaction();
            ClearSelected();
        }

        public bool NodeMenuDirty = false;
        public virtual void UpdateNodeMenus()
        {
            NodeMenus.SubMenuItems.Clear();
            NodeMenus.Text = "Node";
            NodeMenus.AddMenuSeparator("GENERAL");
            NodeMenus.AddMenuItem(
                "Delete Node", null,
                (TtMenuItem item, object sender) =>
                {
                    var pNode = sender as TtNodeBase;
                    if (pNode == null)
                        return;

                    this.RemoveNode(pNode);
                });
            NodeMenus.AddMenuItem(
                "Delete Selected", null,
                (TtMenuItem item, object sender) =>
                {
                    DeleteSelectedNodes();
                },
                (TtMenuItem item, object sender) =>
                {
                    if (SelectedNodes.Count == 0)
                        item.MenuState.Enable = false;
                    else
                        item.MenuState.Enable = true;
                    return true;
                });
            NodeMenus.AddMenuItem(
                "Copy", null,
                (TtMenuItem item, object sender) =>
                {
                    Copy();
                });
            NodeMenus.AddMenuSeparator("ORGANIZATION");
            NodeMenus.AddMenuItem(
                "Collapse Nodes", null,
                (TtMenuItem item, object sender) =>
                {
                    var nodeList = new List<TtNodeBase>(SelectedNodes.Count);
                    for (int i = 0; i < SelectedNodes.Count; i++)
                    {
                        nodeList.Add(SelectedNodes[i].Node);
                    }
                    CollapseNodes(nodeList);
                },
                (TtMenuItem item, object sender) =>
                {
                    if(SelectedNodes.Count == 0)
                        item.MenuState.Enable = false;
                    else
                        item.MenuState.Enable = true;
                    return true;
                });
            NodeMenus.AddMenuItem(
                "Expand Nodes", null,
                (TtMenuItem item, object sender) =>
                {
                    var nodeList = new List<TtNodeBase>(SelectedNodes.Count);
                    for (int i = 0; i < SelectedNodes.Count; i++)
                    {
                        nodeList.Add(SelectedNodes[i].Node);
                    }
                    ExpandNodes(nodeList);
                },
                (TtMenuItem item, object sender) =>
                {
                    for (int i = 0; i < SelectedNodes.Count; i++)
                    {
                        if (SelectedNodes[i].Node.GetType().GetInterface("IUnionNode") != null)
                            return true;
                    }

                    return false;
                });

            if(SelectedNodes.Count == 1)
            {
                var cNode = SelectedNodes[0].Node as INodeWithContextMenu;
                if(cNode != null)
                {
                    var subMenus = cNode.ContextMenu.SubMenuItems;
                    for(int cmIdx = 0; cmIdx < subMenus.Count; cmIdx++)
                    {
                        NodeMenus.SubMenuItems.Add(subMenus[cmIdx]);
                    }
                }
            }
        }
        public virtual void CollapseNodes(List<TtNodeBase> nodeList)
        {
            throw new InvalidOperationException("Need override this method");
        }
        public virtual void ExpandNodes(List<TtNodeBase> nodeList)
        {
            for(int i=0; i<nodeList.Count; i++)
            {
                var node = nodeList[i] as IUnionNode;
                if (node == null)
                    continue;

                IUnionNode.ExpandUnionNode(this, node);
            }
        }
        public bool PinMenuDirty = false;
        public virtual void UpdatePinMenus()
        {
            PinMenus.SubMenuItems.Clear();
            PinMenus.Text = "Pin";
            PinMenus.AddMenuItem(
                "Break All", null,
                (TtMenuItem item, object sender) =>
                {
                    if (PopMenuPressObject != null &&
                        Rtti.TtTypeDesc.CanCast(PopMenuPressObject.GetType(), typeof(NodePin)))
                    {
                        this.RemoveLink(this.PopMenuPressObject as NodePin);
                        PopMenuPressObject = null;
                    }
                });
            if (PopMenuPressObject != null)
            {
                var pin = PopMenuPressObject as NodePin;
                if (pin != null)
                {
                    pin.HostNode.RegPinContextMenus(pin, PinMenus.SubMenuItems);
                }
            }
        }
        public bool PinLinkMenuDirty = false;
        public virtual void UpdatePinLinkMenu()
        {
            //PopMenuPressObject
        }

        public virtual bool IsKeydown(EKey key)
        {
            switch(key)
            {
                case EKey.Ctl:
                    return TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_LCTRL) || TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_RCTRL);
                case EKey.Shift:
                    return TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_LSHIFT) || TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_RSHIFT);
                case EKey.Alt:
                    return TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_LALT) || TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_RALT);
            }

            return false;
        }
        public object HitObject(float x, float y)
        {
            foreach (var i in Nodes)
            {
                if (i.IsHit(x, y))
                {
                    var pin = i.IsHitPin(x, y);
                    if (pin != null)
                        return pin;
                    return i;
                }
            }
            return null;
        }
        public Vector2 ToScreenPos(float x, float y)
        {
            return new Vector2(x / PhysicalSizeVP.X, y / PhysicalSizeVP.Y);
        }
        public void SetPhysicalSizeVP(float x, float y)
        {
            PhysicalSizeVP = new Vector2(x, y);
            SizeVP = PhysicalSizeVP * ScaleVP;
        }
        public unsafe void SetScaleVP(float scale)
        {
            var dpiScale = ImGuiAPI.GetWindowDpiScale();
            ScaleVP = scale;
            if (ScaleVPWithDpiScale > 2.0f)
            {
                ScaleVP = 2.0f / dpiScale;
            }
            else if (ScaleVPWithDpiScale < 0.2f)
            {
                ScaleVP = 0.2f / dpiScale;
            }
            SizeVP = PhysicalSizeVP * ScaleVP;
        }
        public Vector2 CanvasToViewportRate(in Vector2 pos)
        {
            var t = pos - PositionVP;
            t.X /= SizeVP.X;
            t.Y /= SizeVP.Y;
            return t;
        }
        public Vector2 ViewportRateToCanvas(in Vector2 pos)
        {
            Vector2 t;
            t.X = pos.X * SizeVP.X;
            t.Y = pos.Y * SizeVP.Y;
            return t + PositionVP;
        }
        public Vector2 CanvasToViewport(in Vector2 pos)
        {
            var rate = CanvasToViewportRate(in pos);
            Vector2 t;
            t.X = PhysicalSizeVP.X * rate.X;
            t.Y = PhysicalSizeVP.Y * rate.Y;
            return t;
        }
        public void GetSelectNodes(in Vector2 start, in Vector2 end, List<TtNodeBase> OutNodes)
        {
            foreach (var i in Nodes)
            {
                if (i.IsHitRect(start, end))
                {
                    OutNodes.Add(i);
                }
            }
        }
        // 把视口平移到让目标节点居中(可选同时选中), 供"按名字查找定位节点"UI使用。
        // 居中方程: 视口显示画布区间 [PositionVP, PositionVP + SizeVP], 令节点中心落在视口中心
        // => PositionVP = nodeCenter - SizeVP * 0.5
        public void FocusToNode(TtNodeBase node, bool select = true)
        {
            if (node == null)
                return;
            if (select)
            {
                ClearSelected();
                AddSelected(node);
            }
            var nodeCenter = node.Position + node.Size * 0.5f;
            PositionVP = nodeCenter - SizeVP * 0.5f;
        }

        public void ResetButtonPress()
        {
            for(int i = 0; i < ButtonPress.Length; i++)
            {
                ButtonPress[i] = false;
            }
            mLinkEditPressActive = false;
            mLinkEditRightPressConsumed = false;
            mLinkEditDragLinker = null;
            mLinkEditDragPoint = -1;
            mLinkEditBefore = null;
            mLinkEditHoverLinker = null;
            LinkEditHoverPoint = -1;
            LinkEditInsertPreview = false;
        }
        public bool MultiSelectionMode = false;
        public void LeftPress(in Vector2 screenPos)
        {
            ButtonPress[(int)EMouseButton.Left] = true;
            PressPosition = ViewportRateToCanvas(in screenPos);

            // Alt+双击连线: 一次清空这条线的手工走向点(双击第一下可能已经插了一个点, 一并清掉)
            if (IsKeydown(EKey.Alt) && ImGuiAPI.IsMouseDoubleClicked(ImGuiMouseButton_.ImGuiMouseButton_Left) &&
                HitObject(PressPosition.X, PressPosition.Y) == null)
            {
                HitLinkForEdit(in PressPosition);
                var hoverLinker = mLinkEditHoverLinker;
                if (hoverLinker != null && hoverLinker.RoutePoints.Count > 0)
                {
                    var before = new List<Vector2>(hoverLinker.RoutePoints);
                    hoverLinker.RoutePoints.Clear();
                    mLinkEditHoverLinker = null;
                    LinkEditHoverPoint = -1;
                    LinkEditInsertPreview = false;
                    RecordLinkRouteCommand(hoverLinker, before, "Clear Link Points");
                    return;
                }
            }

            // Alt+左键: 只在空白画布区域(不压节点/引脚)上对连线做加/拖走向点, 命中则吞掉本次按下
            if (IsKeydown(EKey.Alt) && HitObject(PressPosition.X, PressPosition.Y) == null &&
                TryBeginLinkEditPress(in PressPosition))
            {
                mLinkEditPressActive = true;
                MultiSelectionMode = false;
                return;
            }

            var hit = HitObject(PressPosition.X, PressPosition.Y);
            MultiSelectionMode = false;
            if (hit == null)
            {
                MultiSelectionMode = true;
                return;
            }

            var pKls = hit.GetType();
            if (Rtti.TtTypeDesc.CanCast(pKls, typeof(TtNodeBase)))
            {
                var node = hit as TtNodeBase;
                if (node.Selected)
                {
                    if(this.IsKeydown(EKey.Ctl))
                        RemoveSelected(node);
                }
                else
                {
                    if (!IsKeydown(EKey.Ctl) && !IsKeydown(EKey.Shift))
                        ClearSelected();
                    AddSelected(node);
                }
                if(node.IsHitTitle(PressPosition.X, PressPosition.Y))
                {
                    mIsMovingSelNodes = true;
                    mMoveRecord.Clear();
                    foreach (var i in SelectedNodes)
                    {
                        i.MoveOffset = PressPosition - i.Node.Position;
                        mMoveRecord.Add((i.Node, i.Node.Position));
                    }
                }
            }
            else if (Rtti.TtTypeDesc.CanCast(pKls, typeof(NodePin)))
            {
                var pin = hit as NodePin;
                var pinIn = hit as PinIn;
                bool canHasContextMenu = true;
                if(pinIn != null && pinIn.EditValue != null)
                {
                    canHasContextMenu = pinIn.EditValue.IsPopupPinContextMenu();
                }
                if(canHasContextMenu)
                {
                    LinkingOp.StartPin = pin;
                    LinkingOp.HoverPin = pin;
                    LinkingOp.BlockingEnd = PressPosition;
                    PopMenuPressObject = pin.HostNode.GetPinType(pin);
                    PinLinkMenuDirty = true;
                }
            }
        }

        public void LeftRelease(in Vector2 screenPos)
        {
            DragPosition = ViewportRateToCanvas(in screenPos);
            if (mLinkEditPressActive)
            {
                mLinkEditPressActive = false;
                ButtonPress[(int)EMouseButton.Left] = false;
                EndLinkEditPress();
                return;
            }
            //if (ButtonPress[EMouseButton::Left])
            TtNodeBase pressNode = null;
            if (CurMenuType == EGraphMenu.None)
            {
                if (!mIsMovingSelNodes)
                {
                    if (LinkingOp.IsDraging)
                    {
                        var hit = LinkingOp.HoverPin; //HitObject(DragPosition.X, DragPosition.Y);
                        if (hit != null)
                        {
                            var pKls = hit.GetType();
                            if (Rtti.TtTypeDesc.CanCast(pKls,typeof(PinIn)) &&
                                Rtti.TtTypeDesc.CanCast(LinkingOp.StartPin.GetType(),typeof(PinOut)))
                            {
                                var outPin = LinkingOp.StartPin as PinOut;
                                var inPin = hit as PinIn;
                                AddLink(outPin, inPin, true);
                                pressNode = inPin.HostNode;
                            }
                            else if (
                                Rtti.TtTypeDesc.CanCast(pKls,typeof(PinOut)) &&
                                Rtti.TtTypeDesc.CanCast(LinkingOp.StartPin.GetType(),typeof(PinIn)))
                            {
                                var outPin = hit as PinOut;
                                var inPin = LinkingOp.StartPin as PinIn;
                                AddLink(outPin, inPin, true);
                                pressNode = outPin.HostNode;
                            }
                            //else
                            //{
                            //    pressNode = hit as UNodeBase;
                            //}
                        }
                        else
                        {
                            // 打开该pin关联的菜�?
                            PopMenuPosition = ViewportRateToCanvas(in screenPos);
                            if(PopMenuPressObject != null && PopMenuPressObject != this)
                            {
                                CurMenuType = EGraphMenu.Object;
                            }
                        }
                    }
                    else
                    {
                        var hit = HitObject(DragPosition.X, DragPosition.Y);
                        var hitPin = hit as NodePin;
                        if (hitPin != null)
                        {
                            hitPin.HostNode.OnLButtonClicked(hitPin);
                            pressNode = hitPin.HostNode;
                        }
                        else
                        {
                            var hitNode = hit as TtNodeBase;
                            if (hitNode != null)
                            {
                                hitNode.OnLButtonClicked(null);
                                pressNode = hitNode;
                            }
                            else
                                OnLButtonClicked();
                        }

                        if(MultiSelectionMode)
                        {
                            if(!this.IsKeydown(EKey.Shift) && !this.IsKeydown(EKey.Ctl))
                                ClearSelected();
                            var start = PressPosition;
                            var end = DragPosition;
                            if (start.X > end.X)
                            {
                                var save = end.X;
                                end.X = start.X;
                                start.X = save;
                            }
                            if (start.Y > end.Y)
                            {
                                var save = end.Y;
                                end.Y = start.Y;
                                start.Y = save;
                            }
                            List<TtNodeBase> sels = new List<TtNodeBase>();
                            GetSelectNodes(start, end, sels);
                            if(this.IsKeydown(EKey.Ctl))
                            {
                                foreach (var i in sels)
                                {
                                    if (i.Selected)
                                        RemoveSelected(i);
                                    else
                                        AddSelected(i);
                                }
                            }
                            else
                            {
                                foreach (var i in sels)
                                {
                                    AddSelected(i);
                                }
                            }
                        }

                    }
                }
                else
                {
                    if(PreOrderLinker != null)
                    {
                        AddLink(PreOrderLinker.OutPin, PreOrderPinIn, true);
                        AddLink(PreOrderPinOut, PreOrderLinker.InPin, true);
                        // todo: rearrange
                    }
                    else
                    {
                        var hit = HitObject(DragPosition.X, DragPosition.Y);
                        var hitPin = hit as NodePin;
                        if (hitPin != null)
                            hitPin.HostNode.OnLButtonClicked(hitPin);
                        else
                        {
                            var hitNode = hit as TtNodeBase;
                            if (hitNode != null)
                                hitNode.OnLButtonClicked(null);
                            else
                                OnLButtonClicked();
                        }
                    }
                }
            }
            ButtonPress[(int)EMouseButton.Left] = false;
            if (mIsMovingSelNodes)
            {
                RecordMoveCommand();
            }
            mIsMovingSelNodes = false;
            mLastDragDirection = Vector2.Zero;
            mShakeTime = 0;
            if (OnLinkingUp(LinkingOp, pressNode))
            {
                LinkingOp.StartPin = null;
            }
            //LinkingOp.StartPin = null;
            MultiSelectionMode = false;
            PreOrderLinker = null;
            PreOrderPinIn = null;
            PreOrderPinOut = null;
            mCheckCopyDrag = true;
        }

        public void RightPress(in Vector2 screenPos)
        {
            ButtonPress[(int)EMouseButton.Right] = true;
            PressPosition = ViewportRateToCanvas(in screenPos);
            // Alt+右键删走向点: 消费掉本次按下, 避免右键晚些弹出画布菜单
            if (HitObject(PressPosition.X, PressPosition.Y) == null && TryDeleteLinkEditPoint(in PressPosition))
            {
                mLinkEditRightPressConsumed = true;
                return;
            }
            var hit = HitObject(PressPosition.X, PressPosition.Y);
            if (hit == null)
                return;
        }
        public void RightRelease(in Vector2 screenPos)
        {
            if (mLinkEditRightPressConsumed)
            {
                mLinkEditRightPressConsumed = false;
                ButtonPress[(int)EMouseButton.Right] = false;
                return;
            }
            PopMenuPosition = ViewportRateToCanvas(in screenPos);
            if(PopMenuPressObject != null)
            {
                var pKls = PopMenuPressObject.GetType();
                if (pKls == typeof(PinIn) || pKls == typeof(PinOut))
                {
                    var pin = PopMenuPressObject as NodePin;
                    if(pin != null && pin.HostNode != null)
                        pin.HostNode.UnregPinContextMenus(pin, PinMenus.SubMenuItems);
                }
            }

            PopMenuPressObject = HitObject(PopMenuPosition.X, PopMenuPosition.Y);
            if (PopMenuPressObject != null)
            {
                var pKls = PopMenuPressObject.GetType();
                if (pKls == typeof(PinIn) || pKls == typeof(PinOut))
                {
                    CurMenuType = EGraphMenu.Pin;
                    PinMenuDirty = true;
                }
                else if (Rtti.TtTypeDesc.CanCast(pKls, typeof(TtNodeBase)))
                {
                    CurMenuType = EGraphMenu.Node;
                    NodeMenuDirty = true;
                }
            }
            else
            {
                CurMenuType = EGraphMenu.Canvas;
                PopMenuPressObject = this;
            }
            ButtonPress[(int)EMouseButton.Right] = false;
        }
        public void MiddlePress(in Vector2 screenPos)
        {
            ButtonPress[(int)EMouseButton.Middle] = true;
            PressPosition = ViewportRateToCanvas(in screenPos);
        }
        public void MiddleRelease(in Vector2 screenPos)
        {
            var pos = ViewportRateToCanvas(in screenPos);
            var hit = HitObject(pos.X, pos.Y);
            if (hit != null)
            {

            }

            ButtonPress[(int)EMouseButton.Middle] = false;
        }
        Vector2 mLastDragPosition;
        Vector2 mLastDragDirection;
        int mShakeTime = 0;
        float mShakeElapsedSecond = 0;
        bool mCheckCopyDrag = true;
        public bool CheckMouseShake()
        {
            var dir = DragPosition - mLastDragPosition;
            dir.Normalize();
            if (mLastDragDirection == Vector2.Zero)
            {
                mShakeElapsedSecond = 0.0f;
                mLastDragDirection = dir;
                return false;
            }

            mShakeElapsedSecond += EngineNS.TtEngine.Instance.ElapsedSecond;
            var dotVal = Vector2.Dot(dir, mLastDragDirection);
            if(dotVal < 0)
            {
                mLastDragDirection = dir;
                if (mShakeElapsedSecond < 0.3f)
                {
                    mShakeElapsedSecond = 0.0f;
                    mShakeTime++;
                    if(mShakeTime >= 6)
                    {
                        mShakeTime = 0;
                        return true;
                    }
                }
                else
                    mShakeTime = 0;
            }

            return false;
        }
        public void PressDrag(in Vector2 screenPos)
        {
            mLastDragPosition = DragPosition;
            DragPosition = ViewportRateToCanvas(in screenPos);
            LinkingOp.DragPosition = DragPosition;
            LinkingOp.HoverPin = null;
            object hit = null;
            if(LinkingOp.IsDraging)
            {
                float minLen = 50;
                for (int i = 0; i < Nodes.Count; i++)
                {
                    if (Nodes[i] == LinkingOp.StartPin.HostNode)
                        continue;

                    if (Vector2.Intersects(Nodes[i].Position, Nodes[i].Position + Nodes[i].Size, DragPosition, 50))
                    {
                        if (LinkingOp.StartPin is PinIn)
                        {
                            for (int pinId = 0; pinId < Nodes[i].Outputs.Count; pinId++)
                            {
                                var pin = Nodes[i].Outputs[pinId];
                                var len = (DragPosition - (pin.HotPosition + pin.HotSize * 0.5f)).Length();
                                if (len < minLen && CanLink(pin, LinkingOp.StartPin as PinIn))
                                {
                                    hit = pin;
                                    minLen = len;
                                }
                            }
                        }
                        else
                        {
                            for (int pinId = 0; pinId < Nodes[i].Inputs.Count; pinId++)
                            {
                                var pin = Nodes[i].Inputs[pinId];
                                var len = (DragPosition - (pin.HotPosition + pin.HotSize * 0.5f)).Length();
                                if (len < minLen && CanLink(LinkingOp.StartPin as PinOut, pin))
                                {
                                    hit = pin;
                                    minLen = len;
                                }
                            }
                        }
                    }
                }
            }
            else
                hit = HitObject(DragPosition.X, DragPosition.Y);
            if (hit != null)
            {
                if(Rtti.TtTypeDesc.CanCast(hit.GetType(), typeof(NodePin)))
                {
                    LinkingOp.HoverPin = hit as NodePin;
                    if (LinkingOp.HoverPin != null)
                    {
                        LinkingOp.HoverPin.HostNode.OnMouseStayPin(LinkingOp.HoverPin, this);
                    }
                }
                else if(Rtti.TtTypeDesc.CanCast(hit.GetType(), typeof(TtNodeBase)))
                {
                    var node = hit as TtNodeBase;
                    if(node.HasError && node.CodeExcept != null)
                    {
                        EGui.Controls.CtrlUtility.DrawHelper(node.CodeExcept.ErrorInfo);
                    }
                }
            }

            if (ButtonPress[(int)EMouseButton.Left])
            {
                if (mIsMovingSelNodes)
                {
                    if (ImGuiAPI.IsMouseDragging(ImGuiMouseButton_.ImGuiMouseButton_Left, -1))
                    {
                        if(IsKeydown(EKey.Shift) && mCheckCopyDrag)
                        {
                            mCheckCopyDrag = false;
                            // copy selected nodes
                            List<FSelNodeState> copyedNodes = new List<FSelNodeState>(SelectedNodes.Count);
                            foreach (var i in SelectedNodes)
                            {
                                var type = Rtti.TtTypeDesc.TypeOf(i.Node.GetType());
                                var node = Rtti.TtTypeDescManager.CreateInstance(type) as TtNodeBase;
                                i.Node.CopyTo(node);
                                node.Name = i.Node.Name + "_copy";
                                node.UserData = i.Node.UserData;
                                node.Position = i.Node.Position;
                                SetDefaultActionForNode(node);
                                this.AddNode(node);
                                i.Node.Selected = false;
                                node.Selected = true;
                                copyedNodes.Add(new FSelNodeState()
                                {
                                    Node = node,
                                    MoveOffset = i.MoveOffset,
                                });
                            }
                            SelectedNodes.Clear();
                            SelectedNodes.AddRange(copyedNodes.ToArray());
                            SelectedNodesDirty = true;
                        }
                        foreach (var i in SelectedNodes)
                        {
                            i.Node.Position = DragPosition - i.MoveOffset;
                        }
                    }
                    CheckNodeIntersectLink(DragPosition);
                    if(CheckMouseShake())
                    {
                        HistoryHost?.BeginTransaction("Shake Break Links");
                        if(SelectedNodes.Count == 1)
                        {
                            var node = SelectedNodes[0].Node;
                            var inLinkers = new List<TtPinLinker>(node.Inputs.Count);
                            for (int pI = 0; pI < node.Inputs.Count; pI++)
                            {
                                var inPin = node.Inputs[pI];
                                for (int i = 0; i < Linkers.Count; i++)
                                {
                                    if (Linkers[i].InPin == inPin)
                                    {
                                        inLinkers.Add(Linkers[i]);
                                    }
                                }
                            }
                            var outLinkers = new List<TtPinLinker>(node.Outputs.Count);
                            for(int pI = 0; pI < node.Outputs.Count; pI++)
                            {
                                var outPin = node.Outputs[pI];
                                for(int i=0; i<Linkers.Count; i++)
                                {
                                    if(Linkers[i].OutPin == outPin)
                                    {
                                        outLinkers.Add(Linkers[i]);
                                    }
                                }
                            }
                            unsafe
                            {
                                var used = stackalloc bool[outLinkers.Count];
                                for (int i = 0; i < inLinkers.Count; i++)
                                {
                                    for (int j = 0; j < outLinkers.Count; j++)
                                    {
                                        if (used[j])
                                            continue;

                                        if (CanLink(inLinkers[i].OutPin, outLinkers[j].InPin))
                                        {
                                            used[j] = true;
                                            AddLink(inLinkers[i].OutPin, outLinkers[j].InPin, true);
                                            break;
                                        }
                                    }
                                    inLinkers[i].InPin?.HostNode.OnRemoveLinker(inLinkers[i]);
                                    inLinkers[i].OutPin?.HostNode.OnRemoveLinker(inLinkers[i]);
                                    RecordRemoveLinkCommand(inLinkers[i].OutPin, inLinkers[i].InPin);
                                    inLinkers[i].InPin = null;
                                    inLinkers[i].OutPin = null;
                                    Linkers.Remove(inLinkers[i]);
                                }
                                for(int i=0; i<outLinkers.Count; i++)
                                {
                                    outLinkers[i].InPin?.HostNode.OnRemoveLinker(outLinkers[i]);
                                    outLinkers[i].OutPin?.HostNode.OnRemoveLinker(outLinkers[i]);
                                    RecordRemoveLinkCommand(outLinkers[i].OutPin, outLinkers[i].InPin);
                                    outLinkers[i].InPin = null;
                                    outLinkers[i].OutPin = null;
                                    Linkers.Remove(outLinkers[i]);
                                }
                            }
                        }
                        else
                        {
                            foreach(var node in SelectedNodes)
                            {
                                foreach (var iPin in node.Node.Inputs)
                                {
                                    RemoveLinkedIn(iPin);
                                }
                                foreach (var oPin in node.Node.Outputs)
                                {
                                    RemoveLinkedOut(oPin);
                                }
                            }
                        }
                        HistoryHost?.EndTransaction();
                    }
                }
                else
                {
                    if (LinkingOp.IsDraging && LinkingOp.IsBlocking == false)
                    {
                        LinkingOp.BlockingEnd = DragPosition;
                    }
                }

                // move viewport when drag to edge
                float edgeDelta = 20;
                float edgeMoveSpeed = 500 * TtEngine.Instance.ElapsedSecond;
                var delta = DragPosition - PositionVP;
                if (delta.X <= edgeDelta)
                    PositionVP.X -= edgeMoveSpeed;
                else if (delta.X >= (SizeVP.X - edgeDelta))
                    PositionVP.X += edgeMoveSpeed;
                if (delta.Y <= edgeDelta)
                    PositionVP.Y -= edgeMoveSpeed;
                else if (delta.Y >= (SizeVP.Y - edgeDelta))
                    PositionVP.Y += edgeMoveSpeed;
            }
            else if (ButtonPress[(int)EMouseButton.Middle])
            {
                Vector2 t;
                t.X = screenPos.X * SizeVP.X;
                t.Y = screenPos.Y * SizeVP.Y;
                var NewPositionVP = PressPosition - t;
                PositionVP = NewPositionVP;
            }
        }

        public TtPinLinker PreOrderLinker;
        public PinIn PreOrderPinIn;
        public PinOut PreOrderPinOut;
        // 拖动开始时记录选中节点旧位置, 拖动结束封为一条可撤销的移动命令
        readonly List<(TtNodeBase Node, Vector2 OldPos)> mMoveRecord = new List<(TtNodeBase, Vector2)>();
        void RecordMoveCommand()
        {
            var history = HistoryHost;
            if (history == null || history.IsApplying || mMoveRecord.Count == 0)
            {
                mMoveRecord.Clear();
                return;
            }
            var moved = new List<(TtNodeBase Node, Vector2 OldPos, Vector2 NewPos)>();
            foreach (var i in mMoveRecord)
            {
                // Shift拖拽复制时SelectedNodes已替换为副本, 副本由AddNode命令覆盖, 原节点未动不记录
                if (i.Node.Position != i.OldPos)
                    moved.Add((i.Node, i.OldPos, i.Node.Position));
            }
            mMoveRecord.Clear();
            if (moved.Count == 0)
                return;
            history.PushCommand(new EngineNS.Editor.Infrastructure.TtDelegateCommand(moved.Count == 1 ? $"Move Node {moved[0].Node.Name}" : $"Move {moved.Count} Nodes",
                () => { foreach (var m in moved) m.Node.Position = m.NewPos; },
                () => { foreach (var m in moved) m.Node.Position = m.OldPos; }));
        }
        // 依据 DAG 结构对整图节点做分层(Sugiyama 风格)自动排布:
        // 边方向为 OutNode(输出/上游) -> InNode(输入/下游), 故上游在左、下游在右, 与自左向右的数据流一致。
        // 步骤: 1)最长路径求最早层级, 再按连通分量反向压缩为尽量晚的层级(ALAP)
        // 2)列内用重心法(barycenter)多轮排序减少连线交叉 3)按列宽累加计算X、列内堆叠计算Y并竖直居中
        // 4)孤立节点排到主图下方 5)整体重排封为一条可撤销命令。
        public void AutoLayout()
        {
            AutoLayoutNodes(Nodes, null, "Auto Layout");
        }
        // 仅整理当前选中节点。以整图拓扑中最接近下游根节点的选中节点为锚点,
        // 锚点位置保持不变, 其他选中节点按其内部连接关系重新排布。
        public void AutoLayoutSelected()
        {
            if (SelectedNodes.Count < 2)
                return;

            var layoutNodes = new List<TtNodeBase>(SelectedNodes.Count);
            foreach (var selected in SelectedNodes)
            {
                if (selected.Node != null && Nodes.Contains(selected.Node) && !layoutNodes.Contains(selected.Node))
                    layoutNodes.Add(selected.Node);
            }
            if (layoutNodes.Count < 2)
                return;

            var fixedAnchor = FindLayoutRootAnchor(layoutNodes);
            AutoLayoutNodes(layoutNodes, fixedAnchor, "Auto Layout Selected");
        }
        // NodeGraph 的数据流为上游输出 -> 下游输入; RenderPolicy 等图中的语义根节点位于下游终点。
        // 从所有下游终点反向广度遍历, 距离最短的选中节点即“最接近根”的节点。
        TtNodeBase FindLayoutRootAnchor(IList<TtNodeBase> candidates)
        {
            var predecessors = new Dictionary<TtNodeBase, List<TtNodeBase>>(Nodes.Count);
            var outDegree = new Dictionary<TtNodeBase, int>(Nodes.Count);
            foreach (var node in Nodes)
            {
                predecessors[node] = new List<TtNodeBase>();
                outDegree[node] = 0;
            }
            foreach (var linker in Linkers)
            {
                var upstream = linker?.OutNode;
                var downstream = linker?.InNode;
                if (upstream == null || downstream == null || upstream == downstream ||
                    !predecessors.ContainsKey(upstream) || !predecessors.ContainsKey(downstream))
                    continue;
                if (!predecessors[downstream].Contains(upstream))
                {
                    predecessors[downstream].Add(upstream);
                    outDegree[upstream]++;
                }
            }

            var distanceToRoot = new Dictionary<TtNodeBase, int>(Nodes.Count);
            var pending = new Queue<TtNodeBase>();
            foreach (var node in Nodes)
            {
                distanceToRoot[node] = int.MaxValue;
                if (outDegree[node] == 0)
                {
                    distanceToRoot[node] = 0;
                    pending.Enqueue(node);
                }
            }
            while (pending.Count > 0)
            {
                var node = pending.Dequeue();
                int predecessorDistance = distanceToRoot[node] + 1;
                foreach (var predecessor in predecessors[node])
                {
                    if (predecessorDistance >= distanceToRoot[predecessor])
                        continue;
                    distanceToRoot[predecessor] = predecessorDistance;
                    pending.Enqueue(predecessor);
                }
            }

            TtNodeBase result = null;
            int bestDistance = int.MaxValue;
            foreach (var node in candidates)
            {
                int distance = distanceToRoot.TryGetValue(node, out var value) ? value : int.MaxValue;
                if (result == null || distance < bestDistance ||
                    (distance == bestDistance && node.Position.X > result.Position.X))
                {
                    result = node;
                    bestDistance = distance;
                }
            }
            return result;
        }
        void AutoLayoutNodes(IList<TtNodeBase> layoutNodes, TtNodeBase fixedAnchor, string commandName)
        {
            if (layoutNodes.Count == 0)
                return;

            const float hSpacing = 60.0f;   // 列间距
            const float vSpacing = 30.0f;   // 列内节点间距

            // 确保每个节点尺寸有效(从未绘制过的节点 Size 可能为 0)
            foreach (var n in layoutNodes)
            {
                if (n.LayoutDirty || n.Size.X <= 0 || n.Size.Y <= 0)
                {
                    n.UpdateLayout();
                    n.LayoutDirty = false;
                }
            }

            int count = layoutNodes.Count;
            var indexOf = new Dictionary<TtNodeBase, int>(count);
            for (int i = 0; i < count; i++)
                indexOf[layoutNodes[i]] = i;

            // 邻接表: preds[v]=上游集合, succs[u]=下游集合
            var preds = new List<int>[count];
            var succs = new List<int>[count];
            for (int i = 0; i < count; i++)
            {
                preds[i] = new List<int>();
                succs[i] = new List<int>();
            }
            foreach (var lk in Linkers)
            {
                if (lk == null)
                    continue;
                var up = lk.OutNode;   // 输出端 = 上游
                var dn = lk.InNode;    // 输入端 = 下游
                if (up == null || dn == null || up == dn)
                    continue;
                if (!indexOf.TryGetValue(up, out var ui) || !indexOf.TryGetValue(dn, out var di))
                    continue;
                if (!succs[ui].Contains(di)) succs[ui].Add(di);
                if (!preds[di].Contains(ui)) preds[di].Add(ui);
            }

            // 最长路径先求“尽早”层级, 保证每条边至少向右跨一列。
            var layer = new int[count];
            for (int iter = 0; iter < count; iter++)
            {
                bool changed = false;
                for (int i = 0; i < count; i++)
                {
                    foreach (var di in succs[i])
                    {
                        if (layer[di] < layer[i] + 1)
                        {
                            layer[di] = layer[i] + 1;
                            changed = true;
                        }
                    }
                }
                if (!changed) break;
            }

            // 孤立节点(无上下游)单独处理, 不进入分层列。
            var isolated = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (preds[i].Count == 0 && succs[i].Count == 0)
                    isolated.Add(i);
            }

            // 每个弱连通分量独立确定最右层, 避免短小的独立子图被整图最长链强行推到右侧。
            var component = new int[count];
            for (int i = 0; i < count; i++) component[i] = -1;
            var componentMaxLayer = new List<int>();
            var pending = new Queue<int>();
            for (int start = 0; start < count; start++)
            {
                if (component[start] >= 0 || (preds[start].Count == 0 && succs[start].Count == 0))
                    continue;
                int componentId = componentMaxLayer.Count;
                int componentMax = 0;
                component[start] = componentId;
                pending.Enqueue(start);
                while (pending.Count > 0)
                {
                    int node = pending.Dequeue();
                    if (layer[node] > componentMax) componentMax = layer[node];
                    foreach (var neighbor in preds[node])
                    {
                        if (component[neighbor] >= 0) continue;
                        component[neighbor] = componentId;
                        pending.Enqueue(neighbor);
                    }
                    foreach (var neighbor in succs[node])
                    {
                        if (component[neighbor] >= 0) continue;
                        component[neighbor] = componentId;
                        pending.Enqueue(neighbor);
                    }
                }
                componentMaxLayer.Add(componentMax);
            }

            // 将节点反向压缩为“尽量晚”(As Late As Possible)层级:
            // 末端节点对齐到本连通分量最右层; 其余节点紧贴最早的下游节点左侧一列。
            // 例如仅向 AntiAliasing 提供 Prev 的 GetPrevColor, 会被放到 AntiAliasing 的前一列,
            // 而不会因为自身没有输入就落到整张图的最左侧。
            var reverseTopo = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (component[i] >= 0)
                    reverseTopo.Add(i);
            }
            reverseTopo.Sort((a, b) => layer[b].CompareTo(layer[a]));
            foreach (var i in reverseTopo)
            {
                if (succs[i].Count == 0)
                {
                    layer[i] = componentMaxLayer[component[i]];
                    continue;
                }
                int latestLayer = int.MaxValue;
                foreach (var downstream in succs[i])
                {
                    int candidate = layer[downstream] - 1;
                    if (candidate < latestLayer) latestLayer = candidate;
                }
                layer[i] = latestLayer;
            }

            int maxLayer = 0;
            for (int i = 0; i < count; i++)
            {
                if (component[i] >= 0 && layer[i] > maxLayer)
                    maxLayer = layer[i];
            }

            var columns = new List<int>[maxLayer + 1];
            for (int c = 0; c <= maxLayer; c++)
                columns[c] = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (preds[i].Count == 0 && succs[i].Count == 0)
                    continue;
                columns[layer[i]].Add(i);
            }

            // 列内初始顺序按原始 Y 排列, 贴近用户直觉
            foreach (var col in columns)
                col.Sort((a, b) => layoutNodes[a].Position.Y.CompareTo(layoutNodes[b].Position.Y));

            // order[i] = 节点 i 在其所在列中的序号
            var order = new int[count];
            System.Action refreshOrder = () =>
            {
                for (int c = 0; c <= maxLayer; c++)
                    for (int k = 0; k < columns[c].Count; k++)
                        order[columns[c][k]] = k;
            };
            refreshOrder();

            // 重心法多轮排序减少交叉: 下行按上游序号、上行按下游序号
            const int sweeps = 4;
            for (int s = 0; s < sweeps; s++)
            {
                for (int c = 1; c <= maxLayer; c++)
                {
                    SortColumnByBarycenter(columns[c], preds, order);
                    refreshOrder();
                }
                for (int c = maxLayer - 1; c >= 0; c--)
                {
                    SortColumnByBarycenter(columns[c], succs, order);
                    refreshOrder();
                }
            }

            // 计算每列 X(列宽累加)与每列总高
            var columnX = new float[maxLayer + 1];
            var colHeights = new float[maxLayer + 1];
            float curX = 0;
            float maxColHeight = 0;
            for (int c = 0; c <= maxLayer; c++)
            {
                columnX[c] = curX;
                float maxW = 0;
                float h = 0;
                foreach (var i in columns[c])
                {
                    if (layoutNodes[i].Size.X > maxW) maxW = layoutNodes[i].Size.X;
                    h += layoutNodes[i].Size.Y + vSpacing;
                }
                if (h > 0) h -= vSpacing;
                colHeights[c] = h;
                if (h > maxColHeight) maxColHeight = h;
                curX += maxW + hSpacing;
            }

            // 生成相对位置: 列内堆叠, 各列竖直居中
            var newPos = new Vector2[count];
            float mainBottom = 0;
            for (int c = 0; c <= maxLayer; c++)
            {
                float y = (maxColHeight - colHeights[c]) * 0.5f;
                foreach (var i in columns[c])
                {
                    newPos[i] = new Vector2(columnX[c], y);
                    y += layoutNodes[i].Size.Y + vSpacing;
                    if (newPos[i].Y + layoutNodes[i].Size.Y > mainBottom)
                        mainBottom = newPos[i].Y + layoutNodes[i].Size.Y;
                }
            }

            // 孤立节点排到主图下方一行
            float isoX = 0;
            float isoY = mainBottom + vSpacing * 2;
            foreach (var i in isolated)
            {
                newPos[i] = new Vector2(isoX, isoY);
                isoX += layoutNodes[i].Size.X + hSpacing;
            }

            // 全图整理以原左上角为锚; 局部整理则平移整个结果, 让指定锚点严格保持原位。
            var layoutOffset = new Vector2(float.MaxValue, float.MaxValue);
            if (fixedAnchor != null && indexOf.TryGetValue(fixedAnchor, out var fixedIndex))
            {
                layoutOffset = fixedAnchor.Position - newPos[fixedIndex];
            }
            else
            {
                foreach (var n in layoutNodes)
                {
                    if (n.Position.X < layoutOffset.X) layoutOffset.X = n.Position.X;
                    if (n.Position.Y < layoutOffset.Y) layoutOffset.Y = n.Position.Y;
                }
            }

            var moved = new List<(TtNodeBase Node, Vector2 OldPos, Vector2 NewPos)>(count);
            for (int i = 0; i < count; i++)
            {
                var node = layoutNodes[i];
                var np = node == fixedAnchor ? node.Position : newPos[i] + layoutOffset;
                if (node.Position != np)
                    moved.Add((node, node.Position, np));
            }
            if (moved.Count == 0)
                return;

            foreach (var m in moved)
                m.Node.Position = m.NewPos;

            var history = HistoryHost;
            if (history != null && history.IsApplying == false)
            {
                history.PushCommand(new EngineNS.Editor.Infrastructure.TtDelegateCommand($"{commandName} {moved.Count} Nodes",
                    () => { foreach (var m in moved) m.Node.Position = m.NewPos; },
                    () => { foreach (var m in moved) m.Node.Position = m.OldPos; }));
            }
        }
        // 按重心(相邻列已排定序号的平均值)对列内节点稳定排序; 无邻居的节点保持原序号不动。
        static void SortColumnByBarycenter(List<int> column, List<int>[] neighbors, int[] order)
        {
            if (column.Count <= 1)
                return;
            var bary = new float[column.Count];
            for (int k = 0; k < column.Count; k++)
            {
                var nb = neighbors[column[k]];
                if (nb.Count == 0)
                {
                    bary[k] = order[column[k]];
                }
                else
                {
                    float sum = 0;
                    foreach (var m in nb) sum += order[m];
                    bary[k] = sum / nb.Count;
                }
            }
            var idx = new int[column.Count];
            for (int k = 0; k < column.Count; k++) idx[k] = k;
            Array.Sort(idx, (a, b) =>
            {
                int cmp = bary[a].CompareTo(bary[b]);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });
            var sorted = new List<int>(column.Count);
            foreach (var k in idx) sorted.Add(column[k]);
            column.Clear();
            column.AddRange(sorted);
        }
        void CheckNodeIntersectLink(in Vector2 dragPosition)
        {
            PreOrderLinker = null;
            PreOrderPinIn = null;
            PreOrderPinOut = null;
            if (SelectedNodes.Count != 1)
                return;
            if (!IsKeydown(EKey.Ctl))
                return;
            var selNode = SelectedNodes[0].Node;
            float minDis = 20.0f;
            for (int i = 0; i < Linkers.Count; i++)
            {
                var linker = Linkers[i];
                var pointA = linker.InPin.HotPosition + linker.InPin.HotSize * 0.5f;
                var pointB = linker.OutPin.HotPosition + linker.OutPin.HotSize * 0.5f;
                var dis = Point2f.DistanceToLine(dragPosition.X, dragPosition.Y, pointA.X, pointA.Y, pointB.X, pointB.Y);
                if(dis < minDis)
                {
                    if (selNode.Inputs.Contains(linker.InPin))
                        continue;
                    for(int pinIdx = 0; pinIdx < selNode.Inputs.Count; pinIdx++)
                    {
                        var pin = selNode.Inputs[pinIdx];
                        if(CanLink(linker.OutPin, pin))
                        {
                            PreOrderLinker = linker;
                            PreOrderPinIn = pin;
                            minDis = dis;
                            break;
                        }
                    }
                    if (selNode.Outputs.Contains(linker.OutPin))
                        continue;
                    for(int pinIdx = 0; pinIdx < selNode.Outputs.Count; pinIdx++)
                    {
                        var pin = selNode.Outputs[pinIdx];
                        if(CanLink(pin, linker.InPin))
                        {
                            PreOrderLinker = linker;
                            PreOrderPinOut = pin;
                            minDis = dis;
                            break;
                        }
                    }
                }
            }
        }
        [Browsable(false)]
        public float WheelSpeed { get; set; } = 0.1f;
        public void Zoom(in Vector2 screenPos, float delta)
        {
            if (delta == 0)
            {
                IsZooming = false;
                return;
            }
            if (IsZooming == false)
            {
                ZoomCenter = ViewportRateToCanvas(in screenPos);
            }
            IsZooming = true;

            var scale = ScaleVP + delta * WheelSpeed;
            SetScaleVP(scale);

            //保证鼠标压着的缩放中心在缩放后，依然保持在视口中的位置，建立方程，反解NewPositionVP
            //(ZoomCenter - NewPositionVP) / SizeVP = screenPos;
            Vector2 t;
            t.X = screenPos.X * SizeVP.X;
            t.Y = screenPos.Y * SizeVP.Y;
            var NewPositionVP = ZoomCenter - t;

            PositionVP = NewPositionVP;
        }
        public void LeftDoubleClicked(in Vector2 screenPos)
        {
            PressPosition = ViewportRateToCanvas(in screenPos);
            var hit = HitObject(PressPosition.X, PressPosition.Y);
            if (hit == null)
            {
                return;
            }

            var pKls = hit.GetType();
            if (Rtti.TtTypeDesc.CanCast(pKls, typeof(TtNodeBase)))
            {
                var node = hit as TtNodeBase;
                node.OnDoubleClick();
            }
            else if(Rtti.TtTypeDesc.CanCast(pKls, typeof(NodePin)))
            {
                var pin = hit as NodePin;
                if(pin != null)
                    pin.HostNode.OnDoubleClickedPin(pin);
            }
        }
        public void RightDoubleClicked(in Vector2 screenPos)
        {

        }
        public void MiddleDoubleClicked(in Vector2 screenPos)
        {

        }
        #endregion

        #region override
        public virtual void OnDrawAfter(Bricks.NodeGraph.TtGraphRenderer renderer, UNodeGraphStyles styles, ImDrawList cmdlist)
        {

        }
        public virtual unsafe void OnBeforeDrawMenu(UNodeGraphStyles styles)
        {

        }
        public virtual unsafe void OnAfterDrawMenu(UNodeGraphStyles styles)
        {

        }
        public virtual bool OnLinkingUp(TtLinkingLine linking, TtNodeBase pressNode)
        {
            return true;
        }

        public virtual void OnLButtonClicked()
        {

        }
        #endregion

        uint CurSerialId = uint.MaxValue;
        public uint GenSerialId()
        {
            if (CurSerialId == uint.MaxValue)
            {
                CurSerialId = 0;
                for (int i = 0; i < Nodes.Count; i++)
                {
                    var atts = Nodes[i].GetType().GetCustomAttributes(typeof(CodeBuilder.ContextMenuAttribute), false);
                    if (atts == null || atts.Length <= 0)
                        continue;

                    var att = atts[0] as CodeBuilder.ContextMenuAttribute;
                    if (att.MenuPaths.Length <= 0)
                        continue;

                    var menuString = att.MenuPaths[att.MenuPaths.Length - 1];
                    var idx = menuString.IndexOf('@');
                    if (idx >= 0)
                    {
                        var idxEnd = menuString.IndexOf('@', idx + 1);
                        var subStr = menuString.Substring(idx + 1, idxEnd - idx - 1);
                        subStr = subStr.Replace("serial", "");
                        var tempStr = menuString.Remove(idx, idxEnd - idx + 1);
                        tempStr = tempStr.Insert(idx, subStr);
                        tempStr = Nodes[i].Name.Replace(tempStr, "");

                        UInt32 id;
                        if(UInt32.TryParse(tempStr, out id))
                        {
                            if (id > CurSerialId)
                                CurSerialId = id;
                        }
                    }
                }
            }
            return ++CurSerialId;
        }
        protected static string GetMenuName(in string menuString)
        {
            var idx = menuString.IndexOf('@');
            if (idx >= 0)
            {
                var idxEnd = menuString.IndexOf('@', idx + 1);
                return menuString.Remove(idx, idxEnd - idx + 1);
            }
            return menuString;
        }
        protected static string GetSerialFinalString(in string menuString, uint serialIdx)
        {
            var idx = menuString.IndexOf('@');
            if (idx >= 0)
            {
                var idxEnd = menuString.IndexOf('@', idx + 1);
                var subStr = menuString.Substring(idx + 1, idxEnd - idx - 1);
                subStr = subStr.Replace("serial", serialIdx.ToString());
                var menuName = menuString.Remove(idx, idxEnd - idx + 1);
                return menuName.Insert(idx, subStr);
            }
            return null;
        }

        public virtual void SetConfigUnionNode(IUnionNode node) { }
    }
}
