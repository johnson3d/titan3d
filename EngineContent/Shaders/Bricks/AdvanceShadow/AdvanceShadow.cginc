#ifndef _AdvanceShadow_cginc_
#define _AdvanceShadow_cginc_
#include "../../Inc/GlobalDefine.cginc"
#include "../../CBuffer/VarBase_PerCamera.cginc"
#include "../../Inc/GpuSceneCommon.cginc"

Texture2DArray GShadowMapArray DX_AUTOBIND;
SamplerState Samp_GShadowMapArray DX_AUTOBIND;

// Virtual → physical page table (indexed by virtual page index)
StructuredBuffer<FVSMPageTableEntry> VSMPageTable DX_AUTOBIND;

// Per-clipmap-page data: VP matrix + near/far (indexed by local page index within clipmap)
StructuredBuffer<FVSMClipmapPageData> ClipmapPageBuffer DX_AUTOBIND;

cbuffer cbAdvanceShadow DX_AUTOBIND
{
    float EsmConstant;
    float MaxExp;
    float GaussSigma;
    int PoolDimPages;

    int ClipmapPageResolution;
    int ClipmapLevelCount;
    float ClipmapBaseHalfExtent;
    int ClipmapPagesPerDim;

    int ClipmapVirtualPageOffset;
    float3 ClipmapCenter; // snapped center in light-view space (XY)

    int UseESM;
    int PcfRadius;        // PCF kernel half-size: 1=3x3, 2=5x5, 3=7x7, etc.
    float PcfDepthBias;   // depth bias for shadow comparison
    int LocalLightShadowValid;

    // 1 = clipmap pages were actually rendered this frame.
    // 0 = AdvShadow node skipped rendering (disabled / no dirty pages):
    //     page table & depth array are stale, receivers must be treated as lit
    //     (stale pages contain uninitialized depth 0 -> would be full shadow).
    int ClipmapValid;
    int3 _cbPad0;

    // World-to-light-view rotation matrix (3x3 stored as 3 float4 rows, w unused)
    float4 WorldToLightViewRow0; // right axis
    float4 WorldToLightViewRow1; // up axis
    float4 WorldToLightViewRow2; // forward (light dir) axis
};

// ---- Clipmap shadow lookup ----

// Transform world position to light-view space using the rotation matrix in cbuffer
float3 WorldToLightView(float3 worldPos)
{
    float3 result;
    result.x = dot(worldPos, WorldToLightViewRow0.xyz);
    result.y = dot(worldPos, WorldToLightViewRow1.xyz);
    result.z = dot(worldPos, WorldToLightViewRow2.xyz);
    return result;
}

// Determine clipmap level from light-view space XY distance to clipmap center.
// Returns -1 if outside all levels.
int GetClipmapLevel(float2 lightViewXY)
{
    float2 rel = lightViewXY - ClipmapCenter.xy;
    for (int lv = 0; lv < ClipmapLevelCount; lv++)
    {
        float halfExt = ClipmapBaseHalfExtent * (float)(1 << lv);
        if (abs(rel.x) <= halfExt && abs(rel.y) <= halfExt)
            return lv;
    }
    return -1;
}

//https://blog.csdn.net/Jaihk662/article/details/127259797
float GetESMValue(float sampleDepth, float near, float far)
{
    float linearDepth = LinearFromDepth(sampleDepth, near, far);
    
    float safeC = 1.0f;
    float safeInput = min(EsmConstant * safeC * linearDepth, MaxExp);
    float esmValue = exp(safeInput);
    
    return esmValue;
}

