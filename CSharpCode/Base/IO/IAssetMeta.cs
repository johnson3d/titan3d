using EngineNS.Bricks.CodeBuilder;
using EngineNS.Bricks.CodeBuilder.MacrossNode;
using EngineNS.ECS;
using EngineNS.EGui.Controls;
using EngineNS.Thread;
//using Microsoft.Toolkit.HighPerformance;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Dynamic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using static EngineNS.RName;

namespace EngineNS.IO
{
    //资源导入引擎的接口
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public class IAssetCreateAttribute : Attribute
    {
        public virtual async Thread.Async.TtTask DoCreate(RName dir, Rtti.TtTypeDesc type, string ext)
        {

        }
        //导入的窗口渲染接口
        public virtual bool OnDraw(EGui.Controls.TtContentBrowser ContentBrowser)
        {
            return true;
        }
        public virtual bool IsAssetSource(string fileExt)
        {
            return false;
        }
        public virtual void ImportSource(string sourceFile, RName dir)
        {
            throw new NotImplementedException("Need override this method!");
        }
    }
    public class CommonCreateAttribute : IO.IAssetCreateAttribute
    {
        public enum enErrorType
        {
            None = 0,
            IsExisting,
            EmptyName,
        };
        protected enErrorType eErrorType = enErrorType.None;
        protected bool bPopOpen = false;
        protected string ExtName;
        protected RName mDir;
        protected IAsset mAsset;
        protected string mName;
        protected EGui.Controls.PropertyGrid.TtPropertyGrid PGAsset = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        protected EGui.Controls.UTypeSelector TypeSlt = new EGui.Controls.UTypeSelector();
        protected Thread.Async.TtTask<bool> PGAssetInitTask;
        public RName GetAssetRName()
        {
            if (mName == null)
                return null;
            return RName.GetRName(mDir.Name + mName + ExtName, mDir.RNameType);
        }
        public override async Thread.Async.TtTask DoCreate(RName dir, Rtti.TtTypeDesc type, string ext)
        {
            ExtName = ext;
            mName = null;
            mDir = dir;
            TypeSlt.BaseType = type;
            TypeSlt.SelectedType = type;

            PGAssetInitTask = PGAsset.Initialize();
            mAsset = Rtti.TtTypeDescManager.CreateInstance(TypeSlt.SelectedType) as IAsset;
            PGAsset.Target = mAsset;
        }
        public override unsafe bool OnDraw(EGui.Controls.TtContentBrowser ContentBrowser)
        {
            if (bPopOpen == false)
                ImGuiAPI.OpenPopup($"New {TypeSlt.BaseType.Name}", ImGuiPopupFlags_.ImGuiPopupFlags_None);

            bool retValue = false;
            var visible = true;

            float windowWidth = 200;
            float windowHeight = 500;
            //float posX = (ImGuiAPI.GetIO().DisplaySize.X - windowWidth) * 0.5f;
            //float posY = (ImGuiAPI.GetIO().DisplaySize.Y - windowHeight) * 0.5f;
            ImGuiAPI.SetNextWindowPos(new Vector2(0, 0), ImGuiCond_.ImGuiCond_FirstUseEver, new Vector2(0, 0));
            ImGuiAPI.SetNextWindowSize(new Vector2(windowWidth, windowHeight), ImGuiCond_.ImGuiCond_FirstUseEver);
            if (ImGuiAPI.BeginPopupModal($"New {TypeSlt.BaseType.Name}", &visible, ImGuiWindowFlags_.ImGuiWindowFlags_None))
            {
                ImGuiAPI.Text(TtLocalization.Format("New {0}", TypeSlt.BaseType.Name));
                switch (eErrorType)
                {
                    case enErrorType.IsExisting:
                        {
                            var clr = new Vector4(1, 0, 0, 1);
                            ImGuiAPI.TextColored(&clr, TtLocalization.Format("{0} is existing", mName));
                        }
                        break;
                    case enErrorType.EmptyName:
                        {
                            var clr = new Vector4(1, 0, 0, 1);
                            ImGuiAPI.TextColored(&clr, TtLocalization.Tr("Name is empty"));
                        }
                        break;
                }

                var saved = TypeSlt.SelectedType;
                TypeSlt.OnDraw(-1, 6);
                if (TypeSlt.SelectedType != saved)
                {
                    mAsset = Rtti.TtTypeDescManager.CreateInstance(TypeSlt.SelectedType) as IAsset;
                    PGAsset.Target = mAsset;
                }

                var sz = new Vector2(0, 0);

                bool nameChanged = ImGuiAPI.InputText("##in_rname", ref mName);
                eErrorType = enErrorType.None;
                if (string.IsNullOrEmpty(mName))
                {
                    eErrorType = enErrorType.EmptyName;
                }
                else if (nameChanged)
                {
                    var rn = RName.GetRName(mDir.Name + mName + ExtName, mDir.RNameType);
                    if (mAsset != null)
                    {
                        mAsset.AssetName = rn;
                    }
                    if (IO.TtFileManager.FileExists(rn.Address))
                        eErrorType = enErrorType.IsExisting;
                }

                ImGuiAPI.Separator();

                if (CheckAsset())
                {
                    if (ImGuiAPI.Button(TtLocalization.Tr("Create Asset"), &sz))
                    {
                        var rn = RName.GetRName(mDir.Name + mName + ExtName, mDir.RNameType);
                        if (IO.TtFileManager.FileExists(rn.Address) == false && string.IsNullOrWhiteSpace(mName) == false)
                        {
                            if (DoImportAsset())
                            {
                                ImGuiAPI.CloseCurrentPopup();
                                retValue = true;
                            }
                        }
                    }
                    ImGuiAPI.SameLine(0, 20);
                }
                if (ImGuiAPI.Button(TtLocalization.Tr("Cancel"), &sz))
                {
                    ImGuiAPI.CloseCurrentPopup();
                    retValue = true;
                }

                if (!PGAssetInitTask.IsCompleted)
                {
                }
                else
                {
                    PGAsset.OnDraw(false, false, false);
                }
                
                ImGuiAPI.EndPopup();
            }
            return retValue;
        }
        protected virtual bool CheckAsset()
        {
            return true;
        }
        protected virtual bool DoImportAsset()
        {
            var ameta = mAsset.CreateAMeta();
            ameta.SetAssetName(mAsset.AssetName);
            ameta.AssetId = IAssetMeta.AcquireAssetId(mAsset.AssetName);
            ameta.TypeStr = Rtti.TtTypeDesc.TypeOf(mAsset.GetType()).TypeString;
            ameta.Description = $"This is a {mAsset.GetType().FullName}\n";
            ameta.SaveAMeta((IAsset)null);

            TtEngine.Instance.AssetMetaManager.RegAsset(ameta);

            mAsset.SaveAssetTo(mAsset.AssetName);
            return true;
        }
    }
    public class AssetCreateMenuAttribute : Attribute
    {
        public string MenuName = "Unknow"; // menuParent/menuChild/menuSubChild
        public string Shortcut = null;
    }
    public interface IAsset
    {
        string TypeExt { get; }
        RName AssetName { get; set; }
        IAssetMeta CreateAMeta();
        IAssetMeta GetAMeta();
        void SaveAssetTo(RName name);
    }
    /// <summary>
    /// 资产内部缓存了一整份序列化数据 (比如材质把整张图存成 GraphXMLString) 时实现这个接口。
    /// 这类缓存在引擎结构改名/改版后仍是旧结构, 平时只能靠加载期的兼容回退撑着, SaveAssetTo
    /// 一般也只是把它原样写回去。实现方在这里把缓存按当前结构重新生成一遍, 由资产迁移流程
    /// (MCP resave_assets) 在 SaveAssetTo 之前调用, 旧名才会真正落地成新名。
    /// </summary>
    public interface IAssetSerializedDataMigration
    {
        /// <returns>true 表示确实重写了缓存数据, false 表示没有可迁移的内容</returns>
        bool MigrateSerializedData();
    }
    public enum EAssetState
    {
        Initialized,
        LoadFinished,
        Loading,
        LoadFailed,
    }
    public enum ESnapshotStorage
    {
        Default,       // 遵循 TtEngineConfig.SaveSnapshotInAssetDir
        InAssetDir,    // 强制保存在资产同目录
        InCacheDir,    // 强制保存在cache目录
    }

