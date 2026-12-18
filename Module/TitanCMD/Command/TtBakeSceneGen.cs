using System;
using System.Collections.Generic;
using EngineNS;
using EngineNS.GamePlay;
using EngineNS.GamePlay.Scene;
using EngineNS.Graphics.Mesh;
using EngineNS.IO;

namespace ProjectCooker.Command
{
    /// <summary>
    /// BakeSceneGen 子命令：程序化生成 lightbacker 教程测试场景，产物全部走引擎资产存盘（SaveAssetTo / SaveAssetTo(RName)）：
    ///   - tutorials/lightbacker/floor.vms   : TtMeshDataProvider.MakePlane(Size, Size) 生成单面地板，UV0 覆盖 0..1 且无重叠；
    ///   - tutorials/lightbacker/lightbacker.scene : 根场景 + Floor(TtPrimitiveMeshNode) + Sun(TtSunNode，平行光)。
    ///
    /// 用法: TitanCMD ExeCmd=BakeSceneGen
    ///        [SceneAsset=tutorials/lightbacker/lightbacker.scene] [Size=8]
    /// </summary>
    class TtBakeSceneGen : TtCookCommand
    {
        const string DefaultSceneAsset = "tutorials/lightbacker/lightbacker.scene";
        const float DefaultSize = 8.0f;

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            var sceneAsset = FindArgument(args, "SceneAsset=");
            if (string.IsNullOrEmpty(sceneAsset))
                sceneAsset = DefaultSceneAsset;

            float size = DefaultSize;
            var sizeArg = FindArgument(args, "Size=");
            if (!string.IsNullOrEmpty(sizeArg))
            {
                if (!float.TryParse(sizeArg, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out size) || size <= 0.0f)
                {
                    Console.Error.WriteLine($"BakeSceneGen: invalid Size={sizeArg}");
                    return 1;
                }
            }

            try
            {
                var sceneRn = RName.GetRName(sceneAsset, RName.ERNameType.Game);
                int slash = sceneAsset.LastIndexOf('/');
                var dirPrefix = slash >= 0 ? sceneAsset.Substring(0, slash + 1) : string.Empty;
                var floorRn = RName.GetRName(dirPrefix + "floor.vms", sceneRn.RNameType);

                GenerateFloorMesh(floorRn, size);

                var world = new TtWorld(null);
                await world.InitWorld();
                TtScene scene = null;
                try
                {
                    scene = await LoadOrCreateScene(world, sceneRn);

                    var floorData = new TtPrimitiveMeshNode.TtPrimitiveMeshNodeData();
                    floorData.Name = "Floor";
                    floorData.MeshName = floorRn;
                    var defaultMaterial = TtEngine.Instance.Config?.DefaultMaterial
                        ?? RName.GetRName("material/sysdft.material", RName.ERNameType.Engine);
                    floorData.MaterialNames.Add(defaultMaterial);
                    var floorNode = await TtNode.SpawnNode<TtPrimitiveMeshNode>(scene, null, floorData, EBoundVolumeType.Box, typeof(TtPlacement));
                    if (floorNode == null)
                        throw new InvalidOperationException("Spawn Floor node failed");
                    floorNode.NodeData.Name = "Floor";
                    floorNode.Placement.SetTransform(in DVector3.Zero, in Vector3.One, in Quaternion.Identity);
                    floorNode.IsCastShadow = true;
                    floorNode.IsAcceptShadow = true;

                    var sunDir = Vector3.Normalize(new Vector3(0.4f, -1.0f, 0.3f));
                    var sunData = new TtSunNode.TtSunNodeData();
                    sunData.Name = "Sun";
                    sunData.DirectionLight.Direction = sunDir;
                    sunData.DirectionLight.SunLightColor = new Vector3(1.0f, 0.96f, 0.9f);
                    sunData.DirectionLight.SunLightIntensity = 2.0f;
                    var sunNode = await TtNode.SpawnNode<TtSunNode>(scene, null, sunData, EBoundVolumeType.Box, typeof(TtPlacement));
                    if (sunNode == null)
                        throw new InvalidOperationException("Spawn Sun node failed");
                    sunNode.NodeData.Name = "Sun";
                    sunNode.Placement.Quat = Quaternion.RotationFrowTwoVector(in Vector3.UnitX, in sunDir);

                    scene.AssetName = sceneRn;
                    scene.SaveAssetTo(sceneRn);
                    Console.WriteLine($"BakeSceneGen: saved scene={sceneRn.Name} nodes={scene.Children.Count} floorMesh={floorRn.Name} floorSize={size} sunDir=({sunDir.X:F3},{sunDir.Y:F3},{sunDir.Z:F3})");
                    return 0;
                }
                finally
                {
                    scene?.DisposeWithChildren();
                    world.Dispose();
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"BakeSceneGen: {ex.Message}");
                return 1;
            }
        }

        static void GenerateFloorMesh(RName floorRn, float size)
        {
            if (TtEngine.Instance.AssetMetaManager.GetAssetMeta(floorRn) != null)
            {
                Console.WriteLine($"BakeSceneGen: reuse mesh {floorRn.Name}");
                return;
            }
            if (TtFileManager.FileExists(floorRn.Address))
                throw new InvalidOperationException($"Mesh file exists without ameta: {floorRn.Address}");

            TtFileManager.SureDirectory(floorRn.AbsParentPath);
            var plane = TtMeshDataProvider.MakePlane(size, size).ToMesh();
            plane.AssetName = floorRn;
            var ameta = TtEngine.Instance.AssetMetaManager.NewAMeta(floorRn, typeof(TtMeshPrimitivesAMeta));
            if (ameta == null)
                throw new InvalidOperationException($"Create ameta failed: {floorRn.Name}");
            ameta.TypeStr = EngineNS.Rtti.TtTypeDesc.TypeOf(typeof(TtMeshPrimitives)).TypeString;
            plane.SaveAssetTo(floorRn);
            Console.WriteLine($"BakeSceneGen: saved mesh={floorRn.Name} (plane {size}x{size})");
        }

        static async EngineNS.Thread.Async.TtTask<TtScene> LoadOrCreateScene(TtWorld world, RName sceneRn)
        {
            if (TtEngine.Instance.AssetMetaManager.GetAssetMeta(sceneRn) != null)
            {
                var loaded = await sceneRn.GetAsset<TtScene>(world);
                if (loaded == null)
                    throw new InvalidOperationException($"Load existing scene failed: {sceneRn.Name}");
                var oldChildren = new List<TtNode>(loaded.Children);
                for (int i = 0; i < oldChildren.Count; i++)
                {
                    var child = oldChildren[i];
                    child.Parent = null;
                    child.DisposeWithChildren();
                }
                Console.WriteLine($"BakeSceneGen: overwrite existing scene {sceneRn.Name}");
                return loaded;
            }

            var scene = await TtNode.SpawnNode<TtScene>(null, null, new TtSceneData(), EBoundVolumeType.Box, typeof(TtPlacement), world);
            if (scene == null)
                throw new InvalidOperationException("Create scene node failed");
            scene.AssetName = sceneRn;
            var ameta = scene.CreateAMeta();
            ameta.SetAssetName(sceneRn);
            ameta.AssetId = IAssetMeta.AcquireAssetId(sceneRn);
            ameta.TypeStr = EngineNS.Rtti.TtTypeDesc.TypeOf(typeof(TtScene)).TypeString;
            ameta.SaveAMeta((IAsset)null);
            TtEngine.Instance.AssetMetaManager.RegAsset(ameta);
            return scene;
        }
    }
}
