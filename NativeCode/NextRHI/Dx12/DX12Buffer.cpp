#include "DX12Buffer.h"
#include "DX12CommandList.h"
#include "DX12GpuDevice.h"
#include "DX12Event.h"
#include "DX12Effect.h"
#include "DX12Drawcall.h"
#include "DX12FrameBuffers.h"
#include "../../Base/debug/vfxmemory.h"

#define new VNEW

NS_BEGIN

namespace NxRHI
{
	template<>
	struct AuxGpuResourceDestroyer<AutoRef<ID3D12Resource>>
	{
		static void Destroy(AutoRef<ID3D12Resource> obj, IGpuDevice* device1)
		{
			
		}
	};
	template<>
	struct AuxGpuResourceDestroyer<std::vector<AutoRef<ID3D12Resource>>>
	{
		static void Destroy(std::vector<AutoRef<ID3D12Resource>> obj, IGpuDevice* device1)
		{
			
		}
	}; 

	DX12Buffer::DX12Buffer()
	{
		
	}
	//bool gTest = true;
	DX12Buffer::~DX12Buffer()
	{
		/*auto device = mDeviceRef.GetPtr();
		if (device == nullptr)
			return;*/
		//auto pdxResource = (ID3D12Resource*)mGpuMemory->GetHWBuffer();
		//wchar_t name[128] = {};
		//UINT size = sizeof(name);
		//pdxResource->GetPrivateData(WKPDID_D3DDebugObjectNameW, &size, name);
		//if (wcscmp(name, L"GrassInst") == 0)
		//{
		//	//ASSERT(false);
		//	ASSERT(CmdRefCount == 0);
		//}

		mGpuMemory = nullptr;
	}

	AutoRef<DX12Buffer> CreateUploadBuffer(const char* file, int line, DX12GpuDevice* device, FMappedSubResource* pData, UINT64 totalSize, UINT size, const char* name)
	{
		D3D12_HEAP_PROPERTIES properties{};
		properties.Type = D3D12_HEAP_TYPE_UPLOAD;
		properties.CPUPageProperty = D3D12_CPU_PAGE_PROPERTY_UNKNOWN;
		properties.MemoryPoolPreference = D3D12_MEMORY_POOL_UNKNOWN;
		D3D12_RESOURCE_DESC resDesc{};
		resDesc.SampleDesc.Count = 1;
		resDesc.SampleDesc.Quality = 0;
		resDesc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
		resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
		resDesc.MipLevels = 1;
		resDesc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
		resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
		resDesc.Alignment = 0;
		resDesc.Width = totalSize;
		resDesc.Height = 1;
		resDesc.DepthOrArraySize = 1;
		resDesc.MipLevels = 1;
		resDesc.Format = DXGI_FORMAT_UNKNOWN;
		resDesc.SampleDesc.Count = 1;
		resDesc.SampleDesc.Quality = 0;
		resDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;

		AutoRef<DX12Buffer> uploadBuffer = MakeWeakRef(new DX12Buffer());
		uploadBuffer->mDeviceRef.FromObject(device);
		uploadBuffer->Desc.Usage = USAGE_STAGING;
		uploadBuffer->Desc.CpuAccess = (ECpuAccess)(CAS_READ | CAS_WRITE);
		uploadBuffer->Desc.RowPitch = (UINT)totalSize;
		uploadBuffer->Desc.Size = size;
		uploadBuffer->mGpuMemory = MakeWeakRef(device->GetUploadBufferMemAllocator()->AllocGpuMem(file, line, device, &resDesc, &properties, D3D12_RESOURCE_STATE_GENERIC_READ, name));
		uploadBuffer->LayoutTracker.LockState(GRS_CopySrc);
		FMappedSubResource mapped;
		
		if (uploadBuffer->Map(0, &mapped, false))
		{
			BYTE* pCopyTar = (BYTE*)mapped.pData;
			BYTE* pCopySrc = (BYTE*)pData->pData;
			auto size1 =  std::min(pData->RowPitch, size);
			memcpy(pCopyTar, pCopySrc, size1);
			uploadBuffer->Unmap(0);
		}

		return uploadBuffer;
	}
	// UpdateGpuData 的一次性拷贝源: 小尺寸从 staging 池子分配 (常驻映射, 直接 memcpy), 超过池上限的回落一次性 committed.
	// 生命期不变: CopyDraw/recorder 引用到 fence 完成, buffer 析构时 chunk 归还池
	static AutoRef<IBuffer> CreateStagingCopySource(const char* file, int line, DX12GpuDevice* device, const FBufferDesc& dstDesc, void* pData, UINT64 size)
	{
		auto copyDesc = dstDesc;
		copyDesc.Usage = EGpuUsage::USAGE_STAGING;
		copyDesc.Type = EBufferType::BFT_NONE;
		copyDesc.Size = (UINT)size;
		copyDesc.CpuAccess = ECpuAccess::CAS_WRITE;
		copyDesc.InitData = nullptr;

		if (size <= DX12StagingMemAllocator::MaxChunkSize)
		{
			auto holder = MakeWeakRef(device->GetStagingMemAllocator()->AllocGpuMem(device, size, "Staging"));
			if (holder != nullptr)
			{
				memcpy(((FDX12StagingGpuMemory*)holder->GpuMem.GetPtr())->GetMappedPtr(), pData, size);

				auto result = MakeWeakRef(new DX12Buffer());
				result->mDeviceRef.FromObject(device);
				result->Desc = copyDesc;
				result->LayoutTracker.LockState(GRS_CopySrc);
				result->mGpuMemory = holder;
				return AutoRef<IBuffer>(result.GetPtr());
			}
		}

		FMappedSubResource initData{};
		initData.pData = pData;
		initData.RowPitch = (UINT)size;
		copyDesc.InitData = &initData;
		return MakeWeakRef(device->CreateBuffer(&copyDesc, file, line));
	}
	// 池化路径每次更新仍会 new 这几个小对象, 须留在引擎 small_alloc 范围内
	static_assert(sizeof(FDX12StagingGpuMemory) <= VFX_Memory::__max_bytes, "FDX12StagingGpuMemory must stay in small_alloc");
	static_assert(sizeof(FGpuMemHolder) <= VFX_Memory::__max_bytes, "FGpuMemHolder must stay in small_alloc");
	static_assert(sizeof(DX12Buffer) <= VFX_Memory::__max_bytes, "DX12Buffer must stay in small_alloc");
	static_assert(sizeof(ICopyDraw) <= VFX_Memory::__max_bytes, "ICopyDraw must stay in small_alloc");
	bool DX12Buffer::Init(const char* file, int line, DX12GpuDevice* device, const FBufferDesc& desc)
	{
		Desc = desc;
		Desc.InitData = nullptr;
		mDeviceRef.FromObject(device);
		
		D3D12_RESOURCE_STATES resState = D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_COMMON;
		SetGpuResourceState(EGpuResourceState::GRS_GenericRead);
		D3D12_HEAP_PROPERTIES properties{};
		properties.CPUPageProperty = D3D12_CPU_PAGE_PROPERTY::D3D12_CPU_PAGE_PROPERTY_UNKNOWN;
		switch (desc.Usage)
		{
			case USAGE_IMMUTABLE:
			case USAGE_DEFAULT:
				properties.Type = D3D12_HEAP_TYPE_DEFAULT;
				break;
			case USAGE_DYNAMIC:
				properties.Type = D3D12_HEAP_TYPE_UPLOAD;
				resState = D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_GENERIC_READ;
				SetGpuResourceState(EGpuResourceState::GRS_GenericRead);
				break;
			case USAGE_STAGING:
				{
					if ((desc.CpuAccess & ECpuAccess::CAS_READ) == ECpuAccess::CAS_READ)
					{
						properties.Type = D3D12_HEAP_TYPE_READBACK;
					}
					else
					{
						properties.Type = D3D12_HEAP_TYPE_UPLOAD;
						resState = D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_GENERIC_READ;
						SetGpuResourceState(EGpuResourceState::GRS_CopySrc);
					}
				}
				break;
		}
		
		D3D12_RESOURCE_DESC resDesc{};
		resDesc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
		//resDesc.Width = desc.Size;
		resDesc.Width = desc.Size;
		resDesc.Height = 1;
		resDesc.DepthOrArraySize = 1;
		resDesc.MipLevels = 1;
		resDesc.SampleDesc.Count = 1;
		resDesc.SampleDesc.Quality = 0;
		resDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
		resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
		resDesc.Alignment = D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT;

		auto pAlignment = device->GetGpuResourceAlignment();
		if (desc.Type & EBufferType::BFT_CBuffer)
		{
			//resDesc.Alignment = pAlignment->CBufferAlignment;
			if (resDesc.Width % pAlignment->CBufferAlignment)
			{
				resDesc.Width = (resDesc.Width / pAlignment->CBufferAlignment + 1) * pAlignment->CBufferAlignment;
			}
			
			// DEFAULT cbuffer 留在显存, 走下面的通用 default 分配; 其余走 upload heap 的 cbuffer 分配器
			if (desc.Usage != EGpuUsage::USAGE_DEFAULT)
			{
				properties.Type = D3D12_HEAP_TYPE_UPLOAD;
				resState = D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_GENERIC_READ;
				SetGpuResourceState(EGpuResourceState::GRS_GenericRead);

				auto allocInfo = device->mDevice->GetResourceAllocationInfo(0, 1, &resDesc);
				//allocator = device->mCBufferMemAllocator;
				mGpuMemory = MakeWeakRef(device->mCBufferMemAllocator->AllocGpuMem(device, desc.Size, "CBuffer"));
			}
		}
		if (desc.Type & EBufferType::BFT_RTV)
		{
			ASSERT(false);
			resDesc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
		}
		if (desc.Type & EBufferType::BFT_DSV)
		{
			ASSERT(false);
			resDesc.Flags = D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;
		}
		if (desc.Type & EBufferType::BFT_UAV)
		{
			properties.CPUPageProperty = D3D12_CPU_PAGE_PROPERTY::D3D12_CPU_PAGE_PROPERTY_UNKNOWN;
			resDesc.Flags = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
			if (desc.MiscFlags & EResourceMiscFlag::RM_BUFFER_ALLOW_RAW_VIEWS)
			{
				if (resDesc.Width % pAlignment->RawSrvUavAlignment)
				{
					resDesc.Width = (resDesc.Width / pAlignment->RawSrvUavAlignment + 1) * pAlignment->RawSrvUavAlignment;
				}
			}
			ASSERT(desc.Usage == USAGE_DEFAULT);
			//mGpuMemory = device->mUavBufferMemAllocator->Alloc(device, desc.Size);
		}
		if (desc.Type & EBufferType::BFT_Vertex)
		{
			if (properties.Type == D3D12_HEAP_TYPE_DEFAULT)
			{
				//mGpuMemory = device->mDefaultBufferMemAllocator->Alloc(device, desc.Size);
			}
			else if (properties.Type == D3D12_HEAP_TYPE_UPLOAD)
			{
				//mGpuMemory = device->mUploadBufferMemAllocator->Alloc(device, desc.Size);
			}
		}
		if (desc.Type & EBufferType::BFT_Index)
		{
			if (properties.Type == D3D12_HEAP_TYPE_DEFAULT)
			{
				//mGpuMemory = device->mDefaultBufferMemAllocator->Alloc(device, desc.Size);
			}
			else if (properties.Type == D3D12_HEAP_TYPE_UPLOAD)
			{
				//mGpuMemory = device->mUploadBufferMemAllocator->Alloc(device, desc.Size);
			}
		}
		if (desc.Type & EBufferType::BFT_IndirectArgs)
		{
			resState |= D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT;
			SetGpuResourceState(EGpuResourceState::GRS_Indirect);
		}
		if (desc.Type & EBufferType::BFT_RTAS)
		{
			resState = D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE;
			SetGpuResourceState(EGpuResourceState::GRS_GenericRead);
		}
		if (desc.CpuAccess == ECpuAccess::CAS_READ)
		{
			resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
			resState = D3D12_RESOURCE_STATE_COPY_DEST;
			SetGpuResourceState(EGpuResourceState::GRS_CopyDst);
			//properties.CPUPageProperty = D3D12_CPU_PAGE_PROPERTY::D3D12_CPU_PAGE_PROPERTY_WRITE_BACK;
		}
		// UPLOAD / READBACK heap 按 D3D12 规范状态不可切换 (UPLOAD 常驻 GENERIC_READ, READBACK 常驻 COPY_DEST), 锁定后转换请求一律忽略
		if (properties.Type == D3D12_HEAP_TYPE_UPLOAD || properties.Type == D3D12_HEAP_TYPE_READBACK)
			LayoutTracker.LockState(GetGpuResourceState());
		if (mGpuMemory == nullptr)
		{
			/*if (desc.Usage == USAGE_STAGING)
			{
				properties.Type = D3D12_HEAP_TYPE_UPLOAD;
				mGpuMemory = MakeWeakRef(DX12DefaultGpuMemAllocator::AllocGpuMem(device, &resDesc, &properties, D3D12_RESOURCE_STATE_GENERIC_READ, "Buffer"));
			}
			else*/
			{
				mGpuMemory = MakeWeakRef(device->GetDefaultBufferMemAllocator()->AllocGpuMem(file, line, device, &resDesc, &properties, resState, "Buffer"));
			}
			
			//mGpuMemory->GetDX12GpuHeap()-> mGpuResource->SetName(L"Memory:Pooled");
		}
		
		if (desc.InitData != nullptr)
		{
			if (properties.Type == D3D12_HEAP_TYPE_UPLOAD)
			{
				FMappedSubResource mapped{};
				if (this->Map(0, &mapped, false))
				{
					BYTE* pCopyTar = (BYTE*)mapped.pData;
					BYTE* pCopySrc = (BYTE*)desc.InitData->pData;
					auto size = std::min(desc.InitData->RowPitch, (UINT)resDesc.Width);
					memcpy(pCopyTar, pCopySrc, size);
					this->Unmap(0);
				}
				//cmd->EndCommand();
				//device->GetCmdQueue()->ExecuteCommandList(cmd);
			}
			else
			{
				D3D12_PLACED_SUBRESOURCE_FOOTPRINT footPrint{};
				UINT numX = 0;
				UINT64 rowSize = 0, totalSize = 0;
				device->mDevice->GetCopyableFootprints(&resDesc, 0, 1, 0, &footPrint, &numX, &rowSize, &totalSize);

				auto bf = CreateUploadBuffer(file, line, device, desc.InitData, totalSize, Desc.Size, "UploadBuffer");

				{
					AutoRef<ICopyDraw> cpDraw = MakeWeakRef(device->CreateCopyDraw(__FILE__, __LINE__));
					cpDraw->BindBufferDest(this);
					cpDraw->BindBufferSrc(bf);
					cpDraw->Mode = ECopyDrawMode::CDM_Buffer2Buffer;
					cpDraw->FootPrint.Format = DX12FormatToFormat(footPrint.Footprint.Format);
					cpDraw->FootPrint.X = 0;
					cpDraw->FootPrint.Y = 0;
					cpDraw->FootPrint.Z = 0;
					cpDraw->FootPrint.Width = footPrint.Footprint.Width;
					cpDraw->FootPrint.Height = footPrint.Footprint.Height;
					cpDraw->FootPrint.Depth = footPrint.Footprint.Depth;
					cpDraw->FootPrint.RowPitch = footPrint.Footprint.RowPitch;
					cpDraw->FootPrint.TotalSize = footPrint.Footprint.RowPitch * footPrint.Footprint.Height;

					{
						FTransientCmd tsCmd(device, QU_Transfer, "BufferInit");
						auto cmd = (DX12CommandList*)tsCmd.GetCmdList();
						cmd->PushGpuDraw(cpDraw.GetPtr());

						//device->mPostCmdRecorder->PushGpuDraw(cpDraw);
					}
				}
			}
		}

		/*if (desc.Size == 128)
		{
			SetDebugName("128");
		}*/
		return true;
	}

