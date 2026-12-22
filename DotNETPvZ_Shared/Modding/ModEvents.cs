// ============================================================================
// PvZ.NET MOD 事件系统 —— 统一调用入口
//
// 设计目标：
//   1. 统一调用：MOD 开发者只订阅强类型事件，不需要关心游戏内部派发细节，
//      也不需要为"观察/响应"类需求写 Harmony 补丁；
//   2. 避免冲突：
//      - 多播语义：多个 MOD 订阅同一事件时全部按注册顺序调用，互不覆盖；
//      - 异常隔离：每个订阅者独立 try/catch，单个 MOD 抛异常只记录日志，
//        不影响其它订阅者，也不影响游戏主循环；
//      - 零开销：无订阅者时 Raise 仅一次判空，不分配委托；
//   3. 平台无关：纯 C# 多播委托，DX/GL/Android 三端共用同一份代码。
//
// 与 P0 Harmony 补丁系统的分工：
//   - 侵入式修改（改方法行为）→ Harmony prefix/postfix（见 Mods\README.md）；
//   - 观察与响应（计数、日志、UI 覆盖层、菜单项、数据驱动内容）→ 本事件总线。
//
// 实体引用在事件参数里以 object 暴露（游戏实体类型是 internal，MOD 侧请用反射
// 或既有的公开访问接口读取字段），事件参数里的 int 字段（类型枚举、行列等）
// 在派发时已拷贝快照，订阅者可以在回调里安全保存。
//
// 事件目录（完整事件与参数以本文件公开声明为准）：
//   —— 应用/输入/UI ——
//   UpdateFrame      每逻辑帧一次（逻辑帧计数）
//   KeyPressed       按键按下（KeyCode 的 int 值；订阅者置 Handled=true 可消费该按键）
//   SunChanged       阳光数量变化（AddSunMoney / 消耗阳光时触发）
//   UIDraw           每绘制帧一次（在 Widget 绘制之后、EndFrame 之前，可画覆盖层）
//   ModsLoaded       全部 MOD 加载完成后一次（携带已加载 MOD 清单）
//   ModUnloading     热重载/卸载时旧版本即将卸载（旧程序集仍可执行清理）
//   ModReloaded      热重载完成（成功或失败）
//   —— 关卡/波次 ——
//   LevelStarted     关卡开始（Board.StartLevel 入口）
//   LevelLoaded      读档完成
//   WaveStarted      一波僵尸开始生成（Board.SpawnZombieWave 入口）
//   LevelWon         关卡胜利（结算奖励时）
//   LevelLost        关卡失败（僵尸进屋 / ZombiesWon）
//   —— 植物 ——
//   PlantAdded       植物种下（Board.AddPlant 末尾）
//   PlantDied        植物死亡（Plant.Die 标记 mDead 后）
//   PlantRemoved     植物从棋盘移除（ProcessDeleteQueue，对象回收前）
//   PlantUpdated     植物每 tick 更新后（Board.UpdateGameObjects，仅未死亡植物）
//   PlantFormChanged 植物形态切换后
//   PlantProducedSun 植物产出阳光后（可改写数量）
//   —— 僵尸 ——
//   ZombieAdded      僵尸生成加入棋盘（Board.AddZombieInRow 末尾）
//   ZombieDamaged    僵尸受到伤害调用（Zombie.TakeDamage 结束时，携带请求伤害与标志）
//   ZombieDied       僵尸死亡（Zombie.DieNoLoot 标记 mDead 后）
//   ZombieRemoved    僵尸从棋盘移除（ProcessDeleteQueue，对象回收前）
//   ZombieUpdated    僵尸每 tick 更新后（Board.UpdateGameObjects，仅未死亡僵尸）
//   —— 子弹 ——
//   ProjectileAdded    子弹发射/加入棋盘（Board.AddProjectile 末尾）
//   ProjectileHit      子弹命中僵尸结算前（Projectile.DoImpact 末尾、Die 前）
//   ProjectileRemoved  子弹从棋盘移除（ProcessDeleteQueue，对象回收前）
//   ProjectileUpdated  子弹每 tick 更新后（Board.UpdateGameObjects，仅未死亡子弹）
//   —— 金币/阳光 ——
//   CoinAdded        金币/阳光加入棋盘（Board.AddCoin 末尾）
//   CoinRemoved      金币/阳光从棋盘移除（ProcessDeleteQueue）
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Lawn.Modding
{
	/// <summary>每逻辑帧更新参数。</summary>
	public class ModFrameEventArgs : EventArgs
	{
		public int FrameCount;
	}

	/// <summary>按键参数（KeyCode 的 int 值）。</summary>
	public class ModKeyEventArgs : EventArgs
	{
		public int KeyCode;
		/// <summary>订阅者置 true 表示消费该按键（游戏侧将不再派发给 Widget）。</summary>
		public bool Handled;
	}

	/// <summary>阳光变化参数。</summary>
	public class ModSunEventArgs : EventArgs
	{
		public int OldSun;
		public int NewSun;
	}

	/// <summary>绘制帧参数（覆盖层用）。</summary>
	public class ModDrawEventArgs : EventArgs
	{
		/// <summary>绘制上下文（Sexy.Graphics 实例；该类型 internal，MOD 侧请改用 ModDrawApi）。</summary>
		public object Graphics;
		public GameTime GameTime;
	}

	/// <summary>MOD 加载完成参数。</summary>
	public class ModsLoadedEventArgs : EventArgs
	{
		public IReadOnlyList<ModInfo> Mods;
	}

	/// <summary>MOD 生命周期（卸载/重载）事件参数。</summary>
	public class ModLifecycleEventArgs : EventArgs
	{
		public ModInfo Mod;
		/// <summary>仅 ModReloaded 有意义：重载是否成功。</summary>
		public bool Success;
		/// <summary>仅 ModReloaded 有意义：失败原因。</summary>
		public string Error;
	}

	/// <summary>棋盘级事件参数基类。Board 为 Lawn.Board 实例（internal 类型，以 object 暴露）。</summary>
	public class ModBoardEventArgs : EventArgs
	{
		public object Board;
		/// <summary>当前关卡编号（Lawn.Board.mLevel 的快照）。</summary>
		public int Level;
	}

	/// <summary>植物事件参数。</summary>
	public class ModPlantEventArgs : ModBoardEventArgs
	{
		/// <summary>Lawn.Plant 实例。</summary>
		public object Plant;
		/// <summary>Lawn.SeedType 的 int 值（Imiater 实际种子类型）。</summary>
		public int SeedType;
		public int Row;
		public int Col;
	}

	/// <summary>僵尸事件参数。</summary>
	public class ModZombieEventArgs : ModBoardEventArgs
	{
		/// <summary>Lawn.Zombie 实例。</summary>
		public object Zombie;
		/// <summary>Lawn.ZombieType 的 int 值。</summary>
		public int ZombieType;
		public int Row;
	}

	/// <summary>僵尸受伤事件参数。</summary>
	public class ModZombieDamagedEventArgs : ModZombieEventArgs
	{
		/// <summary>本次 TakeDamage 请求的伤害值。</summary>
		public int Damage;
		/// <summary>伤害标志位（Lawn.Zombie.TakeDamage 的 theDamageFlags）。</summary>
		public uint DamageFlags;
	}

	/// <summary>子弹事件参数。</summary>
	public class ModProjectileEventArgs : ModBoardEventArgs
	{
		/// <summary>Lawn.Projectile 实例。</summary>
		public object Projectile;
		/// <summary>Lawn.ProjectileType 的 int 值。</summary>
		public int ProjectileType;
		public int Row;
		/// <summary>命中事件里被命中的 Lawn.Zombie（可能为 null）。</summary>
		public object TargetZombie;
	}

	/// <summary>金币/阳光事件参数。</summary>
	public class ModCoinEventArgs : ModBoardEventArgs
	{
		/// <summary>Lawn.Coin 实例。</summary>
		public object Coin;
		/// <summary>Lawn.CoinType 的 int 值。</summary>
		public int CoinType;
		/// <summary>Lawn.CoinMotion 的 int 值。</summary>
		public int CoinMotion;
	}

	/// <summary>植物每次完成一轮阳光生产（原版向日葵/双胞向日葵/阳光菇等节拍）时触发；可设置 BonusSunDrops 追加额外阳光。</summary>
	public class ModPlantProducedSunEventArgs : ModPlantEventArgs
	{
		/// <summary>本次生产额外追加的可收集阳光数量（每项一枚 COIN_SUN，默认 0）。</summary>
		public int BonusSunDrops;
	}

	/// <summary>
	/// MOD 事件总线。游戏侧只调用 RaiseXxx；MOD 侧只 += 订阅。
	/// </summary>
	public static class ModEvents
	{
		// —— 应用/输入/UI ——
		/// <summary>每逻辑帧一次。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModFrameEventArgs>> sUpdateFrame = new ModOwnedEvent<EventHandler<ModFrameEventArgs>>();
		public static event EventHandler<ModFrameEventArgs> UpdateFrame
		{
			add { sUpdateFrame.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sUpdateFrame.Remove(value); }
		}

		/// <summary>按键按下（键派发给 Widget 之前通知；订阅者置 Handled=true 可消费该按键）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModKeyEventArgs>> sKeyPressed = new ModOwnedEvent<EventHandler<ModKeyEventArgs>>();
		public static event EventHandler<ModKeyEventArgs> KeyPressed
		{
			add { sKeyPressed.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sKeyPressed.Remove(value); }
		}

		/// <summary>阳光数量变化。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModSunEventArgs>> sSunChanged = new ModOwnedEvent<EventHandler<ModSunEventArgs>>();
		public static event EventHandler<ModSunEventArgs> SunChanged
		{
			add { sSunChanged.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sSunChanged.Remove(value); }
		}

		/// <summary>每绘制帧一次（Widget 绘制之后、EndFrame 之前；可在此绘制覆盖层）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModDrawEventArgs>> sUIDraw = new ModOwnedEvent<EventHandler<ModDrawEventArgs>>();
		public static event EventHandler<ModDrawEventArgs> UIDraw
		{
			add { sUIDraw.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sUIDraw.Remove(value); }
		}

		/// <summary>全部 MOD 加载/补丁应用完成后一次。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModsLoadedEventArgs>> sModsLoaded = new ModOwnedEvent<EventHandler<ModsLoadedEventArgs>>();
		public static event EventHandler<ModsLoadedEventArgs> ModsLoaded
		{
			add { sModsLoaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sModsLoaded.Remove(value); }
		}

		/// <summary>某个 MOD 即将被卸载（热重载/关闭），旧程序集仍可执行清理入口。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModLifecycleEventArgs>> sModUnloading = new ModOwnedEvent<EventHandler<ModLifecycleEventArgs>>();
		public static event EventHandler<ModLifecycleEventArgs> ModUnloading
		{
			add { sModUnloading.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sModUnloading.Remove(value); }
		}

		/// <summary>某个 MOD 热重载完成后（旧实例卸载 + 新版本加载/打补丁/入口调用）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModLifecycleEventArgs>> sModReloaded = new ModOwnedEvent<EventHandler<ModLifecycleEventArgs>>();
		public static event EventHandler<ModLifecycleEventArgs> ModReloaded
		{
			add { sModReloaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sModReloaded.Remove(value); }
		}

		// —— 关卡/波次 ——
		/// <summary>关卡开始（Board.StartLevel 入口）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelStarted = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		public static event EventHandler<ModBoardEventArgs> LevelStarted
		{
			add { sLevelStarted.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sLevelStarted.Remove(value); }
		}

		/// <summary>读档完成：Board.LoadFromFile 已还原实体、MOD 数据、系统内置 mMod* 字段并修复 nextId 后触发（不走 LevelStarted）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelLoaded = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		public static event EventHandler<ModBoardEventArgs> LevelLoaded
		{
			add { sLevelLoaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sLevelLoaded.Remove(value); }
		}

		/// <summary>一波僵尸开始生成（Wave 为 mCurrentWave 快照）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sWaveStarted = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		public static event EventHandler<ModBoardEventArgs> WaveStarted
		{
			add { sWaveStarted.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sWaveStarted.Remove(value); }
		}

		/// <summary>关卡胜利。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelWon = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		public static event EventHandler<ModBoardEventArgs> LevelWon
		{
			add { sLevelWon.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sLevelWon.Remove(value); }
		}

		/// <summary>关卡失败（僵尸进屋）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModBoardEventArgs>> sLevelLost = new ModOwnedEvent<EventHandler<ModBoardEventArgs>>();
		public static event EventHandler<ModBoardEventArgs> LevelLost
		{
			add { sLevelLost.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sLevelLost.Remove(value); }
		}

		// —— 植物 ——
		/// <summary>植物种下。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantAdded = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		public static event EventHandler<ModPlantEventArgs> PlantAdded
		{
			add { sPlantAdded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sPlantAdded.Remove(value); }
		}

		/// <summary>植物死亡（mDead 刚被置位）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantDied = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		public static event EventHandler<ModPlantEventArgs> PlantDied
		{
			add { sPlantDied.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sPlantDied.Remove(value); }
		}

		/// <summary>植物从棋盘移除（对象回收前）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantRemoved = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		public static event EventHandler<ModPlantEventArgs> PlantRemoved
		{
			add { sPlantRemoved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sPlantRemoved.Remove(value); }
		}

		/// <summary>植物每 tick 更新后。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModPlantEventArgs>> sPlantUpdated = new ModOwnedEvent<EventHandler<ModPlantEventArgs>>();
		public static event EventHandler<ModPlantEventArgs> PlantUpdated
		{
			add { sPlantUpdated.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sPlantUpdated.Remove(value); }
		}

		/// <summary>植物形态切换后（ModContentRegistry 驱动；携带旧/新形态序号与名称）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModPlantFormChangedEventArgs>> sPlantFormChanged = new ModOwnedEvent<EventHandler<ModPlantFormChangedEventArgs>>();
		public static event EventHandler<ModPlantFormChangedEventArgs> PlantFormChanged
		{
			add { sPlantFormChanged.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sPlantFormChanged.Remove(value); }
		}

		/// <summary>植物完成一轮阳光生产后；可设 BonusSunDrops 追加额外阳光（原版/自定义均生效）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModPlantProducedSunEventArgs>> sPlantProducedSun = new ModOwnedEvent<EventHandler<ModPlantProducedSunEventArgs>>();
		public static event EventHandler<ModPlantProducedSunEventArgs> PlantProducedSun
		{
			add { sPlantProducedSun.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sPlantProducedSun.Remove(value); }
		}

		// —— 僵尸 ——
		/// <summary>僵尸生成加入棋盘。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieAdded = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		public static event EventHandler<ModZombieEventArgs> ZombieAdded
		{
			add { sZombieAdded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sZombieAdded.Remove(value); }
		}

		/// <summary>僵尸受到伤害调用。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModZombieDamagedEventArgs>> sZombieDamaged = new ModOwnedEvent<EventHandler<ModZombieDamagedEventArgs>>();
		public static event EventHandler<ModZombieDamagedEventArgs> ZombieDamaged
		{
			add { sZombieDamaged.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sZombieDamaged.Remove(value); }
		}

		/// <summary>僵尸死亡（mDead 刚被置位）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieDied = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		public static event EventHandler<ModZombieEventArgs> ZombieDied
		{
			add { sZombieDied.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sZombieDied.Remove(value); }
		}

		/// <summary>僵尸从棋盘移除（对象回收前）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieRemoved = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		public static event EventHandler<ModZombieEventArgs> ZombieRemoved
		{
			add { sZombieRemoved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sZombieRemoved.Remove(value); }
		}

		/// <summary>僵尸每 tick 更新后。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModZombieEventArgs>> sZombieUpdated = new ModOwnedEvent<EventHandler<ModZombieEventArgs>>();
		public static event EventHandler<ModZombieEventArgs> ZombieUpdated
		{
			add { sZombieUpdated.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sZombieUpdated.Remove(value); }
		}

		// —— 子弹 ——
		/// <summary>子弹发射/加入棋盘。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileAdded = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		public static event EventHandler<ModProjectileEventArgs> ProjectileAdded
		{
			add { sProjectileAdded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProjectileAdded.Remove(value); }
		}

		/// <summary>子弹命中僵尸（伤害结算后、Die 前；TargetZombie 可能为 null）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileHit = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		public static event EventHandler<ModProjectileEventArgs> ProjectileHit
		{
			add { sProjectileHit.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProjectileHit.Remove(value); }
		}

		/// <summary>子弹从棋盘移除（对象回收前）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileRemoved = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		public static event EventHandler<ModProjectileEventArgs> ProjectileRemoved
		{
			add { sProjectileRemoved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProjectileRemoved.Remove(value); }
		}

		/// <summary>子弹每 tick 更新后。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModProjectileEventArgs>> sProjectileUpdated = new ModOwnedEvent<EventHandler<ModProjectileEventArgs>>();
		public static event EventHandler<ModProjectileEventArgs> ProjectileUpdated
		{
			add { sProjectileUpdated.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProjectileUpdated.Remove(value); }
		}

		// —— 金币/阳光 ——
		/// <summary>金币/阳光加入棋盘。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModCoinEventArgs>> sCoinAdded = new ModOwnedEvent<EventHandler<ModCoinEventArgs>>();
		public static event EventHandler<ModCoinEventArgs> CoinAdded
		{
			add { sCoinAdded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sCoinAdded.Remove(value); }
		}

		/// <summary>金币/阳光从棋盘移除。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModCoinEventArgs>> sCoinRemoved = new ModOwnedEvent<EventHandler<ModCoinEventArgs>>();
		public static event EventHandler<ModCoinEventArgs> CoinRemoved
		{
			add { sCoinRemoved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sCoinRemoved.Remove(value); }
		}

		/// <summary>累计被隔离的订阅者异常数（调试用）。</summary>
		public static int IsolatedExceptionCount;

		/// <summary>是否有任意订阅者（可选的廉价前置判断）。</summary>
		public static bool HasSubscribers
		{
			get
			{
				return sUpdateFrame.Count > 0 || sKeyPressed.Count > 0 || sSunChanged.Count > 0 || sUIDraw.Count > 0 || sModsLoaded.Count > 0
					|| sModUnloading.Count > 0 || sModReloaded.Count > 0
					|| sLevelStarted.Count > 0 || sLevelLoaded.Count > 0 || sWaveStarted.Count > 0 || sLevelWon.Count > 0 || sLevelLost.Count > 0
					|| sPlantAdded.Count > 0 || sPlantDied.Count > 0 || sPlantRemoved.Count > 0 || sPlantUpdated.Count > 0 || sPlantFormChanged.Count > 0 || sPlantProducedSun.Count > 0
					|| sZombieAdded.Count > 0 || sZombieDamaged.Count > 0 || sZombieDied.Count > 0 || sZombieRemoved.Count > 0 || sZombieUpdated.Count > 0
					|| sProjectileAdded.Count > 0 || sProjectileHit.Count > 0 || sProjectileRemoved.Count > 0 || sProjectileUpdated.Count > 0
					|| sCoinAdded.Count > 0 || sCoinRemoved.Count > 0;
			}
		}

		public static void RaiseUpdateFrame(int theFrameCount)
		{
			KeyValuePair<Delegate, string>[] handler = sUpdateFrame.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, new ModFrameEventArgs { FrameCount = theFrameCount });
		}

		/// <summary>派发按键事件；返回 true 表示已被 MOD UI 或订阅者消费（订阅者置 Handled=true 后游戏不再派发给 Widget）。</summary>
		public static bool RaiseKeyPressed(int theKeyCode)
		{
			if (ModUIApi.HandleKey(theKeyCode)) return true;
			KeyValuePair<Delegate, string>[] handler = sKeyPressed.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return false;
			}
			ModKeyEventArgs args = new ModKeyEventArgs { KeyCode = theKeyCode };
			SafeInvoke(handler, args);
			return args.Handled;
		}

		public static void RaiseSunChanged(int theOldSun, int theNewSun)
		{
			KeyValuePair<Delegate, string>[] handler = sSunChanged.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, new ModSunEventArgs { OldSun = theOldSun, NewSun = theNewSun });
		}

		public static void RaiseUIDraw(object theGraphics, GameTime theGameTime)
		{
			// Keep MOD audio fades and finished-voice cleanup running even when the MOD
			// subscribes to no draw event. Isolated from the draw pass.
			try
			{
				float audioDt = theGameTime != null ? (float)theGameTime.ElapsedGameTime.TotalSeconds : 0f;
				ModAudioApi.Tick(audioDt);
			}
			catch { }
			// Commands are collected for the whole UI draw pass and submitted in grouped
			// SpriteBatch runs. Facade state (clip / additive / transform) is per-frame.
			ModRendering.BeginFrame();
			try
			{
				float dt = theGameTime != null ? (float)theGameTime.ElapsedGameTime.TotalSeconds : 0f;
				ModEffects.Advance(dt);
				ModEffects.DrawAll();
				KeyValuePair<Delegate, string>[] handler = sUIDraw.SnapshotOwnedDelegates();
				if (handler.Length > 0)
				{
					SafeInvoke(handler, new ModDrawEventArgs { Graphics = theGraphics, GameTime = theGameTime });
				}
				ModUIApi.DrawAll(theGraphics);
			}
			finally
			{
				// Also covers a callback throwing out of SafeInvoke: queued commands are
				// flushed and native state is restored before vanilla drawing continues.
				ModRendering.EndFrame();
			}
		}
		public static void RaiseModsLoaded(IReadOnlyList<ModInfo> theMods)
		{
			KeyValuePair<Delegate, string>[] handler = sModsLoaded.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, new ModsLoadedEventArgs { Mods = theMods });
		}

		internal static void RaiseModUnloading(ModInfo theMod)
		{
			KeyValuePair<Delegate, string>[] handler = sModUnloading.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, new ModLifecycleEventArgs { Mod = theMod });
		}

		internal static void RaiseModReloaded(ModInfo theMod, bool theSuccess, string theError)
		{
			KeyValuePair<Delegate, string>[] handler = sModReloaded.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, new ModLifecycleEventArgs { Mod = theMod, Success = theSuccess, Error = theError });
		}

		/// <summary>
		/// 热重载清理：移除某个程序集（旧 MOD 版本）订阅的全部事件处理器，
		/// 防止旧程序集因委托引用无法回收或继续响应游戏事件。
		/// </summary>
		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null) return;
			sUpdateFrame.RemoveByAssembly(theAssembly);
			sKeyPressed.RemoveByAssembly(theAssembly);
			sSunChanged.RemoveByAssembly(theAssembly);
			sUIDraw.RemoveByAssembly(theAssembly);
			sModsLoaded.RemoveByAssembly(theAssembly);
			sModUnloading.RemoveByAssembly(theAssembly);
			sModReloaded.RemoveByAssembly(theAssembly);
			sLevelStarted.RemoveByAssembly(theAssembly);
			sLevelLoaded.RemoveByAssembly(theAssembly);
			sWaveStarted.RemoveByAssembly(theAssembly);
			sLevelWon.RemoveByAssembly(theAssembly);
			sLevelLost.RemoveByAssembly(theAssembly);
			sPlantAdded.RemoveByAssembly(theAssembly);
			sPlantDied.RemoveByAssembly(theAssembly);
			sPlantRemoved.RemoveByAssembly(theAssembly);
			sPlantUpdated.RemoveByAssembly(theAssembly);
			sPlantFormChanged.RemoveByAssembly(theAssembly);
			sPlantProducedSun.RemoveByAssembly(theAssembly);
			sZombieAdded.RemoveByAssembly(theAssembly);
			sZombieDamaged.RemoveByAssembly(theAssembly);
			sZombieDied.RemoveByAssembly(theAssembly);
			sZombieRemoved.RemoveByAssembly(theAssembly);
			sZombieUpdated.RemoveByAssembly(theAssembly);
			sProjectileAdded.RemoveByAssembly(theAssembly);
			sProjectileHit.RemoveByAssembly(theAssembly);
			sProjectileRemoved.RemoveByAssembly(theAssembly);
			sProjectileUpdated.RemoveByAssembly(theAssembly);
			sCoinAdded.RemoveByAssembly(theAssembly);
			sCoinRemoved.RemoveByAssembly(theAssembly);
		}

		/// <summary>按 Owner（含随包辅助 DLL/共享工具包回调的真实归属）自动退订全部事件。</summary>
		internal static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int removed = 0;
			removed += sUpdateFrame.RemoveByOwner(theOwnerId);
			removed += sKeyPressed.RemoveByOwner(theOwnerId);
			removed += sSunChanged.RemoveByOwner(theOwnerId);
			removed += sUIDraw.RemoveByOwner(theOwnerId);
			removed += sModsLoaded.RemoveByOwner(theOwnerId);
			removed += sModUnloading.RemoveByOwner(theOwnerId);
			removed += sModReloaded.RemoveByOwner(theOwnerId);
			removed += sLevelStarted.RemoveByOwner(theOwnerId);
			removed += sLevelLoaded.RemoveByOwner(theOwnerId);
			removed += sWaveStarted.RemoveByOwner(theOwnerId);
			removed += sLevelWon.RemoveByOwner(theOwnerId);
			removed += sLevelLost.RemoveByOwner(theOwnerId);
			removed += sPlantAdded.RemoveByOwner(theOwnerId);
			removed += sPlantDied.RemoveByOwner(theOwnerId);
			removed += sPlantRemoved.RemoveByOwner(theOwnerId);
			removed += sPlantUpdated.RemoveByOwner(theOwnerId);
			removed += sPlantFormChanged.RemoveByOwner(theOwnerId);
			removed += sPlantProducedSun.RemoveByOwner(theOwnerId);
			removed += sZombieAdded.RemoveByOwner(theOwnerId);
			removed += sZombieDamaged.RemoveByOwner(theOwnerId);
			removed += sZombieDied.RemoveByOwner(theOwnerId);
			removed += sZombieRemoved.RemoveByOwner(theOwnerId);
			removed += sZombieUpdated.RemoveByOwner(theOwnerId);
			removed += sProjectileAdded.RemoveByOwner(theOwnerId);
			removed += sProjectileHit.RemoveByOwner(theOwnerId);
			removed += sProjectileRemoved.RemoveByOwner(theOwnerId);
			removed += sProjectileUpdated.RemoveByOwner(theOwnerId);
			removed += sCoinAdded.RemoveByOwner(theOwnerId);
			removed += sCoinRemoved.RemoveByOwner(theOwnerId);
			return removed;
		}

		// ================= 关卡/波次 =================

		internal static void RaiseLevelStarted(Lawn.Board theBoard)
		{
			KeyValuePair<Delegate, string>[] handler = sLevelStarted.SnapshotOwnedDelegates();
			if (handler.Length == 0 || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
		}

		/// <summary>读档数据还原完成后触发，供 MOD 重新初始化派生状态/清瞬态数据/重解析配置。</summary>
		internal static void RaiseLevelLoaded(Lawn.Board theBoard)
		{
			KeyValuePair<Delegate, string>[] handler = sLevelLoaded.SnapshotOwnedDelegates();
			if (handler.Length == 0 || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
		}

		internal static void RaiseWaveStarted(Lawn.Board theBoard, int theWave)
		{
			KeyValuePair<Delegate, string>[] handler = sWaveStarted.SnapshotOwnedDelegates();
			if (handler.Length == 0 || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, new ModBoardEventArgs { Board = theBoard, Level = theWave });
		}

		internal static void RaiseLevelWon(Lawn.Board theBoard)
		{
			Lawn.Modding.ModLevelRegistry.HandleLevelWon(theBoard);
			KeyValuePair<Delegate, string>[] handler = sLevelWon.SnapshotOwnedDelegates();
			if (handler.Length == 0 || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
		}

		internal static void RaiseLevelLost(Lawn.Board theBoard)
		{
			KeyValuePair<Delegate, string>[] handler = sLevelLost.SnapshotOwnedDelegates();
			if (handler.Length == 0 || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
		}

		// ================= 植物 =================

		private static ModPlantEventArgs NewPlantArgs(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			// 先读快照再派发：订阅者可能提前修改/回收对象。
			ModPlantEventArgs args = new ModPlantEventArgs();
			args.Board = theBoard;
			args.Plant = thePlant;
			if (theBoard != null)
			{
				args.Level = theBoard.mLevel;
			}
			if (thePlant != null)
			{
				args.SeedType = (int)thePlant.mSeedType;
				args.Row = thePlant.mRow;
				args.Col = thePlant.mPlantCol;
			}
			return args;
		}

		internal static void RaisePlantAdded(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			KeyValuePair<Delegate, string>[] handler = sPlantAdded.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewPlantArgs(theBoard, thePlant));
		}

		internal static void RaisePlantDied(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			KeyValuePair<Delegate, string>[] handler = sPlantDied.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewPlantArgs(theBoard, thePlant));
		}

		internal static void RaisePlantRemoved(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			KeyValuePair<Delegate, string>[] handler = sPlantRemoved.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewPlantArgs(theBoard, thePlant));
		}

		internal static void RaisePlantUpdated(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			KeyValuePair<Delegate, string>[] handler = sPlantUpdated.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewPlantArgs(theBoard, thePlant));
		}

		/// <summary>派发一轮阳光生产完成事件，返回所有订阅者累计请求的额外阳光枚数。</summary>
		internal static int RaisePlantProducedSun(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			KeyValuePair<Delegate, string>[] handler = sPlantProducedSun.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return 0;
			}
			ModPlantProducedSunEventArgs args = new ModPlantProducedSunEventArgs();
			ModPlantEventArgs baseArgs = NewPlantArgs(theBoard, thePlant);
			args.Board = baseArgs.Board; args.Plant = baseArgs.Plant; args.Level = baseArgs.Level; args.SeedType = baseArgs.SeedType; args.Row = baseArgs.Row; args.Col = baseArgs.Col;
			SafeInvoke(handler, args);
			return Math.Max(0, args.BonusSunDrops);
		}

		internal static void RaisePlantFormChanged(Lawn.Board theBoard, Lawn.Plant thePlant, int theOldFormIndex, int theNewFormIndex, string theFormName, string theMechanic)
		{
			KeyValuePair<Delegate, string>[] handler = sPlantFormChanged.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			ModPlantFormChangedEventArgs args = new ModPlantFormChangedEventArgs();
			args.Plant = thePlant;
			args.SeedType = thePlant != null ? (int)thePlant.mSeedType : -1;
			args.OldFormIndex = theOldFormIndex;
			args.NewFormIndex = theNewFormIndex;
			args.FormName = theFormName;
			args.Mechanic = theMechanic;
			SafeInvoke(handler, args);
		}

		// ================= 僵尸 =================

		private static ModZombieEventArgs NewZombieArgs(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			ModZombieEventArgs args = new ModZombieEventArgs();
			args.Board = theBoard;
			args.Zombie = theZombie;
			if (theBoard != null)
			{
				args.Level = theBoard.mLevel;
			}
			if (theZombie != null)
			{
				args.ZombieType = (int)theZombie.mZombieType;
				args.Row = theZombie.mRow;
			}
			return args;
		}

		internal static void RaiseZombieAdded(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			KeyValuePair<Delegate, string>[] handler = sZombieAdded.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewZombieArgs(theBoard, theZombie));
		}

		internal static void RaiseZombieDamaged(Lawn.Board theBoard, Lawn.Zombie theZombie, int theDamage, uint theDamageFlags)
		{
			KeyValuePair<Delegate, string>[] handler = sZombieDamaged.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			ModZombieDamagedEventArgs args = new ModZombieDamagedEventArgs();
			args.Board = theBoard;
			args.Zombie = theZombie;
			if (theBoard != null)
			{
				args.Level = theBoard.mLevel;
			}
			if (theZombie != null)
			{
				args.ZombieType = (int)theZombie.mZombieType;
				args.Row = theZombie.mRow;
			}
			args.Damage = theDamage;
			args.DamageFlags = theDamageFlags;
			SafeInvoke(handler, args);
		}

		internal static void RaiseZombieDied(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			KeyValuePair<Delegate, string>[] handler = sZombieDied.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewZombieArgs(theBoard, theZombie));
		}

		internal static void RaiseZombieRemoved(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			KeyValuePair<Delegate, string>[] handler = sZombieRemoved.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewZombieArgs(theBoard, theZombie));
		}

		internal static void RaiseZombieUpdated(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			KeyValuePair<Delegate, string>[] handler = sZombieUpdated.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewZombieArgs(theBoard, theZombie));
		}

		// ================= 子弹 =================

		private static ModProjectileEventArgs NewProjectileArgs(Lawn.Board theBoard, Lawn.Projectile theProjectile, Lawn.Zombie theTargetZombie)
		{
			ModProjectileEventArgs args = new ModProjectileEventArgs();
			args.Board = theBoard;
			args.Projectile = theProjectile;
			args.TargetZombie = theTargetZombie;
			if (theBoard != null)
			{
				args.Level = theBoard.mLevel;
			}
			if (theProjectile != null)
			{
				args.ProjectileType = (int)theProjectile.mProjectileType;
				args.Row = theProjectile.mRow;
			}
			return args;
		}

		internal static void RaiseProjectileAdded(Lawn.Board theBoard, Lawn.Projectile theProjectile)
		{
			KeyValuePair<Delegate, string>[] handler = sProjectileAdded.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewProjectileArgs(theBoard, theProjectile, null));
		}

		internal static void RaiseProjectileHit(Lawn.Board theBoard, Lawn.Projectile theProjectile, Lawn.Zombie theTargetZombie)
		{
			KeyValuePair<Delegate, string>[] handler = sProjectileHit.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewProjectileArgs(theBoard, theProjectile, theTargetZombie));
		}

		internal static void RaiseProjectileRemoved(Lawn.Board theBoard, Lawn.Projectile theProjectile)
		{
			KeyValuePair<Delegate, string>[] handler = sProjectileRemoved.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewProjectileArgs(theBoard, theProjectile, null));
		}

		internal static void RaiseProjectileUpdated(Lawn.Board theBoard, Lawn.Projectile theProjectile)
		{
			KeyValuePair<Delegate, string>[] handler = sProjectileUpdated.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewProjectileArgs(theBoard, theProjectile, null));
		}

		// ================= 金币/阳光 =================

		private static ModCoinEventArgs NewCoinArgs(Lawn.Board theBoard, Lawn.Coin theCoin)
		{
			ModCoinEventArgs args = new ModCoinEventArgs();
			args.Board = theBoard;
			args.Coin = theCoin;
			if (theBoard != null)
			{
				args.Level = theBoard.mLevel;
			}
			if (theCoin != null)
			{
				args.CoinType = (int)theCoin.mType;
				args.CoinMotion = (int)theCoin.mCoinMotion;
			}
			return args;
		}

		internal static void RaiseCoinAdded(Lawn.Board theBoard, Lawn.Coin theCoin)
		{
			KeyValuePair<Delegate, string>[] handler = sCoinAdded.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewCoinArgs(theBoard, theCoin));
		}

		internal static void RaiseCoinRemoved(Lawn.Board theBoard, Lawn.Coin theCoin)
		{
			KeyValuePair<Delegate, string>[] handler = sCoinRemoved.SnapshotOwnedDelegates();
			if (handler.Length == 0)
			{
				return;
			}
			SafeInvoke(handler, NewCoinArgs(theBoard, theCoin));
		}

		/// <summary>
		/// 逐个订阅者调用并隔离异常：任何订阅者抛异常都不影响其余订阅者与游戏主循环。
		/// </summary>
		private static void SafeInvoke<TEventArgs>(KeyValuePair<Delegate, string>[] theHandlers, TEventArgs theArgs) where TEventArgs : EventArgs
		{
			for (int i = 0; i < theHandlers.Length; i++)
			{
				Delegate item = theHandlers[i].Key;
				if (item == null) continue;
				try
				{
					string owner = theHandlers[i].Value;
					if (string.IsNullOrEmpty(owner) || string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						try
						{
							Type declaring = item.Method != null ? item.Method.DeclaringType : null;
							if (declaring != null)
							{
								foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates())
									if (st != null && st.Assembly == declaring.Assembly && st.Info != null) { owner = st.Info.Id; break; }
							}
						}
						catch { }
					}
					if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						using (ModContext.Activate(new ModOwner(owner, owner, null)))
							((EventHandler<TEventArgs>)item)(null, theArgs);
					}
					else ((EventHandler<TEventArgs>)item)(null, theArgs);
				}
				catch (Exception ex)
				{
					IsolatedExceptionCount++;
					System.Diagnostics.Debug.WriteLine("[ModEvents] subscriber exception isolated: " + ex);
					TryLogIsolated(ex);
				}
			}
		}

		private static readonly object sLogLock = new object();

		private static void TryLogIsolated(Exception theException)
		{
			// 复用统一诊断的有界/去重/每类别96条上限；高频每帧抛错回调不再无界同步写盘。
			if (theException == null) return;
			ModDiagnostics.Log("ModEvents.Isolated", theException.GetType().Name + ": " + theException.Message);
		}
	}
}
