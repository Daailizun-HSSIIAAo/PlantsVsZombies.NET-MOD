// ============================================================================
// 联机框架：真实 Board（原版关卡）同步运行时。
// * 房主权威模式：房主运行原版 Board 模拟；主线程以 Board.SaveToFile 抓取完整原生棋盘快照，
//   经 HostAuthoritative 会话下发给客户端。
// * 棋盘锁步模式：各方按联机 tick 以 StepLockstep 推进同一份原生模拟；快照只用于开局、重连、
//   中途加入与失配重同步。锁步快照使用 v2 全状态载荷（原生 Board 存档 + MOD 存档段 + 逻辑随机流状态），
//   保证 MOD 的关卡级持久运行态（波次编排/绑定附件等）随快照一致恢复。
// * 客户端保留真实 Board 实例，但自身原生模拟被冻结（mAdvancedPause），只接收并
//   LoadFromFile 房主快照；原生 MouseDown/MouseUp 被拦截，改为语义操作命令。
// * 本类只负责宿主侧 Board 读写与语义操作校验；网络、tick、玩家列表由 CoopBoard MOD 驱动。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public static class ModBoardCoopRuntime
	{
		/// <summary>旧版快照前缀：原始原生字节的 Base64（仍可解码）。</summary>
		public const string SnapshotPrefix = "b1:";
		/// <summary>压缩快照前缀：Deflate 压缩后的原生字节 Base64。</summary>
		public const string CompressedSnapshotPrefix = "b2z:";
		/// <summary>解压后原生存档字节上限（防解压炸弹）。</summary>
		public const int MaxSnapshotRawBytes = 4 * 1024 * 1024;

		internal static bool SuppressSaveHooks;
		internal static bool SuppressLoadHooks;

		/// <summary>客户端（镜像端）拦截原生点击后产生的语义操作：type = plant / shovel / collect，payload 为 JSON。</summary>
		public static event Action<string, string> ClientAction;

		private static volatile bool sMirror;
		private static volatile bool sHostCapture;
		private static volatile bool sLockstep;
		[ThreadStatic] private static bool sLockstepStepping;
		private static int sSelectedBank = -1;
		private static bool sShovelSelected;
		// 特殊工具的本地输入选择态（仅本地光标/待提交状态，不参与模拟哈希）：
		// 手套按钮选中、手套抓取中的植物索引（mPlants 索引）、玉米加农炮瞄准中的植物索引（mPlants 索引）。
		private static bool sGloveSelected;
		private static int sGlovePlantIndex = -1;
		private static int sCobCannonPlantIndex = -1;
		// 长按类操作的本地按压状态机（按住时长以逻辑 tick 计，仅本地输入态，不参与模拟哈希）：
		// 长按关卡内多形态卡槽 -> form_bank；长按多形态植物 -> form_plant（均为官方植物形态切换触发器）。
		private enum LocalPressKind { None = 0, SeedBankForm = 1, PlantForm = 2 }
		private static LocalPressKind sPressKind;
		private static int sPressIndex = -1;
		private static int sPressTicks;
		private static bool sPressLongFired;
		private static long sLastLocalInputAdvanceMs;
		/// <summary>快照载入后表现补帧的单次上限（避免卡顿后一次性追帧过多）。</summary>
		public const int MaxPresentationCatchUpFrames = 8;

		// 快照载荷头：PVZL + 版本 + 3 字节保留 + 8 字节随机流状态（小端）+ 原生 Board 存档字节
		// v2 额外在头部后追加 4 字节小端 nativeLen，随后是原生存档字节与 MOD 存档段（可能为空），用于锁步全状态快照。
		private const string SnapshotPayloadMagic = "PVZL";
		private const int SnapshotPayloadHeaderSize = 16;
		private const byte SnapshotPayloadVersion = 1;
		private const byte SnapshotPayloadVersionFull = 2;

		public static bool IsMirror(object theBoard)
		{
			return sMirror && theBoard is Board;
		}

		/// <summary>锁步模式（棋盘主循环由联机 tick 驱动）：原生帧不推进模拟，只在联机 tick 内由 StepLockstep 单步推进。</summary>
		public static bool IsLockstep(object theBoard)
		{
			return sLockstep && theBoard is Board;
		}

		internal static bool ShouldSkipNativeUpdate(Board theBoard)
		{
			return sLockstep && !sLockstepStepping && theBoard != null;
		}

		/// <summary>启用锁步驱动：占用真实 Board 的模拟步进权（必须先取消镜像/捕获或配合输入捕获使用）。</summary>
		public static void EnableLockstep(object theBoard)
		{
			if (!(theBoard is Board)) return;
			sLockstep = true;
		}

		public static void DisableLockstep(object theBoard)
		{
			sLockstep = false;
			sLockstepStepping = false;
		}

		/// <summary>当前线程是否正在锁步步进内执行 Board.Update（供宿主跳过本地暂停面板的冻结判断）。</summary>
		internal static bool IsSteppingLockstep()
		{
			return sLockstep && sLockstepStepping;
		}

		/// <summary>在联机 tick 内同步推进 theCount 个原生 Board 帧（主线程调用）。返回实际推进次数。</summary>
		public static int StepLockstep(object theBoardObj, int theCount = 1)
		{
			Board board = theBoardObj as Board;
			if (board == null || !sLockstep || theCount <= 0) return 0;
			// 锁步模拟不受本地暂停菜单/高级暂停影响：暂停只是本地 UI 状态，不能冻结共享模拟（否则两端必然分歧）。
			board.mPaused = false;
			board.mAdvancedPause = false;
			board.mIgnoreMouseUp = false;
			int steps = 0;
			for (int i = 0; i < theCount; i++)
			{
				bool prev = sLockstepStepping;
				sLockstepStepping = true;
				try
				{
					// 长按判定按逻辑 tick 推进（30 tick 达到官方 LongPressTicks）；达阈值即发语义命令，下一 tick 两端同序应用。
					AdvanceLocalLongPress(board, 1);
					// 与原生帧序一致（原生 LawnApp.UpdateFrames 也是先 ProcessDeleteQueue 再 Board.Update）：
					// 死亡对象清理必须落在逻辑 tick 内，否则两端原生帧循环会在不同 tick 清理，导致 pj/zb 等分量哈希分歧。
					PurgeDeadBeforeTick(board);
					board.Update();
					steps++;
				}
				finally { sLockstepStepping = prev; }
			}
			return steps;
		}

		/// <summary>
		/// 锁步单 tick 前置清理：与原生帧序一致（先处理死亡清理队列，再执行模拟更新）。
		/// 锁步期间原生帧循环（LawnApp.UpdateFrames）不得再调用 ProcessDeleteQueue，否则两端清理时机不同（哪个逻辑 tick 移除死亡投掷物/僵尸）会不一致，导致 pj/zb 哈希分歧。
		/// </summary>
		internal static void PurgeDeadBeforeTick(Board theBoard)
		{
			if (theBoard != null) theBoard.ProcessDeleteQueue();
		}

		/// <summary>输入捕获别名（锁步模式下房主与客户端都使用：拦截原生点击并翻译为语义命令）。</summary>
		public static void EnableInputCapture(object theBoard)
		{
			EnableHostInputCapture(theBoard);
		}

		public static void DisableInputCapture(object theBoard)
		{
			DisableHostInputCapture(theBoard);
		}

		/// <summary>房主输入捕获是否启用：启用后房主自己的点击也被翻译为语义命令（进入同一命令流），不再直接改棋盘。</summary>
		public static bool IsHostInputCaptured(object theBoard)
		{
			return sHostCapture && theBoard is Board;
		}

		/// <summary>是否正在拦截本地原生鼠标输入（镜像端或房主命令捕获模式）；此时原生 MouseUp 也应跳过。</summary>
		public static bool IsInputCaptured(object theBoard)
		{
			return (sMirror || sHostCapture) && theBoard is Board;
		}

		/// <summary>当前本地选中的卡槽（-1=无）与是否选中铲子（供存在感/指针同步读取）。</summary>
		public static void GetSelection(out int theBank, out bool theShovel)
		{
			theBank = sSelectedBank;
			theShovel = sShovelSelected;
		}

		/// <summary>房主：把本地原生点击捕获为语义命令（与客户端的镜像拦截共用选卡/铲子状态）。</summary>
		public static void EnableHostInputCapture(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return;
			sHostCapture = true;
			ResetSelection();
			ApplyLocalCursor(board);
		}

		public static void DisableHostInputCapture(object theBoard)
		{
			sHostCapture = false;
			ResetSelection();
			Board board = theBoard as Board;
			if (board != null)
			{
				try { board.ClearCursor(); } catch { }
			}
		}

		/// <summary>房主捕获期间每帧调用：原生 UpdateCursor 会把光标改回普通状态，这里重新应用本地选中的手持卡/铲子。</summary>
		public static void RefreshLocalCursor(object theBoard)
		{
			if (!sHostCapture && !sMirror) return;
			Board board = theBoard as Board;
			if (board == null || board.mCursorObject == null) return;
			ApplyLocalCursor(board);
		}

		public static void EnableMirror(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return;
			sMirror = true;
			sHostCapture = false;
			ResetSelection();
			board.mAdvancedPause = true;
			board.mPaused = false;
			board.mIgnoreMouseUp = false;
			ApplyLocalCursor(board);
		}

		public static void DisableMirror(object theBoard)
		{
			sMirror = false;
			ResetSelection();
			Board board = theBoard as Board;
			if (board != null)
			{
				try { board.mAdvancedPause = false; } catch { }
			}
		}

		public static void ResetSelection()
		{
			sSelectedBank = -1;
			sShovelSelected = false;
			sGloveSelected = false;
			sGlovePlantIndex = -1;
			sCobCannonPlantIndex = -1;
			ResetPress();
		}

		private static void ResetPress()
		{
			sPressKind = LocalPressKind.None;
			sPressIndex = -1;
			sPressTicks = 0;
			sPressLongFired = false;
			sLastLocalInputAdvanceMs = 0;
		}

		private static void BeginLocalPress(LocalPressKind theKind, int theIndex)
		{
			sPressKind = theKind;
			sPressIndex = theIndex;
			sPressTicks = 0;
			sPressLongFired = false;
			sLastLocalInputAdvanceMs = Environment.TickCount64;
		}

		/// <summary>是否处于本地长按按压中（尚未松手）。</summary>
		internal static bool HasPendingLocalPress { get { return sPressKind != LocalPressKind.None; } }

		/// <summary>本次按压是否已经触发过长按（触发后松手不再执行短按语义）。</summary>
		internal static bool LocalLongPressFired { get { return sPressLongFired; } }

		/// <summary>自检入口：直接开启一段本地按压（等价于命中多形态卡槽/植物后的按下状态）。</summary>
		internal static void BeginLocalPressForTest(bool theSeedBank, int theIndex)
		{
			ResetPress();
			BeginLocalPress(theSeedBank ? LocalPressKind.SeedBankForm : LocalPressKind.PlantForm, theIndex);
		}

		/// <summary>自检入口：按逻辑 tick 推进本地长按判定（等价于锁步模式每个 StepLockstep 步进）。</summary>
		internal static void AdvanceLocalPressForTest(object theBoard, int theTicks)
		{
			Board board = theBoard as Board;
			for (int i = 0; i < theTicks; i++) AdvanceLocalLongPress(board, 1);
		}

		public static bool CanStartHost(object theBoard, out string theReason)
		{
			theReason = null;
			Board board = theBoard as Board;
			if (board == null) { theReason = "未进入关卡（没有真实 Board）"; return false; }
			if (board.mApp == null) { theReason = "Board 未初始化"; return false; }
			if (board.mApp.mGameScene != GameScenes.SCENE_PLAYING)
			{
				theReason = "当前不在关卡游玩中（请先进入关卡，等待开场/选卡结束）";
				return false;
			}
			// MOD 菜单（暂停面板）打开时 Board.mPaused 可能为 true；快照不保存 mPaused，
			// 菜单关闭后房主会自动恢复原生更新，因此这里不因菜单暂停而拒绝开始。
			if (board.mLevelComplete || board.mBoardFadeOutCounter >= 0) { theReason = "关卡已结束"; return false; }
			return true;
		}

		public static string DescribeBoard(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return "no-board";
			try
			{
				int plants = 0, zombies = 0;
				for (int i = 0; i < board.mPlants.Count; i++) if (board.mPlants[i] != null && !board.mPlants[i].mDead) plants++;
				for (int i = 0; i < board.mZombies.Count; i++) if (board.mZombies[i] != null && !board.mZombies[i].mDead) zombies++;
				return "level=" + board.mLevel + " scene=" + board.mApp.mGameScene + " sun=" + board.mSunMoney
					+ " plants=" + plants + " zombies=" + zombies + " wave=" + board.mCurrentWave + "/" + board.mNumWaves
					+ " spawned=" + board.mTotalSpawnedWaves + " coins=" + board.mCoins.Count + " paused=" + board.mPaused;
			}
			catch (Exception ex) { return "describe-error:" + ex.Message; }
		}

		public static bool IsFinished(object theBoard, out bool theWon, out string theReason)
		{
			theWon = false;
			theReason = string.Empty;
			Board board = theBoard as Board;
			if (board == null || board.mApp == null) return false;
			if (board.mApp.mGameScene == GameScenes.SCENE_ZOMBIES_WON)
			{
				theWon = false;
				theReason = "zombies_won";
				return true;
			}
			if (board.mLevelComplete)
			{
				theWon = true;
				theReason = "level_complete";
				return true;
			}
			return false;
		}

		// ================= 原生 Board 快照 =================
		/// <summary>主线程：把真实 Board 序列化为原生存档字节并压缩编码；载荷头部附带逻辑随机流状态（锁步恢复用）。不触发 MOD 存档钩子与排行榜副作用。</summary>
		public static string CaptureSnapshot(object theBoard, out int theRawBytes, out string theError)
		{
			theRawBytes = 0;
			theError = null;
			Board board = theBoard as Board;
			if (board == null) { theError = "no_board"; return null; }
			bool prev = SuppressSaveHooks;
			SuppressSaveHooks = true;
			try
			{
				byte[] bytes;
				if (!SerializeNative(board, out bytes, out theError)) return null;
				byte[] payload = new byte[SnapshotPayloadHeaderSize + bytes.Length];
				Encoding.ASCII.GetBytes(SnapshotPayloadMagic, 0, 4, payload, 0);
				payload[4] = SnapshotPayloadVersion;
				long rngState = RandomNumbers.CaptureState();
				for (int i = 0; i < 8; i++) payload[8 + i] = (byte)((ulong)rngState >> (8 * i));
				System.Buffer.BlockCopy(bytes, 0, payload, SnapshotPayloadHeaderSize, bytes.Length);
				theRawBytes = bytes.Length;
				return EncodeSnapshotBytes(payload);
			}
			catch (Exception ex)
			{
				theError = ex.GetType().Name + ": " + ex.Message;
				return null;
			}
			finally { SuppressSaveHooks = prev; }
		}

		private static bool SerializeNative(Board theBoard, out byte[] theBytes, out string theError)
		{
			theBytes = null;
			theError = null;
			Sexy.Buffer b = new Sexy.Buffer();
			if (!theBoard.SaveToFile(b)) { theError = "board_save_failed"; return false; }
			// Buffer.GetDataLen() 只统计按位写入；Board 存档走 WriteLong/WriteByte 写入 MemoryStream。
			int len = (int)b.mData.Length;
			if (len <= 0) { theError = "board_save_empty"; return false; }
			theBytes = b.mData.ToArray();
			return true;
		}

		/// <summary>
		/// 主线程：抓取“全状态”快照（v2 载荷）= 原生存档 + MOD 存档段（BoardSaving 事件 → 模拟服务保存钩子 → WriteSection）+ 逻辑随机流状态。
		/// 锁步对局使用：MOD 的关卡级编排/运行态（如第三方法术模组的预抽法术附件、可持久化绑定）位于 MOD 存档段内，
		/// 不随原生快照下发时两端会从关卡开始就各自规划出不同的出怪内容，必然分歧。
		/// MOD 存档段生成失败时降级为不含 MOD 段的 v2（其中 modLen=0），恢复端按原生快照 + 重建 MOD 运行态处理。
		/// </summary>
		public static string CaptureFullSnapshot(object theBoard, out int theRawBytes, out string theError)
		{
			theRawBytes = 0;
			theError = null;
			Board board = theBoard as Board;
			if (board == null) { theError = "no_board"; return null; }
			byte[] native;
			bool prev = SuppressSaveHooks;
			SuppressSaveHooks = true;
			try
			{
				if (!SerializeNative(board, out native, out theError)) return null;
			}
			catch (Exception ex)
			{
				theError = ex.GetType().Name + ": " + ex.Message;
				return null;
			}
			finally { SuppressSaveHooks = prev; }

			byte[] modSection = null;
			try
			{
				Sexy.Buffer modBuf = new Sexy.Buffer();
				// 与正常存档相同顺序：先广播 BoardSaving（MOD 把运行态写入 Board KV），再让模拟服务写保留键，最后序列化 MOD 段。
				ModSaveEvents.RaiseBoardSaving(board, modBuf);
				ModSimulationRuntime.OnBoardSaving(board);
				if (ModSavePersistence.WriteSection(modBuf, board))
					modSection = modBuf.mData != null ? modBuf.mData.ToArray() : null;
			}
			catch (Exception ex)
			{
				modSection = null;
				try { ModDiagnostics.Log("Coop", "全状态快照 MOD 段生成失败，降级为原生快照: " + ex.Message); } catch { }
			}
			if (modSection == null) modSection = new byte[0];

			byte[] payload = new byte[SnapshotPayloadHeaderSize + 4 + native.Length + modSection.Length];
			Encoding.ASCII.GetBytes(SnapshotPayloadMagic, 0, 4, payload, 0);
			payload[4] = SnapshotPayloadVersionFull;
			long rngState = RandomNumbers.CaptureState();
			for (int i = 0; i < 8; i++) payload[8 + i] = (byte)((ulong)rngState >> (8 * i));
			payload[16] = (byte)(native.Length & 0xff);
			payload[17] = (byte)((native.Length >> 8) & 0xff);
			payload[18] = (byte)((native.Length >> 16) & 0xff);
			payload[19] = (byte)((native.Length >> 24) & 0xff);
			System.Buffer.BlockCopy(native, 0, payload, SnapshotPayloadHeaderSize + 4, native.Length);
			if (modSection.Length > 0) System.Buffer.BlockCopy(modSection, 0, payload, SnapshotPayloadHeaderSize + 4 + native.Length, modSection.Length);
			theRawBytes = native.Length;
			return EncodeSnapshotBytes(payload);
		}

		/// <summary>主线程：把快照载荷拆分为原生 Board 存档字节与逻辑随机流状态；兼容不含头部的旧快照。</summary>
		internal static bool SplitSnapshotPayload(byte[] thePayload, out byte[] theSaveBytes, out long? theRngState)
		{
			byte[] modSection;
			return SplitSnapshotPayload(thePayload, out theSaveBytes, out theRngState, out modSection);
		}

		/// <summary>拆分快照载荷：native 原生存档字节 + 随机流状态 +（v2 时）MOD 存档段字节（v1/旧快照为 null）。</summary>
		internal static bool SplitSnapshotPayload(byte[] thePayload, out byte[] theSaveBytes, out long? theRngState, out byte[] theModSection)
		{
			theSaveBytes = thePayload;
			theRngState = null;
			theModSection = null;
			if (thePayload == null || thePayload.Length < SnapshotPayloadHeaderSize) return thePayload != null && thePayload.Length > 0;
			if (thePayload[0] != (byte)'P' || thePayload[1] != (byte)'V' || thePayload[2] != (byte)'Z' || thePayload[3] != (byte)'L') return true;
			byte version = thePayload[4];
			if (version != SnapshotPayloadVersion && version != SnapshotPayloadVersionFull) return false;
			ulong state = 0;
			for (int i = 0; i < 8; i++) state |= (ulong)thePayload[8 + i] << (8 * i);
			theRngState = (long)state;
			if (version == SnapshotPayloadVersion)
			{
				byte[] save = new byte[thePayload.Length - SnapshotPayloadHeaderSize];
				System.Buffer.BlockCopy(thePayload, SnapshotPayloadHeaderSize, save, 0, save.Length);
				theSaveBytes = save;
				return save.Length > 0;
			}
			int off = SnapshotPayloadHeaderSize + 4;
			if (thePayload.Length < off) return false;
			int nativeLen = (int)((uint)thePayload[16] | ((uint)thePayload[17] << 8) | ((uint)thePayload[18] << 16) | ((uint)thePayload[19] << 24));
			if (nativeLen <= 0 || off + nativeLen > thePayload.Length) return false;
			byte[] native2 = new byte[nativeLen];
			System.Buffer.BlockCopy(thePayload, off, native2, 0, nativeLen);
			theSaveBytes = native2;
			int modLen = thePayload.Length - off - nativeLen;
			byte[] mod = new byte[modLen];
			if (modLen > 0) System.Buffer.BlockCopy(thePayload, off + nativeLen, mod, 0, modLen);
			theModSection = mod;
			return true;
		}

		/// <summary>把逻辑随机流（RandomNumbers）播种到指定种子（双方一致的锁步种子）。</summary>
		public static void SeedBoardRandom(long theSeed)
		{
			RandomNumbers.Seed(theSeed);
		}

		public static long CaptureBoardRandomState()
		{
			return RandomNumbers.CaptureState();
		}

		public static void RestoreBoardRandomState(long theState)
		{
			RandomNumbers.RestoreState(theState);
		}

		/// <summary>
		/// 计算真实 Board 的确定性状态哈希（锁步各端同 tick 比较用）：
		/// 只投影模拟相关字段（阳光/波次/卡槽/CD、植物、僵尸、子弹、金币、网格物、小推车）+ 逻辑随机流状态；
		/// 不包含对象 id、光标、FPS、鼠标位置等本地表现字段，避免误判分歧。
		/// </summary>
		public static string ComputeBoardStateHash(object theBoard)
		{
			string desc = BuildStateDescriptor(theBoard);
			if (desc == null) return "no_board";
			if (desc == "board_hash_error") return desc;
			byte[] bytes = Encoding.UTF8.GetBytes(desc);
			byte[] hash;
			using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
			{
				hash = sha.ComputeHash(bytes);
			}
			StringBuilder hex = new StringBuilder(hash.Length * 2);
			for (int i = 0; i < hash.Length; i++) hex.Append(hash[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
			return hex.ToString();
		}

		/// <summary>诊断：按分量返回状态描述摘要（b/sb/pl/zb/pj/cn/gi/lm/rng），用于定位分歧来源与比对初始状态。</summary>
		public static string DescribeStateComponents(object theBoard)
		{
			return DescribeStateComponents(theBoard, null);
		}

		/// <summary>诊断：获取指定分量（b/sb/pl/zb/pj/cn/gi/lm/rng）在状态描述中的完整原文。</summary>
		public static string DescribeStateSection(object theBoard, string theTag)
		{
			string desc = BuildStateDescriptor(theBoard);
			if (desc == null) return "no_board";
			if (desc == "board_hash_error") return desc;
			string[] lines = desc.Split('\n');
			string tag = theTag ?? string.Empty;
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				if (line == tag || line.StartsWith(tag + ";", StringComparison.Ordinal) || line.StartsWith(tag + " ", StringComparison.Ordinal)) return line;
			}
			return string.Empty;
		}

		private static string DescribeStateComponents(object theBoard, string theUnused)
		{
			string desc = BuildStateDescriptor(theBoard);
			if (desc == null) return "no_board";
			if (desc == "board_hash_error") return desc;
			string[] lines = desc.Split('\n');
			StringBuilder sb = new StringBuilder();
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				if (string.IsNullOrEmpty(line)) continue;
				int sp = line.IndexOf(' ');
				int semi = line.IndexOf(';');
				int cut = sp;
				if (semi >= 0 && (cut < 0 || semi < cut)) cut = semi;
				string tag = cut > 0 ? line.Substring(0, cut) : line;
				string body = cut > 0 ? line.Substring(cut + 1) : string.Empty;
				if (sb.Length > 0) sb.Append(' ');
				sb.Append(tag).Append('=').Append(ShortHash(body)).Append('(').Append(body.Length).Append(')');
			}
			return sb.ToString();
		}

		private static string ShortHash(string theText)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(theText ?? string.Empty);
			byte[] hash;
			using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
			{
				hash = sha.ComputeHash(bytes);
			}
			return hash[0].ToString("x2", System.Globalization.CultureInfo.InvariantCulture)
				+ hash[1].ToString("x2", System.Globalization.CultureInfo.InvariantCulture)
				+ hash[2].ToString("x2", System.Globalization.CultureInfo.InvariantCulture)
				+ hash[3].ToString("x2", System.Globalization.CultureInfo.InvariantCulture);
		}

		internal static string BuildStateDescriptor(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return null;
			try
			{
				StringBuilder sb = new StringBuilder(4096);
				sb.Append("pvz-board-lockstep-hash/1\n");
				sb.Append("b ").Append(board.mLevel).Append(',').Append(board.mSunMoney).Append(',').Append(board.mCurrentWave).Append(',').Append(board.mNumWaves)
					.Append(',').Append(board.mTotalSpawnedWaves).Append(',').Append(board.mZombieCountDown).Append(',').Append(board.mZombieCountDownStart)
					.Append(',').Append(board.mZombieHealthToNextWave).Append(',').Append(board.mZombieHealthWaveStart).Append(',').Append(board.mHugeWaveCountDown)
					.Append(',').Append(board.mNextSurvivalStageCounter).Append(',').Append(board.mSunCountDown).Append(',').Append(board.mBoardRandSeed)
					.Append(',').Append(board.mMainCounter).Append(',').Append(board.mLevelComplete ? 1 : 0).Append(',').Append(board.mBonusLawnMowersRemaining)
					.Append(',').Append(board.mDoomsUsed).Append(',').Append(board.mGravesCleared).Append(',').Append(board.mPlantsEaten).Append(',').Append(board.mPlantsShoveled)
					.Append(',').Append(board.mCoinsCollected).Append(',').Append(board.mIceTrapCounter).Append(',').Append(board.mRiseFromGraveCounter)
					.Append(',').Append(board.mTimeStopCounter).Append(',').Append(board.mFogBlownCountDown).Append(',').Append(board.mFinalBossKilled ? 1 : 0)
					.Append(',').Append(board.mTriggeredLawnMowers).Append(',').Append(board.mLastBungeeWave).Append(',').Append(board.mLevelAwardSpawned ? 1 : 0)
					// 特殊工具：玉米加农炮瞄准/开火门限字段（随存档保存并影响后续开火判定）。
					.Append(',').Append(board.mCobCannonCursorDelayCounter).Append(',').Append(board.mCobCannonMouseX).Append(',').Append(board.mCobCannonMouseY)
					.Append('\n');

				// 挑战/小游戏运行时状态（打僵尸锤子、花瓶、老虎机等原生模拟状态）。
				Challenge challenge = board.mChallenge;
				if (challenge != null)
				{
					sb.Append("ch ").Append((int)challenge.mChallengeState).Append(',').Append(challenge.mChallengeStateCounter)
						.Append(',').Append(challenge.mChallengeGridX).Append(',').Append(challenge.mChallengeGridY)
						.Append(',').Append(challenge.mChallengeScore).Append(',').Append(challenge.mScaryPotterPots)
						.Append(',').Append(challenge.mSlotMachineRollCount).Append(',').Append(challenge.mSurvivalStage)
						.Append('\n');
				}

				SeedBank bank = board.mSeedBank;
				if (bank != null)
				{
					sb.Append("sb ").Append(bank.mConveyorBeltCounter).Append(',').Append(bank.mNumPackets);
					int count = bank.mSeedPackets != null ? bank.mSeedPackets.Length : 0;
					for (int i = 0; i < count; i++)
					{
						SeedPacket p = bank.mSeedPackets[i];
						if (p == null) { sb.Append(";x"); continue; }
						sb.Append(';').Append((int)p.mPacketType).Append(',').Append(p.mActive ? 1 : 0).Append(',').Append(p.mRefreshing ? 1 : 0)
							.Append(',').Append(p.mRefreshCounter).Append(',').Append(p.mRefreshTime).Append(',').Append((int)p.mImitaterType)
							// 多形态：卡槽配置的下次种下入场形态（长按卡槽 form_bank 命令修改）。
							.Append(',').Append(p.mModEntryFormIndex);
					}
					sb.Append('\n');
				}

				if (board.mPlants != null)
				{
					sb.Append("pl");
					for (int i = 0; i < board.mPlants.Count; i++)
					{
						Plant p = board.mPlants[i];
						if (p == null) continue;
						sb.Append(';').Append((int)p.mSeedType).Append(',').Append(p.mRow).Append(',').Append(p.mPlantCol).Append(',').Append(p.mPlantHealth)
							.Append(',').Append(p.mPlantMaxHealth).Append(',').Append((int)p.mState).Append(',').Append(p.mDead ? 1 : 0)
							.Append(',').Append(p.mLaunchCounter).Append(',').Append(p.mLaunchRate).Append(',').Append(p.mShootingCounter).Append(',').Append(p.mStateCountdown)
							// 特殊工具：玉米加农炮目标坐标、手套抓取标记（禅境花园移动/抓取态）。
							.Append(',').Append(p.mTargetX).Append(',').Append(p.mTargetY).Append(',').Append(p.mGloveGrabbed ? 1 : 0)
							// 多形态：当前形态与切换/产出/攻击计数（长按植物 form_plant 命令与形态 OnTick 修改；冷却与服务端阳光扣费参与模拟）。
							.Append(',').Append(p.mModFormIndex).Append(',').Append(p.mModFormSwitchCooldown)
							.Append(',').Append(p.mModFormSunCounter).Append(',').Append(p.mModFormAttackCounter)
							.Append(',').Append(p.mModFormBaseMaxHealth);
					}
					sb.Append('\n');
				}

				if (board.mZombies != null)
				{
					sb.Append("zb");
					for (int i = 0; i < board.mZombies.Count; i++)
					{
						Zombie z = board.mZombies[i];
						if (z == null) continue;
						sb.Append(';').Append((int)z.mZombieType).Append(',').Append(z.mRow).Append(',').Append(F(z.mPosX)).Append(',').Append(F(z.mPosY))
							.Append(',').Append(F(z.mVelX)).Append(',').Append(z.mBodyHealth).Append(',').Append((int)z.mHelmType).Append(',').Append(z.mHelmHealth)
							.Append(',').Append((int)z.mShieldType).Append(',').Append(z.mShieldHealth).Append(',').Append((int)z.mZombiePhase).Append(',').Append(z.mPhaseCounter)
							.Append(',').Append(z.mDead ? 1 : 0).Append(',').Append(z.mHasObject ? 1 : 0);
					}
					sb.Append('\n');
				}

				if (board.mProjectiles != null)
				{
					sb.Append("pj");
					for (int i = 0; i < board.mProjectiles.Count; i++)
					{
						Projectile p = board.mProjectiles[i];
						if (p == null) continue;
						sb.Append(';').Append((int)p.mProjectileType).Append(',').Append(p.mRow).Append(',').Append(F(p.mPosX)).Append(',').Append(F(p.mPosY))
							.Append(',').Append(F(p.mVelX)).Append(',').Append((int)p.mMotionType).Append(',').Append(p.mProjectileAge).Append(',').Append(p.mDead ? 1 : 0);
					}
					sb.Append('\n');
				}

				if (board.mCoins != null)
				{
					sb.Append("cn");
					for (int i = 0; i < board.mCoins.Count; i++)
					{
						Coin c = board.mCoins[i];
						if (c == null) continue;
						sb.Append(';').Append((int)c.mType).Append(',').Append(F(c.mPosX)).Append(',').Append(F(c.mPosY)).Append(',').Append(F(c.mVelX))
							.Append(',').Append(c.mDead ? 1 : 0).Append(',').Append(c.mIsBeingCollected ? 1 : 0).Append(',').Append(c.mCoinAge);
					}
					sb.Append('\n');
				}

				if (board.mGridItems != null)
				{
					sb.Append("gi");
					for (int i = 0; i < board.mGridItems.Count; i++)
					{
						GridItem g = board.mGridItems[i];
						if (g == null) continue;
						sb.Append(';').Append((int)g.mGridItemType).Append(',').Append(g.mGridX).Append(',').Append(g.mGridY).Append(',').Append((int)g.mGridItemState)
							.Append(',').Append(g.mGridItemCounter).Append(',').Append(g.mDead ? 1 : 0);
					}
					sb.Append('\n');
				}

				if (board.mLawnMowers != null)
				{
					sb.Append("lm");
					for (int i = 0; i < board.mLawnMowers.Count; i++)
					{
						LawnMower m = board.mLawnMowers[i];
						if (m == null) continue;
						sb.Append(';').Append(m.mRow).Append(',').Append(F(m.mPosX)).Append(',').Append((int)m.mMowerState).Append(',').Append(m.mDead ? 1 : 0);
					}
					sb.Append('\n');
				}

				sb.Append("rng ").Append(RandomNumbers.CaptureState()).Append('\n');
				return sb.ToString();
			}
			catch
			{
				return "board_hash_error";
			}
		}

		private static string F(float theValue)
		{
			return System.BitConverter.SingleToInt32Bits(theValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
		}

		/// <summary>把原生存档字节编码为快照文本（Deflate 压缩 + Base64，前缀 b2z:）。</summary>
		public static string EncodeSnapshotBytes(byte[] theRaw)
		{
			if (theRaw == null || theRaw.Length == 0) return null;
			using (MemoryStream ms = new MemoryStream())
			{
				using (DeflateStream ds = new DeflateStream(ms, CompressionLevel.Optimal, true))
				{
					ds.Write(theRaw, 0, theRaw.Length);
				}
				return CompressedSnapshotPrefix + Convert.ToBase64String(ms.ToArray());
			}
		}

		/// <summary>把快照文本解码为原生存档字节；兼容 b2z:（压缩）与 b1:（旧版未压缩）。</summary>
		public static bool TryDecodeSnapshot(string theSnapshot, out byte[] theRaw, out string theError)
		{
			theRaw = null;
			theError = null;
			if (string.IsNullOrEmpty(theSnapshot)) { theError = "snapshot_empty"; return false; }
			try
			{
				if (theSnapshot.StartsWith(CompressedSnapshotPrefix, StringComparison.Ordinal))
				{
					byte[] compressed = Convert.FromBase64String(theSnapshot.Substring(CompressedSnapshotPrefix.Length));
					using (MemoryStream input = new MemoryStream(compressed))
					using (DeflateStream ds = new DeflateStream(input, CompressionMode.Decompress))
					using (MemoryStream output = new MemoryStream())
					{
						byte[] buffer = new byte[8192];
						int total = 0;
						int read;
						while ((read = ds.Read(buffer, 0, buffer.Length)) > 0)
						{
							total += read;
							if (total > MaxSnapshotRawBytes) { theError = "snapshot_too_large"; return false; }
							output.Write(buffer, 0, read);
						}
						if (total <= 0) { theError = "snapshot_empty"; return false; }
						theRaw = output.ToArray();
					}
					return true;
				}
				if (theSnapshot.StartsWith(SnapshotPrefix, StringComparison.Ordinal))
				{
					byte[] raw = Convert.FromBase64String(theSnapshot.Substring(SnapshotPrefix.Length));
					if (raw.Length == 0) { theError = "snapshot_empty"; return false; }
					if (raw.Length > MaxSnapshotRawBytes) { theError = "snapshot_too_large"; return false; }
					theRaw = raw;
					return true;
				}
				theError = "snapshot_prefix";
				return false;
			}
			catch (Exception ex)
			{
				theRaw = null;
				theError = "snapshot_decode: " + ex.Message;
				return false;
			}
		}

		/// <summary>主线程：把房主原生 Board 快照载入客户端真实 Board（镜像模式语义，不重建 MOD 棋盘运行态）。</summary>
		public static bool ApplySnapshot(object theBoard, string theSnapshot, out int theRawBytes, out string theError)
		{
			return ApplySnapshot(theBoard, theSnapshot, true, out theRawBytes, out theError);
		}

		public static bool ApplySnapshot(object theBoard, string theSnapshot, bool theMirrorFreeze, out int theRawBytes, out string theError)
		{
			return ApplySnapshot(theBoard, theSnapshot, theMirrorFreeze, 0, out theRawBytes, out theError);
		}

		/// <summary>
		/// 主线程：载入 Board 快照（含逻辑随机流状态）。theMirrorFreeze=true 用于 HostAuthoritative 镜像端（保持冻结）；
		/// false 用于锁步端（载入后由联机 tick 步进）。兼容不含随机流头部的旧快照（此时不恢复随机流）。
		/// 锁步端（theMirrorFreeze=false）：
		/// - v2 全状态快照（带 MOD 存档段）：按完整存档路径载入（恢复 MOD 存档段并触发 BoardLoading/BoardLoaded/LevelLoaded，MOD 按存档重建运行态）；
		///   若完整载入失败（如 MOD 集合指纹不一致），降级为原生快照路径。
		/// - 仅原生快照（v1 或 MOD 段为空）：载入原生棋盘后重置 MOD 棋盘级模拟状态并广播 LevelLoaded。
		///   快照不含 MOD 私有运行态时，若不通知，MOD 在快照载入前累积的棋盘运行态（如第三方模组的绑定/定时器/本地随机）
		///   会残留在新棋盘上，与房主按快照重建的状态不一致，锁步必然分歧。
		/// thePresentationCatchUpFrames：载入成功后对 EffectSystem 做表现补帧的帧数（只推进表现层，不触碰模拟与逻辑随机流）。
		/// </summary>
		public static bool ApplySnapshot(object theBoard, string theSnapshot, bool theMirrorFreeze, int thePresentationCatchUpFrames, out int theRawBytes, out string theError)
		{
			theRawBytes = 0;
			theError = null;
			Board board = theBoard as Board;
			if (board == null) { theError = "no_board"; return false; }
			byte[] raw;
			if (!TryDecodeSnapshot(theSnapshot, out raw, out theError)) return false;
			byte[] save;
			long? rngState;
			byte[] modSection;
			if (!SplitSnapshotPayload(raw, out save, out rngState, out modSection)) { theError = "snapshot_payload_invalid"; return false; }
			theRawBytes = save.Length;

			// 锁步 + 全状态快照：走完整存档载入路径（恢复 MOD 存档段 + 触发 MOD 读档/关卡事件）。
			if (!theMirrorFreeze && modSection != null && modSection.Length > 0)
			{
				bool fullLoaded = false;
				string fullError = null;
				try
				{
					byte[] full = new byte[save.Length + modSection.Length];
					System.Buffer.BlockCopy(save, 0, full, 0, save.Length);
					System.Buffer.BlockCopy(modSection, 0, full, save.Length, modSection.Length);
					Sexy.Buffer fb = new Sexy.Buffer();
					fb.Data = full;
					fb.SeekFront();
					// 此路径不抑制读档钩子：MOD 需要收到 BoardLoading/BoardLoaded/LevelLoaded 以按存档段重建运行态。
					fullLoaded = board.LoadFromFile(fb);
					if (!fullLoaded) fullError = "board_load_failed";
				}
				catch (Exception ex)
				{
					fullLoaded = false;
					fullError = ex.GetType().Name + ": " + ex.Message;
				}
				if (fullLoaded)
				{
					if (rngState.HasValue) RandomNumbers.RestoreState(rngState.Value);
					board.mAdvancedPause = theMirrorFreeze;
					board.mPaused = false;
					board.mIgnoreMouseUp = false;
					ResetPress();
					ApplyLocalCursor(board);
					if (thePresentationCatchUpFrames > 0) CatchUpPresentation(board, thePresentationCatchUpFrames);
					return true;
				}
				theError = fullError;
				try { ModDiagnostics.Log("Coop", "全状态快照载入失败，降级为原生快照: " + (fullError ?? "unknown")); } catch { }
			}

			bool prev = SuppressLoadHooks;
			bool loaded = false;
			SuppressLoadHooks = true;
			try
			{
				Sexy.Buffer b = new Sexy.Buffer();
				b.Data = save;
				b.SeekFront();
				if (!board.LoadFromFile(b)) { theError = "board_load_failed"; return false; }
				if (rngState.HasValue) RandomNumbers.RestoreState(rngState.Value);
				// 快照不保存这两个字段：镜像端保持冻结；锁步端清掉暂停标记以便联机 tick 步进。
				board.mAdvancedPause = theMirrorFreeze;
				board.mPaused = false;
				board.mIgnoreMouseUp = false;
				ResetPress();
				ApplyLocalCursor(board);
				if (thePresentationCatchUpFrames > 0) CatchUpPresentation(board, thePresentationCatchUpFrames);
				loaded = true;
				return true;
			}
			catch (Exception ex)
			{
				theError = ex.GetType().Name + ": " + ex.Message;
				return false;
			}
			finally
			{
				SuppressLoadHooks = prev;
				if (loaded && !theMirrorFreeze) ResetModRuntimeForSnapshot(board);
			}
		}

		/// <summary>
		/// 快照载入后的表现补帧：快照只含模拟状态，不含 EffectSystem（粒子/独立重动画/拖尾/附件）的表现进度。
		/// 载入后推进表现层若干帧，使重建出的独立特效/粒子继续播放、镜像冻结端在两次快照之间仍有正常动画节奏；
		/// 只调用 EffectSystem.Update/ProcessDeleteQueue（只消耗呈现随机流），不修改任何模拟字段与逻辑随机流。
		/// 返回值：实际推进的表现帧数（上限 MaxPresentationCatchUpFrames）。
		/// </summary>
		public static int CatchUpPresentation(object theBoard, int theFrames)
		{
			Board board = theBoard as Board;
			if (board == null || board.mApp == null || board.mApp.mEffectSystem == null) return 0;
			return CatchUpEffectSystem(board.mApp.mEffectSystem, theFrames);
		}

		/// <summary>对指定 EffectSystem 做表现补帧（供 CatchUpPresentation 与自检使用）。</summary>
		internal static int CatchUpEffectSystem(EffectSystem theEffects, int theFrames)
		{
			if (theEffects == null || theFrames <= 0) return 0;
			if (theEffects.mParticleHolder == null || theEffects.mTrailHolder == null
				|| theEffects.mReanimationHolder == null || theEffects.mAttachmentHolder == null) return 0;
			int count = theFrames > MaxPresentationCatchUpFrames ? MaxPresentationCatchUpFrames : theFrames;
			int done = 0;
			try
			{
				for (int i = 0; i < count; i++)
				{
					theEffects.Update();
					done++;
				}
				theEffects.ProcessDeleteQueue();
			}
			catch
			{
			}
			return done;
		}

		/// <summary>
		/// 锁步快照载入后重建 MOD 棋盘运行态：快照不含 MOD 存档段/私有运行态，等价于一张只有原生状态的新棋盘。
		/// 先丢弃棋盘级模拟服务状态（RNG 流/调度任务/状态槽，与 LoadFromFile 正常读档路径一致），再广播 LevelLoaded，
		/// 让按 LevelLoaded 重建棋盘运行态的 MOD（如第三方法术模组的绑定/时钟/自动施法）清空陈旧状态、与房主对齐。
		/// 异常隔离，绝不影响快照载入结果。
		/// </summary>
		private static void ResetModRuntimeForSnapshot(Board theBoard)
		{
			try { Lawn.Modding.ModSimulationRuntime.ResetBoard(theBoard); }
			catch (Exception ex) { try { Lawn.Modding.ModDiagnostics.Log("Coop", "snapshot mod sim reset failed: " + ex.Message); } catch { } }
			try { Lawn.Modding.ModLevelEventApi.RaiseLevelLoaded(theBoard); }
			catch (Exception ex) { try { Lawn.Modding.ModDiagnostics.Log("Coop", "snapshot level-loaded notify failed: " + ex.Message); } catch { } }
		}

		// ================= 客户端输入拦截与语义转换 =================
		private static Plant PlantAt(Board theBoard, int theIndex)
		{
			if (theBoard == null || theBoard.mPlants == null || theIndex < 0 || theIndex >= theBoard.mPlants.Count) return null;
			return theBoard.mPlants[theIndex];
		}

		/// <summary>打僵尸关卡：确保光标锤子重动画存在（读档/快照载入后 mReanimCursorID 可能为空或已失活）。</summary>
		private static void EnsureHammerCursorReanim(Board theBoard)
		{
			if (theBoard == null || theBoard.mApp == null || theBoard.mCursorObject == null) return;
			CursorObject cursor = theBoard.mCursorObject;
			if (cursor.mReanimCursorID != null && theBoard.mApp.ReanimationTryToGet(cursor.mReanimCursorID) != null) return;
			try
			{
				ReanimatorXnaHelpers.ReanimatorEnsureDefinitionLoaded(ReanimationType.REANIM_HAMMER, true);
				Reanimation reanim = theBoard.mApp.AddReanimation(-25f, 16f, 0, ReanimationType.REANIM_HAMMER);
				if (reanim == null) return;
				reanim.mIsAttachment = true;
				reanim.PlayReanim(GlobalMembersReanimIds.ReanimTrackId_anim_whack_zombie, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 0, 24f);
				reanim.mAnimTime = 1f;
				cursor.mReanimCursorID = theBoard.mApp.ReanimationGetID(reanim);
			}
			catch { }
		}

		private static void ApplyLocalCursor(Board theBoard)
		{
			if (theBoard == null || theBoard.mCursorObject == null) return;
			CursorObject cursor = theBoard.mCursorObject;
			// 本地手套抓取态（禅境花园）：PLANT_FROM_GLOVE + 抓取中的植物。
			if (sGlovePlantIndex >= 0)
			{
				Plant grabbed = PlantAt(theBoard, sGlovePlantIndex);
				if (grabbed != null && !grabbed.mDead)
				{
					cursor.mCursorType = CursorType.CURSOR_TYPE_PLANT_FROM_GLOVE;
					cursor.mType = grabbed.mSeedType;
					cursor.mImitaterType = grabbed.mImitaterType;
					cursor.mSeedBankIndex = -1;
					cursor.mCobCannonPlantID = null;
					cursor.mGlovePlantID = grabbed;
					return;
				}
				sGlovePlantIndex = -1;
			}
			// 本地玉米加农炮瞄准态：COBCANNON_TARGET + 瞄准中的植物。
			if (sCobCannonPlantIndex >= 0)
			{
				Plant cob = PlantAt(theBoard, sCobCannonPlantIndex);
				if (cob != null && !cob.mDead && cob.mState == PlantState.STATE_COBCANNON_READY)
				{
					cursor.mCursorType = CursorType.CURSOR_TYPE_COBCANNON_TARGET;
					cursor.mType = SeedType.SEED_NONE;
					cursor.mImitaterType = SeedType.SEED_NONE;
					cursor.mSeedBankIndex = -1;
					cursor.mCobCannonPlantID = cob;
					cursor.mGlovePlantID = null;
					return;
				}
				sCobCannonPlantIndex = -1;
			}
			cursor.mCobCannonPlantID = null;
			cursor.mGlovePlantID = null;
			if (sShovelSelected)
			{
				cursor.mCursorType = CursorType.CURSOR_TYPE_SHOVEL;
				cursor.mType = SeedType.SEED_NONE;
				cursor.mImitaterType = SeedType.SEED_NONE;
				cursor.mSeedBankIndex = -1;
				return;
			}
			if (sGloveSelected)
			{
				cursor.mCursorType = CursorType.CURSOR_TYPE_GLOVE;
				cursor.mType = SeedType.SEED_NONE;
				cursor.mImitaterType = SeedType.SEED_NONE;
				cursor.mSeedBankIndex = -1;
				return;
			}
			if (sSelectedBank >= 0 && theBoard.mSeedBank != null && sSelectedBank < theBoard.mSeedBank.mNumPackets)
			{
				SeedPacket packet = theBoard.mSeedBank.mSeedPackets[sSelectedBank];
				if (packet != null && packet.mPacketType != SeedType.SEED_NONE && packet.mActive)
				{
					cursor.mCursorType = CursorType.CURSOR_TYPE_PLANT_FROM_BANK;
					cursor.mType = packet.mPacketType;
					cursor.mImitaterType = packet.mImitaterType;
					cursor.mSeedBankIndex = sSelectedBank;
					return;
				}
				sSelectedBank = -1;
			}
			cursor.mType = SeedType.SEED_NONE;
			cursor.mImitaterType = SeedType.SEED_NONE;
			cursor.mSeedBankIndex = -1;
			// 打僵尸关卡默认光标为锤子（与 Challenge.ClearCursor 一致；领奖落下后恢复普通）。
			if (theBoard.mApp != null && theBoard.mApp.IsWhackAZombieLevel() && !theBoard.HasLevelAwardDropped())
			{
				cursor.mCursorType = CursorType.CURSOR_TYPE_HAMMER;
				EnsureHammerCursorReanim(theBoard);
				return;
			}
			cursor.mCursorType = CursorType.CURSOR_TYPE_NORMAL;
		}

		private static void SetSelection(int theBank, bool theShovel)
		{
			sSelectedBank = theBank;
			sShovelSelected = theShovel;
			sGloveSelected = false;
			sGlovePlantIndex = -1;
			sCobCannonPlantIndex = -1;
		}

		private static void EmitAction(string theType, string thePayload)
		{
			Action<string, string> handler = ClientAction;
			if (handler == null) return;
			try { handler(theType, thePayload); } catch { }
		}

		/// <summary>
		/// 房主权威（非锁步）模式：每帧推进本地长按判定（按真实时间折算逻辑 tick，10ms=1 tick）。
		/// 锁步模式改由 StepLockstep 每个逻辑 tick 调用 AdvanceLocalLongPress(board, 1)，保证与原生 LongPressTicks 对齐。
		/// </summary>
		public static void AdvanceLocalInput(object theBoard)
		{
			if (sPressKind == LocalPressKind.None) return;
			long now = Environment.TickCount64;
			long last = sLastLocalInputAdvanceMs;
			sLastLocalInputAdvanceMs = now;
			if (last <= 0) return;
			long delta = now - last;
			if (delta <= 0) return;
			if (delta > 200) delta = 200;
			int ticks = (int)(delta / 10);
			if (ticks <= 0) return;
			AdvanceLocalLongPress(theBoard as Board, ticks);
		}

		/// <summary>
		/// 推进本地长按状态机（仅本地输入态，不写入模拟状态）：累计逻辑 tick，达到官方 LongPressTicks 时发出一条语义命令：
		/// 多形态卡槽 -> form_bank {"bank","to"}；多形态植物 -> form_plant {"plant","to"}；之后松手不再执行短按语义。
		/// 按压对象失效（卡槽/植物被移除、不再是多形态、鼠标已松开）则取消本次按压。
		/// </summary>
		private static void AdvanceLocalLongPress(Board theBoard, int theTicks)
		{
			if (sPressKind == LocalPressKind.None || theBoard == null || theTicks <= 0) return;
			if (!sMirror && !sHostCapture) { ResetPress(); return; }
			try
			{
				// 兜底：鼠标键实际已松开（如丢失 MouseUp）时取消按压，避免长按在松手后仍触发。
				if (theBoard.mApp != null && theBoard.mApp.mWidgetManager != null
					&& (theBoard.mApp.mWidgetManager.mDownButtons & 1) == 0)
				{
					ResetPress();
					return;
				}
			}
			catch { }
			if (sPressKind == LocalPressKind.SeedBankForm)
			{
				SeedBank bank = theBoard.mSeedBank;
				if (bank == null || bank.mSeedPackets == null || sPressIndex < 0 || sPressIndex >= bank.mNumPackets || sPressIndex >= bank.mSeedPackets.Length)
				{
					ResetPress();
					return;
				}
				SeedPacket packet = bank.mSeedPackets[sPressIndex];
				if (packet == null || packet.mPacketType == SeedType.SEED_NONE
					|| (theBoard.mApp != null && theBoard.mApp.IsSlotMachineLevel()))
				{
					ResetPress();
					return;
				}
				int seedId = packet.mPacketType == SeedType.SEED_IMITATER && packet.mImitaterType != SeedType.SEED_NONE
					? (int)packet.mImitaterType : (int)packet.mPacketType;
				if (!ModContentRegistry.HasMultiplePlantFormsForSeed(seedId))
				{
					ResetPress();
					return;
				}
				if (sPressLongFired) return;
				sPressTicks += theTicks;
				if (sPressTicks >= ModPlantFormSwitch.LongPressTicks)
				{
					sPressLongFired = true;
					int to = ModContentRegistry.CycleSeedBankEntryForm(seedId, packet.mModEntryFormIndex);
					EmitAction("form_bank", "{\"bank\":" + sPressIndex + ",\"to\":" + to + "}");
				}
				return;
			}
			if (sPressKind == LocalPressKind.PlantForm)
			{
				Plant plant = PlantAt(theBoard, sPressIndex);
				if (plant == null || plant.mDead || !ModContentRegistry.HasMultiplePlantForms(plant))
				{
					ResetPress();
					return;
				}
				if (sPressLongFired) return;
				sPressTicks += theTicks;
				if (sPressTicks >= ModPlantFormSwitch.LongPressTicks)
				{
					sPressLongFired = true;
					int to = ModContentRegistry.GetLongPressNextFormIndex((int)plant.mSeedType, plant.mModFormIndex);
					EmitAction("form_plant", "{\"plant\":" + sPressIndex + ",\"to\":" + to + "}");
				}
			}
		}

		/// <summary>
		/// 由 Board.MouseUp 在输入捕获模式下调用：结束本地长按按压。
		/// 多形态卡槽：阈值前松手=原版短按选卡（同卡取消）；达到长按后松手不选卡（与关卡内卡槽长按语义一致）。
		/// 多形态植物：短按无操作、长按已发命令，松手仅清本地按压状态。
		/// 返回 true 表示本次 MouseUp 已被长按状态机消费（不再交由原生 MouseUp）。
		/// </summary>
		internal static bool TryHandleClientMouseUp(Board theBoard, int theX, int theY, int theClickCount)
		{
			if (theBoard == null || (!sMirror && !sHostCapture)) return false;
			try
			{
				if (sPressKind == LocalPressKind.SeedBankForm)
				{
					int bankSlot = sPressIndex;
					bool wasLong = sPressLongFired;
					ResetPress();
					if (!wasLong && theBoard.mSeedBank != null && theBoard.mSeedBank.mSeedPackets != null
						&& bankSlot >= 0 && bankSlot < theBoard.mSeedBank.mNumPackets && bankSlot < theBoard.mSeedBank.mSeedPackets.Length)
					{
						SeedPacket packet = theBoard.mSeedBank.mSeedPackets[bankSlot];
						if (packet != null && packet.mPacketType != SeedType.SEED_NONE)
						{
							if (sSelectedBank == bankSlot && !sShovelSelected) SetSelection(-1, false);
							else SetSelection(bankSlot, false);
							ApplyLocalCursor(theBoard);
						}
					}
					return true;
				}
				if (sPressKind == LocalPressKind.PlantForm)
				{
					ResetPress();
					return true;
				}
			}
			catch { }
			return false;
		}

		/// <summary>由 Board.MouseDown 在镜像端或房主命令捕获模式下调用；把点击/长按起点翻译为本地选卡/工具选择或语义命令（plant/shovel/collect/cobcannon/hammer/glove/form_bank/form_plant）。</summary>
		internal static bool TryHandleClientMouseDown(Board theBoard, int theX, int theY, int theClickCount)
		{
			if (theBoard == null || (!sMirror && !sHostCapture)) return false;
			try
			{
				theBoard.mLastToolX = theX;
				theBoard.mLastToolY = theY;
				if (theBoard.mCursorObject != null)
				{
					theBoard.mCursorObject.mX = theX;
					theBoard.mCursorObject.mY = theY;
				}
				if (theClickCount < 0) { ResetPress(); return true; }
				if (theBoard.mApp == null || theBoard.mApp.mGameScene != GameScenes.SCENE_PLAYING) { ResetPress(); return true; }
				if (theBoard.mLevelComplete || theBoard.mBoardFadeOutCounter >= 0) { ResetPress(); return true; }
				// 新的一次按下会取代尚未结束的本地按压（例如丢失 MouseUp 时的残留）。
				if (sPressKind != LocalPressKind.None) { ResetPress(); }

				// 1) 种子卡槽点击（直接命中，避免 Board.MouseHitTest 改动本地光标）。
				HitResult hit;
				if (theBoard.mSeedBank != null && theBoard.mSeedBank.MouseHitTest(theX, theY, out hit)
					&& hit.mObjectType == GameObjectType.OBJECT_TYPE_SEEDPACKET && hit.mObject is SeedPacket)
				{
					SeedPacket packet = (SeedPacket)hit.mObject;
					// 多形态卡槽：延迟到松手判定——短按选卡（阈值前松手），长按循环入场形态（form_bank）。
					int formSeed = packet.mPacketType == SeedType.SEED_IMITATER && packet.mImitaterType != SeedType.SEED_NONE
						? (int)packet.mImitaterType : (int)packet.mPacketType;
					if (!theBoard.mApp.IsSlotMachineLevel() && ModContentRegistry.HasMultiplePlantFormsForSeed(formSeed))
					{
						int bankSlot = -1;
						if (theBoard.mSeedBank.mSeedPackets != null) bankSlot = Array.IndexOf(theBoard.mSeedBank.mSeedPackets, packet);
						if (bankSlot < 0) bankSlot = packet.mIndex;
						BeginLocalPress(LocalPressKind.SeedBankForm, bankSlot);
						return true;
					}
					if (sSelectedBank == packet.mIndex && !sShovelSelected) SetSelection(-1, false);
					else SetSelection(packet.mIndex, false);
					ApplyLocalCursor(theBoard);
					return true;
				}

				// 2) 其余命中：Board.MouseHitTest 在未点中卡槽时不会改动光标。
				bool hasHit = theBoard.MouseHitTest(theX, theY, out hit, false);
				GameObjectType hitType = hasHit ? hit.mObjectType : GameObjectType.OBJECT_TYPE_NONE;
				bool whackLevel = theBoard.mApp.IsWhackAZombieLevel();
				bool zenGarden = theBoard.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_ZEN_GARDEN;

				if (hitType == GameObjectType.OBJECT_TYPE_SHOVEL)
				{
					if (sShovelSelected) SetSelection(-1, false);
					else SetSelection(-1, true);
					ApplyLocalCursor(theBoard);
					return true;
				}
				if (hitType == GameObjectType.OBJECT_TYPE_GLOVE)
				{
					bool next = !sGloveSelected;
					SetSelection(-1, false);
					sGloveSelected = next;
					ApplyLocalCursor(theBoard);
					return true;
				}
				if (hitType == GameObjectType.OBJECT_TYPE_COIN && hit.mObject is Coin)
				{
					Coin coin = (Coin)hit.mObject;
					EmitAction("collect", "{\"i\":" + theBoard.mCoins.IndexOf(coin) + ",\"type\":" + (int)coin.mType
						+ ",\"x\":" + coin.mX + ",\"y\":" + coin.mY + "}");
					return true;
				}

				// 3) 打僵尸关卡：锤子敲击（原版任意左键命中空地时调用 MouseDownWhackAZombie，这里统一发 hammer 命令）。
				if (whackLevel && !theBoard.HasLevelAwardDropped() && hitType == GameObjectType.OBJECT_TYPE_NONE
					&& !sShovelSelected && sSelectedBank < 0 && !sGloveSelected && sGlovePlantIndex < 0)
				{
					EmitAction("hammer", "{\"x\":" + theX + ",\"y\":" + theY + "}");
					return true;
				}

				// 4) 禅境花园手套抓取态：点击目标格 -> 发出 glove 移动命令；无效目标取消抓取。
				if (sGlovePlantIndex >= 0)
				{
					Plant grabbed = PlantAt(theBoard, sGlovePlantIndex);
					if (grabbed == null || grabbed.mDead || !zenGarden)
					{
						sGlovePlantIndex = -1;
						ApplyLocalCursor(theBoard);
						return true;
					}
					int gpx = (int)((float)theX * Constants.IS);
					int gpy = (int)((float)theY * Constants.IS);
					int gx = theBoard.PixelToGridX(gpx, gpy);
					int gy = theBoard.PixelToGridY(gpx, gpy);
					if (gx < 0 || gx >= Constants.MOD_MAX_GRIDSIZEX || gy < 0 || gy >= Constants.MOD_MAX_GRIDSIZEY
						|| (gx == grabbed.mPlantCol && gy == grabbed.mRow)
						|| theBoard.GetTopPlantAt(gx, gy, PlantPriority.TOPPLANT_ANY) != null)
					{
						sGlovePlantIndex = -1;
						ApplyLocalCursor(theBoard);
						return true;
					}
					int plantIndex = sGlovePlantIndex;
					int fromCol = grabbed.mPlantCol;
					int fromRow = grabbed.mRow;
					sGlovePlantIndex = -1;
					ApplyLocalCursor(theBoard);
					EmitAction("glove", "{\"plant\":" + plantIndex + ",\"fromCol\":" + fromCol + ",\"fromRow\":" + fromRow
						+ ",\"toCol\":" + gx + ",\"toRow\":" + gy + "}");
					return true;
				}

				// 5) 玉米加农炮瞄准态：点击草坪目标点 -> 发出 cobcannon 发射命令。
				if (sCobCannonPlantIndex >= 0)
				{
					Plant cob = PlantAt(theBoard, sCobCannonPlantIndex);
					if (cob == null || cob.mDead || cob.mState != PlantState.STATE_COBCANNON_READY)
					{
						sCobCannonPlantIndex = -1;
						ApplyLocalCursor(theBoard);
						return true;
					}
					int cpx = (int)((float)theX * Constants.IS);
					int cpy = (int)((float)theY * Constants.IS);
					int cmaxX = Constants.LAWN_XMIN + theBoard.ActiveGridCols * 80;
					int cmaxY = Constants.LAWN_YMIN + theBoard.ActiveGridRows * 100;
					bool inLawnTarget = cpx >= Constants.LAWN_XMIN && cpx < cmaxX && cpy >= Constants.LAWN_YMIN && cpy < cmaxY;
					if (!inLawnTarget)
					{
						sCobCannonPlantIndex = -1;
						ApplyLocalCursor(theBoard);
						return true;
					}
					int cobIndex = sCobCannonPlantIndex;
					sCobCannonPlantIndex = -1;
					ApplyLocalCursor(theBoard);
					EmitAction("cobcannon", "{\"plant\":" + cobIndex + ",\"x\":" + theX + ",\"y\":" + theY + "}");
					return true;
				}

				// 6) 未选卡/铲子/手套时点植物：
				//    - 多形态植物：按下进入本地长按判定（短按不切换不触发 OnClick；长按达到阈值发 form_plant 命令）；
				//    - 就绪的玉米加农炮：进入本地瞄准态（对应原生 Plant.MouseDown → COBCANNON_TARGET）。
				if (!sShovelSelected && sSelectedBank < 0 && !sGloveSelected && sGlovePlantIndex < 0 && hitType == GameObjectType.OBJECT_TYPE_PLANT && hit.mObject is Plant)
				{
					Plant clicked = (Plant)hit.mObject;
					if (!clicked.mDead && !clicked.mMindControlled && theBoard.mPlants != null)
					{
						if (ModContentRegistry.HasMultiplePlantForms(clicked))
						{
							int formIdx = theBoard.mPlants.IndexOf(clicked);
							if (formIdx >= 0)
							{
								BeginLocalPress(LocalPressKind.PlantForm, formIdx);
								return true;
							}
						}
						if (clicked.mState == PlantState.STATE_COBCANNON_READY)
						{
							int idx = theBoard.mPlants.IndexOf(clicked);
							if (idx >= 0)
							{
								sCobCannonPlantIndex = idx;
								ApplyLocalCursor(theBoard);
								return true;
							}
						}
					}
				}

				// 7) 禅境花园：手套选中后点击盆栽植物 -> 本地抓取态（对应原生 ZenGarden.MouseDownWithTool GLOVE → PLANT_FROM_GLOVE）。
				if (sGloveSelected && zenGarden)
				{
					Plant plant = hit.mObject as Plant;
					if (hitType == GameObjectType.OBJECT_TYPE_PLANT && plant != null && !plant.mDead && plant.mPottedPlantIndex != -1 && theBoard.mPlants != null)
					{
						int idx = theBoard.mPlants.IndexOf(plant);
						if (idx >= 0)
						{
							sGlovePlantIndex = idx;
							sGloveSelected = false;
							ApplyLocalCursor(theBoard);
							return true;
						}
					}
					sGloveSelected = false;
					ApplyLocalCursor(theBoard);
					return true;
				}

				bool hasSelection = sShovelSelected || sSelectedBank >= 0;
				if (!hasSelection) return true;

				SeedType seed = SeedType.SEED_NONE;
				if (sSelectedBank >= 0 && theBoard.mSeedBank != null && sSelectedBank < theBoard.mSeedBank.mNumPackets)
				{
					SeedPacket packet = theBoard.mSeedBank.mSeedPackets[sSelectedBank];
					if (packet != null) seed = packet.mPacketType == SeedType.SEED_IMITATER && packet.mImitaterType != SeedType.SEED_NONE ? packet.mImitaterType : packet.mPacketType;
				}
				int px = (int)((float)theX * Constants.IS);
				int py = (int)((float)theY * Constants.IS);
				int designMaxX = Constants.LAWN_XMIN + theBoard.ActiveGridCols * 80;
				int designMaxY = Constants.LAWN_YMIN + theBoard.ActiveGridRows * 100;
				bool inLawn = px >= Constants.LAWN_XMIN && px < designMaxX && py >= Constants.LAWN_YMIN && py < designMaxY;
				if (!inLawn)
				{
					SetSelection(-1, false);
					ApplyLocalCursor(theBoard);
					return true;
				}
				int gridX = theBoard.PixelToGridX(px, py);
				int gridY = theBoard.PixelToGridY(px, py);
				if (gridX < 0 || gridX >= theBoard.ActiveGridCols || gridY < 0 || gridY >= theBoard.ActiveGridRows)
				{
					SetSelection(-1, false);
					ApplyLocalCursor(theBoard);
					return true;
				}
				if (sShovelSelected)
				{
					SetSelection(-1, false);
					ApplyLocalCursor(theBoard);
					EmitAction("shovel", "{\"row\":" + gridY + ",\"col\":" + gridX + "}");
					return true;
				}
				int bank = sSelectedBank;
				SetSelection(-1, false);
				ApplyLocalCursor(theBoard);
				EmitAction("plant", "{\"bank\":" + bank + ",\"seed\":" + (int)seed + ",\"row\":" + gridY + ",\"col\":" + gridX + "}");
				return true;
			}
			catch
			{
				return true;
			}
		}

		// ================= 房主语义操作应用（主线程） =================
		private static void PlantingPixelForCell(Board theBoard, int theRow, int theCol, SeedType theSeed, out int theWidgetX, out int theWidgetY)
		{
			int designX = theBoard.GridToPixelX(theCol, theRow) + 40;
			int designY = theBoard.GridToPixelY(theCol, theRow) + 50;
			int offset = 0;
			if (Plant.IsFlying(theSeed) || theSeed == SeedType.SEED_GRAVEBUSTER) offset += 15;
			if (theSeed == SeedType.SEED_SPIKEWEED || theSeed == SeedType.SEED_SPIKEROCK) offset -= 15;
			designY -= offset;
			theWidgetX = (int)((float)designX * Constants.S);
			theWidgetY = (int)((float)designY * Constants.S);
		}

		public static bool ApplyPlantCommand(object theBoardObj, int theBank, int theSeed, int theRow, int theCol, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			if (board.mSeedBank == null || theBank < 0 || theBank >= board.mSeedBank.mNumPackets) { theError = "bad_bank"; return false; }
			SeedPacket packet = board.mSeedBank.mSeedPackets[theBank];
			if (packet == null || packet.mPacketType == SeedType.SEED_NONE) { theError = "empty_packet"; return false; }
			if ((int)packet.mPacketType != theSeed) { theError = "packet_mismatch"; return false; }
			SeedType effective = packet.mPacketType == SeedType.SEED_IMITATER && packet.mImitaterType != SeedType.SEED_NONE ? packet.mImitaterType : packet.mPacketType;
			if (!packet.CanPickUp()) { theError = "packet_not_ready"; return false; }
			if (theRow < 0 || theRow >= board.ActiveGridRows || theCol < 0 || theCol >= board.ActiveGridCols) { theError = "bad_cell"; return false; }
			PlantingReason reason = board.CanPlantAt(theCol, theRow, effective);
			if (reason != PlantingReason.PLANTING_OK) { theError = "cannot_plant_" + reason; return false; }

			packet.SelectPacketOnClick();
			if (board.mCursorObject == null || board.mCursorObject.mCursorType != CursorType.CURSOR_TYPE_PLANT_FROM_BANK
				|| board.mCursorObject.mSeedBankIndex != theBank)
			{
				theError = "select_failed";
				board.ClearCursor();
				return false;
			}
			int wx, wy;
			PlantingPixelForCell(board, theRow, theCol, effective, out wx, out wy);
			board.MouseUpWithPlant(wx, wy, 0);
			if (board.mCursorObject != null && board.mCursorObject.mCursorType == CursorType.CURSOR_TYPE_PLANT_FROM_BANK)
			{
				theError = "plant_failed";
				board.ClearCursor();
				return false;
			}
			return true;
		}

		public static bool ApplyShovelCommand(object theBoardObj, int theRow, int theCol, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			if (theRow < 0 || theRow >= board.ActiveGridRows || theCol < 0 || theCol >= board.ActiveGridCols) { theError = "bad_cell"; return false; }
			int wx, wy;
			PlantingPixelForCell(board, theRow, theCol, SeedType.SEED_NONE, out wx, out wy);
			HitResult hit = board.ToolHitTest(wx, wy, false);
			Plant plant = hit.mObject as Plant;
			if (hit.mObjectType != GameObjectType.OBJECT_TYPE_PLANT || plant == null || plant.mDead) { theError = "no_plant"; return false; }
			if (plant.mMindControlled) { theError = "mind_controlled"; return false; }
			if (board.mCursorObject != null)
			{
				board.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_SHOVEL;
				board.mCursorObject.mType = SeedType.SEED_NONE;
			}
			board.MouseDownWithTool(wx, wy, 1, CursorType.CURSOR_TYPE_SHOVEL, false);
			if (!plant.mDead) { theError = "shovel_failed"; board.ClearCursor(); return false; }
			return true;
		}

		public static bool ApplyCollectCommand(object theBoardObj, int theCoinIndex, int theCoinType, int theCoinX, int theCoinY, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			Coin coin = null;
			if (theCoinIndex >= 0 && theCoinIndex < board.mCoins.Count)
			{
				Coin candidate = board.mCoins[theCoinIndex];
				if (candidate != null && !candidate.mDead && (int)candidate.mType == theCoinType) coin = candidate;
			}
			if (coin == null)
			{
				float best = 1e9f;
				for (int i = 0; i < board.mCoins.Count; i++)
				{
					Coin c = board.mCoins[i];
					if (c == null || c.mDead || (int)c.mType != theCoinType) continue;
					float dx = c.mX - theCoinX;
					float dy = c.mY - theCoinY;
					float dist = dx * dx + dy * dy;
					if (dist < best) { best = dist; coin = c; }
				}
				if (coin != null && best > 140f * 140f) coin = null;
			}
			if (coin == null) { theError = "coin_missing"; return false; }
			if (coin.mIsBeingCollected) { theError = "coin_collecting"; return false; }
			coin.MouseDown(0, 0, 0);
			if (!coin.mIsBeingCollected && !coin.mDead)
			{
				// 部分金币（如小阳光）Collect 直接标记；再次确认状态。
				if (board.mSunMoney == 0 && coin.mType == CoinType.COIN_SUN) { theError = "collect_failed"; return false; }
			}
			return true;
		}

		// ================= 特殊工具语义操作（玉米加农炮 / 锤子 / 手套） =================
		/// <summary>
		/// 玉米加农炮发射命令：payload {"plant": mPlants 索引, "x": 目标原始 X, "y": 目标原始 Y}。
		/// 双端走同一原生路径：设置 COBCANNON_TARGET 光标与 mCobCannonPlantID，清零本地瞄准延迟计数后调用
		/// Board.MouseDownCobcannonFire → Plant.CobCannonFire（植物状态、目标坐标、发射计数全部由原生逻辑写入，哈希一致）。
		/// 本地输入先进入本地瞄准态（光标/待提交状态，不入哈希），真正开火时才发命令。
		/// </summary>
		public static bool ApplyCobCannonCommand(object theBoardObj, int thePlantIndex, int theX, int theY, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			Plant plant = PlantAt(board, thePlantIndex);
			if (plant == null || plant.mDead) { theError = "no_plant"; return false; }
			if (plant.mState != PlantState.STATE_COBCANNON_READY) { theError = "cobcannon_not_ready"; return false; }
			if (board.mCursorObject == null) { theError = "no_cursor"; return false; }
			if (board.mCursorObject.mCursorType == CursorType.CURSOR_TYPE_PLANT_FROM_DUPLICATOR) { theError = "cursor_busy"; return false; }
			board.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_COBCANNON_TARGET;
			board.mCursorObject.mType = SeedType.SEED_NONE;
			board.mCursorObject.mImitaterType = SeedType.SEED_NONE;
			board.mCursorObject.mSeedBankIndex = -1;
			board.mCursorObject.mGlovePlantID = null;
			board.mCursorObject.mCobCannonPlantID = plant;
			// 命令在应用当帧直接开火，跳过本地瞄准延迟门限（该门限只用于防误触本地鼠标点击；双端写入同一组字段保证状态一致）。
			board.mCobCannonCursorDelayCounter = 0;
			board.mCobCannonMouseX = theX;
			board.mCobCannonMouseY = theY;
			board.MouseDownCobcannonFire(theX, theY, 0);
			if (plant.mState != PlantState.STATE_COBCANNON_FIRING)
			{
				theError = "cobcannon_fire_failed";
				try { board.ClearCursor(); } catch { }
				return false;
			}
			return true;
		}

		/// <summary>
		/// 锤子敲击命令（打僵尸关卡）：payload {"x","y"} 为 Board.MouseDown 原始坐标。
		/// 双端调用 Challenge.MouseDownWhackAZombie（取圆/矩形重叠中渲染序最大的未死僵尸；有盔甲扣盔甲，否则击杀并掉落），
		/// 锤子重动画缺失时先重建光标重动画，避免读档/快照载入后空引用。
		/// </summary>
		public static bool ApplyHammerCommand(object theBoardObj, int theX, int theY, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			if (!board.mApp.IsWhackAZombieLevel()) { theError = "not_whack_a_zombie"; return false; }
			if (board.mChallenge == null || board.mCursorObject == null) { theError = "no_cursor"; return false; }
			if (board.HasLevelAwardDropped()) { theError = "level_award_dropped"; return false; }
			board.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_HAMMER;
			board.mCursorObject.mType = SeedType.SEED_NONE;
			board.mCursorObject.mSeedBankIndex = -1;
			EnsureHammerCursorReanim(board);
			if (board.mApp.ReanimationTryToGet(board.mCursorObject.mReanimCursorID) == null) { theError = "hammer_reanim_missing"; return false; }
			board.mChallenge.MouseDownWhackAZombie(theX, theY);
			return true;
		}

		/// <summary>
		/// 手套移动命令（禅境花园）：payload {"plant": mPlants 索引, "fromCol","fromRow","toCol","toRow"}。
		/// 原子完成“抓取 + 放下”：校验源植物/花盆/目标格后调用 ZenGarden.MovePlant（更新坐标/行列/花盆/种植特效）；
		/// 中间抓取态只存在于本地光标（mGloveGrabbed 在双端始终为 false），不进入共享模拟状态。
		/// </summary>
		public static bool ApplyGloveCommand(object theBoardObj, int thePlantIndex, int theFromCol, int theFromRow, int theToCol, int theToRow, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			if (board.mApp.mGameMode != GameMode.GAMEMODE_CHALLENGE_ZEN_GARDEN || board.mApp.mZenGarden == null) { theError = "not_zen_garden"; return false; }
			Plant plant = PlantAt(board, thePlantIndex);
			if (plant == null || plant.mDead) { theError = "no_plant"; return false; }
			if (plant.mPottedPlantIndex == -1) { theError = "not_potted"; return false; }
			if (plant.mPlantCol != theFromCol || plant.mRow != theFromRow) { theError = "source_mismatch"; return false; }
			if (theToCol < 0 || theToCol >= Constants.MOD_MAX_GRIDSIZEX || theToRow < 0 || theToRow >= Constants.MOD_MAX_GRIDSIZEY) { theError = "bad_cell"; return false; }
			if (theToCol == theFromCol && theToRow == theFromRow) { theError = "same_cell"; return false; }
			if (board.GetTopPlantAt(theToCol, theToRow, PlantPriority.TOPPLANT_ANY) != null) { theError = "target_occupied"; return false; }
			plant.mGloveGrabbed = false;
			board.mApp.mZenGarden.MovePlant(plant, theToCol, theToRow);
			if (plant.mPlantCol != theToCol || plant.mRow != theToRow)
			{
				theError = "move_failed";
				return false;
			}
			return true;
		}

		// ================= 长按输入（植物形态切换）语义操作 =================
		/// <summary>
		/// 关卡内长按卡槽命令：payload {"bank": 卡槽数组索引, "to": 触发时长按将循环到的入场形态索引}。
		/// 双端调用 SeedPacket.HandleModBankLongPress（只修改该卡槽的 mModEntryFormIndex，影响之后从该槽种下的植物）；
		/// 先校验 to 与按当前状态计算的 CycleSeedBankEntryForm 一致，避免两端状态漂移时把错误形态写入不同卡槽。
		/// </summary>
		public static bool ApplyFormBankCommand(object theBoardObj, int theBank, int theTargetForm, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			SeedBank bank = board.mSeedBank;
			if (bank == null || bank.mSeedPackets == null || theBank < 0 || theBank >= bank.mNumPackets || theBank >= bank.mSeedPackets.Length) { theError = "bad_bank"; return false; }
			SeedPacket packet = bank.mSeedPackets[theBank];
			if (packet == null || packet.mPacketType == SeedType.SEED_NONE) { theError = "empty_packet"; return false; }
			if (board.mApp.IsSlotMachineLevel()) { theError = "slot_machine"; return false; }
			int seedId = packet.mPacketType == SeedType.SEED_IMITATER && packet.mImitaterType != SeedType.SEED_NONE
				? (int)packet.mImitaterType : (int)packet.mPacketType;
			if (!ModContentRegistry.HasMultiplePlantFormsForSeed(seedId)) { theError = "forms_disabled"; return false; }
			int next = ModContentRegistry.CycleSeedBankEntryForm(seedId, packet.mModEntryFormIndex);
			if (theTargetForm != next) { theError = "form_target_mismatch"; return false; }
			packet.HandleModBankLongPress();
			return true;
		}

		/// <summary>
		/// 长按已种下植物命令：payload {"plant": mPlants 索引, "to": 触发时长按将切换到的形态索引}。
		/// 双端调用 ModContentRegistry.HandlePlantLongPress（遵守目标形态冷却/阳光，触发 OnFormExit/OnFormEnter/OnClick 与 PlantFormChanged）；
		/// 先校验 to 与当前形态计算出的下一长按形态一致。冷却/阳光不足等被形态系统拒绝的结果两端一致（命令仍算已消费）。
		/// </summary>
		public static bool ApplyFormPlantCommand(object theBoardObj, int thePlantIndex, int theTargetForm, out string theError)
		{
			theError = null;
			Board board = theBoardObj as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (board.mPaused || board.mApp == null || board.mApp.mGameScene != GameScenes.SCENE_PLAYING) { theError = "not_playing"; return false; }
			Plant plant = PlantAt(board, thePlantIndex);
			if (plant == null || plant.mDead) { theError = "no_plant"; return false; }
			if (!ModContentRegistry.HasMultiplePlantForms(plant)) { theError = "forms_disabled"; return false; }
			int current = plant.mModFormIndex;
			int next = ModContentRegistry.GetLongPressNextFormIndex((int)plant.mSeedType, current);
			if (theTargetForm != next) { theError = "form_target_mismatch"; return false; }
			if (!ModContentRegistry.HandlePlantLongPress(plant)) { theError = "forms_disabled"; return false; }
			return true;
		}
	}
}
