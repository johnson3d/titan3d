using EngineNS.ECS;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace EngineNS.Rtti
{
    public class AssemblyEntry
    {
        public class EnginCoreAssemblyDesc : TtAssemblyDesc
        {
            public override string Name { get => "EngineCore"; }
            public override string Service { get { return "Global"; } }
            public override bool IsGameModule { get { return false; } }
            public override string Platform { get { return "Windows"; } }
        }
        static EnginCoreAssemblyDesc AssmblyDesc = new EnginCoreAssemblyDesc();
        public static TtAssemblyDesc GetAssemblyDesc()
        {
            return AssmblyDesc;
        }
    }
}

namespace EngineNS
{
    public enum EPlayMode : int
    {
        Game,
        Editor,
        PlayerInEditor,
        Cook,
        Server,
    }
    public enum EMultiRenderMode
    {
        Queue,
        Immediately,
    }
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.UEngineConfig@EngineCore" })]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public partial class TtEngineConfig
    {
        public const int MajorVersion = 1;
        public const int MiniVersion = 4;
        public const float DefaultEditorUIFontSize = 20.0f;
        public const float MinEditorUIFontSize = 10.0f;
        public const float MaxEditorUIFontSize = 30.0f;
        public void SaveConfig(string sltFile, IO.TtJsonOptions options)
        {
            bool bJson = IO.TtFileManager.GetExtName(sltFile) == ".jscfg";
            if (bJson)
            {
                var text = IO.TtFileManager.SaveObjectToJson(this, options);
                IO.TtFileManager.WriteAllText(sltFile, text);
            }
            else
            {
                IO.TtFileManager.SaveObjectToXml(sltFile, this);
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool EnableSourceControl { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string NativeDll { get; set; } = "auto";
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string ImGuiIniPath { get; set; } = "imgui.ini";
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string CookAssetType { get; set; } = "SrView+Scene+UMS+VMS+Material+MaterialInstance+UI+Prefab+Macross+UVAnim+RPolicy+AnimationClip+BlendSpace+MaterialFunction";
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public EMultiRenderMode MultiRenderMode { get; set; } = EMultiRenderMode.Queue;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool UseRenderThread { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool UsePhysxMT { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool UseRenderDoc { get; set; } = false;
        /// <summary>
        /// 统一 SVT 总开关 (页表 + feedback + cook 期 tile 化)。
        /// 开启后地形 height/normal/idmap 走 TtSvtPool 的页表间接采样;
        /// 关闭时直采 plain Texture2D。旧的 RVT 路径已在 P5 收口时删除。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool Feature_UseSVT { get; set; } = false;
        /// <summary>
        /// GPU-Driven 剔除总开关 (TtGpuDrivenData 的 InstanceCulling compute)。
        /// 关闭后 TtGpuCullingNode 仍做 CPU 侧合批 (PushInstance), 但不跑剔除 dispatch,
        /// 绘制端直接用 CPU 侧 InstanceBuffer 以 DrawInstance = NumOfInstance 直绘。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool Feature_UseGpuCulling { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool Feature_UseCpuCulling { get; set; } = true;
        public string ConfigName;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public int NumOfThreadPool { get; set; } = -1;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsParrallelWorldGather { get; set; } = true;
        int mInterval = 15;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public int Interval {
            get => mInterval;
            set
            {
                mInterval = value;
                mTargetFps = 1000 / value;
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool ReduceWorkWhenWindowInvisible { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public int InvisibleWindowInterval { get; set; } = 200;
        private int mTargetFps;
        public int TargetFps
        {
            get => mTargetFps;
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName DefaultTexture { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public int AdaperId { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public Vector4 MainWindow { get; set; } = new Vector4(100, 100, 1280, 720);
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool SupportMultWindows { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool DoUnitTest { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool CheckMetaHash { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool AutoSyncPropertyData { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public NxRHI.ERhiType RHIType { get; set; } = NxRHI.ERhiType.RHI_D3D11;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool HasDebugLayer { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsGpuBaseValidation { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsDebugShader { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsGpuDred { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsAftermath { get; set; } = false;//if true, engine will disable debuglayer&renderdoc
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsScopeWithSource { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string MainWindowType { get; set; } = "EngineNS.Editor.TtMainEditorApplication@EngineCore";
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName MainRPolicyName { get ; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName DefaultGame { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string RpcRootType { get; set; }// = Rtti.TtTypeDesc.TypeStr(typeof(EngineNS.UnitTest.UTest_Rpc));
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Shader")]
        public NxRHI.EShaderLanguage ShaderLanguage { get; set; } = NxRHI.EShaderLanguage.SL_DXIL;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Shader")]
        public int ShaderModelMajor { get; set; } = 6;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Shader")]
        public int ShaderModelMinor { get; set; } = 6;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool CompressDxt { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool CompressEtc { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool CompressAstc { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName DefaultVMS { get; set; } //= RName.GetRName("mesh/base/box.vms", RName.ERNameType.Engine);
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName DefaultMaterial { get; set; }// = RName.GetRName("UTest/ttt.material");
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName DefaultMaterialInstance { get; set; }// = RName.GetRName("UTest/box_wite.uminst");
        [RName.PGRName(FilterExts = Bricks.CodeBuilder.TtMacross.AssetExt, MacrossType = typeof(GamePlay.TtMacrossGame))]
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName PlayGameName { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string RootServerURL { get; set; } = "127.0.0.1:2333";
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public Bricks.Network.RPC.EAuthority DefaultAuthority { get; set; } = Bricks.Network.RPC.EAuthority.Server;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName EditorFont { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName EditorSmallFont { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName EditorEffectFont { get; set; }
        private float mEditorUIFontSize = DefaultEditorUIFontSize;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [System.ComponentModel.DisplayName("Editor UI Font Size")]
        [EGui.Controls.PropertyGrid.TtValueRange(MinEditorUIFontSize, MaxEditorUIFontSize)]
        [EGui.Controls.PropertyGrid.TtValueChangeStep(0.5f)]
        [EGui.Controls.PropertyGrid.TtValueFormat("%.1f")]
        public float EditorUIFontSize
        {
            get => mEditorUIFontSize;
            set
            {
                var fontSize = MathHelper.Clamp(value, MinEditorUIFontSize, MaxEditorUIFontSize);
                if (Math.Abs(mEditorUIFontSize - fontSize) < 0.001f)
                    return;

                mEditorUIFontSize = fontSize;
                TtEngine.Instance?.GfxDevice?.SlateRenderer?.ApplyEditorUIFontSize(fontSize);
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [System.ComponentModel.DisplayName("Editor Language")]
        public string EditorLanguage { get; set; } = "English";
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public RName UIDefaultTexture { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [System.ComponentModel.DisplayName("Save Snapshot In Asset Dir")]
        public bool SaveSnapshotInAssetDir { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsWriteShaderDebugFile { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsTryUnloadMacrossAssembly { get; set; } = true;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public List<string> Plugins { get; set; } = new List<string>() { "SourceGit", "BlenderImporter", "Survivor" };
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public List<string> TypeAssemblies { get; set; } = new List<string>();
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public List<RName> LeanClrAssemblies { get; set; } = new List<RName>();
        public TtEngineConfig()
        {
            //EditorFont = RName.GetRName("fonts/Roboto-Regular.ttf", RName.ERNameType.Engine);
            if (TtEngine.Instance!=null)
            {
                EditorFont = RName.GetRName("fonts/NotoSansSC-Regular.otf", RName.ERNameType.Engine);
                UIDefaultTexture = RName.GetRName("texture/white.srv", RName.ERNameType.Engine);
                DefaultVMS = RName.GetRName("mesh/base/box.vms", RName.ERNameType.Engine);
                RpcRootType = Rtti.TtTypeDesc.TypeStr(typeof(EngineNS.UnitTest.UTest_Rpc));
            }
        }
    }
    [Rtti.Meta("")]
    public partial class TtEngine : TtModuleHost<TtEngine>
    {
        public static string FindArgument(string[] args, string startWith)
        {
            foreach (var i in args)
            {
                if (i.StartsWith(startWith))
                {
                    return i.Substring(startWith.Length);
                }
            }
            return null;
        }
        /// <summary>
        /// native 集(Core.Window.dll 所在子目录名)的唯一来源，取值顺序与构建侧
        /// BuildScript\msbuild\TitanNativeDll.props 完全一致：
        /// cache/config/engine.jscfg 覆盖 &gt; content/config/engineconfig_windows_dx12.jscfg &gt; release。
        /// 命令行与 launchSettings 里的 NativeDLL= 不参与决策，否则会出现「编到 release、却从 debug 加载」，
        /// 表现为改了 C++ 没效果、断点错位。
        /// </summary>
        public static string ResolveNativeDllName(string engineRoot)
        {
            if (string.IsNullOrWhiteSpace(engineRoot))
                return "release";

            var name = ReadNativeDllFromJscfg(IO.TtFileManager.CombinePath(engineRoot, "cache/config/engine.jscfg"));
            if (string.IsNullOrWhiteSpace(name))
                name = ReadNativeDllFromJscfg(IO.TtFileManager.CombinePath(engineRoot, "content/config/engineconfig_windows_dx12.jscfg"));

            // props 侧只有 debug 才编 Debug，其余(auto/空/拼错)一律按 Release 处理，这里保持同一规则
            return string.Equals(name?.Trim(), "debug", StringComparison.OrdinalIgnoreCase) ? "debug" : "release";
        }
        static string ReadNativeDllFromJscfg(string path)
        {
            var jsCode = IO.TtFileManager.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(jsCode))
                return null;

            try
            {
                return IO.TtFileManager.LoadObjectFromJson<TtEngineConfig>(jsCode)?.NativeDll;
            }
            catch
            {
                return null;
            }
        }
        public TtEngine(string[] args)
        {
            mFileManager = new IO.TtFileManager(args);
        }
        private static TtEngine mInstance;
        [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.NoSerializable | Rtti.MetaAttribute.EMetaFlags.MacrossReadOnly)]
        public static TtEngine Instance { get => mInstance; }
        [Rtti.Meta("")]
        public static RName GetRName(string name, RName.ERNameType type = RName.ERNameType.Game)
        {
            return RName.GetRName(name, type);
        }
        public EPlayMode PlayMode { get; set; } = EPlayMode.Editor;
        [Rtti.Meta("")]
        public TtEngineConfig Config { get; set; }
        private IO.TtFileManager mFileManager;
        public IO.TtFileManager FileManager
        {
            get => mFileManager;
        }
        [Rtti.Meta("")]
        public TtTickableManager TickableManager
        {
            get;
        } = new TtTickableManager();
        public TtEventProcessorManager EventProcessorManager
        {
            get;
        } = new TtEventProcessorManager();
        public TtNativeWindowManager NativeWindowManager
        {
            get;
        } = new TtNativeWindowManager();

        public ulong CurrentTickFrame { get; set; } = 0;
        public long EngineStartTickCountUS { get; set; }
        public long CurrentTickCountUS { get; set; }
        public uint CurrentTick24BitMS
        {
            get
            {
                return ((uint)(CurrentTickCountUS / 1000)) % 0x00ffffff;
            }
        }
        public float ElapseTickCountMS { get; set; }  // 毫秒
        public int FrameCount { get; set; }
        [Rtti.Meta("")]
        public float TickCountSecond { get; set; }
        public float ElapsedSecond { get; set; }
        public float FPS { get; set; }
        private int FPSCounter = 10;
        private long FPSBeginTime = 0;
        protected override TtEngine GetHost()
        {
            return this;
        }
        public Profiler.TtNativeMemory NativeMemory
        {
            get;
        } = new Profiler.TtNativeMemory();
        public static void InitForGameBuilder(TtEngine engine, string cfgFile, bool bNatvieMemory)
        {
            mInstance = engine;
            engine.Config = new TtEngineConfig();
            engine.InitConfigs(cfgFile);
            engine.InitTypes(cfgFile, bNatvieMemory, false);
        }
        internal static string EngineSourceFilePathAOT = null;
        public static string EngineSourceFilePathJIT = null;
        public static async System.Threading.Tasks.Task<bool> StartEngine(TtEngine engine, string cfgFile, bool bNatvieMemory, [System.Runtime.CompilerServices.CallerFilePath] string sourceFilePath = "")
        {
            EngineSourceFilePathAOT = IO.TtFileManager.GetBaseDirectory(sourceFilePath, 3);
            EngineSourceFilePathAOT = EngineSourceFilePathAOT.Replace('/', '\\');
            EngineSourceFilePathJIT = EngineSourceFilePathAOT;
            System.Threading.Thread.CurrentThread.Name = "Main";
            mInstance = engine;
            engine.Config = new TtEngineConfig();

            return await mInstance.PreInitEngine(cfgFile, bNatvieMemory);
        }
        #region callback
        private static unsafe void NativeAssertEvent(void* arg0, void* arg1, int arg2)
        {
            System.Diagnostics.Debug.Assert(false);
        }
        private static unsafe CoreSDK.FDelegate_FAssertEvent OnNativeAssertEvent = NativeAssertEvent;
        private static bool IsDredDump = false;
        private static void NativeOnGpuDeviceRemoved(EngineNS.NxRHI.IGpuDevice arg0)
        {
            if (IsDredDump)
                return;
            IsDredDump = true;
            var tmpDir = $"{System.DateTime.Now.Year}_{System.DateTime.Now.Month}_{System.DateTime.Now.Day}_{System.DateTime.Now.Hour}_{System.DateTime.Now.Minute}_{System.DateTime.Now.Second}";
            var tmpFile = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Cache) + "dred/" + tmpDir + "/";
            IO.TtFileManager.SureDirectory(tmpFile);
#if PWindow
            GpuDump.NvAftermath.OnDredDump(arg0, tmpFile);
#endif
        }
        private static CoreSDK.FDelegate_FOnGpuDeviceRemoved OnGpuDeviceRemoved = NativeOnGpuDeviceRemoved;
        #endregion

        public bool IsCLRProfiling = false;
        private void MigrateLegacyConfig()
        {
            if (Config?.DefaultTexture?.ToString().Equals("texture/checkboard.txpic:Engine", StringComparison.OrdinalIgnoreCase) == true)
            {
                Config.DefaultTexture = RName.GetRName("texture/checkboard.srv", RName.ERNameType.Engine);
            }
        }
        public void InitConfigs(string cfgFile)
        {
            if (cfgFile == null)
                cfgFile = FileManager.GetRoot(IO.TtFileManager.ERootDir.Game) + "config/engineconfig_windows_dx11.jscfg";
            Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Load Application Config:{cfgFile}");

            if (IO.TtFileManager.GetExtName(cfgFile) == ".jscfg")
            {
                var jsCode = IO.TtFileManager.ReadAllText(cfgFile);
                Config = IO.TtFileManager.LoadObjectFromJson<TtEngineConfig>(jsCode);

                //从cache中读取override config
                var patch_dir = TtEngine.Instance.FileManager.GetPath(IO.TtFileManager.ERootDir.Cache, IO.TtFileManager.ESystemDir.Config);
                var patch_file = IO.TtFileManager.CombinePath(patch_dir, "engine.jscfg");
                jsCode = IO.TtFileManager.ReadAllText(patch_file);
                if (jsCode != null)
                    IO.TtAdvancedJsonPartialUpdater.PartialUpdate<TtEngineConfig>(jsCode, Config, null);
            }
            else if (IO.TtFileManager.GetExtName(cfgFile) == ".cfg")
            {
                Config = IO.TtFileManager.LoadXmlToObject<TtEngineConfig>(cfgFile);
                System.Diagnostics.Debug.Assert(false);
            } 
            else
            {
                System.Diagnostics.Debug.Assert(false);
            }

            if (Config == null)
            {
                System.Diagnostics.Debug.Assert(false);
                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Warning, $"Load failed: {cfgFile}");
                Config = new TtEngineConfig();
                Config.DefaultTexture = RName.GetRName("texture/checkboard.txpic", RName.ERNameType.Engine);
                Config.DefaultMaterial = RName.GetRName("material/SysDft.material", RName.ERNameType.Engine);
                Config.DefaultMaterialInstance = RName.GetRName("material/box_wite.uminst", RName.ERNameType.Game);
                Config.MainRPolicyName = RName.GetRName("graphics/deferred_simple.rpolicy", RName.ERNameType.Engine);
                Config.SaveConfig(cfgFile, null);
            }

            MigrateLegacyConfig();
        }
        public void InitTypes(string cfgFile, bool bNatvieMemory, bool bLoadPluginModuel)
        {
#if PWindow
            var clrMgr = CoreCLRManager.GetInstance();
            clrMgr.PauseLog = true;
            clrMgr.Flags = 0xffffffff;//(uint)((1 << (int)EClrLogStringType.ObjectAlloc) | (1 << (int)EClrLogStringType.ObjectsAllocdByClass));
            clrMgr.IsCacheClassLoadFinished = false;
#endif

            IsCLRProfiling = false;
            int IsProfiling = 0;
            var ev1 = Environment.GetEnvironmentVariable("CORECLR_ENABLE_PROFILING");
            if (ev1 != null)
            {
                IsProfiling = int.Parse(ev1);
                IsCLRProfiling = IsProfiling == 1 ? true : false;
            }

            var t1 = Support.TtTime.HighPrecision_GetTickCount();
            var byteorder = CoreSDK.IsLittleEndian() ? "Little" : "Big";
            Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info,
                $"ByteOrder: {byteorder}");
            EngineStartTickCountUS = Support.TtTime.HighPrecision_GetTickCount();
            RttiStructManager.GetInstance().BuildRtti();

            CoreSDK.SetAssertEvent(OnNativeAssertEvent);
            IO.TtRes2Memory.InitF2MManager();
            if (IsCLRProfiling == false && bNatvieMemory)
            {
                NativeMemory.BeginProfiler();
            }

            //EngineNS.Rtti.TtTypeDescManager.Instance.InitTypes();
            EngineNS.Rtti.TtTypeDescManager.Instance.InitAssembly(this, "System.Private.CoreLib");
            EngineNS.Rtti.TtTypeDescManager.Instance.InitAssembly(this, typeof(TtEngine).Assembly.GetName().Name);

            foreach(var assembly in Config.TypeAssemblies)
            {
                EngineNS.Rtti.TtTypeDescManager.Instance.InitAssembly(this, assembly);
            }

            //EngineNS.Rtti.TtTypeDescManager.Instance.InitAssembly("Engine.Console");
            this.ConfigManager.Initialize();

            var t2 = Support.TtTime.HighPrecision_GetTickCount();

            this.PluginModuleManager.InitPlugins(this, bLoadPluginModuel);

            EngineNS.Rtti.TtClassMetaManager.Instance.LoadMetas(this, "EngineCore");
            
            var t3 = Support.TtTime.HighPrecision_GetTickCount();

            EngineNS.Profiler.Log.InitLogger();
            EngineNS.IO.TtMemWriter.InitNativeCallback();
            EngineNS.IO.TtMemReader.InitNativeCallback();
            VParallelTaskManager.SetFunction(Thread.Async.TtContextThreadManager.mNativeRunTasks);
            TtEngine.Instance.AssetMetaManager.LoadMetas();
            var t4 = Support.TtTime.HighPrecision_GetTickCount();

            

            {
                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Collect Type Info:{(t2 - t1) / 1000} ms");

                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Load Rtti MetaDatas:{(t3 - t2) / 1000} ms");

                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Load AssetMetas:{(t4 - t3) / 1000} ms");
            }
        }
        
        public async System.Threading.Tasks.Task<bool> PreInitEngine(string cfgFile, bool bNatvieMemory)
        {
            InitConfigs(cfgFile);
            StartSystemThreads();

            var t1 = Support.TtTime.HighPrecision_GetTickCount();
            InitTypes(cfgFile, bNatvieMemory, true);
            //this.ConfigManager.Initialize();

            EngineNS.Rtti.TtNativeCoreProvider.InitializeNativeCoreBridge();

            #region DynConfigData
            this.DynConfigData.LoadConfigData(TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Cache) + "DynConfigData.dcd");

            if (Config.IsAftermath)
            {
                if (Config.HasDebugLayer)
                {
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning, $"Config: GpuDump = true; HasDebugLayer will be set as false");
                    Config.HasDebugLayer = false;
                }
                if (Config.UseRenderDoc)
                {
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning, $"Config: GpuDump = true; UseRenderDoc will be set as false");
                    Config.UseRenderDoc = false;
                }
            }
            Config.ConfigName = $"Titan3D.{TtEngineConfig.MajorVersion}.{TtEngineConfig.MiniVersion} [{IO.TtFileManager.GetPureName(cfgFile)}]";

            #endregion

            CoreSDK.SetOnGpuDeviceRemovedCallBack(OnGpuDeviceRemoved);

            if (this.DataCopyer == null)
            {
                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Error, $"DataCopyer is null,Please sure DataCopyer Plugin was used");
                return false;
            }

            this.DataCopyer.FindCopyer(Rtti.TtTypeDesc.TypeStr(typeof(TtEngineConfig)));

            NativeWindowManager.Initialize();

            var ModuleStart = Support.TtTime.HighPrecision_GetTickCount();
            GatherModules();
            if (false == await base.InitializeModules())
                return false;
            var ModuleEnd = Support.TtTime.HighPrecision_GetTickCount();
            Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"InitModule:{(ModuleEnd - ModuleStart) / 1000} ms");

            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            if (Config.DoUnitTest)
            {
                var t2 = Support.TtTime.HighPrecision_GetTickCount();
                EngineNS.UnitTest.TtUnitTestManager.DoUnitTests();
                var t3 = Support.TtTime.HighPrecision_GetTickCount();
                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Unit Test:{(t3 - t2) / 1000} ms");
            }

            var InitPreIntegratedDFStart = Support.TtTime.HighPrecision_GetTickCount();
            InitPreIntegratedDF();
            var InitPreIntegratedEnd = Support.TtTime.HighPrecision_GetTickCount();
            Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"InitPreIntegrated:{(InitPreIntegratedEnd - InitPreIntegratedDFStart) / 1000} ms");

            var tEnd = Support.TtTime.HighPrecision_GetTickCount();
            Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Engine PreInit Time:{(tEnd - t1) / 1000} ms");
            Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, "PreInitEngine OK");

            //var compilier = new EngineNS.Editor.ShaderCompiler.TtHLSLCompiler();
            //compilier.CompileShader(RName.GetRName("Shaders/ShadingEnv/RayTracing/Raytracing.hlsl", RName.ERNameType.Engine).Address,
            //    "MyRaygenShader", EngineNS.NxRHI.EShaderType.SDT_RayTracing,
            //    null, null, null, null, null, null, true, "2021", true);

            return true;
        }
        [ThreadStatic]
        static Profiler.TimeScope mScope_Tick;
        static Profiler.TimeScope Scope_Tick
        {
            get
            {
                if (mScope_Tick == null)
                    mScope_Tick = new Profiler.TimeScope(typeof(TtEngine), nameof(Tick));
                return mScope_Tick;
            }
        } 
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTickModules;
        private static Profiler.TimeScope ScopeTickModules
        {
            get
            {
                if (mScopeTickModules == null)
                    mScopeTickModules = new Profiler.TimeScope(typeof(TtEngine), nameof(TickModules));
                return mScopeTickModules;
            }
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeInputSystem;
        private static Profiler.TimeScope ScopeInputSystem
        {
            get
            {
                if (mScopeInputSystem == null)
                    mScopeInputSystem = new Profiler.TimeScope(typeof(TtEngine), nameof(InputSystem));
                return mScopeInputSystem;
            }
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeSleep;
        private static Profiler.TimeScope ScopeSleep
        {
            get
            {
                if (mScopeSleep == null)
                    mScopeSleep = new Profiler.TimeScope(typeof(TtEngine), nameof(Tick) + ".Sleep");
                return mScopeSleep;
            }
        }
        int QuitFrame = -1;
        private long InvisibleWindowBeginTickUS = -1;
        public bool Tick()
        {
            var frame = this.Tracer.BeginFrame();
            try
            {   
                using (new Profiler.TimeScopeHelper(Scope_Tick))
                {
                    var t1 = Support.TtTime.HighPrecision_GetTickCount();
                    var newTickCount = t1 - EngineStartTickCountUS;
                    ElapseTickCountMS = (newTickCount - CurrentTickCountUS) * 0.001f;
                    CurrentTickCountUS = newTickCount;
                    CurrentTickFrame++;
                    FPSCounter--;
                    if (FPSCounter == 0)
                    {
                        FPS = (float)((double)(10) / ((double)(newTickCount - FPSBeginTime) / 1000000.0));
                        FPSBeginTime = newTickCount;
                        FPSCounter = 10;
                    }

                    using (new Profiler.TimeScopeHelper(ScopeInputSystem))
                    {
                        CoreSDK.UpdateEngineFrame(CurrentTickFrame);
                        InputSystem.BeforeTick();
                        if (-1 == InputSystem.Tick(this))
                        {
                            QuitFrame = 2;
                        }
                    }

                    var suspendForInvisibleWindow = ShouldSuspendForInvisibleWindow();
                    if (suspendForInvisibleWindow)
                    {
                        TickInvisibleWindowFrame();
                    }
                    else
                    {
                        var bCapturing = GfxDevice.RenderQueue.BeginFrameCapture();
                        //Do engine frame tick
                        {
                            GfxDevice?.BeginFrame();
                            {
                                TickBeginFrame();

                                using (new Profiler.TimeScopeHelper(ScopeTickModules))
                                {
                                    base.TickModules();
                                }

                                this.ThreadMain.Tick();

                                TickSync();

                                using (new Profiler.TimeScopeHelper(ScopeTickModules))
                                {
                                    FContextTickableManager.GetInstance().ThreadTick();
                                    base.EndFrameModules();
                                }

                                this.TaskCollector.Tick();
                            }
                            GfxDevice?.EndFrame();
                        }
                        if (bCapturing)
                            GfxDevice.RenderQueue.EndFrameCapture(GfxDevice.RenderQueue.CaptureTagName,
                                GfxDevice.RenderQueue.OpenRenderDocAfterCapture);
                    }

                    using (new Profiler.TimeScopeHelper(ScopeInputSystem))
                    {
                        InputSystem.AfterTick();

                        Profiler.TimeScopeManager.UpdateAllInstance();
                    }

                    var t2 = Support.TtTime.HighPrecision_GetTickCount();
                    var delta = (int)((t2 - t1) / 1000);
                    var frameInterval = Config.Interval;
                    if (suspendForInvisibleWindow)
                        frameInterval = Math.Max(frameInterval, Config.InvisibleWindowInterval);
                    var idleTime = frameInterval - delta;
                    if (idleTime > 0)
                    {
                        using (new Profiler.TimeScopeHelper(ScopeSleep))
                        {
                            System.Threading.Thread.Sleep(idleTime);
                        }
                    }

                    TickCountSecond = ((float)CurrentTickCountUS) * 0.001f;
                    ElapsedSecond = ((float)ElapseTickCountMS) * 0.001f;

                    FrameCount++;
                    if (QuitFrame < 0)
                    {
                        return true;
                    }
                    else if (QuitFrame == 0)
                    {
                        return false;
                    }
                    else
                    {
                        QuitFrame--;
                        return true;
                    }
                }
            }
            finally
            {
                this.Tracer.EndFrame(frame);
            }
        }
        private bool ShouldSuspendForInvisibleWindow()
        {
            if (Config?.ReduceWorkWhenWindowInvisible != true)
                return false;
            if (GfxDevice?.SlateApplication == null)
                return false;
            var nativeWindowManager = NativeWindowManager;
            if (nativeWindowManager.HasNativeWindows == false)
                return false;
            var hasRenderableWindow = nativeWindowManager.HasRenderableNativeWindow();
            if (nativeWindowManager.HasSeenRenderableNativeWindow == false)
                return false;
            if (hasRenderableWindow && nativeWindowManager.HasVisibleNativeWindowForWorkload())
            {
                InvisibleWindowBeginTickUS = -1;
                return false;
            }

            if (InvisibleWindowBeginTickUS < 0)
            {
                InvisibleWindowBeginTickUS = CurrentTickCountUS;
                return false;
            }
            return CurrentTickCountUS - InvisibleWindowBeginTickUS >= 500 * 1000;
        }
        private void TickInvisibleWindowFrame()
        {
            ThreadMain.TickAwaitEvent();
            EventPoster.TickPostTickSyncEvents(Support.TtTime.GetTickCount());
            TaskCollector.Tick();
        }
        public void PostQuitMessage()
        {
            Bricks.Input.TtInputSystem.PostQuitMessage();
        }
        public void FinalCleanup()
        {
            // native 内存 profiler 的 alloc/free/leak 回调会在【持有内存锁】时从任意 native 线程反向进托管，
            // 退出阶段这些线程的托管线程状态可能已销毁，回调会触发 coreclr 断言 ceemain.cpp:1721，
            // 以 FailFast(0xC0000602 / -1073740286) 结束进程（表现为 PIE 一次后关编辑器崩溃）。
            // 必须在任何大规模 native 释放（StopSystemThreads / Gfx 销毁 / 后续 GC 终结器）之前摘掉，
            // 只靠 ~TtNativeMemory() 里的 EndProfiler 已经太晚。
            NativeMemory?.EndProfiler();

            this.PluginModuleManager.Dispose();

            Tracer.Dispose();

            TaskCollector.Dispose();

            GfxDevice.RenderQueue.Flush(true);
            TickableManager.Cleanup();
            StopSystemThreads();

            AssetMetaManager.Cleanup();
            EngineNS.Profiler.Log.FinalLogger();
            EngineNS.IO.TtMemWriter.FinalNativeCallback();
            EngineNS.IO.TtMemReader.FinalNativeCallback();
            VParallelTaskManager.SetFunction(null);

            EngineNS.Rtti.TtNativeCoreProvider.FinalCleanupNativeCoreBridge();
            IO.TtRes2Memory.FinalF2MManager();
            RootFormManager.ClearRootForms();

            NativeWindowManager.Cleanup();
            TtObjectPoolManager.Instance.Cleanup();
            base.CleanupModules();

            lock (FinalCleanupActions)
            {
                foreach (var i in FinalCleanupActions)
                {
                    i();
                }
                FinalCleanupActions.Clear();
            }
            
            Profiler.TimeScopeManager.FinalCleanup();
            vfxMTLockerManager.FinalCleanup();
            mInstance.Dispose();
            mInstance = null;
        }
        List<System.Action> FinalCleanupActions = new List<Action>();
        public void RegFinalCleanupAction(Action act)
        {
            lock(FinalCleanupActions)
            {
                FinalCleanupActions.Add(act);
            }
        }
    }
}
