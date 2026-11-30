// NTC(神经纹理压缩) 解码函数库.
//
// 这个文件只有函数, 不声明任何资源: 谁 include 谁自己声明 ByteAddressBuffer 再传进来.
// 这样同一份解码逻辑既能被 compute 用(批量 tile 走 Tensor Core), 也能被 PS 用(逐 texel 标量),
// 将来材质里实时采样只需要 include 本文件 + 声明资源, 不用复制解码代码.
//
// 两个后端(签名与结果必须一致, 由 CPU 参考解码交叉校验):
//   NtcDecodeThread      逐 texel 标量, 任意 stage 可用, 也用于 PS 实时采样
//   NtcMlpWave           一个 wave 解 16 个像素, 走 dx::linalg 的 Wave 作用域 matmul(Tensor Core)
//
// NTC 的语义是"先在 latent 空间插值, 再过网络"—— 这与 BC 的"解码后硬件插值"相反,
// 所以 NtcSampleLatent 必须写在两个后端之前, 不能被硬件采样器替代.
//
// 格式定义见 Module/MachineLearning/NTC/ntc_format.py, 下面是它的 shader 侧镜像.

#ifndef __NTC_COMMON_H__
#define __NTC_COMMON_H__

#include "../Inc/GlobalDefine.cginc"
#include "../Inc/dx/linalg.h"

// ---- 形状常量 (与 ntc_format.py 一致) ----
#define NTC_K               16      // matmul 的 K, 也是 hidden / out 的宽度
#define NTC_HIDDEN          16
#define NTC_OUT             3
#define NTC_TILE            16      // 一个 wave tile 的像素数(矩阵行数)
#define NTC_TILE_ELEMS      (NTC_TILE * NTC_K)

// ---- .ntc 头部字段偏移 (字节) ----
#define NTC_HDR_MAGIC       0
#define NTC_HDR_FLAGS       8
#define NTC_HDR_TEXW        12
#define NTC_HDR_TEXH        16
#define NTC_HDR_LATW        20
#define NTC_HDR_LATH        24
#define NTC_HDR_LATENT_CH   28
#define NTC_HDR_LATENT_OFF  48
#define NTC_HDR_WEIGHT_OFF  56

// ---- 权重段相对 WeightOffset 的偏移 (字节) ----
#define NTC_W1_OFS          0
#define NTC_W2_OFS          512
#define NTC_W3_OFS          1024
#define NTC_B1_OFS          1536
#define NTC_B2_OFS          1568
#define NTC_B3_OFS          1600

// 存储精度. latent / 权重在文件里都是 fp16; 定义成 float 可以做精度对照实验.
#if __HLSL_ENABLE_16_BIT
#define NTC_STORAGE_T       float16_t
#else
#define NTC_STORAGE_T       float
#endif

// Wave 后端只在 SM6.10 + HLSL2021 + 非 PS 下存在. dx/linalg.h 自己也是按 SM 条件守卫的,
// 不满足条件时 namespace 为空, 所以这里必须同样守卫. 但只有 SM 判断不够: groupshared 与
// Wave 作用域矩阵在 pixel shader 里是编译期非法(函数没被调用也会报错), 而 PS 在开了
// EnableLinearAlgebra 后同样是按 6_10 编的, 能过前面的 SM 判断.
// ShaderStage 由 HLSLCompiler.cs 按 EShaderType 的位值注入(PS 是 2), 与之配套的
// EShaderType_SDT_XXX 常量由 @engine_preprocessors.cginc 从 C# 的 EShaderType 导出,
// 所以这里直接和 PixelShader 的位值比较, 不再手抄数字.
// 拿不到 ShaderStage(非引擎编译入口)或拿不到常量(预处理头过期)时退化为非 PS,
// 保证不会在 PS 里误开 Wave 后端.
#if defined(ShaderStage) && defined(EShaderType_SDT_PixelShader) && ShaderStage == EShaderType_SDT_PixelShader
#define NTC_PIXEL_STAGE 1
#else
#define NTC_PIXEL_STAGE 0
#endif
#if (NTC_PIXEL_STAGE == 0) && defined(__SHADER_TARGET_MAJOR) && \
    (__SHADER_TARGET_MAJOR > 6 || (__SHADER_TARGET_MAJOR == 6 && __SHADER_TARGET_MINOR >= 10)) && \
    (__HLSL_VERSION >= 2021)
#define NTC_WAVE_BACKEND 1
#else
#define NTC_WAVE_BACKEND 0
#endif

