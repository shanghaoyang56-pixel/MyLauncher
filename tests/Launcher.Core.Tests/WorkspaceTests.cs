using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Recorder : IProcessStarter
    {
        public readonly List<string> Started = [];
        public void Start(System.Diagnostics.ProcessStartInfo s) => Started.Add(s.FileName + " " + s.Arguments);
    }

    [Fact]
    public void OpensMembersInOrderAndReportsFailures()
    {
        var rec = new Recorder();
        var hub = new LauncherHub(new ConfigService(_dir), new LaunchService(rec));
        hub.Reload();
        var a = hub.AddItem("https://a.example.com", "A", "home");
        var b = hub.AddItem("https://b.example.com", "B", "home");
        var missingFolder = hub.AddItem(Path.Combine(_dir, "nope"), "没了的文件夹", "home", ItemTypes.Folder);
        Item? ws = null;
        hub.UpdateConfig(c =>
        {
            ws = new Item { Id = "ws", Name = "写论文", Group = "home", Type = ItemTypes.Workspace, Members = [b.Id, "gone", a.Id, b.Id, missingFolder.Id, "ws"] };
            c.Items.Add(ws);
        });
        ws = hub.FindItem("ws")!;
        Assert.Equal([b.Id, a.Id, missingFolder.Id], hub.MembersOf(ws).Select(i => i.Id).ToArray());

        var r = hub.LaunchWorkspace(ws);
        Assert.Equal(2, r.Opened);
        Assert.Equal(["没了的文件夹"], r.Failed);
        Assert.Equal(2, rec.Started.Count);
        Assert.Contains("b.example.com", rec.Started[0]);
        Assert.Equal(1, hub.Usage.Count("ws"));
        Assert.False(hub.Launch(ws).Ok); // 工作区不能当一个程序直接启动
    }

    [Fact]
    public void ApiSkipsScriptsThatAreNotAllowed()
    {
        var hub = new LauncherHub(new ConfigService(_dir), new LaunchService(new Recorder()));
        hub.Reload();
        var script = hub.AddItem("echo hi", "脚本", "home", ItemTypes.Script);
        hub.UpdateConfig(c => c.Items.Add(new Item { Id = "ws", Name = "开工", Group = "home", Type = ItemTypes.Workspace, Members = [script.Id] }));
        var r = hub.LaunchWorkspace(hub.FindItem("ws")!, fromApi: true);
        Assert.Equal(0, r.Opened);
        Assert.Single(r.Failed);
        Assert.Empty(r.Runs);
    }
}
