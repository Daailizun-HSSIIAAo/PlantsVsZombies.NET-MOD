using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModWorldExtensionSelfTest
	{
		private const string Owner = "world_ext_selftest";

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "WorldExtensionSelfTest", typeof(ModWorldExtensionSelfTest).Assembly)))
				{
					// ---- 1) 任意格子属性：注册、单格、整行、组合读取、范围夹紧、清空/注销 ----
					ModGridAttributeDefinition lavaDef = new ModGridAttributeDefinition { Id = "lava", Name = "岩浆", DefaultValue = 0, MinValue = 0, MaxValue = 100 };
					string lavaId = ModGridApi.RegisterGridAttribute(lavaDef);
					Expect(lavaId == Owner + ":lava" && lavaDef.IsActive && ModGridApi.GetGridAttributeId("lava") == lavaId && Array.IndexOf(ModGridApi.GetGridAttributeIds(), lavaId) >= 0, "register named grid attribute and resolve local id");
					Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
					board.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
					board.mModGridItems = new List<ModGridItem>(); board.mModCoins = new List<ModCoin>();
					board.mGridSquareType = new GridSquareType[9, 6];
					board.mPlantRow = new PlantRowType[6];
					ModGridApi.ClearBoardStorage(board);
					Expect(ModGridApi.SetCell(board, "lava", 2, 3, 7) && ModGridApi.GetCell(board, "lava", 2, 3) == 7 && ModGridApi.HasCell(board, "lava", 2, 3), "set/get/has cell custom attribute by local id");
					Expect(ModGridApi.SetCell(board, lavaId, 2, 3, 999) && ModGridApi.GetCell(board, "lava", 2, 3) == 100 && !ModGridApi.SetCell(board, "lava", -1, 0) && !ModGridApi.SetCell(board, "lava", 9, 0), "cell attribute clamps to definition range and rejects out-of-board coordinates");
					Expect(ModGridApi.SetRow(board, "lava", 4, 5) && ModGridApi.GetRow(board, "lava", 4) == 5 && ModGridApi.HasRow(board, "lava", 4) && ModGridApi.GetCellOrRow(board, "lava", 0, 4) == 5, "set/get row attribute and fallback through GetCellOrRow");
					ModGridApi.SetCell(board, "lava", 2, 4, 9);
					Expect(ModGridApi.GetCellOrRow(board, "lava", 2, 4) == 9 && ModGridApi.GetCellOrRow(board, "lava", 3, 4) == 5 && ModGridApi.GetCellOrRow(board, "lava", 0, 0) == 0, "explicit cell overrides row attribute while siblings fall back");
					Expect(ModGridApi.ClearCell(board, "lava", 2, 4) && ModGridApi.GetCellOrRow(board, "lava", 2, 4) == 5 && ModGridApi.FillCells(board, "lava", 5, 1, 6, 2, 3) == 4 && ModGridApi.GetCell(board, "lava", 6, 2) == 3, "clear cell restores row fallback; FillCells writes rectangle");
					ModGridApi.ClearBoardStorage(board);
					Expect(ModGridApi.GetCell(board, "lava", 2, 3) == 0 && ModGridApi.GetRow(board, "lava", 4) == 0, "ClearBoardStorage resets board-scoped custom attributes");
					board.mGridSquareType = new GridSquareType[9, 6];
					board.mPlantRow = new PlantRowType[6];
					Expect(ModGridApi.SetNativeTerrain(board, 1, 2, 3) && ModGridApi.GetNativeTerrain(board, 1, 2) == 3 && ModGridApi.SetNativePlantRow(board, 2, 2) && ModGridApi.GetNativePlantRow(board, 2) == 2 && !ModGridApi.SetNativeTerrain(board, 9, 0, 3) && !ModGridApi.SetNativePlantRow(board, 6, 1), "native GridSquareType terrain and PlantRowType row get/set with validation");
					Expect(ModGridApi.UnregisterGridAttribute("lava") && !lavaDef.IsActive && ModGridApi.GetGridAttribute("lava") == null && !ModGridApi.SetCell(board, "lava", 2, 3, 1), "unregister grid attribute deactivates and rejects writes");

					// ---- 2) 自定义场景/格位物品：空白模板回调、移动、更新、死亡只触发一次、列表清理 ----
					int itemSpawn = 0, itemUpdate = 0, itemDraw = 0, itemDeath = 0;
					ModGridItemDefinition itemDef = new ModGridItemDefinition
					{
						Id = "shrine", Name = "自定义神龛", Width = 64, Height = 96, LayerOrder = 5,
						SpawnCallback = delegate(ModGridItem it) { itemSpawn++; it.Data = "spawned"; },
						UpdateCallback = delegate(ModGridItem it) { itemUpdate++; it.Timer++; },
						DrawCallback = delegate(ModGridItem it, ModDrawContext draw) { itemDraw++; },
						DeathCallback = delegate(ModGridItem it) { itemDeath++; }
					};
					string itemId = ModGridItemApi.RegisterGridItem(itemDef);
					ModGridItem item = ModGridItemApi.SpawnAtPixel(board, "shrine", 300, 220);
					Expect(itemId == Owner + ":shrine" && item != null && item.IsValid && item.DefinitionId == itemId && item.X == 300f && item.Y == 220f && item.Width == 64 && item.Height == 96 && item.LayerOrder == 5 && itemSpawn == 1 && Equals(item.Data, "spawned"), "register/spawn custom scene item with blank-template callbacks and definition dimensions");
					item.MoveToPixel(340f, 230f);
					ModWorldRuntime.Update(board);
					Expect(item.X == 340f && item.Y == 230f && item.Age == 1 && itemUpdate == 1 && item.Timer == 1 && ModGridItemApi.Count(board) == 1 && ReferenceEquals(ModGridItemApi.GetAll(board)[0], item), "custom item update callback runs each board tick and keeps mutable state");
					item.Remove(); item.Remove();
					Expect(item.IsDead && itemDeath == 1, "item Remove dispatches death exactly once");
					ModWorldRuntime.Update(board);
					Expect(ModGridItemApi.Count(board) == 0 && itemDeath == 1, "dead custom item is removed from runtime list on next tick");
					Expect(ModGridItemApi.UnregisterGridItem("shrine") && !itemDef.IsActive && ModGridItemApi.SpawnAtPixel(board, "shrine", 0, 0) == null, "unregister scene item definition rejects future spawns");

					// ---- 3) 自定义金币/阳光：空白模板运动、寿命、收集自动结算、回调隔离 ----
					int coinSpawn = 0, coinUpdate = 0, coinCollect = 0, coinDeath = 0;
					ModCoinDefinition sunDef = new ModCoinDefinition
					{
						Id = "crystal_currency", Name = "水晶阳光", Width = 32, Height = 32, SunValue = 25, MoneyValue = 7, Gravity = 0.1f, ApplyVelocity = true, LifetimeTicks = 3,
						SpawnCallback = delegate(ModCoin c) { coinSpawn++; },
						UpdateCallback = delegate(ModCoin c) { coinUpdate++; c.Timer++; },
						CollectCallback = delegate(ModCoin c) { coinCollect++; },
						DeathCallback = delegate(ModCoin c) { coinDeath++; coinUpdate += 0; }
					};
					string coinId = ModCoinApi.RegisterCoin(sunDef);
					PlayerInfo info = (PlayerInfo)FormatterServices.GetUninitializedObject(typeof(PlayerInfo));
					board.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
					// LawnApp.mPlayerInfo setter 会调用音频系统；纯逻辑夹具直接写入私有后备字段。
					System.Reflection.FieldInfo playerInfoField = typeof(LawnApp).GetField("_playerInfo", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
					if (playerInfoField != null) playerInfoField.SetValue(board.mApp, info);
					board.mSunMoney = 10; info.mCoins = 20;
					ModCoin expiring = ModCoinApi.Spawn(board, "crystal_currency", 100f, 50f, 1f, -2f);
					Expect(coinId == Owner + ":crystal_currency" && expiring != null && expiring.IsValid && expiring.DefinitionId == coinId && expiring.Width == 32 && expiring.Height == 32 && expiring.SunValue == 25 && expiring.MoneyValue == 7 && coinSpawn == 1, "register/spawn custom coin with sun/money metadata and size");
					ModWorldRuntime.Update(board);
					Expect(expiring.Age == 1 && expiring.X == 101f && Math.Abs(expiring.Y - 48.1f) < 0.0001f && Math.Abs(expiring.VelocityY + 1.9f) < 0.0001f && coinUpdate == 1 && expiring.Timer == 1, "custom coin default motion applies velocity/gravity each tick and runs update callback");
					ModWorldRuntime.Update(board); ModWorldRuntime.Update(board);
					Expect(expiring.IsDead && coinDeath == 1 && ModCoinApi.Count(board) == 0, "custom coin expires at LifetimeTicks and removes with one death callback");
					ModCoin collectible = ModCoinApi.Spawn(board, "crystal_currency", 200f, 80f);
					ModWorldRuntime.Update(board);
					collectible.Collect();
					Expect(collectible.IsCollected && collectible.IsDead && coinCollect == 1 && coinDeath == 2 && board.mSunMoney == 35 && info.mCoins == 27 && ModCoinApi.Count(board) == 0, "custom coin Collect callback awards configured sun/money once then removes");
					Expect(ModCoinApi.UnregisterCoin("crystal_currency") && !sunDef.IsActive && ModCoinApi.Spawn(board, "crystal_currency", 0f, 0f) == null, "unregister coin definition rejects future spawns");

					// ---- 4) 空白关卡模板字段 / 专用 GameMode / 注册清理 ----
					ModLevelDefinition blank = ModLevelRegistry.Register(new ModLevelDefinition { Id = "blank_world_ext", Name = "空白测试世界", Category = ModLevelCategory.MiniGame, BlankTemplate = true });
					Expect(blank != null && blank.BlankTemplate && (int)GameMode.GAMEMODE_MOD_BLANK_TEMPLATE == (int)GameMode.NUM_GAME_MODES - 1, "blank level template flag registered with dedicated neutral GameMode");
					Expect(ModLevelRegistry.UnregisterByOwner(Owner) >= 1, "owner cleanup removes blank level definitions");
				}
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message); }
			finally
			{
				ModGridApi.ClearGridAttributesByOwner(Owner); ModGridItemApi.ClearGridItemsByOwner(Owner); ModCoinApi.ClearCoinsByOwner(Owner); ModLevelRegistry.UnregisterByOwner(Owner);
			}
			theReport.AppendLine("自定义世界扩展 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count > 0 ? " [failed: " + string.Join(", ", fails.ToArray()) + "]" : "（格子属性注册/单格·整行·组合读写 / 自定义场景物品空白模板·回调·寿命 / 自定义金币阳光空白模板·运动·收集结算·寿命 / 空白关卡模板）"));
			return failed == 0;
		}
	}
}
