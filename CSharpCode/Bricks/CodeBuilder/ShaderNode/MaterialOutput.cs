using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using EngineNS.Bricks.NodeGraph;
using EngineNS.Graphics.Pipeline.Shader;

namespace EngineNS.Bricks.CodeBuilder.ShaderNode
{
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Bricks.CodeBuilder.ShaderNode.UMaterialOutput@EngineCore", "EngineNS.Bricks.CodeBuilder.ShaderNode.UMaterialOutput" })]
    public partial class TtMaterialOutput : TtShadeBaseNode
    {
        public static TtMaterialOutput NewNode(TtMaterialGraph graph)
        {
            var result = new TtMaterialOutput();
            result.UserData = graph;
            return result;
        }
        public TtMaterialOutput()
        {
            Icon.Size = new Vector2(25, 25);
            Icon.Color = 0xFF40FF40;
            TitleColor = 0xFF804020;
            BackColor = 0x80808080;

            Position = new Vector2(100, 100);

            Name = "Output";

            var fields = typeof(Graphics.Pipeline.Shader.MTL_OUTPUT).GetFields();
            foreach (var i in fields)
            {
                var attr = i.GetCustomAttribute<EngineNS.Editor.ShaderCompiler.TtShaderDefineAttribute>(false);
                if (attr == null)
                    continue;
                var pin = new PinIn();
                System.Diagnostics.Debug.Assert(attr.ShaderName.StartsWith("m"));
                pin.Name = attr.ShaderName.Substring(1) + " ";
                pin.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
                this.AddPinIn(pin);

                FieldPins.Add(pin);
            }   

            //Albedo.Name = "Albedo ";
            //Albedo.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();            
            //this.AddPinIn(Albedo);

            //Emissive.Name = "Emissive ";
            //Emissive.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(Emissive);

            //Normal.Name = "Normal ";
            //Normal.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(Normal);

            //Metallic.Name = "Metallic ";
            //Metallic.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(Metallic);

            //Rough.Name = "Rough ";
            //Rough.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(Rough);

            //Alpha.Name = "Alpha ";
            //Alpha.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(Alpha);

            //AlphaTest.Name = "AlphaTest ";
            //AlphaTest.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(AlphaTest);

            //VertexOffset.Name = "VertexOffset ";
            //VertexOffset.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(VertexOffset);

            //AO.Name = "AO";
            //AO.LinkDesc = UShaderEditorStyles.Instance.NewInOutPinDesc();
            //this.AddPinIn(AO); 
        }
        [Browsable(false)]
        public List<PinIn> FieldPins { get; } = new List<PinIn>();
        // pin 名带尾随空格 (如 "ShadowMask "), 比较时统一 Trim; 判断该输出输入是否已连线
        public bool IsFieldPinLinked(string fieldName)
        {
            if (ParentGraph == null || FieldPins == null)
                return false;
            foreach (var pin in FieldPins)
            {
                if (pin.Name != null && pin.Name.Trim() == fieldName)
                    return ParentGraph.PinHasLinker(pin);
            }
            return false;
        }
        
        //[Browsable(false)]
        //public PinIn Albedo { get; set; } = new PinIn();

