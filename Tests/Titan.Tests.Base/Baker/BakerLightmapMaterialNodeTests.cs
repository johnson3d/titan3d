using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using EngineNS.Bricks.CodeBuilder;
using EngineNS.Bricks.CodeBuilder.ShaderNode;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Control;
using EngineNS.Bricks.NodeGraph;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerLightmapMaterialNodeTests
{
    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EngineAll.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new System.InvalidOperationException("Repository root not found");
    }

    [Test]
    public void SampleLightmap_RegisteredWithMaterialShaderMetadata()
    {
        var method = typeof(TtCoreMaterialShader).GetMethod("SampleLightmap", BindingFlags.Public | BindingFlags.Static);
        Assert.That(method, Is.Not.Null);
        Assert.That(method.ReturnType, Is.EqualTo(typeof(Vector4)));

        var parameters = method.GetParameters();
        Assert.That(parameters.Select(p => p.Name).ToArray(),
            Is.EqualTo(new[] { "texture", "sampler", "extraUV", "uvScale", "uvBias", "rgb", "a" }));
        Assert.That(parameters[2].ParameterType, Is.EqualTo(typeof(Vector4)));
        Assert.That(parameters[3].ParameterType, Is.EqualTo(typeof(Vector2)));
        Assert.That(parameters[4].ParameterType, Is.EqualTo(typeof(Vector2)));
        Assert.That(parameters[5].IsOut, Is.True);
        Assert.That(parameters[6].IsOut, Is.True);

        var shaderAttr = method.GetCustomAttribute<TtMaterialShaderAttribute>();
        Assert.That(shaderAttr, Is.Not.Null);
        Assert.That(shaderAttr.Name, Is.EqualTo("SampleLightmap"));

        var callNodeAttr = method.GetCustomAttribute<UserCallNodeAttribute>();
        Assert.That(callNodeAttr, Is.Not.Null);
        Assert.That(callNodeAttr.CallNodeType, Is.EqualTo(typeof(LightmapSampleNode)));

        var menuAttr = method.GetCustomAttribute<ContextMenuAttribute>();
        Assert.That(menuAttr, Is.Not.Null);
        Assert.That(menuAttr.HasKeyString(TtMaterialGraph.MaterialEditorKeyword), Is.True);
        Assert.That(menuAttr.MenuPaths, Is.EqualTo(new[] { "Texture", "SampleLightmap" }));
    }

    [Test]
    public void MaterialShaderMethods_AllHaveUniqueNames()
    {
        // TtMaterialMethodManager.SureMethods 遍历 TtCoreMaterialShader 的方法读 [TtMaterialShader].Name。
        // 注意 codegen 生成的 macross_* 包装方法没有该特性，不是材质节点方法，需忽略。
        var methods = typeof(TtCoreMaterialShader).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        var names = new List<string>();
        foreach (var m in methods)
        {
            var attr = m.GetCustomAttribute<TtMaterialShaderAttribute>();
            if (attr == null)
                continue;
            Assert.That(attr.Name, Is.Not.Null.And.Not.Empty, $"{m.Name} 的 TtMaterialShader.Name 为空");
            names.Add(attr.Name);
        }
        Assert.That(names, Is.Not.Empty);
        Assert.That(names, Does.Contain("SampleLightmap"));
        Assert.That(names, Does.Contain("SampleShadowMask"));
        Assert.That(names, Is.Unique);
    }

    [Test]
    public void LightmapSampleNode_DefaultOptions()
    {
        var node = new LightmapSampleNode();
        Assert.That(node.UVScale, Is.EqualTo(new Vector2(1, 1)));
        Assert.That(node.UVBias, Is.EqualTo(new Vector2(0, 0)));
        Assert.That(node.Linearize, Is.True);
        Assert.That(node.TextureVarName, Does.StartWith("Texture_"));
        Assert.That(node.ResolveAssetName(), Is.Null);
    }

    [Test]
    public void ResolveRuntimeAssetRName_ParsesTypedAndUntypedText()
    {
        var rn = LightmapSampleNode.ResolveRuntimeAssetRName("lightmap/cornell.srv:Runtime");
        Assert.That(rn, Is.Not.Null);
        Assert.That(rn.Name, Is.EqualTo("lightmap/cornell.srv"));
        Assert.That(rn.RNameType, Is.EqualTo(RName.ERNameType.Runtime));

        // 省略类型后缀时按 Runtime 解析
        var untyped = LightmapSampleNode.ResolveRuntimeAssetRName("  lightmap/cornell.srv  ");
        Assert.That(untyped, Is.Not.Null);
        Assert.That(untyped.Name, Is.EqualTo("lightmap/cornell.srv"));
        Assert.That(untyped.RNameType, Is.EqualTo(RName.ERNameType.Runtime));

        // 显式 Game 类型按 Game 解析
        var game = LightmapSampleNode.ResolveRuntimeAssetRName("textures/foo.srv:Game");
        Assert.That(game, Is.Not.Null);
        Assert.That(game.RNameType, Is.EqualTo(RName.ERNameType.Game));

        Assert.That(LightmapSampleNode.ResolveRuntimeAssetRName(null), Is.Null);
        Assert.That(LightmapSampleNode.ResolveRuntimeAssetRName("   "), Is.Null);
    }

    [Test]
    public void LightmapSampleNode_AssetRNameOverridesPickerAsset()
    {
        var node = new LightmapSampleNode();
        node.AssetRName = "lightmap/cornell.srv:Runtime";
        node.AssetName = RName.GetRName("textures/foo.srv", RName.ERNameType.Game);
        // 后选资产选择器与手填文本不同时，选择器生效并清掉手填文本
        Assert.That(node.AssetRName, Is.Null);
        Assert.That(node.ResolveAssetName().Name, Is.EqualTo("textures/foo.srv"));
        Assert.That(node.ResolveAssetName().RNameType, Is.EqualTo(RName.ERNameType.Game));

        node.AssetRName = "lightmap/cornell.srv:Runtime";
        Assert.That(node.ResolveAssetName().Name, Is.EqualTo("lightmap/cornell.srv"));
        Assert.That(node.ResolveAssetName().RNameType, Is.EqualTo(RName.ERNameType.Runtime));
    }

    [Test]
    public void LightmapSampleNode_RequestsExtraUVStreams()
    {
        // TtMaterialOutput 构造函数依赖 ImGui 样式, 单测用未初始化对象 + 反射注入 ParentGraph,
        // 只验证 GetVSNeedStreams/GetPSNeedInputs 按节点类型请求流的逻辑。
        var output = (TtMaterialOutput)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TtMaterialOutput));
        var graph = new TtNodeGraph();
        typeof(TtNodeBase).GetProperty("ParentGraph", BindingFlags.Public | BindingFlags.Instance).SetValue(output, graph);

        graph.Nodes.Add(new LightmapSampleNode());
        Assert.That(output.GetVSNeedStreams(), Does.Contain(NxRHI.EVertexStreamType.VST_ExtraUV));
        Assert.That(output.GetVSNeedStreams(), Does.Not.Contain(NxRHI.EVertexStreamType.VST_UV));
        Assert.That(output.GetPSNeedInputs(), Does.Contain(Graphics.Pipeline.Shader.EPixelShaderInput.PST_ExtraUV));
        Assert.That(output.GetPSNeedInputs(), Does.Not.Contain(Graphics.Pipeline.Shader.EPixelShaderInput.PST_UV));

        // 全自动 ShadowMask 采样节点同样请求 ExtraUV 流
        graph.Nodes.Clear();
        graph.Nodes.Add(new ShadowMaskSampleNode());
        Assert.That(output.GetVSNeedStreams(), Does.Contain(NxRHI.EVertexStreamType.VST_ExtraUV));
        Assert.That(output.GetVSNeedStreams(), Does.Not.Contain(NxRHI.EVertexStreamType.VST_UV));
        Assert.That(output.GetPSNeedInputs(), Does.Contain(Graphics.Pipeline.Shader.EPixelShaderInput.PST_ExtraUV));
        Assert.That(output.GetPSNeedInputs(), Does.Not.Contain(Graphics.Pipeline.Shader.EPixelShaderInput.PST_UV));

        // 普通 Sample2D 仍保持原有 UV 流请求 (Sample2DNode 构造会 P/Invoke, 只需类型分支)
        graph.Nodes.Clear();
        graph.Nodes.Add((TtNodeBase)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Sample2DNode)));
        Assert.That(output.GetVSNeedStreams(), Does.Contain(NxRHI.EVertexStreamType.VST_UV));
        Assert.That(output.GetVSNeedStreams(), Does.Not.Contain(NxRHI.EVertexStreamType.VST_ExtraUV));
        Assert.That(output.GetPSNeedInputs(), Does.Contain(Graphics.Pipeline.Shader.EPixelShaderInput.PST_UV));
        Assert.That(output.GetPSNeedInputs(), Does.Not.Contain(Graphics.Pipeline.Shader.EPixelShaderInput.PST_ExtraUV));
    }

    [Test]
    public void SysFunction_DeclaresLightmapSampleEntries()
    {
        var path = Path.Combine(FindRepoRoot(), "enginecontent", "Shaders", "Inc", "SysFunction.cginc");
        Assert.That(File.Exists(path), Is.True, path);
        var text = File.ReadAllText(path);
        Assert.That(text, Does.Contain("float4 SampleLightmap(Texture2D tex, SamplerState samp, float4 extraUV, float2 uvScale, float2 uvBias, out float3 outRgb, out float a)"));
        Assert.That(text, Does.Contain("float4 SampleLightmapLinear(Texture2D tex, SamplerState samp, float4 extraUV, float2 uvScale, float2 uvBias, out float3 outRgb, out float a)"));
        Assert.That(text, Does.Contain("extraUV.xy * uvScale + uvBias"));
        Assert.That(text, Does.Contain("float SampleShadowMask(float4 extraUV)"));
        Assert.That(text, Does.Contain("LightmapAtlasTexture DX_AUTOBIND"));
        Assert.That(text, Does.Contain("LightmapAtlasSamp DX_AUTOBIND"));
        Assert.That(text, Does.Contain("LightmapUVScaleBias.xy"));
        Assert.That(text, Does.Contain("LightmapUVScaleBias.zw"));
    }

    [Test]
    public void SampleShadowMask_RegisteredWithMaterialShaderMetadata()
    {
        var method = typeof(TtCoreMaterialShader).GetMethod("SampleShadowMask", BindingFlags.Public | BindingFlags.Static);
        Assert.That(method, Is.Not.Null);
        Assert.That(method.ReturnType, Is.EqualTo(typeof(float)));

        var parameters = method.GetParameters();
        Assert.That(parameters.Select(p => p.Name).ToArray(), Is.EqualTo(new[] { "extraUV" }));
        Assert.That(parameters[0].ParameterType, Is.EqualTo(typeof(Vector4)));

        var shaderAttr = method.GetCustomAttribute<TtMaterialShaderAttribute>();
        Assert.That(shaderAttr, Is.Not.Null);
        Assert.That(shaderAttr.Name, Is.EqualTo("SampleShadowMask"));

        var callNodeAttr = method.GetCustomAttribute<UserCallNodeAttribute>();
        Assert.That(callNodeAttr, Is.Not.Null);
        Assert.That(callNodeAttr.CallNodeType, Is.EqualTo(typeof(ShadowMaskSampleNode)));

        var menuAttr = method.GetCustomAttribute<ContextMenuAttribute>();
        Assert.That(menuAttr, Is.Not.Null);
        Assert.That(menuAttr.HasKeyString(TtMaterialGraph.MaterialEditorKeyword), Is.True);
        Assert.That(menuAttr.MenuPaths, Is.EqualTo(new[] { "Texture", "SampleShadowMask" }));
    }

    [Test]
    public void ShadowMaskSampleNode_CreatesWithoutManualResources()
    {
        // 全自动节点不需要手工配置任何纹理/UV 选项, 构造不 P/Invoke 原生库即可创建
        var node = new ShadowMaskSampleNode();
        Assert.That(node, Is.InstanceOf<CallNode>());
    }

    [Test]
    public void AutoBindShaderFiles_DeclareLightmapBindingConventions()
    {
        var root = FindRepoRoot();
        var lightmapCb = Path.Combine(root, "enginecontent", "Shaders", "CBuffer", "VarBase_Lightmap.cginc");
        Assert.That(File.Exists(lightmapCb), Is.True, lightmapCb);
        var cbText = File.ReadAllText(lightmapCb);
        Assert.That(cbText, Does.Contain("cbuffer cbLightmap DX_BIND_B(6)"));
        Assert.That(cbText, Does.Contain("LightmapUVScaleBias"));
        Assert.That(cbText, Does.Contain("LightmapExtraData"));

        var instancing = File.ReadAllText(Path.Combine(root, "enginecontent", "Shaders", "Modifier", "InstancingModifier.cginc"));
        Assert.That(instancing, Does.Contain("GetInstanceExtraFloat4"));
        Assert.That(instancing, Does.Contain("LightmapExtraData.x"));
        Assert.That(instancing, Does.Contain("scaleBias.xy + scaleBias.zw"));

        var dummy = File.ReadAllText(Path.Combine(root, "enginecontent", "Shaders", "ShadingEnv", "DummyShading.cginc"));
        Assert.That(dummy, Does.Contain("LightmapUVScaleBias.x"));
        Assert.That(dummy, Does.Contain("LightmapExtraData.x"));
    }

    [Test]
    public void DeferredBasePass_ShadowMaskBitWriteGuardedByMaterialMacro()
    {
        var root = FindRepoRoot();
        var basePass = File.ReadAllText(Path.Combine(root, "enginecontent", "Shaders", "ShadingEnv", "Deferred", "DeferredBasePassPS.cginc"));
        var guardIdx = basePass.IndexOf("#if defined(MTL_USE_SHADOWMASK)");
        var flagsIdx = basePass.IndexOf("GBuffer.RenderFlags_10Bit = MaterialRenderFlags | MeshRenderFlags;");
        var writeIdx = basePass.IndexOf("GBuffer.RenderFlags_10Bit |= ERenderFlags_ShadowMask;");
        Assert.That(guardIdx, Is.GreaterThan(-1));
        Assert.That(flagsIdx, Is.GreaterThan(-1));
        Assert.That(flagsIdx, Is.LessThan(guardIdx), "RenderFlags 基础赋值不能被宏裁掉");
        Assert.That(writeIdx, Is.GreaterThan(guardIdx), "ShadowMask 位写入必须位于 MTL_USE_SHADOWMASK 守卫内");
        Assert.That(basePass.IndexOf("#endif", guardIdx), Is.GreaterThan(writeIdx));

        var materialCs = File.ReadAllText(Path.Combine(root, "CSharpCode", "Grapics", "Pipeline", "Shader", "Material.cs"));
        Assert.That(materialCs, Does.Contain("#define MTL_USE_SHADOWMASK 1"));
    }

    [Test]
    public void Material_HasShadowMaskOutput_TracksGraphOutputPinLink()
    {
        var prop = typeof(Graphics.Pipeline.Shader.TtMaterial).GetProperty("HasShadowMaskOutput", BindingFlags.Public | BindingFlags.Instance);
        Assert.That(prop, Is.Not.Null);
        Assert.That(prop.PropertyType, Is.EqualTo(typeof(bool)));
        Assert.That(prop.GetMethod.IsVirtual, Is.True);
        Assert.That(prop.GetCustomAttribute<Rtti.MetaAttribute>(), Is.Not.Null);
        var browsable = prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
        Assert.That(browsable, Is.Not.Null);
        Assert.That(browsable.Browsable, Is.False);

        // 材质实例转发父材质: instance 也会 UpdateShaderCode 生成宏
        var instProp = typeof(Graphics.Pipeline.Shader.TtMaterialInstance).GetProperty("HasShadowMaskOutput", BindingFlags.Public | BindingFlags.Instance);
        Assert.That(instProp, Is.Not.Null);
        Assert.That(instProp.DeclaringType, Is.EqualTo(typeof(Graphics.Pipeline.Shader.TtMaterialInstance)));

        // 输出 pin 名带尾随空格, 只有 ShadowMask pin 确实存在 linker 时才判定为已连接
        var output = (TtMaterialOutput)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TtMaterialOutput));
        var graph = new TtNodeGraph();
        typeof(TtNodeBase).GetProperty("ParentGraph", BindingFlags.Public | BindingFlags.Instance).SetValue(output, graph);
        var pins = new List<PinIn>();
        typeof(TtMaterialOutput).GetField("<FieldPins>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(output, pins);
        var pin = new PinIn { Name = "ShadowMask ", HostNode = output };
        pins.Add(pin);

        Assert.That(output.IsFieldPinLinked("ShadowMask"), Is.False);
        graph.Linkers.Add(new TtPinLinker() { InPin = pin });
        Assert.That(output.IsFieldPinLinked("ShadowMask"), Is.True);
    }

    [Test]
    public void DeferredDirLighting_ConsumesShadowMaskFlag()
    {
        var root = FindRepoRoot();
        var dirLighting = File.ReadAllText(Path.Combine(root, "enginecontent", "Shaders", "ShadingEnv", "Deferred", "DeferredDirLighting.cginc"));
        var maskIdx = dirLighting.IndexOf("GBuffer.IsShadowMask()");
        Assert.That(maskIdx, Is.GreaterThan(-1), "DeferredDirLighting 必须消费 ERenderFlags_ShadowMask");
        var validIdx = dirLighting.IndexOf("GBuffer.HasShadowMaskValid()");
        Assert.That(validIdx, Is.GreaterThan(-1), "烘焙 ShadowMask 必须受 ShadowMaskValid 门控, 避免普通材质被压暗");
        Assert.That(validIdx, Is.LessThan(maskIdx), "IsShadowMask 只在 ShadowMaskValid 分支内使用");
        var shadowModeIdx = dirLighting.IndexOf("#if ENV_EShadowMode == EShadowMode_Csm", validIdx);
        Assert.That(shadowModeIdx, Is.GreaterThan(maskIdx), "烘焙 ShadowMask 初值应在动态阴影采样之前");
        // IsShadowMask()=true 表示处于烘焙阴影内 -> 阴影因子按天光辐照度占比计算, 不再写死 0.5
        var gateIdx = dirLighting.IndexOf("GBuffer.HasShadowMaskValid() && GBuffer.IsShadowMask()", validIdx);
        Assert.That(gateIdx, Is.GreaterThan(-1));
        Assert.That(gateIdx, Is.LessThan(shadowModeIdx));
        var skyIrrIdx = dirLighting.IndexOf("half SkyIrr = dot(SkyColor, LumWeights) * Ienv_light;", gateIdx);
        Assert.That(skyIrrIdx, Is.GreaterThan(gateIdx), "烘焙阴影因子应基于天光强度 Csky/Cground * Ienv_light");
        Assert.That(dirLighting.IndexOf("half3 SkyColor = lerp(Cground, Csky, 0.5h * N.y + 0.5h);", gateIdx), Is.GreaterThan(gateIdx));
        var bakedIdx = dirLighting.IndexOf("BakedShadowValue = saturate(SkyIrr / max(SunIrr + SkyIrr, 1e-4h));", skyIrrIdx);
        Assert.That(bakedIdx, Is.GreaterThan(skyIrrIdx));
        Assert.That(bakedIdx, Is.LessThan(shadowModeIdx));
        Assert.That(dirLighting.IndexOf("BakedShadowValue = 0.5h;", gateIdx), Is.EqualTo(-1), "不应再使用写死的 0.5 阴影因子");
        var contactIdx = dirLighting.IndexOf("#elif ENV_ContactShadowMode == EContactShadowMode_Inline", shadowModeIdx);
        Assert.That(contactIdx, Is.GreaterThan(shadowModeIdx));
        var combineIdx = dirLighting.IndexOf("ShadowValue = min(ShadowValue, BakedShadowValue);", maskIdx);
        Assert.That(combineIdx, Is.GreaterThan(contactIdx), "动态/接触阴影算完后与烘焙 ShadowMask 取较暗者合并");

        var common = File.ReadAllText(Path.Combine(root, "enginecontent", "Shaders", "ShadingEnv", "Deferred", "DeferredCommon.cginc"));
        Assert.That(common, Does.Contain("bool IsShadowMask()"));
        Assert.That(common, Does.Contain("RenderFlags_10Bit & ERenderFlags_ShadowMask"));
        Assert.That(common, Does.Contain("bool HasShadowMaskValid()"));
        Assert.That(common, Does.Contain("ERenderFlags_ShadowMaskValid"));

        var basePass = File.ReadAllText(Path.Combine(root, "enginecontent", "Shaders", "ShadingEnv", "Deferred", "DeferredBasePassPS.cginc"));
        var guardIdx = basePass.IndexOf("#if defined(MTL_USE_SHADOWMASK)");
        Assert.That(guardIdx, Is.GreaterThan(-1));
        var validWriteIdx = basePass.IndexOf("GBuffer.RenderFlags_10Bit |= ERenderFlags_ShadowMaskValid;", guardIdx);
        Assert.That(validWriteIdx, Is.GreaterThan(guardIdx), "ShadowMaskValid 只在 MTL_USE_SHADOWMASK 守卫内写入");
        var shadowWriteIdx = basePass.IndexOf("if (mtl.mShadowMask < 0.5)", validWriteIdx);
        Assert.That(shadowWriteIdx, Is.GreaterThan(validWriteIdx), "图集亮度 < 0.5 (烘焙阴影内) 才置 IsShadowMask 位");
        Assert.That(basePass.IndexOf("#endif", shadowWriteIdx), Is.GreaterThan(shadowWriteIdx));

        var materialCs = File.ReadAllText(Path.Combine(root, "CSharpCode", "Grapics", "Pipeline", "Shader", "Material.cs"));
        Assert.That(materialCs, Does.Contain("ShadowMaskValid = (1 << 3)"));
    }
}
