using System;
using System.Collections.Generic;
using System.IO;
using EngineNS;
using EngineNS.Bricks.AssetImpExp;
using EngineNS.Graphics.Mesh;
using EngineNS.IO;

namespace ProjectCooker.Command
{
    /// <summary>
    /// ImportMesh 子命令: 把一个外部模型源文件 (glb/gltf/fbx 等 Assimp 支持的格式) headless 导入为引擎资产,
    /// 走与编辑器 ContentBrowser 导入完全相同的 TtMeshPrimitives.ImportAttribute.ImportAndSaveMesh 链路:
    ///   - 产出 .vms (MeshPrimitive) + .ums (MaterialMesh, 含 MdfQueueType 自描述);
    ///   - 按 Assimp 场景材质创建 .uminst (基材质 = TtMeshPrimitiveEditorConfig.ImportBaseMaterial, 默认 pbr.material),
    ///     内嵌贴图经 TtSrView.ImportImage 落盘为 .srv;
    ///   - 每个产物同时写 .ameta 并注册进 AssetMetaManager。
    /// 默认参数与 BlenderImporter 的 ApplySceneImportDefaults 对齐: UnitScale=1.0 (米), 静态网格,
    /// 变换烘进顶点, 合并所有 mesh 节点, 焊接重复顶点, 生成 UMS。
    /// 带蒙皮/动画的源文件需 AsStatic=0 Merge=0 Anim=1 (合并路径不携带蒙皮权重)。
    ///
    /// 用法: TitanCMD.exe CookCfg=..\..\content\config\engineconfig_windows_cook.jscfg ExeCmd=ImportMesh
    ///        Source=&lt;源文件绝对路径&gt; Dir=&lt;目标目录 RName, 如 tutorials/common/character/&gt;
    ///        [Name=&lt;资产名, 缺省取源文件纯名&gt;] [UnitScale=1.0] [AsStatic=1] [Merge=1]
    ///        [ApplyTransform=1] [JoinIdentical=1] [GenerateUMS=1] [Anim=0] [AnimOnly=0]
    ///        AnimOnly=1 时跳过网格导入, 只把源文件里的动画存成 .animclip (配合 Anim=1 使用, 用于单独重导/替换动画资产)。
    /// </summary>
    class TtImportMesh : TtCookCommand
    {
        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            try
            {
                var source = FindArgument(args, "Source=");
                var targetDir = FindArgument(args, "Dir=");
                if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(targetDir))
                {
                    Console.Error.WriteLine("ImportMesh: Source= and Dir= are required");
                    return 1;
                }
                if (File.Exists(source) == false)
                {
                    Console.Error.WriteLine($"ImportMesh: source file not found: {source}");
                    return 1;
                }

                targetDir = targetDir.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
                if (targetDir.EndsWith("/") == false)
                    targetDir += "/";

                var setting = TtAssetImporter.CreateMeshImporter(source);
                if (setting == null)
                {
                    Console.Error.WriteLine($"ImportMesh: Assimp failed to read source file: {source}");
                    return 1;
                }
                setting.SourceFile = source;
                var pureName = FindArgument(args, "Name=");
                setting.FileName = string.IsNullOrWhiteSpace(pureName) ? TtFileManager.GetPureName(source) : pureName;
                setting.UnitScale = ParseFloat(args, "UnitScale=", 1.0f);
                setting.AsStaticMesh = ParseBool(args, "AsStatic=", true);
                setting.MergeMeshes = ParseBool(args, "Merge=", true);
                setting.ApplyTransformToVertex = ParseBool(args, "ApplyTransform=", true);
                setting.JoinIdenticalVertices = ParseBool(args, "JoinIdentical=", true);
                setting.GenerateUMS = ParseBool(args, "GenerateUMS=", true);
                var animOnly = ParseBool(args, "AnimOnly=", false);

