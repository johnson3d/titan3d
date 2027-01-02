using EngineNS.Animation.SkeletonAnimation.AnimatablePose;
using EngineNS.Animation.SkeletonAnimation.Skeleton;
using EngineNS.Graphics.Mesh;
using EngineNS.Graphics.Mesh.Modifier;
using EngineNS.Rtti;
using EngineNS.UI.Animation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Formats.Asn1;

namespace EngineNS.GamePlay.Scene
{
    /// <summary>
    /// Mesh 节点的精确碰撞几何来源。IsCollide 仍作为总开关，以兼容已有场景的 NodeStyles。
    /// </summary>
    public enum EMeshCollisionMode : byte
    {
        /// <summary>有 CollideName 时优先使用专用碰撞网格，否则回退到渲染网格。</summary>
        Auto,
        /// <summary>仅使用 CollideName 指定的专用碰撞网格。</summary>
        CollisionMesh,
        /// <summary>忽略 CollideName，使用渲染网格。</summary>
        RenderMesh,
    }

    /// <summary>
    /// 可烘焙网格节点数据基类（TtMeshNodeData / TtPrimitiveMeshNodeData / TtInstanceMeshNodeData）：
    /// 承载节点级 lightmap 烘焙参数，基础 TtNodeData 不再包含烘焙专用字段。
    /// </summary>
    [Rtti.Meta("")]
    public class TtMeshBaseData : TtNodeData
    {
        TtNodeLightmapSettings mLightmap = new TtNodeLightmapSettings();
        [Rtti.Meta("", Order = 3)]
        [System.ComponentModel.Category("Lightmap")]
        public TtNodeLightmapSettings Lightmap
        {
            get
            {
                if (mLightmap == null)
                    mLightmap = new TtNodeLightmapSettings();
                return mLightmap;
            }
            set => mLightmap = value ?? new TtNodeLightmapSettings();
        }
    }

    [Bricks.CodeBuilder.ContextMenu("MeshNode", "Graphics\\MeshNode", TtNode.EditorKeyword)]
    [TtNode(NodeDataType = typeof(TtMeshNode.TtMeshNodeData), DefaultNamePrefix = "Mesh")]
    [Rtti.Meta("", NameAlias = new string[] { "EngineNS.GamePlay.Scene.UMeshNode@EngineCore", "EngineNS.GamePlay.Scene.UMeshNode" })]
    public partial class TtMeshNode : TtGpuSceneNode
    {
        public object Tag { get; set; } = null;
        public override void Dispose()
        {
            CoreSDK.DisposeObject(ref mMesh);
            base.Dispose();
        }
        [Rtti.Meta("", NameAlias = new string[] { "EngineNS.GamePlay.Scene.UMeshNode.UMeshNodeData@EngineCore" })]
        public class TtMeshNodeData : TtMeshBaseData
        {
            public TtMeshNodeData()
            {
                HitproxyType = Graphics.Pipeline.TtHitProxy.EHitproxyType.Root;
            }
            [Rtti.Meta("")]
            [RName.PGRName(FilterExts = Graphics.Mesh.TtMaterialMesh.AssetExt)]
            public RName MeshName { get; set; }
            [Rtti.Meta("")]
            [RName.PGRName(FilterExts = Graphics.Mesh.TtMeshPrimitives.AssetExt)]
            public RName CollideName { get; set; }
            [Rtti.Meta("")]
            public EMeshCollisionMode CollisionMode { get; set; } = EMeshCollisionMode.Auto;
            [Rtti.Meta("")]
            public Graphics.Pipeline.Shader.TtMaterial.ELightChannels LightChannels { get; set; } = Graphics.Pipeline.Shader.TtMaterial.ELightChannels.Channel0;
            /// <summary>
            /// 为 null 表示"本节点不指定", 交由 TtRenderMesh.Initialize 按 .ums 上的 MdfQueueType
            /// 或资产内容 (骨骼 / morph) 自动选型 (见 CodingGuidelines.md §7.7)。
            /// 旧默认值是 TtMdfStaticMesh, 导致新建节点永远走"显式指定"分支, 拖一个蒙皮模型
            /// 进场景骨骼动画不生效、带 morph 的也不生效, 必须手写才行。
            /// </summary>
            [Rtti.Meta("")]
            [ReadOnly(true)]
            public string MdfQueueType { get; set; } = null;
            [Rtti.Meta("")]
            [ReadOnly(true)]
            public string AtomType { get; set; } = Rtti.TtTypeDesc.TypeStr(typeof(Graphics.Mesh.TtRenderMesh.TtAtom));

