using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using EngineNS.IO;
using EngineNS.Thread.Async;

namespace EngineNS.Audio
{
    [Rtti.Meta("")]
    public class TtSoundWaveAMeta : IO.IAssetMeta
    {
        public override string TypeExt
        {
            get => TtSoundWave.AssetExt;
        }
        public override bool CanRefAssetType(IO.IAssetMeta ameta)
        {
            return true;
        }
        public override string GetAssetTypeName()
        {
            return TtSoundWave.AssetTypeName;
        }
        public override async TtTask<IAsset> GetAsset(params object[] args)
        {
            return await TtEngine.Instance.AudioModule.SoundWaveManager.GetSoundWave(GetAssetName());
        }
        public override async TtTask<IAsset> CreateAsset(params object[] args)
        {
            return await TtEngine.Instance.AudioModule.SoundWaveManager.CreateSoundWave(GetAssetName());
        }
    }

    /// <summary>
    /// 声音资产 (.soundwave): 持有解码后的 PCM 与播放默认参数 (默认总线/音量/音高/循环/衰减)。
    /// 文件格式是简单的二进制容器 TSW1 (头 + int16 交错 PCM), 读写都不依赖引擎子系统,
    /// 因此测试可以直接用静态 SaveToFile / LoadFromFile 走完整往返。
    /// </summary>
    [Rtti.Meta("")]
    [TtSoundWave.Import]
    [IO.AssetCreateMenu(MenuName = "Audio/SoundWave")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public partial class TtSoundWave : IO.BaseSerializer, IO.IAsset
    {
        public const string AssetExt = ".soundwave";
        public const string AssetTypeName = "SoundWave";
        public const string FileMagic = "TSW1";
        public const int FileVersion = 1;

        public string TypeExt { get => AssetExt; }

        [Rtti.Meta("")]
        [Browsable(false)]
        public RName AssetName { get; set; }

        [Rtti.Meta, Category("Playback")]
        public EAudioBus DefaultBus { get; set; } = EAudioBus.SFX;
        [Rtti.Meta, Category("Playback")]
        public float DefaultVolume { get; set; } = 1.0f;
        [Rtti.Meta, Category("Playback")]
        public float DefaultPitch { get; set; } = 1.0f;

        [Rtti.Meta, Category("Loop")]
        public bool bLoop { get; set; } = false;
        [Rtti.Meta, Category("Loop")]
        public long LoopStartFrame { get; set; } = 0;
        /// <summary>循环结束帧 (不含); 0 表示到末尾</summary>
        [Rtti.Meta, Category("Loop")]
        public long LoopEndFrame { get; set; } = 0;

        [Rtti.Meta, Category("Attenuation")]
        [RName.PGRName(FilterExts = TtSoundAttenuation.AssetExt)]
        public RName AttenuationName { get; set; }

        [Browsable(false)]
        public string SourceFile { get; set; } = "";

        [Browsable(false)]
        public TtPcmData PcmData { get; set; }

        [Browsable(false)]
        public int SampleRate => PcmData?.SampleRate ?? 0;
        [Browsable(false)]
        public int Channels => PcmData?.Channels ?? 0;
        [Browsable(false)]
        public long FrameCount => PcmData?.FrameCount ?? 0;
        [Browsable(false)]
        public double DurationSeconds => PcmData?.DurationSeconds ?? 0.0;

        [Browsable(false)]
        public long EffectiveLoopStartFrame
        {
            get
            {
                var total = FrameCount;
                if (total <= 0)
                    return 0;
                return Math.Clamp(LoopStartFrame, 0, total - 1);
            }
        }
        [Browsable(false)]
        public long EffectiveLoopEndFrame
        {
            get
            {
                var total = FrameCount;
                if (total <= 0)
                    return 0;
                var end = LoopEndFrame <= 0 ? total : LoopEndFrame;
                return Math.Clamp(end, 0, total);
            }
        }
        [Browsable(false)]
        public bool HasValidLoop
        {
            get
            {
                if (!bLoop || PcmData == null)
                    return false;
                return EffectiveLoopEndFrame > EffectiveLoopStartFrame;
            }
        }

        /// <summary>从任意受支持的源音频 (wav/ogg/mp3/flac) 构建一份 SoundWave 内存实例</summary>
        public static TtSoundWave ImportFromSource(string sourceFile)
        {
            if (string.IsNullOrEmpty(sourceFile) || !File.Exists(sourceFile))
                return null;
            var pcm = TtAudioDecoder.DecodeFile(sourceFile, out long loopStart, out long loopEnd);
            if (pcm == null)
                return null;
            var wave = new TtSoundWave();
            wave.PcmData = pcm;
            wave.SourceFile = sourceFile;
            if (loopEnd > loopStart)
            {
                wave.bLoop = true;
                wave.LoopStartFrame = loopStart;
                wave.LoopEndFrame = loopEnd;
            }
            return wave;
        }

        public static void SaveToFile(string path, TtSoundWave wave)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is empty", nameof(path));
            if (wave == null)
                throw new ArgumentNullException(nameof(wave));

            var pcm = wave.PcmData;
            int sampleRate = pcm?.SampleRate ?? 0;
            int channels = pcm?.Channels ?? 0;
            int frameCount = pcm?.FrameCount ?? 0;
            var samples = pcm?.Samples;

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write(Encoding.ASCII.GetBytes(FileMagic));
                bw.Write(FileVersion);
                bw.Write(sampleRate);
                bw.Write(channels);
                bw.Write(frameCount);
                bw.Write((int)wave.LoopStartFrame);
                bw.Write((int)wave.LoopEndFrame);
                bw.Write((byte)(wave.bLoop ? 1 : 0));
                bw.Write(wave.DefaultVolume);
                bw.Write(wave.DefaultPitch);
                bw.Write((int)wave.DefaultBus);
                WriteString(bw, wave.SourceFile ?? "");
                WriteRName(bw, wave.AttenuationName);
                for (int i = 0; i < frameCount * channels; ++i)
                {
                    var v = Math.Clamp(samples[i], -1.0f, 1.0f);
                    bw.Write((short)Math.Round(v * 32767.0f));
                }
            }
        }

