// ============================================================================
// MOD 存档 v4 运行时持久块自检（--mod-verify 调用）：
// ModStatus 实例 / 自定义 ModGridItem / 自定义 ModCoin（含实体 KV）/ 格位属性 / 生效地图 Id。
// ============================================================================
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModRuntimeSaveSelfTest
	{
		private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
		private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.NonPublic;
		private const string Owner = "runtime_save_test";
		private const string PersistZ = "rt_save_persist_z";
		private const string PersistP = "rt_save_persist_p";
		private const string NonPersist = "rt_save_nonpersist";

		private static Zombie NewZombie()
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mDead = false; z.mBodyHealth = 500; z.mBodyMaxHealth = 500; z.ModSaveId = 101;
			z.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			z.mModProjectileType = -1;
			return z;
		}
		private static Plant NewPlant()
		{
			Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
			p.mDead = false; p.mPlantHealth = 300; p.mPlantMaxHealth = 300; p.ModSaveId = 201;
			p.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			p.mSeedType = SeedType.SEED_SUNFLOWER;
			return p;
		}
		private static Board NewBoard()
		{
			Board b = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			b.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			b.mPlants = new List<Plant>(); b.mZombies = new List<Zombie>(); b.mProjectiles = new List<Projectile>();
			b.mCoins = new List<Coin>(); b.mLawnMowers = new List<LawnMower>(); b.mGridItems = new List<GridItem>();
			b.mModGridItems = new List<ModGridItem>(); b.mModCoins = new List<ModCoin>();
			b.mModGridCellAttributes = new Dictionary<int, int[,]>(); b.mModGridRowAttributes = new Dictionary<int, int[]>();
			b.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
			b.mGridSquareType = new GridSquareType[Constants.MOD_MAX_GRIDSIZEX, Constants.MOD_MAX_GRIDSIZEY];
			b.mPlantRow = new PlantRowType[Constants.MOD_MAX_GRIDSIZEY];
			return b;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> check = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); ModSavePersistence.Log("v4 自检失败: " + name); }
			};
			int oldGX = Constants.GRIDSIZEX, oldGY = Constants.MAX_GRIDSIZEY, oldLX = Constants.LAWN_XMIN, oldLY = Constants.LAWN_YMIN, oldHG = Constants.HIGH_GROUND_HEIGHT;
			bool patched = oldGX <= 0 || oldGY <= 0 || oldLX <= 0 || oldLY <= 0 || oldHG <= 0;
			if (oldGX <= 0) Constants.GRIDSIZEX = 9;
			if (oldGY <= 0) Constants.MAX_GRIDSIZEY = 6;
			if (oldLX <= 0) Constants.LAWN_XMIN = 140;
			if (oldLY <= 0) Constants.LAWN_YMIN = 80;
			if (oldHG <= 0) Constants.HIGH_GROUND_HEIGHT = 30;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "RuntimeSaveTest", typeof(ModRuntimeSaveSelfTest).Assembly)))
				{
					// ---- 1) 构造源数据 ----
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = PersistZ, Name = "持久DoT", DurationTicks = 120, MaxStacks = 3, StackMode = ModStatusStackMode.Stack, DamagePerTick = 2, TickIntervalTicks = 10, PersistAcrossSave = true });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = PersistP, Name = "持久治疗", DurationTicks = 80, MaxStacks = 2, StackMode = ModStatusStackMode.Refresh, HealPerTick = 3, TickIntervalTicks = 5, TargetEntity = ModStatusTarget.Plant, PersistAcrossSave = true });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = NonPersist, Name = "临时", DurationTicks = 50, PersistAcrossSave = false });
					Board src = NewBoard(); Zombie z = NewZombie(); Plant p = NewPlant(); src.mZombies.Add(z); src.mPlants.Add(p);
					int framesBefore = ModStatusRegistry.GetStatusRemainingTicks(z, PersistZ);
					ModStatusRegistry.ApplyStatus(z, PersistZ, 99, 2); ModStatusRegistry.ApplyStatus(z, NonPersist, 40, 1);
					ModStatusRegistry.ApplyStatus(p, PersistP, 55, 1);
					// 推进一次：剩余 98/54，NextTickIn 9/4。 
					// 通过反射调用内部 tick（headless 无游戏主循环）。
					MethodInfo beforeZ = typeof(ModStatusRegistry).GetMethod("BeforeZombieUpdate", BindingFlags.Static | BindingFlags.NonPublic);
					MethodInfo beforeP = typeof(ModStatusRegistry).GetMethod("BeforePlantUpdate", BindingFlags.Static | BindingFlags.NonPublic);
					beforeZ.Invoke(null, new object[] { z }); beforeP.Invoke(null, new object[] { p });

					ModGridItemDefinition itemDef = new ModGridItemDefinition { Id = "save_wall", Name = "存档冰墙", Width = 72, Height = 76, LayerOrder = 23 };
					string itemId = ModGridItemApi.RegisterGridItem(itemDef);
					ModGridItem item = new ModGridItem
					{
						mBoard = src, mDefinition = itemDef, GridX = 4, GridY = 2, X = 460f, Y = 305f, Width = 70, Height = 74, LayerOrder = 17,
						Age = 38, Timer = 456, Timer2 = -7, CustomFloat = 12.5f
					};
					src.mModGridItems.Add(item);
					ModSaveApi.SetEntityData(item, "phase", "closed");
					ModSaveApi.SetEntityData(item, "nested", "{\"k\":1}");

					ModCoinDefinition coinDef = new ModCoinDefinition { Id = "save_mote", Name = "存档光点", Width = 26, Height = 26, SunValue = 17, MoneyValue = 3, Gravity = 0.125f, LifetimeTicks = 480, LayerOrder = 31 };
					string coinId = ModCoinApi.RegisterCoin(coinDef);
					ModCoin coin = new ModCoin
					{
						mBoard = src, mDefinition = coinDef, X = 412.5f, Y = 219.25f, VelocityX = -1.5f, VelocityY = 2.25f, Width = 27, Height = 28, LayerOrder = 33,
						Age = 77, Timer = 11, Timer2 = -3, CustomFloat = -0.75f, UseDefaultMotion = false
					};
					src.mModCoins.Add(coin);
					ModSaveApi.SetEntityData(coin, "tag", "mote_owned");

					ModGridAttributeDefinition attrDef = new ModGridAttributeDefinition { Id = "save_lava", Name = "存档岩浆", DefaultValue = 0, MinValue = 0, MaxValue = 20 };
					string attrId = ModGridApi.RegisterGridAttribute(attrDef);
					ModGridApi.SetCell(src, attrId, 2, 3, 7); ModGridApi.SetCell(src, attrId, 8, 5, 19); ModGridApi.SetRow(src, attrId, 4, 5);

					ModMapDefinition mapDef = ModMapRegistry.Register(new ModMapDefinition { Id = "save_map", Name = "存档地图", Columns = 7, Rows = 5, Backdrop = ModMapBackdrop.Night });
					// 通过反射应用地图核心，使 sActive 持有真实 Entry（与 Launch/OnReady 后状态一致）。
					FieldInfo mapsField = typeof(ModMapRegistry).GetField("sMaps", StaticFlags);
					IDictionary maps = (IDictionary)mapsField.GetValue(null);
					object entry = maps[mapDef.Id];
					MethodInfo applyCore = typeof(ModMapRegistry).GetMethod("ApplyCore", StaticFlags);
					applyCore.Invoke(null, new object[] { src, entry });
					check(ModMapRegistry.TryGetAppliedMap(src, out ModMapDefinition activeDef) && activeDef == mapDef && ModMapRegistry.ExportAppliedMapId(src) == mapDef.Id, "R01 source applied map active (7x5 Night)");
					ModSaveApi.SetBoardData(src, "cfg", "{\"v\":4}");

					// ---- 2) 写 v4 段 ----
					Sexy.Buffer buf = new Sexy.Buffer(); buf.WriteLong(0x309); ModSavePersistence.WriteSection(buf, src);
					byte[] raw = new byte[buf.mData.Length]; Array.Copy(buf.mData.GetBuffer(), raw, raw.Length);
					int version = BitConverter.ToInt32(raw, 8);
					check(version == ModSavePersistence.SectionVersion && version == 4 && raw.Length < ModSavePersistence.MaxSectionTotalBytes, "R02 writes section version 4 within 1MB budget");
					buf.SeekFront(); int head = buf.ReadLong(); ModSaveLoadedData loaded = ModSavePersistence.ReadSection(buf);
					check(head == 0x309 && loaded.HadSection && loaded.StatusItems.Count == 2 && loaded.ModGridItems.Count == 1 && loaded.ModCoins.Count == 1 && loaded.GridAttributes.Count == 1 && loaded.AppliedMapId == mapDef.Id, "R03 v4 blocks parsed: 2 statuses / 1 item / 1 coin / 1 attr / map id");
					if (!(loaded.BoardItems.Count == 1 && loaded.EntityItems.Count == 3)) ModSavePersistence.Log("v4 R04 diag boardItems=" + loaded.BoardItems.Count + " entityItems=" + loaded.EntityItems.Count);
					check(loaded.BoardItems.Count == 1 && loaded.EntityItems.Count == 3, "R04 owner KV + custom item/coin entity KV serialized with board (1 board + 2 item keys + 1 coin key)");

					// ---- 3) 读档还原到新棋盘/新实体 ----
					Board dst = NewBoard(); Zombie dz = NewZombie(); Plant dp = NewPlant(); dst.mZombies.Add(dz); dst.mPlants.Add(dp);
					ModSavePersistence.ApplyLoaded(dst, loaded);
					check(ModStatusRegistry.HasStatus(dz, PersistZ) && ModStatusRegistry.GetStatusRemainingTicks(dz, PersistZ) == 98 && ModStatusRegistry.GetStatusStacks(dz, PersistZ) == 2, "R05 zombie persisted status restored remaining98/stacks2");
					check(ModStatusRegistry.HasStatus(dp, PersistP) && ModStatusRegistry.GetStatusRemainingTicks(dp, PersistP) == 54 && ModStatusRegistry.GetStatusStacks(dp, PersistP) == 1, "R06 plant persisted status restored remaining54");
					check(!ModStatusRegistry.HasStatus(dz, NonPersist), "R07 non-persistent status not written/restored");
					check(dst.mModGridItems.Count == 1 && dst.mModGridItems[0].DefinitionId == itemId && dst.mModGridItems[0].GridX == 4 && dst.mModGridItems[0].GridY == 2 && dst.mModGridItems[0].Age == 38 && dst.mModGridItems[0].Timer == 456 && dst.mModGridItems[0].Timer2 == -7 && Math.Abs(dst.mModGridItems[0].CustomFloat - 12.5f) < 0.001f && dst.mModGridItems[0].Width == 70 && dst.mModGridItems[0].LayerOrder == 17, "R08 custom ModGridItem recreated with definition/position/timers/float");
					check(dst.mModCoins.Count == 1 && dst.mModCoins[0].DefinitionId == coinId && Math.Abs(dst.mModCoins[0].X - 412.5f) < 0.001f && Math.Abs(dst.mModCoins[0].VelocityY - 2.25f) < 0.001f && dst.mModCoins[0].Age == 77 && dst.mModCoins[0].Timer == 11 && dst.mModCoins[0].Timer2 == -3 && dst.mModCoins[0].UseDefaultMotion == false, "R09 custom ModCoin recreated with definition/motion/timers/UseDefaultMotion");
					string itemPhase = ModSaveApi.GetEntityData(dst.mModGridItems[0], Owner, "phase"); string itemNested = ModSaveApi.GetEntityData(dst.mModGridItems[0], Owner, "nested");
					string coinTag = ModSaveApi.GetEntityData(dst.mModCoins[0], Owner, "tag");
					check(itemPhase == "closed" && itemNested == "{\"k\":1}" && coinTag == "mote_owned", "R10 entity KV restored for recreated ModGridItem/ModCoin");
					check(ModGridApi.GetCell(dst, attrId, 2, 3) == 7 && ModGridApi.GetCell(dst, attrId, 8, 5) == 19 && ModGridApi.GetRow(dst, attrId, 4) == 5 && ModGridApi.GetCellOrRow(dst, attrId, 5, 4) == 5 && ModGridApi.GetCellOrRow(dst, attrId, 2, 3) == 7, "R11 grid attribute cells + row restored by stable namespaced id");
					check(ModMapRegistry.TryGetAppliedMap(dst, out ModMapDefinition dstDef) && dstDef == mapDef && ModNativeWorldApi.GetGridColumns(dst) == 7 && ModNativeWorldApi.GetGridRows(dst) == 5, "R12 applied map metadata reattached (7x5) after load");
					check(ModSavePersistence.ReadSection(buf).StatusItems.Count == 0, "R13 reading at section end yields empty (no duplicate section)");

					// ---- 4) v4 旧档兼容：手工构造合法 v3（无尾块） ----
					Sexy.Buffer v3 = new Sexy.Buffer(); v3.WriteLong(0x309); v3.WriteLong(ModSavePersistence.SectionMagic); v3.WriteLong(3);
					byte[] payload;
					using (MemoryStream ms = new MemoryStream()) using (BinaryWriter w = new BinaryWriter(ms))
					{
						w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Flush(); payload = ms.ToArray();
					}
					v3.WriteLong(payload.Length); v3.mData.Write(payload, 0, payload.Length); v3.SeekFront(); v3.ReadLong();
					ModSaveLoadedData old = ModSavePersistence.ReadSection(v3);
					check(old.HadSection && old.StatusItems.Count == 0 && old.ModGridItems.Count == 0 && old.ModCoins.Count == 0 && old.GridAttributes.Count == 0 && string.IsNullOrEmpty(old.AppliedMapId), "R14 v3 armor-only legacy section still readable; v4 blocks default empty");

					// ---- 5) 非持久化状态卸载清理不误删别的 owner ----
					ModStatusRegistry.UnregisterStatus(PersistZ); // 未注销 Instance 仍保存在内存；清理走 unregister owner 前后由引擎约定
					ModGridItemApi.ClearGridItemsByOwner(Owner); ModCoinApi.ClearCoinsByOwner(Owner); ModGridApi.ClearGridAttributesByOwner(Owner); ModMapRegistry.UnregisterByOwner(Owner);
					ModStatusRegistry.UnregisterStatusesByOwner(Owner);
					check(ModGridItemApi.GetGridItemDefinition(itemId) == null && ModCoinApi.GetCoinDefinition(coinId) == null && ModGridApi.GetGridAttribute(attrId) == null && ModMapRegistry.GetMap(mapDef.Id) == null, "R15 owner cleanup removes registered runtime content cleanly");
				}
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message); ModSavePersistence.Log("v4 运行时持久化自检异常: " + ex); }
			finally
			{
				try { ModStatusRegistry.UnregisterStatus(PersistZ); ModStatusRegistry.UnregisterStatus(PersistP); ModStatusRegistry.UnregisterStatus(NonPersist); } catch { }
				if (patched) { Constants.GRIDSIZEX = oldGX; Constants.MAX_GRIDSIZEY = oldGY; Constants.LAWN_XMIN = oldLX; Constants.LAWN_YMIN = oldLY; Constants.HIGH_GROUND_HEIGHT = oldHG; }
			}
			theReport.AppendLine("MOD 运行时存档 v4 自检: " + (failed == 0 ? "通过" : "失败") + " (" + passed + " passed, " + failed + " failed)" + (failed > 0 ? " — " + string.Join(", ", fails) : "（版本4写入 / ModStatus 实例持久 / 自定义GridItem与Coin / 实体KV / 格位属性 / 地图恢复 / v3兼容 / 卸载清理）"));
			return failed == 0;
		}
	}
}
