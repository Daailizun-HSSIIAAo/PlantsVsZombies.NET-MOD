using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>
	/// 自定义场景注册表的主机侧 headless 自检：注册校验、数组快照、隐藏关卡、启动回调、
	/// 原生地形网格/种植行/背景的落地、尺寸、坐标换算、覆盖注销与异常隔离。
	/// </summary>
	internal static class ModMapSelfTest
	{
		private const string Owner = "map_selftest";
		private const string Ns = Owner + ":";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try
			{
				theAction();
				return false;
			}
			catch (T)
			{
				return true;
			}
			catch
			{
				return false;
			}
		}

		private static ModLevelDefinition FindHidden(List<ModLevelDefinition> theLevels, string theId)
		{
			for (int i = 0; i < theLevels.Count; i++)
			{
				ModLevelDefinition lv = theLevels[i];
				if (lv != null && lv.Hidden && string.Equals(lv.Id, theId, StringComparison.OrdinalIgnoreCase)) return lv;
			}
			return null;
		}

		private static int CountHidden(List<ModLevelDefinition> theLevels, string theId)
		{
			int count = 0;
			for (int i = 0; i < theLevels.Count; i++)
			{
				ModLevelDefinition lv = theLevels[i];
				if (lv != null && lv.Hidden && string.Equals(lv.Id, theId, StringComparison.OrdinalIgnoreCase)) count++;
			}
			return count;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			FieldInfo levelsField = typeof(ModLevelRegistry).GetField("sLevels", BindingFlags.Static | BindingFlags.NonPublic);
			FieldInfo pendingField = typeof(ModLevelRegistry).GetField("sPending", BindingFlags.Static | BindingFlags.NonPublic);
			FieldInfo activeField = typeof(ModLevelRegistry).GetField("sActiveDef", BindingFlags.Static | BindingFlags.NonPublic);
			List<ModLevelDefinition> levels = levelsField != null ? levelsField.GetValue(null) as List<ModLevelDefinition> : null;
			object oldPending = pendingField != null ? pendingField.GetValue(null) : null;
			object oldActive = activeField != null ? activeField.GetValue(null) : null;
			string oldCurrent = ModLevelRegistry.CurrentLevelId;
			// --mod-verify 在窗口/Graphics 启动前运行，此时分辨率常量尚未载入。
			// 只为地图几何补齐默认值，并在结束时恢复，避免影响后续 UI 自检的分辨率预期。
			int oldGridX = Constants.GRIDSIZEX, oldGridY = Constants.MAX_GRIDSIZEY;
			int oldLawnXMin = Constants.LAWN_XMIN, oldLawnYMin = Constants.LAWN_YMIN;
			int oldHighGround = Constants.HIGH_GROUND_HEIGHT;
			bool patchedConstants = oldGridX <= 0 || oldGridY <= 0 || oldLawnXMin <= 0 || oldLawnYMin <= 0 || oldHighGround <= 0;
			if (oldGridX <= 0) Constants.GRIDSIZEX = 9;
			if (oldGridY <= 0) Constants.MAX_GRIDSIZEY = 6;
			if (oldLawnXMin <= 0) Constants.LAWN_XMIN = 140;
			if (oldLawnYMin <= 0) Constants.LAWN_YMIN = 80;
			if (oldHighGround <= 0) Constants.HIGH_GROUND_HEIGHT = 30;

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MapSelfTest", typeof(ModMapSelfTest).Assembly)))
				{
					// ---- 0) 入口阶段注册：--mod-verify 的原生网格常量尚未载入 ----
					// 真实 MOD 的 OnModLoaded 也会在资源初始化前读取这里，不能只在
					// 下面的测试里补齐常量后才验证注册路径。
					int savedGridX = Constants.GRIDSIZEX, savedGridY = Constants.MAX_GRIDSIZEY;
					bool coldRegistrationWorked = false;
					try
					{
						Constants.GRIDSIZEX = 0;
						Constants.MAX_GRIDSIZEY = 0;
						ModMapDefinition cold = ModMapRegistry.Register(new ModMapDefinition { Id = "cold_constants", Columns = 7, Rows = 5 });
						coldRegistrationWorked = cold != null && cold.IsActive;
						ModMapRegistry.Unregister("cold_constants");
					}
					catch { coldRegistrationWorked = false; }
					finally
					{
						Constants.GRIDSIZEX = savedGridX;
						Constants.MAX_GRIDSIZEY = savedGridY;
					}
					Expect(coldRegistrationWorked && ModMapRegistry.GetMap("cold_constants") == null, "M00 register works before native grid constants are initialized and unregister cleans up");

					// ---- 1) 注册校验与快照 ----
					Expect(Throws<ArgumentNullException>(delegate { ModMapRegistry.Register(null); }), "M01 null map rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "" }); }), "M02 empty map id rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 0 }); }), "M03 zero columns rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 10 }); }), "M04 columns > 9 rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Rows = 0 }); }), "M05 zero rows rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Rows = 7 }); }), "M06 rows > 6 rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 2, Rows = 2, Cells = new ModMapCellType[] { ModMapCellType.Grass } }); }), "M07 cells length mismatch rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 1, Rows = 1, Cells = new ModMapCellType[] { (ModMapCellType)99 } }); }), "M08 unknown cell type rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 1, Rows = 1, Backdrop = (ModMapBackdrop)99 }); }), "M09 unknown backdrop rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 1, Rows = 1, BackgroundFrameIndex = -1 }); }), "M10 negative background frame rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "other:stolen", Columns = 1, Rows = 1 }); }), "M11 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = ":bad", Columns = 1, Rows = 1 }); }), "M12 malformed owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 1, Rows = 1, BackgroundArtId = "owner:" }); }), "M13 malformed background art id rejected");

					int readyCalls = 0;
					Board readyBoard = null;
					ModMapCellType[] sourceCells = new ModMapCellType[]
					{
						ModMapCellType.Grass, ModMapCellType.Dirt, ModMapCellType.Pool, ModMapCellType.Grass, ModMapCellType.Dirt, ModMapCellType.Pool, ModMapCellType.None,
						ModMapCellType.Pool, ModMapCellType.Pool, ModMapCellType.Pool, ModMapCellType.Pool, ModMapCellType.Pool, ModMapCellType.Pool, ModMapCellType.Pool,
						ModMapCellType.None, ModMapCellType.None, ModMapCellType.None, ModMapCellType.None, ModMapCellType.None, ModMapCellType.None, ModMapCellType.None
					};
					ModMapDefinition mixed = new ModMapDefinition
					{
						Id = "mixed", Name = "夜色庭院", Columns = 7, Rows = 3, Backdrop = ModMapBackdrop.Night, Cells = sourceCells,
						OnReady = delegate(object theBoard) { readyCalls++; readyBoard = theBoard as Board; }
					};
					ModMapDefinition registered = ModMapRegistry.Register(mixed);
					Expect(ReferenceEquals(registered, mixed) && mixed.IsActive && mixed.OwnerId == Owner && mixed.Id == Ns + "mixed", "M14 register normalizes id/owner and returns the same active definition");
					Expect(ModMapRegistry.GetMap("mixed") == mixed && ModMapRegistry.GetMap(Ns + "mixed") == mixed && ModMapRegistry.TryGetMap("mixed", out registered) && registered == mixed, "M15 lookup by local id and fully qualified id");
					Expect(Array.IndexOf(ModMapRegistry.GetMaps(), mixed) >= 0, "M16 GetMaps snapshot includes registered map");
					sourceCells[0] = ModMapCellType.Dirt;
					Expect(mixed.Cells != sourceCells && mixed.Cells.Length == 21 && mixed.Cells[0] == ModMapCellType.Grass, "M17 registration snapshots cells: mutating caller array has no effect");
					ModLevelDefinition hidden = FindHidden(levels, Ns + "mixed");
					Expect(hidden != null && hidden.BlankTemplate && hidden.SuppressZombieWaves && hidden.SkipSeedSelection && hidden.TemplateGameMode == 0 && CountHidden(levels, Ns + "mixed") == 1, "M18 registration creates one internal blank sandbox level");
					Expect(Throws<ArgumentException>(delegate
					{
						ModMapRegistry.Register(new ModMapDefinition { Id = "mixed", Columns = 10, Rows = 1 });
					}) && mixed.IsActive && ModMapRegistry.GetMap("mixed") == mixed, "M19 failed overwrite leaves the previous registration active");
					Expect(!ModMapRegistry.TryGetAppliedMap(null, out registered) && !ModMapRegistry.TryGetAppliedMap(new object(), out registered), "M20 null/non-board query is safe and reports no map");

					// ---- 2) 覆盖同 Id 与“一个定义实例只有一个登记” ----
					ModMapDefinition firstVersion = ModMapRegistry.Register(new ModMapDefinition { Id = "replace", Columns = 2, Rows = 1 });
					ModMapDefinition secondVersion = ModMapRegistry.Register(new ModMapDefinition { Id = "replace", Columns = 2, Rows = 1, Cells = new ModMapCellType[] { ModMapCellType.Pool, ModMapCellType.Pool } });
					Expect(!firstVersion.IsActive && secondVersion.IsActive && ModMapRegistry.GetMap("replace") == secondVersion && CountHidden(levels, Ns + "replace") == 1, "M21 same-id replacement keeps one hidden level and deactivates the old definition");
					Expect(ModMapRegistry.Unregister("replace") && !secondVersion.IsActive && ModMapRegistry.GetMap("replace") == null && FindHidden(levels, Ns + "replace") == null, "M22 unregister removes map and its hidden level");

					// ---- 3) 真实 ApplyPendingLevel 路径：地形、种植行、背景 ----
					Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
					board.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
					board.mGridSquareType = new GridSquareType[Constants.GRIDSIZEX, Constants.MAX_GRIDSIZEY];
					board.mPlantRow = new PlantRowType[Constants.MAX_GRIDSIZEY];
					ModLevelDefinition mixedHidden = FindHidden(levels, Ns + "mixed");
					Expect(pendingField != null && activeField != null && mixedHidden != null, "M23 hidden level and level lifecycle fixture are available");
					pendingField.SetValue(null, mixedHidden);
					ModLevelRegistry.ApplyPendingLevel(board);
					Expect(readyCalls == 1 && ReferenceEquals(readyBoard, board) && pendingField.GetValue(null) == null && ModLevelRegistry.CurrentLevelId == Ns + "mixed", "M24 ApplyPendingLevel runs OnReady once and clears pending state");
					ModMapDefinition applied;
					Expect(ModMapRegistry.TryGetAppliedMap(board, out applied) && applied == mixed, "M25 board is associated with the applied map");
					Expect(board.mGridSquareType[0, 0] == GridSquareType.GRIDSQUARE_GRASS && board.mGridSquareType[1, 0] == GridSquareType.GRIDSQUARE_DIRT && board.mGridSquareType[2, 0] == GridSquareType.GRIDSQUARE_POOL && board.mGridSquareType[4, 0] == GridSquareType.GRIDSQUARE_DIRT && board.mGridSquareType[6, 0] == GridSquareType.GRIDSQUARE_NONE, "M26 row-major terrain mapping: Grass/Dirt/Pool/None map to native grid square types");
					bool clearedOutside = true;
					for (int y = 0; y < Constants.MAX_GRIDSIZEY; y++)
						for (int x = 0; x < Constants.GRIDSIZEX; x++)
							if (x >= 7 || y >= 3) clearedOutside &= board.mGridSquareType[x, y] == GridSquareType.GRIDSQUARE_NONE;
					Expect(clearedOutside, "M27 unused columns/rows are cleared to GRIDSQUARE_NONE");
					Expect(board.mPlantRow[0] == PlantRowType.PLANTROW_NORMAL && board.mPlantRow[1] == PlantRowType.PLANTROW_POOL && board.mPlantRow[2] == PlantRowType.PLANTROW_DIRT && board.mPlantRow[3] == PlantRowType.PLANTROW_DIRT && board.mPlantRow[5] == PlantRowType.PLANTROW_DIRT, "M28 planting rows: mixed -> Normal, all Pool -> Pool, all None/outside -> Dirt");
					Expect(board.mBackground == BackgroundType.BACKGROUND_2_NIGHT && board.StageIsNight() && board.StageHasPool() && !board.StageHasRoof() && !board.StageHas6Rows(), "M29 backdrop theme and terrain-derived stage flags use map geometry");

					// ---- 4) 坐标换算（非屋顶行高 100） ----
					Expect(board.GridToPixelX(0, 0) == Constants.LAWN_XMIN && board.GridToPixelX(6, 0) == Constants.LAWN_XMIN + 6 * 80, "M30 logical columns map at the native 80px horizontal pitch");
					Expect(board.GridToPixelY(2, 0) == Constants.LAWN_YMIN && board.GridToPixelY(2, 1) == Constants.LAWN_YMIN + 100 && board.PixelToGridY(Constants.LAWN_XMIN + 2 * 80 + 5, Constants.LAWN_YMIN + 105) == 1, "M31 non-roof three-row map uses 100px row height and round-trips a sample point");
					Expect(board.PixelToGridX(Constants.LAWN_XMIN + 2 * 80, 0) == 2 && board.PixelToGridX(Constants.LAWN_XMIN - 1, 0) == -1 && board.PixelToGridX(Constants.LAWN_XMIN + 7 * 80, 0) == -1 && board.PixelToGridX(Constants.LAWN_XMIN + 8 * 80 + 5, 0) == -1, "M32 horizontal picking is limited to Columns");
					Expect(board.PixelToGridY(Constants.LAWN_XMIN, Constants.LAWN_YMIN - 1) == -1 && board.PixelToGridY(Constants.LAWN_XMIN, Constants.LAWN_YMIN + 3 * 100) == -1 && board.PixelToGridY(Constants.LAWN_XMIN, Constants.LAWN_YMIN + 2 * 100 + 5) == 2, "M33 vertical picking rejects above/outside rows and maps the last playable row");

					// ---- 5) 屋顶/泳池格主题、行高 85 与坐标 ----
					ModMapCellType[] roofCells = new ModMapCellType[54];
					for (int i = 0; i < roofCells.Length; i++) roofCells[i] = ModMapCellType.Grass;
					roofCells[2] = ModMapCellType.Roof;          // x=2, y=0
					roofCells[1 * 9 + 0] = ModMapCellType.Pool;  // x=0, y=1
					ModMapDefinition roof = ModMapRegistry.Register(new ModMapDefinition { Id = "roof_mix", Columns = 9, Rows = 6, Backdrop = ModMapBackdrop.Roof, Cells = roofCells });
					ModMapRegistry.ClearBoardState(board);
					Expect(!ModMapRegistry.TryGetAppliedMap(board, out applied), "M34 ClearBoardState detaches the previous map (called from Board.InitLevel)");
					pendingField.SetValue(null, FindHidden(levels, Ns + "roof_mix"));
					ModLevelRegistry.ApplyPendingLevel(board);
					Expect(readyCalls == 1 && ModMapRegistry.TryGetAppliedMap(board, out applied) && applied == roof, "M35 re-applying replaces active state; old OnReady is not called again");
					Expect(board.mBackground == BackgroundType.BACKGROUND_5_ROOF && board.mGridSquareType[2, 0] == GridSquareType.GRIDSQUARE_HIGH_GROUND && board.mGridSquareType[0, 1] == GridSquareType.GRIDSQUARE_POOL && board.mGridSquareType[3, 0] == GridSquareType.GRIDSQUARE_GRASS, "M36 mixed roof map stores per-cell HighGround/Pool/Grass types");
					Expect(board.StageHasRoof() && board.StageHasPool() && board.StageHas6Rows() && board.mPlantRow[0] == PlantRowType.PLANTROW_NORMAL && board.mPlantRow[1] == PlantRowType.PLANTROW_NORMAL, "M37 roof/scene and six-row flags combine backdrop theme and per-cell terrain");
					int roofTopGrass = board.GridToPixelY(4, 0);
					int roofCell = board.GridToPixelY(2, 0);
					int poolRow = board.GridToPixelY(0, 1);
					Expect(roofTopGrass == Constants.LAWN_YMIN + 10 && roofCell == Constants.LAWN_YMIN + 20 && poolRow == Constants.LAWN_YMIN + 175, "M38 roof maps use 85px rows, native slope, and HighGround cell offset");
					Expect(board.PixelToGridY(Constants.LAWN_XMIN + 4 * 80 + 5, Constants.LAWN_YMIN + 50) == 0 && board.PixelToGridY(Constants.LAWN_XMIN + 4 * 80 + 5, Constants.LAWN_YMIN + 120) == 1 && board.PixelToGridY(Constants.LAWN_XMIN + 5, Constants.LAWN_YMIN + 180) == 1, "M39 roof-aware vertical picking round-trips normal and sloped columns");

					// ---- 6) 清理快捷键/热重载入口：按 owner 一次注销全部地图 ----
					Expect(ModMapRegistry.UnregisterByOwner(Owner) >= 2 && !mixed.IsActive && !roof.IsActive && ModMapRegistry.GetMap("mixed") == null && ModMapRegistry.GetMap("roof_mix") == null && FindHidden(levels, Ns + "mixed") == null && FindHidden(levels, Ns + "roof_mix") == null, "M40 UnregisterByOwner removes every map and hidden level and deactivates definitions");
					Expect(ModMapRegistry.UnregisterByOwner(Owner) == 0 && !ModMapRegistry.Unregister("mixed") && ModMapRegistry.GetMaps().Length == 0, "M41 repeated/missing unregister is a harmless no-op");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
			}
			finally
			{
				try { ModMapRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModLevelRegistry.UnregisterByOwner(Owner); } catch { }
				try
				{
					if (pendingField != null) pendingField.SetValue(null, oldPending);
					if (activeField != null) activeField.SetValue(null, oldActive);
					ModLevelRegistry.CurrentLevelId = oldCurrent;
					if (patchedConstants)
					{
						Constants.GRIDSIZEX = oldGridX;
						Constants.MAX_GRIDSIZEY = oldGridY;
						Constants.LAWN_XMIN = oldLawnXMin;
						Constants.LAWN_YMIN = oldLawnYMin;
						Constants.HIGH_GROUND_HEIGHT = oldHighGround;
					}
				}
				catch { }
			}

			theReport.AppendLine("自定义地图 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (failed > 0 ? " [" + string.Join(", ", fails.ToArray()) + "]" : "（注册校验/快照/隐藏关卡/覆盖注销/地形网格/种植行/背景主题/坐标换算/屋顶斜坡/按归属清理）"));
			return failed == 0;
		}
	}
}
