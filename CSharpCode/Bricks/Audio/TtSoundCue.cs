using System;
using System.Collections.Generic;
using System.ComponentModel;
using EngineNS.IO;
using EngineNS.Thread.Async;

namespace EngineNS.Audio
{
    [Rtti.Meta("")]
    public class TtSoundCueVariant : IO.BaseSerializer
    {
        [Rtti.Meta, Category("Variant")]
        [RName.PGRName(FilterExts = TtSoundWave.AssetExt)]
        public RName Sound { get; set; }
        [Rtti.Meta, Category("Variant")]
        public float Weight { get; set; } = 1.0f;
        [Rtti.Meta, Category("Variant")]
        public float VolumeScale { get; set; } = 1.0f;
        [Rtti.Meta, Category("Variant")]
        public float PitchScale { get; set; } = 1.0f;
    }

    [Rtti.Meta("")]
    public class TtSoundCueAMeta : IO.IAssetMeta
    {
        public override string TypeExt
        {
            get => TtSoundCue.AssetExt;
        }
        public override bool CanRefAssetType(IO.IAssetMeta ameta)
        {
            return true;
        }
        public override string GetAssetTypeName()
        {
            return TtSoundCue.AssetTypeName;
        }
        public override async TtTask<IAsset> GetAsset(params object[] args)
        {
            return await TtEngine.Instance.AudioModule.SoundCueManager.GetSoundCue(GetAssetName());
        }
        public override async TtTask<IAsset> CreateAsset(params object[] args)
        {
            return await TtEngine.Instance.AudioModule.SoundCueManager.CreateSoundCue(GetAssetName());
        }
    }

