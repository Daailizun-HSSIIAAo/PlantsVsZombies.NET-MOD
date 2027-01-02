// ============================================================================
// 调试/作弊扩展门面（通用机制，不含任何具体作弊 MOD 的策略或菜单）
// 仅提供对原版调试相关状态的受控访问：作弊模式标志、金币/阳光、通关、清怪、
// 解锁商店/小游戏购买项。具体功能是否提供由外部 MOD（如 cheat_debug）决定。
// ============================================================================
using System;
using Lawn;

namespace Lawn.Modding
{
	public static class ModDebugApi
	{
		private static int sSpeedMultiplier = 1;
		/// <summary>
		/// 后台运行开关：为 true 时窗口失焦不自动暂停、不停止更新/音乐，游戏继续实际运行。
		/// 它不禁止显式/手动暂停：调用 Board.Pause(true) 或游戏自身暂停（菜单/暂停对话框）仍会暂停且不会在暂停时继续推进逻辑。
		/// </summary>
		// 保持 public 静态字段 ABI（已编译外部 MOD 直接 ldsfld/stsfld）；其清理由 cheat_debug 自身卸载入口/UpdateFrame 负责。
		public static bool PreventPause;
		/// <summary>语义化读写别名：true=失焦继续在后台运行；不覆盖手动暂停。</summary>
		public static bool RunInBackground
		{
			get { return PreventPause; }
			set { SetPreventPause(value); }
		}
		private static bool sPreventPause;
		/// <summary>受管设置禁止自动暂停：按调用方 MOD Owner 记录，卸载/热重载时自动恢复，兼容旧字段直接写入。</summary>
		public static void SetPreventPause(bool theValue)
		{
			sPreventPause = theValue;
			PreventPause = ModOwnedRuntimeSettings.SetPause(theValue, System.Reflection.Assembly.GetCallingAssembly());
		}
		internal static void RestoreOwnedPause(bool v) { sPreventPause = v; PreventPause = v; }
		/// <summary>逻辑帧倍速（1~20）；1 为原速。由 MOD 配置切换。</summary>
		public static int SpeedMultiplier
		{
			get { return sSpeedMultiplier; }
			set { sSpeedMultiplier = Math.Max(1, Math.Min(20, value)); ModOwnedRuntimeSettings.SetSpeed(sSpeedMultiplier, System.Reflection.Assembly.GetCallingAssembly()); }
		}
		internal static void RestoreOwnedSpeed(int v) { sSpeedMultiplier = v; }
		private static LawnApp App
		{
			get { return Sexy.GlobalStaticVars.gLawnApp as LawnApp; }
		}

		/// <summary>原版选项「作弊模式」复选框状态（mPlayerInfo.mHasUsedCheatKeys）。</summary>
		public static bool IsCheatModeEnabled()
		{
			LawnApp app = App;
			return app != null && app.mPlayerInfo != null && app.mPlayerInfo.mHasUsedCheatKeys;
		}

		/// <summary>设置原版作弊模式开关（等同勾选/取消原版选项中的作弊模式）；关闭时同时清除非持久调试热键状态。</summary>
		public static void SetCheatMode(bool theEnabled)
		{
			LawnApp app = App;
			if (app == null || app.mPlayerInfo == null) return;
			app.mPlayerInfo.mHasUsedCheatKeys = theEnabled;
			if (!theEnabled) app.mTodCheatKeys = false;
		}

		public static int GetCoins()
		{
			LawnApp app = App;
			return app != null && app.mPlayerInfo != null ? app.mPlayerInfo.mCoins : 0;
		}

		/// <summary>设置玩家金币（0~99999）。</summary>
		public static void SetCoins(int theCoins)
		{
			LawnApp app = App;
			if (app == null || app.mPlayerInfo == null) return;
			app.mPlayerInfo.mCoins = Math.Max(0, Math.Min(99999, theCoins));
		}

		public static int GetSun(object theBoard)
		{
			Board b = theBoard as Board;
			return b != null ? b.mSunMoney : 0;
		}