    [Rtti.Meta("")]
    public partial class IAssetMeta
    {
        public static readonly string MetaExt = ".ameta";
        protected RName mAssetName;
        public bool HasSnapshot { get; set; } = true;
        public bool IsSelected = false;
        [Rtti.Meta("")]
        public ESnapshotStorage SnapshotStorage { get; set; } = ESnapshotStorage.Default;

        public enum EAssetStatus
        {
            PullingMeta,
            PullingFiles,
            Valid,
        }
        public EAssetStatus AssetStatus { get; set; } = EAssetStatus.Valid;
        public IAssetMeta()
        {
            mDeleteMenuState.Reset();
            mDeleteMenuState.HasIndent = false;
            mRefGraphMenuState.Reset();
            mRefGraphMenuState.HasIndent = false;
            mExplorerToMenuState.Reset();
            mExplorerToMenuState.HasIndent = false;
            mCopyRNameMenuState.Reset();
            mCopyRNameMenuState.HasIndent = false;
            mRenameMenuState.Reset();
            mRenameMenuState.HasIndent = false;
            mMoveToMenuState.Reset();
            mMoveToMenuState.HasIndent = false;
            mCopyToMenuState.Reset();
            mCopyToMenuState.HasIndent = false;
            mPackToMenuState.Reset();
            mPackToMenuState.HasIndent = false;
        }
        public virtual string GetAssetTypeName()
        {
            throw new NotImplementedException("Need override this method!");
        }
        [Rtti.Meta("")]
        public virtual string TypeExt
        {
            get 
            {
                System.Diagnostics.Debug.Assert(false);
                return null; 
            }
        }
        public virtual void Cleanup()
        {
            if (Task != null)
            {
                if (Task.Value.IsCompleted && Task.Value.DirectResult != null)
                    Task.Value.DirectResult.mTextureRSV = null;
                Task = null;
            }
        }
        public virtual async Thread.Async.TtTask<IAsset> GetAsset(params object[] args)
        {//LoadAsset是从manager中Get Or Create出来，只会有一份实例
            System.Diagnostics.Debug.Assert(false);
            await Thread.TtAsyncDummyClass.DummyFunc();
            return null;
        }
        public virtual async Thread.Async.TtTask<IAsset> CreateAsset(params object[] args)
        {//创建全新的实例 
            System.Diagnostics.Debug.Assert(false);
            await Thread.TtAsyncDummyClass.DummyFunc();
            return null;
        }
        /// <summary>
        /// 资产 cook 统一入口 (TitanCMD 的 Cook 命令驱动)。契约:
        /// 驱动方负责“物化 → 调用本方法”: 先 await CreateAsset(上下文) 拿到实例,
        /// 再把实例作为 asset 参数传入 (必传, 实现方不需要从 args 里解)。
        /// 实现方只负责 cook 产出 (缓存/派生数据等), 并负责在结束时释放传入的实例
        /// (驱动无法泛型释放资产)。
        /// 实现方不要在这里调用 SaveAssetTo —— cook 不回写资产源文件。
        /// args 可附带一个 IO.TtCookContext (CookManager / ExeCmd=CookServer 的进度与取消通道):
        /// 需要上报进度就取它 (或取 IO.TtCookContext.Current, 供 TtNode.CookAsset 这类无参扩展点用),
        /// 并在资产/level 边界轮询 IsCancellationRequested, 被取消时走正常返回路径。
        /// 默认实现直接返回 true (无 cook 内容的类型可用此默认行为)。
        /// </summary>
        public virtual async Thread.Async.TtTask<bool> CookAsset(IAsset asset, params object[] args)
        {
            await Thread.TtAsyncDummyClass.DummyFunc();
            return asset != null;
        }

