#ifndef _DeferredCommon_H_
#define _DeferredCommon_H_
#include "../../CBuffer/VarBase_PerCamera.cginc"
#include "../../Inc/SystemEnumDefine.cginc"

struct FGBufferData : FGBufferDataBase
{
    bool HasCustomData_10Bit()
    {
        return USE_OCTAHEDRON_NORMAL != 0;
    }
    void SetShadingMode(int mode)
    {
        RenderFlags_10Bit = (RenderFlags_10Bit & ~SHADINGMODE_BIT_MASK) | ((mode << SHADINGMODE_BIT_OFFSET) & SHADINGMODE_BIT_MASK);
    }
    int GetShadingMode()
    {
        return (RenderFlags_10Bit & SHADINGMODE_BIT_MASK) >> SHADINGMODE_BIT_OFFSET;
    }
    bool IsPBR()
    {
        return GetShadingMode() == EShadingMode_PBR;
    }
    bool IsSubsurface()
    {
        return GetShadingMode() == EShadingMode_Subsurface;
    }
    bool IsHair()
    {
        return GetShadingMode() == EShadingMode_Hair;
    }
    bool IsToon()
    {
        return GetShadingMode() == EShadingMode_Toon;
    }
		
    float3 GetViewspaceNormal()
    {
        return normalize(mul(float4(WorldNormal.xyz, 0), CameraViewMatrix).xyz);
    }
    
	bool IsAcceptShadow()
	{
        return (RenderFlags_10Bit & ERenderFlags_AcceptShadow) != 0;
    }

    uint GetLightChannels()
    {
        uint ch = RenderFlags_10Bit & ERenderFlags_LightChannelMask;
        return (ch != 0) ? ch : ERenderFlags_LightChannel0;
    }

	// true = 处于烘焙阴影内 (base pass 在材质图 ShadowMask 采样值 < 0.5 时写入)
	bool IsShadowMask()
	{
        return (RenderFlags_10Bit & ERenderFlags_ShadowMask) != 0;
    }

	// 材质图 Output 连了 ShadowMask pin 才置位: 区分烘焙暗部 (有效但 IsShadowMask()=false) 与无数据材质
	bool HasShadowMaskValid()
	{
        return (RenderFlags_10Bit & ERenderFlags_ShadowMaskValid) != 0;
    }

    // All MRT packing logic is centralized here.
    // Semantic fields (SubsurfaceProfileIndex, SpecOcclusion, etc.) are written
    // directly by the base pass; EncodeGBuffer decides how to compress them
    // into 4 render targets based on ShadingMode.
    //
    // 编码端按材质级宏 MTL_SHADINGMODE 静态分派: 同一 drawcall 内 ShadingMode 不会变化,
    // 未选中分支连同它在 base pass 里的语义字段赋值一起被 DCE。没有材质上下文的编译
    // 单元 (DirLighting/SSSBlur/ReSTIR/TemporalDenoise) 不定义该宏, 走 #else 分支,
    // 它们本来也不调用 EncodeGBuffer。
    // 解码端 DecodeGBuffer 必须保持运行期分派 —— 它一次处理全屏所有材质, 无法特化。
	void EncodeGBuffer(out float4 rt0, out float4 rt1, out float4 rt2, out float4 rt3)
	{
		rt0.rgb = MtlColorRaw.rgb;

		// RenderFlags → rt3.b (R10G10B10A2_UNORM, 10-bit integer)
		// 必须用运行期值: 它还含 MeshRenderFlags 的 per-mesh 位, 不能用 MTL_SHADINGMODE 代替。
		rt3.b = ((half) RenderFlags_10Bit) / 1023.0h;

		// rt0.a packs a per-ShadingMode scalar:
		//   Hair       → ShiftOffset (remapped from [-1,1] to [0,1])
		//   Subsurface → SubsurfaceProfileIndex (normalized to 0~1)
		//   PBR/other  → SpecOcclusion
#if defined(MTL_SHADINGMODE) && (MTL_SHADINGMODE == EShadingMode_Hair)
		rt0.a = ShiftOffset * 0.5h + 0.5h; // remap [-1,1] to [0,1]

		// Hair: normal oct-encoded into rt1.b + rt2.r, tangent into rt1.rg
		half2 normalOct = (half2)OctEncode(WorldNormal.xyz);

		#if USE_OCTAHEDRON_NORMAL == 0
			rt1.rgb = (half3)EncodeNormalXYZ(WorldTangent.xyz);
			Specular = normalOct.x; // sacrifice Specular channel for normalOct.x, use default 0.06 on decode
		#else
			rt1.rg = (half2)OctEncode(WorldTangent.xyz);
			rt1.b = normalOct.x;
		#endif
		rt2.r = normalOct.y;

		rt1.w = Mask;
		rt2.g = Specular;
		rt2.b = Roughness;
		rt2.a = AO;
#elif defined(MTL_SHADINGMODE) && (MTL_SHADINGMODE == EShadingMode_Toon)
		// Toon: rt0.a = RampIndex (which ramp row this surface uses).
		rt0.a = saturate((half)RampIndex);

		#if USE_OCTAHEDRON_NORMAL == 0
			rt1.rgb = (half3)EncodeNormalXYZ(WorldNormal.xyz);
		#else
			rt1.rg = (half2)OctEncode(WorldNormal.xyz);
			rt1.b = 0;
		#endif

		// Toon reuses the PBR channels: rt2.r = RimIntensity, rt2.g = SpecStep,
		// rt2.b = 1 (no GGX lobe).
		rt1.w = Mask;
		rt2.r = saturate((half)RimIntensity);
		rt2.g = saturate((half)SpecStep);
		rt2.b = 1.0h;
		rt2.a = AO;
#else
		#if defined(MTL_SHADINGMODE) && (MTL_SHADINGMODE == EShadingMode_Subsurface)
			rt0.a = saturate((half)SubsurfaceProfileIndex / 255.0h);
		#else
			rt0.a = (half)SpecOcclusion;
		#endif

		#if USE_OCTAHEDRON_NORMAL == 0
			rt1.rgb = (half3)EncodeNormalXYZ(WorldNormal.xyz);
		#else
			rt1.rg = (half2)OctEncode(WorldNormal.xyz);
			rt1.b = 0;
		#endif

		rt1.w = Mask;
		rt2.r = Metallicity;
		rt2.g = Specular;
		rt2.b = Roughness;
		rt2.a = AO;
#endif

		rt3.rg = EncodeMotionVector(MotionVector.xy);
        rt3.a = saturate(Opacity);
    }

