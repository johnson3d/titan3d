#pragma once
#include "NxGpuDevice.h"
#include "NxShader.h"
#include "NxEffect.h"
#include "NxBuffer.h"
#include "NxGeomMesh.h"
#include "NxRHIDefine.h"

NS_BEGIN

namespace NxRHI
{
	class FVertexArray;
	class FGeomMesh;
	class IGpuPipeline;
	class IGraphicsEffect;
	class IRayTracingEffect;
	class FEffectBinder;
	class IGpuResource;
	class ICommandList;
	class IGpuDrawState;
	class IBindless;

	// 一次 draw/dispatch 内同一资源的不同 view 要求不同 layout 且子资源重叠时, 自动转换无法同时满足;
	// Whole 模式任何范围都算重叠, 需在创建期声明 FTextureDesc::LayoutTrack = LTM_PerSubresource
	class FBindLayoutValidator
	{
	public:
		void Check(IGpuBufferDataBase* resource, const FViewLayout& layout);
	private:
		struct FItem
		{
			IGpuBufferDataBase* Resource;
			FViewLayout Layout;
		};
		std::vector<FItem> Items;
	};

	// 按绑定 view 的 GetViewLayout() 自动转换底层资源, 并登记 cmd 资源引用与访问帧; bindless 逐项处理, sampler 跳过
	// validator 非空时检查同一次 draw 内的 layout 冲突
	void TransitionBindResource(ICommandList* cmdlist, const FShaderBinder* binder, IGpuResource* resource, bool bTryRenderPass, FBindLayoutValidator* validator = nullptr);

	class TR_CLASS()
		TMeshAtomDesc : public VIUnknown
	{
	public:
		TMeshAtomDesc()
		{
			AtomDesc.SetDefault();
		}
		TMeshAtomDesc(const FMeshAtomDesc& desc)
		{
			AtomDesc = desc;
		}
		FMeshAtomDesc AtomDesc;
		FMeshAtomDesc* GetAtomDescPtr() {
			return &AtomDesc;
		}
	};

	class TR_CLASS()
		TScissorRect : public VIUnknown
	{
	public:
		TScissorRect(const FScissorRect& desc)
		{
			ScissorRect = desc;
		}
		FScissorRect ScissorRect;
		FScissorRect* GetScissorRectPtr() {
			return &ScissorRect;
		}
	};

