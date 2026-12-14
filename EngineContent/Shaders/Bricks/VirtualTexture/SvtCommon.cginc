#ifndef __SVT_COMMON_H__
#define __SVT_COMMON_H__

// 每个 .cginc 必须先拉入公共定义 (CodingGuidelines §3.3)
#include "../../Inc/GlobalDefine.cginc"

// ---------------------------------------------------------------------------
// SVT (Streaming Virtual Texture) 采样公共头.
//
// tile 规格与页池布局是**全进程常量**, 真源在 C# 侧 ESvtConstants ([TtShaderDefine]
// 注入成 ESvtConstants_Xxx)。下面这层别名让本文件里只出现 SVT_* 名字,
// 改规格只改 SvtDefine.cs 一处 (CodingGuidelines §3.6)。
// ---------------------------------------------------------------------------
#define SVT_TILE_TEXELS        ESvtConstants_TileTexels
#define SVT_TILE_BORDER        ESvtConstants_TileBorder
#define SVT_TILE_EDGE          ESvtConstants_TileEdge
#define SVT_POOL_TILES_PER_ROW ESvtConstants_PoolTilesPerRow
#define SVT_POOL_LAYER_TILES   ESvtConstants_PoolLayerTiles
#define SVT_POOL_EDGE          ESvtConstants_PoolEdge
#define SVT_MAX_PAGE_GRID      ESvtConstants_MaxPageGrid
// 页表 mip 链长度 (1 + log2(MaxPageGrid)), 与 C# TtSvtManager.PageMipCount 同源。
// feedback 去重表的 mip 维度按它开: Texture2DArray 高度 = MaxPageGrid * PageMipCount。
#define SVT_PAGE_MIP_COUNT     ESvtConstants_PageMipCount

#define SVT_FAMILY_RGBA8       ESvtPoolFamily_RGBA8
#define SVT_FAMILY_R16F        ESvtPoolFamily_R16F
#define SVT_FAMILY_BC1         ESvtPoolFamily_BC1
#define SVT_FAMILY_BC3         ESvtPoolFamily_BC3
#define SVT_FAMILY_BC5         ESvtPoolFamily_BC5
#define SVT_FAMILY_BC7         ESvtPoolFamily_BC7

// ---------------------------------------------------------------------------
// 数据契约 (C# 侧 TtSvtManager / TtSvtPool / FSvtDesc):
//   · SvtPageTable : R32_UINT Texture2DArray, MaxPageGrid² x MaxTexIds, 全局唯一。
//                    slice = 全局 texId; mip m 的网格 = max(1, GridW >> m) x max(1, GridH >> m);
//                    值 = 物理格号 phys (layer * PoolLayerTiles + local), 0xFFFFFFFF = 未驻留。
//   · SvtDescs     : StructuredBuffer<FSvtDesc>, 下标 = 全局 texId。
//   · SvtFeedbackStamp : R32_UINT Texture2DArray, MaxPageGrid x (MaxPageGrid*PageMipCount) x MaxTexIds。
//                    第二维按 mip 摊开 (y + mip * MaxPageGrid), 去重键 = (page, mip, texId):
//                    不同 mip 的页坐标会重合, 不带 mip 维会让同一帧的请求互相吞掉。
//   · SvtPoolRGBA8 / SvtPoolR16F / SvtPoolBC1|BC3|BC5|BC7 : 每格式族一张 Texture2DArray,
//                    每层 PoolEdge², 层内是 PoolTilesPerRow 方个 TileEdge 见方的格子。
//                    tile 自带 Border 圈, 由 cook/拷贝时从邻页带来, 供跨页 bilinear 使用。
//                    RGBA8/R16F 是运行时生成纹理 (未压缩), BC* 是平台 cook 过的块压缩本地贴图。
//                    哪个 texId 用哪张由 FSvtDesc.PoolFamily 决定 (运行期);
//                    调用方写代码时就明确知道格式族的, 用下方
//                    SVT_SampleLevel_R16F / _RGBA8 这类编译期入口, 池直接绑死。
//
// 采样规则:
//   · mip 由 ddx/ddy 手工算 (池没有硬件 mip, 硬件会跨 tile 边界降采样污染邻页)
//   · 未驻留的页逐级上溯祖先页 (mip-1, page>>1, ...), 命中后再采样
//   · 两级 mip 之间按 mipF 的小数部分 lerp, 模拟 trilinear
//
// 注意: SVT_Sample 内用了 ddx/ddy, 只能在同一 quad 内 2x2 相邻的线程里调用
//       (compute 的话线程组必须 x/y 都是偶数, 且调用点不在发散分支里)。
//       VS 里必须用 SVT_SampleLevel (显式 mip, 不碰导数)。
// ---------------------------------------------------------------------------