    // Decode MRT back into semantic GBuffer fields.
	void DecodeGBuffer(half4 rt0, half4 rt1, half4 rt2, half4 rt3)
	{
		MtlColorRaw.rgb = rt0.rgb;
        
		// RenderFlags from rt3.b
		RenderFlags_10Bit = (int) (rt3.b * 1023.0h + 0.5h);

		#if USE_OCTAHEDRON_NORMAL == 0
            half3 decodedDir = (half3) DecodeNormalXYZ(rt1.rgb).xyz;
		#else
            half3 decodedDir = OctDecode(rt1.rg);
		#endif

        if (IsHair())
        {
            WorldTangent = decodedDir;
            #if USE_OCTAHEDRON_NORMAL == 0
                WorldNormal = (half3)OctDecode(half2(rt2.g, rt2.r)); // non-oct: normalOct.x stored in Specular channel
                rt2.g = 0.06h; // restore Specular to default for Hair
            #else
                WorldNormal = (half3)OctDecode(half2(rt1.b, rt2.r));
            #endif
            Metallicity = 0;
            SubsurfaceProfileIndex = 0;
            SpecOcclusion = 0;
            ShiftOffset = rt0.a * 2.0h - 1.0h; // remap [0,1] back to [-1,1]
        }
        else
        {
            WorldNormal = decodedDir;
            WorldTangent = half3(0, 0, 0);
            Metallicity = rt2.r;

            // Unpack rt0.a back to the correct semantic field
            if (IsSubsurface())
            {
                SubsurfaceProfileIndex = (half)(rt0.a * 255.0h + 0.5h);
                SpecOcclusion = 0;
            }
            else
            {
                SubsurfaceProfileIndex = 0;
                SpecOcclusion = rt0.a;
            }
        }

        Mask = rt1.a;
		Specular = rt2.g;
		Roughness = rt2.b;
        AO = rt2.a;

        MotionVector.xy = (half2)DecodeMotionVector(rt3.rg);
        Opacity = rt3.a;

        // Mirror of the EncodeGBuffer Toon channel reuse.
        if (IsToon())
        {
            RampIndex = rt0.a;
            RimIntensity = rt2.r;
            SpecStep = rt2.g;
            Metallicity = 0;
            Specular = 0;
            Roughness = 1;
            SubsurfaceProfileIndex = 0;
            SpecOcclusion = 0;
        }
    }


};

#endif//_MobileBasePassPS_H_
