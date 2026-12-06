#ifndef _TOON_SHADING_H_
#define _TOON_SHADING_H_

// Cel / anime shading model, used by EShadingMode_Toon inside the deferred dir-lighting pass.
//
// IMPORTANT: this include is NOT gated by any permutation. ShadingMode is a runtime
// G-Buffer value, so the Toon branch must always be compiled, otherwise a material
// that switched to Toon would be decoded with the PBR semantics of the shader.
// ENV_NPR_RAMP_MODE only selects HOW the ramp is evaluated (analytic vs. texture),
// both paths always produce the same semantic result.

#include "../../Inc/GlobalDefine.cginc"

cbuffer cbNPR DX_AUTOBIND
{
    int   NPR_RampCount;      // number of ramp rows stacked vertically in GNPRampMap
    float NPR_RampShadowStep; // analytic ramp: dark -> mid transition (on NoL)
    float NPR_RampMidStep;    // analytic ramp: mid -> lit transition (on NoL)
    float NPR_RampSoftness;   // analytic ramp: transition width
};

#if ENV_NPR_RAMP_MODE == 1
// Atlas layout: x = NoL (0..1), y = ramp row, rows stacked top-down.
Texture2D GNPRRampMap DX_AUTOBIND;
SamplerState Samp_GNPRRampMap DX_AUTOBIND;
#endif

// Analytic three-tone ramp: 0 / 0.5 / 1.
half ToonRampAnalytic(half NoL)
{
    half soft = max((half)NPR_RampSoftness, 0.001h);
    half shadowStep = (half)NPR_RampShadowStep;
    half midStep = max((half)NPR_RampMidStep, shadowStep);

    half darkToMid = smoothstep(shadowStep - soft, shadowStep + soft, NoL);
    half midToLit = smoothstep(midStep - soft, midStep + soft, NoL);
    return saturate(darkToMid * 0.5h + midToLit * 0.5h);
}

// Ramp value in [0,1] used to scale the diffuse lobe.
// RampIndex comes from the G-Buffer (rt0.a) and lets one material pick a ramp row.
half ToonRampSample(half NoL, half RampIndex)
{
#if ENV_NPR_RAMP_MODE == 1
    half count = (half)max(NPR_RampCount, 1);
    half row = saturate(RampIndex) * count;
    float2 uv = float2(saturate(NoL), (float)(row + 0.5h) / (float)count);
    return (half)GNPRRampMap.SampleLevel(Samp_GNPRRampMap, uv, 0).r;
#else
    return ToonRampAnalytic(NoL);
#endif
}

// Hard cel specular: a step on NoH, never on the back side of the terminator.
half ToonSpecularTerm(half NoH, half NoLsigned, half SpecStep)
{
    half soft = max((half)NPR_RampSoftness, 0.001h);
    half stepValue = smoothstep(SpecStep - soft, SpecStep + soft, NoH);
    return stepValue * step(0.0h, NoLsigned);
}

// Fresnel rim light, kept on the lit hemisphere.
half ToonRimTerm(half3 N, half3 V, half NoLsigned, half RimIntensity)
{
    half fresnel = 1.0h - saturate(dot(N, V));
    half rim = pow(saturate(fresnel), 3.0h) * RimIntensity;
    return rim * smoothstep(-0.1h, 0.3h, NoLsigned);
}

#endif //_TOON_SHADING_H_
