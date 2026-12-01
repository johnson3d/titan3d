// NTC 解码探针 (compute).
//
// 目的: 在真机上把 "ByteAddressBuffer 里的 .ntc -> BC4 解码 -> 金字塔双线性 -> 三层 MLP -> 颜色"
// 这条链路跑通, 并把中间结果写进一个 RWByteAddressBuffer, 由 C# 侧读回来和 CPU 参考解码逐元素比对.
// 所以它同时是一份可判定的正确性测试, 不是一个好看的演示.
//
// 分块: 一个 group = 一行 32 个像素 = 两个 16 像素的 wave tile.
//   引擎的 SetDrawcallDispatch(w,h,1) 会按 DispatchArg 向上取整成组数, 所以对 w x h 的输出
//   一共 Roundup(w,32) * h 个组, 每组内部的 32 个线程恰好覆盖 32 个像素, 只有 w 不是 32 的倍数时
//   最后一列有浪费(那些线程的像素越界, 夹到边缘参与计算, 但不写输出).
//
// v2 的多通道: 解码结果有 NTC_OUT_CH 个通道(一套材质 RGB+N+mask...), 而屏幕只能给 3 个.
// ChannelBase 选择显示哪 3 个, 其余通道只进校验缓冲, 由 C# 侧与 CPU 参考逐元素比对.
// 校验缓冲写全部通道, 所以即使屏幕上只看 RGB, N+B 与全部 mask 的数值正确性依然被覆盖.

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
    uint ChannelBase;   // 显示哪 3 个通道(NTC 输出通道的下标), 例如 RGB=0, N=3, MASK01=6
    uint NtcPad0;
    uint NtcPad1;
};

VK_IMAGE(rgba8_unorm)
RWTexture2D<float4> Output;     // u0 左半 = NTC 解码, 右半 = 硬件采样上游
RWByteAddressBuffer Verify;     // 前段 = 32 x K_PAD 的 latent half, 之后 = 32 x OUT_PAD 的 float 输出

groupshared NTC_STORAGE_T gNtcTileA0[NTC_TILE_ELEMS];
groupshared NTC_STORAGE_T gNtcTileA1[NTC_TILE_ELEMS];
groupshared NTC_STORAGE_T gNtcTileT0[NTC_TILE_ELEMS];
groupshared NTC_STORAGE_T gNtcTileT1[NTC_TILE_ELEMS];

// 校验缓冲的段布局(与 NtcProbeNode.cs 保持一致)
#define NTC_VERIFY_LATENT_OFFSET    0
#define NTC_VERIFY_LATENT_BYTES     (32 * NTC_K_PAD * 2)
#define NTC_VERIFY_OUT_OFFSET       (NTC_VERIFY_LATENT_BYTES)
#define NTC_VERIFY_OUT_BYTES        (32 * NTC_OUT_PAD * 4)
#define NTC_VERIFY_BYTES            (NTC_VERIFY_OUT_OFFSET + NTC_VERIFY_OUT_BYTES)

