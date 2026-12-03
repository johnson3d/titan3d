using System;
using System.Collections.Generic;

namespace ProjectCooker.Command
{
    /// <summary>
    /// 只体检不干活: 打印 asset-type 表, 以及每个类型在 Game/Engine 两个 root 下扫到的资产数。
    /// 用来回答"编辑器里点了 Cook Textures 没反应, 是不是本机就没有可 cook 的资产"这类问题 ——
    /// 枚举走的是与 ExeCmd=Cook / 编辑器 Tools 菜单完全相同的
    /// <see cref="EngineNS.IO.TtCookDriver.CollectAssetPaths"/>, 三者认同一批资产。
    /// 用法: TitanCMD.exe CookCfg=... ExeCmd=CookAudit
    ///          [AssetType=Texture+Scene] [ShowAssets=1] [Blacklist=...]
    /// AssetType 缺省时体检全部已注册类型。
    /// </summary>
    class TCookAudit : TtCookCommand
    {
        /// <summary>1 = 逐个打印资产相对路径 (大仓库会很长, 默认只打数量)</summary>
        public const string Param_ShowAssets = "ShowAssets=";

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            var showAssets = IsSwitchOn(FindArgument(args, Param_ShowAssets));
            var driver = EngineNS.IO.TtCookDriver.Instance;
            // 与 ExeCmd=Cook 一致: 不传 Blacklist 时回落到 DynConfig 的 Blacklist 配置项,
            // 否则体检出来的数量会比真正 cook 的多, 反而误导。
            driver.LoadBlacklist(FindArgument(args, Param_Blacklist));

            var roots = new[] { EngineNS.IO.TtFileManager.ERootDir.Game, EngineNS.IO.TtFileManager.ERootDir.Engine };
            foreach (var t in roots)
            {
                var root = EngineNS.TtEngine.Instance.FileManager.GetRoot(t);
                Console.WriteLine($"[audit] root {t} = {(string.IsNullOrEmpty(root) ? "<unset>" : root)}");
            }

            var allTypes = driver.GetAssetTypeNames();
            var types = GetArguments(args, Param_Types) ?? allTypes.ToArray();
            Console.WriteLine($"[audit] {allTypes.Count} asset type(s) registered: {string.Join(", ", allTypes)}");

            int total = 0;
            int unknown = 0;
            foreach (var name in types)
            {
                if (string.IsNullOrEmpty(name))
                    continue;
                if (driver.TryGetAssetType(name, out var metaType) == false)
                {
                    Console.Error.WriteLine($"[audit] unknown asset type '{name}'");
                    unknown++;
                    continue;
                }
                var paths = driver.CollectAssetPaths(name, metaType);
                total += paths.Count;
                Console.WriteLine($"[audit] {name}: {paths.Count} asset(s)");
                if (showAssets == false)
                    continue;
                foreach (var i in paths)
                    Console.WriteLine($"[audit]   {i}");
            }

            Console.WriteLine($"[audit] total {total} asset(s) across {types.Length} type(s)");
            return unknown == 0 ? 0 : 1;
        }

        /// <summary>开关类参数: "1" / "true" / 空串(仅给了 key) 都算开</summary>
        static bool IsSwitchOn(string value)
        {
            if (value == null)
                return false;
            if (value.Length == 0)
                return true;
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