                var scene = setting.AssetImporter.AiScene;
                Console.WriteLine($"ImportMesh: source={source}");
                Console.WriteLine($"ImportMesh: scene meshes={scene.MeshCount} materials={scene.MaterialCount} textures={scene.TextureCount} animations={scene.AnimationCount}");
                for (int i = 0; i < scene.MeshCount; i++)
                {
                    var m = scene.Meshes[i];
                    Console.WriteLine($"ImportMesh:   mesh[{i}] name={m.Name} verts={m.VertexCount} tris={m.FaceCount} matIdx={m.MaterialIndex}");
                }
                for (int i = 0; i < scene.MaterialCount; i++)
                {
                    var mt = scene.Materials[i];
                    Console.WriteLine($"ImportMesh:   material[{i}] name={mt.Name} pbr={mt.IsPBRMaterial} baseColorTex={(mt.IsPBRMaterial ? mt.PBR.TextureBaseColor.FilePath : "")}");
                }
                if (setting.JoinIdenticalVertices && animOnly == false)
                {
                    var sceneFlags = TtAssetImporter.DefaultSceneFlags | Assimp.PostProcessSteps.JoinIdenticalVertices;
                    setting.AssetImporter.ReImport(sceneFlags);
                    if (setting.AssetImporter.AiScene == null)
                    {
                        Console.Error.WriteLine("ImportMesh: Assimp re-import (JoinIdenticalVertices) failed");
                        return 1;
                    }
                }
                if (setting.MergeMeshes == false && animOnly == false)
                {
                    // 非合并路径下引擎用 Assimp mesh 节点名当 .vms/.ums 资产名; 只有一个 mesh 节点时改成 Name= 以保持资产名可控
                    var meshNodes = AssimpSceneUtil.FindMeshNodes(setting.AssetImporter.AiScene);
                    if (meshNodes.Count == 1 && meshNodes[0].Name != setting.FileName)
                    {
                        Console.WriteLine($"ImportMesh: rename mesh node '{meshNodes[0].Name}' -> '{setting.FileName}'");
                        meshNodes[0].Name = setting.FileName;
                    }
                }

                var dirRn = RName.GetRName(targetDir, RName.ERNameType.Game);
                var dirPath = TtEngine.Instance.FileManager.GetRoot(EngineNS.IO.TtFileManager.ERootDir.Game) + targetDir;
                TtFileManager.SureDirectory(dirPath);
                var before = SnapshotFiles(dirPath);

                var ok = true;
                if (animOnly == false)
                {
                    ok = await TtMeshPrimitives.ImportAttribute.ImportAndSaveMesh(dirRn, setting);
                    if (ok == false)
                    {
                        Console.Error.WriteLine($"ImportMesh: ImportAndSaveMesh returned false for {targetDir}");
                        return 1;
                    }
                }

                List<RName> animAssets = null;
                if (ParseBool(args, "Anim=", false))
                {
                    if (setting.AsStaticMesh)
                    {
                        Console.Error.WriteLine("ImportMesh: Anim=1 requires AsStatic=0");
                        return 1;
                    }
                    animAssets = await ImportAnimationsAsync(dirRn, setting);
                    if (animAssets == null)
                        return 1;
                }
                else if (animOnly)
                {
                    Console.Error.WriteLine("ImportMesh: AnimOnly=1 requires Anim=1");
                    return 1;
                }

