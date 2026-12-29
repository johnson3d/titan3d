using System;
using System.Collections.Generic;

namespace ProjectCooker.Command
{
    /// <summary>
    /// 把 legacy 格式的 .srv (PngMips / DxtMips / HdrMips) 批量重写成新格式 (RawSource + Desc),
    /// 转换后立即按当前平台 cook 出 cache/cookedassets/texture 缓存。
    /// 已经是新格式的资产跳过; cube / 3D 无法表达成单张 RawSource, 只有 ExrMips (裸浮点像素、
    /// 转了会掉精度) 的资产保持 legacy —— 两者都跳过并报告。
    /// 判定与执行逻辑全部在引擎内 TtSrView.ConvertSrvToRawSource, 这里只做参数解析与目录扫描。
    /// 用法: TitanCMD.exe CookCfg=... ExeCmd=TextureToRawSource
    ///          [Asset=utest/x.srv] [Roots=content;enginecontent] [NoCook=1]
    /// </summary>
    class TtTextureToRawSource : TtCookCommand
    {
        public const string Param_Roots = "Roots=";
        public const string Param_NoCook = "NoCook=";
        /// <summary>只打印每个 .srv 的 Desc 摘要, 不转换也不 cook (用于核对法线/位深判定)</summary>
        public const string Param_DumpDesc = "DumpDesc=";

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            var noCook = IsSwitchOn(FindArgument(args, Param_NoCook));
            var dumpDesc = IsSwitchOn(FindArgument(args, Param_DumpDesc));
            var single = FindArgument(args, Param_Asset);

            var targets = new List<(EngineNS.RName rn, string display)>();
            if (string.IsNullOrEmpty(single) == false)
            {
                var rn = ResolveByPath(single);
                if (rn == null)
                {
                    Console.Error.WriteLine($"[srv] asset not found: {single}");
                    return 1;
                }
                targets.Add((rn, single));
            }
            else
            {
                targets.AddRange(CollectAll(FindArgument(args, Param_Roots)));
                if (targets.Count == 0)
                {
                    Console.Error.WriteLine("[srv] no .srv found");
                    return 1;
                }
            }

            int converted = 0, already = 0, skipped = 0, failed = 0;
            var formatStat = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var (rn, display) in targets)
            {
                try
                {
                    if (dumpDesc)
                    {
                        Console.WriteLine($"[srv] desc {display}  {EngineNS.NxRHI.TtTextureCookManager.DescribeSourceDesc(rn)}");
                        continue;
                    }
                    var result = EngineNS.NxRHI.TtSrView.ConvertSrvToRawSource(rn, noCook == false, out var message);
                    // 转完再读回 cooked 的 Desc: 确认产物真的存在且压缩格式符合预期, 而不是只看"没抛异常"
                    if (noCook == false)
                    {
                        var cookedInfo = EngineNS.NxRHI.TtTextureCookManager.DescribeCooked(rn);
                        if (cookedInfo == null)
                        {
                            if (string.IsNullOrEmpty(message) == false)
                                message += " | cooked missing";
                            else
                                message = "cooked missing";
                        }
                        else
                        {
                            var fmt = cookedInfo.Split(' ')[0];
                            formatStat.TryGetValue(fmt, out var n);
                            formatStat[fmt] = n + 1;
                            message = string.IsNullOrEmpty(message) ? cookedInfo : message + " | " + cookedInfo;
                        }
                    }
                    switch (result)
                    {
                        case EngineNS.NxRHI.TtSrView.ESrvRawSourceConvertResult.Converted:
                            converted++;
                            break;
                        case EngineNS.NxRHI.TtSrView.ESrvRawSourceConvertResult.AlreadyRawSource:
                            already++;
                            break;
                        case EngineNS.NxRHI.TtSrView.ESrvRawSourceConvertResult.Skipped:
                            skipped++;
                            break;
                        default:
                            failed++;
                            break;
                    }
                    var tag = result.ToString();
                    if (string.IsNullOrEmpty(message) == false)
                        Console.WriteLine($"[srv] {tag,-16} {display}  ({message})");
                    else
                        Console.WriteLine($"[srv] {tag,-16} {display}");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine($"[srv] Exception        {display}  ({ex.Message})");
                }
            }

