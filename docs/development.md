# 开发手册

## 环境与快速循环

Windows 10/11，global.json指定的.NET SDK，32位MinGW-w64 GCC。运行游戏需本机注册32位Flash ActiveX。
编译器按显式 -CompilerPath、BQTJ_MINGW32_GCC、PATH查找，勿把开发机路径写进代码。

```powershell
dotnet restore BqtjLauncher.sln
dotnet test BqtjLauncher.sln --configuration Release
./tools/Start-DevLauncher.ps1
```

开发启动脚本在 artifacts/dev 两个目录间轮换。构建、测试、发布会共用bin/obj，必须串行。

## 按影响选择验证

| 改动 | 必要验证 |
|---|---|
| 文案/文档 | 链接、过时状态、范围一致；不重建发行包 |
| 账号/存储/会话 | 相关xUnit；用临时库及虚构值，不读用户库作夹具 |
| 游戏入口版本解析 | `GamePageResolutionTests`（离线夹具）；改动镜像主机或页面解析时再用生产类跑一次实机网络探针 |
| 登录/管道 | native/Diagnostics 中对应探针；真实账号最终行为需实机证据 |
| 尺寸/加载/音频 | 相关逻辑或原生探针，再检查实际游戏窗口 |
| 打包/公共运行链 | 全量测试、x86构建、ZIP验证及从发布目录启动 |

天空顶定位与路线用`SkyTopSceneVisionTests`和`SkyTopFixedSweepTests`。授权实机补捡时，可给`FarmingSceneProbe`传入当前容器PID、原生PID、输出目录、组件目录以及`--sky-top-pickup`。探针要求已通关、AI关闭且同帧看得见人物、出口与目标材料。它复用生产拾取并在原关卡结束，保留固定阶段摘要供复查。

`FarmingSceneProbe --sky-top-parts-offline <PNG>` 回放零件模式的装备识别与选堆，输出人物、出口、物品框、拾取区和侧栏展开状态。保留的战后正样本应当输出有效拾取区。

苍木道局部回放与路线恢复用`CangMuDropVisionTests`、`CangMuNavigationTests`、`MaterialPickupCheckpointTests`；共享计数用`DailyMaterialFarmingTests`和`CangMuFarmingTests`。`cangmu-search-complete`的duration记录已用的1倍归一化输入毫秒，不是战斗计时；搜索20秒只约束战后拾取，战斗仍读小地图游戏时间超过30:00再退出。自动回放不替代实际移动/拾取验收。

镜头校准用`FarmingSceneProbe --cangmu-camera`，前四个参数依次为当前容器PID、原生PID、`artifacts/dev`下的输出目录和组件目录。仅在已确认关闭自动战斗、无遮挡的战后窗口里切换后台准星，保存同一位置的上看和下看画面，并核对系统鼠标及前台。`--cangmu-offline <PNG>`可对比两帧的稀零箱、商券和小地图。真实走位及计数用`--cangmu-battle`，确认刷满后会退出本关，操作前需用户已授权。该探针不改变实际游戏倍速。

原战场补捡用相同的四个参数加`--cangmu-pickup=2`，数字填写游戏当前方案倍速。探针以通关栏确认已有战场，复用生产拾取后留在本关，`cangmu-upper-platform`记录进入、按键、结束及当时的P1坐标。前后计数在打开的系统页用`--hover=160,488`核对。

总统权益由game_profiles.has_president保存，旧库初始化时同事务补列，默认关闭。新增/编辑账号和独立账号工具均可修改，三字段TXT导入不覆盖已有权益，启动时间回写也不覆盖；运行快照读取账号权益，修改下次新运行生效。验证用AccountEditorTests、ScriptProgramTests、DailyMaterialFarmingTests和OfficialScriptExecutorTests，界面用Test-AccountManager及Test-ScriptManagement；真实总统自动拾取仍需手动验收，操作差异见[材料刷取](sky-top-materials.md)。

回归源：LoginAutofillProbe.c、CredentialPipeProbe.c、ViewportProbe.c、StartupZoomProbe.c、LoadingZoomProbe.c、AddressSpaceProbe.c、NativeCommandPipeProbe.c、NativeCookieSessionProbe。
原因和验证入口见 [回归要点](regressions.md) 与 [诊断索引](README.md)。LiveLoginAutofillProbe使用虚构值，默认不提交网络登录。不要把启动成功代替具体行为验收。
原生宿主每次改动都要重编译；本机没有32位MinGW-w64时不得把“C#测试通过”当作原生已验证。

