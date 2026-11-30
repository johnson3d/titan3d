// res_2_memory.h
//
//
// Author : johnson
// Modifer :	
// Create Timer :	 2004-10-24 4:04
// Modify Timer :	
//-------------------------------------------------------------------------------------------------
#ifndef __res_2_memory_h__2004_10_24_4_04__
#define __res_2_memory_h__2004_10_24_4_04__

#pragma once
typedef const void * VResPtr;

#include "../IUnknown.h"

NS_BEGIN

struct VRes2Memory;
class XndAttribute;
struct FResPointerGuard
{
	VRes2Memory* Resource = nullptr;
	UINT64 Offset = 0;
	UINT64 Size = 0;
	VResPtr Pointer = nullptr;
	bool TryClearCache = true;
	FResPointerGuard(VRes2Memory* res, UINT64 offset = 0, UINT64 size = 0, bool tryClearCache = true);
	~FResPointerGuard();
};

struct TR_CLASS()
	VRes2Memory : public EngineNS::IWeakRefObject
{
protected:
	friend struct FResPointerGuard;
	friend class XndAttribute;
public:
	static VRes2Memory* CreateFromFile(LPCSTR pszFile);
	static void OnBeforeWriteFile(LPCSTR pszFile);
	static void OnAfterWriteFile(LPCSTR pszFile);
	// 文件被删/被移走时必须调一次: 否则 F2M 里还挂着旧句柄和旧内容,
	// LoadXnd 会对已经不存在的文件继续返回成功(实测现象).
	static void OnDeleteFile(LPCSTR pszFile);
	// 目录被整个删掉时用: 注销该目录下所有已打开的 F2M(否则 Windows 上句柄会让目录删不掉)
	static void OnDeleteDir(LPCSTR pszDir);
	virtual VResPtr		Ptr(UINT64 offset = 0, UINT64 size = 0) = 0;
	virtual vBOOL		Free(bool bTryClearCache = true) = 0;

	virtual UINT64		Length() const = 0;
	virtual LPCSTR		Name() const = 0; 

	virtual bool		TryReleaseHolder()
	{
		return false;
	}
	virtual int		GetRefCount()
	{
		return 0;
	}
	virtual void OnBeforeWriteFile() {}
	virtual void OnAfterWriteFile() {}
};

struct VResFactory : public EngineNS::IWeakRefObject
{
	virtual VRes2Memory* CreateRes(LPCSTR pszFile,vBOOL bShareFile) = 0;
	virtual bool IsDownloading(LPCSTR pszFile) = 0;
	virtual LPCSTR GetDefaultResource(LPCSTR pszFile) = 0;
};

NS_END

#endif // end #ifndef __res_2_memory_h__2004_10_24_4_04__
