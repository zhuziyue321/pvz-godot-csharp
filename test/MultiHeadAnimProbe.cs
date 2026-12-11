using Godot;

namespace Pvz;

/// 三头 / 挂点被剪枝的分层动画探针：双向射手、三重射手、机枪射手在战斗里是不是真的分层、
/// 每个头都亮着、头跟着茎摆。
///
/// 背景：R2GA 的二进制重烘（`tools/rebake_prune.py`）会把「没有贴图的 `Anim_*` 占位节点」
/// 当死节点剪掉，连动画轨道一起删 —— `Anim_idle` / `Anim_head1..3` / `Anim_stem` 全在这类里。
/// `PlantAnimator` 以前按这些节点判挂点，取不到就静默退回单场景，而这三株的 reanim 都没有
/// `full_idle`，退回去就只剩茎叶、头全不画。
///
/// Usage: powershell -ExecutionPolicy Bypass -File test/multi_head_anim_probe.ps1
/// Expect（每株一行）:
///   probe: pvz:threepeater layered=True heads=3 visible=True moves=True follows=True
///   probe: multi head layered ok
public partial class MultiHeadAnimProbe : Node2D
{
	private sealed class Case
	{
		public string id;
		public string[] layers;
		public string[] faces;
		public string[] stems;
	}

	private static readonly Case[] CASES =
	{
		new Case
		{
			id = "pvz:split_pea",
			layers = new[] { "HeadLayer", "BackHeadLayer" },
			faces = new[] { "Anim_face", "SplitPea_head" },
			stems = new string[] { },
		},
		new Case
		{
			id = "pvz:threepeater",
			layers = new[] { "HeadLayer1", "HeadLayer2", "HeadLayer3" },
			faces = new[] { "Anim_face1", "Anim_face2", "Anim_face3" },
			stems = new[] { "ThreePeater_stem1", "ThreePeater_stem2", "ThreePeater_stem3" },
		},
		new Case
		{
			id = "pvz:gatling_pea",
			layers = new[] { "HeadLayer" },
			faces = new[] { "Anim_face" },
			stems = new string[] { },
		},
	};

	private int _case_index = -1;

	private int _frames = 0;

	private bool _failed = false;

	private PlantAnimator _anim = null;

	private Case _case = null;

	private float[] _min_x = new float[] { };

	private float[] _max_x = new float[] { };

	private float[] _min_y = new float[] { };

	private float[] _max_y = new float[] { };

	private Vector2[] _stem_start = new Vector2[] { };

	private Vector2[] _stem_reach = new Vector2[] { };

	/// <summary>
	/// 茎摆得最远那一拍上，头相对自身起点走了多少（和茎同一帧比才谈得上「跟」
	/// </summary>
	private Vector2[] _head_at_stem_reach = new Vector2[] { };

	private Vector2[] _head_start = new Vector2[] { };

	/// <summary>
	/// 射击窗口采样：0 = 待机段，1 = 射击段
	/// </summary>
	private int _phase = 0;

	private float _phase_time = 0.0f;

	private string[] _shoot_early = new string[] { };

	private string[] _shoot_late = new string[] { };

	public override void _Ready()
	{
		_next_case();
	}

