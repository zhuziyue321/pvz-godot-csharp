shader_type canvas_item;
render_mode blend_mix;

// 泳池水面：原版 `PoolEffect::PoolEffectDraw()` / `UpdateWaterEffect()` 的逐像素移植。
//
// 原版按 15x5 顶点网格画三层（只有内部顶点偏移，边缘顶点钉死、顶点间线性插值），
// 这里把网格连续化到像素（`../Dream` 的 `main_game_pool.gdshader` 同款做法）：
//   层 0：TEXTURE（水面底色 `pool_base*.png`）—— 偏移组 [0]；
//   层 1：`shading_tex`（明暗层 `pool_shading*.png`，蒙版已烘进 alpha）—— 偏移组 [1]，普通 alpha 混合；
//   层 2：焦散亮纹 —— `caustic_tex`（`pool_caustic_effect.jpg`，256x256 灰度）按两条不同速度的
//         时间轴滚动采样取均值，按原版阈值折成 alpha，再乘逐区域顶点色
//         （白天左半 0xC0 / 右半 0x80、雾夜 0x30、边缘 0x20）。
//
// 时间：原版 `mPoolCounter` 每逻辑帧 +1（`SexyAppBase` 的 `mFrameTime = 10` → **100 tick/秒**），
// 相位 = counter * 2π。这里用 `pool_ticks` 收同一口径的计数（`BattleMap` 每帧按 100 tick/秒推进），
// 所以暂停 / 判负过场会跟着停表；缺省 0 就是静帧。
//
// 焦散层不是底色那块矩形：原版第三层自成 (45,288) 起、704x150 的网格，内容还先算在 128x64 的
// 缓冲上再拉伸 —— 横向 / 纵向都按 2 texel 取一格（横向铺满 256，纵向只用源图上半 128），
// 第二路采样再纵向镜像。采样密度、方向、边界都得单独还原。

uniform sampler2D shading_tex : source_color, filter_linear;
uniform sampler2D caustic_tex : filter_linear, repeat_enable;
// 1 = 浓雾（夜晚）关：只影响焦散层的强度，底色 / 明暗层已经是 night 版贴图
uniform float is_night : hint_range(0.0, 1.0) = 0.0;
// 原版 `mPoolCounter`：逻辑帧（100 tick/秒），由 BattleMap 每帧写
uniform float pool_ticks = 0.0;

// 底色 / 明暗层的网格：720x159 分 15x5 格
const float CELL_X = 1.0 / 15.0;
const float CELL_Y = 1.0 / 5.0;
const vec2 POOL_SIZE = vec2(720.0, 159.0);
// 焦散层自己的网格：720x159 里内缩 (10,9) 的 704x150（PoolEffect.cpp 的 175-176 行）
const vec2 CAUSTIC_INSET = vec2(10.0, 9.0);
const vec2 CAUSTIC_SIZE = vec2(704.0, 150.0);
const vec2 CAUSTIC_CELL = vec2(704.0 / 15.0, 150.0 / 5.0);
// 相位 / 焦散滚动都在这帧数上回到原位（各周期的最小公倍数），长时间挂机也不掉精度
const float WRAP_TICKS = 5068800.0;

// 焦散层的采样（原版 `UpdateWaterEffect()` 的 128x64 缓冲 + 两条时间轴）
float caustic_alpha(vec2 theLocal, vec2 theOffset, float theCounter) {
	// 网格坐标（0~1 是焦散自己的 704x150）→ 缓冲坐标：横向 2 texel 一格铺满 256，
	// 纵向 2 texel 一格但只走到源图 128，所以纵向还要再折一半
	vec2 mesh = vec2(theLocal.x / CAUSTIC_SIZE.x + theOffset.x,
		(theLocal.y / CAUSTIC_SIZE.y + theOffset.y) * 0.5);
	// 单位 = 逻辑帧 / 256 像素（原版 timePool0/6、/10、/8 折成 texel）
	vec2 scroll1 = vec2(-theCounter / (6.0 * 256.0), theCounter / (8.0 * 256.0));
	vec2 scroll0 = vec2(theCounter / (10.0 * 256.0), 0.0);
	// 第二路是纵向镜像（原版 timeV1 = (256 - y) << 17）
	float a1 = texture(caustic_tex, vec2(mesh.x, -mesh.y) + scroll1).r;
	float a0 = texture(caustic_tex, mesh + scroll0).r;
	return (a0 + a1) * 0.5 * 255.0;
}