            [EGui.Controls.PropertyGrid.TtPGTypeEditor(typeof(Graphics.Pipeline.Shader.TtMdfQueueBase))]
            public Rtti.TtTypeDesc MdfQueue
            {
                get
                {
                    // 必须在这里挡掉空值: Rtti.TtTypeDesc.TypeOf(null/"") 会打一条
                    // "Typeof failed:" 警告日志, 而空值在这里是合法语义(交给自动选型)。
                    if (string.IsNullOrEmpty(MdfQueueType))
                        return null;
                    return Rtti.TtTypeDesc.TypeOf(MdfQueueType);
                }
                set
                {
                    MdfQueueType = Rtti.TtTypeDesc.TypeStr(value);
                }
            }
            [EGui.Controls.PropertyGrid.TtPGTypeEditor(typeof(Graphics.Mesh.TtRenderMesh.TtAtom))]
            public Rtti.TtTypeDesc Atom
            {
                get
                {
                    return Rtti.TtTypeDesc.TypeOf(AtomType);
                }
                set
                {
                    AtomType = Rtti.TtTypeDesc.TypeStr(value);
                }
            }

            [Rtti.Meta("")]
            public Guid InstanceGroupNodeId { get; set; } = Guid.Empty;
        }
        protected override async Thread.Async.TtTask<bool> InitializeNode(GamePlay.TtWorld world, TtNodeData data, EBoundVolumeType bvType, Type placementType)
        {
            if (data as TtMeshNodeData == null)
            {
                data = new TtMeshNodeData();
            }
            if (await base.InitializeNode(world, data, bvType, placementType) == false)
                return false;

            var meshData = data as TtMeshNodeData;
            if (meshData.MeshName != null)
            {
                MaterialMesh = await meshData.MeshName.GetAsset<Graphics.Mesh.TtMaterialMesh>();
                if (MaterialMesh != null)
                {
                    var mesh = new Graphics.Mesh.TtRenderMesh();
                    if (mesh.Initialize(MaterialMesh, meshData.MdfQueue, meshData.Atom))
                    {
                        this.RenderMesh = mesh;
                    }
                    else
                    {
                        meshData.Atom = Rtti.TtTypeDescGetter<Graphics.Mesh.TtRenderMesh.TtAtom>.TypeDesc;
                    }
                    //await materialMesh.Mesh.TryLoadClusteredMesh();
                }
            }

            if (IsCollide)
                await ReloadCollisionDataProviders();

            this.SetStyle(ENodeStyles.ParallelTick);

            return true;
        }
        public override void GetHitProxyDrawMesh(List<Graphics.Mesh.TtRenderMesh> meshes)
        {
            if (mMesh == null)
                return;
            meshes.Add(mMesh);
            foreach (var i in Children)
            {
                if (i.HitproxyType == Graphics.Pipeline.TtHitProxy.EHitproxyType.FollowParent)
                    i.GetHitProxyDrawMesh(meshes);
            }
        }
        public override void OnHitProxyChanged()
        {
            if (mMesh == null)
                return;
            if (this.HitProxy == null)
            {
                mMesh.IsDrawHitproxy = false;
                return;
            }

            if (HitproxyType != Graphics.Pipeline.TtHitProxy.EHitproxyType.None)
            {
                mMesh.IsDrawHitproxy = true;
                var value = HitProxy.ConvertHitProxyIdToVector4();
                mMesh.SetHitproxy(in value);
            }
            else
            {
                mMesh.IsDrawHitproxy = false;
            }
        }
        protected override void OnSetPrefabTemplate()
        {

        }
        public override bool IsAcceptShadow
        {
            get
            {
                return base.IsAcceptShadow;
            }
            set
            {
                base.IsAcceptShadow = value;
                if (mMesh == null)
                    return;

                //var saved = mMesh.MdfQueue.MdfDatas;
                //Rtti.TtTypeDesc mdfQueueType;
                //if (value)
                //{
                //    mdfQueueType = mMesh.MdfQueue.MdfPermutations.ReplacePermutation<Graphics.Pipeline.Shader.UMdf_NoShadow, Graphics.Pipeline.Shader.UMdf_Shadow>();
                //}
                //else
                //{
                //    mdfQueueType = mMesh.MdfQueue.MdfPermutations.ReplacePermutation<Graphics.Pipeline.Shader.UMdf_Shadow, Graphics.Pipeline.Shader.UMdf_NoShadow>();
                //}
                //mMesh.SetMdfQueueType(mdfQueueType);
                //mMesh.MdfQueue.MdfDatas = saved;

                //int ObjectFlags_2Bit = 0;
                //if (value)
                //    ObjectFlags_2Bit |= 1;
                //else
                //    ObjectFlags_2Bit &= (~1);
                //mMesh.PerMeshCBuffer.SetValue(NxRHI.UBuffer.mPerMeshIndexer.ObjectFLags_2Bit, in ObjectFlags_2Bit);
                mMesh.IsAcceptShadow = value;
            }
        }
        [System.ComponentModel.Category("Option")]
        public Graphics.Pipeline.Shader.TtMaterial.ELightChannels LightChannels
        {
            get => (NodeData as TtMeshNodeData)?.LightChannels ?? Graphics.Pipeline.Shader.TtMaterial.ELightChannels.Channel0;
            set
            {
                if (NodeData is TtMeshNodeData meshData)
                    meshData.LightChannels = value;
                if (mMesh != null)
                    mMesh.LightChannels = value;
            }
        }
        public static async Thread.Async.TtTask<TtMeshNode> AddMeshNode(GamePlay.TtWorld world, TtNode parent, TtNodeData data, Type placementType, Graphics.Mesh.TtRenderMesh mesh, DVector3 pos, Vector3 scale, Quaternion quat)
        {
            var scene = parent.GetNearestParentScene();
            var meshNode = await GamePlay.Scene.TtNode.SpawnNode<TtMeshNode>(parent, async (nd) =>
            {

            }, data, EBoundVolumeType.Box, placementType) as TtMeshNode;
            if (mesh.MaterialMesh.AssetName != null)
                meshNode.NodeData.Name = mesh.MaterialMesh.AssetName.Name;
            else
                meshNode.NodeData.Name = meshNode.NodeId.ToString();
            meshNode.RenderMesh = mesh;
            meshNode.MaterialMesh = mesh.MaterialMesh;

            meshNode.Placement.SetTransform(in pos, in scale, in quat); 

            return meshNode;
        }
        public static async Thread.Async.TtTask<TtMeshNode> AddMeshNode(GamePlay.TtWorld world, TtNode parent, TtNodeData data, Type placementType, DVector3 pos, Vector3 scale, Quaternion quat)
        {
            var meshData = data as TtMeshNodeData;
            var materialMesh = await meshData.MeshName.GetAsset<Graphics.Mesh.TtMaterialMesh>();
            if (materialMesh == null)
                return null;
            var mesh = new Graphics.Mesh.TtRenderMesh();

            var ok = mesh.Initialize(materialMesh, meshData.MdfQueue, meshData.Atom);
            if (ok == false)
                return null;

            return await AddMeshNode(world, parent, data, placementType, mesh, pos, scale, quat);
        }
        public UBoxBV GetBoxBV()
        {
            return BoundVolume as UBoxBV;
        }
        TtMaterialMesh mMaterialMesh;
        public TtMaterialMesh MaterialMesh
        {
            get
            {
                if (mMaterialMesh != null)
                    return mMaterialMesh;
                return RenderMesh?.MaterialMesh;
            }
            private set
            {
                mMaterialMesh = value;
            }
        }
        Graphics.Mesh.TtRenderMesh mMesh;
        [Rtti.Meta("", NameAlias = new string[] { "Mesh" })]
        public override Graphics.Mesh.TtRenderMesh RenderMesh
        {
            get
            {
                return mMesh;
            }
            set
            {
                if (mMesh != null)
                {
                    mMesh.HostNode = null;
                }

                mMesh = value;

                if (mMesh != null)
                {
                    BoundVolume.LocalAABB = mMesh.MaterialMesh.AABB;
                    mMesh.HostNode = this;
                    mMesh.LightChannels = this.LightChannels;
                }
                else
                    BoundVolume.LocalAABB.InitEmptyBox();

                var meshData = NodeData as TtMeshNodeData;
                if (meshData != null)
                {
                    meshData.MeshName = mMesh.MaterialMesh.AssetName;
                    meshData.MdfQueueType = mMesh.MdfQueueType;
                    if (mMesh.SubMeshes[0].Atoms.Count == 0)
                    {
                        meshData.AtomType = Rtti.TtTypeDesc.TypeStr(typeof(EngineNS.Graphics.Mesh.TtMdfStaticMesh));
                    }
                    else
                    {
                        meshData.AtomType = Rtti.TtTypeDesc.TypeStr(mMesh.SubMeshes[0].Atoms[0].GetType());
                    }
                }
                this.UpdateAbsTransform();
                UpdateAABB();
                Parent?.UpdateAABB();

                mMesh.HostNode = this;
            }
        }
        [RName.PGRName(FilterExts = Graphics.Mesh.TtMaterialMesh.AssetExt)]
        [System.ComponentModel.Category("Option")]
        public RName MeshName
        {
            get
            {
                var meshData = NodeData as TtMeshNodeData;
                if (meshData == null)
                    return null;
                return meshData.MeshName;
            }
            set
            {
                var meshData = NodeData as TtMeshNodeData;
                if (meshData == null)
                    return;
                meshData.MeshName = value;
                ReloadCollisionDataProviders().AddWaitTask();
                if (meshData.MeshName == null)
                    return;
                System.Action action = async () =>
                {
                    var mesh = new Graphics.Mesh.TtRenderMesh();

                    MaterialMesh = await value.GetAsset<Graphics.Mesh.TtMaterialMesh>();
                    var ok = mesh.Initialize(MaterialMesh, meshData.MdfQueue, meshData.Atom);
                    if (ok == false)
                        return;
                    RenderMesh = mesh;
                    if (HasSkin && mesh.MdfQueue is TtMdfSkinMesh mdfSkin)
                    {
                        mdfSkin.PerSkinMeshCBuffer = PerSkinMeshCBuffer;
                    }
                    var world = this.GetWorld();
                    if (world != null)
                    {
                        RenderMesh.SetWorldTransform(in Placement.AbsTransform, world, false);
                    }
                    else
                    {
                        RenderMesh.SetWorldTransform(in Placement.AbsTransform, null, false);
                    }
                    OnHitProxyChanged();
                };
                action();
            }
        }

