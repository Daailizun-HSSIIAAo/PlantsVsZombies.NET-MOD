// 局内（棋盘作用域）事件 API：
//   - 与 ModEvents（仅全局应用/输入/UI/MOD 生命周期事件）互补，不重叠；
//   - 所有局内事件统一经 ModLevelEventKind 派发，支持按 levelKey 过滤、priority 排序、
//     自动归属清理（热重载/卸载退订）与可选取消语义；
//   - 同时保留强类型 C# 事件桥接，便于既有订阅者直接用 ModBoardEventArgs 等参数。
//   - 纯 C# 注册表，Android 无 Reflection.Emit 也完全兼容。
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>一波僵尸的时间阶段（0 起始波号，与 ModLevelSpawnApi 一致）。</summary>
	public enum ModWavePhase
	{
		/// <summary>本波刷怪前（点数公式与绝对覆盖已结算）。</summary>
		BeforeSpawn,
		/// <summary>本波刷怪后（mCurrentWave 自增前）。</summary>
		AfterSpawn,
		/// <summary>本波僵尸全部清空/离场时。</summary>
		Cleared
	}

	/// <summary>局内事件种类。</summary>
	public enum ModLevelEventKind
	{
		LevelStarted,
		LevelLoaded,
		WaveStarted,
		WaveCleared,
		LevelWon,
		LevelLost,
		SunChanged,
		PlantAdded,
		PlantFired,
		PlantDied,
		PlantRemoved,
		PlantUpdated,
		PlantFormChanged,
		PlantProducedSun,
		ZombieAdded,
		ZombieDamaged,
		ZombieDied,
		ZombieRemoved,
		ZombieUpdated,
		/// <summary>僵尸池/高度/啃食/重动画实例等可见状态发生变化（非每帧触发；Target 为 Zombie，IntA 为类型，IntB 为行）。</summary>
		ZombieVisualChanged,
		ProjectileAdded,
		ProjectileHit,
		ProjectileRemoved,
		ProjectileUpdated,
		CoinAdded,
		CoinCollected,
		CoinRemoved,
		LawnMowerTriggered
	}

	/// <summary>局内事件/波次动作/关卡特性共用的上下文，既携带快照信息，也提供常用动作。</summary>
	public sealed class ModLevelFlowContext
	{
		public object Board;
		/// <summary>当前关卡键（自定义关卡 Id、pvz:adventure:N 或 pvz:mode:M）。</summary>
		public string LevelKey;
		public int Level;
		public int Wave = -1;
		public ModLevelEventKind Kind;
		public ModWavePhase Phase;
		public long Frame;
		/// <summary>主要实体（Plant / Zombie / Projectile / Coin）。</summary>
		public object Target;
		/// <summary>次要实体（如命中事件中的僵尸、发射子弹的植物）。</summary>
		public object SecondaryTarget;
		/// <summary>主要整数负载：阳光数、植物/僵尸/子弹/金币类型、伤害值等（依 Kind 而定）。</summary>
		public int IntA;
		/// <summary>次要整数负载：旧阳光数、行号、形态序号、额外阳光枚数等（依 Kind 而定）。</summary>
		public int IntB;
		public uint Flags;
		public float FloatA;
		public string Text;
		/// <summary>仅可取消事件生效：置 true 跳过原版行为。</summary>
		public bool Canceled;
		public bool Handled;
		/// <summary>由派发方置位，指示该事件是否支持 Canceled。</summary>
		public bool Cancellable;

		internal Board AsBoard { get { return Board as Board; } }

		// 旧版三参数签名保留可选列。显式双参数重载避免两个可选参数重载产生歧义。
		public void SpawnZombie(int zombieType, int row)
		{
			SpawnZombie(zombieType, row, -1, ModZombieElitePolicy.MayBeElite);
		}

		public void SpawnZombie(int zombieType, int row, int col = -1)
		{
			SpawnZombie(zombieType, row, col, ModZombieElitePolicy.MayBeElite);
		}

		/// <summary>在当前关卡生成僵尸；col &gt;= 0 时覆盖出生 X。</summary>
		public void SpawnZombie(int zombieType, int row, int col = -1, ModZombieElitePolicy elitePolicy = ModZombieElitePolicy.MayBeElite)
		{
			Board b = AsBoard;
			if (b == null || zombieType < 0 || zombieType >= (int)ZombieType.NUM_ZOMBIE_TYPES || row < 0 || row >= b.ActiveGridRows) return;
			Zombie z = b.AddZombieInRow((ZombieType)zombieType, row, b.mCurrentWave, elitePolicy);
			if (z != null && col >= 0) z.mPosX = b.GridToPixelX(col, row);
		}

		/// <summary>在当前关卡直接放置植物（不经扣阳光/选卡）。</summary>
		public void PlacePlant(int seedType, int row, int col)
		{
			Board b = AsBoard;
			if (b == null || seedType < 0 || seedType >= (int)SeedType.NUM_SEED_TYPES || row < 0 || row >= b.ActiveGridRows || col < 0 || col >= b.ActiveGridCols) return;
			b.AddPlant(col, row, (SeedType)seedType, SeedType.SEED_NONE);
		}

		public void GiveSun(int amount)
		{
			Board b = AsBoard;
			if (b != null && amount != 0) b.AddSunMoney(amount);
		}

		public void ShowAdvice(string text)
		{
			Board b = AsBoard;
			if (b != null && !string.IsNullOrEmpty(text)) b.DisplayAdvice(text, MessageStyle.MESSAGE_STYLE_BIG_MIDDLE_FAST, AdviceType.ADVICE_NONE);
		}

		/// <summary>触发本关胜利结算。</summary>
		public void Win()
		{
			Board b = AsBoard;
			b?.WinModLevel();
		}

		/// <summary>触发本关失败结算。</summary>
		public void Lose()
		{
			Board b = AsBoard;
			if (b != null) b.LoseModLevel();
		}
	}

	// —— 强类型事件参数（与 ModLevelEventApi 各 Kind 一一对应） ——
	public class ModBoardEventArgs : EventArgs
	{
		public object Board;
		public int Level;
	}

	public class ModPlantEventArgs : ModBoardEventArgs
	{
		public object Plant;
		public int SeedType;
		public int Row;
		public int Col;
		/// <summary>仅 PlantFired 有意义：PlantWeapon 的 int 值。</summary>
		public int Weapon = -1;
		/// <summary>仅 PlantFired 有意义：ProjectileType 的 int 值。</summary>
		public int ProjectileType;
	}

	public class ModZombieEventArgs : ModBoardEventArgs
	{
		public object Zombie;
		public int ZombieType;
		public int Row;
		/// <summary>该僵尸生成时采用的精英化策略（无法取得僵尸实例时默认为 MayBeElite）。</summary>
		public ModZombieElitePolicy ElitePolicy;
		/// <summary>是否为关卡预览（-2）或 UI 展示（-3）非实战僵尸（同 ModWaveApi.IsNonGameplayZombie）。</summary>
		public bool IsNonGameplayZombie { get { return ModWaveApi.IsNonGameplayZombie(this.Zombie); } }
	}

	public class ModZombieDamagedEventArgs : ModZombieEventArgs
	{
		public int Damage;
		public uint DamageFlags;
	}

	public class ModProjectileEventArgs : ModBoardEventArgs
	{
		public object Projectile;
		public int ProjectileType;
		public int Row;
		public object TargetZombie;
		/// <summary>子弹是否来自僵尸（敌对子弹）。</summary>
		public bool FromZombie;
	}

	public class ModCoinEventArgs : ModBoardEventArgs
	{
		public object Coin;
		public int CoinType;
		public int CoinMotion;
	}

	public class ModPlantProducedSunEventArgs : ModPlantEventArgs
	{
		/// <summary>本次生产额外追加的可收集阳光数量（每项一枚 COIN_SUN，默认 0）。</summary>
		public int BonusSunDrops;
	}

	public class ModSunEventArgs : EventArgs
	{
		public int OldSun;
		public int NewSun;
	}

	/// <summary>
	/// 局内事件总线（按关卡作用域组织）。
	/// 订阅方式：
	///   ModLevelEventApi.On(levelKey, ModLevelEventKind.ZombieDied, ctx =&gt; ...)
	///   ModLevelEventApi.On(ModLevelEventKind.PlantFired, ctx =&gt; ...)   // 全局局内事件
	/// 也可使用强类型事件（ModLevelEventApi.LevelStarted += ...），与 On 共用同一派发链。
	/// </summary>
	public static class ModLevelEventApi
	{
		public const string AllLevelsKey = "*";

		private sealed class HandlerEntry
		{
			public string OwnerId;
			public string LevelKey;
			public ModLevelEventKind Kind;
			public Action<ModLevelFlowContext> Handler;
			public int Priority;
			public long Sequence;
			/// <summary>强类型事件桥接槽：由 InvokeStrongEvent 单独调用，不参与普通 On 派发。</summary>
			public Func<bool> HasTypedSubscribers;
			public bool IsBridge => HasTypedSubscribers != null;
		}

		private static readonly object sLock = new object();
		private static readonly List<HandlerEntry> sHandlers = new List<HandlerEntry>();
		// 快照按事件类型共享。发布后数组只读，订阅变化时在锁内写时复制替换；
		// 读取走 volatile 数组，无订阅命中热路径时无需每次加锁查字典。
		// 关卡键在使用时匹配，不为任意自定义关卡累积缓存。
		private sealed class HandlerSnapshot
		{
			public readonly HandlerEntry[] Regular;
			public readonly HandlerEntry Bridge;

			public HandlerSnapshot(HandlerEntry[] regular, HandlerEntry bridge)
			{
				Regular = regular;
				Bridge = bridge;
			}
		}
		private static volatile HandlerSnapshot[] sSnapshots = new HandlerSnapshot[64];
		private static long sNextSequence;

		private static void InvalidateSnapshotLocked(ModLevelEventKind kind)
		{
			int index = (int)kind;
			HandlerSnapshot[] current = sSnapshots;
			if ((uint)index >= (uint)current.Length || current[index] == null) return;
			HandlerSnapshot[] next = (HandlerSnapshot[])current.Clone();
			next[index] = null;
			sSnapshots = next;
		}

		public static int IsolatedExceptionCount;
		public static bool HasSubscribers { get { lock (sLock) return sHandlers.Count > 0; } }

		/// <summary>支持取消语义的事件种类（其余为观察型，Canceled 被忽略）。</summary>
		public static bool IsCancellable(ModLevelEventKind theKind)
		{
			switch (theKind)
			{
				case ModLevelEventKind.PlantFired:
				case ModLevelEventKind.ZombieDamaged:
				case ModLevelEventKind.LawnMowerTriggered:
				case ModLevelEventKind.CoinCollected:
					return true;
				default:
					return false;
			}
		}

		private sealed class Subscription : IDisposable
		{
			private readonly HandlerEntry mEntry;
			public Subscription(HandlerEntry theEntry) { mEntry = theEntry; }
			public void Dispose()
			{
				if (mEntry == null) return;
				lock (sLock)
					if (sHandlers.Remove(mEntry)) InvalidateSnapshotLocked(mEntry.Kind);
			}
		}

		/// <summary>订阅某关卡（或 "*" 全部关卡）的局内事件；priority 高者优先执行。</summary>
		public static IDisposable On(string theLevelKey, ModLevelEventKind theKind, Action<ModLevelFlowContext> theHandler, int thePriority = 0)
		{
			if (theHandler == null) throw new ArgumentNullException(nameof(theHandler));
			string key = string.IsNullOrWhiteSpace(theLevelKey) ? AllLevelsKey : theLevelKey.Trim();
			HandlerEntry entry = new HandlerEntry
			{
				OwnerId = ModContext.ResolveSubscriberOwner() ?? "unknown",
				LevelKey = key,
				Kind = theKind,
				Handler = theHandler,
				Priority = thePriority
			};
			AddHandler(entry);
			return new Subscription(entry);
		}

		public static IDisposable On(ModLevelEventKind theKind, Action<ModLevelFlowContext> theHandler, int thePriority = 0)
		{
			return On(AllLevelsKey, theKind, theHandler, thePriority);
		}

		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				int n = 0;
				foreach (IModOwnedEvent slot in sTypedEvents) n += slot.RemoveByOwner(theOwnerId);
				for (int i = sHandlers.Count - 1; i >= 0; i--)
					if (!sHandlers[i].IsBridge && string.Equals(sHandlers[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))
					{
						InvalidateSnapshotLocked(sHandlers[i].Kind);
						sHandlers.RemoveAt(i);
						n++;
					}
				return n;
			}
		}

		public static void ClearLevel(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return;
			lock (sLock)
			{
				for (int i = sHandlers.Count - 1; i >= 0; i--)
					if (!sHandlers[i].IsBridge && string.Equals(sHandlers[i].LevelKey, theLevelKey.Trim(), StringComparison.OrdinalIgnoreCase))
					{
						InvalidateSnapshotLocked(sHandlers[i].Kind);
						sHandlers.RemoveAt(i);
					}
			}
		}

		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null) return;
			lock (sLock)
			{
				foreach (IModOwnedEvent slot in sTypedEvents) slot.RemoveByAssembly(theAssembly);
				for (int i = sHandlers.Count - 1; i >= 0; i--)
				{
					Delegate d = sHandlers[i].Handler;
					if (!sHandlers[i].IsBridge && d?.Method.DeclaringType?.Assembly == theAssembly)
					{
						InvalidateSnapshotLocked(sHandlers[i].Kind);
						sHandlers.RemoveAt(i);
					}
				}
			}
		}

		private static bool Matches(string theLevelKey, string theRegisteredKey)
		{
			return string.Equals(theRegisteredKey, AllLevelsKey, StringComparison.Ordinal)
				|| string.Equals(theRegisteredKey, theLevelKey, StringComparison.OrdinalIgnoreCase);
		}

		private static void AddHandler(HandlerEntry entry)
		{
			lock (sLock)
			{
				entry.Sequence = ++sNextSequence;
				sHandlers.Add(entry);
				InvalidateSnapshotLocked(entry.Kind);
			}
		}

		private static HandlerSnapshot Snapshot(ModLevelEventKind kind)
		{
			int kindIndex = (int)kind;
			HandlerSnapshot[] current = sSnapshots;
			if ((uint)kindIndex < (uint)current.Length)
			{
				HandlerSnapshot cached = current[kindIndex];
				if (cached != null) return cached;
			}
			lock (sLock)
			{
				current = sSnapshots;
				if ((uint)kindIndex >= (uint)current.Length) throw new ArgumentOutOfRangeException(nameof(kind));
				HandlerSnapshot cached = current[kindIndex];
				if (cached != null) return cached;
				HandlerEntry bridge = null;
				int count = 0;
				foreach (HandlerEntry e in sHandlers)
				{
					if (e.Kind != kind) continue;
					if (e.IsBridge) bridge = e;
					else count++;
				}
				HandlerEntry[] regular = count == 0 ? Array.Empty<HandlerEntry>() : new HandlerEntry[count];
				if (count != 0)
				{
					int index = 0;
					foreach (HandlerEntry e in sHandlers)
						if (e.Kind == kind && !e.IsBridge) regular[index++] = e;
					Array.Sort(regular, static (a, b) =>
					{
						int c = b.Priority.CompareTo(a.Priority);
						return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
					});
				}
				HandlerSnapshot built = new HandlerSnapshot(regular, bridge);
				HandlerSnapshot[] next = (HandlerSnapshot[])current.Clone();
				next[kindIndex] = built;
				sSnapshots = next;
				return built;
			}
		}

		private static void Invoke(HandlerEntry[] theHandlers, ModLevelFlowContext theContext)
		{
			string key = theContext.LevelKey ?? AllLevelsKey;
			for (int i = 0; i < theHandlers.Length; i++)
			{
				if (!Matches(key, theHandlers[i].LevelKey)) continue;
				try
				{
					theHandlers[i].Handler(theContext);
				}
				catch (Exception ex)
				{
					System.Threading.Interlocked.Increment(ref IsolatedExceptionCount);
					try { ModDiagnostics.Log("ModLevelEventApi.Isolated", theHandlers[i].OwnerId + "/" + theContext.Kind + ": " + ex.GetType().Name + ": " + ex.Message); } catch { }
				}
			}
		}

		private static ModLevelFlowContext NewContext(Board theBoard, ModLevelEventKind theKind)
		{
			return CreateContext(theBoard, theKind, ModLevelSpawnApi.GetLevelKeyForBoard(theBoard));
		}

		// 高频实体更新没有观察者时跳过整个上下文。死亡计数由 RecordEvent 维护，不能跳过。
		private static ModLevelFlowContext ObservedContext(Board board, ModLevelEventKind kind, out HandlerSnapshot snapshot)
		{
			EnsureBridges();
			snapshot = Snapshot(kind);
			if (kind == ModLevelEventKind.PlantDied || kind == ModLevelEventKind.ZombieDied ||
				kind == ModLevelEventKind.LevelStarted || snapshot.Bridge?.HasTypedSubscribers() == true ||
				ModLevelFeatureApi.HasEventListener(board))
				return NewContext(board, kind);
			if (snapshot.Regular.Length == 0) return null;
			string levelKey = ModLevelSpawnApi.GetLevelKeyForBoard(board);
			foreach (HandlerEntry entry in snapshot.Regular)
				if (Matches(levelKey ?? AllLevelsKey, entry.LevelKey)) return CreateContext(board, kind, levelKey);
			return null;
		}

		private static ModLevelFlowContext CreateContext(Board theBoard, ModLevelEventKind theKind, string key)
		{
			ModLevelFlowContext ctx = new ModLevelFlowContext();
			ctx.Board = theBoard;
			ctx.Kind = theKind;
			ctx.LevelKey = key;
			ctx.Frame = theBoard != null ? theBoard.mMainCounter : 0;
			ctx.Cancellable = IsCancellable(theKind);
			if (theBoard != null) ctx.Level = theBoard.mLevel;
			return ctx;
		}

		internal static ModLevelFlowContext Dispatch(ModLevelFlowContext theContext)
		{
			return theContext == null ? null : DispatchSnapshot(theContext, Snapshot(theContext.Kind));
		}

		private static ModLevelFlowContext DispatchSnapshot(ModLevelFlowContext context, HandlerSnapshot snapshot)
		{
			var kind = context.Kind;
			ModLevelTraitsApi.RecordEvent(context);
			Invoke(snapshot.Regular, context);
			// 普通订阅允许改写 Kind，并在当前派发期间增删强类型事件。桥接槽仍按调用时读取。
			var bridge = (kind == context.Kind ? snapshot : Snapshot(context.Kind)).Bridge;
			if (bridge != null) InvokeBridge(bridge, context);
			ModLevelFeatureApi.OnEvent(context);
			return context;
		}

		// ================= 强类型事件桥接（单一派发链） =================
		private static string ResolveOwner(Delegate theDelegate)
		{
			try
			{
				Type declaring = theDelegate != null && theDelegate.Method != null ? theDelegate.Method.DeclaringType : null;
				if (declaring == null) return null;
				foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates())
					if (st != null && st.Assembly == declaring.Assembly && st.Info != null) return st.Info.Id;
			}
			catch { }
			return null;
		}

		private static void InvokeBridge(HandlerEntry entry, ModLevelFlowContext context)
		{
			try { entry.Handler(context); }
			catch (Exception ex)
			{
				System.Threading.Interlocked.Increment(ref IsolatedExceptionCount);
				try { ModDiagnostics.Log("ModLevelEventApi.Isolated", entry.OwnerId + "/" + context.Kind + ": " + ex.GetType().Name + ": " + ex.Message); } catch { }
			}
		}

		// 强类型事件适配器：将 EventHandler<T> 事件槽转成内部桥接槽，与普通 On 共用同一派发链与归属清理。
		// 注意：必须按回调读取当前事件槽（而非首次初始化时的委托快照），否则后续 += 的订阅者收不到事件。
		private static IDisposable Bridge<T>(ModLevelEventKind theKind, Func<ModOwnedEvent<EventHandler<T>>> theSlot, Func<ModLevelFlowContext, T> theFactory, Action<ModLevelFlowContext, T> theWriteBack) where T : EventArgs
		{
			HandlerEntry entry = new HandlerEntry
			{
				OwnerId = "bridge",
				LevelKey = AllLevelsKey,
				Kind = theKind,
				Priority = 0,
				HasTypedSubscribers = () => theSlot().Count != 0
			};
			entry.Handler = delegate(ModLevelFlowContext c)
			{
				var list = theSlot().SnapshotOwned();
				if (list.Length == 0) return;
				T args = theFactory != null ? theFactory(c) : null;
				for (int i = 0; i < list.Length; i++)
				{
					foreach (EventHandler<T> single in Delegate.EnumerateInvocationList(list[i].Key))
					{
						try
						{
							string owner = list[i].Value;
							if (string.IsNullOrEmpty(owner) || owner == "unknown") owner = ResolveOwner(single);
							if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
							{
								using (ModContext.Activate(new ModOwner(owner, owner, null))) single(null, args);
							}
							else single(null, args);
						}
						catch (Exception ex)
						{
							System.Threading.Interlocked.Increment(ref IsolatedExceptionCount);
							try { ModDiagnostics.Log("ModLevelEventApi.Isolated", "bridge/" + c.Kind + ": " + ex.GetType().Name + ": " + ex.Message); } catch { }
						}
					}
				}
				if (theWriteBack != null) theWriteBack(c, args);
			};
			AddHandler(entry);
			return new Subscription(entry);
		}

		private static IDisposable sSubLevelStarted, sSubLevelLoaded, sSubWaveStarted, sSubWaveCleared, sSubLevelWon, sSubLevelLost, sSubSunChanged;
		private static IDisposable sSubPlantAdded, sSubPlantFired, sSubPlantDied, sSubPlantRemoved, sSubPlantUpdated, sSubPlantFormChanged, sSubPlantProducedSun;
		private static IDisposable sSubZombieAdded, sSubZombieDamaged, sSubZombieDied, sSubZombieRemoved, sSubZombieUpdated;
		private static IDisposable sSubProjectileAdded, sSubProjectileHit, sSubProjectileRemoved, sSubProjectileUpdated;
		private static IDisposable sSubCoinAdded, sSubCoinCollected, sSubCoinRemoved, sSubLawnMowerTriggered;

		private static volatile bool sBridgesReady;
		private static void EnsureBridges()
		{
			if (sBridgesReady) return;
			lock (sLock)
			{
				if (sBridgesReady) return;
				InitializeBridges();
				sBridgesReady = true;
			}
		}

		private static void InitializeBridges()
		{
			Func<ModLevelFlowContext, ModBoardEventArgs> boardArgs = delegate(ModLevelFlowContext c) { return new ModBoardEventArgs { Board = c.Board, Level = c.Level }; };
			// WaveStarted / WaveCleared 的 ModBoardEventArgs.Level 约定为当前波次（0 起始），与 elite_waves 等消费者一致；
			// 这两个事件的关卡号仍在 ModLevelFlowContext.Level / LevelKey 中。
			Func<ModLevelFlowContext, ModBoardEventArgs> waveArgs = delegate(ModLevelFlowContext c) { return new ModBoardEventArgs { Board = c.Board, Level = c.Wave }; };
			Func<ModLevelFlowContext, ModPlantEventArgs> plantArgs = delegate(ModLevelFlowContext c)
			{
				return new ModPlantEventArgs { Board = c.Board, Level = c.Level, Plant = c.Target, SeedType = c.IntA, Row = c.IntB, Col = (int)c.Flags };
			};
			Func<ModLevelFlowContext, ModZombieEventArgs> zombieArgs = delegate(ModLevelFlowContext c)
			{
				Zombie z = c.Target as Zombie;
				return new ModZombieEventArgs
				{
					Board = c.Board,
					Level = c.Level,
					Zombie = c.Target,
					ZombieType = c.IntA,
					Row = c.IntB,
					ElitePolicy = z != null ? z.mModElitePolicy : ModZombieElitePolicy.MayBeElite
				};
			};
			Func<ModLevelFlowContext, ModProjectileEventArgs> projArgs = delegate(ModLevelFlowContext c)
			{
				return new ModProjectileEventArgs { Board = c.Board, Level = c.Level, Projectile = c.Target, ProjectileType = c.IntA, Row = c.IntB, TargetZombie = c.SecondaryTarget, FromZombie = (c.Flags & 1u) != 0 };
			};
			Func<ModLevelFlowContext, ModCoinEventArgs> coinArgs = delegate(ModLevelFlowContext c)
			{
				return new ModCoinEventArgs { Board = c.Board, Level = c.Level, Coin = c.Target, CoinType = c.IntA, CoinMotion = c.IntB };
			};
			sSubLevelStarted = Bridge(ModLevelEventKind.LevelStarted, () => sLevelStarted, boardArgs, null);
			sSubLevelLoaded = Bridge(ModLevelEventKind.LevelLoaded, () => sLevelLoaded, boardArgs, null);
			sSubWaveStarted = Bridge(ModLevelEventKind.WaveStarted, () => sWaveStarted, waveArgs, null);
			sSubWaveCleared = Bridge(ModLevelEventKind.WaveCleared, () => sWaveCleared, waveArgs, null);
			sSubLevelWon = Bridge(ModLevelEventKind.LevelWon, () => sLevelWon, boardArgs, null);
			sSubLevelLost = Bridge(ModLevelEventKind.LevelLost, () => sLevelLost, boardArgs, null);
			sSubSunChanged = Bridge(ModLevelEventKind.SunChanged, () => sSunChanged, delegate(ModLevelFlowContext c) { return new ModSunEventArgs { OldSun = c.IntB, NewSun = c.IntA }; }, null);
			sSubPlantAdded = Bridge(ModLevelEventKind.PlantAdded, () => sPlantAdded, plantArgs, null);
			sSubPlantFired = Bridge(ModLevelEventKind.PlantFired, () => sPlantFired, delegate(ModLevelFlowContext c)
			{
				Plant p = c.Target as Plant;
				return new ModPlantEventArgs
				{
					Board = c.Board, Level = c.Level, Plant = p,
					SeedType = c.IntA, Row = p != null ? p.mRow : 0, Col = p != null ? p.mPlantCol : 0,
					Weapon = c.IntB, ProjectileType = (int)c.FloatA
				};
			}, null);
			sSubPlantDied = Bridge(ModLevelEventKind.PlantDied, () => sPlantDied, plantArgs, null);
			sSubPlantRemoved = Bridge(ModLevelEventKind.PlantRemoved, () => sPlantRemoved, plantArgs, null);
			sSubPlantUpdated = Bridge(ModLevelEventKind.PlantUpdated, () => sPlantUpdated, plantArgs, null);
			sSubPlantFormChanged = Bridge(ModLevelEventKind.PlantFormChanged, () => sPlantFormChanged, delegate(ModLevelFlowContext c)
			{
				return new ModPlantFormChangedEventArgs { Board = c.Board, Level = c.Level, Plant = c.Target, SeedType = c.IntA, OldFormIndex = c.IntB, NewFormIndex = (int)c.Flags, FormName = c.Text, Mechanic = c.SecondaryTarget as string };
			}, null);
			sSubPlantProducedSun = Bridge(ModLevelEventKind.PlantProducedSun, () => sPlantProducedSun, delegate(ModLevelFlowContext c)
			{
				return new ModPlantProducedSunEventArgs { Board = c.Board, Level = c.Level, Plant = c.Target, SeedType = c.IntA, Row = c.Target is Plant plant ? plant.mRow : 0, Col = (int)c.Flags, BonusSunDrops = c.IntB };
			}, delegate(ModLevelFlowContext c, ModPlantProducedSunEventArgs a) { c.IntB = Math.Max(0, a.BonusSunDrops); });
			sSubZombieAdded = Bridge(ModLevelEventKind.ZombieAdded, () => sZombieAdded, zombieArgs, null);
			sSubZombieDamaged = Bridge(ModLevelEventKind.ZombieDamaged, () => sZombieDamaged, delegate(ModLevelFlowContext c)
			{
				Zombie z = c.Target as Zombie;
				return new ModZombieDamagedEventArgs
				{
					Board = c.Board, Level = c.Level, Zombie = c.Target, ZombieType = c.IntB, Row = (int)c.FloatA,
					ElitePolicy = z != null ? z.mModElitePolicy : ModZombieElitePolicy.MayBeElite,
					Damage = c.IntA, DamageFlags = c.Flags
				};
			}, delegate(ModLevelFlowContext c, ModZombieDamagedEventArgs a) { c.IntA = a.Damage; c.Flags = a.DamageFlags; });
			sSubZombieDied = Bridge(ModLevelEventKind.ZombieDied, () => sZombieDied, zombieArgs, null);
			sSubZombieRemoved = Bridge(ModLevelEventKind.ZombieRemoved, () => sZombieRemoved, zombieArgs, null);
			sSubZombieUpdated = Bridge(ModLevelEventKind.ZombieUpdated, () => sZombieUpdated, zombieArgs, null);
			sSubProjectileAdded = Bridge(ModLevelEventKind.ProjectileAdded, () => sProjectileAdded, projArgs, null);
			sSubProjectileHit = Bridge(ModLevelEventKind.ProjectileHit, () => sProjectileHit, projArgs, null);
			sSubProjectileRemoved = Bridge(ModLevelEventKind.ProjectileRemoved, () => sProjectileRemoved, projArgs, null);
			sSubProjectileUpdated = Bridge(ModLevelEventKind.ProjectileUpdated, () => sProjectileUpdated, projArgs, null);
			sSubCoinAdded = Bridge(ModLevelEventKind.CoinAdded, () => sCoinAdded, coinArgs, null);
			sSubCoinCollected = Bridge(ModLevelEventKind.CoinCollected, () => sCoinCollected, coinArgs, null);
			sSubCoinRemoved = Bridge(ModLevelEventKind.CoinRemoved, () => sCoinRemoved, coinArgs, null);
			sSubLawnMowerTriggered = Bridge(ModLevelEventKind.LawnMowerTriggered, () => sLawnMowerTriggered, boardArgs, null);
		}

		// 强类型事件代理字段与公开事件：只是 On("*", kind, ...) 的薄外壳。
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelStarted = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelLoaded = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sWaveStarted = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sWaveCleared = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelWon = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelLost = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModSunEventArgs>> sSunChanged = new ModOwnedEvent<EventHandler<ModSunEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantAdded = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantFired = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantDied = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantRemoved = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantUpdated = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModPlantFormChangedEventArgs>> sPlantFormChanged = new ModOwnedEvent<EventHandler<ModPlantFormChangedEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModPlantProducedSunEventArgs>> sPlantProducedSun = new ModOwnedEvent<EventHandler<ModPlantProducedSunEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieAdded = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieDied = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieRemoved = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieUpdated = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModZombieDamagedEventArgs>> sZombieDamaged = new ModOwnedEvent<EventHandler<ModZombieDamagedEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileAdded = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileHit = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileRemoved = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileUpdated = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModCoinEventArgs>> sCoinAdded = new ModOwnedEvent<EventHandler<ModCoinEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModCoinEventArgs>> sCoinCollected = new ModOwnedEvent<EventHandler<ModCoinEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModCoinEventArgs>> sCoinRemoved = new ModOwnedEvent<EventHandler<ModCoinEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLawnMowerTriggered = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		private static readonly IModOwnedEvent[] sTypedEvents = {
			sLevelStarted,
			sLevelLoaded,
			sWaveStarted,
			sWaveCleared,
			sLevelWon,
			sLevelLost,
			sSunChanged,
			sPlantAdded,
			sPlantFired,
			sPlantDied,
			sPlantRemoved,
			sPlantUpdated,
			sPlantFormChanged,
			sPlantProducedSun,
			sZombieAdded,
			sZombieDied,
			sZombieRemoved,
			sZombieUpdated,
			sZombieDamaged,
			sProjectileAdded,
			sProjectileHit,
			sProjectileRemoved,
			sProjectileUpdated,
			sCoinAdded,
			sCoinCollected,
			sCoinRemoved,
			sLawnMowerTriggered
		};

		private static event EventHandler<ModBoardEventArgs> LevelStartedEvent { add { EnsureBridges(); sLevelStarted.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sLevelStarted.Remove(value); } }
		public static event EventHandler<ModBoardEventArgs> LevelStarted { add { LevelStartedEvent += value; } remove { LevelStartedEvent -= value; } }
		public static event EventHandler<ModBoardEventArgs> LevelLoaded { add { EnsureBridges(); sLevelLoaded.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sLevelLoaded.Remove(value); } }
		public static event EventHandler<ModBoardEventArgs> WaveStarted { add { EnsureBridges(); sWaveStarted.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sWaveStarted.Remove(value); } }
		public static event EventHandler<ModBoardEventArgs> WaveCleared { add { EnsureBridges(); sWaveCleared.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sWaveCleared.Remove(value); } }
		public static event EventHandler<ModBoardEventArgs> LevelWon { add { EnsureBridges(); sLevelWon.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sLevelWon.Remove(value); } }
		public static event EventHandler<ModBoardEventArgs> LevelLost { add { EnsureBridges(); sLevelLost.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sLevelLost.Remove(value); } }
		public static event EventHandler<ModSunEventArgs> SunChanged { add { EnsureBridges(); sSunChanged.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sSunChanged.Remove(value); } }
		public static event EventHandler<ModPlantEventArgs> PlantAdded { add { EnsureBridges(); sPlantAdded.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sPlantAdded.Remove(value); } }
		public static event EventHandler<ModPlantEventArgs> PlantFired { add { EnsureBridges(); sPlantFired.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sPlantFired.Remove(value); } }
		public static event EventHandler<ModPlantEventArgs> PlantDied { add { EnsureBridges(); sPlantDied.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sPlantDied.Remove(value); } }
		public static event EventHandler<ModPlantEventArgs> PlantRemoved { add { EnsureBridges(); sPlantRemoved.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sPlantRemoved.Remove(value); } }
		public static event EventHandler<ModPlantEventArgs> PlantUpdated { add { EnsureBridges(); sPlantUpdated.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sPlantUpdated.Remove(value); } }
		public static event EventHandler<ModPlantFormChangedEventArgs> PlantFormChanged { add { EnsureBridges(); sPlantFormChanged.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sPlantFormChanged.Remove(value); } }
		public static event EventHandler<ModPlantProducedSunEventArgs> PlantProducedSun { add { EnsureBridges(); sPlantProducedSun.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sPlantProducedSun.Remove(value); } }
		public static event EventHandler<ModZombieEventArgs> ZombieAdded { add { EnsureBridges(); sZombieAdded.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sZombieAdded.Remove(value); } }
		public static event EventHandler<ModZombieDamagedEventArgs> ZombieDamaged { add { EnsureBridges(); sZombieDamaged.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sZombieDamaged.Remove(value); } }
		public static event EventHandler<ModZombieEventArgs> ZombieDied { add { EnsureBridges(); sZombieDied.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sZombieDied.Remove(value); } }
		public static event EventHandler<ModZombieEventArgs> ZombieRemoved { add { EnsureBridges(); sZombieRemoved.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sZombieRemoved.Remove(value); } }
		public static event EventHandler<ModZombieEventArgs> ZombieUpdated { add { EnsureBridges(); sZombieUpdated.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sZombieUpdated.Remove(value); } }
		public static event EventHandler<ModProjectileEventArgs> ProjectileAdded { add { EnsureBridges(); sProjectileAdded.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sProjectileAdded.Remove(value); } }
		public static event EventHandler<ModProjectileEventArgs> ProjectileHit { add { EnsureBridges(); sProjectileHit.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sProjectileHit.Remove(value); } }
		public static event EventHandler<ModProjectileEventArgs> ProjectileRemoved { add { EnsureBridges(); sProjectileRemoved.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sProjectileRemoved.Remove(value); } }
		public static event EventHandler<ModProjectileEventArgs> ProjectileUpdated { add { EnsureBridges(); sProjectileUpdated.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sProjectileUpdated.Remove(value); } }
		public static event EventHandler<ModCoinEventArgs> CoinAdded { add { EnsureBridges(); sCoinAdded.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sCoinAdded.Remove(value); } }
		public static event EventHandler<ModCoinEventArgs> CoinCollected { add { EnsureBridges(); sCoinCollected.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sCoinCollected.Remove(value); } }
		public static event EventHandler<ModCoinEventArgs> CoinRemoved { add { EnsureBridges(); sCoinRemoved.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sCoinRemoved.Remove(value); } }
		public static event EventHandler<ModBoardEventArgs> LawnMowerTriggered { add { EnsureBridges(); sLawnMowerTriggered.Add(value, ModContext.ResolveSubscriberOwner()); } remove { sLawnMowerTriggered.Remove(value); } }

		// ================= 游戏侧 Raise 入口 =================
		internal static ModLevelFlowContext RaiseLevelStarted(Board theBoard)
		{
			if (theBoard == null) return null;
			ModLevelFlowContext c = NewContext(theBoard, ModLevelEventKind.LevelStarted);
			EnsureBridges();
			return Dispatch(c);
		}

		internal static ModLevelFlowContext RaiseLevelLoaded(Board theBoard)
		{
			if (theBoard == null) return null;
			ModLevelFlowContext c = NewContext(theBoard, ModLevelEventKind.LevelLoaded);
			EnsureBridges();
			return Dispatch(c);
		}

		internal static ModLevelFlowContext RaiseWaveStarted(Board theBoard, int theWave)
		{
			if (theBoard == null) return null;
			ModLevelFlowContext c = NewContext(theBoard, ModLevelEventKind.WaveStarted);
			c.Wave = theWave;
			EnsureBridges();
			return Dispatch(c);
		}

		internal static ModLevelFlowContext RaiseWaveCleared(Board theBoard, int theWave)
		{
			if (theBoard == null) return null;
			ModLevelFlowContext c = NewContext(theBoard, ModLevelEventKind.WaveCleared);
			c.Wave = theWave;
			EnsureBridges();
			return Dispatch(c);
		}

		internal static ModLevelFlowContext RaiseLevelWon(Board theBoard)
		{
			if (theBoard == null) return null;
			ModLevelRegistry.HandleLevelWon(theBoard);
			ModLevelFlowContext c = NewContext(theBoard, ModLevelEventKind.LevelWon);
			EnsureBridges();
			ModLevelFeatureApi.EndLevel(theBoard);
			return Dispatch(c);
		}

		internal static ModLevelFlowContext RaiseLevelLost(Board theBoard)
		{
			if (theBoard == null) return null;
			ModLevelFlowContext c = NewContext(theBoard, ModLevelEventKind.LevelLost);
			EnsureBridges();
			ModLevelFeatureApi.EndLevel(theBoard);
			return Dispatch(c);
		}

		internal static ModLevelFlowContext RaiseSunChanged(int theOldSun, int theNewSun)
		{
			Board b = ModDebugApi.CurrentBoard as Board;
			ModLevelFlowContext c = ObservedContext(b, ModLevelEventKind.SunChanged, out var snapshot);
			if (c == null) return null;
			c.IntA = theNewSun; c.IntB = theOldSun;
			return DispatchSnapshot(c, snapshot);
		}

		internal static ModLevelFlowContext RaisePlant(Board theBoard, Plant thePlant, ModLevelEventKind theKind, int theWeapon = -1, ProjectileType theProjectileType = ProjectileType.PROJECTILE_PEA)
		{
			ModLevelFlowContext c = ObservedContext(theBoard, theKind, out var snapshot);
			if (c == null) return null;
			c.Target = thePlant;
			if (theKind == ModLevelEventKind.PlantFired)
			{
				// IntA=种子类型（SeedType），IntB=武器（PlantWeapon），FloatA=子弹类型（ProjectileType 的整数值转 float）
				c.IntA = thePlant != null ? (int)thePlant.mSeedType : -1;
				c.IntB = theWeapon;
				c.FloatA = (int)theProjectileType;
				c.SecondaryTarget = thePlant;
			}
			else if (thePlant != null)
			{
				c.IntA = (int)thePlant.mSeedType;
				c.IntB = theKind == ModLevelEventKind.PlantProducedSun ? 0 : thePlant.mRow;
				c.Flags = (uint)thePlant.mPlantCol;
			}
			return DispatchSnapshot(c, snapshot);
		}

		internal static int RaisePlantProducedSun(Board theBoard, Plant thePlant)
		{
			ModLevelFlowContext c = RaisePlant(theBoard, thePlant, ModLevelEventKind.PlantProducedSun);
			return c != null ? Math.Max(0, c.IntB) : 0;
		}

		internal static ModLevelFlowContext RaisePlantFormChanged(Board theBoard, Plant thePlant, int theOldFormIndex, int theNewFormIndex, string theFormName, string theMechanic)
		{
			ModLevelFlowContext c = ObservedContext(theBoard, ModLevelEventKind.PlantFormChanged, out var snapshot);
			if (c == null) return null;
			c.Target = thePlant;
			c.IntA = thePlant != null ? (int)thePlant.mSeedType : -1;
			c.IntB = theOldFormIndex;
			c.Flags = (uint)theNewFormIndex;
			c.Text = theFormName;
			c.SecondaryTarget = theMechanic;
			return DispatchSnapshot(c, snapshot);
		}

		internal static ModLevelFlowContext RaiseZombie(Board theBoard, Zombie theZombie, ModLevelEventKind theKind)
		{
			ModLevelFlowContext c = ObservedContext(theBoard, theKind, out var snapshot);
			if (c == null) return null;
			c.Target = theZombie;
			if (theZombie != null) { c.IntA = (int)theZombie.mZombieType; c.IntB = theZombie.mRow; }
			return DispatchSnapshot(c, snapshot);
		}

		internal static ModLevelFlowContext RaiseZombieDamaged(Board theBoard, Zombie theZombie, int theDamage, uint theDamageFlags)
		{
			ModLevelFlowContext c = ObservedContext(theBoard, ModLevelEventKind.ZombieDamaged, out var snapshot);
			if (c == null) return null;
			c.Target = theZombie; c.IntA = theDamage; c.Flags = theDamageFlags;
			if (theZombie != null) { c.IntB = (int)theZombie.mZombieType; c.FloatA = theZombie.mRow; }
			return DispatchSnapshot(c, snapshot);
		}

		internal static ModLevelFlowContext RaiseProjectile(Board theBoard, Projectile theProjectile, Zombie theTargetZombie, ModLevelEventKind theKind)
		{
			ModLevelFlowContext c = ObservedContext(theBoard, theKind, out var snapshot);
			if (c == null) return null;
			c.Target = theProjectile;
			c.SecondaryTarget = theTargetZombie;
			if (theProjectile != null)
			{
				c.IntA = (int)theProjectile.mProjectileType;
				c.IntB = theProjectile.mRow;
				c.Flags = ModProjectileSlopeRules.IsZombieProjectile(theProjectile.mProjectileType) ? 1u : 0u;
			}
			return DispatchSnapshot(c, snapshot);
		}

		internal static ModLevelFlowContext RaiseCoin(Board theBoard, Coin theCoin, ModLevelEventKind theKind)
		{
			ModLevelFlowContext c = ObservedContext(theBoard, theKind, out var snapshot);
			if (c == null) return null;
			c.Target = theCoin;
			if (theCoin != null) { c.IntA = (int)theCoin.mType; c.IntB = (int)theCoin.mCoinMotion; }
			return DispatchSnapshot(c, snapshot);
		}

		internal static ModLevelFlowContext RaiseLawnMowerTriggered(Board theBoard, int theRow)
		{
			ModLevelFlowContext c = ObservedContext(theBoard, ModLevelEventKind.LawnMowerTriggered, out var snapshot);
			if (c == null) return null;
			c.IntA = theRow;
			return DispatchSnapshot(c, snapshot);
		}

		/// <summary>测试/诊断用：直接派发任意局内事件（不会触发游戏副作用）。</summary>
		internal static ModLevelFlowContext RaiseTest(Board theBoard, ModLevelEventKind theKind)
		{
			ModLevelFlowContext c = NewContext(theBoard, theKind);
			EnsureBridges();
			return Dispatch(c);
		}
	}
}
