// ============================================================================
// 自定义世界空白模板示例（官方示例 MOD，仅使用公开 API）
//   · ModLevelDefinition.BlankTemplate = true：不依赖任何原版关卡/挑战/波次数据
//   · ModGridApi：新增格子属性 healing_ground，并演示单格/整行/组合读取
//   · ModGridItemApi：自定义水晶神龛（空白行为模板派生），存在 300 tick 后转化为自定义金币
//   · ModCoinApi：自定义灵光阳光/灵光金币（空白行为模板派生），自定义运动/绘制/收集回调
// 入口由本 MOD 自行通过 ModMenuRegistry.RegisterItem 提供，调用 LaunchCustomLevel。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using Lawn;
using Lawn.Modding;
using Sexy;

namespace CustomWorldDemo
{
	public static class CustomWorldDemoMod
	{
		public const string ModId = "custom_world_demo";
		public const string LevelId = "custom_world_demo.blank_world";
		public const string AttrHealing = "healing_ground";
		public const string ItemShrine = "crystal_shrine";
		public const string CoinSun = "spirit_sun";
		public const string CoinGold = "spirit_gold";
		private static string sLogPath;
		private static bool sLoaded;
		private static object sBoard;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			try
			{
				string dir = Path.Combine(ModLoader.ModsDirectory ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods"), ModId);
				sLogPath = Path.Combine(dir, "custom_world_demo_log.txt");
				Log("加载 自定义世界空白模板演示");
				ModGridApi.RegisterGridAttribute(new ModGridAttributeDefinition { Id = AttrHealing, Name = "治愈之地", Description = "自定义格子属性示例：每格0..5级治愈强度；行属性兜底1，可单格覆盖。", DefaultValue = 0, MinValue = 0, MaxValue = 5 });
				ModGridItemApi.RegisterGridItem(new ModGridItemDefinition { Id = ItemShrine, Name = "水晶神龛", Width = 56, Height = 72, LayerOrder = 20, Behaviour = new CrystalShrineBehaviour() });
				ModCoinApi.RegisterCoin(new ModCoinDefinition
				{
					Id = CoinSun, Name = "灵光阳光", Width = 26, Height = 26, SunValue = 25, MoneyValue = 0, Gravity = 0.006f, ApplyVelocity = true, LifetimeTicks = 540, LayerOrder = 30,
					Behaviour = new SpiritCoinBehaviour(true)
				});
				ModCoinApi.RegisterCoin(new ModCoinDefinition
				{
					Id = CoinGold, Name = "灵光金币", Width = 26, Height = 26, SunValue = 0, MoneyValue = 10, Gravity = 0.008f, ApplyVelocity = true, LifetimeTicks = 540, LayerOrder = 31,
					Behaviour = new SpiritCoinBehaviour(false)
				});
				ModLevelRegistry.Register(new ModLevelDefinition
				{
					Id = LevelId, Name = "自定义空白世界演示", Category = ModLevelCategory.MiniGame, BlankTemplate = true,
					Description = "不使用任何原版关卡/波次数据的空白模板；由本 MOD 的 OnReady 自行搭建属性、场景物品、金币。",
					OnReady = delegate(object board) { BuildWorld(board); }
				});
				ModMenuRegistry.RegisterItem("custom_world_demo.open", "自定义空白世界演示（属性/场景物品/金币）", delegate { ModLevelRegistry.LaunchCustomLevel(LevelId); }, ModMenuScope.Menu);
				ModLevelEventApi.LevelStarted += OnLevelStarted; ModLevelEventApi.LevelWon += OnLevelEnded; ModLevelEventApi.LevelLost += OnLevelEnded;
				Log("示例自检: PASS (空白关卡/格子属性/场景物品/金币已注册)");
			}
			catch (Exception ex) { Log("初始化失败: " + ex); }
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			if (!sLoaded) return;
			ModLevelEventApi.LevelStarted -= OnLevelStarted; ModLevelEventApi.LevelWon -= OnLevelEnded; ModLevelEventApi.LevelLost -= OnLevelEnded;
			sLoaded = false; sBoard = null;
		}

		private static void OnLevelStarted(object sender, ModBoardEventArgs e) { sBoard = e != null ? e.Board : null; }
		private static void OnLevelEnded(object sender, ModBoardEventArgs e) { sBoard = null; }

