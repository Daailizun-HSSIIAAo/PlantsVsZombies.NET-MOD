using System;
using Microsoft.Xna.Framework;

namespace Lawn.Modding
{
	/// <summary>官方内置种子包背景主题。</summary>
	public enum ModOfficialSeedPacketTheme
	{
		/// <summary>普通卡：晴空蓝纵向渐变。</summary>
		Blue,
		/// <summary>产阳光植物：鎏金纵向渐变。</summary>
		Gold,
		/// <summary>紫卡/升级卡：紫晶纵向渐变（原 SeedPacketStyleDemo.violet_premium 并入官方内置）。产阳光的升级卡（如双子向日葵）仍按金色主题优先。</summary>
		Purple
	}

	/// <summary>
	/// 官方内置卡槽样式（非位图，全部用受限画布矢量绘制）。
	/// MOD 可用普通 Register 注册任意优先级高于内置的自定义样式来替换；内置样式始终作为最低优先级兜底。
	/// </summary>
	public static class ModOfficialSeedPacketStyles
	{
		public const string OfficialOwner = "pvz";
		public const string BlueStyleId = "pvz:official_blue";
		public const string GoldStyleId = "pvz:official_gold_sun";
		public const string PurpleStyleId = "pvz:official_purple";

		// 远低于任何正常 MOD 优先级；官方内部仅用于确定兜底排序，三类主题的 Match 本身互斥。
		public const int BluePriority = int.MinValue / 2;
		public const int PurplePriority = int.MinValue / 2 + 1;
		public const int GoldPriority = int.MinValue / 2 + 2;

		public static readonly Color BlueTop = new Color((byte)108, (byte)184, (byte)238, (byte)255);
		public static readonly Color BlueBottom = new Color((byte)178, (byte)227, (byte)250, (byte)255);
		public static readonly Color BlueFrame = new Color((byte)20, (byte)53, (byte)92, (byte)255);
		public static readonly Color GoldTop = new Color((byte)112, (byte)72, (byte)18, (byte)255);
		public static readonly Color GoldBottom = new Color((byte)255, (byte)207, (byte)83, (byte)255);
		public static readonly Color GoldFrame = new Color((byte)52, (byte)29, (byte)7, (byte)255);
		public static readonly Color PurpleTop = new Color((byte)54, (byte)24, (byte)97, (byte)255);
		public static readonly Color PurpleBottom = new Color((byte)139, (byte)82, (byte)211, (byte)255);
		public static readonly Color PurpleFrame = new Color((byte)24, (byte)11, (byte)46, (byte)255);
		public static readonly Color InnerRim = new Color((byte)168, (byte)172, (byte)180, (byte)190);

		/// <summary>原始卡种是否属于产阳光植物：向日葵、双子向日葵、阳光菇，或自定义植物定义声明了 ProducesSun / 拥有 SunProduction&gt;0 的形态。SEED_IMITATER 本身返回 false；模仿者是否视为产阳光卡由上下文按其视觉植物另行判定。</summary>
		public static bool IsSunProducerSeed(SeedType packetType)
		{
			if (packetType == SeedType.SEED_IMITATER) return false;
			if (packetType == SeedType.SEED_SUNFLOWER || packetType == SeedType.SEED_TWINSUNFLOWER || packetType == SeedType.SEED_SUNSHROOM) return true;
			try
			{
				ModPlantDefinition def = ModContentRegistry.GetPlantDefinition((int)packetType);
				if (def != null)
				{
					if (def.ProducesSun) return true;
					ModPlantFormDefinition[] forms = ModContentRegistry.GetPlantForms((int)packetType);
					if (forms != null) for (int i = 0; i < forms.Length; i++) if (forms[i] != null && forms[i].SunProduction > 0) return true;
				}
			}
			catch { }
			return false;
		}

		private static bool IsPurpleSeed(SeedType visualSeed)
		{
			if (visualSeed == SeedType.SEED_IMITATER || visualSeed == SeedType.SEED_NONE) return false;
			if (visualSeed < SeedType.SEED_PEASHOOTER || visualSeed >= SeedType.NUM_SEED_TYPES) return false;
			try { if (ModContentRegistry.IsCustomPlant((int)visualSeed)) return false; } catch { }
			// 按原生升级卡精确判定；不能用 >= SEED_GATLINGPEA 的数值阈值，否则会把爆炸坚果(49)、
			// 巨型坚果(50)、幼苗(51)、左向射手(52)也误判成紫卡。
			try { return Plant.IsUpgrade(visualSeed); }
			catch { return false; }
		}

		/// <summary>
		/// 按官方规则解析某个上下文应使用的内置主题。context 为 null 或 context.DrawBackground 为 false 时返回 false（theme 保持 Blue）。
		/// 判定顺序：产阳光植物（含模仿产阳光植物的 Imitater）→ 金色；原生紫卡/升级卡（含模仿紫卡的 Imitater，不含 Imitater 本身、原版特殊种子与自定义植物）→ 紫色；
		/// 其余普通卡、自定义植物与 Imitater → 蓝色。因此双子向日葵这类既产阳光又是升级卡的卡种命中金色而非紫色。成功判定返回 true。
		/// </summary>
		public static bool TryGetOfficialTheme(ModSeedPacketContext context, out ModOfficialSeedPacketTheme theme)
		{
			theme = ModOfficialSeedPacketTheme.Blue;
			if (context == null || !context.DrawBackground) return false;
			if (context.IsSunProducer) { theme = ModOfficialSeedPacketTheme.Gold; return true; }
			if (context.IsPurpleCard || (context.IsImitater && IsPurpleSeed(context.VisualSeedType))) { theme = ModOfficialSeedPacketTheme.Purple; return true; }
			// Imitater 同样获得蓝/紫/金官方主题；原生绿色半透明叠层仍照常覆盖，保留识别特征。
			return true;
		}

		/// <summary>绘制官方主题背景；可供 MOD 作为自定义样式的基础或局部覆盖时复用。只画背景，不画头像。</summary>
		public static void Draw(ModSeedPacketCanvas canvas, ModOfficialSeedPacketTheme theme)
		{
			if (canvas == null) return;
			Color top = theme == ModOfficialSeedPacketTheme.Gold ? GoldTop : (theme == ModOfficialSeedPacketTheme.Purple ? PurpleTop : BlueTop);
			Color bottom = theme == ModOfficialSeedPacketTheme.Gold ? GoldBottom : (theme == ModOfficialSeedPacketTheme.Purple ? PurpleBottom : BlueBottom);
			Color frame = theme == ModOfficialSeedPacketTheme.Gold ? GoldFrame : (theme == ModOfficialSeedPacketTheme.Purple ? PurpleFrame : BlueFrame);
			canvas.FillFramedRoundedGradient(0f, 0f, canvas.Width, canvas.Height, 9f, top, bottom,
				frame, frameInset: 1.25f, frameThickness: 2,
				innerHighlight: InnerRim, innerHighlightThickness: 1, innerHighlightGap: 0f);
		}
	}
}
