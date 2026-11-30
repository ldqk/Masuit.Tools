using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Masuit.Tools.Win32;

/// <summary>
/// 命令提示符
/// </summary>
public static class WindowsCommand
{
    /// <summary>
    /// 执行一个控制台程序，并获取在控制台返回的数据
    /// </summary>
    /// <param name="dosCommand">dos/cmd命令</param>
    /// <param name="outtime">等待执行时间毫秒值，默认不等待</param>
    /// <returns>控制台输出信息</returns>
    /// <exception cref="SystemException">尚未设置进程 <see cref="P:System.Diagnostics.Process.Id" />，而且不存在可从其确定 <see cref="P:System.Diagnostics.Process.Id" /> 属性的 <see cref="P:System.Diagnostics.Process.Handle" />。- 或 -没有与此 <see cref="T:System.Diagnostics.Process" /> 对象关联的进程。- 或 -您正尝试为远程计算机上运行的进程调用 <see cref="M:System.Diagnostics.Process.WaitForExit(System.Int32)" />。此方法仅对本地计算机上运行的进程可用。</exception>
    /// <exception cref="Win32Exception">未能访问该等待设置。</exception>
    /// <exception cref="Exception">命令参数无效，必须传入一个控制台能被cmd.exe可执行程序; 如：ping 127.0.0.1</exception>
    public static string Execute(string dosCommand, int outtime = 0)
    {
        string output = "";
        if (!string.IsNullOrEmpty(dosCommand))
        {
            using var process = new Process();
            var startinfo = new ProcessStartInfo
            {
                FileName = "cmd.exe", //设定需要执行的命令程序

                //以下是隐藏cmd窗口的方法
                Arguments = "/c" + dosCommand, //设定参数，要输入到命令程序的字符，其中"/c"表示执行完命令后马上退出
                UseShellExecute = false, //不使用系统外壳程序启动
                RedirectStandardInput = false, //不重定向输入
                RedirectStandardOutput = true, //重定向输出，而不是默认的显示在dos控制台上
                CreateNoWindow = true //不创建窗口
            }; //创建进程时使用的一组值，如下面的属性

            process.StartInfo = startinfo;
            if (process.Start()) //开始进程
            {
                if (outtime == 0)
                {
                    process.WaitForExit();
                }
                else
                {
                    process.WaitForExit(outtime);
                }

                output = process.StandardOutput.ReadToEnd(); //读取进程的输出
            }

            return output;
        }

        throw new Exception("命令参数无效，必须传入一个控制台能被cmd.exe可执行程序;\n如：ping 127.0.0.1");
    }

    /// <summary>
    /// 以 LocalSystem 身份启动程序，不等待程序退出。
    /// </summary>
    /// <param name="applicationPath">可执行文件路径或名称。</param>
    /// <param name="arguments">传递给程序的原始命令行参数。</param>
    /// <returns>新进程的 ID。</returns>
    /// <remarks>仅支持 Windows。调用者需要提升的管理员权限及相应令牌权限。</remarks>
    public static int ExecuteAsSystem(string applicationPath, string arguments = "")
    {
        return ExecuteWithSystemToken(applicationPath, arguments, false);
    }

    /// <summary>
    /// 以 TrustedInstaller 身份启动程序，不等待程序退出。
    /// </summary>
    /// <param name="applicationPath">可执行文件路径或名称。</param>
    /// <param name="arguments">传递给程序的原始命令行参数。</param>
    /// <returns>新进程的 ID。</returns>
    /// <remarks>仅支持 Windows。调用者需要提升的管理员权限；此方法会在需要时启动 TrustedInstaller 服务。
    /// 新进程使用服务令牌，用户为 LocalSystem，并带有启用的 TrustedInstaller 服务 SID。</remarks>
    public static int ExecuteAsTrustedInstaller(string applicationPath, string arguments = "")
    {
        return ExecuteWithSystemToken(applicationPath, arguments, true);
    }

    private static int ExecuteWithSystemToken(string applicationPath, string arguments, bool trustedInstaller)
    {
        if (string.IsNullOrWhiteSpace(applicationPath))
        {
            throw new ArgumentException("可执行文件路径不能为空。", nameof(applicationPath));
        }

        if (applicationPath.IndexOfAny(new[] { '"', '\0' }) >= 0 || (arguments != null && arguments.IndexOf('\0') >= 0))
        {
            throw new ArgumentException("可执行文件路径或参数包含无效字符。");
        }

        applicationPath = Environment.ExpandEnvironmentVariables(applicationPath);
        if (applicationPath.IndexOfAny(new[] { '"', '\0' }) >= 0)
        {
            throw new ArgumentException("展开后的可执行文件路径包含无效字符。", nameof(applicationPath));
        }

        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            throw new PlatformNotSupportedException("此操作仅支持 Windows。");
        }

