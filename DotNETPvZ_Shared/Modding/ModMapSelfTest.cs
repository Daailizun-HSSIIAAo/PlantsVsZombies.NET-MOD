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
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = Constants.MOD_MAX_GRIDSIZEX + 1 }); }), "M04 columns > MOD_MAX_GRIDSIZEX rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Rows = 0 }); }), "M05 zero rows rejected");
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Rows = Constants.MOD_MAX_GRIDSIZEY + 1 }); }), "M06 rows > MOD_MAX_GRIDSIZEY rejected");
					ModMapDefinition wideTall = ModMapRegistry.Register(new ModMapDefinition { Id = "wide_tall", Columns = 10, Rows = 7, Backdrop = ModMapBackdrop.Night });
					Expect(wideTall.IsActive && wideTall.Columns == 10 && wideTall.Rows == 7 && wideTall.Backdrop == ModMapBackdrop.Night, "M06b 10x7 night map is supported beyond vanilla 9x6");
					ModMapRegistry.Unregister(wideTall.Id);
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 2, Rows = 2, RowHeight = -1 }); })
						&& Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 2, Rows = 2, RowHeight = 121 }); }), "M06c RowHeight outside 0..120 rejected");
					int[] ridgeOffsets = new int[9 * 7];
					int[] ridgeCols = new int[] { 0, 15, 30, 45, 60, 45, 30, 15, 0 };
					for (int ry = 0; ry < 7; ry++) for (int rx = 0; rx < 9; rx++) ridgeOffsets[ry * 9 + rx] = ridgeCols[rx];
					ModMapDefinition ridgeAuto = ModMapRegistry.Register(new ModMapDefinition { Id = "ridge_auto", Columns = 9, Rows = 7, Backdrop = ModMapBackdrop.Night, Slope = new ModMapSlope(ridgeOffsets) });
					Expect(ModMapRegistry.GetRowHeight(ridgeAuto.Id) == 64, "M06d 7-row sloped map auto row height accounts for visible design height and max downward slope");
					Expect(Math.Abs(ModMapRegistry.GetEntityScale(ridgeAuto.Id) - 0.8f) < 0.001f, "M06f entity scale auto-follows row height (64/80, capped at 1)");
					ModMapRegistry.Unregister(ridgeAuto.Id);
					// 真实 MOD 在分辨率常量载入前注册地图：LAWN_YMIN=0 曾把行高算成 75，
					// 使格位/小推车逐行下移、最后一行落到屏幕外；冷启动必须与载入后一致。
					int coldBH = Constants.BOARD_HEIGHT, coldYMin = Constants.LAWN_YMIN;
					float coldS = Constants.S;
					try
					{
						Constants.BOARD_HEIGHT = 0;
						Constants.S = 0f;
						Constants.LAWN_YMIN = 0;
						ModMapDefinition ridgeCold = ModMapRegistry.Register(new ModMapDefinition { Id = "ridge_cold", Columns = 9, Rows = 7, Backdrop = ModMapBackdrop.Night, Slope = new ModMapSlope(ridgeOffsets) });
						Expect(ModMapRegistry.GetRowHeight(ridgeCold.Id) == 64, "M06d2 7-row sloped map auto row height stays 64 before resolution constants load");
						ModMapRegistry.Unregister(ridgeCold.Id);
					}
					finally
					{
						Constants.BOARD_HEIGHT = coldBH;
						Constants.S = coldS;
						Constants.LAWN_YMIN = coldYMin;
					}
					ModMapDefinition ridgeManual = ModMapRegistry.Register(new ModMapDefinition { Id = "ridge_manual", Columns = 9, Rows = 7, RowHeight = 72 });
					Expect(ModMapRegistry.GetRowHeight(ridgeManual.Id) == 72, "M06e explicit RowHeight override is honored");
					Expect(Math.Abs(ModMapRegistry.GetEntityScale(ridgeManual.Id) - 0.9f) < 0.001f, "M06f2 explicit row height also updates auto entity scale (72/80)");
					ModMapRegistry.Unregister(ridgeManual.Id);
					Expect(Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 2, Rows = 2, EntityScale = 0.2f }); })
						&& Throws<ArgumentException>(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "bad", Columns = 2, Rows = 2, EntityScale = 2f }); }), "M06g EntityScale outside 0.4..1.5 rejected");
					ModMapDefinition ridgeScaleOverride = ModMapRegistry.Register(new ModMapDefinition { Id = "ridge_scale", Columns = 9, Rows = 7, RowHeight = 64, EntityScale = 0.9f });
					Expect(Math.Abs(ModMapRegistry.GetEntityScale(ridgeScaleOverride.Id) - 0.9f) < 0.001f, "M06h explicit EntityScale override is honored");
					ModMapRegistry.Unregister(ridgeScaleOverride.Id);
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
						ModMapRegistry.Register(new ModMapDefinition { Id = "mixed", Columns = Constants.MOD_MAX_GRIDSIZEX + 1, Rows = 1 });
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
					board.mGridSquareType = new GridSquareType[Constants.MOD_MAX_GRIDSIZEX, Constants.MOD_MAX_GRIDSIZEY];
					board.mPlantRow = new PlantRowType[Constants.MOD_MAX_GRIDSIZEY];
					ModLevelDefinition mixedHidden = FindHidden(levels, Ns + "mixed");
					Expect(pendingField != null && activeField != null && mixedHidden != null, "M23 hidden level and level lifecycle fixture are available");
					pendingField.SetValue(null, mixedHidden);
					ModLevelRegistry.ApplyPendingLevel(board);
					Expect(readyCalls == 1 && ReferenceEquals(readyBoard, board) && pendingField.GetValue(null) == null && ModLevelRegistry.CurrentLevelId == Ns + "mixed", "M24 ApplyPendingLevel runs OnReady once and clears pending state");
					ModLevelDefinition plainCustom = new ModLevelDefinition { Id = Ns + "plain_custom", Name = "Plain", Category = ModLevelCategory.MiniGame };
					pendingField.SetValue(null, plainCustom);
					ModLevelRegistry.ApplyPendingMapEarly(board);
					Expect(ReferenceEquals(pendingField.GetValue(null), plainCustom) && readyCalls == 1, "M24a ApplyPendingMapEarly leaves non-map custom levels pending for StartLevel");
					pendingField.SetValue(null, mixedHidden);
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
					// 过场动画前应用（InitLevel 末尾）：自定义地图的地形与主题背景无需等到 StartLevel。
					ModMapRegistry.ClearBoardState(board);
					pendingField.SetValue(null, mixedHidden);
					ModLevelRegistry.ApplyPendingMapEarly(board);
					Expect(readyCalls == 2 && pendingField.GetValue(null) == null && ModMapRegistry.TryGetAppliedMap(board, out applied) && applied == mixed && board.mBackground == BackgroundType.BACKGROUND_2_NIGHT && board.mGridSquareType[2, 0] == GridSquareType.GRIDSQUARE_POOL, "M39a ApplyPendingMapEarly applies custom map terrain and backdrop before level intro");

					// 7 行地图应用后第 7 行（索引 6）必须可种植、可生成小推车，第 8 行保持 DIRT。
					ModMapDefinition sevenRows = ModMapRegistry.Register(new ModMapDefinition { Id = "seven_rows", Columns = 9, Rows = 7, Backdrop = ModMapBackdrop.Night });
					ModLevelDefinition sevenHidden = FindHidden(levels, Ns + "seven_rows");
					board.mPlantRow[6] = PlantRowType.PLANTROW_DIRT;
					board.mGridSquareType[0, 6] = GridSquareType.GRIDSQUARE_DIRT;
					pendingField.SetValue(null, sevenHidden);
					ModLevelRegistry.ApplyPendingLevel(board);
					Expect(board.mPlantRow[6] == PlantRowType.PLANTROW_NORMAL && board.mPlantRow[7] == PlantRowType.PLANTROW_DIRT && board.mGridSquareType[0, 6] == GridSquareType.GRIDSQUARE_GRASS, "M39b 7-row map marks the 7th row playable for lawn mowers and leaves row 8 dirt");
					Expect(Math.Abs(ModMapRegistry.GetEntityScale(board) - Math.Min(1f, ModMapRegistry.GetRowHeight(sevenRows.Id) / 80f)) < 0.001f, "M39d applied custom map exposes row-height-proportional entity scale");
					Expect(CutScene.TimeLawnMowerStart.Length >= Constants.MOD_MAX_GRIDSIZEY && CutScene.TimeLawnMowerStart[6] > 0
						&& CutScene.TimeLawnMowerStart[7] > 0, "M39c intro cutscene schedules lawn mower roll-in for rows 7 and 8");
					ModMapRegistry.Unregister(sevenRows.Id);
					activeField.SetValue(null, oldActive);

					// ---- 5b) 地图坡度（显式每格偏移 + 原版屋顶纳入同一模型） ----
					ModMapSlope roofPreset = ModMapSlope.Roof();
					Expect(roofPreset.Columns == 9 && roofPreset.Rows == 5 && roofPreset.CellYOffsets != null && roofPreset.CellYOffsets.Length == 45
						&& roofPreset.GetCellYOffset(0, 0) == 90 && roofPreset.GetCellYOffset(4, 0) == 10 && roofPreset.GetCellYOffset(5, 0) == -10 && roofPreset.GetCellYOffset(8, 4) == -10,
						"M42 ModMapSlope.Roof matches vanilla roof column offsets (90..10, -10 from col 5)");
					ModMapSlope uniformSlope = ModMapSlope.Uniform(3, 2, -7);
					ModMapSlope colSlope = ModMapSlope.FromColumns(4, 2, new int[] { 40, 30, 20, 10 });
					ModMapSlope clonedSlope = colSlope.Clone();
					clonedSlope.CellYOffsets[0] = 999;
					Expect(uniformSlope.CellYOffsets.Length == 6 && uniformSlope.GetCellYOffset(2, 1) == -7 && colSlope.GetCellYOffset(2, 1) == 20 && colSlope.GetCellYOffset(3, 0) == 10 && colSlope.GetCellYOffset(0, 0) == 40 && clonedSlope.GetCellYOffset(0, 0) == 999, "M43 slope factories Uniform/FromColumns and Clone array independence");
					Expect(Throws<ArgumentException>(delegate
					{
						ModMapRegistry.Register(new ModMapDefinition { Id = "bad_slope", Columns = 3, Rows = 2, Slope = new ModMapSlope(new int[] { 1, 2 }) });
					}) && ModMapRegistry.GetMap("bad_slope") == null, "M44 Slope CellYOffsets length mismatch rejected without leaving registration");
					ModMapDefinition zeroSlopeMap = ModMapRegistry.Register(new ModMapDefinition { Id = "zero_slope", Columns = 2, Rows = 2, Slope = new ModMapSlope() });
					Expect(zeroSlopeMap.IsActive && zeroSlopeMap.Slope != null && zeroSlopeMap.Slope.CellYOffsets != null && zeroSlopeMap.Slope.CellYOffsets.Length == 4 && zeroSlopeMap.Slope.GetCellYOffset(0, 0) == 0, "M45 explicit null-offset slope is normalized to an all-zero snapshot");
					ModMapRegistry.Unregister("zero_slope");

					ModMapCellType[] slopeCells = new ModMapCellType[15];
					for (int i = 0; i < slopeCells.Length; i++) slopeCells[i] = ModMapCellType.Grass;
					ModMapSlope callerSlope = ModMapSlope.FromColumns(5, 3, new int[] { 40, 30, 20, 10, 0 });
					ModMapDefinition slopeMap = ModMapRegistry.Register(new ModMapDefinition
					{
						Id = "ramp", Name = "缓坡草坪", Columns = 5, Rows = 3, Backdrop = ModMapBackdrop.Day,
						Cells = slopeCells, Slope = callerSlope
					});
					callerSlope.CellYOffsets[0] = 999;
					ModMapRegistry.ClearBoardState(board);
					pendingField.SetValue(null, FindHidden(levels, Ns + "ramp"));
					ModLevelRegistry.ApplyPendingLevel(board);
					Expect(ModMapSlopeApi.HasSlope(board) && !board.StageHasRoof() && !board.StageHas6Rows() && board.mBackground == BackgroundType.BACKGROUND_1_DAY
						&& ModMapSlopeApi.GetCellYOffset(board, 1, 2) == 20 && ModMapSlopeApi.GetCellYOffset(board, 2, 0) == 40
						&& board.GridToPixelY(2, 1) == Constants.LAWN_YMIN + 100 + 20 && board.GridToPixelY(0, 2) == Constants.LAWN_YMIN + 200 + 40,
						"M46 explicit slope map (non-roof backdrop) applies per-cell offsets to GridToPixelY without enabling roof rules");
					Expect(ModMapSlopeApi.GetCellYOffset(board, 0, 0) == 40 && ModMapSlopeApi.GetCellYOffset(board, 3, 0) == 0
						&& ModMapSlopeApi.GetCellYOffset(board, -1, 0) == 0 && ModMapSlopeApi.GetCellYOffset(board, 0, 5) == 0
						&& !ModMapSlopeApi.HasSlope(null) && !ModMapSlopeApi.HasSlope(new object()) && ModMapSlopeApi.GetCellYOffset(null, 0, 0) == 0
						&& !ModMapSlopeApi.TryGetSlope(null, out roofPreset),
						"M47 slope snapshots isolate caller arrays; cell queries clamp-free and invalid inputs are safe");
					ModMapSlope snapshotSlope;
					bool gotSnapshot = ModMapSlopeApi.TryGetSlope(board, out snapshotSlope);
					bool snapshotOk = gotSnapshot && snapshotSlope != null && snapshotSlope.Columns == 5 && snapshotSlope.Rows == 3
						&& snapshotSlope.CellYOffsets.Length == 15 && snapshotSlope.GetCellYOffset(0, 0) == 40 && snapshotSlope.GetCellYOffset(2, 1) == 20;
					if (snapshotOk) snapshotSlope.CellYOffsets[0] = 777;
					Expect(snapshotOk && ModMapSlopeApi.GetCellYOffset(board, 0, 0) == 40 && slopeMap.IsActive && slopeMap.OwnerId == Owner, "M48 TryGetSlope returns an independent effective profile snapshot");

					float leftEdge = Constants.LAWN_XMIN;
					float rampMid = ModMapSlopeApi.GetRowYOffset(board, 1, leftEdge + 40f);
					float rampCol1 = ModMapSlopeApi.GetRowYOffset(board, 1, leftEdge + 80f);
					float rampLeft = ModMapSlopeApi.GetRowYOffset(board, 1, leftEdge - 80f);
					float rampPast = ModMapSlopeApi.GetRowYOffset(board, 1, leftEdge + 4 * 80f + 100f);
					float rowY = ModMapSlopeApi.GetRowDesignY(board, 1, leftEdge + 40f);
					Expect(Math.Abs(rampMid - 35f) < 0.01f && Math.Abs(rampCol1 - 30f) < 0.01f && Math.Abs(rampLeft - 50f) < 0.01f && Math.Abs(rampPast - 0f) < 0.01f
						&& Math.Abs(rowY - (Constants.LAWN_YMIN + 100 + 35)) < 0.01f && Math.Abs(board.GetPosYBasedOnRow(leftEdge + 40f, 1) - rowY) < 0.01f,
						"M49 continuous row slope interpolates cell offsets, extrapolates on the left and holds last column on the right");

					int slopeCol = 2;
					int slopeX = Constants.LAWN_XMIN + slopeCol * 80 + 5;
					int row1Top = Constants.LAWN_YMIN + 100 + 20;
					Expect(board.PixelToGridY(slopeX, row1Top) == 1 && board.PixelToGridY(slopeX, row1Top - 1) == 0
						&& board.PixelToGridY(slopeX, row1Top - 101) == -1 && board.PixelToGridY(slopeX, Constants.LAWN_YMIN + 200 + 20) == 2
						&& board.PixelToGridY(slopeX, Constants.LAWN_YMIN + 300 + 20) == -1,
						"M50 explicit slope vertical picking inverts the drawn cell bands per column");
					TPoint[] rampCel = board.GetCelPosition(2, 1);
					Expect(rampCel[0].mX == board.GridToPixelX(2, 1) && rampCel[0].mY == board.GridToPixelY(2, 1)
						&& rampCel[2].mX == rampCel[0].mX + 80 && rampCel[2].mY == rampCel[0].mY + 100,
						"M51 cel highlight quad follows explicit slope cell top and map row height");

					// 原版屋顶接入同一坡度模型（无自定义地图，直接原版屋顶关卡）。
					Board vanillaRoof = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
					vanillaRoof.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
					vanillaRoof.mGridSquareType = new GridSquareType[Constants.MOD_MAX_GRIDSIZEX, Constants.MOD_MAX_GRIDSIZEY];
					vanillaRoof.mPlantRow = new PlantRowType[Constants.MOD_MAX_GRIDSIZEY];
					for (int gx = 0; gx < Constants.GRIDSIZEX; gx++)
						for (int gy = 0; gy < Constants.MAX_GRIDSIZEY; gy++)
							vanillaRoof.mGridSquareType[gx, gy] = GridSquareType.GRIDSQUARE_GRASS;
					vanillaRoof.mBackground = BackgroundType.BACKGROUND_5_ROOF;
					ModMapRegistry.ClearBoardState(vanillaRoof);
					ModMapSlope roofProfile;
					bool roofHasSlope = ModMapSlopeApi.HasSlope(vanillaRoof) && ModMapSlopeApi.TryGetSlope(vanillaRoof, out roofProfile) && roofProfile != null && roofProfile.Columns == 9 && roofProfile.Rows == 5 && roofProfile.CellYOffsets.Length == 45;
					Expect(roofHasSlope && ModMapSlopeApi.GetCellYOffset(vanillaRoof, 0, 0) == 90 && ModMapSlopeApi.GetCellYOffset(vanillaRoof, 0, 4) == 10
						&& ModMapSlopeApi.GetCellYOffset(vanillaRoof, 0, 5) == -10 && ModMapSlopeApi.GetCellYOffset(vanillaRoof, 0, 8) == -10 && ModMapSlopeApi.GetCellYOffset(vanillaRoof, 5, 0) == 0,
						"M52 vanilla roof exposes the same 9x5 slope profile through ModMapSlopeApi");
					Expect(vanillaRoof.GridToPixelY(2, 1) == Constants.LAWN_YMIN + 85 + 50 && vanillaRoof.GridToPixelY(6, 3) == Constants.LAWN_YMIN + 3 * 85 - 10,
						"M53 vanilla roof GridToPixelY uses the shared roof slope offsets (col2=50, col6=-10)");
					Expect(vanillaRoof.PixelToGridY(Constants.LAWN_XMIN + 2 * 80 + 5, Constants.LAWN_YMIN + 85 + 40 + 5) == 1
						&& Math.Abs(ModMapSlopeApi.GetRowDesignY(vanillaRoof, 1, Constants.LAWN_XMIN) - (1 * 85 + Constants.LAWN_YMIN + 90)) < 0.01f
						&& Math.Abs(ModMapSlopeApi.GetRowYOffset(vanillaRoof, 1, 0f) - 125f) < 0.01f
						&& Math.Abs(vanillaRoof.GetPosYBasedOnRow(Constants.LAWN_XMIN, 1) - ModMapSlopeApi.GetRowDesignY(vanillaRoof, 1, Constants.LAWN_XMIN)) < 0.01f,
						"M54 vanilla roof picking bias and continuous ramp ((440+room-x)*0.25 at col0 edge and off-screen left) are preserved");

					ModMapDefinition explicitRoof = ModMapRegistry.Register(new ModMapDefinition
					{
						Id = "flat_roof", Columns = 3, Rows = 2, Backdrop = ModMapBackdrop.Roof,
						Slope = ModMapSlope.Uniform(3, 2, 5)
					});
					ModMapRegistry.ClearBoardState(board);
					pendingField.SetValue(null, FindHidden(levels, Ns + "flat_roof"));
					ModLevelRegistry.ApplyPendingLevel(board);
					Expect(explicitRoof.IsActive && ModMapSlopeApi.HasSlope(board) && ModMapSlopeApi.GetCellYOffset(board, 0, 0) == 5 && board.GridToPixelY(0, 0) == Constants.LAWN_YMIN + 5
						&& board.StageHasRoof(), "M55 explicit Slope replaces the automatic roof slope while roof gameplay rules remain active");

					// M56 坡度感知拾取：魔法版/通用 TryPickCell 与可见格位矩形（GetCellBounds，即选择框）完全一致。
					// 用带显式坡度且被应用过的斜坡地图（前面已切到 flat_roof；重新注册 ramp 应用一次）。
					ModMapRegistry.ClearBoardState(board);
					pendingField.SetValue(null, FindHidden(levels, Ns + "ramp"));
					ModLevelRegistry.ApplyPendingLevel(board);
					int rcx, rcy, rcw, rch; ModNativeWorldApi.GetCellBounds(board, 1, 2, out rcx, out rcy, out rcw, out rch);
					int pickRow, pickCol;
					bool rampPickCenter = ModNativeWorldApi.TryPickCell(board, rcx + rcw / 2, rcy + rch / 2, out pickRow, out pickCol) && pickRow == 1 && pickCol == 2;
					bool rampPickTop = ModNativeWorldApi.TryPickCell(board, rcx, rcy, out pickRow, out pickCol) && pickRow == 1 && pickCol == 2;
					bool rampPickBottom = ModNativeWorldApi.TryPickCell(board, rcx + rcw - 1, rcy + rch - 1, out pickRow, out pickCol) && pickRow == 1 && pickCol == 2;
					int r0x, r0y, r0w, r0h; ModNativeWorldApi.GetCellBounds(board, 0, 0, out r0x, out r0y, out r0w, out r0h);
					bool rampPickOutY = !ModNativeWorldApi.TryPickCell(board, r0x + r0w / 2, r0y - 5, out pickRow, out pickCol);
					bool rampPickOutX = !ModNativeWorldApi.TryPickCell(board, r0x - 5, r0y + r0h / 2, out pickRow, out pickCol);
					Expect(rampPickCenter && rampPickTop && rampPickBottom && rampPickOutY && rampPickOutX
						&& board.GridToPixelY(2, 1) == Constants.LAWN_YMIN + 100 + 20,
						"M56 slope-aware cell picking matches visible cell rect on explicit slope map (center/corners/outside)");

					// M57 原版屋顶：旧式 PixelToGridY 底部偏差 10px 不再让魔法版选偏，TryPickCell 以可见格位矩形为准。
					int vrx, vry, vrw, vrh; ModNativeWorldApi.GetCellBounds(vanillaRoof, 1, 2, out vrx, out vry, out vrw, out vrh);
					bool roofPickCenter = ModNativeWorldApi.TryPickCell(vanillaRoof, vrx + vrw / 2, vry + vrh / 2, out pickRow, out pickCol) && pickRow == 1 && pickCol == 2;
					bool roofPickTop = ModNativeWorldApi.TryPickCell(vanillaRoof, vrx, vry, out pickRow, out pickCol) && pickRow == 1 && pickCol == 2;
					bool roofPickBottom = ModNativeWorldApi.TryPickCell(vanillaRoof, vrx + vrw - 1, vry + vrh - 1, out pickRow, out pickCol) && pickRow == 1 && pickCol == 2;
					Expect(roofPickCenter && roofPickTop && roofPickBottom, "M57 TryPickCell stays consistent with visible cell rect on vanilla roof despite legacy PixelToGridY bias");

					// M58 直射子弹坡度规则：下坡跟随地面下降；上坡不抬升并沿用屋顶阈值撞坡消失（原生/僵尸/自定义统一当前帧阈值）。
					float gyLeft = ModMapSlopeApi.GetRowDesignY(board, 1, Constants.LAWN_XMIN + 80f);
					float gyRight = ModMapSlopeApi.GetRowDesignY(board, 1, Constants.LAWN_XMIN + 160f);
					float deltaRight = gyRight - gyLeft; // 该斜坡向右升高（Y 减小），向左下降（Y 增大）
					float deltaLeft = -deltaRight;
					bool followDown = ModProjectileSlopeRules.ComputeFollowDelta(ProjectileMotion.MOTION_STRAIGHT, deltaLeft) == deltaLeft
						&& ModProjectileSlopeRules.ComputeFollowDelta(ProjectileMotion.MOTION_BACKWARDS, deltaLeft) == deltaLeft
						&& ModProjectileSlopeRules.ComputeFollowDelta(ProjectileMotion.MOTION_PUFF, deltaLeft) == deltaLeft;
					bool noFollowUp = ModProjectileSlopeRules.ComputeFollowDelta(ProjectileMotion.MOTION_STRAIGHT, deltaRight) == 0f
						&& ModProjectileSlopeRules.ComputeFollowDelta(ProjectileMotion.MOTION_LOBBED, deltaLeft) == 0f;
					bool hitSlope = ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_BACKWARDS, ProjectileType.PROJECTILE_ZOMBIE_PEA, 10f, true, deltaRight)
						&& ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_STRAIGHT, (ProjectileType)9000, 10f, true, deltaRight)
						&& ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_STRAIGHT, ProjectileType.PROJECTILE_PEA, 10f, true, deltaRight)
						&& ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_STRAIGHT, ProjectileType.PROJECTILE_SNOWPEA, 10f, true, deltaRight)
						&& !ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_BACKWARDS, ProjectileType.PROJECTILE_ZOMBIE_PEA, 40f, true, deltaRight)
						&& !ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_BACKWARDS, ProjectileType.PROJECTILE_ZOMBIE_PEA, 10f, false, deltaRight)
						&& !ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_BACKWARDS, ProjectileType.PROJECTILE_ZOMBIE_PEA, 10f, true, deltaLeft)
						&& !ModProjectileSlopeRules.ShouldHitSlope(ProjectileMotion.MOTION_STRAIGHT, ProjectileType.PROJECTILE_PEA, 40f, true, deltaRight);
					Expect(deltaRight < 0f && deltaLeft > 0f && followDown && noFollowUp && hitSlope,
						"M58 straight projectiles descend along downhill slope and vanish on uphill slope with unified current-frame threshold");

					// M62 方案 B 阈值对齐：原生与僵尸/自定义直射弹共用 28px（孢子/星星沿用原版），
					//     抛射弹落地阈值折算为相对当前帧影子地面线的高度：平地等价 mPosZ，高发射点自动补偿高度差。
					bool unifiedThreshold = ModProjectileSlopeRules.GetHighGroundThreshold(ProjectileType.PROJECTILE_PEA) == 28f
						&& ModProjectileSlopeRules.GetHighGroundThreshold(ProjectileType.PROJECTILE_SNOWPEA) == 28f
						&& ModProjectileSlopeRules.GetHighGroundThreshold(ProjectileType.PROJECTILE_ZOMBIE_PEA) == 28f
						&& ModProjectileSlopeRules.GetHighGroundThreshold((ProjectileType)9000) == 28f
						&& ModProjectileSlopeRules.GetHighGroundThreshold(ProjectileType.PROJECTILE_PUFF) == 0f
						&& ModProjectileSlopeRules.GetHighGroundThreshold(ProjectileType.PROJECTILE_STAR) == 23f;
					bool lobThresholdAligned = ModProjectileSlopeRules.ComputeGroundRelativeZ(-25f, ModProjectileSlopeRules.FlatShadowRelativeHeight) == -25f
						&& ModProjectileSlopeRules.ComputeGroundRelativeZ(-25f, ModProjectileSlopeRules.FlatShadowRelativeHeight + 100f) == -125f
						&& ModProjectileSlopeRules.ComputeGroundRelativeZ(75f, ModProjectileSlopeRules.FlatShadowRelativeHeight + 100f) == -25f;
					Expect(unifiedThreshold && lobThresholdAligned,
						"M62 unified straight slope threshold and ground-relative lob landing threshold alignment");

					// M59 非沙盒地图：IsSandbox = false 时隐藏关卡启用选卡与波次调度，且仍由 OnReady 覆盖地形。
					ModMapDefinition playableMap = ModMapRegistry.Register(new ModMapDefinition
					{
						Id = "playable", Name = "可玩怪坡", Columns = 3, Rows = 2, IsSandbox = false,
						OnReady = delegate(object theBoard) { readyCalls++; readyBoard = theBoard as Board; }
					});
					ModLevelDefinition playableHidden = FindHidden(levels, Ns + "playable");
					Expect(playableMap.IsActive && playableHidden != null && playableHidden.Hidden
						&& !playableHidden.BlankTemplate && !playableHidden.SuppressZombieWaves
						&& !playableHidden.SkipSeedSelection
						&& playableHidden.TemplateGameMode == (int)GameMode.GAMEMODE_QUICKPLAY_3,
						"M59 playable template mode enables seed selection and natural waves without conveyor belt on map hidden level");
					int beforeReady = readyCalls;
					pendingField.SetValue(null, playableHidden);
					ModLevelRegistry.ApplyPendingMapEarly(board);
					Expect(readyCalls == beforeReady + 1 && ReferenceEquals(readyBoard, board)
						&& ModMapRegistry.TryGetAppliedMap(board, out applied) && applied == playableMap
						&& pendingField.GetValue(null) == null,
						"M59a playable map still applies terrain and OnReady before the intro cutscene");
					Expect(ModLevelRegistry.CurrentLevelId == Ns + "playable"
						&& !ModLevelRegistry.IsCurrentLevelBlankTemplate()
						&& !ModLevelRegistry.IsCurrentLevelSkipSeedSelection()
						&& !ModLevelRegistry.IsZombieWaveSpawningSuppressed(board),
						"M59b playable map keeps level identity, seed selection and natural waves enabled");
					int[] allowedTypes;
					string ruleOwner;
					ModLevelSpawnApi.SetAllowedZombieTypes(playableMap.Id, new int[] { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_TRAFFIC_CONE });
					Expect(ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(playableMap.Id, out allowedTypes, out ruleOwner)
						&& allowedTypes != null && allowedTypes.Length == 2 && allowedTypes[0] == (int)ZombieType.ZOMBIE_NORMAL,
						"M59c allowed zombie types can be set explicitly by map id");
					ModLevelSpawnApi.ClearAllowedZombieTypes(playableMap.Id);

					// M60 覆盖注册回退到默认沙盒时同步恢复沙盒标志。
					ModMapDefinition sandboxAgain = ModMapRegistry.Register(new ModMapDefinition
					{
						Id = "playable", Columns = 3, Rows = 2
					});
					ModLevelDefinition sandboxHidden = FindHidden(levels, Ns + "playable");
					Expect(sandboxAgain.IsActive && !playableMap.IsActive && sandboxHidden != null
						&& ReferenceEquals(sandboxHidden, playableHidden)
						&& sandboxHidden.BlankTemplate && sandboxHidden.SuppressZombieWaves
						&& sandboxHidden.SkipSeedSelection && sandboxHidden.TemplateGameMode == 0,
						"M60 re-registering with default sandbox restores blank sandbox flags");

					// M61 空白模板本身不禁止自然波次，仅 SuppressZombieWaves=true 时抑制。
					string prevLevelId = ModLevelRegistry.CurrentLevelId;
					try
					{
						ModLevelDefinition blankNatural = ModLevelRegistry.Register(new ModLevelDefinition { Id = Ns + "blank_natural", Name = "空白自然出怪", Category = ModLevelCategory.MiniGame, BlankTemplate = true });
						ModLevelDefinition blankSuppressed = ModLevelRegistry.Register(new ModLevelDefinition { Id = Ns + "blank_suppressed", Name = "空白禁怪", Category = ModLevelCategory.MiniGame, BlankTemplate = true, SuppressZombieWaves = true });
						ModLevelRegistry.CurrentLevelId = blankNatural.Id;
						Expect(ModLevelRegistry.IsCurrentLevelBlankTemplate() && !ModLevelRegistry.IsZombieWaveSpawningSuppressed(board),
							"M61 blank template without SuppressZombieWaves allows natural wave spawning");
						ModLevelRegistry.CurrentLevelId = blankSuppressed.Id;
						Expect(ModLevelRegistry.IsCurrentLevelBlankTemplate() && ModLevelRegistry.IsZombieWaveSpawningSuppressed(board),
							"M61a blank template with SuppressZombieWaves suppresses wave spawning");
					}
					finally { ModLevelRegistry.CurrentLevelId = prevLevelId; }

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

			theReport.AppendLine("自定义地图 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (failed > 0 ? " [" + string.Join(", ", fails.ToArray()) + "]" : "（注册校验/快照/隐藏关卡/覆盖注销/地形网格/种植行/背景主题/坐标换算/屋顶斜坡/坡度高程与原版屋顶统一/按归属清理）"));
			return failed == 0;
		}
	}
}