	void DX12Buffer::EmitTransition(ICommandList* cmd, const FSubresourceRange& range, EGpuResourceState from, EGpuResourceState to)
	{
		// DYNAMIC / STAGING 位于 UPLOAD / READBACK heap, 创建时已 LockState, 不会走到这里
		// (UPLOAD 的 GENERIC_READ = 全部读状态 + COPY_SOURCE, 可作 GPU 拷贝源, 但不是合法的 GPU 拷贝目标)
		ASSERT(Desc.Usage != EGpuUsage::USAGE_DYNAMIC && Desc.Usage != EGpuUsage::USAGE_STAGING);
		cmd->GetCmdRecorder()->UseResource(this);
		cmd->SetBufferBarrier(this, EPipelineStage::PPLS_ALL_COMMANDS, EPipelineStage::PPLS_ALL_COMMANDS, from, to);
	}

	void DX12Buffer::UpdateGpuData(ICommandList* cmd, UINT subRes, void* pData, const FSubResourceFootPrint* pFootPrint)
	{
		// DEFAULT buffer 不可 Map, 必须走 staging 拷贝; 传入 cmd 排进该 cmdlist,
		// 无 cmd 则开 transient 队列排队执行 -- 不能直接 Map 填入正在被 GPU 使用的 buffer
		if (cmd != nullptr || Desc.Usage == EGpuUsage::USAGE_DEFAULT)
		{
			// DYNAMIC 位于 UPLOAD heap, 常驻 GENERIC_READ (不含 COPY_DEST), 不是合法的 GPU 拷贝目标:
			// 带 cmd 更新 DYNAMIC 是调用方契约错误, 应改为 DEFAULT 或不传 cmd 由 CPU 直写
			ASSERT(Desc.Usage != EGpuUsage::USAGE_DYNAMIC);
			auto device = mDeviceRef.GetPtr();

			auto bf = CreateStagingCopySource(__FILE__, __LINE__, device, this->Desc, pData, pFootPrint->TotalSize);

			{
				AutoRef<ICopyDraw> cpDraw = MakeWeakRef(device->CreateCopyDraw(__FILE__, __LINE__));
				cpDraw->BindBufferDest(this);
				cpDraw->BindBufferSrc(bf);
				cpDraw->Mode = ECopyDrawMode::CDM_Buffer2Buffer;
				cpDraw->FootPrint.Format = pFootPrint->Format;
				cpDraw->FootPrint.X = 0;
				cpDraw->FootPrint.Y = 0;
				cpDraw->FootPrint.Z = 0;
				cpDraw->FootPrint.Width = pFootPrint->Width;
				cpDraw->FootPrint.Height = pFootPrint->Height;
				cpDraw->FootPrint.Depth = pFootPrint->Depth;
				cpDraw->FootPrint.RowPitch = pFootPrint->RowPitch;
				cpDraw->FootPrint.TotalSize = pFootPrint->RowPitch * pFootPrint->Height;
				cpDraw->DstX = pFootPrint->X;

				if (cmd != nullptr)
				{
					cmd->PushGpuDraw(cpDraw.GetPtr());
				}
				else
				{
					FTransientCmd tsCmd(device, EQueueType::QU_Transfer, "UpdateGpuData");
					tsCmd.GetCmdList()->PushGpuDraw(cpDraw.GetPtr());
				}
			}
		}
		else
		{
			FMappedSubResource mapped{};
			if (this->Map(subRes, &mapped, false))
			{
				memcpy(mapped.pData, pData, pFootPrint->RowPitch);
				this->Unmap(subRes);
			}
			else
			{
				ASSERT(false);
			}
		}
	}
	void DX12Buffer::UpdateGpuData(UINT subRes, void* pData, const FSubResourceFootPrint* pFootPrint)
	{
		if (Desc.Usage == EGpuUsage::USAGE_DEFAULT)
		{
			auto device = mDeviceRef.GetPtr();

			auto bf = CreateStagingCopySource(__FILE__, __LINE__, device, this->Desc, pData, pFootPrint->TotalSize);

			// 顺序保证依赖现状: FTransientCmd 析构时立即提交, 且 DX12 只有一条硬件队列 (QU_Transfer 实际未生效),
			// 故拷贝排在"已提交的上一帧"之后、"尚未提交的本帧"之前. 若启用独立 copy 队列须补跨队列 fence 等待
			FTransientCmd tsCmd(device, EQueueType::QU_Transfer, "UpdateGpuData");
			auto cmd = tsCmd.GetCmdList();
			{
				AutoRef<ICopyDraw> cpDraw = MakeWeakRef(device->CreateCopyDraw(__FILE__, __LINE__));
				cpDraw->BindBufferDest(this);
				cpDraw->BindBufferSrc(bf);
				cpDraw->Mode = ECopyDrawMode::CDM_Buffer2Buffer;
				cpDraw->FootPrint.Format = pFootPrint->Format;
				cpDraw->FootPrint.X = 0;
				cpDraw->FootPrint.Y = 0;
				cpDraw->FootPrint.Z = 0;
				cpDraw->FootPrint.Width = pFootPrint->Width;
				cpDraw->FootPrint.Height = pFootPrint->Height;
				cpDraw->FootPrint.Depth = pFootPrint->Depth;
				cpDraw->FootPrint.RowPitch = pFootPrint->RowPitch;
				cpDraw->FootPrint.TotalSize = pFootPrint->RowPitch * pFootPrint->Height;

				cmd->PushGpuDraw(cpDraw.GetPtr());
			}
		}
		else
		{
			FMappedSubResource mapped{};
			if (this->Map(subRes, &mapped, false))
			{
				memcpy(mapped.pData, pData, pFootPrint->RowPitch);
				this->Unmap(subRes);
			}
		}
	}
	bool DX12Buffer::Map(UINT index, FMappedSubResource* res, bool forRead)
	{
		if (Desc.Usage == EGpuUsage::USAGE_DEFAULT)
		{
			return false;
		}
		else
		{
			D3D12_RANGE range{};
			range.Begin = mGpuMemory->GpuMem->Offset;
			range.End = range.Begin + Desc.Size;
			auto pTarGpuResource = ((DX12GpuHeap*)mGpuMemory->GpuMem->GpuHeap)->mGpuResource;
			void* pData = nullptr;
			if (pTarGpuResource->Map(0, &range, &pData) != S_OK)
				return false;
			res->pData = ((BYTE*)pData) + range.Begin;
			res->RowPitch = Desc.RowPitch;
			res->DepthPitch = Desc.DepthPitch;
		}

		return true;
	}

	void DX12Buffer::Unmap(UINT index)
	{
		D3D12_RANGE range{};
		range.Begin = mGpuMemory->GpuMem->Offset;
		range.End = range.Begin + Desc.Size;
		ASSERT(range.End >= range.Begin);
		auto pTarGpuResource = ((DX12GpuHeap*)mGpuMemory->GpuMem->GpuHeap)->mGpuResource;
		pTarGpuResource->Unmap(index, nullptr);
	}

	void DX12Buffer::SetDebugName(const char* name)
	{
		//TagName = name;
		auto pTarGpuResource = ((DX12GpuHeap*)mGpuMemory->GpuMem->GpuHeap)->mGpuResource;
		std::wstring n = StringHelper::strtowstr(name);
		pTarGpuResource->SetName(n.c_str());

		if (mDeviceRef.GetPtr()->Desc.IsAftermath)
		{
			DX12ResourceDebugMapper::Get()->SetDebugMapper(pTarGpuResource, name);
		}
	}

	DX12Texture::DX12Texture()
	{
	}

