// ============================================================================
// PvZ.NET 通用运行时 Hook 注册表（方案 A：构建期固定 Hook 点 + 运行时注册委托）
//
// 为什么需要它：
//   Android（.NET for Android）没有 Reflection.Emit，Harmony 无法在运行时为任意方法
//   生成 IL；传统补丁型 MOD 只能靠 tools\ModPrepatch 在构建期把补丁 IL 注入 LAWN.dll，
//   新增补丁目标必须重装 APK。
//
//   本注册表在游戏源码的固定热扩展点（见 ModHookNames）预留通用 Prefix/Postfix 调用。
//   这些调用点随游戏本体一起编译/预补丁，不绑定任何 MOD 名称或程序集；外部 MOD 在
//   OnModLoaded 中调用 ModHooks.AddPrefix / AddPostfix 注册委托即可在运行时生效、替换、
//   卸载，无需重启或重装 APK。委托存放在游戏侧注册表，MOD 程序集不进入注入 IL 的编译期引用。
//
// 能力（与 Harmony 的对应关系）：
//   Prefix  ：在原方法逻辑之前按注册顺序调用；可修改参数、可置 args.Canceled=true 跳过原方法
//             （调用点随后直接返回默认值，如 null / 不造成伤害）。
//   Postfix ：在原方法正常完成之后调用；可读取结果实体或结算后的参数字段（如 Plant/Coin/Projectile、Damage/DamageFlags 等）并做附加操作。
//   多订阅者：注册顺序调用，互不覆盖；每个处理器独立 try/catch 隔离异常，不影响原方法与其它 MOD。
//   零开销  ：无订阅者时调用点仅做一次静态数组长度判断，不分配参数对象。
//   热重载  ：ModHotReloader 卸载旧版本时由 ModLoader 清理流程调用 RemoveHandlersByOwner（按真实 Owner）
//             与 RemoveHandlersFromAssembly(旧程序集) 自动清理；MOD 也可 Dispose 返回的订阅句柄主动注销。
//
// Hook 点目录（构建期固定，当前游戏版本）：
//   ModHookNames.AddPlant          → Board.AddPlant（种植：可改格子/种子类型或取消；postfix 拿 Plant）
//   ModHookNames.AddCoin           → Board.AddCoin（金币/阳光：可改坐标/类型/动作或取消；postfix 拿 Coin）
//   ModHookNames.AddProjectile     → Board.AddProjectile（子弹：可改坐标/行/类型或取消；postfix 拿 Projectile）
//   ModHookNames.ZombieTakeDamage  → Zombie.TakeDamage（受伤：可改伤害/标志或取消；postfix 观察）
//   ModHookNames.UpdateGameObjects → Board.UpdateGameObjects（每 tick 物体更新前后一次）
//
// 新增 Hook 点 = 在游戏源码对应方法中加一次 ModHooks.RunXxxPrefix/Postfix 调用并登记到这里；
// 之后所有针对这些点的 MOD 都可在运行时热加载/替换，无需再改 APK。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;

namespace Lawn.Modding
{
	/// <summary>Hook 点名称常量（传给 ModHooks.AddPrefix / AddPostfix）。</summary>
	public static class ModHookNames
	{
		public const string AddPlant = "Board.AddPlant";
		public const string AddCoin = "Board.AddCoin";
		public const string AddProjectile = "Board.AddProjectile";
		public const string ZombieTakeDamage = "Zombie.TakeDamage";
		public const string UpdateGameObjects = "Board.UpdateGameObjects";
	}

	/// <summary>所有 Hook 参数对象的基类。</summary>
	public abstract class ModHookArgs
	{
		/// <summary>Hook 点名称（ModHookNames 常量之一）。</summary>
		public string HookName;
		/// <summary>Hook 所在方法的接收者：Board 类 Hook 为 Lawn.Board 实例，Zombie.TakeDamage 为 Lawn.Zombie 实例。</summary>
		public object Instance;
		/// <summary>仅 Prefix 有意义：置 true 请求跳过原方法（调用点按方法语义返回默认值）。</summary>
		public bool Canceled;
	}

