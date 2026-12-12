using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 选关界面（原版 `ChallengeScreen`）的关卡表 —— 战斗进度层与选关界面共用。
///
/// 数据来源：`../stabledecompile-master/Lawn/Widget/ChallengeScreen.cpp` 的 `gChallengeDefs`；
/// 关卡名取官方中文版 `LawnStrings.txt`（`../Dream/data/strings/lawn_strings.txt`）。
/// 表里只保留主菜单能进的三页（迷你游戏 / 解谜 / 生存）；原版的 Limbo（极限）页要靠作弊键
/// 才显示，和「没有 Debug 快捷键」的裁剪一起不做。
///
/// 字段口径（与 C++ 同名）：
///   page    页号，取 `ChallengePage` 枚举的原值（SURVIVAL=0 / CHALLENGE=2 / PUZZLE=4）
///   row     行（0 起）
///   col     列（0 起，每行 5 个）
///   icon    缩略图在素材图集里的单元号（生存页查 `Survival_Thumbnails`，其余查 `Challenge_Thumbnails`）
///   name    关卡名（原版是 `[XXX]` 本地化键，这里直接写中文）
///   endless 无尽关（原版 `IsSurvivalEndless / IsEndlessScaryPotter / IsEndlessIZombie`）：
///           永远不算「通关」（`HasBeatenChallenge` 对它返回 false），卡片上只显示最高记录
///   blank   空位（没有卡）：生存页第三行只有「泳池(无限)」，另外四格是空位 ——
///           不建卡、不进解锁 / 奖杯 / 记录判定（下标仍占位，保持挑战表 48 项与存档兼容）
///
/// 顺序 = 原版数组顺序 = 解锁判定里的「第几关」，不要随手排序。
///
/// 移植自 `src/menus/challenge_screen/challenge_defs.gd`（`extends RefCounted` / `class_name ChallengeDefs`）。
/// 落位说明：源版属选关界面，但 `ChallengeProgress` / `SurvivalProgress` / 各关基类都要读这张表，
/// 放 `src/core/battle` 供 D、E 两波共用；E1 移植选关界面时直接用本类，不要另建同名文件。
/// </summary>
public static class ChallengeDefs
{
	/// <summary>页号（原版 `ChallengePage`）</summary>
	public const int PAGE_SURVIVAL = 0;
	public const int PAGE_CHALLENGE = 2;
	public const int PAGE_PUZZLE = 4;

	/// <summary>缩略图图集单元尺寸：迷你游戏 / 解谜 `Challenge_Thumbnails.jpg`（1760x65 → 22 个 80x65）</summary>
	public static readonly Vector2 THUMBNAIL_SIZE = new Vector2(80.0f, 65.0f);

	/// <summary>生存页图集 `Survival_Thumbnails.jpg`（880x65 → 11 个单元；原版 icon 号最大 14，取模兜底）</summary>
	public const int SURVIVAL_THUMBNAIL_COUNT = 11;

	/// <summary>生存模式「算通关」要打满的旗数（原版 `GameConstants.h` 的 `SURVIVAL_NORMAL_FLAGS / SURVIVAL_HARD_FLAGS`）</summary>
	public const int SURVIVAL_NORMAL_FLAGS = 5;
	public const int SURVIVAL_HARD_FLAGS = 10;

	/// <summary>
	/// 每关一条。生存 15 + 迷你 20 + 解谜 20 = 55 条（下标即存档里的挑战表下标）。
	/// </summary>
	public static readonly GodotArray ENTRIES = BuildEntries();

	/// <summary>页标题（原版 `[PICK_CHALLENGE]` / `[SCARY_POTTER]` / `[PICK_AREA]`）</summary>
	public static readonly GodotDictionary PAGE_TITLE = new GodotDictionary
	{
		{ PAGE_CHALLENGE, "迷你游戏" },
		{ PAGE_PUZZLE, "益智模式" },
		{ PAGE_SURVIVAL, "生存模式" },
	};

	/// <summary>每页奖杯总数（原版 `ChallengeScreen::Draw` 里的 10 / 20 / 18）</summary>
	public static readonly GodotDictionary PAGE_TROPHY_TOTAL = new GodotDictionary
	{
		{ PAGE_CHALLENGE, 20 },
		{ PAGE_PUZZLE, 18 },
		{ PAGE_SURVIVAL, 10 },
	};

	private static GodotDictionary E(int page, int row, int col, int icon, string name = "",
		bool blank = false, bool endless = false)
	{
		var entry = new GodotDictionary
		{
			{ "page", page },
			{ "row", row },
			{ "col", col },
			{ "icon", icon },
		};
		if (!string.IsNullOrEmpty(name))
		{
			entry["name"] = name;
		}
		if (blank)
		{
			entry["blank"] = true;
		}
		if (endless)
		{
			entry["endless"] = true;
		}
		return entry;
	}