登录观察的离线入口：`./tools/Test-LoginDiagnostics.ps1 -CompilerPath <32位gcc路径>`。使用真实MSHTML和虚构字段，覆盖空白/延迟表单、提交后验证码、单次提交锁和导航失败事件，不连接平台。托管协议与导出验证用`LoginDiagnosticTests`、`DiagnosticBundleExporterTests`和`NativeHostCommandChannelTests`。验证码离线工具及合成测试见[评测说明](../tools/CaptchaEvaluation/README.md)，真实模型评测与登录接入分开验收。

主面板“导出诊断包”通过`DiagnosticBundleExporter.ExportAsync`自动运行匿名网络检查，结果写入ZIP中的`network/public-login-network.json`。检查器由Infrastructure嵌入同一份`tools/Test-PublicLoginNetwork.ps1`，导出时临时提取并调用Windows PowerShell 5.1，无需额外安装或在发行目录放开发脚本。连接、发送及接收阶段各设置3秒超时，整轮检查最多45秒；超时终止检查子进程，保留已完成项和`currentRole`。检查器缺失、异常或报告无效也会记录状态，原有摘要照常导出。`PublicLoginNetworkCollectorTests`使用虚构脚本和日志验证真实子进程/ZIP链及隐私过滤，不连接平台。

需单独对照时，可运行 `./tools/Test-PublicLoginNetwork.ps1 -OutputPath artifacts/dev/probes/public-login-network/report.json`。检查器通过WinINet匿名读取官网当前入口、包装页及登录/防沉迷公开资源，报告仅含资源角色、公开路径、状态码和耗时；禁用Cookie、自动认证和HTTP响应缓存，不下载SWF，不读取账号库或日志。默认沿用Windows网络设置，`-Direct`仅为本次请求直连对照，不修改系统代理。该检查不执行网页脚本、不验证真实登录或存档接口，全部200也不能说明游戏登录正常；失败码需与故障电脑、同一时段的官方渠道和其他账号对照一起判断。

登录诊断格式为`登录观察 pid=N login-state 轮次 状态 来源 证据位 数值`。证据位累计记录包装页1、frame已创建2、frame已加载4、字段曾就绪8、验证码16、已提交32、认证确认64；timeout本身不是登录失败结论，须结合证据位。来源仅game/login/other，navigation-error的数值为导航失败码，不覆盖全部子资源；document-mode为登录文档实际模式值，不能用外层页面代替；platform-retry为已知纯文本重试提示，数值0不代表HTTP状态。login.do仅用于响应观察，不允许填充或再次提交；报告不含URL或字段值。

退关专项可用`ShuraSkipProbe <容器PID> <宿主PID> <输出目录> <组件目录> --exit-only`。先确认原脚本已暂停；工具只在已识别无遮挡通关箭头时调用生产退关方法，返回修罗列表后结束，坐标白名单不允许新关卡、难度、移动或确认复活。仍使用虚构库，释放不关闭真实窗口，按物理像素诊断尺寸；此模式用于授权现场验证，不代替整轮修罗验收。

窗口与刷新离线验证：
```powershell
./tools/Test-NativeViewport.ps1 -CompilerPath <32位gcc路径>
```
该脚本串行验证居中布局、真实Flash像素缩放、倍率/导航重置恢复、延迟初始化及加载中切档、20次刷新、高位地址与空闲管道。像素测试短暂显示自己的无焦点夹具，不读取账号或加载游戏资源；中间产物仅写入artifacts/dev/probes。

快速复现加载缩放检查：运行上面的编译验证后，可单独执行 `./artifacts/dev/probes/LoadingZoomProbe.exe`，约7秒，三轮均断言实际红矩形像素；需要本机32位Flash。`ReadyState=4`不代表游戏脚本已初始化，静态单帧检查不能替代此检查。

NativeCookieSessionProbe按stage/ready协议等待启动，测试本地HTTP与唯一虚构Cookie。若沙箱写入合成Cookie报12004，需在允许写入测试Cookie的环境运行，不能当作产品会话隔离失败或跳过断言后宣称通过。

全屏首次显示回归：`dotnet test tests/BqtjLauncher.Application.Tests/BqtjLauncher.Application.Tests.csproj -c Release --filter FullyQualifiedName~GameWindowStartupDisplayTests`。
测试只创建并关闭自己的透明 WPF 窗口，不读取生产偏好/账号，不启动游戏；旧逻辑在最大化状态稳定抛出截图中的异常，修复后保留最大化并允许首次激活。运行偏好为全账号共享；修改此路径后，应重新验收实际游戏全屏退出后再启动的行为。
真实窗口回归放在非并发 `WpfUiTestGroup` 中，等待窗口/Dispatcher清理后才报告完成。CI另用独立testhost先运行GameWindowStartupDisplayTests，再在新进程执行其余.NET测试；非并发分组只能隔离同时执行，不能清除WPF进程级状态。30秒上限和显示断言保留，超时附固定阶段以区分创建、显示与清理；夹具上限不是产品启动指标。
命令恢复验证：`./tools/Test-NativeCommandRecovery.ps1 -CompilerPath <32位gcc路径>`。
该脚本连接生产托管通道与原生命令线程，用隐藏虚构窗口模拟主线程短时阻塞，验证超时、迟到回执、取消、旧协议与控制器关闭；实际匿名进程管道也必须结束。输出仅 artifacts/dev/probes/command-recovery，不创建账号或加载游戏。夹具未加载 Flash，速度错误回执是预期结果。NativeCookieSessionProbe首个账号使用带编号刷新，其余使用旧命令，均需保持合成 Cookie。