	class TR_CLASS()
		IGpuDraw : public VIUnknown
	{
	public:
		ENGINE_RTTI(IGpuDraw);
		virtual void BuildDrawcall(ICommandList* cmdlist) {}
		virtual void Commit(ICommandList * cmdlist, bool bRefResource) = 0;
		virtual UINT GetPrimitiveNum() = 0;
		virtual void ResetResources() = 0;

		typedef bool FOnVisit(EShaderBindType type, IGpuResource* resource);
		virtual void ForeachGpuResource(const std::function<FOnVisit>&fun) {

		}
		std::string					DebugName;
		inline void SetDebugName(const char* name) {
			DebugName = name;
		}
		const char* GetDebugName() {
			return DebugName.c_str();
		}
		virtual IBindless* CreateBindless(const char* name) const {
			return nullptr;
		}
		virtual IBindless* FindBindless(const char* name) const {
			return nullptr;
		}
	};
	class TR_CLASS()
		IGraphicDraw : public IGpuDraw
	{
	public:
		ENGINE_RTTI(IGraphicDraw);
		IGraphicDraw();
		~IGraphicDraw();
		virtual void ResetResources() override {
			BindResources.clear();
		}
		const FEffectBinder* FindBinder(const char* name) const;
		const FEffectBinder* FindBinder(EShaderBindType type, const char* name) const;
		bool BindResource(VNameString name, IGpuResource* resource);
		void BindResource(const FEffectBinder* binder, IGpuResource * resource);
		IGpuResource* FindGpuResource(VNameString name);
		virtual void Commit(ICommandList * cmdlist, bool bRefResource) override;
		void BindShaderEffect(IGpuDevice* device, IGraphicsEffect * effect);
		void BindPipeline(IGpuDevice * device, IGpuPipeline * pipe);
		IGraphicsEffect* GetGraphicsEffect();
		IGpuPipeline* GetPipeline();
		FGeomMesh* GetGeomMesh() {
			return Mesh;
		}
		void BindGeomMesh(IGpuDevice* device, FGeomMesh* pMesh);
		FVertexArray* GetAttachVertexArray() {
			return AttachVB;
		}
		void BindAttachVertexArray(FVertexArray* va)
		{
			AttachVB = va;
		}
		IIndirectArgView* GetIndirectDrawArgsView() {
			return IndirectDrawArgsView;
		}
		void BindIndirectDrawArgsView(IIndirectArgView* view, UINT offset);
		const FMeshAtomDesc* GetMeshAtomDesc() {
			if (AtomDesc != nullptr)
				return AtomDesc->GetAtomDescPtr();
			return Mesh->GetAtomDesc(MeshAtom, MeshLOD);
		}
		virtual UINT GetPrimitiveNum() override{
			auto desc = GetMeshAtomDesc();
			return desc->NumPrimitives * desc->NumInstances;
		}
		static int GetNumOfInstance() {
			return NumOfInstance;
		}
		virtual void ForeachGpuResource(const std::function<FOnVisit>& fun) override
		{
			for (auto& i : BindResources)
			{
				if (fun(i.first->BindType, i.second.Resource) == false)
					return;
			}
		}
		virtual IBindless* FindBindless(const char* name) const override{
			auto binder = FindBinder(name);
			if (binder == nullptr || binder->GetShaderBinder()->IsBindless() == false)
				return nullptr;
			auto iter = BindResources.find(binder);
			if (iter != BindResources.end())
			{
				return (IBindless*)iter->second.Resource;
			}
			return nullptr;
		}
		void SetMeshAtomDesc(const FMeshAtomDesc* desc);
		void SetScissorRect(const FScissorRect* rect);
	protected:
		// Build 期按各 view 的 layout 自动转换绑定资源与 IndirectDrawArgsView (pass 内收进 BeginBarriers)
		void TransitionBindResources(ICommandList* cmdlist);
	public:
		static std::atomic<int>		NumOfInstance;
		std::map<const FEffectBinder*, FBindResource>	BindResources;
		AutoRef<IGraphicsEffect>	ShaderEffect;
		AutoRef<IGpuPipeline>		Pipeline;
		AutoRef<FGeomMesh>			Mesh;
		AutoRef<FVertexArray>		AttachVB;
		AutoRef<IIndirectArgView>	IndirectDrawArgsView;
		
		UINT						IndirectDrawOffsetForArgs = 0;
		USHORT						DrawInstance = 1;
		BYTE						MeshAtom = 0;//Maybe: bit12
		BYTE						MeshLOD = 0;//Maybe: bit6
		UINT						ViewInstanceMask = 0;
		const IGpuDrawState*		GpuDrawState = nullptr;
		AutoRef<TMeshAtomDesc> AtomDesc;
		AutoRef<TScissorRect> ScissorRect;
	protected:
		void UpdateGpuDrawState(IGpuDevice* device, ICommandList* cmdlist, IRenderPass* rpass);
		virtual void OnGpuDrawStateUpdated() {}
		virtual void OnBindResource(const FEffectBinder* binder, FBindResource& resource) {}
	};
	class TR_CLASS()
		IComputeDraw : public IGpuDraw
	{
	public:
		ENGINE_RTTI(IComputeDraw);
		IComputeDraw()
		{
			NumOfInstance++;
		}
		~IComputeDraw()
		{
			NumOfInstance--;
		}
		virtual void ResetResources() override {
			BindResources.clear();
		}
		virtual void Commit(ICommandList * cmdlist, bool bRefResource) override;
		void BindShaderEffect(IComputeEffect* effect);
		IComputeEffect* GetComputeEffect() {
			return mEffect;
		}
		void SetDispatch(UINT x, UINT y, UINT z) {
			mDispatchX = x;
			mDispatchY = y;
			mDispatchZ = z;
		}
		void BindIndirectDispatchArgsView(IIndirectArgView* view) {
			IndirectDispatchArgsView = view;
		}
		const FShaderBinder* FindBinder(EShaderBindType type, const char* name) const;
		const FShaderBinder* FindBinder(const char* name) const;
		bool BindResource(EShaderBindType type, VNameString name, IGpuResource* resource);
		void BindResource(const FShaderBinder* binder, IGpuResource* resource);
		IGpuResource* FindGpuResource(EShaderBindType type, VNameString name);

		virtual UINT GetPrimitiveNum() override{
			return mDispatchX * mDispatchY * mDispatchZ;
		}
		virtual void ForeachGpuResource(const std::function<FOnVisit>& fun) override
		{
			for (auto& i : BindResources)
			{
				if (fun(i.first->Type, i.second.Resource) == false)
					return;
			}
		}
		virtual IBindless* FindBindless(const char* name) const override {
			auto binder = FindBinder(name);
			if (binder == nullptr || binder->IsBindless() == false)
				return nullptr;
			auto iter = BindResources.find(binder);
			if (iter != BindResources.end())
			{
				return (IBindless*)iter->second.Resource;
			}
			return nullptr;
		}
	public:
		static int GetNumOfInstance() {
			return NumOfInstance;
		}
		static std::atomic<int>		NumOfInstance;
		UINT					mDispatchX = 0;
		UINT					mDispatchY = 0;
		UINT					mDispatchZ = 0;
		AutoRef<IComputeEffect>	mEffect;
		AutoRef<IIndirectArgView>	IndirectDispatchArgsView;
		std::map<const FShaderBinder*, FBindResource>	BindResources;
	protected:
		virtual void OnBindResource(const FShaderBinder* binder, FBindResource& resource) {}
	};

