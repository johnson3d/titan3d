#ifndef	_REALTIME_VT_H_
#define _REALTIME_VT_H_

// RVT 时代遗留：槽表间接寻址。统一 SVT 走页表 (SvtCommon.cginc)，
// 这里只保留 plain Texture2D 的采样壳，供未开 SVT 的地形路径复用。
float4 SampleLevelRVT(SamplerState samp, Texture2D texture1, float2 uv, uint uniqueTextureId, uint mipLevel)
{
    return texture1.SampleLevel(samp, uv.xy, mipLevel);
}

#endif//_REALTIME_VT_H_
