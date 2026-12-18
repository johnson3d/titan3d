#ifndef _DeferredBasePassPS_H_
#define _DeferredBasePassPS_H_

#include "../../Inc/ShadingCommon.cginc"
#include "../../Inc/Math.cginc"

// [ Jimenez et al. 2016, "Practical Realtime Strategies for Accurate Indirect Occlusion" ]
float3 AOMultiBounce( float3 BaseColor, float AO )
{
	float3 a =  2.0404 * BaseColor - 0.3324;
	float3 b = -4.7951 * BaseColor + 0.6417;
	float3 c =  2.7552 * BaseColor + 0.6903;
	return max( AO, ( ( AO * a + b ) * AO + c ) * AO );
}

struct PS_OUTPUT
{
	float4 RT0 : SV_Target0;//R8G8B8A8:abedo.rgb - metallicty
	float4 RT1 : SV_Target1;//R10G10B10A2:normal.xyz - Flags
	float4 RT2 : SV_Target2;//R8G8B8A8:Roughness,Specular,unused
	float4 RT3 : SV_Target3;//R10G10B10A2:motion.xy,unused,unused
};

int GetShadingMode(uint RenderFlags_10Bit)
{
    return (RenderFlags_10Bit & SHADINGMODE_BIT_MASK) >> SHADINGMODE_BIT_OFFSET;
}

PS_OUTPUT PS_MobileBasePass(PS_INPUT input)
{
	PS_OUTPUT output = (PS_OUTPUT)0;

	MTL_OUTPUT mtl = Default_PSInput2Material(input);
	//mtl template stuff;
	{
#ifndef DO_PS_MATERIAL
#define DO_PS_MATERIAL DoDefaultPSMaterial
#endif
		DO_PS_MATERIAL(input, mtl);

#ifdef MDFQUEUE_FUNCTION_PS
		MdfQueueDoModifiersPS(input, mtl);
#endif
    }

	FGBufferData GBuffer = (FGBufferData)0;

	half Alpha = (half)mtl.mAlpha;
	half AlphaTestThreshold = (half)mtl.mAlphaTest;
#ifdef ALPHA_TEST
	clip(Alpha - AlphaTestThreshold);
#endif // AlphaTest

	//half3 Albedo = sRGB2Linear((half3)mtl.mAlbedo);
    GBuffer.MtlColorRaw = (half3)mtl.mAlbedo + (half3)mtl.mEmissive;
    GBuffer.WorldNormal = mtl.GetWorldNormal(input);
#if defined(MTL_SHADINGMODE) && (MTL_SHADINGMODE == EShadingMode_Hair)
    // 只有 Hair 会把 tangent 打包进 rt1.rg 并把 ShiftOffset 放进 rt0.a。其余模式下这两次
    // 写入是 dead store, 但因为 EncodeGBuffer 留着运行期分支, 编译器无法证明它没人读。
    // 这里改成编译期分支后, mtl.GetWorldTangent 引到的材质图子图也会一起消失。
    GBuffer.WorldTangent = mtl.GetWorldTangent(input);
    GBuffer.ShiftOffset = (half)mtl.mShiftOffset;
#endif
	GBuffer.Metallicity = (half)mtl.mMetallic;
	GBuffer.Specular = (half)mtl.mAbsSpecular;
	GBuffer.Roughness = (half)mtl.mRough;

	float3 SpecularColor = ComputeF0(GBuffer.Specular, GBuffer.MtlColorRaw, GBuffer.Metallicity);
	float DiffOcclusion = mtl.mAO;
	float SpecOcclusion = mtl.mAO;
	// TODO: ApplyBentNormal
	// float3 BentNormal = GBuffer.WorldNormal;
	GBuffer.AO = (half)(AOMultiBounce( CalcLuminance( SpecularColor ), SpecOcclusion ).g);

	// Write semantic fields directly — EncodeGBuffer handles MRT packing per ShadingMode.
	// 每个字段只在“确实会被读取的模式”下赋值: GBuffer 是 local, 一旦当前模式下没有
	// 任何路径读它, 源头的材质图计算与 cbPerMaterial 读取就会被 DXC 整体 DCE。
	// 未定义 MTL_SHADINGMODE 的编译单元 (无材质的 pass) 全部保留, 它们不调本函数。
#if !defined(MTL_SHADINGMODE) || (MTL_SHADINGMODE == EShadingMode_Subsurface)
	GBuffer.SubsurfaceProfileIndex = (half)mtl.mSubsurfaceProfile;
#endif
	// SpecOcclusion 被 PBR/Unlit 采集到 rt0.a; Subsurface/Hair/Toon 在 rt0.a 写别的语义。
#if !defined(MTL_SHADINGMODE) || (MTL_SHADINGMODE != EShadingMode_Subsurface && MTL_SHADINGMODE != EShadingMode_Hair && MTL_SHADINGMODE != EShadingMode_Toon)
	GBuffer.SpecOcclusion = (half)SpecOcclusion;
#endif
	GBuffer.Opacity = (half)mtl.mOpacity;
    GBuffer.Mask = (half) mtl.mMask;

	// Toon (NPR) semantic inputs. EncodeGBuffer packs them into rt0.a / rt2.r / rt2.g.
#if defined(MTL_SHADINGMODE) && (MTL_SHADINGMODE == EShadingMode_Toon)
	GBuffer.RampIndex = (half)mtl.mRampIndex;
	GBuffer.RimIntensity = (half)mtl.mRimIntensity;
	GBuffer.SpecStep = (half)mtl.mSpecStep;
#endif

    GBuffer.RenderFlags_10Bit = MaterialRenderFlags | MeshRenderFlags;
#if defined(MTL_USE_SHADOWMASK)
	// 只有材质图 Output 的 ShadowMask pin 连线时 C# 端才生成 MTL_USE_SHADOWMASK 宏, 未连线整段裁掉
	// ShadowMaskValid: 标记该像素带烘焙 ShadowMask 数据 (与没连节点的普通材质区分)
	GBuffer.RenderFlags_10Bit |= ERenderFlags_ShadowMaskValid;
	// SampleShadowMask 返回图集亮度 (亮=受光), < 0.5 表示处于烘焙阴影内, 写入 ERenderFlags_ShadowMask 位
	if (mtl.mShadowMask < 0.5)
	{
		GBuffer.RenderFlags_10Bit |= ERenderFlags_ShadowMask;
	}
#endif
	//GBuffer.MotionVector.xy = input.psCustomUV0.xy;
	
    float2 previousScreenPos = (input.psCustomUV1.xy / input.psCustomUV1.w) * 0.5 + 0.5;
    float2 currentScreenPos = (input.psCustomUV2.xy / input.psCustomUV2.w) * 0.5 + 0.5;
	GBuffer.MotionVector.xy = (half2) (currentScreenPos - previousScreenPos);

	//float2 noJitterScreenPos = (input.psCustomUV3.xy / input.psCustomUV3.w) * 0.5 + 0.5;
	//if (any(abs(currentScreenPos - (noJitterScreenPos + JitterOffset)) > ViewportSizeAndRcp.zw * 0.25f))
	////if (any(abs(currentScreenPos != (noJitterScreenPos + JitterOffset))))
	//{
	//	GBuffer.MtlColorRaw = half3(1,0,0);
	//}

#if (MTL_RENDERFLAGS & 1) == 1
	
#endif
	
    GBuffer.EncodeGBuffer(output.RT0, output.RT1, output.RT2, output.RT3);
	
	return output;
}

#endif//_MobileBasePassPS_H_