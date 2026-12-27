// ============================================================================
// 关卡内渲染顺序 API：
//   ModWorldRenderLayer      —— 棋盘 z 排序刻度常量（与 Board.DrawGameObjects 的 RenderItem.mZPos 同刻度，值越小越先绘制）。
//   ModWorldRenderOrderApi   —— 注册带 z 顺序的世界绘制回调；回调在棋盘对象绘制过程中按 z 插入执行。
//   ModGridItem/ModCoin      —— 自定义格位物品与金币拥有 WorldZOrder 字段，直接参与同一 z 排序。
//
// 渲染时机：回调/自定义物品在 Board.DrawGameObjects 第二遍按 z 升序绘制对象时被插入执行；
// 背景、冰面、墓碑由第一遍绘制（先于第二遍全部条目）。回调内可调用 ModDrawApi / ModUIPaint
// （逻辑虚拟屏坐标，绘制前会临时结束棋盘批次、提交命令后恢复）或 ModDrawContext.DrawArt（棋盘像素坐标）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Lawn.Modding
{
	/// <summary>
	/// 关卡内渲染层级（与棋盘对象 z 排序同刻度，值越小越先绘制）。
	/// 原版对象同层不同行按 RowOffset（10000）递增；可用 ForRow(layer, row) 让自定义绘制随行排序。
	/// </summary>
	public static class ModWorldRenderLayer
	{
		public const int Backdrop = 100000;
		public const int Ground = 200000;
		public const int BeforeGraveStones = 300999;
		public const int GraveStones = 301000;
		/// <summary>植物、僵尸、子弹、小推车、粒子等所有场上对象之前（法术特效/场面特效推荐层）。</summary>
		public const int BeforePlants = 301999;
		public const int Plants = 302000;
		public const int Zombies = 303000;
		public const int Boss = 304000;
		public const int Projectiles = 305000;
		public const int LawnMowers = 306000;
		public const int Particles = 307000;
		/// <summary>全部场上对象与粒子之后、雾与 UI 之前（自定义世界物品/金币默认层）。</summary>
		public const int Top = 400000;
		public const int Fog = 500000;
		public const int CoinBank = 600000;
		public const int TopUI = 700000;
		public const int AboveUI = 800000;
		public const int ScreenFade = 900000;
		public const int RowOffset = 10000;

		/// <summary>与 Board.MakeRenderOrder 同义：layer + offset + RowOffset * row。</summary>
		public static int ForRow(int theLayer, int theRow, int theOffset = 0) { return theLayer + theOffset + RowOffset * theRow; }
	}

	/// <summary>已注册的世界绘制回调记录（只读视图）。</summary>
	public sealed class ModWorldDrawRegistration
	{
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string OwnerId = string.Empty;
		public int ZOrder;
		public Action<ModDrawContext> Draw;
		/// <summary>是否允许在非关卡场景（如禅境花园）中绘制；默认 false。</summary>
		public bool DrawInNonLevelScenes;
		public bool IsActive { get; internal set; }
	}

	/// <summary>关卡内渲染顺序 API：按 z 顺序注册/更新/移除世界绘制回调。</summary>
	public static class ModWorldRenderOrderApi
	{
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModWorldDrawRegistration> sDefs = new Dictionary<string, ModWorldDrawRegistration>(StringComparer.OrdinalIgnoreCase);
		private static ModWorldDrawRegistration[] sSnapshot;
		private static bool sDirty = true;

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
			string owner = CallerOwner(theCaller);
			return string.IsNullOrEmpty(owner) ? s : owner + ":" + s;
		}

		/// <summary>
		/// 注册世界绘制回调，返回命名空间 Id（`owner:local`）。同 Id 重复注册会更新 z 与回调。
		/// theZOrder 建议使用 ModWorldRenderLayer 常量（如 BeforePlants 让特效绘制在植物/僵尸等对象之前）。
		/// theDrawInNonLevelScenes 默认 false：仅在关卡场景绘制；禅境花园等非关卡场景需要显示时显式设为 true。
		/// </summary>
		public static string Register(string theId, int theZOrder, Action<ModDrawContext> theDraw)
		{
			return Register(theId, theZOrder, theDraw, false);
		}

		public static string Register(string theId, int theZOrder, Action<ModDrawContext> theDraw, bool theDrawInNonLevelScenes)
		{
			if (string.IsNullOrWhiteSpace(theId)) throw new ArgumentException("World draw Id is required.", "theId");
			if (theDraw == null) throw new ArgumentNullException("theDraw");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			if (string.IsNullOrWhiteSpace(owner)) throw new InvalidOperationException("A MOD owner context is required to register a world draw callback.");
			lock (sLock)
			{
				string ns = owner + ":" + theId.Trim();
				ModWorldDrawRegistration reg;
				if (sDefs.TryGetValue(ns, out reg) && reg != null)
				{
					reg.ZOrder = theZOrder;
					reg.Draw = theDraw;
					reg.DrawInNonLevelScenes = theDrawInNonLevelScenes;
					reg.IsActive = true;
				}
				else
				{
					reg = new ModWorldDrawRegistration { Id = theId.Trim(), NamespacedId = ns, OwnerId = owner, ZOrder = theZOrder, Draw = theDraw, DrawInNonLevelScenes = theDrawInNonLevelScenes, IsActive = true };
					sDefs[ns] = reg;
				}
				sDirty = true;
				return ns;
			}
		}

		public static bool Unregister(string theId)
		{
			string ns = NormalizeId(theId, Assembly.GetCallingAssembly());
			if (ns.Length == 0) return false;
			lock (sLock)
			{
				ModWorldDrawRegistration reg;
				if (!sDefs.TryGetValue(ns, out reg) || reg == null) return false;
				reg.IsActive = false;
				reg.Draw = null;
				sDefs.Remove(ns);
				sSnapshot = null;
				sDirty = true;
				return true;
			}
		}

		/// <summary>运行时修改已注册回调的 z 顺序（立即生效）。</summary>
		public static bool SetZOrder(string theId, int theZOrder)
		{
			string ns = NormalizeId(theId, Assembly.GetCallingAssembly());
			if (ns.Length == 0) return false;
			lock (sLock)
			{
				ModWorldDrawRegistration reg;
				if (!sDefs.TryGetValue(ns, out reg) || reg == null || !reg.IsActive) return false;
				reg.ZOrder = theZOrder;
				sDirty = true;
				return true;
			}
		}

		public static bool TryGetZOrder(string theId, out int theZOrder)
		{
			theZOrder = 0;
			string ns = NormalizeId(theId, Assembly.GetCallingAssembly());
			if (ns.Length == 0) return false;
			lock (sLock)
			{
				ModWorldDrawRegistration reg;
				if (!sDefs.TryGetValue(ns, out reg) || reg == null || !reg.IsActive) return false;
				theZOrder = reg.ZOrder;
				return true;
			}
		}

		public static int ClearByOwner(string theOwnerId)
		{
			if (string.IsNullOrWhiteSpace(theOwnerId)) return 0;
			int n = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, ModWorldDrawRegistration> kv in sDefs)
					if (kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					ModWorldDrawRegistration reg = sDefs[keys[i]];
					if (reg != null) { reg.IsActive = false; reg.Draw = null; }
					sDefs.Remove(keys[i]);
					n++;
				}
				if (n > 0) { sDirty = true; sSnapshot = null; }
			}
			return n;
		}

		public static string[] GetRegisteredIds()
		{
			lock (sLock)
			{
				List<string> ids = new List<string>();
				foreach (KeyValuePair<string, ModWorldDrawRegistration> kv in sDefs)
					if (kv.Value != null && kv.Value.IsActive) ids.Add(kv.Key);
				return ids.ToArray();
			}
		}

		internal static ModWorldDrawRegistration[] SnapshotActive()
		{
			lock (sLock)
			{
				if (!sDirty && sSnapshot != null) return sSnapshot;
				List<ModWorldDrawRegistration> list = new List<ModWorldDrawRegistration>();
				foreach (KeyValuePair<string, ModWorldDrawRegistration> kv in sDefs)
					if (kv.Value != null && kv.Value.IsActive) list.Add(kv.Value);
				sSnapshot = list.ToArray();
				sDirty = false;
				return sSnapshot;
			}
		}
	}
}
