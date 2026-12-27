// ============================================================================
// ModSaveApi / ModSavePersistence 引擎侧自检（--mod-verify 调用）。
// 使用未初始化实体/棋盘对象构造纯数据往返，不依赖原版游戏窗口或完整存档。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModSaveSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> errors = new List<string>();
			Action<string, bool> check = delegate(string name, bool cond)
			{
				if (cond) passed++;
				else { failed++; errors.Add(name); ModSavePersistence.Log("自检失败: " + name); }
			};
			try
			{
				// ---------- 1) 全类型数据+系统 mMod* 字段往返 ----------
				Board source = NewBoard();
				Zombie z = New<Zombie>(); z.ModSaveId = 101; z.mModData = new Dictionary<string, Dictionary<string, string>>();
				z.mModZombieDefId = 7; z.mModShootInterval = 180; z.mModShootCounter = 45; z.mModProjectileType = 3; z.mModFromInitialWavePlan = true;
				Plant p = New<Plant>(); p.ModSaveId = 201; p.mModData = new Dictionary<string, Dictionary<string, string>>();
				p.mModFormIndex = 2; p.mModFormSwitchCooldown = 120; p.mModFormSunCounter = 33; p.mModFormAttackCounter = 44; p.mModFormBaseMaxHealth = 456;
				Projectile pr = New<Projectile>(); pr.ModSaveId = 301; pr.mModData = new Dictionary<string, Dictionary<string, string>>();
				Coin coin = New<Coin>(); coin.ModSaveId = 401; coin.mModData = new Dictionary<string, Dictionary<string, string>>();
				LawnMower mower = New<LawnMower>(); mower.mModData = new Dictionary<string, Dictionary<string, string>>();
				GridItem gridItem = New<GridItem>(); gridItem.mModData = new Dictionary<string, Dictionary<string, string>>();
				source.mZombies.Add(z); source.mPlants.Add(p); source.mProjectiles.Add(pr); source.mCoins.Add(coin); source.mLawnMowers.Add(mower); source.mGridItems.Add(gridItem);

				using (ModContext.Activate(new ModOwner("save_test_a", "A", typeof(ModSaveSelfTest).Assembly)))
				{
					ModSaveApi.SetBoardData(source, "config", "{\"owner\":\"A\",\"v\":1}");
					ModSaveApi.SetBoardData(source, "temp_key", "temp");
					ModSaveApi.SetBoardData(source, "temp_key", null); // null value 等价 Remove
					ModSaveApi.SetBoardData(source, "clear_me", "x");
					ModSaveApi.ClearOwnerBoardData(source);
					ModSaveApi.SetBoardData(source, "config", "{\"owner\":\"A\",\"v\":1}");
					ModSaveApi.SetEntityData(z, "phase", "enraged");
					ModSaveApi.SetEntityData(z, "clear_ent", "x");
					ModSaveApi.ClearOwnerEntityData(z);
					ModSaveApi.SetEntityData(z, "phase", "enraged");
					ModSaveApi.SetEntityData(p, "tag", "plant_a");
					ModSaveApi.SetEntityData(pr, "tag", "proj_a");
					ModSaveApi.SetEntityData(coin, "tag", "coin_a");
					ModSaveApi.SetEntityData(mower, "tag", "mower_a");
					ModSaveApi.SetEntityData(gridItem, "tag", "grid_a");
				}
				using (ModContext.Activate(new ModOwner("save_test_b", "B", typeof(ModSaveSelfTest).Assembly)))
				{
					ModSaveApi.SetBoardData(source, "config", "{\"owner\":\"B\",\"v\":2}");
					ModSaveApi.SetBoardData(source, "shared", "B");
					ModSaveApi.SetEntityData(z, "tag", "b");
					ModSaveApi.SetEntityData(p, "tag", "plant_b");
				}
				check("null value removes only own key", source.mModData.ContainsKey("save_test_a") && ModSaveApi.GetBoardData(source, "save_test_a", "temp_key") == null && ModSaveApi.GetBoardData(source, "save_test_a", "clear_me") == null);
				check("two owners write isolated same key", ModSaveApi.GetBoardData(source, "save_test_a", "config").Contains("\"A\"") && ModSaveApi.GetBoardData(source, "save_test_b", "config").Contains("\"B\""));
				check("open read & enumeration", Array.IndexOf(ModSaveApi.GetBoardOwners(source), "save_test_a") >= 0 && Array.IndexOf(ModSaveApi.GetBoardOwners(source), "save_test_b") >= 0 && Array.IndexOf(ModSaveApi.GetBoardKeys(source, "save_test_a"), "config") >= 0 && Array.IndexOf(ModSaveApi.GetEntityOwners(z), "save_test_b") >= 0 && ModSaveApi.GetEntityData(z, "save_test_b", "tag") == "b");

				Action restore = ModSavePersistence.CaptureOwnerData(source, "save_test_a");
				ModSavePersistence.PurgeOwner(source, "save_test_a");
				restore();
				z.mModData["save_test_a"]["phase"] = "failed_reload";
				restore();
				check("rollback snapshot restores owner KV", source.mModData["save_test_a"].ContainsKey("config")
					&& z.mModData["save_test_a"]["phase"] == "enraged" && source.mModData.ContainsKey("save_test_b"));
				Board progress = NewBoard();
				ModLevelTraitsApi.RestoreCounters(progress, 95, 3);
				var savedProgress = new Sexy.Buffer();
				check("write counters", ModSavePersistence.WriteSection(savedProgress, progress));
				savedProgress.SeekFront();
				Board continued = NewBoard();
				ModSavePersistence.ApplyLoaded(continued, ModSavePersistence.ReadSection(savedProgress));
				check("continue restores both counters", ModLevelTraitsApi.GetKillCount(continued) == 95 && ModLevelTraitsApi.GetPlantDeathCount(continued) == 3);
				ModSavePersistence.ApplyLoaded(continued, new ModSaveLoadedData());
				check("old save clears counters", ModLevelTraitsApi.GetKillCount(continued) == 0 && ModLevelTraitsApi.GetPlantDeathCount(continued) == 0);

				Sexy.Buffer buffer = new Sexy.Buffer();
				buffer.WriteLong(0x309);
				source.mModZombieAllowedOverridden = true;
				source.mModSpawnPlanOverridden = true;
				ModWaveApi.SaveSpawnOverrideFlags(source);
				ModSavePersistence.WriteSection(buffer, source);
				byte[] raw = new byte[buffer.mData.Length];
				Array.Copy(buffer.mData.GetBuffer(), raw, raw.Length);
				int prefix = BitConverter.ToInt32(raw, 0);
				int magic = raw.Length >= 16 ? BitConverter.ToInt32(raw, 4) : 0;
				int version = raw.Length >= 20 ? BitConverter.ToInt32(raw, 8) : 0;
				check("section appended after original 0x309 without altering prefix", prefix == 0x309 && raw.Length > 16 && magic == ModSavePersistence.SectionMagic && version == ModSavePersistence.SectionVersion);

				buffer.SeekFront();
				int readCheck = buffer.ReadLong();
				ModSaveLoadedData loaded = ModSavePersistence.ReadSection(buffer);
				check("ReadSection parses board/entity/system records", readCheck == 0x309 && loaded.HadSection && loaded.BoardItems.Count == 4 && loaded.EntityItems.Count == 8 && loaded.SysItems.Count == 10);

				Board restored = NewBoard();
				Zombie z2 = New<Zombie>(); z2.ModSaveId = 101; z2.mModData = new Dictionary<string, Dictionary<string, string>>(); z2.mModProjectileType = -1;
				Plant p2 = New<Plant>(); p2.ModSaveId = 201; p2.mModData = new Dictionary<string, Dictionary<string, string>>();
				Projectile pr2 = New<Projectile>(); pr2.ModSaveId = 301; pr2.mModData = new Dictionary<string, Dictionary<string, string>>();
				Coin coin2 = New<Coin>(); coin2.ModSaveId = 401; coin2.mModData = new Dictionary<string, Dictionary<string, string>>();
				LawnMower mower2 = New<LawnMower>(); mower2.mModData = new Dictionary<string, Dictionary<string, string>>();
				GridItem grid2 = New<GridItem>(); grid2.mModData = new Dictionary<string, Dictionary<string, string>>();
				restored.mZombies.Add(z2); restored.mPlants.Add(p2); restored.mProjectiles.Add(pr2); restored.mCoins.Add(coin2); restored.mLawnMowers.Add(mower2); restored.mGridItems.Add(grid2);
				ModSavePersistence.ApplyLoaded(restored, loaded);
				ModWaveApi.RestoreSpawnOverrideFlags(restored);
				using (ModContext.Activate(new ModOwner("save_test_a", "A", typeof(ModSaveSelfTest).Assembly)))
				{
					check("roundtrip board values open readable", ModSaveApi.GetBoardData(restored, "save_test_a", "config") == "{\"owner\":\"A\",\"v\":1}" && ModSaveApi.GetBoardData(restored, "config") == "{\"owner\":\"A\",\"v\":1}" && ModSaveApi.GetBoardData(restored, "save_test_b", "shared") == "B");
					check("roundtrip all entity types data", ModSaveApi.GetEntityData(z2, "phase") == "enraged" && ModSaveApi.GetEntityData(z2, "save_test_b", "tag") == "b" && ModSaveApi.GetEntityData(p2, "tag") == "plant_a" && ModSaveApi.GetEntityData(pr2, "tag") == "proj_a" && ModSaveApi.GetEntityData(coin2, "tag") == "coin_a" && ModSaveApi.GetEntityData(mower2, "tag") == "mower_a" && ModSaveApi.GetEntityData(grid2, "tag") == "grid_a" && ModSaveApi.GetEntityData(grid2, "save_test_b", "tag") == null);
					check("roundtrip my keys convenience", Array.IndexOf(ModSaveApi.GetMyBoardKeys(restored), "config") >= 0 && Array.IndexOf(ModSaveApi.GetMyEntityKeys(z2), "phase") >= 0);
				}
				check("system mMod* fields restored", z2.mModZombieDefId == 7 && z2.mModShootInterval == 180 && z2.mModShootCounter == 45 && z2.mModProjectileType == 3 && p2.mModFormIndex == 2 && p2.mModFormSwitchCooldown == 120 && p2.mModFormSunCounter == 33 && p2.mModFormAttackCounter == 44 && z2.mModFromInitialWavePlan && p2.mModFormBaseMaxHealth == 456);
				check("spawn override flags restored via board KV", restored.mModZombieAllowedOverridden && restored.mModSpawnPlanOverridden);
				Board noFlags = NewBoard(); ModWaveApi.RestoreSpawnOverrideFlags(noFlags);
				check("missing flags key leaves overrides false", !noFlags.mModZombieAllowedOverridden && !noFlags.mModSpawnPlanOverridden);

				// ---------- 2) 写入隔离/删除隔离/保留字/体积上限 ----------
				bool bCannotRemoveA = true;
				using (ModContext.Activate(new ModOwner("save_test_b", "B", typeof(ModSaveSelfTest).Assembly)))
				{
					bCannotRemoveA = !ModSaveApi.RemoveEntityData(z2, "phase") && ModSaveApi.GetEntityData(z2, "phase") == null;
					ModSaveApi.RemoveEntityData(z2, "tag");
				}
				check("owner B cannot remove A key", bCannotRemoveA && ModSaveApi.GetEntityData(z2, "save_test_a", "phase") == "enraged");

				Board limits = NewBoard();
				using (ModContext.Activate(new ModOwner("save_limits", "L", typeof(ModSaveSelfTest).Assembly)))
				{
					ModSaveApi.SetBoardData(limits, "@bad", "x");
					ModSaveApi.SetBoardData(limits, "too_big", new string('x', ModSavePersistence.MaxValueBytes + 1));
					check("@ key and >64KB value rejected", ModSaveApi.GetBoardData(limits, "save_limits", "@bad") == null && ModSaveApi.GetBoardData(limits, "too_big") == null);
					string v60k = new string('a', 60000);
					for (int i = 0; i < 4; i++) ModSaveApi.SetBoardData(limits, "k" + i, v60k);
					ModSaveApi.SetBoardData(limits, "k4", new string('b', 30000));
					check("owner carrier 256KB rejected at write point", ModSaveApi.GetBoardData(limits, "k3") != null && ModSaveApi.GetBoardData(limits, "k4") == null);
				}
				using (ModContext.Activate(new ModOwner("@engine", "E", typeof(ModSaveSelfTest).Assembly)))
				{
					ModSaveApi.SetBoardData(limits, "x", "y");
				}
				check("@ owner rejected", ModSaveApi.GetBoardData(limits, "@engine", "x") == null);

				// ---------- 3) 单存档 MOD 段总计 1MB 上限 ----------
				Board big = NewBoard();
				for (int i = 0; i < 5; i++)
				{
					using (ModContext.Activate(new ModOwner("big_" + i, "B" + i, typeof(ModSaveSelfTest).Assembly)))
					{
						string v60k = new string('x', 60000);
						ModSaveApi.SetBoardData(big, "a", v60k);
						ModSaveApi.SetBoardData(big, "b", v60k);
						ModSaveApi.SetBoardData(big, "c", v60k);
						ModSaveApi.SetBoardData(big, "d", v60k);
					}
				}
				Sexy.Buffer bigBuf = new Sexy.Buffer();
				ModSavePersistence.WriteSection(bigBuf, big);
				bigBuf.SeekFront();
				ModSaveLoadedData bigLoaded = ModSavePersistence.ReadSection(bigBuf);
				if (!(bigBuf.mData.Length <= ModSavePersistence.MaxSectionTotalBytes && bigLoaded.HadSection && bigLoaded.BoardItems.Count == 17))
					ModSavePersistence.Log("1MB 自检诊断: bytes=" + bigBuf.mData.Length + " hadSection=" + bigLoaded.HadSection + " boardItems=" + bigLoaded.BoardItems.Count + " max=" + ModSavePersistence.MaxSectionTotalBytes);
				check("1MB total section budget trims excess records without failure", bigBuf.mData.Length <= ModSavePersistence.MaxSectionTotalBytes && bigLoaded.HadSection && bigLoaded.BoardItems.Count == 17);

				// ---------- 4) 旧档/未知版本/魔数/越界/坏payload 安全降级 ----------
				Sexy.Buffer oldBuf = new Sexy.Buffer(); oldBuf.WriteLong(0x309); oldBuf.WriteLong(0); oldBuf.WriteLong(0); oldBuf.WriteLong(0); oldBuf.SeekFront(); oldBuf.ReadLong();
				ModSaveLoadedData oldLoaded = ModSavePersistence.ReadSection(oldBuf);
				check("old save zero padding yields empty data", !oldLoaded.HadSection && oldLoaded.BoardItems.Count == 0 && oldLoaded.EntityItems.Count == 0 && oldLoaded.SysItems.Count == 0);
				Sexy.Buffer badMagic = new Sexy.Buffer(); badMagic.WriteLong(0x12345678); badMagic.WriteLong(1); badMagic.WriteLong(0); badMagic.SeekFront();
				Sexy.Buffer unknownVer = new Sexy.Buffer(); unknownVer.WriteLong(ModSavePersistence.SectionMagic); unknownVer.WriteLong(99); unknownVer.WriteLong(0); unknownVer.SeekFront();
				Sexy.Buffer overrun = new Sexy.Buffer(); overrun.WriteLong(ModSavePersistence.SectionMagic); overrun.WriteLong(1); overrun.WriteLong(100); overrun.SeekFront();
				Sexy.Buffer badPayload = new Sexy.Buffer(); badPayload.WriteLong(ModSavePersistence.SectionMagic); badPayload.WriteLong(1); badPayload.WriteLong(4); badPayload.WriteLong(999999); badPayload.SeekFront();
				ModSaveLoadedData d1 = ModSavePersistence.ReadSection(badMagic), d2 = ModSavePersistence.ReadSection(unknownVer), d3 = ModSavePersistence.ReadSection(overrun), d4 = ModSavePersistence.ReadSection(badPayload);
				check("corrupted/unknown sections discarded safely", !d1.HadSection && !d2.HadSection && !d3.HadSection && !d4.HadSection);

				// ---------- 5) nextId 碰撞修复 ----------
				FieldInfo nextIdField = typeof(GameObject).GetField("nextId", BindingFlags.NonPublic | BindingFlags.Static);
				int beforeNext = (int)nextIdField.GetValue(null);
				ModSavePersistence.EnsureEntityNextIdAbove(restored);
				int afterNext = (int)nextIdField.GetValue(null);
				check("EnsureNextIdAbove raises nextId above max restored entity id", afterNext >= 402 && afterNext >= beforeNext);
				GameObject.EnsureNextIdAbove(50000);
				check("EnsureNextIdAbove guard", (int)nextIdField.GetValue(null) >= 50001);

				// ---------- 6) MOD 卸载仅清内存，存档数据仍可还原（D7） ----------
				int purged = ModSavePersistence.PurgeOwner(restored, "save_test_a");
				check("PurgeOwner clears live memory only for owner", purged >= 2 && ModSaveApi.GetBoardData(restored, "save_test_a", "config") == null && ModSaveApi.GetEntityData(z2, "save_test_a", "phase") == null && ModSaveApi.GetBoardData(restored, "save_test_b", "config") != null);
				Board restoredAfterPurge = NewBoard();
				Zombie z3 = New<Zombie>(); z3.ModSaveId = 101; z3.mModData = new Dictionary<string, Dictionary<string, string>>();
				restoredAfterPurge.mZombies.Add(z3);
				ModSavePersistence.ApplyLoaded(restoredAfterPurge, loaded);
				check("saved orphan data still restorable after owner purge", ModSaveApi.GetBoardData(restoredAfterPurge, "save_test_a", "config") == "{\"owner\":\"A\",\"v\":1}" && ModSaveApi.GetEntityData(z3, "save_test_a", "phase") == "enraged");

				// ---------- 7) LevelLoaded 事件 ----------
				Board seenBoard = null; int hits = 0;
				EventHandler<ModBoardEventArgs> handler = delegate(object sender, ModBoardEventArgs e) { seenBoard = e.Board as Board; hits++; };
				ModLevelEventApi.LevelLoaded += handler;
				ModLevelEventApi.RaiseLevelLoaded(restored);
				ModLevelEventApi.LevelLoaded -= handler;
				check("LevelLoaded event raised with restored board", hits == 1 && object.ReferenceEquals(seenBoard, restored));
			}
			catch (Exception ex)
			{
				failed++;
				errors.Add("exception: " + ex.Message + "\n" + ex.StackTrace);
				ModSavePersistence.Log("ModSave 自检异常: " + ex);
			}
			bool ok = failed == 0;
			theReport.AppendLine("MOD 自定义存档自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (ok ? "（类型往返/mMod*修复/开放读取/隔离/64KB+256KB+1MB/坏段/nextId/卸载孤儿/LevelLoaded）" : " [" + string.Join("; ", errors.ToArray()) + "]"));
			return ok;
		}

		private static Board NewBoard()
		{
			Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			board.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			board.mPlants = new List<Plant>();
			board.mZombies = new List<Zombie>();
			board.mProjectiles = new List<Projectile>();
			board.mCoins = new List<Coin>();
			board.mLawnMowers = new List<LawnMower>();
			board.mGridItems = new List<GridItem>();
			return board;
		}

		private static T New<T>() where T : class
		{
			return (T)FormatterServices.GetUninitializedObject(typeof(T));
		}
	}
}
