// NTC 解码探针 (compute).
//
// 目的: 在真机上把 "ByteAddressBuffer 里的 .ntc -> latent 双线性 -> 三层 MLP(Tensor Core) -> 颜色"
// 这条链路跑通, 并把中间结果写进一个 RWByteAddressBuffer, 由 C# 侧读回来和 CPU 参考解码逐元素比对.
// 所以它同时是一份可判定的正确性测试, 不是一个好看的演示.
//
// 分块: 一个 group = 一行 32 个像素 = 两个 16 像素的 wave tile.
//   引擎的 SetDrawcallDispatch(w,h,1) 会按 DispatchArg 向上取整成组数, 所以对 w x h 的输出
//   一共 Roundup(w,32) * h 个组, 每组内部的 32 个线程恰好覆盖 32 个像素, 只有 w 不是 32 的倍数时
//   最后一列有浪费(那些线程的像素越界, 夹到边缘参与计算, 但不写输出).
//
// 三个 tile 缓冲交替使用: A 是 "行 = 像素" 的 latent / 隐藏层结果, T 是累加器落地的中转,
// 因为累加器布局与 A 布局不同, 每层都要经 groupshared 往返一次.

#ifndef __NTC_PROBE_H__
#define __NTC_PROBE_H__

#include "NtcCommon.cginc"

ByteAddressBuffer NtcFile;      // t0 整个 .ntc 文件原样
Texture2D<float4> RefTex;       // t1 可选的对照 .srv, 只有 HasRef=1 时才会被采样
SamplerState Samp_LinearClamp;

// HasRef = 0: 整张输出都是 NTC 解码结果;
// HasRef = 1: 左半解码, 右半硬件采样 RefTex (同域直比, 不做 gamma 转换).
// 未绑定时 D3D 读回 0, 语义正好退化成 "没有对照 srv", 不会崩.
cbuffer cbNtcProbe DX_AUTOBIND
{
    uint HasRef;
    uint NtcPad0;
    uint NtcPad1;
    uint NtcPad2;
};

VK_IMAGE(rgba8_unorm)
RWTexture2D<float4> Output;     // u0 左半 = NTC 解码, 右半 = 硬件采样上游
RWByteAddressBuffer Verify;     // u1 前 1024B = 32x16 latent, 之后 512B = 32 x float4 RGB

groupshared NTC_STORAGE_T gNtcTileA0[NTC_TILE_ELEMS];
groupshared NTC_STORAGE_T gNtcTileA1[NTC_TILE_ELEMS];
groupshared NTC_STORAGE_T gNtcTileT0[NTC_TILE_ELEMS];
groupshared NTC_STORAGE_T gNtcTileT1[NTC_TILE_ELEMS];

// 校验缓冲的段布局(与 NtcProbeNode.cs 保持一致)
#define NTC_VERIFY_LATENT_OFFSET    0
#define NTC_VERIFY_LATENT_BYTES     (32 * NTC_K * 2)    // 1024
#define NTC_VERIFY_RGB_OFFSET       (NTC_VERIFY_LATENT_BYTES)
#define NTC_VERIFY_RGB_BYTES        (32 * 16)           // 1024..1536, 每像素 float4
#define NTC_VERIFY_BYTES            (NTC_VERIFY_RGB_OFFSET + NTC_VERIFY_RGB_BYTES)

