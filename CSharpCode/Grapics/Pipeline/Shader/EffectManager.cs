using EngineNS.IO;
using EngineNS.NxRHI;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using static EngineNS.Graphics.Pipeline.Shader.TtShadingEnv;

namespace EngineNS.Graphics.Pipeline.Shader
{
    public class TtGraphicsEffect : IDisposable
    {
        public const string AssetExt = ".graphics";
        public string TypeExt { get => AssetExt; }
        public override string ToString()
        {
            return base.ToString();
        }
        public void Dispose()
        {
            DescMS?.Dispose();
            DescVS?.Dispose();
            DescPS?.Dispose();
            ShadingEnv = null;
            mBindIndexer = null;
            ShaderEffect = null;
        }
        public class TtEffectDesc : IO.BaseSerializer
        {
            // 8: VS_INPUT/PS_INPUT 的 vLightMap 改名为 vExtraUV, USE_VS_LightMap/USE_PS_LightMap 改为
            // USE_VS_ExtraUV/USE_PS_ExtraUV。这些结构体是从 ShaderPredefineType.cs 生成的, 不在 CodeHash
            // 的覆盖范围内(CodeHash 只算 ShadingEnv 的 .cginc), 所以必须靠版本号强制失效旧缓存。
            public const uint CurrentEffectVersion = 8;
            [Rtti.Meta("")]
            public uint EffectVersion { get; set; } = CurrentEffectVersion;
            [Rtti.Meta("")]
            public Hash160 GlobalEnvHash { get; set; }
            [Rtti.Meta("")]
            public Hash160 CodeHash { get; set; }
            [Rtti.Meta("")]
            public Hash160 VSHash { get; set; }
            [Rtti.Meta("")]
            public Hash160 PSHash { get; set; }
            [Rtti.Meta("")]
            public Hash160 MSHash { get; set; }
            [Rtti.Meta("")]
            public Hash160 ASHash { get; set; }
            [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
            public Hash160 MaterialHash { get; set; }
            [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
            public Hash160 MdfQueueHash { get; set; }
            [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
            public RName MaterialName { get; set; }
            [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
            public string MdfQueueType { get; set; }
            [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
            public Shader.TtShadingEnv.FPermutationId PermutationId { get; set; }
            [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
            public string ShadingType { get; set; }
            [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
            public uint InputStreams { get; set; }

            public Hash160 EffectHash;
            public void DeleteReferencedShaders()
            {
                if (ASHash != Hash160.Emtpy)
                    Editor.ShaderCompiler.TtHLSLCompiler.DeleteShaderCache(ASHash);
                if (MSHash != Hash160.Emtpy)
                    Editor.ShaderCompiler.TtHLSLCompiler.DeleteShaderCache(MSHash);
                if (VSHash != Hash160.Emtpy)
                    Editor.ShaderCompiler.TtHLSLCompiler.DeleteShaderCache(VSHash);
                if (PSHash != Hash160.Emtpy)
                    Editor.ShaderCompiler.TtHLSLCompiler.DeleteShaderCache(PSHash);
            }
        }
        public TtEffectDesc Desc { get; set; } = new TtEffectDesc();
        public NxRHI.TtNativeGraphicsEffect ShaderEffect { get; private set; }
        public NxRHI.TtShaderDesc DescAS { get; private set; }
        public NxRHI.TtShaderDesc DescMS { get; private set; }
        public NxRHI.TtShaderDesc DescVS { get; private set; }
        public NxRHI.TtShaderDesc DescPS { get; private set; }
        public TtGraphicsShadingEnv ShadingEnv { get; internal set; }

        internal TtGraphicsEffect UnsafeCloneForEditor()
        {
            var result = new TtGraphicsEffect();
            result.ShaderEffect = ShaderEffect;
            result.DescAS = DescAS;
            result.DescMS = DescMS;
            result.DescVS = DescVS;
            result.DescPS = DescPS;
            result.ShadingEnv = ShadingEnv;
            var meta = Rtti.TtClassMetaManager.Instance.GetMeta(Rtti.TtTypeDescGetter<TtEffectDesc>.TypeDesc);
            meta.CopyObjectMetaField(result.Desc, Desc);
            return result;
        }

        public unsafe void SaveTo(Hash160 hash)
        {
            var path = TtEngine.Instance.FileManager.GetPath(IO.TtFileManager.ERootDir.Cache, IO.TtFileManager.ESystemDir.GraphicEffect);
            var file = path + hash.ToString() + TtGraphicsEffect.AssetExt;
            var xnd = new IO.TtXndHolder("TtEffect", 0, 0);

            var descAttr = new XndAttribute(xnd.RootNode.mCoreObject.GetOrAddAttribute("Desc", 0, 0, true));
            using (var ar = descAttr.GetWriter(30))
            {
                ar.Write(Desc);
            }

            xnd.SaveXnd(file);
        }
        public void DeleteReferencedShaders()
        {
            Desc.DeleteReferencedShaders();
        }
        public static TtEffectDesc LoadEffectDesc(string file)
        {
            //var path = TtEngine.Instance.FileManager.GetPath(IO.TtFileManager.ERootDir.Cache, IO.TtFileManager.ESystemDir.Effect);
            //var file = path + hash.ToString() + TtEffect.AssetExt;
            using (var xnd = IO.TtXndHolder.LoadXnd(file))
            {
                var descAttr = xnd.RootNode.mCoreObject.TryGetAttribute("Desc");
                IO.ISerializer desc;
                using (var ar = descAttr.GetReader(null))
                {
                    IO.SerializerHelper.Read(ar, out desc, null);
                }
                var effectDesc = desc as TtEffectDesc;
                if (effectDesc == null)
                    return null;
                return effectDesc;
            }
        }
        public static async Thread.Async.TtTask<TtGraphicsEffect> LoadGraphicsEffect(Hash160 hash, TtGraphicsShadingEnv shading, TtMaterial material, TtMdfQueueBase mdf)
        {
            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            var path = TtEngine.Instance.FileManager.GetPath(IO.TtFileManager.ERootDir.Cache, IO.TtFileManager.ESystemDir.GraphicEffect);
            var file = path + hash.ToString() + TtGraphicsEffect.AssetExt;

            TtGraphicsEffect result = null;
            using (var xnd = IO.TtXndHolder.LoadXnd(file))
            {
                if (xnd == null)
                    return null;

                result = await TtEngine.Instance.EventPoster.Post((Thread.Async.FPostEvent<TtGraphicsEffect>)((state) =>
                {
                    XndAttribute descAttr;
                    unsafe
                    {
                        descAttr = xnd.RootNode.mCoreObject.TryGetAttribute("Desc");
                        if (descAttr.IsValidPointer == false)
                            return null;
                    }

                    var effect = new TtGraphicsEffect();
                    IO.ISerializer desc;
                    using (var ar = descAttr.GetReader(effect))
                    {
                        IO.SerializerHelper.Read(ar, out desc, effect);
                    }
                    var effectDesc = desc as TtEffectDesc;
                    if (effectDesc == null)
                        return null;

                    if (effectDesc.EffectVersion != TtEffectDesc.CurrentEffectVersion)
                        return null;

                    var shadingCode = Editor.ShaderCompiler.TtShaderCodeManager.Instance.GetShaderCode(shading.CodeName);
                    if (rc.GlobalEnvHash != effectDesc.GlobalEnvHash ||
                            shadingCode.CodeHash != effectDesc.CodeHash ||
                            material.GetHash() != effectDesc.MaterialHash ||
                            mdf.GetHash() != effectDesc.MdfQueueHash)
                    {
                        // Version mismatch, delete stale shader cache files
                        effectDesc.DeleteReferencedShaders();
                        return null;
                    }

                    effect.Desc = effectDesc;

                    // Load shaders from cache by hash
                    if (effectDesc.ASHash != Hash160.Emtpy)
                    {
                        effect.DescAS = Editor.ShaderCompiler.TtHLSLCompiler.LoadShaderFromCache(effectDesc.ASHash, NxRHI.EShaderType.SDT_AmplificationShader);
                        if (effect.DescAS == null)
                            return null;
                    }
                    if (effectDesc.MSHash != Hash160.Emtpy)
                    {
                        effect.DescMS = Editor.ShaderCompiler.TtHLSLCompiler.LoadShaderFromCache(effectDesc.MSHash, NxRHI.EShaderType.SDT_MeshShader);
                        if (effect.DescMS == null)
                            return null;
                    }
                    if (effect.DescMS == null)
                    {
                        if (effectDesc.VSHash != Hash160.Emtpy)
                        {
                            effect.DescVS = Editor.ShaderCompiler.TtHLSLCompiler.LoadShaderFromCache(effectDesc.VSHash, NxRHI.EShaderType.SDT_VertexShader);
                            if (effect.DescVS == null)
                                return null;
                        }
                        else
                        {
                            return null;
                        }
                    }
                    if (effectDesc.PSHash != Hash160.Emtpy)
                    {
                        effect.DescPS = Editor.ShaderCompiler.TtHLSLCompiler.LoadShaderFromCache(effectDesc.PSHash, NxRHI.EShaderType.SDT_PixelShader);
                        if (effect.DescPS == null)
                            return null;
                    }
                    else
                    {
                        return null;
                    }

                    return effect;
                }), Thread.Async.EAsyncTarget.AsyncIO);

                if (result == null)
                    return null;
            }

            NxRHI.TtShader AmplificationShader = null;
            NxRHI.TtShader MeshShader = null;
            NxRHI.TtShader VertexShader = null;
            NxRHI.TtShader PixelShader = null;
            if (rc.RhiType == NxRHI.ERhiType.RHI_GL)
            {
                bool created = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    VertexShader = rc.CreateShader(result.DescVS);
                    if (VertexShader == null)
                        return false;
                    PixelShader = rc.CreateShader(result.DescPS);
                    if (PixelShader == null)
                        return false;
                    return true;
                }, Thread.Async.EAsyncTarget.Rhi);
                if (created == false)
                    return null;
            }
            else
            {
                if (result.DescAS != null)
                    AmplificationShader = rc.CreateShader(result.DescAS);
                if (result.DescMS != null)
                    MeshShader = rc.CreateShader(result.DescMS);
                else
                {
                    VertexShader = rc.CreateShader(result.DescVS);
                    if (VertexShader == null)
                        return null;
                }
                PixelShader = rc.CreateShader(result.DescPS);
                if (PixelShader == null)
                    return null;
            }

            NxRHI.TtInputLayout InputLayout = null;
            unsafe
            {
                var layoutDesc = new NxRHI.TtInputLayoutDesc(IMesh.CreateInputLayoutDesc(result.Desc.InputStreams));
                if (result.DescVS != null)
                    layoutDesc.mCoreObject.SetShaderDesc(result.DescVS.mCoreObject);
                InputLayout = TtEngine.Instance.GfxDevice.RenderContext.CreateInputLayout(layoutDesc);
                if (InputLayout == null)
                {
                    System.Diagnostics.Debug.Assert(false);
                }

                result.ShaderEffect = rc.CreateShaderEffect(AmplificationShader, MeshShader, VertexShader, PixelShader, hash.ToString());
                if (result.ShaderEffect == null)
                    return null;
                result.ShaderEffect.mCoreObject.BindInputLayout(InputLayout.mCoreObject);
            }

            var dbg_name = $"{shading},{material.AssetName},{Rtti.TtTypeDesc.TypeOf(mdf.GetType()).TypeString}";
            MeshShader?.SetDebugName($"MS:{dbg_name}");
            VertexShader?.SetDebugName($"VS:{dbg_name}");
            PixelShader.SetDebugName($"PS:{dbg_name}");
            result.ShaderEffect.DebugName = dbg_name;
            if (await LinkShaders(result) == false)
                return null;

            result.Desc.EffectHash = hash;
            result.ShadingEnv = shading;
            return result;
        }
        public static async Thread.Async.TtTask<TtGraphicsEffect> CreateGraphicsEffect(TtGraphicsShadingEnv shading, TtShadingEnv.FPermutationId permutationId, TtMaterial material, TtMdfQueueBase mdf)
        {
            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            var result = new TtGraphicsEffect();
            var shadingCode = Editor.ShaderCompiler.TtShaderCodeManager.Instance.GetShaderCode(shading.CodeName);
            if (shadingCode == null)
                return null;

            result.Desc.GlobalEnvHash = Hash160.CreateHash160(rc.GlobalEnvDefines.ToString());
            result.Desc.CodeHash = shadingCode.CodeHash;
            result.Desc.MaterialHash = material.GetHash();
            result.Desc.MdfQueueHash = mdf.GetHash();
            result.Desc.MaterialName = material.AssetName;
            result.Desc.MdfQueueType = Rtti.TtTypeDesc.TypeOf(mdf.GetType()).TypeString;
            result.Desc.ShadingType = Rtti.TtTypeDesc.TypeOf(shading.GetType()).TypeString;
            result.ShadingEnv = shading;

            var defines = new NxRHI.TtShaderDefinitions();
            shading.GetShaderDefines(in permutationId, defines);

            var cfg = TtEngine.Instance.Config;
            result.DescAS = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                compilier.MdfQueue = mdf;
                return compilier.CompileShader(shading.CodeName.Address, "AS_Main", NxRHI.EShaderType.SDT_AmplificationShader,
                    shading, permutationId, material, mdf.GetType(), defines, null, null, TtEngine.Instance.Config.IsDebugShader);
            }, Thread.Async.EAsyncTarget.AsyncIO);

            result.DescMS = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                compilier.MdfQueue = mdf;
                return compilier.CompileShader(shading.CodeName.Address, "MS_Main", NxRHI.EShaderType.SDT_MeshShader,
                    shading, permutationId, material, mdf.GetType(), defines, null, null, TtEngine.Instance.Config.IsDebugShader);
            }, Thread.Async.EAsyncTarget.AsyncIO);

            if (result.DescMS == null)  
            {
                result.DescVS = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                    compilier.MdfQueue = mdf;
                    return compilier.CompileShader(shading.CodeName.Address, "VS_Main", NxRHI.EShaderType.SDT_VertexShader,
                        shading, permutationId, material, mdf.GetType(), defines, null, null, TtEngine.Instance.Config.IsDebugShader);
                }, Thread.Async.EAsyncTarget.AsyncIO);
                if (result.DescVS == null)
                    return null;
            }

