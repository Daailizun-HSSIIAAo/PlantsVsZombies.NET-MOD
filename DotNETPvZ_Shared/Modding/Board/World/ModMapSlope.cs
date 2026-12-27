// ============================================================================
// 地图坡度（ModMapSlope / ModMapSlopeApi）
// * 地图按格声明垂直偏移（设计像素，正数向下/屏幕下方），实现类似原版屋顶的斜坡、
//   阶梯高台或任意起伏；
// * 原版屋顶 / 屋顶 Boss 也纳入同一套坡度模型，可通过 ModMapSlopeApi 查询；
// * 引擎的 GridToPixelY / PixelToGridY / GetPosYBasedOnRow / 格位高亮自动应用坡度，
//   植物、僵尸、小推车、子弹与其他 MOD 无需各自硬编码屋顶公式；
// * 每格偏移按列左边界线性插值即可得到连续坡度，供沿地面移动的对象使用。
// ============================================================================
using System;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>
	/// 地图坡度定义：每格相对平坦网格的垂直偏移（设计像素，正数向下/屏幕下方）。
	/// CellYOffsets 按行优先存放，索引为 y * Columns + x；长度必须等于地图的 Columns * Rows。
	/// Columns / Rows 由 Register 规范化填写，调用方可不必手动设置。
	/// </summary>
	public sealed class ModMapSlope
	{
		/// <summary>行优先每格垂直偏移（设计像素，正数向下）；null 表示全 0。</summary>
		public int[] CellYOffsets;
		public int Columns;
		public int Rows;

		public ModMapSlope()
		{
		}

		public ModMapSlope(int[] theCellYOffsets)
		{
			this.CellYOffsets = theCellYOffsets;
		}

		/// <summary>按当前 Columns/Rows 读取某格偏移；数组缺失或越界返回 0。</summary>
		public int GetCellYOffset(int theCol, int theRow)
		{
			if (this.CellYOffsets == null || this.Columns <= 0 || theCol < 0 || theRow < 0) return 0;
			int index = theRow * this.Columns + theCol;
			return index >= 0 && index < this.CellYOffsets.Length ? this.CellYOffsets[index] : 0;
		}

		/// <summary>深拷贝（数组独立）。</summary>
		public ModMapSlope Clone()
		{
			ModMapSlope copy = new ModMapSlope();
			copy.Columns = this.Columns;
			copy.Rows = this.Rows;
			copy.CellYOffsets = this.CellYOffsets != null ? (int[])this.CellYOffsets.Clone() : null;
			return copy;
		}

		/// <summary>所有格子使用同一垂直偏移（整体上下平移，不是斜坡）。</summary>
		public static ModMapSlope Uniform(int theColumns, int theRows, int theYOffset)
		{
			int cols = theColumns < 1 ? 1 : theColumns;
			int rows = theRows < 1 ? 1 : theRows;
			int[] offsets = new int[cols * rows];
			for (int i = 0; i < offsets.Length; i++) offsets[i] = theYOffset;
			ModMapSlope slope = new ModMapSlope(offsets);
			slope.Columns = cols;
			slope.Rows = rows;
			return slope;
		}

		/// <summary>按列生成坡度：第 c 列所有行共用 ColumnYOffsets[c] + BaseOffset；列数不足按最后一列延续。</summary>
		public static ModMapSlope FromColumns(int theColumns, int theRows, int[] theColumnYOffsets, int theBaseOffset)
		{
			int cols = theColumns < 1 ? 1 : theColumns;
			int rows = theRows < 1 ? 1 : theRows;
			int[] offsets = new int[cols * rows];
			int lastColOffset = theColumnYOffsets != null && theColumnYOffsets.Length > 0 ? theColumnYOffsets[theColumnYOffsets.Length - 1] : 0;
			for (int y = 0; y < rows; y++)
			{
				for (int x = 0; x < cols; x++)
				{
					int colOffset = theColumnYOffsets != null && x < theColumnYOffsets.Length ? theColumnYOffsets[x] : lastColOffset;
					offsets[y * cols + x] = colOffset + theBaseOffset;
				}
			}
			ModMapSlope slope = new ModMapSlope(offsets);
			slope.Columns = cols;
			slope.Rows = rows;
			return slope;
		}

		public static ModMapSlope FromColumns(int theColumns, int theRows, int[] theColumnYOffsets)
		{
			return FromColumns(theColumns, theRows, theColumnYOffsets, 0);
		}

		/// <summary>原版屋顶每列坡度偏移（已包含屋顶 -10 基线）：第 0 列 90、第 4 列 10、第 5 列起 -10。</summary>
		public static int RoofColumnOffset(int theCol)
		{
			if (theCol < 0) return 0;
			return (theCol < 5 ? (5 - theCol) * 20 : 0) - 10;
		}

		/// <summary>原版屋顶坡度（每列 RoofColumnOffset，所有行相同）。</summary>
		public static ModMapSlope Roof()
		{
			return Roof(9, 5);
		}

		public static ModMapSlope Roof(int theColumns, int theRows)
		{
			int cols = theColumns < 1 ? 1 : theColumns;
			int rows = theRows < 1 ? 1 : theRows;
			int[] offsets = new int[cols * rows];
			for (int y = 0; y < rows; y++)
			{
				for (int x = 0; x < cols; x++)
					offsets[y * cols + x] = RoofColumnOffset(x);
			}
			ModMapSlope slope = new ModMapSlope(offsets);
			slope.Columns = cols;
			slope.Rows = rows;
			return slope;
		}
	}

	/// <summary>
	/// 坡度查询 API：统一面向原版屋顶与自定义地图坡度，供其他 MOD 对齐绘制、命中与移动。
	/// 所有坐标均为设计像素（原版 Board.GridToPixelX/Y 坐标系）；需要屏幕/800x480 坐标时
	/// 配合 ModNativeWorldApi.DesignToScreenX/Y 使用。
	/// </summary>
	public static class ModMapSlopeApi
	{
		/// <summary>该棋盘是否存在有效坡度（原版屋顶/屋顶 Boss、自定义屋顶默认坡度或显式非零坡度）。</summary>
		public static bool HasSlope(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return false;
			return ModMapSlopeRuntime.Resolve(board).IsSloped;
		}

		/// <summary>
		/// 获取该棋盘当前生效坡度的独立快照（包含每格偏移，原版屋顶同样返回 9×5 的屋顶坡度）。
		/// 无坡度或棋盘无效时返回 false。
		/// </summary>
		public static bool TryGetSlope(object theBoard, out ModMapSlope theSlope)
		{
			theSlope = null;
			Board board = theBoard as Board;
			if (board == null) return false;
			ModMapSlopeRuntime.ResolvedSlope profile = ModMapSlopeRuntime.Resolve(board);
			if (!profile.IsSloped) return false;
			int cols = profile.Columns > 0 ? profile.Columns : 1;
			int rows = profile.Rows > 0 ? profile.Rows : 1;
			int[] offsets = new int[cols * rows];
			for (int y = 0; y < rows; y++)
				for (int x = 0; x < cols; x++)
					offsets[y * cols + x] = ModMapSlopeRuntime.GetCellOffsetClamped(profile, x, y);
			ModMapSlope result = new ModMapSlope(offsets);
			result.Columns = cols;
			result.Rows = rows;
			theSlope = result;
			return true;
		}

		/// <summary>
		/// 某格（行 theRow、列 theCol）的坡度垂直偏移（设计像素，正数向下）。
		/// 已包含原版屋顶 -10 基线；不含 Roof 格额外的地形高地偏移（最终格顶请用 ModNativeWorldApi.GridToDesignY）。
		/// 无坡度、越界或无效棋盘返回 0。
		/// </summary>
		public static int GetCellYOffset(object theBoard, int theRow, int theCol)
		{
			Board board = theBoard as Board;
			if (board == null) return 0;
			ModMapSlopeRuntime.ResolvedSlope profile = ModMapSlopeRuntime.Resolve(board);
			if (!profile.IsSloped) return 0;
			int offset;
			return ModMapSlopeRuntime.TryGetExactCellOffset(profile, theCol, theRow, out offset) ? offset : 0;
		}

		/// <summary>
		/// 第 theRow 行在水平设计坐标 theDesignX 处的连续坡度偏移（设计像素）。
		/// 按列左边界偏移线性插值：地图左侧之外按首两列斜率延伸，最后一列右侧保持末列偏移。
		/// </summary>
		public static float GetRowYOffset(object theBoard, int theRow, float theDesignX)
		{
			Board board = theBoard as Board;
			if (board == null) return 0f;
			ModMapSlopeRuntime.ResolvedSlope profile = ModMapSlopeRuntime.Resolve(board);
			if (!profile.IsSloped) return 0f;
			return ModMapSlopeRuntime.GetContinuousOffset(profile, theRow, theDesignX);
		}

		/// <summary>
		/// 第 theRow 行在水平设计坐标 theDesignX 处的地面设计 Y（行基准 + 连续坡度偏移），
		/// 与引擎给僵尸/小推车等移动对象使用的 Board.GetPosYBasedOnRow 一致。
		/// </summary>
		public static float GetRowDesignY(object theBoard, int theRow, float theDesignX)
		{
			Board board = theBoard as Board;
			if (board == null) return 0f;
			return ModMapSlopeRuntime.GetRowDesignY(board, theRow, theDesignX);
		}
	}

	/// <summary>引擎内部坡度运行时：解析原版屋顶或自定义地图的坡度，并提供格位/连续高度计算。</summary>
	internal static class ModMapSlopeRuntime
	{
		internal struct ResolvedSlope
		{
			public bool IsCustom;
			public bool IsSloped;
			public bool Explicit;
			public bool LegacyRoof;
			public bool NativeRoof;
			public int Columns;
			public int Rows;
			public int RowHeight;
			public int[] Offsets;
		}

		/// <summary>原版屋顶默认每格偏移：前 5 列逐列抬高（向下偏移递减），第 5 列起保持屋顶 -10 基线。</summary>
		internal static int RoofDefaultOffset(int theCol)
		{
			if (theCol < 0) return 0;
			return (theCol < 5 ? (5 - theCol) * 20 : 0) - 10;
		}

		internal static ResolvedSlope Resolve(Board theBoard)
		{
			ResolvedSlope profile = new ResolvedSlope();
			if (theBoard == null) return profile;
			ModMapGeometry geo;
			if (ModMapRegistry.TryGetGeometry(theBoard, out geo))
			{
				profile.IsCustom = true;
				profile.Columns = geo.Columns > 0 ? geo.Columns : 1;
				profile.Rows = geo.Rows > 0 ? geo.Rows : 1;
				profile.RowHeight = geo.RowHeight > 0 ? geo.RowHeight : 100;
				profile.Offsets = geo.SlopeOffsets;
				profile.Explicit = geo.ExplicitSlope;
				profile.LegacyRoof = !geo.ExplicitSlope && geo.IsRoof;
				profile.IsSloped = geo.HasSlope;
				return profile;
			}
			bool roof = false;
			try { roof = theBoard.StageHasRoof(); } catch { roof = false; }
			profile.Columns = Constants.GRIDSIZEX > 0 ? Constants.GRIDSIZEX : 9;
			profile.Rows = 5; // 原版屋顶/普通草坪为 5 行；泳池/浓雾六行关在下方改为 6，避免第 6 行(索引5)的 Y 被钳到第 5 行。
			profile.NativeRoof = roof;
			profile.IsSloped = roof;
			if (roof)
			{
				profile.RowHeight = 85;
			}
			else
			{
				bool sixRows = false;
				try { sixRows = theBoard.StageHas6Rows(); } catch { sixRows = false; }
				profile.RowHeight = sixRows ? 85 : 100;
				if (sixRows) profile.Rows = 6;
			}
			return profile;
		}

		internal static int GetCellOffsetClamped(ResolvedSlope theProfile, int theCol, int theRow)
		{
			if (theProfile.NativeRoof) return RoofDefaultOffset(theCol);
			if (theProfile.Offsets == null || theProfile.Columns <= 0 || theProfile.Rows <= 0) return 0;
			int col = theCol < 0 ? 0 : (theCol >= theProfile.Columns ? theProfile.Columns - 1 : theCol);
			int row = theRow < 0 ? 0 : (theRow >= theProfile.Rows ? theProfile.Rows - 1 : theRow);
			// 历史行为：无显式坡度的自定义屋顶地图，超出地图列数时 GridToPixelY 仍沿用原版屋顶列公式。
			if (!theProfile.Explicit && theProfile.LegacyRoof && (theCol < 0 || theCol >= theProfile.Columns))
				return RoofDefaultOffset(theCol);
			int index = row * theProfile.Columns + col;
			return index >= 0 && index < theProfile.Offsets.Length ? theProfile.Offsets[index] : 0;
		}

		internal static bool TryGetExactCellOffset(ResolvedSlope theProfile, int theCol, int theRow, out int theOffset)
		{
			theOffset = 0;
			if (theProfile.Columns <= 0 || theProfile.Rows <= 0) return false;
			if (theCol < 0 || theRow < 0 || theCol >= theProfile.Columns || theRow >= theProfile.Rows) return false;
			theOffset = GetCellOffsetClamped(theProfile, theCol, theRow);
			return true;
		}

		/// <summary>列 c 左边界（设计像素 X）：水平网格固定从 Constants.LAWN_XMIN 起、每列 80。</summary>
		internal static float ColumnLeftX(int theCol)
		{
			return Constants.LAWN_XMIN + theCol * 80f;
		}

		/// <summary>
		/// 行内连续坡度偏移：以每列左边界偏移为节点线性插值；首列左侧按首两列斜率延伸，
		/// 末列之后保持末列偏移。原版屋顶按此规则可精确还原 (440+BOARD_EXTRA_ROOM-x)*0.25 斜坡。
		/// </summary>
		internal static float GetContinuousOffset(ResolvedSlope theProfile, int theRow, float theDesignX)
		{
			if (!theProfile.IsSloped) return 0f;
			int cols = theProfile.Columns > 0 ? theProfile.Columns : 1;
			int row = theRow < 0 ? 0 : (theRow >= theProfile.Rows ? theProfile.Rows - 1 : theRow);
			if (theProfile.Rows <= 0) row = 0;
			if (cols == 1) return GetCellOffsetClamped(theProfile, 0, row);
			float rel = theDesignX - Constants.LAWN_XMIN;
			if (rel <= 0f)
			{
				float o0 = GetCellOffsetClamped(theProfile, 0, row);
				float o1 = GetCellOffsetClamped(theProfile, 1, row);
				return o0 + (o1 - o0) * (rel / 80f);
			}
			float last = GetCellOffsetClamped(theProfile, cols - 1, row);
			if (rel >= (cols - 1) * 80f) return last;
			int c = (int)(rel / 80f);
			if (c < 0) c = 0;
			if (c > cols - 2) c = cols - 2;
			float t = (rel - c * 80f) / 80f;
			float a = GetCellOffsetClamped(theProfile, c, row);
			float b = GetCellOffsetClamped(theProfile, c + 1, row);
			return a + (b - a) * t;
		}

		internal static float GetRowDesignY(Board theBoard, int theRow, float theDesignX)
		{
			ResolvedSlope profile = Resolve(theBoard);
			int rows = profile.Rows > 0 ? profile.Rows : 1;
			int row = theRow < 0 ? 0 : (theRow >= rows ? rows - 1 : theRow);
			float rowHeight = profile.RowHeight > 0 ? profile.RowHeight : 100;
			float y = row * rowHeight + Constants.LAWN_YMIN;
			if (!profile.IsSloped) return y;
			return y + GetContinuousOffset(profile, row, theDesignX);
		}

		/// <summary>
		/// 自定义地图格位绘制顶 Y 的独立计算（与 Board.GridToPixelY 的自定义地图分支一致，含坡度与高地偏移）。
		/// </summary>
		internal static int GetCustomMapCellTopY(Board theBoard, ModMapGeometry theGeometry, ResolvedSlope theProfile, int theCol, int theRow)
		{
			int y = theRow * theGeometry.RowHeight + Constants.LAWN_YMIN + GetCellOffsetClamped(theProfile, theCol, theRow);
			if (theBoard != null && theBoard.mGridSquareType != null && theCol >= 0 && theRow >= 0
				&& theCol < theBoard.mGridSquareType.GetLength(0) && theRow < theBoard.mGridSquareType.GetLength(1)
				&& theBoard.mGridSquareType[theCol, theRow] == GridSquareType.GRIDSQUARE_HIGH_GROUND)
			{
				y -= Constants.HIGH_GROUND_HEIGHT;
			}
			return y;
		}

		/// <summary>
		/// 自定义地图的像素 Y → 行反查。
		/// 无显式坡度时保持原版屋顶式公式（屋坡列带 -20 命中基线）；
		/// 有显式坡度时按每格实际绘制顶（含坡度偏移）判定：取 top <= y 的最高行，且 y 不超过其行高。
		/// </summary>
		internal static int PickRowForCustomMap(Board theBoard, ModMapGeometry theGeometry, int theCol, int theY)
		{
			if (theGeometry.Columns <= 0 || theGeometry.Rows <= 0 || theGeometry.RowHeight <= 0) return -1;
			if (!theGeometry.ExplicitSlope)
			{
				if (theY < Constants.LAWN_YMIN) return -1;
				int legacyOffset = 0;
				if (theGeometry.IsRoof && theCol < 5) legacyOffset = (5 - theCol) * 20 - 20;
				int rel = theY - Constants.LAWN_YMIN - legacyOffset;
				if (rel < 0) return -1;
				int gridY = rel / theGeometry.RowHeight;
				return gridY < theGeometry.Rows ? gridY : -1;
			}
			ResolvedSlope profile = Resolve(theBoard);
			int chosen = -1;
			int chosenTop = 0;
			for (int r = 0; r < theGeometry.Rows; r++)
			{
				int top = GetCustomMapCellTopY(theBoard, theGeometry, profile, theCol, r);
				if (theY >= top && (chosen < 0 || top >= chosenTop))
				{
					chosen = r;
					chosenTop = top;
				}
			}
			if (chosen < 0) return -1;
			if (theY >= chosenTop + theGeometry.RowHeight) return -1;
			return chosen;
		}

		internal static bool ResolveCustomGeometry(ModMapGeometry theGeometry, out ResolvedSlope theProfile)
		{
			theProfile = new ResolvedSlope();
			if (theGeometry.Columns <= 0 || theGeometry.Rows <= 0) return false;
			theProfile.IsCustom = true;
			theProfile.Columns = theGeometry.Columns;
			theProfile.Rows = theGeometry.Rows;
			theProfile.RowHeight = theGeometry.RowHeight > 0 ? theGeometry.RowHeight : 100;
			theProfile.Offsets = theGeometry.SlopeOffsets;
			theProfile.Explicit = theGeometry.ExplicitSlope;
			theProfile.LegacyRoof = !theGeometry.ExplicitSlope && theGeometry.IsRoof;
			theProfile.IsSloped = theGeometry.HasSlope;
			return true;
		}

		/// <summary>按自定义地图几何直接取某格坡度偏移（避免 Board.GridToPixelY 重复加锁查询几何）。</summary>
		internal static int GetMapCellOffset(ModMapGeometry theGeometry, int theCol, int theRow)
		{
			ResolvedSlope profile;
			if (!ResolveCustomGeometry(theGeometry, out profile)) return 0;
			return GetCellOffsetClamped(profile, theCol, theRow);
		}

		internal static bool UsesExplicitSlope(Board theBoard)
		{
			if (theBoard == null) return false;
			ModMapGeometry geo;
			return ModMapRegistry.TryGetGeometry(theBoard, out geo) && geo.ExplicitSlope && geo.HasSlope;
		}

		/// <summary>把地图坡度定义烘焙为每格偏移数组；无显式坡度但启用屋顶规则时填入原版屋顶坡度。</summary>
		internal static int[] BakeOffsets(ModMapDefinition theDefinition, ModMapGeometry theGeometry, out bool theExplicit)
		{
			int cellCount = theGeometry.Columns * theGeometry.Rows;
			int[] offsets = new int[cellCount];
			theExplicit = theDefinition.Slope != null;
			if (theExplicit)
			{
				int[] source = theDefinition.Slope.CellYOffsets;
				if (source != null)
				{
					if (source.Length != cellCount)
						throw new ArgumentException("Slope CellYOffsets length must be Columns * Rows (" + cellCount + ")", "theDefinition");
					Array.Copy(source, offsets, cellCount);
				}
			}
			else if (theGeometry.IsRoof)
			{
				for (int y = 0; y < theGeometry.Rows; y++)
					for (int x = 0; x < theGeometry.Columns; x++)
						offsets[y * theGeometry.Columns + x] = RoofDefaultOffset(x);
			}
			return offsets;
		}
	}
}
