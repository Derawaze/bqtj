# 本地验证码离线评测

这套工具只评测用户主动提供的纯验证码PNG裁剪和人工标签，不连接登录页，不获取账号、Cookie或验证码，不填写或提交登录。评测报告记录具体模型和比较方式，不把离线准确率当作平台登录成功率。

评测框架与合成测试仅用Python标准库（Python 3.10以上）。`worker.py` 是可选ddddocr适配器；运行它需要事先准备兼容版本的ddddocr及其本地模型。工具不执行安装或下载。每批评测单独记录模型、字典和依赖的版本、来源、SHA256及许可证，评测环境不作为产品便携包交付。

## 输入与执行

完整截图先只裁验证码，保留原始像素，人工标注用`image、sha256、label、status`四项。`status`为`labeled`时填写确认答案，`unreadable`表示人工无法辨认并保持答案为空，未处理的为`pending`。标注完成后运行：

```powershell
python -B tools/CaptchaEvaluation/prepare_manifest.py <本地annotations.json> <同目录下的新evaluation目录>
```

转换工具核对裁剪哈希，拒绝未处理项和已有输出目录，生成`samples.json`、`unreadable.json`及数量汇总。已标注样本才参与准确率计算，其中识别错误、拒识、失败和超时仍全部保留在分母；人工未知答案单列，不能算作识别正确，也不能充当准确率的分母。无法辨认的图片供后续观察拒识/换图行为。输入和输出均留在本地，不提交源码。

在独立样本目录中准备 `samples.json`：

```json
[
  {"image": "sample-001.png", "label": "人工标签", "sha256": "该PNG文件的SHA256小写十六进制"}
]
```

图片路径必须在清单目录树内；工具核对PNG签名和哈希，拒绝重复文件哈希，不扫描其他目录。签名检查不等于完整PNG解码校验，损坏图片由识别器返回失败。人工确保裁剪不含账号或页面信息；清单与样本留在本地，不加入源码。标签严格区分大小写，不裁空白、不做猜测纠正。训练/开发/最终测试按采集批次隔离，并人工检查近重复图片；此工具只检查文件级重复。

在仓库根目录运行（`python`替换成可用解释器）：

```powershell
python -B tools/CaptchaEvaluation/evaluate.py <本地samples.json> --output <本地report.json> --timeout 5 --startup-timeout 45
python -B tools/CaptchaEvaluation/evaluate.py <本地samples.json> --output <另一份report.json> --model beta --comparison case-insensitive
python -B -m unittest discover -s tools/CaptchaEvaluation -v
```

输出目录需事先存在，报告以独占创建方式写入，已有文件一律拒绝覆盖。默认启动同目录 `worker.py`，不会扫描样本以外的现场。Python模块会读取其已安装依赖和本地模型。依赖缺失计为样本失败，不能当作已完成模型评测。测试自动创建1×1合成PNG，调用虚构识别器，测试后清理本工具目录内的临时夹具。

默认使用`--model default`和`--comparison exact`，即默认模型及区分大小写的整串比较。`beta`使用另一套模型；标注统一大写或小写时，可显式选择`case-insensitive`只比较字符内容，保留严格报告作对照。该选项不代表已验证平台忽略大小写，工具不裁空白、不纠正标签，也不自动挑成绩更好的比较方式。

## 指标与协议

- `exact_accuracy` = 按报告中`comparison`规则整串正确数 / 全部有效清单样本数；错误、拒识、超时及进程失败均在分母。
- `coverage` = 返回非空候选数 / 全部样本数；同时输出正确、错误、拒识、超时、失败计数。清单无效时整次拒绝，不静默删除样本。
- `startup`记录所有启动尝试；`cold_inference`记录每次成功启动后的首次推理，`warm_inference`记录复用进程的推理。各自输出数量与最近秩p50/p95毫秒；推理失败/超时也计时，超时后销毁开销包含其中。它们是端到端等待耗时，不是纯模型内核运行耗时。
- 报告只有聚合数值与固定状态信息，不包含候选、标签、图片、路径、样本ID或第三方异常正文。输入清单仍包含敏感标签，应自行保管。不要将识别器输出重定向到诊断日志。

工作进程先发送 `{"status":"ready","protocol":1}`；逐行读取 `{"id":1,"image":"本地绝对路径"}`，回复同ID及 `status`（`ok`、`reject`、`error`），仅 `ok` 附非空字符串 `text`。标准输出仅用于协议；标准错误由框架丢弃。单进程串行推理，不并发共享结果；超时或协议错误销毁进程，下个样本重启，旧响应无法串到新请求。Ctrl+C清理工作进程并以130退出，不生成部分成绩。

当前没有生产IPC、窗口采图、模型来源自动核验、置信度校准或训练功能。测试中的合成准确率只验证计数，不代表任何真实模型效果；真实评测时需同时保存本工具提交/版本、输入清单哈希及模型/依赖清单，确保结果可复现。
