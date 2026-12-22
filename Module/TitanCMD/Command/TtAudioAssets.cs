using System;
using System.Collections.Generic;
using System.IO;
using EngineNS;
using EngineNS.Audio;
using EngineNS.IO;

namespace ProjectCooker.Command
{
    /// <summary>
    /// AudioAssets 子命令: 把内容源目录里的 CC0 音效导入成引擎音频资产, 并生成配套的衰减与 Cue:
    ///   - tutorials/audio/attenuation/default_3d.soundattenuation  3D 距离衰减 (对数, 内半径 1, 衰减距离 20);
    ///   - tutorials/audio/wave/&lt;name&gt;.soundwave (+ .ameta)          每个 .ogg 一份, DefaultBus=UI, 引用 default_3d;
    ///   - tutorials/audio/cue/ui_click.soundcue (+ .ameta)          click_001..005 加权随机变体 + 音量/音高抖动。
    /// 可重复执行: 已存在的 ameta 复用原 AssetId, 内容与引用重新写盘; 结束后回读校验。
    /// 用法: TitanCMD.exe CookCfg=content/config/engineconfig_windows_cook.jscfg ExeCmd=AudioAssets
    ///        [Source=tutorials/audio/source/kenney_interface-sounds/]
    /// </summary>
    class TtAudioAssets : TtCookCommand
    {
        const string DefaultSource = "tutorials/audio/source/kenney_interface-sounds/";
        const string WaveDir = "tutorials/audio/wave/";
        const string CueAsset = "tutorials/audio/cue/ui_click.soundcue";
        const string AttenuationAsset = "tutorials/audio/attenuation/default_3d.soundattenuation";
        static readonly string[] ClickVariants = { "click_001", "click_002", "click_003", "click_004", "click_005" };

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            try
            {
                return Run(args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"AudioAssets: {ex}");
                return 1;
            }
        }

