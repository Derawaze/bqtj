using System.Collections.Concurrent;
using System.IO;
using BqtjLauncher.Domain;
using BqtjLauncher.Infrastructure;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>窗口快捷入口穿过真实调度与会话独占接口，使用虚构账号验证多开、当前存档及独立恢复。</summary>
public sealed class WindowScriptTests
{
    [Theory]
    [InlineData("刷取每日材料,天空顶,地狱四,2次\n修罗刷图,修罗八", 2)]
    [InlineData("刷取每日材料,原账号,存档5,天空顶,地狱四,2次\n日常操作,原账号,存档5,我的日常", 2)]
    public void SnippetsBindToTheDropWindowAndFreezeTheirParameters(string source, int count)
    {
        var account = new ScriptAccount(Guid.NewGuid(), "目标窗口", "");
        var target = new WindowScriptTarget(account.Id, Guid.NewGuid());
        var compiled = new WindowScriptRequest("片段", source, 3).Compile(account, target);
        Assert.Equal(target, compiled.WindowTarget);
        Assert.Equal(count, compiled.Commands.Count);
        Assert.All(compiled.Commands, command => { Assert.Equal(account.Id, command.Account.Id); Assert.Equal(0, command.SaveNumber); Assert.Equal(3, command.Speed); });
    }

    [Fact]
    public void PreviewExpandsConstantsAndMatchesTheOperationsThatWillRun()
    {
        var request = new WindowScriptRequest("连续操作", "刷取每日材料,天空顶,地狱四,2次\n修罗刷图,$难度\n日常操作,我的日常", 2,
            new() { ["难度"] = "修罗八" });
        var preview = request.ReadOperations();
        Assert.Equal(3, preview.Count);
        Assert.Equal("天空顶 · 地狱四 · 2次", preview[0].Summary);
        Assert.Equal("修罗八 · 全部关卡", preview[1].Summary);
        Assert.Equal("我的日常", preview[2].Summary);
        var account = new ScriptAccount(Guid.NewGuid(), "虚构窗口", "");
        var commands = request.Compile(account, new(account.Id, Guid.NewGuid())).Commands;
        Assert.Equal(preview[0].Farming, commands[0].Farming);
        Assert.Equal(preview[1].Shura, commands[1].Shura);
        Assert.Equal(preview[2].OfficialScriptName, commands[2].OfficialScriptName);
    }

    [Fact]
    public void ConstantsAreResolvedBeforeExecutionAndFlowCommandsStayInPlans()
    {
        var account = new ScriptAccount(Guid.NewGuid(), "甲", "");
        var constants = new Dictionary<string, string> { ["难度"] = "修罗八" };
        var program = new WindowScriptRequest("修罗", "修罗刷图,$难度", 2, constants).Compile(account, new(account.Id, Guid.NewGuid()));
        constants["难度"] = "修罗九";
        Assert.Equal(ShuraFarmOptions.Parse("修罗八"), Assert.Single(program.Commands).Shura);
        Assert.Throws<InvalidDataException>(() => new WindowScriptRequest("切档", "启动存档,甲,存档5").Compile(account, new(account.Id, Guid.NewGuid())));
    }

    [Fact]
    public async Task CurrentSaveRunsMaterialThenShuraWithoutAnySaveSelectionAndRestoresSpeed()
    {
        await using var f = await Fixture.CreateAsync();
        var a = f.Windows[0]; var session = f.Runtime.Sessions[0];
        await f.Manager.StartAsync(a.Target, new("两步", "刷取每日材料,天空顶,地狱四,1次\n修罗刷图,修罗八", 3));
        await FinishedAsync(f.Manager, a.Target);
        Assert.Equal(2, f.State.Operations.Count);
        Assert.Equal(0, f.State.SaveSelections); Assert.Equal(0, f.State.Exits);
        Assert.Equal(4, session.Speed.Value); Assert.False(session.Locked); Assert.False(session.Completion.IsCompleted);
        Assert.All(f.State.Speeds, speed => Assert.Equal(3, speed));
        Assert.Equal(2, f.Runtime.Sessions.Count);
    }

    [Fact]
    public async Task PausingOneWindowDoesNotPauseAnotherWindow()
    {
        await using var f = await Fixture.CreateAsync();
        var a = f.Windows[0].Target; var b = f.Windows[1].Target;
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.State.Holds[a.ProfileId] = hold;
        await f.Manager.StartAsync(a, new("甲材料", "刷取每日材料,天空顶,地狱四,1次"));
        await UntilAsync(() => f.State.Operations.Contains(a.ProfileId));
        await f.Manager.ControlAsync(a, "pause");
        await f.Manager.StartAsync(b, new("乙修罗", "修罗刷图,修罗八"));
        await FinishedAsync(f.Manager, b);
        hold.TrySetResult();
        Assert.True((await f.Manager.ControlAsync(a, "status")).Paused);
        Assert.DoesNotContain(a.ProfileId, f.State.Finished);
        await f.Manager.ControlAsync(a, "continue"); await FinishedAsync(f.Manager, a);
        Assert.Contains(a.ProfileId, f.State.Finished);
    }

