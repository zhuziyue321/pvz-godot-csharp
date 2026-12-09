using Godot;

namespace Pvz;

/// <summary>
/// 砸罐子无尽的奖励钱袋（原版 `COIN_AWARD_MONEY_BAG` / `COIN_AWARD_BAG_DIAMOND`）
///
/// 外观是 `moneybag_hi_res.png` 按 0.5 画（和关卡战利品钱袋同一张图）；本体不值钱
/// （原版 `GetCoinValue()` 对奖杯币返回 0），点开时先扇出 **5 枚金币**（金币袋）
/// 或 **1 颗钻石**（钻石袋），扇出的币再各自入账。
/// </summary>
public partial class AwardBagCoin : CoinBase
{
	public const string TEXTURE = "res://pak/images/moneybag_hi_res.png";

	/// <summary>
	/// 原版 `IMAGE_MONEYBAG` 的判定框（91×78）；高清图 0.5 后约 91×85，取 91×78 与钱袋一致
	/// </summary>
	public static readonly Vector2 FACE_SIZE = new Vector2(91.0f, 78.0f);

	/// <summary>
	/// 钻石钱袋（`COIN_AWARD_BAG_DIAMOND`）：扇 1 颗钻石；否则扇 5 枚金币
	/// </summary>
	public bool diamond = false;

	/// <summary>
	/// 点开那一拍（在飞向钱库之前发，参数是钱袋当前位置，屏幕坐标）
	/// </summary>
	[Signal]
	public delegate void opened_bagEventHandler(Vector2 at);

	public override int coin_value()
	{
		// 原版奖杯币本身不计钱，入账靠扇出来的小币
		return 0;
	}

	public override StringName coin_kind()
	{
		return diamond ? "diamond_bag" : "money_bag";
	}

	public override string coin_label()
	{
		return diamond ? "钻石钱袋" : "金币钱袋";
	}

	/// <summary>
	/// 原版 `GetDisappearTime()` 对奖杯币给 1500 tick = 15 秒
	/// </summary>
	public override float disappear_seconds()
	{
		return 15.0f;
	}

	public override void build_face()
	{
		make_face_texture(TEXTURE, FACE_SIZE);
		var face = GetNodeOrNull<Sprite2D>("Face");
		if (face != null)
		{
			// 高清图是 2 倍图，原版 `Draw()` 里统一 *0.5
			face.Scale = Vector2.One * 0.5f;
		}
	}

	public override void request_collect()
	{
		if (!is_picked())
		{
			EmitSignal(SignalName.opened_bag, Position);
		}
		play_sfx(PICK_SOUND);
		_start_collect();
	}
}