            Console.WriteLine($"[srv] done: converted={converted} alreadyNew={already} skipped={skipped} failed={failed} in {sw.Elapsed.TotalSeconds:F0}s");
            if (formatStat.Count > 0)
            {
                foreach (var kv in formatStat)
                    Console.WriteLine($"[srv] cookedFormat {kv.Key} = {kv.Value}");
            }
            return failed == 0 ? 0 : 1;
        }

        /// <summary>
        /// 扫 Game / Engine 两个 root 下的全部 *.srv。
        /// 注意不能像 TtCookDriver 那样扫 *.srv.ameta: 迁移只需要主文件, 而且正是要覆盖那些没有 ameta 的资产。
        /// </summary>
        public static List<(EngineNS.RName, string)> CollectAll(string rootsArg)
        {
            var result = new List<(EngineNS.RName, string)>();

            if (string.IsNullOrEmpty(rootsArg) == false)
            {
                foreach (var root in rootsArg.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    CollectRoot(root, EngineNS.RName.ERNameType.Game, result);
                return result;
            }

            for (var t = EngineNS.IO.TtFileManager.ERootDir.Game; t <= EngineNS.IO.TtFileManager.ERootDir.Engine; t++)
            {
                var rnType = t == EngineNS.IO.TtFileManager.ERootDir.Engine
                    ? EngineNS.RName.ERNameType.Engine
                    : EngineNS.RName.ERNameType.Game;
                CollectRoot(EngineNS.TtEngine.Instance.FileManager.GetRoot(t), rnType, result);
            }
            return result;
        }

        static void CollectRoot(string root, EngineNS.RName.ERNameType rnType, List<(EngineNS.RName, string)> result)
        {
            if (string.IsNullOrEmpty(root) || System.IO.Directory.Exists(root) == false)
                return;

            var files = EngineNS.IO.TtFileManager.GetFiles(root, "*.srv", true);
            foreach (var file in files)
            {
                var rp = EngineNS.IO.TtFileManager.GetRelativePath(root, file);
                // 形如 a/b.srv.ameta 的元数据文件不是资产本体, GetFiles("*.srv") 不会命中, 这里只防一手
                if (rp.EndsWith(".ameta", StringComparison.OrdinalIgnoreCase))
                    continue;
                var rn = EngineNS.RName.GetRName(rp, rnType);
                if (rn == null)
                    continue;
                result.Add((rn, rp));
            }
        }

        /// <summary>把 "utest/x.srv" / "utest/x" / 绝对路径 统一解析成 Game 优先、Engine 次之的 RName</summary>
        public static EngineNS.RName ResolveByPath(string path)
        {
            path = path.Replace('\\', '/').TrimStart('/');
            if (System.IO.File.Exists(path))
            {
                for (var t = EngineNS.IO.TtFileManager.ERootDir.Game; t <= EngineNS.IO.TtFileManager.ERootDir.Engine; t++)
                {
                    var root = EngineNS.TtEngine.Instance.FileManager.GetRoot(t);
                    if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) == false)
                        continue;
                    var rp = EngineNS.IO.TtFileManager.GetRelativePath(root, path);
                    var rnType = t == EngineNS.IO.TtFileManager.ERootDir.Engine
                        ? EngineNS.RName.ERNameType.Engine
                        : EngineNS.RName.ERNameType.Game;
                    return EngineNS.RName.GetRName(rp, rnType);
                }
            }

            foreach (var candidate in new[] { path, path + ".srv" })
            {
                for (var t = EngineNS.IO.TtFileManager.ERootDir.Game; t <= EngineNS.IO.TtFileManager.ERootDir.Engine; t++)
                {
                    var rnType = t == EngineNS.IO.TtFileManager.ERootDir.Engine
                        ? EngineNS.RName.ERNameType.Engine
                        : EngineNS.RName.ERNameType.Game;
                    var rn = EngineNS.RName.GetRName(candidate, rnType);
                    if (rn != null && System.IO.File.Exists(rn.Address))
                        return rn;
                }
            }
            return null;
        }

        /// <summary>开关类参数: "1" / "true" / 空串(仅给了 key) 都算开</summary>
        public static bool IsSwitchOn(string value)
        {
            if (value == null)
                return false;
            if (value.Length == 0)
                return true;
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
