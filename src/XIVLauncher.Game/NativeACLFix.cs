using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;
using XIVLauncher.Core;
using XIVLauncher.Game.Exceptions;

namespace XIVLauncher.Game;

public static class NativeACLFix
{
    public static Process LaunchGame
    (
        string                      workingDir,
        string                      exePath,
        string                      arguments,
        IDictionary<string, string> envVars,
        DPIAwareness                dpiAwareness,
        Action<Process>             beforeResume
    )
    {
        Process? process = null;

        var userName = Environment.UserName;

        var pExplicitAccess = new PInvoke.EXPLICIT_ACCESS();
        PInvoke.BuildExplicitAccessWithName
        (
            ref pExplicitAccess,
            userName,
            PInvoke.STANDARD_RIGHTS_ALL | (PInvoke.SPECIFIC_RIGHTS_ALL & ~PInvoke.PROCESS_VM_WRITE),
            PInvoke.GRANT_ACCESS,
            0
        );

        if (PInvoke.SetEntriesInAcl(1, ref pExplicitAccess, nint.Zero, out var newACL) != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        if (!PInvoke.InitializeSecurityDescriptor(out var secDesc, PInvoke.SECURITY_DESCRIPTOR_REVISION))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        if (!PInvoke.SetSecurityDescriptorDacl(ref secDesc, true, newACL, false))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var psecDesc = Marshal.AllocHGlobal(Marshal.SizeOf<PInvoke.SECURITY_DESCRIPTOR>());

        Marshal.StructureToPtr(secDesc, psecDesc, true);

        var lpProcessInformation = new PInvoke.PROCESS_INFORMATION();
        var lpEnvironment        = nint.Zero;

        try
        {
            if (envVars.Count > 0)
            {
                var envstr = string.Join("\0", envVars.Select(entry => entry.Key + "=" + entry.Value));

                lpEnvironment = Marshal.StringToHGlobalAnsi(envstr);
            }

            var lpProcessAttributes = new PInvoke.SECURITY_ATTRIBUTES
            {
                nLength              = Marshal.SizeOf<PInvoke.SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = psecDesc,
                bInheritHandle       = false
            };

            var lpStartupInfo = new PInvoke.STARTUPINFO
            {
                cb = Marshal.SizeOf<PInvoke.STARTUPINFO>()
            };

            var compatLayerPrev = Environment.GetEnvironmentVariable("__COMPAT_LAYER");

            var compat = "RunAsInvoker ";
            compat += dpiAwareness switch
            {
                DPIAwareness.Aware   => "HighDPIAware",
                DPIAwareness.Unaware => "DPIUnaware",
                _                    => throw new ArgumentOutOfRangeException(nameof(dpiAwareness))
            };
            Environment.SetEnvironmentVariable("__COMPAT_LAYER", compat);

            if (!PInvoke.CreateProcess
                (
                    null!,
                    $"\"{exePath}\" {arguments}",
                    ref lpProcessAttributes,
                    nint.Zero,
                    false,
                    PInvoke.CREATE_SUSPENDED,
                    nint.Zero,
                    workingDir,
                    ref lpStartupInfo,
                    out lpProcessInformation
                ))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            Environment.SetEnvironmentVariable("__COMPAT_LAYER", compatLayerPrev);

            DisableSeDebug(lpProcessInformation.hProcess);

            process = new ExistingProcess(lpProcessInformation.hProcess);

            beforeResume.Invoke(process);

            _ = PInvoke.ResumeThread(lpProcessInformation.hThread);

            var stopwatch = Stopwatch.StartNew();

            try
            {
                do
                {
                    if (stopwatch.Elapsed.TotalSeconds > 30)
                        throw new TimeoutException("等待游戏窗口出现超时");

                    if (process.HasExited)
                        throw new GameExitedException(process.ExitCode);

                    Thread.Sleep(100);
                }
                while (nint.Zero == TryFindGameWindow(process));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[NativeACLFix] 等待游戏过程中发生错误。");
                throw;
            }

            if (PInvoke.GetSecurityInfo
                (
                    PInvoke.GetCurrentProcess(),
                    PInvoke.SE_OBJECT_TYPE.SE_KERNEL_OBJECT,
                    PInvoke.SECURITY_INFORMATION.DACL_SECURITY_INFORMATION,
                    nint.Zero,
                    nint.Zero,
                    out var pACL,
                    nint.Zero,
                    nint.Zero
                ) !=
                0)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            if (PInvoke.SetSecurityInfo
                (
                    lpProcessInformation.hProcess,
                    PInvoke.SE_OBJECT_TYPE.SE_KERNEL_OBJECT,
                    PInvoke.SECURITY_INFORMATION.DACL_SECURITY_INFORMATION | PInvoke.SECURITY_INFORMATION.UNPROTECTED_DACL_SECURITY_INFORMATION,
                    nint.Zero,
                    nint.Zero,
                    pACL,
                    nint.Zero
                ) !=
                0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[NativeACLFix] 初始化过程中发生错误，正在终止进程。");

            try
            {
                process?.Kill();
            }
            catch (Exception killEx)
            {
                Log.Error(killEx, "[NativeACLFix] 无法终止进程。");
            }

            throw;
        }
        finally
        {
            Marshal.FreeHGlobal(psecDesc);

            if (!Equals(lpEnvironment, nint.Zero))
                Marshal.FreeHGlobal(lpEnvironment);

            PInvoke.CloseHandle(lpProcessInformation.hThread);
        }

        return process;
    }

    private static void DisableSeDebug(nint processHandle)
    {
        if (!PInvoke.OpenProcessToken(processHandle, PInvoke.TOKEN_QUERY | PInvoke.TOKEN_ADJUST_PRIVILEGES, out var TokenHandle))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var luidDebugPrivilege = new PInvoke.LUID();
        if (!PInvoke.LookupPrivilegeValue(null!, "SeDebugPrivilege", ref luidDebugPrivilege))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var RequiredPrivileges = new PInvoke.PRIVILEGE_SET
        {
            PrivilegeCount = 1,
            Control        = PInvoke.PRIVILEGE_SET_ALL_NECESSARY,
            Privilege      = new PInvoke.LUID_AND_ATTRIBUTES[1]
        };

        RequiredPrivileges.Privilege[0].Luid       = luidDebugPrivilege;
        RequiredPrivileges.Privilege[0].Attributes = PInvoke.SE_PRIVILEGE_ENABLED;

        if (!PInvoke.PrivilegeCheck(TokenHandle, ref RequiredPrivileges, out var bResult))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        if (bResult)
        {
            var TokenPrivileges = new PInvoke.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges     = new PInvoke.LUID_AND_ATTRIBUTES[1]
            };

            TokenPrivileges.Privileges[0].Luid       = luidDebugPrivilege;
            TokenPrivileges.Privileges[0].Attributes = PInvoke.SE_PRIVILEGE_REMOVED;

            if (!PInvoke.AdjustTokenPrivileges(TokenHandle, false, ref TokenPrivileges, 0, nint.Zero, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        PInvoke.CloseHandle(TokenHandle);
    }
    
    private static nint TryFindGameWindow(Process process)
    {
        var hwnd = nint.Zero;

        while (nint.Zero != (hwnd = FindWindowEx(nint.Zero, hwnd, "FFXIVGAME", nint.Zero)))
        {
            _ = GetWindowThreadProcessID(hwnd, out var pid);

            if (pid == process.Id && IsWindowVisible(hwnd))
                break;
        }

        return hwnd;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint FindWindowEx(nint parentHandle, nint hWndChildAfter, string className, nint windowTitle);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint GetWindowThreadProcessID(nint hWnd, out uint lpdwProcessID);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    private static class PInvoke
    {
        public const uint STANDARD_RIGHTS_ALL          = 0x001F0000;
        public const uint SPECIFIC_RIGHTS_ALL          = 0x0000FFFF;
        public const uint PROCESS_VM_WRITE             = 0x0020;
        public const uint GRANT_ACCESS                 = 1;
        public const uint SECURITY_DESCRIPTOR_REVISION = 1;
        public const uint CREATE_SUSPENDED             = 0x00000004;
        public const uint TOKEN_QUERY                  = 0x0008;
        public const uint TOKEN_ADJUST_PRIVILEGES      = 0x0020;
        public const uint PRIVILEGE_SET_ALL_NECESSARY  = 1;
        public const uint SE_PRIVILEGE_ENABLED         = 0x00000002;
        public const uint SE_PRIVILEGE_REMOVED         = 0x00000004;

        public enum MULTIPLE_TRUSTEE_OPERATION
        {
            NO_MULTIPLE_TRUSTEE,
            TRUSTEE_IS_IMPERSONATE
        }

        public enum TRUSTEE_FORM
        {
            TRUSTEE_IS_SID,
            TRUSTEE_IS_NAME,
            TRUSTEE_BAD_FORM,
            TRUSTEE_IS_OBJECTS_AND_SID,
            TRUSTEE_IS_OBJECTS_AND_NAME
        }

        public enum TRUSTEE_TYPE
        {
            TRUSTEE_IS_UNKNOWN,
            TRUSTEE_IS_USER,
            TRUSTEE_IS_GROUP,
            TRUSTEE_IS_DOMAIN,
            TRUSTEE_IS_ALIAS,
            TRUSTEE_IS_WELL_KNOWN_GROUP,
            TRUSTEE_IS_DELETED,
            TRUSTEE_IS_INVALID,
            TRUSTEE_IS_COMPUTER
        }

        public enum SE_OBJECT_TYPE
        {
            SE_UNKNOWN_OBJECT_TYPE,
            SE_FILE_OBJECT,
            SE_SERVICE,
            SE_PRINTER,
            SE_REGISTRY_KEY,
            SE_LMSHARE,
            SE_KERNEL_OBJECT,
            SE_WINDOW_OBJECT,
            SE_DS_OBJECT,
            SE_DS_OBJECT_ALL,
            SE_PROVIDER_DEFINED_OBJECT,
            SE_WMIGUID_OBJECT,
            SE_REGISTRY_WOW64_32KEY
        }

        [Flags]
        public enum SECURITY_INFORMATION
        {
            OWNER_SECURITY_INFORMATION            = 1,
            GROUP_SECURITY_INFORMATION            = 2,
            DACL_SECURITY_INFORMATION             = 4,
            SACL_SECURITY_INFORMATION             = 8,
            UNPROTECTED_SACL_SECURITY_INFORMATION = 0x10000000,
            UNPROTECTED_DACL_SECURITY_INFORMATION = 0x20000000,
            PROTECTED_SACL_SECURITY_INFORMATION   = 0x40000000
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto, Pack = 0)]
        public struct TRUSTEE : IDisposable
        {
            public  nint                       pMultipleTrustee;
            public  MULTIPLE_TRUSTEE_OPERATION MultipleTrusteeOperation;
            public  TRUSTEE_FORM               TrusteeForm;
            public  TRUSTEE_TYPE               TrusteeType;
            private nint                       ptstrName;

            void IDisposable.Dispose()
            {
                if (ptstrName != nint.Zero) Marshal.Release(ptstrName);
            }

            public string Name => Marshal.PtrToStringAuto(ptstrName) ?? string.Empty;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto, Pack = 0)]
        public struct EXPLICIT_ACCESS
        {
            private uint    grfAccessPermissions;
            private uint    grfAccessMode;
            private uint    grfInheritance;
            private TRUSTEE Trustee;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SECURITY_DESCRIPTOR
        {
            public byte   Revision;
            public byte   Sbz1;
            public ushort Control;
            public nint   Owner;
            public nint   Group;
            public nint   Sacl;
            public nint   Dacl;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int    cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int    dwX;
            public int    dwY;
            public int    dwXSize;
            public int    dwYSize;
            public int    dwXCountChars;
            public int    dwYCountChars;
            public int    dwFillAttribute;
            public int    dwFlags;
            public short  wShowWindow;
            public short  cbReserved2;
            public nint   lpReserved2;
            public nint   hStdInput;
            public nint   hStdOutput;
            public nint   hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION
        {
            public nint hProcess;
            public nint hThread;
            public int  dwProcessID;
            public uint dwThreadID;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SECURITY_ATTRIBUTES
        {
            public int  nLength;
            public nint lpSecurityDescriptor;
            public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID
        {
            public uint LowPart;
            public int  HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PRIVILEGE_SET
        {
            public uint PrivilegeCount;
            public uint Control;

            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 1)]
            public LUID_AND_ATTRIBUTES[] Privilege;
        }

        public struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;

            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 1)]
            public LUID_AND_ATTRIBUTES[] Privileges;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern void BuildExplicitAccessWithName
        (
            ref EXPLICIT_ACCESS pExplicitAccess,
            string              pTrusteeName,
            uint                AccessPermissions,
            uint                AccessMode,
            uint                Inheritance
        );

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern int SetEntriesInAcl(int cCountOfExplicitEntries, ref EXPLICIT_ACCESS pListOfExplicitEntries, nint OldAcl, out nint NewAcl);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool InitializeSecurityDescriptor(out SECURITY_DESCRIPTOR pSecurityDescriptor, uint dwRevision);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool SetSecurityDescriptorDacl(ref SECURITY_DESCRIPTOR pSecurityDescriptor, bool bDaclPresent, nint pDacl, bool bDaclDefaulted);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern bool CreateProcess
        (
            string                       lpApplicationName,
            string                       lpCommandLine,
            ref SECURITY_ATTRIBUTES      lpProcessAttributes,
            nint                         lpThreadAttributes,
            bool                         bInheritHandles,
            uint                         dwCreationFlags,
            nint                         lpEnvironment,
            string                       lpCurrentDirectory,
            [In] ref STARTUPINFO         lpStartupInfo,
            out      PROCESS_INFORMATION lpProcessInformation
        );

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(nint hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint ResumeThread(nint hThread);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(nint ProcessHandle, uint DesiredAccess, out nint TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, ref LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool PrivilegeCheck(nint ClientToken, ref PRIVILEGE_SET RequiredPrivileges, out bool pfResult);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool AdjustTokenPrivileges
        (
            nint                 TokenHandle,
            bool                 DisableAllPrivileges,
            ref TOKEN_PRIVILEGES NewState,
            uint                 BufferLengthInBytes,
            nint                 PreviousState,
            uint                 ReturnLengthInBytes
        );

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern uint GetSecurityInfo
        (
            nint                 handle,
            SE_OBJECT_TYPE       ObjectType,
            SECURITY_INFORMATION SecurityInfo,
            nint                 pSidOwner,
            nint                 pSidGroup,
            out nint             pDacl,
            nint                 pSacl,
            nint                 pSecurityDescriptor
        );

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern uint SetSecurityInfo
        (
            nint                 handle,
            SE_OBJECT_TYPE       ObjectType,
            SECURITY_INFORMATION SecurityInfo,
            nint                 psidOwner,
            nint                 psidGroup,
            nint                 pDacl,
            nint                 pSacl
        );

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint GetCurrentProcess();
    }
}