struct FNtcMeta
{
    uint TexW;
    uint TexH;
    uint LatW;
    uint LatH;
    uint LatentCh;
    uint LatentOffset;      // 字节
    uint LatentStride;      // 每个 latent texel 的字节数 = LatentCh * 2
    uint WeightOffset;      // 字节
};

FNtcMeta NtcLoadMeta(ByteAddressBuffer NtcFile)
{
    FNtcMeta meta;
    meta.TexW = NtcFile.Load(NTC_HDR_TEXW);
    meta.TexH = NtcFile.Load(NTC_HDR_TEXH);
    meta.LatW = NtcFile.Load(NTC_HDR_LATW);
    meta.LatH = NtcFile.Load(NTC_HDR_LATH);
    meta.LatentCh = NtcFile.Load(NTC_HDR_LATENT_CH);
    meta.LatentOffset = NtcFile.Load(NTC_HDR_LATENT_OFF);
    meta.LatentStride = meta.LatentCh * 2;
    meta.WeightOffset = NtcFile.Load(NTC_HDR_WEIGHT_OFF);
    return meta;
}

// 从 ByteAddressBuffer 取一个 half.
// 注意: ByteAddressBuffer::Load 的地址必须是 4 字节对齐, 否则硬件会默默向下取整 —— 只 mask 到 2 字节
// 会让奇数下标的 half 读成前一个的值(不报错, 数据全错). 所以先对齐到 4 字节, 再按 bit1 选高低半字.
NTC_STORAGE_T NtcLoadHalf(ByteAddressBuffer Buf, uint Ofs)
{
    uint raw = Buf.Load(Ofs & 0xFFFFFFFCu);
    uint halfBits = (Ofs & 2u) ? (raw >> 16) : raw;
    return (NTC_STORAGE_T)f16tof32(halfBits & 0xFFFFu);
}

// 取权重矩阵的第 k 行第 n 列. 权重按 [k][n] 行主序存, 行距 NTC_K 个 half.
NTC_STORAGE_T NtcLoadWeight(ByteAddressBuffer NtcFile, uint MatrixOfs, uint K, uint N)
{
    return NtcLoadHalf(NtcFile, MatrixOfs + (K * NTC_K + N) * 2);
}

// latent 空间的双线性. NTC 要求"先插值后过网络", 所以这里手写, 不走采样器.
// UV 是像素中心的归一化坐标, 与 ntc_format / CPU 参考解码用同一套约定:
//   fx = uv.x * latW - 0.5;  i0 = floor(fx);  t = fx - i0;  i1 = i0 + 1
//   两个下标都 clamp 到 [0, latW-1] (等价于 grid_sample 的 padding_mode='border')
// 通道 c >= LatentCh 的部分填 0, 把 K 补到 NTC_K.
void NtcSampleLatent(ByteAddressBuffer NtcFile, in FNtcMeta M, float2 UV,
                     out NTC_STORAGE_T Latent[NTC_K])
{
    float fx = UV.x * (float)M.LatW - 0.5f;
    float fy = UV.y * (float)M.LatH - 0.5f;

    int ix0 = (int)floor(fx);
    int iy0 = (int)floor(fy);
    float tx = fx - (float)ix0;
    float ty = fy - (float)iy0;

    int ix1 = ix0 + 1;
    int iy1 = iy0 + 1;
    int maxX = (int)M.LatW - 1;
    int maxY = (int)M.LatH - 1;
    ix0 = clamp(ix0, 0, maxX);
    iy0 = clamp(iy0, 0, maxY);
    ix1 = clamp(ix1, 0, maxX);
    iy1 = clamp(iy1, 0, maxY);

    uint row0 = (uint)iy0 * M.LatW;
    uint row1 = (uint)iy1 * M.LatW;
    uint o00 = M.LatentOffset + (row0 + (uint)ix0) * M.LatentStride;
    uint o10 = M.LatentOffset + (row0 + (uint)ix1) * M.LatentStride;
    uint o01 = M.LatentOffset + (row1 + (uint)ix0) * M.LatentStride;
    uint o11 = M.LatentOffset + (row1 + (uint)ix1) * M.LatentStride;

    [unroll]
    for (uint c = 0; c < NTC_K; c++)
    {
        float v = 0.0f;
        if (c < M.LatentCh)
        {
            uint ofs = c * 2u;
            float v00 = (float)NtcLoadHalf(NtcFile, o00 + ofs);
            float v10 = (float)NtcLoadHalf(NtcFile, o10 + ofs);
            float v01 = (float)NtcLoadHalf(NtcFile, o01 + ofs);
            float v11 = (float)NtcLoadHalf(NtcFile, o11 + ofs);
            v = lerp(lerp(v00, v10, tx), lerp(v01, v11, tx), ty);
        }
        Latent[c] = (NTC_STORAGE_T)v;
    }
}