// ---- Point light shadow lookup (6-face cube packed into shared VSM page pool) ----
// Returns shadow attenuation (0=full shadow, 1=lit).
float GetPointLightShadow(float3 worldPos, float3 worldNormal, FPointLight light)
{
    if (LocalLightShadowValid == 0)
        return 1.0f;

    int virtualBase = (int)(light.ShadowInfo.x + 0.5f);
    if (virtualBase < 0)
        return 1.0f;

    float3 toReceiver = worldPos - light.PositionAndRadius.xyz;
    float distSq = dot(toReceiver, toReceiver);
    float zNear = light.ShadowInfo.y;
    float zFar = light.ShadowInfo.z;
    if (distSq <= zNear * zNear || distSq >= zFar * zFar)
        return 1.0f;

    // Normal-offset bias scaled by cube-face texel size at this distance to prevent self-shadowing on curved pipes/walls
    float dist = sqrt(distSq);
    float texelWorld = (2.0f * dist) / (float)max(ClipmapPageResolution, 1);
    float3 lightDir = toReceiver / dist;
    float sinTheta = sqrt(saturate(1.0f - pow(dot(worldNormal, -lightDir), 2.0f)));
    float3 biasedPos = worldPos + worldNormal * (texelWorld * (0.75f + 1.0f * sinTheta));
    toReceiver = biasedPos - light.PositionAndRadius.xyz;

    float3 absD = abs(toReceiver);
    int faceIdx;
    float majorAxis;
    float2 sc;
    if (absD.x >= absD.y && absD.x >= absD.z)
    {
        faceIdx = (toReceiver.x >= 0.0f) ? 0 : 1;
        majorAxis = absD.x;
        sc = (toReceiver.x >= 0.0f) ? float2(-toReceiver.z, toReceiver.y) : float2(toReceiver.z, toReceiver.y);
    }
    else if (absD.y >= absD.x && absD.y >= absD.z)
    {
        faceIdx = (toReceiver.y >= 0.0f) ? 2 : 3;
        majorAxis = absD.y;
        sc = (toReceiver.y >= 0.0f) ? float2(toReceiver.x, -toReceiver.z) : float2(toReceiver.x, toReceiver.z);
    }
    else
    {
        faceIdx = (toReceiver.z >= 0.0f) ? 4 : 5;
        majorAxis = absD.z;
        sc = (toReceiver.z >= 0.0f) ? float2(toReceiver.x, toReceiver.y) : float2(-toReceiver.x, toReceiver.y);
    }

    FVSMPageTableEntry pageEntry = VSMPageTable[virtualBase + faceIdx];
    if (pageEntry.PhysicalPageCoord.x < 0)
        return 1.0f;

    int sliceIndex = pageEntry.PhysicalPageCoord.y * PoolDimPages + pageEntry.PhysicalPageCoord.x;
    float2 ndcXY = sc / majorAxis;
    float2 shadowUV = float2(ndcXY.x * 0.5f + 0.5f, 0.5f - ndcXY.y * 0.5f);

    float depthRange = max(zFar - zNear, 1e-4f);
    float receiverNormDepth = saturate((majorAxis - zNear) / depthRange);
    float normBias = (light.ShadowInfo.w + texelWorld * 0.5f) / depthRange;
    float texelSize = 1.0f / (float)max(ClipmapPageResolution, 1);
    float margin = texelSize * 0.5f;

    float shadow = 0.0f;
    float sampleCount = 0.0f;
    int r = clamp(PcfRadius, 1, 3);
    [unroll]
    for (int oy = -1; oy <= 1; oy++)
    {
        [unroll]
        for (int ox = -1; ox <= 1; ox++)
        {
            float2 offsetUV = clamp(shadowUV + float2(ox, oy) * (texelSize * (float)r * 0.5f), margin, 1.0f - margin);
            float sampleNormDepth = GShadowMapArray.SampleLevel(Samp_GShadowMapArray, float3(offsetUV, sliceIndex), 0).r;
            shadow += ((receiverNormDepth - normBias) <= sampleNormDepth) ? 1.0f : 0.0f;
            sampleCount += 1.0f;
        }
    }
    return shadow / max(sampleCount, 1.0f);
}

// ---- Clipmap shadow lookup (directional light) ----

