#pragma once

#include "../../../NativeCode/Base/IUnknown.h"
#include "../../../3rd/native/renderdoc/renderdoc_app.h"

NS_BEGIN

namespace NxRHI
{
	class IGpuDevice;
}
class IRenderContext;
class TR_CLASS()
	IRenderDocTool : public IWeakRefObject
{
	RENDERDOC_API_1_6_0*				mApi;
	NxRHI::IGpuDevice*					mRenderContext = nullptr;
	void*								mHWDevice = nullptr;
	char								mTempLogFile[512];
	void*								mActiveWndHandle = nullptr;
public:
	static IRenderDocTool* GetInstance();
	inline RENDERDOC_API_1_6_0* GetAPI()
	{
		return mApi;
	}
	IRenderDocTool();
	// captureTemplate: 抓帧文件路径前缀 (绝对路径, 含文件名前缀), 由调用方拼好并确保目录存在;
	// native 侧原样交给 RenderDoc, 不做拼接、不做创建; 为空时用 RenderDoc 默认目录。
	void InitRenderDoc(const char* path, const char* captureTemplate);
	void SetGpuDevice(NxRHI::IGpuDevice* rc);

	void SetActiveWindow(void* wndHandle);
	void TriggerCapture();
	void StartFrameCapture();
	bool IsFrameCapturing();
	UINT EndFrameCapture();
	UINT DiscardFrameCapture();

	UINT GetNumCaptures();
	const char* GetCapture(UINT idx, UINT64* timestamp);
	UINT OpenFile(const char* capturedFile);
};

NS_END