	DX12Texture::~DX12Texture()
	{
		if ((Desc.BindFlags & (EBufferType::BFT_RTV | EBufferType::BFT_DSV)) != 0)
		{
			AliveAttachBufferCount--;
		}
		auto device = mDeviceRef.GetPtr();
		if (device == nullptr)
			return;

		mGpuResource = nullptr;
	}
	D3D12_RESOURCE_FLAGS BufferTypeToDXBindFlags(EBufferType type)
	{
		D3D12_RESOURCE_FLAGS flags = D3D12_RESOURCE_FLAG_NONE;		
		if (type & EBufferType::BFT_UAV)
		{
			flags |= D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
		}
		if (type & EBufferType::BFT_RTV)
		{
			flags |= D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
		}
		if (type & EBufferType::BFT_DSV)
		{
			flags |= D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;
		}
		return flags;
	}
	AutoRef<DX12Buffer> CreateUploadResource(const char* file, int line, DX12GpuDevice* device, UINT rowPitch, UINT64 uploadSize, UINT64 rowSize, UINT numOfRows, UINT numOfSlice, EPixelFormat format, FMappedSubResource* mappedResource, const char* name)
	{
		D3D12_HEAP_PROPERTIES properties{};
		properties.Type = D3D12_HEAP_TYPE_UPLOAD;
		properties.CPUPageProperty = D3D12_CPU_PAGE_PROPERTY_UNKNOWN;
		properties.MemoryPoolPreference = D3D12_MEMORY_POOL_UNKNOWN;
		D3D12_RESOURCE_DESC resDesc{};
		resDesc.SampleDesc.Count = 1;
		resDesc.SampleDesc.Quality = 0;
		resDesc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
		resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
		resDesc.MipLevels = 1;
		resDesc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
		resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
		resDesc.Alignment = 0;
		resDesc.Width = uploadSize;
		resDesc.Height = 1;
		resDesc.DepthOrArraySize = 1;
		resDesc.MipLevels = 1;
		resDesc.Format = DXGI_FORMAT_UNKNOWN;
		resDesc.SampleDesc.Count = 1;
		resDesc.SampleDesc.Quality = 0;
		resDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
		resDesc.Alignment = D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT;
		
		AutoRef<DX12Buffer> uploadBuffer = MakeWeakRef(new DX12Buffer());
		uploadBuffer->mDeviceRef.FromObject(device);
		uploadBuffer->Desc.Usage = USAGE_STAGING;
		uploadBuffer->Desc.CpuAccess = (ECpuAccess)(CAS_READ | CAS_WRITE);
		uploadBuffer->Desc.RowPitch = (UINT)rowPitch;
		uploadBuffer->Desc.DepthPitch = (UINT)rowPitch * numOfRows;
		uploadBuffer->Desc.Size = (UINT)uploadSize;
		uploadBuffer->mGpuMemory = MakeWeakRef(device->GetUploadBufferMemAllocator()->AllocGpuMem(file, line, device, &resDesc, &properties, D3D12_RESOURCE_STATE_GENERIC_READ, name));
		uploadBuffer->LayoutTracker.LockState(GRS_CopySrc);

		if (uploadBuffer != nullptr)
		{
			FMappedSubResource mapped{};
			if (uploadBuffer->Map(0, &mapped, false))
			{
				//BYTE* pCopyTar = (BYTE*)mapped.pData;
				//BYTE* pCopySrc = (BYTE*)mappedResource->pData;
				if (numOfSlice == 0)
					numOfSlice = 1;
				for (UINT z = 0; z < numOfSlice; z++)
				{
					BYTE* pTarSliceStart = (BYTE*)mapped.pData + z * mapped.DepthPitch;
					BYTE* pSrcSliceStart = (BYTE*)mappedResource->pData + z * mappedResource->DepthPitch;
					for (UINT y = 0; y < numOfRows; y++)
					{
						memcpy(pTarSliceStart, pSrcSliceStart, rowSize);
						pTarSliceStart += rowPitch;
						pSrcSliceStart += mappedResource->RowPitch;
					}
				}
				uploadBuffer->Unmap(0);
			}
		}

		return uploadBuffer;
	}
	// 是否为"局部区域上传"。
	// 两条判据:
	//   ① 目标偏移非 0 —— 显然不是整张 mip;
	//   ② footprint 的宽高小于该子资源的 mip 尺寸 —— 左上角子区域 (X=Y=Z=0) 也是局部上传。
	// 判据 ② 必须存在: 全量路径按 GetCopyableFootprints 返回的整张 mip 尺寸逐行拷贝 CPU 数据,
	// 若调用方只给了左上角一小块 (例如 SVT 池里物理格 0 的 tile), 会从 CPU 缓冲越界读几十 MB。
	static inline bool IsPartialRegionFootPrint(const FSubResourceFootPrint* fp, const FTextureDesc* desc, UINT subRes)
	{
		if (fp == nullptr)
			return false;
		if (fp->X != 0 || fp->Y != 0 || fp->Z != 0)
			return true;
		if (desc == nullptr)
			return false;
		// subRes 约定: mip * ArraySize + slice
		const UINT arraySize = desc->ArraySize > 0 ? desc->ArraySize : 1;
		const UINT mip = subRes / arraySize;
		UINT mipW = desc->Width >> mip;
		UINT mipH = desc->Height >> mip;
		if (mipW == 0)
			mipW = 1;
		if (mipH == 0)
			mipH = 1;
		return fp->Width < mipW || fp->Height < mipH;
	}
	// 把 CPU 侧紧凑排列的区域数据传到纹理的 (X, Y, Z) 偏移处。
	// D3D12 要求 placed footprint 的 RowPitch 按 D3D12_TEXTURE_DATA_PITCH_ALIGNMENT 对齐,
	// 故暖区缓冲按对齐后的 pitch 逐行重排 (由 CreateUploadResource 内部完成)。
	static AutoRef<ICopyDraw> MakeRegionCopyDraw(const char* file, int line, DX12GpuDevice* device, ITexture* target, UINT subRes, void* pData, const FSubResourceFootPrint* fp, EPixelFormat texFormat)
	{
		const UINT rowSize = fp->RowPitch;
		// 行数由 TotalSize / RowPitch 推出, 对块压缩格式得到的是块行数, 同样成立。
		const UINT numOfRows = (rowSize > 0 && fp->TotalSize >= rowSize) ? (fp->TotalSize / rowSize) : 1;
		const UINT alignedRowPitch = Align(rowSize, D3D12_TEXTURE_DATA_PITCH_ALIGNMENT);
		const UINT64 uploadSize = (UINT64)alignedRowPitch * numOfRows;

		FMappedSubResource initData{};
		initData.pData = pData;
		initData.RowPitch = rowSize;
		initData.DepthPitch = rowSize * numOfRows;
		auto bf = CreateUploadResource(file, line, device, alignedRowPitch, uploadSize, rowSize, numOfRows, 1, texFormat, &initData, "Upload Texture Region");

		AutoRef<ICopyDraw> cpDraw = MakeWeakRef(device->CreateCopyDraw(__FILE__, __LINE__));
		cpDraw->BindTextureDest(target);
		cpDraw->BindBufferSrc(bf);
		cpDraw->DestSubResource = subRes;
		cpDraw->Mode = ECopyDrawMode::CDM_Buffer2Texture;
		cpDraw->FootPrint = *fp;
		cpDraw->FootPrint.RowPitch = alignedRowPitch;
		cpDraw->FootPrint.TotalSize = (UINT)uploadSize;
		return cpDraw;
	}
	bool DX12Texture::Init(DX12GpuDevice* device, const FTextureDesc& desc)
	{
		Desc = desc;
		InitLayoutTracker();
		mDeviceRef.FromObject(device);
		
		D3D12_RESOURCE_STATES resState = D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_GENERIC_READ;
		SetGpuResourceState(EGpuResourceState::GRS_GenericRead);
		D3D12_HEAP_PROPERTIES properties{};
		properties.Type = D3D12_HEAP_TYPE_DEFAULT;
		D3D12_RESOURCE_DESC& resDesc = mDX12ResourceDesc;
		resDesc.SampleDesc.Count = desc.SamplerDesc.Count;
		resDesc.SampleDesc.Quality = desc.SamplerDesc.Quality;
		resDesc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
		resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
		resDesc.MipLevels = desc.MipLevels;
		resDesc.Format = FormatToDX12Format(desc.Format);
		resDesc.Width = desc.Width;
		resDesc.Height = desc.Height;
		/*if (desc.Depth > 0)
		{
			resDesc.DepthOrArraySize = desc.Depth;
			resDesc.Alignment = device->GetGpuResourceAlignment()->TextureAlignment;
		}
		else
		{
			resDesc.DepthOrArraySize = desc.ArraySize;
			resDesc.Alignment = device->GetGpuResourceAlignment()->TexturePitchAlignment;
		}*/
		resDesc.Alignment = D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT;

		resDesc.Flags = BufferTypeToDXBindFlags(desc.BindFlags);

		if (Desc.CpuAccess & ECpuAccess::CAS_READ)
		{
			ASSERT(Desc.Usage == EGpuUsage::USAGE_STAGING);
			properties.Type = D3D12_HEAP_TYPE_READBACK;
		}

		switch (GetDimension())
		{
			case 1:
			{
				resDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE1D;
				resDesc.Width = desc.Width;
				resDesc.Height = 1;
				resDesc.DepthOrArraySize = desc.ArraySize;
				break;
			case 2:
			{
				resDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
				resDesc.Width = desc.Width;
				resDesc.Height = desc.Height;
				resDesc.DepthOrArraySize = desc.ArraySize;
			}
			break;
			case 3:
			{
				ASSERT(desc.ArraySize == 1);
				resDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE3D;
				resDesc.Width = desc.Width;
				resDesc.Height = desc.Height;
				resDesc.DepthOrArraySize = desc.Depth;
			}
			break;
			default:
				return false;
			}
		}
		D3D12_CLEAR_VALUE data{};
		data.Format = FormatToDX12Format(desc.Format);
		data.Color[0] = 0;
		data.Color[1] = 0;
		data.Color[2] = 0;
		data.Color[3] = 0;
		data.DepthStencil.Depth = 1.0f;
		data.DepthStencil.Stencil = 0;

		/*if (desc.InitData != nullptr)
		{
			resState |= D3D12_RESOURCE_STATES::D3D12_RESOURCE_STATE_COPY_DEST;
		}*/
		auto completed = device->mFrameFence->GetCompletedValue();
		if (desc.BindFlags & EBufferType::BFT_DSV)
		{
			/*switch (desc.Format)
			{
				case EPixelFormat::PXF_D32_FLOAT_S8X24_UINT:
					data.Format = DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS;
					break;
				case EPixelFormat::PXF_D24_UNORM_S8_UINT:
					data.Format = DXGI_FORMAT_R24G8_TYPELESS;
					break;
				case EPixelFormat::PXF_D32_FLOAT:
					data.Format = DXGI_FORMAT_R32_TYPELESS;
					break;
				case EPixelFormat::PXF_D16_UNORM:
					data.Format = DXGI_FORMAT_R16_TYPELESS;
					break;
				case EPixelFormat::PXF_UNKNOWN:
					data.Format = DXGI_FORMAT_R16_TYPELESS;
					break;
				default:
					break;
			}
			if (data.Format == DXGI_FORMAT::DXGI_FORMAT_R24G8_TYPELESS)
			{
				data.Format = DXGI_FORMAT::DXGI_FORMAT_D24_UNORM_S8_UINT;
			}
			else if (data.Format == DXGI_FORMAT::DXGI_FORMAT_R32_TYPELESS)
			{
				data.Format = DXGI_FORMAT::DXGI_FORMAT_D32_FLOAT;
			}
			else if (data.Format == DXGI_FORMAT::DXGI_FORMAT_R16_TYPELESS)
			{
				data.Format = DXGI_FORMAT::DXGI_FORMAT_D16_UNORM;
			}*/
			
			auto hr = device->mDevice->CreateCommittedResource(&properties, D3D12_HEAP_FLAG_NONE, &resDesc, resState, &data, IID_PPV_ARGS(mGpuResource.GetAddressOf()));
			if (FAILED(hr))
			{
				if (hr == DXGI_ERROR_DEVICE_REMOVED)
				{
					device->OnDeviceRemoved();
				}
				return false;
			}	
			/*FTransientCmd tsCmd(device, QU_Transfer, "TextureInit");
			auto cmd = (DX12CommandList*)tsCmd.GetCmdList();
			TransitionTo(cmd, EGpuResourceState::GRS_DepthStencil);*/
		}
		else
		{
			auto hr = device->mDevice->CreateCommittedResource(&properties, D3D12_HEAP_FLAG_NONE, &resDesc, resState, nullptr, IID_PPV_ARGS(mGpuResource.GetAddressOf()));
			if (FAILED(hr))
			{
				if (hr == DXGI_ERROR_DEVICE_REMOVED)
				{
					device->OnDeviceRemoved();
				}
				return false;
			}
		}
		//SetDebugName("Texture");

		if (desc.InitData != nullptr)
		{
			FTransientCmd tsCmd(device, QU_Transfer, "TextureInit");
			auto cmd = (DX12CommandList*)tsCmd.GetCmdList();
			for (UINT i = 0; i < desc.ArraySize; i++)
			{
				UINT w = Desc.Width;
				UINT h = Desc.Height;
				UINT d = 1;
				if (Desc.Depth > 0)
					d = Desc.Depth;
				for (UINT k = 0; k < desc.MipLevels; k++)
				{
					UINT j = i * Desc.MipLevels + k;
					D3D12_PLACED_SUBRESOURCE_FOOTPRINT footPrint{};
					UINT numX;
					UINT64 rowSize, totalSize;
					device->mDevice->GetCopyableFootprints(&resDesc, j, 1, 0, &footPrint, &numX, &rowSize, &totalSize);

					auto bf = CreateUploadResource(__FILE__, __LINE__, device, footPrint.Footprint.RowPitch, totalSize, rowSize, numX, d, Desc.Format, &desc.InitData[j], "Upload Texture");
					AutoRef<ICopyDraw> cpDraw = MakeWeakRef(device->CreateCopyDraw(__FILE__, __LINE__));
					cpDraw->BindTextureDest(this); 
					cpDraw->BindBufferSrc(bf);
					cpDraw->Mode = ECopyDrawMode::CDM_Buffer2Texture;
					cpDraw->DestSubResource = j;
					cpDraw->FootPrint.Format = DX12FormatToFormat(footPrint.Footprint.Format);
					cpDraw->FootPrint.X = 0;
					cpDraw->FootPrint.Y = 0;
					cpDraw->FootPrint.Z = 0;
					cpDraw->FootPrint.Width = footPrint.Footprint.Width;
					cpDraw->FootPrint.Height = footPrint.Footprint.Height;
					cpDraw->FootPrint.Depth = footPrint.Footprint.Depth;
					cpDraw->FootPrint.RowPitch = footPrint.Footprint.RowPitch;
					cpDraw->FootPrint.TotalSize = footPrint.Footprint.RowPitch * footPrint.Footprint.Height;
					//device->mPostCmdRecorder->PushGpuDraw(cpDraw);
					cmd->PushGpuDraw(cpDraw.GetPtr());

					w = w / 2;
					if (w == 0)
						w = 1;
					h = h / 2;
					if (h == 0)
						h = 1;
					d = d / 2;
					if (d == 0)
						d = 1;
				}
			}
		}
		else
		{
			//FTransientCmd tsCmd(device, QU_Transfer, "TextureTransition");
			//auto cmd = (DX12CommandList*)tsCmd.GetCmdList();
			////cmd->GetCmdRecorder()->UseResource(this);
			//this->TransitionTo(cmd, EGpuResourceState::GRS_GenericRead);
		}

		if ((Desc.BindFlags & (EBufferType::BFT_RTV | EBufferType::BFT_DSV)) != 0)
		{
			AliveAttachBufferCount++;
		}
			
		return true;
	}

