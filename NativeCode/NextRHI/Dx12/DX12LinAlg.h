#pragma once
#include "DX12PreHead.h"

NS_BEGIN

namespace NxRHI
{
	// Linear Algebra(feature 77) 的枚举与结构体只存在于 Agility SDK preview 头里，
	// 而引擎统一用系统 Windows SDK 头(10.0.26100 -> D3D12_SDK_VERSION 616)编译。
	// 这里按 preview 1.722 的定义做本地镜像：
	//   typedef enum D3D12_LINEAR_ALGEBRA_TIER
	//   { D3D12_LINEAR_ALGEBRA_TIER_NOT_SUPPORTED = 0, D3D12_LINEAR_ALGEBRA_TIER_1_0 = 0x10 };
	//   typedef struct D3D12_FEATURE_DATA_LINEAR_ALGEBRA_SUPPORT
	//   { _Out_ D3D12_LINEAR_ALGEBRA_TIER LinearAlgebraTier; }   // 单字段，没有 NodeIndex
	// 数值/尺寸必须与 preview 头完全一致，否则 CheckFeatureSupport 会返回
	// DEVICE_CHECKFEATURESUPPORT_MISMATCHED_DATA_SIZE。
	enum TT_LINEAR_ALGEBRA_TIER : UINT
	{
		TT_LINEAR_ALGEBRA_TIER_NOT_SUPPORTED = 0,
		TT_LINEAR_ALGEBRA_TIER_1_0 = 0x10,
	};
	struct TT_LINEAR_ALGEBRA_SUPPORT_DATA
	{
		TT_LINEAR_ALGEBRA_TIER LinearAlgebraTier = TT_LINEAR_ALGEBRA_TIER_NOT_SUPPORTED;
	};
	static constexpr D3D12_FEATURE TT_D3D12_FEATURE_LINEAR_ALGEBRA_SUPPORT = (D3D12_FEATURE)77;

	// 进程级 D3D12 core 绑定的结果。
	// 绑定一旦成功就不可回退(SetSDKVersion 没有反操作)，所以每一步都要在提交前判定。
	enum ELinAlgRedirectResult
	{
		LA_REDIRECT_NOT_TRIED = 0,
		LA_REDIRECT_OK,
		LA_REDIRECT_BAD_VERSION,        // 请求版本为 0
		LA_REDIRECT_BAD_PATH,           // 绝对路径 / 空路径：loader 会静默接受然后炸在 CreateDevice
		LA_REDIRECT_NO_DEV_MODE,        // preview core 自带开发者模式检查，躲不开
		LA_REDIRECT_CORE_MISSING,       // 找不到 core，或 core 没有 D3D12SDKVersion 导出
		LA_REDIRECT_CORE_TOO_OLD,       // core 导出的版本 < 请求版本
		LA_REDIRECT_UNSUPPORTED_API,    // 系统 d3d12.dll 没有 ID3D12SDKConfiguration
		LA_REDIRECT_SET_VERSION_FAILED, // SetSDKVersion 自己返回失败
		LA_REDIRECT_NO_EXPERIMENTAL_SHADER_MODELS, // 绑定成功但 D3D12EnableExperimentalFeatures 失败
		LA_REDIRECT_ALREADY_APPLIED,    // 之前已用别的参数绑定过(再调会拆掉已建 device)
	};

	struct FDx12LinAlgStatus
	{
		ELinAlgRedirectResult Result = LA_REDIRECT_NOT_TRIED;
		bool DevModeEnabled = false;
		UINT RequestedVersion = 0;
		UINT CoreVersion = 0;    // precheck 从 core 自己的导出表读到的
		UINT AppliedVersion = 0; // 真正提交给 SetSDKVersion 的
		std::string AppliedPath; // 规范化后的 exe 相对路径
		const char* GetResultText() const;
	};

	bool NxIsWindowsDeveloperModeEnabled();
	// Select the stable app-local runtime before any debug layer or device is created.
	bool NxInitStableDx12Sdk(UINT sdkVersion, const char* sdkPath);

	// 把本进程的 D3D12 core 绑定到 sdkPath(相对 exe 目录) 下的 core，并开启 experimental shader models。
	// 顺序固定为 devmode -> precheck -> SetSDKVersion -> EnableExperimentalFeatures，
	// 必须在本进程任何 D3D12 device 创建之前调用。
	// sdkPath 必须是相对路径：实测绝对路径会让 SetSDKVersion 返回 S_OK，
	// 但随后的 D3D12CreateDevice 永久失败(0x887E0003)且不回退 inbox core。
	const FDx12LinAlgStatus& NxApplyDx12SdkRedirect(UINT sdkVersion, const char* sdkPath);
	const FDx12LinAlgStatus& NxGetDx12LinAlgStatus();
}

NS_END