	/// <summary>Board.AddPlant 参数。Prefix 可修改 GridX/GridY/SeedType/ImitaterType 或 Canceled；Postfix 可读 Plant。</summary>
	public sealed class ModAddPlantArgs : ModHookArgs
	{
		public int GridX;
		public int GridY;
		/// <summary>Lawn.SeedType 的 int 值。</summary>
		public int SeedType;
		/// <summary>Lawn.SeedType 的 int 值（模仿者实际种子）。</summary>
		public int ImitaterType;
		/// <summary>Postfix：本次种下的 Lawn.Plant 实例（Prefix 阶段为 null）。</summary>
		public object Plant;
	}

	/// <summary>Board.AddCoin 参数。Prefix 可修改坐标/类型/动作或 Canceled；Postfix 可读 Coin。</summary>
	public sealed class ModAddCoinArgs : ModHookArgs
	{
		public int X;
		public int Y;
		/// <summary>Lawn.CoinType 的 int 值。</summary>
		public int CoinType;
		/// <summary>Lawn.CoinMotion 的 int 值。</summary>
		public int CoinMotion;
		/// <summary>Postfix：创建的 Lawn.Coin 实例（Prefix 阶段为 null）。</summary>
		public object Coin;
	}

	/// <summary>Board.AddProjectile 参数。Prefix 可修改坐标/行/类型/渲染序或 Canceled；Postfix 可读 Projectile。</summary>
	public sealed class ModAddProjectileArgs : ModHookArgs
	{
		public int X;
		public int Y;
		public int RenderOrder;
		public int Row;
		/// <summary>Lawn.ProjectileType 的 int 值。</summary>
		public int ProjectileType;
		/// <summary>Postfix：创建的 Lawn.Projectile 实例。</summary>
		public object Projectile;
	}

	/// <summary>Zombie.TakeDamage 参数。Prefix 可修改 Damage/DamageFlags 或 Canceled；Postfix 可观察实际结算后的状态。</summary>
	public sealed class ModTakeDamageArgs : ModHookArgs
	{
		/// <summary>Lawn.Zombie 实例。</summary>
		public object Zombie;
		/// <summary>Lawn.ZombieType 的 int 值。</summary>
		public int ZombieType;
		/// <summary>本次伤害值（Prefix 可改；Postfix 为修改后实际参与结算的值）。</summary>
		public int Damage;
		/// <summary>伤害标志位。</summary>
		public uint DamageFlags;
	}

	/// <summary>Board.UpdateGameObjects 参数（每 tick 一次，在所有植物/僵尸/子弹等更新之前 Prefix、之后 Postfix）。</summary>
	public sealed class ModUpdateGameObjectsArgs : ModHookArgs
	{
		public int Level;
	}

	public static class ModHooks
	{
		private static long sNextSubscriptionId;
		private static readonly object sLogLock = new object();
		private static int sIsolatedExceptionCount;

		/// <summary>被隔离的 Hook 处理器异常累计数（调试用）。</summary>
		public static int IsolatedExceptionCount
		{
			get { return sIsolatedExceptionCount; }
		}

		private sealed class Entry
		{
			public long Id;
			public Action<ModHookArgs> Handler;
			public Assembly Owner;
			/// <summary>注册发起时的真实 MOD Owner（含随包辅助 DLL / 共享工具包回调）。</summary>
			public string OwnerId;
		}

		private interface IHookSlot
		{
			string Name { get; }
			string ArgTypeName { get; }
			int PrefixCount { get; }
			int PostfixCount { get; }
			IDisposable Add(bool thePrefix, Action<ModHookArgs> theHandler);
			void Unregister(long theId);
			void RemoveOwner(Assembly theAssembly, string theOwnerId);
		}

		private sealed class HookSubscription : IDisposable
		{
			private IHookSlot mSlot;
			private long mId;
			private bool mDisposed;

			public HookSubscription(IHookSlot theSlot, long theId)
			{
				this.mSlot = theSlot;
				this.mId = theId;
			}

			public void Dispose()
			{
				if (this.mDisposed)
				{
					return;
				}
				this.mDisposed = true;
				this.mSlot.Unregister(this.mId);
				this.mSlot = null;
			}
		}

