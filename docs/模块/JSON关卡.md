<!-- AGENT-DOC: ref -->
# JSON 关卡

> 一关不写脚本，用一份 `level.json` 描述；`flow` 选一条**标准流程**，其余参数由流程读成一场战斗。
> 脚本关卡（本体 50 关 / 自制 `.cs`）不受影响，两种形态可以并存。

## 1. 它是什么

`level` 表的一条登记值从 `{script, ...}` 换成 `{json, ...}`：

```gdscript
registries.register(&"level", &"mymod:demo", {
	"json": "res://mods/mymod/levels/demo/level.json",
	"display_name": "演示关",
	"adventure_level": 0,
})
```

`BattleLevels.create()` 看到 `json` 键就造 `JsonBattleLevel`（`src/core/battle/JsonBattleLevel.cs`），
不再加载脚本。JSON 关的 `run_flow()` 只有两步：`bind_host()` → 把宿主配好的**标准流程**跑起来。
流程 id 从 JSON 的 `flow` 读，登记在 `level_flow` 表（整场流程）；宿主 `BattleScreen` 进关时
用 `BattleFlows.create_any()` 取到它（先 `battle_flow`、后 `level_flow`）。

- 自定义 / 模组关卡：放进 `mods/<模组>/levels/<关名>/level.json` 或 `user://custom_level/<关名>/level.json`，
  `mods/custom_level` 会扫到（同一目录里 `level.cs` 优先于 `level.json`）。
- 本体冒险关仍是脚本：50 关的教程 / 铺草 / 关卡钩子暂时没有 JSON 对应物。

## 2. 文件形状

```json
{
	"name": "演示关",
	"flow": "normal",
	"scene": "pvz:front_day",
	"waves": 10,
	"first_wave_delay": 18.0,
	"starting_sun": 50,
	"card_slots": 6,
	"cards": ["pvz:peashooter", "pvz:sunflower"],
	"allowed_zombies": ["pvz:normal", "pvz:cone", "pvz:bucket", "pvz:flag"],
	"initial_plants": [{ "plant": "pvz:peashooter", "cells": [[5, 1]] }],
	"choose_cards": true
}
```

- 资源 id 可以省略 `pvz:` 前缀（`front_day` = `pvz:front_day`）；带 `:` 的模组 id 原样保留。
- `flow` 缺省 `normal`；也认 `pvz:normal` / `pot` / `izombie` 这些写法，见 `BattleFlows.normalize_flow_id()`。

### 通用字段

| 键 | 类型 | 缺省 | 说明 |
| -- | ---- | ---- | ---- |
| `name` / `display_name` | String | 文件名 | 关卡名 |
| `flow` | String | `normal` | 选标准流程（`normal` / `pot` / `izombie`） |
| `scene` | String | 按流程 | 场景 id |
| `waves` | int | 10（罐 / 僵尸 20） | 总波数；罐 / 僵尸关只用于校验 |
| `first_wave_delay` | float | 18 | 首波秒数 |
| `starting_sun` | int | 50（罐 0 / 僵尸 150） | 初始阳光 |
| `card_slots` | int | 按流程 | 卡槽格数 |
| `cards` | Array\<String\> | 罐关 `cherry_bomb` | 卡组 / 选卡候选 |
| `can_choose_cards` | bool | 普通 true，罐 / 僵尸 false | 能不能选卡 |
| `allowed_zombies` | Array\<String\> | 空 | 允许出怪（罐 / 僵尸关不用） |
| `initial_plants` | Array\<Object\> | 空 | `{plant, cells: [[col,row]], first_time}`，进关就摆 |
| `grave_stones` | Array\<Object\> | 空 | `{col, count}` 墓碑 |
| `camera_x` | float | 普通不配（播过场），罐 / 僵尸 0 | 进关镜头停靠点 |
| `show_shovel` | bool | 普通 true，罐 / 僵尸 false | 铲子 |
| `has_lawn_mowers` | bool | 普通 true，罐 / 僵尸 false | 小推车 |
| `drop_sky_sun` | bool | 普通 true，罐 / 僵尸 false | 天降阳光 |
| `flag_wave_gap` | bool | false | 旗帜波后等 45 秒 |
| `loot` | String | 空 | 通关战利品 id |
| `conveyor` | Object | 空 | 传送带关：`{cards, weights: [{card, weight}], initial_cards, initial_delay, interval_scale, music}`，见下 |

### 传送带：`conveyor`

```json
"can_choose_cards": false,
"conveyor": {
	"cards": ["pvz:peashooter", "pvz:sunflower", "pvz:wall_nut"],
	"weights": [
		{ "card": "pvz:peashooter", "weight": 25 },
		{ "card": "pvz:sunflower", "weight": 20 },
		{ "card": "pvz:wall_nut", "weight": 20 }
	],
	"initial_cards": ["pvz:sunflower"],
	"initial_delay": 4.0,
	"interval_scale": 1.0,
	"music": true
}
```

- 只要写了 `conveyor` 就进传送带模式，**必须同时 `can_choose_cards: false`**：`NormalBattleFlow` 只在这条路上
  走「装配 → 卡槽落下 → 推车 → 皮带开转」，否则会按普通选卡关走、传送带形同虚设。
- `cards` 缺省回落到顶层 `cards`；`weights` 缺省等概率；`initial_cards` 是开转时就摆在带上的卡
  （全空则随机先给一张）。`initial_delay` 是开转到第一张卡的秒数（缺省 4），`interval_scale` 是补卡间隔倍率
  （原速 1，越大越慢）。