## 独立账号工具验证

`AccountTransferTests` 使用临时虚构数据库，覆盖格式解析、文件内重复、续行导入、审核前不覆盖、人工替换保留 ID/启动信息、并发写入去重、导出往返、原位编辑保留密码及选中记录级联删除。历史重复数据不会在初始化时删除或合并；若审核替换仍与另一条旧记录重复，用户须修改账号或在面板中手动清理。

`./tools/Test-AccountManager.ps1 -CompilerPath <32位gcc路径>` 编译并运行 `native/Diagnostics/AccountTransferUiProbe`。探针链接实际三个窗口和单实例协调器，使用自己的 Application、唯一事件命名空间及虚构库，不调用生产启动入口。它验证原生/托管唤起、次进程退出、最小化及最大化恢复、新增/编辑入口、导入续行、人工审核、三列原位编辑/取消/重复回滚、名称/账号搜索、多选实际删除，以及默认/最小窗口布局与滚动条。面板 XAML 仅绑定虚构数据作布局检查，不初始化生产服务。

结果与图片只写 `artifacts/dev/probes/account-manager-ui-*`，入口二进制放在带空格的 `account manager ui` 目录。删除确认自动操作只匹配探针自己的进程；环境变量结束后恢复。该脚本已接入 Windows CI，远程结果仍需实际运行确认。UI 探针不是发行程序，不得拿它启动游戏。

独立入口 `BqtjAccountTool.exe` 与主程序同目录，只传 `--account-tool`；该模式不创建面板、游戏或生产日志；当前 Windows 会话通过互斥锁保证一个工具，命名事件只通知激活，不传凭据。构建脚本和完整/覆盖包清单均检查三个 x86 入口；运行库仍只有主程序内的一份。

## 脚本开发与验证

脚本初版59a3c9b保留在codex/script-management，后续开发基线按用户要求推送dev，源自dev/a6246f8；只选择性迁入Maa的会话、视觉和完成判定，不恢复旧四账号上限或旧缩放实现。

运行 ./tools/Test-ScriptManagement.ps1 -Compiler64Path <x64-g++路径>，准备固定Maa 5.14.2及PP-OCRv4模型，构建CPU原生组件、执行自有窗口的后台识字/模板/点击/身份/尺寸/退出检查，再运行真实WPF脚本管理窗口和托管原生协议回归。中间输出只在artifacts/dev/probes。没有生产App、账号库或游戏加载；虚构库和图片不得交付。

-UiOnly仅检查窗口和队列交互，不替代视觉验证。-AllowNonInteractive用于CI无交互桌面；若系统光标无法读取，会明确标注该断言未执行，不能代替正常桌面的鼠标/前台保持证据。

./tools/Build-ScriptComponent.ps1 -Compiler64Path <x64-g++路径> 只输出artifacts/dev/components/automation；默认使用本机x64 v14运行库，可通过 -VcRuntimeDirectory 指向Visual Studio Redist目录。组件独立于x86主程序，不携带另一份.NET；CPU推理仅交付必需动态库、中文模型和许可证。

完整主程序开发ZIP使用原Publish-Release.ps1 -Development命令；独立组件使用 ./tools/Publish-ScriptComponent.ps1 -Version 0.0.0-dev.<UTC时间戳> -Compiler64Path <x64-g++路径>。组件ZIP直接解压到主程序目录，得到components/automation，不带版本外层。存档名兼容协议2，天空顶刷材料要求协议7；后台查询另需协议8和新原生宿主，旧组件或旧窗口沿用天空顶原刷取流程。协议8的窗口内坐标不移动系统鼠标，共享OCR排队后在实际截图前续租。苍木道要求后台查询，自动创建辅助脚本另需协议9定向文字输入，覆盖中文、换行与退格，不使用全局键盘或剪贴板。普通移动接口不允许N，取消须等待松键。覆盖更新保留scripts/plans、config、catalog和用户脚本，默认资源随主包交付；完整及覆盖包清单校验默认资源，组件另检x64及SHA256。

