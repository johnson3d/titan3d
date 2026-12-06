#ifndef _OUTLINE_H_
#define _OUTLINE_H_

// Screen-space outline (NPR). Runs on the final color buffer, so it is agnostic to
// whether the upstream geometry was deferred or forward.
//
// Edge sources:
//   - depth  (silhouette against the background / other objects)
//   - normal (crease between two Toon surfaces)
// Both are restricted to EShadingMode_Toon pixels when OutlineParams.OnlyToon != 0,
// so PBR geometry is never outlined by accident.

#include "../../Inc/GlobalDefine.cginc"
#include "../../Inc/VertexLayout.cginc"
#include "../../Inc/SystemEnumDefine.cginc"
#include "../../Inc/Math.cginc"
#include "../../Inc/PostEffectCommon.cginc"

#include "Material"
#include "MdfQueue"

Texture2D ColorBuffer DX_AUTOBIND;
SamplerState Samp_ColorBuffer DX_AUTOBIND;

Texture2D DepthBuffer DX_AUTOBIND;
SamplerState Samp_DepthBuffer DX_AUTOBIND;

// GBuffer MRT1 (normal, oct-encoded when USE_OCTAHEDRON_NORMAL) and MRT3 (RenderFlags).
Texture2D NormalBuffer DX_AUTOBIND;
SamplerState Samp_NormalBuffer DX_AUTOBIND;

Texture2D FlagBuffer DX_AUTOBIND;
SamplerState Samp_FlagBuffer DX_AUTOBIND;

struct FOutlineParams
{
    float4 Color;
    float  Thickness;
    float  DepthThreshold;
    float  NormalThreshold;
    int    OnlyToon;
};

cbuffer cbOutline DX_AUTOBIND
{
    FOutlineParams OutlineParams;
};

PS_INPUT VS_Main(VS_INPUT input1)
{
    VS_MODIFIER input = VS_INPUT_TO_VS_MODIFIER(input1);
    PS_INPUT output = (PS_INPUT)0;

    output.vPosition = float4(input.vPosition.xyz, 1.0f);
    output.vUV = input.vUV;

    output.psCustomUV0.xyz = CornerRays[input.vVertexID];

    return output;
}

struct PS_OUTPUT
{
    float4 RT0 : SV_Target0;
};

int OutlineGetShadingMode(float flagNormalized)
{
    int flags = (int)(flagNormalized * 1023.0f + 0.5f);
    return (flags & SHADINGMODE_BIT_MASK) >> SHADINGMODE_BIT_OFFSET;
}

PS_OUTPUT PS_Main(PS_INPUT input)
{
    PS_OUTPUT output = (PS_OUTPUT)0;

    float2 uv = input.vUV.xy;
    float2 texel = ViewportSizeAndRcp.zw * max(OutlineParams.Thickness, 1.0f);

    half4 color = (half4)ColorBuffer.SampleLevel(Samp_ColorBuffer, uv, 0);

    float depthC = DepthBuffer.SampleLevel(Samp_DepthBuffer, uv, 0).r;
    float linC = LinearFromDepth(depthC);
    half3 nC = DecodeNormalFromGBuffer((half4)NormalBuffer.SampleLevel(Samp_NormalBuffer, uv, 0));
    int modeC = OutlineGetShadingMode(FlagBuffer.SampleLevel(Samp_FlagBuffer, uv, 0).b);

    float2 taps[4] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1) };

    float edge = 0.0f;
    [unroll]
    for (int i = 0; i < 4; i++)
    {
        float2 uvN = uv + taps[i] * texel;

        float depthN = DepthBuffer.SampleLevel(Samp_DepthBuffer, uvN, 0).r;
        float linN = LinearFromDepth(depthN);
        int modeN = OutlineGetShadingMode(FlagBuffer.SampleLevel(Samp_FlagBuffer, uvN, 0).b);
        half3 nN = DecodeNormalFromGBuffer((half4)NormalBuffer.SampleLevel(Samp_NormalBuffer, uvN, 0));

        // The shallower of the two pixels owns the silhouette; outline it only when
        // that owner is a Toon surface.
        bool ownerIsToon = (modeC == EShadingMode_Toon) && (linC <= linN);
        ownerIsToon = ownerIsToon || ((modeN == EShadingMode_Toon) && (linN < linC));
        if (OutlineParams.OnlyToon != 0 && !ownerIsToon)
            continue;

        // Relative depth delta: the threshold behaves the same at any view distance.
        float delta = abs(linN - linC) / max(min(linC, linN), 1e-4f);
        if (delta > OutlineParams.DepthThreshold)
            edge = 1.0f;

        if (modeC == EShadingMode_Toon && modeN == EShadingMode_Toon)
        {
            if (dot(nC, nN) < OutlineParams.NormalThreshold)
                edge = 1.0f;
        }
    }

    output.RT0.rgb = lerp(color.rgb, (half3)OutlineParams.Color.rgb, (half)(edge * OutlineParams.Color.a));
    output.RT0.a = color.a;

    return output;
}

#endif//_OUTLINE_H_