        [RName.PGRName(FilterExts = Graphics.Mesh.TtMeshPrimitives.AssetExt)]
        [System.ComponentModel.Category("Collision")]
        public RName CollideName
        {
            get => (NodeData as TtMeshNodeData)?.CollideName;
            set
            {
                var meshData = NodeData as TtMeshNodeData;
                if (meshData == null || meshData.CollideName == value)
                    return;
                meshData.CollideName = value;
                ReloadCollisionDataProviders().AddWaitTask();
            }
        }

        [System.ComponentModel.Category("Collision")]
        public EMeshCollisionMode CollisionMode
        {
            get => (NodeData as TtMeshNodeData)?.CollisionMode ?? EMeshCollisionMode.Auto;
            set
            {
                var meshData = NodeData as TtMeshNodeData;
                if (meshData == null || meshData.CollisionMode == value)
                    return;
                meshData.CollisionMode = value;
                ReloadCollisionDataProviders().AddWaitTask();
            }
        }

        [System.ComponentModel.Category("Lightmap")]
        public TtNodeLightmapSettings Lightmap
        {
            get => (NodeData as TtMeshNodeData)?.Lightmap;
            set
            {
                var meshData = NodeData as TtMeshNodeData;
                if (meshData != null)
                    meshData.Lightmap = value;
            }
        }

