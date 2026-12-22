using System;
using System.Collections.Generic;
using System.ComponentModel;
using EngineNS.IO;
using EngineNS.Thread.Async;

namespace EngineNS.Audio
{
    [Rtti.Meta("")]
    public class TtAudioAttenuationPoint : IO.BaseSerializer
    {
        [Rtti.Meta, Category("Curve")]
        public float Distance { get; set; } = 0.0f;
        [Rtti.Meta, Category("Curve")]
        public float Gain { get; set; } = 1.0f;
    }

    [Rtti.Meta("")]
    public class TtSoundAttenuationAMeta : IO.IAssetMeta
    {
        public override string TypeExt
        {
            get => TtSoundAttenuation.AssetExt;
        }
        public override bool CanRefAssetType(IO.IAssetMeta ameta)
        {
            return true;
        }
        public override string GetAssetTypeName()
        {
            return TtSoundAttenuation.AssetTypeName;
        }
        public override async TtTask<IAsset> GetAsset(params object[] args)
        {
            return await TtEngine.Instance.AudioModule.AttenuationManager.GetSoundAttenuation(GetAssetName());
        }
        public override async TtTask<IAsset> CreateAsset(params object[] args)
        {
            return await TtEngine.Instance.AudioModule.AttenuationManager.CreateSoundAttenuation(GetAssetName());
        }
    }

