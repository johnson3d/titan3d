// NTC(神经纹理压缩) 解码函数库 —— 格式 v2.
//
// 这个文件只有函数, 不声明任何资源: 谁 include 谁自己声明 ByteAddressBuffer 再传进来。
// 这样同一份解码逻辑既能被 compute 用(批量 tile 走 Tensor Core), 也能被 PS 用(逐 texel 标量),
// 将来材质里实时采样只需要 include 本文件 + 声明资源, 不用复制解码代码.
//
// v2 与 v1 的三个本质差别, 每一个都改变了解码路径的形状:
//   1. latent 是 **BC4 块压缩**: 先按 4x4 texel 块解出端点+3bit 索引, 再插值。
//      v1 是裸 fp16, 直接读就是值。BC4 使码率降到 1/4, 但解码多了一步块内索引查表。
//   2. latent 是 **金字塔**: levelCount 级不同分辨率的 latent 各自插值后拼接喂 MLP。
//      单级 latent 要同时承担高频与低频, 实测 5 万步仍饱和。
//   3. 输出通道可变 (v1 固定 3), 一套 PBR 材质的 9~12 个通道共享一个 latent + 一个 decoder。
//
// NTC 的语义是"先在 latent 空间插值, 再过网络"—— 这与 BC 的"解码后硬件插值"相反,
// 而 BC4 的存在又多叠了一层"先解块再插值"。
// 三者的顺序是硬约束: 解 BC4 块 -> 双线性 -> MLP。反过来任何一步 GPU 都无法复现训练时的数值。
//
// 格式定义见 Module/MachineLearning/NTC/ntc_format.py, 下面是它的 shader 侧镜像。
//
// 形状宏由 C# 侧按 .ntc 头注入(见 NtcProbeShading.EnvShadingDefines), 默认值等于
// train_ntc.py 的默认配置。**资产形状与宏不一致时解码结果是错的, 而且不会报错** ——
// 所以 C# 加载资产时必须核对, 不符就重新编译 effect。

#ifndef __NTC_COMMON_H__
#define __NTC_COMMON_H__

#include "../Inc/GlobalDefine.cginc"

// ---- 形状 (默认 = train_ntc.py 默认: 4 级金字塔 x 4 通道, hidden 64, 9 通道输出) ----
#ifndef NTC_LEVEL_COUNT
#define NTC_LEVEL_COUNT     4
#endif
#ifndef NTC_LATENT_CH
#define NTC_LATENT_CH       4
#endif
#ifndef NTC_K_PAD
#define NTC_K_PAD           16
#endif
#ifndef NTC_HIDDEN
#define NTC_HIDDEN          64
#endif
#ifndef NTC_OUT_PAD
#define NTC_OUT_PAD         16
#endif
#ifndef NTC_OUT_CH
#define NTC_OUT_CH          9
#endif

#define NTC_IN_CH           (NTC_LATENT_CH * NTC_LEVEL_COUNT)
#define NTC_TILE            16      // 一个 wave tile 的像素数(矩阵行数)
#define NTC_TILE_ELEMS      (NTC_TILE * NTC_TILE)

// 训练的激活是 LeakyReLU(0.01) 而不是 ReLU, 见 train_ntc.py 的 NtcMlp。
// 稀疏通道(零占比 >90% 的 mask)在 ReLU 下整片神经元死亡, 表现为该通道 PSNR 从第一步起不变。
// 改这里必须同步改 train_ntc.py, 反之亦然。
#define NTC_LEAKY_SLOPE     0.01f

// ---- .ntc 头部字段偏移 (字节, 与 ntc_format.py 的 OFF_* 一致) ----
#define NTC_HDR_TEXW            12
#define NTC_HDR_TEXH            16
#define NTC_HDR_OUT_CH          20
#define NTC_HDR_IN_CH           24
#define NTC_HDR_K_PADDED        28
#define NTC_HDR_HIDDEN          32
#define NTC_HDR_LEVEL_COUNT     40
#define NTC_HDR_LEVEL_TABLE_OFF 44
#define NTC_HDR_LATENT_OFF      48
#define NTC_HDR_WEIGHT_OFF      56