            result.DescPS = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                compilier.MdfQueue = mdf;
                return compilier.CompileShader(shading.CodeName.Address, "PS_Main", NxRHI.EShaderType.SDT_PixelShader, 
                    shading, permutationId, material, mdf.GetType(), defines, null, null, TtEngine.Instance.Config.IsDebugShader);
            }, Thread.Async.EAsyncTarget.AsyncIO);
            if (result.DescPS == null)
                return null;

            // Record shader hashes in effect desc
            if (result.DescAS != null)
                result.Desc.ASHash = result.DescAS.RhiDataHash;
            if (result.DescMS != null)
                result.Desc.MSHash = result.DescMS.RhiDataHash;
            if (result.DescVS != null)
                result.Desc.VSHash = result.DescVS.RhiDataHash;
            result.Desc.PSHash = result.DescPS.RhiDataHash;

            NxRHI.TtShader AmplificationShader = null;
            NxRHI.TtShader MeshShader = null;
            NxRHI.TtShader VertexShader = null;
            NxRHI.TtShader PixelShader = null;
            if (rc.RhiType == NxRHI.ERhiType.RHI_GL)
            {
                bool created = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    VertexShader = rc.CreateShader(result.DescVS);
                    if (VertexShader == null)
                        return false;
                    PixelShader = rc.CreateShader(result.DescPS);
                    if (PixelShader == null)
                        return false;
                    return true;
                }, Thread.Async.EAsyncTarget.Rhi);
                if (created == false)
                    return null;
            }
            else
            {
                if (result.DescAS != null)
                    AmplificationShader = rc.CreateShader(result.DescAS);
                if (result.DescMS != null)
                    MeshShader = rc.CreateShader(result.DescMS);
                else
                {
                    VertexShader = rc.CreateShader(result.DescVS);
                    if (VertexShader == null)
                        return null;
                }
                PixelShader = rc.CreateShader(result.DescPS);
                if (PixelShader == null)
                    return null;
            }

            NxRHI.TtInputLayout InputLayout = null;
            unsafe
            {
                uint inputStreams = 0;
                mdf.mCoreObject.GetInputStreams(ref inputStreams);
                var layoutDesc = new NxRHI.TtInputLayoutDesc(IMesh.CreateInputLayoutDesc(inputStreams));
                if (result.DescVS != null)
                    layoutDesc.mCoreObject.SetShaderDesc(result.DescVS.mCoreObject);
                InputLayout = TtEngine.Instance.GfxDevice.RenderContext.CreateInputLayout(layoutDesc);

                result.Desc.InputStreams = inputStreams;

                var hash = TtEffectManager.GetShaderHash(shading, material, mdf);
                result.ShaderEffect = rc.CreateShaderEffect(AmplificationShader, MeshShader, VertexShader, PixelShader, hash.ToString());
                if (result.ShaderEffect == null)
                    return null;
                result.ShaderEffect.mCoreObject.BindInputLayout(InputLayout.mCoreObject);
            }
            if (await LinkShaders(result) == false)
                return null;

            var dbg_name = $"{shading},{material.AssetName},{Rtti.TtTypeDesc.TypeOf(mdf.GetType()).TypeString}";
            MeshShader?.SetDebugName($"MS:{dbg_name}");
            VertexShader?.SetDebugName($"VS:{dbg_name}");
            PixelShader.SetDebugName($"PS:{dbg_name}");
            result.ShaderEffect.DebugName = dbg_name;
            return result;
        }
        public async Thread.Async.TtTask<bool> RefreshEffect(TtMaterial material)
        {
            {
                var path = TtEngine.Instance.FileManager.GetPath(IO.TtFileManager.ERootDir.Cache, IO.TtFileManager.ESystemDir.GraphicEffect);
                var file = path + this.Desc.EffectHash.ToString() + TtGraphicsEffect.AssetExt;
                if (IO.TtFileManager.FileExists(file))
                    IO.TtFileManager.DeleteFile(file);
                // Delete old referenced shader cache files
                DeleteReferencedShaders();
            }

            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            var defines = new NxRHI.TtShaderDefinitions();
            //var type = Rtti.TtTypeDescManager.Instance.GetTypeFromString(Desc.ShadingType);
            //if (type == null)
            //    return false;
            //var shading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv(type);
            var shading = this.ShadingEnv;
            if (shading == null)
                return false;
            shading.GetShaderDefines(Desc.PermutationId, defines);

            var mdfType = Rtti.TtTypeDesc.TypeOf(Desc.MdfQueueType);
            if (mdfType == null)
                return false;
            var mdf = Rtti.TtTypeDescManager.CreateInstance(mdfType) as Pipeline.Shader.TtMdfQueueBase;
            if (mdf == null)
                return false;

            mdf.Initialize(null);
            this.Desc.MaterialHash = material.GetHash();
            this.Desc.MdfQueueHash = mdf.GetHash();

            NxRHI.TtShaderDesc descVS = null;
            var descAS = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                compilier.MdfQueue = mdf;
                return compilier.CompileShader(shading.CodeName.Address, "AS_Main", NxRHI.EShaderType.SDT_AmplificationShader,
                    shading, shading.CurrentPermutationId, material, mdfType.SystemType, defines, null, null, TtEngine.Instance.Config.IsDebugShader);
            }, Thread.Async.EAsyncTarget.AsyncIO);
            // 原来写的是 if (descAS == null) 才赋值, 导致 AS 编译成功后 DescAS 永远停在旧值;
            // 与下面 MS 的分支语义对齐: 成功即替换, 失败则清空。
            this.DescAS = descAS;
            
            var descMS = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                compilier.MdfQueue = mdf;
                return compilier.CompileShader(shading.CodeName.Address, "MS_Main", NxRHI.EShaderType.SDT_MeshShader,
                    shading, shading.CurrentPermutationId, material, mdfType.SystemType, defines, null, null, TtEngine.Instance.Config.IsDebugShader);
            }, Thread.Async.EAsyncTarget.AsyncIO);
            if (descMS == null)
            {
                descVS = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                    compilier.MdfQueue = mdf;
                    return compilier.CompileShader(shading.CodeName.Address, "VS_Main", NxRHI.EShaderType.SDT_VertexShader,
                        shading, shading.CurrentPermutationId, material, mdfType.SystemType, defines, null, null, TtEngine.Instance.Config.IsDebugShader);
                }, Thread.Async.EAsyncTarget.AsyncIO);
                if (descVS == null)
                    return false;
                this.DescVS = descVS;
            }
            else
            {
                this.DescMS = descMS;
            }

            var descPS = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                var compilier = new Editor.ShaderCompiler.TtHLSLCompiler();
                compilier.MdfQueue = mdf;
                return compilier.CompileShader(shading.CodeName.Address, "PS_Main", NxRHI.EShaderType.SDT_PixelShader, 
                    shading, shading.CurrentPermutationId, material, mdfType.SystemType, defines, null, null, TtEngine.Instance.Config.IsDebugShader);
            }, Thread.Async.EAsyncTarget.AsyncIO);
            if (descPS == null)
                return false;

            this.DescPS = descPS;

            // Record new shader hashes
            if (DescAS != null)
                Desc.ASHash = DescAS.RhiDataHash;
            if (DescMS != null)
                Desc.MSHash = DescMS.RhiDataHash;
            if (DescVS != null)
                Desc.VSHash = DescVS.RhiDataHash;
            Desc.PSHash = DescPS.RhiDataHash;

            NxRHI.TtShader AmplificationShader = null;
            NxRHI.TtShader MeshShader = null;
            NxRHI.TtShader VertexShader = null;
            if (DescAS != null)
                AmplificationShader = rc.CreateShader(DescAS);
            if (DescMS != null)
                MeshShader = rc.CreateShader(DescMS);
            else
            {
                VertexShader = rc.CreateShader(DescVS);
                if (VertexShader == null)
                    return false;
            }
            var PixelShader = rc.CreateShader(DescPS);
            if (PixelShader == null)
                return false;

            NxRHI.TtInputLayout InputLayout = null;
            unsafe
            {
                uint inputSteams = 0;
                mdf.mCoreObject.GetInputStreams(ref inputSteams);

                var layoutDesc = new NxRHI.TtInputLayoutDesc(IMesh.CreateInputLayoutDesc(inputSteams));
                if (DescVS != null)
                    layoutDesc.mCoreObject.SetShaderDesc(DescVS.mCoreObject);
                InputLayout = TtEngine.Instance.GfxDevice.RenderContext.CreateInputLayout(layoutDesc);
                
                Desc.InputStreams = inputSteams;
            }

            var hash = TtEffectManager.GetShaderHash(shading, material, mdf);
            ShaderEffect = rc.CreateShaderEffect(AmplificationShader, MeshShader, VertexShader, PixelShader, hash.ToString());
            if (ShaderEffect == null)
                return false;
            // ShaderEffect 换成了新对象, 之前解析出来的 binder 索引全部作废。
            // TtShaderBinderIndexer.UpdateBindResouce 只在首次绑定时解析(mEffect != null 就 return),
            // GetTypedBindIndexer 也只在 mBindIndexer == null 时才重建, 所以必须在这里丢弃,
            // 否则 Compile 之后 cb/SRV 仍按旧 shader 的槽位绑定, 会整体错位。
            mBindIndexer?.Dispose();
            mBindIndexer = null;
            ShaderEffect.mCoreObject.BindInputLayout(InputLayout.mCoreObject);
            if (await LinkShaders(this) == false)
                return false;

            var dbg_name = $"{shading},{material.AssetName},{Rtti.TtTypeDesc.TypeOf(mdf.GetType()).TypeString}";
            MeshShader?.SetDebugName($"MS:{dbg_name}");
            VertexShader?.SetDebugName($"VS:{dbg_name}");
            PixelShader.SetDebugName($"PS:{dbg_name}");
            ShaderEffect.DebugName = dbg_name;
            return true;
        }
        private static async System.Threading.Tasks.Task<bool> LinkShaders(TtGraphicsEffect result)
        {
            //result.GraphicsEffect.mCoreObject.LinkShaders();
            return true;
        }

        protected NxRHI.TtShader.TtShaderBinderIndexer mBindIndexer;
        public NxRHI.TtShader.TtShaderBinderIndexer BindIndexer
        {
            get
            {
                GetTypedBindIndexer<NxRHI.TtShader.TtCommonShaderResourceIndexer>();
                return mBindIndexer;
            }
        }
        public T GetTypedBindIndexer<T>() where T : NxRHI.TtShader.TtShaderBinderIndexer, new()
        {
            if (mBindIndexer == null ||
                (mBindIndexer.GetType() != typeof(T) && typeof(T) != typeof(NxRHI.TtShader.TtCommonShaderResourceIndexer)))
            {
                mBindIndexer = new T();
                NxRHI.TtShader.TtShaderBinderIndexer.RemoveGlobalBinderIndexer(mBindIndexer);
                mBindIndexer.UpdateBindResouce(this.ShaderEffect);
            }
            return mBindIndexer as T;
        }
    }
    public class TtEffectManager : IDisposable
    {
        public TtGraphicsEffect DummyEffect;
        public async Thread.Async.TtTask<bool> Initialize(TtGfxDevice device)
        {
            var shading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtDummyShading>();
            DummyEffect = await this.GetGraphicEffect(shading, device.MaterialManager.ScreenMaterial, new Mesh.TtMdfStaticMesh());

            if (DummyEffect == null)
            {
                DummyEffect = await TtGraphicsEffect.CreateGraphicsEffect(shading,
                   new TtShadingEnv.FPermutationId(0), device.MaterialManager.ScreenMaterial, new Mesh.TtMdfStaticMesh());
            }
            if (DummyEffect == null)
            {
                System.Diagnostics.Debug.Assert(false, "Failed to create dummy effect");
                return false;
            }

            TtCoreShaderBinder.InitializeCoreBinder(DummyEffect.ShaderEffect);
            return true;
        }
        public void Dispose()
        {
            //System.Diagnostics.Debug.Assert(mCreatingSession.mSessions.Count == 0);
            foreach (var i in GraphicsEffects)
            {
                i.Value.Dispose();
            }
            GraphicsEffects.Clear();
            foreach (var i in ComputeEffects)
            {
                i.Value.Dispose();
            }
            ComputeEffects.Clear();
            foreach (var i in RayTracingEffects)
            {
                i.Value.Dispose();
            }
            RayTracingEffects.Clear();
            DummyEffect = null;
            TtCoreShaderBinder.FinalCleanup();
        }
        private Thread.TtAwaitSessionManager<Hash160, TtGraphicsEffect> mGraphicsCreatingSession = new Thread.TtAwaitSessionManager<Hash160, TtGraphicsEffect>();
        private Thread.TtAwaitSessionManager<Hash160, TtComputeEffect> mComputeCreatingSession = new Thread.TtAwaitSessionManager<Hash160, TtComputeEffect>();
        private Thread.TtAwaitSessionManager<Hash160, TtRayTracingEffect> mRayTracingCreatingSession = new Thread.TtAwaitSessionManager<Hash160, TtRayTracingEffect>();
        public Dictionary<Hash160, TtGraphicsEffect> GraphicsEffects { get; } = new Dictionary<Hash160, TtGraphicsEffect>();
        public Dictionary<Hash160, NxRHI.TtComputeEffect> ComputeEffects { get; } = new Dictionary<Hash160, NxRHI.TtComputeEffect>();
        public Dictionary<Hash160, NxRHI.TtRayTracingEffect> RayTracingEffects { get; } = new Dictionary<Hash160, NxRHI.TtRayTracingEffect>();
        public NxRHI.TtComputeEffect TryGetComputeEffect(Hash160 hash)
        {
            lock (ComputeEffects)
            {
                NxRHI.TtComputeEffect result;
                if (ComputeEffects.TryGetValue(hash, out result))
                    return result;

                return null;
            }
        }
        public TtGraphicsEffect TryGetGraiphicEffect(Hash160 hash)
        {
            lock (GraphicsEffects)
            {
                TtGraphicsEffect result;
                if (GraphicsEffects.TryGetValue(hash, out result))
                    return result;

                return null;
            }
        }
        public TtRayTracingEffect TryGetRayTracingEffect(Hash160 hash)
        {
            NxRHI.TtRayTracingEffect result;
            lock (RayTracingEffects)
            {
                if (RayTracingEffects.TryGetValue(hash, out result))
                    return result;
            }
            return null;
        }
        public static Hash160 GetShaderHash(TtShadingEnv shading, TtMaterial material, TtMdfQueueBase mdf)
        {
            //var caps = new IRenderContextCaps();
            //TtEngine.Instance.GfxDevice.RenderContext.mCoreObject.GetRenderContextCaps(ref caps);
            //return Hash160.CreateHash160($"{shading},{material.AssetName},{mdf},{caps}");
            return Hash160.CreateHash160($"{TtEngine.Instance.GfxDevice.RenderContext.GlobalEnvHash},{shading},{material.AssetName},{mdf}");
        }
        public Dictionary<Hash160, TtGraphicsEffect> MaterialEditingEffects { get; } = new Dictionary<Hash160, TtGraphicsEffect>();
        public async Thread.Async.TtTask<TtGraphicsEffect> GetGraphicEffect(TtGraphicsShadingEnv shading, TtMaterial material, TtMdfQueueBase mdf)
        {
            TtGraphicsEffect result = null;
            Hash160 hash = new Hash160();
            if (material.IsEditingMaterial)
            {
                hash = GetShaderHash(shading, material, mdf);
                if (MaterialEditingEffects.TryGetValue(hash, out result))
                {
                    if (result.Desc.MaterialHash != material.MaterialHash)
                    {
                        await result.RefreshEffect(material);
                    }
                    return result;
                }
            }
            result = await GetGraphicEffectImpl(shading, material, mdf);
            if (material.IsEditingMaterial)
            {
                TtGraphicsEffect nr = null;
                if (MaterialEditingEffects.TryGetValue(hash, out nr))
                {
                    return nr;
                }
                result = result?.UnsafeCloneForEditor();
                if (result != null)
                    MaterialEditingEffects.Add(hash, result);
                return result;
            }
            return result;
        }
        public void RemoveEditingMaterial(RName material)
        {
            var rmv = new List<Hash160>();
            foreach (var i in MaterialEditingEffects)
            {
                if (i.Value.Desc.MaterialName == material)
                {
                    rmv.Add(i.Key);
                }
            }
            foreach (var i in rmv)
            {
                MaterialEditingEffects.Remove(i);
            }
        }
        private async Thread.Async.TtTask<TtGraphicsEffect> GetGraphicEffectImpl(TtGraphicsShadingEnv shading, TtMaterial material, TtMdfQueueBase mdf)
        {
            TtGraphicsEffect result = null;
            //if (material.IsEditingMaterial)
            //{
            //    result = await UEffect.CreateEffect(shading, shading.mCurrentPermutationId, material, mdf);
            //    return result;
            //}

            var hash = GetShaderHash(shading, material, mdf);
            result = TryGetGraiphicEffect(hash);
            if (result != null)
            {
                if (result.Desc.MaterialHash != material.MaterialHash)
                {
                    await result.RefreshEffect(material);
                }
                return result;
            }
            
            Thread.TtSemaphore smp;
            var session = mGraphicsCreatingSession.GetOrNewSession(hash, out smp);
            if (smp != null)
            {
                await smp.Await();
                return session.Result;
            }

            //尚未发生异步，这时候克隆出来shading，确保后续异步过程中shading的状态不会被外部修改
            shading = shading.Clone() as TtGraphicsShadingEnv;
            try
            {
                result = await TtGraphicsEffect.LoadGraphicsEffect(hash, shading, material, mdf);
                if (result != null)
                {
                    if (result.DescMS != null && TtEngine.Instance.GfxDevice.RenderContext.DeviceCaps.IsSupportMeshShader == false)
                    {
                        return null;
                    }
                    if (GraphicsEffects.ContainsKey(hash) == false)
                    {
                        lock (GraphicsEffects)
                        {
                            GraphicsEffects[hash] = result;
                        }
                        return result;
                    }
                    else
                    {
                        result = GraphicsEffects[hash];
                        return result;
                    }
                }

                result = await TtGraphicsEffect.CreateGraphicsEffect(shading, shading.mCurrentPermutationId, material, mdf);
                if (result != null)
                {
                    result.Desc.EffectHash = hash;
                    result.Desc.PermutationId = shading.mCurrentPermutationId;
                    //if (material.IsEditingMaterial == false)
                    {
                        await TtEngine.Instance.EventPoster.Post((state) =>
                        {
                            result.SaveTo(hash);
                            return true;
                        }, Thread.Async.EAsyncTarget.AsyncIO);
                    }

                    if (result.DescMS != null && TtEngine.Instance.GfxDevice.RenderContext.DeviceCaps.IsSupportMeshShader == false)
                    {
                        return null;
                    }

                    if (GraphicsEffects.ContainsKey(hash) == false)
                    {
                        lock (GraphicsEffects)
                        {
                            GraphicsEffects[hash] = result;
                        }
                        return result;
                    }
                    else
                    {
                        result = GraphicsEffects[hash];
                        return result;
                    }
                }
                else
                {
                    result = null;
                    return result;
                }
            }
            finally
            {
                session.FinishSession(hash, result);
            }
        }
        //需要逐渐被TtComputeShadingEnv替换
        public async Thread.Async.TtTask<NxRHI.TtComputeEffect> GetComputeEffect(RName shaderName, string entry, NxRHI.EShaderType type,
            Graphics.Pipeline.Shader.TtComputeShadingEnv shadingEnv, NxRHI.TtShaderDefinitions defines, 
            Editor.ShaderCompiler.TtHLSLInclude incProvider, string sm = null, bool bDebugShader = true)
        {
            var shader = shaderName.Address;
            var hashStr = shaderName.Address;
            hashStr += entry;
            if (shadingEnv != null)
                hashStr += shadingEnv.ToString();
            if (defines != null)
                hashStr += defines.ToString();
            hashStr += TtEngine.Instance.GfxDevice.RenderContext.GlobalEnvHash.ToString();
            hashStr += Editor.ShaderCompiler.TtShaderCodeManager.Instance.GetShaderCode(shaderName).CodeHash;
            var hash = Hash160.CreateHash160(hashStr);
            NxRHI.TtComputeEffect result = TryGetComputeEffect(hash);
            if (result != null)
            {
                return result;
            }
            Thread.TtSemaphore smp;
            var session = mComputeCreatingSession.GetOrNewSession(hash, out smp);
            if (smp != null)
            {
                await smp.Await();
                return session.Result;
            }

            //尚未发生异步，这时候克隆出来shading，确保后续异步过程中shading的状态不会被外部修改
            shadingEnv = shadingEnv.Clone() as TtComputeShadingEnv;
            try
            {
                result = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    return NxRHI.TtComputeEffect.Load(hash);
                }, Thread.Async.EAsyncTarget.AsyncIO);
                if (result != null)
                {
                    if (ComputeEffects.ContainsKey(hash) == false)
                    {
                        lock (ComputeEffects)
                        {
                            ComputeEffects[hash] = result;
                        }
                        return result;
                    }
                    else
                    {
                        result = ComputeEffects[hash];
                        return result;
                    }
                }
                var rc = TtEngine.Instance.GfxDevice.RenderContext;
                var compiler = new Editor.ShaderCompiler.TtHLSLCompiler();
                compiler.MdfQueue = null;
                if (defines == null)
                {
                    defines = new NxRHI.TtShaderDefinitions();
                }
                if (shadingEnv != null)
                    shadingEnv.GetShaderDefines(shadingEnv.CurrentPermutationId, defines);
                var shaderDesc = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    return compiler.CompileShader(shader, entry, type, shadingEnv, shadingEnv.CurrentPermutationId, null, null, defines, incProvider, sm, bDebugShader);
                }, Thread.Async.EAsyncTarget.AsyncIO);
                if (shaderDesc == null)
                    return null;
                var csShader = rc.CreateShader(shaderDesc);
                if (csShader == null)
                    return null;

                result = TtEngine.Instance.GfxDevice.RenderContext.CreateComputeEffect(csShader);
                if (result != null)
                {
                    result.CSShaderHash = shaderDesc.RhiDataHash;
                    if (shadingEnv.IsOnlyBuildMode)
                    {
                        return result;
                    }

                    TtEngine.Instance.EventPoster.RunOn((state) =>
                    {
                        result.SaveTo(shaderName, hash);
                        return true;
                    }, Thread.Async.EAsyncTarget.AsyncIO);

                    if (ComputeEffects.ContainsKey(hash) == false)
                    {
                        lock (ComputeEffects)
                        {
                            ComputeEffects[hash] = result;
                        }
                        return result;
                    }
                    else
                    {
                        result = ComputeEffects[hash];
                        return result;
                    }
                }
                else
                {
                    result = null;
                    return result;
                }
            }
            finally
            {
                session?.FinishSession(hash, result);
            }
        }
        public async Thread.Async.TtTask<NxRHI.TtRayTracingEffect> GetRayTracingEffect(RName shaderName, string entry, 
            Graphics.Pipeline.Shader.TtRayTracingShadingEnv shadingEnv, NxRHI.TtShaderDefinitions defines,
            Editor.ShaderCompiler.TtHLSLInclude incProvider, string sm = null, bool bDebugShader = true)
        {
            var shader = shaderName.Address;
            var hashStr = shaderName.Address;
            hashStr += entry;
            if (shadingEnv != null)
                hashStr += shadingEnv.ToString();
            if (defines != null)
                hashStr += defines.ToString();
            hashStr += TtEngine.Instance.GfxDevice.RenderContext.GlobalEnvHash.ToString();
            hashStr += Editor.ShaderCompiler.TtShaderCodeManager.Instance.GetShaderCode(shaderName).CodeHash;
            var hash = Hash160.CreateHash160(hashStr);

            NxRHI.TtRayTracingEffect result = TryGetRayTracingEffect(hash);
            if (result != null)
                return result;

            Thread.TtSemaphore smp;
            var session = mRayTracingCreatingSession.GetOrNewSession(hash, out smp);
            if (smp != null)
            {
                await smp.Await();
                return session.Result;
            }
            //尚未发生异步，这时候克隆出来shading，确保后续异步过程中shading的状态不会被外部修改
            shadingEnv = shadingEnv.Clone() as Graphics.Pipeline.Shader.TtRayTracingShadingEnv;
            try
            {
                result = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    return NxRHI.TtRayTracingEffect.Load(hash); ;
                }, Thread.Async.EAsyncTarget.AsyncIO);
                //result = NxRHI.UComputeEffect.Load(hash);
                if (result != null)
                {
                    if (RayTracingEffects.ContainsKey(hash) == false)
                    {
                        lock (RayTracingEffects)
                        {
                            RayTracingEffects[hash] = result;
                        }
                        return result;
                    }
                    else
                    {
                        result = RayTracingEffects[hash];
                        return result;
                    }
                }
                var rc = TtEngine.Instance.GfxDevice.RenderContext;
                var compiler = new Editor.ShaderCompiler.TtHLSLCompiler();
                compiler.MdfQueue = null;
                if (defines == null)
                {
                    defines = new NxRHI.TtShaderDefinitions();
                }
                if (shadingEnv != null)
                    shadingEnv.GetShaderDefines(shadingEnv.CurrentPermutationId, defines);
                var shaderDesc = await TtEngine.Instance.EventPoster.Post((state) =>
                {
                    return compiler.CompileShader(shader, entry, NxRHI.EShaderType.SDT_RayTracing, shadingEnv, shadingEnv.CurrentPermutationId, null, null, defines, incProvider, sm, bDebugShader, "2021", true);
                }, Thread.Async.EAsyncTarget.AsyncIO);
                if (shaderDesc == null)
                    return null;

                NxRHI.TtRayTracingEffect.TtRTShaderLibDesc shaderLibDesc = null;
                var code = Editor.ShaderCompiler.TtShaderCodeManager.Instance.GetShaderCode(shaderName).SourceCode.TextCode;
                var start = code.IndexOf("/*<RTShaderLibDesc>");
                if (start >= 0)
                {
                    start += "/*<RTShaderLibDesc>".Length;
                    var end = code.IndexOf("<RTShaderLibDesc>*/", start);
                    if (end >= 0)
                    {
                        var descText = code.Substring(start, end - start);
                        shaderLibDesc = TtFileManager.LoadObjectFromJson<NxRHI.TtRayTracingEffect.TtRTShaderLibDesc>(descText);
                    }
                }
                if (shaderLibDesc == null)
                    return null;
                result = TtEngine.Instance.GfxDevice.RenderContext.CreateRayTracingEffect(shaderDesc, shaderLibDesc);
                if (result == null)
                    return null;
                result.RTShaderHash = shaderDesc.RhiDataHash;
                result.ShaderDesc = shaderDesc;
                result.ShaderLibDesc = shaderLibDesc;

                TtEngine.Instance.EventPoster.RunOn((state) =>
                {
                    result.SaveTo(shaderName, hash);
                    return true;
                }, Thread.Async.EAsyncTarget.AsyncIO);

                if (RayTracingEffects.ContainsKey(hash) == false)
                {
                    lock (RayTracingEffects)
                    {
                        RayTracingEffects[hash] = result;
                    }
                    return result;
                }
                else
                {
                    result = RayTracingEffects[hash];
                    return result;
                }
            }
            finally
            {
                session.FinishSession(hash, result);
            }
        }
    }
}