    /// <summary>
    /// 声音触发模板 (.soundcue): 从一组带权重的 SoundWave 变体里随机挑一个, 附带音量/音高抖动。
    /// 表现层只认识 cue 的名字, 具体播哪个采样由这里决定。
    /// </summary>
    [Rtti.Meta("")]
    [TtSoundCue.CueCreate]
    [IO.AssetCreateMenu(MenuName = "Audio/SoundCue")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public partial class TtSoundCue : IO.BaseSerializer, IO.IAsset
    {
        public const string AssetExt = ".soundcue";
        public const string AssetTypeName = "SoundCue";

        public string TypeExt { get => AssetExt; }

        [Rtti.Meta("")]
        [Browsable(false)]
        public RName AssetName { get; set; }

        [Rtti.Meta, Browsable(false)]
        public List<TtSoundCueVariant> Variants { get; set; } = new List<TtSoundCueVariant>();

        [Rtti.Meta, Category("Cue")]
        public float VolumeMultiplier { get; set; } = 1.0f;
        /// <summary>音量抖动幅度 (±比例)</summary>
        [Rtti.Meta, Category("Cue")]
        public float VolumeJitter { get; set; } = 0.0f;
        [Rtti.Meta, Category("Cue")]
        public float PitchMultiplier { get; set; } = 1.0f;
        /// <summary>音高抖动幅度 (±比例)</summary>
        [Rtti.Meta, Category("Cue")]
        public float PitchJitter { get; set; } = 0.0f;

        /// <summary>按权重随机选一个变体, 没有任何有效变体时返回 null</summary>
        public TtSoundCueVariant PickVariant(Random rng)
        {
            if (Variants == null || Variants.Count == 0)
                return null;
            float total = 0.0f;
            for (int i = 0; i < Variants.Count; ++i)
            {
                var v = Variants[i];
                if (v != null && v.Sound != null && v.Weight > 0f)
                    total += v.Weight;
            }
            if (total <= 0f)
                return null;
            if (rng == null)
                rng = new Random();
            var pick = (float)(rng.NextDouble() * total);
            float acc = 0.0f;
            TtSoundCueVariant last = null;
            for (int i = 0; i < Variants.Count; ++i)
            {
                var v = Variants[i];
                if (v == null || v.Sound == null || v.Weight <= 0f)
                    continue;
                last = v;
                acc += v.Weight;
                if (pick < acc)
                    return v;
            }
            return last;
        }

        public IAssetMeta CreateAMeta()
        {
            return new TtSoundCueAMeta();
        }
        public IAssetMeta GetAMeta()
        {
            return TtEngine.Instance?.AssetMetaManager?.GetAssetMeta(AssetName);
        }
        public void SaveAssetTo(RName name)
        {
            if (name == null)
                return;
            var typeStr = Rtti.TtTypeDesc.TypeOf(this.GetType()).TypeString;
            using (var xnd = new IO.TtXndHolder(typeStr, 0, 0))
            {
                using (var attr = xnd.NewAttribute("SoundCue", 0, 0))
                {
                    using (var ar = attr.GetWriter(512))
                    {
                        ar.Write(this);
                    }
                    xnd.RootNode.AddAttribute(attr);
                }
                xnd.SaveXnd(name.Address);
            }
            TtEngine.Instance?.SourceControlModule?.AddFile(name.Address, true);
            var ameta = name.AMeta;
            if (ameta != null)
            {
                ameta.ClearAssetFiles();
                ameta.AddAssetFile(name.Address);
                ameta.SaveAMeta(this);
            }
        }
        public static TtSoundCue LoadXnd(IO.TtXndHolder holder)
        {
            unsafe
            {
                IO.ISerializer result = null;
                var attr = holder.RootNode.TryGetAttribute("SoundCue");
                if ((IntPtr)attr.CppPointer != IntPtr.Zero)
                {
                    using (var ar = attr.GetReader(null))
                    {
                        ar.Read(out result, null);
                    }
                }
                return result as TtSoundCue;
            }
        }

        public class CueCreateAttribute : IO.CommonCreateAttribute
        {
            public override async Thread.Async.TtTask DoCreate(RName dir, Rtti.TtTypeDesc type, string ext)
            {
                ExtName = ext;
                mName = null;
                mDir = dir;
                TypeSlt.BaseType = type;
                TypeSlt.SelectedType = type;
                PGAssetInitTask = PGAsset.Initialize();
                mAsset = Rtti.TtTypeDescManager.CreateInstance(TypeSlt.SelectedType) as IO.IAsset;
                PGAsset.Target = mAsset;
            }
        }
    }

    public class TtSoundCueManager
    {
        Dictionary<RName, TtSoundCue> mAssets = new Dictionary<RName, TtSoundCue>();

        public async TtTask<TtSoundCue> GetSoundCue(RName name)
        {
            if (name == null)
                return null;
            TtSoundCue result;
            if (mAssets.TryGetValue(name, out result))
                return result;
            result = await CreateSoundCue(name);
            if (result != null)
                mAssets[name] = result;
            return result;
        }
        public TtSoundCue GetSoundCueSync(RName name)
        {
            if (name == null)
                return null;
            TtSoundCue result;
            if (mAssets.TryGetValue(name, out result))
                return result;
            result = LoadFromDisk(name);
            if (result != null)
                mAssets[name] = result;
            return result;
        }
        public async TtTask<TtSoundCue> CreateSoundCue(RName name)
        {
            if (name == null)
                return null;
            return await TtEngine.Instance.EventPoster.Post((state) =>
            {
                return LoadFromDisk(name);
            }, Thread.Async.EAsyncTarget.AsyncIO);
        }
        static TtSoundCue LoadFromDisk(RName name)
        {
            using (var xnd = IO.TtXndHolder.LoadXnd(name.Address))
            {
                if (xnd == null)
                    return null;
                var asset = TtSoundCue.LoadXnd(xnd);
                if (asset != null)
                    asset.AssetName = name;
                return asset;
            }
        }
        /// <summary>刷新运行时缓存: 仅当该资产已缓存时从磁盘重读一份替换, 编辑器保存后调用</summary>
        public bool ReloadSoundCue(RName name)
        {
            if (name == null || !mAssets.ContainsKey(name))
                return true;
            var fresh = LoadFromDisk(name);
            if (fresh == null)
                return false;
            mAssets[name] = fresh;
            return true;
        }
        public void Remove(RName name)
        {
            if (name != null)
                mAssets.Remove(name);
        }
        public void Clear()
        {
            mAssets.Clear();
        }
    }
}

namespace EngineNS
{
    namespace Audio
    {
        public partial class TtAudioModule
        {
            public TtSoundCueManager SoundCueManager { get; } = new TtSoundCueManager();
        }
    }
}
