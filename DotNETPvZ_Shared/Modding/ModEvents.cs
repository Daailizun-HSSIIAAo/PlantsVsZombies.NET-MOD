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
// 事件目录（v2）：
//   —— 应用/输入/UI ——
//   UpdateFrame      每逻辑帧一次（逻辑帧计数）
//   KeyPressed       按键按下（KeyCode 的 int 值，键派发前通知，仅观察不消费）
//   SunChanged       阳光数量变化（AddSunMoney / 消耗阳光时触发）
//   UIDraw           每绘制帧一次（在 Widget 绘制之后、EndFrame 之前，可画覆盖层）
//   ModsLoaded       全部 MOD 加载完成后一次（携带已加载 MOD 清单）
//   —— 关卡/波次 ——
//   LevelStarted     关卡开始（Board.StartLevel 入口）
//   WaveStarted      一波僵尸开始生成（Board.SpawnZombieWave 入口）
//   LevelWon         关卡胜利（结算奖励时）
//   LevelLost        关卡失败（僵尸进屋 / ZombiesWon）
//   —— 植物 ——
//   PlantAdded       植物种下（Board.AddPlant 末尾）
//   PlantDied        植物死亡（Plant.Die 标记 mDead 后）
//   PlantRemoved     植物从棋盘移除（ProcessDeleteQueue，对象回收前）
//   PlantUpdated     植物每 tick 更新后（Board.UpdateGameObjects，仅未死亡植物）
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
		public static event EventHandler<ModFrameEventArgs> UpdateFrame;

		/// <summary>按键按下（键派发给 Widget 之前通知；仅观察，不消费按键）。</summary>
		public static event EventHandler<ModKeyEventArgs> KeyPressed;

		/// <summary>阳光数量变化。</summary>
		public static event EventHandler<ModSunEventArgs> SunChanged;

		/// <summary>每绘制帧一次（Widget 绘制之后、EndFrame 之前；可在此绘制覆盖层）。</summary>
		public static event EventHandler<ModDrawEventArgs> UIDraw;

		/// <summary>全部 MOD 加载/补丁应用完成后一次。</summary>
		public static event EventHandler<ModsLoadedEventArgs> ModsLoaded;

		/// <summary>某个 MOD 即将被卸载（热重载/关闭），旧程序集仍可执行清理入口。</summary>
		public static event EventHandler<ModLifecycleEventArgs> ModUnloading;

		/// <summary>某个 MOD 热重载完成后（旧实例卸载 + 新版本加载/打补丁/入口调用）。</summary>
		public static event EventHandler<ModLifecycleEventArgs> ModReloaded;

		// —— 关卡/波次 ——
		/// <summary>关卡开始（Board.StartLevel 入口）。</summary>
		public static event EventHandler<ModBoardEventArgs> LevelStarted;

		/// <summary>读档完成：Board.LoadFromFile 已还原实体、MOD 数据、系统内置 mMod* 字段并修复 nextId 后触发（不走 LevelStarted）。</summary>
		public static event EventHandler<ModBoardEventArgs> LevelLoaded;

		/// <summary>一波僵尸开始生成（Wave 为 mCurrentWave 快照）。</summary>
		public static event EventHandler<ModBoardEventArgs> WaveStarted;

		/// <summary>关卡胜利。</summary>
		public static event EventHandler<ModBoardEventArgs> LevelWon;

		/// <summary>关卡失败（僵尸进屋）。</summary>
		public static event EventHandler<ModBoardEventArgs> LevelLost;

		// —— 植物 ——
		/// <summary>植物种下。</summary>
		public static event EventHandler<ModPlantEventArgs> PlantAdded;

		/// <summary>植物死亡（mDead 刚被置位）。</summary>
		public static event EventHandler<ModPlantEventArgs> PlantDied;

		/// <summary>植物从棋盘移除（对象回收前）。</summary>
		public static event EventHandler<ModPlantEventArgs> PlantRemoved;

		/// <summary>植物每 tick 更新后。</summary>
		public static event EventHandler<ModPlantEventArgs> PlantUpdated;

		/// <summary>植物形态切换后（ModContentRegistry 驱动；携带旧/新形态序号与名称）。</summary>
		public static event EventHandler<ModPlantFormChangedEventArgs> PlantFormChanged;

		/// <summary>植物完成一轮阳光生产后；可设 BonusSunDrops 追加额外阳光（原版/自定义均生效）。</summary>
		public static event EventHandler<ModPlantProducedSunEventArgs> PlantProducedSun;

		// —— 僵尸 ——
		/// <summary>僵尸生成加入棋盘。</summary>
		public static event EventHandler<ModZombieEventArgs> ZombieAdded;

		/// <summary>僵尸受到伤害调用。</summary>
		public static event EventHandler<ModZombieDamagedEventArgs> ZombieDamaged;

		/// <summary>僵尸死亡（mDead 刚被置位）。</summary>
		public static event EventHandler<ModZombieEventArgs> ZombieDied;

		/// <summary>僵尸从棋盘移除（对象回收前）。</summary>
		public static event EventHandler<ModZombieEventArgs> ZombieRemoved;

		/// <summary>僵尸每 tick 更新后。</summary>
		public static event EventHandler<ModZombieEventArgs> ZombieUpdated;

		// —— 子弹 ——
		/// <summary>子弹发射/加入棋盘。</summary>
		public static event EventHandler<ModProjectileEventArgs> ProjectileAdded;

		/// <summary>子弹命中僵尸（伤害结算后、Die 前；TargetZombie 可能为 null）。</summary>
		public static event EventHandler<ModProjectileEventArgs> ProjectileHit;

		/// <summary>子弹从棋盘移除（对象回收前）。</summary>
		public static event EventHandler<ModProjectileEventArgs> ProjectileRemoved;

		/// <summary>子弹每 tick 更新后。</summary>
		public static event EventHandler<ModProjectileEventArgs> ProjectileUpdated;

		// —— 金币/阳光 ——
		/// <summary>金币/阳光加入棋盘。</summary>
		public static event EventHandler<ModCoinEventArgs> CoinAdded;

		/// <summary>金币/阳光从棋盘移除。</summary>
		public static event EventHandler<ModCoinEventArgs> CoinRemoved;

		/// <summary>累计被隔离的订阅者异常数（调试用）。</summary>
		public static int IsolatedExceptionCount;

		/// <summary>是否有任意订阅者（可选的廉价前置判断）。</summary>
		public static bool HasSubscribers
		{
			get
			{
				return UpdateFrame != null || KeyPressed != null || SunChanged != null || UIDraw != null || ModsLoaded != null
					|| ModUnloading != null || ModReloaded != null
					|| LevelStarted != null || LevelLoaded != null || WaveStarted != null || LevelWon != null || LevelLost != null
					|| PlantAdded != null || PlantDied != null || PlantRemoved != null || PlantUpdated != null || PlantFormChanged != null || PlantProducedSun != null
					|| ZombieAdded != null || ZombieDamaged != null || ZombieDied != null || ZombieRemoved != null || ZombieUpdated != null
					|| ProjectileAdded != null || ProjectileHit != null || ProjectileRemoved != null || ProjectileUpdated != null
					|| CoinAdded != null || CoinRemoved != null;
			}
		}

		public static void RaiseUpdateFrame(int theFrameCount)
		{
			EventHandler<ModFrameEventArgs> handler = UpdateFrame;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModFrameEventArgs { FrameCount = theFrameCount });
		}

		/// <summary>派发按键事件；返回是否有订阅者消费了该按键（仅观察，不消费）。</summary>
		public static bool RaiseKeyPressed(int theKeyCode)
		{
			if (ModUIApi.HandleKey(theKeyCode)) return true;
			EventHandler<ModKeyEventArgs> handler = KeyPressed;
			if (handler == null)
			{
				return false;
			}
			ModKeyEventArgs args = new ModKeyEventArgs { KeyCode = theKeyCode };
			SafeInvoke(handler, null, args);
			return args.Handled;
		}

		public static void RaiseSunChanged(int theOldSun, int theNewSun)
		{
			EventHandler<ModSunEventArgs> handler = SunChanged;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModSunEventArgs { OldSun = theOldSun, NewSun = theNewSun });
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
			// Facade state (clip / additive / transform stack) is strictly per-frame.
			ModRendering.ResetFrame();
			try
			{
				float dt = theGameTime != null ? (float)theGameTime.ElapsedGameTime.TotalSeconds : 0f;
				ModEffects.Advance(dt);
				ModEffects.DrawAll();
				EventHandler<ModDrawEventArgs> handler = UIDraw;
				if (handler != null)
				{
					SafeInvoke(handler, null, new ModDrawEventArgs { Graphics = theGraphics, GameTime = theGameTime });
				}
				ModUIApi.DrawAll(theGraphics);
			}
			finally
			{
				// Also covers a callback throwing out of SafeInvoke: no leak into vanilla drawing.
				ModRendering.ResetFrame();
			}
		}

		public static void RaiseModsLoaded(IReadOnlyList<ModInfo> theMods)
		{
			EventHandler<ModsLoadedEventArgs> handler = ModsLoaded;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModsLoadedEventArgs { Mods = theMods });
		}

		internal static void RaiseModUnloading(ModInfo theMod)
		{
			EventHandler<ModLifecycleEventArgs> handler = ModUnloading;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModLifecycleEventArgs { Mod = theMod });
		}

		internal static void RaiseModReloaded(ModInfo theMod, bool theSuccess, string theError)
		{
			EventHandler<ModLifecycleEventArgs> handler = ModReloaded;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModLifecycleEventArgs { Mod = theMod, Success = theSuccess, Error = theError });
		}

		/// <summary>
		/// 热重载清理：移除某个程序集（旧 MOD 版本）订阅的全部事件处理器，
		/// 防止旧程序集因委托引用无法回收或继续响应游戏事件。
		/// </summary>
		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null)
			{
				return;
			}
			UpdateFrame = WithoutAssembly(UpdateFrame, theAssembly);
			KeyPressed = WithoutAssembly(KeyPressed, theAssembly);
			SunChanged = WithoutAssembly(SunChanged, theAssembly);
			UIDraw = WithoutAssembly(UIDraw, theAssembly);
			ModsLoaded = WithoutAssembly(ModsLoaded, theAssembly);
			ModUnloading = WithoutAssembly(ModUnloading, theAssembly);
			ModReloaded = WithoutAssembly(ModReloaded, theAssembly);
			LevelStarted = WithoutAssembly(LevelStarted, theAssembly);
			LevelLoaded = WithoutAssembly(LevelLoaded, theAssembly);
			WaveStarted = WithoutAssembly(WaveStarted, theAssembly);
			LevelWon = WithoutAssembly(LevelWon, theAssembly);
			LevelLost = WithoutAssembly(LevelLost, theAssembly);
			PlantAdded = WithoutAssembly(PlantAdded, theAssembly);
			PlantDied = WithoutAssembly(PlantDied, theAssembly);
			PlantRemoved = WithoutAssembly(PlantRemoved, theAssembly);
			PlantUpdated = WithoutAssembly(PlantUpdated, theAssembly);
			PlantFormChanged = WithoutAssembly(PlantFormChanged, theAssembly);
			PlantProducedSun = WithoutAssembly(PlantProducedSun, theAssembly);
			ZombieAdded = WithoutAssembly(ZombieAdded, theAssembly);
			ZombieDamaged = WithoutAssembly(ZombieDamaged, theAssembly);
			ZombieDied = WithoutAssembly(ZombieDied, theAssembly);
			ZombieRemoved = WithoutAssembly(ZombieRemoved, theAssembly);
			ZombieUpdated = WithoutAssembly(ZombieUpdated, theAssembly);
			ProjectileAdded = WithoutAssembly(ProjectileAdded, theAssembly);
			ProjectileHit = WithoutAssembly(ProjectileHit, theAssembly);
			ProjectileRemoved = WithoutAssembly(ProjectileRemoved, theAssembly);
			ProjectileUpdated = WithoutAssembly(ProjectileUpdated, theAssembly);
			CoinAdded = WithoutAssembly(CoinAdded, theAssembly);
			CoinRemoved = WithoutAssembly(CoinRemoved, theAssembly);
		}

		private static EventHandler<TEventArgs> WithoutAssembly<TEventArgs>(EventHandler<TEventArgs> theHandler, System.Reflection.Assembly theAssembly) where TEventArgs : EventArgs
		{
			if (theHandler == null)
			{
				return null;
			}
			Delegate[] list = theHandler.GetInvocationList();
			EventHandler<TEventArgs> kept = null;
			for (int i = 0; i < list.Length; i++)
			{
				EventHandler<TEventArgs> item = (EventHandler<TEventArgs>)list[i];
				Type declaring = item.Method.DeclaringType;
				if (declaring != null && declaring.Assembly == theAssembly)
				{
					continue;
				}
				kept += item;
			}
			return kept;
		}

		// ================= 关卡/波次 =================

		internal static void RaiseLevelStarted(Lawn.Board theBoard)
		{
			EventHandler<ModBoardEventArgs> handler = LevelStarted;
			if (handler == null || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
		}

		/// <summary>读档数据还原完成后触发，供 MOD 重新初始化派生状态/清瞬态数据/重解析配置。</summary>
		internal static void RaiseLevelLoaded(Lawn.Board theBoard)
		{
			EventHandler<ModBoardEventArgs> handler = LevelLoaded;
			if (handler == null || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
		}

		internal static void RaiseWaveStarted(Lawn.Board theBoard, int theWave)
		{
			EventHandler<ModBoardEventArgs> handler = WaveStarted;
			if (handler == null || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModBoardEventArgs { Board = theBoard, Level = theWave });
		}

		internal static void RaiseLevelWon(Lawn.Board theBoard)
		{
			Lawn.Modding.ModLevelRegistry.HandleLevelWon(theBoard);
			EventHandler<ModBoardEventArgs> handler = LevelWon;
			if (handler == null || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
		}

		internal static void RaiseLevelLost(Lawn.Board theBoard)
		{
			EventHandler<ModBoardEventArgs> handler = LevelLost;
			if (handler == null || theBoard == null)
			{
				return;
			}
			SafeInvoke(handler, null, new ModBoardEventArgs { Board = theBoard, Level = theBoard.mLevel });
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
			EventHandler<ModPlantEventArgs> handler = PlantAdded;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewPlantArgs(theBoard, thePlant));
		}

		internal static void RaisePlantDied(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			EventHandler<ModPlantEventArgs> handler = PlantDied;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewPlantArgs(theBoard, thePlant));
		}

		internal static void RaisePlantRemoved(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			EventHandler<ModPlantEventArgs> handler = PlantRemoved;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewPlantArgs(theBoard, thePlant));
		}

		internal static void RaisePlantUpdated(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			EventHandler<ModPlantEventArgs> handler = PlantUpdated;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewPlantArgs(theBoard, thePlant));
		}

		/// <summary>派发一轮阳光生产完成事件，返回所有订阅者累计请求的额外阳光枚数。</summary>
		internal static int RaisePlantProducedSun(Lawn.Board theBoard, Lawn.Plant thePlant)
		{
			EventHandler<ModPlantProducedSunEventArgs> handler = PlantProducedSun;
			if (handler == null)
			{
				return 0;
			}
			ModPlantProducedSunEventArgs args = new ModPlantProducedSunEventArgs();
			ModPlantEventArgs baseArgs = NewPlantArgs(theBoard, thePlant);
			args.Board = baseArgs.Board; args.Plant = baseArgs.Plant; args.Level = baseArgs.Level; args.SeedType = baseArgs.SeedType; args.Row = baseArgs.Row; args.Col = baseArgs.Col;
			SafeInvoke(handler, null, args);
			return Math.Max(0, args.BonusSunDrops);
		}

		internal static void RaisePlantFormChanged(Lawn.Board theBoard, Lawn.Plant thePlant, int theOldFormIndex, int theNewFormIndex, string theFormName, string theMechanic)
		{
			EventHandler<ModPlantFormChangedEventArgs> handler = PlantFormChanged;
			if (handler == null)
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
			SafeInvoke(handler, null, args);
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
			EventHandler<ModZombieEventArgs> handler = ZombieAdded;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewZombieArgs(theBoard, theZombie));
		}

		internal static void RaiseZombieDamaged(Lawn.Board theBoard, Lawn.Zombie theZombie, int theDamage, uint theDamageFlags)
		{
			EventHandler<ModZombieDamagedEventArgs> handler = ZombieDamaged;
			if (handler == null)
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
			SafeInvoke(handler, null, args);
		}

		internal static void RaiseZombieDied(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			EventHandler<ModZombieEventArgs> handler = ZombieDied;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewZombieArgs(theBoard, theZombie));
		}

		internal static void RaiseZombieRemoved(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			EventHandler<ModZombieEventArgs> handler = ZombieRemoved;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewZombieArgs(theBoard, theZombie));
		}

		internal static void RaiseZombieUpdated(Lawn.Board theBoard, Lawn.Zombie theZombie)
		{
			EventHandler<ModZombieEventArgs> handler = ZombieUpdated;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewZombieArgs(theBoard, theZombie));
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
			EventHandler<ModProjectileEventArgs> handler = ProjectileAdded;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewProjectileArgs(theBoard, theProjectile, null));
		}

		internal static void RaiseProjectileHit(Lawn.Board theBoard, Lawn.Projectile theProjectile, Lawn.Zombie theTargetZombie)
		{
			EventHandler<ModProjectileEventArgs> handler = ProjectileHit;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewProjectileArgs(theBoard, theProjectile, theTargetZombie));
		}

		internal static void RaiseProjectileRemoved(Lawn.Board theBoard, Lawn.Projectile theProjectile)
		{
			EventHandler<ModProjectileEventArgs> handler = ProjectileRemoved;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewProjectileArgs(theBoard, theProjectile, null));
		}

		internal static void RaiseProjectileUpdated(Lawn.Board theBoard, Lawn.Projectile theProjectile)
		{
			EventHandler<ModProjectileEventArgs> handler = ProjectileUpdated;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewProjectileArgs(theBoard, theProjectile, null));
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
			EventHandler<ModCoinEventArgs> handler = CoinAdded;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewCoinArgs(theBoard, theCoin));
		}

		internal static void RaiseCoinRemoved(Lawn.Board theBoard, Lawn.Coin theCoin)
		{
			EventHandler<ModCoinEventArgs> handler = CoinRemoved;
			if (handler == null)
			{
				return;
			}
			SafeInvoke(handler, null, NewCoinArgs(theBoard, theCoin));
		}

		/// <summary>
		/// 逐个订阅者调用并隔离异常：任何订阅者抛异常都不影响其余订阅者与游戏主循环。
		/// </summary>
		private static void SafeInvoke<TEventArgs>(EventHandler<TEventArgs> theHandler, object theSender, TEventArgs theArgs) where TEventArgs : EventArgs
		{
			Delegate[] handlers = theHandler.GetInvocationList();
			for (int i = 0; i < handlers.Length; i++)
			{
				try
				{
					string eventOwner = null;
					try
					{
						Type declaring = handlers[i] != null && handlers[i].Method != null ? handlers[i].Method.DeclaringType : null;
						if (declaring != null) foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates()) if (st != null && st.Assembly == declaring.Assembly && st.Info != null) { eventOwner = st.Info.Id; break; }
					}
					catch { }
					if (!string.IsNullOrEmpty(eventOwner)) { using (ModContext.Activate(new ModOwner(eventOwner, eventOwner, null))) ((EventHandler<TEventArgs>)handlers[i]).Invoke(theSender, theArgs); }
					else ((EventHandler<TEventArgs>)handlers[i]).Invoke(theSender, theArgs);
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