	private void _next_case()
	{
		_case_index += 1;
		if (_case_index >= CASES.Length)
		{
			if (_failed)
			{
				Log.Error("probe: multi head layered FAILED");
				GetTree().Quit(1);
				return;
			}
			Log.Info("probe: multi head layered ok");
			GetTree().Quit(0);
			return;
		}
		_case = CASES[_case_index];
		var def = PlantRegistry.find(ModLoader.Instance.registries, _case.id);
		if (def == null)
		{
			Log.Error($"probe: 找不到 {_case.id}");
			_failed = true;
			_next_case();
			return;
		}
		_anim = new PlantAnimator();
		_anim.Name = "Probe_" + _case.id.Replace(":", "_");
		AddChild(_anim);
		if (!_anim.setup_layered(def))
		{
			Log.Error($"probe: {_case.id} setup_layered 失败");
			_failed = true;
			_anim.QueueFree();
			_anim = null;
			_next_case();
			return;
		}
		_frames = 0;
		int count = _case.layers.Length;
		_min_x = new float[count];
		_max_x = new float[count];
		_min_y = new float[count];
		_max_y = new float[count];
		_stem_start = new Vector2[count];
		_stem_reach = new Vector2[count];
		_head_at_stem_reach = new Vector2[count];
		_head_start = new Vector2[count];
		var body = _anim.GetNodeOrNull<ReanimAnimator>("BodyLayer");
		for (int index = 0; index < count; index++)
		{
			var layer = _anim.GetNodeOrNull<ReanimAnimator>(_case.layers[index]);
			Vector2 start = layer != null ? layer.Position : Vector2.Zero;
			_head_start[index] = start;
			_min_x[index] = start.X;
			_max_x[index] = start.X;
			_min_y[index] = start.Y;
			_max_y[index] = start.Y;
			Sprite2D stem = _case.stems.Length > index && body != null ? body.get_sprite(_case.stems[index]) : null;
			_stem_start[index] = stem != null ? stem.Position : Vector2.Zero;
		}
		_anim.play_idle();
	}

	public override void _Process(double delta)
	{
		if (_anim == null || _case == null)
		{
			return;
		}
		_phase_time += (float)delta;
		if (_phase == 1)
		{
			_sample_shoot();
			return;
		}
		_frames += 1;
		var body = _anim.GetNodeOrNull<ReanimAnimator>("BodyLayer");
		for (int index = 0; index < _case.layers.Length; index++)
		{
			var layer = _anim.GetNodeOrNull<ReanimAnimator>(_case.layers[index]);
			if (layer == null)
			{
				continue;
			}
			Vector2 pos = layer.Position;
			_min_x[index] = Mathf.Min(_min_x[index], pos.X);
			_max_x[index] = Mathf.Max(_max_x[index], pos.X);
			_min_y[index] = Mathf.Min(_min_y[index], pos.Y);
			_max_y[index] = Mathf.Max(_max_y[index], pos.Y);
			if (_case.stems.Length > index && body != null)
			{
				Sprite2D stem = body.get_sprite(_case.stems[index]);
				if (stem != null)
				{
					Vector2 reach = stem.Position - _stem_start[index];
					if (reach.Length() > _stem_reach[index].Length())
					{
						_stem_reach[index] = reach;
						_head_at_stem_reach[index] = pos - _head_start[index];
					}
				}
			}
		}
		// 一整圈待机 ≈ 25 帧 / 12 fps × 待机倍率，90 帧足够走完并盖住一头
		if (_frames < 90)
		{
			return;
		}
		_judge();
	}

