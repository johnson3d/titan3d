using EngineNS;
using EngineNS.Bricks.Bake;
using EngineNS.GamePlay.Scene;
using NUnit.Framework;

namespace Titan.Tests.Baker
{
    public class BakerLightmapSceneBindingTests
    {
        [Test]
        public void Apply_WritesAtlasRNameAndPerSubMeshInstanceAffine()
        {
            var node = new TtInstanceMeshNode();
            var data = new TtInstanceMeshNode.TtInstanceMeshNodeData();
            node.NodeData = data;
            var settings = data.Lightmap;
            // 旧数据应被本次结果整体替换
            settings.AtlasRName = "lightmap/old.srv:Runtime";
            settings.SetCell(9, 9, 0.1f, 0.1f, 0.2f, 0.2f);

            var exported = new TtBakeSceneExporter.BakerExportResult();
            exported.Nodes.Add(new TtBakeSceneExporter.BakerExportNode
            {
                Name = "Inst",
                SourceNode = node,
                // 2 个实例 × 2 个有效 submesh（原始 submesh 下标 0 和 2）
                InstanceIndices = new[] { 10, 11, 12, 13 },
                InstanceSubMeshIndices = new[] { 0, 2, 0, 2 },
            });

            var outcome = new BakerLightmapSceneOutcome
            {
                SceneAtlas = new BakerLightmapSceneAtlasResult(),
            };
            outcome.SceneAtlas.Cells.Add(new BakerLightmapCell
            {
                NodeIndex = 0,
                InstanceIndex = 10,
                UvScaleU = 0.25f,
                UvScaleV = 0.5f,
                UvBiasU = 0.125f,
                UvBiasV = 0.25f,
            });
            outcome.SceneAtlas.Cells.Add(new BakerLightmapCell
            {
                NodeIndex = 0,
                InstanceIndex = 13,
                UvScaleU = 0.125f,
                UvScaleV = 0.25f,
                UvBiasU = 0.5f,
                UvBiasV = 0.75f,
            });
            // 无效 cell 应被跳过
            outcome.SceneAtlas.Cells.Add(new BakerLightmapCell { NodeIndex = 7, InstanceIndex = 10 });
            outcome.SceneAtlas.Cells.Add(new BakerLightmapCell { NodeIndex = 0, InstanceIndex = 99 });

            int applied = BakerLightmapSceneBinding.Apply(exported, outcome, "lightmap/scene.srv:Runtime");
            Assert.That(applied, Is.EqualTo(2));
            Assert.That(settings.AtlasRName, Is.EqualTo("lightmap/scene.srv:Runtime"));
            Assert.That(settings.Cells.Count, Is.EqualTo(2));
            Assert.That(settings.FindCell(9, 9), Is.Null);

            Assert.That(settings.TryGetUVTransform(0, 0, out var scale0, out var bias0), Is.True);
            Assert.That(scale0.X, Is.EqualTo(0.25f).Within(1e-6f));
            Assert.That(scale0.Y, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(bias0.X, Is.EqualTo(0.125f).Within(1e-6f));
            Assert.That(bias0.Y, Is.EqualTo(0.25f).Within(1e-6f));

            Assert.That(settings.TryGetUVTransform(2, 1, out var scale1, out var bias1), Is.True);
            Assert.That(scale1.X, Is.EqualTo(0.125f).Within(1e-6f));
            Assert.That(scale1.Y, Is.EqualTo(0.25f).Within(1e-6f));
            Assert.That(bias1.X, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(bias1.Y, Is.EqualTo(0.75f).Within(1e-6f));

            Assert.That(settings.TryGetUVTransform(1, 0, out var missScale, out var missBias), Is.False);
            Assert.That(missScale, Is.EqualTo(Vector2.One));
            Assert.That(missBias, Is.EqualTo(Vector2.Zero));
        }

        [Test]
        public void Apply_EmptyAtlasRNameKeepsExistingAtlas()
        {
            var node = new TtInstanceMeshNode();
            var data = new TtInstanceMeshNode.TtInstanceMeshNodeData();
            node.NodeData = data;
            var settings = data.Lightmap;
            settings.AtlasRName = "lightmap/keep.srv:Runtime";

            var exported = new TtBakeSceneExporter.BakerExportResult();
            exported.Nodes.Add(new TtBakeSceneExporter.BakerExportNode
            {
                Name = "Mesh",
                SourceNode = node,
                InstanceIndices = new[] { 0 },
                InstanceSubMeshIndices = new[] { 0 },
            });
            var outcome = new BakerLightmapSceneOutcome
            {
                SceneAtlas = new BakerLightmapSceneAtlasResult(),
            };
            outcome.SceneAtlas.Cells.Add(new BakerLightmapCell
            {
                NodeIndex = 0,
                InstanceIndex = 0,
                UvScaleU = 1.0f,
                UvScaleV = 1.0f,
            });

            Assert.That(BakerLightmapSceneBinding.Apply(exported, outcome, null), Is.EqualTo(1));
            Assert.That(settings.AtlasRName, Is.EqualTo("lightmap/keep.srv:Runtime"));
            Assert.That(settings.FindCell(0, 0), Is.Not.Null);
        }
    }
}