		/// <summary>设置关卡阳光并派发 SunChanged。</summary>
		public static void SetSun(object theBoard, int theSun)
		{
			Board b = theBoard as Board;
			if (b == null) return;
			int old = b.mSunMoney;
			int now = Math.Max(0, Math.Min(99990, theSun));
			if (old == now) return;
			b.mSunMoney = now;
			ModLevelEventApi.RaiseSunChanged(old, now);
		}

		/// <summary>设置阳光上限（进程级、按调用 MOD Owner 记录，卸载/热重载自动恢复原版 9990）。
		/// 经济/平衡类 MOD用；与上面的调试 SetSun 即时钳制（99990）相互独立。</summary>
		public static void SetSunCap(int theCap)
		{
			ModOwnedRuntimeSettings.SetSunCap(theCap, System.Reflection.Assembly.GetCallingAssembly());
		}

		/// <summary>当前生效的阳光上限（无 MOD 提升时为原版 9990）。</summary>
		public static int GetSunCap()
		{
			return ModOwnedRuntimeSettings.EffectiveSunCap;
		}

		/// <summary>一键完成当前关卡：标记棋盘完成，随后由原版 CheckForGameEnd 走正常结算/奖励流程。</summary>
		public static bool WinLevel(object theBoard)
		{
			Board b = theBoard as Board;
			if (b == null || b.mLevelComplete) return false;
			b.mLevelComplete = true;
			return true;
		}

		/// <summary>清除棋盘上所有存活僵尸（走原版 DieWithLoot），返回处理数量。</summary>
		public static int KillAllZombies(object theBoard)
		{
			Board b = theBoard as Board;
			if (b == null) return 0;
			Zombie[] arr = b.mZombies.ToArray();
			int n = 0;
			for (int i = 0; i < arr.Length; i++)
			{
				Zombie z = arr[i];
				if (z != null && !z.mDead)
				{
					z.DieWithLoot();
					n++;
				}
			}
			return n;
		}

		/// <summary>解锁原版商店全部购买项、小游戏与解谜模式（安全设置各购买计数，不把卡槽升级误设为 1000）。</summary>
		public static int UnlockAllShopItems()
		{
			LawnApp app = App;
			if (app == null || app.mPlayerInfo == null) return 0;
			PlayerInfo pi = app.mPlayerInfo;
			if (pi.mPurchases == null || pi.mPurchases.Length < 30) return 0;
			for (int i = 0; i <= 8; i++) pi.mPurchases[i] = Math.Max(1, pi.mPurchases[i]); // 商店出售植物
			pi.mPurchases[9] = Math.Max(2, pi.mPurchases[9]);       // 额外割草机（原版售罄阈值 2）
			pi.mPurchases[10] = Math.Max(1, pi.mPurchases[10]);     // 盆栽万寿菊
			pi.mPurchases[11] = Math.Max(1, pi.mPurchases[11]);
			pi.mPurchases[12] = Math.Max(1, pi.mPurchases[12]);
			pi.mPurchases[13] = Math.Max(1, pi.mPurchases[13]);     // 金水壶
			pi.mPurchases[14] = Math.Max(1005, pi.mPurchases[14]);  // 肥料（>1000 表示已拥有，余量=值-1000）
			pi.mPurchases[15] = Math.Max(1005, pi.mPurchases[15]);  // 杀虫剂
			pi.mPurchases[16] = Math.Max(1, pi.mPurchases[16]);     // 留声机
			pi.mPurchases[17] = Math.Max(1, pi.mPurchases[17]);     // 园艺手套
			pi.mPurchases[18] = Math.Max(1, pi.mPurchases[18]);     // 蘑菇园
			pi.mPurchases[19] = Math.Max(1, pi.mPurchases[19]);     // 独轮车
			pi.mPurchases[20] = Math.Max(1, pi.mPurchases[20]);     // 蜗牛
			pi.mPurchases[21] = 3;                                  // 种子卡槽升级最多 3 次（+6，总共 9 槽）
			pi.mPurchases[22] = Math.Max(1, pi.mPurchases[22]);     // 泳池清洁车
			pi.mPurchases[23] = Math.Max(1, pi.mPurchases[23]);     // 屋顶清洁车
			pi.mPurchases[24] = Math.Max(3, pi.mPurchases[24]);     // 园林耙
			pi.mPurchases[25] = Math.Max(1, pi.mPurchases[25]);     // 水族箱
			pi.mPurchases[26] = Math.Max(1005, pi.mPurchases[26]);  // 巧克力
			pi.mPurchases[27] = Math.Max(1, pi.mPurchases[27]);     // 智慧树
			pi.mPurchases[28] = Math.Max(1005, pi.mPurchases[28]);  // 树肥
			pi.mPurchases[29] = Math.Max(1, pi.mPurchases[29]);     // 急救
			pi.UnlockFirstMiniGames();
			pi.UnlockPuzzleMode();
			try { pi.SaveDetails(); } catch { }
			return 30;
		}