        #region Asset Op
        public virtual void OnBeforeRenamedAsset(IAsset asset, RName name)
        {
            
        }
        public virtual void OnAfterRenamedAsset(IAsset asset, RName name)
        {
            
        }
        public virtual async Thread.Async.TtTask SaveRefAssets()
        {
            //Stop Editor Operate
            TtEngine.Instance.BlockOperation($"{this.AssetName}: SaveRefAssets");
            List<IAssetMeta> holders = new List<IAssetMeta>();
            TtEngine.Instance.AssetMetaManager.GetAssetHolder(this, holders);
            foreach (var i in holders)
            {
                var holdAsset = await i.GetAsset();
                holdAsset.SaveAssetTo(i.GetAssetName());
            }
            //Resume Editor Operate
            TtEngine.Instance.ResumeOperation();
        }
        public virtual void DeleteAsset(string name, RName.ERNameType type)
        {
            var address = RName.GetAddress(type, name);

            DeleteFile(address);

            DeleteFile(address + MetaExt);

            // 删除snap: 优先按当前策略路径删, 同时兼容旧路径
            var snapFile = GetSnapshotFilePath();
            if (IsSnapshotInCacheDir())
            {
                // cache目录中的snap不走SourceControl
                IO.TtFileManager.DeleteFile(snapFile);
                // 兼容: 旧的资产目录下的snap也尝试删除
                DeleteFile(address + ".snap");
            }
            else
            {
                DeleteFile(address + ".snap");
            }

            if (mAssetName != null && mAssetName.Name == name && mAssetName.RNameType == type)
            {
                TtEngine.Instance.AssetMetaManager.RemoveAMeta(this);
            }
        }
        public void DeleteFile(string address, bool rmGit = true)
        {
            if (rmGit)
                TtEngine.Instance.SourceControlModule.RemoveFile(address, false);
            IO.TtFileManager.DeleteFile(address);
        }
        public void DeleteDir(string dir, bool rmGit = true)
        {
            if (rmGit)
            {
                TtEngine.Instance.SourceControlModule.RemoveDirectory(dir, false);
                var files = IO.TtFileManager.GetFiles(dir, "*.*", true);
                foreach (var file in files)
                {
                    DeleteFile(file,true);
                }
            }
            IO.TtFileManager.DeleteDirectory(dir);
        }
        public virtual async Thread.Async.TtTask MoveTo(string name, RName.ERNameType type)
        {
            if (mAssetName.Name == name && mAssetName.RNameType == type)
                return;
            IAsset asset = await GetAsset();
            List<EngineNS.IO.IAssetMeta> holders = new List<EngineNS.IO.IAssetMeta>();
            TtEngine.Instance.AssetMetaManager.GetAssetHolder(this, holders);
            List<EngineNS.IO.IAsset> holdAssets = new List<EngineNS.IO.IAsset>();
            foreach (var i in holders)
            {
                var holdAsset = await i.GetAsset();
                if (holdAsset != null)
                {
                    holdAssets.Add(holdAsset);
                }
            }

            var savedName = mAssetName.Name;
            var savedType = mAssetName.RNameType;
            if (!IsSnapshotInCacheDir())
            {
                // snap在资产目录, 需要移动到新位置
                var targetSnapName = TtEngine.Instance.FileManager.GetRoot2(type) + name + ".snap";
                IO.TtFileManager.MoveFile(mAssetName.Address + ".snap", targetSnapName);
                if (IO.TtFileManager.FileExists(targetSnapName))
                    TtEngine.Instance.SourceControlModule.AddFile(targetSnapName, true);
            }
            // snap在cache目录时, AssetId不变, 路径不变, 无需移动

            TtEngine.Instance.AssetMetaManager.RemoveAMeta(this);
            IO.TtFileManager.DeleteFile(mAssetName.Address + IAssetMeta.MetaExt);

            try
            {
                OnBeforeRenamedAsset(asset, mAssetName);
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }

            RNameManager.Instance.VeryDangrouseRemove(mAssetName);
            mAssetName.VeryDangrouseUpdate(name, type);
            RNameManager.Instance.VeryDangrouseAdd(mAssetName);
            this.SaveAMeta(asset);
            //var tmp = TtAssetMetaManager.LoadAMeta(TtEngine.Instance.FileManager.GetRoot2(type), type, mAssetName.Address + IAssetMeta.MetaExt);
            //TtEngine.Instance.AssetMetaManager.RegAsset(tmp);
            TtEngine.Instance.AssetMetaManager.RegAsset(this);

            asset.SaveAssetTo(mAssetName);
            
            try
            {
                OnAfterRenamedAsset(asset, mAssetName);
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }

            foreach (var i in holdAssets)
            {
                i.SaveAssetTo(i.GetAMeta().GetAssetName());
            }

            DeleteAsset(savedName, savedType);
        }
        public virtual async Thread.Async.TtTask CopyTo(string name, RName.ERNameType type)
        {
            if (mAssetName.Name == name && mAssetName.RNameType == type)
                return;
            IAsset asset = await GetAsset();
            if (asset == null)
                return;
            var tarName = RName.GetRName(name, type);
            var ameta = TtEngine.Instance.AssetMetaManager.NewAMeta(tarName, asset.GetAMeta().GetType());
            ameta.TypeStr = Rtti.TtTypeDesc.TypeOf(asset.GetType()).TypeString;
            foreach (var i in this.RefAssetRNames)
            {
                ameta.AddReferenceAsset(i);
            }
                
            ameta.SaveAMeta(asset);
            asset.AssetName = tarName;
            asset.SaveAssetTo(tarName);
            asset.AssetName = mAssetName;

            if (ameta.IsSnapshotInCacheDir())
            {
                IO.TtFileManager.SureDirectory(IO.TtFileManager.GetParentPathName(ameta.GetSnapshotFilePath()));
            }
            IO.TtFileManager.CopyFile(GetSnapshotFilePath(), ameta.GetSnapshotFilePath());
            if (!ameta.IsSnapshotInCacheDir())
            {
                TtEngine.Instance.SourceControlModule.AddFile(ameta.GetSnapshotFilePath(), true);
            }
        }
        public virtual async Thread.Async.TtTask RenameTo(string name, RName.ERNameType type)
        {
            if (name == mAssetName.Name && type == mAssetName.RNameType)
                return;
            await MoveTo(name, type);
        }
        #endregion

        public string GetSnapshotFilePath()
        {
            bool useAssetDir;
            switch (SnapshotStorage)
            {
                case ESnapshotStorage.InAssetDir:
                    useAssetDir = true;
                    break;
                case ESnapshotStorage.InCacheDir:
                    useAssetDir = false;
                    break;
                default:
                    useAssetDir = TtEngine.Instance.Config.SaveSnapshotInAssetDir;
                    break;
            }

            if (useAssetDir)
            {
                return mAssetName.Address + ".snap";
            }
            else
            {
                var idStr = AssetId.ToString("N"); // 32字符无分隔符
                var bucket = idStr.Substring(0, 2);
                var cacheRoot = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Cache);
                return cacheRoot + "snapshots/" + bucket + "/" + idStr + ".snap";
            }
        }
        public bool IsSnapshotInCacheDir()
        {
            switch (SnapshotStorage)
            {
                case ESnapshotStorage.InAssetDir: return false;
                case ESnapshotStorage.InCacheDir: return true;
                default: return !TtEngine.Instance.Config.SaveSnapshotInAssetDir;
            }
        }
        /// <summary>
        /// 切换 SnapshotStorage 时，将已有的 snap 文件迁移到新路径，并触发重新加载
        /// </summary>
        public void MigrateSnapshotFile(ESnapshotStorage newStorage)
        {
            if (newStorage == SnapshotStorage)
                return;

            var oldPath = GetSnapshotFilePath();
            SnapshotStorage = newStorage;
            var newPath = GetSnapshotFilePath();

            if (oldPath != newPath && IO.TtFileManager.FileExists(oldPath))
            {
                IO.TtFileManager.SureDirectory(IO.TtFileManager.GetParentPathName(newPath));
                IO.TtFileManager.CopyFile(oldPath, newPath);
                IO.TtFileManager.DeleteFile(oldPath);
            }

            SaveAMeta((IAsset)null);
            ResetSnapshot();
        }
        public virtual void ResetSnapshot()
        {
            HasSnapshot = true;

            OnShowIconTimout(0);
        }
        public void SetAssetName(RName rn)
        {
            mAssetName = rn;
            System.Diagnostics.Debug.Assert(rn.Name.EndsWith(MetaExt) == false);
        }
        public RName GetAssetName()
        {
            return mAssetName;
        }
        [Rtti.Meta, Browsable(false)]
        public RName AssetName
        {
            get { return mAssetName; }
        }
        public void SaveAMeta(IAsset asset)
        {
            if (mAssetName != null)
            {
                if (asset != null)
                {
                    TypeStr = Rtti.TtTypeDesc.TypeOf(asset.GetType()).TypeString;
                }
                var fileName = mAssetName.Address + MetaExt;
                SaveAMeta(fileName);
            }
        }