// FSvtDesc (描述表元素) 不在这里手写: 它是 C# 端标了 [TtShaderDefine] 的 FSvtDesc,
// 由引擎在 shader 编译期注入到 GlobalDefine.cginc (CodingGuidelines §3.6)。
// 字段名与 C# 端逐一对应 (C# 的 m 前缀会被剥掉, HLSL 侧就是 TexW / Slice / GridW ...)。

#define SVT_PAGE_NOT_RESIDENT 0xFFFFFFFFu
// 整条祖先链都没有驻留页时的回退色: 洋红, 一眼能看出缺页
#define SVT_MISS_COLOR float4(1.0, 0.0, 1.0, 1.0)
// 未登记/已注销的 texId 哨兵, 由 C# 侧 TtMaterial.SvtTexIdInvalid 写入材质 CB。
// 材质 shader 没有 FEATURE_USE_SVT 降级, 所以"没登记"绝不能落成 0:
// 0 是合法 texId, SvtDescs[0] 的全零 desc 会让 GridSize 退化成 1x1, 页表读到
// 未初始化/空的 0 被当成"驻留 phys=0", 最终采样空池返回 0 —— 整片黑色而不是
// 洋红, 静默且极难归因。所有从 texId 索引 SvtDescs 的入口都必须先挡哨兵。
#define SVT_TEXID_INVALID 0xFFFFFFFFu
#define SVT_MAX_MIPS 16

Texture2DArray<uint>        SvtPageTable;
StructuredBuffer<FSvtDesc>  SvtDescs;
Texture2DArray<float4>      SvtPoolRGBA8;
Texture2DArray<float4>      SvtPoolR16F;
// BC 块压缩各族 (不同块字节数, 必须分池): SRV 自己的 Format 负责解码, HLSL 侧统一当 float4 采样
Texture2DArray<float4>      SvtPoolBC1;
Texture2DArray<float4>      SvtPoolBC3;
Texture2DArray<float4>      SvtPoolBC5;
Texture2DArray<float4>      SvtPoolBC7;
// 池内采样必须线性 + clamp: 采样点被钳在 tile 内部, 不会踩到相邻格
SamplerState                Samp_SvtLinear;
// 分类值 (材质 id 之类) 必须点采样: 线性插值会抹出中间材质
SamplerState                Samp_SvtPoint;

// ===========================================================================
// 页表
// ===========================================================================
int2 SVT_GridSize(FSvtDesc d, uint mip)
{
    // 与 C# 侧 TtSvtTexture::GridW/GridH 同一套取整: max(1, Grid >> mip)
    return int2(max(1, (int)(d.GridW >> mip)), max(1, (int)(d.GridH >> mip)));
}

int2 SVT_ClampPage(FSvtDesc d, uint mip, int2 page)
{
    return clamp(page, int2(0, 0), SVT_GridSize(d, mip) - 1);
}

uint SVT_LoadPage(FSvtDesc d, uint mip, int2 page)
{
    page = SVT_ClampPage(d, mip, page);
    // R32_UINT 不能走 sampler/filter, 只能显式 Load(x, y, slice, mip)
    return SvtPageTable.Load(int4(page, (int)d.Slice, (int)mip));
}

/// <summary>mip0 空间的一个像素坐标 -> 页号 (mip0 网格)</summary>
int2 SVT_PixelToPage(FSvtDesc d, float2 pixelMip0)
{
    int2 grid = SVT_GridSize(d, 0);
    return clamp((int2)floor(pixelMip0 / (float)SVT_TILE_TEXELS), int2(0, 0), grid - 1);
}

/// <summary>页表里是否已有这页 (feedback 用)</summary>
bool SVT_IsResident(FSvtDesc d, uint mip, int2 page)
{
    return SVT_LoadPage(d, mip, page) != SVT_PAGE_NOT_RESIDENT;
}