        public override bool IsCollide
        {
            get => base.IsCollide;
            set
            {
                if (base.IsCollide == value)
                    return;
                base.IsCollide = value;
                ReloadCollisionDataProviders().AddWaitTask();
            }
        }

        [System.ComponentModel.Category("Option")]
        [EGui.Controls.PropertyGrid.TtPGTypeEditor(typeof(Graphics.Pipeline.Shader.TtMdfQueueBase))]
        public Rtti.TtTypeDesc MdfQueue
        {
            get
            {
                if (NodeData is TtMeshNodeData meshNodeData)
                {
                    return meshNodeData.MdfQueue;

                }
                return Rtti.TtTypeDesc.TypeOf(typeof(Graphics.Mesh.TtMdfStaticMesh));
            }
            set
            {
                if (NodeData is TtMeshNodeData meshNodeData)
                {
                    meshNodeData.MdfQueue = value;
                    SetMdfQueue(value).WaitCompletedAndDispose();
                }
            }
        }
        private async Thread.Async.TtTask SetMdfQueue(Rtti.TtTypeDesc value)
        {
            var meshNodeData = NodeData as TtMeshNodeData;
            var mesh = new Graphics.Mesh.TtRenderMesh();

            MaterialMesh = await MeshName.GetAsset<Graphics.Mesh.TtMaterialMesh>();
            var ok = mesh.Initialize(MaterialMesh, meshNodeData.MdfQueue, meshNodeData.Atom);
            if (ok == false)
                return;
            RenderMesh = mesh;
            if (HasSkin && mesh.MdfQueue is TtMdfSkinMesh mdfSkin)
            {
                mdfSkin.PerSkinMeshCBuffer = PerSkinMeshCBuffer;
            }
            var world = this.GetWorld();
            if (world != null)
            {
                RenderMesh.SetWorldTransform(in Placement.AbsTransform, world, false);
            }
            else
            {
                RenderMesh.SetWorldTransform(in Placement.AbsTransform, null, false);
            }
            OnHitProxyChanged();
        }
        protected override async Thread.Async.TtTask OnPostInitNode(TtNode parent, object extArg)
        {
            await base.OnPostInitNode(parent, extArg);

            UpdateAbsTransform();

            // Restore InstanceGroupNode reference
            var meshData = NodeData as TtMeshNodeData;
            if (meshData != null && meshData.InstanceGroupNodeId != Guid.Empty)
            {
                var scene = this.GetNearestParentScene();
                if (scene != null)
                {
                    var instanceGroupId = meshData.InstanceGroupNodeId;
                    var targetNode = scene.FindNode(in instanceGroupId, true) as TtInstanceMeshNode;
                    if (targetNode != null)
                    {
                        mInstanceGroupNode = targetNode;
                        targetNode.RegisterMergedNode(this);
                    }
                }
            }

            meshData = NodeData as TtMeshNodeData;
            if (meshData == null || meshData.MeshName == null)
            {
                MaterialMesh = null;
                var cookedMesh = Graphics.Mesh.TtMeshDataProvider.MakeBoxWireframe(0, 0, 0, 5, 5, 5).ToMesh();
                var materials1 = new Graphics.Pipeline.Shader.TtMaterialInstance[1];
                materials1[0] = TtEngine.Instance.GfxDevice.MaterialInstanceManager.WireColorMateria;// TtEngine.Instance.GfxDevice.MaterialInstanceManager.WireColorMateria.CloneMaterialInstance();
                //var colorVar = materials1[0].FindVar("clr4_0");
                //if (colorVar != null)
                //{
                //    colorVar.SetValue(new Vector4(1, 0, 1, 1));
                //}
                var mesh = new Graphics.Mesh.TtRenderMesh();
                mesh.Initialize(cookedMesh, materials1, Rtti.TtTypeDescGetter<Graphics.Mesh.TtMdfStaticMesh>.TypeDesc);
                mesh.IsAcceptShadow = this.IsAcceptShadow;
                RenderMesh = mesh;
                if (HasSkin && mesh.MdfQueue is TtMdfSkinMesh mdfSkin)
                {
                    mdfSkin.PerSkinMeshCBuffer = PerSkinMeshCBuffer;
                }
                return;
            }
            else
            {
                this.IsAcceptShadow = this.IsAcceptShadow;
                this.LightChannels = this.LightChannels;
            }
        }
        #region Instancing
        private TtInstanceMeshNode mInstanceGroupNode = null;