	private static GodotArray BuildEntries()
	{
		var entries = new GodotArray
		{
			// region 生存模式
			E(PAGE_SURVIVAL, 0, 0, 0, "白天"),
			E(PAGE_SURVIVAL, 0, 1, 1, "黑夜"),
			E(PAGE_SURVIVAL, 0, 2, 2, "泳池"),
			E(PAGE_SURVIVAL, 0, 3, 3, "浓雾"),
			E(PAGE_SURVIVAL, 0, 4, 4, "屋顶"),
			E(PAGE_SURVIVAL, 1, 0, 5, "白天(困难)"),
			E(PAGE_SURVIVAL, 1, 1, 6, "黑夜(困难)"),
			E(PAGE_SURVIVAL, 1, 2, 7, "泳池(困难)"),
			E(PAGE_SURVIVAL, 1, 3, 8, "浓雾(困难)"),
			E(PAGE_SURVIVAL, 1, 4, 9, "屋顶(困难)"),
			E(PAGE_SURVIVAL, 2, 0, 0, "", true),
			E(PAGE_SURVIVAL, 2, 1, 1, "", true),
			E(PAGE_SURVIVAL, 2, 2, 2, "泳池(无限)", false, true),
			E(PAGE_SURVIVAL, 2, 3, 3, "", true),
			E(PAGE_SURVIVAL, 2, 4, 4, "", true),
			// endregion

			// region 迷你游戏
			E(PAGE_CHALLENGE, 0, 0, 0, "植物僵尸"),
			E(PAGE_CHALLENGE, 0, 1, 6, "坚果保龄球"),
			E(PAGE_CHALLENGE, 0, 2, 2, "拉霸"),
			E(PAGE_CHALLENGE, 0, 3, 3, "种子雨"),
			E(PAGE_CHALLENGE, 0, 4, 1, "僵尸迷阵"),
			E(PAGE_CHALLENGE, 1, 0, 8, "隐形战争"),
			E(PAGE_CHALLENGE, 1, 1, 5, "观星"),
			E(PAGE_CHALLENGE, 1, 2, 7, "僵尸水族馆"),
			E(PAGE_CHALLENGE, 1, 3, 20, "僵尸迷阵 旋风"),
			E(PAGE_CHALLENGE, 1, 4, 12, "小小大僵尸"),
			E(PAGE_CHALLENGE, 2, 0, 15, "斗转星移"),
			E(PAGE_CHALLENGE, 2, 1, 4, "排山倒海"),
			E(PAGE_CHALLENGE, 2, 2, 17, "全面冻结"),
			E(PAGE_CHALLENGE, 2, 3, 18, "僵尸快跑"),
			E(PAGE_CHALLENGE, 2, 4, 16, "打僵尸"),
			E(PAGE_CHALLENGE, 3, 0, 21, "坚不可摧"),
			E(PAGE_CHALLENGE, 3, 1, 0, "植物僵尸2"),
			E(PAGE_CHALLENGE, 3, 2, 6, "坚果保龄球2"),
			E(PAGE_CHALLENGE, 3, 3, 14, "蹦蹦舞会"),
			E(PAGE_CHALLENGE, 3, 4, 19, "僵尸博士的复仇"),
			// endregion

			// region 解谜模式
			E(PAGE_PUZZLE, 0, 0, 10, "花瓶终结者"),
			E(PAGE_PUZZLE, 0, 1, 10, "一路向左"),
			E(PAGE_PUZZLE, 0, 2, 10, "第3个花瓶"),
			E(PAGE_PUZZLE, 0, 3, 10, "连锁反应"),
			E(PAGE_PUZZLE, 0, 4, 10, "金属狂潮"),
			E(PAGE_PUZZLE, 1, 0, 10, "胆怯的制陶工"),
			E(PAGE_PUZZLE, 1, 1, 10, "戏法时刻"),
			E(PAGE_PUZZLE, 1, 2, 10, "连锁反应之二"),
			E(PAGE_PUZZLE, 1, 3, 10, "破坏之王"),
			E(PAGE_PUZZLE, 1, 4, 10, "花瓶终结者(无限)", false, true),
			E(PAGE_PUZZLE, 2, 0, 11, "僵尸公敌"),
			E(PAGE_PUZZLE, 2, 1, 11, "僵尸公敌2"),
			E(PAGE_PUZZLE, 2, 2, 11, "地道战"),
			E(PAGE_PUZZLE, 2, 3, 11, "完全防御"),
			E(PAGE_PUZZLE, 2, 4, 11, "死亡气球"),
			E(PAGE_PUZZLE, 3, 0, 11, "力拔山河"),
			E(PAGE_PUZZLE, 3, 1, 11, "太空舞步"),
			E(PAGE_PUZZLE, 3, 2, 11, "飞檐走壁"),
			E(PAGE_PUZZLE, 3, 3, 11, "大混战"),
			E(PAGE_PUZZLE, 3, 4, 11, "僵尸公敌(无限)", false, true),
			// endregion
		};
		return entries;
	}