// ===========================================================================
// 采样
// ===========================================================================
/// <summary>由 uv 的屏幕导数推算 mip 等级 (0 = 全分辨率)</summary>
float SVT_ComputeMipLevel(FSvtDesc d, float2 uv)
{
    float2 texSize = float2(max(d.TexW, 1u), max(d.TexH, 1u));
    float2 dx = ddx(uv) * texSize;
    float2 dy = ddy(uv) * texSize;
    float rho = max(length(dx), length(dy));
    return max(0.0, log2(max(rho, 1e-8)));
}

/// <summary>
/// 池无关内核: 已命中 (phys, hitMip, hitPage) 之后取 tile 值。
/// 池数组由调用方经形参在**编译期**选定 (传全局池, 内联后就是直接引用),
/// 内部没有 PoolFamily 比较。
/// </summary>
float4 SVT_SamplePoolAt(Texture2DArray pool, FSvtDesc d, uint phys, uint hitMip, int2 hitPage,
                        float2 pixelMip0, SamplerState samp)
{
    uint layer = phys / SVT_POOL_LAYER_TILES;
    uint local = phys - layer * SVT_POOL_LAYER_TILES;
    uint2 cell = uint2(local % SVT_POOL_TILES_PER_ROW, local / SVT_POOL_TILES_PER_ROW);

    // 用命中的那个 mip 的空间重算页内偏移
    hitPage = SVT_ClampPage(d, hitMip, hitPage);
    float2 p = pixelMip0 * exp2(-(float)hitMip);
    float2 localPix = p - (float2)hitPage * (float)SVT_TILE_TEXELS;
    // localPix 已经是"相对页左边缘的连续像素坐标": texel i 的中心就是 i + 0.5,
    // 不能再额外加 0.5, 否则会落在两个 texel 中间被 bilinear 抹一半。
    float2 poolPos = (float2)(cell * SVT_TILE_EDGE) + (float)SVT_TILE_BORDER + localPix;
    float3 uv3 = float3(poolPos / (float)SVT_POOL_EDGE, (float)layer + 0.5);

    return pool.SampleLevel(samp, uv3, 0.0);
}

/// <summary>
/// 运行期选池版: 调用方只知道 texId、不知道格式族时用 (通用代码 / 调试路径)。
/// 明确知道格式族的调用方请用下面 SVT_DEFINE_POOL_FAMILY 生成的 _Xxx 后缀版,
/// 池在编译期就绑死, 没有这次比较。
/// </summary>
float4 SVT_SampleFamily(FSvtDesc d, uint phys, uint hitMip, int2 hitPage,
                        float2 pixelMip0, SamplerState samp)
{
    if (d.PoolFamily == SVT_FAMILY_R16F)
        return SVT_SamplePoolAt(SvtPoolR16F, d, phys, hitMip, hitPage, pixelMip0, samp);
    if (d.PoolFamily == SVT_FAMILY_RGBA8)
        return SVT_SamplePoolAt(SvtPoolRGBA8, d, phys, hitMip, hitPage, pixelMip0, samp);
    if (d.PoolFamily == SVT_FAMILY_BC1)
        return SVT_SamplePoolAt(SvtPoolBC1, d, phys, hitMip, hitPage, pixelMip0, samp);
    if (d.PoolFamily == SVT_FAMILY_BC3)
        return SVT_SamplePoolAt(SvtPoolBC3, d, phys, hitMip, hitPage, pixelMip0, samp);
    if (d.PoolFamily == SVT_FAMILY_BC5)
        return SVT_SamplePoolAt(SvtPoolBC5, d, phys, hitMip, hitPage, pixelMip0, samp);
    if (d.PoolFamily == SVT_FAMILY_BC7)
        return SVT_SamplePoolAt(SvtPoolBC7, d, phys, hitMip, hitPage, pixelMip0, samp);
    // 该格式族还没有对应的池声明 (SvtDefine.cs 的 ESvtPoolFamily 有值但 shader 未加)
    return SVT_MISS_COLOR;
}

