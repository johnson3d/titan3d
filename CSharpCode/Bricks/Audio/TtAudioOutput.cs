using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace EngineNS.Audio
{
    /// <summary>
    /// SDL3 音频输出: 用一个 pull 模式的 SDL_AudioStream, 后台线程按固定块向流里喂混音器
    /// 渲染出的 F32 立体声数据。设备/驱动缺失时只记录 LastError 并返回 false, 不抛异常,
    /// 这样无音频设备的环境 (CI/服务器) 里混音器与编辑器仍可正常运行。
    /// </summary>
    public class TtAudioOutput : IDisposable
    {
        const int FramesPerChunk = 1024;
        const int ChunkBytes = FramesPerChunk * TtAudioMixer.OutputChannels * sizeof(float);
        // 目标排队量: 约 3 块 (~64ms @48k), 留一点余量避免音频线程欠载爆音
        const int TargetQueuedBytes = ChunkBytes * 3;

        public TtAudioMixer Mixer { get; }
        public bool IsOpen { get; private set; }
        public string LastError { get; private set; } = "";
        public string DriverName { get; private set; } = "";
        public string DeviceName { get; private set; } = "";

        System.Threading.Thread mThread;
        volatile bool mRunning;
        IntPtr mStream = IntPtr.Zero;
        IntPtr mScratch = IntPtr.Zero;
        bool mSubsystemInited;

        public TtAudioOutput(TtAudioMixer mixer)
        {
            Mixer = mixer ?? throw new ArgumentNullException(nameof(mixer));
        }

        /// <summary>打开默认播放设备并开始后台混音线程。失败返回 false, 原因见 LastError。</summary>
        public bool Open()
        {
            if (IsOpen)
                return true;
            if (Mixer == null)
                return false;
            try
            {
                unsafe
                {
                    if (!SDL.SDL3.SDL_InitSubSystem(SDL.SDL_InitFlags.SDL_INIT_AUDIO))
                    {
                        LastError = "SDL_InitSubSystem(SDL_INIT_AUDIO) failed: " + (SDL.SDL3.SDL_GetError() ?? "");
                        return false;
                    }
                    mSubsystemInited = true;

                    var spec = new SDL.SDL_AudioSpec()
                    {
                        format = SDL.SDL_AudioFormat.SDL_AUDIO_F32LE,
                        channels = TtAudioMixer.OutputChannels,
                        freq = Mixer.OutputSampleRate,
                    };
                    var stream = SDL.SDL3.SDL_OpenAudioDeviceStream(
                        SDL.SDL3.SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, null, IntPtr.Zero);
                    if (stream == null)
                    {
                        LastError = "SDL_OpenAudioDeviceStream failed: " + (SDL.SDL3.SDL_GetError() ?? "");
                        CleanupSdl();
                        return false;
                    }
                    mStream = (IntPtr)stream;
                }

                DriverName = SafeGetDriverName();
                DeviceName = SafeGetDefaultDeviceName();

                mScratch = Marshal.AllocHGlobal(ChunkBytes);
                mRunning = true;
                mThread = new System.Threading.Thread(RenderThreadProc)
                {
                    IsBackground = true,
                    Name = "TtAudioOutput",
                };
                mThread.Start();
                unsafe
                {
                    if (!SDL.SDL3.SDL_ResumeAudioStreamDevice((SDL.SDL_AudioStream*)mStream))
                    {
                        // 恢复失败不致命: 线程仍在跑, 记一下原因便于排查
                        LastError = "SDL_ResumeAudioStreamDevice failed: " + (SDL.SDL3.SDL_GetError() ?? "");
                    }
                }
                IsOpen = true;
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Profiler.Log.WriteException(e);
                Close();
                return false;
            }
        }

        public void Close()
        {
            mRunning = false;
            var thread = mThread;
            mThread = null;
            if (thread != null && thread.IsAlive)
            {
                try
                {
                    thread.Join(1000);
                }
                catch (Exception)
                {
                }
            }

            unsafe
            {
                if (mStream != IntPtr.Zero)
                {
                    var stream = (SDL.SDL_AudioStream*)mStream;
                    SDL.SDL3.SDL_PauseAudioStreamDevice(stream);
                    SDL.SDL3.SDL_DestroyAudioStream(stream);
                    mStream = IntPtr.Zero;
                }
            }
            if (mScratch != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(mScratch);
                mScratch = IntPtr.Zero;
            }
            CleanupSdl();
            IsOpen = false;
        }

        void CleanupSdl()
        {
            if (mSubsystemInited)
            {
                try
                {
                    SDL.SDL3.SDL_QuitSubSystem(SDL.SDL_InitFlags.SDL_INIT_AUDIO);
                }
                catch (Exception)
                {
                }
                mSubsystemInited = false;
            }
        }

        public void Dispose()
        {
            Close();
        }

        unsafe void RenderThreadProc()
        {
            try
            {
                while (mRunning)
                {
                    var stream = (SDL.SDL_AudioStream*)mStream;
                    if (stream == null)
                        break;

                    int queued = SDL.SDL3.SDL_GetAudioStreamQueued(stream);
                    if (queued >= TargetQueuedBytes)
                    {
                        System.Threading.Thread.Sleep(2);
                        continue;
                    }

                    Mixer.Render((float*)mScratch, FramesPerChunk);
                    if (!SDL.SDL3.SDL_PutAudioStreamData(stream, mScratch, ChunkBytes))
                    {
                        LastError = "SDL_PutAudioStreamData failed: " + (SDL.SDL3.SDL_GetError() ?? "");
                        System.Threading.Thread.Sleep(5);
                    }
                }
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Profiler.Log.WriteException(e);
            }
        }

        static string SafeGetDriverName()
        {
            try
            {
                return SDL.SDL3.SDL_GetCurrentAudioDriver() ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        static string SafeGetDefaultDeviceName()
        {
            try
            {
                return SDL.SDL3.SDL_GetAudioDeviceName(SDL.SDL3.SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK) ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>枚举当前可用的播放设备名。SDL 不可用时返回空列表。</summary>
        public static List<string> GetPlaybackDeviceNames()
        {
            var result = new List<string>();
            try
            {
                using (var devices = SDL.SDL3.SDL_GetAudioPlaybackDevices())
                {
                    if (devices == null)
                        return result;
                    for (int i = 0; i < devices.Count; ++i)
                    {
                        var id = devices[i];
                        var name = SDL.SDL3.SDL_GetAudioDeviceName(id);
                        result.Add(string.IsNullOrEmpty(name) ? id.ToString() : name);
                    }
                }
            }
            catch (Exception e)
            {
                Profiler.Log.WriteException(e);
            }
            return result;
        }
    }
}
