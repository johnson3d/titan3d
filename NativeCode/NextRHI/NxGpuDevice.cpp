#include "NxGpuDevice.h"
#include "NxGpuState.h"
#include "NxGeomMesh.h"
#include "NxDrawcall.h"
#include "NxCommandList.h"
#include "NxDescriptorSet.h"
#include "NullDevice/NullGpuDevice.h"

#if defined(HasModule_RenderDoc)
#include "../Bricks/RenderDoc/IRenderDocTool.h"
#endif

#if defined(HasModule_Dx11)
#include "Dx11/DX11GpuDevice.h"
#endif

#if defined(HasModule_Dx12)
#include "Dx12/DX12GpuDevice.h"
#endif

#if defined(HasModule_Vulkan)
#include "Vulkan/VKGpuDevice.h"
#endif

#define new VNEW

NS_BEGIN

namespace NxRHI
{
	/*struct TT
	{
		static int AAAA;
	};

	struct TT2
	{

	};

	template<class _Ty, class _Checker>
	struct checkvar : std::false_type {};

	template<class _Ty>
	struct checkvar<_Ty, decltype(_Ty::AAAA)> : std::true_type {};

	int xxx1 = 0;
	int xxx2 = 0;
	void TTTTTTTTTTTTTT()
	{
		if constexpr (checkvar<TT, int>::value)
		{
			xxx1 = 1;
		}
		if constexpr (checkvar<int, int>::value)
		{
			xxx2 = 1;
		}
	}*/
	bool IGpuDevice::mIsTryFinalize = false;
	bool IGpuDevice::mIsFinalized = false;

	IGpuSystem* IGpuSystem::CreateGpuSystem(ERhiType type, const FGpuSystemDesc* desc)
	{
		if (desc->UseRenderDoc)
		{
#if defined(HasModule_RenderDoc)
			IRenderDocTool::GetInstance()->InitRenderDoc(desc->RenderDocPath.c_str(), desc->RenderDocCaptureTemplate.c_str());
#endif
		}
		switch (type)
		{
			case EngineNS::NxRHI::RHI_D3D11:
			{
#if defined(HasModule_Dx11)
				auto result = new DX11GpuSystem();
				result->Type = type;
				if (result->InitGpuSystem(type, desc) == false)
				{
					result->Release();
					return nullptr;
				}
				return result;
#else
				return nullptr;
#endif
			}
			case EngineNS::NxRHI::RHI_D3D12:
			{
#if defined(HasModule_Dx12)
				auto result = new DX12GpuSystem();
				result->Type = type;
				if (result->InitGpuSystem(type, desc) == false)
				{
					result->Release();
					return nullptr;
				}
				return result;
#else
				ASSERT(false);
				return nullptr;
#endif
			}
			case EngineNS::NxRHI::RHI_VK:
			{
#if defined(HasModule_Vulkan)
				auto result = new VKGpuSystem();
				result->Type = type;
				if (result->InitGpuSystem(type, desc) == false)
				{
					result->Release();
					return nullptr;
				}
				return result;
#else
				ASSERT(false);
				return nullptr;
#endif
			}
			case EngineNS::NxRHI::RHI_GL:
				break;
			case EngineNS::NxRHI::RHI_VirtualDevice:
			{
#if defined(HasModule_NullDevice)
				auto result = new NullGpuSystem();
				result->Type = type;
				if (result->InitGpuSystem(type, desc) == false)
				{
					result->Release();
					return nullptr;
				}
				return result;
#else
				ASSERT(false);
				return nullptr;
#endif
			}
			default:
				break;
		}
		return nullptr;
	}
	IGpuDevice::IGpuDevice()
	{
		mPipelineManager = MakeWeakRef(new FGpuPipelineManager());
	}	
	FGpuPipelineManager* IGpuDevice::GetGpuPipelineManager()
	{
		return mPipelineManager;
	}
	NxDesriptorPoolManager* IGpuDevice::GetDescriptorPoolManager() 
	{
		return mDescriptorPoolManager;
	}
	IIndirectArgView* IGpuDevice::CreateIAV(IBuffer* pBuffer, const char* file, int line)
	{
		if (pBuffer == nullptr)
			return nullptr;
		ASSERT(pBuffer->Desc.Type & EBufferType::BFT_IndirectArgs);
		auto result = NewObjectWithInfo<IIndirectArgView>(file ? file : __FILE__, line);
		result->Buffer = pBuffer;
		return result;
	}
	IGraphicDraw* IGpuDevice::CreateGraphicDraw(const char* file, int line)
	{
		auto result = NewObjectWithInfo<IGraphicDraw>(file ? file : __FILE__, line);
		return result;
	}
	IComputeDraw* IGpuDevice::CreateComputeDraw(const char* file, int line)
	{
		auto result = NewObjectWithInfo<IComputeDraw>(file ? file : __FILE__, line);
		return result;
	}
	IRayTracingDraw* IGpuDevice::CreateRayTracingDraw(const char* file, int line)
	{
		return nullptr;
	}
	ICopyDraw* IGpuDevice::CreateCopyDraw(const char* file, int line)
	{
		auto result = NewObjectWithInfo<ICopyDraw>(file ? file : __FILE__, line);
		return result;
	}
	IActionDraw* IGpuDevice::CreateActionDraw(const char* file, int line)
	{
		auto result = NewObjectWithInfo<IActionDraw>(file ? file : __FILE__, line);
		return result;
	}
	FVertexArray* IGpuDevice::CreateVertexArray(const char* file, int line)
	{
		return NewObjectWithInfo<FVertexArray>(file ? file : __FILE__, line);
	}
	FGeomMesh* IGpuDevice::CreateGeomMesh(const char* file, int line)
	{
		auto result = NewObjectWithInfo<FGeomMesh>(file ? file : __FILE__, line);
		result->VertexArray = MakeWeakRef(CreateVertexArray(file, line));
		return result;
	}
	void IGpuDevice::WaitFrameFence(int beforeFrame)
	{
		auto completed = mFrameFence->GetCompletedValue();
		auto expect = mFrameFence->GetExpectValue();
		if (expect - completed > beforeFrame)
		{
			mFrameFence->Wait(expect - beforeFrame);
		}
	}
	void IGpuDevice::TickPostEvents()
	{
		if (mFrameFence != nullptr)
		{
			GetCmdQueue()->IncreaseSignal(mFrameFence, EQueueType::QU_Default);
			//WaitFrameFence(3);
			/*auto completed = mFrameFence->GetCompletedValue();
			auto expect = mFrameFence->GetExpectValue();
			if (expect - completed > 3)
			{
				mFrameFence->Wait(expect - 3);
			}*/

			{
				VAutoVSLLock lk(mPostEventLocker);
				mTickingPostEvents.insert(mTickingPostEvents.begin(), mPostEvents.begin(), mPostEvents.end());
				mPostEvents.clear();
			}

			auto completed = mFrameFence->GetCompletedValue();
			ASSERT(completed <= mFrameFence->GetExpectValue());
			for (size_t i = 0; i < mTickingPostEvents.size(); i++)
			{
				if (mTickingPostEvents[i](this, completed))
				{
					mTickingPostEvents.erase(mTickingPostEvents.begin() + i);
					i--;
				}
			}
		}
	}
}

NS_END