ScriptManagementTests覆盖配置、排序、并发、已有窗口等待、关窗时机、失败隔离、取消/恢复倍率、方案倍率（默认2倍）扫描及失败后恢复；ScriptProgramTests验证中文CSV/全局默认常量及本方案覆盖、头部声明与调用权限、引用更新、顺序/并行、同次窗口复用、失败和停止、普通窗口接管及指定档切换、跨运行复用与控制互斥。AccountDailyPlanTests验证默认日常按账号ID初始化、删除不重建、首次选档回写、子方案重复调用及模板v2迁移；真实WPF探针另验证2×4选档布局、首次自动读名、取消保留扫描窗口及名称且不改写方案、全部子方案确认后回写、下次免询问和复制不占默认入口。编辑/监控模式在右下角分别显示插入/停止，账号工具默认隐藏密码列并可勾选显示编辑。真实WPF探针验证统一可编辑内置模板、双击插入/编辑、错误语句及常量原文保存而不执行、头部面板可见性、空行/非空行插入、保存确认的三种选择、全局常量保存、名称校正、改名同步、保存切换监控、隐藏不停止及默认/最小布局。ScriptProgramTests另覆盖模板一次初始化和编辑/删除后不重置，以及旧文档默认可见。SaveSlotNameReaderTests覆盖数字名称、等级后缀、对比度选择及旧协议拒绝；OfficialScriptExecutorTests用合成菜单与像素覆盖标题先于卡片出现时的等待/取消且不重发点击、八档映射、真正的日常流程、标题整体完成绿色状态标记观察（末行不在视口内）及退出确认。OfficialCompletionVisionTests接受标题状态区内的绿色勾、斜线、叉号和色块，排除其他行及红色标记；不再检查勾形。Domain完成判断回归覆盖旧画面、证据过期、进度变化与持续3秒。实际OCR另用用户授权的保留选档画面作只读比对，不能外推其他字体、等级或全部场景。真实Flash后台兼容、跨屏DPI及两个账号连续多档仍由开发包人工验收，不以合成结果代替。
WindowScriptTests使用虚构会话验证当前存档不切换、材料接修罗、倍率恢复、双窗口独立暂停/停止/失败重试、普通方案同时运行、关闭参数请求不取消任务、占用与重开窗口拒绝，以及真实命名管道的身份校验。WPF脚本探针另验证快捷参数、控制按钮、快捷卡片入口已移除、常量展开、多条操作列表、账号面板最小化不联动、重复打开复用、关窗取消/确认、空闲无提示及自动收尾免确认；真实跨进程拖放及游戏执行仍以开发包实机检查为准。

只读现场回放：先在用户授权的游戏侧栏截图与对应Maa OCR JSON上运行 dotnet run --project native/Diagnostics/ScriptCompletionProbe/ScriptCompletionProbe.csproj -- <侧栏PNG> <OCR-JSON>。它只读取这两个文件并报告标题绿色状态标记，不发送点击；静态截图没有本次进度增长证据，不能用它触发关窗。

修罗回归由ShuraSceneVisionTests、ShuraExecutorTests和ScriptProgramTests覆盖周记录、九档选择、逐关战斗、独立结算、停止和同档衔接。只读FarmingSceneProbe可附`--shura`采样逐行周记录；`native/Diagnostics/ShuraSkipProbe`另用于显式指定容器PID/原生PID的实机核验，参数依次为容器PID、原生PID、artifacts/dev下输出目录、组件目录。默认只准许关闭修罗难度和列表，进关、AI、走位、关窗均被拦截；用户明确授权验收修罗八时可附`--battle-eight`，额外允许20关入口、八档按钮、AI、取消复活、系统页签及退出链，更高档位和拾取仍被拒绝。输出目录创建`stop`文件可停止。两种模式均使用自己的虚构库，不读取真实账号库，也不调整倍率；实机八档验收需先通过游戏窗口菜单确认2倍速。生产方案由队列按所属方案倍率执行，诊断绑定不替代该入口。运行前重新确认PID，不能沿用历史值。全跳过成功不能替代未完成记录和连续战斗的实机验收。

`ShuraSkipProbe --last-stage-nine`用于用户授权后的右列最后一关九档复查，仅额外允许该入口、九档按钮、取消复活、退关、领奖与保存链；其他关卡、难度与拾取拒绝。它复用生产战斗流程，记录同帧箭头候选、首领和波次，候选图留在忽略目录。连续两帧明确存在未完成战斗证据时停止并保留现场；波次漏读时不能仅靠这个诊断拦截判断通关。首次曾因诊断坐标白名单未覆盖保存按钮中心和领奖而停止，不属于生产失败。修正后实机复核周记录，不以执行器的通关计数代替游戏记录。该模式不调整倍率，不作为2倍速验收证据。

