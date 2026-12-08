using System.Globalization;
using System.IO;
using System.Windows;
using BqtjLauncher.Application;
using BqtjLauncher.Infrastructure;
using BqtjLauncher.Runtime.Flash;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace BqtjLauncher.Desktop;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    private ServiceProvider? _services;
    private AccountToolInstance? _accountToolInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var localData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BqtjLauncher");
            Directory.CreateDirectory(localData);
            // 独立工具复用运行库和账号存储，不初始化游戏、面板或生产日志。
            if (e.Args.Length == 1 && e.Args[0] == "--account-tool")
            {
                _accountToolInstance = AccountToolInstance.TryCreate();
                if (_accountToolInstance is null) { Shutdown(); return; }
                var accountStore = new SqliteGameProfileRepository(Path.Combine(localData, "launcher.db"));
                await accountStore.InitializeAsync();
                var accountTool = new AccountTransferWindow(new AccountTransferService(accountStore));
                MainWindow = accountTool;
                accountTool.Show();
                _accountToolInstance.Listen(accountTool, accountTool.Reactivated);
                return;
            }
            Directory.CreateDirectory(Path.Combine(localData, "logs"));

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(
                    Path.Combine(localData, "logs", "launcher-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7,
                    // 面板与各账号容器同时写同一日志，必须允许跨进程共享。
                    shared: true,
                    fileSizeLimitBytes: 5 * 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    formatProvider: CultureInfo.InvariantCulture)
                .CreateLogger();

            if (FlashHostLaunchRequest.TryParse(e.Args, out var hostRequest))
            {
                var flash = FlashRuntimeDetector.Detect32Bit();
                if (!flash.IsAvailable)
                {
                    throw new InvalidOperationException(flash.Message);
                }

                // 容器仅按启动时绑定的账号 ID 读取自身凭据，不依赖面板当前选中项。
                var credentialStore = new SqliteGameProfileRepository(Path.Combine(localData, "launcher.db"));
                AccountCredential? credential = null;
                try { credential = await credentialStore.ReadCredentialAsync(hostRequest!.AccountId); }
                catch (Exception) { Log.Warning("未能读取本地账号信息，本次保留手动登录"); }
                var hostWindow = new FlashHostWindow(
                    hostRequest!.AccountId,
                    hostRequest.AccountName,
                    new FlashRuntimeOptions
                    {
                        GamePageUri = hostRequest.GamePageUri,
                        // 容器与面板写同一个日志文件：否则容器内的启动/快捷键诊断会被丢掉。
                        ReportStartupDetail = message => Log.Information("{Message}", message),
                        ReportDiagnostic = message => Log.Information("{Message}", message),
                    },
                    hostRequest.PanelProcessId,
                    hostRequest.LayoutProbeEnabled,
                    hostRequest.IsolationCompatibilityAudioDisabled,
                    credential,
                    hostRequest.AutomationSessionId,
                    hostRequest.ControlSessionId);
                MainWindow = hostWindow;
                // 先透明完成真实客户区校准和 Flash 启动，避免尺寸跳变、白边及初始化蓝帧。
                GameWindowStartupDisplay.ShowLoading(hostWindow);
                await hostWindow.StartAsync();
                return;
            }

            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddSerilog(dispose: false));
            var repository = new SqliteGameProfileRepository(Path.Combine(localData, "launcher.db"));
            services.AddSingleton<IGameProfileRepository>(repository);
            services.AddSingleton<IAccountEditor>(repository);
            // 游戏由平台按版本发布包装页，入口地址只能运行时解析；容器固定地址仅作离线兜底。
            services.AddSingleton<IGamePageSource, HttpGamePageSource>();
            services.AddSingleton<IGameRuntime>(provider => new FlashGameRuntime(
                new FlashRuntimeOptions
                {
                    GamePageUri = GamePageDefaults.PinnedGamePageUri,
                    // 容器启动细节与运行诊断写入日志，便于区分“宿主没起来”“IE/Flash 初始化慢”和“快捷键没送达”。
                    ReportStartupDetail = message => Log.Information("{Message}", message),
                    ReportDiagnostic = message => Log.Information("{Message}", message),
                },
                provider.GetRequiredService<IGamePageSource>()));
            services.AddSingleton<LauncherModule>();
            services.AddSingleton<IScriptAccounts>(repository);
            services.AddSingleton(_ =>
            {
                var files = new ScriptFileStore(Path.Combine(AppContext.BaseDirectory, "scripts"));
                files.EnsureBuiltInPlans();
                return files;
            });
            services.AddSingleton<IScriptVision>(_ => new SharedScriptVision(Path.Combine(AppContext.BaseDirectory, "components", "automation")));
            services.AddSingleton(_ => new ScriptRunLog(Path.Combine(localData, "logs"),
                System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)?.InformationalVersion ?? "unknown"));
            services.AddSingleton<IScriptExecutor>(provider => new OfficialScriptExecutor(provider.GetRequiredService<IScriptVision>(),
                trace: provider.GetRequiredService<ScriptRunLog>().Write));
            services.AddSingleton<WindowScriptManager>();
            services.AddSingleton<WindowScriptEndpoint>();
            services.AddSingleton<WindowScriptServer>();
            services.AddSingleton(provider => new ScriptWorkspace(provider.GetRequiredService<ScriptFileStore>(),
                provider.GetRequiredService<IScriptAccounts>(),
                new ScriptCoordinator(provider.GetRequiredService<LauncherModule>(), provider.GetRequiredService<IScriptExecutor>()),
                provider.GetRequiredService<WindowScriptEndpoint>()));
            services.AddSingleton<ILauncherUpdateSource, GitHubLauncherUpdateSource>();
            services.AddSingleton<MainWindowViewModel>();
            services.AddSingleton<MainWindow>();
            _services = services.BuildServiceProvider();

            var launcher = _services.GetRequiredService<LauncherModule>();
            await launcher.InitializeAsync();
            _ = _services.GetRequiredService<WindowScriptServer>();

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
        }
        catch (Exception exception)
        {
            Log.Fatal(exception, "启动器初始化失败");
            MessageBox.Show(
                $"启动器初始化失败：{exception.Message}",
                "爆枪突击启动器",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _accountToolInstance?.Dispose();
        _services?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
