using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一次性特效：把 R2GA 转出的单场景动画播完就自毁（水花 / 火爆辣椒的火墙）。
///
/// 场景根是普通 `Node2D` + `AnimationPlayer`（不是 `ReanimAnimator`），
/// 动画资源里每条动画都写全了部件的 `visible`，播一遍即可，不需要状态机。
///
/// 用法：
///   OneShotEffect.spawn(parent, SPLASH_SCENE, at, &amp;"ALL_ANIMS", 1.0, 1.3, z)
///   OneShotEffect.spawn(parent, FIRE_SCENE, at, &amp;"fire_flame", 1.0, 1.0, z,
///           &amp;"fire_done", FIRE_SWITCH_SECONDS, FIRE_TOTAL_SECONDS)
///
/// 移植自 `src/core/effect/one_shot_effect.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class OneShotEffect : Node2D
{
	/// <summary>
	/// 水花（原版 `REANIM_SPLASH`）：`Zombie::PoolSplash()` / 缠绕水草拖人下水都用它
	/// </summary>
	public const string SPLASH_SCENE = "res://assets/reanim/effects/splash/splash.tscn";

	public static readonly StringName SPLASH_ANIM = "ALL_ANIMS";

	/// <summary>
	/// 火爆辣椒的火墙（原版 `REANIM_JALAPENO_FIRE`）：先循环 `flame`，半秒后换 `done`
	/// </summary>
	public const string FIRE_SCENE = "res://assets/reanim/effects/fire/fire.tscn";

	public static readonly StringName FIRE_FLAME_ANIM = "fire_flame";

	public static readonly StringName FIRE_DONE_ANIM = "fire_done";

	private AnimationPlayer _player = null;

	private StringName _next_anim = "";

	private float _switch_left = 0.0f;

	private float _left = 0.0f;

	/// <summary>
	/// 生成并开始播放；[param duration] &lt;= 0 时按动画长度（[param switch_seconds] 之后自动换 [param next_anim]）
	/// </summary>
	public static OneShotEffect spawn(Node parent, string scene_path, Vector2 at, StringName anim = default, float speed = 1.0f, float scale_factor = 1.0f, int z = 0, StringName next_anim = default, float switch_seconds = 0.0f, float duration = 0.0f)
	{
		if (parent == null)
		{
			return null;
		}
		/* 签名默认值是 `default`（空名），源版默认 `ALL_ANIMS`：空名按 ALL_ANIMS 补齐 */
		if (anim == "")
		{
			anim = SPLASH_ANIM;
		}
		Node scene = AssetRegistry.instantiate(scene_path);
		if (scene == null)
		{
			Log.Warn($"OneShotEffect：特效场景实例化失败（{scene_path}）");
			return null;
		}
		var effect = new OneShotEffect();
		effect.Name = "OneShotEffect";
		effect.Position = at;
		effect.ZIndex = z;
		effect.Scale = new Vector2(scale_factor, scale_factor);
		effect.AddChild(scene);
		parent.AddChild(effect);
		effect._play(anim, speed, next_anim, switch_seconds, duration);
		return effect;
	}

	/// <summary>
	/// 水花的快捷入口（[param scale_factor] 原版拖下水那朵是 1.3）
	/// </summary>
	public static OneShotEffect spawn_splash(Node parent, Vector2 at, int z = 0, float scale_factor = 1.0f)
	{
		return spawn(parent, SPLASH_SCENE, at, SPLASH_ANIM, 1.0f, scale_factor, z);
	}

	/// <summary>
	/// 火墙的一格：`flame` 循环到 [param switch_seconds] 后换 `done` 收尾（原版 50 / 100 tick）
	/// </summary>
	public static OneShotEffect spawn_fire(Node parent, Vector2 at, int z = 0, float switch_seconds = 0.5f, float total_seconds = 1.0f)
	{
		return spawn(parent, FIRE_SCENE, at, FIRE_FLAME_ANIM, 1.0f, 1.0f, z,
			FIRE_DONE_ANIM, switch_seconds, total_seconds);
	}

	public void _play(StringName anim, float speed, StringName next_anim, float switch_seconds, float duration)
	{
		/* 场景里可能有两个 `AnimationPlayer`（`AnimLib` 装全套动作表、`Anim_*` 装单独那条）：
		   先找**真的带这条动画**的那个，找不到才退回第一个 */
		_player = _find_player_with_anim(this, anim);
		if (_player == null)
		{
			_player = _find_player(this);
		}
		if (_player == null || _player.GetAnimationList().Length == 0)
		{
			Log.Warn("OneShotEffect：特效场景里没有 AnimationPlayer");
			QueueFree();
			return;
		}
		StringName anim_name = _pick_anim(anim);
		if (anim_name == "")
		{
			QueueFree();
			return;
		}
		_next_anim = next_anim != "" ? _pick_anim(next_anim) : "";
		_switch_left = switch_seconds;
		_player.Play(anim_name, -1.0f, Mathf.Max(speed, 0.001f));
		if (duration > 0.0f)
		{
			_left = duration;
		}
		else
		{
			Animation animation = _player.GetAnimation(anim_name);
			_left = animation != null ? (float)animation.Length / Mathf.Max(speed, 0.001f) : 0.5f;
		}
	}

	public override void _Process(double delta)
	{
		_left -= (float)delta;
		if (_next_anim != "" && _switch_left > 0.0f)
		{
			_switch_left -= (float)delta;
			if (_switch_left <= 0.0f)
			{
				if (_player != null && _player.HasAnimation(_next_anim))
				{
					_player.Play(_next_anim, -1.0f, 1.0f);
				}
				_next_anim = "";
			}
		}
		if (_left <= 0.0f)
		{
			QueueFree();
		}
	}

	/// <summary>
	/// 场景里可能没有目标动画（模组换皮）：退回第一条，保证特效至少出现一秒
	/// </summary>
	public StringName _pick_anim(StringName anim)
	{
		if (anim != "" && _player.HasAnimation(anim))
		{
			return anim;
		}
		string[] names = _player.GetAnimationList();
		return names.Length > 0 ? new StringName(names[0]) : "";
	}

	public static AnimationPlayer _find_player(Node root)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child is AnimationPlayer player)
			{
				return player;
			}
			AnimationPlayer nested = _find_player(child);
			if (nested != null)
			{
				return nested;
			}
		}
		return null;
	}

	/// <summary>
	/// 带指定动画的那个 `AnimationPlayer`（R2GA 场景里 `AnimLib` 排在前面，但只装 `ALL_ANIMS`）
	/// </summary>
	public static AnimationPlayer _find_player_with_anim(Node root, StringName anim)
	{
		if (anim == "")
		{
			return null;
		}
		foreach (Node child in root.GetChildren())
		{
			AnimationPlayer player = child as AnimationPlayer;
			if (player != null && player.HasAnimation(anim))
			{
				return player;
			}
			AnimationPlayer nested = _find_player_with_anim(child, anim);
			if (nested != null)
			{
				return nested;
			}
		}
		return null;
	}
}