        public void SaveAMeta(string fileName)
        {
            IO.TtFileManager.SaveObjectToXml(fileName, this);
            if (TtEngine.Instance != null)
                TtEngine.Instance.SourceControlModule?.AddFile(fileName, true);
        }
        public void GetAllRefAssets(HashSet<IAssetMeta> names)
        {
            foreach (var i in RefAssetRNames)
            {
                var meta = i.AMeta;
                if (meta==null)
                    continue;
                if (names.Contains(meta))
                    continue;
                
                names.Add(meta);
                meta.GetAllRefAssets(names);
            }
        }
        public async Thread.Async.TtTask PackRefAssetsTo(RName target)
        {
            TtEngine.Instance.BlockOperation($"{this.AssetName}: PackRefAssetsTo {target}");
            var metas = new HashSet<IO.IAssetMeta>();
            metas.Add(this);
            GetAllRefAssets(metas);

            List<IAsset> holders = new List<IAsset>();
            foreach (var i in metas)
            {
                var asset = await i.GetAsset();
                holders.Add(asset);
            }

            var saveDict = new Dictionary<IAssetMeta, KeyValuePair<string, RName.ERNameType>>();
            foreach (var i in metas)
            {
                saveDict.Add(i, new KeyValuePair<string, RName.ERNameType>(i.AssetName.Name, i.AssetName.RNameType));
                string outName;
                RName.ERNameType outType;
                NameMap(target, i.AssetName.Name, i.AssetName.RNameType, out outName, out outType);
                i.AssetName.VeryDangrouseUpdate(outName, outType);
            }

            foreach (var i in holders)
            {
                var dir = IO.TtFileManager.GetBaseDirectory(i.AssetName.Address);
                IO.TtFileManager.SureDirectory(dir);
                var saveId = i.GetAMeta().AssetId;
                i.GetAMeta().AssetId = Guid.NewGuid();
                i.SaveAssetTo(i.AssetName);
                i.GetAMeta().AssetId = saveId;
            }

            foreach (var i in metas)
            {
                if (saveDict.TryGetValue(i, out var sv))
                {
                    i.AssetName.VeryDangrouseUpdate(sv.Key, sv.Value);
                }
            }

            TtEngine.Instance.AssetMetaManager.LoadMetas(target.Address);

            TtEngine.Instance.ResumeOperation();
        }
        protected void NameMap(RName target, string name, RName.ERNameType type, out string outName, out RName.ERNameType outType)
        {
            outType = target.RNameType;
            if (RName.GetRName(name, type) == this.AssetName)
            {
                outName = target.Name + this.AssetName.PureName + this.AssetName.ExtName;
                return;
            }

            var left = this.AssetName.Name.Split('/');
            var right = name.Split('/');

            int cmpPos = 0;
            while (true)
            {
                if (cmpPos >= left.Length || cmpPos >= right.Length)
                    break;
                if (left[cmpPos] == right[cmpPos])
                    cmpPos++;
                else
                    break;
            }
            outName = target.Name;
            for (; cmpPos < right.Length; cmpPos++)
            {
                outName += right[cmpPos];
                if (cmpPos != right.Length - 1)
                    outName += "/";
            }
            //int cmpPos = 0;
            //while (true)
            //{
            //    if (cmpPos >= this.AssetName.Name.Length || cmpPos >= name.Length)
            //    {
            //        break;
            //    }
            //    if (string.Compare(this.AssetName.Name, 0, name, 0, cmpPos, true) == 0)
            //    {
            //        cmpPos++;
            //    }
            //    else
            //    {
            //        break;
            //    }
            //}

            //outName = target.Name + name.Substring(cmpPos);
        }
        public virtual bool CanRefAssetType(IAssetMeta ameta)
        {
            return true;
        }
        public virtual bool OnOpenAsset()
        {
            return false;
        }

        #region UI
        protected EGui.UIProxy.MenuItemProxy.MenuState mExplorerToMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        protected EGui.UIProxy.MenuItemProxy.MenuState mRefGraphMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        protected EGui.UIProxy.MenuItemProxy.MenuState mCopyRNameMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        protected EGui.UIProxy.MenuItemProxy.MenuState mDeleteMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        protected EGui.UIProxy.MenuItemProxy.MenuState mRenameMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        protected EGui.UIProxy.MenuItemProxy.MenuState mMoveToMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        protected EGui.UIProxy.MenuItemProxy.MenuState mCopyToMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        protected EGui.UIProxy.MenuItemProxy.MenuState mPackToMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        internal Thread.Async.TtTask<Editor.TtSnapshot>? Task;
        [ThreadStatic]
        static bool? mSnapshotAutoGenOverride;
        static bool AllowSnapshotAutoGen => mSnapshotAutoGenOverride ?? true;
        public virtual Color4b GetBorderColor()
        {
            return EGui.UCoreStyles.Instance.SnapBorderColor;
        }
        static Vector2 tempDelta0 = new Vector2(8, 8);
        static Vector2 tempDelta = new Vector2(12, 15);
        public virtual unsafe void OnDraw(in ImDrawList cmdlist, in Vector2 sz, EGui.Controls.TtContentBrowser ContentBrowser, float scale)
        {
            OnDraw(in cmdlist, in Vector2.Zero, in sz, ContentBrowser, scale);
        }
        public virtual unsafe void OnDraw(in ImDrawList cmdlist, in Vector2 offset, in Vector2 sz, EGui.Controls.TtContentBrowser ContentBrowser, float scale)
        {
            var dpiScale = ImGuiAPI.GetWindowDpiScale();
            scale *= dpiScale;

            var cfg = EGui.UIProxy.StyleConfig.Instance;
            var start = ImGuiAPI.GetItemRectMin() + offset;
            var end = start + sz;
            var rounding = cfg.ContentBrowserTileRounding;
            var hovered = ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_RectOnly) &&
                ImGuiAPI.IsWindowFocused(ImGuiFocusedFlags_.ImGuiFocusedFlags_RootAndChildWindows | ImGuiFocusedFlags_.ImGuiFocusedFlags_DockHierarchy);

