namespace EngineNS.Bricks.VirtualTexture
{
    /// <summary>
    /// SVT 全进程常量 (tile 规格 / 页池布局 / 页表网格)。
    ///
    /// 这里是**唯一真源**: C# 侧一律引用 (uint)ESvtConstants.Xxx, 不允许再写字面量;
    /// HLSL 侧由 [TtShaderDefine] 注入成 <c>#define ESvtConstants_Xxx</c>,
    /// 再由 SvtCommon.cginc 的 SVT_* 别名统一引用 (CodingGuidelines §3.6)。
    ///
    /// 规格固定 (128 + 4*2 = 136) 之后 shader 才能只声明一份池布局常量,
    /// 不必从 FSvtDesc 逐纹理读尺寸字段 —— 这也是页池能做成一张 Texture2DArray 的前提。
    /// </summary>
    [EngineNS.Editor.ShaderCompiler.TtShaderDefine(ShaderName = "ESvtConstants")]
    public enum ESvtConstants : uint
    {
        /// <summary>tile 载荷边长 (texel); .svtile 头必须与此一致, 否则需重 cook</summary>
        TileTexels = 128,
        /// <summary>tile 四周 border (texel, 跨页 bilinear 用)</summary>
        TileBorder = 4,
        /// <summary>tile 物理边长 = TileTexels + TileBorder * 2</summary>
        TileEdge = 136,
        /// <summary>页池每层横向/纵向格数</summary>
        PoolTilesPerRow = 16,
        /// <summary>页池每层格数 = PoolTilesPerRow²</summary>
        PoolLayerTiles = 256,
        /// <summary>页池每层边长 = PoolTilesPerRow * TileEdge</summary>
        PoolEdge = 2176,
        /// <summary>页表 mip0 网格边长 (所有虚拟纹理共用, 决定单纹理最大页数)</summary>
        MaxPageGrid = 32,
        /// <summary>全局虚拟纹理上限 = 页表 ArraySize; texId 在 [0, MaxTexIds) 内单调分配</summary>
        MaxTexIds = 512,
        /// <summary>
        /// 页表 mip 链长度 = 1 + log2(MaxPageGrid); 32x32 的满链只有 6 级。
        /// DXGI 对 32x32 纹理最多只允许 6 级 mip, 超过会让 CreateTexture 静默返回 null。
        /// feedback 去重表的 mip 维度也按这个值开 (见 SvtCommon.cginc 的 SVT_RequestPage)。
        /// </summary>
        PageMipCount = 6,
    }

    /// <summary>
    /// 页池格式族: 一个 Texture2DArray 只能装一种 format (D3D12 硬约束),
    /// 所以池按族分。HLSL 侧 SvtCommon.cginc 为每个族声明一张 Texture2DArray,
    /// 新增族 = 这里加枚举 + shader 加一张声明 + 绑定处加一行。
    ///
    /// BC 按具体格式一族 (BC1/BC3/BC5/BC7 …): 它们都是不同的 DXGI format,
    /// 物理布局与块字节数不同, 不可能进同一张池数组。srv 贴图 (平台 cook 过的本地
    /// 纹理资源) 走的就是这些族。
    ///
    /// RGBA8/R16F 是未压缩族, 给运行时生成的渲染产物用 (地形高度/颜色/idmap,
    /// 走 AddDynamicTexture 的 GPU→GPU 逐页拷贝); 材质侧不会把未压缩贴图丢进 SVT。
    /// </summary>
    [EngineNS.Editor.ShaderCompiler.TtShaderDefine(ShaderName = "ESvtPoolFamily")]
    public enum ESvtPoolFamily : uint
    {
        /// <summary>未压缩 8 位/通道族 (RGBA8 / B8G8R8A8, 地形颜色/idmap): 池声明为 Texture2DArray&lt;float4&gt;</summary>
        RGBA8 = 0,
        /// <summary>单通道 16 位浮点 (地形高度): 池声明为 Texture2DArray&lt;float4&gt;</summary>
        R16F = 1,
        /// <summary>16 位浮点 RGBA (预留, shader 尚未声明池)</summary>
        RGBA16F = 2,
        /// <summary>32 位无符号 (预留, shader 尚未声明池)</summary>
        R32Uint = 3,
        /// <summary>BC1 (color, 无 alpha, 8B/块): cooked srv 默认格式</summary>
        BC1 = 4,
        /// <summary>BC2 (预留, shader 尚未声明池)</summary>
        BC2 = 5,
        /// <summary>BC3 (color + alpha, 16B/块): 带 alpha 的颜色图</summary>
        BC3 = 6,
        /// <summary>BC4 (单通道, 预留, shader 尚未声明池)</summary>
        BC4 = 7,
        /// <summary>BC5 (双通道法线, 16B/块)</summary>
        BC5 = 8,
        /// <summary>BC6H (HDR 颜色, 预留, shader 尚未声明池)</summary>
        BC6H = 9,
        /// <summary>BC7 (高质量 color + alpha, 16B/块): 推荐的新贴图格式</summary>
        BC7 = 10,
    }
}
