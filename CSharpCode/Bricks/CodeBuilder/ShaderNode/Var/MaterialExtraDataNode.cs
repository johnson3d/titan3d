using System;
using System.ComponentModel;
using EngineNS.Bricks.NodeGraph;

namespace EngineNS.Bricks.CodeBuilder.ShaderNode.Var
{
    /// <summary>
    /// 读取当前材质的扩展数据: 输入是 uint 偏移, 输出是该偏移处的 uint 值。
    /// 数据本体由 TtMaterialExtraDataTable 写进全局 raw buffer,
    /// 每个材质(含材质实例)在 cbPerMaterial.MaterialExtraData 里持有自己的 (offset, length) 窗口。
    /// </summary>
    [ContextMenu("material,extra,offset,extradata", "Data\\MaterialExtraUint@_serial@", TtMaterialGraph.MaterialEditorKeyword)]
    public class TtMaterialExtraUintNode : TtShadeBaseNode
    {
        public const string FuncName = "GetMaterialExtraUint";
        public const string IncludeFile = "@Engine/Shaders/Material/MaterialExtraData.cginc";

        static readonly Rtti.TtTypeDesc UIntType = Rtti.TtTypeDescGetter<uint>.TypeDesc;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public uint Offset { get; set; } = 0;

        [Browsable(false)]
        public PinIn InOffset { get; set; } = new PinIn();

        [Browsable(false)]
        public PinOut OutValue { get; set; } = new PinOut();

        public TtMaterialExtraUintNode()
        {
            Icon.Size = new Vector2(25, 25);
            Icon.Color = 0xFF20A0FF;
            TitleColor = 0xFF2040af;

            InOffset.Name = "Offset";
            InOffset.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
            this.AddPinIn(InOffset);

            OutValue.Name = "Value";
            OutValue.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
            OutValue.MultiLinks = true;
            this.AddPinOut(OutValue);
        }

        public override Rtti.TtTypeDesc GetOutPinType(PinOut pin)
        {
            return UIntType;
        }

        public override bool CanLinkFrom(PinIn iPin, TtNodeBase OutNode, PinOut oPin)
        {
            if (base.CanLinkFrom(iPin, OutNode, oPin) == false)
                return false;

            if (iPin != InOffset)
                return false;

            var type = OutNode.GetOutPinType(oPin);
            if (type == null)
                return true;
            return type.IsEqual(typeof(uint)) || type.IsEqual(typeof(int));
        }

        private string GetTempName()
        {
            return $"MtlExtra_{NodeId.GetHashCode():X8}";
        }

        public override void BuildStatements(NodePin pin, ref BuildCodeStatementsData data)
        {
            data.ClassDec.PushPreInclude(IncludeFile);

            var tempName = GetTempName();
            if (data.MethodDec.HasLocalVariable(tempName))
                return;

            TtExpressionBase offsetExp;
            if (data.NodeGraph.PinHasLinker(InOffset))
            {
                var opPin = data.NodeGraph.GetOppositePin(InOffset);
                var opNode = data.NodeGraph.GetOppositePinNode(InOffset);
                opNode.BuildStatements(opPin, ref data);
                offsetExp = data.NodeGraph.GetOppositePinExpression(InOffset, ref data);
            }
            else
            {
                offsetExp = new TtPrimitiveExpression(Offset);
            }

            var retVal = new TtVariableDeclaration()
            {
                VariableType = new TtTypeReference(UIntType),
                VariableName = tempName,
                InitValue = new TtDefaultValueExpression(UIntType),
            };
            data.MethodDec.AddLocalVar(retVal);

            var invoke = new TtMethodInvokeStatement()
            {
                MethodName = FuncName,
                ReturnValue = retVal,
            };
            invoke.Arguments.Add(new TtMethodInvokeArgumentExpression(offsetExp));
            data.CurrentStatements.Add(invoke);
        }

        public override TtExpressionBase GetExpression(NodePin pin, ref BuildCodeStatementsData data)
        {
            if (pin == OutValue)
                return new TtVariableReferenceExpression(GetTempName());
            return null;
        }
    }

