using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Pvz;

/// <summary>
/// 离线烘焙的 reanim 数据（`.rbanim`）只读容器：P1 只定义格式并给烘焙 / 校验用，
/// 运行时渲染器在 P2 接入。
///
/// 为什么要有这一层：R2GA 产物是「每个动作一个 `.res`，每条轨道内嵌逐帧 Variant」，
/// 50 只僵尸同屏时每帧要过 70 个 AnimationPlayer 推轨道、写 2300 个 Sprite2D 属性，
/// 无头实测单只僵尸 0.6 ms、全屏 30 ms+。这里把同样的数据压平成 SoA 浮点数组，
/// 让渲染器（P2）按「段内 MultiMesh + 瞬时采样」直接写实例缓冲。
///
/// 文件布局（全部小端；字符串 = u16 字节长 + UTF-8）：
/// <code>
/// char[4] "RBAN" | u32 version | u16 trackCount | u16 animCount | u16 textureCount
/// u16 pageCount | u32 flags
/// pages:     u16 width, u16 height                         × pageCount
/// tracks:    str name                                      × trackCount（= 场景里 Sprite2D 的树序）
/// textures:  str sourcePath, u16 page, u16 x, u16 y, u16 w, u16 h  × textureCount
/// animations × animCount:
///   str name | f32 length | f32 step | f32 fps | u16 frameCount | u16 flags(bit0 has_modulate)
///   f32 posX[T*F], posY[T*F], rot[T*F], scaleX[T*F], scaleY[T*F], skew[T*F]
///   [has_modulate] f32 modR[T*F], modG[T*F], modB[T*F], modA[T*F]
///   u16 texIndex[T*F]                                  （0xFFFF = 无贴图）
///   visible 位图：每轨道 ceil(F/8) 字节，bit (f%8)      （T 条轨道依次排列）
/// </code>
/// 数组下标统一为 `track * frameCount + frame`（SoA 里每条属性一张表）。
/// 帧数据来自 `.res` 里等距排列的关键帧，运行时在相邻帧间做线性插值（与原版
/// `Reanimation::GetTransformAtTime` 的 FloatLerp 同口径）；visible / texture 是离散量，
/// 直接按帧下标取。
/// </summary>
public sealed class RbanimFile
{
	public const uint Version = 1;
	public const ushort NoTexture = 0xFFFF;
	public const int HeaderFlagsModulate = 1;

	/// <summary>一份图集页（图集尺寸是 2 的幂，见烘焙器）</summary>
	public readonly struct Page
	{
		public readonly int Width;
		public readonly int Height;

		public Page(int width, int height)
		{
			Width = width;
			Height = height;
		}
	}

	/// <summary>图集里的一张源贴图：源路径 + 所属页 + 图集内像素矩形（不含外扩 1px 边）</summary>
	public readonly struct TextureEntry
	{
		public readonly string SourcePath;
		public readonly int Page;
		public readonly int X;
		public readonly int Y;
		public readonly int Width;
		public readonly int Height;

		public TextureEntry(string source_path, int page, int x, int y, int width, int height)
		{
			SourcePath = source_path;
			Page = page;
			X = x;
			Y = y;
			Width = width;
			Height = height;
		}
	}

	/// <summary>一段动画的 SoA 帧数据</summary>
	public sealed class Animation
	{
		public string Name = "";
		public float Length;
		public float Step;
		public float Fps;
		public int FrameCount;
		public bool HasModulate;

		public float[] PosX = Array.Empty<float>();
		public float[] PosY = Array.Empty<float>();
		public float[] Rot = Array.Empty<float>();
		public float[] ScaleX = Array.Empty<float>();
		public float[] ScaleY = Array.Empty<float>();
		public float[] Skew = Array.Empty<float>();

		public float[] ModR = Array.Empty<float>();
		public float[] ModG = Array.Empty<float>();
		public float[] ModB = Array.Empty<float>();
		public float[] ModA = Array.Empty<float>();

		public ushort[] TexIndex = Array.Empty<ushort>();
		public byte[] VisibleBits = Array.Empty<byte>();

		/// <summary>某轨道某帧是否可见（visible 轨道是离散量）</summary>
		public bool IsVisible(int track, int frame)
		{
			int bytes_per_track = (FrameCount + 7) >> 3;
			int index = track * bytes_per_track + (frame >> 3);
			return (VisibleBits[index] & (1 << (frame & 7))) != 0;
		}

		/// <summary>某轨道某帧用的图集贴图序号（<see cref="NoTexture"/> = 不画）</summary>
		public ushort GetTextureIndex(int track, int frame)
		{
			return TexIndex[track * FrameCount + frame];
		}

