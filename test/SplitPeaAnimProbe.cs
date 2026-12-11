using Godot;

namespace Pvz;

/// 双向射手分层动画探针：确认战斗里走的是「身体 + 前脑 + 后脑」三层，而不是退回单场景。
///
/// 背景：`SplitPea` 没有 `full_idle`，退成单场景播 `idle` 时只画茎叶 —— 前后两个头都不见了。
/// R2GA 产物把 `Anim_idle` / `Anim_splitpea_idle` 这类「没贴图的 anim_* 占位节点」剪掉之后，
/// `setup_layered()` 曾经因为找不到挂点静默回退，于是战斗里的双向射手整株没头。
///
/// Usage: powershell -ExecutionPolicy Bypass -File test/split_pea_anim_probe.ps1
/// Expect:
///   probe: layered=True
///   probe: visible body=True front=True back=True
///   probe: anchor moves=True
///   probe: split pea layered ok
public partial class SplitPeaAnimProbe : Node2D
{
	private int _frames = 0;

	private PlantAnimator _anim = null;

	private float _min_offset = 0.0f;

	private float _max_offset = 0.0f;

	private float _head_back_gap = 0.0f;

	public override void _Ready()
	{
		var def = PlantRegistry.find(ModLoader.Instance.registries, "pvz:split_pea");
		if (def == null)
		{
			Log.Error("probe: 找不到 pvz:split_pea");
			GetTree().Quit(1);
			return;
		}
		_anim = new PlantAnimator();
		_anim.Name = "ProbeSplitPea";
		AddChild(_anim);
		if (!_anim.setup_layered(def))
		{
			Log.Error("probe: setup_layered 失败");
			GetTree().Quit(1);
			return;
		}
		Log.Info($"probe: layered={_anim.is_layered()}");
		_anim.play_idle();
	}

	public override void _Process(double delta)
	{
		_frames += 1;
		var head = _anim.GetNodeOrNull<ReanimAnimator>("HeadLayer");
		var back = _anim.GetNodeOrNull<ReanimAnimator>("BackHeadLayer");
		var body = _anim.GetNodeOrNull<ReanimAnimator>("BodyLayer");
		if (head != null)
		{
			float offset = head.Position.X;
			_min_offset = Mathf.Min(_min_offset, offset);
			_max_offset = Mathf.Max(_max_offset, offset);
			if (back != null)
			{
				_head_back_gap = Mathf.Max(_head_back_gap, (back.Position - head.Position).Length());
			}
		}
		// 一整圈待机（25 帧 × 12 fps，乘上待机倍率大约 1.4 s）
		if (_frames < 90)
		{
			return;
		}
		bool body_shown = body != null && body.get_sprite("Stalk_top") != null
				&& body.get_sprite("Stalk_top").Visible;
		bool front_shown = head != null && head.get_sprite("Anim_face") != null
				&& head.get_sprite("Anim_face").Visible;
		bool back_shown = back != null && back.get_sprite("SplitPea_head") != null
				&& back.get_sprite("SplitPea_head").Visible;
		// 原版 `anim_idle` 的 x 在 37.6~47.4 之间（位移 0~9.8 px），茎中点代回去应该也到这个量级
		bool moves = _max_offset - _min_offset > 6.0f;
		bool together = _head_back_gap < 0.01f;
		Log.Info($"probe: visible body={body_shown} front={front_shown} back={back_shown}");
		Log.Info($"probe: anchor moves={moves} [{_min_offset:0.##},{_max_offset:0.##}] gap={_head_back_gap:0.###}");
		if (_anim.is_layered() && body_shown && front_shown && back_shown && moves && together)
		{
			Log.Info("probe: split pea layered ok");
			GetTree().Quit(0);
			return;
		}
		Log.Error("probe: split pea layered FAILED");
		GetTree().Quit(1);
	}
}