	bool DX12Texture::GetFootprint(FSubResourceFootPrint* fp, UINT64* rowSize, UINT64* totalSize, UINT subRes, UINT64 offset)
	{
		D3D12_PLACED_SUBRESOURCE_FOOTPRINT footPrint{};
		mDeviceRef.GetPtr()->mDevice->GetCopyableFootprints(&mDX12ResourceDesc, subRes, 1, offset, &footPrint, nullptr, rowSize, totalSize);

		fp->Format = DX12FormatToFormat(footPrint.Footprint.Format);
		fp->X = 0;
		fp->Y = 0;
		fp->Z = 0;
		fp->Width = footPrint.Footprint.Width;
		fp->Height = footPrint.Footprint.Height;
		fp->Depth = footPrint.Footprint.Depth;
		fp->RowPitch = footPrint.Footprint.RowPitch;
		fp->TotalSize = footPrint.Footprint.RowPitch * footPrint.Footprint.Height;

		return true;
	}

	IGpuBufferDataBase* DX12Texture::CreateBufferData(IGpuDevice* device, UINT mipIndex, ECpuAccess cpuAccess, FSubResourceFootPrint* outFootPrint)
	{
		FBufferDesc desc{};
		desc.CpuAccess = cpuAccess;
		desc.Type = EBufferType::BFT_SRV;
		if (cpuAccess & ECpuAccess::CAS_READ)
		{
			desc.Usage = EGpuUsage::USAGE_STAGING;
			desc.Type = EBufferType::BFT_NONE;
		}
		else if (cpuAccess & ECpuAccess::CAS_WRITE)
			desc.Usage = EGpuUsage::USAGE_DYNAMIC;
		else
			desc.Usage = EGpuUsage::USAGE_DEFAULT;
		
		desc.StructureStride = GetPixelByteWidth(Desc.Format);
		desc.RowPitch = desc.StructureStride * Desc.Width;
		auto pAlignment = device->GetGpuResourceAlignment();
		if (desc.RowPitch % pAlignment->TexturePitchAlignment > 0)
		{
			desc.RowPitch = (desc.RowPitch / pAlignment->TexturePitchAlignment + 1) * pAlignment->TexturePitchAlignment;
		}
		desc.DepthPitch = desc.RowPitch * Desc.Height;
		desc.Size = desc.DepthPitch;

		auto result = device->CreateBuffer(&desc, __FILE__, __LINE__);

		outFootPrint->X = 0;
		outFootPrint->Y = 0;
		outFootPrint->Z = 0;
		outFootPrint->Width = Desc.Width;
		outFootPrint->Height = Desc.Height;
		if (outFootPrint->Height == 0)
			outFootPrint->Height = 1;
		outFootPrint->Depth = Desc.Depth;
		if (outFootPrint->Depth == 0)
			outFootPrint->Depth = 1;
		outFootPrint->Format = Desc.Format;
		outFootPrint->RowPitch = desc.RowPitch;
		return result;
	}

	bool DX12Texture::Map(UINT subRes, FMappedSubResource* res, bool forRead)
	{
		UINT pitch = Desc.Width * GetPixelByteWidth(Desc.Format);//todo
		UINT pitchAlignment = mDeviceRef.GetPtr()->GetGpuResourceAlignment()->TexturePitchAlignment;
		UINT texAlignment = mDeviceRef.GetPtr()->GetGpuResourceAlignment()->TextureAlignment;
		if (pitch % pitchAlignment != 0)
		{
			pitch = (pitch / pitchAlignment + 1) * pitchAlignment;
		}
		UINT texResSize = pitch * Desc.Height;
		if (texResSize % texAlignment != 0)
		{
			pitch = (pitch / texAlignment + 1) * texAlignment;
		}
		D3D12_RANGE range{};
		if (forRead)
		{
			range.Begin = 0;
			range.End = texResSize;
		}
		//UINT subRes = mipIndex + Desc.MipLevels * arrayIndex;
		void* pTarData = nullptr;
		auto hr = mGpuResource->Map(subRes, &range, &pTarData);
		if (hr != S_OK)
		{
			return false;
		}
		res->pData = pTarData;
		res->RowPitch = pitch;
		res->DepthPitch = texResSize;
		return true;
	}
	void DX12Texture::Unmap(UINT subRes)
	{
		//UINT subRes = mipIndex + Desc.MipLevels * arrayIndex;
		mGpuResource->Unmap(subRes, nullptr);
	}

	void DX12Texture::UpdateGpuData(ICommandList* cmd, UINT subRes, void* pData, const FSubResourceFootPrint* pFootPrint)
	{
		//UINT subRes = mipIndex + Desc.MipLevels * arrayIndex;
		if (Desc.Usage == EGpuUsage::USAGE_DEFAULT)
		{
			auto device = mDeviceRef.GetPtr();

			if (IsPartialRegionFootPrint(pFootPrint, &Desc, subRes))
			{
				auto cpDraw = MakeRegionCopyDraw(__FILE__, __LINE__, device, this, subRes, pData, pFootPrint, Desc.Format);
				cmd->PushGpuDraw(cpDraw.GetPtr());
				return;
			}
			
			D3D12_PLACED_SUBRESOURCE_FOOTPRINT footPrint{};
			UINT numX;
			UINT64 rowSize, totalSize;
			device->mDevice->GetCopyableFootprints(&mDX12ResourceDesc, subRes, 1, 0, &footPrint, &numX, &rowSize, &totalSize);

			FMappedSubResource initData{};
			initData.pData = pData;
			initData.RowPitch = pFootPrint->RowPitch;
			initData.DepthPitch = pFootPrint->TotalSize;
			auto bf = CreateUploadResource(__FILE__, __LINE__, device, footPrint.Footprint.RowPitch, totalSize, rowSize, numX, Desc.Depth, Desc.Format, &initData, "Upload Texture");
			
			AutoRef<ICopyDraw> cpDraw = MakeWeakRef(device->CreateCopyDraw(__FILE__, __LINE__));
			cpDraw->BindTextureDest(this);
			cpDraw->BindBufferSrc(bf);
			cpDraw->DestSubResource = subRes;
			cpDraw->Mode = ECopyDrawMode::CDM_Buffer2Texture;
			cpDraw->FootPrint.Format = pFootPrint->Format;
			cpDraw->FootPrint.X = 0;
			cpDraw->FootPrint.Y = 0;
			cpDraw->FootPrint.Z = 0;
			cpDraw->FootPrint.Width = footPrint.Footprint.Width;
			cpDraw->FootPrint.Height = footPrint.Footprint.Height;
			cpDraw->FootPrint.Depth = footPrint.Footprint.Depth;
			cpDraw->FootPrint.RowPitch = footPrint.Footprint.RowPitch;
			cpDraw->FootPrint.TotalSize = footPrint.Footprint.RowPitch * footPrint.Footprint.Height;

			cmd->PushGpuDraw(cpDraw.GetPtr());
		}
		else //if (Desc.Usage == EGpuUsage::USAGE_DYNAMIC || Desc.Usage == EGpuUsage::USAGE_STAGING)
		{
			//refCmdList->mContext->UpdateSubresource(mTexture1D, subRes, (D3D11_BOX*)box, pData, rowPitch, depthPitch);
			D3D12_RANGE range{};
			void* pTarData = nullptr;
			if (mGpuResource->Map(0, &range, &pTarData) == S_OK)
			{
				for(UINT i = 0; i < pFootPrint->Height; i++)
				{
					//copy row by row
				}
				memcpy(pTarData, pData, pFootPrint->RowPitch);
				mGpuResource->Unmap(0, nullptr);
			}
		}
	}