        [System.ComponentModel.Category("Instancing")]
        [TtPGInstanceNodeSelector]
        public TtInstanceMeshNode InstanceGroupNode
        {
            get => mInstanceGroupNode;
            set
            {
                if (mInstanceGroupNode == value)
                    return;
                // Unregister from old
                mInstanceGroupNode?.UnregisterMergedNode(this);
                mInstanceGroupNode = value;
                // Register to new
                mInstanceGroupNode?.RegisterMergedNode(this);
                // Persist
                var data = NodeData as TtMeshNodeData;
                if (data != null)
                    data.InstanceGroupNodeId = value?.NodeId ?? Guid.Empty;
            }
        }
        #endregion

        public override void OnGatherVisibleMeshes_OnRenderThread(TtWorld.TtVisParameter rp)
        {
            Thread.TtContextThread.CheckOnRenderThread();
            // If merged into an InstanceMeshNode, skip independent rendering
            if (mInstanceGroupNode != null)
                return;

            UpdateCameralOffset(rp.World);

            if (mMesh == null)
                return;

            this.CheckDirty();

            rp.AddVisibleMesh(mMesh);
            rp.AddVisibleNode(this);
        }
        protected override void OnCameralOffsetChanged(TtWorld world)
        {
            mMesh?.UpdateCameraOffset(world);
        }
        protected override void OnAbsTransformChanged()
        {
            if (mMesh == null)
                return;

            var world = this.GetWorld();
            mMesh.SetWorldTransform(in Placement.AbsTransform, world, false);
        }