/// <summary>
/// 在指定 mip 采样. pixelMip0 是 mip0 空间的连续像素坐标 (uv * TexSize).
/// 当前页未驻留时自动上溯祖先页, 用更粗一级的 tile 近似.
/// missColor 是整条祖先链都没页时的返回值: "采样值当索引/高度用" 的图必须传兜底值,
/// 直接传 SVT_MISS_COLOR 的洋红只适合把它直接上屏的调试路径.
/// 内部函数: 对外只用 SVT_Sample* 系列.
/// </summary>
float4 SVT_SampleMipOrPool(Texture2DArray pool, FSvtDesc d, float2 pixelMip0, uint mip,
                           SamplerState samp, float4 missColor)
{
    uint lastMip = max(d.MipCount, 1u) - 1u;
    mip = min(mip, lastMip);

    int2 page = SVT_PixelToPage(d, pixelMip0 * exp2(-(float)mip));

    // 逐级上溯找最近一个驻留祖先. mip0 是最细一级, 祖先在更大的 mip 号上,
    // 对应的页网格每级减半 (page >> 1) —— 两个方向必须同时向粗走,
    // 否则会拿更细 mip 的页号去查更粗的页表 (必然不命中, 等价于永远缺页).
    uint hitMip = mip;
    int2 hitPage = page;
    uint phys = SVT_PAGE_NOT_RESIDENT;
    for (;;)
    {
        phys = SVT_LoadPage(d, hitMip, hitPage);
        if (phys != SVT_PAGE_NOT_RESIDENT)
            break;
        if (hitMip >= lastMip)
            break;
        hitMip++;
        hitPage >>= 1;
    }
    if (phys == SVT_PAGE_NOT_RESIDENT)
        return missColor;

    return SVT_SamplePoolAt(pool, d, phys, hitMip, hitPage, pixelMip0, samp);
}

float4 SVT_SampleMipOr(FSvtDesc d, float2 pixelMip0, uint mip, SamplerState samp, float4 missColor)
{
    if (d.PoolFamily == SVT_FAMILY_R16F)
        return SVT_SampleMipOrPool(SvtPoolR16F, d, pixelMip0, mip, samp, missColor);
    if (d.PoolFamily == SVT_FAMILY_RGBA8)
        return SVT_SampleMipOrPool(SvtPoolRGBA8, d, pixelMip0, mip, samp, missColor);
    // BC 族必须在这里也有分支: 材质节点 Pool=Auto 时生成的就是本函数 (无后缀入口),
    // 少一个族就会在"未驻留上溯"这一步直接返回 missColor —— 表现为整张图恒洋红,
    // 与页是否驻留无关, 极难归因。列表务必与下方 SVT_DEFINE_POOL_FAMILY 保持一致。
    if (d.PoolFamily == SVT_FAMILY_BC1)
        return SVT_SampleMipOrPool(SvtPoolBC1, d, pixelMip0, mip, samp, missColor);
    if (d.PoolFamily == SVT_FAMILY_BC3)
        return SVT_SampleMipOrPool(SvtPoolBC3, d, pixelMip0, mip, samp, missColor);
    if (d.PoolFamily == SVT_FAMILY_BC5)
        return SVT_SampleMipOrPool(SvtPoolBC5, d, pixelMip0, mip, samp, missColor);
    if (d.PoolFamily == SVT_FAMILY_BC7)
        return SVT_SampleMipOrPool(SvtPoolBC7, d, pixelMip0, mip, samp, missColor);
    return missColor;
}

float4 SVT_SampleMip(FSvtDesc d, float2 pixelMip0, uint mip, SamplerState samp)
{
    return SVT_SampleMipOr(d, pixelMip0, mip, samp, SVT_MISS_COLOR);
}