void fragment() {
	// 原版顶点相位 xPhase = x * 3 * 2π / 15（x = 0..15）→ 连续形式 uv * 6π
	float x_phase = UV.x * 6.0 * PI;
	float y_phase = UV.y * 6.0 * PI;
	float counter = mod(pool_ticks, WRAP_TICKS);
	float phase = counter * TAU;
	float w1 = phase / 800.0;
	float w2 = phase / 150.0;
	float w3 = phase / 900.0;
	float w4 = phase / 800.0;
	float w5 = phase / 110.0;

	// 边缘钉死系数：原版只有内部顶点有偏移（PoolEffect.cpp 的 130/148 分支）
	float pin_x = clamp(min(UV.x, 1.0 - UV.x) / CELL_X, 0.0, 1.0);
	float pin_y = clamp(min(UV.y, 1.0 - UV.y) / CELL_Y, 0.0, 1.0);
	float pin = pin_x * pin_y;

	// 偏移组 [0]：底图层
	vec2 off0 = vec2(
		sin(y_phase + w2) * 0.002 + sin(y_phase + w1) * 0.005,
		sin(x_phase + w5) * 0.01 + sin(x_phase + w3) * 0.015 + sin(x_phase + w4) * 0.005) * pin;
	// 偏移组 [1]：明暗层（相位压到 0.2，摆动更慢更大）
	vec2 off1 = vec2(
		sin(y_phase * 0.2 + w2) * 0.015 + sin(y_phase * 0.2 + w1) * 0.012,
		sin(x_phase * 0.2 + w5) * 0.005 + sin(x_phase * 0.2 + w3) * 0.015 + sin(x_phase * 0.2 + w4) * 0.02) * pin;
	// 偏移组 [2]：焦散层（额外的高频抖动）
	vec2 off2 = vec2(
		sin(y_phase + w1 * 1.5) * 0.004 + sin(y_phase + w2 * 1.5) * 0.005,
		sin(x_phase * 4.0 + w5 * 2.5) * 0.005 + sin(x_phase * 2.0 + w3 * 2.5) * 0.04 + sin(x_phase * 3.0 + w4 * 2.5) * 0.02) * pin;

	vec4 base_c = texture(TEXTURE, UV + off0);

	// 明暗层：普通 alpha 混合（原版 DrawTrianglesTex 的默认混合）
	vec4 sh = texture(shading_tex, UV + off1);

	// 焦散：原版这一层从 (45,288) 起、704x150，矩形外没有亮纹
	vec2 local = UV * POOL_SIZE - CAUSTIC_INSET;
	float inside = step(0.0, local.x) * step(local.x, CAUSTIC_SIZE.x)
		* step(0.0, local.y) * step(local.y, CAUSTIC_SIZE.y);
	float a = caustic_alpha(local, off2, counter);

	// 原版阈值折 alpha：>=160 倒 V、[128,160) 线性上升到 127、其余 0，最后再 /3
	float al;
	if (a >= 160.0) {
		al = 255.0 - 2.0 * (a - 160.0);
	} else if (a >= 128.0) {
		al = 5.0 * (a - 128.0);
	} else {
		al = 0.0;
	}
	al /= 3.0 * 255.0;

	// 逐区域顶点色（原版按顶点取色）：边缘 0x20，浓雾 0x30，白天左半 0xC0 / 右半 0x80。
	// 左右两档在 x=7 → x=8 之间跨一格线性过渡（原版是顶点插值，不是硬切）；
	// 只有顶行钉到 0x20，底行按内部色。
	float band = clamp(local.x / CAUSTIC_CELL.x - 7.0, 0.0, 1.0);
	float day_region = mix(0.753, 0.502, band);
	float interior = mix(day_region, 0.188, is_night);
	float color_mask = clamp(min(local.x, CAUSTIC_SIZE.x - local.x) / CAUSTIC_CELL.x, 0.0, 1.0)
		* clamp(local.y / CAUSTIC_CELL.y, 0.0, 1.0);
	al *= mix(0.125, interior, color_mask) * inside;

	// 合成：底色 ← 明暗层（over） ← 白色焦散（over）
	vec3 rgb = mix(base_c.rgb, sh.rgb, sh.a);
	float alpha = sh.a + base_c.a * (1.0 - sh.a);
	rgb = mix(rgb, vec3(1.0), al);
	alpha = al + alpha * (1.0 - al);

	COLOR = vec4(rgb, alpha);
}
