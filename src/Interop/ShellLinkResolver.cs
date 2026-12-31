using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace OrbitLauncher.Interop
{
    /// <summary>
    /// Metadata extracted from a selected .exe, .lnk, .url, or shell:AppsFolder item.
    /// </summary>
    public class ResolvedShortcutInfo
    {
        public string DisplayName { get; set; }
        public string SourcePath { get; set; }
        public string TargetPath { get; set; }
        public string Arguments { get; set; }
        public string WorkingDirectory { get; set; }
        public BitmapSource Icon { get; set; }
    }

    public class InstalledShellApp
    {
        public string Name { get; set; }
        public string AppId { get; set; }
        public string ShellPath { get; set; }
        public BitmapSource Icon { get; set; }
    }

    public class ShellAppLaunchTarget
    {
        public string ExecutablePath { get; set; }
        public string Arguments { get; set; }
        public string WorkingDirectory { get; set; }
    }

    /// <summary>
    /// Resolves Windows .lnk/.url shortcuts, enumerates installed Windows Store/Desktop/PWA apps
    /// via FOLDERID_AppsFolder, and extracts high-DPI alpha-blended icons via IShellItemImageFactory.
    /// </summary>
    public static class ShellLinkResolver
    {
        private const int MAX_PATH = 260;
        public const string ShellAppsPrefix = "shell:AppsFolder\\";

        private static readonly Guid FOLDERID_AppsFolder = new Guid("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
        private static readonly Guid BHID_EnumItems = new Guid("94f60519-2850-4924-aa5a-d15e84868039");

        public static bool IsShellAppPath(string path)
        {
            return !string.IsNullOrWhiteSpace(path)
                && path.StartsWith(ShellAppsPrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsWebUrl(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            Uri uri;
            return Uri.TryCreate(path.Trim(), UriKind.Absolute, out uri)
                && (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase));
        }

        public static bool DoesShellAppExist(string shellPath)
        {
            if (!IsShellAppPath(shellPath)) return false;

            IShellItemImageFactory factory = null;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                int hr = SHCreateItemFromParsingName(shellPath, IntPtr.Zero, ref iid, out factory);
                return hr == 0 && factory != null;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (factory != null && Marshal.IsComObject(factory))
                {
                    Marshal.ReleaseComObject(factory);
                }
            }
        }

        /// <summary>
        /// Resolves the underlying Win32 executable path and arguments for a shell:AppsFolder
        /// desktop application or Start Menu link so features like Run as Administrator and
        /// Open File Location work seamlessly. Returns null for sandboxed UWP/PWA apps.
        /// </summary>
        public static ShellAppLaunchTarget TryResolveShellAppTarget(string shellPath)
        {
            if (!IsShellAppPath(shellPath)) return null;

            IShellItem2 item2 = null;
            try
            {
                Guid iid = typeof(IShellItem2).GUID;
                int hr = SHCreateItemFromParsingName(shellPath, IntPtr.Zero, ref iid, out item2);
                if (hr != 0 || item2 == null) return null;

                // PKEY_Link_TargetParsingPath {B9B4B3FC-2B51-4A42-B5D8-324146AFCF25}, pid 2
                // PKEY_Link_Arguments         {436F2667-14E2-4FEB-B30A-146C53B5B674}, pid 100
                string target = ReadShellItemPropertyString(item2, new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
                if (string.IsNullOrWhiteSpace(target)) return null;

                target = Environment.ExpandEnvironmentVariables(target.Trim());
                if (!File.Exists(target) && !Directory.Exists(target))
                {
                    return null;
                }

                string args = ReadShellItemPropertyString(item2, new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674"), 100);
                string workDir = File.Exists(target) ? (Path.GetDirectoryName(target) ?? string.Empty) : target;

                return new ShellAppLaunchTarget
                {
                    ExecutablePath = target,
                    Arguments = args ?? string.Empty,
                    WorkingDirectory = workDir
                };
            }
            catch
            {
                return null;
            }
            finally
            {
                if (item2 != null && Marshal.IsComObject(item2))
                {
                    Marshal.ReleaseComObject(item2);
                }
            }
        }

        private static string ReadShellItemPropertyString(IShellItem2 item, Guid fmtid, uint pid)
        {
            PROPERTYKEY pk = new PROPERTYKEY { fmtid = fmtid, pid = pid };
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (item.GetString(ref pk, out ptr) == 0 && ptr != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(ptr) ?? string.Empty;
                }
            }
            catch
            {
            }
            finally
            {
                if (ptr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(ptr);
                }
            }
            return string.Empty;
        }

        public static List<InstalledShellApp> EnumerateInstalledApps()
        {
            List<InstalledShellApp> results = new List<InstalledShellApp>();
            IShellItem folder = null;
            IEnumShellItems enumerator = null;
            IntPtr pEnum = IntPtr.Zero;

            try
            {
                Guid iidShellItem = typeof(IShellItem).GUID;
                Guid kf = FOLDERID_AppsFolder;
                int hr = SHGetKnownFolderItem(ref kf, 0, IntPtr.Zero, ref iidShellItem, out folder);
                if (hr != 0 || folder == null) return results;

                Guid bhid = BHID_EnumItems;
                Guid iidEnum = typeof(IEnumShellItems).GUID;
                hr = folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out pEnum);
                if (hr != 0 || pEnum == IntPtr.Zero) return results;

                enumerator = (IEnumShellItems)Marshal.GetObjectForIUnknown(pEnum);
                Marshal.Release(pEnum);
                pEnum = IntPtr.Zero;

                IShellItem item;
                uint fetched;
                HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                while (enumerator.Next(1, out item, out fetched) == 0 && fetched == 1)
                {
                    try
                    {
                        string name = ReadShellDisplayName(item, 0x00000000); // SIGDN_NORMALDISPLAY
                        string appId = ReadShellDisplayName(item, 0x80018001); // SIGDN_PARENTRELATIVEPARSING

                        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(appId))
                        {
                            if (!seenIds.Contains(appId) && !IsNoiseAppEntry(name))
                            {
                                seenIds.Add(appId);
                                results.Add(new InstalledShellApp
                                {
                                    Name = name.Trim(),
                                    AppId = appId,
                                    ShellPath = ShellAppsPrefix + appId
                                });
                            }
                        }
                    }
                    finally
                    {
                        if (item != null && Marshal.IsComObject(item))
                        {
                            Marshal.ReleaseComObject(item);
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (pEnum != IntPtr.Zero) Marshal.Release(pEnum);
                if (enumerator != null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
                if (folder != null && Marshal.IsComObject(folder)) Marshal.ReleaseComObject(folder);
            }

            results.Sort(delegate(InstalledShellApp a, InstalledShellApp b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return results;
        }

        private static bool IsNoiseAppEntry(string name)
        {
            return name.IndexOf("Uninstall", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ReadShellDisplayName(IShellItem item, uint sigdn)
        {
            IntPtr pName = IntPtr.Zero;
            try
            {
                if (item.GetDisplayName(sigdn, out pName) == 0 && pName != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(pName) ?? string.Empty;
                }
            }
            finally
            {
                if (pName != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pName);
                }
            }
            return string.Empty;
        }

        public static ResolvedShortcutInfo Resolve(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("File path is required.", "filePath");
            }

            if (IsShellAppPath(filePath))
            {
                string trimmedShell = filePath.Trim();
                string appId = trimmedShell.Substring(ShellAppsPrefix.Length);
                return new ResolvedShortcutInfo
                {
                    DisplayName = appId,
                    SourcePath = trimmedShell,
                    TargetPath = trimmedShell,
                    Arguments = string.Empty,
                    WorkingDirectory = string.Empty,
                    Icon = ExtractIcon(trimmedShell, string.Empty, 96)
                };
            }

            if (IsWebUrl(filePath))
            {
                string cleanUrl = filePath.Trim();
                Uri uri = new Uri(cleanUrl);
                return new ResolvedShortcutInfo
                {
                    DisplayName = uri.Host,
                    SourcePath = cleanUrl,
                    TargetPath = cleanUrl,
                    Arguments = string.Empty,
                    WorkingDirectory = string.Empty,
                    Icon = null
                };
            }

            string fullPath = Path.GetFullPath(filePath);
            string ext = Path.GetExtension(fullPath);

            ResolvedShortcutInfo info = new ResolvedShortcutInfo();
            info.SourcePath = fullPath;
            info.TargetPath = fullPath;
            info.Arguments = string.Empty;
            info.WorkingDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty;
            info.DisplayName = Path.GetFileNameWithoutExtension(fullPath);

            if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                ResolveLnkProperties(fullPath, info);
            }
            else if (string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
            {
                ResolveUrlFileProperties(fullPath, info);
            }
            else if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
            {
                string friendly = TryGetFriendlyExeName(fullPath);
                if (!string.IsNullOrWhiteSpace(friendly))
                {
                    info.DisplayName = friendly;
                }
            }

            if (string.IsNullOrWhiteSpace(info.DisplayName))
            {
                info.DisplayName = Path.GetFileNameWithoutExtension(fullPath);
            }

            info.Icon = ExtractIcon(fullPath, info.TargetPath, 96);
            return info;
        }

        private static void ResolveUrlFileProperties(string urlFilePath, ResolvedShortcutInfo info)
        {
            info.DisplayName = Path.GetFileNameWithoutExtension(urlFilePath);
            info.WorkingDirectory = string.Empty;

            try
            {
                string[] lines = File.ReadAllLines(urlFilePath);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    {
                        string targetUrl = line.Substring(4).Trim();
                        if (!string.IsNullOrWhiteSpace(targetUrl))
                        {
                            info.TargetPath = targetUrl;
                        }
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        private static void ResolveLnkProperties(string lnkPath, ResolvedShortcutInfo info)
        {
            IShellLinkW link = null;
            IPersistFile persistFile = null;
            try
            {
                link = (IShellLinkW)new ShellLink();
                persistFile = (IPersistFile)link;
                persistFile.Load(lnkPath, 0); // STGM_READ

                StringBuilder targetBuilder = new StringBuilder(MAX_PATH);
                WIN32_FIND_DATAW findData = new WIN32_FIND_DATAW();
                int hr = link.GetPath(targetBuilder, targetBuilder.Capacity, out findData, 0);
                string resolvedTarget = hr == 0 ? targetBuilder.ToString().Trim() : string.Empty;

                if (!string.IsNullOrWhiteSpace(resolvedTarget))
                {
                    resolvedTarget = Environment.ExpandEnvironmentVariables(resolvedTarget);
                    info.TargetPath = resolvedTarget;
                }
                else
                {
                    // UWP / Shell IDList shortcuts have no plain Win32 file target; launch via .lnk directly.
                    info.TargetPath = string.Empty;
                }

                StringBuilder argsBuilder = new StringBuilder(1024);
                if (link.GetArguments(argsBuilder, argsBuilder.Capacity) == 0)
                {
                    info.Arguments = argsBuilder.ToString().Trim();
                }

                StringBuilder workDirBuilder = new StringBuilder(MAX_PATH);
                if (link.GetWorkingDirectory(workDirBuilder, workDirBuilder.Capacity) == 0)
                {
                    string wd = Environment.ExpandEnvironmentVariables(workDirBuilder.ToString().Trim());
                    if (!string.IsNullOrWhiteSpace(wd))
                    {
                        info.WorkingDirectory = wd;
                    }
                    else if (!string.IsNullOrWhiteSpace(info.TargetPath))
                    {
                        info.WorkingDirectory = Path.GetDirectoryName(info.TargetPath) ?? string.Empty;
                    }
                }

                // Prefer the shortcut's human-readable filename (e.g. "Visual Studio Code"),
                // unless it is missing/empty.
                string lnkName = Path.GetFileNameWithoutExtension(lnkPath);
                if (!string.IsNullOrWhiteSpace(lnkName))
                {
                    info.DisplayName = lnkName;
                }
                else if (!string.IsNullOrWhiteSpace(info.TargetPath) && File.Exists(info.TargetPath))
                {
                    info.DisplayName = TryGetFriendlyExeName(info.TargetPath);
                }
            }
            catch
            {
                // Keep defaults; .lnk can still be launched directly via ShellExecute.
            }
            finally
            {
                if (persistFile != null && Marshal.IsComObject(persistFile))
                {
                    Marshal.ReleaseComObject(persistFile);
                }
                if (link != null && Marshal.IsComObject(link))
                {
                    Marshal.ReleaseComObject(link);
                }
            }
        }

        public static string TryGetFriendlyExeName(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return string.Empty;
            }

            try
            {
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
                string desc = fvi.FileDescription != null ? fvi.FileDescription.Trim() : string.Empty;
                string prod = fvi.ProductName != null ? fvi.ProductName.Trim() : string.Empty;
                string candidate = !string.IsNullOrWhiteSpace(desc) ? desc : prod;

                // Avoid overly generic OS descriptions like "Setup" or empty strings.
                if (!string.IsNullOrWhiteSpace(candidate) && candidate.Length <= 48)
                {
                    return candidate;
                }
                if (!string.IsNullOrWhiteSpace(prod) && prod.Length <= 48)
                {
                    return prod;
                }
            }
            catch
            {
                // Ignore version info errors on restricted executables.
            }

            return Path.GetFileNameWithoutExtension(exePath);
        }

        /// <summary>
        /// Extracts a crisp, alpha-channel-preserved BitmapSource icon for the given path.
        /// </summary>
        public static BitmapSource ExtractIcon(string primaryPath, string fallbackPath, int sizePx)
        {
            BitmapSource img = TryExtractWithShellItemImageFactory(primaryPath, sizePx);
            if (img != null) return img;

            if (!string.IsNullOrWhiteSpace(fallbackPath) &&
                !string.Equals(fallbackPath, primaryPath, StringComparison.OrdinalIgnoreCase))
            {
                img = TryExtractWithShellItemImageFactory(fallbackPath, sizePx);
                if (img != null) return img;
            }

            img = TryExtractWithAssociatedIcon(primaryPath);
            if (img != null) return img;

            if (!string.IsNullOrWhiteSpace(fallbackPath))
            {
                img = TryExtractWithAssociatedIcon(fallbackPath);
                if (img != null) return img;
            }

            return null;
        }

        private static BitmapSource TryExtractWithShellItemImageFactory(string path, int sizePx)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            bool isShellUri = IsShellAppPath(path);
            if (!isShellUri && !File.Exists(path) && !Directory.Exists(path))
            {
                return null;
            }

            IShellItemImageFactory factory = null;
            IntPtr hBitmap = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
                if (hr != 0 || factory == null)
                {
                    return null;
                }

                SIZE size = new SIZE { cx = sizePx, cy = sizePx };
                hr = factory.GetImage(size, SIIGBF.SIIGBF_ICONONLY | SIIGBF.SIIGBF_BIGGERSIZEOK, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero)
                {
                    hr = factory.GetImage(size, SIIGBF.SIIGBF_RESIZETOFIT, out hBitmap);
                }

                if (hr != 0 || hBitmap == IntPtr.Zero)
                {
                    return null;
                }

                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(hBitmap);
                }
                if (factory != null && Marshal.IsComObject(factory))
                {
                    Marshal.ReleaseComObject(factory);
                }
            }
        }

        private static BitmapSource TryExtractWithAssociatedIcon(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            try
            {
                using (Icon ico = Icon.ExtractAssociatedIcon(path))
                {
                    if (ico == null) return null;
                    BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    return source;
                }
            }
            catch
            {
                return null;
            }
        }

        #region COM Interop Declarations

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink
        {
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, out WIN32_FIND_DATAW pfd, int fFlags);
            int GetIDList(out IntPtr ppidl);
            int SetIDList(IntPtr pidl);
            int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            int GetHotkey(out short pwHotkey);
            int SetHotkey(short wHotkey);
            int GetShowCmd(out int piShowCmd);
            int SetShowCmd(int iShowCmd);
            int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            int Resolve(IntPtr hwnd, int fFlags);
            int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [Flags]
        private enum SIIGBF
        {
            SIIGBF_RESIZETOFIT = 0x00,
            SIIGBF_BIGGERSIZEOK = 0x01,
            SIIGBF_MEMORYONLY = 0x02,
            SIIGBF_ICONONLY = 0x04,
            SIIGBF_THUMBNAILONLY = 0x08,
            SIIGBF_INCACHEONLY = 0x10
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93")]
        private interface IShellItem2
        {
            [PreserveSig]
            int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig]
            int GetParent(out IntPtr ppsi);
            [PreserveSig]
            int GetDisplayName(uint sigdnName, out IntPtr ppszName);
            [PreserveSig]
            int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig]
            int Compare(IntPtr psi, uint hint, out int piOrder);
            [PreserveSig]
            int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
            [PreserveSig]
            int GetPropertyStoreWithCreateObject(int flags, IntPtr punkCreateObject, ref Guid riid, out IntPtr ppv);
            [PreserveSig]
            int GetPropertyStoreForKeys(IntPtr rgKeys, uint cKeys, int flags, ref Guid riid, out IntPtr ppv);
            [PreserveSig]
            int GetPropertyDescriptionList(ref PROPERTYKEY keyType, ref Guid riid, out IntPtr ppv);
            [PreserveSig]
            int Update(IntPtr pbc);
            [PreserveSig]
            int GetProperty(ref PROPERTYKEY key, out object ppropvar);
            [PreserveSig]
            int GetCLSID(ref PROPERTYKEY key, out Guid pclsid);
            [PreserveSig]
            int GetFileTime(ref PROPERTYKEY key, out long pft);
            [PreserveSig]
            int GetInt32(ref PROPERTYKEY key, out int pi);
            [PreserveSig]
            int GetString(ref PROPERTYKEY key, out IntPtr ppsz);
            [PreserveSig]
            int GetUInt32(ref PROPERTYKEY key, out uint pui);
            [PreserveSig]
            int GetUInt64(ref PROPERTYKEY key, out ulong pull);
            [PreserveSig]
            int GetBool(ref PROPERTYKEY key, out bool pf);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem2 ppv);

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        private interface IShellItem
        {
            [PreserveSig]
            int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig]
            int GetParent(out IShellItem ppsi);
            [PreserveSig]
            int GetDisplayName(uint sigdnName, out IntPtr ppszName);
            [PreserveSig]
            int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig]
            int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("70629033-e363-4a28-a567-0db78006e6d7")]
        private interface IEnumShellItems
        {
            [PreserveSig]
            int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IShellItem rgelt, out uint pceltFetched);
            [PreserveSig]
            int Skip(uint celt);
            [PreserveSig]
            int Reset();
            [PreserveSig]
            int Clone(out IEnumShellItems ppenum);
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderItem(
            ref Guid rfid,
            uint flags,
            IntPtr hToken,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        #endregion
    }
}