`ShuraSkipProbe --bailu-retry`复核白鹭镇修罗九的一败一重进。使用前确认用户授权该关，当前白鹭镇在左列第六项，或现场已停在该关复活框。探针只放行这一关的九档、取消复活和回列表动作，看到第二场战斗计时即结束。取消后的帧摘要仅输出城镇入口与战斗计时，用来核对转场。

FarmingSceneProbe的`--shura-row-ocr`只读比较宝伦镇记录行的裁剪/小字预处理，保存同帧OCR对照；`--shura-panels`只读比较结算按钮窄/宽区域的识别结果；`--shura-exit-evidence`在已通关无遮挡战场中比较生产退关的四块同帧OCR与整图OCR，记录出口、通关栏和遮挡判断，有出口却判遮挡时返回失败，不发送输入。`--system`只读采样执行器实际使用的系统面板区域（90,20,760,510），保存局部截图及OCR坐标；`--daily`按日常侧栏原区域连续采样四帧。局部OCR必须按真实ROI复测，不能用全图结果或合成文字代替。日常后接刷关另有过渡空帧、系统面板、官方侧栏遮挡地图和侧栏收起延迟的执行器回归，实际后台点击仍须用开发包验证。

`--shura-difficulty-read`只读当前难度菜单及同帧标题；`--shura-difficulty-verify`只读调用生产菜单到位判断，记录固定按钮布局和修罗九是否可选，不发送点击。生产选难度不依赖标题成功，只在读到明确错关时停止。已获操作授权后，`--shura-title-cycle`在白鹭镇难度页开关5次采集过渡帧；`--shura-title-verify`按同样路径调用菜单到位逻辑复核。两者都不选择难度、不进入战斗，结束保留同一难度页。

`--shura-plan-verify`调用生产面板恢复和同帧计划读取，逐一开关当前关卡的难度页核对标题，结束回到列表。可从列表或难度页启动，后者先关闭。工具显式绑定PID，计划写入artifacts/dev下的plan.json，只验证列表与标题。ShuraExecutorTests覆盖侧栏遮挡、空入口、实时名称、难度页补全名称和错关停止。

`--shura-plan-read`只调用同一生产计划读取，要求当前停在修罗列表；不点击、不开关页面，plan.json记录当前列表中的名称、难度和用时。用于新周记录图案采集后的只读复核。波次/时间统一使用SkyTopSceneVision.BattleHud，超时数字补读从该区域左缘起保留完整波次；材料与修罗共用HasVisibleExit及出口识别；材料的HasCompletedWavesAndExit仍检查末波，修罗只检查黄色出口并连续两帧确认，兼容无波次决斗，不读取模式类别。复活始终优先取消。水晶提示自行消失，无确认点击，也不作为通关必需条件。

`--battle-clock-series`只读连续8帧，比较同帧完整HUD、旧窄数字区与完整数字HUD的文字、几何和解析秒数，不继续脚本或发输入。计时回归由BattleTimeLimitTests和ShuraExecutorTests覆盖波次残片、明确分隔的三位分钟、单帧异常长读数、真实超时降级和三次失败；共用HasBattleTimedOutAsync修改后还需跑材料执行器相关回归。超时日志battle-timeout-check记录普通、数字和新帧的秒数；shura-attempt/outcome/failure/lower与shura-battle-evidence区分通关、失败及超时。检查用户授权的日志时用事件At及version定位，运行中的文件LastWriteTime可能滞后，不能据此断定缺日志；不默认读取真实日志。

`--mode`只读采样正常/挑战菜单的实际ROI（260,140,440,140）。正常模式卡住时先比对这个区域，再查脚本日志；识别成功和原生点击回执都不能单独证明难度页已出现。

`--map-quota-state`只核对100%画面、后台窗口和鼠标位于游戏外，不发送输入。确认这些前提后，`--map-quota`使用协议8的严格后台悬停接口，在天空顶(676,444)停留80ms，连续8次读取预检区域(390,300,300,105)。8次都读到双限额且系统鼠标、前台保持原状才通过，不点击关卡。双账号使用`--map-quota-pair 第二容器PID:第二宿主PID`，两个窗口都停在寒光市，共用一个视觉进程交错采样，每窗8次，分别保留结果；首个窗口仍由前两个PID参数指定。

`--battle-quota`在已进入天空顶的授权窗口中连续8次调用生产执行器的战后查询，包括确认系统页、悬停掉落查看、同帧数字补读及释放。使用显式PID和仅绑定目标的虚构会话，不读取账号库或改变倍率，不重玩或退出；运行前同样核对后台、100%和鼠标在游戏外。清理后等待100ms再独立截图检查弹层消失，避免把Flash上一帧画面误判为未清理；该等待仅用于诊断，不加入生产流程。新增材料查询沿用Battle中的共用入口，勿另写依赖系统鼠标的悬停分支。