		/// <summary>
		/// 离散帧号（visible / texture）：原版按当前动画帧取整，帧内不切换。
		/// 时间恰好在关键帧边界时加一点容差，避免浮点误差落到前一帧。
		/// </summary>
		public int DiscreteFrame(float time)
		{
			if (FrameCount <= 1 || Step <= 0.0f)
			{
				return 0;
			}
			int frame = (int)MathF.Floor(time / Step + 1e-4f);
			return Math.Clamp(frame, 0, FrameCount - 1);
		}

		/// <summary>连续帧坐标（已夹到 [0, FrameCount-1]），用于相邻帧线性插值</summary>
		public float FrameCoord(float time)
		{
			if (FrameCount <= 1 || Step <= 0.0f)
			{
				return 0.0f;
			}
			return Math.Clamp(time / Step, 0.0f, FrameCount - 1);
		}

		/// <summary>某轨道在 <paramref name="time"/> 的插值位置</summary>
		public Vector2 SamplePosition(int track, float time)
		{
			SamplePair(PosX, PosY, track, time, out float x, out float y);
			return new Vector2(x, y);
		}

		/// <summary>某轨道在 <paramref name="time"/> 的插值旋转（弧度）</summary>
		public float SampleRotation(int track, float time)
		{
			return SampleScalar(Rot, track, time);
		}

		/// <summary>某轨道在 <paramref name="time"/> 的插值缩放</summary>
		public Vector2 SampleScale(int track, float time)
		{
			SamplePair(ScaleX, ScaleY, track, time, out float x, out float y);
			return new Vector2(x, y);
		}

		/// <summary>某轨道在 <paramref name="time"/> 的插值倾斜</summary>
		public float SampleSkew(int track, float time)
		{
			return SampleScalar(Skew, track, time);
		}

		/// <summary>某轨道在 <paramref name="time"/> 的插值 self_modulate（无 modulate 动画返回白）</summary>
		public Color SampleModulate(int track, float time)
		{
			if (!HasModulate)
			{
				return new Color(1.0f, 1.0f, 1.0f, 1.0f);
			}
			float u = FrameCoord(time);
			int f0 = (int)MathF.Floor(u);
			int f1 = Math.Min(f0 + 1, FrameCount - 1);
			float w = u - f0;
			int i0 = track * FrameCount + f0;
			int i1 = track * FrameCount + f1;
			return new Color(
					ModR[i0] + (ModR[i1] - ModR[i0]) * w,
					ModG[i0] + (ModG[i1] - ModG[i0]) * w,
					ModB[i0] + (ModB[i1] - ModB[i0]) * w,
					ModA[i0] + (ModA[i1] - ModA[i0]) * w);
		}

		/// <summary>某轨道在 <paramref name="time"/> 是否可见（取离散帧）</summary>
		public bool SampleVisible(int track, float time)
		{
			return IsVisible(track, DiscreteFrame(time));
		}

		/// <summary>某轨道在 <paramref name="time"/> 的图集贴图序号（取离散帧）</summary>
		public ushort SampleTextureIndex(int track, float time)
		{
			return GetTextureIndex(track, DiscreteFrame(time));
		}

		private void SamplePair(float[] xs, float[] ys, int track, float time, out float x, out float y)
		{
			float u = FrameCoord(time);
			int f0 = (int)MathF.Floor(u);
			int f1 = Math.Min(f0 + 1, FrameCount - 1);
			float w = u - f0;
			int i0 = track * FrameCount + f0;
			int i1 = track * FrameCount + f1;
			x = xs[i0] + (xs[i1] - xs[i0]) * w;
			y = ys[i0] + (ys[i1] - ys[i0]) * w;
		}

		private float SampleScalar(float[] values, int track, float time)
		{
			float u = FrameCoord(time);
			int f0 = (int)MathF.Floor(u);
			int f1 = Math.Min(f0 + 1, FrameCount - 1);
			float w = u - f0;
			int i0 = track * FrameCount + f0;
			int i1 = track * FrameCount + f1;
			return values[i0] + (values[i1] - values[i0]) * w;
		}
	}

	/// <summary>图集页列表</summary>
	public List<Page> Pages { get; } = new List<Page>();

	/// <summary>轨道名（下标 = 场景 Sprite2D 树序）</summary>
	public List<string> TrackNames { get; } = new List<string>();

	/// <summary>本 reanim 用到的源贴图表</summary>
	public List<TextureEntry> Textures { get; } = new List<TextureEntry>();

	/// <summary>全部动画（按名字查）</summary>
	public List<Animation> Animations { get; } = new List<Animation>();

	private readonly Dictionary<string, Animation> _by_name = new Dictionary<string, Animation>(StringComparer.Ordinal);