        static Macross.TtMacrossStackFrame mLogicTickFrame = new Macross.TtMacrossStackFrame();
        NxRHI.TtCbView mPerSkinMeshCBuffer = null;
        public NxRHI.TtCbView PerSkinMeshCBuffer
        {
            get
            {
                if (mPerSkinMeshCBuffer == null && HasSkin)
                {
                    mPerSkinMeshCBuffer = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(EngineNS.Graphics.Pipeline.TtCoreShaderBinder.TtPerSkinMeshCBufferVarIndexer.Instance.Binder);
                }
                return mPerSkinMeshCBuffer;
            }
        }
        public bool HasSkin
        {
            // 以**实际创建出来的 MdfQueue**为准, 而不是 NodeData 里的类型字符串 —— MdfQueueType
            // 现在可以为 null(交由 TtRenderMesh.Initialize 自动选型), 此时只看字符串会误判为
            // 无蒙皮, 进而拿不到 PerSkinMeshCBuffer、IsNoTick 永为 true, 骨骼动画整体失效。
            // 用可赋值判断而不是类型相等: 蒙皮类 MdfQueue 已经不只一种
            // (TtMdfSkinMorphMesh 派生自 TtMdfSkinMesh)。
            get
            {
                var actualMdfQueue = RenderMesh?.MdfQueue;
                if (actualMdfQueue != null)
                    return actualMdfQueue is TtMdfSkinMesh;

                // RenderMesh 还没建好时退回看显式指定的类型
                var mdfQueueType = MdfQueue?.SystemType;
                if (mdfQueueType == null)
                    return false;
                return typeof(TtMdfSkinMesh).IsAssignableFrom(mdfQueueType);
            }
        }
        public override Profiler.TimeScope GetScopeTickLogic()
        {
            return null;
            //return TtOnTickLogicScope<TtMeshNode>.Scope;
        }
        private Animation.SkeletonAnimation.Runtime.Pose.TtLocalSpaceRuntimePose mRuntimePose = null;
        public Animation.SkeletonAnimation.Runtime.Pose.TtLocalSpaceRuntimePose RuntimePose
        {
            get => mRuntimePose;
            set
            {
                if (value != null)
                {
                    mRuntimePose = value;
                    mMeshSpaceRuntimePose = Animation.SkeletonAnimation.Runtime.Pose.TtRuntimePoseUtility.ConvetToMeshSpaceRuntimePose(RuntimePose);
                }
            }
        }
        private Animation.SkeletonAnimation.Runtime.Pose.TtMeshSpaceRuntimePose mMeshSpaceRuntimePose = null;
        public Animation.SkeletonAnimation.Runtime.Pose.TtMeshSpaceRuntimePose MeshSpaceRuntimePose
        {
            get => mMeshSpaceRuntimePose;
        }
        public override bool IsNoTick
        {
            get
            {
                if ((HasSkin && RenderMesh?.MdfQueue is TtMdfSkinMesh) || mBehaviorGetter != null || NodeData?.BehaviorName != null)
                {
                    return HasStyle(ENodeStyles.NoTick);
                }
                return true;
            }
            set
            {
                base.IsNoTick = value;
            }
        }
        public unsafe override bool OnTickLogic(TtNodeTickParameters args)
        {
            if (HasSkin && RenderMesh.MdfQueue is TtMdfSkinMesh mdfSkin)
            {
                if (mdfSkin.PerSkinMeshCBuffer == null)
                {
                    mdfSkin.PerSkinMeshCBuffer = PerSkinMeshCBuffer;
                }
                if (mMeshSpaceRuntimePose != null)
                {
                    Animation.SkeletonAnimation.Runtime.Pose.TtRuntimePoseUtility.ConvetToMeshSpaceRuntimePose(ref mMeshSpaceRuntimePose,RuntimePose);
                    var length = mMeshSpaceRuntimePose.Descs.Count;
                    var shaderBinder = Graphics.Pipeline.TtCoreShaderBinder.TtPerSkinMeshCBufferVarIndexer.Instance;
                    Vector4* absPos = (Vector4*)PerSkinMeshCBuffer.mCoreObject.GetVarPtrToWrite(shaderBinder.AbsBonePos, (uint)length);
                    Quaternion* absQuat = (Quaternion*)PerSkinMeshCBuffer.mCoreObject.GetVarPtrToWrite(shaderBinder.AbsBoneQuat, (uint)length);

                    for (var i = 0; i < mMeshSpaceRuntimePose.Descs.Count; ++i)
                    {
                        var boneDesc = mMeshSpaceRuntimePose.Descs[i] as Animation.SkeletonAnimation.Skeleton.Limb.TtBoneDesc;
                        //var index = Animation.SkeletonAnimation.Runtime.Pose.TtRuntimePoseUtility.GetIndex(boneDesc.NameHash, meshSpaceRuntimePose);
                        var index = new IndexInSkeleton(i);
                        if (index.IsValid())
                        {
                            var trans = mMeshSpaceRuntimePose.Transforms[index.Value];
                            *((Vector3*)absPos) = trans.Position.ToSingleVector3() + trans.Quat * boneDesc.InvPos;
                            absPos->W = 0;
                            *absQuat = boneDesc.InvQuat * trans.Quat;
                        }

                        absPos++;
                        absQuat++;
                    }

                    PerSkinMeshCBuffer.mCoreObject.FlushWrite(true, TtEngine.Instance.GfxDevice.CbvUpdater.mCoreObject);
                }
            }

            return base.OnTickLogic(args);
        }

