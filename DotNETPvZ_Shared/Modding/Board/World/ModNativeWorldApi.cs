// ============================================================================
// 原版实体/格位的公开门面（供法术系统、通用工具 MOD 使用；不暴露 internal 类型）。
// 覆盖：棋盘像素/格位换算、原版墓碑/坑洞/梯子摆放与合法性、原版 Coin/GridItem 查询与移除。
// 所有方法遇到空引用/越界/非法句柄时安全返回 false、0、null、空字符串或空数组等默认值，不改动原版存档格式。
// ============================================================================
using System;
using System.Collections.Generic;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>原版金币公开句柄：包装 Lawn.Coin，不暴露 internal 类型。</summary>
	public sealed class ModNativeCoinHandle
	{
		internal Coin mCoin;
		public object Board { get { return this.mCoin != null ? this.mCoin.mBoard : null; } }
		public bool IsValid { get { return this.mCoin != null && !this.mCoin.mDead && this.mCoin.mBoard != null && this.mCoin.mBoard.mCoins != null && this.mCoin.mBoard.mCoins.Contains(this.mCoin); } }
		public float X { get { return this.mCoin != null ? this.mCoin.mPosX : 0f; } }
		public float Y { get { return this.mCoin != null ? this.mCoin.mPosY : 0f; } }
		/// <summary>原版 CoinType 的整数枚举值。</summary>
		public int CoinType { get { return this.mCoin != null ? (int)this.mCoin.mType : -1; } }
		public bool IsSun
		{
			get
			{
				if (this.mCoin == null) return false;
				Lawn.CoinType t = this.mCoin.mType;
				return t == Lawn.CoinType.COIN_SUN || t == Lawn.CoinType.COIN_SMALLSUN || t == Lawn.CoinType.COIN_LARGESUN;
			}
		}
		/// <summary>可收集物折算的阳光数（只读估算；含 MOD 阳光数值覆盖，与 Coin.GetSunValue 同源；非阳光类为 0）。</summary>
		public int SunValue
		{
			get
			{
				if (this.mCoin == null) return 0;
				// MOD 阳光数值覆盖：与 Coin.GetSunValue 同源查询（命中用覆盖值，否则下方原版估算）。
				int modSunValue;
				if (Lawn.Modding.ModSunValueRegistry.HasAny && Lawn.Modding.ModSunValueRegistry.TryGetSunValue((int)this.mCoin.mType, out modSunValue))
				{
					return modSunValue;
				}
				switch (this.mCoin.mType)
				{
					case Lawn.CoinType.COIN_SUN: return 25;
					case Lawn.CoinType.COIN_SMALLSUN: return 15;
					case Lawn.CoinType.COIN_LARGESUN: return 50;
					default: return 0;
				}
			}
		}
		/// <summary>走原版收集流程（结算奖励；不直接销毁，由原版更新移除）。</summary>
		public bool Collect()
		{
			if (!this.IsValid || this.mCoin.mIsBeingCollected) return false;
			try { this.mCoin.Collect(); return true; } catch { return false; }
		}
		/// <summary>直接移除、不结算（Die 只标记死亡，由原版更新清理）。</summary>
		public bool Remove()
		{
			if (!this.IsValid || this.mCoin.mIsBeingCollected) return false;
			try { this.mCoin.Die(); return true; } catch { return false; }
		}
	}

	/// <summary>原版格位物品公开句柄：包装 Lawn.GridItem，不暴露 internal 类型。</summary>
	public sealed class ModNativeGridItemHandle
	{
		internal GridItem mItem;
		public object Board { get { return this.mItem != null ? this.mItem.mBoard : null; } }
		public bool IsValid { get { return this.mItem != null && !this.mItem.mDead && this.mItem.mBoard != null && this.mItem.mBoard.mGridItems != null && this.mItem.mBoard.mGridItems.Contains(this.mItem); } }
		/// <summary>原版 GridItemType 的整数值。</summary>
		public int ItemType { get { return this.mItem != null ? (int)this.mItem.mGridItemType : -1; } }
		public int GridX { get { return this.mItem != null ? this.mItem.mGridX : -1; } }
		public int GridY { get { return this.mItem != null ? this.mItem.mGridY : -1; } }
		public float X { get { return this.mItem != null ? this.mItem.mPosX : 0f; } }
		public float Y { get { return this.mItem != null ? this.mItem.mPosY : 0f; } }
		/// <summary>走原版 GridItemDie 移除流程（列表在后续更新清理，只生效一次）。</summary>
		public bool Remove()
		{
			if (!this.IsValid) return false;
			try { this.mItem.GridItemDie(); return true; } catch { return false; }
		}
	}

	/// <summary>原版小推车公开句柄。</summary>
	public sealed class ModNativeMowerHandle
	{
		internal LawnMower mMower;
		public bool IsValid { get { return this.mMower != null && !this.mMower.mDead && this.mMower.mBoard != null && this.mMower.mBoard.mLawnMowers != null && this.mMower.mBoard.mLawnMowers.Contains(this.mMower); } }
		public int Row { get { return this.mMower != null ? this.mMower.mRow : -1; } }
		public float X { get { return this.mMower != null ? this.mMower.mPosX : 0f; } }
		public float Y { get { return this.mMower != null ? this.mMower.mPosY : 0f; } }
		public bool IsRunning { get { return this.mMower != null && this.mMower.mMowerState == LawnMowerState.MOWER_TRIGGERED; } }
		/// <summary>走原版 LawnMower.Die 移除（含状态清理，后续由原版列表回收）。</summary>
		public bool Kill()
		{
			if (!this.IsValid) return false;
			try { this.mMower.Die(); return true; } catch { return false; }
		}
	}

	public enum ModVanillaObstacleKind
	{
		GraveStone = 0,
		Ladder = 1,
		Crater = 2
	}

	/// <summary>原版棋盘/障碍/金币的通用公开访问层。</summary>
	public static class ModNativeWorldApi
	{
		private static Board Resolve(object theBoard)
		{
			Board b = theBoard as Board;
			if (b == null) b = ModDebugApi.CurrentBoard as Board;
			return b;
		}

		private static int FallbackCols { get { return SafeConstant(delegate { return Constants.GRIDSIZEX; }, 9); } }
		private static int FallbackRows { get { return SafeConstant(delegate { return Constants.MAX_GRIDSIZEY; }, 6); } }

		private static int SafeConstant(Func<int> theGetter, int theFallback)
		{
			try { int v = theGetter(); return v > 0 ? v : theFallback; } catch { return theFallback; }
		}
		/// <summary>设计分辨率到逻辑虚拟屏（800x480）的缩放系数；未初始化时回退 0.8。</summary>
		private static float ScaleFactor { get { try { float s = Constants.S; return s > 0f ? s : 0.8f; } catch { return 0.8f; } } }
		// 注意：无头 --mod-verify 阶段 Constants 未由 GameConstants.Init 初始化（值为 0）。原版 Board.GridToPixelX/Y 也按 0 计算，
		// 因此这里必须保留 0（而不是替换为 140/80），否则 MOD 物品坐标与无头棋盘几何会错位。
		private static int LawnXMin { get { return RawConstant(delegate { return Constants.LAWN_XMIN; }, 140); } }
		private static int LawnYMin { get { return RawConstant(delegate { return Constants.LAWN_YMIN; }, 80); } }
		private static int HighGroundHeight { get { return RawConstant(delegate { return Constants.HIGH_GROUND_HEIGHT; }, 30); } }
		private static int RawConstant(Func<int> theGetter, int theFallback)
		{
			try { return theGetter(); } catch { return theFallback; }
		}
		private static float BoardOffsetX(Board theBoard)
		{
			try { if (theBoard != null) return theBoard.mX; } catch { }
			return SafeConstant(delegate { return Constants.Board_Offset_AspectRatio_Correction; }, 80);
		}
		private static float BoardOffsetY(Board theBoard)
		{
			try { if (theBoard != null) return theBoard.mY; } catch { }
			return 0f;
		}

		/// <summary>原版网格常量是否已初始化（无头自检/--mod-verify 阶段 Constants 全为 0，此时统一走内置几何，避免混用两套坐标）。</summary>
		private static bool NativeGeometryReady
		{
			get { try { return Constants.LAWN_XMIN > 0 && Constants.LAWN_YMIN > 0 && Constants.GRIDSIZEX > 0 && Constants.MAX_GRIDSIZEY > 0; } catch { return false; } }
		}
		/// <summary>设计像素长度到逻辑虚拟屏像素长度的换算系数（Constants.S，未初始化回退 0.8）。</summary>
		public static float DesignPixelScale { get { return ScaleFactor; } }
		/// <summary>把设计像素长度（半径/阈值等）换算为逻辑虚拟屏长度。</summary>
		public static float DesignToScreenLength(object theBoard, float theDesignLength) { return theDesignLength * ScaleFactor; }

		/// <summary>设计像素 X 转逻辑虚拟屏 X（800x480）：board.mX + designX * Constants.S。</summary>
		public static float DesignToScreenX(object theBoard, float theDesignX)
		{
			Board b = Resolve(theBoard); return BoardOffsetX(b) + theDesignX * ScaleFactor;
		}
		public static float DesignToScreenY(object theBoard, float theDesignY)
		{
			Board b = Resolve(theBoard); return BoardOffsetY(b) + theDesignY * ScaleFactor;
		}
		/// <summary>逻辑虚拟屏 X 转回设计像素 X：与 DesignToScreenX 互逆。</summary>
		public static float ScreenToDesignX(object theBoard, float theScreenX)
		{
			Board b = Resolve(theBoard); return (theScreenX - BoardOffsetX(b)) / ScaleFactor;
		}
		public static float ScreenToDesignY(object theBoard, float theScreenY)
		{
			Board b = Resolve(theBoard); return (theScreenY - BoardOffsetY(b)) / ScaleFactor;
		}

		private static bool NativeHasRoof(Board theBoard)
		{
			try { return theBoard != null && theBoard.StageHasRoof(); } catch { return false; }
		}
		private static bool NativeHasPool(Board theBoard)
		{
			try { return theBoard != null && theBoard.StageHasPool(); } catch { return false; }
		}
		private static bool NativeHas6Rows(Board theBoard)
		{
			try { return theBoard != null && theBoard.StageHas6Rows(); } catch { return false; }
		}
		/// <summary>原生/自定义地图每行设计像素高度（普通 100，屋顶/泳池/雾/6 行按地图几何）。</summary>
		private static int RowHeightDesign(Board theBoard)
		{
			ModMapGeometry geo;
			if (theBoard != null && ModMapRegistry.TryGetGeometry(theBoard, out geo) && geo.RowHeight > 0) return geo.RowHeight;
			if (NativeHasRoof(theBoard) || NativeHasPool(theBoard) || NativeHas6Rows(theBoard)) return 85;
			return 100;
		}
		private static bool IsHighGround(Board theBoard, int theCol, int theRow)
		{
			if (theBoard == null || theBoard.mGridSquareType == null || theCol < 0 || theRow < 0) return false;
			try { return theBoard.mGridSquareType[theCol, theRow] == GridSquareType.GRIDSQUARE_HIGH_GROUND; } catch { return false; }
		}

		/// <summary>棋盘当前可玩列数（自定义地图按其 Columns；否则原生 9 列）。</summary>
		public static int GetGridColumns(object theBoard)
		{
			Board b = Resolve(theBoard);
			if (b == null) return FallbackCols;
			ModMapGeometry geo;
			if (ModMapRegistry.TryGetGeometry(b, out geo) && geo.Columns > 0) return geo.Columns;
			return FallbackCols;
		}

		/// <summary>棋盘当前可玩行数（自定义地图按其 Rows；否则原生 5/6 行）。</summary>
		public static int GetGridRows(object theBoard)
		{
			Board b = Resolve(theBoard);
			if (b == null) return FallbackRows;
			ModMapGeometry geo;
			if (ModMapRegistry.TryGetGeometry(b, out geo) && geo.Rows > 0) return geo.Rows;
			return NativeHas6Rows(b) ? 6 : 5;
		}

		/// <summary>格位左上角的设计像素坐标（原版 Board.GridToPixelX 坐标系）。</summary>
		public static int GridToDesignX(object theBoard, int theCol, int theRow)
		{
			Board b = Resolve(theBoard);
			if (b != null && NativeGeometryReady)
			{
				try { return b.GridToPixelX(theCol, theRow); } catch { }
			}
			return theCol * 80 + LawnXMin;
		}

		/// <summary>格位左上角的设计像素 Y（含屋顶斜率与高地下沉；与原版 Board.GridToPixelY 一致）。</summary>
		public static int GridToDesignY(object theBoard, int theCol, int theRow)
		{
			Board b = Resolve(theBoard);
			if (b != null && NativeGeometryReady)
			{
				try { return b.GridToPixelY(theCol, theRow); } catch { }
			}
			int y;
			ModMapGeometry geo;
			if (b != null && ModMapRegistry.TryGetGeometry(b, out geo) && geo.Columns > 0 && geo.Rows > 0)
			{
				y = theRow * geo.RowHeight + LawnYMin + ModMapSlopeRuntime.GetMapCellOffset(geo, theCol, theRow);
			}
			else if (NativeHasRoof(b))
			{
				y = theRow * 85 + LawnYMin + ModMapSlopeRuntime.RoofDefaultOffset(theCol);
			}
			else if (NativeHas6Rows(b))
			{
				y = theRow * 85 + LawnYMin;
			}
			else
			{
				y = theRow * 100 + LawnYMin;
			}
			if (theCol != -1 && IsHighGround(b, theCol, theRow)) y -= HighGroundHeight;
			return y;
		}

		/// <summary>格位左上角的逻辑虚拟屏坐标（800x480），与 ModDrawApi/指针坐标一致。</summary>
		public static int GridToPixelX(object theBoard, int theCol, int theRow)
		{
			Board b = Resolve(theBoard);
			return (int)Math.Round(DesignToScreenX(b, GridToDesignX(b, theCol, theRow)));
		}

		public static int GridToPixelY(object theBoard, int theCol, int theRow)
		{
			Board b = Resolve(theBoard);
			return (int)Math.Round(DesignToScreenY(b, GridToDesignY(b, theCol, theRow)));
		}

		private static int FallbackPixelToGridX(Board b, int designX, int designY)
		{
			ModMapGeometry geo;
			if (b != null && ModMapRegistry.TryGetGeometry(b, out geo) && geo.Columns > 0)
			{
				if (designX < LawnXMin || designX >= LawnXMin + geo.Columns * 80) return -1;
				return (designX - LawnXMin) / 80;
			}
			if (designX < LawnXMin) return -1;
			int cols = Math.Max(1, GetGridColumns(b));
			int col = (designX - LawnXMin) / 80;
			if (col < 0) col = 0;
			return col >= cols ? cols - 1 : col;
		}

		private static int FallbackPixelToGridY(Board b, int designX, int designY)
		{
			int gridX = FallbackPixelToGridX(b, designX, designY);
			ModMapGeometry geo;
			if (b != null && ModMapRegistry.TryGetGeometry(b, out geo) && geo.Rows > 0 && geo.RowHeight > 0)
			{
				if (gridX == -1) return -1;
				return ModMapSlopeRuntime.PickRowForCustomMap(b, geo, gridX, designY);
			}
			if (gridX == -1 || designY < LawnYMin) return -1;
			if (NativeHasRoof(b))
			{
				int roofOffset = gridX < 5 ? (5 - gridX) * 20 - 20 : 0;
				int r = (designY - LawnYMin - roofOffset) / 85;
				return r < 0 ? 0 : (r > 4 ? 4 : r);
			}
			if (NativeHas6Rows(b))
			{
				int r = (designY - LawnYMin) / 85;
				return r < 0 ? 0 : (r > 5 ? 5 : r);
			}
			int row = (designY - LawnYMin) / 100;
			return row < 0 ? 0 : (row > 4 ? 4 : row);
		}

		/// <summary>按设计像素坐标拾取格位（原版 Board.PixelToGrid* 设计坐标系）。</summary>
		public static int DesignPixelToGridX(object theBoard, float theDesignX, float theDesignY)
		{
			Board b = Resolve(theBoard);
			int dx = (int)Math.Floor(theDesignX), dy = (int)Math.Floor(theDesignY);
			if (b != null && NativeGeometryReady)
			{
				try { return b.PixelToGridX(dx, dy); }
				catch { return FallbackPixelToGridX(b, dx, dy); }
			}
			return FallbackPixelToGridX(b, dx, dy);
		}

		public static int DesignPixelToGridY(object theBoard, float theDesignX, float theDesignY)
		{
			Board b = Resolve(theBoard);
			int dx = (int)Math.Floor(theDesignX), dy = (int)Math.Floor(theDesignY);
			if (b != null && NativeGeometryReady)
			{
				try { return b.PixelToGridY(dx, dy); }
				catch { return FallbackPixelToGridY(b, dx, dy); }
			}
			return FallbackPixelToGridY(b, dx, dy);
		}

		/// <summary>按逻辑虚拟屏坐标（800x480）拾取格位；内部先逆变换到设计坐标再走原版公式。</summary>
		public static int PixelToGridX(object theBoard, int thePixelX, int thePixelY)
		{
			Board b = Resolve(theBoard);
			float designX = (thePixelX - BoardOffsetX(b)) / ScaleFactor;
			float designY = (thePixelY - BoardOffsetY(b)) / ScaleFactor;
			return DesignPixelToGridX(b, designX, designY);
		}

		public static int PixelToGridY(object theBoard, int thePixelX, int thePixelY)
		{
			Board b = Resolve(theBoard);
			float designX = (thePixelX - BoardOffsetX(b)) / ScaleFactor;
			float designY = (thePixelY - BoardOffsetY(b)) / ScaleFactor;
			return DesignPixelToGridY(b, designX, designY);
		}

		/// <summary>格位是否在棋盘逻辑范围内（行列均按 x=Col、y=Row 原生约定）。</summary>
		public static bool IsCellInBounds(object theBoard, int theRow, int theCol)
		{
			return theRow >= 0 && theCol >= 0 && theRow < GetGridRows(theBoard) && theCol < GetGridColumns(theBoard);
		}
		/// <summary>棋盘是否处于已通关状态（用于通关解锁提示仅在获胜后、进入奖品界面前显示）。</summary>
		public static bool IsLevelComplete(object theBoard) { Board b = Resolve(theBoard); try { return b != null && b.mLevelComplete; } catch { return false; } }
		/// <summary>是否正显示原版奖品/贵宾奖励界面；显示时通关解锁提示不得覆盖其渲染。</summary>
		public static bool IsAwardScreenShowing(object theBoard)
		{
			Board b = Resolve(theBoard); if (b == null) return false;
			try { return b.mApp != null && b.mApp.mAwardScreen != null; } catch { return false; }
		}
		/// <summary>关卡菜单按钮矩形（mMenuButton）；用于把通关解锁提示铺在菜单下方。</summary>
		public static bool GetLevelMenuBounds(object theBoard, out int theX, out int theY, out int theWidth, out int theHeight)
		{
			theX = theY = theWidth = theHeight = 0; Board b = Resolve(theBoard); if (b == null || b.mMenuButton == null) return false;
			try { theX = b.mMenuButton.mX; theY = b.mMenuButton.mY; theWidth = b.mMenuButton.mWidth; theHeight = b.mMenuButton.mHeight; return theWidth > 0 && theHeight > 0; }
			catch { return false; }
		}

		/// <summary>格子的完整逻辑虚拟屏像素矩形（左上角与宽高，800x480）；与选择框/指针坐标一致。失败返回 false。</summary>
		public static bool GetCellBounds(object theBoard, int theRow, int theCol, out int theX, out int theY, out int theWidth, out int theHeight)
		{
			theX = theY = theWidth = theHeight = 0;
			Board b = Resolve(theBoard); if (b == null || !IsCellInBounds(b, theRow, theCol)) return false;
			try
			{
				float s = ScaleFactor;
				int colW = Math.Max(1, (int)Math.Round(80f * s));
				int rowH = Math.Max(1, (int)Math.Round(RowHeightDesign(b) * s));
				theX = (int)Math.Round(DesignToScreenX(b, GridToDesignX(b, theCol, theRow)));
				theY = (int)Math.Round(DesignToScreenY(b, GridToDesignY(b, theCol, theRow)));
				theWidth = colW; theHeight = rowH;
				return true;
			}
			catch { return false; }
		}
		/// <summary>
		/// 按逻辑虚拟屏坐标（800x480）拾取格位：以坡度感知的格子实际矩形（GetCellBounds，即选择框/格位高亮使用的矩形）为准，
		/// 保证指针落在哪个格子的可见区域内就选中哪个格子；原版屋顶等旧式拾取偏差地图也以可见格位为准。
		/// 无障碍/越界返回 false。
		/// </summary>
		public static bool TryPickCell(object theBoard, int thePixelX, int thePixelY, out int theRow, out int theCol)
		{
			theRow = -1; theCol = -1;
			Board b = Resolve(theBoard);
			if (b == null) return false;
			int col = PixelToGridX(b, thePixelX, thePixelY);
			if (col < 0 || col >= GetGridColumns(b)) return false;
			int rows = GetGridRows(b);
			for (int row = 0; row < rows; row++)
			{
				int x, y, w, h;
				if (!GetCellBounds(b, row, col, out x, out y, out w, out h)) continue;
				if (thePixelX >= x && thePixelX < x + w && thePixelY >= y && thePixelY < y + h)
				{
					theRow = row; theCol = col;
					return true;
				}
			}
			return false;
		}
		/// <summary>格子地形：pool/roof/grass/dirt/none；越界返回空字符串。</summary>
		public static string GetCellTerrain(object theBoard, int theRow, int theCol)
		{
			Board b = Resolve(theBoard); if (b == null || !IsCellInBounds(b, theRow, theCol)) return string.Empty;
			try
			{
				string s = b.mGridSquareType[theCol, theRow].ToString();
				if (s == "GRIDSQUARE_POOL") return "pool";
				if (s == "GRIDSQUARE_HIGH_GROUND") return "roof";
				if (s == "GRIDSQUARE_GRASS") return "grass";
				if (s == "GRIDSQUARE_DIRT") return "dirt";
				return "none";
			}
			catch { return string.Empty; }
		}
		/// <summary>可释放场地的逻辑虚拟屏像素边界（左/上包含，右/下不包含）。</summary>
		public static bool GetFieldBounds(object theBoard, out int theLeft, out int theTop, out int theRight, out int theBottom)
		{
			theLeft = theTop = theRight = theBottom = 0;
			Board b = Resolve(theBoard); if (b == null) return false;
			int rows = Math.Max(1, GetGridRows(b)), cols = Math.Max(1, GetGridColumns(b));
			try
			{
				float s = ScaleFactor;
				int colW = Math.Max(1, (int)Math.Round(80f * s));
				int rowH = Math.Max(1, (int)Math.Round(RowHeightDesign(b) * s));
				theLeft = (int)Math.Round(DesignToScreenX(b, LawnXMin));
				theRight = (int)Math.Round(DesignToScreenX(b, LawnXMin + cols * 80));
				// 屋顶斜率/高地会让不同列的 Y 不同，取完整外接边界。
				int minY = int.MaxValue, maxY = int.MinValue;
				for (int c = 0; c < cols; c++)
				{
					int topY = GridToPixelY(b, c, 0);
					int botY = GridToPixelY(b, c, rows - 1) + rowH;
					if (topY < minY) minY = topY;
					if (botY > maxY) maxY = botY;
				}
				theTop = minY; theBottom = maxY;
				return theRight > theLeft && theBottom > theTop;
			}
			catch
			{
				float s = ScaleFactor;
				theLeft = 0; theTop = 0; theRight = (int)(cols * 80 * s); theBottom = (int)(rows * RowHeightDesign(b) * s); return true;
			}
		}

		/// <summary>原版 AddAGraveStone 的合法性：受 doAddGraveStones 开关与格位占用约束。</summary>
		public static bool CanAddGraveStoneAt(object theBoard, int theRow, int theCol)
		{
			Board b = Resolve(theBoard);
			if (b == null || !IsCellInBounds(b, theRow, theCol) || b.mGridSquareType == null) return false;
			try { return b.CanAddGraveStoneAt(theCol, theRow); } catch { return false; }
		}

		public static bool CanAddLadderAt(object theBoard, int theRow, int theCol)
		{
			Board b = Resolve(theBoard);
			if (b == null || !IsCellInBounds(b, theRow, theCol) || b.mGridSquareType == null) return false;
			try
			{
				if (b.mGridSquareType[theCol, theRow] != GridSquareType.GRIDSQUARE_HIGH_GROUND) return false;
				return b.GetGridItemAt(GridItemType.GRIDITEM_LADDER, theCol, theRow) == null;
			}
			catch { return false; }
		}

		public static bool CanAddCraterAt(object theBoard, int theRow, int theCol)
		{
			Board b = Resolve(theBoard);
			if (b == null || !IsCellInBounds(b, theRow, theCol) || b.mGridSquareType == null) return false;
			try { return b.GetGridItemAt(GridItemType.GRIDITEM_CRATER, theCol, theRow) == null && b.mGridSquareType[theCol, theRow] != GridSquareType.GRIDSQUARE_POOL; }
			catch { return false; }
		}

		/// <summary>放原版障碍；成功返回句柄，失败返回 null（含 doAddGraveStones 禁用、越界、占用、格子类型不符）。</summary>
		public static ModNativeGridItemHandle AddObstacle(object theBoard, ModVanillaObstacleKind theKind, int theRow, int theCol)
		{
			Board b = Resolve(theBoard);
			if (b == null) return null;
			try
			{
				GridItem item = null;
				switch (theKind)
				{
					case ModVanillaObstacleKind.GraveStone:
						if (!CanAddGraveStoneAt(b, theRow, theCol)) return null;
						item = b.AddAGraveStone(theCol, theRow);
						break;
					case ModVanillaObstacleKind.Ladder:
						if (!CanAddLadderAt(b, theRow, theCol)) return null;
						item = b.AddALadder(theCol, theRow);
						break;
					case ModVanillaObstacleKind.Crater:
						if (!CanAddCraterAt(b, theRow, theCol)) return null;
						item = b.AddACrater(theCol, theRow);
						break;
				}
				if (item == null) return null;
				ModNativeGridItemHandle h = new ModNativeGridItemHandle(); h.mItem = item; return h;
			}
			catch { return null; }
		}

		/// <summary>枚举原版格位物品存活句柄的快照（遍历中移除安全）。</summary>
		public static ModNativeGridItemHandle[] GetGridItems(object theBoard)
		{
			Board b = Resolve(theBoard);
			if (b == null || b.mGridItems == null) return new ModNativeGridItemHandle[0];
			List<ModNativeGridItemHandle> list = new List<ModNativeGridItemHandle>();
			GridItem[] snapshot = b.mGridItems.ToArray();
			for (int i = 0; i < snapshot.Length; i++)
			{
				GridItem it = snapshot[i];
				if (it == null || it.mDead) continue;
				ModNativeGridItemHandle h = new ModNativeGridItemHandle(); h.mItem = it; list.Add(h);
			}
			return list.ToArray();
		}

		/// <summary>取指定格上的原版格位物品句柄（任何类型）；没有返回 null。</summary>
		public static ModNativeGridItemHandle GetGridItemAt(object theBoard, int theRow, int theCol)
		{
			Board b = Resolve(theBoard);
			if (b == null || b.mGridItems == null) return null;
			GridItem[] snapshot = b.mGridItems.ToArray();
			for (int i = 0; i < snapshot.Length; i++)
			{
				GridItem it = snapshot[i];
				if (it == null || it.mDead || it.mGridX != theCol || it.mGridY != theRow) continue;
				ModNativeGridItemHandle h = new ModNativeGridItemHandle(); h.mItem = it; return h;
			}
			return null;
		}

		/// <summary>移除指定格位上的全部原版格位物品，返回被触发死亡流程的数量。</summary>
		public static int RemoveGridItemsAt(object theBoard, int theRow, int theCol)
		{
			int n = 0;
			ModNativeGridItemHandle[] snapshot = GetGridItems(theBoard);
			for (int i = 0; i < snapshot.Length; i++)
			{
				if (snapshot[i].GridX == theCol && snapshot[i].GridY == theRow && snapshot[i].Remove()) n++;
			}
			return n;
		}

		/// <summary>枚举原版金币/可收集物的存活句柄快照。</summary>
		public static ModNativeCoinHandle[] GetCoins(object theBoard)
		{
			Board b = Resolve(theBoard);
			if (b == null || b.mCoins == null) return new ModNativeCoinHandle[0];
			Coin[] snapshot = b.mCoins.ToArray();
			List<ModNativeCoinHandle> list = new List<ModNativeCoinHandle>();
			for (int i = 0; i < snapshot.Length; i++)
			{
				Coin c = snapshot[i];
				if (c == null || c.mDead) continue;
				ModNativeCoinHandle h = new ModNativeCoinHandle(); h.mCoin = c; list.Add(h);
			}
			return list.ToArray();
		}

		/// <summary>遍历原版金币（按快照，回调异常隔离）。</summary>
		public static int ForEachCoin(object theBoard, Action<ModNativeCoinHandle> theAction)
		{
			if (theAction == null) return 0;
			ModNativeCoinHandle[] coins = GetCoins(theBoard);
			int n = 0;
			for (int i = 0; i < coins.Length; i++)
			{
				try { theAction(coins[i]); } catch (Exception ex) { try { Console.WriteLine("[mod_world] ForEachCoin 回调异常（已隔离）: " + ex.Message); } catch { } }
				n++;
			}
			return n;
		}

		/// <summary>枚举原版小推车存活句柄快照。</summary>
		public static ModNativeMowerHandle[] GetLawnMowers(object theBoard)
		{
			Board b = Resolve(theBoard);
			if (b == null || b.mLawnMowers == null) return new ModNativeMowerHandle[0];
			List<ModNativeMowerHandle> list = new List<ModNativeMowerHandle>();
			for (int i = 0; i < b.mLawnMowers.Count; i++)
			{
				LawnMower m = b.mLawnMowers[i];
				if (m == null || m.mDead) continue;
				ModNativeMowerHandle h = new ModNativeMowerHandle(); h.mMower = m; list.Add(h);
			}
			return list.ToArray();
		}
	}
}
