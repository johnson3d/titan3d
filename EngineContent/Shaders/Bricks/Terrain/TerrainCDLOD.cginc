#ifndef _TerrainCDLOD_cginc_
#define _TerrainCDLOD_cginc_

#include "Common.cginc"

#if defined(FEATURE_USE_SVT)
// SVT 模式: 所有纹理走统一页表 (SvtPageTable/SvtDescs) + 每格式族一张页池数组。
// 页表/描述表/池/feedback 三件套都由 SvtCommon.cginc 自己声明 (与 SvtPageTable 同级),
// 所以这里只 include 这一个 VT 头, 不再在材质里写资源声明。
// 格式族在**编译期**由入口后缀选定, 不在采样时比较 FSvtDesc.PoolFamily:
//   高度 (含 WaterHeight) 在 R16F 族 → SVT_SampleLevel_R16F
//   法线 / 材质 id        在 RGBA8 族 → SVT_SampleLevel_RGBA8
// 详见 SvtCommon.cginc 的 SVT_DEFINE_POOL_FAMILY。
#include "../VirtualTexture/SvtCommon.cginc"

/// <summary>高度采样 (仅 VS 调用, 所以 mip 显式传 0, 不碰 ddx/ddy)</summary>
float4 SVT_TerrainHeight(uint texId, float2 uv, uint mip)
{
    // 缺页时按 0 高度兜底: 洋红的 r=1 会把整块 patch 抬到 y=1 再跳回来
    return SVT_SampleLevel_R16F(texId, uv, mip, Samp_SvtLinear, float4(0, 0, 0, 0));
}

/// <summary>法线采样 (VS): 缺页时兜底成“正上”(0.5,0.5,1), 不要让洋红变成歪法线</summary>
float4 SVT_TerrainNormal(uint texId, float2 uv, uint mip)
{
    return SVT_SampleLevel_RGBA8(texId, uv, mip, Samp_SvtLinear, float4(0.5, 0.5, 1.0, 0.0));
}

/// <summary>
/// 颜色采样 (调试用): 池不固定, 所以保持运行期选池版, 缺页返回洋红。
/// 正式路径 (高度/法线/idmap) 不要用这个。
/// </summary>
float4 SVT_TerrainColor(uint texId, float2 uv, uint mip, SamplerState samp)
{
    return SVT_SampleLevel(texId, uv, mip, samp);
}

/// <summary>
/// 材质 id 采样 (分类值, 必须点采样). 缺页兜底成 id 0:
/// 洋红的 r=1 会变成索引 255, 而 DiffuseTextureArray 只有几个 slice → 越界采样黑块。
/// </summary>
float4 SVT_TerrainMaterialId(uint texId, float2 uv)
{
    return SVT_SampleLevel_RGBA8(texId, uv, 0, Samp_SvtPoint, float4(0, 0, 0, 0));
}
#endif

Texture2D HeightMapTexture DX_AUTOBIND;
Texture2D NormalMapTexture DX_AUTOBIND;
Texture2D MaterialIdTexture DX_AUTOBIND;

SamplerState Samp_HeightMapTexture DX_AUTOBIND;
SamplerState Samp_NormalMapTexture DX_AUTOBIND;
SamplerState Samp_MaterialIdTexture DX_AUTOBIND;

// SVT 的“参数双来路”(instancing 的 FVSInstanceData / cbPerPatch 直传),
// texId 是池内成员号 (= 页表 slice)。
#if defined(FEATURE_USE_SVT)
#define TERRAIN_USE_VT_PARAMS 1
#endif

//instance for cbuffer
// 参数有两条来路, 用 cbPerPatch.UsePatchRVTParams 区分 (详见 Common.cginc):
//   非 0: 本 drawcall 不走 instancing, C# 已把参数填进 cbPerPatch;
//   为 0: 走 instancing, 参数在 FVSInstanceData 里。
// 分支条件是 cbuffer 常量, 对整个 drawcall uniform, 无分叉开销。
float3 GetStartPosition(VS_MODIFIER input)
{
    //return StartPosition;
#if defined(TERRAIN_USE_VT_PARAMS)
    if (UsePatchRVTParams != 0)
        return StartPosition;
    FVSInstanceData result = GetInstanceData(input);
    return asfloat(result.UserData2.xyz);
#else
    return StartPosition;
#endif
}

uint GetCurrentLOD(VS_MODIFIER input)
{
    //return CurrentLOD;
#if defined(TERRAIN_USE_VT_PARAMS)
    if (UsePatchRVTParams != 0)
        return (uint) CurrentLOD;
    FVSInstanceData result = GetInstanceData(input);
    return result.UserData.w;
#else
    return CurrentLOD;
#endif
}