// Returns shadow attenuation (0=full shadow, 1=lit).
float GetClipmapShadow(float3 worldPos)
{
    // Pages not rendered this frame: stale page table/depth would read as full shadow.
    if (ClipmapValid == 0)
        return 1.0f;

    // Transform world position to light-view space for page selection
    float3 posLV = WorldToLightView(worldPos);

    int level = GetClipmapLevel(posLV.xy);
    if (level < 0)
        return 1.0f;

    // Determine page coordinates within this level from light-view XY
    float halfExt = ClipmapBaseHalfExtent * (float)(1 << level);
    float2 rel = posLV.xy - ClipmapCenter.xy;
    float2 normalized = (rel + halfExt) / (halfExt * 2.0f);
    int2 pageCoord = clamp(int2(normalized * ClipmapPagesPerDim), int2(0, 0), int2(ClipmapPagesPerDim - 1, ClipmapPagesPerDim - 1));

    // Local page index (within clipmap, used for ClipmapPageBuffer)
    int pagesPerLevel = ClipmapPagesPerDim * ClipmapPagesPerDim;
    int localPageIndex = level * pagesPerLevel + pageCoord.y * ClipmapPagesPerDim + pageCoord.x;

    // Virtual page index (global, used for VSMPageTable)
    int virtualPageIndex = localPageIndex + ClipmapVirtualPageOffset;

    // Look up physical page from the page table
    FVSMPageTableEntry pageEntry = VSMPageTable[virtualPageIndex];
    if (pageEntry.PhysicalPageCoord.x < 0)
        return 1.0f;

    // Physical array slice index
    int sliceIndex = pageEntry.PhysicalPageCoord.y * PoolDimPages + pageEntry.PhysicalPageCoord.x;

    // Fetch per-page VP matrix and near/far from ClipmapPageBuffer
    FVSMClipmapPageData pageData = ClipmapPageBuffer[localPageIndex];

    // Skip pages with no valid camera data (no casters were gathered)
    if (pageData.ZFar <= 0.0f)
        return 1.0f;

    // Transform receiver to this page's clip space using the camera VP
    float4 clipPos = mul(float4(worldPos, 1.0f), pageData.ViewProj);
    clipPos.xyz /= clipPos.w;

    // NDC to [0,1] UV
    float2 shadowUV = clipPos.xy * 0.5f + 0.5f;
    shadowUV.y = 1.0f - shadowUV.y;
    float receiverDepth = clipPos.z;

    // Clamp UV to valid range (page selection guarantees we're close to [0,1],
    // small overshoot from axis alignment tolerance is handled by clamping)
    shadowUV = saturate(shadowUV);
    receiverDepth = saturate(receiverDepth);

    // Sample shadow map from the physical page using VP-projected UV
    float occluderDepth = GShadowMapArray.SampleLevel(Samp_GShadowMapArray, float3(shadowUV, sliceIndex), 0).r;

    if (UseESM)
    {
        receiverDepth = max(receiverDepth - 0.003f, 0.0f);
        float esmValue = GetESMValue(receiverDepth, pageData.ZNear, pageData.ZFar);
        return saturate(occluderDepth / esmValue);
    }
    else
    {
        // PCF soft shadow with configurable kernel size.
        // Skip samples that would fall outside [0,1] UV to avoid
        // bleeding across page boundaries in the texture array.
        float texelSize = 1.0f / (float)ClipmapPageResolution;
        float shadow = 0.0f;
        int r = min(PcfRadius, 7);
        float sampleCount = 0.0f;
        float margin = texelSize * 0.5f;

        // Convert world-space bias (PcfDepthBias) to NDC-space for this page
        float depthRange = pageData.ZFar - pageData.ZNear;
        float ndcBias = depthRange > 0.0f ? PcfDepthBias / depthRange : 0.0f;

        for (int oy = -r; oy <= r; oy++)
        {
            for (int ox = -r; ox <= r; ox++)
            {
                float2 offsetUV = shadowUV + float2(ox, oy) * texelSize;
                if (offsetUV.x < margin || offsetUV.x > 1.0f - margin ||
                    offsetUV.y < margin || offsetUV.y > 1.0f - margin)
                    continue;
                float sampleDepth = GShadowMapArray.SampleLevel(Samp_GShadowMapArray, float3(offsetUV, sliceIndex), 0).r;
#if USE_INVERSE_Z == 1
                shadow += (receiverDepth + ndcBias) >= sampleDepth ? 1.0f : 0.0f;
#else
                shadow += (receiverDepth - ndcBias) <= sampleDepth ? 1.0f : 0.0f;
#endif
                sampleCount += 1.0f;
            }
        }
        return sampleCount > 0.0f ? shadow / sampleCount : 1.0f;
    }
}

#endif//_AdvanceShadow_cginc_