        //[Browsable(false)]
        //public PinIn Emissive { get; set; } = new PinIn();
        //[Browsable(false)]
        //public PinIn Normal { get; set; } = new PinIn();
        //[Browsable(false)]
        //public PinIn Metallic { get; set; } = new PinIn();
        //[Browsable(false)]
        //public PinIn Rough { get; set; } = new PinIn();
        //[Browsable(false)]
        //public PinIn Alpha { get; set; } = new PinIn();
        //[Browsable(false)]
        //public PinIn AlphaTest { get; set; } = new PinIn();
        //[Browsable(false)]
        //public PinIn VertexOffset { get; set; } = new PinIn();
        //[Browsable(false)]
        //public PinIn AO { get; set; } = new PinIn();
        // Pin names that are only relevant to specific ShadingModes.
        // Pins not listed here are always visible (common to all modes).
        private static readonly HashSet<string> HairOnlyPins = new HashSet<string>
        {
            "ShiftOffset ", "Tangent ",
        };
        private static readonly HashSet<string> SubsurfaceOnlyPins = new HashSet<string>
        {
            "SubsurfaceProfile ", "SubAlbedo ", "ShadowColor ", "DeepShadow ",
        };
        private static readonly HashSet<string> ToonOnlyPins = new HashSet<string>
        {
            "RampIndex ", "RimIntensity ", "SpecStep ",
        };
        private static readonly HashSet<string> HairHiddenPins = new HashSet<string>
        {
            "Mask ", "Opacity ", "SubsurfaceProfile ", "SubAlbedo ", "ShadowColor ", "DeepShadow ",
            "RampIndex ", "RimIntensity ", "SpecStep ",
        };
        private static readonly HashSet<string> SubsurfaceHiddenPins = new HashSet<string>
        {
            "ShiftOffset ", "Tangent ", "Mask ",
            "RampIndex ", "RimIntensity ", "SpecStep ",
        };
        // Toon (NPR) hides every PBR-only / other-model-only input:
        // metallic & roughness have no meaning in the cel shading model.
        private static readonly HashSet<string> ToonHiddenPins = new HashSet<string>
        {
            "ShiftOffset ", "Tangent ", "SubsurfaceProfile ", "SubAlbedo ", "ShadowColor ", "DeepShadow ",
            "Metallic ", "Rough ", "AbsSpecular ",
        };
        private static readonly HashSet<string> PBRHiddenPins = new HashSet<string>
        {
            "ShiftOffset ", "Tangent ", "SubsurfaceProfile ", "SubAlbedo ", "ShadowColor ", "DeepShadow ",
            "RampIndex ", "RimIntensity ", "SpecStep ",
        };

        public void UpdatePinVisibility(TtMaterial.EShadingMode shadingMode)
        {
            HashSet<string> hiddenPins;
            switch (shadingMode)
            {
                case TtMaterial.EShadingMode.Hair:
                    hiddenPins = HairHiddenPins;
                    break;
                case TtMaterial.EShadingMode.Subsurface:
                    hiddenPins = SubsurfaceHiddenPins;
                    break;
                case TtMaterial.EShadingMode.Toon:
                    hiddenPins = ToonHiddenPins;
                    break;
                case TtMaterial.EShadingMode.PBR:
                default:
                    hiddenPins = PBRHiddenPins;
                    break;
            }
            foreach (var pin in FieldPins)
            {
                pin.Visible = !hiddenPins.Contains(pin.Name);
            }
            LayoutDirty = true;
        }

        public override bool CanLinkFrom(PinIn iPin, TtNodeBase OutNode, PinOut oPin)
        {
            if (base.CanLinkFrom(iPin, OutNode, oPin) == false)
                return false;

            var nodeExpr = OutNode as TtNodeBase;
            var type = nodeExpr.GetOutPinType(oPin);

            if (iPin == FindPinIn("Albedo") ||
                iPin == FindPinIn("Emissive") ||
                iPin == FindPinIn("Normal") ||
                iPin == FindPinIn("VertexOffset"))
            {
                if (!type.IsEqual(typeof(Vector3)))
                    return false;
            }
            else if (iPin == FindPinIn("Metallic") ||
                iPin == FindPinIn("Rough") ||
                iPin == FindPinIn("AO") ||
                iPin == FindPinIn("Alpha") ||
                iPin == FindPinIn("AlphaTest") ||
                iPin == FindPinIn("RampIndex") ||
                iPin == FindPinIn("RimIntensity") ||
                iPin == FindPinIn("SpecStep") ||
                iPin.Name.Trim() == "ShadowMask")
            {
                if (!type.IsEqual(typeof(float)))
                    return false;
            }

            return true;
        }