// ---------------------------------------------------------------------------
// 编译期选池入口 (调用方明确知道格式族时优先用这组)
//
// 大多数采样点在写代码时就定了池: 高度永远在 R16F 族, 法线/idmap 永远在 RGBA8 族。
// 这种地方不该再为一次采样付一次 d.PoolFamily 比较 —— 用下面的 _Xxx 后缀版,
// 池数组在编译期就绑死, 生成的代码里没有格式分支。
//
// 为什么不用 HLSL 模板 (template<uint FAMILY> 特化):
//   "模板 + 非类型参数"要 SM6.6 以上的 DXC 才稳; fxc (SM5.0) 即便实参是编译期常量
//   也不做真特化, 分支照样生成。本工程的 shader 要同时跑 fxc 兼容面, 所以退化成
//   具名后缀函数 —— 效果等价于手写 N 份, 但新增格式族仍然只加一行。
//
// 新增一个格式族 = 三处:
//   1) C# SvtDefine.cs 的 ESvtPoolFamily 加枚举 (编译期注入成 ESvtPoolFamily_Xxx,
//      本文件顶部再别名成 SVT_FAMILY_Xxx)
//   2) 上方加一张 Texture2DArray 池声明
//   3) 文件下方的 SVT_DEFINE_POOL_FAMILY 列表加一行
//
// 生成的三组入口 (与动态版一一对应, 只是池编译期选定):
//   SVT_SampleFamily_Xxx(d, phys, hitMip, hitPage, pixelMip0, samp)   已命中页内采样
//   SVT_SampleMip_Xxx(d, pixelMip0, mip, samp, missColor)             指定 mip + 自动上溯
//   SVT_SampleLevel_Xxx(texId, uv, mip, samp, missColor)              texId 索引版 (VS 常用)
// 缺页兜底值语义与动态版完全一致: 上游整条祖先链都没页时返回 missColor。
// ---------------------------------------------------------------------------
#define SVT_DEFINE_POOL_FAMILY(FAMILY, POOL)                                                           \
    float4 SVT_SampleFamily_##FAMILY(FSvtDesc d, uint phys, uint hitMip, int2 hitPage,                  \
                                     float2 pixelMip0, SamplerState samp)                               \
    {                                                                                                  \
        return SVT_SamplePoolAt(POOL, d, phys, hitMip, hitPage, pixelMip0, samp);                      \
    }                                                                                                  \
    float4 SVT_SampleMip_##FAMILY(FSvtDesc d, float2 pixelMip0, uint mip,                               \
                                  SamplerState samp, float4 missColor)                                  \
    {                                                                                                  \
        return SVT_SampleMipOrPool(POOL, d, pixelMip0, mip, samp, missColor);                          \
    }                                                                                                  \
    float4 SVT_SampleLevel_##FAMILY(uint texId, float2 uv, uint mip,                                    \
                                    SamplerState samp, float4 missColor)                               \
    {                                                                                                  \
        if (texId == SVT_TEXID_INVALID)                                                                \
            return missColor;                                                                          \
        FSvtDesc dFam = SvtDescs[texId];                                                                \
        float2 pixelFam = uv * float2(max(dFam.TexW, 1u), max(dFam.TexH, 1u));                         \
        return SVT_SampleMipOrPool(POOL, dFam, pixelFam, mip, samp, missColor);                        \
    }

SVT_DEFINE_POOL_FAMILY(R16F,  SvtPoolR16F)
SVT_DEFINE_POOL_FAMILY(RGBA8, SvtPoolRGBA8)
SVT_DEFINE_POOL_FAMILY(BC1,   SvtPoolBC1)
SVT_DEFINE_POOL_FAMILY(BC3,   SvtPoolBC3)
SVT_DEFINE_POOL_FAMILY(BC5,   SvtPoolBC5)
SVT_DEFINE_POOL_FAMILY(BC7,   SvtPoolBC7)

/// <summary>
/// 完整 SVT 采样: 自动 mip + 两级之间 lerp (仅 PS, 内部有 ddx/ddy)。
/// 整条祖先链都没驻留时返回 missColor —— 采样值会被当索引/高度用时必须传兜底值。
/// </summary>
float4 SVT_SampleOr(uint texId, float2 uv, SamplerState samp, float4 missColor)
{
    if (texId == SVT_TEXID_INVALID)
        return missColor;
    FSvtDesc d = SvtDescs[texId];
    float2 pixel = uv * float2(max(d.TexW, 1u), max(d.TexH, 1u));

    float mipF = SVT_ComputeMipLevel(d, uv);
    mipF = clamp(mipF, 0.0, (float)max((int)max(d.MipCount, 1u) - 1, 0));

    uint m0 = (uint)floor(mipF);
    uint m1 = min(m0 + 1, max(d.MipCount, 1u) - 1);
    float frac = mipF - (float)m0;

    float4 c0 = SVT_SampleMipOr(d, pixel, m0, samp, missColor);
    if (frac <= 0.001 || m1 == m0)
        return c0;
    float4 c1 = SVT_SampleMipOr(d, pixel, m1, samp, missColor);
    return lerp(c0, c1, frac);
}