苍木道诊断仍用显式容器PID、原生PID、输出目录和组件目录。`--capture-frame`只保存一帧原始游戏区。`--cangmu-offline <PNG> [倍速]`离线读取平台、黄点、队友和掉落，输出路线的下一步。`--cangmu-map-quota`读取绿岛地图入口上限。获得游戏操作授权后，`--cangmu-preparation`执行官方准备，`--cangmu-battle`在现有通关现场拾取并查限额，`--cangmu-replay`先重玩，`--cangmu-farm`执行完整材料入口。这些操作模式可在输出目录创建`stop`停止。`--cangmu-navigate`记录上下取景和每步选路，最多12次短按，`--move=W,100`等只用于已关闭AI的短程位移校准。实机诊断的导航仍按1倍规划，生产倍率由方案队列应用。

`--save-title`先纯截图，再对同一快照按选档标题ROI（240,135,480,65）识字，分别报告截图与识别结果；保存局部PNG/OCR，不点击读取存档。用于首次观察失败时区分截图和OCR，空白区域应正常返回空结果。脚本日志的initial-observation-retry表示首次尚未取得画面时的一次本窗口重连；新组件将原生失败分为controller-connect、capture、recognition，仍不记录任意OCR正文。

脚本日志由ScriptRunLog写入`%LOCALAPPDATA%/BqtjLauncher/logs/script-日期.jsonl`，每行独立JSON，按天及2MiB滚动，最多7份。只记录版本、运行/会话随机编号、固定菜单词/坐标/置信度、快照编号/年龄、点击发送与回执、等待/超时及错误类型，不记录账号、方案原文、未知OCR或截图。相同观察每5秒留一次、变化立即记录；目标不可用只记进入与恢复。用户授权后可以直接读取该脚本日志，其他生产数据读取限制不变；当前“导出诊断包”仍只导出通用日志白名单摘要，不自动打包这些JSON日志。

新版协议9组件在回执末尾附截图和识别耗时，原有协议9组件没有这两个值也可使用。`observe`、`observe-error` 和 `capture-error` 的 `VisionTiming` 分别保留 `CaptureMs` 和 `RecognitionMs`，未执行的阶段为空。纯截图无识别耗时，同一快照补读无截图耗时。原来的 `vision-timeout` 仍可识别，新组件区分 `capture-timeout`、`recognition-timeout` 和 `controller-connect-timeout`，各阶段的原生等待上限仍为8秒。排查「连续确认完成」中断时，核对该阶段最后一条 `observe-error` 的错误码、分段耗时和请求总耗时。

### 天空顶入关与自动战斗诊断

| 看到的阶段 | 优先核对 |
|---|---|
| 点击难度或重玩后卡住 | 对照 `click-ack` 和 `material-battle-ready`。后者出现时可看已读到的战场状态；若出现 `material-battle-load-timeout`，保留当时是否已经显示战斗 HUD 的画面。点击回执只表示输入已处理。 |
| 画面已到战场，还卡在自动战斗确认 | 查 `battle-ai-send`、`battle-ai-rise-send` 和对应回执，再看同场 HUD 上的开关状态。已经开启时可以直接继续，正常情况下没有按键事件。 |
| 辅助脚本已显示 5/5，收起面板前暂停 | 查最后一条 `observe-error` 的错误码和 `VisionTiming`。用分段耗时区分截图、识别和连接失败，避免把完成确认阶段的观察错误算成官方脚本执行失败。 |