float2 GetTexUVOffset(VS_MODIFIER input)
{
#if defined(TERRAIN_USE_VT_PARAMS)
    if (UsePatchRVTParams != 0)
        return TexUVOffset;
	FVSInstanceData result = GetInstanceData(input);
    return float2(asfloat(result.UserData2.w),asfloat(result.Scale_Pad));
#else
    return TexUVOffset;
#endif	
}
//instance for cbuffer

uint GetHeightmapTextureId(VS_MODIFIER input)
{
#if defined(TERRAIN_USE_VT_PARAMS)
    if (UsePatchRVTParams != 0)
        return HeightMapTexID;
    FVSInstanceData result = GetInstanceData(input);
    return result.UserData.x;
#else
    return 0;
#endif	
}

uint GetNormalmapTextureId(VS_MODIFIER input)
{
#if defined(TERRAIN_USE_VT_PARAMS)
    if (UsePatchRVTParams != 0)
        return NormalMapTexID;
    FVSInstanceData result = GetInstanceData(input);
    return result.UserData.y;
#else
    return 0;
#endif
}

uint GetMaterailIdTextureId(VS_MODIFIER input)
{
#if defined(TERRAIN_USE_VT_PARAMS)
    if (UsePatchRVTParams != 0)
        return MaterialIdTexID;
    FVSInstanceData result = GetInstanceData(input);
    return result.UserData.z;
#else
    return 0;
#endif
}

float GetTerrrainVertexHeight(float2 uv, int uniqueTextureId = 0)
{
    // SVT: 页表间接寻址; 否则 plain Texture2D 直采
#if defined(FEATURE_USE_SVT)
    return SVT_TerrainHeight((uint)uniqueTextureId, uv, 0).r;
#else
    return HeightMapTexture.SampleLevel(Samp_HeightMapTexture, uv, 0).r;
#endif
}

float3 GetTerrrainVertexPosition(float2 uv, VS_MODIFIER input, int uniqueTextureId = 0)
{
    float3 result = float3(0, 0, 0);
    result.xz = uv * PatchSize;
    float2 heightUV = uv * TexUVScale;
    heightUV += GetTexUVOffset(input).xy;
    result.y = GetTerrrainVertexHeight(heightUV, uniqueTextureId);
    return result;
}

float3 GetTerrrainVertexNormal(float2 uv, int uniqueTextureId)
{
#if defined(FEATURE_USE_SVT)
    float3 nor = SVT_TerrainNormal((uint)uniqueTextureId, uv, 0).xyz;
#else
    float3 nor = NormalMapTexture.SampleLevel(Samp_NormalMapTexture, uv, 0).xyz;
#endif
    return (nor - 0.5f) * 2.0f;
}

float4 GetMaterialId(float2 uv, int uniqueTextureId)
{
#if defined(FEATURE_USE_SVT)
    // 页还没驻留时把请求登记给 GPU 侧收集器 (stamp 去重, 同帧同页只入列一次);
    // 高度/法线在 VS 采样, 继续由 CPU patch 矩形请求
    SVT_RequestPage((uint)uniqueTextureId, uv.xy);
    // 分类值必须点采样, 与 plain 路径 MaterialIdTexture(point clamp).SampleLevel 一致
    return SVT_TerrainMaterialId((uint)uniqueTextureId, uv.xy);
#else
    return MaterialIdTexture.SampleLevel(Samp_MaterialIdTexture, uv.xy, 0);
#endif
}

Texture2DArray	DiffuseTextureArray DX_AUTOBIND;
SamplerState	Samp_DiffuseTextureArray DX_AUTOBIND;
Texture2DArray	NormalTextureArray DX_AUTOBIND;
SamplerState	Samp_NormalTextureArray DX_AUTOBIND;

float2 UV_PatchToLevel(float2 uv, VS_MODIFIER input)
{
    return uv * TexUVScale + GetTexUVOffset(input);
}

float2 UV_LevelToPatch(float2 uv, VS_MODIFIER input)
{
    return (uv - GetTexUVOffset(input)) / TexUVScale;
}

