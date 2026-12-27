#include "DX12LinAlg.h"

NS_BEGIN

namespace NxRHI
{
	// d3d12.h 里的 CLSID_D3D12SDKConfiguration 只是 DEFINE_GUID 产生的 extern 声明(除非整个工程开 INITGUID)，
	// 这里用同值的本地常量，避免给引擎全局加 initguid.h。
	static const GUID TT_CLSID_D3D12SDKConfiguration =
	{ 0x7cda6aca, 0xa03e, 0x49c8, { 0x94, 0x58, 0x03, 0x34, 0xd2, 0x0e, 0x07, 0xce } };

	const char* FDx12LinAlgStatus::GetResultText() const
	{
		switch (Result)
		{
		case LA_REDIRECT_NOT_TRIED:          return "not-tried";
		case LA_REDIRECT_OK:                 return "ok";
		case LA_REDIRECT_BAD_VERSION:        return "bad-version";
		case LA_REDIRECT_BAD_PATH:           return "bad-path(only exe-relative path is accepted)";
		case LA_REDIRECT_NO_DEV_MODE:        return "windows-developer-mode-disabled";
		case LA_REDIRECT_CORE_MISSING:       return "core-missing";
		case LA_REDIRECT_CORE_TOO_OLD:       return "core-too-old";
		case LA_REDIRECT_UNSUPPORTED_API:    return "id3d12sdkconfiguration-unavailable";
		case LA_REDIRECT_SET_VERSION_FAILED: return "set-sdk-version-failed";
		case LA_REDIRECT_NO_EXPERIMENTAL_SHADER_MODELS: return "enable-experimental-shader-models-failed";
		case LA_REDIRECT_ALREADY_APPLIED:    return "already-applied-with-different-args";
		default:                             return "?";
		}
	}

	bool NxIsWindowsDeveloperModeEnabled()
	{
		HKEY key = nullptr;
		if (::RegOpenKeyExW(HKEY_LOCAL_MACHINE,
			L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\AppModelUnlock",
			0, KEY_READ, &key) != ERROR_SUCCESS)
		{
			return false;
		}
		DWORD value = 0;
		DWORD size = sizeof(value);
		DWORD type = 0;
		auto hr = ::RegQueryValueExW(key, L"AllowDevelopmentWithoutDevLicense",
			nullptr, &type, reinterpret_cast<LPBYTE>(&value), &size);
		::RegCloseKey(key);
		return hr == ERROR_SUCCESS && type == REG_DWORD && value == 1;
	}

	namespace
	{
		SRWLOCK				gRedirectLock = SRWLOCK_INIT;
		FDx12LinAlgStatus	gRedirectStatus;
		FDx12LinAlgStatus	gRedirectConflict;
		bool				gRedirectApplied = false;
		bool				gStableRuntimeSelected = false;

		struct FLockGuard
		{
			explicit FLockGuard(SRWLOCK* lock) : mLock(lock)
			{
				::AcquireSRWLockExclusive(mLock);
			}
			~FLockGuard()
			{
				::ReleaseSRWLockExclusive(mLock);
			}
			SRWLOCK* mLock;
		};

		// 返回带尾部分隔符的 exe 目录；SetSDKVersion 的 SDKPath 就是相对它解释的。
		std::string GetExeDirectory()
		{
			wchar_t buf[MAX_PATH * 2] = {};
			DWORD len = ::GetModuleFileNameW(nullptr, buf, (DWORD)(sizeof(buf) / sizeof(buf[0])));
			if (len == 0 || len >= (DWORD)(sizeof(buf) / sizeof(buf[0])))
				return std::string();

			std::wstring exePath(buf, len);
			auto pos = exePath.find_last_of(L"\\/");
			if (pos == std::wstring::npos)
				return std::string();
			return StringHelper::wstrtostr(exePath.substr(0, pos + 1));
		}

		// 绝对路径会被 loader 当成 exe 相对路径再拼一次，结果是 SetSDKVersion 假成功、
		// CreateDevice 永久 0x887E0003 且不回退 inbox core，所以必须在提交前拦掉。
		bool IsExeRelativeSdkPath(const char* path)
		{
			if (path == nullptr || path[0] == 0)
				return false;
			if (path[0] == '\\' || path[0] == '/')
				return false;
			if (path[1] == ':')
				return false;
			return true;
		}

		std::string NormalizeSdkPath(const char* path)
		{
			std::string result(path);
			for (auto& ch : result)
			{
				if (ch == '/')
					ch = '\\';
			}
			if (result.empty() == false && result.back() != '\\')
				result += '\\';
			return result;
		}

