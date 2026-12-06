using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.Bricks.NodeGraph
{
    [Rtti.Meta("", NameAlias = new string[] { "EngineNS.Bricks.NodeGraph.UPinLinker@EngineCore", "EngineNS.Bricks.NodeGraph.UPinLinker" })]
    public class TtPinLinker : IO.BaseSerializer
    {
        public override void OnPreRead(object tagObject, object hostObject, bool fromXml)
        {
            var graph = hostObject as TtNodeGraph;
            if (graph == null)
                return;
            mGraph = graph;
        }
        TtNodeGraph mGraph;
        public PinIn InPin { get; set; }
        public PinOut OutPin { get; set; }
        public enum EShowState
        {
            Normal,
            Hide,
        }
        [Rtti.Meta("")]
        public EShowState ShowState { get; set; } = EShowState.Normal;
        /// <summary>
        /// 连线走向点(RoutePoint): 手工加在连线上的途经点, 用于把一根线理成绕开其它节点/管线走向的折弯。
        /// 存储的是相对起点引脚中心(TtLinkRoute.GetOutAnchor)的 Canvas 空间偏移,
        /// 因此拖动源节点或执行一键整理时, 整条走向会跟随源节点一起平移, 不会散架。
        /// 点位下标 i 对应贝塞尔链上的 chain[i + 1](chain[0]是起点引脚, chain[^1]是终点引脚)。
        /// </summary>
        [Rtti.Meta("")]
        public List<Vector2> RoutePoints { get; } = new List<Vector2>();
        public bool InDebuggerLine = false;
        public TtNodeBase InNode
        {
            get
            {
                return InPin?.HostNode;
            }
        }
        public TtNodeBase OutNode
        {
            get
            {
                return OutPin?.HostNode;
            }
        }
        [Rtti.Meta("", NameAlias = new string[] { "EngineNS.Bricks.NodeGraph.UPinLinker.TSaveData@EngineCore", "EngineNS.Bricks.NodeGraph.UPinLinker.TSaveData" })]
        public class TSaveData : IO.BaseSerializer
        {
            [Rtti.Meta("")]
            public Guid InNodeId { get; set; }
            [Rtti.Meta("")]
            public Guid OutNodeId { get; set; }
            [Rtti.Meta("")]
            public string InPinName { get; set; }
            [Rtti.Meta("")]
            public string OutPinName { get; set; }
        }
        [Rtti.Meta("")]
        public TSaveData SaveData
        {
            get
            {
                var tmp = new TSaveData();
                if (InPin != null)//??
                {
                    tmp.InNodeId = InPin.NodeId;
                    tmp.InPinName = InPin.Name;
                }
                if (OutPin != null)//??
                {
                    tmp.OutNodeId = OutPin.NodeId;
                    tmp.OutPinName = OutPin.Name;
                }
                return tmp;
            }
            set
            {
                if (mGraph != null)
                {
                    var inNode = mGraph.FindNode(value.InNodeId);
                    if (inNode != null)
                        InPin = inNode.FindPinIn(value.InPinName);

                    var outNode = mGraph.FindNode(value.OutNodeId);
                    if (outNode != null)
                        OutPin = outNode.FindPinOut(value.OutPinName);

                    if (InPin == null || OutPin == null)
                    {
                        mGraph.Linkers.Remove(this);
                    }
                    else
                    {
                        inNode.OnLoadLinker(this);
                        outNode.OnLoadLinker(this);
                        
                        inNode.UpdateLayout();
                        outNode.UpdateLayout();
                    }
                }
            }
        }
    }

    /// <summary>
    /// 连线几何: 起点引脚 -> RoutePoints... -> 终点引脚 组成的贝塞尔折线链。
    /// 渲染(GraphRenderer.DrawLinker)和命中测试(NodeGraph 的 Alt 加点)必须共用这里的计算,
    /// 否则点中的位置和画出来的位置会错位。没有 RoutePoints 时退化成与旧版完全一致的单段贝塞尔。
    /// </summary>
    public static class TtLinkRoute
    {
        public static Vector2 GetPinCenter(NodePin pin)
        {
            return pin.HotPosition + pin.HotSize * 0.5f;
        }
        public static Vector2 GetOutAnchor(TtPinLinker linker)
        {
            return GetPinCenter(linker.OutPin);
        }
        /// <summary>
        /// 展开成锚点链: chain[0]=起点引脚中心, 中间为 RoutePoints 的绝对 Canvas 坐标, 末尾=终点引脚中心。
        /// </summary>
        public static void BuildChain(TtPinLinker linker, List<Vector2> chain)
        {
            chain.Clear();
            var start = GetOutAnchor(linker);
            chain.Add(start);
            var pts = linker.RoutePoints;
            for (int i = 0; i < pts.Count; i++)
            {
                chain.Add(start + pts[i]);
            }
            chain.Add(GetPinCenter(linker.InPin));
        }
        /// <summary>
        /// 单段的两个控制点: 起点向右、终点向左, 长度沿用旧版单段贝塞尔的取值口径。
        /// 只在整条链没有任何走向点(单段)时使用, 与旧版视觉完全一致。
        /// </summary>
        public static void GetSegmentCtrl(in Vector2 start, in Vector2 end, float minDelta, float maxDelta,
            out Vector2 c1, out Vector2 c2)
        {
            var ct = Math.Min(maxDelta, Math.Max(minDelta, Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)) * 0.5f));
            c1 = new Vector2(start.X + ct, start.Y);
            c2 = new Vector2(end.X - ct, end.Y);
        }
        /// <summary>
        /// 链上第 segIndex 段(chain[segIndex] -> chain[segIndex+1])的两个控制点。
        /// 没有走向点(链只有两个锚点)时直接走旧公式; 有走向点时:
        /// 首段仍从引脚水平引出、末段仍水平进入引脚, 途经点处取前后两段方向的平均作为切线,
        /// 且控制臂长度不超过段长的一半。这样回头段不会被固定水平臂拉出一个钩,
        /// 短段也不会过冲打圈, 相邻段在途经点处切线一致因此依然平滑。
        /// </summary>
        public static void GetChainSegmentCtrl(List<Vector2> chain, int segIndex, float minDelta, float maxDelta,
            out Vector2 c1, out Vector2 c2)
        {
            var start = chain[segIndex];
            var end = chain[segIndex + 1];
            if (chain.Count == 2)
            {
                GetSegmentCtrl(in start, in end, minDelta, maxDelta, out c1, out c2);
                return;
            }

            var ct = Math.Min(maxDelta, Math.Max(minDelta, Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)) * 0.5f));
            var arm = Math.Min(ct, (end - start).Length() * 0.5f);

            var tanStart = segIndex == 0 ? new Vector2(1.0f, 0.0f) : GetSmoothTangent(chain, segIndex);
            var tanEnd = segIndex + 2 >= chain.Count ? new Vector2(1.0f, 0.0f) : GetSmoothTangent(chain, segIndex + 1);

            c1 = start + tanStart * arm;
            c2 = end - tanEnd * arm;
        }
        static Vector2 SafeNormalize(in Vector2 v)
        {
            var lenSq = v.LengthSquared();
            if (lenSq <= MathHelper.Epsilon)
                return Vector2.Zero;
            return v / (float)Math.Sqrt(lenSq);
        }
        /// <summary>
        /// 途经点处的前进方向: 前后两段方向的平均; 两段完全反向(原地折返)时退化成后一段方向。
        /// </summary>
        static Vector2 GetSmoothTangent(List<Vector2> chain, int index)
        {
            var dirIn = SafeNormalize(chain[index] - chain[index - 1]);
            var dirOut = SafeNormalize(chain[index + 1] - chain[index]);
            var tan = SafeNormalize(dirIn + dirOut);
            if (tan.LengthSquared() > MathHelper.Epsilon)
                return tan;
            if (dirOut.LengthSquared() > MathHelper.Epsilon)
                return dirOut;
            return dirIn;
        }
        public static int CalcSegments(in Vector2 start, in Vector2 end, float pixelPerSegment)
        {
            if (pixelPerSegment <= 0.0f)
                return 0;
            var segs = (int)((end - start).Length() / pixelPerSegment + 1);
            return Math.Clamp(segs, 2, 100);
        }
        public static Vector2 Evaluate(in Vector2 p0, in Vector2 p1, in Vector2 p2, in Vector2 p3, float t)
        {
            var u = 1.0f - t;
            var w0 = u * u * u;
            var w1 = 3.0f * u * u * t;
            var w2 = 3.0f * u * t * t;
            var w3 = t * t * t;
            return p0 * w0 + p1 * w1 + p2 * w2 + p3 * w3;
        }
        static float DistanceSqToSegment(in Vector2 pos, in Vector2 a, in Vector2 b, out Vector2 nearest)
        {
            var ab = b - a;
            var lenSq = ab.LengthSquared();
            float t = 0.0f;
            if (lenSq > MathHelper.Epsilon)
            {
                t = Math.Clamp(Vector2.Dot(pos - a, ab) / lenSq, 0.0f, 1.0f);
            }
            nearest = a + ab * t;
            return (pos - nearest).LengthSquared();
        }
        /// <summary>
        /// 点与整条折线贝塞尔的最小距离命中测试。radius 为 Canvas 空间的容差。
        /// segIndex 输出命中段下标(0 起), 加点时正好等于新途经点应插入 RoutePoints 的下标。
        /// </summary>
        public static bool TryHit(TtPinLinker linker, in Vector2 pos, float radius,
            float minDelta, float maxDelta, float pixelPerSegment, List<Vector2> chainCache,
            out int segIndex, out Vector2 nearest)
        {
            segIndex = -1;
            nearest = Vector2.Zero;
            if (radius <= 0.0f)
                return false;
            BuildChain(linker, chainCache);
            var bestSq = radius * radius;
            for (int i = 0; i + 1 < chainCache.Count; i++)
            {
                var start = chainCache[i];
                var end = chainCache[i + 1];
                GetChainSegmentCtrl(chainCache, i, minDelta, maxDelta, out var c1, out var c2);
                var segs = Math.Clamp(CalcSegments(in start, in end, pixelPerSegment), 4, 64);
                var prev = start;
                for (int k = 1; k <= segs; k++)
                {
                    var cur = Evaluate(in start, in c1, in c2, in end, (float)k / segs);
                    var disSq = DistanceSqToSegment(in pos, in prev, in cur, out var pt);
                    if (disSq < bestSq)
                    {
                        bestSq = disSq;
                        nearest = pt;
                        segIndex = i;
                    }
                    prev = cur;
                }
            }
            return segIndex >= 0;
        }
    }

    public class TtLinkingLine
    {
        public TtLinkingLine()
        {
            IsBlocking = false;
        }
        public NodePin StartPin;
        public NodePin HoverPin;

        public bool IsBlocking;
        public Vector2 BlockingEnd;
        public Vector2 DragPosition;
        public bool IsDraging
        {
            get
            {
                if (StartPin == null)
                    return false;
                if (StartPin.IsHit(DragPosition.X, DragPosition.Y))
                    return false;
                return true;
            }
        }

        public void Reset()
        {
            StartPin = null;
            HoverPin = null;
            IsBlocking = false;
        }
    }
}
