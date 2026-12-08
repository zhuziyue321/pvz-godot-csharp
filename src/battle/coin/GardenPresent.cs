using Godot;

namespace Pvz;

/// <summary>
/// 僵尸掉的花园礼盒（原版 `COIN_PRESENT_PLANT` / `COIN_CHOCOLATE`）。
///
/// 外观就是 `IMAGE_PRESENT`；巧克力礼盒再叠一张 `chocolate.png`。点开后跟钱一样飞进钱袋，
/// 但 `scored` 里不记钱，由宿主按 [member content] 把「一盆随机植物」或「一份巧克力」送进花园。
///
/// 原版这两支的消失时间都走 `GetDisappearTime()` 的 1500 tick（15 秒）分支。
/// </summary>
public partial class GardenPresent : CoinBase
{
	public const string PRESENT_TEXTURE = "res://pak/images/Present.png";

	public const string CHOCOLATE_TEXTURE = "res://pak/images/chocolate.png";

	/// <summary>`plant`（随机盆栽）/ `chocolate`（巧克力）</summary>
	public string content = "plant";

	public override int coin_value()
	{
		return 0;
	}

	public override StringName coin_kind()
	{
		return content == "chocolate" ? "present_chocolate" : "present_plant";
	}

	public override string coin_label()
	{
		return content == "chocolate" ? "巧克力礼盒" : "盆栽礼盒";
	}

	public override float disappear_seconds()
	{
		return 15.0f;
	}

	public override void build_face()
	{
		var texture = AssetRegistry.get_texture(PRESENT_TEXTURE);
		var size = texture != null ? texture.GetSize() : new Vector2(60.0f, 60.0f);
		make_face_texture(PRESENT_TEXTURE, size);
		if (content != "chocolate")
		{
			return;
		}
		var chocolate = AssetRegistry.get_texture(CHOCOLATE_TEXTURE);
		if (chocolate == null)
		{
			return;
		}
		var icon = new Sprite2D
		{
			Name = "Chocolate",
			Texture = chocolate,
			Position = new Vector2(0.0f, -6.0f),
			Scale = new Vector2(0.55f, 0.55f),
		};
		AddChild(icon);
	}
}
