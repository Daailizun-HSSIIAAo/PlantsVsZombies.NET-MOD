// ============================================================================
// 自定义地图 / 场景注册表
// * 地图是一个隐藏的自定义关卡（默认 BlankTemplate 空白沙盒），OnReady 时替换棋盘的地形与背景；
// * IsSandbox = false 时该隐藏关卡改为可玩关卡（有选卡、有波次调度），仍由 OnReady 覆盖地形/坡度/背景；
//   出怪池用 ModLevelSpawnApi.SetAllowedZombieTypes(地图 Id, ...) 显式设置；
// * 用原生地形语义组合同一张地图：GRASS(普通草坪)、DIRT(不可种植)、POOL(水域)、
//   ROOF(屋顶高台)，可自由指定列数(1~12)与行数(1~8)；
// * Backdrop 选择场景主题（白天/黑夜/泳池/浓雾/屋顶/屋顶Boss），
//   BackgroundArtId 可在主题之上覆盖一张 MOD 美术背景。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Graphics;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>地图格子的地形类型，沿用原版种植规则。</summary>
	public enum ModMapCellType
	{
		None = 0,
		Grass = 1,
		Dirt = 2,
		Pool = 3,
		Roof = 4
	}

	/// <summary>地图的默认背景与场景主题（决定原生夜景/泳池/屋顶/浓雾等规则）。</summary>
	public enum ModMapBackdrop
	{
		Day = 0,
		Night = 1,
		Pool = 2,
		Fog = 3,
		Roof = 4,
		Boss = 5
	}

	/// <summary>自定义背景的绘制模式。</summary>
	public enum ModBackdropDrawMode
	{
		/// <summary>沿用主题原生背景的展示矩形（默认：按原生 1121×480 展示尺寸拉伸，宽素材会被压扁）。</summary>
		NativeRect = 0,
		/// <summary>原始像素 1:1 绘制（不缩放、不变形），按 BackdropOffsetX/Y 锚点放入世界；适合 1880×720 等宽素材。</summary>
		NativePixels = 1,
		/// <summary>等比缩放铺满当前虚拟视口（cover 裁切），BackdropOffsetX/Y 调整取景中心。</summary>
		Cover = 2
	}

	/// <summary>自定义背景最终绘制参数（由 ModMapRegistry 依据地图定义与当前视口计算）。</summary>
	public struct ModBackdropPlacement
	{
		/// <summary>NativePixels：原始像素 1:1 绘制（使用 DrawX/DrawY/Source*，按源尺寸绘制）。</summary>
		public bool UseNativePixels;
		/// <summary>Cover：按 DrawX/DrawY/DrawWidth/DrawHeight 绘制 Source* 裁切区域。</summary>
		public bool UseScaled;
		public int DrawX;
		public int DrawY;
		public int DrawWidth;
		public int DrawHeight;
		public int SourceX;
		public int SourceY;
		public int SourceWidth;
		public int SourceHeight;
	}

	/// <summary>
	/// 自定义地图定义。注册后 Id 会变成全局唯一的 owner:local；Columns/Rows 与 Cells 会复制，
	/// 注册后修改原数组不会影响已注册的地图。默认全部格子为 Grass。
	/// </summary>
	public sealed class ModMapDefinition
	{
		public string OwnerId = string.Empty;
		/// <summary>注册前可填本地 Id；Register 返回后为 owner:local，可直接传给 Launch/RegisterEntry。</summary>
		public string Id = string.Empty;
		public string Name = string.Empty;
		/// <summary>可玩列数，1~12（默认 9；原版为 9，MOD 地图可扩展）。</summary>
		public int Columns = 9;
		/// <summary>可玩行数，1~8（默认 5；原版为 5/6，MOD 地图可扩展）。</summary>
		public int Rows = 5;
		/// <summary>
		/// 可选格子行高（设计像素；0 = 按行数与坡度自动适配，原版 5 行=100、6 行=85；非零常规取 30~120，当前 Register 只拒绝负数和大于 120 的值）。
		/// 列宽固定为原版 80 设计像素；7 行以上默认按屏幕可见设计高度并扣除坡度峰值自适应，
		/// 如需更宽松或更紧凑的格子可显式指定该值（需自行保证最后一行不超出屏幕）。
		/// </summary>
		public int RowHeight = 0;
		/// <summary>
		/// 可选场上对象（植物/僵尸/子弹/小推车等）视觉缩放系数；0 = 自动按 RowHeight / 80 缩放（限制在 0.4~1），
		/// 以原版对象尺寸（约 80 设计像素高，适配 85 行高的原版 6 行/屋顶关）为基准，
		/// 避免 7 行以上按 100 基准缩得过小（64 行高时自动为 0.80，而非 0.64）。
		/// 显式范围 0.4~1.5；逻辑坐标与碰撞半径仍按设计像素计算，不随本系数缩放。
		/// </summary>
		public float EntityScale = 0f;
		public ModMapBackdrop Backdrop = ModMapBackdrop.Day;
		/// <summary>
		/// 按「行优先」排列的格子地形：索引 y * Columns + x。长度必须为 Columns * Rows。
		/// null 表示全部为 Grass；传空数组无效。
		/// </summary>
		public ModMapCellType[] Cells;
		/// <summary>可选美术 Id（本地 Id 自动归属当前 MOD；也可填 owner:artId）。加载失败时回退到 Backdrop 的原生背景。</summary>
		public string BackgroundArtId = string.Empty;
		/// <summary>自定义背景图集帧索引，默认 0。</summary>
		public int BackgroundFrameIndex;
		/// <summary>自定义背景绘制模式（默认 NativeRect 沿用原生展示矩形；宽素材建议 NativePixels 或 Cover）。</summary>
		public ModBackdropDrawMode BackdropDrawMode = ModBackdropDrawMode.NativeRect;
		/// <summary>宽背景水平偏移（逻辑像素）：NativePixels 相对原生背景左缘；Cover 调整取景中心。</summary>
		public int BackdropOffsetX = 0;
		/// <summary>宽背景垂直偏移（逻辑像素）。</summary>
		public int BackdropOffsetY = 0;
		/// <summary>可选世界宽度（设计像素，从 LAWN_XMIN 起算；0 = 自动 = Columns*80 + 40），决定世界右边界与出怪基线。</summary>
		public int WorldWidth = 0;
		/// <summary>
		/// 可选地图坡度：每格垂直偏移（设计像素，正数向下），用于类似原版屋顶的斜坡/阶梯高台。
		/// 为 null 时：若启用屋顶规则（存在 Roof 格或 Backdrop 为 Roof/Boss）自动沿用原版屋顶坡度，否则为平地。
		/// 显式提供后完全以 CellYOffsets 为准（null 数组=全 0），不会自动叠加屋顶坡度。
		/// </summary>
		public ModMapSlope Slope;
		/// <summary>地形应用完成后的回调（参数为当前 Board，object）；回调在所属 MOD 的上下文中执行。</summary>
		public Action<object> OnReady;
		/// <summary>
		/// 是否空白沙盒（默认 true：无选卡、无自然波次，仅作为场景底板）。
		/// 设为 false 时地图成为可玩关卡：引擎内部复用白天 5 行模板提供选卡与波次调度，
		/// 地形/坡度/背景仍由 OnReady 覆盖；每波具体怪物请用
		/// <see cref="ModLevelSpawnApi.SetAllowedZombieTypes(string, int[], int)"/> 按本地图 Id 显式设置。
		/// </summary>
		public bool IsSandbox = true;
		public bool IsActive { get; internal set; }
	}

	internal struct ModMapGeometry
	{
		public int Columns;
		public int Rows;
		public int RowHeight;
		/// <summary>场上对象视觉缩放（默认 1；自定义地图按 AutoEntityScale 自动或显式设定）。</summary>
		public float EntityScale;
		public bool IsRoof;
		public bool HasPool;
		public bool HasRoof;
		/// <summary>行优先每格坡度垂直偏移（设计像素，正数向下；已包含原版屋顶 -10 基线）。</summary>
		public int[] SlopeOffsets;
		/// <summary>是否由 ModMapDefinition.Slope 显式提供（false 时为平地或原版屋顶默认坡度）。</summary>
		public bool ExplicitSlope;
		/// <summary>坡度是否存在非零偏移。</summary>
		public bool HasSlope;
	}

	public static class ModMapRegistry
	{
		private sealed class Entry
		{
			public ModMapDefinition Definition;
			public string OwnerId;
			public string DisplayName;
			public Action<object> OnReady;
			public ModMapCellType[] Cells;
			public ModMapBackdrop Backdrop;
			public string BackgroundArtId;
			public int BackgroundFrameIndex;
			public ModBackdropDrawMode BackdropDrawMode;
			public int BackdropOffsetX;
			public int BackdropOffsetY;
			public int WorldWidth;
			public ModMapGeometry Geometry;
		}

		private sealed class ActiveState
		{
			public Entry Entry;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sMaps = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static readonly ConditionalWeakTable<Board, ActiveState> sActive = new ConditionalWeakTable<Board, ActiveState>();

		private static string CallerOwner(Assembly theCaller)
		{
			string id = ModContext.ResolveOwner(theCaller).Id;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		private static string NormalizeKey(string theId, string theOwnerId)
		{
			string id = (theId ?? string.Empty).Trim();
			if (id.Length == 0) return string.Empty;
			if (id[0] == ':') return string.Empty;
			if (id[id.Length - 1] == ':') return string.Empty;
			return id.IndexOf(':') >= 0 ? id : theOwnerId + ":" + id;
		}

		private static bool ValidCell(ModMapCellType theCell)
		{
			return theCell == ModMapCellType.None || theCell == ModMapCellType.Grass || theCell == ModMapCellType.Dirt
				|| theCell == ModMapCellType.Pool || theCell == ModMapCellType.Roof;
		}

		// 原版网格常量在游戏初始化资源时才会赋值。MOD 入口（以及无头 --mod-verify）
		// 可能在那之前就运行，因此注册校验不能依赖这些常量已经初始化。
		private static int MaxColumns { get { return Constants.MOD_MAX_GRIDSIZEX; } }
		private static int MaxRows { get { return Constants.MOD_MAX_GRIDSIZEY; } }

		/// <summary>
		/// 注册或覆盖一张地图。Columns 1~12、Rows 1~8；Cells 为 null（全草地）或恰好 Columns*Rows 个。
		/// 注册同时创建一个隐藏的自定义关卡供 Launch 启动（默认 IsSandbox = true 空白沙盒；false 为可玩关卡）。
		/// 成功后返回同一定义，Id 已规范化为 owner:local。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModMapDefinition Register(ModMapDefinition theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theDefinition.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Map Id is required", "theDefinition");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':') throw new ArgumentException("Map Id must be owner:local or a local name", "theDefinition");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Map Id is malformed", "theDefinition");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Map Id belongs to another owner; register under your own local name", "theDefinition");
			}
			string normalizedId = owner + ":" + localId;
			if (theDefinition.Columns < 1 || theDefinition.Columns > MaxColumns)
				throw new ArgumentException("Map Columns must be in 1.." + MaxColumns, "theDefinition");
			if (theDefinition.Rows < 1 || theDefinition.Rows > MaxRows)
				throw new ArgumentException("Map Rows must be in 1.." + MaxRows, "theDefinition");
			int cellCount = theDefinition.Columns * theDefinition.Rows;
			ModMapCellType[] cells = new ModMapCellType[cellCount];
			if (theDefinition.Cells != null)
			{
				if (theDefinition.Cells.Length != cellCount)
					throw new ArgumentException("Map Cells length must be Columns * Rows (" + cellCount + ")", "theDefinition");
				for (int i = 0; i < cellCount; i++)
				{
					if (!ValidCell(theDefinition.Cells[i])) throw new ArgumentException("Invalid map cell type at index " + i, "theDefinition");
					cells[i] = theDefinition.Cells[i];
				}
			}
			else
			{
				for (int i = 0; i < cellCount; i++) cells[i] = ModMapCellType.Grass;
			}
			if (!Enum.IsDefined(typeof(ModMapBackdrop), theDefinition.Backdrop))
				throw new ArgumentException("Invalid map Backdrop", "theDefinition");
			if (theDefinition.BackgroundFrameIndex < 0)
				throw new ArgumentException("BackgroundFrameIndex cannot be negative", "theDefinition");
			if (theDefinition.RowHeight < 0 || theDefinition.RowHeight > 120)
				throw new ArgumentException("RowHeight must be 0 (auto) or 30..120", "theDefinition");
			if (!Enum.IsDefined(typeof(ModBackdropDrawMode), theDefinition.BackdropDrawMode))
				throw new ArgumentException("Invalid BackdropDrawMode", "theDefinition");
			if (theDefinition.BackdropOffsetX < -4000 || theDefinition.BackdropOffsetX > 4000 || theDefinition.BackdropOffsetY < -2000 || theDefinition.BackdropOffsetY > 2000)
				throw new ArgumentException("BackdropOffsetX/Y out of range", "theDefinition");
			if (theDefinition.WorldWidth < 0 || theDefinition.WorldWidth > 4000)
				throw new ArgumentException("WorldWidth must be 0 (auto) or 1..4000", "theDefinition");
			if (theDefinition.EntityScale < 0f || (theDefinition.EntityScale > 0f && (theDefinition.EntityScale < 0.4f || theDefinition.EntityScale > 1.5f)))
				throw new ArgumentException("EntityScale must be 0 (auto) or 0.4..1.5", "theDefinition");
			string artId = (theDefinition.BackgroundArtId ?? string.Empty).Trim();
			if (artId.Length > 0)
			{
				if (artId[0] == ':' || artId[artId.Length - 1] == ':') throw new ArgumentException("BackgroundArtId must be a local name or owner:artId", "theDefinition");
				if (artId.IndexOf(':') < 0) artId = owner + ":" + artId;
			}
			ModMapBackdrop backdrop = theDefinition.Backdrop;
			ModMapGeometry geometry = new ModMapGeometry();
			geometry.Columns = theDefinition.Columns;
			geometry.Rows = theDefinition.Rows;
			for (int i = 0; i < cells.Length; i++)
			{
				if (cells[i] == ModMapCellType.Pool) geometry.HasPool = true;
				if (cells[i] == ModMapCellType.Roof) geometry.HasRoof = true;
			}
			geometry.IsRoof = geometry.HasRoof || backdrop == ModMapBackdrop.Roof || backdrop == ModMapBackdrop.Boss;
			geometry.RowHeight = (geometry.IsRoof || backdrop == ModMapBackdrop.Pool || backdrop == ModMapBackdrop.Fog || theDefinition.Rows == 6) ? 85 : 100;
			bool explicitSlope;
			int[] slopeOffsets = ModMapSlopeRuntime.BakeOffsets(theDefinition, geometry, out explicitSlope);
			geometry.SlopeOffsets = slopeOffsets;
			geometry.ExplicitSlope = explicitSlope;
			bool hasSlope = false;
			int maxDownSlope = 0;
			for (int i = 0; i < slopeOffsets.Length; i++)
			{
				if (slopeOffsets[i] != 0) hasSlope = true;
				if (slopeOffsets[i] > maxDownSlope) maxDownSlope = slopeOffsets[i];
			}
			geometry.HasSlope = hasSlope;
			if (theDefinition.RowHeight > 0)
			{
				// MOD 显式指定行高：优先采用，开发者自行控制格位是否落在屏幕内。
				geometry.RowHeight = theDefinition.RowHeight;
			}
			else if (theDefinition.Rows > 6)
			{
				// 背景图在屏幕上以 Constants.S 缩放绘制，可见设计高度 = BOARD_HEIGHT / S
				// （480x800 与 320x480 下均为 600 设计像素，而非 BOARD_HEIGHT 本身）；
				// 再扣除向下最大坡度偏移，避免最后一行被挤出屏幕，同时不把格子压得过于逼仄。
				// MOD 通常在分辨率常量载入前注册，此时 BOARD_HEIGHT/S/LAWN_YMIN 均为 0，
				// 必须回退到原版 480x800 基线（600 / 80），否则行高会被多算 80/7 像素，
				// 导致格位与小推车逐行下移、最后一行落到屏幕外。
				int visibleDesignH = (Constants.BOARD_HEIGHT > 0 && Constants.S > 0f)
					? (int)(Constants.BOARD_HEIGHT / Constants.S)
					: 600;
				int lawnYMin = Constants.LAWN_YMIN > 0 ? Constants.LAWN_YMIN : 80;
				int availH = Math.Max(210, visibleDesignH - lawnYMin - 10 - maxDownSlope);
				geometry.RowHeight = Math.Min(85, Math.Max(30, availH / theDefinition.Rows));
			}
			geometry.EntityScale = theDefinition.EntityScale > 0f
				? theDefinition.EntityScale
				: AutoEntityScale(geometry.RowHeight);

			string displayName = string.IsNullOrEmpty(theDefinition.Name) ? localId : theDefinition.Name;
			Action<object> onReady = theDefinition.OnReady;
			Entry entry = new Entry();
			entry.Definition = theDefinition;
			entry.OwnerId = owner;
			entry.DisplayName = displayName;
			entry.OnReady = onReady;
			entry.Cells = (ModMapCellType[])cells.Clone();
			entry.Backdrop = backdrop;
			entry.BackgroundArtId = artId;
			entry.BackgroundFrameIndex = theDefinition.BackgroundFrameIndex;
			entry.BackdropDrawMode = theDefinition.BackdropDrawMode;
			entry.BackdropOffsetX = theDefinition.BackdropOffsetX;
			entry.BackdropOffsetY = theDefinition.BackdropOffsetY;
			entry.WorldWidth = theDefinition.WorldWidth;
			entry.Geometry = geometry;

			ModLevelDefinition hidden = new ModLevelDefinition();
			hidden.Id = normalizedId;
			hidden.Name = displayName;
			hidden.Description = "Custom map: " + displayName;
			hidden.Category = ModLevelCategory.MiniGame;
			bool playable = !theDefinition.IsSandbox;
			// 非沙盒地图统一复用白天 5 行普通 QuickPlay 模板（第 3 关）作为选卡与波次调度框架；
			// 不能用 QUICKPLAY_10（第 10 关小 Boss）：它会强制启用传送带卡槽（无选卡、传送带在竖屏布局左缘出屏）
			// 并把出怪点数 ×3。出怪池由 MOD 通过 ModLevelSpawnApi.SetAllowedZombieTypes(map.Id, ...) 显式指定。
			hidden.TemplateGameMode = playable ? (int)GameMode.GAMEMODE_QUICKPLAY_3 : 0;
			hidden.BlankTemplate = !playable;
			hidden.SuppressZombieWaves = !playable;
			hidden.SkipSeedSelection = !playable;
			hidden.OnReady = delegate(object theBoard)
			{
				Board board = theBoard as Board;
				if (board == null) return;
				Entry current;
				lock (sLock) sMaps.TryGetValue(normalizedId, out current);
				if (current == null) return;
				ModOwner mapOwner = new ModOwner(current.OwnerId, current.DisplayName, null);
				using (ModContext.Activate(mapOwner))
				{
					ApplyCore(board, current);
					if (current.OnReady != null)
					{
						try { current.OnReady(board); }
						catch (Exception ex) { ModDiagnostics.Log("Map", "OnReady callback failed for " + normalizedId + ": " + ex.Message); }
					}
				}
			};

			// 先注册隐藏关卡：同 Id 的普通关卡或别家地图会使这里抛异常，且不会修改调用方的定义。
			ModLevelRegistry.RegisterHiddenLevel(hidden, owner);
			theDefinition.OwnerId = owner;
			theDefinition.Id = normalizedId;
			// 复制 Cells，调用方之后修改传入数组不会修改已注册的定义。
			theDefinition.Cells = cells;
			// 规范化坡度快照：运行中的地图使用 Entry 里的副本，之后修改定义/Slope 数组不会影响已注册地图。
			if (theDefinition.Slope != null)
			{
				ModMapSlope normalizedSlope = new ModMapSlope();
				normalizedSlope.Columns = theDefinition.Columns;
				normalizedSlope.Rows = theDefinition.Rows;
				normalizedSlope.CellYOffsets = (int[])slopeOffsets.Clone();
				theDefinition.Slope = normalizedSlope;
			}
			theDefinition.BackgroundArtId = artId;
			theDefinition.Name = displayName;
			List<string> previousKeys = new List<string>();
			lock (sLock)
			{
				foreach (KeyValuePair<string, Entry> kv in sMaps)
					if (ReferenceEquals(kv.Value.Definition, theDefinition) && !string.Equals(kv.Key, normalizedId, StringComparison.OrdinalIgnoreCase))
						previousKeys.Add(kv.Key);
				for (int i = 0; i < previousKeys.Count; i++)
				{
					Entry previous = sMaps[previousKeys[i]];
					sMaps.Remove(previousKeys[i]);
					previous.Definition.IsActive = false;
				}
				Entry old;
				if (sMaps.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theDefinition))
					old.Definition.IsActive = false;
				sMaps[normalizedId] = entry;
				theDefinition.IsActive = true;
			}
			for (int i = 0; i < previousKeys.Count; i++) ModLevelRegistry.RemoveHiddenLevel(previousKeys[i], owner);
			ModDiagnostics.Log("Map", "registered " + normalizedId + " (" + geometry.Columns + "x" + geometry.Rows + ", " + backdrop + ")");
			return theDefinition;
		}

		/// <summary>查询全局规范 Id 对应的地图是否已注册且启用（供关卡启动流程在过场前识别自定义地图）。</summary>
		internal static bool HasMap(string theNormalizedId)
		{
			if (string.IsNullOrEmpty(theNormalizedId)) return false;
			lock (sLock)
			{
				Entry entry;
				return sMaps.TryGetValue(theNormalizedId.Trim(), out entry) && entry != null && entry.Definition != null && entry.Definition.IsActive;
			}
		}

		/// <summary>按 Id（本地 Id 会用调用方 MOD 补全）查询当前已注册地图；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModMapDefinition GetMap(string mapId)
		{
			ModMapDefinition def;
			TryGetMapCore(mapId, CallerOwner(Assembly.GetCallingAssembly()), out def);
			return def;
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool TryGetMap(string mapId, out ModMapDefinition theDefinition)
		{
			return TryGetMapCore(mapId, CallerOwner(Assembly.GetCallingAssembly()), out theDefinition);
		}

		/// <summary>查询地图实际生效的格子行高（设计像素）；未注册返回 0。供自定义背景美术按行高对齐。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static int GetRowHeight(string mapId)
		{
			string key = NormalizeKey(mapId, CallerOwner(Assembly.GetCallingAssembly()));
			if (key.Length == 0) return 0;
			lock (sLock)
			{
				Entry entry;
				return sMaps.TryGetValue(key, out entry) ? entry.Geometry.RowHeight : 0;
			}
		}

		/// <summary>按行高推导默认对象视觉缩放：以原版对象约 80 设计像素为基准，行高 ≥80 时保持原版尺寸。</summary>
		internal static float AutoEntityScale(int theRowHeight)
		{
			return Math.Max(0.4f, Math.Min(1f, theRowHeight / 80f));
		}

		/// <summary>查询已应用自定义地图的场上对象视觉缩放（默认 1 = 原版尺寸）。</summary>
		internal static float GetEntityScale(Board theBoard)
		{
			ModMapGeometry geo;
			return TryGetGeometry(theBoard, out geo) ? geo.EntityScale : 1f;
		}

		/// <summary>查询地图定义对应的场上对象视觉缩放；未注册返回 1。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static float GetEntityScale(string mapId)
		{
			string key = NormalizeKey(mapId, CallerOwner(Assembly.GetCallingAssembly()));
			if (key.Length == 0) return 1f;
			lock (sLock)
			{
				Entry entry;
				return sMaps.TryGetValue(key, out entry) ? entry.Geometry.EntityScale : 1f;
			}
		}

		private static bool TryGetMapCore(string mapId, string theOwner, out ModMapDefinition theDefinition)
		{
			theDefinition = null;
			string key = NormalizeKey(mapId, theOwner);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry entry;
				if (!sMaps.TryGetValue(key, out entry)) return false;
				theDefinition = entry.Definition;
				return true;
			}
		}

		/// <summary>当前所有已注册地图定义的快照（按注册/更新顺序不定）。</summary>
		public static ModMapDefinition[] GetMaps()
		{
			lock (sLock)
			{
				List<ModMapDefinition> result = new List<ModMapDefinition>();
				foreach (Entry entry in sMaps.Values) result.Add(entry.Definition);
				return result.ToArray();
			}
		}

		/// <summary>启动一张已注册地图。返回 false 表示 Id 未注册或当前无运行中的游戏应用（例如无头自检）。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Launch(string mapId)
		{
			ModMapDefinition def;
			if (!TryGetMapCore(mapId, CallerOwner(Assembly.GetCallingAssembly()), out def)) return false;
			return ModLevelRegistry.LaunchCustomLevel(def.Id);
		}

		/// <summary>注销一个已注册地图及其隐藏关卡。返回 false 表示 Id 不存在、无法解析，或该地图不属于调用方 MOD。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string mapId)
		{
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string key = NormalizeKey(mapId, owner);
			Entry entry;
			lock (sLock)
			{
				if (!sMaps.TryGetValue(key, out entry)) return false;
				if (!string.Equals(entry.Definition.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) return false;
				sMaps.Remove(key);
				entry.Definition.IsActive = false;
			}
			ModLevelRegistry.RemoveHiddenLevel(key, entry.Definition.OwnerId);
			return true;
		}

		/// <summary>卸载一个 MOD 注册的全部地图（热重载/禁用清理）；不会影响该 MOD 的普通关卡。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			List<Entry> removed = new List<Entry>();
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sMaps)
					if (string.Equals(kv.Value.Definition.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sMaps[keys[i]];
					sMaps.Remove(keys[i]);
					entry.Definition.IsActive = false;
					removed.Add(entry);
				}
			}
			for (int i = 0; i < removed.Count; i++) ModLevelRegistry.RemoveHiddenLevel(removed[i].Definition.Id, theOwnerId);
			return removed.Count;
		}

		/// <summary>查询指定 Board 上当前生效的自定义地图定义；未应用地图时返回 false。</summary>
		public static bool TryGetAppliedMap(object theBoard, out ModMapDefinition theDefinition)
		{
			theDefinition = null;
			Board board = theBoard as Board;
			if (board == null) return false;
			ActiveState state;
			lock (sLock)
			{
				if (!sActive.TryGetValue(board, out state) || state == null) return false;
				theDefinition = state.Entry.Definition;
				return true;
			}
		}

		/// <summary>由 Board.InitLevel 在开头调用，清除上一关残留的地图状态；随后 ModLevelRegistry.ApplyPendingMapEarly 会在同一初始化流程中重新应用待启动的自定义地图。</summary>
		internal static void ClearBoardState(Board theBoard)
		{
			if (theBoard == null) return;
			lock (sLock) sActive.Remove(theBoard);
		}

		/// <summary>存档用：返回该棋盘当前生效地图的稳定命名空间 Id；未应用地图返回空串。</summary>
		internal static string ExportAppliedMapId(Board theBoard)
		{
			if (theBoard == null) return string.Empty;
			lock (sLock)
			{
				ActiveState state;
				return sActive.TryGetValue(theBoard, out state) && state != null && state.Entry != null && state.Entry.Definition != null
					? (state.Entry.Definition.Id ?? string.Empty) : string.Empty;
			}
		}

		/// <summary>
		/// 读档后恢复“该棋盘正由哪张自定义地图驱动”的运行时状态（行列数/屋顶/水面判定/背景美术）。
		/// 原生地形、背景与作物已由原版存档恢复，因此这里只重新挂接地图元数据，不重写格子，也不重跑 OnReady。
		/// </summary>
		internal static bool RestoreAppliedMap(Board theBoard, string theMapId)
		{
			if (theBoard == null || string.IsNullOrWhiteSpace(theMapId)) return false;
			Entry entry;
			lock (sLock)
			{
				if (!sMaps.TryGetValue(theMapId.Trim(), out entry) || entry == null || entry.Definition == null || !entry.Definition.IsActive)
				{
					Console.WriteLine("[mod_map] 读档跳过未知/已停用地图: " + theMapId);
					return false;
				}
				ActiveState state = new ActiveState();
				state.Entry = entry;
				sActive.Remove(theBoard);
				sActive.Add(theBoard, state);
				return true;
			}
		}

		internal static bool TryGetGeometry(Board theBoard, out ModMapGeometry theGeometry)
		{
			theGeometry = default(ModMapGeometry);
			if (theBoard == null) return false;
			lock (sLock)
			{
				ActiveState state;
				if (!sActive.TryGetValue(theBoard, out state) || state == null) return false;
				theGeometry = state.Entry.Geometry;
				return true;
			}
		}

		internal static bool IsOutsideActiveMap(Board theBoard, int theX, int theY)
		{
			ModMapGeometry geo;
			if (!TryGetGeometry(theBoard, out geo)) return false;
			return theX < 0 || theY < 0 || theX >= geo.Columns || theY >= geo.Rows;
		}

		internal static bool IsRoofCell(Board theBoard, int theX, int theY)
		{
			ModMapGeometry geo;
			ActiveState state;
			lock (sLock)
			{
				if (!sActive.TryGetValue(theBoard, out state) || state == null) return false;
				geo = state.Entry.Geometry;
				if (theX < 0 || theY < 0 || theX >= geo.Columns || theY >= geo.Rows) return false;
				return state.Entry.Cells[theY * geo.Columns + theX] == ModMapCellType.Roof;
			}
		}

		internal static Image ResolveBackdropArt(Board theBoard)
		{
			if (theBoard == null) return null;
			Entry entry;
			lock (sLock)
			{
				ActiveState state;
				if (!sActive.TryGetValue(theBoard, out state) || state == null) return null;
				entry = state.Entry;
			}
			if (string.IsNullOrEmpty(entry.BackgroundArtId)) return null;
			try { return ModArtRegistry.ResolveImage(entry.BackgroundArtId, entry.BackgroundFrameIndex); }
			catch (Exception ex)
			{
				ModDiagnostics.Log("Map", "failed to resolve background art " + entry.BackgroundArtId + ": " + ex.Message);
				return null;
			}
		}

		private static Entry GetActiveEntry(Board theBoard)
		{
			if (theBoard == null) return null;
			lock (sLock)
			{
				ActiveState state;
				if (sActive.TryGetValue(theBoard, out state) && state != null) return state.Entry;
			}
			return null;
		}

		/// <summary>当前棋盘地图可选的世界宽度覆盖（设计像素，0 = 未设置按列数自动）。</summary>
		internal static int GetWorldWidth(Board theBoard)
		{
			Entry entry = GetActiveEntry(theBoard);
			return entry != null ? entry.WorldWidth : 0;
		}

		/// <summary>当前棋盘地图的背景绘制模式与锚点（未绑定地图时返回 NativeRect 默认值）。</summary>
		internal static ModBackdropDrawMode GetBackdropDrawMode(Board theBoard)
		{
			Entry entry = GetActiveEntry(theBoard);
			return entry != null ? entry.BackdropDrawMode : ModBackdropDrawMode.NativeRect;
		}

		/// <summary>
		/// 计算自定义背景的最终绘制参数：
		/// NativePixels = 原始像素 1:1 + 锚点；Cover = 等比铺满当前虚拟视口并裁切；NativeRect = 交给调用方按原生矩形拉伸。
		/// </summary>
		internal static ModBackdropPlacement ResolveBackdropPlacement(Board theBoard, Image theImage)
		{
			ModBackdropPlacement p = default(ModBackdropPlacement);
			if (theImage == null) return p;
			Entry entry = GetActiveEntry(theBoard);
			ModBackdropDrawMode mode = entry != null ? entry.BackdropDrawMode : ModBackdropDrawMode.NativeRect;
			int offX = entry != null ? entry.BackdropOffsetX : 0;
			int offY = entry != null ? entry.BackdropOffsetY : 0;
			if (mode == ModBackdropDrawMode.NativePixels)
			{
				p.UseNativePixels = true;
				p.DrawX = (int)(-(float)Constants.BOARD_OFFSET * Constants.S) + offX;
				p.DrawY = offY;
				p.DrawWidth = theImage.mWidth;
				p.DrawHeight = theImage.mHeight;
				p.SourceX = 0;
				p.SourceY = 0;
				p.SourceWidth = theImage.mWidth;
				p.SourceHeight = theImage.mHeight;
			}
			else if (mode == ModBackdropDrawMode.Cover)
			{
				int vw = theBoard != null ? theBoard.ViewportWidth : ViewportState.VirtualWidth;
				int vh = ViewportState.VirtualHeight;
				int imgW = Math.Max(1, theImage.mWidth);
				int imgH = Math.Max(1, theImage.mHeight);
				float scale = Math.Max((float)vw / (float)imgW, (float)vh / (float)imgH);
				int cropW = Math.Max(1, Math.Min(imgW, (int)Math.Round((double)vw / (double)scale)));
				int cropH = Math.Max(1, Math.Min(imgH, (int)Math.Round((double)vh / (double)scale)));
				int srcX = (imgW - cropW) / 2 + offX;
				int srcY = (imgH - cropH) / 2 + offY;
				if (srcX < 0) srcX = 0;
				if (srcY < 0) srcY = 0;
				if (srcX > imgW - cropW) srcX = imgW - cropW;
				if (srcY > imgH - cropH) srcY = imgH - cropH;
				p.UseScaled = true;
				p.DrawX = theBoard != null ? -theBoard.mX : -Constants.Board_Offset_AspectRatio_Correction;
				p.DrawY = 0;
				p.DrawWidth = vw;
				p.DrawHeight = vh;
				p.SourceX = srcX;
				p.SourceY = srcY;
				p.SourceWidth = cropW;
				p.SourceHeight = cropH;
			}
			else
			{
				p.DrawX = (int)(-(float)Constants.BOARD_OFFSET * Constants.S);
				p.DrawY = 0;
				p.DrawWidth = 0;
				p.DrawHeight = 0;
			}
			return p;
		}

		private static void ApplyCore(Board theBoard, Entry theEntry)
		{
			if (theBoard == null || theEntry == null) return;
			ModMapGeometry geo = theEntry.Geometry;
			// 先清空整个扩展网格（受棋盘实际数组维度约束，兼容 headless 自检的较小假棋盘），
			// 避免未使用的格子残留默认草地或上一次地图的内容。
			int clearCols = theBoard.mGridSquareType != null ? Math.Min(MaxColumns, theBoard.mGridSquareType.GetLength(0)) : 0;
			int clearRows = theBoard.mGridSquareType != null ? Math.Min(MaxRows, theBoard.mGridSquareType.GetLength(1)) : 0;
			for (int x = 0; x < clearCols; x++)
			{
				for (int y = 0; y < clearRows; y++)
					theBoard.mGridSquareType[x, y] = GridSquareType.GRIDSQUARE_NONE;
			}
			int rowArrayLen = theBoard.mPlantRow != null ? theBoard.mPlantRow.Length : 0;
			for (int y = 0; y < Math.Min(MaxRows, rowArrayLen); y++) theBoard.mPlantRow[y] = PlantRowType.PLANTROW_DIRT;
			for (int y = 0; y < geo.Rows; y++)
			{
				bool anyPlayable = false;
				bool allPool = true;
				for (int x = 0; x < geo.Columns; x++)
				{
					ModMapCellType cell = theEntry.Cells[y * geo.Columns + x];
					theBoard.mGridSquareType[x, y] = ToGridSquareType(cell);
					if (cell != ModMapCellType.None)
					{
						anyPlayable = true;
						if (cell != ModMapCellType.Pool) allPool = false;
					}
				}
				if (!anyPlayable) theBoard.mPlantRow[y] = PlantRowType.PLANTROW_DIRT;
				else if (allPool) theBoard.mPlantRow[y] = PlantRowType.PLANTROW_POOL;
				else theBoard.mPlantRow[y] = PlantRowType.PLANTROW_NORMAL;
			}
			theBoard.mBackground = ToBackground(theEntry.Backdrop);
			// 先登记当前棋盘对应的地图几何，再创建/刷新小推车：
			// LawnMowerInitialize 会通过 GetPosYBasedOnRow 读取行高与坡度，若晚于登记，
			// 小推车会按模板默认 85 行高定位，与自定义地图格位（如 7 行 64 行高）错位。
			ActiveState state = new ActiveState();
			state.Entry = theEntry;
			lock (sLock)
			{
				sActive.Remove(theBoard);
				sActive.Add(theBoard, state);
			}
			// 若地图应用晚于过场放置小推车（例如热重载/延迟切换），按新地形补齐缺失行的小推车（幂等去重），
			// 并刷新已存在小推车的行坡面 Y，避免旧行高/旧坡度残留。
			if (theBoard.mCutScene != null && theBoard.mCutScene.mPlacedLawnItems)
			{
				theBoard.InitLawnMowers();
				RefreshLawnMowerPositions(theBoard);
			}
			// OnReady 晚于 InitLevel，背景主题已在该阶段选过；切换主题后重新载入背景图集资源。
			if (theBoard.mApp != null)
			{
				try { theBoard.LoadBackgroundImages(); }
				catch (Exception ex) { ModDiagnostics.Log("Map", "LoadBackgroundImages failed for " + theEntry.Definition.Id + ": " + ex.Message); }
			}
		}

		/// <summary>地图地形/坡度变更后重新贴合小推车的行坡面高度与渲染层级。</summary>
		private static void RefreshLawnMowerPositions(Board theBoard)
		{
			if (theBoard == null || theBoard.mLawnMowers == null) return;
			for (int i = 0; i < theBoard.mLawnMowers.Count; i++)
			{
				LawnMower mower = theBoard.mLawnMowers[i];
				if (mower == null) continue;
				mower.mRenderOrder = Board.MakeRenderOrder(RenderLayer.RENDER_LAYER_LAWN_MOWER, mower.mRow, 0);
				mower.mPosY = theBoard.GetPosYBasedOnRow(mower.mPosX + 40f, mower.mRow) + 23f;
			}
		}

		private static GridSquareType ToGridSquareType(ModMapCellType theCell)
		{
			switch (theCell)
			{
				case ModMapCellType.Grass: return GridSquareType.GRIDSQUARE_GRASS;
				case ModMapCellType.Dirt: return GridSquareType.GRIDSQUARE_DIRT;
				case ModMapCellType.Pool: return GridSquareType.GRIDSQUARE_POOL;
				case ModMapCellType.Roof: return GridSquareType.GRIDSQUARE_HIGH_GROUND;
				default: return GridSquareType.GRIDSQUARE_NONE;
			}
		}

		private static BackgroundType ToBackground(ModMapBackdrop theBackdrop)
		{
			switch (theBackdrop)
			{
				case ModMapBackdrop.Night: return BackgroundType.BACKGROUND_2_NIGHT;
				case ModMapBackdrop.Pool: return BackgroundType.BACKGROUND_3_POOL;
				case ModMapBackdrop.Fog: return BackgroundType.BACKGROUND_4_FOG;
				case ModMapBackdrop.Roof: return BackgroundType.BACKGROUND_5_ROOF;
				case ModMapBackdrop.Boss: return BackgroundType.BACKGROUND_6_BOSS;
				default: return BackgroundType.BACKGROUND_1_DAY;
			}
		}
	}
}
