# Mavericks User Layering

根据已经通关的玩法数据评估用户档位。输入是分层策略和每关指标，输出是下一关应使用的档位 ID。此包不下载关卡、不做 A/B 分流、不知道产品的关卡文件结构。

| 包内通用能力 | 产品侧负责 |
| --- | --- |
| 策略 JSON v1 的解析与校验 | 从哪里获取策略，何时启用、切换或回滚策略 |
| 初次评估、指定关号节点、定期升降档 | 首次在哪关发生、可用档位及各档业务含义 |
| 指标聚合、AND／OR、规则优先级、缺失数据兜底 | 指标定义、采集口径，以及哪些模式提交样本 |
| 已评估节点、当前档位、有限历史、去重与存档快照 | 如何隔离 A/B 组或模式，实际写盘、读档与迁移 |
| 输出档位 ID | 关卡池定位、热更、重试／续玩、内置关卡兜底 |

## 安装与版本

Unity 2022.3 及以上，在 Package Manager 选择 **Add package from git URL**，输入：

```text
https://github.com/litao0324/com.mavl.userlayer.git#v0.1.2
```

也可以在项目的 `Packages/manifest.json` 的 `dependencies` 中添加：

```json
"com.mavericks.userlayering": "https://github.com/litao0324/com.mavl.userlayer.git#v0.1.2"
```

仓库名为 `com.mavl.userlayer`，UPM 包名仍为 `com.mavericks.userlayering`，命名空间仍为 `Mavericks.UserLayering`。由 UPM 自动解析 Newtonsoft JSON 依赖。提交项目的 `manifest.json` 和 `packages-lock.json`，以 Git Tag 固定使用版本。

如项目已有 `Packages/com.mavericks.userlayering/` 嵌入目录，应先将该目录移到工程外，避免覆盖 Git 依赖。

开发时在独立仓库修改源码，宿主工程临时使用指向该仓库的本地 `file:` 依赖验证。发布时更新 `package.json` 和变更记录，打新的版本 Tag，再升级宿主工程引用；不要改写已发布 Tag。现有 `.meta` 与源码一起提交，`Samples~` 示例也必须纳入版本控制。

## 测试

在宿主工程的 `Packages/manifest.json` 中将 `com.mavericks.userlayering` 加入 `testables` 数组，等待 Unity 编译完成后，在 Test Runner 的 EditMode 中运行 `Mavericks.UserLayering.Tests.LayeringStateTests`。产品适配层的选组、资源读取和玩法指标采集由宿主工程另行测试。

## 集成

运行时命名空间为 `Mavericks.UserLayering`。接入工程如果使用自己的程序集定义，为它添加 `Mavericks.UserLayering` 引用。包通过 Unity 的 `com.unity.nuget.newtonsoft-json` 读取策略和存档，不依赖 Firebase、ES3、QFramework、关卡格式或业务程序集。

1. 加载 `LevelLayeringPolicy.Parse(json)`。策略中的 `tiers` 按从低到高排列，档名和数量由产品定义。
2. 为每个独立分层上下文创建 `new LayeringState(默认档位)`。已有存档可用 `LayeringState.RestoreSnapshot(json)` 恢复。
3. 每次**最终通关**时提交 `state.Record(new LevelSample(从 1 开始的关号, 每关指标), policy)`。有新记录才需要写存档。可先不传策略收集样本，策略到达后用 `state.EvaluateThrough(policy, 已通关关数)` 补算。
4. 新开关卡时用 `state.Tier` 选择资源。不要用评估结果替换当前已经开局的关卡。保存时调用 `state.ExportSnapshot()`。

指标值用数值字典传入，布尔指标用 `1`／`0`，缺失指标不填。同一分层上下文的关号须严格递增。重复关或倒退的关不重新计样本。跳关或缺值造成统计窗口不完整时，首次按策略兜底，后续保持原档。

## 策略兼容

`schemaVersion: 1` 支持指定节点，第一条节点使用 `initial` 规则集，其余节点和循环使用 `transition`。
也支持 `nodes: []` 并开启循环，此时必须提供 `loop.initialTier`；宿主以 `policy.InitialTier` 初始化尚无历史的分层上下文。
首个窗口从第 1 关开始，长度为循环间隔。节点后才生效。循环次数 `null` 表示持续循环。
后续升降档 `maxStep` 默认 1，可由策略调整，宿主也可指定更严格上限。旧策略使用固定档名时，宿主可以传入档位顺序和旧名映射来兼容。

比较支持 `lte/gte/lt/gt/eq/neq/between`，分别为 ≤、≥、<、>、=、≠、含边界区间。
`between` 同时读取 `value` 与 `upperValue`，要求两者有限且下限不大于上限；上下限相同合法。
数值单关 `filter` 和聚合结果均使用同一比较规则，区间在 AND／OR 中始终是一个原子条件。
统计支持 `sum/avg/min/max/count_if/ratio_if`，占比结果使用 0–100%，不取整。
布尔单关筛选按网页工具的 `eq/neq`、`true/false` 契约读取，样本中的布尔值由宿主编码为 1／0。
规则按优先级匹配；缺失或非有限指标仍按原有策略兜底，不补零。
新增自定义指标需要宿主实际采集，通用规则库不会生成或猜测业务数据。

更换策略阈值可沿用已有档位及评估游标，从后续节点继续。若要改档位 ID 或让新策略重新分层，宿主需迁移或新建独立上下文。

`Samples~/Minimal/policy.json` 是四档、第 3 关首次评估的例子。它使用产品自定义的 `undo_count` 和 `perfect_pass`，没有 ArrowOut 专用配置。