float3 GetTerrainDiffuse(float2 uvOrig, PS_INPUT input)
{
	/*float2 uvLevel = UV_PatchToLevel(uvOrig); 
	float2 remain = fmod(uvLevel, MaterialIdUVStep);
	remain = saturate(remain / (MaterialIdUVStep));*/
	float2 uvLevel = input.vExtraUV.xy;
	float2 remain = fmod(uvLevel, MaterialIdUVStep);
	remain = saturate(remain / (MaterialIdUVStep));
	
    uint materailUniqueID = input.Get_vSpecialData().y;
    uint i0_0 = (uint) (GetMaterialId(input.vExtraUV.xy, materailUniqueID).r * 255.0f + 0.1f);
    uint i1_0 = (uint) (GetMaterialId(input.vExtraUV.xy + float2(MaterialIdUVStep, 0), materailUniqueID).r * 255.0f + 0.1f);
    uint i1_1 = (uint) (GetMaterialId(input.vExtraUV.xy + float2(MaterialIdUVStep, MaterialIdUVStep), materailUniqueID).r * 255.0f + 0.1f);
    uint i0_1 = (uint) (GetMaterialId(input.vExtraUV.xy + float2(0, MaterialIdUVStep), materailUniqueID).r * 255.0f + 0.1f);
	
	float3 clr0_0 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uvOrig.xy, i0_0)).rgb;
	float3 clr1_0 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uvOrig.xy, i1_0)).rgb;
	float3 clr1_1 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uvOrig.xy, i1_1)).rgb;
	float3 clr0_1 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uvOrig.xy, i0_1)).rgb;

	/*float3 clr0_0 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy, input.SpecialData.x)).rgb;
	float3 clr1_0 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy + float2(DiffuseUVStep, 0), input.SpecialData.y)).rgb;
	float3 clr1_1 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy + float2(DiffuseUVStep, DiffuseUVStep), input.SpecialData.z)).rgb;
	float3 clr0_1 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy + float2(0, DiffuseUVStep), input.SpecialData.w)).rgb;*/

	float3 t1 = lerp(clr0_0, clr1_0, remain.x);
	float3 t2 = lerp(clr0_1, clr1_1, remain.x);

	return lerp(t1, t2, remain.y);
}
#define Def_GetTerrainDiffuse

float3 GetTerrainNormal(float2 uvOrig, PS_INPUT input)
{
	/*float2 uvLevel = UV_PatchToLevel(uvOrig);
	float2 remain = fmod(uvLevel, MaterialIdUVStep);
	remain = saturate(remain / (MaterialIdUVStep));*/
	float2 uvLevel = input.vExtraUV.xy;
	float2 remain = fmod(uvLevel, MaterialIdUVStep);
	remain = saturate(remain / (MaterialIdUVStep));

    uint materailUniqueID = input.Get_vSpecialData().y;
    uint i0_0 = (uint) (GetMaterialId(input.vExtraUV.xy, materailUniqueID).r * 255.0f + 0.1f);
    uint i1_0 = (uint) (GetMaterialId(input.vExtraUV.xy + float2(MaterialIdUVStep, 0), materailUniqueID).r * 255.0f + 0.1f);
    uint i1_1 = (uint) (GetMaterialId(input.vExtraUV.xy + float2(MaterialIdUVStep, MaterialIdUVStep), materailUniqueID).r * 255.0f + 0.1f);
    uint i0_1 = (uint) (GetMaterialId(input.vExtraUV.xy + float2(0, MaterialIdUVStep), materailUniqueID).r * 255.0f + 0.1f);

	float3 clr0_0 = NormalTextureArray.Sample(Samp_NormalTextureArray, float3(uvOrig.xy, i0_0)).rgb;
	float3 clr1_0 = NormalTextureArray.Sample(Samp_NormalTextureArray, float3(uvOrig.xy, i1_0)).rgb;
	float3 clr1_1 = NormalTextureArray.Sample(Samp_NormalTextureArray, float3(uvOrig.xy, i1_1)).rgb;
	float3 clr0_1 = NormalTextureArray.Sample(Samp_NormalTextureArray, float3(uvOrig.xy, i0_1)).rgb;

	/*float3 clr0_0 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy, input.SpecialData.x)).rgb;
	float3 clr1_0 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy + float2(DiffuseUVStep, 0), input.SpecialData.y)).rgb;
	float3 clr1_1 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy + float2(DiffuseUVStep, DiffuseUVStep), input.SpecialData.z)).rgb;
	float3 clr0_1 = DiffuseTextureArray.Sample(Samp_DiffuseTextureArray, float3(uv.xy + float2(0, DiffuseUVStep), input.SpecialData.w)).rgb;*/

	float3 t1 = lerp(clr0_0, clr1_0, remain.x);
	float3 t2 = lerp(clr0_1, clr1_1, remain.x);

	return normalize(lerp(t1, t2, remain.y));
}
#define Def_GetTerrainNormal