        Graphics.Mesh.TtMeshDataProvider[] mMeshDataProviders = Array.Empty<Graphics.Mesh.TtMeshDataProvider>();
        int mCollisionLoadVersion;
        Graphics.Mesh.TtMeshDataProvider mProceduralCollisionData;
        /// <summary>
        /// 程序化网格 (没有 MeshName 资产) 的碰撞数据, 由 PGC 等生成方直接提供。
        /// 只在 MeshName 为空且未使用专用碰撞网格时生效。
        /// </summary>
        [Browsable(false)]
        public Graphics.Mesh.TtMeshDataProvider ProceduralCollisionData
        {
            get => mProceduralCollisionData;
            set
            {
                if (ReferenceEquals(mProceduralCollisionData, value))
                    return;
                mProceduralCollisionData = value;
                ReloadCollisionDataProviders().AddWaitTask();
            }
        }
        public Graphics.Mesh.TtMeshDataProvider MeshDataProvider
        {
            get => mMeshDataProviders.Length > 0 ? mMeshDataProviders[0] : null;
            set => mMeshDataProviders = value == null
                ? Array.Empty<Graphics.Mesh.TtMeshDataProvider>()
                : new Graphics.Mesh.TtMeshDataProvider[] { value };
        }

        async Thread.Async.TtTask ReloadCollisionDataProviders()
        {
            int loadVersion = ++mCollisionLoadVersion;
            if (!IsCollide)
            {
                mMeshDataProviders = Array.Empty<Graphics.Mesh.TtMeshDataProvider>();
                return;
            }

            var meshData = NodeData as TtMeshNodeData;
            if (meshData == null)
                return;

            var providers = new List<Graphics.Mesh.TtMeshDataProvider>();
            bool useCollisionMesh = meshData.CollisionMode != EMeshCollisionMode.RenderMesh && meshData.CollideName != null;
            if (useCollisionMesh)
            {
                var collisionMesh = await meshData.CollideName.GetAsset<Graphics.Mesh.TtMeshPrimitives>();
                if (collisionMesh != null)
                {
                    await collisionMesh.LoadMeshDataProvider();
                    if (collisionMesh.MeshDataProvider != null)
                        providers.Add(collisionMesh.MeshDataProvider);
                }
            }
            else if (meshData.CollisionMode != EMeshCollisionMode.CollisionMesh)
            {
                Graphics.Mesh.TtMaterialMesh materialMesh = null;
                if (meshData.MeshName == null && mProceduralCollisionData != null)
                    providers.Add(mProceduralCollisionData);
                else if (meshData.MeshName != null)
                {
                    materialMesh = MaterialMesh;
                    if (materialMesh == null || materialMesh.AssetName != meshData.MeshName)
                        materialMesh = await meshData.MeshName.GetAsset<Graphics.Mesh.TtMaterialMesh>();
                }
                if (materialMesh != null)
                {
                    for (int i = 0; i < materialMesh.SubMeshes.Count; i++)
                    {
                        var primitives = materialMesh.SubMeshes[i].Mesh;
                        if (primitives == null)
                            continue;
                        await primitives.LoadMeshDataProvider();
                        if (primitives.MeshDataProvider != null)
                            providers.Add(primitives.MeshDataProvider);
                    }
                }
            }

            if (loadVersion != mCollisionLoadVersion || !IsCollide)
                return;
            mMeshDataProviders = providers.ToArray();
        }

