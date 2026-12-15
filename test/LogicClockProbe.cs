using Godot;

namespace Pvz;

/// <summary>
/// 逻辑 / 动画解耦探针：**不带任何播放器**建一个 `Entity` + 状态机，验证一次性状态照样按时结束
///
/// 用法（由 `test/logic_clock_probe.ps1` 起）：
///   godot --headless --path . test/logic_clock_probe.tscn
///
/// 验证点：
///   · 没有 animator 时 `AnimationStateMachine.play()` 返回 true（状态真的切过去了）；
///   · 一次性状态按登记时长走完，发 `state_finished` 并自动回退到 fallback；
///   · `Entity.play_animation()` / `clip_seconds()` 在无播放器时不阻塞逻辑（返回 true / -1）。
/// 这三点成立，说明「状态机 / 实体这一层」已经不靠画面推进；组件层用自己的计时器。
/// </summary>
public partial class LogicClockProbe : Node
{
	/// <summary>
	/// 一次性状态登记的时长（秒）：探针用它避免依赖动画资源
	/// </summary>
	private const float ONE_SHOT_SECONDS = 0.2f;

	private Entity _host;
	private AnimationStateMachine _sm;
	private double _elapsed;
	private int _stage;
	private bool _ok = true;
	private int _finished_count;
	private StringName _finished_state = "";

	public override void _Ready()
	{
		// 裸 Entity：**没有 Animator**，模拟无渲染 / 无头环境
		_host = new Entity { Name = "ProbeHost" };
		AddChild(_host);
		_sm = new AnimationStateMachine { Name = "ProbeAnimState" };
		_host.AddChild(_sm);
		_sm.setup(_host);
		_sm.state_finished += _on_state_finished;
		_sm.register("one", "idle", false, 1.0f, "back", false, null, ONE_SHOT_SECONDS);
		_sm.register("back", "idle", true);

		bool played = _sm.play("one");
		Log.Info($"probe: play_one={played} state={_sm.get_current_state()} clip={_host.clip_seconds("idle")}");
		if (!played)
		{
			_fail("play rejected without animator");
		}
		if (_sm.get_current_state() != "one")
		{
			_fail($"state not switched: {_sm.get_current_state()}");
		}
		if (!_host.play_animation("idle", true))
		{
			_fail("play_animation rejected without animator");
		}
		// 直连播放会 mark_external，把状态机清空；这里重新播一次性状态继续测时钟
		_sm.play("one", false, true);
	}

	public override void _Process(double delta)
	{
		_elapsed += delta;
		if (_stage == 0 && _elapsed >= ONE_SHOT_SECONDS + 0.1)
		{
			_stage = 1;
			_check_finished_once();
		}
		if (_elapsed < 1.0)
		{
			return;
		}
		Log.Info($"probe: finished={_finished_state} count={_finished_count} state={_sm.get_current_state()}");
		if (_finished_count != 1)
		{
			_fail($"state_finished count={_finished_count} (want 1)");
		}
		if (_finished_state != "one")
		{
			_fail($"state_finished name={_finished_state} (want one)");
		}
		if (_sm.get_current_state() != "back")
		{
			_fail($"fallback not applied: {_sm.get_current_state()} (want back)");
		}
		Log.Info(_ok ? "probe: logic clock ok" : "probe: logic clock broken");
		GetTree().Quit(_ok ? 0 : 1);
	}

	private void _on_state_finished(StringName finished_state)
	{
		_finished_count += 1;
		_finished_state = finished_state;
	}

	private void _check_finished_once()
	{
		Log.Info($"probe: at {_elapsed:F2}s finished={_finished_state} count={_finished_count} state={_sm.get_current_state()}");
	}

	private void _fail(string reason)
	{
		_ok = false;
		Log.Error($"probe: {reason}");
	}
}