float3 NtcSigmoid3(float3 v)
{
    return float3(1.0f / (1.0f + exp(-v.x)),
                  1.0f / (1.0f + exp(-v.y)),
                  1.0f / (1.0f + exp(-v.z)));
}

// ---- 后端 A: 逐 texel 标量前向 (任意 stage, PS 实时采样用这个) ----
// 累加在 float 上做, 权重按半精度读入; 与 Wave 后端的差别只有累加精度,
// 量级远小于 fp16 舍入, 所以两个后端在 M1 的容差内必须给出同一个结果.
float3 NtcMlpForwardThread(ByteAddressBuffer NtcFile, in FNtcMeta M,
                           in NTC_STORAGE_T Latent[NTC_K])
{
    uint w1 = M.WeightOffset + NTC_W1_OFS;
    uint w2 = M.WeightOffset + NTC_W2_OFS;
    uint w3 = M.WeightOffset + NTC_W3_OFS;

    float h1[NTC_HIDDEN];
    [unroll]
    for (uint n = 0; n < NTC_HIDDEN; n++)
    {
        float sum = (float)NtcLoadHalf(NtcFile, M.WeightOffset + NTC_B1_OFS + n * 2);
        [unroll]
        for (uint k = 0; k < NTC_K; k++)
            sum += (float)Latent[k] * (float)NtcLoadWeight(NtcFile, w1, k, n);
        h1[n] = max(sum, 0.0f);
    }

    float h2[NTC_HIDDEN];
    [unroll]
    for (uint n2 = 0; n2 < NTC_HIDDEN; n2++)
    {
        float sum = (float)NtcLoadHalf(NtcFile, M.WeightOffset + NTC_B2_OFS + n2 * 2);
        [unroll]
        for (uint k2 = 0; k2 < NTC_HIDDEN; k2++)
            sum += h1[k2] * (float)NtcLoadWeight(NtcFile, w2, k2, n2);
        h2[n2] = max(sum, 0.0f);
    }

    float o[NTC_OUT];
    [unroll]
    for (uint c = 0; c < NTC_OUT; c++)
    {
        float sum = (float)NtcLoadHalf(NtcFile, M.WeightOffset + NTC_B3_OFS + c * 2);
        [unroll]
        for (uint k3 = 0; k3 < NTC_HIDDEN; k3++)
            sum += h2[k3] * (float)NtcLoadWeight(NtcFile, w3, k3, c);
        o[c] = sum;
    }
    return NtcSigmoid3(float3(o[0], o[1], o[2]));
}

// 一步到位: UV -> 最终颜色 (sRGB 编码域, 未做 Linear2sRGB, 由调用方按消费域决定)
float3 NtcDecodeThread(ByteAddressBuffer NtcFile, in FNtcMeta M, float2 UV)
{
    NTC_STORAGE_T latent[NTC_K];
    NtcSampleLatent(NtcFile, M, UV, latent);
    return NtcMlpForwardThread(NtcFile, M, latent);
}

#if NTC_WAVE_BACKEND

#pragma dxc diagnostic push
#pragma dxc diagnostic ignored "-Whlsl-groupshared-202x"

// 给 groupshared 里的 16x16 结果加偏置(可选 ReLU), 每线程按 SV_GroupIndex 认领元素.
// 元素下标 i = row * NTC_K + col, 所以 col = Lane & (NTC_K-1) 固定不变.
void NtcApplyBiasInPlace(groupshared NTC_STORAGE_T T[NTC_TILE_ELEMS],
                         ByteAddressBuffer NtcFile, uint BiasOffset,
                         uint Lane, bool bRelu)
{
    uint col = Lane & (NTC_K - 1);
    float bias = (float)NtcLoadHalf(NtcFile, BiasOffset + col * 2);
    // 起点是 Lane 而不是常量, 不能写 [unroll]: DXC 推导不出循环次数. 这里保持普通循环(8 次迭代).
    for (uint i = Lane; i < NTC_TILE_ELEMS; i += 32)
    {
        float v = (float)T[i] + bias;
        T[i] = (NTC_STORAGE_T)(bRelu ? max(v, 0.0f) : v);
    }
}