    /// <summary>
    /// 按材质 handle 读材质扩展数据: MatIndex 是 TtMaterial.MaterialExtraDataHandle
    /// (TtMaterialExtraDataTable.AcquireHandle 分配, 可从 instance data / 常量 / 其它 uint 图来),
    /// Offset 是材质内的 uint 下标 (上限为 EMaterialExtraConstants.SlotUints)。
    /// 与 TtMaterialExtraUintNode 读同一份材质数据, 区别只是不依赖 cbPerMaterial 的窗口:
    /// 一个 instanced draw 里不同 instance 可以带不同 handle, 因此能采样到不同材质的参数 (例如不同的 SVT texId)。
    /// MatIndex 接 0xFFFFFFFF (哨兵) 时回落到当前材质的扩展数据窗口。
    /// 槽位被 LRU 回收后旧 handle 在这里读 0 (generation 校验), 不会读到接管槽位的其它材质。
    /// </summary>
    [ContextMenu("material,extra,index,extradata", "Data\\MaterialExtraUintByMat@_serial@", TtMaterialGraph.MaterialEditorKeyword)]
    public class TtMaterialExtraUintByMatNode : TtShadeBaseNode
    {
        public const string FuncName = "GetMaterialExtraUintByMat";
        public const string IncludeFile = "@Engine/Shaders/Material/MaterialExtraData.cginc";

        static readonly Rtti.TtTypeDesc UIntType = Rtti.TtTypeDescGetter<uint>.TypeDesc;

        /// <summary>未连线时当作常量使用; 默认哨兵 0xFFFFFFFF 表示回落到 cbPerMaterial 窗口。</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public uint MatIndex { get; set; } = 0xFFFFFFFF;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public uint Offset { get; set; } = 0;

        [Browsable(false)]
        public PinIn InMatIndex { get; set; } = new PinIn();

        [Browsable(false)]
        public PinIn InOffset { get; set; } = new PinIn();

        [Browsable(false)]
        public PinOut OutValue { get; set; } = new PinOut();

        public TtMaterialExtraUintByMatNode()
        {
            Icon.Size = new Vector2(25, 25);
            Icon.Color = 0xFF20A0FF;
            TitleColor = 0xFF2040af;

            InMatIndex.Name = "MatIndex";
            InMatIndex.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
            this.AddPinIn(InMatIndex);

            InOffset.Name = "Offset";
            InOffset.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
            this.AddPinIn(InOffset);

            OutValue.Name = "Value";
            OutValue.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
            OutValue.MultiLinks = true;
            this.AddPinOut(OutValue);
        }

        public override Rtti.TtTypeDesc GetOutPinType(PinOut pin)
        {
            return UIntType;
        }

        public override bool CanLinkFrom(PinIn iPin, TtNodeBase OutNode, PinOut oPin)
        {
            if (base.CanLinkFrom(iPin, OutNode, oPin) == false)
                return false;

            if (iPin != InMatIndex && iPin != InOffset)
                return false;

            var type = OutNode.GetOutPinType(oPin);
            if (type == null)
                return true;
            return type.IsEqual(typeof(uint)) || type.IsEqual(typeof(int));
        }

        private string GetTempName()
        {
            return $"MtlExtraByMat_{NodeId.GetHashCode():X8}";
        }

        TtExpressionBase BuildArg(PinIn pin, uint constValue, ref BuildCodeStatementsData data)
        {
            if (data.NodeGraph.PinHasLinker(pin) == false)
                return new TtPrimitiveExpression(constValue);

            var opPin = data.NodeGraph.GetOppositePin(pin);
            var opNode = data.NodeGraph.GetOppositePinNode(pin);
            opNode.BuildStatements(opPin, ref data);
            return data.NodeGraph.GetOppositePinExpression(pin, ref data);
        }

        public override void BuildStatements(NodePin pin, ref BuildCodeStatementsData data)
        {
            data.ClassDec.PushPreInclude(IncludeFile);

            var tempName = GetTempName();
            if (data.MethodDec.HasLocalVariable(tempName))
                return;

            var matIndexExp = BuildArg(InMatIndex, MatIndex, ref data);
            var offsetExp = BuildArg(InOffset, Offset, ref data);

            var retVal = new TtVariableDeclaration()
            {
                VariableType = new TtTypeReference(UIntType),
                VariableName = tempName,
                InitValue = new TtDefaultValueExpression(UIntType),
            };
            data.MethodDec.AddLocalVar(retVal);

            var invoke = new TtMethodInvokeStatement()
            {
                MethodName = FuncName,
                ReturnValue = retVal,
            };
            invoke.Arguments.Add(new TtMethodInvokeArgumentExpression(matIndexExp));
            invoke.Arguments.Add(new TtMethodInvokeArgumentExpression(offsetExp));
            data.CurrentStatements.Add(invoke);
        }

        public override TtExpressionBase GetExpression(NodePin pin, ref BuildCodeStatementsData data)
        {
            if (pin == OutValue)
                return new TtVariableReferenceExpression(GetTempName());
            return null;
        }
    }
}
