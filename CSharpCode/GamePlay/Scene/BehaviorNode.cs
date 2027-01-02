using EngineNS.Thread.Async;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace EngineNS.GamePlay.Scene
{
    public class TtBehaviorAMeta : IO.IAssetMeta
    {
        EGui.UIProxy.MenuItemProxy.MenuState mOpenIdeMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        public override string TypeExt
        {
            get => TtBehavior.AssetExt;
        }
        public override string GetAssetTypeName()
        {
            return "Behavior";
        }
        public override async Thread.Async.TtTask<IO.IAsset> GetAsset(params object[] args)
        {
            //return await TtEngine.Instance.GfxDevice.TextureManager.GetTexture(GetAssetName());
            return null;
        }
        public override bool CanRefAssetType(IO.IAssetMeta ameta)
        {
            return false;
        }
        public override bool OnOpenAsset()
        {
            var filePath = GetAssetName()?.Address;
            if (string.IsNullOrEmpty(filePath))
                return false;
            return Bricks.DevIDE.TtDevIDEPlugin.OpenFileInIDE(filePath, 1, preferVSCode: true);
        }
        protected override bool OnDrawContextMenu(ref ImDrawList cmdlist)
        {
            Support.TtAnyPointer menuData = new Support.TtAnyPointer();
            if (EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("Goto Source"), null, false, null, in cmdlist, in menuData, ref mOpenIdeMenuState))
            {
                OnOpenAsset();
                return true;
            }
            return false;
        }
    }
    [TtBehavior.Import]
    [IO.AssetCreateMenu(MenuName = "Script/Behavior")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public class TtBehavior : IO.BaseSerializer, IO.IAsset
    {
        public const string AssetExt = ".cs";
        public string TypeExt { get => AssetExt; }
        public class ImportAttribute : IO.IAssetCreateAttribute
        {
            bool bPopOpen = false;
            RName mDir;
            string mName;
            string mSourceFile;
            ImGui.ImGuiFileDialog mFileDialog = TtEngine.Instance.EditorInstance.FileDialog.mFileDialog;
            public override async Thread.Async.TtTask DoCreate(RName dir, Rtti.TtTypeDesc type, string ext)
            {
                mDir = dir;
            }
            public override unsafe bool OnDraw(EGui.Controls.TtContentBrowser ContentBrowser)
            {
                if (bPopOpen == false)
                    ImGuiAPI.OpenPopup($"Select CS", ImGuiPopupFlags_.ImGuiPopupFlags_None);
                bool retValue = false;
                var visible = true;
                ImGuiAPI.SetNextWindowSize(new Vector2(200, 500), ImGuiCond_.ImGuiCond_FirstUseEver);
                if (ImGuiAPI.BeginPopupModal($"Select CS", &visible, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    if (string.IsNullOrEmpty(ContentBrowser.CurrentImporterFile))
                    {
                        var sz = new Vector2(-1, 0);
                        if (ImGuiAPI.Button(TtLocalization.Tr("Select CS"), in sz))
                        {
                            mFileDialog.OpenModal("ChooseFileDlgKey", "Choose File", ".cs", ".");
                        }
                        // display
                        if (mFileDialog.DisplayDialog("ChooseFileDlgKey"))
                        {
                            // action if OK
                            if (mFileDialog.IsOk() == true)
                            {
                                mSourceFile = mFileDialog.GetFilePathName();
                                mName = IO.TtFileManager.GetPureName(mSourceFile);
                            }
                            // close
                            mFileDialog.CloseDialog();
                        }
                    }
                    else if (string.IsNullOrEmpty(mSourceFile))
                    {
                        mSourceFile = ContentBrowser.CurrentImporterFile;
                        mName = IO.TtFileManager.GetPureName(mSourceFile);
                    }

                    ImGuiAPI.Separator();
                    ImGuiAPI.Text(mSourceFile);

                    var btSz = Vector2.Zero;
                    //if (ImGuiAPI.Button("Import", in btSz))
                    //{
                    //    if (ImportCS())
                    //    {
                    //        ImGuiAPI.CloseCurrentPopup();
                    //        retValue = true;
                    //    }
                    //}
                    //ImGuiAPI.SameLine(0, 20);
                    if (ImGuiAPI.Button(TtLocalization.Tr("Cancel"), in btSz))
                    {
                        ImGuiAPI.CloseCurrentPopup();
                        retValue = true;
                    }
                    using (var buffer = BigStackBuffer.CreateInstance(128))
                    {
                        buffer.SetTextUtf8(mName);
                        ImGuiAPI.InputText("##in_rname", buffer.GetBuffer(), (uint)buffer.GetSize(), ImGuiInputTextFlags_.ImGuiInputTextFlags_None, null, (void*)0);
                        var name = buffer.AsTextUtf8();
                        if (mName != name)
                        {
                            mName = name;
                        }
                    }
                    if (ImGuiAPI.Button(TtLocalization.Tr("Create"), in btSz))
                    {
                        var rn = RName.GetRName(mDir.Name + mName + TtBehavior.AssetExt, mDir.RNameType);
                        CreateCS(rn);
                        ImGuiAPI.CloseCurrentPopup();
                        retValue = true;
                    }
                    ImGuiAPI.EndPopup();
                }
                if (!visible)
                    retValue = true;
                return retValue;
            }
            private unsafe bool ImportCS()
            {
                if (IO.TtFileManager.FileExists(mSourceFile) == false)
                    return false;
                var rn = RName.GetRName(mDir.Name + mName + TtBehavior.AssetExt, mDir.RNameType);
                IO.TtFileManager.CopyFile(mSourceFile, rn.Address);
                return true;
            }
            public class TtCodeWriter : Bricks.CodeBuilder.TtCodeCreator
            {
                public TtCodeWriter()
                {
                    mSegmentStartStr = "{";
                    mSegmentEndStr = "}";
                    mIndentStr = "\t";
                }
            }
            private unsafe void CreateCS(RName assetName)
            {
                var ameta = new TtBehaviorAMeta();
                ameta.SetAssetName(assetName);
                ameta.AssetId = IO.IAssetMeta.AcquireAssetId(assetName);
                ameta.TypeStr = Rtti.TtTypeDesc.TypeOf(typeof(TtBehavior)).TypeString;
                ameta.Description = $"This is a behavior\n";
                ameta.SaveAMeta((IO.IAsset)null);
                TtEngine.Instance.AssetMetaManager.RegAsset(ameta);

                var code = new Bricks.CodeBuilder.TtCodeText();
                var creator = new TtCodeWriter();
                creator.AddLine($"//This is a flag, Please keep it!", code);
                creator.AddLine($"using System;", code);
                creator.AddLine($"using System.Collections.Generic;", code);
                creator.AddLine($"using EngineNS;", code);
                creator.AddLine($"using EngineNS.GamePlay;", code);
                creator.AddLine($"using EngineNS.GamePlay.Scene;", code);
                creator.AddLine($"using EngineNS.Thread.Async;", code);

                creator.AddLine($"namespace TtBehavior_{ameta.AssetId.ToString().Replace('-', '_')}", code);
                creator.PushSegment(code);
                {
                    creator.AddLine($"public class {mName} : EngineNS.GamePlay.Scene.TtBehavior", code);
                    creator.PushSegment(code);
                    {
                        creator.AddLine($"public override async TtTask BeginPlay(EngineNS.GamePlay.Scene.TtNode node)", code);
                        creator.PushSegment(code);
                        {

                        }
                        creator.PopSegment(code);

                        creator.AddLine($"public override void Tick(EngineNS.GamePlay.Scene.TtNode node)", code);
                        creator.PushSegment(code);
                        {

                        }
                        creator.PopSegment(code);

                        creator.AddLine($"public override void DestroyNode(EngineNS.GamePlay.Scene.TtNode node)", code);
                        creator.PushSegment(code);
                        {

                        }
                        creator.PopSegment(code);
                    }
                    creator.PopSegment(code);
                }
                creator.PopSegment(code);

                IO.TtFileManager.WriteAllText(assetName.Address, code.ToString());
            }
        }
        #region IAsset
        public IO.IAssetMeta CreateAMeta()
        {
            var result = new TtBehaviorAMeta();
            return result;
        }
        public IO.IAssetMeta GetAMeta()
        {
            return TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName);
        }
        public void UpdateAMetaReferences(IO.IAssetMeta ameta)
        {
            ameta.RefAssetRNames.Clear();
        }
        public void SaveAssetTo(RName name)
        {
            var ameta = this.GetAMeta();
            if (ameta != null)
            {
                UpdateAMetaReferences(ameta);
                ameta.SaveAMeta(this);
            }
        }
        [Rtti.Meta("")]
        public RName AssetName
        {
            get;
            set;
        }
        #endregion
        public virtual async TtTask BeginPlay(TtNode node)
        {
            return;
        }
        public virtual void Tick(TtNode node)
        {

        }
        public virtual void DestroyNode(TtNode node)
        {

        }
        public virtual void OnContact(TtNode selfNode, TtNode otherNode)
        {

        }
        public virtual void OnBeginTrigger(TtNode selfNode, TtNode otherNode)
        {

        }
        public virtual void OnEndTrigger(TtNode selfNode, TtNode otherNode)
        {

        }
    }

    partial class TtNodeData
    {
        [Rtti.Meta("")]
        public RName BehaviorName { get; set; }
    }
    partial class TtNode
    {
        public const string NodeExt = ".node";
        public class TtBehaviorGetter
        {
            public uint Version = uint.MaxValue;
            public TtBehavior mBehavior;
            public RName BehaviorName;
            public TtBehavior Get(TtNode node)
            {
                var macrossModule = TtEngine.Instance?.MacrossModule;
                if (macrossModule == null || node?.BehaviorName == null)
                    return null;
                var curVersion = macrossModule.Version;
                if (curVersion != Version || BehaviorName != node.BehaviorName)
                {
                    var save = mBehavior;
                    mBehavior = null;
                    var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(node.BehaviorName);
                    if (ameta == null)
                    {
                        return null;
                    }
                    var assm = macrossModule.TryGetAssembly();
                    if (assm != null)
                    {
                        var ns = "TtBehavior_" + ameta.AssetId.ToString().Replace('-', '_');
                        var n = node.BehaviorName.PureName;
                        foreach (var i in assm.GetTypes())
                        {
                            if (i.Namespace == ns && i.Name == n)
                            {
                                mBehavior = Rtti.TtTypeDescManager.CreateInstance(i) as TtBehavior;
                                if (save != null)
                                {
                                    var typeStr = Rtti.TtTypeDesc.TypeStr(mBehavior.GetType());
                                    var meta = Rtti.TtClassMetaManager.Instance.GetMeta(typeStr);
                                    if (meta != null)
                                    {
                                        meta.CopyObjectMetaField(mBehavior, save);
                                    }
                                }
                                break;
                            }
                        }
                        BehaviorName = node.BehaviorName;
                        Version = curVersion;
                    }
                }
                return mBehavior;
            }
        }
        protected TtBehaviorGetter mBehaviorGetter;
        [System.ComponentModel.Category("User")]
        [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.NoSerializable)]
        public TtBehavior Behavior
        {
            get
            {
                if (mBehaviorGetter == null)
                {
                    if (NodeData?.BehaviorName == null)
                        return null;
                    mBehaviorGetter = new TtBehaviorGetter();
                }
                return mBehaviorGetter.Get(this);
            }
        }
        [System.ComponentModel.Category("Option")]
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = TtBehavior.AssetExt)]
        public RName BehaviorName
        {
            get
            {
                return NodeData?.BehaviorName;
            }
            set
            {
                if (NodeData != null)
                {
                    NodeData.BehaviorName = value;
                    if (mBehaviorGetter == null  && value != null)
                    {
                        mBehaviorGetter = new TtBehaviorGetter();
                    }
                    else if(value == null)
                    {
                        mBehaviorGetter = null;
                    }
                }
            }
        }
    }
}
