using Godot;

namespace Pvz;

/// <summary>
/// 雪人必掉 4 颗钻石（原版 `Zombie::StartMindControlled()` 的雪人分支：先 `FOLEY_SPAWN_SUN` 再撒 4 颗钻）。
///
/// 这条掉落只跟僵尸类型有关、跟关卡无关，所以住在 loot 层：
/// `BattleScreen` 的战利品回调只留一行 `YetiLoot.drop(this, zombie)`。
/// </summary>
public static class YetiLoot
{
	/// <summary>
	/// 掉一次（外层负责 `mark_loot_dropped()`）
	/// </summary>
	/// <returns>真正掉出来的钻石数（掉了 0 颗 = 场景实例化失败，原版同样直接放弃）</returns>
	public static int drop(BattleScreen screen, Zombie zombie)
	{
		if (screen == null || zombie == null || !GodotObject.IsInstanceValid(screen) || !GodotObject.IsInstanceValid(zombie))
		{
			return 0;
		}
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(PlantSunComponent.SPAWN_SUN_SOUND));
		var rect = zombie.get_zombie_rect();
		var center = rect.Position + new Vector2(rect.Size.X * 0.5f, rect.Size.Y * 0.25f);
		var board_at = center + BattleScreen.ZOMBIE_COIN_OFFSET;
		var dropped = 0;
		for (var index = 0; index < BattleScreen.YETI_DIAMOND_COUNT; index++)
		{
			var spawn = board_at + new Vector2((index - 1) * 18.0f, -index * 8.0f);
			if (screen.drop_coin_here("diamond", spawn) == null)
			{
				return dropped;
			}
			dropped += 1;
		}
		return dropped;
	}
}