只在用户授权的范围内提取固定事件摘要。入关回归入口为 `OfficialScriptExecutorTests.SkyTopStartsAsSoonAsTheBattleIsReadyAndOnlyEnablesAiInAnActiveFight`。[本轮现场记录](regressions.md#天空顶入关与视觉诊断)

### 选档与组件更新

选档名称只读探针：构建native/Diagnostics/SaveNameProbe后，传入明确的容器PID、原生宿主PID、artifacts/dev/probes下的输出目录及组件目录。它只使用定向Flash后台截图，保存选档卡片区域及OCR对比，不发送点击、不激活/调整窗口；只在用户授权时运行，不读取账号库或生产日志。真实角色名称证据留在忽略目录，不加入源码或交付。管理页检查继续只用虚构账号。

组件ZIP根固定为components/automation，直接解压到EXE所在目录。运行 ./tools/Test-ScriptUpdate.ps1 -LauncherArchivePath <完整开发包ZIP> -ComponentArchivePath <组件ZIP>，在虚构安装目录验证直接解压路径及重复合并更新保留用户方案、全局常量、默认日常初始化记录、模板初始化标记、自定义配置、名称资料和自定义脚本。它不运行游戏或读取用户配置。

界面静态文字在XAML，动态文字在C#，具体位置和预览方法见[文案修改](ui-text-editing.md)。

## 构建与交付

先阅读 [构建与版本规范](build-policy.md)，这是目录、版本和人工验收门槛的唯一规范。

```powershell
./tools/Start-DevLauncher.ps1 -BuildOnly
$devVersion = '0.0.0-dev.' + [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
./tools/Publish-Release.ps1 -Development -Version $devVersion
# 开发覆盖更新包：在上一条命令加 -HotUpdate；仍只输出 artifacts/dev。
# 正式包仅在本次用户验收并下令后：
# ./tools/Publish-Release.ps1 -ReleaseApproved -Version <已核对的新正式版本>
```

完整包包含三个入口程序（面板、原生宿主、独立账号工具）、README、GPLv3 许可证、第三方声明和默认脚本资源；覆盖更新包包含三个入口程序、HOTFIX-README.md和默认脚本资源，原安装目录的许可证及第三方声明必须保留。两种包均校验清单、x86入口及 SHA256，不分发 Flash 或用户数据。构建配置 Release 不代表允许正式发行；是否正式交付由模式与人工门槛决定。
若使用 -NoRestore 且提示缺少win-x86资产，先运行：
```powershell
dotnet restore src/BqtjLauncher.Desktop/BqtjLauncher.Desktop.csproj -r win-x86 -p:PublishSingleFile=true
```

## 图标与清理

```powershell
./tools/New-LauncherIcon.ps1
./tools/Clear-GeneratedFiles.ps1
```

原图保存在Desktop/Assets/icon-source.jpg。清理仅处理仓库生成目录，默认保留全部开发验收包和发行包，跳过运行中产物、疑似用户数据和重解析点；不要改用全仓库删除命令。bin/obj清理后需重新restore。

用户要求清理旧包时，单独核对过期版本及其 ZIP、SHA256、解压目录与验收记录，再按仓库内绝对路径删除；保留当前验收包及最新正式交付包。隔离方案原型、旧固定游戏地址 UI 脚本及第三方变速 DLL 探针已退出当前工具集，历史原因留在技术决策与回归文档；不要恢复这些入口代替现有验证。

## CI与提交前检查

CI在main、dev及codex/*分支推送、PR和手动触发时运行。所有改动先在Linux检查Git清单和Markdown相对链接，拒绝生成包、账号库、日志及密钥进入源码。只有产品源码、测试、原生代码、非文档资源/工具或构建配置变化才进入Windows验证；纯文档不安装.NET、MinGW或视觉依赖。工作流变动另跑actionlint，手动运行强制完整验证。

Windows仍串行执行格式、全量.NET测试、命令恢复、账号/脚本窗口及视觉夹具，再生成开发ZIP。NuGet包和固定Maa/OCR依赖分别缓存，运行会话、用户配置和现场不缓存。重复推送取消旧运行；开发包保留7天，正式发布门槛不变。

本地提交前运行 `./tools/Test-Repository.ps1 -FullVerification`、`dotnet format BqtjLauncher.sln --verify-no-changes --no-restore`，再按改动范围选择上方检查。仓库检查只处理Git清单，因此新增源码和文档先暂存再检查，提交前重新查看暂存范围；不要暂存整个运行目录。
## 远程交付

本地ZIP生成与公开发布是不同操作。只有用户要求公开时，才处理许可证、提交范围和远程推送；不为普通本地开发添加发布审批。
CI工作流覆盖测试、原生构建与ZIP校验；仅在本次人工验收和发布授权后推送标签；标签工作流先上传Release草稿，成功后自动公开；必须提供docs/release-v版本号.md，已公开版本不覆盖。是否实跑成功必须有托管结果，不能以“配置存在”当作通过。


## 自动构建开发预览

双击 tools/Start-DevPreview.cmd；编译器由 BQTJ_MINGW32_GCC 或 PATH 提供，也可将32位gcc路径作为第一个参数。清理后本地快捷入口需按需重新生成（不入库）。

保存源码后等待2秒稳定期，自动构建空闲槽位，成功后重启由该监视器启动的开发面板。游戏会中断；其他手动启动窗口和正式包不自动关闭。失败保留旧窗口；修复并保存后重试。Ctrl+C停止监视，当前预览继续运行。原生Flash不能在保留关卡状态的同时热替换，这里采用自动重建/重启。监视期间不要另行运行测试或发布，以免争用bin/obj。

手动调用：./tools/Watch-DevLauncher.ps1 -AutoRestart -CompilerPath <32位gcc路径>；仅构建一次使用 -Once，不带 -AutoRestart。成功标记防止失败构建被 -NoBuild 选中。

## 内存观察

运行 ./tools/Measure-GameMemory.ps1，默认每2秒采样、共30次；只记录仓库内进程的PID、私有提交量、工作集和句柄数。不读账号和内存内容。比较进入游戏、切关、刷新及重启前后的私有提交量，不能以一次工作集下降判断泄漏已修复。

Flash进程内存不受.NET垃圾回收管理。重启单个账号容器可以释放其进程资源但会中断关卡；不自动触发GC、清Cookie或修剪工作集。

## 用户反馈与诊断工具

面板右上角提供“打开日志目录”和“导出诊断包”。用户选择 ZIP 保存位置后，后台导出版本、系统、运行库、架构及最近最多 7 份日志摘要，每份只取末尾 2MiB。没有日志时仍可导出环境信息，不可读文件只记录跳过数量。

摘要只保留时间、级别、固定事件、错误类型和有限数值，不原样复制异常正文、URL、账号信息或完整日志，不读取账号库或 Cookie，不自动上传。反馈应附版本、操作步骤和发生时间，必要时用户自行提交诊断包；不得上传整个用户数据目录。

原始日志位于 `%LOCALAPPDATA%/BqtjLauncher/logs`，按天或 5MiB 滚动，最多保留 7 个文件；面板与容器使用共享写入。摘要会舍弃部分细节，不能视为完整转储。诊断导出回归仅使用临时虚构日志，agent 不打开或导出用户真实日志作为测试材料。

DailyMaterialQuotaTests覆盖宝石共享别名（含实机守护宝石独立无计数行）与冥王图鉴双上限、缺项/冲突/歧义计数和绿色证据；DailyMaterialFarmingTests用受控适配器验证第10轮起检查、固定次数、拾取失败不重玩和停止保留。ScriptProgramTests覆盖短式/显式语句、串行上下文和继承选档回写。真实WPF探针验证刷关表单默认值及未校准能力在任何游戏操作前拒绝。SkyTopSceneVisionTests覆盖HUD连写、唯一角色、箭头形状及青色/绿色区别；FarmingSceneProbe可对授权950×600现场只读采集，或用--offline <PNG> <OCR-JSON>回放。协议4夹具还检查W+D同时按下、双键释放、非法相反方向拒绝及取消后可继续识别。SkyTopSceneVisionTests用纯图标夹具回放装备/武器品质光效、三个相邻枪械、材料/宝箱及副手/装置分类；整幅用户截图不入库。FarmingSceneProbe的--offline会输出分类标注图和本次扫描耗时，只观察、不操作游戏。天空顶和苍木道的当前验收范围见[当前交接](../NEXT_AGENT.md)，未覆盖的实机场景集中记录在[任务清单](backlog.md)。

材料检查点专项可筛选DailyMaterialFarmingTests、CangMuFarmingTests、MaterialCheckpoint及ParallelMaterialsKeepIndependentCounters，另由OfficialScriptExecutorTests.RetainedMaterialCheckpointUsesCurrentBattleAndOnlyExitsAtTheRemainingTarget验证生产适配不重进。检查次数、查询批次、未完成轮次、退出阶段分别验证；Coordinator继续和显式新运行必须分开，不能只测同一RunAsync调用内的手动暂停。实机停止续刷沿用同一启动器进程的“继续”，重新启动程序或重新点“运行方案”是新运行，不作为该检查点成功证据。

独立脚本资源包使用`./tools/Publish-ScriptResources.ps1 -Version 0.0.0-dev.<UTC时间戳>`，ZIP根scripts，只包含源码中的官方JSON、说明和resources/automation分层图标规则。根索引version=4登记shared及maps下的关卡清单，适用于本轮配套主程序；新程序在整套新索引不存在时兼容旧resources/loot的version=3资源。不能靠单独更新资源给v0.1.5补出新引擎。覆盖更新回归可再传`-ScriptArchivePath <脚本包ZIP>`，同时验证资源替换、旧目录保留和用户方案保留。视觉组件仍单独发布，ZIP根components/automation。

FarmingSceneProbe的`--motion <前帧PNG> <后帧PNG>`只读回放前景配准数值，不输出角色名。无交互桌面、窗口关闭或PID不匹配时返回诊断失败，不抛出未处理异常触发Windows弹窗；此工具不进入发行包。拾取的CaptureAsync复用协议4已有pixels新快照，托管桥接夹具覆盖编号、时间和完整像素，不调用OCR。

`--scores <PNG> <x> <y> <宽> <高>`只读比较指定区域内冷冻宝石、守护宝石、图鉴各模板的最高相关度和锚点误差，区分模板样式缺失与锚点筛选失败；不调整阈值、不操作游戏。小雨回归使用匿名12帧掉落堆和同场背景裁剪，误拾取回归保留匿名蓝色装置、出口光效及角色喷焰；大雨需要另有现场验证。