    [Fact]
    public async Task ResumingAtTheLastCheckpointKeepsTheCompletedState()
    {
        await using var f = await Fixture.CreateAsync();
        var target = f.Windows[0].Target;
        var account = new ScriptAccount(target.ProfileId, "虚构窗口", "");
        var program = new WindowScriptRequest("暂停恢复", "修罗刷图,修罗八").Compile(account, target);
        await using var coordinator = new ScriptCoordinator(f.Launcher, new Executor(f.State));
        // 在最后一个暂停点反复恢复，覆盖后台完成通知与继续按钮同时更新状态的竞争。
        for (var attempt = 0; attempt < 512; attempt++)
        {
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.State.Holds[target.ProfileId] = hold;
            var running = coordinator.RunAsync(program);
            await UntilAsync(() => f.State.Operations.Count > attempt);
            coordinator.Pause();
            hold.TrySetResult();
            await coordinator.ContinueAsync();
            await running.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(ScriptRunState.Completed, Assert.Single(coordinator.Updates).State);
        }
    }

    [Fact]
    public async Task AFailedWindowCanRetryWithoutRerunningTheOtherWindow()
    {
        await using var f = await Fixture.CreateAsync();
        var a = f.Windows[0].Target; var b = f.Windows[1].Target;
        f.State.FailOnce[a.ProfileId] = true;
        await f.Manager.StartAsync(a, new("甲", "修罗刷图,修罗八"));
        await f.Manager.StartAsync(b, new("乙", "修罗刷图,修罗八"));
        await FinishedAsync(f.Manager, a, failed: true); await FinishedAsync(f.Manager, b);
        await f.Manager.ControlAsync(a, "continue"); await FinishedAsync(f.Manager, a);
        Assert.Equal(2, f.State.Operations.Count(id => id == a.ProfileId));
        Assert.Single(f.State.Operations, id => id == b.ProfileId);
        Assert.Equal(2, f.Runtime.Sessions.Count);
    }

    [Fact]
    public async Task BusyAndReplacedWindowsAreNotStolenAndNoNewWindowIsCreated()
    {
        await using var f = await Fixture.CreateAsync();
        var a = f.Windows[0].Target;
        var owner = await f.Launcher.AcquireAutomationSessionAsync(a.ProfileId);
        await f.Manager.StartAsync(a, new("材料", "刷取每日材料,天空顶,地狱四,1次"));
        var busy = await FinishedAsync(f.Manager, a, failed: true);
        Assert.Contains("其他脚本", Assert.Single(busy.Updates).Stage);
        await owner!.ReleaseWindowLockAsync();
        await f.Runtime.Sessions[0].CloseAsync();
        await UntilAsync(async () => !(await f.Launcher.GetActiveProfileIdsAsync()).Contains(a.ProfileId));
        await f.Launcher.StartAsync(a.ProfileId);
        await f.Manager.StartAsync(a, new("旧窗口", "修罗刷图,修罗八"));
        var stale = await FinishedAsync(f.Manager, a, failed: true);
        Assert.Contains("替换", Assert.Single(stale.Updates).Stage);
        Assert.Empty(f.State.Operations); Assert.Equal(3, f.Runtime.Sessions.Count);
    }

    [Fact]
    public async Task ClosingTheControlViewDoesNotCancelJobsAndStoppingOneWindowLeavesTheOtherRunning()
    {
        await using var f = await Fixture.CreateAsync();
        var a = f.Windows[0].Target; var b = f.Windows[1].Target;
        f.State.Holds[a.ProfileId] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.State.Holds[b.ProfileId] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var view = new CancellationTokenSource();
        await f.Manager.StartAsync(a, new("甲", "修罗刷图,修罗八"), view.Token);
        await f.Manager.StartAsync(b, new("乙", "修罗刷图,修罗八"));
        await UntilAsync(() => f.State.Operations.Count == 2);
        view.Cancel();
        Assert.True((await f.Manager.ControlAsync(a, "status")).Running);
        await f.Manager.ControlAsync(a, "stop");
        await UntilAsync(async () => !(await f.Manager.ControlAsync(a, "status")).Running);
        Assert.Equal(ScriptRunState.Stopped, Assert.Single((await f.Manager.ControlAsync(a, "status")).Updates).State);
        Assert.True((await f.Manager.ControlAsync(b, "status")).Running);
        f.State.Holds[b.ProfileId].TrySetResult(); await FinishedAsync(f.Manager, b);
        Assert.False(f.Runtime.Sessions[0].Completion.IsCompleted);
    }