        IntPtr previousToken = IntPtr.Zero;
        IntPtr callerToken = IntPtr.Zero;
        IntPtr debugToken = IntPtr.Zero;
        IntPtr systemToken = IntPtr.Zero;
        IntPtr systemImpersonationToken = IntPtr.Zero;
        IntPtr targetToken = IntPtr.Zero;
        bool impersonating = false;
        try
        {
            if (!OpenThreadToken(GetCurrentThread(), TokenQuery | TokenDuplicate | TokenImpersonate, true, out previousToken))
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 1008)
                {
                    throw new Win32Exception(error, "无法读取当前线程令牌。");
                }

                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery | TokenDuplicate, out callerToken))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取当前进程令牌。");
                }
            }

            IntPtr sourceToken = previousToken != IntPtr.Zero ? previousToken : callerToken;
            debugToken = DuplicateToken(sourceToken, TokenQuery | TokenAdjustPrivileges | TokenImpersonate, 2);
            EnablePrivilege(debugToken, "SeDebugPrivilege");
            if (!SetThreadToken(IntPtr.Zero, debugToken))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法设置线程令牌。");
            }

            impersonating = true;
            systemToken = GetSystemToken();
            systemImpersonationToken = DuplicateToken(systemToken, TokenQuery | TokenAdjustPrivileges | TokenImpersonate, 2);
            EnablePrivilege(systemImpersonationToken, "SeDebugPrivilege");
            if (!SetThreadToken(IntPtr.Zero, systemImpersonationToken))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法模拟 SYSTEM 身份。");
            }

            if (trustedInstaller)
            {
                int serviceProcessId = StartTrustedInstallerService();
                targetToken = OpenProcessAccessToken(serviceProcessId);
                VerifyTrustedInstallerToken(targetToken);
            }
            else
            {
                targetToken = systemToken;
                systemToken = IntPtr.Zero;
            }

            IntPtr primaryToken = DuplicateToken(targetToken,
                TokenQuery | TokenDuplicate | TokenAssignPrimary | TokenAdjustDefault | TokenAdjustSessionId, 1);
            try
            {
                if (!RevertToSelf())
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法在创建进程前退出线程模拟。");
                }

                var startupInfo = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
                var commandLine = new StringBuilder("\"" + applicationPath + "\"" +
                                                    (string.IsNullOrEmpty(arguments) ? "" : " " + arguments));
                if (!CreateProcessWithToken(primaryToken, 0, null, commandLine, 0x10, IntPtr.Zero, null, ref startupInfo, out ProcessInformation process))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new Win32Exception(error, "无法启动高权限进程：" + new Win32Exception(error).Message);
                }

                CloseHandle(process.Thread);
                CloseHandle(process.Process);
                return unchecked((int)process.ProcessId);
            }
            finally
            {
                CloseHandle(primaryToken);
            }
        }
        finally
        {
            int restoreError = 0;
            if (impersonating && !SetThreadToken(IntPtr.Zero, previousToken))
            {
                restoreError = Marshal.GetLastWin32Error();
                if (!RevertToSelf())
                {
                    restoreError = Marshal.GetLastWin32Error();
                }
            }

            CloseIfValid(targetToken);
            CloseIfValid(systemImpersonationToken);
            CloseIfValid(systemToken);
            CloseIfValid(debugToken);
            CloseIfValid(callerToken);
            CloseIfValid(previousToken);
            if (restoreError != 0)
            {
                throw new Win32Exception(restoreError, "无法恢复线程身份。");
            }
        }
    }

    private static IntPtr GetSystemToken()
    {
        var processes = Process.GetProcessesByName("winlogon");
        int lastError = 0;
        try
        {
            foreach (var process in processes)
            {
                IntPtr handle = OpenProcess(0x1000, false, process.Id);
                if (handle == IntPtr.Zero)
                {
                    lastError = Marshal.GetLastWin32Error();
                    continue;
                }

                try
                {
                    if (!OpenProcessToken(handle, TokenQuery | TokenDuplicate, out IntPtr token))
                    {
                        lastError = Marshal.GetLastWin32Error();
                        continue;
                    }

                    try
                    {
                        if (IsLocalSystem(token))
                        {
                            IntPtr result = token;
                            token = IntPtr.Zero;
                            return result;
                        }
                    }
                    finally
                    {
                        CloseIfValid(token);
                    }
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        if (lastError != 0)
        {
            throw new Win32Exception(lastError, "无法读取 SYSTEM 进程令牌。");
        }

        throw new InvalidOperationException("未找到具有 SYSTEM 身份的 winlogon 进程。");
    }

    private static bool IsLocalSystem(IntPtr token)
    {
        GetTokenInformation(token, 1, IntPtr.Zero, 0, out int size);
        int error = Marshal.GetLastWin32Error();
        if (size == 0 || error != 122)
        {
            throw new Win32Exception(error, "无法读取令牌用户信息。");
        }

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, 1, buffer, size, out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取令牌用户信息。");
            }

            return IsWellKnownSid(Marshal.ReadIntPtr(buffer), 22);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IntPtr OpenProcessAccessToken(int processId)
    {
        IntPtr process = OpenProcess(0x1000, false, processId);
        if (process == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开 TrustedInstaller 服务进程。");
        }

        try
        {
            if (!OpenProcessToken(process, TokenQuery | TokenDuplicate, out IntPtr token))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取 TrustedInstaller 服务令牌。");
            }

            return token;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static void VerifyTrustedInstallerToken(IntPtr token)
    {
        IntPtr impersonationToken = DuplicateToken(token, TokenQuery, 2);
        IntPtr sid = IntPtr.Zero;
        try
        {
            if (!ConvertStringSidToSid("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", out sid))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法构造 TrustedInstaller 服务 SID。");
            }

            if (!CheckTokenMembership(impersonationToken, sid, out bool member))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法验证 TrustedInstaller 服务令牌。");
            }

            if (!member || !IsLocalSystem(token))
            {
                throw new InvalidOperationException("服务进程令牌不包含启用的 TrustedInstaller SID。");
            }
        }
        finally
        {
            if (sid != IntPtr.Zero)
            {
                LocalFree(sid);
            }

            CloseHandle(impersonationToken);
        }
    }

    private static int StartTrustedInstallerService()
    {
        IntPtr manager = OpenSCManager(null, null, 1);
        if (manager == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法连接服务控制管理器。");
        }

        try
        {
            IntPtr service = OpenService(manager, "TrustedInstaller", 0x14);
            if (service == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开 TrustedInstaller 服务。");
            }

            try
            {
                if (!QueryServiceStatusEx(service, 0, out ServiceStatusProcess status, Marshal.SizeOf(typeof(ServiceStatusProcess)), out _))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取 TrustedInstaller 服务状态。");
                }

                if (status.CurrentState == 1 && !StartService(service, 0, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 1056)
                    {
                        throw new Win32Exception(error, "无法启动 TrustedInstaller 服务。");
                    }
                }

                var timeout = Stopwatch.StartNew();
                while (timeout.ElapsedMilliseconds < 30000)
                {
                    if (!QueryServiceStatusEx(service, 0, out status, Marshal.SizeOf(typeof(ServiceStatusProcess)), out _))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取 TrustedInstaller 服务状态。");
                    }

                    if (status.CurrentState == 4 && status.ProcessId != 0)
                    {
                        return unchecked((int)status.ProcessId);
                    }

                    if (status.CurrentState == 1)
                    {
                        throw new Win32Exception((int)status.Win32ExitCode, "TrustedInstaller 服务未能运行。");
                    }

                    Thread.Sleep(100);
                }

                throw new TimeoutException("等待 TrustedInstaller 服务启动超时。");
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    private static IntPtr DuplicateToken(IntPtr token, uint access, int type)
    {
        if (!DuplicateTokenEx(token, access, IntPtr.Zero, 2, type, out IntPtr result))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法复制令牌。");
        }

        return result;
    }

    private static void EnablePrivilege(IntPtr token, string name)
    {
        if (!LookupPrivilegeValue(null, name, out Luid luid))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法查找权限 " + name + "。");
        }

        var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
        if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法启用权限 " + name + "。");
        }

        int error = Marshal.GetLastWin32Error();
        if (error != 0)
        {
            if (error == 1300)
            {
                throw new Win32Exception(error, "当前访问令牌未包含权限 " + name +
                                                "。请以管理员身份运行调用程序；如果已经提升，请检查线程模拟令牌和本地安全策略。");
            }

            throw new Win32Exception(error, "无法启用权限 " + name + "。");
        }
    }

    private static void CloseIfValid(IntPtr handle)
    {
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
        }
    }

    private const uint TokenAssignPrimary = 0x0001;
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenImpersonate = 0x0004;
    private const uint TokenQuery = 0x0008;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenAdjustDefault = 0x0080;
    private const uint TokenAdjustSessionId = 0x0100;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode;
        public uint CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenThreadToken(IntPtr thread, uint access, bool openAsSelf, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetThreadToken(IntPtr thread, IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool RevertToSelf();
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr duplicate);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupPrivilegeValue(string system, string name, out Luid luid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges privileges, int length, IntPtr previous, IntPtr returnLength);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information, int length, out int returnLength);
    [DllImport("advapi32.dll")] private static extern bool IsWellKnownSid(IntPtr sid, int type);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSidToSid(string stringSid, out IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CheckTokenMembership(IntPtr token, IntPtr sid, out bool member);
    [DllImport("advapi32.dll", EntryPoint = "CreateProcessWithTokenW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessWithToken(IntPtr token, uint logonFlags, string application, StringBuilder commandLine, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManager(string machine, string database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool StartService(IntPtr service, int count, IntPtr arguments);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatusEx(IntPtr service, int level, out ServiceStatusProcess status, int size, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CloseServiceHandle(IntPtr handle);
}