    /// <summary>
    /// 3D 声音距离衰减配置资产 (.soundattenuation)。
    /// Points 非空时使用点曲线 (距离-增益折线插值); 为空时用 Mode/InnerRadius/FalloffDistance/Rolloff
    /// 的解析曲线。两者最终都归一为 Evaluate(distance) -> gain。
    /// 这里不依赖任何引擎运行时状态, 混音线程直接用拷贝进去的参数求值。
    /// </summary>
    [Rtti.Meta("")]
    [TtSoundAttenuation.AttenuationCreate]
    [IO.AssetCreateMenu(MenuName = "Audio/SoundAttenuation")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public partial class TtSoundAttenuation : IO.BaseSerializer, IO.IAsset
    {
        public const string AssetExt = ".soundattenuation";
        public const string AssetTypeName = "SoundAttenuation";

        public string TypeExt { get => AssetExt; }

        [Rtti.Meta("")]
        [Browsable(false)]
        public RName AssetName { get; set; }

        [Rtti.Meta, Category("Attenuation")]
        public EAudioAttenuationMode Mode { get; set; } = EAudioAttenuationMode.Logarithmic;
        /// <summary>内半径: 距离不超过它的听者听到满音量</summary>
        [Rtti.Meta, Category("Attenuation")]
        public float InnerRadius { get; set; } = 1.0f;
        /// <summary>外半径 = InnerRadius + FalloffDistance, 超出后只剩 MinGain</summary>
        [Rtti.Meta, Category("Attenuation")]
        public float FalloffDistance { get; set; } = 20.0f;
        [Rtti.Meta, Category("Attenuation")]
        public float Rolloff { get; set; } = 1.0f;
        [Rtti.Meta, Category("Attenuation")]
        public float MinGain { get; set; } = 0.0f;

        [Rtti.Meta, Browsable(false)]
        public List<TtAudioAttenuationPoint> Points { get; set; } = new List<TtAudioAttenuationPoint>();

        /// <summary>距离 -> 增益 [MinGain, 1]</summary>
        public float Evaluate(float distance)
        {
            if (distance <= 0f)
                distance = 0f;
            if (Points != null && Points.Count > 0)
                return EvaluatePoints(Points, distance, MinGain);
            return EvaluateParametric(Mode, InnerRadius, FalloffDistance, Rolloff, MinGain, distance);
        }

        /// <summary>把当前曲线采样成等距增益表, 供混音器/编辑器缓存使用</summary>
        public void SampleCurve(float maxDistance, int sampleCount, float[] outGains)
        {
            if (outGains == null || sampleCount <= 0)
                return;
            var n = Math.Min(sampleCount, outGains.Length);
            for (int i = 0; i < n; ++i)
            {
                var d = maxDistance * i / Math.Max(1, n - 1);
                outGains[i] = Evaluate(d);
            }
        }

        public static float EvaluateParametric(EAudioAttenuationMode mode, float innerRadius, float falloffDistance, float rolloff, float minGain, float distance)
        {
            if (distance < 0f)
                distance = 0f;
            if (innerRadius < 0f)
                innerRadius = 0f;
            if (falloffDistance < 0f)
                falloffDistance = 0f;
            if (minGain < 0f)
                minGain = 0f;
            if (minGain > 1f)
                minGain = 1f;

            if (distance <= innerRadius)
                return 1.0f;

            var outer = innerRadius + falloffDistance;
            if (outer <= innerRadius + 1e-5f)
                return minGain;

            var x = (distance - innerRadius) / (outer - innerRadius);
            if (x >= 1.0f)
                return minGain;
            if (x < 0f)
                x = 0f;

            float gain;
            switch (mode)
            {
                case EAudioAttenuationMode.Linear:
                    gain = 1.0f - x;
                    break;
                case EAudioAttenuationMode.Logarithmic:
                    {
                        if (rolloff <= 1e-4f)
                        {
                            gain = 1.0f - x;
                        }
                        else
                        {
                            gain = 1.0f - (float)Math.Log(1.0 + rolloff * x) / (float)Math.Log(1.0 + rolloff);
                        }
                        break;
                    }
                case EAudioAttenuationMode.Inverse:
                    {
                        // 反比曲线在远端收敛不到 0, 用 (1-x) 窗口在 FalloffDistance 处收口,
                        // 避免超出距离后仍有残响需要硬切
                        var r = rolloff <= 1e-4f ? 1.0f : rolloff;
                        var ratio = innerRadius > 1e-4f ? distance / innerRadius : 1.0f + x;
                        gain = (1.0f / (1.0f + r * (ratio - 1.0f))) * (1.0f - x);
                        break;
                    }
                default:
                    gain = 1.0f - x;
                    break;
            }

            if (gain < minGain)
                gain = minGain;
            if (gain > 1.0f)
                gain = 1.0f;
            return gain;
        }

        public static float EvaluatePoints(List<TtAudioAttenuationPoint> points, float distance, float minGain = 0.0f)
        {
            if (points == null || points.Count == 0)
                return 1.0f;
            var firstValid = FindFirstValid(points);
            if (firstValid < 0)
                return 1.0f;
            var first = points[firstValid];
            if (distance <= first.Distance)
                return Math.Clamp(first.Gain, minGain, 1.0f);

            var prev = first;
            for (int i = firstValid + 1; i < points.Count; ++i)
            {
                var cur = points[i];
                if (cur == null)
                    continue;
                if (distance <= cur.Distance)
                {
                    var span = cur.Distance - prev.Distance;
                    var t = span > 1e-6f ? (distance - prev.Distance) / span : 1.0f;
                    var g = prev.Gain + (cur.Gain - prev.Gain) * t;
                    return Math.Clamp(g, minGain, 1.0f);
                }
                prev = cur;
            }
            return Math.Clamp(prev.Gain, minGain, 1.0f);
        }
        static int FindFirstValid(List<TtAudioAttenuationPoint> points)
        {
            for (int i = 0; i < points.Count; ++i)
            {
                if (points[i] != null)
                    return i;
            }
            return -1;
        }

        public IAssetMeta CreateAMeta()
        {
            return new TtSoundAttenuationAMeta();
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
                using (var attr = xnd.NewAttribute("SoundAttenuation", 0, 0))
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
        public static TtSoundAttenuation LoadXnd(IO.TtXndHolder holder)
        {
            unsafe
            {
                IO.ISerializer result = null;
                var attr = holder.RootNode.TryGetAttribute("SoundAttenuation");
                if ((IntPtr)attr.CppPointer != IntPtr.Zero)
                {
                    using (var ar = attr.GetReader(null))
                    {
                        ar.Read(out result, null);
                    }
                }
                return result as TtSoundAttenuation;
            }
        }

        public class AttenuationCreateAttribute : IO.CommonCreateAttribute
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

    public class TtSoundAttenuationManager
    {
        Dictionary<RName, TtSoundAttenuation> mAssets = new Dictionary<RName, TtSoundAttenuation>();

        public async TtTask<TtSoundAttenuation> GetSoundAttenuation(RName name)
        {
            if (name == null)
                return null;
            TtSoundAttenuation result;
            if (mAssets.TryGetValue(name, out result))
                return result;
            result = await CreateSoundAttenuation(name);
            if (result != null)
                mAssets[name] = result;
            return result;
        }
        /// <summary>主线程同步取 (已缓存直接返回; 未缓存从磁盘读)。运行时播 3D 声音时用</summary>
        public TtSoundAttenuation GetSoundAttenuationSync(RName name)
        {
            if (name == null)
                return null;
            TtSoundAttenuation result;
            if (mAssets.TryGetValue(name, out result))
                return result;
            result = LoadFromDisk(name);
            if (result != null)
                mAssets[name] = result;
            return result;
        }
        public async TtTask<TtSoundAttenuation> CreateSoundAttenuation(RName name)
        {
            if (name == null)
                return null;
            return await TtEngine.Instance.EventPoster.Post((state) =>
            {
                var asset = LoadFromDisk(name);
                return asset;
            }, Thread.Async.EAsyncTarget.AsyncIO);
        }
        static TtSoundAttenuation LoadFromDisk(RName name)
        {
            using (var xnd = IO.TtXndHolder.LoadXnd(name.Address))
            {
                if (xnd == null)
                    return null;
                var asset = TtSoundAttenuation.LoadXnd(xnd);
                if (asset != null)
                    asset.AssetName = name;
                return asset;
            }
        }
        /// <summary>刷新运行时缓存: 仅当该资产已缓存时从磁盘重读一份替换, 编辑器保存后调用</summary>
        public bool ReloadSoundAttenuation(RName name)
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
            public TtSoundAttenuationManager AttenuationManager { get; } = new TtSoundAttenuationManager();
        }
    }
}
