using EngineNS.NxRHI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace EngineNS.Graphics.Pipeline
{
    [IO.TtConfig(Path = "graphics.jscfg")]
    public class TtGfxDeviceConfig : IO.IConfig
    {
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsReverseZ { get; set; } = true;
        [Rtti.Meta("")]
        public bool UseOctahedronNormal { get; set; } = true;
        [Flags]
        public enum ETextureAssetCompressType
        {
            None = 1,//不压缩，保存png的mip格式
            DXT = 1 << 1,//dxt压缩mip格式
            ASTC = 1 << 2,//astc压缩mip格式
            ETC2 = 1 << 3,//etc压缩mip格式
        }
        [Rtti.Meta("")]
        public ETextureAssetCompressType TextureAssetCompressType
        {
            get; set;
        } = ETextureAssetCompressType.DXT;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public bool EnableTextureStreaming { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public int TextureStreamingPoolMB { get; set; } = 1024;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public float TextureStreamingPoolTargetRatio { get; set; } = 0.9f;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public float TextureStreamingHysteresisSeconds { get; set; } = 15.0f;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public int TextureStreamingMinResidentLOD { get; set; } = 1;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public float TextureStreamingUpdateIntervalMS { get; set; } = 150.0f;
        /// <summary>
        /// 屏幕尺寸模型总开关（从属于 EnableTextureStreaming）。开启后由可见 mesh 的屏幕投影尺寸
        /// 推算 wanted mip。默认关闭：StreamingTexelFactor 尚未标定（缺省 1.0）时贸然开启会过度降级。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public bool TextureStreamingScreenSpace { get; set; } = false;
        /// <summary>
        /// 屏幕需求的可见新鲜度窗口（帧数）。RebalanceStreaming 用 nowFrame-demandFrame &lt;= 该值判定本周期可见。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public int TextureStreamingVisibilityFrames { get; set; } = 20;
        /// <summary>
        /// 裁剪节点采集屏幕需求的节流帧数。0=每帧采集；&gt;0 时每 N 帧采集一次以降低渲染线程开销。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("TextureStreaming")]
        public int TextureStreamingDemandThrottleFrames { get; set; } = 0;

        /// <summary>
        /// 请求 Linear Algebra(SM6.10) / 矩阵单元能力。开启后 DX12 会用
        /// ID3D12SDKConfiguration::SetSDKVersion 把本进程绑到 LinearAlgebraSdkPath 下的 Agility SDK preview core。
        /// 任何一步不满足(非 DX12 / 未开开发者模式 / core 缺失或过旧 / 硬件 tier 不支持)都会让
        /// GpuSystem 或 GpuDevice 创建直接失败，不做隐式降级。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("LinearAlgebra")]
        public bool EnableLinearAlgebra { get; set; } = false;
        /// <summary>
        /// 期望的 Agility SDK 版本号(例如 722)，必须与 LinearAlgebraSdkPath 下 D3D12Core.dll 自己导出的
        /// D3D12SDKVersion 一致或更小。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("LinearAlgebra")]
        public int LinearAlgebraSdkVersion { get; set; } = 722;
        /// <summary>
        /// preview core 所在目录，可写相对 exe 的路径或绝对路径；初始化时会统一转成 exe 相对形式，
        /// 因为 SetSDKVersion 只按 process exe 解析路径(绝对路径会假成功后炸在 CreateDevice)。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("LinearAlgebra")]
        public string LinearAlgebraSdkPath { get; set; } = "3rd\\native\\dx12sdk\\";
    }
    public partial class TtGfxDevice : TtModule<TtEngine>
    {
        TtGfxDeviceConfig mConfig;
        public TtGfxDeviceConfig Config
        {
            get
            {
                if (mConfig == null)
                {
                    mConfig = TtEngine.Instance.ConfigManager.GetConfig<TtGfxDeviceConfig>();
                }
                return mConfig;
            }
        }
        public override int GetOrder()
        {
            return 0;
        }
        public readonly NxRHI.TtRCmdQueue RenderQueue = new NxRHI.TtRCmdQueue();
        public override async Thread.Async.TtTask<bool> Initialize(TtEngine engine)
        {
            if(engine.Config.RHIType == NxRHI.ERhiType.RHI_VirtualDevice)
            {
                if (await InitGPU(engine, 0, NxRHI.ERhiType.RHI_VirtualDevice, IntPtr.Zero, engine.Config.HasDebugLayer, false) == false)
                {
                    return false;
                }
                return true;
            }

            var wtType = Rtti.TtTypeDesc.TypeOf(engine.Config.MainWindowType).SystemType;
            if (wtType == null)
            {
                wtType = typeof(EngineNS.Editor.TtMainEditorApplication);
            }
            SlateApplication = Rtti.TtTypeDescManager.CreateInstance(wtType) as TtSlateApplication;
            var winRect = engine.Config.MainWindow;

            if(engine.Config.SupportMultWindows)
            {
                if (false == SlateApplication.CreateNativeWindow(engine, "T3D", (int)winRect.X, (int)winRect.Y, (int)10, (int)10))
                {
                    return false;
                }
            }
            else
            {
                if (false == SlateApplication.CreateNativeWindow(engine, "T3D", (int)winRect.X, (int)winRect.Y, (int)winRect.Z, (int)winRect.W))
                {
                    return false;
                }
            }
            
            if (await InitGPU(engine, engine.Config.AdaperId, engine.Config.RHIType,
                SlateApplication.NativeWindow.SurfaceHandle, engine.Config.HasDebugLayer, engine.Config.UseRenderDoc) == false)
            {
                return false;
            }

            SlateRenderer = new EGui.Slate.TtBaseRenderer();
            await SlateRenderer.Initialize();

            //engine.Config.MainRPolicyName = RName.GetRName("UTest/testrendergraph.rpolicy");
            await SlateApplication.InitializeApplication(RenderContext, engine.Config.MainRPolicyName);
            var ws = SlateApplication.NativeWindow.WindowSize;
            SlateApplication.OnResize(ws.X, ws.Y);

            engine.TickableManager.AddTickable(TextureManager);

            await this.MeshPrimitiveManager.Initialize();
            await this.ClusteredMeshManager.Initialize();

            return true;
        }
        public bool IsRenderingFrame { get; private set; } = false;
        public void BeginFrame()
        {
            CbvUpdater.UpdateCBVs();
            IsRenderingFrame = true;
            RenderContext?.BeginFrame();
            // SVT 保底消费者: 编辑器里勾/取消 IsSvt、或纯空场景没有任何 SVT 使用者时,
            // 登记/注销队列也得有人消费 —— 有排队才推 (Tick 自身按帧去重, 地形已跑过就是 no-op)
            if (TtEngine.Instance.Config.Feature_UseSVT)
                TtEngine.Instance.SvtManager.TickPending();
        }
        public void EndFrame()
        {
            RenderContext?.EndFrame();
            IsRenderingFrame = false;
        }
        public override void TickModule(TtEngine engine)
        {
            if (PerFrameCBuffer != null)
            {
                var tm = engine.CurrentTick24BitMS;
                var timeOfSecend = (float)tm * 0.001f;
                PerFrameCBuffer.SetValue(TtCoreShaderBinder.TtPerFrameCBufferVarIndexer.Instance.Time, in timeOfSecend);
                var fracTime = (float)(tm % 1000) * 0.001f;
                PerFrameCBuffer.SetValue(TtCoreShaderBinder.TtPerFrameCBufferVarIndexer.Instance.TimeFracSecond, in fracTime);
                var timeSin = (float)Math.Sin(fracTime * Math.PI * 2);
                PerFrameCBuffer.SetValue(TtCoreShaderBinder.TtPerFrameCBufferVarIndexer.Instance.TimeSin, in timeSin);
                var timeCos = (float)Math.Cos(fracTime * Math.PI * 2);
                PerFrameCBuffer.SetValue(TtCoreShaderBinder.TtPerFrameCBufferVarIndexer.Instance.TimeCos, in timeCos);

                float elapsed = (float)engine.ElapseTickCountMS / 1000.0f;
                PerFrameCBuffer.SetValue(TtCoreShaderBinder.TtPerFrameCBufferVarIndexer.Instance.ElapsedTime, in elapsed);
            }
        }
        public override void TickLogic(TtEngine host)
        {
            RenderQueue.TickLogic(host.ElapsedSecond);
        }
        public override void TickRender(TtEngine host)
        {
            RenderQueue.TickRender(host.ElapsedSecond);
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTickSync;
        private static Profiler.TimeScope ScopeTickSync
        {
            get
            {
                if (mScopeTickSync == null)
                    mScopeTickSync = new Profiler.TimeScope(typeof(TtGfxDevice), nameof(TickSync));
                return mScopeTickSync;
            }
        }
        public void TickSync(TtEngine host)
        {
            using (new Profiler.TimeScopeHelper(ScopeTickSync))
            {
                TickSync_OnlySlate(host);

                AttachBufferManager.Tick();
                //RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATE_HEAP, bSetBreakOnId);
            }
        }
        public void TickSync_OnlySlate(TtEngine host)
        {
            if (TtEngine.Instance.GfxDevice.RenderContext == null)
                return;
            var testTime = Support.TtTime.GetTickCount();
            TtEngine.Instance.EventPoster.TickPostTickSyncEvents(testTime);
            TtEngine.Instance.GfxDevice.RenderContext.TickPostEvents();

            RenderQueue.TickSync(host.ElapsedSecond);
            //cbv在结束后更新，会导致下一帧的渲染使用了上一帧的cbv数据，提前到帧开始操作
            //CbvUpdater.UpdateCBVs();
        }
        public override void EndFrame(TtEngine engine)
        {
            
        }
        public override void Cleanup(TtEngine engine)
        {
            TtEngine.Instance.EventPoster.TickPostTickSyncEvents(long.MaxValue);

            DynamicSrvRegistry?.Cleanup();
            AttachBufferManager?.Dispose();
            TextureManager?.Cleanup();
            MaterialManager?.Dispose();
            MaterialManager = null;
            MaterialInstanceManager?.Cleanup();
            MaterialInstanceManager = null;

            PipelineManager.Cleanup();
            SamplerStateManager.Cleanup();
            RenderPassManager.Cleanup();
            InputLayoutManager.Cleanup();

            EffectManager.Dispose();

            HitproxyManager.Cleanup();
            
            SlateRenderer?.Cleanup();
            SlateRenderer = null;
            SlateApplication?.Cleanup();
            SlateApplication = null;

            Editor.ShaderCompiler.TtShaderCodeManager.Instance.Dispose();

            RenderContext.mCoreObject.TryFinalizeDevice(RenderSystem.mCoreObject);
            while (IGpuDevice.IsFinalized() == false)
            {
                AttachBufferManager.Tick();
                var testTime = Support.TtTime.GetTickCount();
                TtEngine.Instance.EventPoster.TickPostTickSyncEvents(testTime);
                RenderContext.GpuQueue.Flush(NxRHI.EQueueType.QU_ALL);
                RenderContext.TickPostEvents();
            }

            RenderContext = null;
            RenderSystem = null;
        }
        public static void DestroyRenderSystem(NxRHI.TtGpuSystem RenderSystem, NxRHI.TtGpuDevice RenderContext)
        {
            RenderContext?.Dispose();
            RenderContext = null;
            RenderSystem?.Dispose();
            RenderSystem = null;
#if PWindow || PMac
            SDL.SDL3.SDL_Quit();
#endif
        }
        public TtSlateApplication SlateApplication { get; set; }
        public NxRHI.TtGpuSystem RenderSystem { get; private set; }
        public NxRHI.TtGpuDevice RenderContext { get; private set; }
        public static string GetRenderDocPath(TtEngine engine)
        {
            // 优先使用引擎内置版本, 仓库自足且版本可控(3rd 与系统安装实测是同一份 dll);
            // 只有仓库里没有内置时才去找系统安装的 RenderDoc。
            var bundled = engine.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource) + "3rd/native/renderdoc/bin/renderdoc.dll";
            if (System.IO.File.Exists(bundled))
                return bundled;
#if PWindow
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
            {
                var systemRenderDoc = System.IO.Path.Combine(programFiles, "RenderDoc", "renderdoc.dll");
                if (System.IO.File.Exists(systemRenderDoc))
                    return systemRenderDoc;
            }
#endif
            return bundled;
        }
        /// <summary>
        /// 抓帧目录: &lt;Cache&gt;/renderdoc, 在这里确保存在。
        /// 当作 RenderDoc 模板用时调用方补尾分隔符 (RenderDoc 会在其后拼 "_capture_N_.rdc")。
        /// </summary>
        public static string GetRenderDocCaptureDirectory(TtEngine engine)
        {
            var directory = engine.FileManager.GetPath(IO.TtFileManager.ERootDir.Cache, IO.TtFileManager.ESystemDir.RenderDoc)
                .TrimEnd('/', '\\');
            System.IO.Directory.CreateDirectory(directory);
            return directory;
        }
        /// <summary>
        /// 用 RenderDoc UI 打开一个 .rdc。不要走 renderdoc.dll 的 LaunchReplayUI:
        /// 它只在 dll 自身所在目录里找 UI 可执行文件, 而仓库内置的 3rd/native/renderdoc/bin 只有 dll
        /// 没有 qrenderdoc.exe, 于是静默返回 0(native 侧只写 trace, 托管侧完全无感),
        /// 表现就是"抓帧成功但什么都不弹"。这里按 内置目录 -> 系统安装 -> .rdc 文件关联 依次找 UI。
        /// </summary>
        public static bool OpenRenderDocUI(TtEngine engine, string absRdcFile)
        {
            if (string.IsNullOrEmpty(absRdcFile) || !System.IO.File.Exists(absRdcFile))
                return false;
#if PWindow
            var candidates = new List<string>();
            var renderDocDll = GetRenderDocPath(engine);
            if (!string.IsNullOrEmpty(renderDocDll))
            {
                var dir = System.IO.Path.GetDirectoryName(renderDocDll);
                if (!string.IsNullOrEmpty(dir))
                    candidates.Add(System.IO.Path.Combine(dir, "qrenderdoc.exe"));
            }
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
                candidates.Add(System.IO.Path.Combine(programFiles, "RenderDoc", "qrenderdoc.exe"));
            foreach (var exe in candidates)
            {
                if (!System.IO.File.Exists(exe))
                    continue;
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(exe);
                    psi.ArgumentList.Add(absRdcFile);
                    System.Diagnostics.Process.Start(psi);
                    return true;
                }
                catch (System.Exception e)
                {
                    Profiler.Log.WriteException(e);
                }
            }
            // 兜底: 交给 .rdc 的默认打开方式(装过 RenderDoc 一般就有文件关联)
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(absRdcFile) { UseShellExecute = true });
                return true;
            }
            catch (System.Exception e)
            {
                Profiler.Log.WriteException(e);
            }
#endif
            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                $"RenderDoc: 无法自动打开 {absRdcFile}，请手动用 RenderDoc 打开。");
            return false;
        }
        /// <summary>
        /// SetSDKVersion 的 SDKPath 只按 process exe 目录解析(实测传绝对路径会返回 S_OK，但随后
        /// D3D12CreateDevice 永久失败且不回退 inbox core)，所以配置进来的路径一律先转成 exe 相对形式。
        /// 目录不存在或跨盘(无法用相对路径表达)时返回 null，由调用方判失败。
        /// </summary>
        static string ToExeRelativeSdkPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            var full = System.IO.Path.IsPathRooted(path)
                ? path
                : System.IO.Path.Combine(AppContext.BaseDirectory, path);
            full = System.IO.Path.GetFullPath(full);
            if (!System.IO.Directory.Exists(full))
                return null;
            var exeDir = System.IO.Path.GetFullPath(AppContext.BaseDirectory);
            var rel = System.IO.Path.GetRelativePath(exeDir, full);
            if (System.IO.Path.IsPathRooted(rel))
                return null;
            if (!rel.EndsWith("\\"))
                rel += "\\";
            return rel;
        }
        protected async System.Threading.Tasks.Task<bool> InitGPU(TtEngine engine, int Adapter, NxRHI.ERhiType rhi, IntPtr window, bool bDebugLayer, bool useRenderDoc)
        {
            if (TtEngine.Instance.PlayMode != EPlayMode.Game)
            {
                Editor.ShaderCompiler.TtShaderCodeManager.Instance.Initialize(RName.GetRName("shaders/", RName.ERNameType.Engine));
            }

            unsafe
            {
                //var sysDesc = new IRenderSystemDesc();
                //sysDesc.WindowHandle = window.ToPointer();
                //sysDesc.CreateDebugLayer = bDebugLayer ? 1 : 0;
                var gpuDesc = new NxRHI.FGpuSystemDesc();
                if (useRenderDoc)
                    gpuDesc.UseRenderDoc = 1;
                gpuDesc.CreateDebugLayer = bDebugLayer ? 1 : 0;
                gpuDesc.GpuBaseValidation = engine.Config.IsGpuBaseValidation ? 1 : 0;
                gpuDesc.WindowHandle = window.ToPointer();
                gpuDesc.RenderDocPath = VNameString.FromString(GetRenderDocPath(engine));
                gpuDesc.RenderDocCaptureTemplate = VNameString.FromString(GetRenderDocCaptureDirectory(engine) + "/");
                if (Config.EnableLinearAlgebra)
                {
                    var sdkPath = ToExeRelativeSdkPath(Config.LinearAlgebraSdkPath);
                    if (sdkPath == null)
                    {
                        Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                            $"LinearAlgebra: SDK path \"{Config.LinearAlgebraSdkPath}\" cannot be expressed relative to the exe directory");
                        return false;
                    }
                    gpuDesc.EnableLinearAlgebra = 1;
                    gpuDesc.SDKVersion = (uint)Config.LinearAlgebraSdkVersion;
                    gpuDesc.SDKPath = VNameString.FromString(sdkPath);
                }
                RenderSystem = NxRHI.TtGpuSystem.CreateGpuSystem(rhi, in gpuDesc);
                if (RenderSystem == null)
                    return false;

                var deviceNum = RenderSystem.NumOfContext;
                if (Adapter >= deviceNum)
                    return false;
                var rcDesc = new NxRHI.FGpuDeviceDesc();
                rcDesc.SetDefault();
                if (Adapter < 0)
                {
                    int AdapterScore = int.MinValue;
                    for (int i = 0; i < RenderSystem.NumOfContext; i++)
                    {
                        var caps = new NxRHI.FGpuDeviceDesc();
                        RenderSystem.GetDeviceDesc(i, ref caps);
                        var score = RenderSystem.GetAdapterScore(in caps);
                        if (score > AdapterScore)
                        {
                            Adapter = i;
                            AdapterScore = score;
                        }
                    }
                }
                RenderSystem.GetDeviceDesc(Adapter, ref rcDesc);
                rcDesc.IsGpuDred = engine.Config.IsGpuDred;
                rcDesc.IsAftermath = engine.Config.IsAftermath;
                rcDesc.CreateDebugLayer = bDebugLayer;
                //rcDesc.Han = window.ToPointer();
                rcDesc.AdapterId = (int)Adapter;
                rcDesc.RhiType = rhi;
                RenderContext = RenderSystem.CreateGpuDevice(in rcDesc);
                if (RenderContext == null)
                    return false;
                if (rhi == NxRHI.ERhiType.RHI_D3D12 && engine.Config.ShaderLanguage == NxRHI.EShaderLanguage.SL_DXIL)
                {
                    var caps = RenderContext.DeviceCaps;
                    // DXC cannot emit DXIL below SM 6.0. Linear Algebra requires SM 6.10.
                    var minimum = Config.EnableLinearAlgebra ? 10u : 0u;
                    if (caps.MaxShaderModelMajor < 6 || (caps.MaxShaderModelMajor == 6 && caps.MaxShaderModelMinor < minimum))
                    {
                        Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                            $"DXIL requires Shader Model 6.{minimum} for this configuration, device supports {caps.MaxShaderModelMajor}.{caps.MaxShaderModelMinor}.");
                        return false;
                    }
                }
                RenderContext.InitShaderGlobalEnv(engine);

                RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE, false);
                RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.DRAW_EMPTY_SCISSOR_RECTANGLE, false);
                RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.GPU_BASED_VALIDATION_INCOMPATIBLE_RESOURCE_STATE, false);
                RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CLEARDEPTHSTENCILVIEW_MISMATCHINGCLEARVALUE, false);
                RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CORRUPTED_PARAMETER2, false);
                RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.COMMAND_LIST_DRAW_VERTEX_BUFFER_NOT_SET, false);
                RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.EMPTY_DISPATCH, false); 
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATE_COMMANDLIST12, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.DESTROY_COMMANDLIST12, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATE_RESOURCE, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.DESTROY_RESOURCE, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATE_HEAP, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.DESTROY_HEAP, false);                
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATE_COMMANDALLOCATOR, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATE_DESCRIPTORHEAP, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATE_PIPELINESTATE, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATE_QUERYHEAP, false);
                //RenderContext.ShowDX12DeviceMessage(NxRHI.EDx12MessageId.CREATEGRAPHICSPIPELINESTATE_RENDERTARGETVIEW_NOT_SET, false);

                RenderContext.SetDX12BreakOnId(EDx12MessageId.COMMAND_LIST_OUTOFMEMORY, true);
                
                RenderContext.SetDX12BreakOnId(EDx12MessageId.COMMAND_ALLOCATOR_SYNC, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.COMMAND_LIST_CLOSED, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.COMMAND_ALLOCATOR_RESET, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.RENDER_TARGET_FORMAT_MISMATCH_PIPELINE_STATE, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.INVALID_SUBRESOURCE_STATE, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.MAP_INVALIDHEAP, true);
                //RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATEGRAPHICSPIPELINESTATE_RENDERTARGETVIEW_NOT_SET, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATEUNORDEREDACCESSVIEW_INVALIDFORMAT, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATERESOURCEANDHEAP_INVALIDHEAPPROPERTIES, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATE_CONSTANT_BUFFER_VIEW_INVALID_RESOURCE, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.RESOURCE_BARRIER_INVALID_HEAP, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.COPYRESOURCE_INVALIDDSTRESOURCE, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.RESOURCE_BARRIER_MATCHING_STATES, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.OBJECT_DELETED_WHILE_STILL_IN_USE, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATESHADERRESOURCEVIEW_INVALIDFORMAT, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATEUNORDEREDACCESSVIEW_INVALIDDIMENSIONS, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.DEPTH_STENCIL_FORMAT_MISMATCH_PIPELINE_STATE, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.CREATESHADERRESOURCEVIEW_INVALIDFORMAT, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.SET_DESCRIPTOR_HEAP_INVALID, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.SET_DESCRIPTOR_TABLE_INVALID, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.INVALID_DESCRIPTOR_HANDLE, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.RESOURCE_BARRIER_BEFORE_AFTER_MISMATCH, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.DEVICE_REMOVAL_PROCESS_AT_FAULT, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.UNMAP_RANGE_NOT_EMPTY, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.EXECUTECOMMANDLISTS_OPENCOMMANDLIST, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.COPYTEXTUREREGION_INVALIDSRCDIMENSIONS, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.EXECUTECOMMANDLISTS_FAILEDCOMMANDLIST, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.DEVICE_REMOVAL_PROCESS_AT_FAULT, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.DEVICE_REMOVAL_PROCESS_POSSIBLY_AT_FAULT, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.DEVICE_REMOVAL_PROCESS_NOT_AT_FAULT, true);
                RenderContext.SetDX12BreakOnId(EDx12MessageId.PIX_EVENT_UNDERFLOW, true); 
            }

            RenderPassManager.Initialize(engine);
            await TextureManager.Initialize(engine);    
            await MaterialManager.Initialize(this);
            await MaterialInstanceManager.Initialize(engine);
            await EffectManager.Initialize(this);
            
            return true;
        }

        #region Manager
        public Shader.TtDynamicSrvRegistry DynamicSrvRegistry { get; } = new Shader.TtDynamicSrvRegistry();
        public NxRHI.TtTextureManager TextureManager { get; } = new NxRHI.TtTextureManager();
        [Rtti.Meta("")]
        public Shader.TtMaterialManager MaterialManager { get; private set; } = new Shader.TtMaterialManager();
        [Rtti.Meta("")]
        public Shader.TtMaterialInstanceManager MaterialInstanceManager { get; private set; } = new Shader.TtMaterialInstanceManager();
        [Rtti.Meta("")]
        public Shader.TtMaterialFunctionManager MaterialFunctionManager { get; private set; } = new Shader.TtMaterialFunctionManager();
        [Rtti.Meta("")]
        public UserParameters.TtCBufferParameterManager CBufferManager { get; private set; } = new UserParameters.TtCBufferParameterManager();
        public EGui.Slate.TtBaseRenderer SlateRenderer { get; private set; }
        public Graphics.Pipeline.Shader.TtEffectManager EffectManager
        {
            get;
        } = new Graphics.Pipeline.Shader.TtEffectManager();
        public Graphics.Pipeline.TtGpuPipelineManager PipelineManager
        {
            get;
        } = new Graphics.Pipeline.TtGpuPipelineManager();
        public Graphics.Pipeline.TtSamplerStateManager SamplerStateManager
        {
            get;
        } = new Graphics.Pipeline.TtSamplerStateManager();
        public Graphics.Pipeline.TtRenderPassManager RenderPassManager
        {
            get;
        } = new Graphics.Pipeline.TtRenderPassManager();
        public Graphics.Pipeline.TtInputLayoutManager InputLayoutManager
        {
            get;
        } = new Graphics.Pipeline.TtInputLayoutManager();
        public Graphics.Pipeline.TtHitproxyManager HitproxyManager
        {
            get;
        } = new Graphics.Pipeline.TtHitproxyManager();
        public Graphics.Pipeline.TtAttachBufferManager AttachBufferManager
        {
            get;
        } = new TtAttachBufferManager();
        public TtCbView.TrCbcUpdater CbvUpdater
        {
            get;
        } = new TtCbView.TrCbcUpdater();
        #endregion

        #region GraphicsData
        NxRHI.TtCbView mPerFrameCBuffer;
        public NxRHI.TtCbView PerFrameCBuffer 
        { 
            get
            {
                if (mPerFrameCBuffer == null)
                {
                    if (TtCoreShaderBinder.TtPerFrameCBufferVarIndexer.Instance.Binder != null)
                    {
                        mPerFrameCBuffer = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(TtCoreShaderBinder.TtPerFrameCBufferVarIndexer.Instance.Binder.mCoreObject);
                    }
                    else
                    {
                        return null;
                    }
                }
                return mPerFrameCBuffer;
            }
        }
        #endregion
    }
}

namespace EngineNS
{
    public partial class TtEngine
    {
        public static System.Type UGfxDeviceType = typeof(Graphics.Pipeline.TtGfxDevice);
        private Graphics.Pipeline.TtGfxDevice mGfxDevice;
        [Rtti.Meta("")]
        public Graphics.Pipeline.TtGfxDevice GfxDevice 
        { 
            get
            {
                if (mGfxDevice == null)
                {
                    mGfxDevice = Rtti.TtTypeDescManager.CreateInstance(UGfxDeviceType) as Graphics.Pipeline.TtGfxDevice;
                }
                return mGfxDevice;
            }
        }
    }
}
