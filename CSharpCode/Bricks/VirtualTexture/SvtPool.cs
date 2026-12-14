using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using EngineNS.NxRHI;

namespace EngineNS.Bricks.VirtualTexture
{
    /// <summary>
    /// 传给 shader 的虚拟纹理描述 (StructuredBuffer&lt;FSvtDesc&gt;, 索引 = 全局 texId)。
    ///
    /// HLSL 端不手写镜像: 这里标 [TtShaderDefine], 引擎在 shader 编译期把
    /// <c>struct FSvtDesc { ... }</c> 注入 GlobalDefine.cginc (CodingGuidelines §3.6)。
    /// 字段名带 m 前缀, 生成到 HLSL 时被剥掉, 所以 shader 里写的仍是 TexW / Slice 等裸名。
    ///
    /// tile 规格 (128+4) 与池层布局是全进程常量 (ESvtConstants), 不再逐纹理存,
    /// 因此这里只剩"这张纹理自己的"尺寸/网格信息。
    /// </summary>
    [EngineNS.Editor.ShaderCompiler.TtShaderDefine(ShaderName = "FSvtDesc")]
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct FSvtDesc
    {
        public uint mTexW;
        public uint mTexH;
        /// <summary>页表可覆盖的 mip 数 (<= TtSvtManager.PageMipCount); 更粗层级共用最后一级</summary>
        public uint mMipCount;
        /// <summary>页表 slice = 全局 texId (与 SvtDescs 的下标一致)</summary>
        public uint mSlice;
        /// <summary>mip0 的页网格尺寸</summary>
        public uint mGridW;
        public uint mGridH;
        /// <summary>页池格式族 (ESvtPoolFamily): 决定去哪一张 SvtPool* 数组里取 tile</summary>
        public uint mPoolFamily;
        /// <summary>预留</summary>
        public uint mFlags;
    }

    /// <summary>
    /// 池内的一个虚拟纹理: 占全局页表的一格 slice, 背后的 tile 数据从 .svtile 按页 seek
    /// 或从源纹理按页 GPU 拷贝。
    /// </summary>
    public sealed class TtSvtTexture : IDisposable
    {
        public uint TexId = uint.MaxValue;
        public RName Name;
        /// <summary>动态成员没有 RName, 日志/面板用这个</summary>
        public string DebugName;
        public TtSvtPool Pool;
        public TtSvtileReader Reader;
        /// <summary>
        /// 静态成员的读盘缓冲, 按 TileBytes 复用。一个 tile 可达几十 KB, 每页 new byte[] 直接落 LOH,
        /// 32 页/帧就是 MB 级垃圾。上传在渲染线程串行进行, 每成员一份足够。
        /// </summary>
        public byte[] TileScratch;
        /// <summary>
        /// 动态成员的 GPU 源纹理 (地形 height/normal/idmap 这类运行期程序化纹理)。
        /// 非空时页数据不走 .svtile, 而是从这张纹理按页区域拷贝。
        /// 源纹理的生命周期归调用方, 本类不释放。
        /// 存 native ITexture: 地形四张图是 TtSrView, 只能从这里拿 GetTexture()。
        /// </summary>
        public NxRHI.ITexture SrcTexture;
        /// <summary>
        /// 去重/换源用的 managed 身份 (TtTexture 或 TtSrView)。
        /// 不能拿 SrcTexture 做身份比较: 每次 GetBufferAsTexture() 都可能返回新的 wrapper 实例。
        /// </summary>
        public object SrcOwner;
        public bool IsDynamic => SrcTexture.IsValidPointer;

        public int Width, Height, MipCount;
        public uint GridW0, GridH0;
        /// <summary>强制常驻前 N 个 mip 的全部页</summary>
        public uint ForceResidentMips;
        public bool Streaming = true;

        public int GridW(int mip) => (int)Math.Max(1u, GridW0 >> mip);
        public int GridH(int mip) => (int)Math.Max(1u, GridH0 >> mip);

        public void Dispose()
        {
            Reader?.Dispose();
            Reader = null;
        }
    }

    /// <summary>
    /// 一 format 一张的物理页池 (Texture2DArray) + 池内 LRU 页面分配器。
    ///
    /// 结构:
    ///   · PageArray : Texture2DArray, 每层 PoolEdge x PoolEdge (16x16 个 TileEdge 见方的格子),
    ///                 层数 = clamp(预算 / 单层字节, 1, MaxLayers)。MipLevels = 1 ——
    ///                 硬件 mip 会对跨 tile 边界降采样, 污染相邻页。
    ///                 层数让容量突破单张 16384 边长上限, 扩容也不需要换描述符。
    ///   · 页表 / Descs / 请求队列 / texId 分配全在 TtSvtManager (全局唯一), 本类只负责
    ///     "把某个逻辑页放到池里哪一格"。
    ///
    /// phys 编码: layer * PoolLayerTiles + local, local 是层内 16x16 的线性格号。
    /// 0xFFFFFFFF = 未驻留。
    /// </summary>
    public sealed class TtSvtPool : IDisposable
    {
        // ---- 全进程常量 (唯一真源是 ESvtConstants) ----
        public const uint TileTexels = (uint)ESvtConstants.TileTexels;
        public const uint Border = (uint)ESvtConstants.TileBorder;
        public const uint TileEdge = (uint)ESvtConstants.TileEdge;
        public const uint TilesPerRow = (uint)ESvtConstants.PoolTilesPerRow;
        public const uint LayerTiles = (uint)ESvtConstants.PoolLayerTiles;
        public const uint PoolEdge = (uint)ESvtConstants.PoolEdge;
        public const uint MaxPageGrid = (uint)ESvtConstants.MaxPageGrid;

        /// <summary>单帧单池上传预算(页)</summary>
        public const uint MaxUploadPerTick = 32;
        /// <summary>层数上限: 2176 * 64 仍远小于 D3D 单维上限, 只是防止预算配错吃光显存</summary>
        public const uint MaxLayers = 64;
        public const uint PageNotResident = 0xFFFFFFFFu;

