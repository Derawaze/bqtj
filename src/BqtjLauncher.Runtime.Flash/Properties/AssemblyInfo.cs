using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("BqtjLauncher.Application.Tests")]
[assembly: InternalsVisibleTo("NativeCommandRecoveryProbe")]

[assembly: InternalsVisibleTo("ScriptCompletionProbe")]

[assembly: InternalsVisibleTo("SaveNameProbe")]
[assembly: InternalsVisibleTo("FarmingSceneProbe")]
// 只绑定指定窗口验证退关，不增加公开执行接口。
[assembly: InternalsVisibleTo("ShuraSkipProbe")]
