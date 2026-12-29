using EngineNS.Graphics.Pipeline;
using EngineNS.IO;
using System;
using System.Collections.Generic;

namespace EngineNS
{
    public partial class TtEngine
    {
        public Thread.TtThreadMain ThreadMain
        {
            get;
        } = new Thread.TtThreadMain();

        public Thread.TtThreadRHI ThreadRHI
        {
            get;
        } = new Thread.TtThreadRHI();

        public Thread.TtThreadLogic ThreadLogic
        {
            get;
        } = new Thread.TtThreadLogic();

        public Thread.TtThreadRender ThreadRender
        {
            get;
        } = new Thread.TtThreadRender();

        public Thread.TtThreadAsync ThreadAsync
        {
            get;
        } = new Thread.TtThreadAsync();

        public Thread.TtThreadPhysics ThreadPhysics
        {
            get;
        } = new Thread.TtThreadPhysics();

        public Thread.TtThreadAsyncForEditor ThreadAsyncEditor
        {
            get;
        } = new Thread.TtThreadAsyncForEditor();
        public Thread.Async.TtContextThreadManager EventPoster
        {
            get
            {
                return ContextThreadManager;
            }
        }
        public Thread.TtContextThread GetContext(Thread.Async.EAsyncTarget target)
        {
            Thread.TtContextThread ctx = null;
            switch (target)
            {
                case Thread.Async.EAsyncTarget.AsyncIO:
                    ctx = this.ThreadAsync;
                    break;
                case Thread.Async.EAsyncTarget.Physics:
                    ctx = this.ThreadPhysics;
                    break;
                case Thread.Async.EAsyncTarget.Logic:
                    ctx = this.ThreadLogic;
                    break;
                case Thread.Async.EAsyncTarget.Rhi:
                    ctx = this.ThreadRHI;
                    break;
                case Thread.Async.EAsyncTarget.Main:
                    ctx = this.ThreadMain;
                    break;
                case Thread.Async.EAsyncTarget.AsyncEditor:
                    ctx = this.ThreadAsyncEditor;
                    break;
            }
            return ctx;
        }
        public bool IsThread(Thread.Async.EAsyncTarget target)
        {
            var ctx = Thread.TtContextThread.CurrentContext;
            switch (target)
            {
                case Thread.Async.EAsyncTarget.AsyncIO:
                    return ctx == this.ThreadAsync;
                case Thread.Async.EAsyncTarget.Physics:
                    return ctx == this.ThreadPhysics;
                case Thread.Async.EAsyncTarget.Logic:
                    return ctx == this.ThreadLogic;
                case Thread.Async.EAsyncTarget.Rhi:
                    return ctx == this.ThreadRHI;
                case Thread.Async.EAsyncTarget.Main:
                    return ctx == this.ThreadMain;
                case Thread.Async.EAsyncTarget.AsyncEditor:
                    return ctx == this.ThreadAsyncEditor;
                case Thread.Async.EAsyncTarget.TPools:
                    break;
            }
            return false;
        }
        private void StartSystemThreads()
        {
            ThreadRHI.FromCurrent("RHI");
            ThreadMain.FromCurrent("Main");

            var cfg = IO.TtConfigManager.TryLoad(typeof(Thread.Async.TtThreadConfig), null, null) as Thread.Async.TtThreadConfig;
            if (cfg == null)
            {
                cfg = new Thread.Async.TtThreadConfig();
            }
            ThreadLogic.StartThread("Logic", null, cfg.LogicStackSize);
            ThreadRender.StartThread("Render", null, cfg.RenderStackSize);
            ThreadAsync.StartThread("AsyncIO", null, cfg.AsyncIOStackSize);
            ThreadPhysics.StartThread("Physics", null, cfg.PhysicsStackSize);

            if (PlayMode != EPlayMode.Game)
            {
                ThreadAsyncEditor.StartThread("AsyncEditor", null, cfg.AsyncEditorStackSize);
            }

            EventPoster.StartPools(Config.NumOfThreadPool, cfg);
        }
        private void StopSystemThreads()
        {
            EventPoster.StopPools();

            ThreadRender.StopThread(null);
            ThreadLogic.StopThread(null);
            ThreadAsync.StopThread(null);
            ThreadPhysics.StopThread(null);
            // AloneGame 在初始化完成后才切换到 Game。按实际线程状态停止，
            // 避免漏掉启动阶段创建的 AsyncEditor 前台线程。未启动时 StopThread 直接返回。
            ThreadAsyncEditor.StopThread(null);
        }
        private void PauseSystemThreads()
        {
            EventPoster.StopPools();

            ThreadRender.StopThread(null);
            ThreadLogic.StopThread(null);
            ThreadAsync.StopThread(null);
            ThreadPhysics.StopThread(null);
            if (PlayMode != EPlayMode.Game)
                ThreadAsyncEditor.StopThread(null);
        }
        private void ResumeSystemThreads()
        {
            ThreadRender.StartThread("Render", null);
            ThreadLogic.StartThread("Logic", null);
            ThreadAsync.StartThread("AsyncIO", null);
            ThreadPhysics.StartThread("Physics", null);
            if (PlayMode != EPlayMode.Game)
                ThreadAsyncEditor.StartThread("AsyncEditor", null);

            EventPoster.StartPools(Config.NumOfThreadPool, TtEngine.Instance.ConfigManager.GetConfig<Thread.Async.TtThreadConfig>());
        }
        public void StartFrame()
        {
            ThreadLogic.LogicBegin.Set();
            ThreadRender.mRenderBegin.Set();
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTryTickRender;
        private static Profiler.TimeScope ScopeTryTickRender
        {
            get
            {
                if (mScopeTryTickRender == null)
                    mScopeTryTickRender = new Profiler.TimeScope(typeof(TtEngine), nameof(TryTickRender));
                return mScopeTryTickRender;
            }
        }
        public void TryTickRender()
        {
            using (new Profiler.TimeScopeHelper(ScopeTryTickRender))
            {
                try
                {
                    TickRenderModules();
                    for (int i = 0; i < TickableManager.Tickables.Count; i++)
                    {
                        try
                        {
                            ITickable cur;
                            if (TickableManager.Tickables[i].TryGetTarget(out cur))
                            {
                                cur.TickRender(ElapseTickCountMS);
                            }
                            else
                            {
                                TickableManager.Tickables.RemoveAt(i);
                                i--;
                            }
                        }
                        catch (Exception ex)
                        {
                            Profiler.Log.WriteException(ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Profiler.Log.WriteException(ex);
                }
            }   
        }
        private List<System.Action> mAfterTicks = new List<System.Action>();
        public void RegAfterTickAction(System.Action action)
        {
            lock (mAfterTicks)
            {
                mAfterTicks.Add(action);
            }
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTick_After;
        private static Profiler.TimeScope ScopeTick_After
        {
            get
            {
                if (mScopeTick_After == null)
                    mScopeTick_After = new Profiler.TimeScope(typeof(TtEngine), nameof(TryTickLogic) + ".After");
                return mScopeTick_After;
            }
        }

        [ThreadStatic]
        private static Profiler.TimeScope mScopeTick_Module;
        private static Profiler.TimeScope ScopeTick_Module
        {
            get
            {
                if (mScopeTick_Module == null)
                    mScopeTick_Module = new Profiler.TimeScope(typeof(TtEngine), nameof(TryTickLogic) + ".Module");
                return mScopeTick_Module;
            }
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTick_TickManager;
        private static Profiler.TimeScope ScopeTick_TickManager
        {
            get
            {
                if (mScopeTick_TickManager == null)
                    mScopeTick_TickManager = new Profiler.TimeScope(typeof(TtEngine), nameof(TryTickLogic) + ".Manager");
                return mScopeTick_TickManager;
            }
        }
        public void TryTickLogic()
        {
            try
            {
                using (new Profiler.TimeScopeHelper(ScopeTick_Module))
                {
                    TickLogicModules();
                }

                using (new Profiler.TimeScopeHelper(ScopeTick_TickManager))
                {
                    for (int i = 0; i < TickableManager.Tickables.Count; i++)
                    {
                        try
                        {
                            ITickable cur;
                            if (TickableManager.Tickables[i].TryGetTarget(out cur))
                            {
                                cur.TickLogic(ElapseTickCountMS);
                            }
                            else
                            {
                                TickableManager.Tickables.RemoveAt(i);
                                i--;
                            }
                        }
                        catch (Exception ex)
                        {
                            Profiler.Log.WriteException(ex);
                        }
                    }
                }

                using (new Profiler.TimeScopeHelper(ScopeTick_After))
                {
                    lock (mAfterTicks)
                    {
                        foreach (var i in mAfterTicks)
                        {
                            i();
                        }
                        mAfterTicks.Clear();
                    }
                }
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTickBeginFrame;
        private static Profiler.TimeScope ScopeTickBeginFrame
        {
            get
            {
                if (mScopeTickBeginFrame == null)
                    mScopeTickBeginFrame = new Profiler.TimeScope(typeof(TtEngine), nameof(TickBeginFrame));
                return mScopeTickBeginFrame;
            }
        }
        public void TickBeginFrame()
        {
            using (new Profiler.TimeScopeHelper(ScopeTickBeginFrame))
            {
                try
                {
                    for (int i = 0; i < TickableManager.Tickables.Count; i++)
                    {
                        try
                        {
                            ITickable cur;
                            if (TickableManager.Tickables[i].TryGetTarget(out cur))
                            {
                                cur.TickBeginFrame(ElapseTickCountMS);
                            }
                            else
                            {
                                TickableManager.Tickables.RemoveAt(i);
                                i--;
                            }
                        }
                        catch (Exception ex)
                        {
                            Profiler.Log.WriteException(ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Profiler.Log.WriteException(ex);
                }

                try
                {
                    //using (new Profiler.TimeScopeHelper(ScopeDrawSlateWindow))
                    //{
                    //    DrawSlateWindow();
                    //    TtEngine.Instance.GfxDevice.SlateApplication?.OnDrawSlate();
                    //}
                    if (this.PlayMode != EPlayMode.Game)
                    {
                        TtEngine.Instance.AssetMetaManager.EditorCheckShowIconTimeout();
                    }
                }
                catch (Exception ex)
                {
                    Profiler.Log.WriteException(ex);
                }
            }   
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTickSync;
        private static Profiler.TimeScope ScopeTickSync
        {
            get
            {
                if (mScopeTickSync == null)
                    mScopeTickSync = new Profiler.TimeScope(typeof(TtEngine), nameof(TickSync));
                return mScopeTickSync;
            }
        }
        public void TickSync()
        {
            using (new Profiler.TimeScopeHelper(ScopeTickSync))
            {
                try
                {
                    for (int i = 0; i < TickableManager.Tickables.Count; i++)
                    {
                        try
                        {
                            ITickable cur;
                            if (TickableManager.Tickables[i].TryGetTarget(out cur))
                            {
                                cur.TickSync(ElapseTickCountMS);
                            }
                            else
                            {
                                TickableManager.Tickables.RemoveAt(i);
                                i--;
                            }
                        }
                        catch (Exception ex)
                        {
                            Profiler.Log.WriteException(ex);
                        }
                    }

                    TickableManager.ProcessTicSync();
                }
                catch (Exception ex)
                {
                    Profiler.Log.WriteException(ex);
                }

                try
                {
                    using (new Profiler.TimeScopeHelper(ScopeDrawSlateWindow))
                    {
                        DrawSlateWindow();
                        TtEngine.Instance.GfxDevice.SlateApplication?.OnDrawSlate();
                    }
                    if (this.PlayMode != EPlayMode.Game)
                    {
                        TtEngine.Instance.AssetMetaManager.EditorCheckShowIconTimeout();
                    }
                }
                catch (Exception ex)
                {
                    Profiler.Log.WriteException(ex);
                }
                GfxDevice?.TickSync(this);
            }
        }

        public bool mIsRunLoop = false;
        //用来处理主线程模态对话框，macross调试断点
        public void RunEditorLoop_MainThread(Action tickAction = null)
        {
            System.Diagnostics.Debug.Assert(Thread.TtContextThread.CurrentContext.ThreadId == this.ThreadMain.ThreadId);
            bool IsRenderingFrame = GfxDevice.IsRenderingFrame;
            if (IsRenderingFrame)
            {
                //GfxDevice.TickSync_OnlySlate(this);
                GfxDevice.EndFrame();
            }

            mIsRunLoop = true;

            while (mIsRunLoop)
            {
                var t1 = Support.TtTime.GetTickCount();
                using (new Profiler.TimeScopeHelper(ScopeInputSystem))
                {
                    InputSystem.BeforeTick();
                    //SDL不让非主线程处理事件，所以RunEditorLoop_MainThread必须在主线程运行
                    if (-1 == InputSystem.Tick(this))
                    {
                        QuitFrame = 2;
                    }
                }

                GfxDevice.BeginFrame();

                tickAction?.Invoke();

                try
                {
                    using (new Profiler.TimeScopeHelper(ScopeDrawSlateWindow))
                    {
                        DrawSlateWindow();
                        TtEngine.Instance.GfxDevice.SlateApplication?.OnDrawSlate();
                    }
                    if (this.PlayMode != EPlayMode.Game)
                    {
                        TtEngine.Instance.AssetMetaManager.EditorCheckShowIconTimeout();
                    }
                }
                catch (Exception ex)
                {
                    Profiler.Log.WriteException(ex);
                }
                
                GfxDevice.TickSync_OnlySlate(this);
                this.TaskCollector.Tick();
                GfxDevice.EndFrame();

                using (new Profiler.TimeScopeHelper(ScopeInputSystem))
                {
                    InputSystem.AfterTick();

                    Profiler.TimeScopeManager.UpdateAllInstance();
                }

                var t2 = Support.TtTime.GetTickCount();
                if ((int)(t2 - t1)<20)
                {
                    System.Threading.Thread.Sleep(20 - (int)(t2- t1));
                }
            }

            if (IsRenderingFrame)
            {
                GfxDevice.BeginFrame();
            }
        }
        public static async System.Threading.Tasks.Task RunCoroutine<T>(IAsyncEnumerable<T> enumerable)
        {
            await foreach (var it in enumerable)
            {

            }
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeDrawSlateWindow;
        private static Profiler.TimeScope ScopeDrawSlateWindow
        {
            get
            {
                if( mScopeDrawSlateWindow == null)
                    mScopeDrawSlateWindow = new Profiler.TimeScope(typeof(TtEngine), nameof(DrawSlateWindow));
                return mScopeDrawSlateWindow;
            }
        }
        partial void DrawSlateWindow();
    }
}