        public TtSvtManager Owner { get; private set; }
        public EPixelFormat Format { get; private set; }
        /// <summary>格式族: shader 端按它选 SvtPool* 数组</summary>
        public ESvtPoolFamily Family { get; private set; }
        public uint PoolSizeMB { get; private set; }

        // ---- 由 .svtile 头 / 格式推导的 tile 规格 ----
        public uint BlockBytes { get; private set; }
        public uint SrcRowBytes { get; private set; }
        public uint SrcTileRows { get; private set; }
        public uint TileBytes { get; private set; }

        // ---- 物理池布局 ----
        public uint Layers { get; private set; }
        /// <summary>= Layers * LayerTiles</summary>
        public uint Capacity { get; private set; }

        public NxRHI.TtTexture PageArray { get; private set; }
        public NxRHI.TtSrView PageArraySrv { get; private set; }

        public bool IsReady
        {
            get => mGpuCreated && PageArray != null;
        }
        public IReadOnlyList<TtSvtTexture> Textures
        {
            get => mTextures;
        }
        public int FreeTileCount
        {
            get => mFreeTiles.Count;
        }

        readonly List<TtSvtTexture> mTextures = new List<TtSvtTexture>();
        /// <summary>物理格 → 占用者 key, PageNotResident 表示空闲</summary>
        ulong[] mTileOwner;
        long[] mTileLastUse;
        Stack<uint> mFreeTiles = new Stack<uint>();
        /// <summary>本帧 Tick 开始时的上传计数, 用于算单池预算</summary>
        long mTickStartUploads;

        // ---- 统计 (编辑器面板/日志用) ----
        public long StatRequests;
        public long StatUploads;
        public long StatEvictions;
        public long StatAncestorFills;
        public long StatUploadBytes;
        public long StatLastTickUploads;

        /// <summary>GPU 资源已建 (池规格一旦确定就不再变)</summary>
        bool mGpuCreated;

        /// <summary>
        /// 池只按 format 分 (D3D12 一个 Texture2DArray 只能一种 format)。
        /// 页数据来自源纹理 GPU→GPU 按页拷贝, 不依赖任何资产描述。
        /// </summary>
        public TtSvtPool(TtSvtManager owner, EPixelFormat format, uint poolSizeMB)
        {
            Owner = owner;
            Format = format;
            Family = FamilyOf(format);
            PoolSizeMB = Math.Max(1u, poolSizeMB);
        }

        /// <summary>
        /// format → 池族。一个 Texture2DArray 只能一种 format, 所以不同 format 天然不同池;
        /// 这里进一步把"shader 里能用同一种声明采样"的 format 归到同一族槽位
        /// (SRV 的 Format 决定转换, HLSL 侧统一声明成 Texture2DArray&lt;float4&gt;)。
        ///
        /// BC1/BC3/BC5/BC7 各自一族: 块字节数不同 (BC1=8B, 其余 16B), 不能同池。
        /// 未压缩格式走 AddDynamicTexture 的逐字节 GPU 拷贝 (地形高度/颜色/idmap),
        /// BC 只能走 .svtile 静态切片。
        /// </summary>
        public static ESvtPoolFamily FamilyOf(EPixelFormat fmt)
        {
            switch (fmt)
            {
                case EPixelFormat.PXF_R16_FLOAT:
                    return ESvtPoolFamily.R16F;
                case EPixelFormat.PXF_R32_UINT:
                    return ESvtPoolFamily.R32Uint;
                case EPixelFormat.PXF_R16G16B16A16_FLOAT:
                case EPixelFormat.PXF_R32G32_FLOAT:
                case EPixelFormat.PXF_R32G32B32A32_FLOAT:
                    return ESvtPoolFamily.RGBA16F;
                case EPixelFormat.PXF_BC1_UNORM:
                case EPixelFormat.PXF_BC1_UNORM_SRGB:
                case EPixelFormat.PXF_BC1_TYPELESS:
                    return ESvtPoolFamily.BC1;
                case EPixelFormat.PXF_BC2_UNORM:
                case EPixelFormat.PXF_BC2_UNORM_SRGB:
                case EPixelFormat.PXF_BC2_TYPELESS:
                    return ESvtPoolFamily.BC2;
                case EPixelFormat.PXF_BC3_UNORM:
                case EPixelFormat.PXF_BC3_UNORM_SRGB:
                case EPixelFormat.PXF_BC3_TYPELESS:
                    return ESvtPoolFamily.BC3;
                case EPixelFormat.PXF_BC4_UNORM:
                case EPixelFormat.PXF_BC4_SNORM:
                case EPixelFormat.PXF_BC4_TYPELESS:
                    return ESvtPoolFamily.BC4;
                case EPixelFormat.PXF_BC5_UNORM:
                case EPixelFormat.PXF_BC5_SNORM:
                case EPixelFormat.PXF_BC5_TYPELESS:
                    return ESvtPoolFamily.BC5;
                case EPixelFormat.PXF_BC6H_UF16:
                case EPixelFormat.PXF_BC6H_SF16:
                case EPixelFormat.PXF_BC6H_TYPELESS:
                    return ESvtPoolFamily.BC6H;
                case EPixelFormat.PXF_BC7_UNORM:
                case EPixelFormat.PXF_BC7_UNORM_SRGB:
                case EPixelFormat.PXF_BC7_TYPELESS:
                    return ESvtPoolFamily.BC7;
                default:
                    return ESvtPoolFamily.RGBA8;
            }
        }

        /// <summary>shader 端是否已为该族声明了池数组 (没声明的族只能建池但采不到)</summary>
        public static bool IsFamilySamplable(ESvtPoolFamily family)
        {
            return family == ESvtPoolFamily.RGBA8 || family == ESvtPoolFamily.R16F ||
                   family == ESvtPoolFamily.BC1 || family == ESvtPoolFamily.BC3 ||
                   family == ESvtPoolFamily.BC5 || family == ESvtPoolFamily.BC7;
        }

