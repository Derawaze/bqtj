using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>管理手动关窗确认；异步读取运行状态，只弹一次，取消时保持窗口和任务不变。</summary>
public sealed class WindowCloseGuard
{
    private readonly Window _window;
    private readonly Func<Task<string?>> _readWarning;
    private readonly Func<string, bool> _confirm;
    private bool _approved;
    private bool _checking;
    private bool _closed;

    public WindowCloseGuard(Window window, Func<Task<string?>> readWarning, Func<string, bool> confirm)
    {
        _window = window; _readWarning = readWarning; _confirm = confirm;
        window.Closing += OnClosing;
        window.Closed += (_, _) => { _closed = true; window.Closing -= OnClosing; };
    }

    /// <summary>仅供面板已确认退出、脚本正常关窗等受信任路径使用，避免重复询问。</summary>
    public void Approve() => _approved = true;

    private async void OnClosing(object? sender, CancelEventArgs args)
    {
        if (_approved || args.Cancel) return;
        args.Cancel = true;
        if (_checking) return;
        _checking = true;
        try
        {
            string? warning;
            try { warning = await _readWarning(); }
            catch (Exception) { warning = "无法确认运行状态，关闭可能中断游戏或脚本。确定关闭？"; }
            if (_closed || warning is not null && !_confirm(warning)) return;
            _approved = true;
            // Closing事件结束后再关闭，不能在WPF的关闭回调中重入Close。
            _ = _window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (!_closed) _window.Close(); }));
        }
        finally { _checking = false; }
    }
}