	void DX12Texture::UpdateGpuData(UINT subRes, void* pData, const FSubResourceFootPrint* pFootPrint)
	{
		//UINT subRes = mipIndex + Desc.MipLevels * arrayIndex;
		if (Desc.Usage == EGpuUsage::USAGE_DEFAULT)
		{
			auto device = mDeviceRef.GetPtr();

			if (IsPartialRegionFootPrint(pFootPrint, &Desc, subRes))
			{
				auto cpDraw = MakeRegionCopyDraw(__FILE__, __LINE__, device, this, subRes, pData, pFootPrint, Desc.Format);
				FTransientCmd tsCmd(device, EQueueType::QU_Transfer, "Texture.UpdateGpuDataRegion");
				tsCmd.GetCmdList()->PushGpuDraw(cpDraw.GetPtr());
				return;
			}
			/*D3D12_PLACED_SUBRESOURCE_FOOTPRINT footPrint{};
			UINT numX;
			UINT64 rowSize, totalSize;
			D3D12_RESOURCE_DESC resDesc{};
			resDesc.SampleDesc.Count = Desc.SamplerDesc.Count;
			resDesc.SampleDesc.Quality = Desc.SamplerDesc.Quality;
			resDesc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
			resDesc.Flags = D3D12_RESOURCE_FLAG_NONE;
			resDesc.MipLevels = Desc.MipLevels;
			resDesc.Format = FormatToDX12Format(Desc.Format);
			resDesc.Width = Desc.Width;
			resDesc.Height = Desc.Height;
			resDesc.Alignment = D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT;
			resDesc.Flags = BufferTypeToDXBindFlags(Desc.BindFlags);
			switch (GetDimension())
			{
			case 1:
			{
				resDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE1D;
				resDesc.Width = Desc.Width;
				resDesc.Height = 1;
				resDesc.DepthOrArraySize = Desc.ArraySize;
			}
			break;
			case 2:
			{
				resDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
				resDesc.Width = Desc.Width;
				resDesc.Height = Desc.Height;
				resDesc.DepthOrArraySize = Desc.ArraySize;
			}
			break;
			case 3:
			{
				resDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
				resDesc.Width = Desc.Width;
				resDesc.Height = Desc.Height;
				resDesc.DepthOrArraySize = Desc.Depth;
			}
			break;
			default:
				break;
			}

			device->mDevice->GetCopyableFootprints(&resDesc, subRes, 1, 0, &footPrint, &numX, &rowSize, &totalSize);

			FMappedSubResource initData{};
			initData.pData = pData;
			initData.RowPitch = pFootPrint->RowPitch;
			initData.DepthPitch = pFootPrint->TotalSize;
			auto bf = CreateUploadResource(device, footPrint.Footprint.RowPitch, totalSize, rowSize, numX, Desc.Format, &initData, "Upload Texture 2");*/
			FBufferDesc copyDesc{};
			copyDesc.SetDefault();
			copyDesc.Usage = EGpuUsage::USAGE_STAGING;
			copyDesc.Type = EBufferType::BFT_NONE;
			copyDesc.Size = pFootPrint->TotalSize;
			FMappedSubResource initData{};
			initData.pData = pData;
			initData.RowPitch = copyDesc.Size;
			copyDesc.InitData = &initData;
			copyDesc.CpuAccess = ECpuAccess::CAS_WRITE;

			auto bf = MakeWeakRef(device->CreateBuffer(&copyDesc, __FILE__, __LINE__));

			AutoRef<ICopyDraw> cpDraw = MakeWeakRef(device->CreateCopyDraw(__FILE__, __LINE__));
			cpDraw->BindTextureDest(this);
			cpDraw->BindBufferSrc(bf);
			cpDraw->DestSubResource = subRes;
			cpDraw->Mode = ECopyDrawMode::CDM_Buffer2Texture;
			cpDraw->FootPrint.Format = pFootPrint->Format;
			cpDraw->FootPrint.X = 0;
			cpDraw->FootPrint.Y = 0;
			cpDraw->FootPrint.Z = 0;
			cpDraw->FootPrint.Width = pFootPrint->Width;
			cpDraw->FootPrint.Height = pFootPrint->Height;
			cpDraw->FootPrint.Depth = pFootPrint->Depth;
			cpDraw->FootPrint.RowPitch = pFootPrint->RowPitch;
			cpDraw->FootPrint.TotalSize = pFootPrint->RowPitch * pFootPrint->Height;

			FTransientCmd tsCmd(device, EQueueType::QU_Transfer, "Texture.UpdateGpuData");
			auto cmd = tsCmd.GetCmdList();
			cmd->PushGpuDraw(cpDraw.GetPtr());
		}
		else //if (Desc.Usage == EGpuUsage::USAGE_DYNAMIC || Desc.Usage == EGpuUsage::USAGE_STAGING)
		{
			//refCmdList->mContext->UpdateSubresource(mTexture1D, subRes, (D3D11_BOX*)box, pData, rowPitch, depthPitch);
			D3D12_RANGE range{};
			void* pTarData = nullptr;
			if (mGpuResource->Map(0, &range, &pTarData) == S_OK)
			{
				memcpy(pTarData, pData, pFootPrint->RowPitch);
				mGpuResource->Unmap(0, nullptr);
			}
		}
	}

	void DX12Texture::EmitTransition(ICommandList* cmd, const FSubresourceRange& range, EGpuResourceState from, EGpuResourceState to)
	{
		cmd->GetCmdRecorder()->UseResource(this);
		cmd->SetTextureBarrier(this, range, EPipelineStage::PPLS_ALL_COMMANDS, EPipelineStage::PPLS_ALL_COMMANDS, from, to);
	}

	void DX12Texture::SetDebugName(const char* name)
	{
		if (DebugName == "TtAttachBuffer")
		{
			//DebugName = name;
		}
		else
		{
			DebugName = name;
		}
		std::wstring n = StringHelper::strtowstr(name);
		mGpuResource->SetName(n.c_str());

		if (mDeviceRef.GetPtr()->Desc.IsAftermath)
		{
			DX12ResourceDebugMapper::Get()->SetDebugMapper(mGpuResource, name);
		}
	}

	DX12CbView::DX12CbView()
	{

	}
	DX12CbView::~DX12CbView()
	{
		mView = nullptr;
		Buffer = nullptr;
	}
	D3D12_GPU_VIRTUAL_ADDRESS DX12CbView::GetBufferVirtualAddress()
	{
		auto pBuffer = Buffer.UnsafeConvertTo<DX12Buffer>();
		if (pBuffer == nullptr)
			return 0;
		if (pBuffer->mGpuMemory == nullptr)
			return 0;
		return pBuffer->mGpuMemory->GetGPUVirtualAddress();
	}
	bool DX12CbView::Init(DX12GpuDevice* device, IBuffer* pBuffer, const FCbvDesc& desc, const char* file, int line)
	{
		mDeviceRef.FromObject(device);
		ShaderBinder = desc.ShaderBinder;

		UINT alignedSize = desc.BufferSize;
		if (ShaderBinder != nullptr)
		{
			alignedSize = ShaderBinder->Size;
		}
		auto pAlignment = device->GetGpuResourceAlignment();
		if (alignedSize % pAlignment->CBufferAlignment)
		{
			alignedSize = (alignedSize / pAlignment->CBufferAlignment + 1) * pAlignment->CBufferAlignment;
		}
		//alignedSize = (alignedSize + 255) & (~255);

		if (pBuffer == nullptr)
		{
			FBufferDesc bfDesc{};
			bfDesc.SetDefault();
			bfDesc.Size = alignedSize;
			bfDesc.StructureStride = 0;
			bfDesc.InitData = nullptr;
			bfDesc.Type = EBufferType::BFT_CBuffer;
			ASSERT(desc.Usage == EGpuUsage::USAGE_DYNAMIC || desc.Usage == EGpuUsage::USAGE_DEFAULT);
			if (desc.Usage == EGpuUsage::USAGE_DEFAULT)
			{
				bfDesc.Usage = EGpuUsage::USAGE_DEFAULT;
				bfDesc.CpuAccess = (ECpuAccess)0;
			}
			else
			{
				bfDesc.Usage = EGpuUsage::USAGE_DYNAMIC;
				bfDesc.CpuAccess = ECpuAccess::CAS_WRITE;
			}

			Buffer = MakeWeakRef(device->CreateBuffer(&bfDesc, file ? file : __FILE__, line ? line : __LINE__));
			ASSERT(Buffer != nullptr);
			Buffer->SetDebugName("CBV");
		}
		else
		{
			Buffer = pBuffer;
		}
		
		mView = MakeWeakRef(device->mCbvSrvUavAllocator->AllocDX12Heap(file, line));

		D3D12_CONSTANT_BUFFER_VIEW_DESC d3dDesc{};
		d3dDesc.BufferLocation = Buffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
		d3dDesc.SizeInBytes = alignedSize;// Buffer->Desc.Size;

		device->mDevice->CreateConstantBufferView(&d3dDesc, mView->GetCpuAddress(0));

		return true;
	}
	template<>
	struct AuxGpuResourceDestroyer<DX12VbView*>
	{
		static void Destroy(DX12VbView* obj, IGpuDevice* device1)
		{
			delete obj;
		}
	};
	void DX12VbView::DeleteThis()
	{
		mDevice->DelayDestroy(this);
	}
	bool DX12VbView::Init(DX12GpuDevice* device, IBuffer* pBuffer, const FVbvDesc* desc, const char* file, int line)
	{
		Desc = *desc;
		Desc.InitData = nullptr;
		mDevice = device;
		if (pBuffer == nullptr)
		{
			FBufferDesc bfDesc{};
			bfDesc.SetDefault(true);
			bfDesc.Size = desc->Size;
			bfDesc.StructureStride = desc->Stride;
			bfDesc.InitData = desc->InitData;
			bfDesc.Type = EBufferType::BFT_Vertex;
			bfDesc.Usage = desc->Usage;
			bfDesc.CpuAccess = desc->CpuAccess;
			bfDesc.RowPitch = desc->Size;
			bfDesc.DepthPitch = desc->Size;
			Buffer = MakeWeakRef(device->CreateBuffer(&bfDesc, file ? file : __FILE__, line ? line : __LINE__));
			ASSERT(Buffer != nullptr);
			Buffer->SetDebugName("VBV");
		}
		else
		{
			Buffer = pBuffer;
		}
		return true;
	}
	void DX12VbView::SetDebugName(const char* name)
	{
		Buffer->SetDebugName(name);
	}
	template<>
	struct AuxGpuResourceDestroyer<DX12IbView*>
	{
		static void Destroy(DX12IbView* obj, IGpuDevice* device1)
		{
			delete obj;
		}
	};
	void DX12IbView::DeleteThis()
	{
		mDevice->DelayDestroy(this);
	}
	bool DX12IbView::Init(DX12GpuDevice* device, IBuffer* pBuffer, const FIbvDesc* desc, const char* file, int line)
	{
		Desc = *desc;
		Desc.InitData = nullptr;
		mDevice = device;
		if (pBuffer == nullptr)
		{
			FBufferDesc bfDesc{};
			bfDesc.SetDefault(true);
			bfDesc.Size = desc->Size;
			bfDesc.StructureStride = desc->Stride;
			bfDesc.InitData = desc->InitData;
			bfDesc.Type = EBufferType::BFT_Index;
			bfDesc.Usage = desc->Usage;
			bfDesc.CpuAccess = desc->CpuAccess;
			bfDesc.RowPitch = desc->Size;
			bfDesc.DepthPitch = desc->Size;
			Buffer = MakeWeakRef(device->CreateBuffer(&bfDesc, file ? file : __FILE__, line ? line : __LINE__));
			ASSERT(Buffer != nullptr);
			Buffer->SetDebugName("IBV");
		}
		else
		{
			Buffer = pBuffer;
		}
		return true;
	}
	void DX12IbView::SetDebugName(const char* name)
	{
		Buffer->SetDebugName(name);
	}
	DX12SrView::DX12SrView()
	{
	}

	DX12SrView::~DX12SrView()
	{
		auto device = mDeviceRef.GetPtr();
		if (device == nullptr)
			return;
		mView = nullptr;
	}