        /// <summary>该族是否 BC 块压缩 (只有它们能走 .svtile 静态切片)</summary>
        public static bool IsBCFamily(ESvtPoolFamily family)
        {
            return family >= ESvtPoolFamily.BC1 && family <= ESvtPoolFamily.BC7;
        }

        public void Dispose()
        {
            foreach (var i in mTextures)
                i.Dispose();
            mTextures.Clear();
            // 属性不能传 ref, 拆成局部变量再写回
            var pageArraySrv = PageArraySrv;
            CoreSDK.DisposeObject(ref pageArraySrv);
            PageArraySrv = pageArraySrv;
            var pageArray = PageArray;
            CoreSDK.DisposeObject(ref pageArray);
            PageArray = pageArray;
            mTileOwner = null;
            mTileLastUse = null;
            mFreeTiles.Clear();
        }

        // ==================================================================
        // 每帧预算
        // ==================================================================
        /// <summary>由 manager 在本帧派发请求前调用</summary>
        public void BeginTick()
        {
            mTickStartUploads = StatUploads;
            StatLastTickUploads = 0;
        }
        /// <summary>由 manager 在本帧派发完请求后调用</summary>
        public void EndTick()
        {
            StatLastTickUploads = StatUploads - mTickStartUploads;
        }
        /// <summary>本帧还有上传额度</summary>
        public bool HasUploadBudget
        {
            get => StatUploads - mTickStartUploads < MaxUploadPerTick;
        }

        // ==================================================================
        // 注册虚拟纹理
        // ==================================================================
        /// <summary>
        /// 把一张 .srv 登记成池成员。返回 null 时 message 说明原因。
        /// 缺 .svtile 时会先调 cook 期切片器补一份 (编辑器内即点即用)。
        /// </summary>
        public TtSvtTexture AddTexture(RName srvAsset, bool streaming, uint forceResidentMips, out string message)
        {
            message = null;
            if (srvAsset == null)
            {
                message = "asset is null";
                return null;
            }
            foreach (var i in mTextures)
            {
                if (i.Name == srvAsset)
                {
                    message = $"already registered as texId={i.TexId}";
                    return i;
                }
            }

            var svtilePath = NxRHI.TtTextureCookManager.GetCookedSvtilePath(srvAsset);
            if (string.IsNullOrEmpty(svtilePath))
            {
                message = "no .svtile path (asset meta missing); open it in the editor once";
                return null;
            }
            // 不走 FileExists: 打包后 .svtile 可能只在 F2M 里 (apk/tpak), 宿主文件系统看不到。
            // 先试打开, 打不开才认为需要 cook (cook 本身只在编辑器/工具端可用)
            TtSvtileReader reader = null;
            string openError = null;
            try
            {
                reader = new TtSvtileReader(svtilePath);
            }
            catch (Exception e)
            {
                openError = e.Message;
            }
            if (reader == null)
            {
                if (NxRHI.TtTextureCookManager.CookSvtile(srvAsset, TileTexels, Border, out var cookMsg) == false)
                {
                    message = "svtile cook failed: " + cookMsg + " (open: " + openError + ")";
                    return null;
                }
                try
                {
                    reader = new TtSvtileReader(svtilePath);
                }
                catch (Exception e)
                {
                    message = "open svtile failed: " + e.Message;
                    return null;
                }
            }

            var hdr = reader.Header;
            if (hdr.Format != Format)
            {
                message = $"format mismatch: pool={Format} svtile={hdr.Format}";
                reader.Dispose();
                return null;
            }
            // tile 规格已全进程固定: 不一致的 .svtile 是旧格式, 必须重 cook 而不是迁就
            if (hdr.TileSize != TileTexels || hdr.Border != Border)
            {
                message = $"tile {hdr.TileSize}+{hdr.Border} != engine {TileTexels}+{Border}; rerun ExeCmd=svtile";
                reader.Dispose();
                return null;
            }
            if (hdr.MipCount > TtSvtManager.PageMipCount)
            {
                // 不是错误: 纹理 mip 比页表 mip 链长时, 更粗的层级共用最后一级页表 mip。
                // 这里仅记录一次, 实际成员 mip 数下面会钳到 PageMipCount。
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"SvtPool: {srvAsset.Name} mipCount={hdr.MipCount} clamps to page table mip chain {TtSvtManager.PageMipCount}");
            }
            var texMips = Math.Min(hdr.MipCount, TtSvtManager.PageMipCount);
            var gridW0 = (uint)Math.Max((int)hdr.TileColsX[0], 1);
            var gridH0 = (uint)Math.Max((int)hdr.TileColsY[0], 1);
            if (gridW0 > MaxPageGrid || gridH0 > MaxPageGrid)
            {
                message = $"page grid {gridW0}x{gridH0} exceeds page table {MaxPageGrid}";
                reader.Dispose();
                return null;
            }

            if (mGpuCreated == false)
            {
                if (CreateGpuResources(hdr.BlockBytes, hdr.RowBytes, hdr.TileRows, hdr.TileBytes, out message) == false)
                {
                    reader.Dispose();
                    return null;
                }
                mGpuCreated = true;
            }
            else if (hdr.TileBytes != TileBytes || hdr.BlockBytes != BlockBytes)
            {
                message = $"tile bytes mismatch: pool={TileBytes}B svtile={hdr.TileBytes}B";
                reader.Dispose();
                return null;
            }