// ---------------------------------------------------------------------------
// 编译期族锁定版完整采样 (材质节点按 ESvtSamplePool 选择入口名):
//   SVT_Sample_R16F / SVT_Sample_RGBA8 / SVT_Sample_BC1|BC3|BC5|BC7 —— 与 SVT_SampleOr 同义, 但池在编译期选定,
//   不做运行期 PoolFamily 分支。material 图节点用 PoolFamily 选族时会生成这些后缀名。
//
// 与动态版一一对应的重载:
//   (texId, uv, samp, missColor) / (texId, uv, samp) / (texId, uv) / (texId, uv, out rgb, out a)
// ---------------------------------------------------------------------------
#define SVT_DEFINE_POOL_FAMILY_SAMPLE(FAMILY)                                                          \
    float4 SVT_Sample_##FAMILY(uint texId, float2 uv, SamplerState samp, float4 missColor)             \
    {                                                                                                  \
        if (texId == SVT_TEXID_INVALID)                                                                \
            return missColor;                                                                          \
        FSvtDesc d = SvtDescs[texId];                                                                  \
        float2 pixel = uv * float2(max(d.TexW, 1u), max(d.TexH, 1u));                                  \
        float mipF = SVT_ComputeMipLevel(d, uv);                                                       \
        mipF = clamp(mipF, 0.0, (float)max((int)max(d.MipCount, 1u) - 1, 0));                          \
        uint m0 = (uint)floor(mipF);                                                                   \
        uint m1 = min(m0 + 1, max(d.MipCount, 1u) - 1);                                                \
        float frac = mipF - (float)m0;                                                                 \
        float4 c0 = SVT_SampleMip_##FAMILY(d, pixel, m0, samp, missColor);                             \
        if (frac <= 0.001 || m1 == m0)                                                                 \
            return c0;                                                                                 \
        float4 c1 = SVT_SampleMip_##FAMILY(d, pixel, m1, samp, missColor);                             \
        return lerp(c0, c1, frac);                                                                     \
    }                                                                                                  \
    float4 SVT_Sample_##FAMILY(uint texId, float2 uv, SamplerState samp)                               \
    {                                                                                                  \
        return SVT_Sample_##FAMILY(texId, uv, samp, SVT_MISS_COLOR);                                   \
    }                                                                                                  \
    float4 SVT_Sample_##FAMILY(uint texId, float2 uv)                                                  \
    {                                                                                                  \
        return SVT_Sample_##FAMILY(texId, uv, Samp_SvtLinear, SVT_MISS_COLOR);                         \
    }                                                                                                  \
    float4 SVT_Sample_##FAMILY(uint texId, float2 uv, out float3 outRgb, out float a)                  \
    {                                                                                                  \
        float4 clr = SVT_Sample_##FAMILY(texId, uv);                                                   \
        outRgb = clr.rgb;                                                                              \
        a = clr.a;                                                                                     \
        return clr;                                                                                    \
    }

SVT_DEFINE_POOL_FAMILY_SAMPLE(R16F)
SVT_DEFINE_POOL_FAMILY_SAMPLE(RGBA8)
SVT_DEFINE_POOL_FAMILY_SAMPLE(BC1)
SVT_DEFINE_POOL_FAMILY_SAMPLE(BC3)
SVT_DEFINE_POOL_FAMILY_SAMPLE(BC5)
SVT_DEFINE_POOL_FAMILY_SAMPLE(BC7)

/// <summary>缺页返回洋红: 只适合直接上屏 / 调试</summary>
float4 SVT_Sample(uint texId, float2 uv, SamplerState samp)
{
    return SVT_SampleOr(texId, uv, samp, SVT_MISS_COLOR);
}

/// <summary>默认采样器版本</summary>
float4 SVT_Sample(uint texId, float2 uv)
{
    return SVT_SampleOr(texId, uv, Samp_SvtLinear, SVT_MISS_COLOR);
}

/// <summary>指定 mip 采样 (不自动算 mip): VS / 调试 / 探针用, 不含导数</summary>
float4 SVT_SampleLevel(uint texId, float2 uv, uint mip, SamplerState samp)
{
    if (texId == SVT_TEXID_INVALID)
        return SVT_MISS_COLOR;
    FSvtDesc d = SvtDescs[texId];
    float2 pixel = uv * float2(max(d.TexW, 1u), max(d.TexH, 1u));
    return SVT_SampleMip(d, pixel, mip, samp);
}