// levelTable 每条 16 字节: [scale, ch, bytes, off]
#define NTC_LEVEL_ENTRY     16
#define NTC_LV_OFF_SCALE    0
#define NTC_LV_OFF_CH       4
#define NTC_LV_OFF_BYTES    8
#define NTC_LV_OFF_OFFSET   12

#define NTC_BC4_BYTES       8       // 2 个 u8 端点 + 48 bit 索引
#define NTC_BC4_BLOCK       4

// 权重段相对 WeightOffset 的偏移: 每段 128 对齐, 因为 dx::linalg 的 Matrix::Load 默认 Align=128。
// 全部是编译期常量表达式, 不占运行时寄存器。
#define NTC_ALIGN128(v)     (((v) + 127u) & ~127u)
#define NTC_W1_OFS          0u
#define NTC_W2_OFS          NTC_ALIGN128(NTC_W1_OFS + NTC_K_PAD * NTC_HIDDEN * 2u)
#define NTC_W3_OFS          NTC_ALIGN128(NTC_W2_OFS + NTC_HIDDEN * NTC_HIDDEN * 2u)
#define NTC_B1_OFS          NTC_ALIGN128(NTC_W3_OFS + NTC_HIDDEN * NTC_OUT_PAD * 2u)
#define NTC_B2_OFS          NTC_ALIGN128(NTC_B1_OFS + NTC_HIDDEN * 2u)
#define NTC_B3_OFS          NTC_ALIGN128(NTC_B2_OFS + NTC_HIDDEN * 2u)

// 存储精度. latent / 权重在文件里都是 fp16; 定义成 float 可以做精度对照实验.
#if __HLSL_ENABLE_16_BIT
#define NTC_STORAGE_T       float16_t
#else
#define NTC_STORAGE_T       float
#endif

// Wave(Tensor Core) 后端只在 SM6.10 + HLSL2021 + 非 PS 下存在。dx/linalg.h 自己也是按 SM
// 条件守卫的, 不满足条件时 namespace 为空, 所以这里必须同样守卫。但只有 SM 判断不够:
// groupshared 与 Wave 作用域矩阵在 pixel shader 里是编译期非法(函数没被调用也会报错),
// 而 PS 在开了 EnableLinearAlgebra 后同样是按 6_10 编的, 能过前面的 SM 判断。
// ShaderStage 由 HLSLCompiler.cs 按 EShaderType 的位值注入(PS 是 2), 与之配套的
// EShaderType_SDT_XXX 常量由 @engine_preprocessors.cginc 从 C# 的 EShaderType 导出,
// 所以这里直接和 PixelShader 的位值比较, 不再手抄数字。
#if defined(ShaderStage) && defined(EShaderType_SDT_PixelShader) && ShaderStage == EShaderType_SDT_PixelShader
#define NTC_PIXEL_STAGE 1
#else
#define NTC_PIXEL_STAGE 0
#endif

// Wave 矩阵算子(CV / Cooperative Vectors)的 M/N/K 上限是 16, 所以 hidden 超过 16 的配置
// 无法用 16x16x16 的 wave matmul 表达, 必须退化到标量后端。
// 这是硬件约束, 不是偷懒: 想让 hidden=64 也走 Tensor Core 就得把矩阵拆成 16 宽的分块,
// 再手工累加 4x4x4 个子乘, 代码量与出错面都不小。当前 hidden=64 是质量最优配置,
// 性能走标量后端(每像素 ~6.1k 乘加, 512² 一次解码量级可接受)。
#if (NTC_HIDDEN == 16) && (NTC_K_PAD == 16) && (NTC_OUT_PAD == 16)
#define NTC_WAVE_SHAPE_OK 1
#else
#define NTC_WAVE_SHAPE_OK 0
#endif

