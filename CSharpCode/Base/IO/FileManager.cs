
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace EngineNS.IO
{
    public struct FScopedResMemory : IDisposable
    {
        public IntPtr Pointer;
        public ulong Offset;
        public ulong Size;
        public TtRes2Memory Res2Mem;
        public bool TryClearCache;
        public unsafe FScopedResMemory(TtRes2Memory r2m, bool tryClear)
            : this(r2m, 0, 0, tryClear)
        {
        }
        /// <summary>
        /// 只取文件的一段: native 的 Ptr(offset,size) 是一次 seek+read 的窗口缓存,
        /// 有效范围从 Ptr 到 Free, 期间同一 F2M 的再次 Ptr 会覆盖它 —— 别同时持有两个窗口。
        /// </summary>
        public unsafe FScopedResMemory(TtRes2Memory r2m, ulong offset, ulong size, bool tryClear)
        {
            TryClearCache = tryClear;
            Res2Mem = r2m;
            Offset = offset;
            var total = r2m.mCoreObject.Length();
            if (size == 0 && total > offset)
                size = total - offset;
            Size = size;
            Pointer = (IntPtr)r2m.mCoreObject.Ptr(offset, size);
        }
        public void Dispose()
        {
            if (Res2Mem==null)
                return;
            Res2Mem.mCoreObject.Free(TryClearCache);
            Res2Mem = null;
            Pointer = IntPtr.Zero; 
            Offset = 0;
            Size = 0;
        }
    }
    public class TtRes2Memory : AuxPtrType<VRes2Memory>
    {
        /// <summary>
        /// F2M 是否已建立 (nEngine 启动时 InitF2MManager)。
        /// 未建立时本类所有入口静默无效: 这样不起引擎的纯托管测试/工具
        /// 不会因为 Core.Window.dll 不在探测路径而 DllNotFound, 也不会读到错的资源路径。
        /// </summary>
        public static bool Available { get; private set; }
        public static void InitF2MManager()
        {
            CoreSDK.InitF2MManager();
            Available = true;
        }
        public static void FinalF2MManager()
        {
            Available = false;
            CoreSDK.FinalF2MManager();
        }
        /// <summary>
        /// 资源统一入口: OS 文件 / apk / mounted tpak 由 C++ 侧的平台实现决定,
        /// 打包后 System.IO 读不到的资源必须走这里。
        /// </summary>
        public static TtRes2Memory CreateFromFile(string file)
        {
            if (!Available)
                return null;
            var ptr = VRes2Memory.CreateFromFile(file);
            if (ptr.IsValidPointer == false)
                return null;
            return new TtRes2Memory(ptr);
        }
        public static void OnBeforeWriteFile(string file)
        {
            if (!Available)
                return;
            VRes2Memory.OnBeforeWriteFile(file);
        }
        public static void OnAfterWriteFile(string file)
        {
            if (!Available)
                return;
            VRes2Memory.OnAfterWriteFile(file);
        }
        public static void OnDeleteFile(string file)
        {
            if (!Available)
                return;
            VRes2Memory.OnDeleteFile(file);
        }
        public static void OnDeleteDir(string dir)
        {
            if (!Available)
                return;
            VRes2Memory.OnDeleteDir(dir);
        }
        public override void Dispose()
        {
            mCoreObject.TryReleaseHolder();
            base.Dispose();
        }
        public TtRes2Memory(VRes2Memory self)
        {
            mCoreObject = self;
        }
        public FScopedResMemory GetMemory(bool tryClearCache = true)
        {
            return new FScopedResMemory(this, tryClearCache);
        }
        /// <summary>按 offset/size 取一段 (size=0 表示到文件尾)。大文件按页读取用这个, 不要整文件 Ptr。</summary>
        public FScopedResMemory GetMemory(ulong offset, ulong size, bool tryClearCache = true)
        {
            return new FScopedResMemory(this, offset, size, tryClearCache);
        }
        public int ResRefCount
        {
            get
            {
                return mCoreObject.GetRefCount();
            }
        }
    }
    [Rtti.Meta("")]
    public class TtFileInfo
    {
        [Rtti.Meta("")]
        public string Path { get; set; }
        [Rtti.Meta("")]
        public string Hash { get; set; }
        public string CalcFileHash(string root)
        {
            return StaticCalcFileHash(Path, root);
        }
        public static string StaticCalcFileHash(string path, string root)
        {
            var file = TtFileManager.CombinePath(root, path);
            var bytes = TtFileManager.ReadAllBytes(file);
            if (bytes==null)
                return null;
            return ComputeSHA256Hash(bytes);
        }
        public static string StaticCalcFileHash(string file)
        {
            var bytes = TtFileManager.ReadAllBytes(file);
            if (bytes==null)
                return null;
            return ComputeSHA256Hash(bytes);
        }
        public bool UpdateHash(string root)
        {
            Hash = CalcFileHash(root);
            return Hash!=null;
        }
        public static string ComputeSHA256Hash(byte[] input)
        {
            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] bytes = sha256.ComputeHash(input);
                StringBuilder builder = new StringBuilder();
                foreach (byte b in bytes)
                {
                    builder.Append(b.ToString("x2"));
                }
                return builder.ToString();
            }
        }
        public static unsafe string ComputeSHA256Hash(void* ptr, ulong size)
        {
            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] input = new byte[size];
                Marshal.Copy((IntPtr)ptr, input, 0, (int)size);
                byte[] bytes = sha256.ComputeHash(input);
                StringBuilder builder = new StringBuilder();
                foreach (byte b in bytes)
                {
                    builder.Append(b.ToString("x2"));
                }
                return builder.ToString();
            }
        }
        public static byte[] HexStringToByteArray(string hexString)
        {
            // 检查字符串长度是否为偶数（每个字节由2个十六进制字符表示）
            if (hexString.Length % 2 != 0)
            {
                throw new ArgumentException("十六进制字符串长度必须为偶数");
            }

            // 创建字节数组
            byte[] bytes = new byte[hexString.Length / 2];

            // 每两个字符转换为一个字节
            for (int i = 0; i < hexString.Length; i += 2)
            {
                string hexByte = hexString.Substring(i, 2);
                bytes[i / 2] = Convert.ToByte(hexByte, 16);
            }

            return bytes;
        }
    }
    public partial class TtFileManager
    {
        internal TtFileManager(string[] args)
        {
            InitDirectory(args);
            SetSysDir(ESystemDir.MetaData, "metadata");
            SetSysDir(ESystemDir.Config, "config");
            SetSysDir(ESystemDir.GraphicEffect, "effect/graphic");
            SetSysDir(ESystemDir.ComputeEffect, "effect/compute");
            SetSysDir(ESystemDir.RayTracingEffect, "effect/raytracing");
            SetSysDir(ESystemDir.Shader, "shaders");
            SetSysDir(ESystemDir.PSO, "pso");
            SetSysDir(ESystemDir.RenderDoc, "renderdoc");
            SetSysDir(ESystemDir.DebugUtility, "debugutility");
            SetSysDir(ESystemDir.AfterMath, "aftermath");
            SetSysDir(ESystemDir.CookedAssets, "cookedassets");
            SetSysDir(ESystemDir.BakeRuntime, "bake/runtime");
            SureDirectory(GetPath(ERootDir.Engine, ESystemDir.MetaData));
            SureDirectory(GetPath(ERootDir.Game, ESystemDir.Config));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.GraphicEffect));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.ComputeEffect));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.RayTracingEffect));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.Shader));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.PSO));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.RenderDoc));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.DebugUtility));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.AfterMath));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.CookedAssets));
            SureDirectory(GetPath(ERootDir.Cache, ESystemDir.BakeRuntime));
            SureDirectory(GetRoot(ERootDir.Cache) + "snapshots/");

