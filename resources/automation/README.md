# 自动化识别资源

这套资源随主程序交付到 `scripts/resources/automation/`，也可以通过独立脚本包覆盖更新。根目录 `catalog.json` 使用 version=4，只登记共享清单和关卡清单位置。

```text
automation/
  catalog.json
  shared/
    catalog.json       共用物品定义和可选宝箱拾取项
    *.png
  maps/
    sky-top/
      catalog.json     天空顶用途、路线和专属材料定义
      *.png
    shura/
      catalog.json     修罗20关顺序，不启用掉落或共享宝箱
```

图片放在定义它的清单旁，清单使用文件名引用图片。共用物品只维护一份；关卡通过物品ID引用共用项，不复制图片。每个关卡有自己的profiles，各用途分别声明recognize、pickup和includeSharedPickup。只有includeSharedPickup=true才加入共享清单的宝箱拾取项；当前天空顶daily-materials保留原来的识别、拾取和路线参数。

新增关卡时，在maps下建立独立目录和清单，再登记到根索引。运行只读取共享清单和所选关卡，其他关卡的专属物品不进入匹配。修罗清单只提供20关入口，不调用掉落加载器、限额或背包整理；列表、难度与结算由专用适配处理。

新程序优先使用这套目录；整套新索引不存在时，仍可读取旧 `scripts/resources/loot/catalog.json` version=3资源。新索引存在但不完整时直接提示错误，不回退旧资源掩盖更新缺失。覆盖更新可保留旧目录，不删除用户文件；旧主程序不能靠单独覆盖新资源获得新能力，需要配套更新主程序。

每轮运行冻结本次图案，资源更新从下一次运行生效。覆盖更新保留scripts/plans、config、catalog及自定义脚本。素材说明见[天空顶图标](maps/sky-top/README.md)。