		private sealed class HookSlot<TArgs> : IHookSlot where TArgs : ModHookArgs
		{
			public readonly List<Entry> Prefix = new List<Entry>();
			public readonly List<Entry> Postfix = new List<Entry>();
			public Entry[] PrefixSnapshot = Array.Empty<Entry>();
			public Entry[] PostfixSnapshot = Array.Empty<Entry>();
			private readonly object mSync = new object();
			public string Name { get; private set; }

			public HookSlot(string theName)
			{
				this.Name = theName;
			}

			public string ArgTypeName
			{
				get { return typeof(TArgs).Name; }
			}

			public int PrefixCount
			{
				get { return this.PrefixSnapshot.Length; }
			}

			public int PostfixCount
			{
				get { return this.PostfixSnapshot.Length; }
			}

			public IDisposable Add(bool thePrefix, Action<ModHookArgs> theHandler)
			{
				long id = Interlocked.Increment(ref sNextSubscriptionId);
				Entry entry = new Entry();
				entry.Id = id;
				entry.Handler = theHandler;
				Type declaring = theHandler.Method.DeclaringType;
				entry.Owner = declaring != null ? declaring.Assembly : null;
				entry.OwnerId = ModContext.ResolveSubscriberOwner();
				lock (this.mSync)
				{
					List<Entry> list = thePrefix ? this.Prefix : this.Postfix;
					list.Add(entry);
					this.Rebuild(thePrefix);
				}
				return new HookSubscription(this, id);
			}

			public void Unregister(long theId)
			{
				lock (this.mSync)
				{
					bool changed = this.Prefix.RemoveAll(delegate(Entry e) { return e.Id == theId; }) > 0;
					changed |= this.Postfix.RemoveAll(delegate(Entry e) { return e.Id == theId; }) > 0;
					if (changed)
					{
						this.Rebuild(true);
						this.Rebuild(false);
					}
				}
			}

			public void RemoveOwner(Assembly theAssembly, string theOwnerId)
			{
				lock (this.mSync)
				{
					bool changed = this.Prefix.RemoveAll(delegate(Entry e) { return MatchesOwner(e, theAssembly, theOwnerId); }) > 0;
					changed |= this.Postfix.RemoveAll(delegate(Entry e) { return MatchesOwner(e, theAssembly, theOwnerId); }) > 0;
					if (changed)
					{
						this.Rebuild(true);
						this.Rebuild(false);
					}
				}
			}

			private static bool MatchesOwner(Entry e, Assembly theAssembly, string theOwnerId)
			{
				if (e == null) return false;
				if (theAssembly != null && e.Owner == theAssembly) return true;
				return !string.IsNullOrEmpty(theOwnerId) && string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase);
			}

			private void Rebuild(bool thePrefix)
			{
				if (thePrefix)
				{
					this.PrefixSnapshot = this.Prefix.ToArray();
				}
				else
				{
					this.PostfixSnapshot = this.Postfix.ToArray();
				}
			}
		}