#if PWindow
            GpuDump.NvAftermath.SetOutputRoot(GetPath(ERootDir.Cache, ESystemDir.AfterMath));
#endif
        }
        partial void InitDirectory(string[] args);
        public enum ERootDir
        {
            //Root,
            Game,
            Engine,
            PluginContent,
            Editor,
            Cache,
            Cloud,
            Plugin,
            Execute,
            CompileIntermediate, // 必须排在 EngineSource 之前: GetRootDirType 按枚举顺序取首个前缀匹配, 而 EngineSource 的根就是仓库根
            EngineSource,
            PluginSource,
            GameSource,
            Count,
        }
        public enum ESystemDir
        {
            MetaData,
            Config,
            GraphicEffect,
            ComputeEffect,
            RayTracingEffect,
            Shader,
            PSO,
            RenderDoc,
            DebugUtility,
            AfterMath,
            CookedAssets,
            BakeRuntime,
            Count,
        }
        public string BinariesDir { get; private set; }
        public string[] Roots = new string[(int)ERootDir.Count];
        public string[] SysDirs = new string[(int)ESystemDir.Count];
        public string CloudUrlBase = "https://localhost/CloudAssets/";
        public void SetRoot(ERootDir type, string path)
        {
            Roots[(int)type] = GetValidDirectory(path);
            IO.TtFileManager.SureDirectory(Roots[(int)type]);
        }
        public void SetSysDir(ESystemDir type, string path)
        {
            SysDirs[(int)type] = GetValidFileName(path);
        }
        public string GetRoot(ERootDir type)
        {
            return Roots[(int)type];
        }
        public string GetRoot2(RName.ERNameType type)
        {
            switch (type)
            {
                case RName.ERNameType.Engine:
                    return Roots[(int)ERootDir.Engine];
                case RName.ERNameType.Game:
                    return Roots[(int)ERootDir.Game];
                case RName.ERNameType.Cloud:
                    return Roots[(int)ERootDir.Cloud];
                case RName.ERNameType.Runtime:
                    return GetPath(ERootDir.Cache, ESystemDir.BakeRuntime);
            }
            return null;
        }
        public string GetPath(ERootDir root, ESystemDir type)
        {
            return SureAsDirectory(CombinePath(Roots[(int)root], SysDirs[(int)type]));
        }
        public ERootDir GetRootDirType(string path)
        {
            path = GetValidDirectory(path);
            for (ERootDir i= ERootDir.Game; i< ERootDir.Count; i++)
            {
                if (path.StartsWith(GetRoot(i)))
                    return i;
            }
            return ERootDir.Count;
        }
        
        #region Path Op
        public static string GetValidDirectory(string path)
        {
            return GetValidDirectory(path, System.OperatingSystem.IsWindows());
        }
        // Unix 绝对路径以 '/' 开头，只有 Windows 上才去掉前导 '/'
        public static string GetValidDirectory(string path, bool isWindowsHost)
        {
            path = path.Replace('\\', '/');
            if (isWindowsHost && path.StartsWith("/"))
            {
                path = path.Substring(1, path.Length - 1);
            }
            if (path.EndsWith("/") == false)
            {
                path += "/";
            }
            return isWindowsHost ? path.ToLower() : path;
        }
        public static string GetValidFileName(string path)
        {
            return GetValidFileName(path, System.OperatingSystem.IsWindows());
        }
        public static string GetValidFileName(string path, bool isWindowsHost)
        {
            path = path.Replace('\\', '/');
            if (isWindowsHost && path.StartsWith("/"))
            {
                path = path.Substring(1, path.Length - 1);
            }
            return isWindowsHost ? path.ToLower() : path;
        }
        public static string GetBaseDirectory(string path, int numOfParents = 1)
        {
            path = path.Replace('\\', '/');
            if (path.EndsWith("/"))
            {
                path = path.Substring(0, path.Length - 1);
            }
            int count = 0;
            for (int i = path.Length - 1; i >= 0; i--)
            {
                if (path[i] == '/')
                {
                    count++;
                    if (count == numOfParents)
                    {
                        return path.Substring(0, i + 1);
                    }
                }
            }
            return null;
        }
        public static string GetRelativePath(string absoluteSourcePath, string absoluteTargetPath)
        {
            if (!System.IO.Path.IsPathRooted(absoluteSourcePath))
                throw new ArgumentException("Source path is not rooted!");
            if (!System.IO.Path.IsPathRooted(absoluteTargetPath))
                throw new ArgumentException("Target path is not rooted!");

            var strPathTag = absoluteTargetPath.Replace("\\", "/");
            var strPathSrc = absoluteSourcePath.Replace("\\", "/");

            if (strPathTag == strPathSrc)
                return "";

            if (!strPathSrc.EndsWith('/'))
                strPathSrc += "/";
            int intIndex = -1;
            int intPos = strPathSrc.IndexOf('/');

            while (intPos >= 0)
            {
                intPos++;

                if (string.Compare(strPathSrc, 0, strPathTag, 0, intPos, true) != 0)
                    break;

                intIndex = intPos;
                intPos = strPathSrc.IndexOf('/', intPos);
            }

            if (intIndex >= 0)
            {
                strPathTag = strPathTag.Substring(intIndex);
                intPos = strPathSrc.IndexOf('/', intIndex);

                while (intPos >= 0)
                {
                    strPathTag = "../" + strPathTag;
                    intPos = strPathSrc.IndexOf('/', intPos + 1);
                }
            }

            return strPathTag.ToLower();
        }
        private static bool IsSamePathChar(char l, char r)
        {
            if (l == r)
                return true;
            else if (l == '/' && r == '\\')
                return true;
            else if (l == '\\' && r == '/')
                return true;
            else
                return false;
        }
        //dir1/dir2/dir3/file1.txt
        //dir1/dir2/dir3/dir4.dir
        public static string GetLastestPathName(string str)
        {
            str = str.Replace('\\', '/');
            if (str.EndsWith("/"))
            {
                str = str.Substring(0, str.Length - 1);
            }
            var segs = str.Split('/');
            return segs[segs.Length - 1];
        }
        public static string GetParentPathName(string str)
        {
            str = str.Replace('\\', '/');
            if (str.EndsWith("/"))
            {
                str = str.Substring(0, str.Length - 1);
            }
            var pos = str.LastIndexOf('/');
            return str.Substring(0, pos);
        }
        public static string GetPureName(string str, int maxWorld = int.MaxValue)
        {
            var result = GetPureNameImpl(str);
            if (result.Length > maxWorld)
            {
                result = result.Substring(0, maxWorld) + "..";
            }
            return result;
        }
        public static string GetPureNameImpl(string str)
        {
            var filename = EngineNS.IO.TtFileManager.GetLastestPathName(str);
            var pos = filename.LastIndexOf('.');
            if (pos < 0)
                return str;
            return filename.Substring(0, pos);
        }
        public static string GetExtName(string str)
        {
            var filename = EngineNS.IO.TtFileManager.GetLastestPathName(str);
            var pos = filename.LastIndexOf('.');
            if (pos < 0)
                return "";
            return filename.Substring(pos, filename.Length - pos);
        }
        public static string RemoveExtName(string str)
        {
            var pos = str.LastIndexOf('.');
            if (pos < 0)
                return str;
            return str.Substring(0, pos);
        }
        public static string SureAsDirectory(string str)
        {
            if (str.EndsWith("/") == false && str.EndsWith("\\") == false)
                str += "/";
            return str;
        }
        public static string CombinePath(string path1, string path2)
        {
            if (path1.EndsWith("\\") || path1.EndsWith("/"))
            {
                path1 = path1.Substring(0, path1.Length - 1);
            }
            if (path2.StartsWith("\\") || path2.StartsWith("/"))
            {
                path2 = path2.Substring(1, path2.Length - 1);
            }

            var result = path1 + '/' + path2;

            return GetRegularPath(result);
        }
        public static string GetRegularPath(string path)
        {
            path = path.Replace('\\', '/');

            string result = "";
            var segs = path.Split('/');
            List<string> stack = new List<string>();
            for (int i = 0; i < segs.Length; i++)
            {
                if (segs[i] == ".")
                    continue;
                if (segs[i] == "")
                    continue;
                if (segs[i] == "..")
                {
                    if (stack.Count>1)
                    {
                        stack.RemoveAt(stack.Count-1);
                    }
                    else
                    {
                        return path;
                    }
                }
                else
                {
                    stack.Add(segs[i]);
                }
            }
            var pathStartsWithSlash = path.StartsWith("/");
            
            foreach (var i in stack)
            {
                result += "/" + i;
            }

            if (!pathStartsWithSlash)
                return result.Substring(1);
            else
                return result;
        }
        #endregion

        #region Directory & File Op
        public static string[] GetFiles(string path, string searchPattern, bool bAllDirectory = true)
        {
            System.IO.SearchOption option = bAllDirectory ? System.IO.SearchOption.AllDirectories : System.IO.SearchOption.TopDirectoryOnly;
            return System.IO.Directory.GetFiles(path, searchPattern, option);
        }
        public static string[] GetDirectories(string path, string searchPattern, bool bAllDirectory = true)
        {
            System.IO.SearchOption option = bAllDirectory ? System.IO.SearchOption.AllDirectories : System.IO.SearchOption.TopDirectoryOnly;
            return System.IO.Directory.GetDirectories(path, searchPattern, option);
        }
        public static bool DirectoryExists(string path)
        {
            return System.IO.Directory.Exists(path);
        }
        public static bool FileExists(string path)
        {
            return System.IO.File.Exists(path);
        }
        public static void SureDirectory(string path)
        {
            if (DirectoryExists(path) == false)
            {
                CreateDirectory(path);
            }
        }
        public static System.IO.DirectoryInfo CreateDirectory(string path)
        {
            return System.IO.Directory.CreateDirectory(path);
        }
        public static void DeleteDirectory(string path, bool recursive = true)
        {
            // 先注销: F2M 里挂着的句柄和内容缓存会挡住目录删除(Windows 上是共享冲突)
            TtRes2Memory.OnDeleteDir(path);
            try
            {
                if (System.IO.Directory.Exists(path))
                    System.IO.Directory.Delete(path, recursive);
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }
        }
        public static void DeleteFile(string path)
        {
            // 必须先注销再删: 一来 F2M 里还开着的句柄会让下面的 Delete 失败(异常还会被吞掉,
            // 结果就是文件没删掉), 二来注销前 Ptr 会一直返回旧内容, 删除后 Load 依旧成功
            TtRes2Memory.OnDeleteFile(path);
            try
            {
                if (System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }
        }
        public static void CopyFile(string src, string tar, bool bOverride = true)
        {
            if (System.IO.File.Exists(src))
            {
                if (bOverride)
                {
                    // 覆盖目标时目标路径的 F2M 缓存和句柄都是旧的, 先注销
                    TtRes2Memory.OnDeleteFile(tar);
                }
                System.IO.File.Copy(src, tar, bOverride);
            }
        }
        public static void MoveFile(string src, string tar)
        {
            if (System.IO.File.Exists(src))
            {
                // 源路径注销(不留句柄, 否则 Move 会失败), 目标路径可能残留旧内容的缓存
                TtRes2Memory.OnDeleteFile(src);
                TtRes2Memory.OnDeleteFile(tar);
                System.IO.File.Move(src, tar);
            }
        }
        #endregion
        public static System.Security.Cryptography.MD5 GetMD5HashFromFile(string fileName)
        {
            try
            {
                var file = new System.IO.FileStream(fileName, System.IO.FileMode.Open);
                System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create();
                byte[] retVal = md5.ComputeHash(file);
                file.Close();
                return md5;
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return null; 
                //throw new Exception("GetMD5HashFromFile() fail,error:" + ex.Message);
            }
        }

        #region Stream
        public static string ReadAllText(string file, System.Text.Encoding encoding = null)
        {
            if (System.IO.File.Exists(file) == false)
                return null;
            if (encoding == null)
                return System.IO.File.ReadAllText(file);
            return System.IO.File.ReadAllText(file, encoding);
        }
        public static void WriteAllText(string file, string text, System.Text.Encoding encoding = null)
        {
            file = file.ToLower();
            SureDirectory(GetParentPathName(file));
            WriteAllTextImmediately(file, text, encoding);
        }
        public static void WriteAllTextImmediately(string path, string contents, System.Text.Encoding encoding)
        {
            //System.IO.File.WriteAllText(path, contents);
            // 获取文件的字节数据
            if(encoding == null)
                encoding = Encoding.UTF8;
            byte[] data = encoding.GetBytes(contents);

            TtRes2Memory.OnBeforeWriteFile(path);
            // 关键点：使用 FileOptions.WriteThrough
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(data, 0, data.Length);
                // 注意：对于 WriteThrough，调用 Flush 并不是严格必需的，
                // 但调用 Flush(true) 可以进一步确保数据已到达磁盘。
                fs.Flush(true);
                fs.Close();
            }
            TtRes2Memory.OnAfterWriteFile(path);
        }
        public static unsafe byte[] ReadAllBytes(string file)
        {
            if (FileExists(file) == false)
                return null;
            using (var r2m = TtRes2Memory.CreateFromFile(file))
            {
                if (r2m==null)
                    return null;
                using (var res = r2m.GetMemory())
                {
                    var result = new byte[res.Size];
                    fixed (byte* p = &result[0])
                    {
                        CoreSDK.MemoryCopy(p, res.Pointer.ToPointer(), (uint)res.Size);
                    }
                    return result;
                }
            }
            //return System.IO.File.ReadAllBytes(file);
        }
        public static void WriteBytes(string file, byte[] data)
        {
            SureDirectory(GetParentPathName(file));
            // 和 WriteAllTextImmediately 对齐: 重写后 F2M 里的旧内容必须失效
            TtRes2Memory.OnBeforeWriteFile(file);
            System.IO.File.WriteAllBytes(file, data);
            TtRes2Memory.OnAfterWriteFile(file);
        }
        #endregion

        #region xml
        public static string GetXmlText(System.Xml.XmlDocument xml)
        {
            var streamXml = new System.IO.MemoryStream();
            var writer = new System.Xml.XmlTextWriter(streamXml, Encoding.UTF8);
            writer.Formatting = System.Xml.Formatting.Indented;
            xml.Save(writer);
            var reader = new System.IO.StreamReader(streamXml, Encoding.UTF8);
            streamXml.Position = 0;
            var content = reader.ReadToEnd();
            reader.Close();
            streamXml.Close();
            return content;
        }
        public static unsafe System.Xml.XmlDocument LoadXml(string file)
        {
            if (FileExists(file) == false)
                return null;
            using (var res = TtRes2Memory.CreateFromFile(file))
            {
                if (res == null)
                    return null;
                using (var r2m = res.GetMemory())
                using (var stream = new UnmanagedMemoryStream((byte*)r2m.Pointer.ToPointer(), (long)r2m.Size, (long)r2m.Size, FileAccess.Read))
                {
                    var xml = new System.Xml.XmlDocument();
                    xml.Load(stream);
                    return xml;
                }
            }
        }
        public static System.Xml.XmlDocument LoadXmlFromString(string xmlStr)
        {
            if (string.IsNullOrEmpty(xmlStr))
                return null;
            var xml = new System.Xml.XmlDocument();
            try
            {
                xml.LoadXml(xmlStr);
            }
            catch(System.Exception exp)
            { 
                Profiler.Log.WriteException(exp);
                return null;
            }
            return xml;
        }
        public static void SaveObjectToXml(string file, object obj)
        {
            var xml = new System.Xml.XmlDocument();
            var xmlRoot = xml.CreateElement($"Root", xml.NamespaceURI);
            xml.AppendChild(xmlRoot);
            IO.SerializerHelper.WriteObjectMetaFields(xml, xmlRoot, obj);
            var xmlText = IO.TtFileManager.GetXmlText(xml);
            IO.TtFileManager.WriteAllText(file, xmlText);
        }
        public static object LoadXmlToObject(string file, System.Type type)
        {
            var xml = IO.TtFileManager.LoadXml(file);
            if (xml == null)
                return null;
            object pThis = Rtti.TtTypeDescManager.CreateInstance(type);
            IO.SerializerHelper.ReadObjectMetaFields(null, xml.LastChild as System.Xml.XmlElement, ref pThis, null);
            return pThis;
        }
        public static object LoadXmlToObject(string file)
        {
            var xml = IO.TtFileManager.LoadXml(file);
            if (xml == null)
                return null;
            Rtti.TtTypeDesc type = null;
            foreach(System.Xml.XmlAttribute i in xml.LastChild.Attributes)
            {
                if (i.Name == "Type")
                {
                    type = Rtti.TtTypeDesc.TypeOf(i.Value);
                    break;
                }
            }
            if (type == null)
                return null;
            object pThis = Rtti.TtTypeDescManager.CreateInstance(type);
            IO.SerializerHelper.ReadObjectMetaFields(null, xml.LastChild as System.Xml.XmlElement, ref pThis, null);
            return pThis;
        }
        public static T LoadXmlToObject<T>(string file) where T : class, new()
        {
            var xml = IO.TtFileManager.LoadXml(file);
            if (xml == null)
                return null;
            object pThis = null;
            IO.SerializerHelper.ReadObjectMetaFields(null, xml.LastChild as System.Xml.XmlElement, ref pThis, null);
            return (T)pThis;
        }
        public static bool LoadXmlToObject<T>(string file, T host) where T : class, new()
        {
            var xml = IO.TtFileManager.LoadXml(file);
            if (xml == null)
                return false;
            object pThis = host;
            IO.SerializerHelper.ReadObjectMetaFields(null, xml.LastChild as System.Xml.XmlElement, ref pThis, null);
            return true;
        }
        #endregion

        #region json
        public static System.Text.Json.Nodes.JsonNode LoadJsonFromString(string jsonString)
        {
            return System.Text.Json.Nodes.JsonNode.Parse(jsonString);
        }
        public static string SaveJson(System.Text.Json.Nodes.JsonNode jsNode)
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            return jsNode!.ToJsonString(options);
        }
        public static string SaveObjectToJson(object obj, TtJsonOptions options = null)
        {
            //string jsonString = JsonSerializer.Serialize(obj, TtJsonOptions.Options);
            //return jsonString;

            var saveNode = new JsonObject();
            TtAdvancedJsonPartialUpdater.SaveProperties(saveNode, obj, options);
            var jsonString = saveNode.ToJsonString(TtJsonOptions.Options);
            return jsonString;
        }
        public static T LoadObjectFromJson<T>(string jsonStr) where T : class, new()
        {
            using JsonDocument doc = JsonDocument.Parse(jsonStr);
            T result = new T();
            TtAdvancedJsonPartialUpdater.LoadProperties(doc.RootElement, result, null, true);
            //var saveNode = new JsonObject();
            //TtAdvancedJsonPartialUpdater.SaveProperties(saveNode, result, null);
            //var jsonString = saveNode.ToJsonString(TtJsonOptions.Options);
            //File.WriteAllText("d:/tmp.json", jsonString);

            //var s2 = SaveObjectToJson(result);
            //File.WriteAllText("d:/tmp1.json", s2);
            return result;
            //if (result!=null)
            //    return result;
            //return JsonSerializer.Deserialize<T>(jsonStr, TtJsonOptions.Options);
        }
        public static object LoadObjectFromJson(System.Type type, string jsonStr)
        {
            using JsonDocument doc = JsonDocument.Parse(jsonStr);
            var result = Rtti.TtTypeDescManager.CreateInstance(type);

            TtAdvancedJsonPartialUpdater.LoadProperties(doc.RootElement, result, null, true);
            
            return result;
            //return JsonSerializer.Deserialize(jsonStr, type, TtJsonOptions.Options);
        }
        #endregion
    }

    public partial class TtOpenFileDialog
    {
        public string Title { get; set; }
        public string InitialDirectory { get; set; }
        public string Filter { get; set; }
        public bool Multiselect { get; set; }
        public bool ShowReadOnly { get; set; }
        protected string mFileName;
        public string FileName { get => mFileName; }
        protected string[] mFileNames = null;
        public string[] FileNames { get => mFileNames; }
        public int ShowDialog()
        {
            int result = 0;
            ShowDialogImpl(ref result);
            return result;
        }
        partial void ShowDialogImpl(ref int result);
    }
}

namespace EngineNS.UnitTest
{
    [TtTest]
    public class UTest_FileManager
    {
        public void UnitTestEntrance()
        {
            var path = IO.TtFileManager.CombinePath("abc/cda\\bad/", "fdsa/dac");

            var path2 = IO.TtFileManager.CombinePath("abc/cda\\bad/", "../fdsa/dac");

            var path3 = IO.TtFileManager.CombinePath("abc/cda\\bad/", "/../fdsa/dac");
        }
    }
}
