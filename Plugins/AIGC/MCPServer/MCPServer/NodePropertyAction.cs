using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EngineNS.Plugins.MCPServer
{
    /// <summary>
    /// 当前编辑器 World 中场景节点的通用属性诊断与运行时修复通路。
    /// 写操作只修改内存，不保存场景；节点匹配不唯一时拒绝写入。
    /// </summary>
    public partial class TtMCPServerPlugin
    {
        private sealed class FNodePropertyMatch
        {
            public string World;
            public GamePlay.Scene.TtNode Node;
        }

        private sealed class FPropertyStep
        {
            public object Owner;
            public MemberInfo Member;
            public object Value;
            public Type ValueType;
        }

        private sealed class FPropertyWrite
        {
            public string Path;
            public object Value;
            public Type ValueType;
        }

        private sealed class FAppliedPropertyWrite
        {
            public string Path;
            public object OldValue;
        }

        private sealed class FBatchNodeSpec
        {
            public string Name;
            public string MeshName;
            public double X, Y, Z;
            public double Yaw, Pitch, Roll;
            public double ScaleX = 1, ScaleY = 1, ScaleZ = 1;
        }

        private sealed class FBatchPropertyEntry
        {
            public string Path;
            public JsonElement Value;
        }

        private static readonly JsonSerializerOptions NodePropertyJsonOptions = new JsonSerializerOptions
        {
            IncludeFields = true,
            Converters = { new JsonStringEnumConverter() },
        };

        [Bricks.AIGC.TtMCPTool("get_node_properties",
            "Finds one scene node by NodeName in the worlds exposed by currently open scene and sequence " +
            "editors, then reads public properties or fields. Matching is case insensitive. propertyPaths is " +
            "a comma-separated list and supports nested paths such as NodeData.ShadingStruct.PlanetRadius. " +
            "When propertyPaths is empty, the tool lists the node's public top-level members instead of " +
            "invoking every getter. Use worldFilter when the same NodeName exists in multiple open worlds.",
            returnDescription: "{node:{name,type,nodeId,world}, properties:[{path,type,value,canWrite}], " +
            "members:[{name,type,canRead,canWrite}], candidates:[{name,type,nodeId,world}], " +
            "error:string - present on failure}")]
        public static string GetNodeProperties(
            [Bricks.AIGC.TtMCPParameter("NodeName to find. Exact matching is used by default")] string nodeName,
            [Bricks.AIGC.TtMCPParameter("Comma-separated property paths. Empty lists available top-level members")] string propertyPaths = "",
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the world source, for example 'SceneEditor:'")] string worldFilter = "",
            [Bricks.AIGC.TtMCPParameter("True for exact NodeName matching; false for substring matching")] bool exactMatch = true)
        {
            LogToolCall("get_node_properties",
                $"nodeName={nodeName}, propertyPaths={propertyPaths}, worldFilter={worldFilter}, exactMatch={exactMatch}");

            if (string.IsNullOrWhiteSpace(nodeName))
                return FailJson("nodeName is empty");

            string result = null;
            var ok = TtMainThreadDispatcher.Invoke(() =>
            {
                var matches = FindNodePropertyMatches(nodeName.Trim(), worldFilter, exactMatch);
                if (matches.Count != 1)
                {
                    result = BuildNodeMatchError(nodeName, matches);
                    return;
                }

                var match = matches[0];
                var paths = SplitPropertyPaths(propertyPaths);
                if (paths.Count == 0)
                {
                    result = JsonSerializer.Serialize(new
                    {
                        node = DescribeNodePropertyMatch(match),
                        members = DescribePublicMembers(match.Node),
                    }, NodePropertyJsonOptions);
                    return;
                }

                var properties = new List<object>();
                for (int i = 0; i < paths.Count; ++i)
                {
                    if (TryResolvePropertyPath(match.Node, paths[i], out var steps, out var error) == false)
                    {
                        properties.Add(new { path = paths[i], error });
                        continue;
                    }

                    var leaf = steps[steps.Count - 1];
                    properties.Add(new
                    {
                        path = paths[i],
                        type = FriendlyTypeName(leaf.ValueType),
                        value = MakeJsonSafeValue(leaf.Value),
                        canWrite = CanWritePath(steps, out _),
                    });
                }

                result = JsonSerializer.Serialize(new
                {
                    node = DescribeNodePropertyMatch(match),
                    properties,
                }, NodePropertyJsonOptions);
            });

            if (ok == false)
                return FailJson("timed out waiting for the engine main thread");
            return result;
        }

        [Bricks.AIGC.TtMCPTool("set_node_properties",
            "Finds exactly one scene node by NodeName in the worlds exposed by currently open scene and " +
            "sequence editors, then atomically changes public properties or fields in memory. propertiesJson " +
            "must be a JSON object whose keys are property paths, for example " +
            "{\"CloudDensity\":0.8,\"NodeData.ShadingStruct.PlanetRadius\":6360000}. Nested value-type " +
            "members are written back through their owning properties. Matching is case insensitive. The " +
            "tool does not save the scene; a failed batch is rolled back.",
            returnDescription: "{changed:boolean,node:{name,type,nodeId,world},changes:[{path,type,oldValue," +
            "newValue}],error:string - present on failure,candidates:[{name,type,nodeId,world}]}")]
        public static string SetNodeProperties(
            [Bricks.AIGC.TtMCPParameter("Exact NodeName to find unless exactMatch is false")] string nodeName,
            [Bricks.AIGC.TtMCPParameter("JSON object mapping property paths to new values")] string propertiesJson,
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the world source, for example 'SceneEditor:'")] string worldFilter = "",
            [Bricks.AIGC.TtMCPParameter("True for exact NodeName matching; false for substring matching")] bool exactMatch = true)
        {
            LogToolCall("set_node_properties",
                $"nodeName={nodeName}, propertiesJson={propertiesJson}, worldFilter={worldFilter}, exactMatch={exactMatch}");

            if (string.IsNullOrWhiteSpace(nodeName))
                return FailJson("nodeName is empty");
            if (string.IsNullOrWhiteSpace(propertiesJson))
                return FailJson("propertiesJson is empty");

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(propertiesJson);
            }
            catch (Exception ex)
            {
                return FailJson($"propertiesJson is not valid JSON: {ex.Message}");
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return FailJson("propertiesJson must be a JSON object");
                if (GetJsonPropertyCount(document.RootElement) == 0)
                    return FailJson("propertiesJson contains no properties");

                string result = null;
                var ok = TtMainThreadDispatcher.Invoke(() =>
                {
                    var matches = FindNodePropertyMatches(nodeName.Trim(), worldFilter, exactMatch);
                    if (matches.Count != 1)
                    {
                        result = BuildNodeMatchError(nodeName, matches);
                        return;
                    }

                    var match = matches[0];
                    var writes = new List<FPropertyWrite>();
                    foreach (var item in document.RootElement.EnumerateObject())
                    {
                        var path = item.Name.Trim();
                        if (TryResolvePropertyPath(match.Node, path, out var steps, out var error) == false)
                        {
                            result = FailJson($"property '{path}': {error}");
                            return;
                        }
                        if (CanWritePath(steps, out error) == false)
                        {
                            result = FailJson($"property '{path}': {error}");
                            return;
                        }

                        var valueType = steps[steps.Count - 1].ValueType;
                        if (TryConvertJsonValue(item.Value, valueType, out var converted, out error) == false)
                        {
                            result = FailJson($"property '{path}': {error}");
                            return;
                        }
                        writes.Add(new FPropertyWrite { Path = path, Value = converted, ValueType = valueType });
                    }

                    var applied = new List<FAppliedPropertyWrite>();
                    var changes = new List<object>();
                    for (int i = 0; i < writes.Count; ++i)
                    {
                        var write = writes[i];
                        if (TryResolvePropertyPath(match.Node, write.Path, out var steps, out var error) == false)
                        {
                            RollbackPropertyWrites(match.Node, applied);
                            result = FailJson($"property '{write.Path}' changed before it could be written: {error}");
                            return;
                        }

                        var oldValue = steps[steps.Count - 1].Value;
                        try
                        {
                            SetResolvedPropertyPath(steps, write.Value);
                        }
                        catch (Exception ex)
                        {
                            RollbackPropertyWrites(match.Node, applied);
                            result = FailJson($"property '{write.Path}' could not be written: {UnwrapException(ex).Message}");
                            return;
                        }

                        applied.Add(new FAppliedPropertyWrite { Path = write.Path, OldValue = oldValue });
                        changes.Add(new
                        {
                            path = write.Path,
                            type = FriendlyTypeName(write.ValueType),
                            oldValue = MakeJsonSafeValue(oldValue),
                            newValue = MakeJsonSafeValue(write.Value),
                        });
                    }

                    result = JsonSerializer.Serialize(new
                    {
                        changed = true,
                        node = DescribeNodePropertyMatch(match),
                        changes,
                        persisted = false,
                    }, NodePropertyJsonOptions);
                });

                if (ok == false)
                    return FailJson("timed out waiting for the engine main thread");
                return result;
            }
        }

        [Bricks.AIGC.TtMCPTool("add_scene_node",
            "Adds one TtNode-derived scene node to exactly one currently open scene editor. typeName must be the " +
            "full runtime type name, for example EngineNS.GamePlay.Scene.TtHeightFogNode. nodeName must be unique " +
            "inside that scene. When parentName is empty the scene root is used. The operation is added to the " +
            "scene editor's undo/redo history but is not saved automatically.",
            returnDescription: "{added:boolean,node:{name,type,nodeId,world},parent:string,persisted:boolean," +
            "error:string - present on failure,candidates:string[]}")]
        public static string AddSceneNode(
            [Bricks.AIGC.TtMCPParameter("Full runtime type name of a non-abstract TtNode subclass")] string typeName,
            [Bricks.AIGC.TtMCPParameter("Unique node name. Empty uses the type's DefaultNamePrefix")] string nodeName = "",
            [Bricks.AIGC.TtMCPParameter("Exact parent NodeName. Empty uses the scene root")] string parentName = "",
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the open scene asset name")] string assetFilter = "")
        {
            LogToolCall("add_scene_node",
                $"typeName={typeName}, nodeName={nodeName}, parentName={parentName}, assetFilter={assetFilter}");

            if (string.IsNullOrWhiteSpace(typeName))
                return FailJson("typeName is empty");

            string result = null;
            try
            {
                var ok = TtMainThreadDispatcher.Invoke(() =>
                {
                    var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
                    if (mainEditor == null)
                    {
                        result = FailJson("main editor is not available");
                        return;
                    }

                    var filter = (assetFilter ?? "").Trim();
                    var editors = new List<Editor.Forms.TtSceneEditor>();
                    var candidates = new List<string>();
                    foreach (var opened in mainEditor.AssetEditorManager.OpenedEditors)
                    {
                        var sceneEditor = opened as Editor.Forms.TtSceneEditor;
                        if (sceneEditor == null || sceneEditor.Scene == null || sceneEditor.AssetName == null)
                            continue;
                        var asset = sceneEditor.AssetName.ToString();
                        if (filter.Length > 0 && asset.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        editors.Add(sceneEditor);
                        candidates.Add(asset);
                    }

                    if (editors.Count != 1)
                    {
                        var error = editors.Count == 0
                            ? $"no open scene matches '{assetFilter}'"
                            : $"assetFilter matched {editors.Count} open scenes; make it more specific";
                        result = JsonSerializer.Serialize(new { error, candidates });
                        return;
                    }

                    var typeDesc = Rtti.TtTypeDesc.TypeOfFullName(typeName.Trim());
                    var nodeType = typeDesc?.SystemType;
                    if (nodeType == null || nodeType.IsSubclassOf(typeof(GamePlay.Scene.TtNode)) == false || nodeType.IsAbstract)
                    {
                        result = FailJson($"typeName '{typeName}' is not a non-abstract TtNode subclass");
                        return;
                    }

                    var nodeAttribute = GamePlay.Scene.TtNode.GetNodeAttribute(nodeType);
                    if (nodeAttribute?.NodeDataType == null)
                    {
                        result = FailJson($"typeName '{typeName}' has no valid TtNodeAttribute NodeDataType");
                        return;
                    }

                    var editor = editors[0];
                    GamePlay.Scene.TtNode parent = editor.Scene;
                    var parentText = (parentName ?? "").Trim();
                    if (parentText.Length > 0)
                    {
                        var parentMatches = new List<FNodePropertyMatch>();
                        CollectNodePropertyMatches(editor.Scene, editor.AssetName.ToString(), parentText, true, parentMatches);
                        if (parentMatches.Count != 1)
                        {
                            result = BuildNodeMatchError(parentText, parentMatches);
                            return;
                        }
                        parent = parentMatches[0].Node;
                    }

                    var finalName = (nodeName ?? "").Trim();
                    if (finalName.Length == 0)
                        finalName = string.IsNullOrWhiteSpace(nodeAttribute.DefaultNamePrefix)
                            ? nodeType.Name
                            : nodeAttribute.DefaultNamePrefix;

                    var duplicateMatches = new List<FNodePropertyMatch>();
                    CollectNodePropertyMatches(editor.Scene, editor.AssetName.ToString(), finalName, true, duplicateMatches);
                    if (duplicateMatches.Count > 0)
                    {
                        result = FailJson($"nodeName '{finalName}' already exists in scene '{editor.AssetName}'");
                        return;
                    }

                    var spawnTask = GamePlay.Scene.TtNode.SpawnNode(parent, nodeType, null, null,
                        GamePlay.Scene.EBoundVolumeType.Box, typeof(GamePlay.TtPlacement));
                    var newNode = spawnTask.GetResultUntilCompleted();
                    if (newNode == null)
                    {
                        result = FailJson($"failed to spawn node type '{typeName}'");
                        return;
                    }

                    newNode.NodeData.Name = finalName;
                    Editor.Forms.TtSceneEditor.PushNodeCreateCommand(editor.EditorHistory, newNode, "Add Node");
                    result = JsonSerializer.Serialize(new
                    {
                        added = true,
                        node = new
                        {
                            name = newNode.NodeName,
                            type = newNode.GetType().FullName,
                            nodeId = newNode.NodeId.ToString(),
                            world = $"SceneEditor:{editor.AssetName}",
                        },
                        parent = parent.NodeName,
                        persisted = false,
                    }, NodePropertyJsonOptions);
                });

                if (ok == false)
                    return FailJson("timed out waiting for the engine main thread");
                return result;
            }
            catch (Exception ex)
            {
                return FailJson($"adding scene node failed: {UnwrapException(ex).Message}");
            }
        }

        [Bricks.AIGC.TtMCPTool("batch_add_scene_nodes",
            "Adds many TtNode-derived scene nodes of one runtime type to exactly one currently open scene editor in " +
            "a single main-thread call, intended for scattering foliage/props/rocks. nodesJson is a JSON array; each " +
            "item is an object with optional fields: name (string), x/y/z (number, default 0), yaw/pitch/roll " +
            "(degrees, default 0), scale (uniform number, default 1) or scaleX/scaleY/scaleZ (number, default 1), " +
            "and meshName (string RName, mesh nodes only). propertiesJson is a shared JSON object of property paths " +
            "applied to every node, same syntax as set_node_properties; paths starting with 'NodeData.' are written " +
            "to the spawn data before the node initializes (so e.g. NodeData.MeshName loads the mesh synchronously). " +
            "meshName is a shared fallback mesh asset for every node and overrides NodeData.MeshName. parentName " +
            "must match an existing node exactly or stay empty for the scene root. All names and property paths are " +
            "validated before any node is created; a failure rolls back the batch without touching undo history. " +
            "The whole batch is recorded as one undo transaction, and the scene is not saved automatically.",
            returnDescription: "{added:boolean,count:int,parent:string,world:string,persisted:boolean," +
            "nodes:[{name,nodeId}] - capped at 200 entries,truncated:boolean,error:string - present on failure," +
            "candidates:[{name,type,nodeId,world}]}")]
        public static string BatchAddSceneNodes(
            [Bricks.AIGC.TtMCPParameter("Full runtime type name of a non-abstract TtNode subclass")] string typeName,
            [Bricks.AIGC.TtMCPParameter("JSON array of {name?,x?,y?,z?,yaw?,pitch?,roll?,scale?,scaleX?,scaleY?,scaleZ?,meshName?}")] string nodesJson,
            [Bricks.AIGC.TtMCPParameter("Exact parent NodeName. Empty uses the scene root")] string parentName = "",
            [Bricks.AIGC.TtMCPParameter("Shared JSON object of property paths applied to every node")] string propertiesJson = "",
            [Bricks.AIGC.TtMCPParameter("Shared mesh asset RName for mesh nodes; per-node meshName overrides it")] string meshName = "",
            [Bricks.AIGC.TtMCPParameter("Prefix for auto-generated names; empty uses the type's DefaultNamePrefix")] string namePrefix = "",
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the open scene asset name")] string assetFilter = "",
            [Bricks.AIGC.TtMCPParameter("How long to wait for the batch on the engine main thread, in seconds")] double timeoutSeconds = 180)
        {
            LogToolCall("batch_add_scene_nodes",
                $"typeName={typeName}, nodesJsonLen={(nodesJson ?? "").Length}, parentName={parentName}, propertiesJsonLen={(propertiesJson ?? "").Length}, meshName={meshName}, namePrefix={namePrefix}, assetFilter={assetFilter}");

            if (string.IsNullOrWhiteSpace(typeName))
                return FailJson("typeName is empty");
            if (string.IsNullOrWhiteSpace(nodesJson))
                return FailJson("nodesJson is empty");

            const int maxBatchNodes = 2000;
            const int maxReturnedNodes = 200;

            var rawSpecs = new List<FBatchNodeSpec>();
            JsonDocument nodesDoc;
            try
            {
                nodesDoc = JsonDocument.Parse(nodesJson);
            }
            catch (Exception ex)
            {
                return FailJson($"nodesJson is not valid JSON: {ex.Message}");
            }
            using (nodesDoc)
            {
                if (nodesDoc.RootElement.ValueKind != JsonValueKind.Array)
                    return FailJson("nodesJson must be a JSON array");
                var rawCount = nodesDoc.RootElement.GetArrayLength();
                if (rawCount == 0)
                    return FailJson("nodesJson contains no nodes");
                if (rawCount > maxBatchNodes)
                    return FailJson($"nodesJson has {rawCount} nodes; the limit per call is {maxBatchNodes}");

                var specIndex = 0;
                foreach (var item in nodesDoc.RootElement.EnumerateArray())
                {
                    if (TryParseBatchNodeSpec(item, specIndex, out var spec, out var parseError) == false)
                        return FailJson(parseError);
                    rawSpecs.Add(spec);
                    specIndex++;
                }
            }

            var nodeDataProps = new List<FBatchPropertyEntry>();
            var nodeProps = new List<FBatchPropertyEntry>();
            if (string.IsNullOrWhiteSpace(propertiesJson) == false)
            {
                JsonDocument propsDoc;
                try
                {
                    propsDoc = JsonDocument.Parse(propertiesJson);
                }
                catch (Exception ex)
                {
                    return FailJson($"propertiesJson is not valid JSON: {ex.Message}");
                }
                using (propsDoc)
                {
                    if (propsDoc.RootElement.ValueKind != JsonValueKind.Object)
                        return FailJson("propertiesJson must be a JSON object");
                    if (GetJsonPropertyCount(propsDoc.RootElement) == 0)
                        return FailJson("propertiesJson contains no properties");
                    foreach (var item in propsDoc.RootElement.EnumerateObject())
                    {
                        var path = item.Name.Trim();
                        if (path.Length == 0)
                            return FailJson("propertiesJson contains an empty property path");
                        if (path.StartsWith("NodeData.", StringComparison.OrdinalIgnoreCase))
                        {
                            var stripped = path.Substring("NodeData.".Length).Trim();
                            if (stripped.Length == 0)
                                return FailJson($"property '{path}' has no member after NodeData.");
                            nodeDataProps.Add(new FBatchPropertyEntry { Path = stripped, Value = item.Value.Clone() });
                        }
                        else
                        {
                            nodeProps.Add(new FBatchPropertyEntry { Path = path, Value = item.Value.Clone() });
                        }
                    }
                }
            }

            var sharedMesh = (meshName ?? "").Trim();
            var prefixText = (namePrefix ?? "").Trim();
            var timeoutMs = (int)Math.Max(1000, Math.Min(int.MaxValue, timeoutSeconds * 1000));

            string result = null;
            try
            {
                var ok = TtMainThreadDispatcher.Invoke(() =>
                {
                    if (FindSingleOpenSceneEditor(assetFilter, out var editor, out var editorError) == false)
                    {
                        result = editorError;
                        return;
                    }

                    var typeDesc = Rtti.TtTypeDesc.TypeOfFullName(typeName.Trim());
                    var nodeType = typeDesc?.SystemType;
                    if (nodeType == null || nodeType.IsSubclassOf(typeof(GamePlay.Scene.TtNode)) == false || nodeType.IsAbstract)
                    {
                        result = FailJson($"typeName '{typeName}' is not a non-abstract TtNode subclass");
                        return;
                    }
                    var nodeAttribute = GamePlay.Scene.TtNode.GetNodeAttribute(nodeType);
                    if (nodeAttribute?.NodeDataType == null)
                    {
                        result = FailJson($"typeName '{typeName}' has no valid TtNodeAttribute NodeDataType");
                        return;
                    }

                    GamePlay.Scene.TtNode parent = editor.Scene;
                    var parentText = (parentName ?? "").Trim();
                    if (parentText.Length > 0)
                    {
                        var parentMatches = new List<FNodePropertyMatch>();
                        CollectNodePropertyMatches(editor.Scene, editor.AssetName.ToString(), parentText, true, parentMatches);
                        if (parentMatches.Count != 1)
                        {
                            result = BuildNodeMatchError(parentText, parentMatches);
                            return;
                        }
                        parent = parentMatches[0].Node;
                    }

                    // 场景已有名字 + 批内名字合并去重, 让重名在创建任何节点前被拒绝。
                    var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    CollectNodeNames(editor.Scene, usedNames);

                    var autoBase = prefixText.Length > 0
                        ? prefixText
                        : (string.IsNullOrWhiteSpace(nodeAttribute.DefaultNamePrefix) ? nodeType.Name : nodeAttribute.DefaultNamePrefix);
                    var finalNames = new string[rawSpecs.Count];
                    for (int i = 0; i < rawSpecs.Count; ++i)
                    {
                        var requested = rawSpecs[i].Name ?? "";
                        string candidate;
                        if (requested.Length > 0)
                        {
                            candidate = requested;
                            if (usedNames.Contains(candidate))
                            {
                                result = FailJson($"nodesJson[{i}]: nodeName '{candidate}' already exists in scene '{editor.AssetName}'");
                                return;
                            }
                        }
                        else
                        {
                            var suffix = i;
                            candidate = autoBase + "_" + suffix.ToString(CultureInfo.InvariantCulture);
                            while (usedNames.Contains(candidate))
                            {
                                suffix++;
                                candidate = autoBase + "_" + suffix.ToString(CultureInfo.InvariantCulture);
                            }
                        }
                        usedNames.Add(candidate);
                        finalNames[i] = candidate;
                    }

                    // 先用探针 NodeData 校验共享 NodeData.* 属性和 meshName 是否可写, 避免生成到一半才失败。
                    var probeData = GamePlay.Scene.TtNode.CreateNodeData(nodeType);
                    if (probeData == null)
                    {
                        result = FailJson($"cannot create NodeData for type '{typeName}'");
                        return;
                    }
                    if (TryApplyPropertyWrites(probeData, nodeDataProps, "NodeData", out var probeError) == false)
                    {
                        result = FailJson(probeError);
                        return;
                    }
                    if (sharedMesh.Length > 0 && TryApplyBatchMeshName(probeData, sharedMesh, out probeError) == false)
                    {
                        result = FailJson(probeError);
                        return;
                    }

                    var spawned = new List<GamePlay.Scene.TtNode>(rawSpecs.Count);
                    var nodeJson = new List<object>();
                    try
                    {
                        for (int i = 0; i < rawSpecs.Count; ++i)
                        {
                            var spec = rawSpecs[i];
                            var finalName = finalNames[i];
                            var data = GamePlay.Scene.TtNode.CreateNodeData(nodeType);
                            if (data == null)
                            {
                                RollbackSpawnedNodes(spawned);
                                result = FailJson($"nodesJson[{i}] ('{finalName}'): cannot create NodeData for type '{typeName}'");
                                return;
                            }
                            data.Name = finalName;

                            var effectiveMesh = (spec.MeshName ?? "").Trim();
                            if (effectiveMesh.Length == 0)
                                effectiveMesh = sharedMesh;

                            if (TryApplyPropertyWrites(data, nodeDataProps, $"nodesJson[{i}] ('{finalName}') NodeData", out var writeError) == false)
                            {
                                RollbackSpawnedNodes(spawned);
                                result = FailJson(writeError);
                                return;
                            }
                            if (effectiveMesh.Length > 0 && TryApplyBatchMeshName(data, effectiveMesh, out writeError) == false)
                            {
                                RollbackSpawnedNodes(spawned);
                                result = FailJson($"nodesJson[{i}] ('{finalName}'): {writeError}");
                                return;
                            }

                            var spawnTask = GamePlay.Scene.TtNode.SpawnNode(parent, nodeType, null, data,
                                GamePlay.Scene.EBoundVolumeType.Box, typeof(GamePlay.TtPlacement));
                            var newNode = spawnTask.GetResultUntilCompleted();
                            if (newNode == null)
                            {
                                RollbackSpawnedNodes(spawned);
                                result = FailJson($"nodesJson[{i}] ('{finalName}'): failed to spawn node type '{typeName}'");
                                return;
                            }
                            spawned.Add(newNode);
                            newNode.NodeData.Name = finalName;

                            var placement = newNode.Placement;
                            if (placement != null)
                            {
                                var pos = new DVector3(spec.X, spec.Y, spec.Z);
                                var scale = new Vector3((float)spec.ScaleX, (float)spec.ScaleY, (float)spec.ScaleZ);
                                var quat = Quaternion.RotationYawPitchRoll(
                                    (float)(spec.Yaw * Math.PI / 180.0),
                                    (float)(spec.Pitch * Math.PI / 180.0),
                                    (float)(spec.Roll * Math.PI / 180.0));
                                placement.SetTransform(in pos, in scale, in quat);
                            }
                            else if (spec.X != 0 || spec.Y != 0 || spec.Z != 0 || spec.Yaw != 0 || spec.Pitch != 0 || spec.Roll != 0 ||
                                     spec.ScaleX != 1 || spec.ScaleY != 1 || spec.ScaleZ != 1)
                            {
                                RollbackSpawnedNodes(spawned);
                                result = FailJson($"nodesJson[{i}] ('{finalName}'): node has no TtPlacement to receive transform");
                                return;
                            }

                            if (TryApplyPropertyWrites(newNode, nodeProps, $"nodesJson[{i}] ('{finalName}')", out writeError) == false)
                            {
                                RollbackSpawnedNodes(spawned);
                                result = FailJson(writeError);
                                return;
                            }

                            if (effectiveMesh.Length > 0 && newNode is GamePlay.Scene.TtMeshNode meshNode && meshNode.RenderMesh == null)
                            {
                                RollbackSpawnedNodes(spawned);
                                result = FailJson($"nodesJson[{i}] ('{finalName}'): mesh asset '{effectiveMesh}' could not be loaded into a render mesh");
                                return;
                            }

                            if (nodeJson.Count < maxReturnedNodes)
                            {
                                nodeJson.Add(new
                                {
                                    name = newNode.NodeName,
                                    nodeId = newNode.NodeId.ToString(),
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        RollbackSpawnedNodes(spawned);
                        result = FailJson($"batch add scene nodes failed: {UnwrapException(ex).Message}");
                        return;
                    }

                    var history = editor.EditorHistory;
                    if (history != null && spawned.Count > 0)
                    {
                        history.BeginTransaction(spawned.Count == 1 ? $"Add Node {spawned[0].NodeName}" : $"Add {spawned.Count} Nodes");
                        for (int i = 0; i < spawned.Count; ++i)
                            Editor.Forms.TtSceneEditor.PushNodeCreateCommand(history, spawned[i], "Add Node");
                        history.EndTransaction();
                    }

                    result = JsonSerializer.Serialize(new
                    {
                        added = true,
                        count = spawned.Count,
                        parent = parent.NodeName,
                        world = $"SceneEditor:{editor.AssetName}",
                        nodes = nodeJson,
                        truncated = spawned.Count > nodeJson.Count,
                        persisted = false,
                    }, NodePropertyJsonOptions);
                }, timeoutMs);

                if (ok == false)
                    return FailJson("timed out waiting for the engine main thread");
                return result;
            }
            catch (Exception ex)
            {
                return FailJson($"adding scene nodes failed: {UnwrapException(ex).Message}");
            }
        }

        private static bool TryParseBatchNodeSpec(JsonElement item, int index, out FBatchNodeSpec spec, out string error)
        {
            spec = new FBatchNodeSpec();
            error = null;
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = $"nodesJson[{index}] must be a JSON object";
                return false;
            }
            if (TryGetBatchJsonProperty(item, "name", out var nameElement))
            {
                if (nameElement.ValueKind == JsonValueKind.String)
                    spec.Name = (nameElement.GetString() ?? "").Trim();
                else if (nameElement.ValueKind != JsonValueKind.Null)
                {
                    error = $"nodesJson[{index}].name must be a string";
                    return false;
                }
            }
            if (TryGetBatchJsonProperty(item, "meshName", out var meshElement))
            {
                if (meshElement.ValueKind == JsonValueKind.String)
                    spec.MeshName = (meshElement.GetString() ?? "").Trim();
                else if (meshElement.ValueKind != JsonValueKind.Null)
                {
                    error = $"nodesJson[{index}].meshName must be a string";
                    return false;
                }
            }
            if (TryParseBatchNumber(item, index, "x", 0, out var number, out error) == false) return false;
            spec.X = number;
            if (TryParseBatchNumber(item, index, "y", 0, out number, out error) == false) return false;
            spec.Y = number;
            if (TryParseBatchNumber(item, index, "z", 0, out number, out error) == false) return false;
            spec.Z = number;
            if (TryParseBatchNumber(item, index, "yaw", 0, out number, out error) == false) return false;
            spec.Yaw = number;
            if (TryParseBatchNumber(item, index, "pitch", 0, out number, out error) == false) return false;
            spec.Pitch = number;
            if (TryParseBatchNumber(item, index, "roll", 0, out number, out error) == false) return false;
            spec.Roll = number;
            if (TryParseBatchNumber(item, index, "scale", 1, out number, out error) == false) return false;
            spec.ScaleX = number;
            spec.ScaleY = number;
            spec.ScaleZ = number;
            if (TryParseBatchNumber(item, index, "scaleX", spec.ScaleX, out number, out error) == false) return false;
            spec.ScaleX = number;
            if (TryParseBatchNumber(item, index, "scaleY", spec.ScaleY, out number, out error) == false) return false;
            spec.ScaleY = number;
            if (TryParseBatchNumber(item, index, "scaleZ", spec.ScaleZ, out number, out error) == false) return false;
            spec.ScaleZ = number;
            return true;
        }

        private static bool TryParseBatchNumber(JsonElement obj, int index, string field, double defaultValue,
            out double result, out string error)
        {
            result = defaultValue;
            error = null;
            if (TryGetBatchJsonProperty(obj, field, out var element) == false || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.Number || element.TryGetDouble(out result) == false || double.IsFinite(result) == false)
            {
                error = $"nodesJson[{index}].{field} must be a finite number";
                return false;
            }
            return true;
        }

        private static bool TryGetBatchJsonProperty(JsonElement obj, string name, out JsonElement value)
        {
            foreach (var property in obj.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static bool TryApplyBatchMeshName(GamePlay.Scene.TtNodeData data, string meshName, out string error)
        {
            var entry = new FBatchPropertyEntry
            {
                Path = "MeshName",
                Value = JsonSerializer.SerializeToElement(meshName),
            };
            return TryApplyPropertyWrites(data, new List<FBatchPropertyEntry> { entry }, "NodeData", out error);
        }

        private static bool TryApplyPropertyWrites(object target, List<FBatchPropertyEntry> writes, string targetLabel, out string error)
        {
            error = null;
            if (writes == null)
                return true;
            for (int i = 0; i < writes.Count; ++i)
            {
                var write = writes[i];
                if (TryResolvePropertyPath(target, write.Path, out var steps, out error) == false)
                {
                    error = $"{targetLabel} property '{write.Path}': {error}";
                    return false;
                }
                if (CanWritePath(steps, out error) == false)
                {
                    error = $"{targetLabel} property '{write.Path}': {error}";
                    return false;
                }
                var valueType = steps[steps.Count - 1].ValueType;
                if (TryConvertJsonValue(write.Value, valueType, out var converted, out error) == false)
                {
                    error = $"{targetLabel} property '{write.Path}': {error}";
                    return false;
                }
                try
                {
                    SetResolvedPropertyPath(steps, converted);
                }
                catch (Exception ex)
                {
                    error = $"{targetLabel} property '{write.Path}' could not be written: {UnwrapException(ex).Message}";
                    return false;
                }
            }
            return true;
        }

        private static void CollectNodeNames(GamePlay.Scene.TtNode node, HashSet<string> names)
        {
            if (node == null)
                return;
            if (string.IsNullOrEmpty(node.NodeName) == false)
                names.Add(node.NodeName);
            for (int i = 0; i < node.Children.Count; ++i)
                CollectNodeNames(node.Children[i], names);
        }

        private static void RollbackSpawnedNodes(List<GamePlay.Scene.TtNode> spawned)
        {
            for (int i = spawned.Count - 1; i >= 0; --i)
            {
                try
                {
                    spawned[i].DeleteFromScene();
                }
                catch
                {
                    Profiler.Log.WriteLine<Profiler.TtMCPGategory>(Profiler.ELogTag.Error,
                        $"Failed to roll back batch-created node '{spawned[i].NodeName}'");
                }
            }
            spawned.Clear();
        }

        [Bricks.AIGC.TtMCPTool("save_open_scene",
            "Saves one currently open scene editor to its asset file, equivalent to pressing the scene editor's Save button. " +
            "Use assetFilter when more than one scene editor is open.",
            returnDescription: "{saved:boolean,asset:string,error:string - present on failure,candidates:string[]}")]
        public static string SaveOpenScene(
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the open scene asset name. Empty is allowed only when exactly one scene is open")] string assetFilter = "")
        {
            LogToolCall("save_open_scene", $"assetFilter={assetFilter}");

            string result = null;
            var ok = TtMainThreadDispatcher.Invoke(() =>
            {
                var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
                if (mainEditor == null)
                {
                    result = FailJson("main editor is not available");
                    return;
                }

                var filter = (assetFilter ?? "").Trim();
                var editors = new List<Editor.Forms.TtSceneEditor>();
                var candidates = new List<string>();
                foreach (var opened in mainEditor.AssetEditorManager.OpenedEditors)
                {
                    var sceneEditor = opened as Editor.Forms.TtSceneEditor;
                    if (sceneEditor == null || sceneEditor.Scene == null || sceneEditor.AssetName == null)
                        continue;
                    var asset = sceneEditor.AssetName.ToString();
                    if (filter.Length > 0 && asset.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    editors.Add(sceneEditor);
                    candidates.Add(asset);
                }

                if (editors.Count != 1)
                {
                    var error = editors.Count == 0
                        ? $"no open scene matches '{assetFilter}'"
                        : $"assetFilter matched {editors.Count} open scenes; make it more specific";
                    result = JsonSerializer.Serialize(new { error, candidates });
                    return;
                }

                var editor = editors[0];
                editor.GetAsset().SaveAssetTo(editor.AssetName);
                result = JsonSerializer.Serialize(new
                {
                    saved = true,
                    asset = editor.AssetName.ToString(),
                });
            });

            if (ok == false)
                return FailJson("timed out waiting for the engine main thread");
            return result;
        }

        [Bricks.AIGC.TtMCPTool("find_scene_nodes",
            "Lists scene nodes across every world exposed by the currently open scene and sequence editors, " +
            "filtered by node type and/or name. typeFilter is a case-insensitive substring matched against each " +
            "node's runtime type full name, for example 'VolumetricCloud' matches " +
            "EngineNS.Bricks.FX.Weather.TtVolumetricCloudSceneNode. nameFilter is a case-insensitive substring of " +
            "NodeName. worldFilter is a case-insensitive substring of the world source such as 'SceneEditor:'. All " +
            "filters are optional and an empty filter matches everything. Use this to locate a node by type when " +
            "its exact NodeName is unknown, then pass the returned name and world to get_node_properties.",
            returnDescription: "{count:int,nodes:[{name,type,nodeId,world}],error:string - present on failure}")]
        public static string FindSceneNodes(
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the runtime type full name. Empty matches any type")] string typeFilter = "",
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of NodeName. Empty matches any name")] string nameFilter = "",
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the world source such as 'SceneEditor:'")] string worldFilter = "")
        {
            LogToolCall("find_scene_nodes",
                $"typeFilter={typeFilter}, nameFilter={nameFilter}, worldFilter={worldFilter}");

            string result = null;
            var ok = TtMainThreadDispatcher.Invoke(() =>
            {
                var roots = new List<KeyValuePair<string, GamePlay.Scene.TtNode>>();
                GatherWorldRoots(roots);
                var worldText = (worldFilter ?? "").Trim();
                var typeText = (typeFilter ?? "").Trim();
                var nameText = (nameFilter ?? "").Trim();

                var nodes = new List<object>();
                for (int i = 0; i < roots.Count; ++i)
                {
                    var pair = roots[i];
                    if (worldText.Length > 0 &&
                        pair.Key.IndexOf(worldText, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    CollectNodesByTypeAndName(pair.Value, pair.Key, typeText, nameText, nodes);
                }

                result = JsonSerializer.Serialize(new
                {
                    count = nodes.Count,
                    nodes,
                }, NodePropertyJsonOptions);
            });

            if (ok == false)
                return FailJson("timed out waiting for the engine main thread");
            return result;
        }

        [Bricks.AIGC.TtMCPTool("regen_volumetric_cloud_noise",
            "Regenerates the 3D noise volume and weather map textures of exactly one volumetric cloud scene node " +
            "after its NoiseGen settings were changed with set_node_properties. Changing NoiseGen fields only " +
            "updates CPU-side settings; the cloud keeps rendering with the previously baked textures until they are " +
            "regenerated, so parameters such as Frequency or Seed appear to have no effect until this tool is " +
            "called. The node is located by NodeName exactly like get_node_properties and must be a " +
            "TtVolumetricCloudSceneNode. This runs on the engine main thread and can take a few seconds.",
            returnDescription: "{regenerated:boolean,node:{name,type,nodeId,world},error:string - present on " +
            "failure,candidates:[{name,type,nodeId,world}]}")]
        public static string RegenVolumetricCloudNoise(
            [Bricks.AIGC.TtMCPParameter("Exact NodeName to find unless exactMatch is false")] string nodeName,
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the world source, for example 'SceneEditor:'")] string worldFilter = "",
            [Bricks.AIGC.TtMCPParameter("True for exact NodeName matching; false for substring matching")] bool exactMatch = true)
        {
            LogToolCall("regen_volumetric_cloud_noise",
                $"nodeName={nodeName}, worldFilter={worldFilter}, exactMatch={exactMatch}");

            if (string.IsNullOrWhiteSpace(nodeName))
                return FailJson("nodeName is empty");

            string result = null;
            try
            {
                // 噪声重生成要新建 3D 纹理 + 天气图, 比普通属性读写慢, 给足超时(60s)。
                var ok = TtMainThreadDispatcher.Invoke(() =>
                {
                    var matches = FindNodePropertyMatches(nodeName.Trim(), worldFilter, exactMatch);
                    if (matches.Count != 1)
                    {
                        result = BuildNodeMatchError(nodeName, matches);
                        return;
                    }

                    var match = matches[0];
                    var cloud = match.Node as Bricks.FX.Weather.TtVolumetricCloudSceneNode;
                    if (cloud == null)
                    {
                        result = FailJson($"node '{match.Node.NodeName}' is {match.Node.GetType().FullName}, not a TtVolumetricCloudSceneNode");
                        return;
                    }
                    if (cloud.NoiseGen == null)
                    {
                        result = FailJson($"node '{match.Node.NodeName}' has no NoiseGen");
                        return;
                    }

                    // set_node_properties 只改了 NoiseGen 的 CPU 端字段, 烘焙纹理还是旧的;
                    // 这里同步重建, 让 Frequency/Seed 等改动真正体现到渲染上。
                    // ReGenRenderResources 返回非泛型 TtTask(void), 只有 WaitCompleted, 没有 GetResultUntilCompleted。
                    cloud.NoiseGen.ReGenRenderResources().WaitCompleted();

                    result = JsonSerializer.Serialize(new
                    {
                        regenerated = true,
                        node = DescribeNodePropertyMatch(match),
                    }, NodePropertyJsonOptions);
                }, 60000);

                if (ok == false)
                    return FailJson("timed out waiting for the engine main thread");
                return result;
            }
            catch (Exception ex)
            {
                return FailJson($"regenerating volumetric cloud noise failed: {UnwrapException(ex).Message}");
            }
        }

        [Bricks.AIGC.TtMCPTool("delete_scene_node",
            "Deletes exactly one scene node from a currently open scene editor, equivalent to the outliner's " +
            "Delete action. The deletion is recorded in the scene editor's undo history but the scene is not saved " +
            "automatically. Deleting a node that still has children is refused unless includeChildren is true, so " +
            "subtree removal is never accidental. assetFilter selects the editor when more than one scene is open.",
            returnDescription: "{deleted:boolean,node:{name,type,nodeId,world},removedDescendants:number," +
            "persisted:boolean,error:string - present on failure,candidates:[{name,type,nodeId,world}]}")]
        public static string DeleteSceneNode(
            [Bricks.AIGC.TtMCPParameter("Exact NodeName to delete unless exactMatch is false")] string nodeName,
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the open scene asset name")] string assetFilter = "",
            [Bricks.AIGC.TtMCPParameter("True for exact NodeName matching; false for substring matching")] bool exactMatch = true,
            [Bricks.AIGC.TtMCPParameter("Allow deleting a node that still has child nodes")] bool includeChildren = false)
        {
            LogToolCall("delete_scene_node",
                $"nodeName={nodeName}, assetFilter={assetFilter}, exactMatch={exactMatch}, includeChildren={includeChildren}");

            if (string.IsNullOrWhiteSpace(nodeName))
                return FailJson("nodeName is empty");

            string result = null;
            try
            {
                var ok = TtMainThreadDispatcher.Invoke(() =>
                {
                    if (FindSingleOpenSceneEditor(assetFilter, out var editor, out var editorError) == false)
                    {
                        result = editorError;
                        return;
                    }

                    var matches = new List<FNodePropertyMatch>();
                    CollectNodePropertyMatches(editor.Scene, editor.AssetName.ToString(), nodeName.Trim(), exactMatch, matches);
                    if (matches.Count != 1)
                    {
                        result = BuildNodeMatchError(nodeName, matches);
                        return;
                    }

                    var node = matches[0].Node;
                    if (ReferenceEquals(node, editor.Scene))
                    {
                        result = FailJson("the scene root node cannot be deleted");
                        return;
                    }

                    var descendants = CountDescendantNodes(node);
                    if (descendants > 0 && includeChildren == false)
                    {
                        result = FailJson($"node '{node.NodeName}' has {descendants} descendant node(s); pass includeChildren=true to delete the whole subtree");
                        return;
                    }

                    var description = DescribeNodePropertyMatch(matches[0]);
                    Editor.Forms.TtSceneEditor.DeleteNodeWithHistory(editor.EditorHistory, node);
                    result = JsonSerializer.Serialize(new
                    {
                        deleted = true,
                        node = description,
                        removedDescendants = descendants,
                        persisted = false,
                    }, NodePropertyJsonOptions);
                });

                if (ok == false)
                    return FailJson("timed out waiting for the engine main thread");
                return result;
            }
            catch (Exception ex)
            {
                return FailJson($"deleting scene node failed: {UnwrapException(ex).Message}");
            }
        }

        [Bricks.AIGC.TtMCPTool("duplicate_scene_node",
            "Clones one scene node (with its subtree) inside a currently open scene editor, keeps the clone under the " +
            "same parent, assigns it a unique NodeName, and records the operation in undo history. The clone's local " +
            "placement can be shifted by offsetX/offsetY/offsetZ. When newName is provided it must not collide with " +
            "an existing node name in the scene; when empty a _Copy suffix is derived. Not saved automatically.",
            returnDescription: "{duplicated:boolean,source:{name,type,nodeId,world},clone:{name,type,nodeId,world}," +
            "persisted:boolean,error:string - present on failure,candidates:[{name,type,nodeId,world}]}")]
        public static string DuplicateSceneNode(
            [Bricks.AIGC.TtMCPParameter("Exact NodeName of the source node unless exactMatch is false")] string nodeName,
            [Bricks.AIGC.TtMCPParameter("Unique NodeName for the clone; empty derives one from the source name")] string newName = "",
            [Bricks.AIGC.TtMCPParameter("Local placement X offset applied to the clone")] double offsetX = 0,
            [Bricks.AIGC.TtMCPParameter("Local placement Y offset applied to the clone")] double offsetY = 0,
            [Bricks.AIGC.TtMCPParameter("Local placement Z offset applied to the clone")] double offsetZ = 0,
            [Bricks.AIGC.TtMCPParameter("Case-insensitive substring of the open scene asset name")] string assetFilter = "",
            [Bricks.AIGC.TtMCPParameter("True for exact NodeName matching; false for substring matching")] bool exactMatch = true)
        {
            LogToolCall("duplicate_scene_node",
                $"nodeName={nodeName}, newName={newName}, offset=({offsetX},{offsetY},{offsetZ}), assetFilter={assetFilter}, exactMatch={exactMatch}");

            if (string.IsNullOrWhiteSpace(nodeName))
                return FailJson("nodeName is empty");

            string result = null;
            try
            {
                var ok = TtMainThreadDispatcher.Invoke(() =>
                {
                    if (FindSingleOpenSceneEditor(assetFilter, out var editor, out var editorError) == false)
                    {
                        result = editorError;
                        return;
                    }

                    var matches = new List<FNodePropertyMatch>();
                    CollectNodePropertyMatches(editor.Scene, editor.AssetName.ToString(), nodeName.Trim(), exactMatch, matches);
                    if (matches.Count != 1)
                    {
                        result = BuildNodeMatchError(nodeName, matches);
                        return;
                    }

                    var source = matches[0].Node;
                    if (ReferenceEquals(source, editor.Scene))
                    {
                        result = FailJson("the scene root node cannot be duplicated");
                        return;
                    }

                    var world = editor.PreviewViewport?.World;
                    if (world == null)
                    {
                        result = FailJson("scene editor preview world is not ready");
                        return;
                    }

                    var requestedName = (newName ?? "").Trim();
                    var finalName = requestedName;
                    if (finalName.Length == 0)
                    {
                        finalName = MakeUniqueCloneNodeName(editor.Scene, source.NodeName);
                    }
                    else if (IsNodeNameTaken(editor.Scene, finalName))
                    {
                        result = FailJson($"nodeName '{finalName}' already exists in scene '{editor.AssetName}'");
                        return;
                    }

                    var cloneTask = source.CloneNode(world, null);
                    var clone = cloneTask.GetResultUntilCompleted();
                    if (clone == null)
                    {
                        result = FailJson($"failed to clone node '{source.NodeName}'");
                        return;
                    }

                    clone.Parent = source.Parent ?? editor.Scene;
                    clone.NodeName = finalName;
                    // CloneNode only copies data, so the hitproxy setter never ran; self-assign to map a fresh proxy id.
                    clone.HitproxyType = clone.HitproxyType;
                    if (offsetX != 0 || offsetY != 0 || offsetZ != 0)
                    {
                        var placement = clone.Placement;
                        if (placement != null)
                        {
                            placement.Position = placement.Position + new DVector3(offsetX, offsetY, offsetZ);
                        }
                    }

                    Editor.Forms.TtSceneEditor.PushNodeCreateCommand(editor.EditorHistory, clone, "Duplicate Node");
                    result = JsonSerializer.Serialize(new
                    {
                        duplicated = true,
                        source = DescribeNodePropertyMatch(matches[0]),
                        clone = new
                        {
                            name = clone.NodeName,
                            type = clone.GetType().FullName,
                            nodeId = clone.NodeId.ToString(),
                            world = $"SceneEditor:{editor.AssetName}",
                        },
                        persisted = false,
                    }, NodePropertyJsonOptions);
                });

                if (ok == false)
                    return FailJson("timed out waiting for the engine main thread");
                return result;
            }
            catch (Exception ex)
            {
                return FailJson($"duplicating scene node failed: {UnwrapException(ex).Message}");
            }
        }

        /// <summary>
        /// 定位唯一打开的场景编辑器。assetFilter 为空时仅允许刚好一个场景编辑器存在，
        /// 多个时返回带 candidates 的错误 JSON（与 add_scene_node/save_open_scene 同一语义）。
        /// </summary>
        private static bool FindSingleOpenSceneEditor(string assetFilter, out Editor.Forms.TtSceneEditor editor, out string errorJson)
        {
            editor = null;
            errorJson = null;
            var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
            if (mainEditor == null)
            {
                errorJson = FailJson("main editor is not available");
                return false;
            }

            var filter = (assetFilter ?? "").Trim();
            var editors = new List<Editor.Forms.TtSceneEditor>();
            var candidates = new List<string>();
            foreach (var opened in mainEditor.AssetEditorManager.OpenedEditors)
            {
                var sceneEditor = opened as Editor.Forms.TtSceneEditor;
                if (sceneEditor == null || sceneEditor.Scene == null || sceneEditor.AssetName == null)
                    continue;
                var asset = sceneEditor.AssetName.ToString();
                if (filter.Length > 0 && asset.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                editors.Add(sceneEditor);
                candidates.Add(asset);
            }

            if (editors.Count != 1)
            {
                var error = editors.Count == 0
                    ? $"no open scene matches '{assetFilter}'"
                    : $"assetFilter matched {editors.Count} open scenes; make it more specific";
                errorJson = JsonSerializer.Serialize(new { error, candidates });
                return false;
            }
            editor = editors[0];
            return true;
        }

        private static int CountDescendantNodes(GamePlay.Scene.TtNode node)
        {
            if (node == null)
                return 0;
            var count = 0;
            for (int i = 0; i < node.Children.Count; ++i)
            {
                count += 1 + CountDescendantNodes(node.Children[i]);
            }
            return count;
        }

        private static bool IsNodeNameTaken(GamePlay.Scene.TtNode root, string nodeName)
        {
            if (root == null)
                return false;
            if (string.Equals(root.NodeName, nodeName, StringComparison.OrdinalIgnoreCase))
                return true;
            for (int i = 0; i < root.Children.Count; ++i)
            {
                if (IsNodeNameTaken(root.Children[i], nodeName))
                    return true;
            }
            return false;
        }

        private static string MakeUniqueCloneNodeName(GamePlay.Scene.TtNode root, string sourceName)
        {
            var baseName = string.IsNullOrWhiteSpace(sourceName) ? "Node" : sourceName;
            var candidate = baseName + "_Copy";
            var suffix = 1;
            while (IsNodeNameTaken(root, candidate))
            {
                candidate = baseName + "_Copy" + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            return candidate;
        }

        private static void CollectNodesByTypeAndName(GamePlay.Scene.TtNode node, string world,
            string typeFilter, string nameFilter, List<object> result)
        {
            if (node == null)
                return;

            var typeName = node.GetType().FullName ?? "";
            var nodeName = node.NodeName ?? "";
            var typeMatched = typeFilter.Length == 0 ||
                typeName.IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) >= 0;
            var nameMatched = nameFilter.Length == 0 ||
                nodeName.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0;
            if (typeMatched && nameMatched)
            {
                result.Add(new
                {
                    name = node.NodeName,
                    type = typeName,
                    nodeId = node.NodeId.ToString(),
                    world,
                });
            }

            for (int i = 0; i < node.Children.Count; ++i)
                CollectNodesByTypeAndName(node.Children[i], world, typeFilter, nameFilter, result);
        }

        private static List<FNodePropertyMatch> FindNodePropertyMatches(string nodeName, string worldFilter, bool exactMatch)
        {
            var result = new List<FNodePropertyMatch>();
            var roots = new List<KeyValuePair<string, GamePlay.Scene.TtNode>>();
            GatherWorldRoots(roots);
            var worldText = (worldFilter ?? "").Trim();
            for (int i = 0; i < roots.Count; ++i)
            {
                var pair = roots[i];
                if (worldText.Length > 0 &&
                    pair.Key.IndexOf(worldText, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                CollectNodePropertyMatches(pair.Value, pair.Key, nodeName, exactMatch, result);
            }
            return result;
        }

        private static void CollectNodePropertyMatches(GamePlay.Scene.TtNode node, string world, string nodeName,
            bool exactMatch, List<FNodePropertyMatch> result)
        {
            if (node == null)
                return;

            var currentName = node.NodeName ?? "";
            var matched = exactMatch
                ? string.Equals(currentName, nodeName, StringComparison.OrdinalIgnoreCase)
                : currentName.IndexOf(nodeName, StringComparison.OrdinalIgnoreCase) >= 0;
            if (matched)
                result.Add(new FNodePropertyMatch { World = world, Node = node });

            for (int i = 0; i < node.Children.Count; ++i)
                CollectNodePropertyMatches(node.Children[i], world, nodeName, exactMatch, result);
        }

        private static object DescribeNodePropertyMatch(FNodePropertyMatch match)
        {
            return new
            {
                name = match.Node.NodeName,
                type = match.Node.GetType().FullName,
                nodeId = match.Node.NodeId.ToString(),
                world = match.World,
            };
        }

        private static string BuildNodeMatchError(string nodeName, List<FNodePropertyMatch> matches)
        {
            var candidates = new List<object>();
            for (int i = 0; i < matches.Count; ++i)
                candidates.Add(DescribeNodePropertyMatch(matches[i]));
            var error = matches.Count == 0
                ? $"node '{nodeName}' was not found in any matching open world"
                : $"node '{nodeName}' matched {matches.Count} nodes; use an exact name or worldFilter";
            return JsonSerializer.Serialize(new { error, candidates }, NodePropertyJsonOptions);
        }

        private static List<string> SplitPropertyPaths(string propertyPaths)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(propertyPaths))
                return result;
            var paths = propertyPaths.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < paths.Length; ++i)
            {
                if (paths[i].Length > 0)
                    result.Add(paths[i]);
            }
            return result;
        }

        private static List<object> DescribePublicMembers(object target)
        {
            var result = new List<object>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            var properties = target.GetType().GetProperties(flags);
            for (int i = 0; i < properties.Length; ++i)
            {
                var property = properties[i];
                if (property.GetIndexParameters().Length != 0)
                    continue;
                result.Add(new
                {
                    name = property.Name,
                    type = FriendlyTypeName(property.PropertyType),
                    canRead = property.GetGetMethod(false) != null,
                    canWrite = property.GetSetMethod(false) != null,
                });
            }
            var fields = target.GetType().GetFields(flags);
            for (int i = 0; i < fields.Length; ++i)
            {
                var field = fields[i];
                result.Add(new
                {
                    name = field.Name,
                    type = FriendlyTypeName(field.FieldType),
                    canRead = true,
                    canWrite = field.IsInitOnly == false && field.IsLiteral == false,
                });
            }
            return result;
        }

        private static bool TryResolvePropertyPath(object root, string path, out List<FPropertyStep> steps,
            out string error)
        {
            steps = new List<FPropertyStep>();
            error = null;
            if (root == null)
            {
                error = "root object is null";
                return false;
            }
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "property path is empty";
                return false;
            }

            object owner = root;
            var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < segments.Length; ++i)
            {
                if (owner == null)
                {
                    error = $"'{string.Join('.', segments, 0, i)}' is null";
                    return false;
                }

                var member = FindPublicMember(owner.GetType(), segments[i]);
                if (member == null)
                {
                    error = $"member '{segments[i]}' was not found on {owner.GetType().FullName}";
                    return false;
                }

                try
                {
                    var value = GetMemberValue(owner, member);
                    var valueType = GetMemberValueType(member);
                    steps.Add(new FPropertyStep
                    {
                        Owner = owner,
                        Member = member,
                        Value = value,
                        ValueType = valueType,
                    });
                    owner = value;
                }
                catch (Exception ex)
                {
                    error = $"reading '{segments[i]}' failed: {UnwrapException(ex).Message}";
                    return false;
                }
            }
            return true;
        }

        private static MemberInfo FindPublicMember(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase;
            var property = type.GetProperty(name, flags);
            if (property != null && property.GetIndexParameters().Length == 0 && property.GetGetMethod(false) != null)
                return property;
            return type.GetField(name, flags);
        }

        private static object GetMemberValue(object owner, MemberInfo member)
        {
            if (member is PropertyInfo property)
                return property.GetValue(owner);
            return ((FieldInfo)member).GetValue(owner);
        }

        private static Type GetMemberValueType(MemberInfo member)
        {
            var type = member is PropertyInfo property ? property.PropertyType : ((FieldInfo)member).FieldType;
            return type.IsByRef ? type.GetElementType() : type;
        }

        private static bool CanWritePath(List<FPropertyStep> steps, out string error)
        {
            error = null;
            var leaf = steps[steps.Count - 1];
            if (CanWriteMember(leaf.Member) == false)
            {
                error = $"leaf member '{leaf.Member.Name}' is read-only";
                return false;
            }

            for (int i = steps.Count - 2; i >= 0; --i)
            {
                var step = steps[i];
                var memberType = step.Member is PropertyInfo property
                    ? property.PropertyType
                    : ((FieldInfo)step.Member).FieldType;
                if (memberType.IsByRef)
                {
                    error = $"intermediate member '{step.Member.Name}' returns by reference; use a writable owner path such as NodeData instead";
                    return false;
                }
                if (memberType.IsValueType && CanWriteMember(step.Member) == false)
                {
                    error = $"value-type member '{step.Member.Name}' is read-only and cannot be written back";
                    return false;
                }
            }
            return true;
        }

        private static bool CanWriteMember(MemberInfo member)
        {
            if (member is PropertyInfo property)
                return property.GetSetMethod(false) != null;
            var field = (FieldInfo)member;
            return field.IsInitOnly == false && field.IsLiteral == false;
        }

        private static void SetResolvedPropertyPath(List<FPropertyStep> steps, object value)
        {
            var leaf = steps[steps.Count - 1];
            SetMemberValue(leaf.Owner, leaf.Member, value);
            object changedOwner = leaf.Owner;

            for (int i = steps.Count - 2; i >= 0; --i)
            {
                var step = steps[i];
                var memberType = step.Member is PropertyInfo property
                    ? property.PropertyType
                    : ((FieldInfo)step.Member).FieldType;
                if (memberType.IsByRef)
                    throw new InvalidOperationException($"'{step.Member.Name}' returns by reference and cannot be written back safely");
                if (memberType.IsValueType == false)
                    break;
                SetMemberValue(step.Owner, step.Member, changedOwner);
                changedOwner = step.Owner;
            }
        }

        private static void SetMemberValue(object owner, MemberInfo member, object value)
        {
            if (member is PropertyInfo property)
                property.SetValue(owner, value);
            else
                ((FieldInfo)member).SetValue(owner, value);
        }

        private static RName ParseRNameValue(string text)
        {
            text = text.Trim();
            if (string.IsNullOrEmpty(text))
                return null;
            // 资产 XML/ameta 里的标准写法: "Game,path/asset.ext,guid"，guid 忽略，以 AssetMetaManager 为准
            var segs = text.Split(',');
            if (segs.Length >= 2 && Enum.TryParse<RName.ERNameType>(segs[0].Trim(), true, out var segType))
                return RName.GetRName(segs[1].Trim(), segType);
            // RName.ToString() 写法: "path/asset.ext:Game"
            var colon = text.LastIndexOf(':');
            if (colon > 0 && Enum.TryParse<RName.ERNameType>(text.Substring(colon + 1).Trim(), true, out var colonType))
                return RName.GetRName(text.Substring(0, colon), colonType);
            return RName.GetRName(text);
        }

        private static bool TryConvertJsonValue(JsonElement element, Type targetType, out object value,
            out string error)
        {
            value = null;
            error = null;
            var nullableType = Nullable.GetUnderlyingType(targetType);
            var actualType = nullableType ?? targetType;
            if (element.ValueKind == JsonValueKind.Null)
            {
                if (targetType.IsValueType && nullableType == null)
                {
                    error = $"null cannot be assigned to {FriendlyTypeName(targetType)}";
                    return false;
                }
                return true;
            }

            try
            {
                if (actualType == typeof(string))
                {
                    value = element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
                    return true;
                }
                if (actualType == typeof(RName))
                {
                    if (element.ValueKind != JsonValueKind.String)
                    {
                        error = $"value {element.GetRawText()} cannot be converted to RName: expected a string";
                        return false;
                    }
                    var rnameText = element.GetString();
                    value = string.IsNullOrWhiteSpace(rnameText) ? null : ParseRNameValue(rnameText);
                    return true;
                }
                if (actualType.IsEnum && element.ValueKind == JsonValueKind.String)
                {
                    value = Enum.Parse(actualType, element.GetString(), true);
                    return true;
                }
                if (element.ValueKind == JsonValueKind.String)
                {
                    var text = element.GetString();
                    var converter = TypeDescriptor.GetConverter(actualType);
                    if (converter != null && converter.CanConvertFrom(typeof(string)))
                    {
                        value = converter.ConvertFrom(null, CultureInfo.InvariantCulture, text);
                        return true;
                    }
                }

                value = JsonSerializer.Deserialize(element.GetRawText(), actualType, NodePropertyJsonOptions);
                return true;
            }
            catch (Exception ex)
            {
                error = $"value {element.GetRawText()} cannot be converted to {FriendlyTypeName(targetType)}: {UnwrapException(ex).Message}";
                return false;
            }
        }

        private static void RollbackPropertyWrites(GamePlay.Scene.TtNode node, List<FAppliedPropertyWrite> applied)
        {
            for (int i = applied.Count - 1; i >= 0; --i)
            {
                try
                {
                    if (TryResolvePropertyPath(node, applied[i].Path, out var steps, out _))
                        SetResolvedPropertyPath(steps, applied[i].OldValue);
                }
                catch
                {
                    Profiler.Log.WriteLine<Profiler.TtMCPGategory>(Profiler.ELogTag.Error,
                        $"Failed to roll back node property '{applied[i].Path}'");
                }
            }
        }

        private static int GetJsonPropertyCount(JsonElement element)
        {
            int count = 0;
            foreach (var _ in element.EnumerateObject())
                count++;
            return count;
        }

        /// <summary>
        /// 把任意反射值收敛成有界 JSON 数据。不能把引擎对象直接交给 JsonSerializer：
        /// 某些数学结构和资源类型暴露了递归计算属性，会让一次诊断请求卡死主线程。
        /// 值类型只展开 public field，引用类型仅输出 ToString。
        /// </summary>
        private static object MakeJsonSafeValue(object value, int depth = 0)
        {
            if (value == null)
                return null;

            var type = value.GetType();
            if (type.IsEnum)
                return value.ToString();
            if (type.IsPrimitive || value is decimal || value is string || value is DateTime || value is Guid)
                return value;
            if (depth >= 4)
                return value.ToString();

            if (type.IsValueType)
            {
                var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public);
                if (fields.Length == 0)
                    return value.ToString();

                var result = new Dictionary<string, object>();
                for (int i = 0; i < fields.Length; ++i)
                    result[fields[i].Name] = MakeJsonSafeValue(fields[i].GetValue(value), depth + 1);
                return result;
            }

            return value.ToString();
        }

        private static string FriendlyTypeName(Type type)
        {
            if (type == null)
                return "unknown";
            if (type.IsByRef)
                type = type.GetElementType();
            return type.FullName ?? type.Name;
        }

        private static Exception UnwrapException(Exception exception)
        {
            while (exception is TargetInvocationException && exception.InnerException != null)
                exception = exception.InnerException;
            return exception;
        }
    }
}
