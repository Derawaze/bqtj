# 天空顶识别图标

图标来自用户授权的游戏背包与战后现场，名称通过搜索、悬停说明和用户确认核对。只保存物品本体，不保存账号、角色名、背包数量或完整现场。本目录catalog.json维护天空顶的用途、路线和专属材料，经根目录version=4索引加载；共用物品定义和图片放在../../shared。整套交付到scripts/resources/automation，与scripts/catalog的存档名称资料无关。

普通物品沿用背包图案；衣服、枪械使用单独的掉落图案。战场模板用透明遮罩排除品质光芒和相邻材料，不能直接拿整块发光区域当物品。首次模板/SIFT对背包截图的尝试不稳定，目前由共享像素截图上的本体图案与晶面分类提供开发识别。

`parts` 使用共享枪械和上衣图案，并补了叠放时仍可见的枪身、弹匣和上衣纹理。枪身保留了掉落动画的明暗样本。透明区域不参与匹配，框仍覆盖整件物品，和共享图案按同名、位置合并。沿顶路线沿用 `daily-materials` 的参数。

## 材料与宝箱

| 文件 | 名称 | 拾取 |
|---|---|---|
| cold-gem.png / cold-body-battle.png | 冷冻宝石 | 是；本体确认后，晶面只扩展同一堆范围 |
| guard-gem.png / guard-body-battle*.png / guard-pile-battle.png | 守护宝石 | 是；战场本体遮罩覆盖单体、小雨及血石遮挡后的堆叠外观 |
| hades-codex.png / hades-*-battle*.png | 冥王图鉴 | 是；新增重叠模板只保留血石旁可见的帽沿、眼部和面部纹理 |
| super-stone.png | 超能石 | 否 |
| divine-stone.png | 神能石 | 否 |
| conversion-stone.png | 转化石 | 否 |
| blood-stone.png | 血石 | 邻近材料的定位线索，可顺带，不要求清空或增加每日限额条件 |
| life-catalyst.png | 生命催化剂 | 否 |
| ammo-box.png / health-potion.png | 弹药箱 / 生命药瓶 | 否，已通过背包悬停核对 |
| ancient-chest.png | 远古宝箱 | 顺带 |
| legendary-chest.png | 传奇宝箱 | 顺带 |
| rare-chest.png | 稀有宝箱 | 顺带 |
| fire-gem.png / electric-gem.png / biochemical-gem.png | 火焰/电磁/生化宝石 | 否，备用参考，尚未接入本轮分类 |

绿色多面晶体是生化宝石，不是“生命宝石”；守护宝石是绿色长条晶体。冷冻宝石/守护宝石共享每日限额，冥王图鉴另有上限；普通模式也会掉守护宝石。

## 不拾取的装备与其他物品

| 文件 | 名称 |
|---|---|
| armor-body-battle.png | 衣服装备的掉落本体 |
| weapon-gun-battle.png | 枪械掉落本体 |
| voucher-battle.png | 商券 |
| offhand-moon-spike.png | 月刺 |
| offhand-butcher.png | 屠夫 |
| offhand-wolong-club.png | 沃龙牌棍棒 |
| device-earthquake.png | 地震发生器 |
| device-endless-cannon.png | 无尽轰炮 |
| device-lightning-tower.png | 闪电塔 |
| device-global-electric.png | 全域电击器 |
| device-energy-shell.png | 能量外壳 |

衣服光芒从白、绿、蓝、紫、橙到红，枪械还可能有黑色品质光芒；本轮只认本体，不识别品质等级。装备与宝箱可以沿材料路线顺带捡走，不为它们绕路，不作为完成硬条件。银币、绿色弹药箱和补给光效不进入拾取清单。

2026-10-20：当前战场圈定分类已获用户确认，背包新增材料与副手/装置已悬停核对。回归覆盖三把相邻枪械、七种枪械背景光色、材料/宝箱拾取属性，以及蓝色装置不会变成冷冻宝石。背包图标回放不代表真实遮挡或完整拾取已验收，后续继续用战后现场验证。

月刺与屠夫的对应已纠正：宽刀为屠夫，细长刃为月刺。血石只辅助邻近掉落区定位，三种宝箱仍为全关卡顺带项。

小雨现场暴露了堆叠材料的漏识别：原守护宝石模板缺少战场可见样式，图鉴匹配也随物品浮动变化。新增两类物品的本体遮罩，各保留两个清晰度相位，覆盖浮动时的像素插值；只保留物品纹理，不把邻居、雨线、光晕并入。沿用0.88匹配门槛，匿名连续12帧及同场天空/出口反例用于回放；这不等于大雨或所有天气已验证。

冷冻宝石现在先匹配完整图标或战场本体纹理，门槛仍为0.88；青色连通群只有包含已匹配本体才会扩展为堆叠范围，不能仅凭颜色和硬边产生目标。cold-body-battle.png来自用户已确认的长条宝石堆，遮罩去掉相邻枪械和光晕。185326保留现场中，蓝色圆形装置及出口光效确实触发了旧晶面规则；本轮已用真实反例回放，不再把它们当宝石。扩大模板应补充物品本体信息，而非放大PNG或放宽颜色。

061142又遇到大簇守护宝石漏识别：旧本体样式不能覆盖被血石分隔的扇形堆叠，导致有宝石时清单仍为空。guard-pile-battle.png来自该现场露出的宝石本体，透明区域排除血石、旁边装置和外圈光晕。原阈值0.88及颜色预筛选不变，同一诊断程序仅换资源后原六帧全部识别，相关度约0.97～1.00。完整拾取仍待实机验收，不能把静态识别写成材料已捡完。

详细流程见[天空顶材料](../../../../docs/sky-top-materials.md)。

三种宝箱登记在共享清单的pickup中，本关daily-materials通过includeSharedPickup=true明确启用；专属材料在本关profiles/purpose的pickup中，recognize决定本关需区分的图案。图片与规则可单独覆盖，下一次运行生效，已运行任务使用快照。本目录13张，共享目录25张。弹药箱另有战场本体遮罩ammo-box-battle.png，用于排除补给并帮助镜头配准。guard-overlap-battle.png与hades-overlap-battle.png覆盖被血石和枪械遮挡的外观，hades-layered-face-battle.png补充实图中的另一处图鉴，门槛0.90。局部路线和限额计数需要配套主程序及协议7组件；新分层资源需与支持version=4的主程序一起更新。
