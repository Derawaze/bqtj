using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

public sealed record WindowScriptMessage(WindowScriptTarget Target, string Action,
    WindowScriptRequest? Script = null);
public sealed record WindowScriptReply(WindowScriptStatus? Status = null, string? Error = null);

/// <summary>游戏窗口与面板内快捷入口共用的交互接口；执行及状态都经过同一个处理入口。</summary>
public interface IWindowScriptClient
{
    Task<WindowScriptReply> SendAsync(string action, WindowScriptRequest? script = null,
        CancellationToken token = default);
}

/// <summary>统一处理快捷运行及控制；运行在面板中，不在游戏容器加载第二套执行器。</summary>
public sealed class WindowScriptEndpoint(WindowScriptManager manager)
{
    public Task<IReadOnlyList<ScriptWindowInfo>> WindowsAsync(CancellationToken token = default) => manager.WindowsAsync(token);
    public IWindowScriptClient Client(WindowScriptTarget target) => new LocalClient(this, target);

    public async Task<WindowScriptReply> HandleAsync(WindowScriptMessage message, CancellationToken token)
    {
        if (!(await WindowsAsync(token).ConfigureAwait(false)).Any(window => window.Target == message.Target))
            throw new InvalidOperationException("窗口已关闭或被替换，请重新选择。");
        switch (message.Action)
        {
            case "run": await manager.StartAsync(message.Target, message.Script ?? throw new InvalidDataException("没有选择脚本。"), token).ConfigureAwait(false); break;
            case "status": case "pause": case "continue": case "stop": break;
            default: throw new InvalidDataException("不支持的窗口脚本操作。");
        }
        return new(await manager.ControlAsync(message.Target, message.Action, token).ConfigureAwait(false));
    }

    private sealed class LocalClient(WindowScriptEndpoint endpoint, WindowScriptTarget target) : IWindowScriptClient
    {
        public Task<WindowScriptReply> SendAsync(string action, WindowScriptRequest? script = null, CancellationToken token = default)
            => endpoint.HandleAsync(new(target, action, script), token);
    }
}

/// <summary>游戏容器只向自己的面板发送当前窗口操作；核对双方PID及精确会话，不传平台凭据。</summary>
public sealed class WindowScriptClient(int panelPid, WindowScriptTarget target) : IWindowScriptClient
{
    internal static string PipeName(int panelPid) => "bqtj-window-scripts-" + panelPid;
    internal const int MaximumLength = 64 * 1024;
    public async Task<WindowScriptReply> SendAsync(string action, WindowScriptRequest? script = null, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var pipe = new NamedPipeClientStream(".", PipeName(panelPid), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        if (!AutomationSessionPipe.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var owner) || owner != panelPid)
            throw new InvalidOperationException("脚本面板已关闭，请重新启动游戏窗口。");
        await AutomationSessionPipe.WriteAsync(pipe, new WindowScriptMessage(target, action, script), timeout.Token, MaximumLength).ConfigureAwait(false);
        var reply = await AutomationSessionPipe.ReadAsync<WindowScriptReply>(pipe, timeout.Token, MaximumLength).ConfigureAwait(false);
        if (reply.Error is not null) throw new InvalidOperationException(reply.Error);
        return reply;
    }
}

/// <summary>面板的本机快捷入口；请求只负责启动或查询，游戏执行异步进行，其他窗口可以独立控制。</summary>
public sealed class WindowScriptServer : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private NamedPipeServerStream? _active;
    private readonly Task _loop;
    public WindowScriptServer(WindowScriptEndpoint endpoint)
    {
        _loop = Task.Run(async () =>
        {
            while (!_lifetime.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(WindowScriptClient.PipeName(Environment.ProcessId), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                _active = pipe;
                try
                {
                    await pipe.WaitForConnectionAsync(_lifetime.Token).ConfigureAwait(false);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    var message = await AutomationSessionPipe.ReadAsync<WindowScriptMessage>(pipe, timeout.Token, WindowScriptClient.MaximumLength).ConfigureAwait(false);
                    WindowScriptReply reply;
                    try
                    {
                        if (!AutomationSessionPipe.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var clientPid)
                            || !(await endpoint.WindowsAsync(timeout.Token).ConfigureAwait(false)).Any(window => window.Target == message.Target && window.ProcessId == clientPid))
                            throw new InvalidOperationException("请求不属于这个游戏窗口。");
                        reply = await endpoint.HandleAsync(message, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is not OperationCanceledException) { reply = new(Error: error.Message); }
                    await AutomationSessionPipe.WriteAsync(pipe, reply, timeout.Token, WindowScriptClient.MaximumLength).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or ObjectDisposedException)
                { /* 窗口退出或一次请求失败不结束其他窗口的运行。 */ }
                finally { _active = null; }
            }
        });
    }
    public void Dispose()
    {
        _lifetime.Cancel(); _active?.Dispose();
        _ = _loop.ContinueWith(_ => _lifetime.Dispose(), TaskScheduler.Default);
    }
}