            var tex = new TtSvtTexture
            {
                Name = srvAsset,
                Pool = this,
                Reader = reader,
                Width = (int)hdr.TexW,
                Height = (int)hdr.TexH,
                MipCount = (int)texMips,
                GridW0 = gridW0,
                GridH0 = gridH0,
                Streaming = streaming,
                ForceResidentMips = streaming ? Math.Min(forceResidentMips, texMips) : texMips,
            };
            if (Owner.RegisterTexture(tex, this, hdr.TexW, hdr.TexH, texMips, gridW0, gridH0) == false)
            {
                reader.Dispose();
                message = $"global texId exhausted ({Owner.TextureCount}/{TtSvtManager.TexIdCapacity})";
                return null;
            }
            mTextures.Add(tex);

            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                $"SvtPool: +tex{tex.TexId} {srvAsset.Name} ({hdr.Format} {hdr.TexW}x{hdr.TexH} mips={hdr.MipCount} " +
                $"grid={gridW0}x{gridH0}) pool={Format} layers={Layers} tiles={Capacity}");
            return tex;
        }

        /// <summary>
        /// 把一张运行期创建的 GPU 纹理登记成动态成员: 页数据由 <see cref="UploadTileFromSource"/>
        /// 从源纹理按页拷贝, 不走 .svtile。
        ///
        /// 只支持未压缩格式, 且源格式必须与本池一致 —— CopyTextureRegion 是物理字节拷贝,
        /// 格式不一致直接崩 (#874 COPYTEXTUREREGION_FORMATMISMATCH)。
        /// 动态成员只有 mip0, 更粗层级由采样端上溯祖先页回落。
        /// </summary>
        public TtSvtTexture AddDynamicTexture(TtTexture src, string debugName, bool streaming, out string message)
        {
            if (src == null)
            {
                message = "source texture is null";
                return null;
            }
            return AddDynamicTextureCore(src.mCoreObject, src, src.mCoreObject.Desc, debugName, streaming, out message);
        }

        /// <summary>
        /// TtSrView 重载: 地形 height/normal/idmap 都是 SRV (内部纹理拿不到 managed TtTexture)。
        /// 采样/拷贝源直接用 GetTexture() 返回的 native ITexture, 与 TtTexture 路径完全等价。
        /// </summary>
        public TtSvtTexture AddDynamicTexture(TtSrView src, string debugName, bool streaming, out string message)
        {
            if (src == null)
            {
                message = "source srview is null";
                return null;
            }
            var gpu = src.GetTexture();
            if (gpu.IsValidPointer == false)
            {
                message = "source srview has no texture";
                return null;
            }
            return AddDynamicTextureCore(gpu, src, gpu.Desc, debugName, streaming, out message);
        }

        TtSvtTexture AddDynamicTextureCore(NxRHI.ITexture srcGpu, object srcOwner, NxRHI.FTextureDesc srcDesc,
            string debugName, bool streaming, out string message)
        {
            message = null;
            if (srcGpu.IsValidPointer == false)
            {
                message = "source texture is null";
                return null;
            }
            if (srcDesc.Format != Format)
            {
                message = $"format mismatch: pool={Format} src={srcDesc.Format}";
                return null;
            }
            var bpp = BytesPerTexel(Format);
            if (bpp == 0)
            {
                message = $"dynamic member does not support format {Format}";
                return null;
            }
            foreach (var i in mTextures)
            {
                if (srcOwner != null && ReferenceEquals(i.SrcOwner, srcOwner))
                {
                    message = $"already registered as texId={i.TexId}";
                    return i;
                }
            }
            // 同名接管: level 卸载后重建拿的是新 SRV, 旧成员已不可用。
            // 不接管就会每次流式重建都占一个新 texId, 512 格很快用尽。
            // 动态成员都带 DebugName (SvtHeight_<terrain>_<x>_<z>), 同名就是同一层;
            // 静态成员 (.svtile 读出, Reader != null) 不能改源, 不参与接管。
            if (string.IsNullOrEmpty(debugName) == false && IsReady)
            {
                foreach (var i in mTextures)
                {
                    if (i == null || i.Reader != null || i.DebugName != debugName)
                        continue;
                    if (i.Width != (int)srcDesc.Width || i.Height != (int)srcDesc.Height)
                        continue;
                    i.SrcTexture = srcGpu;
                    i.SrcOwner = srcOwner;
                    ResyncMember(i);
                    message = $"adopted existing texId={i.TexId}";
                    return i;
                }
            }

            var gridW0 = (uint)Math.Max(1, (srcDesc.Width + (int)TileTexels - 1) / (int)TileTexels);
            var gridH0 = (uint)Math.Max(1, (srcDesc.Height + (int)TileTexels - 1) / (int)TileTexels);
            if (gridW0 > MaxPageGrid || gridH0 > MaxPageGrid)
            {
                message = $"page grid {gridW0}x{gridH0} exceeds page table {MaxPageGrid}";
                return null;
            }

            var rowBytes = TileEdge * bpp;
            var tileBytes = (rowBytes * TileEdge + 63u) / 64u * 64u;
            if (mGpuCreated == false)
            {
                if (CreateGpuResources(0, rowBytes, TileEdge, tileBytes, out message) == false)
                    return null;
                mGpuCreated = true;
            }
            else if (tileBytes != TileBytes)
            {
                message = $"tile bytes mismatch: pool={TileBytes}B dynamic={tileBytes}B";
                return null;
            }

            var tex = new TtSvtTexture
            {
                DebugName = debugName,
                Pool = this,
                SrcTexture = srcGpu,
                SrcOwner = srcOwner,
                Width = (int)srcDesc.Width,
                Height = (int)srcDesc.Height,
                MipCount = 1,
                GridW0 = gridW0,
                GridH0 = gridH0,
                Streaming = streaming,
                ForceResidentMips = 1,
            };
            if (Owner.RegisterTexture(tex, this, srcDesc.Width, srcDesc.Height, 1, gridW0, gridH0) == false)
            {
                message = $"global texId exhausted ({Owner.TextureCount}/{TtSvtManager.TexIdCapacity})";
                return null;
            }
            mTextures.Add(tex);

            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                $"SvtPool: +dyn{tex.TexId} {debugName} ({Format} {srcDesc.Width}x{srcDesc.Height} dynamic " +
                $"grid={gridW0}x{gridH0}) pool={Format} layers={Layers} tiles={Capacity}");
            return tex;
        }

        // ==================================================================
        // GPU 资源
        // ==================================================================
        /// <summary>非块压缩格式的每像素字节数; 0 = 不支持 (动态成员只支持未压缩格式)</summary>
        static uint BytesPerTexel(EPixelFormat fmt)
        {
            switch (fmt)
            {
                case EPixelFormat.PXF_R8_UNORM: return 1;
                case EPixelFormat.PXF_R8G8_UNORM:
                case EPixelFormat.PXF_R16_FLOAT: return 2;
                case EPixelFormat.PXF_R8G8B8A8_UNORM:
                case EPixelFormat.PXF_R8G8B8A8_UNORM_SRGB:
                case EPixelFormat.PXF_B8G8R8A8_UNORM:
                case EPixelFormat.PXF_R32_FLOAT:
                case EPixelFormat.PXF_R16G16_FLOAT: return 4;
                case EPixelFormat.PXF_R32G32_FLOAT:
                case EPixelFormat.PXF_R16G16B16A16_FLOAT: return 8;
                case EPixelFormat.PXF_R32G32B32A32_FLOAT: return 16;
                default: return 0;
            }
        }

        bool CreateGpuResources(uint blockBytes, uint rowBytes, uint tileRows, uint tileBytes, out string message)
        {
            message = null;
            BlockBytes = blockBytes;
            SrcRowBytes = rowBytes;
            SrcTileRows = tileRows;
            TileBytes = tileBytes;
            if (TileBytes == 0 || SrcRowBytes == 0 || SrcTileRows == 0)
            {
                message = "tile metrics are zero";
                return false;
            }

            // 层数按预算整除: 一层 = LayerTiles 个 TileEdge 见方的格子
            var poolBytes = (ulong)PoolSizeMB * 1024 * 1024;
            var layerBytes = (ulong)TileBytes * LayerTiles;
            var layers = (uint)Math.Min(poolBytes / layerBytes, (ulong)MaxLayers);
            if (layers < 1)
            {
                layers = 1;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"SvtPool: {Format} budget {PoolSizeMB}MB < one layer ({layerBytes / 1024}KB), " +
                    $"allocate 1 layer anyway (over budget)");
            }
            Layers = layers;
            Capacity = layers * LayerTiles;

            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            var poolDesc = new NxRHI.FTextureDesc();
            poolDesc.SetDefault();
            poolDesc.Usage = NxRHI.EGpuUsage.USAGE_DEFAULT;
            poolDesc.BindFlags = NxRHI.EBufferType.BFT_SRV;
            poolDesc.Format = Format;
            poolDesc.Width = PoolEdge;
            poolDesc.Height = PoolEdge;
            poolDesc.ArraySize = Layers;
            poolDesc.MipLevels = 1;
            PageArray = rc.CreateTexture(in poolDesc);
            if (PageArray == null)
            {
                message = $"create pool array {PoolEdge}x{PoolEdge}x{Layers} {Format} failed";
                return false;
            }
            PageArray.SetDebugName("SvtPoolArray");

            var poolSrvDesc = new NxRHI.FSrvDesc();
            poolSrvDesc.SetTexture2DArray();
            poolSrvDesc.Type = NxRHI.ESrvType.ST_Texture2DArray;
            poolSrvDesc.Format = Format;
            poolSrvDesc.Texture2DArray.MipLevels = 1;
            poolSrvDesc.Texture2DArray.FirstArraySlice = 0;
            poolSrvDesc.Texture2DArray.ArraySize = Layers;
            PageArraySrv = rc.CreateSRV(PageArray, in poolSrvDesc);
            if (PageArraySrv == null)
            {
                message = "create pool array srv failed";
                return false;
            }

            mTileOwner = new ulong[Capacity];
            mTileLastUse = new long[Capacity];
            for (uint i = 0; i < Capacity; i++)
            {
                mTileOwner[i] = PageNotResident;
                mFreeTiles.Push(Capacity - 1 - i);
            }

            if (IsFamilySamplable(Family) == false)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"SvtPool: format {Format} maps to family {Family}, which has no pool array in SvtCommon.cginc; " +
                    $"tiles will not be samplable until a shader-side Texture2DArray is added");
            }

            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                $"SvtPool: created format={Format} family={Family} tile={TileTexels}+{Border}*2 tileBytes={TileBytes}B " +
                $"layer={PoolEdge}x{PoolEdge} ({TilesPerRow}x{TilesPerRow}={LayerTiles} tiles) " +
                $"layers={Layers} capacity={Capacity} ({PoolSizeMB}MB budget)");
            return true;
        }

        // ==================================================================
        // 页分配 / 上传
        // ==================================================================
        /// <summary>
        /// 保证 (mip, tx, ty) 这一页驻留, 并可选先补祖先链。
        /// 返回 true 表示本调用真的上传了至少一页。
        /// </summary>
        internal bool EnsurePage(NxRHI.ICommandList cmd, TtSvtTexture tex, int mip, int tx, int ty, bool fillAncestors)
        {
            // 页号必须在成员自己的网格内: 越界坐标会让 PageRef 算到相邻 texId 的 slice 上
            // (请求可能来自上一帧的 feedback 或换源前的成员, 挡在这里而不是信任上游)
            if (tx < 0 || ty < 0 || tx >= tex.GridW(mip) || ty >= tex.GridH(mip))
                return false;
            ref var slot = ref Owner.PageRef(mip, tex.TexId, tx, ty, out _);
            if (slot != PageNotResident)
            {
                mTileLastUse[slot] = Owner.FrameNumber;
                return false;
            }

            var didUpload = false;
            if (fillAncestors && mip > 0)
            {
                var am = mip - 1;
                var ax = tx >> 1;
                var ay = ty >> 1;
                if (EnsurePage(cmd, tex, am, ax, ay, true))
                {
                    didUpload = true;
                    StatAncestorFills++;
                }
            }

            var phys = AllocTile();
            if (phys == uint.MaxValue)
                return didUpload;

            if (UploadTile(cmd, tex, mip, tx, ty, phys) == false)
            {
                mFreeTiles.Push(phys);
                mTileOwner[phys] = PageNotResident;
                return didUpload;
            }

            slot = phys;
            Owner.MarkPageTableDirty(mip, tex.TexId);
            mTileOwner[phys] = PackKey(tex.TexId, mip, (uint)tx, (uint)ty);
            mTileLastUse[phys] = Owner.FrameNumber;
            StatUploads++;
            return true;
        }

        /// <summary>
        /// 成员释放: 把它占着的物理格全部归还空闲栈 (页表 slice 由 TtSvtManager.ReleaseTexture 复位)。
        /// 不归还的话 level 卸载后这些格永远“看着被占”, 池容量被死成员吃掉, LRU 还会把活页当候选。
        /// </summary>
        public void FreeMember(TtSvtTexture tex)
        {
            if (tex == null)
                return;
            mTextures.Remove(tex);
            if (mTileOwner == null)
                return;
            var texId = tex.TexId;
            var freed = 0;
            for (uint phys = 0; phys < Capacity; phys++)
            {
                var owner = mTileOwner[phys];
                if (owner == PageNotResident)
                    continue;
                UnpackKey(owner, out var ownerTex, out _, out _, out _);
                if (ownerTex != texId)
                    continue;
                mTileOwner[phys] = PageNotResident;
                mFreeTiles.Push(phys);
                freed++;
            }
            if (freed > 0)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"SvtPool: release {tex.DebugName} texId={texId} freed={freed} tiles free={mFreeTiles.Count}/{Capacity}");
            }
        }

        uint AllocTile()
        {
            if (mFreeTiles.Count > 0)
            {
                var t = mFreeTiles.Pop();
                mTileOwner[t] = PageNotResident;
                return t;
            }

            // LRU 淘汰: 池容量上限是几千格, 线性扫一次可接受 (单帧最多淘汰 MaxUploadPerTick 次)
            uint victim = uint.MaxValue;
            long oldest = long.MaxValue;
            for (uint i = 0; i < Capacity; i++)
            {
                var owner = mTileOwner[i];
                if (owner == PageNotResident)
                    return i;
                if (mTileLastUse[i] < oldest)
                {
                    oldest = mTileLastUse[i];
                    victim = i;
                }
            }
            if (victim == uint.MaxValue)
                return uint.MaxValue;

            // 把被淘汰页在页表里标回未驻留
            UnpackKey(mTileOwner[victim], out var texId, out var mip, out var tx, out var ty);
            if (texId < Owner.TextureCount)
            {
                ref var slot = ref Owner.PageRef(mip, texId, (int)tx, (int)ty, out _);
                slot = PageNotResident;
                Owner.MarkPageTableDirty(mip, texId);
            }
            mTileOwner[victim] = PageNotResident;
            StatEvictions++;
            return victim;
        }

        unsafe bool UploadTile(NxRHI.ICommandList cmd, TtSvtTexture tex, int mip, int tx, int ty, uint phys)
        {
            // 动态成员没有 svtile, 页数据从 GPU 源纹理拷
            if (tex.IsDynamic)
                return UploadTileFromSource(cmd, tex, mip, tx, ty, phys);

            var hdr = tex.Reader.Header;
            var pageId = hdr.EncodePage(mip, (uint)tx, (uint)ty);
            if (tex.TileScratch == null || tex.TileScratch.Length < hdr.TileBytes)
                tex.TileScratch = new byte[hdr.TileBytes];
            if (tex.Reader.ReadTile(pageId, tex.TileScratch) == false)
                return false;

            var layer = phys / LayerTiles;
            var local = phys - layer * LayerTiles;
            var cellX = local % TilesPerRow;
            var cellY = local / TilesPerRow;

            var fp = new NxRHI.FSubResourceFootPrint();
            fp.SetDefault();
            fp.Format = Format;
            fp.X = (int)(cellX * TileEdge);
            fp.Y = (int)(cellY * TileEdge);
            fp.Z = 0;
            fp.Width = TileEdge;
            fp.Height = TileEdge;
            fp.Depth = 1;
            fp.RowPitch = SrcRowBytes;
            fp.TotalSize = SrcRowBytes * SrcTileRows;

            fixed (byte* p = tex.TileScratch)
            {
                // MipLevels = 1 时 subresource 下标 == array slice (DX12 按 subRes 拆层)
                PageArray.UpdateGpuData(cmd, layer, p, &fp);
            }
            StatUploadBytes += fp.TotalSize;
            return true;
        }

        struct ClampSeg
        {
            public int Src;
            public int DstOff;
            public int Len;
            // true = 源区间右侧/下侧越界的外推段: 源头只有 1 列(行) limit-1,
            // 需要拆成 Len 次宽度(高度) 1 的复制才能实现 clamp-to-edge
            public bool Repeat;
        }

        /// <summary>
        /// 把 [start, start+len) 按 [0, limit) 切成最多 3 段, 越界段钳到边缘 (0 或 limit-1)。
        /// 用于把源纹理外的 tile border 变成 clamp-to-edge 的边缘复制。
        /// 注意左侧段是真实数据 (Src=0), 右侧段是外推 (Src=limit-1, Repeat=true)。
        /// 结果写进调用方的栈上 buffer (max 3 段), 不产生托管分配。
        /// </summary>
        static int SplitClampedAxis(int start, int len, int limit, Span<ClampSeg> segs)
        {
            var count = 0;
            var a = Math.Max(start, 0);
            var b = Math.Min(start + len, limit);
            if (start < 0)
                segs[count++] = new ClampSeg { Src = 0, DstOff = 0, Len = a - start };
            if (b > a)
                segs[count++] = new ClampSeg { Src = a, DstOff = a - start, Len = b - a };
            if (start + len > limit)
                segs[count++] = new ClampSeg { Src = limit - 1, DstOff = b - start, Len = start + len - b, Repeat = true };
            return count;
        }

        /// <summary>
        /// 动态成员的上传: 从源纹理按页区域 GPU→GPU 拷贝 (同格式物理字节拷贝)。
        ///
        /// 源矩形 = 页矩形向外扩 Border (跨页 bilinear 靠它), 越界部分按 clamp-to-edge 复制边缘行/列
        /// —— 直接把越界 box 交给 D3D12 是未定义行为, 所以按 [左|中|右] x [上|中|下] 拆成最多 9 块。
        /// 内部页只需 1 块; 只有纹理四边的页才会拆成多块。
        ///
        /// 必须走 ICopyDraw 而不是 cmd.CopyTextureRegion: 只有 ICopyDraw::Commit 会先插
        /// GRS_CopyDst / GRS_CopySrc 的子资源状态转换 (见 NxDrawcall.cpp), 直接调 CopyTextureRegion
        /// 会让池纹理留在旧状态 (SRV), D3D12 直接命名管线断言。
        /// </summary>
        bool UploadTileFromSource(NxRHI.ICommandList cmd, TtSvtTexture tex, int mip, int tx, int ty, uint phys)
        {
            var src = tex.SrcTexture;
            if (src.IsValidPointer == false || mip != 0)
                return false;   // 动态成员只有 mip0 页, 更粗层级由采样端上溯祖先页回落

            // 源尺寸取成员登记时的快照: SrcTexture 是 native ITexture, 不再反查 desc
            var srcW = Math.Max(1, tex.Width);
            var srcH = Math.Max(1, tex.Height);

            var layer = phys / LayerTiles;
            var local = phys - layer * LayerTiles;
            var dstX0 = (int)(local % TilesPerRow) * (int)TileEdge;
            var dstY0 = (int)(local / TilesPerRow) * (int)TileEdge;
            var ox = tx * (int)TileTexels - (int)Border;
            var oy = ty * (int)TileTexels - (int)Border;

            // 轴拆分结果用栈上 buffer (最多 3 段), 避免每页两次 List 分配
            Span<ClampSeg> xs = stackalloc ClampSeg[3];
            Span<ClampSeg> ys = stackalloc ClampSeg[3];
            var xsCount = SplitClampedAxis(ox, (int)TileEdge, srcW, xs);
            var ysCount = SplitClampedAxis(oy, (int)TileEdge, srcH, ys);
            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            for (var xi = 0; xi < xsCount; xi++)
            {
                var sx = xs[xi];
                for (var yi = 0; yi < ysCount; yi++)
                {
                    var sy = ys[yi];
                    // 外推段只取 1 列/行源, 需要逐列(逐行)复制成相同的边界值
                    var nx = sx.Repeat ? sx.Len : 1;
                    var ny = sy.Repeat ? sy.Len : 1;
                    var w = sx.Repeat ? 1 : sx.Len;
                    var h = sy.Repeat ? 1 : sy.Len;
                    for (var iy = 0; iy < ny; iy++)
                    {
                        for (var ix = 0; ix < nx; ix++)
                        {
                            var cp = rc.CreateCopyDraw();
                            cp.Mode = NxRHI.ECopyDrawMode.CDM_Texture2Texture;
                            cp.BindTextureSrc(src);
                            cp.BindTextureDest(PageArray);
                            cp.SrcSubResource = 0;
                            // 池是 Texture2DArray (MipLevels=1): subresource 下标 == array slice
                            cp.DestSubResource = layer;
                            cp.DstX = (uint)(dstX0 + sx.DstOff + (sx.Repeat ? ix : 0));
                            cp.DstY = (uint)(dstY0 + sy.DstOff + (sy.Repeat ? iy : 0));
                            cp.DstZ = 0;
                            ref var fp = ref cp.FootPrint;
                            fp.X = sx.Src;
                            fp.Y = sy.Src;
                            fp.Z = 0;
                            fp.Width = (uint)w;
                            fp.Height = (uint)h;
                            fp.Depth = 1;
                            // 记录器的 mDrawcallArray 是 AutoRef<IGpuDraw>, push 之后即可释放 C# 包装
                            cmd.PushGpuDraw(cp.mCoreObject);
                            cp.Dispose();
                        }
                    }
                }
            }

            StatUploadBytes += TileBytes;
            return true;
        }

        /// <summary>
        /// 源纹理内容被改了 (地形雕刻/材质笔刷): 已驻留的页全部重灌。
        /// 没驻留的页不必管 —— 下一次 EnsurePage 会拷到最新内容。
        /// </summary>
        public int ResyncMember(TtSvtTexture tex)
        {
            if (tex == null || tex.IsDynamic == false || IsReady == false)
                return 0;
            var count = 0;
            using (var tsCmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Transfer, "SvtPoolResync"))
            {
                var cmd = tsCmd.CmdList;
                for (var mip = 0; mip < tex.MipCount; mip++)
                {
                    var gw = tex.GridW(mip);
                    var gh = tex.GridH(mip);
                    for (var y = 0; y < gh; y++)
                    {
                        for (var x = 0; x < gw; x++)
                        {
                            ref var slot = ref Owner.PageRef(mip, tex.TexId, x, y, out _);
                            if (slot == PageNotResident)
                                continue;
                            if (UploadTile(cmd, tex, mip, x, y, slot))
                                count++;
                        }
                    }
                }
            }
            return count;
        }

        /// <summary>
        /// 源纹理被整个换掉 (地形编辑重建 SRV): 换掉拷贝源并把已驻留页重灌。
        /// 尺寸必须与登记时一致 —— 尺寸变了就改变页网格, 当前池不支持。
        /// </summary>
        public bool ReplaceDynamicSource(TtSvtTexture tex, TtSrView srv, string debugName = null)
        {
            if (tex == null || srv == null || IsReady == false)
                return false;
            var gpu = srv.GetTexture();
            if (gpu.IsValidPointer == false)
                return false;
            var desc = gpu.Desc;
            if ((int)desc.Width != tex.Width || (int)desc.Height != tex.Height)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"SvtPool: {tex.DebugName} resize {tex.Width}x{tex.Height} -> {desc.Width}x{desc.Height} is unsupported, keep old source");
                return false;
            }
            tex.SrcTexture = gpu;
            tex.SrcOwner = srv;
            if (string.IsNullOrEmpty(debugName) == false)
                tex.DebugName = debugName;
            ResyncMember(tex);
            return true;
        }

        /// <summary>诊断: RequestRect 的 UV 矩形与页范围只打前几次, 确认 CPU 请求真的铺开了整层</summary>
        static int sRectLogCount = 0;

        /// <summary>
        /// 把 uv 矩形覆盖到的页全部登记为请求 (地形可见 patch 的 CPU 侧页请求)。
        /// uv 是纹理空间 (0..1), mip 只支持 0 (动态成员只有 mip0)。
        /// </summary>
        public void RequestRect(TtSvtTexture tex, float u0, float v0, float u1, float v1, int mip = 0)
        {
            if (tex == null || mip < 0 || mip >= tex.MipCount)
                return;
            var gw = tex.GridW(mip);
            var gh = tex.GridH(mip);
            var x0 = Math.Clamp((int)Math.Floor(Math.Min(u0, u1) * gw), 0, gw - 1);
            var x1 = Math.Clamp((int)Math.Floor(Math.Max(u0, u1) * gw), 0, gw - 1);
            var y0 = Math.Clamp((int)Math.Floor(Math.Min(v0, v1) * gh), 0, gh - 1);
            var y1 = Math.Clamp((int)Math.Floor(Math.Max(v0, v1) * gh), 0, gh - 1);
            if (sRectLogCount < 12)
            {
                sRectLogCount++;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"SvtRect: tex={tex.DebugName} id={tex.TexId} mip={mip} grid={gw}x{gh} " +
                    $"uv=({u0:F3},{v0:F3})-({u1:F3},{v1:F3}) pages=({x0},{y0})-({x1},{y1})");
            }
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                    Owner.RequestPage(tex, mip, (uint)x, (uint)y);
            }
        }

        /// <summary>
        /// 尾部粗 mip 常驻的页数上限: 页数 ≤ 这个值的层级整层灌满。
        /// 取 16 → 覆盖 4x4 网格及更粗的层级 (对 1024 纹理就是 mip3..5 共 6 页)。
        /// </summary>
        public const int TailResidentMaxPages = 16;

        /// <summary>
        /// 把单个成员的常驻页一次性灌满 (不走每帧预算)。
        /// 两部分:
        ///   · ForceResidentMips 从 mip0 起的细 mip (动态成员首帧防缺页);
        ///   · 尾部粗 mip (页数 ≤ TailResidentMaxPages)。
        /// 尾部是必需的: shader 缺页时只往更粗 mip 上溯 (SVT_SampleMipOrPool 的 hitMip++),
        /// 走到 MipCount-1 还没页就返回洋红 SVT_MISS_COLOR; 而 feedback 只请求 mip0,
        /// 粗 mip 的页永远没人请求。只常驻 mip0 时, 任何 mip>=1 的像素 (球体轮廓/
        /// 极点/掠射面) 都会永久卡在洋红 —— 这不是 texId 的问题, 而是上溯链没有锚点。
        /// </summary>
        public int PreloadMember(TtSvtTexture tex)
        {
            if (tex == null || IsReady == false)
                return 0;
            var count = 0;
            using (var tsCmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Transfer, "SvtPoolPreloadMember"))
            {
                var cmd = tsCmd.CmdList;
                var mips = Math.Min((int)tex.ForceResidentMips, tex.MipCount);
                for (int mip = 0; mip < mips; mip++)
                    count += FillMip(cmd, tex, mip);
                count += FillTailMips(cmd, tex, mips);
                Owner.FlushPageTable(cmd);
            }
            return count;
        }

        /// <summary>把单个 mip 的整层页灌满, 返回实际上传的页数</summary>
        int FillMip(NxRHI.ICommandList cmd, TtSvtTexture tex, int mip)
        {
            var count = 0;
            var gw = tex.GridW(mip);
            var gh = tex.GridH(mip);
            for (int y = 0; y < gh; y++)
            {
                for (int x = 0; x < gw; x++)
                {
                    if (EnsurePage(cmd, tex, mip, x, y, false))
                        count++;
                }
            }
            return count;
        }

        /// <summary>
        /// 从最粗一级往上常驻页数很少的 mip, 直到某层页数超过上限。
        /// startMip 之前的层级已由 ForceResidentMips 处理, 这里只补尾部, 不重复灌。
        /// </summary>
        int FillTailMips(NxRHI.ICommandList cmd, TtSvtTexture tex, int startMip)
        {
            var count = 0;
            for (int mip = tex.MipCount - 1; mip >= startMip; mip--)
            {
                if (tex.GridW(mip) * tex.GridH(mip) > TailResidentMaxPages)
                    break;
                count += FillMip(cmd, tex, mip);
            }
            return count;
        }

        /// <summary>启动期把所有成员的常驻页全量灌满 (ForceResidentMips + 尾部粗 mip)</summary>
        public int PreloadForcedMips()
        {
            if (IsReady == false)
                return 0;
            var count = 0;
            using (var tsCmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Transfer, "SvtPoolPreload"))
            {
                var cmd = tsCmd.CmdList;
                foreach (var tex in mTextures)
                {
                    var mips = Math.Min((int)tex.ForceResidentMips, tex.MipCount);
                    for (int mip = 0; mip < mips; mip++)
                        count += FillMip(cmd, tex, mip);
                    count += FillTailMips(cmd, tex, mips);
                }
                Owner.FlushPageTable(cmd);
            }
            return count;
        }

        // ==================================================================
        // 请求去重 key (manager 与池共用同一编码)
        // ==================================================================
        internal static ulong PackKey(uint texId, int mip, uint tx, uint ty)
        {
            return ((ulong)texId << 40) | ((ulong)(uint)mip << 32) | ((ulong)(ty & 0xFFFF) << 16) | (tx & 0xFFFF);
        }
        internal static void UnpackKey(ulong key, out uint texId, out int mip, out uint tx, out uint ty)
        {
            texId = (uint)(key >> 40);
            mip = (int)((key >> 32) & 0xFF);
            ty = (uint)((key >> 16) & 0xFFFF);
            tx = (uint)(key & 0xFFFF);
        }
        /// <summary>粗 mip 优先: 先补全祖先页。静态字段, 避免每次 Tick 新建 Comparison 委托</summary>
        internal static readonly Comparison<ulong> CoarseMipFirst = static (a, b) =>
        {
            UnpackKey(a, out _ , out var ma, out _, out _);
            UnpackKey(b, out _, out var mb, out _, out _);
            return mb.CompareTo(ma);
        };
    }
}