        public List<EngineNS.NxRHI.EVertexStreamType> GetVSNeedStreams()
        {
            var result = new List<EngineNS.NxRHI.EVertexStreamType>();

            foreach (var i in this.ParentGraph.Nodes)
            {
                // Lightmap/ShadowMask 采样节点用 input.vExtraUV (网格 lightmap UV), 需要 VS_INPUT/VS_MODIFIER
                // 具备 ExtraUV 流 (USE_VS_ExtraUV) 才能经 Default_VSInput2PSInput 传到 PS
                if (i is Bricks.CodeBuilder.ShaderNode.Control.LightmapSampleNode ||
                    i is Bricks.CodeBuilder.ShaderNode.Control.ShadowMaskSampleNode)
                {
                    if (result.Contains(EngineNS.NxRHI.EVertexStreamType.VST_ExtraUV) == false)
                        result.Add(EngineNS.NxRHI.EVertexStreamType.VST_ExtraUV);
                }
                // SVT_Sample 不接 uv 时默认用 input.vUV (见 SvtSampleNode.GetNoneLinkedParameterExp),
                // 同样依赖 USE_VS_UV/USE_PS_UV, 所以和 Sample2D 一样请求 UV 流
                else if (i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.SampleLevel2DNode) ||
                    i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.Sample2DNode) ||
                    i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.SampleArrayLevel2DNode) ||
                    i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.SampleArray2DNode) ||
                    i is Bricks.CodeBuilder.ShaderNode.Control.SvtSampleNode)
                {
                    if (result.Contains(EngineNS.NxRHI.EVertexStreamType.VST_UV) == false)
                        result.Add(EngineNS.NxRHI.EVertexStreamType.VST_UV);
                }
                else
                {
                    if (i.Name.StartsWith("input."))
                    {
                        var name = i.Name.Substring("input.".Length);
                        var t = Graphics.Pipeline.Shader.VS_INPUT.NameToInputStream(name);
                        if (t != EngineNS.NxRHI.EVertexStreamType.VST_Number)
                        {
                            if (result.Contains(t) == false)
                                result.Add(t);
                        }
                    }
                }
            }

            return result;
        }
        public List<Graphics.Pipeline.Shader.EPixelShaderInput> GetPSNeedInputs()
        {
            var result = new List<Graphics.Pipeline.Shader.EPixelShaderInput>();
            foreach (var i in this.ParentGraph.Nodes)
            {
                // Lightmap/ShadowMask 采样节点默认采样 input.vExtraUV, 请求 PST_ExtraUV (USE_PS_ExtraUV)
                if (i is Bricks.CodeBuilder.ShaderNode.Control.LightmapSampleNode ||
                    i is Bricks.CodeBuilder.ShaderNode.Control.ShadowMaskSampleNode)
                {
                    if (result.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_ExtraUV) == false)
                        result.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_ExtraUV);
                }
                else if (i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.SampleLevel2DNode) ||
                    i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.Sample2DNode) ||
                    i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.SampleArrayLevel2DNode) ||
                    i.GetType() == typeof(Bricks.CodeBuilder.ShaderNode.Control.SampleArray2DNode) ||
                    i is Bricks.CodeBuilder.ShaderNode.Control.SvtSampleNode)
                {
                    if (result.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_UV) == false)
                        result.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_UV);
                }
                else if (i.Name == "input")
                {
                    var type = typeof(PS_INPUT);
                    var flds = type.GetFields();
                    foreach (var j in flds)
                    {
                        var pin = i.FindPinOut(j.Name);
                        if (this.ParentGraph.PinHasLinker(pin))
                        {
                            var t = Graphics.Pipeline.Shader.PS_INPUT.NameToInput(j.Name);
                            if (t != Graphics.Pipeline.Shader.EPixelShaderInput.PST_Number)
                            {
                                if (result.Contains(t) == false)
                                    result.Add(t);
                            }
                        }
                    }
                }
                else if (i.Name.StartsWith("input."))
                {
                    var name = i.Name.Substring("input.".Length);
                    var t = Graphics.Pipeline.Shader.PS_INPUT.NameToInput(name);
                    if (t != Graphics.Pipeline.Shader.EPixelShaderInput.PST_Number)
                    {
                        if (result.Contains(t) == false)
                            result.Add(t);
                    }
                }
            }
            return result;
        }

        public TtMethodDeclaration PSFunction { get; } = new TtMethodDeclaration();
        public TtMethodDeclaration VSFunction { get; } = new TtMethodDeclaration();
        public override void BuildStatements(NodePin pin, ref BuildCodeStatementsData data)
        {
            var graph = data.NodeGraph as TtMaterialGraphBase;
            graph.UniformVars.Clear();

            PSFunction.MethodName = "DO_PS_MATERIAL_IMPL";
            PSFunction.Arguments.Clear();
            PSFunction.Arguments.Add(
                new TtMethodArgumentDeclaration()
                {
                    OperationType = EMethodArgumentAttribute.In,
                    VariableType = new TtTypeReference("PS_INPUT"),
                    VariableName = "input",
                });
            PSFunction.Arguments.Add(
                new TtMethodArgumentDeclaration()
                {
                    OperationType = EMethodArgumentAttribute.Ref,
                    VariableType = new TtTypeReference("MTL_OUTPUT"),
                    VariableName = "mtl",
                });
            PSFunction.LocalVariables.Clear();
            
            PSFunction.MethodBody.Sequence.Clear();
            data.CurrentStatements = PSFunction.MethodBody.Sequence;
            data.MethodDec = PSFunction;

            foreach (var i in FieldPins)
            {               
                if (i.Name.Contains("VertexOffset"))
                    continue;

                if (i.HasLinker())
                {
                    var linker = graph.FindInLinkerSingle(i);
                    var opPin = graph.GetOppositePin(i);
                    var pinNode = graph.GetOppositePinNode(i);
                    if (pinNode != null)
                    {
                        pinNode.BuildStatements(opPin, ref data);
                        var exp = graph.GetOppositePinExpression(i, ref data);
                        var assign = new TtAssignOperatorStatement()
                        {
                            From = exp,
                            To = new TtVariableReferenceExpression("m" + i.Name, new TtVariableReferenceExpression("mtl")),
                        };
                        PSFunction.MethodBody.Sequence.Add(assign);
                    }
                    else
                    {
                        Profiler.Log.WriteLine<Profiler.TtMacrossCategory>(Profiler.ELogTag.Warning, $"{graph.AssetName} graph.GetOppositePinNode(i) == null");
                    }
                }
            }
            

            VSFunction.MethodName = "DO_VS_MATERIAL_IMPL";
            VSFunction.Arguments.Clear();
            VSFunction.Arguments.Add(
                new TtMethodArgumentDeclaration()
                {
                    OperationType = EMethodArgumentAttribute.In,
                    VariableType = new TtTypeReference("PS_INPUT"),
                    VariableName = "input",
                });
            VSFunction.Arguments.Add(
                new TtMethodArgumentDeclaration()
                {
                    OperationType = EMethodArgumentAttribute.Ref,
                    VariableType = new TtTypeReference("MTL_OUTPUT"),
                    VariableName = "mtl",
                });
            VSFunction.LocalVariables.Clear();
            VSFunction.MethodBody.Sequence.Clear();
            data.CurrentStatements = VSFunction.MethodBody.Sequence;
            data.MethodDec = VSFunction;

            foreach (var i in FieldPins)
            {
                if (i.HasLinker() && i.Name.Contains("VertexOffset"))
                {
                    var linker = graph.FindInLinkerSingle(i);
                    var opPin = graph.GetOppositePin(i);
                    var pinNode = graph.GetOppositePinNode(i);
                    pinNode.BuildStatements(opPin, ref data);
                    var exp = graph.GetOppositePinExpression(i, ref data);
                    var assign = new TtAssignOperatorStatement()
                    {
                        From = exp,
                        To = new TtVariableReferenceExpression("m" + i.Name, new TtVariableReferenceExpression("mtl")),
                    };
                    VSFunction.MethodBody.Sequence.Add(assign);
                }
            }

        }
    }
}