	class TR_CLASS()
		IRayTracingDraw : public IGpuDraw
	{
	public:
		AutoRef<IRayTracingEffect>	ShaderEffect;
		AutoRef<IGpuPipeline>		Pipeline;
		virtual UINT GetPrimitiveNum() override
		{
			return 1;
		}
		virtual void ResetResources() override {
			
		}

		void BindShaderEffect(IRayTracingEffect* effect);
		IRayTracingEffect* GetShaderEffect() {
			return ShaderEffect;
		}
		void SetRayGenDispatch(UINT w, UINT h, UINT d)
		{
			Width = w;
			Height = h;
			Depth = w;
		}
		const FShaderBinder* FindBinder(EShaderBindType type, const char* name) const;
		const FShaderBinder* FindBinder(const char* name) const;
		bool BindResource(EShaderBindType type, VNameString name, IGpuResource* resource);
		void BindResource(const FShaderBinder* binder, IGpuResource* resource);
		virtual IBindless* FindBindless(const char* name) const override {
			auto binder = FindBinder(name);
			if (binder == nullptr || binder->IsBindless() == false)
				return nullptr;
			auto iter = BindResources.find(binder);
			if (iter != BindResources.end())
			{
				return (IBindless*)iter->second.Resource;
			}
			return nullptr;
		}
	protected:
		virtual void OnBindResource(const FShaderBinder* binder, FBindResource& resource) {}
	public:
		UINT Width;
		UINT Height;
		UINT Depth;
		std::map<const FShaderBinder*, FBindResource>	BindResources;
	};
	enum TR_ENUM()
		ECopyDrawMode
	{
		CDM_Buffer2Buffer,
			CDM_Texture2Texture,
			CDM_Buffer2Texture,
			CDM_Texture2Buffer,
	};
	class TR_CLASS()
		ICopyDraw : public IGpuDraw
	{
	public:
		ENGINE_RTTI(ICopyDraw);
		ICopyDraw()
		{
			NumOfInstance++;
		}
		~ICopyDraw()
		{
			NumOfInstance--;
		}
		virtual void ResetResources() override {
			mSrc = nullptr;
			mDest = nullptr;
		}
		virtual void Commit(ICommandList * cmdlist, bool bRefResource) override;
		void BindBufferSrc(IBuffer* res);
		void BindBufferDest(IBuffer* res);
		void BindTextureSrc(ITexture* res);
		void BindTextureDest(ITexture* res);
		
		virtual UINT GetPrimitiveNum() override{
			return 1;
		}
		FSubResourceFootPrint* GetFootPrint() {
			return &FootPrint;
		}
	public:
		static int GetNumOfInstance() {
			return NumOfInstance;
		}
		static std::atomic<int>		NumOfInstance;
		ECopyDrawMode Mode = ECopyDrawMode::CDM_Buffer2Buffer;
		AutoRef<IGpuBufferDataBase>	mSrc;
		AutoRef<IGpuBufferDataBase>	mDest;
		UINT SrcSubResource = 0;
		UINT DestSubResource = 0;

		UINT DstX = 0;
		UINT DstY = 0;
		UINT DstZ = 0;
		
		FSubResourceFootPrint FootPrint{};
	};