/// <summary>
/// 带兜底值的指定 mip 采样. "采样值当索引/常量用" 的图必须走这个:
/// 缺页时返回 fallback 而不是洋红 (例如 idmap 的洋红 r=1 会变成越界索引 255).
/// </summary>
float4 SVT_SampleLevelOr(uint texId, float2 uv, uint mip, SamplerState samp, float4 fallback)
{
    if (texId == SVT_TEXID_INVALID)
        return fallback;
    FSvtDesc d = SvtDescs[texId];
    float2 pixel = uv * float2(max(d.TexW, 1u), max(d.TexH, 1u));
    return SVT_SampleMipOr(d, pixel, mip, samp, fallback);
}

// ===========================================================================
// Feedback
//
// 请求列表布局 (ByteAddressBuffer, 与 C# 侧 TtSvtFeedback 逐字段一致):
//   [0]              : 请求计数 (InterlockedAdd)
//   [4 + slot*16 ..] : TexId / Mip / PageX / PageY 各 4 字节
// 全部用 raw (ByteAddress) 视图: C# 侧 TtGpuBuffer<uint> 的 UAV 就是 raw view,
// 声明成 RWStructuredBuffer 会和 raw 视图的 stride 校验对不上。
// ===========================================================================
#define SVT_FEEDBACK_CAPACITY 1024u
#define SVT_FEEDBACK_ENTRY_BYTES 16u

// 三件套与 SvtPageTable 同级声明在本文件: 调用方只需 SVT_RequestPage(texId, uv),
// 不再把 control/requests/stamp 逐层透传。未绑定时 SRV 读回 0 / UAV 写入被丢弃,
// 只是这一帧不收集请求, 不影响画面。
// Control 在 PS 侧只读 (帧戳); CS_SvtFeedbackResetScratch 另有一个 RW 视图 (SvtResolve.cginc)。
ByteAddressBuffer           SvtFeedbackControl DX_AUTOBIND;
RWByteAddressBuffer         SvtFeedbackScratch DX_AUTOBIND;
RWTexture2DArray<uint>      SvtFeedbackStamp   DX_AUTOBIND;

struct FSvtRequest
{
    uint TexId;
    uint Mip;
    uint PageX;
    uint PageY;
};

/// <summary>
/// 把 uv 在屏幕上实际需要的 mip 页登记进请求列表 (未驻留才写)。PS 专用 (要写 UAV)。
/// 请求层级取 SVT_SampleOr 的 m0 (导数算出的 mip): 只请求 mip0 的话, 屏幕空间密度
/// 已经落到 mip3 的区域永远等不到 mip3 的页, 上溯到最粗一级仍无页 → 洋红。
/// stamp 是页级去重表 (R32_UINT Texture2DArray, 键 = (page, mip, Slice)), 存"最近一次请求的帧戳":
/// 同一帧内同一页只会被第一个命中的像素写进列表 —— 否则 1080p 一帧就能把列表冲爆。
/// 本帧戳由 CS_SvtFeedbackResetScratch 递增, PS 从 control[0] 读。
/// </summary>
void SVT_RequestPage(uint texId, float2 uv)
{
    // 未登记就不存在"这一页", 请求它只会把越界 texId 写进 feedback
    if (texId == SVT_TEXID_INVALID)
        return;
    FSvtDesc d = SvtDescs[texId];
    float2 pixel = uv * float2(max(d.TexW, 1u), max(d.TexH, 1u));
    uint lastMip = max(d.MipCount, 1u) - 1u;
    // 与 SVT_SampleOr 同一个口径: clamp 到 [0, MipCount-1] 再取整
    float mipF = clamp(SVT_ComputeMipLevel(d, uv), 0.0, (float)lastMip);
    uint mip = (uint)floor(mipF);
    // 页坐标必须在该 mip 的网格里算 (与 SVT_SampleMipOrPool 的 pixel * 2^-mip 完全一致)
    int2 page = SVT_PixelToPage(d, pixel * exp2(-(float)mip));

    // 这一级已驻留就不用再请求
    if (SVT_LoadPage(d, mip, page) != SVT_PAGE_NOT_RESIDENT)
        return;

    uint stampNow = SvtFeedbackControl.Load(0);
    uint prevStamp = 0;
    // 去重键带 mip: 第二维按 mip 摊开 (y + mip * MaxPageGrid, 高度 = MaxPageGrid * PageMipCount)。
    // 不同 mip 的页坐标会重合, 不带 mip 维时最粗那级和原级会互相吞掉请求。
    uint stampY = (uint)page.y + mip * (uint)SVT_MAX_PAGE_GRID;
    InterlockedExchange(SvtFeedbackStamp[uint3((uint)page.x, stampY, d.Slice)], stampNow, prevStamp);
    if (prevStamp == stampNow)
        return;

    uint slot = 0;
    SvtFeedbackScratch.InterlockedAdd(0, 1u, slot);
    if (slot >= SVT_FEEDBACK_CAPACITY)
        return;

    uint off = 4 + slot * SVT_FEEDBACK_ENTRY_BYTES;
    SvtFeedbackScratch.Store(off + 0, texId);
    SvtFeedbackScratch.Store(off + 4, mip);
    SvtFeedbackScratch.Store(off + 8, (uint)page.x);
    SvtFeedbackScratch.Store(off + 12, (uint)page.y);
}