/**Meta Begin:(CS_NtcProbeMain)
SM=6_10
OPT=O3
Meta End:(CS_NtcProbeMain)**/
[numthreads(DispatchX, DispatchY, DispatchZ)]
void CS_NtcProbeMain(uint3 Dtid : SV_DispatchThreadID, uint Lane : SV_GroupIndex)
{
    FNtcMeta meta = NtcLoadMeta(NtcFile);

    // 组索引. wave 作用域的算子要求组内控制流一致, 所以一切守卫都只能用组索引,
    // 不能直接拿 Dtid.x 去判(那是线程索引, 在同一 wave 内会分叉).
    uint gx = Dtid.x / DispatchX;
    uint gy = Dtid.y / DispatchY;
    uint px = gx * DispatchX + Lane;
    uint py = gy;

    // 越界像素夹到边缘: 保证整组都走同一条路径, 只是越界的那几个不写输出
    uint cx = min(px, meta.TexW - 1);
    uint cy = min(py, meta.TexH - 1);
    float2 uv = (float2(cx, cy) + 0.5f) / float2((float)meta.TexW, (float)meta.TexH);

    // ---- 1. latent 双线性(必须在网络之前, 这是 NTC 与 BC 的本质差别) ----
    NTC_STORAGE_T latent[NTC_K];
    NtcSampleLatent(NtcFile, meta, uv, latent);

    uint tile = Lane >> 4;                  // 0 或 1: 本 lane 属于哪个 16 像素 tile
    uint row = Lane & (NTC_TILE - 1);
    uint rowOfs = row * NTC_K;
    if (tile == 0)
    {
        [unroll]
        for (uint k0 = 0; k0 < NTC_K; k0++)
            gNtcTileA0[rowOfs + k0] = latent[k0];
    }
    else
    {
        [unroll]
        for (uint k1 = 0; k1 < NTC_K; k1++)
            gNtcTileA1[rowOfs + k1] = latent[k1];
    }
    GroupMemoryBarrierWithGroupSync();

    // ---- 2. 两个 tile 串行过三层 MLP (wave 只有一个, 不能并行) ----
#if NTC_WAVE_BACKEND
    NtcMlpWave(NtcFile, meta, gNtcTileA0, gNtcTileT0, Lane);
    NtcMlpWave(NtcFile, meta, gNtcTileA1, gNtcTileT1, Lane);

    float3 ntcRgb;
    if (tile == 0)
        ntcRgb = float3(gNtcTileT0[rowOfs + 0], gNtcTileT0[rowOfs + 1], gNtcTileT0[rowOfs + 2]);
    else
        ntcRgb = float3(gNtcTileT1[rowOfs + 0], gNtcTileT1[rowOfs + 1], gNtcTileT1[rowOfs + 2]);
    ntcRgb = NtcSigmoid3(ntcRgb);
#else
    // 没有 SM6.10 时的兜底: 同一份函数库的标量后端, 数值上等价但慢.
    // 这个分支在本仓库正常情况下不会命中(EnableLinearAlgebra 已开), 保留是为了让
    // 这个 cginc 在低端设备上仍然能编译通过.
    float3 ntcRgb = NtcMlpForwardThread(NtcFile, meta, latent);
#endif

    // ---- 3. 写回校验缓冲(只让 (0,0) 组写, 保持确定性) ----
    if (gx == 0 && gy == 0)
    {
        [unroll]
        for (uint vc = 0; vc < NTC_K; vc += 2)
        {
            uint lo = f32tof16((float)latent[vc]);
            uint hi = f32tof16((float)latent[vc + 1]);
            Verify.Store(NTC_VERIFY_LATENT_OFFSET + Lane * NTC_K * 2 + vc * 2, lo | (hi << 16));
        }

        uint rgbOfs = NTC_VERIFY_RGB_OFFSET + Lane * 16;
        Verify.Store(rgbOfs + 0, asuint(ntcRgb.x));
        Verify.Store(rgbOfs + 4, asuint(ntcRgb.y));
        Verify.Store(rgbOfs + 8, asuint(ntcRgb.z));
        Verify.Store(rgbOfs + 12, asuint(0.0f));
    }

    // ---- 4. 显示: 有对照 srv 时左半 NTC / 右半硬件采样, 没有就整张都是 NTC ----
    // 两边本来就同在 sRGB 编码域, 不能做任何 gamma 转换:
    //   - NTC 的结果由训练脚本 load_target 直接 /255 得到, 没有 linear 化;
    //   - 对照 .srv 是 UNORM 而不是 *_SRGB, 硬件采样不解码, 返回的也是 sRGB 编码值
    //     (引擎所有 albedo 采样点都写成 sRGB2Linear(SampleLevel(...)), 就是这个约定).
    // 早先这里套了一次 Linear2sRGB, 等于多编码一遍, 暗部会被抬亮一档 (实测 B 通道 52 -> 124,
    // 正是该曲线的 output), 而左半的 52 与 target 逐值相同, 所以错的是右半.
    uint outW, outH;
    Output.GetDimensions(outW, outH);

    if (px < outW && py < outH)
    {
        float3 color = ntcRgb;
        if (HasRef != 0 && px >= (outW >> 1))
            color = RefTex.SampleLevel(Samp_LinearClamp, uv, 0).rgb;
        Output[uint2(px, py)] = float4(color, 1.0f);
    }
}

#endif // __NTC_PROBE_H__