	class TR_CLASS()
		IActionDraw : public IGpuDraw
	{
	public:
		TR_CALLBACK(SV_CallConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)
		virtual void ResetResources() override {
			
		}
		typedef void(*FOnActionDraw)(ICommandList* cmdlist, void* arg);
		TR_MEMBER(SV_NoBind)
		TitanBinding::ManagedCallback<void(ICommandList*, void*)> ManagedAction;
		TR_MEMBER(SV_ManagedContext = ManagedAction)
		FOnActionDraw OnActionDraw = nullptr;
		void* Arg = nullptr;
		virtual void Commit(ICommandList* cmdlist, bool bRefResource) override
		{
			if (auto callback = ManagedAction.Acquire())
				(*callback)(cmdlist, Arg);
			else if (OnActionDraw != nullptr)
			{
				OnActionDraw(cmdlist, Arg);
			}
		}
		virtual UINT GetPrimitiveNum() override { return 0; }
	};

	// PushBarrier 时 tracker 已记账到 ToState, Commit 时按记下的各段源状态发 barrier
	struct FBarrierDesc
	{
		struct FSegment
		{
			FSubresourceRange Range;
			EGpuResourceState FromState;
		};
		AutoRef<IGpuBufferDataBase> Buffer;
		FSubresourceRange Range;
		EGpuResourceState ToState = EGpuResourceState::GRS_Undefine;
		std::vector<FSegment> Segments;
	};

	class IBarriersDraw : public IGpuDraw
	{
	public:
		VSLLock mLocker;
		std::vector<FBarrierDesc> Barriers;
		void PushBarrier(IGpuBufferDataBase* buffer, const FSubresourceRange& range, EGpuResourceState state);
		virtual void Commit(ICommandList* cmdlist, bool bRefResource) override;
		virtual UINT GetPrimitiveNum() override
		{
			return 0;
		}
		virtual void ResetResources() override
		{

		}
		void OnBeginPass(ICommandList* cmdlist);
		void OnEndPass(ICommandList* cmdlist);
		int Step = 0;
	};

	class IRenderPassCopyDraw : public IGpuDraw
	{
	public:
		VSLLock mLocker;
		std::vector<AutoRef<ICopyDraw>> CopyDraws;
		void PushCopyDraw(ICopyDraw* draw);
		virtual void Commit(ICommandList* cmdlist, bool bRefResource) override;
		virtual UINT GetPrimitiveNum() override
		{
			return 0;
		}
		virtual void ResetResources() override
		{

		}
		void OnBeginPass(ICommandList* cmdlist);
		void OnEndPass(ICommandList* cmdlist);
		int Step = 0;
	};
}

NS_END