// ---- 后端 B: 一个 wave 解 16 个像素 (仅 compute) ----
// GA: 入口处 16 行 x 16 通道的 latent, 行 = 像素, 列 = 通道; 进函数前必须已 barrier
// GT: 临时区, 返回时存放末层(加过 b3, 未过 sigmoid)的结果, 只有前 NTC_OUT 列有效
// 三层 matmul 在 wave 上串行完成, A 矩阵都在 groupshared 里来回中转(累加器布局与 A 布局不同).
void NtcMlpWave(ByteAddressBuffer NtcFile, in FNtcMeta M,
                groupshared NTC_STORAGE_T GA[NTC_TILE_ELEMS],
                groupshared NTC_STORAGE_T GT[NTC_TILE_ELEMS],
                uint Lane)
{
    using namespace dx::linalg;

    // descriptor 版 Load/Store 的 Stride 是字节; groupshared 版是元素个数. 传错不报错, 只出垃圾数据.
    const uint kStrideBytes = NTC_K * 2;
    const uint kStrideElems = NTC_K;

    // ---- layer 1: GA x W1 -> GT, 加 b1 再 ReLU ----
    Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::A, MatrixScope::Wave> a1 =
        Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::A, MatrixScope::Wave>
            ::Load(GA, 0, kStrideElems, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_K, NTC_K, MatrixUse::B, MatrixScope::Wave> w1 =
        Matrix<ComponentType::F16, NTC_K, NTC_K, MatrixUse::B, MatrixScope::Wave>
            ::Load(NtcFile, M.WeightOffset + NTC_W1_OFS, kStrideBytes, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::Accumulator, MatrixScope::Wave> c1 =
        Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16,
                 NTC_TILE, NTC_K, NTC_K>(a1, w1);
    c1.Store(GT, 0, kStrideElems, MatrixLayout::RowMajor);
    GroupMemoryBarrierWithGroupSync();
    NtcApplyBiasInPlace(GT, NtcFile, M.WeightOffset + NTC_B1_OFS, Lane, true);
    GroupMemoryBarrierWithGroupSync();

    // ---- layer 2: GT x W2 -> GA, 加 b2 再 ReLU ----
    Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::A, MatrixScope::Wave> a2 =
        Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::A, MatrixScope::Wave>
            ::Load(GT, 0, kStrideElems, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_K, NTC_K, MatrixUse::B, MatrixScope::Wave> w2 =
        Matrix<ComponentType::F16, NTC_K, NTC_K, MatrixUse::B, MatrixScope::Wave>
            ::Load(NtcFile, M.WeightOffset + NTC_W2_OFS, kStrideBytes, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::Accumulator, MatrixScope::Wave> c2 =
        Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16,
                 NTC_TILE, NTC_K, NTC_K>(a2, w2);
    c2.Store(GA, 0, kStrideElems, MatrixLayout::RowMajor);
    GroupMemoryBarrierWithGroupSync();
    NtcApplyBiasInPlace(GA, NtcFile, M.WeightOffset + NTC_B2_OFS, Lane, true);
    GroupMemoryBarrierWithGroupSync();

    // ---- layer 3: GA x W3 -> GT, 只加 b3, sigmoid 留给取用时做 ----
    Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::A, MatrixScope::Wave> a3 =
        Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::A, MatrixScope::Wave>
            ::Load(GA, 0, kStrideElems, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_K, NTC_K, MatrixUse::B, MatrixScope::Wave> w3 =
        Matrix<ComponentType::F16, NTC_K, NTC_K, MatrixUse::B, MatrixScope::Wave>
            ::Load(NtcFile, M.WeightOffset + NTC_W3_OFS, kStrideBytes, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_TILE, NTC_K, MatrixUse::Accumulator, MatrixScope::Wave> c3 =
        Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16,
                 NTC_TILE, NTC_K, NTC_K>(a3, w3);
    c3.Store(GT, 0, kStrideElems, MatrixLayout::RowMajor);
    GroupMemoryBarrierWithGroupSync();
    NtcApplyBiasInPlace(GT, NtcFile, M.WeightOffset + NTC_B3_OFS, Lane, false);
    GroupMemoryBarrierWithGroupSync();
}

#pragma dxc diagnostic pop

#endif // NTC_WAVE_BACKEND

#endif // __NTC_COMMON_H__