		/// <summary>一键通关冒险模式：设置首次通关状态（银向日葵阶段），解锁小游戏/解谜入口并保存档案。</summary>
		public static bool CompleteAdventureMode()
		{
			LawnApp app = App;
			if (app == null || app.mPlayerInfo == null) return false;
			PlayerInfo pi = app.mPlayerInfo;
			if (pi.mFinishedAdventure < 1) pi.mFinishedAdventure = 1;
			pi.SetLevel(1);
			pi.mNeedsMessageOnGameSelector = true;
			pi.mMiniGamesUnlockable = 19;
			pi.mHasUnlockedMinigames = true;
			pi.mHasUnlockedPuzzleMode = true;
			pi.mHasUnlockedSurvivalMode = true;
			pi.mMiniGamesUnlocked = 19;
			pi.mIZombieUnlocked = 10;
			pi.mVasebreakerUnlocked = 10;
			try { pi.SaveDetails(); } catch { }
			return true;
		}

		/// <summary>一键通过所有小游戏/挑战模式：将 CHALLENGE 系列模式的挑战记录设为 20 并解锁小游戏入口。</summary>
		public static int CompleteAllMiniGames()
		{
			LawnApp app = App;
			if (app == null || app.mPlayerInfo == null) return 0;
			PlayerInfo pi = app.mPlayerInfo;
			int n = 0;
			foreach (GameMode mode in Enum.GetValues(typeof(GameMode)))
			{
				if (!mode.ToString().StartsWith("GAMEMODE_CHALLENGE_", StringComparison.Ordinal)) continue;
				int idx = (int)mode - (int)GameMode.GAMEMODE_SURVIVAL_NORMAL_STAGE_1;
				if (idx >= 0 && pi.mChallengeRecords != null && idx < pi.mChallengeRecords.Length)
				{
					pi.mChallengeRecords[idx] = 20;
					n++;
				}
			}
			pi.mHasUnlockedMinigames = true;
			pi.mMiniGamesUnlockable = 19;
			pi.mMiniGamesUnlocked = 19;
			try { pi.SaveDetails(); } catch { }
			return n;
		}

		/// <summary>自动收集棋盘上可收集的阳光/金币（不处理奖杯、现成道具等特殊对象）。返回触发收集数量。</summary>
		public static int CollectAllCoins(object theBoard)
		{
			Board b = theBoard as Board;
			if (b == null || b.mCoins == null) return 0;
			Coin[] arr = b.mCoins.ToArray();
			int n = 0;
			for (int i = 0; i < arr.Length; i++)
			{
				Coin c = arr[i];
				if (c == null || c.mDead || c.mIsBeingCollected) continue;
				if (c.mType == CoinType.COIN_SUN || c.mType == CoinType.COIN_SMALLSUN || c.mType == CoinType.COIN_LARGESUN
					|| c.mType == CoinType.COIN_SILVER || c.mType == CoinType.COIN_GOLD || c.mType == CoinType.COIN_DIAMOND)
				{
					c.Collect();
					n++;
				}
			}
			return n;
		}

		/// <summary>当前激活的关卡棋盘对象（无则 null）。</summary>
		public static object CurrentBoard
		{
			get
			{
				LawnApp app = App;
				return app != null ? app.mBoard : null;
			}
		}
	}
}