// 矩阵单元能力由全局宏 TT_LINALG 表达: TtGpuDevice.InitShaderGlobalEnv 只在
// 「preview Agility SDK 已绑定 且 设备报 LinearAlgebraTier >= 1.0」时才定义它, 两个条件
// 缺一不可(没绑 core 时 CheckFeatureSupport(feature 77) 直接回 E_INVALIDARG, tier 就是
// NOT_SUPPORTED)。配套的编译目标 SM 也由同一个判定推到 6.10(见 TtHLSLCompiler), 所以
// TT_LINALG 成立 ⇔ 设备能建 sm_6_10 的 PSO, 不会出现「按 6.10 编出来却建不出 PSO」的情况。
//
// 这里**不要**在 Meta 里写死 SM=6_10: 那会让目标 profile 与进程实际能力脱钩, 没做
// SDK 重定向时 CreateComputePipelineState 会回 E_INVALIDARG, 而引擎那侧是 ASSERT。
#if defined(TT_LINALG) && (NTC_PIXEL_STAGE == 0) && (NTC_WAVE_SHAPE_OK == 1) && \
    defined(__SHADER_TARGET_MAJOR) && \
    (__SHADER_TARGET_MAJOR > 6 || (__SHADER_TARGET_MAJOR == 6 && __SHADER_TARGET_MINOR >= 10)) && \
    (__HLSL_VERSION >= 2021) && (defined(__HLSL_ENABLE_16_BIT) && __HLSL_ENABLE_16_BIT)
#define NTC_WAVE_BACKEND 1
#include "../Inc/dx/linalg.h"
#else
#define NTC_WAVE_BACKEND 0
#endif

struct FNtcMeta
{
    uint TexW;
    uint TexH;
    uint OutCh;
    uint InCh;
    uint KPadded;
    uint Hidden;
    uint LevelCount;
    uint LevelTableOff;     // 字节
    uint LatentOffset;      // 字节
    uint WeightOffset;      // 字节
};

FNtcMeta NtcLoadMeta(ByteAddressBuffer NtcFile)
{
    FNtcMeta meta;
    meta.TexW = NtcFile.Load(NTC_HDR_TEXW);
    meta.TexH = NtcFile.Load(NTC_HDR_TEXH);
    meta.OutCh = NtcFile.Load(NTC_HDR_OUT_CH);
    meta.InCh = NtcFile.Load(NTC_HDR_IN_CH);
    meta.KPadded = NtcFile.Load(NTC_HDR_K_PADDED);
    meta.Hidden = NtcFile.Load(NTC_HDR_HIDDEN);
    meta.LevelCount = NtcFile.Load(NTC_HDR_LEVEL_COUNT);
    meta.LevelTableOff = NtcFile.Load(NTC_HDR_LEVEL_TABLE_OFF);
    meta.LatentOffset = NtcFile.Load(NTC_HDR_LATENT_OFF);
    meta.WeightOffset = NtcFile.Load(NTC_HDR_WEIGHT_OFF);
    return meta;
}