- `music` 缺省 `true`，整关播 `MUSIC_TUNE_CONVEYER`（原版 1-10 / 2-10 / 3-10、排山倒海同款）；
  想用场景默认曲就写 `false`。
- 传送带关通常也把 `drop_sky_sun` 关掉（卡是送的，阳光没用）。

### 流程可选演出参数（`NormalBattleFlow` 直接读）

| 键 | 缺省 | 说明 |
| -- | ---- | ---- |
| `preview_zombie` | 没配 `camera_x` 才播 | 展示僵尸 |
| `choose_cards` | `can_choose_cards` | false 走 `set_seed_bank()` |
| `ready_set_plant` | 关卡口径 | 「准备…安放…植物」 |
| `dave_lines` | 空 | 开打前戴夫台词（原样传给 `dave_dialog()`） |
| `intro_wait` / `pre_battle_wait` | 0 | 选卡后 / 开战前停几秒 |

### 砸罐子：`pot`

```json
"pot": {
	"batches": [{
		"columns": [4, 5, 6, 7, 8],
		"hint_pots": 2,
		"plants": { "pvz:peashooter": 5, "pvz:squash": 5 },
		"zombies": { "pvz:normal": 6, "pvz:bucket": 3 }
	}],
	"dialogs": [],
	"endless": false
}
```

`batches` 原样交给 `ScaryPotDirector`（字段与 `ScaryPotLevel.pot_batches` 一样）；
`endless` 关不结算。缺 `batches` 会打警告，进场会直接判罐空。

### 我是僵尸：`izombie`

```json
"izombie": {
	"columns": 4,
	"cards": ["pvz:normal", "pvz:bucket", "pvz:football"],
	"layout": [
		{ "plant": "pvz:sunflower", "col": 3, "row": 2 },
		{ "plant": "pvz:squash", "count": 3 },
		{ "plant": "pvz:peashooter", "count": 6 }
	],
	"endless": false
}
```

`layout` 的字段与 `IzombieDirector.setup()` 认的一样（`plant` + `col`/`row` 或 `count`）；
`cards` 是僵尸卡，缺省回落到顶层 `cards`。

## 3. 三条标准流程

| `flow` | 类 | 顺序 |
| ------ | -- | ---- |
| `normal` | `NormalBattleFlow` | 展示僵尸 → 戴夫 → 选卡 / 设卡槽 → 推车 → 准备安放 → 开战 → 结算；`conveyor` 且不能选卡时改走「装配 → 卡槽滑入 → 推车 → 皮带开转 → 开战」 |
| `pot` | `PotBattleFlow` | 摆第一批罐 → 戴夫 → 设卡槽 → 砸完 → 结算 |
| `izombie` | `IzombieBattleFlow` | 设僵尸卡槽 → 戴夫 → 吃完 → 非无尽关结算 |

三者都继承 `StandardBattleFlow`（`src/core/battle/flows/`），登记在 `level_flow` 表：既能在战斗段数波次，又能
`run_level(level, host)` 串整场。`battle_flow` 表只放 `pvz:adventure` / `pvz:survival` 这类纯战斗段；
JSON 的 `flow` 不要指向 `battle_flow`。流程只按 `BattleLevel` 字段走，参数从 JSON 读进字段，
所以改 JSON 不用改流程。

## 4. 示例

`mods/custom_level/levels/` 下四份可直接玩（主菜单 →「自制关卡」）：`json_normal`（白天 10 波 / 6 卡 / 选卡）、`json_pot`（夜前院砸罐子，第一批 25 罐）、`json_izombie`（白天我是僵尸，4 列植物盘 / 3 张僵尸卡）、`json_conveyor`（白天传送带 / 7 卡权重 / 不选卡）。

## 5. 改这里要小心

- **导出**：`export_filter="all_resources"` 不含裸 `.json`；带 JSON 的模组要导出，得把
  `mods/*/levels/*.json` 加进 `export_presets.cfg` 的 `include_filter`（玩家目录的 JSON 不受影响）。
- **`adventure_level` 保持 0**：JSON 关不占冒险序号；登记值写成非 0 会被序号校验拦下。
- **罐 / 僵尸关不能套普通流程**：`flow` 写错会走错编排；`JsonBattleLevel.run_flow()` 只认 `StandardBattleFlow`，纯战斗段流程会打日志并拒绝开打。
- **JSON 没有关卡钩子**：`on_wave_started()` / `has_custom_victory()` 这类一关专属机制仍要写脚本。

## 6. 人工回归

1. 启动后主菜单进「自制关卡」，四张 JSON 卡都在，名字对。
2. 普通关：能选 6 张卡 → 推车 → 准备安放 → 10 波打完 → 结算不崩。
3. 砸罐子：进关 25 只罐、2 只提示罐；砸完一波结算。
4. 我是僵尸：3 张僵尸卡、150 阳光、20 株植物 / 5 颗脑子；吃光脑子过关。
5. 传送带：进关不弹选卡，卡槽从上方落下后带上已有 2 张（向日葵 / 豌豆），约 4 秒后滑进下一张；种下的卡按间隔补回，卡池里 7 种都会出现；背景是传送带曲。
6. 把一份 JSON 的 `flow` 改成 `pot` 但删掉 `batches`：控制台出现「没有 pot.batches」警告，进场不崩。