    [Fact]
    public async Task ARegularPlanAndAWindowScriptCanRunOnDifferentAccounts()
    {
        await using var f = await Fixture.CreateAsync();
        var a = f.Windows[0].Target; var b = f.Windows[1].Target;
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.State.Holds[a.ProfileId] = hold;
        await using var root = new ScriptCoordinator(f.Launcher, new Executor(f.State));
        var account = new ScriptAccount(a.ProfileId, "甲", "");
        var plan = new ScriptPlan { Version = 2, Source = "日常操作,甲,存档5" };
        var running = root.RunAsync(new ScriptProgramCompiler([plan], [account], []).Compile(plan));
        await UntilAsync(() => f.State.Operations.Contains(a.ProfileId));
        await f.Manager.StartAsync(b, new("乙", "修罗刷图,修罗八"));
        await FinishedAsync(f.Manager, b);
        Assert.True(root.IsRunning);
        hold.TrySetResult(); await running.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task AWindowAtTheHomeScreenDoesNotAutomaticallyChooseOrCreateASave()
    {
        await using var f = await Fixture.CreateAsync();
        f.State.InSave = false;
        await f.Manager.StartAsync(f.Windows[0].Target, new("日常", "日常操作"));
        var result = await FinishedAsync(f.Manager, f.Windows[0].Target, failed: true);
        Assert.Contains("先在这个窗口进入存档", Assert.Single(result.Updates).Stage);
        Assert.Equal(0, f.State.SaveSelections); Assert.Equal(0, f.State.Exits); Assert.Empty(f.State.Operations);
    }

    [Fact]
    public async Task PipeChecksTheOwningContainerAndKeepsWindowStatusIndependent()
    {
        await using var f = await Fixture.CreateAsync();
        using var server = new WindowScriptServer(new(f.Manager));
        var client = new WindowScriptClient(Environment.ProcessId, f.Windows[0].Target);
        Assert.Equal("尚未运行", (await client.SendAsync("status")).Status!.Name);
        await client.SendAsync("run", new("八档", "修罗刷图,修罗八"));
        await FinishedAsync(f.Manager, f.Windows[0].Target);
        f.Runtime.Sessions[0].PidOffset = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync("run", new("拒绝", "日常操作")));
        Assert.Single(f.State.Operations);
    }