// 这里**不要**写 SM=6_10。wave(Tensor Core) 后端确实要 6.10, 但它由 NtcCommon.cginc 的
// NTC_WAVE_BACKEND 守卫按 __SHADER_TARGET_MINOR 自己判, SM 不够时那一整段根本不参与编译;
// 而 6.10 的 PSO 只有进程先绑上 preview Agility SDK 才建得出来(cfg.EnableLinearAlgebra=true,
// 还要开发者模式 + 3rd/native/dx12sdk 部署到位), 否则 D3D12 直接对 CS 回 E_INVALIDARG,
// 引擎那侧是 ASSERT —— Debug 构建会弹断言框把主线程连同整个编辑器卡死。
// 所以目标 profile 跟随引擎全局 cfg.ShaderModelMajor/Minor(默认 6.6): hidden=64 配置走标量
// 后端, 本来就用不上 6.10; 以后真要跑 wave matmul 时再全局提 SM, 而不是在这个文件里单方面
// 抬高整个节点的运行门槛.
/**Meta Begin:(CS_NtcProbeMain)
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

    // ---- 1. BC4 解码 + 金字塔双线性(必须在网络之前, 这是 NTC 与 BC 的本质差别) ----
    NTC_STORAGE_T latent[NTC_K_PAD];
    NtcSampleLatent(NtcFile, meta, uv, latent);

    float outc[NTC_OUT_PAD];
#if NTC_WAVE_BACKEND
    uint tile = Lane >> 4;                  // 0 或 1: 本 lane 属于哪个 16 像素 tile
    uint row = Lane & (NTC_TILE - 1);
    uint rowOfs = row * NTC_K_PAD;
    if (tile == 0)
    {
        [unroll]
        for (uint k0 = 0; k0 < NTC_K_PAD; k0++)
            gNtcTileA0[rowOfs + k0] = latent[k0];
    }
    else
    {
        [unroll]
        for (uint k1 = 0; k1 < NTC_K_PAD; k1++)
            gNtcTileA1[rowOfs + k1] = latent[k1];
    }
    GroupMemoryBarrierWithGroupSync();

    // ---- 2. 两个 tile 串行过三层 MLP (wave 只有一个, 不能并行) ----
    NtcMlpWave(NtcFile, meta, gNtcTileA0, gNtcTileT0, Lane);
    NtcMlpWave(NtcFile, meta, gNtcTileA1, gNtcTileT1, Lane);

    [unroll]
    for (uint wc = 0; wc < NTC_OUT_PAD; wc++)
    {
        float v = tile == 0 ? (float)gNtcTileT0[rowOfs + wc] : (float)gNtcTileT1[rowOfs + wc];
        outc[wc] = 1.0f / (1.0f + exp(-v));
    }
#else
    // 没有 SM6.10 / hidden > 16 时的路径: 同一份函数库的标量后端.
    // hidden=64 的配置(质量最优)只能走这里 —— CV 的 wave matmul 上限是 16x16x16.
    NtcMlpForwardThread(NtcFile, meta, latent, outc);
#endif

    // ---- 3. 写回校验缓冲(只让 (0,0) 组写, 保持确定性) ----
    if (gx == 0 && gy == 0)
    {
        [unroll]
        for (uint vc = 0; vc < NTC_K_PAD; vc += 2)
        {
            uint lo = f32tof16((float)latent[vc]);
            uint hi = NTC_K_PAD > 1 ? f32tof16((float)latent[vc + 1]) : 0u;
            Verify.Store(NTC_VERIFY_LATENT_OFFSET + Lane * NTC_K_PAD * 2 + vc * 2, lo | (hi << 16));
        }

        uint outOfs = NTC_VERIFY_OUT_OFFSET + Lane * NTC_OUT_PAD * 4;
        [unroll]
        for (uint oc = 0; oc < NTC_OUT_PAD; oc++)
            Verify.Store(outOfs + oc * 4, asuint(outc[oc]));
    }

    // ---- 4. 显示: 有对照 srv 时左半 NTC / 右半硬件采样, 没有就整张都是 NTC ----
    // 两边本来就同在 sRGB 编码域, 不能做任何 gamma 转换:
    //   - NTC 的结果由训练脚本 load_texture 直接 /255 得到, 没有 linear 化;
    //   - 对照 .srv 是 UNORM 而不是 *_SRGB, 硬件采样不解码, 返回的也是 sRGB 编码值
    //     (引擎所有 albedo 采样点都写成 sRGB2Linear(SampleLevel(...)), 就是这个约定).
    uint outW, outH;
    Output.GetDimensions(outW, outH);

    if (px < outW && py < outH)
    {
        float3 color = float3(0.0f, 0.0f, 0.0f);
        [unroll]
        for (uint d = 0; d < 3; d++)
        {
            uint ch = ChannelBase + d;
            if (ch < NTC_OUT_CH)
                color[d] = outc[ch];
        }
        if (HasRef != 0 && px >= (outW >> 1))
            color = RefTex.SampleLevel(Samp_LinearClamp, uv, 0).rgb;
        Output[uint2(px, py)] = float4(color, 1.0f);
    }
}

#endif // __NTC_PROBE_H__