            // Drag-drop preview draws outside ContentBrowser's DrawAssetTileBackground, so paint a card base then.
            if (offset.X != 0.0f || offset.Y != 0.0f)
            {
                var cardBg = IsSelected ? cfg.ContentBrowserAssetTileSelectedBg : cfg.ContentBrowserAssetTileBg;
                var cardBorder = IsSelected ? cfg.ContentBrowserAssetTileSelectedBorder : cfg.ContentBrowserAssetTileBorder;
                cmdlist.AddRectFilled(in start, in end, cardBg, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
                cmdlist.AddRect(in start, in end, cardBorder, rounding, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            }

            var accentColor = (uint)GetBorderColor().ToR8G8B8A8();
            var pad = MathF.Max(6.0f, sz.X * 0.06f);
            var snapSize = sz.X - pad * 2.0f;
            var maxSnapHeight = sz.Y - 46.0f * scale;
            if (snapSize > maxSnapHeight && maxSnapHeight > 24.0f)
                snapSize = maxSnapHeight;

            var snapStart = new Vector2(start.X + (sz.X - snapSize) * 0.5f, start.Y + 6.0f * scale);
            var snapEnd = snapStart + new Vector2(snapSize, snapSize);

            // Recessed dark thumbnail well
            cmdlist.AddRectFilled(in snapStart, in snapEnd, cfg.SecondPanelBackground, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            OnDrawSnapshotForContentBrowser(in cmdlist, ref snapStart, ref snapEnd, ContentBrowser?.AutoGenerateSnapshots ?? true);
            cmdlist.AddRect(in snapStart, in snapEnd, cfg.BorderColor, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);

            // Clean UE5-style semantic type color bar anchored along the bottom of the thumbnail well
            var typeStripMin = new Vector2(snapStart.X + 1.0f, snapEnd.Y - 2.5f);
            var typeStripMax = new Vector2(snapEnd.X - 1.0f, snapEnd.Y);
            cmdlist.AddRectFilled(in typeStripMin, in typeStripMax, accentColor, 2.0f, ImDrawFlags_.ImDrawFlags_RoundCornersBottom);

            // Optional indicator badge overlaid cleanly in top-right of thumbnail well
            var indicatorStart = new Vector2(snapStart.X + snapSize * 0.5f, snapStart.Y + 2.0f);
            var indicatorEnd = new Vector2(snapEnd.X - 2.0f, snapStart.Y + 18.0f * scale);
            OnDrawIndicator(cmdlist, ref indicatorStart, ref indicatorEnd);

            // Bottom metadata section: clipped asset name + subtle semantic type subtitle
            var nameColor = cfg.TextColor;
            var typeFontColor = cfg.TextSecondaryColor;
            if (IsSelected)
            {
                nameColor = 0xFFFFFFFFu;
                typeFontColor = cfg.TextColor;
            }
            else if (hovered)
            {
                nameColor = cfg.TextHoveredColor;
            }

            var textMaxWidth = sz.X - pad * 2.0f;
            var fullName = IO.TtFileManager.GetPureName(GetAssetName().Name);
            var typeName = GetAssetTypeName();

            cmdlist.PushClipRect(in start, in end, true);

            TtEngine.Instance.GfxDevice.SlateRenderer.PushFont((int)EGui.Slate.TtBaseRenderer.enFont.Font_15px);
            var displayName = EGui.UIProxy.EditorIcons.TruncateToWidth(fullName, textMaxWidth);
            var namePos = new Vector2(start.X + pad, snapEnd.Y + 6.0f * scale);
            cmdlist.AddText(in namePos, nameColor, displayName, null);
            var nameHeight = ImGuiAPI.CalcTextSize(displayName, false, -1).Y;
            TtEngine.Instance.GfxDevice.SlateRenderer.PopFont();

            TtEngine.Instance.GfxDevice.SlateRenderer.PushFont((int)EGui.Slate.TtBaseRenderer.enFont.Font_13px);
            var displayType = EGui.UIProxy.EditorIcons.TruncateToWidth(typeName, textMaxWidth);
            var typePos = new Vector2(start.X + pad, namePos.Y + nameHeight + 2.0f * scale);
            cmdlist.AddText(in typePos, typeFontColor, displayType, null);
            TtEngine.Instance.GfxDevice.SlateRenderer.PopFont();

            cmdlist.PopClipRect();

            if (hovered && (offset.X == 0.0f && offset.Y == 0.0f))
            {
                ImGuiAPI.SetTooltip($"{fullName}\n{typeName}  ·  {GetAssetName().Name}");
            }

            DrawPopMenu(ContentBrowser);
        }
        protected void DrawPopMenu(EGui.Controls.TtContentBrowser ContentBrowser)
        {
            if (ImGuiAPI.BeginPopupContextItem(mAssetName.Address, ImGuiPopupFlags_.ImGuiPopupFlags_MouseButtonRight))
            {
                OnDrawPopMenu(ContentBrowser);
                ImGuiAPI.EndPopup();
            }
            else
            {
                var createNewAssetValueStore = ContentBrowser.CreateNewAssets;
                ContentBrowser.CreateNewAssets = createNewAssetValueStore;
            }
        }
        protected virtual void OnDrawPopMenu(EGui.Controls.TtContentBrowser ContentBrowser)
        {
            var createNewAssetValueStore = ContentBrowser.CreateNewAssets;
            ContentBrowser.CreateNewAssets = false;
            var drawList = ImGuiAPI.GetWindowDrawList();
            Support.TtAnyPointer menuData = new Support.TtAnyPointer();

            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("ExplorerTo"), null, false, null, in drawList, in menuData, ref mExplorerToMenuState))
            {
                var psi = new System.Diagnostics.ProcessStartInfo("Explorer.exe");
                psi.Arguments = "/e,/select," + mAssetName.Address.Replace("/", "\\");
                System.Diagnostics.Process.Start(psi);
            }
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("RefGraph"), null, false, null, in drawList, in menuData, ref mRefGraphMenuState))
            {
                var rn = RName.GetRName(mAssetName.Name + IAssetMeta.MetaExt, mAssetName.RNameType);
                Editor.TtAssetEditorManager.TryOpenEditor(typeof(Editor.Forms.TtAssetReferViewer), rn, this, true).AddWaitTask();
            }
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("CopyRName"), null, false, null, in drawList, in menuData, ref mCopyRNameMenuState))
            {
                ImGuiAPI.SetClipboardText(RName.GetRName(mAssetName.Name + IAssetMeta.MetaExt, mAssetName.RNameType).ToString());
            }
            ImGuiAPI.Separator();
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("Delete"), null, false, null, in drawList, in menuData, ref mDeleteMenuState))
            {
                ContentBrowser.OperationAsset(this, EGui.Controls.TtContentBrowser.EAssetOperationType.Delete);
                ContentBrowser.CreateNewAssets = createNewAssetValueStore;
            }
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("Rename"), null, false, null, in drawList, in menuData, ref mRenameMenuState))
            {
                ContentBrowser.OperationAsset(this, EGui.Controls.TtContentBrowser.EAssetOperationType.Rename);
            }
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("MoveTo"), null, false, null, in drawList, in menuData, ref mMoveToMenuState))
            {
                ContentBrowser.OperationAsset(this, EGui.Controls.TtContentBrowser.EAssetOperationType.MoveTo);
            }
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("CopyTo"), null, false, null, in drawList, in menuData, ref mCopyToMenuState))
            {
                ContentBrowser.OperationAsset(this, EGui.Controls.TtContentBrowser.EAssetOperationType.CopyTo);
            }
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("PackTo"), null, false, null, in drawList, in menuData, ref mPackToMenuState))
            {
                ContentBrowser.OperationAsset(this, EGui.Controls.TtContentBrowser.EAssetOperationType.PackTo);
            }
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("GenSnapshot"), null, false, null, in drawList, in menuData, ref mPackToMenuState))
            {
                this.AutoGenSnapshot().AddWaitTask();
            }
            if (ImGuiAPI.BeginMenu(TtLocalization.Tr("SnapshotStorage"), true))
            {
                var curStorage = SnapshotStorage;
                if (ImGuiAPI.MenuItem(TtLocalization.Tr("Default"), null, curStorage == ESnapshotStorage.Default, true))
                {
                    MigrateSnapshotFile(ESnapshotStorage.Default);
                }
                if (ImGuiAPI.MenuItem(TtLocalization.Tr("InAssetDir"), null, curStorage == ESnapshotStorage.InAssetDir, true))
                {
                    MigrateSnapshotFile(ESnapshotStorage.InAssetDir);
                }
                if (ImGuiAPI.MenuItem(TtLocalization.Tr("InCacheDir"), null, curStorage == ESnapshotStorage.InCacheDir, true))
                {
                    MigrateSnapshotFile(ESnapshotStorage.InCacheDir);
                }
                ImGuiAPI.EndMenu();
            }
            if (OnDrawContextMenu(ref drawList))
                ContentBrowser.CreateNewAssets = createNewAssetValueStore;
        }
        protected virtual bool OnDrawContextMenu(ref ImDrawList cmdlist)
        {
            return false;
        }
        public virtual void OnShowIconTimout(int time)
        {
            if (Task != null && Task.Value.IsCompleted)
            {
                Task.Value.DirectResult?.mTextureRSV?.Dispose();
                Task = null;
            }
        }
        public unsafe void OnDrawSnapshotForContentBrowser(in ImDrawList cmdlist, ref Vector2 start, ref Vector2 end, bool autoGenerate)
        {
            var oldValue = mSnapshotAutoGenOverride;
            mSnapshotAutoGenOverride = autoGenerate;
            try
            {
                OnDrawSnapshot(in cmdlist, ref start, ref end);
            }
            finally
            {
                mSnapshotAutoGenOverride = oldValue;
            }
        }
        public unsafe virtual void OnDrawSnapshot(in ImDrawList cmdlist, ref Vector2 start, ref Vector2 end)
        {
            if (HasSnapshot == false)
                return;
            
            if (Task == null)
            {
                Task = Editor.TtSnapshot.Load(this, AllowSnapshotAutoGen);
                return;
            }
            else if (Task.Value.IsCompleted == true)
            {
                if (Task.Value.DirectResult == null)
                {
                    HasSnapshot = false;
                    Task = null;
                }
                else
                {
                    ImTextureRef imTextureRef = new ImTextureRef();
                    imTextureRef.m__TexID = (ulong)Task.Value.DirectResult.mTextureRSV.GetTextureHandle();
                    cmdlist.AddImage(imTextureRef, in start, in end, in Vector2.Zero, in Vector2.One, 0xFFFFFFFF);
                }
            }
        }
        public unsafe virtual void OnDrawIndicator(in ImDrawList cmdlist, ref Vector2 start, ref Vector2 end)
        {
        }

        public async Thread.Async.TtTask<bool> AutoGenSnapshot()
        {
            using (var creator = new Editor.TtSnapshotCreator())
            {
                await creator.Initialize();
                return await creator.Snapshot(this, false);
            }   
        }
        public virtual async Thread.Async.TtTask<List<GamePlay.Scene.TtNode>> GetSnapshotNodes(Graphics.Pipeline.TtOffscreenRenderer renderer)
        {
            await Thread.TtAsyncDummyClass.DummyFunc();
            return null;
        }
        public virtual UI.Controls.TtUIElement GetSnapshotHUD()
        {
            return null;
        }
        #endregion

        [Rtti.Meta("")]
        public EGui.TtUVAnim Icon
        {
            get;
            set;
        } = new EGui.TtUVAnim();
        [Rtti.Meta("")]
        public string TypeStr { get; set; }
        [Rtti.Meta("")]
        public string Description { get; set; } = "This is a Asset";
        [Rtti.Meta("")]
        public Guid AssetId { get; set; }

        /// <summary>
        /// 取"该给这个资产用的 AssetId": 同名资产已存在就沿用它的, 否则新建一个。
        /// 建 ameta 时一律用它代替裸写 Guid.NewGuid()。
        ///
        /// 为何必须沿用: AssetId 是引用解析的稳定锚点。IReader.Read(out RName) 先拿存档里的
        /// AssetId 去查 AssetMetaManager, 查到就用它当前的名字, 查不到才回退到存档里的名字字符串
        /// (IReader.cs 的 Version101 分支)。也就是说 AssetId 存在的唯一目的就是"资产改名/移动后
        /// 旧引用仍能找到它"。重新导入若换掉 AssetId, 这个能力就被静默废掉: 只要资产还没改名,
        /// 名字回退兜得住, 一切看着正常; 等哪天有人挪了目录或重命名, 所有旧引用一起断。
        ///
        /// 另一个立即可见的后果: GetSnapshotPath 按 AssetId 分桶存缩略图, 换 Id 会让已有 snap
        /// 变成没人引用的孤儿文件, 同时 AssetMetaManager.Assets 里也会残留旧 Guid 的幽灵条目。
        ///
        /// 注册表里查不到时还要落盘找一次: 导入可能发生在没做过全量 LoadMetas 的场合
        /// (命令行 cook、各类工具进程), 那时注册表是空的, 只认注册表就会把磁盘上原有的 Id 丢掉。
        /// </summary>
        public static Guid AcquireAssetId(RName name)
        {
            if (name == null)
                return Guid.NewGuid();

            var registered = TtEngine.Instance.AssetMetaManager.GetAssetMeta(name);
            if (registered != null && registered.AssetId != Guid.Empty)
                return registered.AssetId;

            var metaFile = name.Address + IAssetMeta.MetaExt;
            if (IO.TtFileManager.FileExists(metaFile))
            {
                try
                {
                    var onDisk = IO.TtFileManager.LoadXmlToObject(metaFile) as IAssetMeta;
                    if (onDisk != null && onDisk.AssetId != Guid.Empty)
                        return onDisk.AssetId;
                }
                catch (Exception ex)
                {
                    // .ameta 坏了不能挡住导入 —— 新建一个 Id 让导入跑完, 但要留下记录,
                    // 因为这意味着那个资产的旧引用确实会断, 不该悄无声息。
                    Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning,
                        $"Failed to read existing AssetId from '{metaFile}' ({ex.Message}); a new AssetId will be assigned and references that relied on the old one will break.");
                }
            }
            return Guid.NewGuid();
        }
        [Rtti.Meta("")]
        public List<RName> RefAssetRNames { get; set; } = new List<RName>();
        public List<IO.IAssetMeta> mRefAssetMetas = null;
        public List<IO.IAssetMeta> RefAssetMetas
        {
            get
            {
                if (mRefAssetMetas == null)
                {
                    if (RefAssetRNames.Count == 0)
                        return null;
                    foreach(var i in RefAssetRNames)
                    {
                        var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(i.AssetId);
                        if (ameta==null)
                        {
                            continue;
                        }
                        mRefAssetMetas.Add(ameta);
                    }
                }
                return mRefAssetMetas;
            }
        }

        public void TryFixRefAssetRNames()
        {
            foreach (var i in RefAssetRNames)
            {
                var meta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(i.AssetId);
                if (meta==null)
                    continue;
                if (meta.AssetName!=i)
                {
                    System.Diagnostics.Debug.Assert(false);
                }
            }
        }

        [Rtti.Meta("")]
        public List<TtFileInfo> AssetFiles { get; set; } = new List<TtFileInfo>();

        public long ShowIconTime;

        public void ClearAssetFiles()
        {
            AssetFiles.Clear();
        }
        public void AddAssetFile(string file)
        {
            if (file == null)
                return;
            file = TtFileManager.GetRegularPath(file);
            file = TtFileManager.GetRelativePath(AssetName.AbsParentPath, file);
            foreach (var i in AssetFiles)
            {
                if (i.Path == file)
                {
                    if (false==i.UpdateHash(AssetName.AbsParentPath))
                    {
                        Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"AddAssetFile UpdateHash failed:{file}");
                    }
                    return;
                }
            }
            var t = new TtFileInfo();
            t.Path = file;
            if (false==t.UpdateHash(AssetName.AbsParentPath))
            {
                Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"AddAssetFile UpdateHash failed:{file}");
            }
            AssetFiles.Add(t);
        }

        public void AddReferenceAsset(RName rn)
        {
            if (rn == null)
                return;
            if (RefAssetRNames.Contains(rn))
                return;
            RefAssetRNames.Add(rn);
            mRefAssetMetas = null;
        }
        bool mDraggingInViewport = false;
        public virtual bool DraggingInViewport
        {
            get => mDraggingInViewport;
            set
            {
                mDraggingInViewport = value;
            }
        }
        public virtual async Thread.Async.TtTask OnDragTo(Graphics.Pipeline.TtViewportSlate vpSlate)
        {
            DraggingInViewport = false;
            await TtAsyncDummyClass.DummyFunc();
        }
        public virtual async Thread.Async.TtTask OnDragging(Graphics.Pipeline.TtViewportSlate vpSlate)
        {
            await TtAsyncDummyClass.DummyFunc();
        }
        public virtual bool CanDrawOnDragging()
        {
            if (DraggingInViewport)
                return false;
            return true;
        }

        public virtual void DrawTooltip()
        {
            var name = GetAssetName();
            CtrlUtility.DrawHelper(
                "Name: " + name.Name,
                "Desc: " + Description,
                "Address: " + name.Address);
        }
    }
    public class TtAssetMetaManager
    {
        ~TtAssetMetaManager()
        {
            Cleanup();
        }
        public void Cleanup()
        {
            foreach (var i in Assets)
            {
                i.Value.OnShowIconTimout(-1);
                i.Value.ShowIconTime = 0;

                i.Value.Cleanup();
            }
            Assets.Clear();

            RNameAssets.Clear();
        }
        public Dictionary<Guid, IAssetMeta> Assets { get; } = new Dictionary<Guid, IAssetMeta>();
        public Dictionary<RName, IAssetMeta> RNameAssets { get; } = new Dictionary<RName, IAssetMeta>();
        public void RemoveAMeta(IAssetMeta ameta)
        {
            if (ameta == null)
                return;

            Assets.Remove(ameta.AssetId);
            RemoveAMeta(ameta.GetAssetName(), false);
        }
        public void RemoveAMeta(RName assetName)
        {
            RemoveAMeta(assetName, true);
        }
        void RemoveAMeta(RName assetName, bool removeAssetId)
        {
            if (assetName == null)
                return;

            lock (this)
            {
                if (RNameAssets.TryGetValue(assetName, out var ameta))
                {
                    RNameAssets.Remove(assetName);
                    if (removeAssetId && ameta != null)
                        Assets.Remove(ameta.AssetId);
                    return;
                }

                RName removeKey = null;
                IAssetMeta removeMeta = null;
                foreach (var i in RNameAssets)
                {
                    var key = i.Key;
                    if (key != null &&
                        key.RNameType == assetName.RNameType &&
                        string.Equals(key.Name, assetName.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        removeKey = key;
                        removeMeta = i.Value;
                        break;
                    }
                }
                if (removeKey != null)
                {
                    RNameAssets.Remove(removeKey);
                    if (removeAssetId && removeMeta != null)
                        Assets.Remove(removeMeta.AssetId);
                }
            }
        }
        public IAssetMeta GetAssetMeta(Guid id)
        {
            IAssetMeta result;
            if (Assets.TryGetValue(id, out result))
                return result;
            return null;
        }
        public IAssetMeta GetAssetMeta(RName name)
        {
            lock(this)
            {
                if (name == null)
                    return null;
                IAssetMeta result;
                if (RNameAssets.TryGetValue(name, out result))
                    return result;
                return null;
            }
        }
        public static string ItemShadowImgName = "uestyle/content/uniformshadow.srv";
        public void LoadMetas(string dir)
        {
            // Runtime 根（cache/bake/runtime）位于 Cache 下，GetRootDirType 会误判成 Cache，必须先显式匹配。
            var runtimeRoot = TtEngine.Instance.FileManager.GetRoot2(RName.ERNameType.Runtime);
            var normalizedDir = TtFileManager.GetValidDirectory(dir);
            RName.ERNameType rnType = RName.ERNameType.Game;
            string root;
            if (!string.IsNullOrEmpty(runtimeRoot) && normalizedDir.StartsWith(runtimeRoot))
            {
                rnType = RName.ERNameType.Runtime;
                root = runtimeRoot;
            }
            else
            {
                var type = TtEngine.Instance.FileManager.GetRootDirType(dir);
                switch(type)
                {
                    case TtFileManager.ERootDir.Game:
                        rnType = RName.ERNameType.Game;
                        break;
                    case TtFileManager.ERootDir.Engine:
                        rnType = RName.ERNameType.Engine;
                        break;
                    case TtFileManager.ERootDir.Cloud:
                        rnType = RName.ERNameType.Cloud;
                        break;
                }
                root = TtEngine.Instance.FileManager.GetRoot(type);
            }
            var metas = IO.TtFileManager.GetFiles(dir, "*" + IAssetMeta.MetaExt, true);
            foreach (var i in metas)
            {
                var m = LoadAMeta(root, rnType, i);
                if (m == null)
                {
                    Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"{i} is not a IAssetMeta");
                    continue;
                }
                IAssetMeta om;
                if (Assets.TryGetValue(m.AssetId, out om))
                {
                    Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"{m.RefAssetRNames} ID repeat:{om.GetAssetName()}");
                    continue;
                }
                Assets.Add(m.AssetId, m);
                RNameAssets[m.GetAssetName()] = m;
            }
        }
        public static IAssetMeta LoadAMeta(string root, RName.ERNameType rnType, string file)
        {
            var m = IO.TtFileManager.LoadXmlToObject(file) as IAssetMeta;
            if (m == null)
                return null;
            var rn = IO.TtFileManager.GetRelativePath(root, file);
            m.SetAssetName(RName.GetRName(rn.Substring(0, rn.Length - 6), rnType));
            m.AssetStatus = IAssetMeta.EAssetStatus.Valid;
            RName.CheckAssetState(m);
            return m;
        }
        public void LoadMetas()
        {
            LoadMetas(TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Engine));
            LoadMetas(TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Game));
            LoadMetas(TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Cloud));
            var runtimeRoot = TtEngine.Instance.FileManager.GetRoot2(RName.ERNameType.Runtime);
            if (!string.IsNullOrEmpty(runtimeRoot) && IO.TtFileManager.DirectoryExists(runtimeRoot))
                LoadMetas(runtimeRoot);

            foreach (var i in this.Assets)
            {
                i.Value.TryFixRefAssetRNames();
            }

            if (TtEngine.Instance.UIProxyManager[ItemShadowImgName] == null)
                TtEngine.Instance.UIProxyManager[ItemShadowImgName] = new EGui.UIProxy.BoxImageProxy(RName.GetRName(ItemShadowImgName, RName.ERNameType.Engine), new Thickness(16.0f / 64.0f, 16.0f / 64.0f, 16.0f / 64.0f, 16.0f / 64.0f));
        }
        public T NewAsset<T>(RName name) where T : class, IAsset, new()
        {
            IAssetMeta ameta;
            if (RNameAssets.TryGetValue(name, out ameta))
            {
                return null;
            }
            var asset = new T();
            asset.AssetName = name;
            ameta = asset.CreateAMeta();
            ameta.SetAssetName(name);
            ameta.AssetId = Guid.NewGuid();
            ameta.TypeStr = Rtti.TtTypeDesc.TypeOf(typeof(T)).TypeString;
            ameta.SaveAMeta(asset);
            Assets.Add(ameta.AssetId, ameta);
            RNameAssets.Add(ameta.GetAssetName(), ameta);

            return asset;
        }
        public IAsset NewAsset(RName name, System.Type type)
        {
            IAssetMeta ameta;
            if (RNameAssets.TryGetValue(name, out ameta))
            {
                return null;
            }
            var asset = Rtti.TtTypeDescManager.CreateInstance(type) as IAsset;
            if (asset == null)
                return null;
            asset.AssetName = name;
            ameta = asset.CreateAMeta();
            ameta.SetAssetName(name);
            ameta.AssetId = Guid.NewGuid();
            ameta.TypeStr = Rtti.TtTypeDesc.TypeOf(type).TypeString;
            ameta.SaveAMeta(asset);
            Assets.Add(ameta.AssetId, ameta);
            RNameAssets.Add(ameta.GetAssetName(), ameta);

            return asset;
        }
        public IAssetMeta NewAMeta(RName name, System.Type metaType)
        {
            IAssetMeta ameta;
            if (RNameAssets.TryGetValue(name, out ameta))
            {
                return null;
            }
            ameta = Rtti.TtTypeDescManager.CreateInstance(metaType) as IAssetMeta;
            ameta.SetAssetName(name);
            ameta.AssetId = Guid.NewGuid();
            //ameta.TypeStr = Rtti.UTypeDescManager.Instance.GetTypeStringFromType(type);
            ameta.SaveAMeta((IAsset)null);
            Assets.Add(ameta.AssetId, ameta);
            RNameAssets.Add(ameta.GetAssetName(), ameta);
            return ameta;
        }
        public IAssetCreateAttribute ImportAsset(RName dir, Rtti.TtTypeDesc type, string ext)
        {
            var attrs = type.GetCustomAttributes(typeof(IAssetCreateAttribute), true);
            if (attrs.Length > 0)
            {
                var importer = attrs[0] as IAssetCreateAttribute;
                var task = importer.DoCreate(dir, type, ext);
                TtEngine.Instance.TaskCollector.AddWaitTask(task);
                return importer;
            }
            return null;
        }
        public async Thread.Async.TtTask<IAssetCreateAttribute> AwaitImportAsset(RName dir, Rtti.TtTypeDesc type, string ext)
        {
            var attrs = type.GetCustomAttributes(typeof(IAssetCreateAttribute), true);
            if (attrs.Length > 0)
            {
                var importer = attrs[0] as IAssetCreateAttribute;
                await importer.DoCreate(dir, type, ext);
                return importer;
            }
            return null;
        }
        public bool RegAsset(IAssetMeta ameta, bool bForce = false)
        {
            lock (this)
            {
                if (Assets.ContainsKey(ameta.AssetId) ||
                RNameAssets.ContainsKey(ameta.GetAssetName()))
                {
                    if (bForce)
                    {
                        Profiler.Log.WriteLine<Profiler.TtAssetGategory>(Profiler.ELogTag.Error, $"RegAsset {ameta.AssetName}/{ameta.AssetId} failed ");
                        return false;
                    }
                    else
                    {
                        Assets[ameta.AssetId] = ameta;
                        RNameAssets[ameta.GetAssetName()] = ameta;
                        return true;
                    }
                }
                Assets.Add(ameta.AssetId, ameta);
                RNameAssets.Add(ameta.GetAssetName(), ameta);
            }

            return true;
        }
        public void GetAssetHolder(IAssetMeta ameta, List<IAssetMeta> holders)
        {
            foreach(var i in Assets)
            {
                if (i.Value.CanRefAssetType(ameta) == false)
                    continue;
                if (i.Value.RefAssetRNames.Contains(ameta.GetAssetName()))
                {
                    holders.Add(i.Value);
                }
            }
        }
        public async Thread.Async.TtTask GetAssetHolder(IAssetMeta ameta, Dictionary<RName, IAsset> holders)
        {
            foreach (var i in Assets)
            {
                if (i.Value.CanRefAssetType(ameta) == false)
                    continue;
                var name = i.Value.GetAssetName();
                if (holders.ContainsKey(name))
                {
                    continue;
                }
                if (i.Value.RefAssetRNames.Contains(ameta.GetAssetName()))
                {
                    var ast = await i.Value.GetAsset();
                    holders.Add(name, ast);
                }
            }
        }
        public long LastestCheckTime = 0;
        public void EditorCheckShowIconTimeout()
        {
            var tickCount = TtEngine.Instance.CurrentTickCountUS;
            if(tickCount - LastestCheckTime > 15*1000 * 1000)
            {
                LastestCheckTime = tickCount;
            }
            else
            {
                return;
            }
            foreach(var i in Assets)
            {
                if (i.Value.ShowIconTime != 0 && (int)(tickCount - i.Value.ShowIconTime) > 1000 * 1000 * 15)
                {//15秒没有被预览，通知AssetMeta做资源卸载处理
                    i.Value.OnShowIconTimout((int)((tickCount - i.Value.ShowIconTime) / 1000 * 1000));
                    i.Value.ShowIconTime = 0;
                }
            }
        }
        public void TourAssetMetas<T, Tv>(Func<RName, T, Tv, bool> func, Tv userData) where T : IAssetMeta
        {
            if (func == null)
                return;

            foreach(var i in RNameAssets)
            {
                if (!(i.Value is T))
                    continue;
                if (func.Invoke(i.Key, (T)i.Value, userData))
                    return;
            }
        }
    }
}

namespace EngineNS
{
    partial class TtEngine
    {
        public IO.TtAssetMetaManager AssetMetaManager { get; } = new IO.TtAssetMetaManager();
    }
}

namespace EngineNS.UnitTest
{
    [UnitTest.TtTest]
    public class UTest_AssetMeta
    {
        public void UnitTestEntrance()
        {
            //IO.FileManager.SureDirectory(RName.GetRName("UTest").Address);
            //var rn = RName.GetRName("UTest/test_icon.uvanim");
            //var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(rn);
            //if (ameta == null)
            //{
            //    var rnAsset = RName.GetRName("UTest/test_icon.uvanim");
            //    var asset = TtEngine.Instance.AssetMetaManager.NewAsset<EGui.UUvAnim>(rnAsset);
            //    asset.SaveAssetTo(rnAsset);
            //}
        }
    }
}