    private static async Task<WindowScriptStatus> FinishedAsync(WindowScriptManager manager, WindowScriptTarget target, bool failed = false)
    {
        WindowScriptStatus? status = null;
        await UntilAsync(async () => { status = await manager.ControlAsync(target, "status"); return !status.Running && status.Updates.Count > 0; });
        Assert.Equal(failed, status!.CanContinue);
        Assert.All(status.Updates, update => Assert.Equal(failed ? ScriptRunState.Paused : ScriptRunState.Completed, update.State));
        return status;
    }
    private static Task UntilAsync(Func<bool> condition) => UntilAsync(() => Task.FromResult(condition()));
    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!await condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "bqtj-window-scripts-" + Guid.NewGuid().ToString("N"));
        public Runtime Runtime { get; } = new();
        public State State { get; } = new();
        public LauncherModule Launcher { get; private set; } = null!;
        public WindowScriptManager Manager { get; private set; } = null!;
        public IReadOnlyList<ScriptWindowInfo> Windows { get; private set; } = [];
        public static async Task<Fixture> CreateAsync()
        {
            var f = new Fixture(); Directory.CreateDirectory(f.Root);
            var store = new SqliteGameProfileRepository(Path.Combine(f.Root, "fake.db"));
            f.Launcher = new(store, f.Runtime); await f.Launcher.InitializeAsync();
            await f.Launcher.StartAsync((await f.Launcher.CreateProfileAsync("同名虚构账号")).Id);
            await f.Launcher.StartAsync((await f.Launcher.CreateProfileAsync("同名虚构账号")).Id);
            f.Windows = await f.Launcher.GetScriptWindowsAsync();
            f.State.Runtime = f.Runtime; f.Manager = new(f.Launcher, new Executor(f.State), store);
            return f;
        }
        public async ValueTask DisposeAsync()
        {
            await Manager.DisposeAsync(); await Launcher.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root, true);
        }
    }
    private sealed class Runtime : IAutomationGameRuntime
    {
        public List<Session> Sessions { get; } = [];
        public Task<GamePageResolution> ResolveGamePageAsync() => throw new NotSupportedException();
        public Task<IGameSession> StartAsync(GameProfile profile, CancellationToken token = default)
        { var session = new Session(profile.Id); Sessions.Add(session); return Task.FromResult<IGameSession>(session); }
        public Task<IGameSession> StartAutomationAsync(GameProfile profile, CancellationToken token = default) => StartAsync(profile, token);
    }
    private sealed class Session(Guid profile) : IAutomationGameSession
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Guid Id { get; } = Guid.NewGuid(); public Guid ProfileId => profile; public Task Completion => _completion.Task;
        public int PidOffset; public int ContainerProcessId => Environment.ProcessId + PidOffset;
        public bool Locked; public SpeedMultiplier Speed = SpeedMultiplier.Create(4);
        public void Activate() => throw new InvalidOperationException("快捷脚本不能按前台窗口猜测身份。");
        public Task CloseAsync(CancellationToken token = default) { _completion.TrySetResult(); return Task.CompletedTask; }
        public Task AcquireWindowLockAsync(CancellationToken token = default) { Locked = true; return Task.CompletedTask; }
        public Task ReleaseWindowLockAsync(CancellationToken token = default) { Locked = false; return Task.CompletedTask; }
        public Task<AutomationWindowTarget> GetTargetAsync(CancellationToken token = default) => Task.FromResult(new AutomationWindowTarget(Id, profile, ContainerProcessId, 2, 3, 950, 600));
        public Task<SpeedMultiplier> ApplySpeedAsync(SpeedMultiplier speed, CancellationToken token = default)
        { var previous = Speed; Speed = speed; return Task.FromResult(previous); }
    }
    private sealed class State
    {
        public Runtime Runtime = null!; public bool InSave = true; public int SaveSelections, Exits;
        public ConcurrentQueue<Guid> Operations { get; } = new(); public ConcurrentQueue<Guid> Finished { get; } = new();
        public ConcurrentQueue<decimal> Speeds { get; } = new();
        public ConcurrentDictionary<Guid, bool> FailOnce { get; } = new();
        public ConcurrentDictionary<Guid, TaskCompletionSource> Holds { get; } = new();
    }
    private sealed class Executor(State state, ScriptRunControl? control = null) : IScriptExecutor
    {
        public IScriptExecutor ForRun(ScriptRunControl runControl) => new Executor(state, runControl);
        public bool SupportsDailyMaterialFarming => true; public bool SupportsShuraFarming => true;
        public Task BeginAsync(CancellationToken token) => Task.CompletedTask; public Task EndAsync() => Task.CompletedTask;
        public Task ReleaseAsync(AutomationGameSession session) => Task.CompletedTask;
        public Task<bool> IsInSaveAsync(AutomationGameSession session, CancellationToken token) => Task.FromResult(state.InSave);
        public Task<IReadOnlyList<SaveSlot>> ReadSavesAsync(AutomationGameSession session, Action<string> stage, CancellationToken token) => throw new InvalidOperationException("当前窗口不应读档。");
        public Task ExitSaveAsync(AutomationGameSession session, Action<string, ScriptRunState> stage, CancellationToken token)
        { state.Exits++; return Task.CompletedTask; }
        public Task ExecuteAsync(AutomationGameSession session, ScriptDefinition script, ScriptPlanTask task, SpeedMultiplier speed, Action<string, ScriptRunState> stage, CancellationToken token)
        {
            if (script.Flow[0].Type == "enterSave") { state.SaveSelections++; return Task.CompletedTask; }
            return RunAsync(session, token);
        }
        public Task FarmDailyMaterialsAsync(AutomationGameSession session, DailyMaterialFarmOptions options, Action<string, ScriptRunState> stage, CancellationToken token) => RunAsync(session, token);
        public Task FarmShuraAsync(AutomationGameSession session, ShuraFarmOptions options, Action<string, ScriptRunState> stage, CancellationToken token) => RunAsync(session, token);
        private async Task RunAsync(AutomationGameSession session, CancellationToken token)
        {
            state.Operations.Enqueue(session.ProfileId); state.Speeds.Enqueue(state.Runtime.Sessions.Single(item => item.Id == session.Id).Speed.Value);
            if (state.FailOnce.TryRemove(session.ProfileId, out _)) throw new InvalidOperationException("虚构失败");
            if (state.Holds.TryGetValue(session.ProfileId, out var hold)) await hold.Task.WaitAsync(token);
            if (control is not null) await control.WaitAsync(token);
            state.Finished.Enqueue(session.ProfileId);
        }
    }
}