        public unsafe override bool OnLineCheckTriangle(in DVector3 start, in DVector3 end, ref VHitResult result)
        {
            var providers = mMeshDataProviders;
            if (!IsCollide || providers.Length == 0)
                return false;

            var startf = start.ToSingleVector3();
            var endf = end.ToSingleVector3();
            var pStart = &startf;
            var pEnd = &endf;
            bool hasHit = false;
            double closestDistSq = double.MaxValue;
            VHitResult closestResult = new VHitResult();
            Vector3 scale = Placement.Scale;
            Vector3* pScale = Placement.HasScale ? &scale : (Vector3*)0;

            for (int i = 0; i < providers.Length; i++)
            {
                var providerResult = new VHitResult();
                if (-1 == providers[i].mCoreObject.IntersectTriangle(pScale, pStart, pEnd, &providerResult))
                    continue;
                var hitDistSq = (providerResult.m_Position - start).LengthSquared();
                if (hitDistSq < closestDistSq)
                {
                    closestDistSq = hitDistSq;
                    closestResult = providerResult;
                    hasHit = true;
                }
            }

            if (hasHit)
                result = closestResult;
            return hasHit;
        }

        public override void AddAssetReferences(IO.IAssetMeta ameta)
        {
            base.AddAssetReferences(ameta);
            if (MeshName != null)
                ameta.AddReferenceAsset(MeshName);
            if (CollideName != null)
                ameta.AddReferenceAsset(CollideName);
        }
    }
}