        int Run(string[] args)
        {
            var sourceRel = FindArgument(args, "Source=");
            if (string.IsNullOrEmpty(sourceRel))
                sourceRel = DefaultSource;
            sourceRel = sourceRel.Replace('\\', '/').TrimStart('/');
            if (sourceRel.EndsWith("/") == false)
                sourceRel += "/";

            var gameRoot = TtEngine.Instance.FileManager.GetRoot(EngineNS.IO.TtFileManager.ERootDir.Game);
            var sourceDir = Path.Combine(gameRoot, sourceRel);
            if (Directory.Exists(sourceDir) == false)
            {
                Console.Error.WriteLine($"AudioAssets: source dir not found: {sourceDir}");
                return 1;
            }
            var oggs = new List<string>(Directory.GetFiles(sourceDir, "*.ogg", SearchOption.TopDirectoryOnly));
            oggs.Sort(StringComparer.OrdinalIgnoreCase);
            if (oggs.Count == 0)
            {
                Console.Error.WriteLine($"AudioAssets: no .ogg in {sourceDir}");
                return 1;
            }

            // ---- 1. 3D 衰减资产 (先建, SoundWave 要引用它) ----
            var attRn = RName.GetRName(AttenuationAsset, RName.ERNameType.Game);
            var attenuation = new TtSoundAttenuation()
            {
                AssetName = attRn,
                Mode = EAudioAttenuationMode.Logarithmic,
                InnerRadius = 1.0f,
                FalloffDistance = 20.0f,
                Rolloff = 1.0f,
                MinGain = 0.0f,
            };
            EnsureMeta(attenuation, attRn, "3D sound attenuation: logarithmic, inner radius 1m, falloff 20m\n");
            attenuation.SaveAssetTo(attRn);
            Console.WriteLine($"AudioAssets: attenuation -> {attRn.Name}");

            // ---- 2. 每个 .ogg 解码成 .soundwave ----
            var waveNames = new Dictionary<string, RName>(StringComparer.OrdinalIgnoreCase);
            foreach (var ogg in oggs)
            {
                var pure = Path.GetFileNameWithoutExtension(ogg).ToLowerInvariant();
                var wave = TtSoundWave.ImportFromSource(ogg);
                if (wave == null)
                {
                    Console.Error.WriteLine($"AudioAssets: decode failed: {ogg}");
                    return 1;
                }
                wave.DefaultBus = EAudioBus.UI;
                wave.DefaultVolume = 1.0f;
                wave.DefaultPitch = 1.0f;
                wave.SourceFile = sourceRel + Path.GetFileName(ogg);
                wave.AttenuationName = attRn;

                var waveRn = RName.GetRName(WaveDir + pure + TtSoundWave.AssetExt, RName.ERNameType.Game);
                wave.AssetName = waveRn;
                EnsureMeta(wave, waveRn, $"Imported from {wave.SourceFile} (Kenney Interface Sounds, CC0)\n");
                wave.SaveAssetTo(waveRn);
                waveNames[pure] = waveRn;
                Console.WriteLine($"AudioAssets: wave {waveRn.Name} rate={wave.SampleRate} ch={wave.Channels} frames={wave.FrameCount} dur={wave.DurationSeconds:F3}s");
            }

            // ---- 3. Cue: click 变体加权随机 ----
            var cueRn = RName.GetRName(CueAsset, RName.ERNameType.Game);
            var cue = new TtSoundCue()
            {
                AssetName = cueRn,
                VolumeMultiplier = 1.0f,
                VolumeJitter = 0.1f,
                PitchMultiplier = 1.0f,
                PitchJitter = 0.05f,
            };
            foreach (var variantName in ClickVariants)
            {
                if (waveNames.TryGetValue(variantName, out var waveRn) == false)
                {
                    Console.Error.WriteLine($"AudioAssets: cue variant missing: {variantName}");
                    return 1;
                }
                cue.Variants.Add(new TtSoundCueVariant()
                {
                    Sound = waveRn,
                    Weight = 1.0f,
                    VolumeScale = 1.0f,
                    PitchScale = 1.0f,
                });
            }
            var cueMeta = EnsureMeta(cue, cueRn, "UI click cue: weighted random variants of Kenney Interface Sounds click_001..005\n");
            cueMeta.RefAssetRNames.Clear();
            foreach (var variant in cue.Variants)
                cueMeta.AddReferenceAsset(variant.Sound);
            cue.SaveAssetTo(cueRn);
            Console.WriteLine($"AudioAssets: cue -> {cueRn.Name} variants={cue.Variants.Count}");

            // ---- 4. 回读校验 ----
            int failed = 0;
            foreach (var kv in waveNames)
            {
                var rn = kv.Value;
                var loaded = TtSoundWave.LoadFromFile(rn.Address);
                bool ok = loaded != null && loaded.FrameCount > 0 && loaded.Channels > 0 && loaded.SampleRate > 0
                          && loaded.DefaultBus == EAudioBus.UI && loaded.AttenuationName != null
                          && File.Exists(rn.Address + IAssetMeta.MetaExt);
                if (ok == false)
                {
                    failed++;
                    Console.Error.WriteLine($"AudioAssets: verify wave failed: {rn.Name}");
                }
            }

            bool okAtt;
            using (var xnd = TtXndHolder.LoadXnd(attRn.Address))
            {
                var loadedAtt = xnd != null ? TtSoundAttenuation.LoadXnd(xnd) : null;
                okAtt = loadedAtt != null
                        && loadedAtt.Mode == EAudioAttenuationMode.Logarithmic
                        && Math.Abs(loadedAtt.Evaluate(0.5f) - 1.0f) < 1e-4f
                        && Math.Abs(loadedAtt.Evaluate(100.0f)) < 1e-4f
                        && File.Exists(attRn.Address + IAssetMeta.MetaExt);
            }
            if (okAtt == false)
            {
                failed++;
                Console.Error.WriteLine($"AudioAssets: verify attenuation failed: {attRn.Name}");
            }

            bool okCue;
            using (var xnd = TtXndHolder.LoadXnd(cueRn.Address))
            {
                var loadedCue = xnd != null ? TtSoundCue.LoadXnd(xnd) : null;
                okCue = loadedCue != null && loadedCue.Variants != null && loadedCue.Variants.Count == ClickVariants.Length
                        && File.Exists(cueRn.Address + IAssetMeta.MetaExt);
                if (okCue)
                {
                    foreach (var variant in loadedCue.Variants)
                    {
                        if (variant == null || variant.Sound == null || File.Exists(variant.Sound.Address) == false)
                        {
                            okCue = false;
                            break;
                        }
                    }
                }
            }
            if (okCue == false)
            {
                failed++;
                Console.Error.WriteLine($"AudioAssets: verify cue failed: {cueRn.Name}");
            }

            if (failed > 0)
            {
                Console.Error.WriteLine($"AudioAssets: {failed} verification failure(s)");
                return 1;
            }
            Console.WriteLine($"AudioAssets: OK waves={waveNames.Count} cue={cueRn.Name} attenuation={attRn.Name}");
            return 0;
        }

        /// <summary>取或新建资产 ameta (注册进 AssetMetaManager), 并把类型/描述刷新到当前内容。</summary>
        static IAssetMeta EnsureMeta(IAsset asset, RName rn, string description)
        {
            var manager = TtEngine.Instance.AssetMetaManager;
            var ameta = manager.GetAssetMeta(rn);
            if (ameta == null)
            {
                ameta = asset.CreateAMeta();
                ameta.SetAssetName(rn);
                ameta.AssetId = IAssetMeta.AcquireAssetId(rn);
                TtFileManager.SureDirectory(rn.AbsParentPath);
                manager.RegAsset(ameta);
                rn.mAMeta = ameta;
            }
            ameta.TypeStr = EngineNS.Rtti.TtTypeDesc.TypeOf(asset.GetType()).TypeString;
            ameta.Description = description;
            return ameta;
        }
    }
}