		// 只读 core 自己导出的 D3D12SDKVersion，不改 loader 状态(实测做完进程仍落 inbox core)。
		bool ReadCoreExportedVersion(const std::string& sdkPath, UINT* outVersion)
		{
			std::string exeDir = GetExeDirectory();
			if (exeDir.empty())
				return false;

			std::string corePath = exeDir + sdkPath + "D3D12Core.dll";
			auto widePath = StringHelper::strtowstr(corePath);
			HMODULE core = ::LoadLibraryExW(widePath.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
			if (core == nullptr)
			{
				VFX_LTRACE(ELTT_Error, "[LinAlg] precheck: cannot load \"%s\" (err=%u)\r\n",
					corePath.c_str(), (UINT)::GetLastError());
				return false;
			}

			auto proc = ::GetProcAddress(core, "D3D12SDKVersion");
			if (proc == nullptr)
			{
				VFX_LTRACE(ELTT_Error, "[LinAlg] precheck: \"%s\" exports no D3D12SDKVersion\r\n", corePath.c_str());
				return false;
			}

			*outVersion = *reinterpret_cast<const UINT*>(proc);
			VFX_LTRACE(ELTT_Warning, "[LinAlg] precheck: \"%s\" -> D3D12SDKVersion = %u\r\n",
				corePath.c_str(), *outVersion);
			return true;
		}
	}

	bool NxInitStableDx12Sdk(UINT sdkVersion, const char* sdkPath)
	{
		FLockGuard guard(&gRedirectLock);
		if (gRedirectApplied)
		{
			VFX_LTRACE(ELTT_Error, "[DX12] Cannot switch from the Linear Algebra preview to a stable runtime in this process.\r\n");
			return false;
		}
		if (gStableRuntimeSelected)
			return true;

		// Keep one runtime for the lifetime of the process, including the system fallback.
		gStableRuntimeSelected = true;
		if (sdkVersion == 0 || !sdkPath || !*sdkPath)
		{
			VFX_LTRACE(ELTT_Warning, "[DX12] No app-local Agility SDK found. Using the default D3D12 runtime.\r\n");
			return true;
		}

		// SetSDKVersion requires developer mode on some systems. The retail factory does not.
		AutoRef<ID3D12SDKConfiguration1> config;
		AutoRef<ID3D12DeviceFactory> factory;
		auto hr = ::D3D12GetInterface(TT_CLSID_D3D12SDKConfiguration, IID_PPV_ARGS(config.GetAddressOf()));
		if (SUCCEEDED(hr))
			hr = config->CreateDeviceFactory(sdkVersion, sdkPath, IID_PPV_ARGS(factory.GetAddressOf()));
		if (SUCCEEDED(hr))
			hr = factory->ApplyToGlobalState();
		if (FAILED(hr))
		{
			VFX_LTRACE(ELTT_Warning, "[DX12] Agility SDK %u (%s) unavailable, hr=0x%08X. Using the default D3D12 runtime.\r\n",
				sdkVersion, sdkPath, (UINT)hr);
			return true;
		}
		VFX_LTRACE(ELTT_Graphics, "[DX12] Agility SDK %u selected from %s\r\n", sdkVersion, sdkPath);
		return true;
	}

