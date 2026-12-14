using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace EngineNS.Bricks.Particle
{
    public class TtEffectorQueue : IDisposable
    {
        public void Dispose()
        {
            CoreSDK.DisposeObject(ref CBuffer);
            CoreSDK.DisposeObject(ref mParticleUpdateDrawcall);
            ForParameters.Reset();
        }
        public string Name;
        public List<TtEffector> Effectors { get; } = new List<TtEffector>();
        public TtNebulaShader Shader { get; set; }
        public NxRHI.TtCbView CBuffer;
        public NxRHI.TtComputeDraw mParticleUpdateDrawcall;

        public unsafe void UpdateComputeDrawcall(NxRHI.TtGpuDevice rc, TtEmitter emitter)
        {
            if (Shader == null || Shader.Particle_Update == null)
                return;

            TtGpuParticleResources gpuResources = emitter.GpuResources;

            var coreBinder = Graphics.Pipeline.TtCoreShaderBinder.TtPerParticleCBufferVarIndexer.Instance;
            bool drawcallCreated = mParticleUpdateDrawcall == null;
            if (drawcallCreated)
                mParticleUpdateDrawcall = rc.CreateComputeDraw();

            bool cBufferCreated = CBuffer == null;
            if (cBufferCreated)
            {
                var cbvIndexer = Graphics.Pipeline.TtCoreShaderBinder.TtPerParticleCBufferVarIndexer.Instance;
                cbvIndexer.UpdateFieldVar(Shader.Particle_Update.mComputeShader, "cbParticleDesc");
                CBuffer = rc.CreateCBV(coreBinder.Binder.mCoreObject);

                CBuffer.SetValue(cbvIndexer.ParticleRandomPoolSize, TtEngine.Instance.NebulaTemplateManager.ShaderRandomPoolSize);
                var dpDesc = emitter.Mesh.SubMeshes[0].Atoms[0].GetMeshAtomDesc(0);
                CBuffer.SetValue(coreBinder.Draw_IndexCountPerInstance, dpDesc->m_NumPrimitives * 3);
                CBuffer.SetValue(cbvIndexer.Draw_StartIndexLocation, dpDesc->m_StartIndex);
                CBuffer.SetValue(cbvIndexer.Draw_BaseVertexLocation, dpDesc->m_BaseVertexIndex);
                CBuffer.SetValue(cbvIndexer.Draw_StartInstanceLocation, 0);
                CBuffer.SetValue(cbvIndexer.ParticleMaxSize, emitter.MaxParticle);
                
                CBuffer.SetValue(cbvIndexer.AllocatorCapacity, emitter.MaxParticle);
                CBuffer.SetValue(cbvIndexer.CurAliveCapacity, emitter.MaxParticle);
                CBuffer.SetValue(cbvIndexer.BackendAliveCapacity, emitter.MaxParticle);
                CBuffer.SetValue(cbvIndexer.ParticleCapacity, emitter.MaxParticle);
                CBuffer.SetValue(coreBinder.ParticleStartSecond, 0.0f);
                CBuffer.SetValue(coreBinder.OnTimerState, 0u);
            }

            if (drawcallCreated)
            {
                mParticleUpdateDrawcall.BindShaderEffect(Shader.Particle_Update);
                mParticleUpdateDrawcall.BindSrv("bfRandomPool", TtEngine.Instance.NebulaTemplateManager.RandomPoolSrv);

                mParticleUpdateDrawcall.BindUav("bfParticles", gpuResources.ParticlesBuffer.Uav);
                mParticleUpdateDrawcall.BindUav("bfEmitterData", gpuResources.SystemDataBuffer.Uav);
                mParticleUpdateDrawcall.BindUav("bfFreeParticles", gpuResources.AllocatorBuffer.Uav);

                mParticleUpdateDrawcall.BindUav("bfDrawArg", gpuResources.DrawArgUav);
            }
            if (drawcallCreated || cBufferCreated)
                mParticleUpdateDrawcall.BindCBV("cbParticleDesc", CBuffer);

            CBuffer.SetValue(coreBinder.ParticleElapsedTime, TtEngine.Instance.ElapsedSecond);
            CBuffer.SetValue(coreBinder.ParticleRandomSeed, TtEngine.Instance.NebulaTemplateManager.mRandom.Next());

            emitter.SetCBuffer(CBuffer);

            uint index = 0;
            foreach (var i in emitter.EmitterShapes)
            {
                i.SetCBuffer(index, CBuffer);
                index++;
            }

            index = 0;
            foreach (var i in this.Effectors)
            {
                i.SetCBuffer(index, CBuffer);
                index++;
            }

            if (cBufferCreated)
            {
                // Flush only after every field has its initial value, before the first GPU use.
                CBuffer.MarkDirty();
                CBuffer.FlushDirty();
            }

            mParticleUpdateDrawcall.BindUav("bfCurAlives", gpuResources.CurAlivesBuffer.Uav);
            mParticleUpdateDrawcall.BindUav("bfBackendAlives", gpuResources.BackendAlivesBuffer.Uav);

            // DispatchArg ping-pong: 读当前份做 indirect 参数, 写另一份给下一次 dispatch
            mParticleUpdateDrawcall.BindUav("bfDispatchArg", gpuResources.NextDispatchArgUav);
            mParticleUpdateDrawcall.BindIndirectDispatchArgsView(gpuResources.DispatchArgIav);
        }
        public string GetParametersDefine()
        {
            string result = "";
            foreach (var i in Effectors)
            {
                result += i.GetParametersDefine();
            }
            return result;
        }
        public string GetHLSL()
        {
            string result = "";
            foreach (var i in Effectors)
            {
                result += $"#define USE_EFFECTOR_{i.Name}\n";
            }
            foreach (var i in Effectors)
            {
                result += i.GetHLSL();
            }
            var codeBuilder = new Bricks.CodeBuilder.UHLSLCodeGenerator();
            var sourceCode = new Bricks.CodeBuilder.TtCodeText();
            //var codeBuilder = new Bricks.CodeBuilder.HLSL.UHLSLGen();
            codeBuilder.AddLine("\nvoid DoParticleEffectors(TtEmitter emt, inout FParticle particle)", sourceCode);
            codeBuilder.PushSegment(sourceCode);
            int index = 0;
            foreach (var i in Effectors)
            {
                codeBuilder.AddLine($"{i.Name}_EffectorExecute(emt, ParticleElapsedTime, particle, EffectorParameters{index});", sourceCode);
                index++;
            }
            codeBuilder.PopSegment(sourceCode);

            codeBuilder.AddLine("#define USER_PARTICLE_DOEFFECTORS", sourceCode);

            result += sourceCode.ToString();
            return result;
        }
        public string GetCBufferDefines()
        {
            string result = "";
            int index = 0;
            foreach (var i in Effectors)
            {
                result += $"{i.Name}_EffectorParameters EffectorParameters{index};\n";
                index++;
            }
            return result;
        }
        public unsafe void Update(TtNebulaParticle nebula, TtParticleGraphNode particleSystem, TtEmitter emitter, float elapsed)
        {
            var pParticles = (FParticle*)emitter.mCoreObject.GetParticleAddress();
            var pAlives = emitter.mCoreObject.GetCurrentAliveAddress();
            uint aliveNum = emitter.mCoreObject.GetLiveNumber();
            
            bool bUseMT = true;
            if (bUseMT)
            {
                ForParameters.emitter = emitter;
                ForParameters.This = this;
                ForParameters.pParticles = pParticles;
                ForParameters.aliveNum = aliveNum;
                ForParameters.pAlives = pAlives;
                ForParameters.elapsed = elapsed;
            }

            foreach (var e in Effectors)
            {
                if (bUseMT == false)
                {
                    for (uint i = 0; i < aliveNum; i++)
                    {
                        var index = pAlives[i];
                        var cur = (FParticle*)&pParticles[index];
                        if (cur->Life <= 0)
                        {
                            emitter.OnDeadParticle(index, ref *cur);
                            continue;
                        }
                        e.DoEffect(emitter, elapsed, cur);
                    }
                }
                else
                {
                    ForParameters.effector = e;
                    if (ForParameters.aliveNum > 0)
                    {
                        var numTask = Math.Max(1, (int)ForParameters.aliveNum / nebula.ParticleNumOfTask);
                        TtEngine.Instance.EventPoster.ParallelFor((int)ForParameters.aliveNum, static (nn, state) =>
                        {
                            var ForParameters = state.GetForArgument0<TtForParameters>();
                            var index = ForParameters.pAlives[nn];
                            var cur = (FParticle*)&ForParameters.pParticles[index];
                            if (cur->Life <= 0)
                            {
                                ForParameters.emitter.OnDeadParticle(index, ref *cur);
                                return;
                            }
                            ForParameters.effector.DoEffect(ForParameters.emitter, ForParameters.elapsed, cur);
                        }, (int)numTask, ForParameters);
                    }
                    ForParameters.effector = null;
                }
            }

            if (bUseMT == false)
            {
                for (uint i = 0; i < aliveNum; i++)
                {
                    var index = pAlives[i];
                    var cur = (FParticle*)&pParticles[index];
                    emitter.OnParticleTick(emitter, elapsed, ref *cur);
                    cur->Location += cur->Velocity * elapsed;
                }
            }
            else
            {
                if (ForParameters.aliveNum > 0)
                {
                    //var numTask = Math.Min(TtEngine.Instance.EventPoster.NumOfPool, (int)ForParameters.aliveNum);
                    var numTask = Math.Max(1, (int)ForParameters.aliveNum / nebula.ParticleNumOfTask);
                    TtEngine.Instance.EventPoster.ParallelFor((int)ForParameters.aliveNum, static (nn, state) =>
                    {
                        var ForParameters = state.GetForArgument0<TtForParameters>();

                        var index = ForParameters.pAlives[nn];
                        var cur = (FParticle*)&ForParameters.pParticles[index];
                        ForParameters.emitter.OnParticleTick(ForParameters.emitter, ForParameters.elapsed, ref *cur);
                        cur->Location += cur->Velocity * ForParameters.elapsed;
                    }, numTask, ForParameters);
                }
            }
            ForParameters.Reset();
        }
        private unsafe class TtForParameters
        {
            public TtEmitter emitter;
            public TtEffectorQueue This;
            public TtEffector effector;
            public FParticle* pParticles;
            public uint aliveNum;
            public uint* pAlives;
            public float elapsed;
            public void Reset()
            {
                emitter = null;
                This = null;
                pParticles = null;
                pAlives = null;
            }
        }
        private TtForParameters ForParameters = new TtForParameters();
    }

    public class TtEffector
    {
        public virtual string Name
        {
            get { return "NullEffector"; }
        }
        public unsafe virtual void DoEffect(TtEmitter emitter, float elapsed, void* particle)
        {
            DoEffect(emitter, elapsed, ref *(FParticle*)particle);
        }
        public unsafe virtual void DoEffect(TtEmitter emitter, float elapsed, ref FParticle particle)
        {

        }

        protected virtual void AddParameters(Bricks.CodeBuilder.UHLSLCodeGenerator codeBuilder, Bricks.CodeBuilder.TtCodeText sourceCode)
        {
            
        }
        protected void AddParameters(Bricks.CodeBuilder.UHLSLCodeGenerator codeBuilder, Bricks.CodeBuilder.TtCodeText sourceCode, System.Type paramType)
        {
            var members = paramType.GetFields();
            foreach (var i in members)
            {
                codeBuilder.AddLine($"{EngineNS.Editor.ShaderCompiler.TtShaderCodeManager.ToHLSLTypeString(i.FieldType)} {i.Name};", sourceCode);
            }
        }
        public string GetParametersDefine()
        {
            var codeBuilder = new Bricks.CodeBuilder.UHLSLCodeGenerator();
            var sourceCode = new Bricks.CodeBuilder.TtCodeText();
            //var codeBuilder = new Bricks.CodeBuilder.HLSL.UHLSLGen();

            codeBuilder.AddLine($"struct {Name}_EffectorParameters", sourceCode);
            codeBuilder.PushSegment(sourceCode);
            {
                AddParameters(codeBuilder, sourceCode);
            }
            codeBuilder.PopSegment(sourceCode);
            sourceCode += ";";

            return sourceCode.ToString();
        }
        public virtual string GetHLSL()
        {
            return "";
        }
        public virtual void SetCBuffer(uint index, NxRHI.TtCbView CBuffer)
        {

        }
        public virtual TtEffector CloneEffector()
        {
            return null;
        }
    }

    public class TtAuxEffector<T> : TtEffector where T : unmanaged
    {
        protected T mEffectorParameter;
        public override TtEffector CloneEffector()
        {
            var result = Rtti.TtTypeDescManager.CreateInstance(GetType()) as TtAuxEffector<T>;
            result.mEffectorParameter = mEffectorParameter;
            return result;
        }
        protected override void AddParameters(Bricks.CodeBuilder.UHLSLCodeGenerator codeBuilder, Bricks.CodeBuilder.TtCodeText sourceCode)
        {
            AddParameters(codeBuilder, sourceCode, typeof(T));
        }
        public override void SetCBuffer(uint index, NxRHI.TtCbView CBuffer)
        {
            CBuffer.SetValue($"EffectorParameters{index}", in mEffectorParameter);
        }
        public override string GetHLSL()
        {
            var codeBuilder = new Bricks.CodeBuilder.UHLSLCodeGenerator();
            var sourceCode = new Bricks.CodeBuilder.TtCodeText();
            //var codeBuilder = new Bricks.CodeBuilder.HLSL.UHLSLGen();

            var code = IO.TtFileManager.ReadAllText($"{RName.GetRName("Shaders\\Bricks\\Particle\\Effectors.compute", RName.ERNameType.Engine).Address}");
            codeBuilder.AddLine(code, sourceCode);

            return sourceCode.ToString();
        }
    }


    public class TtAcceleratedEffector : TtAuxEffector<TtAcceleratedEffector.FAcceleratedEffector>
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 16)]
        public struct FAcceleratedEffector
        {
            public Vector3 AccelerationMin;
            public uint FAcceleratedEffector_Pad0;
            public Vector3 AccelerationRange;
            public uint FAcceleratedEffector_Pad1;
        };
        public override string Name
        {
            get { return "Accelerated"; }
        }
        public Vector3 AccelerationMin
        {
            get => mEffectorParameter.AccelerationMin;
            set => mEffectorParameter.AccelerationMin = value;
        }
        public Vector3 AccelerationRange
        {
            get => mEffectorParameter.AccelerationRange;
            set => mEffectorParameter.AccelerationRange = value;
        }
        public override unsafe void DoEffect(TtEmitter emitter, float elapsed, void* particle)
        {
            ref var cur = ref *(FParticle*)particle;
            //cur.Location += Acceleration * elapsed * (1.0f + emitter.RandomUnit() * 2.5f);
            cur.Velocity += (AccelerationMin + AccelerationRange * emitter.RandomUnit(ref *(FParticle*)particle)) * elapsed;
        }
    }

    public class TtColorEffector : TtAuxEffector<TtColorEffector.FColorEffector>
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 16)]
        public struct FColorEffector
        {
            public Vector4 OpColorMin;
            public Vector4 OpColorRange;
        };
        public override string Name
        {
            get { return "Color"; }
        }
        public Vector4 OpColorMin
        {
            get => mEffectorParameter.OpColorMin;
            set => mEffectorParameter.OpColorMin = value;
        }
        public Vector4 OpColorRange
        {
            get => mEffectorParameter.OpColorRange;
            set => mEffectorParameter.OpColorRange = value;
        }
        public override unsafe void DoEffect(TtEmitter emitter, float elapsed, void* particle)
        {
            ref var cur = ref *(FParticle*)particle;
            //cur.Location += Acceleration * elapsed * (1.0f + emitter.RandomUnit() * 2.5f);
            Color4f clr = cur.Colorf;
            clr += OpColorMin + OpColorRange * emitter.RandomUnit(ref *(FParticle*)particle) * elapsed;
            clr.Red %= 1.0f;
            clr.Green %= 1.0f;
            clr.Blue %= 1.0f;
            clr.Alpha %= 1.0f;
            //Color4f. .Clamp(CoreSDK.Cla
            cur.Colorf = clr;
        }
    }

    public class TtScaleEffector : TtAuxEffector<TtScaleEffector.FScaleEffector>
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 16)]
        public struct FScaleEffector
        {
            public float OpScaleMin;
            public float OpScaleRange;
            public uint ColorEffector_Pad1;
            public uint ColorEffector_Pad2;
        };
        public override string Name
        {
            get { return "Scale"; }
        }
        public float OpScaleMin
        {
            get => mEffectorParameter.OpScaleMin;
            set => mEffectorParameter.OpScaleMin = value;
        }
        public float OpScaleRange
        {
            get => mEffectorParameter.OpScaleRange;
            set => mEffectorParameter.OpScaleRange = value;
        }
        public override unsafe void DoEffect(TtEmitter emitter, float elapsed, void* particle)
        {
            ref var cur = ref *(FParticle*)particle;
            //cur.Location += Acceleration * elapsed * (1.0f + emitter.RandomUnit() * 2.5f);
            float scale = OpScaleMin + emitter.RandomUnit(ref *(FParticle*)particle) * OpScaleRange;
            cur.Scale += scale * elapsed;
            cur.Scale = Math.Max(0.0f, cur.Scale);
        }
    }
}