/// <summary>
/// PS 专用便捷入口: 先把 uv 可视页登记为缺页请求, 再按自动 mip 采样。
/// 只在"采样即希望流送"的地方用 (材料采样节点); 同一页多次调用由 stamp 去重。
/// missColor 语义同 SVT_SampleOr: 采样值当索引/高度用时必须传兜底值。
/// </summary>
float4 SVT_SampleAndRequest(uint texId, float2 uv, SamplerState samp, float4 missColor)
{
    SVT_RequestPage(texId, uv);
    return SVT_SampleOr(texId, uv, samp, missColor);
}

float4 SVT_SampleAndRequest(uint texId, float2 uv)
{
    return SVT_SampleAndRequest(texId, uv, Samp_SvtLinear, SVT_MISS_COLOR);
}

// ---------------------------------------------------------------------------
// 材料采样节点入口 (out 参数约定与 SysFunction.cginc 的 Sample2D 完全一致:
// 返回值 = float4, 尾参 out float3 rgb / out float a 供节点拆分量连线)。
// 放在文件末尾是为了让上面带默认采样器/兜底值的重载都已声明, 避免前向引用。
//   · SVT_Sample            : 只采样, 不登记缺页
//   · SVT_SampleAndRequest  : 采样 + 登记缺页 (材料图里希望自动流送的用它)
// ---------------------------------------------------------------------------
float4 SVT_Sample(uint texId, float2 uv, out float3 outRgb, out float a)
{
    float4 clr = SVT_Sample(texId, uv);
    outRgb = clr.rgb;
    a = clr.a;
    return clr;
}

float4 SVT_SampleAndRequest(uint texId, float2 uv, out float3 outRgb, out float a)
{
    float4 clr = SVT_SampleAndRequest(texId, uv);
    outRgb = clr.rgb;
    a = clr.a;
    return clr;
}

// 编译期族锁定版 "采样 + 登记缺页" (材质节点的 SVT_SampleAndRequest 按 ESvtSamplePool 选族)
#define SVT_DEFINE_POOL_FAMILY_REQUEST(FAMILY)                                                         \
    float4 SVT_SampleAndRequest_##FAMILY(uint texId, float2 uv, SamplerState samp, float4 missColor)   \
    {                                                                                                  \
        SVT_RequestPage(texId, uv);                                                                    \
        return SVT_Sample_##FAMILY(texId, uv, samp, missColor);                                        \
    }                                                                                                  \
    float4 SVT_SampleAndRequest_##FAMILY(uint texId, float2 uv)                                        \
    {                                                                                                  \
        return SVT_SampleAndRequest_##FAMILY(texId, uv, Samp_SvtLinear, SVT_MISS_COLOR);               \
    }                                                                                                  \
    float4 SVT_SampleAndRequest_##FAMILY(uint texId, float2 uv, out float3 outRgb, out float a)        \
    {                                                                                                  \
        float4 clr = SVT_SampleAndRequest_##FAMILY(texId, uv);                                         \
        outRgb = clr.rgb;                                                                              \
        a = clr.a;                                                                                     \
        return clr;                                                                                    \
    }

SVT_DEFINE_POOL_FAMILY_REQUEST(R16F)
SVT_DEFINE_POOL_FAMILY_REQUEST(RGBA8)
SVT_DEFINE_POOL_FAMILY_REQUEST(BC1)
SVT_DEFINE_POOL_FAMILY_REQUEST(BC3)
SVT_DEFINE_POOL_FAMILY_REQUEST(BC5)
SVT_DEFINE_POOL_FAMILY_REQUEST(BC7)

#endif//__SVT_COMMON_H__
