using BqtjLauncher.Domain;

namespace BqtjLauncher.Application;

/// <summary>窗口快捷脚本绑定精确会话；不凭账号名称寻找窗口，也不替用户新开或切换存档。</summary>
public sealed record WindowScriptTarget(Guid ProfileId, Guid SessionId);
public sealed record ScriptWindowInfo(WindowScriptTarget Target, string Name, int ProcessId);

/// <summary>拖放和菜单共用的可移植操作片段；账号和存档由落点窗口提供。</summary>
public sealed record WindowScriptRequest(string Name, string Source, decimal Speed = 2,
    Dictionary<string, string>? Constants = null)
{
    public const string DragFormat = "BqtjLauncher.WindowScript.v1";

    /// <summary>预览和执行共用参数解析；常量在这里展开，界面只展示具体操作。</summary>
    public IReadOnlyList<WindowScriptOperation> ReadOperations()
    {
        _ = SpeedMultiplier.Create(Speed);
        var operations = new List<WindowScriptOperation>();
        foreach (var statement in ScriptSyntax.Parse(Source))
        {
            var words = statement.Words;
            if (words[0] == "方案设置") continue;
            string Value(string value) => value.StartsWith('$')
                ? Constants?.GetValueOrDefault(value[1..]) ?? throw ScriptSyntax.Error(statement.Line, "常量不存在：" + value)
                : value;
            DailyMaterialFarmOptions? farming = null;
            ShuraFarmOptions? shura = null;
            string? daily = null;
            switch (words[0])
            {
                case "刷取每日材料" when words.Length is 4 or 6:
                    farming = DailyMaterialFarmOptions.Parse(Value(words[^3]), Value(words[^2]), Value(words[^1])); break;
                case "修罗刷图" when words.Length is 2 or 4:
                    shura = ShuraFarmOptions.Parse(Value(words[^1])); break;
                case "日常操作" when words.Length is >= 1 and <= 4:
                    daily = words.Length is 2 or 4 ? Value(words[^1]) : null; break;
                default: throw ScriptSyntax.Error(statement.Line, "窗口快捷脚本支持日常操作、刷取每日材料和修罗刷图。");
            }
            operations.Add(new(statement.Line, words[0], farming, shura, daily));
        }
        if (operations.Count == 0) throw new InvalidDataException("请先选择要运行的操作。");
        return operations;
    }

    /// <summary>只冻结当前窗口可执行的操作，参数校验复用现有材料与修罗规则。</summary>
    public CompiledScript Compile(ScriptAccount account, WindowScriptTarget target)
    {
        if (account.Id != target.ProfileId) throw new InvalidDataException("窗口账号已改变，请重新选择。");
        var commands = ReadOperations().Select((operation, index) => new ScriptCommand(index, operation.Line, Name,
            operation.Name, account, 0, Speed, SaveName: "当前存档", Farming: operation.Farming)
        { Shura = operation.Shura, OfficialScriptName = operation.OfficialScriptName }).ToArray();
        return new(Name, new(false, commands.Cast<ScriptNode>().ToArray()), commands, 1) { WindowTarget = target };
    }
}

/// <summary>已经展开参数的窗口操作；预览使用相同结果，避免展示和执行出现两套解释。</summary>
public sealed record WindowScriptOperation(int Line, string Name, DailyMaterialFarmOptions? Farming,
    ShuraFarmOptions? Shura, string? OfficialScriptName)
{
    public string Summary => Farming is { } farming ? $"{farming.Map} · {farming.Difficulty} · {farming.TargetLabel}"
        : Shura is { } shura ? shura.Label + " · 全部关卡" : OfficialScriptName ?? "游戏默认日常";
}

/// <summary>每个窗口独立的运行视图，供游戏工具栏和面板共用。</summary>
public sealed record WindowScriptStatus(string Name, bool Running, bool Paused, bool CanContinue,
    IReadOnlyList<ScriptRunUpdate> Updates);

/// <summary>为各窗口持有独立调度器；共用执行器及会话独占控制，单窗暂停或失败不传播给其他窗口。</summary>
public sealed class WindowScriptManager(LauncherModule launcher, IScriptExecutor executor, IScriptAccounts accounts) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<WindowScriptTarget, ScriptCoordinator> _runs = [];
    private readonly CancellationTokenSource _lifetime = new();

    public Task<IReadOnlyList<ScriptWindowInfo>> WindowsAsync(CancellationToken token = default) => launcher.GetScriptWindowsAsync(token);

    public async Task StartAsync(WindowScriptTarget target, WindowScriptRequest request, CancellationToken token = default)
    {
        var account = (await accounts.ListScriptAccountsAsync().ConfigureAwait(false)).SingleOrDefault(item => item.Id == target.ProfileId)
            ?? throw new InvalidOperationException("窗口账号不存在。");
        var program = request.Compile(account, target);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_runs.TryGetValue(target, out var previous))
            {
                if (previous.IsRunning) throw new InvalidOperationException("这个窗口已有脚本在运行。");
                await previous.DisposeAsync().ConfigureAwait(false);
            }
            var coordinator = new ScriptCoordinator(launcher, executor);
            coordinator.ValidateCapabilities(program);
            _runs[target] = coordinator;
            _ = coordinator.RunAsync(program, _lifetime.Token);
        }
        finally { _gate.Release(); }
    }

    public async Task<WindowScriptStatus> ControlAsync(WindowScriptTarget target, string action, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_runs.TryGetValue(target, out var run)) return new("尚未运行", false, false, false, []);
            if (action == "pause") run.Pause();
            else if (action == "stop") run.Stop();
            else if (action == "continue") _ = run.ContinueAsync(_lifetime.Token);
            return new(run.RunningName, run.IsRunning, run.IsPaused, run.CanContinue, run.Updates);
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var run in _runs.Values) run.Stop();
        foreach (var run in _runs.Values) await run.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _gate.Dispose();
    }
}
