using System;
using System.Collections.Generic;

namespace ProjectCooker.Command
{
    /// <summary>
    /// 把 cooked .dxt 按 tile 切进 cache/cookedassets/svtile/{AssetId:N}.svtile。
    /// 只转录已压缩好的 BC 块数据 (见 TtTextureCookManager.CookSvtile), 不重新压缩,
    /// 保证 .svtile 与 .dxt 像素逐字节一致。
    /// 用法: TitanCMD.exe CookCfg=... ExeCmd=svtile [Asset=utest/x.srv]
    ///          [Roots=content;enginecontent] [TileSize=128] [Border=4] [Force=1]
    /// </summary>
    class TtSvtile : TtCookCommand
    {
        public const string Param_Roots = "Roots=";
        public const string Param_TileSize = "TileSize=";
        public const string Param_Border = "Border=";
        /// <summary>忽略现有 .svtile 强制重建</summary>
        public const string Param_Force = "Force=";

        const string Tag_Cooked = "Cooked";
        const string Tag_Reuse = "Reuse";
        const string Tag_Failed = "Failed";
        const string Tag_Exception = "Exception";

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            var tileSize = (uint)FindIntArgument(args, Param_TileSize, (int)EngineNS.NxRHI.TtTextureCookManager.DefaultSvtileSize);
            var border = (uint)FindIntArgument(args, Param_Border, (int)EngineNS.NxRHI.TtTextureCookManager.DefaultSvtileBorder);
            var force = TtTextureToRawSource.IsSwitchOn(FindArgument(args, Param_Force));
            var single = FindArgument(args, Param_Asset);

            var targets = new List<(EngineNS.RName rn, string display)>();
            if (string.IsNullOrEmpty(single) == false)
            {
                var rn = TtTextureToRawSource.ResolveByPath(single);
                if (rn == null)
                {
                    Console.Error.WriteLine($"[svtile] asset not found: {single}");
                    return 1;
                }
                targets.Add((rn, single));
            }
            else
            {
                targets.AddRange(TtTextureToRawSource.CollectAll(FindArgument(args, Param_Roots)));
                if (targets.Count == 0)
                {
                    Console.Error.WriteLine("[svtile] no .srv found");
                    return 1;
                }
            }

            int produced = 0, reused = 0, failed = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var (rn, display) in targets)
            {
                try
                {
                    if (!force && EngineNS.NxRHI.TtTextureCookManager.IsSvtileValid(rn, tileSize, border))
                    {
                        reused++;
                        var reusedInfo = EngineNS.NxRHI.TtTextureCookManager.DescribeSvtile(rn);
                        Console.WriteLine($"[svtile] {Tag_Reuse,-16} {display}  ({reusedInfo})");
                        continue;
                    }
                    if (EngineNS.NxRHI.TtTextureCookManager.CookSvtile(rn, tileSize, border, out var message))
                    {
                        produced++;
                        Console.WriteLine($"[svtile] {Tag_Cooked,-16} {display}  ({message})");
                    }
                    else
                    {
                        failed++;
                        Console.WriteLine($"[svtile] {Tag_Failed,-16} {display}  ({message})");
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine($"[svtile] {Tag_Exception,-16} {display}  ({ex.Message})");
                }
            }

            Console.WriteLine($"[svtile] done: cooked={produced} reused={reused} failed={failed} " +
                              $"tile={tileSize}+{border}*2 in {sw.Elapsed.TotalSeconds:F0}s");
            return failed == 0 ? 0 : 1;
        }
    }
}