		private static readonly HookSlot<ModAddPlantArgs> sAddPlant = new HookSlot<ModAddPlantArgs>(ModHookNames.AddPlant);
		private static readonly HookSlot<ModAddCoinArgs> sAddCoin = new HookSlot<ModAddCoinArgs>(ModHookNames.AddCoin);
		private static readonly HookSlot<ModAddProjectileArgs> sAddProjectile = new HookSlot<ModAddProjectileArgs>(ModHookNames.AddProjectile);
		private static readonly HookSlot<ModTakeDamageArgs> sTakeDamage = new HookSlot<ModTakeDamageArgs>(ModHookNames.ZombieTakeDamage);
		private static readonly HookSlot<ModUpdateGameObjectsArgs> sUpdateGameObjects = new HookSlot<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects);
		private static readonly Dictionary<string, IHookSlot> sRegistry = CreateRegistry();

		private static Dictionary<string, IHookSlot> CreateRegistry()
		{
			Dictionary<string, IHookSlot> map = new Dictionary<string, IHookSlot>(StringComparer.Ordinal);
			map[sAddPlant.Name] = sAddPlant;
			map[sAddCoin.Name] = sAddCoin;
			map[sAddProjectile.Name] = sAddProjectile;
			map[sTakeDamage.Name] = sTakeDamage;
			map[sUpdateGameObjects.Name] = sUpdateGameObjects;
			return map;
		}

		/// <summary>当前游戏版本支持的 Hook 点名称列表。</summary>
		public static string[] GetSupportedHooks()
		{
			return new string[] { sAddPlant.Name, sAddCoin.Name, sAddProjectile.Name, sTakeDamage.Name, sUpdateGameObjects.Name };
		}

		/// <summary>查询某个 Hook 点当前已注册的处理器数量（调试/自检用）。</summary>
		public static int GetHandlerCount(string theHookName, bool thePrefix)
		{
			IHookSlot slot;
			if (theHookName == null || !sRegistry.TryGetValue(theHookName, out slot))
			{
				return 0;
			}
			return thePrefix ? slot.PrefixCount : slot.PostfixCount;
		}

		/// <summary>
		/// 在指定 Hook 点注册 Prefix 处理器。返回的 IDisposable Dispose 即注销。
		/// 例：ModHooks.AddPrefix&lt;ModTakeDamageArgs&gt;(ModHookNames.ZombieTakeDamage, a =&gt; { a.Damage *= 2; });
		/// </summary>
		public static IDisposable AddPrefix<TArgs>(string theHookName, Action<TArgs> theHandler) where TArgs : ModHookArgs
		{
			return Register(theHookName, true, theHandler);
		}

		/// <summary>
		/// 在指定 Hook 点注册 Postfix 处理器。返回的 IDisposable Dispose 即注销。
		/// 例：ModHooks.AddPostfix&lt;ModAddCoinArgs&gt;(ModHookNames.AddCoin, a =&gt; { /* 读 a.Coin */ });
		/// </summary>
		public static IDisposable AddPostfix<TArgs>(string theHookName, Action<TArgs> theHandler) where TArgs : ModHookArgs
		{
			return Register(theHookName, false, theHandler);
		}

		private static IDisposable Register<TArgs>(string theHookName, bool thePrefix, Action<TArgs> theHandler) where TArgs : ModHookArgs
		{
			if (theHandler == null)
			{
				throw new ArgumentNullException("theHandler");
			}
			IHookSlot raw;
			if (string.IsNullOrEmpty(theHookName) || !sRegistry.TryGetValue(theHookName, out raw))
			{
				throw new ArgumentException("未知 Hook 点: " + theHookName + "。当前支持: " + string.Join(", ", GetSupportedHooks()));
			}
			HookSlot<TArgs> slot = raw as HookSlot<TArgs>;
			if (slot == null)
			{
				throw new ArgumentException("Hook 点 " + theHookName + " 的参数类型应为 " + raw.ArgTypeName + "，而不是 " + typeof(TArgs).Name);
			}
			// 以 Action<ModHookArgs> 包装委托（内部强转为 TArgs）后存入槽位，实际派发时仍是强类型 TArgs。
			Action<ModHookArgs> wrapper = delegate(ModHookArgs args) { theHandler((TArgs)args); };
			return slot.Add(thePrefix, wrapper);
		}

		/// <summary>热重载清理：移除处理器方法声明在指定（旧）程序集中的全部 Hook，防止旧程序集残留或继续影响游戏；随包辅助 DLL/共享工具包发起的注册由 RemoveHandlersByOwner 按真实 Owner 清理。</summary>
		internal static void RemoveHandlersFromAssembly(Assembly theAssembly)
		{
			if (theAssembly == null)
			{
				return;
			}
			foreach (IHookSlot slot in sRegistry.Values)
			{
				slot.RemoveOwner(theAssembly, null);
			}
		}

		/// <summary>按真实 Owner 清理全部 Hook（包含随包辅助 DLL 与共享工具包中声明但由该 MOD 发起注册的回调）。</summary>
		internal static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int before = 0, after = 0;
			foreach (IHookSlot slot in sRegistry.Values)
			{
				before += slot.PrefixCount + slot.PostfixCount;
				slot.RemoveOwner(null, theOwnerId);
				after += slot.PrefixCount + slot.PostfixCount;
			}
			return before - after;
		}

		// ================= 游戏侧派发入口（仅 LAWN 内部调用） =================

		internal static bool HasAddPlantPrefix
		{
			get { return sAddPlant.PrefixSnapshot.Length > 0; }
		}

		internal static bool HasAddPlantPostfix
		{
			get { return sAddPlant.PostfixSnapshot.Length > 0; }
		}

		internal static void RunAddPlantPrefix(ModAddPlantArgs theArgs)
		{
			InvokePrefix(sAddPlant.PrefixSnapshot, theArgs);
		}

		internal static void RunAddPlantPostfix(ModAddPlantArgs theArgs)
		{
			InvokePostfix(sAddPlant.PostfixSnapshot, theArgs);
		}

		internal static bool HasAddCoinPrefix
		{
			get { return sAddCoin.PrefixSnapshot.Length > 0; }
		}

		internal static bool HasAddCoinPostfix
		{
			get { return sAddCoin.PostfixSnapshot.Length > 0; }
		}

		internal static void RunAddCoinPrefix(ModAddCoinArgs theArgs)
		{
			InvokePrefix(sAddCoin.PrefixSnapshot, theArgs);
		}

		internal static void RunAddCoinPostfix(ModAddCoinArgs theArgs)
		{
			InvokePostfix(sAddCoin.PostfixSnapshot, theArgs);
		}

		internal static bool HasAddProjectilePrefix
		{
			get { return sAddProjectile.PrefixSnapshot.Length > 0; }
		}

		internal static bool HasAddProjectilePostfix
		{
			get { return sAddProjectile.PostfixSnapshot.Length > 0; }
		}

		internal static void RunAddProjectilePrefix(ModAddProjectileArgs theArgs)
		{
			InvokePrefix(sAddProjectile.PrefixSnapshot, theArgs);
		}

		internal static void RunAddProjectilePostfix(ModAddProjectileArgs theArgs)
		{
			InvokePostfix(sAddProjectile.PostfixSnapshot, theArgs);
		}

		internal static bool HasTakeDamagePrefix
		{
			get { return sTakeDamage.PrefixSnapshot.Length > 0; }
		}

		internal static bool HasTakeDamagePostfix
		{
			get { return sTakeDamage.PostfixSnapshot.Length > 0; }
		}

		internal static void RunTakeDamagePrefix(ModTakeDamageArgs theArgs)
		{
			InvokePrefix(sTakeDamage.PrefixSnapshot, theArgs);
		}

		internal static void RunTakeDamagePostfix(ModTakeDamageArgs theArgs)
		{
			InvokePostfix(sTakeDamage.PostfixSnapshot, theArgs);
		}

		internal static bool HasUpdateGameObjectsHooks
		{
			get { return sUpdateGameObjects.PrefixSnapshot.Length > 0 || sUpdateGameObjects.PostfixSnapshot.Length > 0; }
		}

		internal static void RunUpdateGameObjectsPrefix(ModUpdateGameObjectsArgs theArgs)
		{
			InvokePrefix(sUpdateGameObjects.PrefixSnapshot, theArgs);
		}

		internal static void RunUpdateGameObjectsPostfix(ModUpdateGameObjectsArgs theArgs)
		{
			InvokePostfix(sUpdateGameObjects.PostfixSnapshot, theArgs);
		}

		private static void InvokePrefix<TArgs>(Entry[] theEntries, TArgs theArgs) where TArgs : ModHookArgs
		{
			for (int i = 0; i < theEntries.Length; i++)
			{
				HookStateBackup backup = CaptureHookState(theArgs);
				try
				{
					string hookOwner = ResolveEntryOwner(theEntries[i]);
					if (!string.IsNullOrEmpty(hookOwner)) { using (ModContext.Activate(new ModOwner(hookOwner, hookOwner, theEntries[i].Owner))) theEntries[i].Handler(theArgs); }
					else theEntries[i].Handler(theArgs);
				}
				catch (Exception ex)
				{
					RestoreHookState(theArgs, backup);
					Interlocked.Increment(ref sIsolatedExceptionCount);
					TryLogIsolated(ex);
				}
			}
		}

		private static void InvokePostfix<TArgs>(Entry[] theEntries, TArgs theArgs) where TArgs : ModHookArgs
		{
			for (int i = 0; i < theEntries.Length; i++)
			{
				HookStateBackup backup = CaptureHookState(theArgs);
				try
				{
					string hookOwner = ResolveEntryOwner(theEntries[i]);
					if (!string.IsNullOrEmpty(hookOwner)) { using (ModContext.Activate(new ModOwner(hookOwner, hookOwner, theEntries[i].Owner))) theEntries[i].Handler(theArgs); }
					else theEntries[i].Handler(theArgs);
				}
				catch (Exception ex)
				{
					RestoreHookState(theArgs, backup);
					Interlocked.Increment(ref sIsolatedExceptionCount);
					TryLogIsolated(ex);
				}
			}
		}

		private static void TryLogIsolated(Exception theException)
		{
			if (theException == null) return;
			ModDiagnostics.Log("ModHooks.Isolated", theException.GetType().Name + ": " + theException.Message);
		}

		private static string ResolveOwnerId(Assembly theAssembly)
		{
			if (theAssembly == null) return null;
			try { foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates()) if (st != null && st.Assembly == theAssembly && st.Info != null) return st.Info.Id; } catch { }
			return null;
		}

		private static string ResolveEntryOwner(Entry theEntry)
		{
			if (theEntry == null) return null;
			if (!string.IsNullOrEmpty(theEntry.OwnerId) && !string.Equals(theEntry.OwnerId, "unknown", StringComparison.OrdinalIgnoreCase)) return theEntry.OwnerId;
			return ResolveOwnerId(theEntry.Owner);
		}

		// 异常回滚快照使用栈上副本；稳定成功路径零反射、零额外对象分配。
		// 仅注册表内置的 5 种 sealed 参数类型可进入派发（Register 会校验槽位泛型类型）。
		private struct HookStateBackup
		{
			public int Kind;
			public string HookName;
			public object Instance;
			public bool Canceled;
			public int I0, I1, I2, I3, I4;
			public uint U0;
			public object O0;
		}

		private static HookStateBackup CaptureHookState(ModHookArgs args)
		{
			HookStateBackup b = default(HookStateBackup);
			if (args == null) return b;
			b.HookName = args.HookName; b.Instance = args.Instance; b.Canceled = args.Canceled;
			if (args is ModUpdateGameObjectsArgs up) { b.Kind = 1; b.I0 = up.Level; }
			else if (args is ModAddPlantArgs ap) { b.Kind = 2; b.I0 = ap.GridX; b.I1 = ap.GridY; b.I2 = ap.SeedType; b.I3 = ap.ImitaterType; b.O0 = ap.Plant; }
			else if (args is ModAddCoinArgs ac) { b.Kind = 3; b.I0 = ac.X; b.I1 = ac.Y; b.I2 = ac.CoinType; b.I3 = ac.CoinMotion; b.O0 = ac.Coin; }
			else if (args is ModAddProjectileArgs aj) { b.Kind = 4; b.I0 = aj.X; b.I1 = aj.Y; b.I2 = aj.RenderOrder; b.I3 = aj.Row; b.I4 = aj.ProjectileType; b.O0 = aj.Projectile; }
			else if (args is ModTakeDamageArgs td) { b.Kind = 5; b.I0 = td.ZombieType; b.I1 = td.Damage; b.U0 = td.DamageFlags; b.O0 = td.Zombie; }
			return b;
		}

		private static void RestoreHookState(ModHookArgs target, HookStateBackup b)
		{
			if (target == null || b.Kind == 0) return;
			target.HookName = b.HookName; target.Instance = b.Instance; target.Canceled = b.Canceled;
			switch (b.Kind)
			{
				case 1: if (target is ModUpdateGameObjectsArgs up) up.Level = b.I0; break;
				case 2: if (target is ModAddPlantArgs ap) { ap.GridX = b.I0; ap.GridY = b.I1; ap.SeedType = b.I2; ap.ImitaterType = b.I3; ap.Plant = b.O0; } break;
				case 3: if (target is ModAddCoinArgs ac) { ac.X = b.I0; ac.Y = b.I1; ac.CoinType = b.I2; ac.CoinMotion = b.I3; ac.Coin = b.O0; } break;
				case 4: if (target is ModAddProjectileArgs aj) { aj.X = b.I0; aj.Y = b.I1; aj.RenderOrder = b.I2; aj.Row = b.I3; aj.ProjectileType = b.I4; aj.Projectile = b.O0; } break;
				case 5: if (target is ModTakeDamageArgs td) { td.ZombieType = b.I0; td.Damage = b.I1; td.DamageFlags = b.U0; td.Zombie = b.O0; } break;
			}
		}
	}
}
