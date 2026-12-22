using System.Diagnostics;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class LaunchServiceTests
{
    private sealed class RecordingStarter : IProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];
        public void Start(ProcessStartInfo startInfo) => Started.Add(startInfo);
    }

    private static Item Make(string type, string? target, string? args = null, bool admin = false) =>
        new() { Id = "x", Name = "X", Group = "g", Type = type, Target = target, Args = args, RunAsAdmin = admin };

    [Fact]
    public void Url_OpensWithShell()
    {
        var starter = new RecordingStarter();
        var result = new LaunchService(starter).Launch(Make(ItemTypes.Url, "https://www.bilibili.com"));

        Assert.True(result.Ok);
        Assert.Equal("https://www.bilibili.com/", starter.Started.Single().FileName);
        Assert.True(starter.Started.Single().UseShellExecute);
    }

    [Fact]
    public void AiWeb_OpensAsUrlInFirstVersion()
    {
        var starter = new RecordingStarter();
        var result = new LaunchService(starter).Launch(Make(ItemTypes.AiWeb, "https://claude.ai"));

        Assert.True(result.Ok);
        Assert.Equal("https://claude.ai/", starter.Started.Single().FileName);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows")]
    [InlineData("not a url")]
    public void Url_RejectsNonHttp(string target)
    {
        var starter = new RecordingStarter();
        var result = new LaunchService(starter).Launch(Make(ItemTypes.Url, target));

        Assert.False(result.Ok);
        Assert.Equal("bad_url", result.Error);
        Assert.Empty(starter.Started);
    }

    [Fact]
    public void App_WithExistingFile_SetsArgsWorkingDirAndAdminVerb()
    {
        var file = Path.GetTempFileName();
        try
        {
            var (psi, failure) = LaunchService.BuildStartInfo(Make(ItemTypes.App, file, "--new-window", admin: true));
            Assert.Null(failure);
            Assert.Equal(file, psi!.FileName);
            Assert.Equal("--new-window", psi.Arguments);
            Assert.Equal(Path.GetDirectoryName(file), psi.WorkingDirectory);
            Assert.Equal("runas", psi.Verb);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void App_BareFileName_IsLeftToTheShell()
    {
        var (psi, failure) = LaunchService.BuildStartInfo(Make(ItemTypes.App, "notepad.exe"));
        Assert.Null(failure);
        Assert.Equal("notepad.exe", psi!.FileName);
    }

    [Fact]
    public void App_MissingAbsolutePath_Fails()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "nope.exe");
        var (_, failure) = LaunchService.BuildStartInfo(Make(ItemTypes.App, missing));
        Assert.Equal("target_missing", failure!.Error);
    }

    [Fact]
    public void Target_ExpandsEnvironmentVariables()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mylauncher-env-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("MYLAUNCHER_TEST_DIR", dir);
        try
        {
            var (psi, failure) = LaunchService.BuildStartInfo(Make(ItemTypes.Folder, "%MYLAUNCHER_TEST_DIR%"));
            Assert.Null(failure);
            Assert.Equal("explorer.exe", psi!.FileName);
            Assert.Equal(dir, psi.ArgumentList.Single());
        }
        finally
        {
            Environment.SetEnvironmentVariable("MYLAUNCHER_TEST_DIR", null);
            Directory.Delete(dir);
        }
    }

    [Fact]
    public void AiPrompt_IsNotSupportedYet()
    {
        var result = new LaunchService(new RecordingStarter()).Launch(Make(ItemTypes.AiPrompt, null));
        Assert.Equal("not_supported_yet", result.Error);
    }

    [Fact]
    public void StarterException_BecomesFailure()
    {
        var result = new LaunchService(new ThrowingStarter()).Launch(Make(ItemTypes.Url, "https://a.com"));
        Assert.False(result.Ok);
        Assert.Equal("launch_failed", result.Error);
    }

    private sealed class ThrowingStarter : IProcessStarter
    {
        public void Start(ProcessStartInfo startInfo) => throw new InvalidOperationException("boom");
    }
}