	private void _judge()
	{
		bool layered = _anim.is_layered();
		bool all_visible = true;
		bool all_moves = true;
		bool all_follows = true;
		for (int index = 0; index < _case.layers.Length; index++)
		{
			var layer = _anim.GetNodeOrNull<ReanimAnimator>(_case.layers[index]);
			Sprite2D face = layer != null ? layer.get_sprite(_case.faces[index]) : null;
			bool visible = face != null && face.Visible;
			float span_x = _max_x[index] - _min_x[index];
			float span_y = _max_y[index] - _min_y[index];
			float span = Mathf.Sqrt(span_x * span_x + span_y * span_y);
			// 原版 `anim_idle` 的摆动是 0~9.8 px，茎顶替身也该有几像素
			bool moves = span > 1.5f;
			bool follows = true;
			if (_case.stems.Length > index)
			{
				// 头是「茎上那颗固定点」：茎摆得最远那一拍，头也得朝同一方向走、量级 0.15~1.6 倍
				Vector2 head_delta = _head_at_stem_reach[index];
				Vector2 stem_delta = _stem_reach[index];
				float head_len = head_delta.Length();
				float stem_len = stem_delta.Length();
				follows = stem_len > 1.0f && head_len > 0.5f
						&& head_delta.Normalized().Dot(stem_delta.Normalized()) > 0.7f
						&& head_len > stem_len * 0.15f && head_len < stem_len * 1.6f;
				if (!follows)
				{
					Log.Warn($"probe: {_case.id} 头 {index + 1} 没跟茎走（head={head_delta} stem={stem_delta}）");
				}
			}
			if (!visible)
			{
				all_visible = false;
				Log.Warn($"probe: {_case.id} {_case.layers[index]} 的头没亮（{_case.faces[index]} 不可见）");
			}
			if (!moves)
			{
				all_moves = false;
				Log.Warn($"probe: {_case.id} {_case.layers[index]} 不摆（span={span:0.##}）");
			}
			if (!follows)
			{
				all_follows = false;
			}
		}
		Log.Info($"probe: {_case.id} layered={layered} heads={_case.layers.Length} "
				+ $"visible={all_visible} moves={all_moves} follows={all_follows}");
		if (!layered || !all_visible || !all_moves || !all_follows)
		{
			_failed = true;
		}
		if (_case.id == "pvz:threepeater")
		{
			// 射击窗口：三线射手原版只让「这一行能有僵尸」的头起手，且 `mShootingCounter = 35`
			// 到点就切回 `head_idle`（不是等 0.65 秒的射击动画播完）
			_phase = 1;
			_phase_time = 0.0f;
			_shoot_early = new string[_case.layers.Length];
			_shoot_late = new string[_case.layers.Length];
			_anim.set_shoot_heads(true, true, false);
			_anim.play_role(PlantDef.ROLE_SHOOT, false, 20.0f / PlantAnimator.REANIM_FPS, PlantAnimator.MULTI_SHOOT_BLEND_SECONDS);
			return;
		}
		_finish_case();
	}

	/// <summary>
	/// 射击段：0.15 秒（窗口内）与 0.5 秒（窗口后）各记一次三个头在播哪条动画
	/// </summary>
	private void _sample_shoot()
	{
		if (_phase_time >= 0.15f && _shoot_early.Length > 0 && _shoot_early[0] == null)
		{
			_capture_shoot(_shoot_early);
		}
		if (_phase_time < 0.5f)
		{
			return;
		}
		_capture_shoot(_shoot_late);
		bool ok = true;
		for (int index = 0; index < _case.layers.Length; index++)
		{
			string idle = $"ThreePeater_head_idle{index + 1}";
			string shooting = $"ThreePeater_shooting{index + 1}";
			// 头 3 这一拍被屏蔽（传 above = false），应该继续 loop 待机
			string want_early = index < 2 ? shooting : idle;
			if (_shoot_early[index] != want_early)
			{
				ok = false;
				Log.Warn($"probe: 三重射手射击 0.15s 时头 {index + 1} 播的是 {_shoot_early[index]}，应为 {want_early}");
			}
			if (_shoot_late[index] != idle)
			{
				ok = false;
				Log.Warn($"probe: 三重射手射击 0.5s 时头 {index + 1} 还停在 {_shoot_late[index]}，应已回 {idle}");
			}
		}
		Log.Info($"probe: pvz:threepeater shoot window={ok} early=[{string.Join(",", _shoot_early)}] "
				+ $"late=[{string.Join(",", _shoot_late)}]");
		if (!ok)
		{
			_failed = true;
		}
		_finish_case();
	}

	private void _capture_shoot(string[] into)
	{
		for (int index = 0; index < _case.layers.Length; index++)
		{
			var layer = _anim.GetNodeOrNull<ReanimAnimator>(_case.layers[index]);
			into[index] = layer != null ? layer.get_current_animation().ToString() : "missing";
		}
	}

	private void _finish_case()
	{
		_phase = 0;
		_phase_time = 0.0f;
		_anim.QueueFree();
		_anim = null;
		_case = null;
		_next_case();
	}
}