	void SrvDesc2DX(D3D12_SHADER_RESOURCE_VIEW_DESC* tar, const FSrvDesc* src)
	{
		//memset(tar, 0, sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC));
		if (src->Type == ST_BufferSRV)
			tar->Format = FormatToDXFormat(src->Format);
		else
			tar->Format = FormatToDXFormat(TypelessToViewDefaultFormat(src->Format));
		switch (src->Type)
		{
			case ST_BufferSRV:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_BUFFER;
				tar->Buffer.FirstElement = src->Buffer.FirstElement;
				tar->Buffer.NumElements = src->Buffer.NumElements;
				tar->Buffer.StructureByteStride = src->Buffer.StructureByteStride;
				tar->Buffer.Flags = (D3D12_BUFFER_SRV_FLAGS)src->Buffer.Flags;
			}
			break;
			case ST_Texture1D:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURE1D;
				tar->Texture1D.MipLevels = src->Texture1D.MipLevels;
				tar->Texture1D.MostDetailedMip = src->Texture1D.MostDetailedMip;
			}
			break;
			case ST_Texture1DArray:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURE1DARRAY;
				tar->Texture1DArray.MipLevels = src->Texture1DArray.MipLevels;
				tar->Texture1DArray.MostDetailedMip = src->Texture1DArray.MostDetailedMip;
				tar->Texture1DArray.ArraySize = src->Texture1DArray.ArraySize;
				tar->Texture1DArray.FirstArraySlice = src->Texture1DArray.FirstArraySlice;
			}
			break;
			case ST_Texture2D:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURE2D;
				tar->Texture2D.MipLevels = src->Texture2D.MipLevels;
				tar->Texture2D.MostDetailedMip = src->Texture2D.MostDetailedMip;
				tar->Texture2D.ResourceMinLODClamp = src->Texture2D.ResourceMinLODClamp;
				tar->Texture2D.PlaneSlice = src->Texture2D.PlaneSlice;
			}
			break;
			case ST_Texture2DArray:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURE2DARRAY;
				tar->Texture2DArray.ArraySize = src->Texture2DArray.ArraySize;
				tar->Texture2DArray.FirstArraySlice = src->Texture2DArray.FirstArraySlice;
				tar->Texture2DArray.MipLevels = src->Texture2DArray.MipLevels;
				tar->Texture2DArray.MostDetailedMip = src->Texture2DArray.MostDetailedMip;
			}
			break;
			case ST_Texture2DMS:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURE2DMS;
				//ASSERT(false);
			}
			break;
			case ST_Texture2DMSArray:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURE2DMSARRAY;
				tar->Texture2DMSArray.ArraySize = src->Texture2DMSArray.ArraySize;
				tar->Texture2DMSArray.FirstArraySlice = src->Texture2DMSArray.FirstArraySlice;
				//ASSERT(false);
			}
			break;
			case ST_Texture3D:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURE3D;
				tar->Texture3D.MipLevels = src->Texture3D.MipLevels;
				tar->Texture3D.MostDetailedMip = src->Texture3D.MostDetailedMip;
				//ASSERT(false);
			}
			break;
			case ST_TextureCube:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURECUBE;
				tar->TextureCube.MipLevels = src->TextureCube.MipLevels;
				tar->TextureCube.MostDetailedMip = src->TextureCube.MostDetailedMip;
			}
			break;
			case ST_TextureCubeArray:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_TEXTURECUBEARRAY;
				tar->TextureCubeArray.First2DArrayFace = src->TextureCubeArray.First2DArrayFace;
				tar->TextureCubeArray.MipLevels = src->TextureCubeArray.MipLevels;
				tar->TextureCubeArray.MostDetailedMip = src->TextureCubeArray.MostDetailedMip;
				tar->TextureCubeArray.NumCubes = src->TextureCubeArray.NumCubes;
				//ASSERT(false);
			}
			break;
			case ST_RTAS:
			{
				tar->ViewDimension = D3D12_SRV_DIMENSION::D3D12_SRV_DIMENSION_RAYTRACING_ACCELERATION_STRUCTURE;
				tar->Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
			}
			break;
			default:
				ASSERT(false);
				break;
		}

		switch (tar->Format)
		{
			case DXGI_FORMAT_X24_TYPELESS_G8_UINT:
				tar->Format = DXGI_FORMAT_X24_TYPELESS_G8_UINT;
				if (src->Type == ST_Texture2D)
					tar->Texture2D.PlaneSlice = 1;
				break;
			case DXGI_FORMAT_D24_UNORM_S8_UINT:
			case DXGI_FORMAT_R24G8_TYPELESS:
				tar->Format = DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
				break;
			case DXGI_FORMAT_D32_FLOAT:
			case DXGI_FORMAT_R32_TYPELESS:
				{
					if (src->Type != ESrvType::ST_BufferSRV)
					{
						tar->Format = DXGI_FORMAT_R32_FLOAT;
					}
				}
				break;
			case DXGI_FORMAT_D16_UNORM:
			case DXGI_FORMAT_R16_TYPELESS:
				tar->Format = DXGI_FORMAT_R16_UNORM;
				break;
		}
	}

	bool DX12SrView::Init(DX12GpuDevice* device, IGpuBufferDataBase* pBuffer, const FSrvDesc& desc, const char* file, int line)
	{
		mDeviceRef.FromObject(device);
		Desc = desc;
		Buffer = pBuffer;
		mView = MakeWeakRef(device->mCbvSrvUavAllocator->AllocDX12Heap(file, line));
		//
		D3D12_SHADER_RESOURCE_VIEW_DESC d3dDesc{};
		SrvDesc2DX(&d3dDesc, &desc);
		d3dDesc.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
		if (desc.Type == ESrvType::ST_RTAS)
		{
			d3dDesc.RaytracingAccelerationStructure.Location = ((DX12Buffer*)pBuffer)->GetGPUVirtualAddress();
			Desc.RTASLocation = d3dDesc.RaytracingAccelerationStructure.Location;
		}
		else if (desc.Type == ST_BufferSRV)
		{
			d3dDesc.Format = DXGI_FORMAT::DXGI_FORMAT_UNKNOWN;
			//d3dDesc.Format = DXGI_FORMAT::DXGI_FORMAT_R32_TYPELESS;
		}
		if (d3dDesc.Buffer.Flags & D3D12_BUFFER_UAV_FLAGS::D3D12_BUFFER_UAV_FLAG_RAW)
		{
			d3dDesc.Format = DXGI_FORMAT::DXGI_FORMAT_R32_TYPELESS;
			d3dDesc.Buffer.StructureByteStride = 0;
		}
		auto pD3DRes = (ID3D12Resource*)pBuffer->GetHWBuffer();
		if (Desc.Type == ESrvType::ST_RTAS)
		{
			pD3DRes = nullptr;
		}
		device->mDevice->CreateShaderResourceView(pD3DRes, &d3dDesc, mView->GetCpuAddress(0));
		//mView->Heap->RefResources[0] = Buffer;
		
		return true;
	}
	bool DX12SrView::UpdateBuffer_OnRenderThread(IGpuDevice* device, IGpuBufferDataBase* pBuffer)
	{
		ASSERT(Buffer);
		device->DelayDestroy(Buffer);
		Buffer = pBuffer;
		mFingerPrint++;

		D3D12_SHADER_RESOURCE_VIEW_DESC d3dDesc{};
		d3dDesc.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
		switch (Desc.Type)
		{
		case ESrvType::ST_Texture1D:
			Desc.Texture1D.MipLevels = Buffer.UnsafeConvertTo<ITexture>()->Desc.MipLevels;
			break;
		case ESrvType::ST_Texture1DArray:
			Desc.Texture1DArray.MipLevels = Buffer.UnsafeConvertTo<ITexture>()->Desc.MipLevels;
			break;
		case ESrvType::ST_Texture2D:
			Desc.Texture2D.MipLevels = Buffer.UnsafeConvertTo<ITexture>()->Desc.MipLevels;
			break;
		case ESrvType::ST_Texture2DArray:
			Desc.Texture2DArray.MipLevels = Buffer.UnsafeConvertTo<ITexture>()->Desc.MipLevels;
			break;
		case ESrvType::ST_Texture3D:
			Desc.Texture3D.MipLevels = Buffer.UnsafeConvertTo<ITexture>()->Desc.MipLevels;
			break;
		case ESrvType::ST_TextureCube:
			Desc.TextureCube.MipLevels = Buffer.UnsafeConvertTo<ITexture>()->Desc.MipLevels;
			break;
		case ESrvType::ST_TextureCubeArray:
			Desc.TextureCubeArray.MipLevels = Buffer.UnsafeConvertTo<ITexture>()->Desc.MipLevels;
			break;
		default:
			break;
		}
		SrvDesc2DX(&d3dDesc, &Desc);

		if (mView == nullptr)
		{
			mView = MakeWeakRef(((DX12GpuDevice*)device)->mCbvSrvUavAllocator->AllocDX12Heap(__FILE__, __LINE__));
		}

		auto pD3DRes = (ID3D12Resource*)pBuffer->GetHWBuffer();
		((DX12GpuDevice*)device)->mDevice->CreateShaderResourceView(pD3DRes, &d3dDesc, mView->GetCpuAddress(0));

		//mView->Heap->RefResources[0] = Buffer;
		return true;
	}

	DX12UaView::DX12UaView()
	{
		mView = nullptr;
	}

	DX12UaView::~DX12UaView()
	{
		auto device = mDeviceRef.GetPtr();
		if (device == nullptr)
			return;
		mView = nullptr;
	}

	static void UavDesc2DX(IGpuResource* pBuffer, D3D12_UNORDERED_ACCESS_VIEW_DESC* tar, const FUavDesc* src)
	{
		//memset(tar, 0, sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC));
		if (src->ViewDimension == EDimensionUAV::UAV_DIMENSION_BUFFER)
			tar->Format = FormatToDXFormat(src->Format);
		else
			tar->Format = FormatToDXFormat(TypelessToViewDefaultFormat(src->Format));
		switch (src->ViewDimension)
		{
			case EDimensionUAV::UAV_DIMENSION_BUFFER:
			{
				tar->ViewDimension = D3D12_UAV_DIMENSION::D3D12_UAV_DIMENSION_BUFFER;
				tar->Buffer.FirstElement = src->Buffer.FirstElement;
				tar->Buffer.NumElements = src->Buffer.NumElements;
				tar->Buffer.StructureByteStride = src->Buffer.StructureByteStride;// ((DX12Buffer*)pBuffer)->Desc.StructureStride;
				tar->Buffer.Flags = (D3D12_BUFFER_UAV_FLAGS)src->Buffer.Flags;
				/*if (((DX12Buffer*)pBuffer)->Desc.MiscFlags & RM_BUFFER_ALLOW_RAW_VIEWS)
					tar->Buffer.Flags = D3D12_BUFFER_UAV_FLAG_RAW;
				else
					tar->Buffer.Flags = D3D12_BUFFER_UAV_FLAG_NONE;*/
			}
			break;
			case EDimensionUAV::UAV_DIMENSION_TEXTURE1D:
			{
				tar->ViewDimension = D3D12_UAV_DIMENSION::D3D12_UAV_DIMENSION_TEXTURE1D;
				tar->Texture1D.MipSlice = src->Texture1D.MipSlice;
			}
			break;
			case EDimensionUAV::UAV_DIMENSION_TEXTURE1DARRAY:
			{
				tar->ViewDimension = D3D12_UAV_DIMENSION::D3D12_UAV_DIMENSION_TEXTURE1DARRAY;
				tar->Texture1DArray.ArraySize = src->Texture1DArray.ArraySize;
				tar->Texture1DArray.FirstArraySlice = src->Texture1DArray.FirstArraySlice;
				tar->Texture1DArray.MipSlice = src->Texture1DArray.MipSlice;
			}
			break;
			case EDimensionUAV::UAV_DIMENSION_TEXTURE2D:
			{
				tar->ViewDimension = D3D12_UAV_DIMENSION::D3D12_UAV_DIMENSION_TEXTURE2D;
				tar->Texture2D.MipSlice = src->Texture2D.MipSlice;
				tar->Texture2D.PlaneSlice = src->Texture2D.PlaneSlice;
			}
			break;
			case EDimensionUAV::UAV_DIMENSION_TEXTURE2DARRAY:
			{
				tar->ViewDimension = D3D12_UAV_DIMENSION::D3D12_UAV_DIMENSION_TEXTURE2DARRAY;
				tar->Texture2DArray.ArraySize = src->Texture2DArray.ArraySize;
				tar->Texture2DArray.FirstArraySlice = src->Texture2DArray.FirstArraySlice;
				tar->Texture2DArray.MipSlice = src->Texture2DArray.MipSlice;
				tar->Texture2DArray.PlaneSlice = src->Texture2DArray.PlaneSlice;
			}
			break;
			case EDimensionUAV::UAV_DIMENSION_TEXTURE3D:
			{
				tar->ViewDimension = D3D12_UAV_DIMENSION::D3D12_UAV_DIMENSION_TEXTURE3D;
				tar->Texture3D.MipSlice = src->Texture3D.MipSlice;
				tar->Texture3D.WSize = src->Texture3D.WSize;
				tar->Texture3D.FirstWSlice = src->Texture3D.FirstWSlice;
			}
			break;
			default:
				ASSERT(false);
				break;
		}
	}
	bool DX12UaView::Init(DX12GpuDevice* device, IGpuBufferDataBase* pBuffer, const FUavDesc& desc, const char* file, int line)
	{
		mDeviceRef.FromObject(device);
		Desc = desc;
		Buffer = pBuffer;
		mView = MakeWeakRef(device->mCbvSrvUavAllocator->AllocDX12Heap(file, line));

		D3D12_UNORDERED_ACCESS_VIEW_DESC tmp{};
		UavDesc2DX(pBuffer, &tmp, &desc);
		if (desc.ViewDimension == EDimensionUAV::UAV_DIMENSION_BUFFER)
		{
			tmp.Format = DXGI_FORMAT::DXGI_FORMAT_UNKNOWN;
		}
		if (tmp.Buffer.Flags & D3D12_BUFFER_UAV_FLAGS::D3D12_BUFFER_UAV_FLAG_RAW)
		{
			tmp.Format = DXGI_FORMAT::DXGI_FORMAT_R32_TYPELESS;
			tmp.Buffer.StructureByteStride = 0;
		}
		device->mDevice->CreateUnorderedAccessView((ID3D12Resource*)pBuffer->GetHWBuffer(), nullptr, &tmp, mView->GetCpuAddress(0));

		return true;
	}
	
	DX12RenderTargetView::DX12RenderTargetView()
	{
		mView = nullptr;
	}

	DX12RenderTargetView::~DX12RenderTargetView()
	{
		auto device = mDeviceRef.GetPtr();
		if (device == nullptr)
			return;
		mView = nullptr;
	}

	void RtvDesc2DX(D3D12_RENDER_TARGET_VIEW_DESC* tar, const FRtvDesc* src)
	{
		memset(tar, 0, sizeof(D3D12_RENDER_TARGET_VIEW_DESC));
		tar->Format = FormatToDX12Format(src->Format);
		switch (src->Type)
		{
			case ERtvType::RTV_Buffer:
			{
				tar->Buffer.FirstElement = src->Buffer.FirstElement;
				tar->Buffer.NumElements = src->Buffer.NumElements;
				tar->ViewDimension = D3D12_RTV_DIMENSION_BUFFER;
			}
			break;
			case ERtvType::RTV_Texture1D:
			{
				tar->ViewDimension = D3D12_RTV_DIMENSION_TEXTURE1D;
				tar->Texture1D.MipSlice = src->Texture1D.MipSlice;
			}
			break;
			case ERtvType::RTV_Texture2D:
			{
				tar->ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
				tar->Texture2D.MipSlice = src->Texture2D.MipSlice;
				tar->Texture2D.PlaneSlice = src->Texture2D.MipSlice;
			}
			break;
			case ERtvType::RTV_Texture3D:
			{
				tar->ViewDimension = D3D12_RTV_DIMENSION_TEXTURE3D;
				memcpy(&tar->Texture3D, &src->Texture3D, sizeof(src->Texture3D));
			}
			break;
			case ERtvType::RTV_Texture1DArray:
			{
				tar->ViewDimension = D3D12_RTV_DIMENSION_TEXTURE1DARRAY;
				tar->Texture1DArray.MipSlice = src->Texture1DArray.MipSlice;
				tar->Texture1DArray.ArraySize = src->Texture1DArray.ArraySize;
				tar->Texture1DArray.FirstArraySlice = src->Texture1DArray.FirstArraySlice;
			}
			break;
			case ERtvType::RTV_Texture2DArray:
			{
				tar->ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2DARRAY;
				tar->Texture2DArray.MipSlice = src->Texture2DArray.MipSlice;
				tar->Texture2DArray.ArraySize = src->Texture2DArray.ArraySize;
				tar->Texture2DArray.FirstArraySlice = src->Texture2DArray.FirstArraySlice;
			}
			break;
			case ERtvType::RTV_Texture2DMS:
			{
				tar->ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2DMS;
			}
			break;
			case ERtvType::RTV_Texture2DMSArray:
			{
				tar->ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2DMSARRAY;
			}
			break;
		}

		switch (tar->Format)
		{
		case DXGI_FORMAT_R24G8_TYPELESS:
			tar->Format = DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
			break;
		case DXGI_FORMAT_R32_TYPELESS:
			tar->Format = DXGI_FORMAT_R32_FLOAT;
			break;
		case DXGI_FORMAT_R16_TYPELESS:
			tar->Format = DXGI_FORMAT_R16_UNORM;
			break;
		}
	}
	bool DX12RenderTargetView::Init(DX12GpuDevice* device, ITexture* pBuffer, const FRtvDesc* desc, const char* file, int line)
	{
		mDeviceRef.FromObject(device);
		if (desc != nullptr)
			Desc = *desc;
		GpuResource = pBuffer;
		mView = MakeWeakRef(device->mRtvAllocator->AllocDX12Heap(file, line));

		if (desc == nullptr)
		{
			device->mDevice->CreateRenderTargetView((ID3D12Resource*)pBuffer->GetHWBuffer(), nullptr, mView->GetCpuAddress(0));
		}
		else
		{
			D3D12_RENDER_TARGET_VIEW_DESC	mDesc;
			RtvDesc2DX(&mDesc, desc);

			device->mDevice->CreateRenderTargetView((ID3D12Resource*)pBuffer->GetHWBuffer(), &mDesc, mView->GetCpuAddress(0));
		}

		return true;
	}

	DX12DepthStencilView::DX12DepthStencilView()
	{
	}

	DX12DepthStencilView::~DX12DepthStencilView()
	{
		auto device = mDeviceRef.GetPtr();
		if (device == nullptr)
			return;
		mView = nullptr;
	}

	bool DX12DepthStencilView::Init(DX12GpuDevice* device, ITexture* pBuffer, const FDsvDesc& desc, const char* file, int line)
	{
		mDeviceRef.FromObject(device);
		Desc = desc;
		auto dxPixelFormat = FormatToDX12Format(desc.Format);
		GpuResource = pBuffer;
		mView = MakeWeakRef(device->mDsvAllocator->AllocDX12Heap(file, line));
		
		D3D12_DEPTH_STENCIL_VIEW_DESC	DSVDesc;
		memset(&DSVDesc, 0, sizeof(DSVDesc));
		switch (dxPixelFormat)
		{
		case DXGI_FORMAT_D24_UNORM_S8_UINT:
		case DXGI_FORMAT_D32_FLOAT:
		case DXGI_FORMAT_D16_UNORM:
			DSVDesc.Format = dxPixelFormat;
			break;
		default:
			DSVDesc.Format = DXGI_FORMAT_D32_FLOAT;
			break;
		}
		switch (Desc.Type)
		{
			case DSV_Texture2D:
			{
				DSVDesc.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
				DSVDesc.Texture2D.MipSlice = Desc.MipLevel;
			}
			break;
			case DSV_Texture2DArray:
			{
				DSVDesc.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2DARRAY;
				DSVDesc.Texture2DArray.MipSlice = Desc.MipLevel;
				DSVDesc.Texture2DArray.FirstArraySlice = Desc.ArrayIndex;
				DSVDesc.Texture2DArray.ArraySize = 1;
				//DSVDesc.Texture2DArray.ArraySize = -1;
			}
			break;
			default:
			{
				ASSERT(false);
			}
			break;
		}
		
		device->mDevice->CreateDepthStencilView((ID3D12Resource*)pBuffer->GetHWBuffer(), &DSVDesc, mView->GetCpuAddress(0));

		return true;
	}

	bool DX12AccelerationStructure::Init(DX12GpuDevice* device, const FAccelerationStructureDesc* desc, const char* file, int line)
	{
		// 内部 buffer 都是替调用者创建的，台账归到 CreateAccelerationStructure 的调用点。
		mCreateFile = file ? file : __FILE__;
		mCreateLine = line ? line : __LINE__;
		mMeshes.resize(desc->GeometryCount);
		mGeometryDesc.resize(desc->GeometryCount);
		for (UINT i = 0; i < desc->GeometryCount; i++)
		{
			mMeshes[i] = desc->Geometries[i];

			auto mesh = mMeshes[i].GetPtr();
			auto& geomDesc = mGeometryDesc[i];
			geomDesc.Type = D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES;
			if (desc->GeomFlags != nullptr)
				geomDesc.Flags = (D3D12_RAYTRACING_GEOMETRY_FLAGS)desc->GeomFlags[i];
			else
				geomDesc.Flags = D3D12_RAYTRACING_GEOMETRY_FLAG_NONE;

			auto ib = mesh->GetGeomtryMesh()->IndexBuffer->Buffer.UnsafeConvertTo<DX12Buffer>();
			auto vb = mesh->GetGeomtryMesh()->VertexArray->GetVB(EVertexStreamType::VST_Position)->Buffer.UnsafeConvertTo<DX12Buffer>();
			bool isIndex32 = mesh->GetGeomtryMesh()->IsIndex32;
			auto indexCount = (UINT)(ib->Desc.Size / (isIndex32 ? sizeof(UINT) : sizeof(USHORT)));
			auto vertexCount = (UINT)(vb->Desc.Size / sizeof(v3dxVector3));
			geomDesc.Triangles.IndexBuffer = ib->GetGPUVirtualAddress();
			geomDesc.Triangles.IndexCount = static_cast<UINT>(indexCount);
			geomDesc.Triangles.IndexFormat = isIndex32 ? DXGI_FORMAT_R32_UINT : DXGI_FORMAT_R16_UINT;
			geomDesc.Triangles.Transform3x4 = 0;
			geomDesc.Triangles.VertexFormat = DXGI_FORMAT_R32G32B32_FLOAT;
			geomDesc.Triangles.VertexCount = vertexCount;
			geomDesc.Triangles.VertexBuffer.StartAddress = vb->GetGPUVirtualAddress();
			geomDesc.Triangles.VertexBuffer.StrideInBytes = sizeof(v3dxVector3);
		}
		
		D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAGS buildFlags = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
		D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS& bottomLevelInputs = mBuildDesc.Inputs;
		bottomLevelInputs.DescsLayout = D3D12_ELEMENTS_LAYOUT_ARRAY;
		bottomLevelInputs.Flags = buildFlags;
		bottomLevelInputs.NumDescs = (UINT)mGeometryDesc.size();
		bottomLevelInputs.Type = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL;
		bottomLevelInputs.pGeometryDescs = &mGeometryDesc[0];

		D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO bottomLevelPrebuildInfo = {};
		device->mLastDevice->GetRaytracingAccelerationStructurePrebuildInfo(&bottomLevelInputs, &bottomLevelPrebuildInfo);
		mScratchSize = (UINT)bottomLevelPrebuildInfo.ScratchDataSizeInBytes;
		
		FBufferDesc bfDesc{};
		bfDesc.SetDefault(false, (EBufferType)(EBufferType::BFT_RTAS | EBufferType::BFT_UAV));
		bfDesc.Size = (UINT)bottomLevelPrebuildInfo.ResultDataMaxSizeInBytes;
		bfDesc.RowPitch = bfDesc.Size;
		bfDesc.DepthPitch = bfDesc.Size;
		mGpuBuffer = MakeWeakRef(device->CreateBuffer(& bfDesc, mCreateFile, mCreateLine));

		bfDesc.SetDefault(false, EBufferType::BFT_UAV);
		bfDesc.Size = mScratchSize;
		bfDesc.RowPitch = bfDesc.Size;
		bfDesc.DepthPitch = bfDesc.Size;
		auto pScratchBuffer = MakeWeakRef(device->CreateBuffer(&bfDesc, mCreateFile, mCreateLine));
		
		mBuildDesc.ScratchAccelerationStructureData = pScratchBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
		mBuildDesc.DestAccelerationStructureData = mGpuBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
		{
			FTransientCmd cmd(device, EQueueType::QU_Default, "BuildBLAStructure");
			auto cmdlist = (DX12CommandList*)cmd.GetCmdList();
			//FTransitionScope::Transition(cmdlist, pScratchBuffer, EGpuResourceState::GRS_Uav);
			//FTransitionScope::Transition(cmdlist, mGpuBuffer, EGpuResourceState::GRS_RTAS);
			cmdlist->GetCmdRecorder()->UseResource(this);
			cmdlist->GetCmdRecorder()->UseResource(pScratchBuffer);
			cmdlist->mLastContext->BuildRaytracingAccelerationStructure(&mBuildDesc, 0, nullptr);
		}
		return true;
	}
	bool DX12AStructureInstance::Init(DX12GpuDevice* device, const FAStructureInstanceDesc* desc, IAccelerationStructure* pAStructrure)
	{
		mDesc = *desc;
		mAStructure = pAStructrure;

		return true;
	}
	bool DX12TopAccelerationStructure::Init(DX12GpuDevice* device, const FTopAccelerationStructureDesc* desc, const char* file, int line)
	{
		mDeviceRef.FromObject(device);
		// 内部 buffer/SRV/UAV 都是替调用者创建的，台账归到 CreateTopAccelerationStructure 的调用点。
		mCreateFile = file ? file : __FILE__;
		mCreateLine = line ? line : __LINE__;
		D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAGS buildFlags = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
		D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS& topLevelInputs = mBuildDesc.Inputs;
		topLevelInputs.DescsLayout = D3D12_ELEMENTS_LAYOUT_ARRAY;
		topLevelInputs.Flags = buildFlags;
		topLevelInputs.NumDescs = 1;
		topLevelInputs.Type = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL;
		topLevelInputs.pGeometryDescs = nullptr;
		D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO topLevelPrebuildInfo = {};
		device->mLastDevice->GetRaytracingAccelerationStructurePrebuildInfo(&topLevelInputs, &topLevelPrebuildInfo);
		mScratchSize = (UINT)topLevelPrebuildInfo.ScratchDataSizeInBytes;

		FBufferDesc bfDesc{};
		bfDesc.SetDefault(true, (EBufferType)(EBufferType::BFT_UAV | EBufferType::BFT_SRV | EBufferType::BFT_RTAS));
		bfDesc.Size = (UINT)topLevelPrebuildInfo.ResultDataMaxSizeInBytes;
		bfDesc.Size = ((bfDesc.Size + (sizeof(UINT) - 1)) / sizeof(UINT)) * sizeof(UINT);
		bfDesc.RowPitch = bfDesc.Size;
		bfDesc.DepthPitch = bfDesc.Size;
		mGpuBuffer = MakeWeakRef(device->CreateBuffer(&bfDesc, mCreateFile, mCreateLine));

		FSrvDesc srvDesc{};
		srvDesc.SetRTAS();
		mGpuBufferSRV = MakeWeakRef(device->CreateSRV(mGpuBuffer, &srvDesc, mCreateFile, mCreateLine));

		FUavDesc uavDesc{};
		uavDesc.SetBuffer(true);
		uavDesc.Buffer.NumElements = bfDesc.Size / sizeof(UINT);
		mGpuBufferUAV = MakeWeakRef(device->CreateUAV(mGpuBuffer, &uavDesc, mCreateFile, mCreateLine));

		bfDesc.SetDefault(false, (EBufferType)(EBufferType::BFT_UAV));
		bfDesc.Size = mScratchSize;
		bfDesc.RowPitch = bfDesc.Size;
		bfDesc.DepthPitch = bfDesc.Size;
		mGpuScratchBuffer = MakeWeakRef(device->CreateBuffer(&bfDesc, mCreateFile, mCreateLine));

		return true;
	}
	bool DX12TopAccelerationStructure::IsBuild(DX12GpuDevice* device)
	{
		if (mInstDescs.size() != mBottomASInstances.size())
		{
			mInstDescs.clear();
			for (auto& i : mBottomASInstances)
			{
				D3D12_RAYTRACING_INSTANCE_DESC instDesc;
				instDesc.AccelerationStructure = i->mAStructure->mGpuBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
				instDesc.Flags = i->mDesc.Flags;
				instDesc.InstanceContributionToHitGroupIndex = i->mDesc.InstanceContributionToHitGroupIndex;
				instDesc.InstanceID = i->mDesc.InstanceID;
				instDesc.InstanceMask = i->mDesc.InstanceMask;
				v3dxMatrix4 tMat;
				v3dxMatrix4Transpose(&tMat, &i->mDesc.Matrix);
				memcpy(&instDesc.Transform[0], &tMat.m11, sizeof(float) * 4);
				memcpy(&instDesc.Transform[1], &tMat.m21, sizeof(float) * 4);
				memcpy(&instDesc.Transform[2], &tMat.m31, sizeof(float) * 4);
				mInstDescs.push_back(instDesc);
			}
			mInstanceHash = Hash128::GetHash128((const char*)mInstDescs.data(), (UINT)(sizeof(D3D12_RAYTRACING_INSTANCE_DESC) * mInstDescs.size()));
			
			FBufferDesc bfDesc{};
			bfDesc.SetDefault(false, BFT_SRV);
			bfDesc.CpuAccess = ECpuAccess::CAS_WRITE;
			bfDesc.Usage = EGpuUsage::USAGE_STAGING;
			bfDesc.Size = (UINT)(sizeof(D3D12_RAYTRACING_INSTANCE_DESC) * mBottomASInstances.size());
			bfDesc.RowPitch = bfDesc.Size;
			bfDesc.DepthPitch = bfDesc.Size;
			FMappedSubResource initData{};
			initData.pData = mInstDescs.data();
			initData.RowPitch = bfDesc.Size;
			bfDesc.InitData = &initData;
			auto buffer = MakeWeakRef(device->CreateBuffer(&bfDesc, mCreateFile, mCreateLine));
			mInstanceGpuBuffer = MakeWeakRef(new FUploadBuffer(buffer));
			return true;
		}
		else
		{
			auto saved = mInstanceHash;
			mInstDescs.clear();
			for (auto& i : mBottomASInstances)
			{
				D3D12_RAYTRACING_INSTANCE_DESC instDesc;
				instDesc.AccelerationStructure = i->mAStructure->mGpuBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
				instDesc.Flags = i->mDesc.Flags;
				instDesc.InstanceContributionToHitGroupIndex = i->mDesc.InstanceContributionToHitGroupIndex;
				instDesc.InstanceID = i->mDesc.InstanceID;
				instDesc.InstanceMask = i->mDesc.InstanceMask;
				v3dxMatrix4 tMat;
				v3dxMatrix4Transpose(&tMat, &i->mDesc.Matrix);
				memcpy(&instDesc.Transform[0], &tMat.m11, sizeof(float) * 4);
				memcpy(&instDesc.Transform[1], &tMat.m21, sizeof(float) * 4);
				memcpy(&instDesc.Transform[2], &tMat.m31, sizeof(float) * 4);

				mInstDescs.push_back(instDesc);
			}
			mInstanceHash = Hash128::GetHash128((const char*)mInstDescs.data(), (UINT)(sizeof(D3D12_RAYTRACING_INSTANCE_DESC) * mInstDescs.size()));
			auto result = saved != mInstanceHash;
			if (result)
			{
				UINT size = (UINT)(sizeof(D3D12_RAYTRACING_INSTANCE_DESC) * mBottomASInstances.size());
				memcpy(mInstanceGpuBuffer->GetPtr(), mInstDescs.data(), size);
				/*FBufferDesc bfDesc{};
				bfDesc.SetDefault(false, BFT_SRV);
				bfDesc.CpuAccess = ECpuAccess::CAS_WRITE;
				bfDesc.Usage = EGpuUsage::USAGE_STAGING;
				bfDesc.Size = (UINT)(sizeof(D3D12_RAYTRACING_INSTANCE_DESC) * mBottomASInstances.size());
				bfDesc.RowPitch = bfDesc.Size;
				bfDesc.DepthPitch = bfDesc.Size;
				auto buffer = MakeWeakRef(device->CreateBuffer(&bfDesc, __FILE__, __LINE__));
				mInstanceGpuBuffer = MakeWeakRef(new FUploadBuffer(buffer));*/
			}
			return result;
		}
	}
	bool DX12TopAccelerationStructure::BuildAcclerationStruture()
	{	
		auto device = mDeviceRef.GetPtr();
		if (IsBuild(device) == false)
			return true;

		mBuildDesc.Inputs.InstanceDescs = ((DX12Buffer*)mInstanceGpuBuffer->GetBuffer())->GetGPUVirtualAddress();
		mBuildDesc.ScratchAccelerationStructureData = mGpuScratchBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
		mBuildDesc.DestAccelerationStructureData = mGpuBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
		if (mSourceGpuBuffer != nullptr)
			mBuildDesc.SourceAccelerationStructureData = mSourceGpuBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress();
		else
			mBuildDesc.SourceAccelerationStructureData = 0;

		{
			FTransientCmd cmd(device, EQueueType::QU_Default, "BuildTLAStructure");
			auto cmdlist = ((DX12CommandList*)cmd.GetCmdList());
			cmdlist->GetCmdRecorder()->UseResource(this);
			cmdlist->GetCmdRecorder()->UseResource(mInstanceGpuBuffer->GetBuffer());
			cmdlist->mLastContext->BuildRaytracingAccelerationStructure(&mBuildDesc, 0, nullptr);

			if (mSourceGpuBuffer == nullptr)
			{
				mSourceGpuBuffer = MakeWeakRef(device->CreateBuffer(&mGpuBuffer->Desc, mCreateFile, mCreateLine));
			}
			cmdlist->mLastContext->CopyRaytracingAccelerationStructure(mSourceGpuBuffer.UnsafeConvertTo<DX12Buffer>()->GetGPUVirtualAddress(), 
				mBuildDesc.DestAccelerationStructureData,
				D3D12_RAYTRACING_ACCELERATION_STRUCTURE_COPY_MODE_CLONE);
		}
		
		return true;
	}

	void DX12Bindless::OnBind(UINT index, IGpuResource* resource)
	{
		if (mHeap.Num == 0)
			return;
		auto device = mDeviceRef.GetPtr();
		DX12PagedHeap* handle;
		if (resource)
		{
			handle = (DX12PagedHeap*)resource->GetHWBuffer();
		}
		else
		{
			handle = DX12PagedHeap::GetNullHeap(device, mBindType);
		}
		auto Flags = mBindType == EShaderBindType::SBT_Sampler ? D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER : D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
		handle->BindToHeap(device, mHeap, mStartIndex + index, 0, Flags);
	}
}
NS_END