	/// <summary>按名字取动画；没有返回 null</summary>
	public Animation FindAnimation(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return null;
		}
		return _by_name.TryGetValue(name, out Animation animation) ? animation : null;
	}

	/// <summary>读取一份 `.rbanim` 字节</summary>
	public static RbanimFile Parse(byte[] data)
	{
		if (data == null || data.Length < 16)
		{
			throw new InvalidDataException("rbanim 数据为空或过短");
		}
		using var stream = new MemoryStream(data, false);
		using var reader = new BinaryReader(stream, Encoding.UTF8);
		byte[] magic = reader.ReadBytes(4);
		if (magic.Length != 4 || magic[0] != (byte)'R' || magic[1] != (byte)'B' || magic[2] != (byte)'A' || magic[3] != (byte)'N')
		{
			throw new InvalidDataException("rbanim 魔数不是 RBAN");
		}
		uint version = reader.ReadUInt32();
		if (version != Version)
		{
			throw new InvalidDataException($"rbanim 版本不支持：{version}（期望 {Version}）");
		}
		var file = new RbanimFile();
		int track_count = reader.ReadUInt16();
		int anim_count = reader.ReadUInt16();
		int texture_count = reader.ReadUInt16();
		int page_count = reader.ReadUInt16();
		reader.ReadUInt32(); // 文件级 flags（保留）

		for (int i = 0; i < page_count; i++)
		{
			int width = reader.ReadUInt16();
			int height = reader.ReadUInt16();
			file.Pages.Add(new Page(width, height));
		}
		for (int i = 0; i < track_count; i++)
		{
			file.TrackNames.Add(ReadString(reader));
			reader.ReadUInt16(); // 轨道 flags（保留）
		}
		for (int i = 0; i < texture_count; i++)
		{
			string source_path = ReadString(reader);
			int page = reader.ReadUInt16();
			int x = reader.ReadUInt16();
			int y = reader.ReadUInt16();
			int width = reader.ReadUInt16();
			int height = reader.ReadUInt16();
			file.Textures.Add(new TextureEntry(source_path, page, x, y, width, height));
		}
		for (int a = 0; a < anim_count; a++)
		{
			var anim = new Animation();
			anim.Name = ReadString(reader);
			anim.Length = reader.ReadSingle();
			anim.Step = reader.ReadSingle();
			anim.Fps = reader.ReadSingle();
			int frame_count = reader.ReadUInt16();
			int flags = reader.ReadUInt16();
			anim.FrameCount = frame_count;
			anim.HasModulate = (flags & HeaderFlagsModulate) != 0;

			int cells = track_count * frame_count;
			anim.PosX = ReadFloatArray(reader, cells);
			anim.PosY = ReadFloatArray(reader, cells);
			anim.Rot = ReadFloatArray(reader, cells);
			anim.ScaleX = ReadFloatArray(reader, cells);
			anim.ScaleY = ReadFloatArray(reader, cells);
			anim.Skew = ReadFloatArray(reader, cells);
			if (anim.HasModulate)
			{
				anim.ModR = ReadFloatArray(reader, cells);
				anim.ModG = ReadFloatArray(reader, cells);
				anim.ModB = ReadFloatArray(reader, cells);
				anim.ModA = ReadFloatArray(reader, cells);
			}
			anim.TexIndex = new ushort[cells];
			for (int i = 0; i < cells; i++)
			{
				anim.TexIndex[i] = reader.ReadUInt16();
			}
			int visible_bytes = track_count * ((frame_count + 7) >> 3);
			anim.VisibleBits = reader.ReadBytes(visible_bytes);
			if (anim.VisibleBits.Length != visible_bytes)
			{
				throw new InvalidDataException($"rbanim {anim.Name} 可见位图截断");
			}
			file.Animations.Add(anim);
			file._by_name[anim.Name] = anim;
		}
		return file;
	}

	/// <summary>从磁盘 / 资源路径读 `.rbanim`（后续运行时从这里接）</summary>
	public static RbanimFile Load(string path)
	{
		Godot.FileAccess file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
		if (file == null)
		{
			throw new FileNotFoundException($"读不到 rbanim 文件：{path}");
		}
		byte[] data = file.GetBuffer((long)file.GetLength());
		if (data == null || data.Length == 0)
		{
			throw new InvalidDataException($"rbanim 文件为空：{path}");
		}
		return Parse(data);
	}

	private static string ReadString(BinaryReader reader)
	{
		int length = reader.ReadUInt16();
		byte[] bytes = reader.ReadBytes(length);
		if (bytes.Length != length)
		{
			throw new InvalidDataException("rbanim 字符串截断");
		}
		return Encoding.UTF8.GetString(bytes);
	}

	private static float[] ReadFloatArray(BinaryReader reader, int count)
	{
		var result = new float[count];
		for (int i = 0; i < count; i++)
		{
			result[i] = reader.ReadSingle();
		}
		return result;
	}
}