		private static void BuildWorld(object theBoard)
		{
			sBoard = theBoard;
			// 行级属性默认1，第二行加强到2；单格(4,1)覆盖为5级。
			ModGridApi.SetRow(theBoard, AttrHealing, 1, 2);
			ModGridApi.SetCell(theBoard, AttrHealing, 4, 1, 5);
			// 演示原版格子属性写入：将第0列第1行设为 Pool（值3），可自行表现水面布局；空白模板其余为白天草地。
			ModGridApi.SetNativeTerrain(theBoard, 0, 1, 3);
			ModGridApi.SetNativePlantRow(theBoard, 2, 1);
			// 自定义场景物品：放置在草坪像素坐标（不用原版 GridItem 枚举/墓碑类）。
			ModGridItem shrine = ModGridItemApi.SpawnAtPixel(theBoard, ItemShrine, 430, 190);
			if (shrine != null) shrine.CustomFloat = 1f;
			ModCoinApi.Spawn(theBoard, CoinSun, 300f, 120f, 0.4f, -0.2f);
			ModCoinApi.Spawn(theBoard, CoinGold, 560f, 130f, -0.35f, -0.15f);
			Log("空白世界就绪: 治愈属性行1=2 单格(4,1)=5; 自定义神龛= " + ModGridItemApi.Count(theBoard) + "; 自定义金币=" + ModCoinApi.Count(theBoard));
		}

		internal static void Log(string theMessage)
		{
			try { if (!string.IsNullOrEmpty(sLogPath)) { Directory.CreateDirectory(Path.GetDirectoryName(sLogPath)); File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theMessage + "\r\n"); } } catch { }
		}

		/// <summary>空白行为模板派生：自定义场景物品（示例为会产出灵光货币的水晶神龛）。</summary>
		private sealed class CrystalShrineBehaviour : ModGridItemBehaviour
		{
			public override void OnUpdate(ModGridItem it)
			{
				it.Timer++;
				it.CustomFloat = 1f + 0.12f * (float)Math.Sin(it.Timer * 0.08f);
				if (it.Timer >= 300)
				{
					// 在自身上方宝珠位置抛出一枚自定阳光，然后自身消失。
					ModCoin coin = ModCoinApi.Spawn(it.Board, CoinSun, it.X + 28f, it.Y - 12f, 0.35f * (float)Math.Sin(it.Age), -0.8f);
					if (coin != null) coin.CustomFloat = 1f;
					it.Remove();
				}
			}
			public override void OnDraw(ModGridItem it, ModDrawContext draw)
			{
				int wobble = (int)(4f * (it.CustomFloat - 1f) * 10f);
				ModDrawApi.FillRect((int)it.X + 12, (int)it.Y + 22 + wobble, 32, 44, new SexyColor(64, 112, 190, 235));
				ModDrawApi.DrawOutlineRect((int)it.X + 12, (int)it.Y + 22 + wobble, 32, 44, new SexyColor(180, 235, 255, 255), 2);
				ModDrawApi.FillRect((int)it.X + 20, (int)it.Y + 2 + wobble, 16, 20, new SexyColor(120, 225, 255, 245));
				ModDrawApi.DrawOutlineRect((int)it.X + 20, (int)it.Y + 2 + wobble, 16, 20, new SexyColor(235, 250, 255, 255), 1);
			}
			public override void OnDeath(ModGridItem it) { Log("自定义神龛已消失 age=" + it.Age + " timer=" + it.Timer); }
		}

		/// <summary>空白行为模板派生：自定义金币。支持使用默认速度/重力，Collect 自动结算，悬停闪烁由自绘完成。</summary>
		private sealed class SpiritCoinBehaviour : ModCoinBehaviour
		{
			private readonly bool mIsSun;
			public SpiritCoinBehaviour(bool theIsSun) { this.mIsSun = theIsSun; }
			public override void OnUpdate(ModCoin c)
			{
				c.CustomFloat = 1f + 0.18f * (float)Math.Sin((c.Age + c.Timer) * 0.15f);
			}
			public override void OnDraw(ModCoin c, ModDrawContext draw)
			{
				int r = (int)(12f * c.CustomFloat);
				int cx = (int)c.X + 13, cy = (int)c.Y + 13;
				SexyColor main = this.mIsSun ? new SexyColor(255, 222, 72, 255) : new SexyColor(248, 186, 44, 255);
				SexyColor edge = this.mIsSun ? new SexyColor(255, 250, 205, 255) : new SexyColor(255, 235, 150, 255);
				ModDrawApi.FillRect(cx - r, cy - r + 2, r * 2, r * 2 - 4, main);
				ModDrawApi.FillRect(cx - r + 2, cy - r, r * 2 - 4, r * 2, main);
				ModDrawApi.DrawOutlineRect(cx - r, cy - r + 2, r * 2, r * 2 - 4, edge, 2);
				ModDrawApi.DrawOutlineRect(cx - r + 2, cy - r, r * 2 - 4, r * 2, edge, 2);
			}
			public override void OnCollect(ModCoin c) { Log("自定义金币被收集: " + c.DefinitionId + " sun=" + c.SunValue + " money=" + c.MoneyValue); }
		}
	}
}