// 头里的形状与编译期宏是否一致. 不一致时解码必然出错, 但不会崩, 只会给出看似正常的垃圾 ——
// 调用方(探针)必须靠这个显式报错, 不能靠肉眼比对。
bool NtcMetaMatchesShader(in FNtcMeta M)
{
    return M.KPadded == NTC_K_PAD && M.Hidden == NTC_HIDDEN &&
           M.InCh <= NTC_K_PAD && M.OutCh <= NTC_OUT_PAD &&
           M.LevelCount == NTC_LEVEL_COUNT;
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

// ---- BC4 ----
// 块内第 i 个重建级, i ∈ [0,7]。e0>e1 走 8 值模式(两个端点 + 6 个插值),
// 否则走 6 值模式(两个端点 + 4 个插值, 索引 6/7 固定为 0/255)。
// 插值必须在整数域算: 硬件是 (6*e0+e1)/7 再 /255, 先除后插值会差最多 1/255。
float NtcBc4Level(uint e0, uint e1, uint i)
{
    if (e0 > e1)
    {
        if (i == 0) return (float)e0 / 255.0f;
        if (i == 1) return (float)e1 / 255.0f;
        uint v = ((8u - i) * e0 + (i - 1u) * e1) / 7u;
        return (float)v / 255.0f;
    }
    if (i == 0) return (float)e0 / 255.0f;
    if (i == 1) return (float)e1 / 255.0f;
    if (i == 6) return 0.0f;
    if (i == 7) return 1.0f;
    uint v2 = ((6u - i) * e0 + (i - 1u) * e1) / 5u;
    return (float)v2 / 255.0f;
}

// 从一张 BC4 平面取单个 texel. PlaneBase 必须是 8 字节对齐的块起点.
// 块布局: [e0 u8][e1 u8][48 bit 索引, 小端位打包], 索引 i 占 bit [3i, 3i+3)。
float NtcDecodeBc4Texel(ByteAddressBuffer NtcFile, uint PlaneBase, uint LatW, uint LatH,
                        uint X, uint Y)
{
    uint bw = (LatW + NTC_BC4_BLOCK - 1) / NTC_BC4_BLOCK;
    uint blockIdx = (Y / NTC_BC4_BLOCK) * bw + (X / NTC_BC4_BLOCK);
    uint blockBase = PlaneBase + blockIdx * NTC_BC4_BYTES;

    // 整块读成 64 bit: 低 16 bit 是两个端点, 高位是 48 bit 索引流
    uint64_t w = (uint64_t)NtcFile.Load(blockBase) |
                 ((uint64_t)NtcFile.Load(blockBase + 4) << 32);
    uint e0 = (uint)(w & 0xFFu);
    uint e1 = (uint)((w >> 8) & 0xFFu);
    uint local = (Y & 3u) * 4u + (X & 3u);
    uint idx = (uint)((w >> (16u + 3u * local)) & 7u);
    return NtcBc4Level(e0, e1, idx);
}

// 金字塔采样: 每级各自"解 BC4 -> 双线性", 结果按级顺序连续放进 Latent.
// UV 是像素中心的归一化坐标, 与 ntc_format / CPU 参考解码用同一套约定:
//   fx = uv.x * latW - 0.5;  i0 = floor(fx);  t = fx - i0;  i1 = i0 + 1
//   两个下标都 clamp 到 [0, latW-1] (等价于 grid_sample 的 padding_mode='border')
// 通道布局: Latent[level * NTC_LATENT_CH + channel], 与 train_ntc.sample_pyramid 的 cat 顺序一致。
// 通道 c >= 每级实际通道数时填 0, 把 K 补到 NTC_K_PAD。
void NtcSampleLatent(ByteAddressBuffer NtcFile, in FNtcMeta M, float2 UV,
                     out NTC_STORAGE_T Latent[NTC_K_PAD])
{
    [unroll]
    for (uint init = 0; init < NTC_K_PAD; init++)
        Latent[init] = (NTC_STORAGE_T)0;

    [unroll]
    for (uint lv = 0; lv < NTC_LEVEL_COUNT; lv++)
    {
        uint entry = M.LevelTableOff + lv * NTC_LEVEL_ENTRY;
        uint scale = NtcFile.Load(entry + NTC_LV_OFF_SCALE);
        uint levelCh = NtcFile.Load(entry + NTC_LV_OFF_CH);
        uint levelOff = NtcFile.Load(entry + NTC_LV_OFF_OFFSET);

        uint lw = max(1u, M.TexW / scale);
        uint lh = max(1u, M.TexH / scale);
        uint bw = (lw + NTC_BC4_BLOCK - 1) / NTC_BC4_BLOCK;
        uint bh = (lh + NTC_BC4_BLOCK - 1) / NTC_BC4_BLOCK;
        uint planeBytes = bw * bh * NTC_BC4_BYTES;   // 单通道平面的字节数

        float fx = UV.x * (float)lw - 0.5f;
        float fy = UV.y * (float)lh - 0.5f;
        int ix0 = (int)floor(fx);
        int iy0 = (int)floor(fy);
        float tx = fx - (float)ix0;
        float ty = fy - (float)iy0;
        int ix1 = ix0 + 1;
        int iy1 = iy0 + 1;
        ix0 = clamp(ix0, 0, (int)lw - 1);
        iy0 = clamp(iy0, 0, (int)lh - 1);
        ix1 = clamp(ix1, 0, (int)lw - 1);
        iy1 = clamp(iy1, 0, (int)lh - 1);

        [unroll]
        for (uint c = 0; c < NTC_LATENT_CH; c++)
        {
            uint outIdx = lv * NTC_LATENT_CH + c;
            if (outIdx >= NTC_K_PAD || c >= levelCh)
                continue;
            uint planeBase = M.LatentOffset + levelOff + c * planeBytes;
            float v00 = NtcDecodeBc4Texel(NtcFile, planeBase, lw, lh, (uint)ix0, (uint)iy0);
            float v10 = NtcDecodeBc4Texel(NtcFile, planeBase, lw, lh, (uint)ix1, (uint)iy0);
            float v01 = NtcDecodeBc4Texel(NtcFile, planeBase, lw, lh, (uint)ix0, (uint)iy1);
            float v11 = NtcDecodeBc4Texel(NtcFile, planeBase, lw, lh, (uint)ix1, (uint)iy1);
            float v = lerp(lerp(v00, v10, tx), lerp(v01, v11, tx), ty);
            Latent[outIdx] = (NTC_STORAGE_T)v;
        }
    }
}

// 取权重矩阵的第 k 行第 n 列. 权重按 [k][n] 行主序存, 行距 RowLen = 该层的输出宽度(n 方向)。
// 三层的行距不同(W1:hidden, W2:hidden, W3:outPad), 所以必须显式传, 不能用全局常量。
// 注意 W1 是 [kPad][hidden]: 行距是 hidden 而不是 kPad —— 写成 kPad 时只有 hidden==kPad
// 才刚好正确, 而 hidden=64 是当前的最优配置, 错了就是整张图全错且不报错。
NTC_STORAGE_T NtcLoadWeight(ByteAddressBuffer NtcFile, uint MatrixOfs, uint RowLen,
                            uint K, uint N)
{
    return NtcLoadHalf(NtcFile, MatrixOfs + (K * RowLen + N) * 2u);
}

float NtcAct(float v)
{
    return v >= 0.0f ? v : v * NTC_LEAKY_SLOPE;
}

// ---- 后端 A: 逐 texel 标量前向 (任意 stage, PS 实时采样用这个) ----
// 累加在 float 上做, 权重按半精度读入; 与 Wave 后端的差别只有累加精度,
// 量级远小于 fp16 舍入, 所以两个后端在容差内必须给出同一个结果.
void NtcMlpForwardThread(ByteAddressBuffer NtcFile, in FNtcMeta M,
                         in NTC_STORAGE_T Latent[NTC_K_PAD],
                         out float Out[NTC_OUT_PAD])
{
    uint w1 = M.WeightOffset + NTC_W1_OFS;
    uint w2 = M.WeightOffset + NTC_W2_OFS;
    uint w3 = M.WeightOffset + NTC_W3_OFS;

    float h1[NTC_HIDDEN];
    [unroll]
    for (uint n = 0; n < NTC_HIDDEN; n++)
    {
        float sum = (float)NtcLoadHalf(NtcFile, M.WeightOffset + NTC_B1_OFS + n * 2u);
        [unroll]
        for (uint k = 0; k < NTC_K_PAD; k++)
            sum += (float)Latent[k] * (float)NtcLoadWeight(NtcFile, w1, NTC_HIDDEN, k, n);
        h1[n] = NtcAct(sum);
    }

    float h2[NTC_HIDDEN];
    [unroll]
    for (uint n2 = 0; n2 < NTC_HIDDEN; n2++)
    {
        float sum = (float)NtcLoadHalf(NtcFile, M.WeightOffset + NTC_B2_OFS + n2 * 2u);
        [unroll]
        for (uint k2 = 0; k2 < NTC_HIDDEN; k2++)
            sum += h1[k2] * (float)NtcLoadWeight(NtcFile, w2, NTC_HIDDEN, k2, n2);
        h2[n2] = NtcAct(sum);
    }

    [unroll]
    for (uint c = 0; c < NTC_OUT_PAD; c++)
    {
        if (c >= NTC_OUT_CH)
        {
            Out[c] = 0.0f;
            continue;
        }
        float sum = (float)NtcLoadHalf(NtcFile, M.WeightOffset + NTC_B3_OFS + c * 2u);
        [unroll]
        for (uint k3 = 0; k3 < NTC_HIDDEN; k3++)
            sum += h2[k3] * (float)NtcLoadWeight(NtcFile, w3, NTC_OUT_PAD, k3, c);
        Out[c] = 1.0f / (1.0f + exp(-sum));
    }
}

// 一步到位: UV -> 全部输出通道 (sRGB 编码域, 未做 Linear2sRGB, 由调用方按消费域决定)
void NtcDecodeThread(ByteAddressBuffer NtcFile, in FNtcMeta M, float2 UV,
                     out float Out[NTC_OUT_PAD])
{
    NTC_STORAGE_T latent[NTC_K_PAD];
    NtcSampleLatent(NtcFile, M, UV, latent);
    NtcMlpForwardThread(NtcFile, M, latent, Out);
}

float3 NtcSigmoid3(float3 v)
{
    return float3(1.0f / (1.0f + exp(-v.x)),
                  1.0f / (1.0f + exp(-v.y)),
                  1.0f / (1.0f + exp(-v.z)));
}

#if NTC_WAVE_BACKEND

#pragma dxc diagnostic push
#pragma dxc diagnostic ignored "-Whlsl-groupshared-202x"

// 给 groupshared 里的 16x16 结果加偏置(可选激活), 每线程按 SV_GroupIndex 认领元素.
// 元素下标 i = row * NTC_TILE + col, 所以 col = Lane & (NTC_TILE-1) 固定不变.
void NtcApplyBiasInPlace(groupshared NTC_STORAGE_T T[NTC_TILE_ELEMS],
                         ByteAddressBuffer NtcFile, uint BiasOffset,
                         uint Lane, bool bAct)
{
    uint col = Lane & (NTC_TILE - 1);
    float bias = (float)NtcLoadHalf(NtcFile, BiasOffset + col * 2u);
    // 起点是 Lane 而不是常量, 不能写 [unroll]: DXC 推导不出循环次数. 这里保持普通循环(8 次迭代).
    for (uint i = Lane; i < NTC_TILE_ELEMS; i += 32u)
    {
        float v = (float)T[i] + bias;
        T[i] = (NTC_STORAGE_T)(bAct ? NtcAct(v) : v);
    }
}

// ---- 后端 B: 一个 wave 解 16 个像素 (仅 compute) ----
// 只在 kPad == hidden == outPad == 16 时可用: CV 的 wave matmul 上限就是 16x16x16.
// GA: 入口处 16 行 x 16 通道的 latent, 行 = 像素, 列 = 通道; 进函数前必须已 barrier
// GT: 临时区, 返回时存放末层(加过 b3, 未过 sigmoid)的结果
// 三层 matmul 在 wave 上串行完成, A 矩阵都在 groupshared 里来回中转(累加器布局与 A 布局不同).
void NtcMlpWave(ByteAddressBuffer NtcFile, in FNtcMeta M,
                groupshared NTC_STORAGE_T GA[NTC_TILE_ELEMS],
                groupshared NTC_STORAGE_T GT[NTC_TILE_ELEMS],
                uint Lane)
{
    using namespace dx::linalg;

    // descriptor 版 Load/Store 的 Stride 是字节; groupshared 版是元素个数. 传错不报错, 只出垃圾数据.
    const uint kStrideBytes = NTC_K_PAD * 2u;
    const uint kStrideElems = NTC_K_PAD;

    // ---- layer 1: GA x W1 -> GT, 加 b1 再激活 ----
    Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::A, MatrixScope::Wave> a1 =
        Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::A, MatrixScope::Wave>
            ::Load(GA, 0, kStrideElems, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_K_PAD, NTC_K_PAD, MatrixUse::B, MatrixScope::Wave> w1 =
        Matrix<ComponentType::F16, NTC_K_PAD, NTC_K_PAD, MatrixUse::B, MatrixScope::Wave>
            ::Load(NtcFile, M.WeightOffset + NTC_W1_OFS, kStrideBytes, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::Accumulator, MatrixScope::Wave> c1 =
        Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16,
                 NTC_TILE, NTC_K_PAD, NTC_K_PAD>(a1, w1);
    c1.Store(GT, 0, kStrideElems, MatrixLayout::RowMajor);
    GroupMemoryBarrierWithGroupSync();
    NtcApplyBiasInPlace(GT, NtcFile, M.WeightOffset + NTC_B1_OFS, Lane, true);
    GroupMemoryBarrierWithGroupSync();

    // ---- layer 2: GT x W2 -> GA, 加 b2 再激活 ----
    Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::A, MatrixScope::Wave> a2 =
        Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::A, MatrixScope::Wave>
            ::Load(GT, 0, kStrideElems, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_K_PAD, NTC_K_PAD, MatrixUse::B, MatrixScope::Wave> w2 =
        Matrix<ComponentType::F16, NTC_K_PAD, NTC_K_PAD, MatrixUse::B, MatrixScope::Wave>
            ::Load(NtcFile, M.WeightOffset + NTC_W2_OFS, kStrideBytes, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::Accumulator, MatrixScope::Wave> c2 =
        Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16,
                 NTC_TILE, NTC_K_PAD, NTC_K_PAD>(a2, w2);
    c2.Store(GA, 0, kStrideElems, MatrixLayout::RowMajor);
    GroupMemoryBarrierWithGroupSync();
    NtcApplyBiasInPlace(GA, NtcFile, M.WeightOffset + NTC_B2_OFS, Lane, true);
    GroupMemoryBarrierWithGroupSync();

    // ---- layer 3: GA x W3 -> GT, 只加 b3, sigmoid 留给取用时做 ----
    Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::A, MatrixScope::Wave> a3 =
        Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::A, MatrixScope::Wave>
            ::Load(GA, 0, kStrideElems, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_K_PAD, NTC_K_PAD, MatrixUse::B, MatrixScope::Wave> w3 =
        Matrix<ComponentType::F16, NTC_K_PAD, NTC_K_PAD, MatrixUse::B, MatrixScope::Wave>
            ::Load(NtcFile, M.WeightOffset + NTC_W3_OFS, kStrideBytes, MatrixLayout::RowMajor);
    Matrix<ComponentType::F16, NTC_TILE, NTC_K_PAD, MatrixUse::Accumulator, MatrixScope::Wave> c3 =
        Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16,
                 NTC_TILE, NTC_K_PAD, NTC_K_PAD>(a3, w3);
    c3.Store(GT, 0, kStrideElems, MatrixLayout::RowMajor);
    GroupMemoryBarrierWithGroupSync();
    NtcApplyBiasInPlace(GT, NtcFile, M.WeightOffset + NTC_B3_OFS, Lane, false);
    GroupMemoryBarrierWithGroupSync();
}

#pragma dxc diagnostic pop

#endif // NTC_WAVE_BACKEND

#endif // __NTC_COMMON_H__