float2 GetGlobalUV(float2 vPosInWorld, VS_MODIFIER vert)
{
    float2 GlobalUV = (vPosInWorld.xy - GetStartPosition(vert).xz) / PatchSize;
	return GlobalUV;
}


float2 MorphVertex(float2 inPos, float2 vertex, float morphLerpK, LODLayer layer)
{
	float2 fracPart = (frac(inPos.xy * float2(layer.HalfDim, layer.HalfDim)) * float2(layer.TwoRcpDim, layer.TwoRcpDim)) * PatchSize;
	return vertex.xy + fracPart * morphLerpK;
}

void DoTerrainModifierVS(inout PS_INPUT vsOut, inout VS_MODIFIER vert)
{
	float2 uv = vert.vPosition.xz;
	half3 nor = half3(0,1,0);
	
	//todo: heighmapID & normalmapID from instance data
    uint heighmapID = GetHeightmapTextureId(vert);
    uint normalmapID = GetNormalmapTextureId(vert);
    uint materialIdID = GetMaterailIdTextureId(vert);
	
    float3 pos = GetTerrrainVertexPosition(uv, vert, heighmapID);

    float3 eyePos = EyeCenter - GetStartPosition(vert);
	float eyeDist = distance(pos.xyz, eyePos.xyz);

    LODLayer layer = MorphLODs[GetCurrentLOD(vert)];
	float morphLerpK = 1.0f - clamp(layer.MorphEndDivRange - eyeDist * layer.MorphRcqRange, 0.0, 1.0);
	//morphLerpK = 1.0f;

	float2 final_pos = MorphVertex(uv, pos.xz, morphLerpK, layer);
	vsOut.vPosition.xz = final_pos.xy;

	float2 heightUV = uv + (final_pos - pos.xz) / PatchSize;
	heightUV = heightUV * TexUVScale;
    heightUV += GetTexUVOffset(vert).xy;

	//float2 heightUV = pos.xz * TexUVScale;
	//heightUV += GetTexUVOffset(vert).xy;
	//heightUV = final_pos.xy / 1024.0f;
    vsOut.vPosition.y = GetTerrrainVertexHeight(heightUV.xy, heighmapID);
	//vsOut.vPosition.y += GetStartPosition(vert).y;
    vsOut.vPosition.xyz += GetStartPosition(vert);
#if USE_PS_WorldPos == 1
	vsOut.vWorldPos = vsOut.vPosition.xyz;
#endif
	
#if USE_PS_Normal == 1
	vsOut.vNormal = GetTerrrainVertexNormal(heightUV.xy, normalmapID);
	vsOut.vNormal = normalize(vsOut.vNormal * 2.0f - float3(1.0f, 1.0f, 1.0f));
	//vsOut.vNormal.xy = heightUV.xy;
	//vsOut.vTangent.xyz = normalize(mul(float4(vertexData.Tangent.xyz, 0), instData.Matrix).xyz);
#endif

    vsOut.vUV = GetGlobalUV(final_pos.xy, vert);
	//vsOut.vUV = uv;

	vert.vPosition = vsOut.vPosition.xyz;
	vert.vNormal = vsOut.vNormal;
	vert.vUV = vsOut.vUV;
	
	//vert.vExtraUV.xy = heightUV.xy;
#if USE_PS_ExtraUV == 1
	vsOut.vExtraUV.xy = heightUV.xy;
#endif

    vsOut.Set_vSpecialDataY(materialIdID);
	
	/*uint v0_0 = (uint)(GetMaterialId(heightUV.xy).r * 255.0f + 0.1f);
	uint v1_0 = (uint)(GetMaterialId(heightUV.xy + float2(MaterialIdUVStep, 0)).r * 255.0f + 0.1f);
	uint v1_1 = (uint)(GetMaterialId(heightUV.xy + float2(MaterialIdUVStep, MaterialIdUVStep)).r * 255.0f + 0.1f);
	uint v0_1 = (uint)(GetMaterialId(heightUV.xy + float2(0, MaterialIdUVStep)).r * 255.0f + 0.1f);
	vsOut.SpecialData.x = v0_0;
	vsOut.SpecialData.y = v1_0;
	vsOut.SpecialData.z = v1_1;
	vsOut.SpecialData.w = v0_1;*/
}

#define VS_NO_WorldTransform
//#define MDFQUEUE_FUNCTION_PS

//#define INSTANCE_NONE_POS
//#define INSTANCE_NONE_QUAT
//#define INSTANCE_NONE_SCALE

#endif //_TerrainCDLOD_cginc_