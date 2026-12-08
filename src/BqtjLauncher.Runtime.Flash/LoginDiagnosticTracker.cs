using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>仅接受当前宿主的新观察轮次；刷新后丢弃旧轮次迟到的状态。</summary>
internal sealed class LoginDiagnosticTracker
{
    private uint _generation;

    internal string? Observe(string line, int processId)
    {
        if (!LoginDiagnosticEvent.TryParse(line, out var observation) || observation!.Generation < _generation)
            return null;
        _generation = observation.Generation;
        return observation.ToLogMessage(processId);
    }
}