        public static TtSoundWave LoadFromFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;
            try
            {
                using (var fs = File.OpenRead(path))
                using (var br = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (fs.Length < 4)
                        return null;
                    var magic = Encoding.ASCII.GetString(br.ReadBytes(4));
                    if (magic != FileMagic)
                        return null;
                    var version = br.ReadInt32();
                    if (version != FileVersion)
                        return null;
                    var sampleRate = br.ReadInt32();
                    var channels = br.ReadInt32();
                    var frameCount = br.ReadInt32();
                    var loopStart = br.ReadInt32();
                    var loopEnd = br.ReadInt32();
                    var loop = br.ReadByte() != 0;
                    var defaultVolume = br.ReadSingle();
                    var defaultPitch = br.ReadSingle();
                    var bus = (EAudioBus)br.ReadInt32();
                    var sourceFile = ReadString(br);
                    var attenuation = ReadRName(br);

                    if (sampleRate < 0 || channels < 0 || frameCount < 0)
                        return null;
                    if (channels > 0 && sampleRate == 0)
                        return null;
                    // 防御损坏文件: 采样总数必须与剩余字节数吻合
                    long totalSamples = (long)frameCount * channels;
                    if (totalSamples > (fs.Length - fs.Position) / 2)
                        return null;

                    var samples = new float[totalSamples];
                    for (long i = 0; i < totalSamples; ++i)
                        samples[i] = br.ReadInt16() / 32768.0f;

                    var wave = new TtSoundWave()
                    {
                        LoopStartFrame = loopStart,
                        LoopEndFrame = loopEnd,
                        bLoop = loop,
                        DefaultVolume = defaultVolume,
                        DefaultPitch = defaultPitch,
                        DefaultBus = bus,
                        SourceFile = sourceFile,
                        AttenuationName = attenuation,
                    };
                    if (channels > 0 && frameCount > 0)
                        wave.PcmData = new TtPcmData(sampleRate, channels, samples);
                    return wave;
                }
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return null;
            }
        }

        static void WriteString(BinaryWriter bw, string str)
        {
            if (string.IsNullOrEmpty(str))
            {
                bw.Write(0);
                return;
            }
            var bytes = Encoding.UTF8.GetBytes(str);
            bw.Write(bytes.Length);
            bw.Write(bytes);
        }
        static string ReadString(BinaryReader br)
        {
            var len = br.ReadInt32();
            if (len <= 0)
                return "";
            if (len > 1024 * 1024)
                throw new InvalidDataException("string too long");
            return Encoding.UTF8.GetString(br.ReadBytes(len));
        }
        static void WriteRName(BinaryWriter bw, RName name)
        {
            if (name == null || string.IsNullOrEmpty(name.Name))
            {
                bw.Write(false);
                return;
            }
            bw.Write(true);
            bw.Write((int)name.RNameType);
            WriteString(bw, name.Name);
        }
        static RName ReadRName(BinaryReader br)
        {
            if (!br.ReadBoolean())
                return null;
            var type = (RName.ERNameType)br.ReadInt32();
            var name = ReadString(br);
            if (string.IsNullOrEmpty(name))
                return null;
            return RName.GetRName(name, type);
        }

        #region IAsset
        public IAssetMeta CreateAMeta()
        {
            return new TtSoundWaveAMeta();
        }
        public IAssetMeta GetAMeta()
        {
            return TtEngine.Instance?.AssetMetaManager?.GetAssetMeta(AssetName);
        }
        public void UpdateAMetaReferences(IAssetMeta ameta)
        {
            if (ameta == null)
                return;
            ameta.RefAssetRNames.Clear();
            if (AttenuationName != null)
                ameta.RefAssetRNames.Add(AttenuationName);
        }
        public void SaveAssetTo(RName name)
        {
            if (name == null || string.IsNullOrEmpty(name.Address))
                return;
            SaveToFile(name.Address, this);
            TtEngine.Instance?.SourceControlModule?.AddFile(name.Address, true);

            var ameta = name.AMeta;
            if (ameta != null)
            {
                UpdateAMetaReferences(ameta);
                ameta.ClearAssetFiles();
                ameta.AddAssetFile(name.Address);
                ameta.SaveAMeta(this);
            }
        }
        #endregion IAsset

        /// <summary>
        /// 资源浏览器拖入 wav/ogg/mp3/flac 时走的导入器: 解码后保存成 .soundwave 并注册 ameta。
        /// </summary>
        public class ImportAttribute : IO.IAssetCreateAttribute
        {
            public override bool IsAssetSource(string fileExt)
            {
                return TtAudioDecoder.IsSupportedSourceExt(fileExt);
            }
            public override void ImportSource(string sourceFile, RName dir)
            {
                if (string.IsNullOrEmpty(sourceFile) || dir == null)
                    return;
                var wave = TtSoundWave.ImportFromSource(sourceFile);
                if (wave == null)
                    return;
                var pureName = IO.TtFileManager.GetPureName(Path.GetFileName(sourceFile));
                if (string.IsNullOrEmpty(pureName))
                    pureName = "Sound";
                var assetName = RName.GetRName(dir.Name + pureName + AssetExt, dir.RNameType);
                wave.SourceFile = sourceFile;
                wave.AssetName = assetName;

                var ameta = wave.CreateAMeta();
                ameta.SetAssetName(assetName);
                ameta.AssetId = IO.IAssetMeta.AcquireAssetId(assetName);
                ameta.TypeStr = Rtti.TtTypeDesc.TypeOf(typeof(TtSoundWave)).TypeString;
                ameta.Description = $"Imported from {sourceFile}\n";
                ameta.SaveAMeta((IO.IAsset)null);
                TtEngine.Instance?.AssetMetaManager?.RegAsset(ameta);

                wave.SaveAssetTo(assetName);
                TtEngine.Instance?.AudioModule?.SoundWaveManager?.Register(assetName, wave);
            }
        }
    }

    public class TtSoundWaveManager
    {
        Dictionary<RName, TtSoundWave> mWaves = new Dictionary<RName, TtSoundWave>();

        public async TtTask<TtSoundWave> GetSoundWave(RName name)
        {
            if (name == null)
                return null;
            TtSoundWave result;
            if (mWaves.TryGetValue(name, out result))
                return result;
            result = await CreateSoundWave(name);
            if (result != null)
                mWaves[name] = result;
            return result;
        }
        /// <summary>主线程同步取; 已缓存直接返回, 否则从磁盘读并缓存</summary>
        public TtSoundWave GetSoundWaveSync(RName name)
        {
            if (name == null)
                return null;
            TtSoundWave result;
            if (mWaves.TryGetValue(name, out result))
                return result;
            result = LoadFromDisk(name);
            if (result != null)
                mWaves[name] = result;
            return result;
        }
        public async TtTask<TtSoundWave> CreateSoundWave(RName name)
        {
            if (name == null)
                return null;
            return await TtEngine.Instance.EventPoster.Post((state) =>
            {
                return LoadFromDisk(name);
            }, Thread.Async.EAsyncTarget.AsyncIO);
        }
        static TtSoundWave LoadFromDisk(RName name)
        {
            var wave = TtSoundWave.LoadFromFile(name.Address);
            if (wave != null)
                wave.AssetName = name;
            return wave;
        }
        public void Register(RName name, TtSoundWave wave)
        {
            if (name == null || wave == null)
                return;
            mWaves[name] = wave;
        }
        /// <summary>刷新运行时缓存: 仅当该资产已缓存时从磁盘重读一份替换, 编辑器保存后调用</summary>
        public bool ReloadSoundWave(RName name)
        {
            if (name == null || !mWaves.ContainsKey(name))
                return true;
            var fresh = LoadFromDisk(name);
            if (fresh == null)
                return false;
            mWaves[name] = fresh;
            return true;
        }
        public void Remove(RName name)
        {
            if (name != null)
                mWaves.Remove(name);
        }
        public void Clear()
        {
            mWaves.Clear();
        }
    }
}

namespace EngineNS
{
    namespace Audio
    {
        public partial class TtAudioModule
        {
            public TtSoundWaveManager SoundWaveManager { get; } = new TtSoundWaveManager();
        }
    }
}