	private static GodotDictionary Entry(int entry_index)
	{
		return ENTRIES[entry_index].AsGodotDictionary();
	}

	/// <summary>某条记录属于哪一页（越界返回 -1）；不要在调用方读字典里的 `page`</summary>
	public static int page_of(int entry_index)
	{
		if (entry_index < 0 || entry_index >= ENTRIES.Count)
			return -1;
		var entry = Entry(entry_index);
		return entry.TryGetValue("page", out var value) ? value.AsInt32() : -1;
	}

	/// <summary>某条记录在页里第几行（0 起；越界返回 -1）</summary>
	public static int row_of(int entry_index)
	{
		if (entry_index < 0 || entry_index >= ENTRIES.Count)
			return -1;
		var entry = Entry(entry_index);
		return entry.TryGetValue("row", out var value) ? value.AsInt32() : -1;
	}

	/// <summary>某条记录在页里第几列（0 起，每行 5 个；越界返回 -1）</summary>
	public static int col_of(int entry_index)
	{
		if (entry_index < 0 || entry_index >= ENTRIES.Count)
			return -1;
		var entry = Entry(entry_index);
		return entry.TryGetValue("col", out var value) ? value.AsInt32() : -1;
	}

	/// <summary>某页一共几格（含空位；生存页 = 15，第三行四格是空位）</summary>
	public static int slot_count_of_page(int page)
	{
		var count = 0;
		for (var i = 0; i < ENTRIES.Count; i++)
		{
			if (page_of(i) == page)
				count += 1;
		}
		return count;
	}

	/// <summary>某页能进的关卡数（不算空位；生存页 = 11）</summary>
	public static int level_count_of_page(int page)
	{
		var count = 0;
		for (var i = 0; i < ENTRIES.Count; i++)
		{
			if (page_of(i) == page && !is_blank(i))
				count += 1;
		}
		return count;
	}

	/// <summary>某页的全部关卡下标（按原版数组顺序；空位不算关）</summary>
	public static Godot.Collections.Array<int> indices_of_page(int page)
	{
		var result = new Godot.Collections.Array<int>();
		for (var i = 0; i < ENTRIES.Count; i++)
		{
			if (page_of(i) != page || is_blank(i))
			{
				continue;
			}
			result.Add(i);
		}
		return result;
	}

	/// <summary>这一格是不是空位（原版生存页第三行只放「泳池(无限)」，其余四格没有卡）</summary>
	public static bool is_blank(int entry_index)
	{
		var entry = Entry(entry_index);
		return entry.ContainsKey("blank") && entry["blank"].AsBool();
	}

	/// <summary>某一关在该页里的序号（原版 `mRow * 5 + mCol`，解锁门槛按它算）</summary>
	public static int index_in_page(int entry_index)
	{
		var entry = Entry(entry_index);
		return entry["row"].AsInt32() * 5 + entry["col"].AsInt32();
	}

	/// <summary>是否无尽关（原版 `IsSurvivalEndless / IsEndlessScaryPotter / IsEndlessIZombie`）</summary>
	public static bool is_endless(int entry_index)
	{
		var entry = Entry(entry_index);
		return entry.ContainsKey("endless") && entry["endless"].AsBool();
	}

	/// <summary>解谜页：该关在「花瓶破坏者 / 我是僵尸」组内的序号（0..9，与原版 GameMode 差值同口径）</summary>
	public static int puzzle_local_index(int entry_index)
	{
		var entry = Entry(entry_index);
		return (entry["row"].AsInt32() % 2) * 5 + entry["col"].AsInt32();
	}

	/// <summary>解谜页：是否属于「我是僵尸」组（后两行；原版 `IsIZombieLevel`）</summary>
	public static bool is_izombie_group(int entry_index)
	{
		return Entry(entry_index)["row"].AsInt32() >= 2;
	}

	/// <summary>缩略图图集里该用哪个单元（生存页只有 11 个单元，超出取模）</summary>
	public static int icon_of(int entry_index)
	{
		var entry = Entry(entry_index);
		var icon = entry["icon"].AsInt32();
		if (entry["page"].AsInt32() == PAGE_SURVIVAL)
		{
			return icon % SURVIVAL_THUMBNAIL_COUNT;
		}
		return icon;
	}
}
