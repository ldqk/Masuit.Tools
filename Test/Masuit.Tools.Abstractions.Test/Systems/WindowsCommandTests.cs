using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using Masuit.Tools.Win32;
using Xunit;

namespace Masuit.Tools.Abstractions.Test.Systems;

public class WindowsCommandTests
{
    [Fact]
    public void Execute_StillReturnsCommandOutput()
    {
        Assert.SkipUnless(Environment.OSVersion.Platform == PlatformID.Win32NT, "Requires Windows.");
        Assert.Contains("masuit-command-test", WindowsCommand.Execute("echo masuit-command-test"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("invalid\"name.exe")]
    [InlineData("invalid\0name.exe")]
    public void ElevatedExecution_RejectsInvalidApplicationPath(string path)
    {
        Assert.Throws<ArgumentException>(() => WindowsCommand.ExecuteAsSystem(path));
        Assert.Throws<ArgumentException>(() => WindowsCommand.ExecuteAsTrustedInstaller(path));
    }

    [Fact]
    public void ElevatedExecution_RejectsNullCharactersInArguments()
    {
        Assert.Throws<ArgumentException>(() => WindowsCommand.ExecuteAsSystem("cmd.exe", "invalid\0argument"));
        Assert.Throws<ArgumentException>(() => WindowsCommand.ExecuteAsTrustedInstaller("cmd.exe", "invalid\0argument"));
    }

    [Fact]
    public void ElevatedExecution_ExplainsMissingDebugPrivilege()
    {
        Assert.SkipUnless(Environment.OSVersion.Platform == PlatformID.Win32NT, "Requires Windows.");
        using var impersonatedIdentity = WindowsIdentity.GetCurrent(true);
        Assert.SkipWhen(impersonatedIdentity != null, "Requires a non-impersonating test thread.");

        using var whoami = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "whoami.exe"),
            Arguments = "/priv",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        });
        Assert.NotNull(whoami);
        string privileges = whoami.StandardOutput.ReadToEnd();
        whoami.WaitForExit();
        Assert.Equal(0, whoami.ExitCode);
        Assert.SkipWhen(privileges.Contains("SeDebugPrivilege", StringComparison.OrdinalIgnoreCase),
            "Requires a token without SeDebugPrivilege.");

        var systemError = Assert.Throws<Win32Exception>(() => WindowsCommand.ExecuteAsSystem("nonexistent.exe"));
        var installerError = Assert.Throws<Win32Exception>(() => WindowsCommand.ExecuteAsTrustedInstaller("nonexistent.exe"));
        Assert.Equal(1300, systemError.NativeErrorCode);
        Assert.Equal(1300, installerError.NativeErrorCode);
        Assert.Contains("管理员", systemError.Message);
        Assert.Contains("线程模拟令牌", installerError.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ElevatedExecution_UsesExpectedToken(bool trustedInstaller, bool useFullPath)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MASUIT_RUN_ELEVATED_TESTS") == "1",
            "Requires an isolated Windows machine with an elevated administrator process.");
        Assert.SkipUnless(Environment.OSVersion.Platform == PlatformID.Win32NT, "Requires Windows.");

        string output = Path.Combine(Path.GetTempPath(), "masuit-token-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            string executable = useFullPath
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")
                : "cmd";
            string expectedSid = trustedInstaller
                ? "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"
                : "S-1-5-18";
            string arguments = "/d /c whoami /all > \"" + output + "\"";
            int processId = trustedInstaller
                ? WindowsCommand.ExecuteAsTrustedInstaller(executable, arguments)
                : WindowsCommand.ExecuteAsSystem(executable, arguments);
            Assert.True(processId > 0);

            string result = "";
            for (int i = 0; i < 150 && !result.Contains(expectedSid, StringComparison.OrdinalIgnoreCase); i++)
            {
                if (File.Exists(output))
                {
                    try
                    {
                        result = File.ReadAllText(output);
                    }
                    catch (IOException)
                    {
                        // The child process may still be writing the file.
                    }
                }

                Thread.Sleep(100);
            }

            Assert.Contains(expectedSid, result, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(output))
            {
                File.Delete(output);
            }
        }

    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ElevatedExecution_RestoresImpersonationAfterLaunchFailure(bool trustedInstaller)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MASUIT_RUN_ELEVATED_TESTS") == "1",
            "Requires an isolated Windows machine with an elevated administrator process.");
        Assert.SkipUnless(Environment.OSVersion.Platform == PlatformID.Win32NT, "Requires Windows.");

        using var identity = WindowsIdentity.GetCurrent();
        WindowsIdentity.RunImpersonated(identity.AccessToken, () =>
        {
            using var before = WindowsIdentity.GetCurrent(true);
            Assert.NotNull(before);
            try
            {
                string missingExecutable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    Guid.NewGuid().ToString("N") + ".exe");
                var error = Assert.Throws<Win32Exception>(() =>
                {
                    if (trustedInstaller)
                    {
                        WindowsCommand.ExecuteAsTrustedInstaller(missingExecutable);
                    }
                    else
                    {
                        WindowsCommand.ExecuteAsSystem(missingExecutable);
                    }
                });
                Assert.Equal(2, error.NativeErrorCode);
            }
            finally
            {
                using var after = WindowsIdentity.GetCurrent(true);
                Assert.NotNull(after);
                Assert.Equal(before.User, after.User);
            }
        });
    }
}