                // 摘要: 列出本次新增/更新的产物
                var after = SnapshotFiles(dirPath);
                int added = 0;
                foreach (var f in after)
                {
                    if (before.TryGetValue(f.Key, out var oldInfo) == false || oldInfo != f.Value)
                    {
                        Console.WriteLine($"ImportMesh: wrote {f.Key} ({f.Value}m)");
                        added++;
                    }
                }
                Console.WriteLine($"ImportMesh: OK dir={targetDir} files={added} anims={animAssets?.Count ?? 0}");
                if (animOnly)
                    return 0;
                return await VerifyImportAsync(targetDir, dirPath, setting, animAssets);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ImportMesh: {ex}");
                return 1;
            }
        }

        /// <summary>把源文件里的 Assimp 动画逐条存成 .animclip (+.ameta)，命名规则: 多条时加 FileName 前缀。</summary>
        static async EngineNS.Thread.Async.TtTask<List<RName>> ImportAnimationsAsync(RName dirRn, TtMeshImportSetting meshSetting)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            var animSetting = TtAssetImporter.CreateAnimationImporter(meshSetting.SourceFile);
            if (animSetting == null)
            {
                Console.Error.WriteLine($"ImportMesh: failed to read animations from {meshSetting.SourceFile}");
                return null;
            }
            var animations = animSetting.AssetImporter.GetAnimations();
            if (animations == null || animations.Count == 0)
            {
                Console.WriteLine("ImportMesh: source has no animations");
                return new List<RName>();
            }
            if (animSetting.AnimationsCount > 1)
                animSetting.NamePrefix = meshSetting.FileName + "_";
            animSetting.UnitScale = meshSetting.UnitScale;
            Console.WriteLine($"ImportMesh: importing {animSetting.AnimationsCount} animation(s) prefix='{animSetting.NamePrefix}'");

            var result = new List<RName>();
            foreach (var anim in animations)
            {
                var animName = animSetting.AnimationsCount == 1 ? animSetting.FileName : anim.Name;
                result.Add(RName.GetRName(dirRn.Name + animSetting.NamePrefix + animName + EngineNS.Animation.Asset.TtAnimationClip.AssetExt, dirRn.RNameType));
            }
            var saved = EngineNS.Animation.Asset.TtAnimationClip.ImportAttribute.ImportAndSaveAnimation(dirRn, animSetting);
            if (saved == false)
            {
                Console.Error.WriteLine("ImportMesh: ImportAndSaveAnimation returned false");
                return null;
            }
            return result;
        }

        /// <summary>回读校验: 能重新加载 .ums/.vms/材质实例/动画，且材质引用的每个 .srv 都真实落盘。</summary>
        static async EngineNS.Thread.Async.TtTask<int> VerifyImportAsync(string targetDir, string dirPath, TtMeshImportSetting setting, List<RName> animAssets)
        {
            if (setting.GenerateUMS == false)
                return 0;
            int failed = 0;
            var umsRn = RName.GetRName(targetDir + setting.FileName + TtMaterialMesh.AssetExt, RName.ERNameType.Game);
            if (File.Exists(umsRn.Address) == false)
            {
                Console.Error.WriteLine($"ImportMesh: verify failed, missing {umsRn.Address}");
                return 1;
            }
            var ums = await umsRn.GetAsset<TtMaterialMesh>();
            if (ums == null || ums.SubMeshes.Count == 0 || ums.SubMeshes[0].Mesh == null)
            {
                Console.Error.WriteLine($"ImportMesh: verify failed, cannot load {umsRn}");
                return 1;
            }
            var sub = ums.SubMeshes[0];
            Console.WriteLine($"ImportMesh: verify ums subMeshes={ums.SubMeshes.Count} vms={sub.MeshName} atoms={sub.Materials.Count} mdfQueue={ums.MdfQueueType?.TypeString} skeleton={ums.Skeleton?.Name ?? "<none>"}");
            for (int i = 0; i < sub.Materials.Count; i++)
            {
                var mat = sub.Materials[i];
                if (mat == null)
                {
                    Console.Error.WriteLine($"ImportMesh: verify failed, material[{i}] is null");
                    failed++;
                    continue;
                }
                Console.WriteLine($"ImportMesh: verify material[{i}] {mat.AssetName?.Name} parent={mat.ParentMaterial?.AssetName?.Name} srvs={mat.UsedSrView.Count}");
                foreach (var srv in mat.UsedSrView)
                {
                    var ok = srv.Value != null && File.Exists(srv.Value.Address);
                    Console.WriteLine($"ImportMesh:   srv {srv.Name} -> {srv.Value?.Name} exists={ok}");
                    if (ok == false)
                        failed++;
                }
                if (File.Exists(RName.GetRName(mat.AssetName.Name, mat.AssetName.RNameType).Address + IAssetMeta.MetaExt) == false)
                {
                    Console.Error.WriteLine($"ImportMesh: verify failed, missing ameta for material[{i}]");
                    failed++;
                }
            }
            if (failed > 0)
            {
                Console.Error.WriteLine($"ImportMesh: {failed} verification failure(s)");
                return 1;
            }
            if (animAssets != null)
            {
                foreach (var animRn in animAssets)
                {
                    if (File.Exists(animRn.Address) == false || File.Exists(animRn.Address + IAssetMeta.MetaExt) == false)
                    {
                        Console.Error.WriteLine($"ImportMesh: verify failed, missing animation {animRn}");
                        failed++;
                        continue;
                    }
                    var clip = await EngineNS.TtEngine.Instance.AnimationModule.AnimationClipManager.GetAnimationClip(animRn);
                    if (clip == null || clip.AnimationChunk == null)
                    {
                        Console.Error.WriteLine($"ImportMesh: verify failed, cannot load animation {animRn}");
                        failed++;
                        continue;
                    }
                    Console.WriteLine($"ImportMesh: verify anim {animRn.Name} duration={clip.Duration:0.###}s sampleRate={clip.SampleRate:0.###} channels={clip.AnimationChunk.AnimatedObjectDescs.Count}");
                }
            }
            if (failed > 0)
            {
                Console.Error.WriteLine($"ImportMesh: {failed} verification failure(s)");
                return 1;
            }
            Console.WriteLine("ImportMesh: verify OK");
            return 0;
        }

        static Dictionary<string, long> SnapshotFiles(string dir)
        {
            var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(dir) == false)
                return result;
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly))
            {
                var fi = new FileInfo(f);
                result[fi.Name] = fi.Length;
            }
            return result;
        }

        static float ParseFloat(string[] args, string key, float def)
        {
            var v = FindArgument(args, key);
            return string.IsNullOrEmpty(v) ? def : float.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        static bool ParseBool(string[] args, string key, bool def)
        {
            var v = FindArgument(args, key);
            if (string.IsNullOrEmpty(v))
                return def;
            if (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase))
                return true;
            if (v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase))
                return false;
            return def;
        }
    }
}