	const FDx12LinAlgStatus& NxApplyDx12SdkRedirect(UINT sdkVersion, const char* sdkPath)
	{
		FLockGuard guard(&gRedirectLock);
		if (gStableRuntimeSelected)
		{
			gRedirectConflict.Result = LA_REDIRECT_ALREADY_APPLIED;
			gRedirectConflict.RequestedVersion = sdkVersion;
			VFX_LTRACE(ELTT_Error, "[DX12] Linear Algebra preview must be requested before the first DX12 system.\r\n");
			return gRedirectConflict;
		}

		const char* oldPath = sdkPath != nullptr ? sdkPath : "";
		if (gRedirectApplied)
		{
			if (gRedirectStatus.AppliedVersion == sdkVersion && gRedirectStatus.AppliedPath == oldPath)
				return gRedirectStatus;

			// 已经用别的参数绑定过：再调 SetSDKVersion 会拆掉已创建的 device，只能拒绝。
			gRedirectConflict = gRedirectStatus;
			gRedirectConflict.Result = LA_REDIRECT_ALREADY_APPLIED;
			gRedirectConflict.RequestedVersion = sdkVersion;
			VFX_LTRACE(ELTT_Error, "[LinAlg] D3D12 core already bound to version %u (\"%s\"), "
				"rejecting new request version %u (\"%s\")\r\n",
				gRedirectStatus.AppliedVersion, gRedirectStatus.AppliedPath.c_str(), sdkVersion, oldPath);
			return gRedirectConflict;
		}

		gRedirectStatus = FDx12LinAlgStatus();
		gRedirectStatus.RequestedVersion = sdkVersion;
		gRedirectStatus.DevModeEnabled = NxIsWindowsDeveloperModeEnabled();

		if (sdkVersion == 0)
		{
			gRedirectStatus.Result = LA_REDIRECT_BAD_VERSION;
			VFX_LTRACE(ELTT_Error, "[LinAlg] request rejected: SDKVersion is 0\r\n");
			return gRedirectStatus;
		}
		if (IsExeRelativeSdkPath(sdkPath) == false)
		{
			gRedirectStatus.Result = LA_REDIRECT_BAD_PATH;
			VFX_LTRACE(ELTT_Error, "[LinAlg] request rejected: SDKPath \"%s\" must be relative to the process exe\r\n",
				oldPath);
			return gRedirectStatus;
		}
		if (gRedirectStatus.DevModeEnabled == false)
		{
			gRedirectStatus.Result = LA_REDIRECT_NO_DEV_MODE;
			VFX_LTRACE(ELTT_Error, "[LinAlg] request rejected: Windows developer mode is disabled, "
				"Agility SDK preview cores refuse to load without it\r\n");
			return gRedirectStatus;
		}

		gRedirectStatus.AppliedPath = NormalizeSdkPath(sdkPath);
		UINT coreVersion = 0;
		if (ReadCoreExportedVersion(gRedirectStatus.AppliedPath, &coreVersion) == false)
		{
			gRedirectStatus.Result = LA_REDIRECT_CORE_MISSING;
			return gRedirectStatus;
		}
		gRedirectStatus.CoreVersion = coreVersion;
		if (coreVersion < sdkVersion)
		{
			gRedirectStatus.Result = LA_REDIRECT_CORE_TOO_OLD;
			VFX_LTRACE(ELTT_Error, "[LinAlg] request rejected: core version %u < requested %u\r\n",
				coreVersion, sdkVersion);
			return gRedirectStatus;
		}

		ID3D12SDKConfiguration* cfg = nullptr;
		HRESULT hr = ::D3D12GetInterface(TT_CLSID_D3D12SDKConfiguration,
			__uuidof(ID3D12SDKConfiguration),
			reinterpret_cast<void**>(&cfg));
		if (FAILED(hr) || cfg == nullptr)
		{
			gRedirectStatus.Result = LA_REDIRECT_UNSUPPORTED_API;
			VFX_LTRACE(ELTT_Error, "[LinAlg] D3D12GetInterface(SDKConfiguration) failed: hr=0x%08X\r\n",
				(UINT)hr);
			return gRedirectStatus;
		}

		hr = cfg->SetSDKVersion(sdkVersion, gRedirectStatus.AppliedPath.c_str());
		cfg->Release();
		cfg = nullptr;
		if (FAILED(hr))
		{
			gRedirectStatus.Result = LA_REDIRECT_SET_VERSION_FAILED;
			VFX_LTRACE(ELTT_Error, "[LinAlg] SetSDKVersion(%u, \"%s\") failed: hr=0x%08X\r\n",
				sdkVersion, gRedirectStatus.AppliedPath.c_str(), (UINT)hr);
			return gRedirectStatus;
		}

		gRedirectStatus.Result = LA_REDIRECT_OK;
		gRedirectStatus.AppliedVersion = sdkVersion;
		gRedirectApplied = true;
		VFX_LTRACE(ELTT_Warning, "[LinAlg] D3D12 core bound: requested=%u actual=%u path=\"%s\"\r\n",
			sdkVersion, coreVersion, gRedirectStatus.AppliedPath.c_str());

		// Linear Algebra(feature 77) 与 SM6.10 本身都挂在 experimental shader model 下：
		// 实测只绑定 preview core 而不开这个开关时，feature 77 仍返回 NOT_SUPPORTED、
		// CheckFeatureSupport(SHADER_MODEL) 也停在 6.9，后续建 PSO 必然失败。
		// 必须在创建任何 device 之前调用；参数列表必须稳定，重复用不同列表调用会让已建 device 全部 DEVICE_REMOVED。
		hr = ::D3D12EnableExperimentalFeatures(1, &D3D12ExperimentalShaderModels, nullptr, nullptr);
		if (FAILED(hr))
		{
			gRedirectStatus.Result = LA_REDIRECT_NO_EXPERIMENTAL_SHADER_MODELS;
			VFX_LTRACE(ELTT_Error, "[LinAlg] D3D12EnableExperimentalFeatures(ExperimentalShaderModels) failed: hr=0x%08X\r\n",
				(UINT)hr);
			return gRedirectStatus;
		}
		VFX_LTRACE(ELTT_Warning, "[LinAlg] experimental shader models enabled (SM6.10 + feature 77 usable)\r\n");
		return gRedirectStatus;
	}

	const FDx12LinAlgStatus& NxGetDx12LinAlgStatus()
	{
		FLockGuard guard(&gRedirectLock);
		return gRedirectStatus;
	}
}

NS_END