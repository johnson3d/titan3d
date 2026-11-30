#ifndef	_GobalDefine_shadderinc_
#define _GobalDefine_shadderinc_

//RHI_TYPE
#define RHI_DX11 1
#define RHI_DX12 2
#define RHI_GL 3
#define RHI_MTL 4
#define RHI_VK 5

//ShaderStage: 具体值由 HLSLCompiler.cs 按 EShaderType 注入 (见 ShaderStage 宏), 配套的
// EShaderType_SDT_XXX 常量由 @engine_preprocessors.cginc 从 C# 的 EShaderType 导出,
// shader 里统一写 #if ShaderStage == EShaderType_SDT_PixelShader.
// 不要再手写 ShaderStage_VS/PS/CS 常量: 它们与 EShaderType 的位标志 (1/2/4/8/16/32) 不是同一套值.

//MTL_NORMAL_MODE
#define MTL_NORMAL 1
#define MTL_NORMALMAP 2
#define MTL_NORMALMAP_RGB 3
#define MTL_NORMALNONE 4

#define Combine3(a,b,c) a##b##c
#define Combine2(a,b) Combine3(a,b,)

#define DX_AUTOBIND 
#define DX_BIND_B(n) : register(b##n)
#define DX_BIND_T(n) : register(t##n)
#define DX_BIND_S(s) : register(s##n)
#define DX_BIND_U(n) : register(u##n)

#if RHI_TYPE == RHI_DX11
	#define VK_BIND(n) 
	#define VK_LOCATION(n) 
	#define VK_OFFSET(n) 
	#define VK_IMAGE(n)
#elif RHI_TYPE == RHI_DX12
	#define VK_BIND(n) 
	#define VK_LOCATION(n) 
	#define VK_OFFSET(n) 
	#define VK_IMAGE(n)
#else
	#define VK_BIND(n) [[vk::binding(n)]]
	#define VK_LOCATION(n) [[vk::location(n)]]
	#define VK_OFFSET(n) [[vk::offset(n)]]
	#define VK_IMAGE(n) [[vk::image_format(#n)]]
#endif

#include "@engine_preprocessors.cginc"

void PS_INPUT::Set_vTangent(float3 v)
{
#if USE_PS_Tangent == 1
    vTangent.xyz = v;
#endif
}

void PS_INPUT::Set_vSpecialDataX(uint v)
{
#if USE_PS_SpecialData == 1
    vSpecialData.x = v;
#endif
}

void PS_INPUT::Set_vSpecialDataY(uint v)
{
#if USE_PS_SpecialData == 1
    vSpecialData.y = v;
#endif
}

void PS_INPUT::Set_vSpecialDataZ(uint v)
{
#if USE_PS_SpecialData == 1
    vSpecialData.z = v;
#endif
}

void PS_INPUT::Set_vSpecialDataW(uint v)
{
#if USE_PS_SpecialData == 1
    vSpecialData.w = v;
#endif
}

float3 PS_INPUT::Get_ScreenViewVector()
{
#if USE_PS_Custom0 == 1
    return psCustomUV0.xyz;
#else
    return float3(0,0,0);
#endif
}

// Works around bug in the spirv for the missing implementation of the and() and or() intrinsics.
bool  and_internal(bool  a, bool  b) { return bool(a && b); }
bool2 and_internal(bool2 a, bool2 b) { return bool2(a.x && b.x, a.y && b.y); }
bool3 and_internal(bool3 a, bool3 b) { return bool3(a.x && b.x, a.y && b.y, a.z && b.z); }
bool4 and_internal(bool4 a, bool4 b) { return bool4(a.x && b.x, a.y && b.y, a.z && b.z, a.w && b.w); }

bool  or_internal(bool  a, bool  b) { return bool(a || b); }
bool2 or_internal(bool2 a, bool2 b) { return bool2(a.x || b.x, a.y || b.y); }
bool3 or_internal(bool3 a, bool3 b) { return bool3(a.x || b.x, a.y || b.y, a.z || b.z); }
bool4 or_internal(bool4 a, bool4 b) { return bool4(a.x || b.x, a.y || b.y, a.z || b.z, a.w || b.w); }

#define and(a, b) and_internal(a, b)
#define or(a, b) or_internal(a, b)

//#define half min16float
//#define half2 min16float2
//#define half3 min16float3
//#define half4 min16float4

void SetIndirectDispatchArg(RWByteAddressBuffer buffer, int offset, uint3 dispatchArg, uint drawId)
{
	buffer.Store(offset + 0 * 4, dispatchArg.x);//dispatchx
	buffer.Store(offset + 1 * 4, dispatchArg.y);//dispatchy
	buffer.Store(offset + 2 * 4, dispatchArg.z);//dispatchz
}

void SetIndirectDrawIndexArg(RWByteAddressBuffer buffer, int offset, 
	uint IndexCountPerInstance, uint InstanceCount, uint StartIndexLocation, 
	uint BaseVertexLocation, uint StartInstanceLocation, uint drawId)
{
	buffer.Store(offset + 0 * 4, IndexCountPerInstance);
	buffer.Store(offset + 1 * 4, InstanceCount);
	buffer.Store(offset + 2 * 4, StartIndexLocation);
	buffer.Store(offset + 3 * 4, BaseVertexLocation);
	buffer.Store(offset + 4 * 4, StartInstanceLocation);
}

void InterlockedAddFloat(RWByteAddressBuffer buf, uint addr, float value)
{
    uint i_val = asuint(value);
    uint tmp0 = 0;
    uint tmp1;
    while (true)
    {
        buf.InterlockedCompareExchange(addr, tmp0, i_val, tmp1);
        if (tmp1 == tmp0)
            break;
        tmp0 = tmp1;
        i_val = asuint(value + asfloat(tmp1));
    }
}

#endif