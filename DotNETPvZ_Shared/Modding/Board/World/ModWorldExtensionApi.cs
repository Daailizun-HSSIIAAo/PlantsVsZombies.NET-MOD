// ============================================================================
// 自定义世界扩展 API：
//   ModGridApi      —— 注册/读写任意命名格子属性（布尔标签或整数层值，支持单格与整行），不依赖原版枚举。
//   ModGridItemApi  —— 自定义场景/格位物品（墓碑、传送门、装饰、机关等）：空白行为模板 + 回调，自主更新与绘制。
//   ModCoinApi      —— 自定义金币/阳光/货币投影：数值、初速度/重力、收集回调与自绘，自主生命周期。
// 三套系统都只由公开数据/回调驱动；无回调的空白定义不会产生任何原版行为，便于完全自定义。
// ============================================================================
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Reflection;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	#region 格子属性
	public sealed class ModGridAttributeDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public string Description = string.Empty;
		/// <summary>未写入格子/行时的默认整数值；0 表示默认不存在。</summary>
		public int DefaultValue = 0;
		public int MinValue = int.MinValue;
		public int MaxValue = int.MaxValue;
		/// <summary>
		/// 本属性出现在某一行时，未命中显式僵尸/原型规则的默认出怪策略：
		/// true=默认允许所有僵尸在该行生成（显式 Deny 规则仍可禁止特定类型）；
		/// false=默认禁止任何僵尸在该行生成，必须通过 ModGridSpawnApi 显式 Allow 对应原版类型/自定义或精英原型。
		/// 默认 true，保持未开启该特性的普通属性不影响原版出怪。
		/// </summary>
		public bool DefaultZombieSpawnAllowed = true;
		internal int NumericId;
	}

	/// <summary>MOD 格位属性的单格存档值（按稳定命名空间属性 Id 定位）。</summary>
	internal sealed class ModGridAttributeCellState
	{
		public int X;
		public int Y;
		public int Value;
	}

	/// <summary>MOD 格位属性的整行存档值。</summary>
	internal sealed class ModGridAttributeRowState
	{
		public int Row;
		public int Value;
	}

	/// <summary>MOD 格位属性在某棋盘上的存档快照。</summary>
	internal sealed class ModGridAttributeSavedState
	{
		public string AttributeId = string.Empty;
		public readonly List<ModGridAttributeCellState> Cells = new List<ModGridAttributeCellState>();
		public readonly List<ModGridAttributeRowState> Rows = new List<ModGridAttributeRowState>();
	}

	/// <summary>任意命名格子/行属性的注册表与读写 API；属性值按棋盘部分存储，新关卡/重置棋盘自动清空。</summary>
	public static class ModGridApi
	{
		private static int GridCols { get { return Constants.MOD_MAX_GRIDSIZEX; } }
		private static int GridRows { get { return Constants.MOD_MAX_GRIDSIZEY; } }
		// 按棋盘实际数组维度收紧上限，兼容原版 9x6 与 headless 自检的小棋盘，同时允许 MOD 扩展地图。
		private static int Cols(Board theBoard) { return theBoard != null && theBoard.mGridSquareType != null ? Math.Min(GridCols, theBoard.mGridSquareType.GetLength(0)) : GridCols; }
		private static int Rows(Board theBoard) { return theBoard != null && theBoard.mPlantRow != null ? Math.Min(GridRows, theBoard.mPlantRow.Length) : GridRows; }
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModGridAttributeDefinition> sDefs = new Dictionary<string, ModGridAttributeDefinition>(StringComparer.OrdinalIgnoreCase);
		private static int sNextNumericId = 1;

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner o = ModContext.ResolveOwner(theCaller);
			return o != null ? o.Id : ModContext.CurrentOwnerId;
		}

		private static string NormalizeId(string theInput, Assembly theCaller)
		{
			if (string.IsNullOrWhiteSpace(theInput)) return string.Empty;
			string s = theInput.Trim();
			if (s.IndexOf(':') >= 0) return s;
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			return string.IsNullOrEmpty(owner) ? s : owner + ":" + s;
		}

		/// <summary>注册（或替换同命名空间同名）格子属性定义，返回命名空间 Id `owner:local`。</summary>
		public static string RegisterGridAttribute(ModGridAttributeDefinition theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			if (string.IsNullOrWhiteSpace(theDefinition.Id)) throw new ArgumentException("Grid attribute Id is required.", "theDefinition");
			if (theDefinition.MinValue > theDefinition.MaxValue) throw new ArgumentException("MinValue must not exceed MaxValue.", "theDefinition");
			if (theDefinition.DefaultValue < theDefinition.MinValue || theDefinition.DefaultValue > theDefinition.MaxValue) throw new ArgumentException("DefaultValue must be within [MinValue, MaxValue].", "theDefinition");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			if (string.IsNullOrWhiteSpace(owner)) throw new InvalidOperationException("A MOD owner context is required to register a grid attribute.");
			lock (sLock)
			{
				string ns = owner + ":" + theDefinition.Id.Trim();
				ModGridAttributeDefinition old;
				if (sDefs.TryGetValue(ns, out old) && old != null)
				{
					old.IsActive = false;
					theDefinition.NumericId = old.NumericId;
				}
				else theDefinition.NumericId = sNextNumericId++;
				theDefinition.OwnerId = owner; theDefinition.NamespacedId = ns; theDefinition.IsActive = true;
				sDefs[ns] = theDefinition;
				return ns;
			}
		}

		public static bool UnregisterGridAttribute(string theId)
		{
			string ns = NormalizeId(theId, Assembly.GetCallingAssembly());
			lock (sLock)
			{
				ModGridAttributeDefinition def;
				if (!sDefs.TryGetValue(ns, out def) || def == null) return false;
				def.IsActive = false; sDefs.Remove(ns); return true;
			}
		}

		public static int ClearGridAttributesByOwner(string theOwnerId)
		{
			int n = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, ModGridAttributeDefinition> kv in sDefs) if (kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++) { ModGridAttributeDefinition d = sDefs[keys[i]]; if (d != null) d.IsActive = false; sDefs.Remove(keys[i]); n++; }
			}
			return n;
		}

		public static string[] GetGridAttributeIds()
		{
			lock (sLock)
			{
				List<string> ids = new List<string>();
				foreach (KeyValuePair<string, ModGridAttributeDefinition> kv in sDefs) if (kv.Value != null && kv.Value.IsActive) ids.Add(kv.Key);
				return ids.ToArray();
			}
		}

		public static ModGridAttributeDefinition GetGridAttribute(string theId)
		{
			lock (sLock)
			{
				ModGridAttributeDefinition def;
				return sDefs.TryGetValue(NormalizeId(theId, Assembly.GetCallingAssembly()), out def) && def != null ? def : null;
			}
		}

		public static string GetGridAttributeId(string theId)
		{
			ModGridAttributeDefinition def = Find(theId, Assembly.GetCallingAssembly());
			return def != null ? def.NamespacedId : null;
		}

		private static ModGridAttributeDefinition Find(string theId, Assembly theCaller)
		{
			string ns = NormalizeId(theId, theCaller);
			ModGridAttributeDefinition def;
			return ns.Length > 0 && sDefs.TryGetValue(ns, out def) && def != null && def.IsActive ? def : null;
		}

		internal static ModGridAttributeDefinition FindActiveByNamespacedId(string theNamespacedId)
		{
			if (string.IsNullOrWhiteSpace(theNamespacedId)) return null;
			lock (sLock)
			{
				ModGridAttributeDefinition def;
				return sDefs.TryGetValue(theNamespacedId.Trim(), out def) && def != null && def.IsActive ? def : null;
			}
		}

		/// <summary>
		/// 收集某一行实际生效的所有自定义属性非零值（单格覆盖优先于整行值，整行值优先于定义 DefaultValue）。
		/// 同一属性在一行出现多个不同非零值时全部返回，调用方需逐一满足。
		/// </summary>
		internal static void CollectRowAttributeValues(Board theBoard, int theRow, List<KeyValuePair<ModGridAttributeDefinition, int>> theResults)
		{
			if (theBoard == null || theRow < 0 || theRow >= Rows(theBoard) || theResults == null) return;
			lock (sLock)
			{
				foreach (ModGridAttributeDefinition def in sDefs.Values)
				{
					if (def == null || !def.IsActive) continue;
					int[] rowValues = null;
					int[,] cells = null;
					bool hasRows = theBoard.mModGridRowAttributes != null && theBoard.mModGridRowAttributes.TryGetValue(def.NumericId, out rowValues) && rowValues != null;
					bool hasCells = theBoard.mModGridCellAttributes != null && theBoard.mModGridCellAttributes.TryGetValue(def.NumericId, out cells) && cells != null;
					if (!hasRows && !hasCells && def.DefaultValue == 0) continue;
					int rowFallback = hasRows && theRow < rowValues.Length ? rowValues[theRow] : def.DefaultValue;
					int last = int.MinValue;
					for (int x = 0; x < GridCols; x++)
					{
						int value = def.DefaultValue;
						if (hasCells && x < cells.GetLength(0) && theRow < cells.GetLength(1))
						{
							int cellValue = cells[x, theRow];
							value = cellValue != def.DefaultValue ? cellValue : rowFallback;
						}
						else value = rowFallback;
						if (value == 0 || value == last) continue;
						bool duplicate = false;
						for (int i = 0; i < theResults.Count; i++)
							if (object.ReferenceEquals(theResults[i].Key, def) && theResults[i].Value == value) { duplicate = true; break; }
						if (!duplicate) { theResults.Add(new KeyValuePair<ModGridAttributeDefinition, int>(def, value)); last = value; }
					}
				}
			}
		}

		internal static void ClearBoardStorage(Board theBoard)
		{
			if (theBoard == null) return;
			if (theBoard.mModGridCellAttributes == null) theBoard.mModGridCellAttributes = new Dictionary<int, int[,]>();
			else theBoard.mModGridCellAttributes.Clear();
			if (theBoard.mModGridRowAttributes == null) theBoard.mModGridRowAttributes = new Dictionary<int, int[]>();
			else theBoard.mModGridRowAttributes.Clear();
		}

		/// <summary>写入单格属性值（自动夹紧到定义的 MinValue..MaxValue）。属性/坐标无效或棋盘未初始化返回 false。</summary>
		public static bool SetCell(object theBoard, string theAttributeId, int theGridX, int theGridY, int theValue = 1)
		{
			Board board = theBoard as Board;
			if (board == null || theGridX < 0 || theGridX >= Cols(board) || theGridY < 0 || theGridY >= Rows(board)) return false;
			ModGridAttributeDefinition def = Find(theAttributeId, Assembly.GetCallingAssembly());
			if (def == null) return false;
			int v = Math.Max(def.MinValue, Math.Min(def.MaxValue, theValue));
			lock (sLock)
			{
				if (board.mModGridCellAttributes == null) board.mModGridCellAttributes = new Dictionary<int, int[,]>();
				int[,] cells;
				if (!board.mModGridCellAttributes.TryGetValue(def.NumericId, out cells) || cells == null) { cells = new int[GridCols, GridRows]; board.mModGridCellAttributes[def.NumericId] = cells; }
				cells[theGridX, theGridY] = v;
			}
			return true;
		}

		public static bool ClearCell(object theBoard, string theAttributeId, int theGridX, int theGridY)
		{
			ModGridAttributeDefinition def = Find(theAttributeId, Assembly.GetCallingAssembly());
			if (def == null) return false;
			Board board = theBoard as Board;
			if (board == null || theGridX < 0 || theGridX >= Cols(board) || theGridY < 0 || theGridY >= Rows(board)) return false;
			lock (sLock)
			{
				int[,] cells;
				if (board.mModGridCellAttributes != null && board.mModGridCellAttributes.TryGetValue(def.NumericId, out cells) && cells != null) cells[theGridX, theGridY] = def.DefaultValue;
			}
			return true;
		}

		public static int GetCell(object theBoard, string theAttributeId, int theGridX, int theGridY)
		{
			ModGridAttributeDefinition def = Find(theAttributeId, Assembly.GetCallingAssembly());
			if (def == null) return 0;
			Board board = theBoard as Board;
			if (board == null || theGridX < 0 || theGridX >= Cols(board) || theGridY < 0 || theGridY >= Rows(board)) return def.DefaultValue;
			lock (sLock)
			{
				int[,] cells;
				if (board.mModGridCellAttributes != null && board.mModGridCellAttributes.TryGetValue(def.NumericId, out cells) && cells != null) return cells[theGridX, theGridY];
			}
			return def.DefaultValue;
		}

		public static bool HasCell(object theBoard, string theAttributeId, int theGridX, int theGridY) { return GetCell(theBoard, theAttributeId, theGridX, theGridY) != 0; }

		/// <summary>写入整行属性值（所有列，背景默认或叠加；单格属性值优先/可覆盖行值，由 GetCellOrRow 组合）。</summary>
		public static bool SetRow(object theBoard, string theAttributeId, int theRow, int theValue = 1)
		{
			Board board = theBoard as Board;
			if (board == null || theRow < 0 || theRow >= Rows(board)) return false;
			ModGridAttributeDefinition def = Find(theAttributeId, Assembly.GetCallingAssembly());
			if (def == null) return false;
			int v = Math.Max(def.MinValue, Math.Min(def.MaxValue, theValue));
			lock (sLock)
			{
				if (board.mModGridRowAttributes == null) board.mModGridRowAttributes = new Dictionary<int, int[]>();
				int[] rows;
				if (!board.mModGridRowAttributes.TryGetValue(def.NumericId, out rows) || rows == null) { rows = new int[GridRows]; for (int i = 0; i < rows.Length; i++) rows[i] = def.DefaultValue; board.mModGridRowAttributes[def.NumericId] = rows; }
				rows[theRow] = v;
			}
			return true;
		}

		public static int GetRow(object theBoard, string theAttributeId, int theRow)
		{
			ModGridAttributeDefinition def = Find(theAttributeId, Assembly.GetCallingAssembly());
			if (def == null) return 0;
			Board board = theBoard as Board;
			if (board == null || theRow < 0 || theRow >= Rows(board)) return def.DefaultValue;
			lock (sLock)
			{
				int[] rows;
				if (board.mModGridRowAttributes != null && board.mModGridRowAttributes.TryGetValue(def.NumericId, out rows) && rows != null) return rows[theRow];
			}
			return def.DefaultValue;
		}

		public static bool HasRow(object theBoard, string theAttributeId, int theRow) { return GetRow(theBoard, theAttributeId, theRow) != 0; }

		/// <summary>读取格位最终属性：显式单元格值优先，否则回退整行属性（用于“五行岩浆”等行级属性，也可按格覆盖例外）。</summary>
		public static int GetCellOrRow(object theBoard, string theAttributeId, int theGridX, int theGridY)
		{
			ModGridAttributeDefinition def = Find(theAttributeId, Assembly.GetCallingAssembly());
			if (def == null) return 0;
			Board board = theBoard as Board;
			if (board == null) return def.DefaultValue;
			lock (sLock)
			{
				int[,] cells;
				if (board.mModGridCellAttributes != null && board.mModGridCellAttributes.TryGetValue(def.NumericId, out cells) && cells != null && theGridX >= 0 && theGridX < Cols(board) && theGridY >= 0 && theGridY < Rows(board) && cells[theGridX, theGridY] != def.DefaultValue) return cells[theGridX, theGridY];
				int[] rows;
				if (board.mModGridRowAttributes != null && board.mModGridRowAttributes.TryGetValue(def.NumericId, out rows) && rows != null && theGridY >= 0 && theGridY < Rows(board)) return rows[theGridY];
			}
			return def.DefaultValue;
		}

		public static bool HasCellOrRow(object theBoard, string theAttributeId, int theGridX, int theGridY) { return GetCellOrRow(theBoard, theAttributeId, theGridX, theGridY) != 0; }

		// ---- 原版格子地形/行走行属性的公开读写（用于空白模板搭建泳池、屋顶/高地等，以及配合自定义属性） ----
		/// <summary>原版格子地形整数：0=None、1=Grass、2=Dirt、3=Pool、4=HighGround。</summary>
		public static int GetNativeTerrain(object theBoard, int theGridX, int theGridY)
		{
			Board board = theBoard as Board;
			if (board == null || board.mGridSquareType == null || theGridX < 0 || theGridX >= Cols(board) || theGridY < 0 || theGridY >= Rows(board)) return 0;
			return (int)board.mGridSquareType[theGridX, theGridY];
		}
		/// <summary>设置原版格子地形整数（0=None、1=Grass、2=Dirt、3=Pool、4=HighGround）；不改变背景图，可用资源包或自定义绘制表现。</summary>
		public static bool SetNativeTerrain(object theBoard, int theGridX, int theGridY, int theTerrain)
		{
			Board board = theBoard as Board;
			if (board == null || board.mGridSquareType == null || theGridX < 0 || theGridX >= Cols(board) || theGridY < 0 || theGridY >= Rows(board) || theTerrain < 0 || theTerrain > 4) return false;
			board.mGridSquareType[theGridX, theGridY] = (GridSquareType)theTerrain; return true;
		}
		/// <summary>原版行走/种植行类型整数：0=Dirt、1=Normal、2=Pool、3=HighGround。</summary>
		public static int GetNativePlantRow(object theBoard, int theRow)
		{
			Board board = theBoard as Board;
			return board != null && board.mPlantRow != null && theRow >= 0 && theRow < Rows(board) ? (int)board.mPlantRow[theRow] : 0;
		}
		/// <summary>设置原版行走/种植行类型整数（0=Dirt、1=Normal、2=Pool、3=HighGround）；用于空白模板自行设计水面行/高地行。</summary>
		public static bool SetNativePlantRow(object theBoard, int theRow, int thePlantRow)
		{
			Board board = theBoard as Board;
			if (board == null || board.mPlantRow == null || theRow < 0 || theRow >= Rows(board) || thePlantRow < 0 || thePlantRow > 3) return false;
			board.mPlantRow[theRow] = (PlantRowType)thePlantRow; return true;
		}

		/// <summary>矩形批量写入格子属性（含边界）。</summary>
		public static int FillCells(object theBoard, string theAttributeId, int theMinGridX, int theMinGridY, int theMaxGridX, int theMaxGridY, int theValue = 1)
		{
			int n = 0;
			for (int x = Math.Max(0, theMinGridX); x <= Math.Min(GridCols - 1, theMaxGridX); x++)
				for (int y = Math.Max(0, theMinGridY); y <= Math.Min(GridRows - 1, theMaxGridY); y++)
					if (SetCell(theBoard, theAttributeId, x, y, theValue)) n++;
			return n;
		}

		// ---- 存档集成：存盘时按稳定命名空间 Id 导出有值的格/行；读档时重新解析当前注册定义并还原 ----

		internal static List<ModGridAttributeSavedState> ExportBoardAttributes(Board theBoard)
		{
			List<ModGridAttributeSavedState> result = new List<ModGridAttributeSavedState>();
			if (theBoard == null) return result;
			lock (sLock)
			{
				foreach (KeyValuePair<string, ModGridAttributeDefinition> kv in sDefs)
				{
					ModGridAttributeDefinition def = kv.Value;
					if (def == null || !def.IsActive || def.NumericId <= 0) continue;
					int[,] cells = null;
					int[] rows = null;
					bool hasCells = theBoard.mModGridCellAttributes != null && theBoard.mModGridCellAttributes.TryGetValue(def.NumericId, out cells) && cells != null;
					bool hasRows = theBoard.mModGridRowAttributes != null && theBoard.mModGridRowAttributes.TryGetValue(def.NumericId, out rows) && rows != null;
					if (!hasCells && !hasRows) continue;
					ModGridAttributeSavedState state = new ModGridAttributeSavedState();
					state.AttributeId = def.NamespacedId;
					if (hasCells)
					{
						for (int x = 0; x < cells.GetLength(0) && x < GridCols; x++)
							for (int y = 0; y < cells.GetLength(1) && y < GridRows; y++)
							{
								int v = Math.Max(def.MinValue, Math.Min(def.MaxValue, cells[x, y]));
								if (v == def.DefaultValue) continue;
								state.Cells.Add(new ModGridAttributeCellState { X = x, Y = y, Value = v });
							}
					}
					if (hasRows)
					{
						for (int y = 0; y < rows.Length && y < GridRows; y++)
						{
							int v = Math.Max(def.MinValue, Math.Min(def.MaxValue, rows[y]));
							if (v == def.DefaultValue) continue;
							state.Rows.Add(new ModGridAttributeRowState { Row = y, Value = v });
						}
					}
					if (state.Cells.Count > 0 || state.Rows.Count > 0) result.Add(state);
				}
			}
			return result;
		}

		internal static int ImportBoardAttributes(Board theBoard, List<ModGridAttributeSavedState> theStates)
		{
			if (theBoard == null) return 0;
			ClearBoardStorage(theBoard);
			if (theStates == null || theStates.Count == 0) return 0;
			int restored = 0;
			for (int i = 0; i < theStates.Count; i++)
			{
				ModGridAttributeSavedState state = theStates[i];
				if (state == null || string.IsNullOrWhiteSpace(state.AttributeId)) continue;
				ModGridAttributeDefinition def = FindActiveByNamespacedId(state.AttributeId.Trim());
				if (def == null)
				{
					Console.WriteLine("[mod_world] 读档跳过未知/已停用格位属性: " + state.AttributeId);
					continue;
				}
				if (state.Cells.Count > 0)
				{
					if (theBoard.mModGridCellAttributes == null) theBoard.mModGridCellAttributes = new Dictionary<int, int[,]>();
					int[,] cells = null;
					if (!theBoard.mModGridCellAttributes.TryGetValue(def.NumericId, out cells) || cells == null)
					{
						cells = new int[GridCols, GridRows];
						for (int x = 0; x < GridCols; x++) for (int y = 0; y < GridRows; y++) cells[x, y] = def.DefaultValue;
						theBoard.mModGridCellAttributes[def.NumericId] = cells;
					}
					for (int c = 0; c < state.Cells.Count; c++)
					{
						ModGridAttributeCellState cell = state.Cells[c];
						if (cell == null || cell.X < 0 || cell.X >= GridCols || cell.Y < 0 || cell.Y >= GridRows) continue;
						cells[cell.X, cell.Y] = Math.Max(def.MinValue, Math.Min(def.MaxValue, cell.Value));
					}
				}
				if (state.Rows.Count > 0)
				{
					if (theBoard.mModGridRowAttributes == null) theBoard.mModGridRowAttributes = new Dictionary<int, int[]>();
					int[] rows = null;
					if (!theBoard.mModGridRowAttributes.TryGetValue(def.NumericId, out rows) || rows == null)
					{
						rows = new int[GridRows];
						for (int y = 0; y < GridRows; y++) rows[y] = def.DefaultValue;
						theBoard.mModGridRowAttributes[def.NumericId] = rows;
					}
					for (int r = 0; r < state.Rows.Count; r++)
					{
						ModGridAttributeRowState row = state.Rows[r];
						if (row == null || row.Row < 0 || row.Row >= GridRows) continue;
						rows[row.Row] = Math.Max(def.MinValue, Math.Min(def.MaxValue, row.Value));
					}
				}
				restored++;
			}
			return restored;
		}
	}
	#endregion

	#region 自定义场景/格位物品
	public abstract class ModGridItemBehaviour
	{
		public virtual void OnSpawn(ModGridItem theItem) { }
		public virtual void OnUpdate(ModGridItem theItem) { }
		public virtual void OnDraw(ModGridItem theItem, ModDrawContext theDraw) { }
		public virtual void OnDeath(ModGridItem theItem) { }
		/// <summary>可破坏格位物品被统一战斗伤害扣除生命后回调（仅存活时回调；耗尽仍随后走 Remove）。</summary>
		public virtual void OnDamaged(ModGridItem theItem, int theDamage, object theSource) { }
		/// <summary>可选：与飞行投射物碰撞时回调。返回 true 表示成功阻挡/消耗投射物（自行处理耐久扣减/移除）。</summary>
		public virtual bool BlocksProjectile(ModGridItem theItem, object theProjectile) { return false; }
		/// <summary>可选阻挡语义：若此实例声明占据该格并禁止原版种植，返回 true（Board.CanPlantAt 会拒绝种植）。</summary>
		public virtual bool BlocksPlantingAt(ModGridItem theItem, int theGridX, int theGridY) { return false; }
	}

	public sealed class ModGridItemDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		/// <summary>默认逻辑尺寸（棋盘像素），可由实例 Width/Height 覆盖；不自动产生原版碰撞/占格。</summary>
		public int Width = 80, Height = 80;
		/// <summary>自定义排序权重（同层较低先画，仅影响自定义物品彼此绘制顺序）。</summary>
		public int LayerOrder = 0;
		/// <summary>关卡内渲染顺序（与 ModWorldRenderLayer / 棋盘 z 同刻度，越小越先绘制）。默认 ModWorldRenderLayer.Top（全部场上对象之后、UI 之前）。</summary>
		public int WorldZOrder = ModWorldRenderLayer.Top;
		public Action<ModGridItem> SpawnCallback;
		public Action<ModGridItem> UpdateCallback;
		public Action<ModGridItem, ModDrawContext> DrawCallback;
		public Action<ModGridItem> DeathCallback;
		public ModGridItemBehaviour Behaviour;
		/// <summary>植物视角阵营；默认中立。Zombie 表示植物方敌方。</summary>
		public ModGridFaction Faction = ModGridFaction.Neutral;
		/// <summary>是否可被子弹破坏；默认 false。原版等价物品默认同样不可破坏。</summary>
		public bool Destructible = false;
		/// <summary>是否允许被植物索敌/子弹命中；默认 false，可独立于可破坏标志设置。</summary>
		public bool TargetableByPlants = false;
		public bool TargetableByZombies = false;
		/// <summary>是否作为实体路障阻挡普通步行僵尸；为 true 时僵尸停下并以原版啃咬帧伤攻击。</summary>
		public bool BlocksZombieMovement = false;
		public bool BlocksPlantProjectiles = false;
		public bool BlocksZombieProjectiles = false;
		public ModGridZombieInteraction ZombieInteractions = ModGridZombieInteraction.None;
		/// <summary>可破坏物品生成时的生命值/上限（仅在 Destructible 时使用）。</summary>
		public int MaxHealth = 0;
		internal int NumericId;
	}

	/// <summary>自定义场景物品运行时实例（如自定义墓碑、传送门、草丛机关、拾取物等）。所有状态由 MOD 回调/行为驱动。</summary>
	public sealed class ModGridItem
	{
		internal Board mBoard;
		internal ModGridItemDefinition mDefinition;
		internal bool mDeathDispatched;
		/// <summary>MOD 附着在此实例上的键值数据（随 ModSaveApi 实体 KV 入档，热重载/卸载按 owner 清理）。</summary>
		internal Dictionary<string, Dictionary<string, string>> mModData;
		public object Board { get { return this.mBoard; } }
		public string DefinitionId { get { return this.mDefinition != null ? this.mDefinition.NamespacedId : string.Empty; } }
		public int DefinitionNumericId { get { return this.mDefinition != null ? this.mDefinition.NumericId : 0; } }
		public int GridX, GridY;
		public float X, Y;
		public int Width, Height;
		public int LayerOrder;
		/// <summary>关卡内渲染顺序（与 ModWorldRenderLayer / 棋盘 z 同刻度，越小越先绘制）；生成时继承定义值，可在实例上修改。</summary>
		public int WorldZOrder;
		public int Age;
		public int Timer, Timer2;
		public float CustomFloat;
		public object Data;
		/// <summary>运行时战斗元数据：生成时继承 Definition，可由 ModGridItemCombatApi 动态修改。</summary>
		public ModGridFaction Faction = ModGridFaction.Neutral;
		public bool Destructible = false;
		public bool TargetableByPlants = false;
		public bool TargetableByZombies = false;
		public bool BlocksZombieMovement = false;
		public bool BlocksPlantProjectiles = false;
		public bool BlocksZombieProjectiles = false;
		public ModGridZombieInteraction ZombieInteractions = ModGridZombieInteraction.None;
		public int Health = 0;
		public int MaxHealth = 0;
		public bool IsDead { get; private set; }
		/// <summary>是否仍存在棋盘的自定义物品列表。</summary>
		public bool IsValid { get { return ModWorldRuntime.IsLive(this) && this.mBoard?.mModGridItems?.Contains(this) == true; } }
		internal void Retire()
		{
			IsDead = true;
			mDeathDispatched = true;
			Data = null;
			mDefinition = null;
			mBoard = null;
		}
		internal Action CaptureForRollback()
		{
			var saved = (ModGridItem)MemberwiseClone();
			return () =>
			{
				mBoard = saved.mBoard; mDefinition = saved.mDefinition; Data = saved.Data;
				IsDead = saved.IsDead; mDeathDispatched = saved.mDeathDispatched;
				GridX = saved.GridX; GridY = saved.GridY; X = saved.X; Y = saved.Y;
				Width = saved.Width; Height = saved.Height; LayerOrder = saved.LayerOrder; WorldZOrder = saved.WorldZOrder;
				Age = saved.Age; Timer = saved.Timer; Timer2 = saved.Timer2; CustomFloat = saved.CustomFloat;
				Faction = saved.Faction; Destructible = saved.Destructible; TargetableByPlants = saved.TargetableByPlants; TargetableByZombies = saved.TargetableByZombies; BlocksZombieMovement = saved.BlocksZombieMovement; BlocksPlantProjectiles = saved.BlocksPlantProjectiles; BlocksZombieProjectiles = saved.BlocksZombieProjectiles; ZombieInteractions = saved.ZombieInteractions; Health = saved.Health; MaxHealth = saved.MaxHealth;
			};
		}
		public void MoveToCell(int theGridX, int theGridY)
		{
			this.GridX = theGridX; this.GridY = theGridY;
			if (this.mBoard != null) { this.X = this.mBoard.GridToPixelX(theGridX, theGridY); this.Y = this.mBoard.GridToPixelY(theGridX, theGridY); }
		}
		public void MoveToPixel(float theX, float theY) { this.X = theX; this.Y = theY; }
		/// <summary>从棋盘移除此物品，仅触发一次 OnDeath/DeathCallback。</summary>
		public void Remove()
		{
			if (this.IsDead) return;
			this.IsDead = true;
			if (this.mDeathDispatched) return;
			this.mDeathDispatched = true;
			ModWorldRuntime.FireGridItemDeath(this);
		}
	}

	public static class ModGridItemApi
	{
		internal static bool TryBlockProjectile(Board theBoard, Projectile theProjectile)
		{
			if (theBoard == null || theProjectile == null || theBoard.mModGridItems == null) return false;
			for (int i = 0; i < theBoard.mModGridItems.Count; i++)
			{
				ModGridItem item = theBoard.mModGridItems[i];
				if (item == null || item.IsDead || item.mDefinition == null) continue;
				// 已声明统一战斗元数据（僵尸方/可破坏/可索敌）的物品由宿主统一弹道伤害与溅射处理，避免与行为自定义扣血双算。
				if (item.Faction == ModGridFaction.Zombie && item.Destructible && item.TargetableByPlants && item.Health > 0) continue;
				ModGridItemBehaviour behaviour = item.mDefinition.Behaviour;
				if (behaviour == null) continue;
				bool blocked = false;
				try { blocked = behaviour.BlocksProjectile(item, theProjectile); } catch { }
				if (blocked) return true;
			}
			return false;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModGridItemDefinition> sDefs = new Dictionary<string, ModGridItemDefinition>(StringComparer.OrdinalIgnoreCase);
		private static int sNextNumericId = 1;

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner o = ModContext.ResolveOwner(theCaller);
			return o != null ? o.Id : ModContext.CurrentOwnerId;
		}
		private static string NormalizeId(string theInput, Assembly theCaller)
		{
			if (string.IsNullOrWhiteSpace(theInput)) return string.Empty;
			string s = theInput.Trim(); if (s.IndexOf(':') >= 0) return s;
			string owner = CallerOwner(theCaller); return string.IsNullOrEmpty(owner) ? s : owner + ":" + s;
		}
		public static string RegisterGridItem(ModGridItemDefinition theDefinition) { return RegisterGridItem(theDefinition, null); }
		public static string RegisterGridItem(ModGridItemDefinition theDefinition, string ownerOverride)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			if (string.IsNullOrWhiteSpace(theDefinition.Id)) throw new ArgumentException("Grid item Id is required.", "theDefinition");
			string owner = !string.IsNullOrWhiteSpace(ownerOverride) ? ownerOverride.Trim() : CallerOwner(Assembly.GetCallingAssembly());
			if (string.IsNullOrWhiteSpace(owner)) throw new InvalidOperationException("A MOD owner context is required to register a grid item.");
			lock (sLock)
			{
				string ns = owner + ":" + theDefinition.Id.Trim();
				ModGridItemDefinition old;
				if (sDefs.TryGetValue(ns, out old) && old != null) { old.IsActive = false; theDefinition.NumericId = old.NumericId; }
				else theDefinition.NumericId = sNextNumericId++;
				theDefinition.OwnerId = owner; theDefinition.NamespacedId = ns; theDefinition.IsActive = true; theDefinition.Width = Math.Max(0, theDefinition.Width); theDefinition.Height = Math.Max(0, theDefinition.Height);
				sDefs[ns] = theDefinition; return ns;
			}
		}
		public static bool UnregisterGridItem(string theId)
		{
			string ns = NormalizeId(theId, Assembly.GetCallingAssembly());
			lock (sLock) { ModGridItemDefinition d; if (!sDefs.TryGetValue(ns, out d) || d == null) return false; d.IsActive = false; sDefs.Remove(ns); return true; }
		}
		public static int ClearGridItemsByOwner(string theOwnerId)
		{
			int n = 0; lock (sLock)
			{
				List<string> keys = new List<string>(); foreach (KeyValuePair<string, ModGridItemDefinition> kv in sDefs) if (kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++) { ModGridItemDefinition d = sDefs[keys[i]]; if (d != null) d.IsActive = false; sDefs.Remove(keys[i]); n++; }
			}
			return n;
		}
		public static string[] GetGridItemIds()
		{
			lock (sLock) { List<string> ids = new List<string>(); foreach (KeyValuePair<string, ModGridItemDefinition> kv in sDefs) if (kv.Value != null && kv.Value.IsActive) ids.Add(kv.Key); return ids.ToArray(); }
		}
		public static ModGridItemDefinition GetGridItemDefinition(string theId) { return FindGridItemDefinition(theId, Assembly.GetCallingAssembly()); }
		private static ModGridItemDefinition FindGridItemDefinition(string theId, Assembly theCaller) { lock (sLock) { ModGridItemDefinition d; return sDefs.TryGetValue(NormalizeId(theId, theCaller), out d) && d != null ? d : null; } }

		/// <summary>在指定格位中心坐标生成自定义物品。</summary>
		public static ModGridItem Spawn(object theBoard, string theDefinitionId, int theGridX, int theGridY)
		{
			Board board = theBoard as Board; ModGridItemDefinition def = FindGridItemDefinition(theDefinitionId, Assembly.GetCallingAssembly());
			if (board == null || def == null || !def.IsActive) return null;
			int x = board.GridToPixelX(theGridX, theGridY), y = board.GridToPixelY(theGridX, theGridY);
			return SpawnRaw(board, def, theGridX, theGridY, x, y);
		}
		public static ModGridItem SpawnAtPixel(object theBoard, string theDefinitionId, int thePixelX, int thePixelY)
		{
			Board board = theBoard as Board; ModGridItemDefinition def = FindGridItemDefinition(theDefinitionId, Assembly.GetCallingAssembly());
			if (board == null || def == null || !def.IsActive) return null;
			int gx = board.PixelToGridX(thePixelX, (int)((double)thePixelY * 1.5));
			return SpawnRaw(board, def, Math.Max(-1, gx), -1, thePixelX, thePixelY);
		}
		private static ModGridItem SpawnRaw(Board theBoard, ModGridItemDefinition theDef, int theGridX, int theGridY, int theX, int theY)
		{
			ModGridItem item = new ModGridItem { mBoard = theBoard, mDefinition = theDef, GridX = theGridX, GridY = theGridY, X = theX, Y = theY, Width = theDef.Width, Height = theDef.Height, LayerOrder = theDef.LayerOrder, WorldZOrder = theDef.WorldZOrder, mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal), Faction = theDef.Faction, Destructible = theDef.Destructible, TargetableByPlants = theDef.TargetableByPlants, TargetableByZombies = theDef.TargetableByZombies, BlocksZombieMovement = theDef.BlocksZombieMovement, BlocksPlantProjectiles = theDef.BlocksPlantProjectiles, BlocksZombieProjectiles = theDef.BlocksZombieProjectiles, ZombieInteractions = theDef.ZombieInteractions, Health = theDef.Destructible ? Math.Max(0, theDef.MaxHealth) : 0, MaxHealth = theDef.Destructible ? Math.Max(0, theDef.MaxHealth) : 0 };
			if (theBoard.mModGridItems == null) theBoard.mModGridItems = new List<ModGridItem>();
			theBoard.mModGridItems.Add(item);
			ModWorldRuntime.FireGridItemSpawn(item);
			return item;
		}
		/// <summary>按生成顺序返回当前棋盘仍存活的自定义场景物品副本。</summary>
		public static ModGridItem[] GetAll(object theBoard)
		{
			Board board = theBoard as Board; if (board == null || board.mModGridItems == null) return new ModGridItem[0];
			List<ModGridItem> list = new List<ModGridItem>(); for (int i = 0; i < board.mModGridItems.Count; i++) { ModGridItem it = board.mModGridItems[i]; if (ModWorldRuntime.IsLive(it)) list.Add(it); }
			return list.ToArray();
		}
		public static int Count(object theBoard) { return GetAll(theBoard).Length; }
		public static int RemoveAll(object theBoard)
		{
			Board board = theBoard as Board; if (board == null || board.mModGridItems == null) return 0;
			int n = 0; for (int i = board.mModGridItems.Count - 1; i >= 0; i--) { ModGridItem it = board.mModGridItems[i]; if (it != null && !it.IsDead) { it.Remove(); n++; } }
			return n;
		}
	}

	/// <summary>自定义格位物品的阻挡查询（由 Board.CanPlantAt 调用；无实例/无行为时零分配短路）。</summary>
	internal static class ModGridPlacementApi
	{
		internal static bool IsPlantingBlocked(Board theBoard, int theGridX, int theGridY)
		{
			if (theBoard == null || theBoard.mModGridItems == null || theBoard.mModGridItems.Count == 0) return false;
			for (int i = 0; i < theBoard.mModGridItems.Count; i++)
			{
				ModGridItem it = theBoard.mModGridItems[i];
				if (!ModWorldRuntime.IsLive(it)) continue;
				ModGridItemBehaviour b = it.mDefinition.Behaviour;
				if (b == null) continue;
				try { if (b.BlocksPlantingAt(it, theGridX, theGridY)) return true; }
				catch (Exception ex) { try { Console.WriteLine("[mod_world] BlocksPlantingAt exception isolated: " + ex.Message); } catch { } }
			}
			return false;
		}
	}
	#endregion

	#region 自定义金币 / 阳光
	public abstract class ModCoinBehaviour
	{
		public virtual void OnSpawn(ModCoin theCoin) { }
		public virtual void OnUpdate(ModCoin theCoin) { }
		public virtual void OnCollect(ModCoin theCoin) { }
		public virtual void OnDraw(ModCoin theCoin, ModDrawContext theDraw) { }
		public virtual void OnDeath(ModCoin theCoin) { }
	}

	/// <summary>自定义金币/阳光/货币投影定义。空白模板默认只存在并根据 ApplyVelocity/Gravity 移动位置，不自动收集或绘制，全部由 MOD 自定义。</summary>
	public sealed class ModCoinDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public int Width = 28, Height = 28;
		/// <summary>收集时默认增加的阳光货币（0=不加）；如25即25阳光。</summary>
		public int SunValue;
		/// <summary>收集时默认增加的金币货币（0=不加）。</summary>
		public int MoneyValue;
		/// <summary>自动寿命 tick（&lt;=0 不限）；Age&gt;=该值时自动移除。</summary>
		public int LifetimeTicks;
		/// <summary>是否按实例 VelocityX/Y 与 Gravity 自动逐tick移动（默认true）；false=完全由回调写坐标。</summary>
		public bool ApplyVelocity = true;
		/// <summary>每 tick 加到 VelocityY 的重力（默认0）。</summary>
		public float Gravity;
		/// <summary>Collect() 调用回调后是否自动把 SunValue 加到棋盘阳光、MoneyValue 加到玩家金币（默认 true）。</summary>
		public bool AutoAwardOnCollect = true;
		public int LayerOrder = 0;
		/// <summary>关卡内渲染顺序（与 ModWorldRenderLayer / 棋盘 z 同刻度，越小越先绘制）。默认 ModWorldRenderLayer.Top（全部场上对象之后、UI 之前）。</summary>
		public int WorldZOrder = ModWorldRenderLayer.Top;
		public Action<ModCoin> SpawnCallback;
		public Action<ModCoin> UpdateCallback;
		public Action<ModCoin> CollectCallback;
		public Action<ModCoin, ModDrawContext> DrawCallback;
		public Action<ModCoin> DeathCallback;
		public ModCoinBehaviour Behaviour;
		internal int NumericId;
	}

	public sealed class ModCoin
	{
		internal Board mBoard;
		internal ModCoinDefinition mDefinition;
		internal bool mDeathDispatched;
		/// <summary>MOD 附着在此实例上的键值数据（随 ModSaveApi 实体 KV 入档，热重载/卸载按 owner 清理）。</summary>
		internal Dictionary<string, Dictionary<string, string>> mModData;
		public object Board { get { return this.mBoard; } }
		public string DefinitionId { get { return this.mDefinition != null ? this.mDefinition.NamespacedId : string.Empty; } }
		public int DefinitionNumericId { get { return this.mDefinition != null ? this.mDefinition.NumericId : 0; } }
		public float X, Y;
		public float VelocityX, VelocityY;
		public int Width, Height, LayerOrder;
		/// <summary>关卡内渲染顺序（与 ModWorldRenderLayer / 棋盘 z 同刻度，越小越先绘制）；生成时继承定义值，可在实例上修改。</summary>
		public int WorldZOrder;
		public int SunValue { get { return this.mDefinition != null ? this.mDefinition.SunValue : 0; } }
		public int MoneyValue { get { return this.mDefinition != null ? this.mDefinition.MoneyValue : 0; } }
		/// <summary>是否逐tick应用 VelocityX/Y 与 Gravity；默认继承定义 ApplyVelocity，可在实例上关闭接管运动。</summary>
		public bool UseDefaultMotion;
		public int Age;
		public int Timer, Timer2;
		public float CustomFloat;
		public object Data;
		public bool IsDead { get; private set; }
		public bool IsCollected { get; private set; }
		public bool IsValid { get { return ModWorldRuntime.IsLive(this) && this.mBoard?.mModCoins?.Contains(this) == true; } }
		internal void Retire()
		{
			IsDead = true;
			mDeathDispatched = true;
			Data = null;
			mDefinition = null;
			mBoard = null;
		}
		internal Action CaptureForRollback()
		{
			var saved = (ModCoin)MemberwiseClone();
			return () =>
			{
				mBoard = saved.mBoard; mDefinition = saved.mDefinition; Data = saved.Data;
				IsDead = saved.IsDead; IsCollected = saved.IsCollected; mDeathDispatched = saved.mDeathDispatched;
				X = saved.X; Y = saved.Y; VelocityX = saved.VelocityX; VelocityY = saved.VelocityY;
				Width = saved.Width; Height = saved.Height; LayerOrder = saved.LayerOrder; WorldZOrder = saved.WorldZOrder;
				Age = saved.Age; Timer = saved.Timer; Timer2 = saved.Timer2; CustomFloat = saved.CustomFloat;
				UseDefaultMotion = saved.UseDefaultMotion;
			};
		}
		public void MoveTo(float theX, float theY) { this.X = theX; this.Y = theY; }
		/// <summary>收集：触发 OnCollect/CollectCallback，按定义自动结算阳光/金币，然后移除（触发一次死亡回调）。</summary>
		public void Collect()
		{
			if (this.IsCollected || !ModWorldRuntime.IsLive(this)) return;
			this.IsCollected = true;
			ModWorldRuntime.FireCoinCollect(this);
			if (ModWorldRuntime.IsLive(this) && this.mDefinition.AutoAwardOnCollect)
			{
				try
				{
					if (this.mDefinition.SunValue > 0 && this.mBoard != null) this.mBoard.mSunMoney += this.mDefinition.SunValue;
					if (this.mDefinition.MoneyValue > 0 && this.mBoard != null && this.mBoard.mApp != null && this.mBoard.mApp.mPlayerInfo != null) this.mBoard.mApp.mPlayerInfo.mCoins += this.mDefinition.MoneyValue;
				}
				catch { }
			}
			this.Remove();
		}
		/// <summary>移除（不结算货币），仅触发一次 OnDeath/DeathCallback。</summary>
		public void Remove()
		{
			if (this.IsDead) return;
			this.IsDead = true;
			if (this.mDeathDispatched) return;
			this.mDeathDispatched = true;
			ModWorldRuntime.FireCoinDeath(this);
		}
	}

	public static class ModCoinApi
	{
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModCoinDefinition> sDefs = new Dictionary<string, ModCoinDefinition>(StringComparer.OrdinalIgnoreCase);
		private static int sNextNumericId = 1;
		private static string CallerOwner(Assembly theCaller) { ModOwner o = ModContext.ResolveOwner(theCaller); return o != null ? o.Id : ModContext.CurrentOwnerId; }
		private static string NormalizeId(string theInput, Assembly theCaller)
		{
			if (string.IsNullOrWhiteSpace(theInput)) return string.Empty;
			string s = theInput.Trim(); if (s.IndexOf(':') >= 0) return s;
			string owner = CallerOwner(theCaller); return string.IsNullOrEmpty(owner) ? s : owner + ":" + s;
		}
		public static string RegisterCoin(ModCoinDefinition theDefinition) { return RegisterCoin(theDefinition, null); }
		public static string RegisterCoin(ModCoinDefinition theDefinition, string ownerOverride)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			if (string.IsNullOrWhiteSpace(theDefinition.Id)) throw new ArgumentException("Coin Id is required.", "theDefinition");
			string owner = !string.IsNullOrWhiteSpace(ownerOverride) ? ownerOverride.Trim() : CallerOwner(Assembly.GetCallingAssembly());
			if (string.IsNullOrWhiteSpace(owner)) throw new InvalidOperationException("A MOD owner context is required to register a coin.");
			lock (sLock)
			{
				string ns = owner + ":" + theDefinition.Id.Trim();
				ModCoinDefinition old;
				if (sDefs.TryGetValue(ns, out old) && old != null) { old.IsActive = false; theDefinition.NumericId = old.NumericId; }
				else theDefinition.NumericId = sNextNumericId++;
				theDefinition.OwnerId = owner; theDefinition.NamespacedId = ns; theDefinition.IsActive = true; theDefinition.Width = Math.Max(1, theDefinition.Width); theDefinition.Height = Math.Max(1, theDefinition.Height); theDefinition.SunValue = Math.Max(0, theDefinition.SunValue); theDefinition.MoneyValue = Math.Max(0, theDefinition.MoneyValue);
				sDefs[ns] = theDefinition; return ns;
			}
		}
		public static bool UnregisterCoin(string theId)
		{
			string ns = NormalizeId(theId, Assembly.GetCallingAssembly()); lock (sLock) { ModCoinDefinition d; if (!sDefs.TryGetValue(ns, out d) || d == null) return false; d.IsActive = false; sDefs.Remove(ns); return true; }
		}
		public static int ClearCoinsByOwner(string theOwnerId)
		{
			int n = 0; lock (sLock)
			{
				List<string> keys = new List<string>(); foreach (KeyValuePair<string, ModCoinDefinition> kv in sDefs) if (kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++) { ModCoinDefinition d = sDefs[keys[i]]; if (d != null) d.IsActive = false; sDefs.Remove(keys[i]); n++; }
			}
			return n;
		}
		public static string[] GetCoinIds()
		{
			lock (sLock) { List<string> ids = new List<string>(); foreach (KeyValuePair<string, ModCoinDefinition> kv in sDefs) if (kv.Value != null && kv.Value.IsActive) ids.Add(kv.Key); return ids.ToArray(); }
		}
		public static ModCoinDefinition GetCoinDefinition(string theId) { return FindCoinDefinition(theId, Assembly.GetCallingAssembly()); }
		private static ModCoinDefinition FindCoinDefinition(string theId, Assembly theCaller) { lock (sLock) { ModCoinDefinition d; return sDefs.TryGetValue(NormalizeId(theId, theCaller), out d) && d != null ? d : null; } }
		public static ModCoin Spawn(object theBoard, string theDefinitionId, float theX, float theY, float theVelocityX = 0f, float theVelocityY = 0f)
		{
			Board board = theBoard as Board; ModCoinDefinition def = FindCoinDefinition(theDefinitionId, Assembly.GetCallingAssembly());
			if (board == null || def == null || !def.IsActive) return null;
			ModCoin coin = new ModCoin { mBoard = board, mDefinition = def, X = theX, Y = theY, VelocityX = float.IsNaN(theVelocityX) || float.IsInfinity(theVelocityX) ? 0f : theVelocityX, VelocityY = float.IsNaN(theVelocityY) || float.IsInfinity(theVelocityY) ? 0f : theVelocityY, Width = def.Width, Height = def.Height, LayerOrder = def.LayerOrder, WorldZOrder = def.WorldZOrder, UseDefaultMotion = def.ApplyVelocity, mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal) };
			if (board.mModCoins == null) board.mModCoins = new List<ModCoin>();
			board.mModCoins.Add(coin);
			ModWorldRuntime.FireCoinSpawn(coin);
			return coin;
		}
		public static ModCoin[] GetAll(object theBoard)
		{
			Board board = theBoard as Board; if (board == null || board.mModCoins == null) return new ModCoin[0];
			List<ModCoin> list = new List<ModCoin>(); for (int i = 0; i < board.mModCoins.Count; i++) { ModCoin c = board.mModCoins[i]; if (ModWorldRuntime.IsLive(c)) list.Add(c); }
			return list.ToArray();
		}
		public static int Count(object theBoard) { return GetAll(theBoard).Length; }
		public static int RemoveAll(object theBoard)
		{
			Board board = theBoard as Board; if (board == null || board.mModCoins == null) return 0;
			int n = 0; for (int i = board.mModCoins.Count - 1; i >= 0; i--) { ModCoin c = board.mModCoins[i]; if (c != null && !c.IsDead) { c.Remove(); n++; } }
			return n;
		}
	}
	#endregion

	/// <summary>引擎内部驱动：只分发已注册的回调/空白行为，异常逐个隔离；清空列表时不销毁仍由 MOD 持有的对象。</summary>
	internal static class ModWorldRuntime
	{
		private static bool OwnedBy(string id, string owner) =>
			!string.IsNullOrEmpty(owner) && string.Equals(id, owner, StringComparison.OrdinalIgnoreCase);

		// 热重载在游戏线程上同步执行。回滚时沿用旧实例身份与原来的列表位置，
		// 使失败入口的回调无法留下多余的场上对象。
		internal static Action CaptureForRollback(Board board, string owner)
		{
			if (board == null) return null;
			var restores = new List<Action>();
			if (board.mModGridItems != null)
				for (int i = 0; i < board.mModGridItems.Count; ++i)
				{
					var item = board.mModGridItems[i];
					if (!IsLive(item) || !OwnedBy(item.mDefinition.OwnerId, owner)) continue;
					int index = i;
					var restore = item.CaptureForRollback();
					restores.Add(() => { restore(); board.mModGridItems.Insert(Math.Min(index, board.mModGridItems.Count), item); });
				}
			if (board.mModCoins != null)
				for (int i = 0; i < board.mModCoins.Count; ++i)
				{
					var coin = board.mModCoins[i];
					if (!IsLive(coin) || !OwnedBy(coin.mDefinition.OwnerId, owner)) continue;
					int index = i;
					var restore = coin.CaptureForRollback();
					restores.Add(() => { restore(); board.mModCoins.Insert(Math.Min(index, board.mModCoins.Count), coin); });
				}
			return () =>
			{
				FinishOwnerChange(board, owner, false);
				foreach (Action restore in restores) restore();
				FinishOwnerChange(board, owner, true);
			};
		}

		internal static void FinishOwnerChange(Board board, string owner, bool rebind)
		{
			if (board == null) return;
			board.mModGridItems?.RemoveAll(item =>
			{
				if (!OwnedBy(item?.mDefinition?.OwnerId, owner) || (rebind && IsLive(item))) return false;
				item.Retire();
				return true;
			});
			board.mModCoins?.RemoveAll(coin =>
			{
				if (!OwnedBy(coin?.mDefinition?.OwnerId, owner) || (rebind && IsLive(coin))) return false;
				coin.Retire();
				return true;
			});
		}

		// 只有旧定义被停用后才会查找替代定义。同一套查找也保护“首次更新前存档”
		// 以及回滚流程：旧实例可自动重新绑定到同名的新定义。
		internal static bool IsLive(ModGridItem item)
		{
			if (item == null || item.IsDead || item.mDefinition == null) return false;
			if (item.mDefinition.IsActive) return true;
			var current = ModGridItemApi.GetGridItemDefinition(item.DefinitionId);
			if (current == null || !current.IsActive) return false;
			item.mDefinition = current;
			return true;
		}

		internal static bool IsLive(ModCoin coin)
		{
			if (coin == null || coin.IsDead || coin.mDefinition == null) return false;
			if (coin.mDefinition.IsActive) return true;
			var current = ModCoinApi.GetCoinDefinition(coin.DefinitionId);
			if (current == null || !current.IsActive) return false;
			coin.mDefinition = current;
			return true;
		}

		internal static int MaxRenderItems(Board theBoard)
		{
			if (theBoard == null) return 0;
			return (theBoard.mModGridItems?.Count ?? 0) + (theBoard.mModCoins?.Count ?? 0)
				+ ModWorldRenderOrderApi.SnapshotActive().Length;
		}

		private static void LogError(string where, Exception ex) { try { ModDiagnostics.Log("World", where + ": " + ex.Message); } catch { } }
		internal static void FireGridItemSpawn(ModGridItem theItem)
		{
			var d = theItem.mDefinition;
			if (d?.IsActive != true) return;
			try
			{
				d.Behaviour?.OnSpawn(theItem);
				if (d.IsActive) d.SpawnCallback?.Invoke(theItem);
			}
			catch (Exception ex) { LogError("GridItem.OnSpawn", ex); }
		}
		internal static void FireGridItemDeath(ModGridItem theItem)
		{
			var d = theItem.mDefinition;
			if (d?.IsActive != true) return;
			try
			{
				d.Behaviour?.OnDeath(theItem);
				if (d.IsActive) d.DeathCallback?.Invoke(theItem);
			}
			catch (Exception ex) { LogError("GridItem.OnDeath", ex); }
		}
		internal static void FireCoinSpawn(ModCoin theCoin)
		{
			var d = theCoin.mDefinition;
			if (d?.IsActive != true) return;
			try
			{
				d.Behaviour?.OnSpawn(theCoin);
				if (d.IsActive) d.SpawnCallback?.Invoke(theCoin);
			}
			catch (Exception ex) { LogError("Coin.OnSpawn", ex); }
		}
		internal static void FireCoinCollect(ModCoin theCoin)
		{
			var d = theCoin.mDefinition;
			if (d?.IsActive != true) return;
			try
			{
				d.Behaviour?.OnCollect(theCoin);
				if (d.IsActive) d.CollectCallback?.Invoke(theCoin);
			}
			catch (Exception ex) { LogError("Coin.OnCollect", ex); }
		}
		internal static void FireCoinDeath(ModCoin theCoin)
		{
			var d = theCoin.mDefinition;
			if (d?.IsActive != true) return;
			try
			{
				d.Behaviour?.OnDeath(theCoin);
				if (d.IsActive) d.DeathCallback?.Invoke(theCoin);
			}
			catch (Exception ex) { LogError("Coin.OnDeath", ex); }
		}

		// 回调可能修改其所在列表。使用共享数组池时仍保持同样的 tick 边界，
		// 且不会在池中残留对旧棋盘的引用。
		private static void UpdateSnapshot<T>(List<T> live, Action<T> update, Predicate<T> remove)
		{
			int count = live?.Count ?? 0;
			if (count == 0) return;
			var snapshot = ArrayPool<T>.Shared.Rent(count);
			try
			{
				live.CopyTo(snapshot);
				for (int i = 0; i < count; ++i) update(snapshot[i]);
				live.RemoveAll(remove);
			}
			finally { ArrayPool<T>.Shared.Return(snapshot, clearArray: true); }
		}

		internal static void Update(Board theBoard)
		{
			if (theBoard == null) return;
			UpdateSnapshot(theBoard.mModGridItems, static it =>
			{
				if (!IsLive(it)) return;
				it.Age++;
				var d = it.mDefinition;
				try
				{
					d.Behaviour?.OnUpdate(it);
					if (!it.IsDead && d.IsActive) d.UpdateCallback?.Invoke(it);
				}
				catch (Exception ex) { LogError("GridItem.OnUpdate", ex); }
			}, static it => it == null || it.IsDead);
			UpdateSnapshot(theBoard.mModCoins, static coin =>
			{
				if (!IsLive(coin)) return;
				coin.Age++;
				var d = coin.mDefinition;
				if (coin.UseDefaultMotion)
				{
					coin.VelocityY += d.Gravity;
					coin.X += coin.VelocityX; coin.Y += coin.VelocityY;
				}
				try
				{
					d.Behaviour?.OnUpdate(coin);
					if (!coin.IsDead && d.IsActive) d.UpdateCallback?.Invoke(coin);
				}
				catch (Exception ex) { LogError("Coin.OnUpdate", ex); }
				if (!coin.IsDead && d.IsActive && d.LifetimeTicks > 0 && coin.Age >= d.LifetimeTicks) coin.Remove();
			}, static c => c == null || c.IsDead);
		}

		// ---- 关卡内渲染顺序：自定义格位物品 / 金币 / 注册绘制回调按 WorldZOrder 参与棋盘统一 z 排序 ----
		private struct WorldDrawEntry
		{
			public int Z;
			public int LayerOrder;
			public int Seq;
			public ModGridItem GridItem;
			public ModCoin Coin;
			public ModWorldDrawRegistration Registration;
		}

		private static readonly List<WorldDrawEntry> sWorldEntries = new List<WorldDrawEntry>(32);

		private static void BuildEntries(Board theBoard, List<WorldDrawEntry> theOut)
		{
			theOut.Clear();
			int seq = 0;
			if (theBoard.mModGridItems != null && theBoard.mModGridItems.Count > 0)
			{
				for (int i = 0; i < theBoard.mModGridItems.Count; i++)
				{
					ModGridItem it = theBoard.mModGridItems[i];
					if (!IsLive(it)) continue;
					theOut.Add(new WorldDrawEntry { Z = it.WorldZOrder, LayerOrder = it.LayerOrder, Seq = seq++, GridItem = it });
				}
			}
			if (theBoard.mModCoins != null && theBoard.mModCoins.Count > 0)
			{
				for (int i = 0; i < theBoard.mModCoins.Count; i++)
				{
					ModCoin coin = theBoard.mModCoins[i];
					if (!IsLive(coin)) continue;
					theOut.Add(new WorldDrawEntry { Z = coin.WorldZOrder, LayerOrder = coin.LayerOrder, Seq = seq++, Coin = coin });
				}
			}
			ModWorldDrawRegistration[] regs = ModWorldRenderOrderApi.SnapshotActive();
			for (int i = 0; i < regs.Length; i++)
			{
				ModWorldDrawRegistration reg = regs[i];
				if (reg == null || !reg.IsActive) continue;
				if (!reg.DrawInNonLevelScenes && !ModUIApi.IsLevelScene()) continue;
				theOut.Add(new WorldDrawEntry { Z = reg.ZOrder, LayerOrder = 0, Seq = seq++, Registration = reg });
			}
			// 已经有序的列表无需排序；并列项由 Seq 按生成/注册先后决定顺序。
			for (int i = 1; i < theOut.Count; i++)
			{
				if (CompareEntry(theOut[i - 1], theOut[i]) <= 0) continue;
				theOut.Sort(sEntryComparison);
				break;
			}
		}

		private static readonly Comparison<WorldDrawEntry> sEntryComparison = CompareEntry;

		private static int CompareEntry(WorldDrawEntry a, WorldDrawEntry b)
		{
			if (a.Z != b.Z) return a.Z.CompareTo(b.Z);
			if (a.LayerOrder != b.LayerOrder) return a.LayerOrder.CompareTo(b.LayerOrder);
			return a.Seq.CompareTo(b.Seq);
		}

		/// <summary>棋盘渲染列表收集阶段调用：把存活的自定义格位物品/金币/世界绘制回调追加为 RenderItem，参与统一排序。</summary>
		internal static void CollectRenderItems(Board theBoard, RenderItem[] theRenderList, ref int theCurRenderItem)
		{
			if (theBoard == null || theRenderList == null) return;
			try
			{
				BuildEntries(theBoard, sWorldEntries);
				for (int i = 0; i < sWorldEntries.Count; i++)
				{
					if (theCurRenderItem >= theRenderList.Length) break;
					WorldDrawEntry e = sWorldEntries[i];
					RenderItem ri = theRenderList[theCurRenderItem];
					if (ri == null) break;
					ri.mZPos = e.Z;
					ri.mModGridItem = e.GridItem; ri.mModCoin = e.Coin; ri.mModWorldDraw = e.Registration;
					ri.mGameObject = null;
					ri.mRenderObjectType = e.GridItem != null ? RenderObjectType.RENDER_ITEM_MOD_GRID_ITEM : (e.Coin != null ? RenderObjectType.RENDER_ITEM_MOD_COIN : RenderObjectType.RENDER_ITEM_MOD_WORLD_DRAW);
					ri.id = (long)theCurRenderItem;
					theCurRenderItem++;
				}
			}
			catch (Exception ex) { LogError("CollectRenderItems", ex); }
			finally { sWorldEntries.Clear(); }
		}

		internal static void DrawGridItem(Graphics g, Board theBoard, ModGridItem theItem)
		{
			if (g == null || theBoard == null || !IsLive(theItem)) return;
			ModGridItemDefinition d = theItem.mDefinition; if (d == null) return;
			BeginWorldDraw();
			try
			{
				ModDrawContext ctx = new ModDrawContext(g, theBoard, d.OwnerId, theItem);
				if (d.Behaviour != null) d.Behaviour.OnDraw(theItem, ctx);
				if (d.IsActive && d.DrawCallback != null) d.DrawCallback(theItem, ctx);
			}
			catch (Exception ex) { LogError("GridItem.OnDraw", ex); }
			finally { EndWorldDraw(); }
		}

		internal static void DrawCoin(Graphics g, Board theBoard, ModCoin theCoin)
		{
			if (g == null || theBoard == null || !IsLive(theCoin)) return;
			ModCoinDefinition d = theCoin.mDefinition; if (d == null) return;
			BeginWorldDraw();
			try
			{
				ModDrawContext ctx = new ModDrawContext(g, theBoard, d.OwnerId, theCoin);
				if (d.Behaviour != null) d.Behaviour.OnDraw(theCoin, ctx);
				if (d.IsActive && d.DrawCallback != null) d.DrawCallback(theCoin, ctx);
			}
			catch (Exception ex) { LogError("Coin.OnDraw", ex); }
			finally { EndWorldDraw(); }
		}

		internal static void DrawRegistered(Graphics g, Board theBoard, ModWorldDrawRegistration theRegistration)
		{
			if (g == null || theBoard == null || theRegistration == null || !theRegistration.IsActive || theRegistration.Draw == null) return;
			BeginWorldDraw();
			try
			{
				ModDrawContext ctx = new ModDrawContext(g, theBoard, theRegistration.OwnerId, null);
				theRegistration.Draw(ctx);
			}
			catch (Exception ex) { LogError("WorldDraw", ex); }
			finally { EndWorldDraw(); }
		}

		private static void BeginWorldDraw()
		{
			try { ModRendering.BeginOperation(); } catch { }
		}

		private static void EndWorldDraw()
		{
			try { ModRendering.EndOperation(); } catch { }
			try { ModRendering.FlushPending(); } catch { }
		}

		/// <summary>一次性按 z 顺序绘制全部 MOD 世界层条目（独立入口；棋盘渲染走 RenderItem 排序路径）。</summary>
		internal static void Draw(Graphics g, Board theBoard)
		{
			if (g == null || theBoard == null) return;
			try
			{
				BuildEntries(theBoard, sWorldEntries);
				for (int i = 0; i < sWorldEntries.Count; i++)
				{
					WorldDrawEntry e = sWorldEntries[i];
					if (e.GridItem != null) DrawGridItem(g, theBoard, e.GridItem);
					else if (e.Coin != null) DrawCoin(g, theBoard, e.Coin);
					else if (e.Registration != null) DrawRegistered(g, theBoard, e.Registration);
				}
			}
			catch (Exception ex) { LogError("Draw", ex); }
			finally { sWorldEntries.Clear(); }
		}
	}
}
