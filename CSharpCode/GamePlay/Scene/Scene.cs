using EngineNS.Bricks.CodeBuilder;
using EngineNS.Graphics.Pipeline;
using EngineNS.IO;
using EngineNS.Macross;
using EngineNS.Thread;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace EngineNS.GamePlay.Scene
{
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.GamePlay.Scene.USceneAMeta@EngineCore" })]
    public class TtSceneAMeta : IO.IAssetMeta
    {
        public override string TypeExt
        {
            get => TtScene.AssetExt;
        }
        public const string AssetTypeName = "Scene";
        public override string GetAssetTypeName()
        {
            return AssetTypeName;
        }
        public override Color4b GetBorderColor()
        {
            return TtEngine.Instance.EditorInstance.Config.SceneBoderColor;
        }
        public override async Thread.Async.TtTask<IO.IAsset> GetAsset(params object[] args)
        {
            return await TtEngine.Instance.SceneManager.CreateScene(args[0] as TtWorld, GetAssetName());
        }
        public override async Thread.Async.TtTask<IO.IAsset> CreateAsset(params object[] args)
        {
            return await TtEngine.Instance.SceneManager.CreateScene(args[0] as TtWorld, GetAssetName());
        }
        /// <summary>
        /// 场景资产的 cook 流程 (引擎内实现, TitanCMD 的 Cook 命令只负责遍历+调用):
        /// asset 是由驱动方 CreateAsset 物化好的 TtScene (含 LoadRootNodes 实例化节点树)。
        /// 节点级 cook 已下沉到 TtNode.CookAsset 虚方法: 这里用 IterateNodes 做一次全树遍历
        /// (先快照再逐个 await, 因为 IterateNodes 是同步回调), 每个节点自行决定 cook 什么
        /// (如 TtTerrainNode 烘 PGC 高度场 → .trlvl 缓存 → 各 level 的 VGDag bake 落盘 .trvgdag),
        /// 默认实现直接返回 true。缓存命中不重烘, 重复 cook 幂等。
        /// 按 IAssetMeta.CookAsset 契约, 本方法在结束时释放传入的实例。
        /// 返回 false 表示传入实例不是场景或任一节点 cook 失败。
        /// </summary>
        public override async Thread.Async.TtTask<bool> CookAsset(IO.IAsset asset, params object[] args)
        {
            var scene = asset as TtScene;
            if (scene == null)
                return false;
            try
            {
                // IterateNodes 是同步回调, 不能在其中 await, 先收集快照
                var nodes = new List<TtNode>();
                scene.IterateNodes((node, arg) =>
                {
                    nodes.Add(node);
                    return true;
                }, null);

                bool ok = true;
                foreach (var node in nodes)
                {
                    if (await node.CookAsset() == false)
                    {
                        Profiler.Log.WriteLine<Profiler.TtCookGategory>(Profiler.ELogTag.Error,
                            $"Scene cook: node cook failed, scene={GetAssetName()}, node={node.NodeId}({node.GetType().Name})");
                        ok = false;
                    }
                }
                Profiler.Log.WriteLine<Profiler.TtCookGategory>(Profiler.ELogTag.Info,
                    $"Scene cook: {GetAssetName()}, {nodes.Count} node(s) iterated, {(ok ? "done" : "with errors")}");
                return ok;
            }
            finally
            {
                // 实例由驱动方物化, 按 CookAsset 契约在这里释放, 避免批量 cook 时内存累积
                scene.DisposeWithChildren();
            }
        }
        public override bool CanRefAssetType(IO.IAssetMeta ameta)
        {
            //必须是TextureAsset
            return true;
        }
        //public override void OnDrawSnapshot(in ImDrawList cmdlist, ref Vector2 start, ref Vector2 end)
        //{
        //    base.OnDrawSnapshot(in cmdlist, ref start, ref end);
        //    cmdlist.AddText(in start, 0xFFFFFFFF, "scene", null);
        //}
    }
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.GamePlay.Scene.USceneData@EngineCore" })]
    public class TtSceneData : TtNodeData
    {
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = Bricks.RenderPolicyEditor.TtRenderPolicyAsset.AssetExt)]
        public RName RPolicyName { get; set; }
        [Rtti.Meta("")]
        public int NumOfNodes { get; set; }
        [Rtti.Meta("")]
        public bool UseInitialCamera { get; set; } = false;
        [Rtti.Meta("")]
        public DVector3 InitialCameraPosition { get; set; } = new DVector3(10, 10, 10);
        [Rtti.Meta("")]
        public DVector3 InitialCameraLookAt { get; set; } = DVector3.Zero;
        [Rtti.Meta("")]
        public Vector3 InitialCameraUp { get; set; } = Vector3.Up;
        [Rtti.Meta("")]
        public bool HasSavedCullFilters { get; set; } = false;
        [Rtti.Meta("")]
        public uint SavedCullFilters { get; set; } = 0;

        public void SaveCameraPose(Graphics.Pipeline.TtCamera camera)
        {
            if (camera == null)
                return;

            var camPos = camera.GetPosition();
            var camLookAt = camera.GetLookAt();
            var camUp = camera.GetUp();
            if (!double.IsFinite(camPos.X) || !double.IsFinite(camPos.Y) || !double.IsFinite(camPos.Z) ||
                !double.IsFinite(camLookAt.X) || !double.IsFinite(camLookAt.Y) || !double.IsFinite(camLookAt.Z))
                return;
            if ((camLookAt - camPos).LengthSquared() <= 1e-8)
                return;

            UseInitialCamera = true;
            InitialCameraPosition = camPos;
            InitialCameraLookAt = camLookAt;
            if (float.IsFinite(camUp.X) && float.IsFinite(camUp.Y) && float.IsFinite(camUp.Z) && camUp.LengthSquared() > 1e-6f)
            {
                camUp.Normalize();
                InitialCameraUp = camUp;
            }
            else
            {
                InitialCameraUp = Vector3.Up;
            }
        }

        public bool TryApplyCameraPose(Graphics.Pipeline.TtCamera camera)
        {
            if (camera == null || UseInitialCamera == false)
                return false;
            if (!double.IsFinite(InitialCameraPosition.X) || !double.IsFinite(InitialCameraPosition.Y) || !double.IsFinite(InitialCameraPosition.Z) ||
                !double.IsFinite(InitialCameraLookAt.X) || !double.IsFinite(InitialCameraLookAt.Y) || !double.IsFinite(InitialCameraLookAt.Z))
                return false;
            if ((InitialCameraLookAt - InitialCameraPosition).LengthSquared() <= 1e-8)
                return false;

            var camUp = InitialCameraUp;
            if (!float.IsFinite(camUp.X) || !float.IsFinite(camUp.Y) || !float.IsFinite(camUp.Z) || camUp.LengthSquared() <= 1e-6f)
                camUp = Vector3.Up;
            else
                camUp.Normalize();

            var camPos = InitialCameraPosition;
            var camLookAt = InitialCameraLookAt;
            camera.LookAtLH(in camPos, in camLookAt, in camUp);
            return true;
        }
    }
    [TtScene.SceneCreateAttribute]
    [IO.AssetCreateMenu(MenuName = "Scene")]
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.GamePlay.Scene.UScene@EngineCore" })]
    public partial class TtScene : TtNode, IO.IAsset
    {
        public const string AssetExt = ".scene";
        public string TypeExt { get => AssetExt; }

        // 编辑器删除节点时, 只记录待删除的 .node 文件路径, 等 SaveAssetTo 时
        // 再真正删除. 这样"删了不保存关闭"不会丢失节点文件.
        internal List<string> PendingDeleteNodeFiles { get; } = new List<string>();
        public override string ToString()
        {
            return this.AssetName.ToString();
        }
        public class SceneCreateAttribute : IO.CommonCreateAttribute
        {
            public override async Thread.Async.TtTask DoCreate(RName dir, Rtti.TtTypeDesc type, string ext)
            {
                ExtName = ext;
                mName = null;
                mDir = dir;
                TypeSlt.BaseType = type;
                TypeSlt.SelectedType = type;

                PGAssetInitTask = PGAsset.Initialize();
                //mAsset = Rtti.UTypeDescManager.CreateInstance(TypeSlt.SelectedType, new USceneData()) as IO.IAsset;
                var world = new TtWorld(null);
                await world.InitWorld();
                var scene = await BuildNewScene(type, world, null, true);
                if (scene == null)
                    return;
                mAsset = scene;

                PGAsset.Target = mAsset;
            }
        }

        /// <summary>
        /// 构造一个尚未保存的新场景实例 (与编辑器 New Scene 对话框走同一条初始化流程):
        /// 创建 TtScene 实例并 InitializeNode, 可选地追加默认环境节点 (VolumetricCloud / HeightFog)。
        /// 调用方负责设置 AssetName、创建并注册 ameta 后调用 SaveAssetTo 落盘。
        /// world 为空时内部新建一个 TtWorld 并 InitWorld。
        /// </summary>
        public static async Thread.Async.TtTask<TtScene> BuildNewScene(Rtti.TtTypeDesc type, TtWorld world, RName assetName, bool withDefaultEnvironment = true)
        {
            if (world == null)
            {
                world = new TtWorld(null);
                await world.InitWorld();
            }
            var scene = Rtti.TtTypeDescManager.CreateInstance(type ?? Rtti.TtTypeDesc.TypeOf(typeof(TtScene))) as TtScene;
            if (scene == null)
                return null;
            if (assetName != null)
                scene.AssetName = assetName;
            if (await scene.InitializeNode(world, new TtSceneData(), EBoundVolumeType.Box, typeof(TtPlacement)) == false)
                return null;

            if (withDefaultEnvironment)
            {
                // 仅为新建 Scene 提供基础环境节点；加载已有 Scene 不经过此创建器，因而不会重复插入。
                var cloud = await TtNode.SpawnNode<Bricks.FX.Weather.TtVolumetricCloudSceneNode>(scene,
                    null, null, EBoundVolumeType.None, typeof(TtPlacement));
                if (cloud != null)
                    cloud.NodeData.Name = "VolumetricCloud";

                var fog = await TtNode.SpawnNode<TtHeightFogNode>(scene,
                    null, null, EBoundVolumeType.None, typeof(TtPlacement));
                if (fog != null)
                    fog.NodeData.Name = "HeightFog";
            }
            return scene;
        }
        protected override async Thread.Async.TtTask<bool> InitializeNode(GamePlay.TtWorld world, TtNodeData data, EBoundVolumeType bvType, Type placementType)
        {
            if (data == null)
            {
                data = new TtSceneData();
            }
            if (await base.InitializeNode(world, data, bvType, placementType) == false)
                return false;

            SetWorld(world);
            //ParentScene = GetNearestParentScene();

            var task = mMemberTickables.InitializeMembers(this);
            return true;
        }
        public TtScene()
        {
            mMemberTickables.CollectMembers(this);
        }
        ~TtScene()
        {
            Dispose();
        }
        public override void Dispose()
        {
            ClearChildren();
            mMemberTickables.CleanupMembers(this);
            TtEngine.Instance?.SceneManager.UnloadScene(this.AssetName);
        }
        public TtSceneData SceneData
        {
            get
            {
                return NodeData as TtSceneData;
            }
        }
        [System.ComponentModel.Category("Option")]
        [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.MacrossReadOnly)]
        [RName.PGRName(FilterExts = Bricks.RenderPolicyEditor.TtRenderPolicyAsset.AssetExt)]
        public RName RPolicyName
        {
            get => SceneData?.RPolicyName;
            set
            {
                if (SceneData == null)
                    return;
                SceneData.RPolicyName = value;
            }
        }
        [Rtti.Meta("")]
        public async Thread.Async.TtTask<TtRenderPolicy> SetRenderPolicyToViewport(TtViewportSlate slate)
        {
            if (slate.RenderPolicy==null || slate.RenderPolicy.RPolicyName != RPolicyName)
            {
                var policy = Bricks.RenderPolicyEditor.TtRenderPolicyAsset.CreateRenderPolicy(RPolicyName, slate);
                if (policy != null)
                {
                    await policy.Initialize(null);
                    if (slate.Viewport.Width > 1 && slate.Viewport.Height > 1)
                        policy.OnResize(slate.Viewport.Width, slate.Viewport.Height);
                    slate.RenderPolicy = policy;
                    return policy;
                }
            }
            else
            {
                return slate.RenderPolicy;
            }
            return null;
        }
        WeakReference<TtWorld> mWorld;
        public void SetWorld(TtWorld world)
        {
            if (world == null)
            {
                mWorld = null;
                return;
            }
            mWorld = new WeakReference<TtWorld>(world);
        }
        public TtWorld World
        {
            get
            {
                if (mWorld == null)
                    return null;
                if (mWorld.TryGetTarget(out var result))
                    return result;
                return null;
            }
        }

        #region Macross
        Bricks.CodeBuilder.MacrossNode.TtMacrossEditor mMacrossEditor = null;
        [Browsable(false)]
        public Bricks.CodeBuilder.MacrossNode.TtMacrossEditor MacrossEditor
        {
            get
            {
                if (mMacrossEditor == null)
                {
                    mMacrossEditor = new Bricks.CodeBuilder.MacrossNode.TtMacrossEditor();
                    mMacrossEditor.AssetName = AssetName;
                    //mMacrossEditor.FolderExt = ".Macross";
                }
                return mMacrossEditor;
            }
        }
        #endregion

        #region IAsset
        public RName AssetName { get; set; }
        public void SaveAssetTo(RName name)
        {
            name.AMeta.ClearAssetFiles();
            
            UpdateNumOfNodes();
            var typeStr = Rtti.TtTypeDesc.TypeStr(GetType());
            var xndHolder = new EngineNS.IO.TtXndHolder(typeStr, 1, 0);
            var xnd = xndHolder;
            var node = xndHolder.RootNode;
            //if (SceneData != null)
            //{
            //    using (var dataAttr = xnd.NewAttribute(Rtti.TtTypeDesc.TypeStr(SceneData.GetType()), 1, (uint)ENodeFlags.IsNodeDesc))
            //    {
            //        node.AddAttribute(dataAttr);
            //        using (var ar = dataAttr.GetWriter((ulong)SceneData.GetStructSize() * 2))
            //        {
            //            this.OnBeforeSaveNodeData();
            //            ar.Write(SceneData);
            //        }
            //    }
            //}

            //SaveChildNode(this, xnd.mCoreObject, node.mCoreObject);
            node.Name = Rtti.TtTypeDesc.TypeStr(this.GetType());
            node.Version = 1;
            SaveNodeTree(this, xnd.mCoreObject, node.mCoreObject, false);
            SaveRootNodes();

            if (IO.TtFileManager.FileExists(name.Address))
                IO.TtFileManager.DeleteFile(name.Address);

            var file = name.Address + "/" + name.PureName + AssetExt;
            xndHolder.SaveXnd(file);
            name.AMeta.AddAssetFile(file);
            TtEngine.Instance.SourceControlModule.AddFile(file, true);

            // Macross
            MacrossEditor.AssetName = name;
            MacrossEditor.DefClass.ClassName = name.PureName;
            MacrossEditor.DefClass.Namespace = TtNamespaceDeclaration.GetNameSpaceFromRName(AssetName);
            MacrossEditor.DefClass.SupperClassNames.Clear();
            var baseClsName = typeof(TtSceneMacrossBase).FullName;
            if(!MacrossEditor.DefClass.SupperClassNames.Contains(baseClsName))
                MacrossEditor.DefClass.SupperClassNames.Add(baseClsName);
            MacrossEditor.SaveClassGraph(AssetName);
            MacrossEditor.GenerateCode();
            MacrossEditor.CompileCode();

            if (MacrossGetter != null)
            {
                MacrossGetter.Name = name;
                var mc = MacrossGetter.Get();
                if (mc != null)
                {
                    mc.Root = this;
                    mc.InitializeMacrossNodePropertyValues();
                }
            }

            var ameta = this.GetAMeta();
            if (ameta != null)
            {
                UpdateAMetaReferences(ameta);
                ameta.SaveAMeta(this);
            }

            // 保存完成后, 真正删除编辑器中标记删除的节点文件.
            if (PendingDeleteNodeFiles.Count > 0)
            {
                foreach (var pendingFile in PendingDeleteNodeFiles)
                {
                    TtFileManager.DeleteFile(pendingFile);
                }
                PendingDeleteNodeFiles.Clear();
            }
        }
        public void SaveRootNodes()
        {
            var dir = TtFileManager.CombinePath(this.AssetName.Address, "nodes");
            var t1 = Support.TtTime.HighPrecision_GetTickCount();
            SaveNodeList(dir, this, this);

            // 节点自带的附属数据 (例如地形的高度覆盖层) 与 .node 文件无关, 单独保存。
            // 放在这里而不是 SaveNodeList 里: SaveNodeList 对 hub 会递归调用自身, 在里面调
            // 会重复保存; 而 OnSaveNodeExtraData 的默认实现自己递归子树, 从根调一次就够了。
            OnSaveNodeExtraData(this);

            var t2 = Support.TtTime.HighPrecision_GetTickCount();
            Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Info, $"Scene({this.AssetName}): SaveRootNodes cost {(t2 - t1) / 1000} ms");
            //TtFileManager.SureDirectory(dir);
            //string rootNodes = "";
            //foreach (var child in Children)
            //{
            //    if (child.HasStyle(ENodeStyles.Transient))
            //        continue;
            //    if (child is TtHubNode)
            //    {

            //    }
            //    if (child is TtSceneActorNode== false)
            //    {
            //        Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Scene({this.AssetName}): SaveRootNodes skipped node which is not TtSceneActorNode. NodeName={child.NodeName}, NodeId={child.NodeId}");
            //        continue;
            //    }

            //    var file = TtFileManager.CombinePath(dir, child.NodeId.ToString() + TtNode.NodeExt);
            //    using (var xnd = new IO.TtXndHolder(Rtti.TtTypeDesc.TypeOf(child.GetType()).TypeString, 0, 0))
            //    {
            //        child.SaveNodeTree(this, xnd.mCoreObject, xnd.RootNode.mCoreObject, true);
            //        xnd.SaveXnd(file);
            //    }
            //    TtEngine.Instance.SourceControlModule.AddFile(file, true);
            //    rootNodes += child.NodeId.ToString()+'\n';
            //}
            //IO.TtFileManager.WriteAllText(TtFileManager.CombinePath(dir, "nodelist.txt"), rootNodes);
            //TtEngine.Instance.SourceControlModule.AddFile(TtFileManager.CombinePath(dir, "nodelist.txt"), true);
        }
        static bool IsSaveMT = true;
        static bool IsLoadMT = false;
        internal unsafe static void SaveNodeList(string dir, TtScene scene, TtNode node)
        {
            TtFileManager.SureDirectory(dir);
            string rootNodes = "";

            if (IsSaveMT)
            {
                List<TtHubNode> hubNodes = new List<TtHubNode>();
                List<TtNode> children = new List<TtNode>();
                for (int i = 0; i<node.Children.Count; i++)
                {
                    var child = node.Children[i];
                    if (child is TtSceneActorNode== false)
                    {
                        Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Scene({scene.AssetName}): SaveRootNodes skipped node which is not TtSceneActorNode. NodeName={child.NodeName}, NodeId={child.NodeId}");
                        continue;
                    }
                    if (child.HasStyle(ENodeStyles.Transient))
                        continue;
                    if (child is TtHubNode)
                    {
                        rootNodes += "hub:" + child.NodeName + '\n';
                        hubNodes.Add(child as TtHubNode);
                        continue;
                    }

                    children.Add(child);
                }
                string[] childrenHash = new string[children.Count];
                TtEngine.Instance.EventPoster.ParallelFor(children.Count, (i, state) =>
                {
                    var child = children[i];

                    var file = TtFileManager.CombinePath(dir, child.NodeId.ToString() + TtNode.NodeExt);
                    string hash = "";
                    using (var xnd = new IO.TtXndHolder(Rtti.TtTypeDesc.TypeOf(child.GetType()).TypeString, 0, 0))
                    {
                        child.SaveNodeTree(scene, xnd.mCoreObject, xnd.RootNode.mCoreObject, true);
                        //xnd.SaveXnd(file);
                        using (var mem = TtMemWriter.CreateInstance(1024))
                        {
                            var header = XndHolder.GetXndHead();
                            mem.WritePtr(header, 4);
                            xnd.SaveXndWithoutHead(mem);
                            hash = IO.TtFileInfo.ComputeSHA256Hash(mem.Ptr, mem.GetPosition());
                            if (hash != child.SaveHash || !IO.TtFileManager.FileExists(file))
                            {
                                using (var fileWriter = new IO.TtFileWriter(file))
                                {
                                    mem.WriteToFile(fileWriter);
                                }
                                TtRes2Memory.OnAfterWriteFile(file);
                            }
                        }
                    }
                    TtEngine.Instance.SourceControlModule.AddFile(file, true);
                    childrenHash[i] = child.NodeId.ToString() + '#' + hash + '\n';
                });
                foreach(var ch in childrenHash)
                {
                    rootNodes += ch;
                }

                foreach(var hub in hubNodes)
                {
                    SaveNodeList(dir + hub.NodeName, scene, hub);
                }
            }
            else
            {
                for (int i = 0; i<node.Children.Count; i++)
                {
                    var child = node.Children[i];
                    if (child.HasStyle(ENodeStyles.Transient))
                        continue;
                    if (child is TtHubNode)
                    {
                        SaveNodeList(dir + child.NodeName, scene, child);
                        rootNodes += "hub:" + child.NodeName + '\n';
                        continue;
                    }
                    if (child is TtSceneActorNode== false)
                    {
                        Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Scene({scene.AssetName}): SaveRootNodes skipped node which is not TtSceneActorNode. NodeName={child.NodeName}, NodeId={child.NodeId}");
                        continue;
                    }

                    //todo: gather as list,and parallel save
                    var file = TtFileManager.CombinePath(dir, child.NodeId.ToString() + TtNode.NodeExt);
                    string hash = "";
                    using (var xnd = new IO.TtXndHolder(Rtti.TtTypeDesc.TypeOf(child.GetType()).TypeString, 0, 0))
                    {
                        child.SaveNodeTree(scene, xnd.mCoreObject, xnd.RootNode.mCoreObject, true);
                        //xnd.SaveXnd(file);
                        using (var mem = TtMemWriter.CreateInstance(1024))
                        {
                            var header = XndHolder.GetXndHead();
                            mem.WritePtr(header, 4);
                            xnd.SaveXndWithoutHead(mem);
                            hash = IO.TtFileInfo.ComputeSHA256Hash(mem.Ptr, mem.GetPosition());
                            if (hash != child.SaveHash || !IO.TtFileManager.FileExists(file))
                            {
                                using (var fileWriter = new IO.TtFileWriter(file))
                                {
                                    mem.WriteToFile(fileWriter);
                                }
                                TtRes2Memory.OnAfterWriteFile(file);
                            }
                        }
                    }
                    TtEngine.Instance.SourceControlModule.AddFile(file, true);
                    rootNodes += child.NodeId.ToString() + '#' + hash + '\n';
                }
            }
                
            IO.TtFileManager.WriteAllText(TtFileManager.CombinePath(dir, "nodelist.txt"), rootNodes);
            TtEngine.Instance.SourceControlModule.AddFile(TtFileManager.CombinePath(dir, "nodelist.txt"), true);
        }
        public async Thread.Async.TtTask<bool> LoadRootNodes(TtWorld world)
        {
            var dir = TtFileManager.CombinePath(this.AssetName.Address, "nodes");
            if (TtFileManager.DirectoryExists(dir) == false)
                return false;
            var t1 = Support.TtTime.HighPrecision_GetTickCount();
            await LoadNodeList(world, dir, this, this);
            var t2 = Support.TtTime.HighPrecision_GetTickCount();
            Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Info, $"Scene({this.AssetName}): LoadRootNodes cost {(t2 - t1) / 1000} ms");
            return true;
        }
        internal static async Thread.Async.TtTask LoadNodeList(TtWorld world, string dir, TtScene scene, TtNode parent)
        {
            var rootStr = IO.TtFileManager.ReadAllText(TtFileManager.CombinePath(dir, "nodelist.txt"));
            if (string.IsNullOrEmpty(rootStr))
            {
                //deprecated: old assets
                //var files = TtFileManager.GetFiles(dir, "*" + TtNode.NodeExt, false);
                //foreach (var file in files)
                //{
                //    var name = IO.TtFileManager.GetPureName(file);
                //    var nodeId = Guid.Parse(name);
                //    using (var xnd = IO.TtXndHolder.LoadXnd(file))
                //    {
                //        var node = await TtNode.LoadNodeTree(world, this, this, xnd.RootNode.mCoreObject, false, null);
                //        if (node == null)
                //        {
                //            Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Scene({this.AssetName}): LoadRootNodes failed. NodeFile={file}");
                //            continue;
                //        }
                //        node.NodeId = nodeId;
                //    }
                //}
                return;
            }
            if (IsLoadMT)
            {
                List<string> hubNodes = new List<string>();
                List<string> children = new List<string>();
                var files = rootStr.Split('\n');
                for (int i = 0; i<files.Length; i++)
                {
                    var f = files[i];
                    if (string.IsNullOrEmpty(f))
                        continue;
                    if (f.StartsWith("hub:"))
                    {
                        var name = f.Substring("hub:".Length);
                        hubNodes.Add(name);
                    }
                    else
                    {
                        children.Add(f);
                    }
                }
                var smp = TtSemaphore.CreateSemaphore(children.Count);
                foreach(var f in children)
                {
                    TtEngine.Instance.EventPoster.RunOn(async (state) =>
                    {
                        var f1 = f;
                        if (f.EndsWith('\n'))
                        {
                            f1 = f.Substring(0, f.Length - 1);
                        }
                        var segs = f1.Split('#');
                        Guid nodeId;
                        if (Guid.TryParse(segs[0], out nodeId))
                        {
                            var file = TtFileManager.CombinePath(dir, segs[0] + TtNode.NodeExt);
                            using (var xnd = IO.TtXndHolder.LoadXnd(file))
                            {
                                var node = await TtNode.LoadNodeTree(world, scene, parent, xnd.RootNode.mCoreObject, false, null);
                                if (node == null)
                                {
                                    Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Scene({scene.AssetName}): LoadRootNodes failed. NodeFile={file}");
                                    smp.Release();
                                    return false;
                                }
                                node.NodeId = nodeId;
                                if (segs.Length>1)
                                {
                                    node.SaveHash = segs[1];
                                }
                                else
                                {
                                    node.SaveHash = null;
                                }
                                System.Diagnostics.Debug.Assert(xnd.ResRefCount <= 0);
                            }
                        }

                        smp.Release();
                        return true;
                    }, Thread.Async.EAsyncTarget.TPools);
                }
                await smp.Await();

                foreach (var name in hubNodes)
                {
                    var subDir = TtFileManager.CombinePath(dir, name);
                    if (TtFileManager.DirectoryExists(subDir))
                    {
                        var hubNode = await TtNode.SpawnNode<TtHubNode>(parent, null);
                        hubNode.Parent = parent;
                        await LoadNodeList(world, subDir, scene, hubNode);
                    }
                }
            }
            else
            {
                //if (string.IsNullOrEmpty(rootStr)==false)
                {
                    var files = rootStr.Split('\n');
                    //foreach (var f in files)
                    for (int i = 0; i<files.Length; i++)
                    {
                        var f = files[i];
                        if (string.IsNullOrEmpty(f))
                            continue;
                        if (f.StartsWith("hub:"))
                        {
                            var name = f.Substring("hub:".Length);
                            var subDir = TtFileManager.CombinePath(dir, name);
                            if (TtFileManager.DirectoryExists(subDir))
                            {
                                var hubNode = await TtNode.SpawnNode<TtHubNode>(parent, null);
                                hubNode.Parent = parent;
                                await LoadNodeList(world, subDir, scene, hubNode);
                            }
                        }
                        else
                        {
                            var f1 = f;
                            if (f.EndsWith('\n'))
                            {
                                f1 = f.Substring(0, f.Length - 1);
                            }
                            var segs = f1.Split('#');
                            Guid nodeId;
                            if (Guid.TryParse(segs[0], out nodeId))
                            {
                                var file = TtFileManager.CombinePath(dir, segs[0] + TtNode.NodeExt);
                                using (var xnd = IO.TtXndHolder.LoadXnd(file))
                                {
                                    var node = await TtNode.LoadNodeTree(world, scene, parent, xnd.RootNode.mCoreObject, false, null);
                                    if (node == null)
                                    {
                                        Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Scene({scene.AssetName}): LoadRootNodes failed. NodeFile={file}");
                                        continue;
                                    }
                                    node.NodeId = nodeId;
                                    if (segs.Length>1)
                                    {
                                        node.SaveHash = segs[1];
                                    }
                                    else
                                    {
                                        node.SaveHash = null;
                                    }
                                }
                            }
                        }
                    }
                }
                //else
                //{//deprecated: old assets
                //    var files = TtFileManager.GetFiles(dir, "*" + TtNode.NodeExt, false);
                //    foreach (var file in files)
                //    {
                //        var name = IO.TtFileManager.GetPureName(file);
                //        var nodeId = Guid.Parse(name);
                //        using (var xnd = IO.TtXndHolder.LoadXnd(file))
                //        {
                //            var node = await TtNode.LoadNodeTree(world, this, this, xnd.RootNode.mCoreObject, false, null);
                //            if (node == null)
                //            {
                //                Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Scene({this.AssetName}): LoadRootNodes failed. NodeFile={file}");
                //                continue;
                //            }
                //            node.NodeId = nodeId;
                //        }
                //    }
                //}
            }
        }
        public int NumOfNodes 
        { 
            get
            {
                return GetNodeData<TtSceneData>().NumOfNodes;
            }
            protected set
            {
                GetNodeData<TtSceneData>().NumOfNodes = value;
            }
        }
        public int NumOfLoadedNode { get; internal set; } = 0;
        public void UpdateNumOfNodes()
        {
            NumOfNodes = 0;
            this.DFS_VisitNodeTree((TtNode inNode, object inArg) =>
            {
                if (inNode.HasStyle(ENodeStyles.Transient))
                    return false;
                ((TtScene)inArg).NumOfNodes++;
                return false;
            }, this);
        }
        internal static async Thread.Async.TtTask<TtScene> LoadScene(GamePlay.TtWorld world, RName name)
        {
            var file = name.Address + "/" + name.PureName + AssetExt;
            if (IO.TtFileManager.FileExists(name.Address))
                file = name.Address;
            using (var xnd = IO.TtXndHolder.LoadXnd(file))
            {
                var dir = TtFileManager.CombinePath(name.Address, "nodes");
                TtScene scene = null;
                if (TtFileManager.DirectoryExists(dir))
                {
                    scene = (await TtNode.LoadNodeTree(world, null, null, xnd.RootNode.mCoreObject, false, null, false)) as TtScene;
                    if (scene == null)
                        return null;
                    scene.AssetName = name;
                    if (false == await scene.LoadRootNodes(world))
                        return null;
                }
                else
                {
                    scene = (await TtNode.LoadNodeTree(world, null, null, xnd.RootNode.mCoreObject, false, null)) as TtScene;
                    if (scene == null)
                        return null;
                    scene.AssetName = name;
                }
                

                //var descAttr = xnd.RootNode.mCoreObject.FindFirstAttributeByFlags((uint)ENodeFlags.IsNodeDesc);
                //if (descAttr.NativePointer == IntPtr.Zero)
                //{
                //    return null;
                //}

                //TtSceneData nodeData = Rtti.TtTypeDescManager.CreateInstance(Rtti.TtTypeDesc.TypeOf(descAttr.Name)) as TtSceneData;

                ////UScene don't have construct with params
                ////UScene scene = Rtti.UTypeDescManager.CreateInstance(Rtti.TtTypeDesc.TypeOf(xnd.RootNode.Name), nodeData) as UScene;
                //TtScene scene = Rtti.TtTypeDescManager.CreateInstance(Rtti.TtTypeDesc.TypeOf(xnd.RootNode.Name)) as TtScene;
                //if (scene == null)
                //    return null;

                //scene.NumOfLoadedNode = 0;

                //using (var ar = descAttr.GetReader(scene))
                //{
                //    IO.ISerializer desc = nodeData;
                //    try
                //    {
                //        ar.ReadTo(desc, scene);
                //        if (await scene.InitializeNode(world, nodeData, EBoundVolumeType.None, null) == false)
                //        {
                //            Profiler.Log.WriteLine<Profiler.TtGameplayGategory>(Profiler.ELogTag.Warning, $"InitializeNode failed: NodeDataType={descAttr.Name}, NodeData={xnd.RootNode.Name}");
                //            return null;
                //        }
                //    }
                //    catch (Exception ex)
                //    {
                //        Profiler.Log.WriteException(ex);
                //        Profiler.Log.WriteLine<Profiler.TtGameplayGategory>(Profiler.ELogTag.Warning, $"SceneData({scene.AssetName}): load failed");
                //    }
                //}
                //scene.NumOfLoadedNode++;

                //scene.AssetName = name;

                //var dir = TtFileManager.CombinePath(name.Address, "nodes");
                //if (TtFileManager.DirectoryExists(dir))
                //{
                //    if (false == await scene.LoadRootNodes(world))
                //        return null;
                //}
                //else
                //{
                //    if (await scene.LoadChildNode(world, scene, xnd.RootNode.mCoreObject, false) == false)
                //        return null;
                //}

                scene.DFS_VisitNodeTree((TtNode inNode, object inArg) =>
                {
                    inNode.OnSceneLoaded();
                    return false;
                }, null);
                var notify = new FHostNotify();
                notify.Info = "OnSceneLoaded";
                scene.GetWorld()?.OnHostNotify(scene, in notify);
                if(scene.MacrossGetter != null)
                {
                    scene.MacrossGetter.Name = name;
                    var mc = scene.MacrossGetter.Get();
                    if (mc != null)
                    {
                        mc.Root = scene;
                        mc.InitializeMacrossNodePropertyValues();
                    }
                }
                return scene;
            }
        }

        TtMacrossGetter<TtSceneMacrossBase> mMacrossGetter;
        public TtMacrossGetter<TtSceneMacrossBase> MacrossGetter
        {
            get
            {
                if (mMacrossGetter == null)
                    mMacrossGetter = TtMacrossGetter<TtSceneMacrossBase>.NewInstance();
                return mMacrossGetter;
            }
        }

        public IO.IAssetMeta CreateAMeta()
        {
            var result = new TtSceneAMeta();
            return result;
        }

        public IO.IAssetMeta GetAMeta()
        {
            return TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName);
        }

        public void UpdateAMetaReferences(IO.IAssetMeta ameta)
        {
            ameta.RefAssetRNames.Clear();

            UpdateNodeAssetReferences(this, ameta);
        }
        protected void UpdateNodeAssetReferences(TtNode node, IO.IAssetMeta ameta)
        {
            node.AddAssetReferences(ameta);
            foreach (var i in node.Children)
            {
                i.AddAssetReferences(ameta);
                UpdateNodeAssetReferences(i, ameta);
            }
        }
        #endregion

        TtMemberTickables mMemberTickables = new TtMemberTickables();
        public TtMemberTickables MemberTickables
        {
            get => mMemberTickables;
        }
        public override bool OnTickLogic(TtNodeTickParameters args)
        {
            mMemberTickables.TickLogic(this, TtEngine.Instance.ElapseTickCountMS);
            return true;
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTick;
        private static Profiler.TimeScope ScopeTick
        {
            get
            {
                if (mScopeTick == null)
                    mScopeTick = new Profiler.TimeScope(typeof(TtScene), nameof(TickLogic));
                return mScopeTick;
            }
        }
        public override Profiler.TimeScope GetScopeTickLogic()
        {
            return TtOnTickLogicScope<TtScene>.Scope;
        }
        public override unsafe bool IsTreeContain(DVector3* localStart, DVector3* dir, DBoundingBox* pBox)
        {
            return true;
        }
        public override void OnGatherVisibleMeshes_OnRenderThread(TtWorld.TtVisParameter rp)
        {
            Thread.TtContextThread.CheckOnRenderThread();
            FHostNotify notify = new FHostNotify();
            notify.Info = "OnGatherVisibleMeshes_OnRenderThread";
            notify.Parameter = rp;
            mMemberTickables.SendNotify(this, in notify);
            base.OnGatherVisibleMeshes_OnRenderThread(rp);
        }
    }

    public partial class TtSceneMacrossBase : Macross.AuxMacrossObject
    {
        public TtScene Root;

        public TtNode FindSceneNode(in Guid id, bool bRecursive)
        {
            if (Root == null)
                return null;

            return Root.FindNode(in id, bRecursive);
        }

        public virtual void InitializeMacrossNodePropertyValues()
        {

        }
    }

    public class TtSceneManager : TtModule<TtEngine>
    {
        public override void Cleanup(TtEngine host)
        {
            Scenes.Clear();
        }
        public Dictionary<RName, WeakReference<TtScene>> Scenes { get; } = new Dictionary<RName, WeakReference<TtScene>>();
        private Thread.TtAwaitSessionManager<RName, TtScene> mCreatingSession = new Thread.TtAwaitSessionManager<RName, TtScene>();
        public async Thread.Async.TtTask<TtScene> GetScene(GamePlay.TtWorld world, RName name)
        {
            //return await UScene.LoadScene(world, name);
            System.GC.Collect();
            TtScene scene;
            WeakReference<TtScene> result;
            if (Scenes.TryGetValue(name, out result))
            {
                result.TryGetTarget(out scene);
                if (scene != null)
                {
                    return scene;
                }
                else
                {
                    Scenes.Remove(name);
                }
            }

            Thread.TtSemaphore smp;
            var session = mCreatingSession.GetOrNewSession(name, out smp);
            if (smp != null)
            {
                await smp.Await();
                return session.Result;
            }

            scene = await TtScene.LoadScene(world, name);
            if (scene == null)
                return null;

            Scenes.Add(name, new WeakReference<TtScene>(scene));
            session.FinishSession(name, scene);
            return scene;
        }
        public async Thread.Async.TtTask<TtScene> CreateScene(GamePlay.TtWorld world, RName name)
        {
            System.GC.Collect();
            TtScene scene;
            scene = await TtScene.LoadScene(world, name);
            if (scene == null)
                return null;

            return scene;
        }
        public void UnloadScene(RName name)
        {
            if (name == null)
                return;
            if (Scenes.ContainsKey(name))
                Scenes.Remove(name);
        }
    }
}

namespace EngineNS
{
    partial class TtEngine
    {
        public GamePlay.Scene.TtSceneManager SceneManager { get; } = new GamePlay.Scene.TtSceneManager();
    }
}
