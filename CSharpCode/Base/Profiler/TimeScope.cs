using EngineNS.Bricks.Network.RPC;
using EngineNS.IO;
using EngineNS.Rtti;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace EngineNS.Profiler
{
    public struct TimeScopeHelper : IDisposable//Waiting for C#8 ,ref struct -> Dispose
    {
        public TimeScope mTime;
        public TimeScopeHelper(TimeScope t, [System.Runtime.CompilerServices.CallerFilePath] string sourceFilePath = "",
                [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        {
            mTime = t;
            if (t==null)
                return;
            if (TtEngine.Instance.Config.IsScopeWithSource)
            {
                var SourceFilePath = sourceFilePath;
                var SourceLineNumber = sourceLineNumber;
                mTime?.Begin(SourceFilePath, SourceLineNumber);
            }
            else
            {
                mTime?.Begin(null, 0);
            }
        }
        public void Dispose()
        {
            mTime?.End();
        }
    }
    
    public class TimeScope : AuxPtrType<SampResult>
    {
        public override void Dispose()
        {
            if (NeedDispose)
                base.Dispose();
        }
        [Flags]
        public enum EProfileFlag : byte
        {
            Windows = 1,
            Android = (1<<1),
            IOS = (1 << 2),

            FlagsAll = 0xFF,
        }
        private bool NeedDispose = true;
        public TimeScope(Type t, string method, TimeScope.EProfileFlag flags = TimeScope.EProfileFlag.FlagsAll, bool createWhenNotFound = true)
        {
            Flags = flags;
            ShowName = t.FullName + "." + method;
            NeedDispose = false;
        }
        public TimeScope(SampResult self, EProfileFlag flag)
        {
            mCoreObject = self;
            Flags = flag;
            mEnable = mCoreObject.mEnable;

            this.Core_AddRef();
            NeedDispose = true;
        }
        public string GetName()
        {
            return mCoreObject.GetName();
        }
        public string GetFriendName()
        {
            if (string.IsNullOrEmpty(ShowName))
                return mCoreObject.GetName();
            return ShowName;
        }
        public string ShowName
        {
            get;
            set;
        }
        EProfileFlag Flags;
        bool mEnable;
        public bool Enable
        {
            get { return mEnable; }
            set
            {
                mEnable = value;
                mCoreObject.mEnable = value;
            }
        }
        Int64 mBeginTime;
        /// <summary>事件流用的名字表下标缓存。名字表 id 单调递增且永不回收, 所以缓存一次终身有效</summary>
        internal int TraceNameId = -1;
        public void Begin(string file, int line)
        {
            if (TimeScopeManager.IsFinalCleanup)
                return;
            if (mCoreObject.IsValidPointer == false)
            {
                mCoreObject = TimeScopeManager.GetTimeScope(ShowName, Flags);
                //Core_AddRef();
                NeedDispose = false;
                mEnable = mCoreObject.mEnable;
            }
            // 事件流旁路: 与 native 聚合统计口径不同 —— native 里同名重入不计时,
            // 这里照常记录完整的嵌套事件树, 分析侧才能看到真实的调用结构。
            // 必须放在 mEnable 短路之前: native Profiler 面板的开关关掉时 mEnable 为 false,
            // 若跟着一起返回, 事件流就一条也采不到(capture 只看 IsCapturing)
            if (Trace.TtTraceSession.IsCapturing)
                Trace.TtTraceSession.Instance.BeginEvent(this);

            if (mEnable == false)
                return;

            mBeginTime = mCoreObject.Begin(TimeScopeManager.Instance.mCoreObject, file, line);
        }
        public void End()
        {
            if (TimeScopeManager.IsFinalCleanup)
                return;

            // 与 Begin 对称: mEnable 短路也得放在旁路之后
            if (Trace.TtTraceSession.IsCapturing)
                Trace.TtTraceSession.Instance.EndEvent(this);

            if (mEnable == false)
                return;

            mCoreObject.End(TimeScopeManager.Instance.mCoreObject, mBeginTime);
        }
        public string ParentName
        {
            get
            {
                if (mCoreObject.mParent.IsValidPointer)
                    return mCoreObject.mParent.GetName();
                else
                    return "null";
            }
        }
    }
    public class TimeScopeManager
    {
        public static bool IsFinalCleanup { get; private set; } = false;
        #region ThreadInstance
        public static List<TimeScopeManager> AllThreadInstance { get; } = new List<TimeScopeManager>();
        public unsafe static void UpdateAllInstance()
        {
            lock(AllThreadInstance)
            {
                foreach (var i in AllThreadInstance)
                {
                    // Scopes 会被目标线程自己的 GetTimeScope 并发写入, 必须与快照端的遍历互斥
                    lock (i.ScopesLock)
                    {
                        var num = i.mCoreObject.GetSampNum();
                        if (num != i.Scopes.Count)
                        {
                            EngineNS.SampResult** pOuts = (EngineNS.SampResult**)CoreSDK.Alloc((uint)sizeof(EngineNS.SampResult*) * num, null, 0);
                            i.mCoreObject.GetAllSamps(pOuts, num);
                            for (int j = 0; j < (uint)num; j++)
                            {
                                var pCur = new EngineNS.SampResult(pOuts[j]);
                                var name = pCur.GetName();
                                if (i.Scopes.ContainsKey(name))
                                    continue;
                                var result = new TimeScope(pCur, TimeScope.EProfileFlag.FlagsAll);
                                i.Scopes.Add(name, result);
                            }
                            CoreSDK.Free(pOuts);
                        }
                    }
                }
                EngineNS.v3dSampMgr.UpdateAllThreadInstance();
            }
        }
        public static void FinalCleanup()
        {
            IsFinalCleanup = true;
            lock (AllThreadInstance)
            {
                foreach (var i in AllThreadInstance)
                {
                    i.Cleanup();
                }
                AllThreadInstance.Clear();
            }
            EngineNS.v3dSampMgr.FinalCleanup();
        }
        public static TimeScopeManager FindManager(string name)
        {
            lock (AllThreadInstance)
            {
                foreach (var i in AllThreadInstance)
                {
                    if (i.ThreadName == name)
                        return i;
                }
                return null;
            }
        }
        #endregion

        [ThreadStatic]
        static TimeScopeManager mInstance = null;
        public static TimeScopeManager Instance
        {
            get 
            { 
                if(mInstance == null)
                {
                    mInstance = new TimeScopeManager();
                }
                return mInstance; 
            }
        }
        public string ThreadName { get; set; }
        public v3dSampMgr mCoreObject;
        public Dictionary<string, TimeScope> Scopes { get; } = new Dictionary<string, TimeScope>();
        /// <summary>
        /// 保护 Scopes 的写入与遍历。写入方是目标线程自己(GetTimeScope 首次进入某 scope 时 Add)
        /// 与 UpdateAllInstance 所在线程, 读取方是 tracer / RPC 的快照线程。
        /// 不加锁会在录制期新线程首次 TimeScope.Begin 时让快照端抛 "Collection was modified"。
        /// AllThreadInstance 自身的增删仍统一用 lock(AllThreadInstance)。
        /// </summary>
        public object ScopesLock { get; } = new object();
        private TimeScopeManager()
        {
            unsafe
            {
                mCoreObject = new v3dSampMgr(v3dSampMgr.GetThreadInstance());
                mCoreObject.NativeSuper.NativeSuper.AddRef();
            }
            ThreadName = System.Threading.Thread.CurrentThread.Name;
            lock (AllThreadInstance)
            {
                AllThreadInstance.Add(this);
            }
        }
        public void Cleanup()
        {
            if (mCoreObject.NativePointer == IntPtr.Zero)
                return;
            lock (ScopesLock)
            {
                foreach(var i in Scopes)
                {
                    i.Value.Dispose();
                }
                Scopes.Clear();
            }
            mCoreObject.ClearSamps();
            mCoreObject.Cleanup();
            unsafe
            {
                mCoreObject.NativeSuper.NativeSuper.Release();
                mCoreObject.NativePointer = IntPtr.Zero;
            }
            mInstance = null;
        }
        public static SampResult GetTimeScope(string name, TimeScope.EProfileFlag flags = TimeScope.EProfileFlag.FlagsAll, bool createWhenNotFound = true)
        {
            var mgr = Instance;
            lock (mgr.ScopesLock)
            {
                if (mgr.Scopes.TryGetValue(name, out var exists))
                {
                    return exists.mCoreObject;
                }
            }

            EngineNS.SampResult samp;
            if (createWhenNotFound)
            {
                samp = mgr.mCoreObject.FindSamp(name);
            }
            else
            {
                samp = mgr.mCoreObject.PureFindSamp(name);
            }

            if (samp.NativePointer == IntPtr.Zero)
                return new SampResult();
            var result = new TimeScope(samp, flags);
            lock (mgr.ScopesLock)
            {
                // 上面为了调 native FindSamp 释放过锁, UpdateAllInstance 可能已抢先登记同名 entry
                if (mgr.Scopes.TryGetValue(name, out var exists))
                {
                    result.Dispose();   // 撤销本次构造时的 AddRef, 避免 native 引用泄漏
                    return exists.mCoreObject;
                }
                mgr.Scopes.Add(name, result);
            }
            return result.mCoreObject;
        }
        public string GetCurrentTimeScopeName()
        {
            var samp = mCoreObject.GetCurrentSamp();
            if (samp.IsValidPointer)
                return samp.GetName();
            else
                return "";
        }
    }

    public class TtTypeScope<T, F>
    {
        [ThreadStatic]
        private static Profiler.TimeScope mScope;
        public static Profiler.TimeScope Scope
        {
            get
            {
                if (mScope == null)
                    mScope = new Profiler.TimeScope(typeof(T), typeof(F).Name);
                return mScope;
            }
        }
    }

    [TtRpcClassAttribute(RunTarget = ERunTarget.None, Executer = EExecuter.Profiler, CallerInClass = true)]
    public partial class TtRpcProfiler : AuxRpcHost<TtRpcProfiler>
    {
        #region Interface
        public override Bricks.Network.INetConnect GetRpcConnect(UInt16 methodIndex)
        {
            return TtEngine.Instance.RpcModule.FakeConnect;
        }
        #endregion

        #region RPC
        [RpcProfilerThreads.TtCreator]
        public class RpcProfilerThreads : IO.BaseSerializer, IPooledObject
        {
            public bool IsAlloc { get; set; }
            public class TtPooled : TtObjectPool<RpcProfilerThreads>
            {
                protected override bool OnObjectRelease(RpcProfilerThreads obj)
                {
                    obj.ThreadNames.Clear();
                    return base.OnObjectRelease(obj);
                }
            }
            public void RecycleThis()
            {
                TtCreatorAttribute.Pooled.ReleaseObject(this);
            }
            public class TtCreatorAttribute : Rtti.TtObjectCreatorAttribute
            {
                public static TtPooled Pooled = new TtPooled();
                public override object CreateInstance(object[] args)
                {
                    //return new RpcProfilerThreads();
                    return Pooled.QueryObjectSync();
                }
                public override void DisposeInstance(object obj)
                {
                    var v = obj as RpcProfilerThreads;
                    if (v == null)
                        return;
                    Pooled.ReleaseObject(v);
                }
            }
            public override void OnWriteMember(IWriter ar, ISerializer obj, TtMetaVersion metaVersion)
            {
                // 与 TtCpuFrameProfilerAction.Write 同源: 遍历前必须持锁快照
                List<Profiler.TimeScopeManager> managers;
                lock (Profiler.TimeScopeManager.AllThreadInstance)
                {
                    managers = new List<Profiler.TimeScopeManager>(Profiler.TimeScopeManager.AllThreadInstance);
                }
                ar.Write((int)managers.Count);
                foreach (var i in managers)
                {
                    ar.Write(i.ThreadName);
                }
            }
            public List<string> ThreadNames = new List<string>();
            public override void OnReadMember(IReader ar, ISerializer obj, TtMetaVersion metaVersion)
            {
                int count = 0;
                ar.Read(out count);
                //ThreadNames = new List<string>(count);
                ThreadNames.Clear();
                for (int i = 0; i < count; i++)
                {
                    string tmp;
                    ar.Read(out tmp);
                    ThreadNames.Add(tmp);
                }
            }
        }
        RpcProfilerThreads mRpcProfilerThreads = new RpcProfilerThreads();
        [TtRpcMethod(Index = 0)]
        public EngineNS.Profiler.TtRpcProfiler.RpcProfilerThreads GetProfilerThreads(sbyte arg, TtCallContext context)
        {
            //mRpcProfilerThreads.ThreadNames.Clear();
            return mRpcProfilerThreads;
        }
        
        [RpcProfilerData.TtCreator]
        public class RpcProfilerData : IO.BaseSerializer, IPooledObject
        {
            public Profiler.TimeScopeManager Manager;
            public bool IsAlloc { get; set; }
            public class TtPooled : TtObjectPool<RpcProfilerData>
            {
                protected override bool OnObjectRelease(RpcProfilerData obj)
                {
                    obj.Scopes.Clear();
                    return base.OnObjectRelease(obj);
                }
            }
            public void RecycleThis()
            {
                TtCreatorAttribute.Pooled.ReleaseObject(this);
            }
            public class TtCreatorAttribute : Rtti.TtObjectCreatorAttribute
            {
                public static TtPooled Pooled = new TtPooled();
                public override object CreateInstance(object[] args)
                {
                    //return new RpcProfilerData();
                    return Pooled.QueryObjectSync();
                }
                public override void DisposeInstance(object obj)
                {
                    var v = obj as RpcProfilerData;
                    if (v == null)
                        return;
                    Pooled.ReleaseObject(v);
                }
            }
            public override void OnWriteMember(IWriter ar, ISerializer obj, TtMetaVersion metaVersion)
            {
                var mgr = Manager;
                if (mgr == null)
                {
                    ar.Write((int)0);
                    return;
                }
                // 目标线程还在往 Scopes 里 Add(首次进入新 scope), 锁外 foreach 会抛 Collection was modified
                List<KeyValuePair<string, Profiler.TimeScope>> scopes;
                lock (mgr.ScopesLock)
                {
                    scopes = new List<KeyValuePair<string, Profiler.TimeScope>>(mgr.Scopes);
                }
                ar.Write((int)scopes.Count);
                foreach (var i in scopes)
                {
                    ar.Write(i.Value.GetName());
                    ar.Write(i.Value.GetFriendName());
                    ar.Write(i.Value.mCoreObject.mAvgTime);
                    ar.Write(i.Value.mCoreObject.mAvgHit);
                    ar.Write(i.Value.mCoreObject.mMaxTimeInLife);
                    ar.Write(i.Value.mCoreObject.GetDebugSourceLine());
                    ar.Write(i.Value.mCoreObject.GetDebugSourceFile());
                    var num = i.Value.mCoreObject.GetNumOfCaller();
                    if(i.Value.mCoreObject.mParent.IsValidPointer == false)
                    {
                        ar.Write((int)0);
                    }
                    else
                    {
                        ar.Write(num);
                        for (int j = 0; j < num; j++)
                        {
                            ar.Write(i.Value.mCoreObject.GetCaller(j).GetName());
                            ar.Write(i.Value.mCoreObject.GetCallerRatio(j));
                        }
                    }   
                }
            }
            public struct ScopeInfo
            {
                public string Name;
                public string ShowName;
                public long AvgTime;
                public int AvgHit;
                public long MaxTime;
                public string SourceFile;
                public int SourceLine;
                public KeyValuePair<string, float>[] Callers;
            }
            public List<ScopeInfo> Scopes = new List<ScopeInfo>();
            public override void OnReadMember(IReader ar, ISerializer obj, TtMetaVersion metaVersion)
            {
                int count = 0;
                ar.Read(out count);
                Scopes.Clear();
                for (int i = 0; i < count; i++)
                {
                    ScopeInfo tmp;
                    ar.Read(out tmp.Name);
                    ar.Read(out tmp.ShowName);
                    ar.Read(out tmp.AvgTime);
                    ar.Read(out tmp.AvgHit);
                    ar.Read(out tmp.MaxTime);
                    ar.Read(out tmp.SourceLine);
                    ar.Read(out tmp.SourceFile); 
                    int num = 0;
                    ar.Read(out num);
                    if (num>0)
                    {
                        tmp.Callers = new KeyValuePair<string, float>[num];
                        for (int j = 0; j < num; j++)
                        {
                            string n;
                            ar.Read(out n);
                            float r;
                            ar.Read(out r);
                            tmp.Callers[j] = new KeyValuePair<string, float>(n, r);
                        }
                    }
                    else
                    {
                        tmp.Callers = null;
                    }
                    Scopes.Add(tmp);
                }
            }
        }        
        RpcProfilerData mRpcProfilerData = new RpcProfilerData();
        [TtRpcMethod(Index = 1)]
        public EngineNS.Profiler.TtRpcProfiler.RpcProfilerData GetProfilerData(string name, TtCallContext context)
        {
            lock (Profiler.TimeScopeManager.AllThreadInstance)
            {
                foreach (var i in Profiler.TimeScopeManager.AllThreadInstance)
                {
                    if (i.ThreadName == name)
                    {
                        mRpcProfilerData.Scopes.Clear();
                        mRpcProfilerData.Manager = i;
                        return mRpcProfilerData;
                    }
                }
            }
            return null;
        }
        public class ResetMaxTimeArg : IO.BaseSerializer
        { 
            [Rtti.Meta("")]
            public string ThreadName { get; set; }
            [Rtti.Meta("")]
            public string ScopeName { get; set; }
        }
        [TtRpcMethod(Index = 2)]
        public void ResetMaxTime(EngineNS.Profiler.TtRpcProfiler.ResetMaxTimeArg arg, TtCallContext context)
        {
            if (context==null)
                return;
            lock (Profiler.TimeScopeManager.AllThreadInstance)
            {
                foreach (var i in Profiler.TimeScopeManager.AllThreadInstance)
                {
                    if (i.ThreadName != arg.ThreadName)
                        continue;
                    lock (i.ScopesLock)
                    {
                        foreach (var j in i.Scopes)
                        {
                            if(j.Value.GetFriendName() == arg.ScopeName)
                            {
                                j.Value.mCoreObject.mMaxTimeInLife = 0;
                            }
                        }
                    }
                    return;
                }
            }
        }
        #endregion
    }

    public class TtProfilerModule : TtModule<TtEngine>
    {
        public NxRHI.TtGpuTimeScopeManager GpuTimeScopeManager { get; } = new NxRHI.TtGpuTimeScopeManager();
        // 每帧 GPU 计时采样的收集与结算器: BeginFrame/TickPostEvents 驱动它的入队与回收
        public NxRHI.TtGpuFrameContainerManager GpuFrameContainerManager { get; } = new NxRHI.TtGpuFrameContainerManager();
        // EditorConfig 里的过期阈值: 配置对象是稳定的, 拿一次就够, 不必每帧走 ConfigManager
        Editor.TtEditorConfig mEditorConfig;
        public override unsafe void TickModule(TtEngine host)
        {
            // GPU 采样的结算主路径在 TtGpuDevice.TickPostEvents, 这里只做一次幂等的回收
            GpuFrameContainerManager.Tick();
            // 全局采样实例池: 高水位连续若干帧没涨才缩容, 避免与偶发峰值对抗
            GpuTimeScopeManager.Pool.TickShrink();
            // 场景切走/节点关闭后旧 pass 不再录制: 超时没命中的 scope 从表里摘掉, 面板不留陈旧读数。
            // 阈值走 EditorConfig(秒, 0=不摘); 时钟用 Stopwatch 单调毫秒, host.ElapsedSecond 是每帧增量不能当累计时间用
            if (mEditorConfig == null)
                mEditorConfig = TtEngine.Instance?.ConfigManager?.GetConfig<Editor.TtEditorConfig>();
            if (mEditorConfig != null)
                GpuTimeScopeManager.ExpireMS = (int)(mEditorConfig.GpuScopeExpireSeconds * 1000.0f);
            GpuTimeScopeManager.TickExpire(Support.TtTime.GetTickCount());
            // 事件流采集会话: 推进封帧/挂事件流/发送。放在 EndFrame 之前,
            // 此时当前帧槽还是 Recording, 本帧事件不会在半途被当成"完成"处理
            host.Tracer.Tick();
        }
        public override void Cleanup(TtEngine host)
        {
            // 引擎退出前把录制的文件收尾: 回填帧数并 flush, 否则文件头永远是 0 帧
            host.Tracer.StopRecord();
            mEditorConfig = null;
            GpuTimeScopeManager.Dispose();
            GpuFrameContainerManager.Dispose();
        }
    }
}

namespace EngineNS
{
    partial class TtEngine
    {
        public Profiler.TtProfilerModule ProfilerModule { get; } = new Profiler.TtProfilerModule();
    }
}
