// ============================================================================
// 联机框架：真实 Board（原版关卡）房主权威镜像运行时。
// * 房主运行原版 Board 模拟；主线程以 Board.SaveToFile 抓取完整原生棋盘快照，
//   经 HostAuthoritative 会话下发给客户端。
// * 客户端保留真实 Board 实例，但自身原生模拟被冻结（mAdvancedPause），只接收并
//   LoadFromFile 房主快照；原生 MouseDown/MouseUp 被拦截，改为语义操作命令。
// * 本类只负责宿主侧 Board 读写与语义操作校验；网络、tick、玩家列表由 CoopBoard MOD 驱动。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public static class ModBoardCoopRuntime
	{
		public const string SnapshotPrefix = "b1:";

		internal static bool SuppressSaveHooks;
		internal static bool SuppressLoadHooks;

		/// <summary>客户端拦截原生点击后产生的语义操作：type = plant / shovel / collect，payload 为 JSON。</summary>
		public static event Action<string, string> ClientAction;

		private static volatile bool sMirror;
		private static int sSelectedBank = -1;
		private static bool sShovelSelected;

		public static bool IsMirror(object theBoard)
		{
			return sMirror && theBoard is Board;
		}

		public static void EnableMirror(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return;
			sMirror = true;
			sSelectedBank = -1;
			sShovelSelected = false;
			board.mAdvancedPause = true;
			board.mPaused = false;
			board.mIgnoreMouseUp = false;
			ApplyLocalCursor(board);
		}

		public static void DisableMirror(object theBoard)
		{
			sMirror = false;
			sSelectedBank = -1;
			sShovelSelected = false;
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
		/// <summary>主线程：把真实 Board 序列化为原生存档字节并 Base64 编码；不触发 MOD 存档钩子与排行榜副作用。</summary>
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
				Sexy.Buffer b = new Sexy.Buffer();
				if (!board.SaveToFile(b)) { theError = "board_save_failed"; return null; }
				// Buffer.GetDataLen() 只统计按位写入；Board 存档走 WriteLong/WriteByte 写入 MemoryStream。
				int len = (int)b.mData.Length;
				if (len <= 0) { theError = "board_save_empty"; return null; }
				byte[] bytes = b.mData.ToArray();
				theRawBytes = len;
				return SnapshotPrefix + Convert.ToBase64String(bytes);
			}
			catch (Exception ex)
			{
				theError = ex.GetType().Name + ": " + ex.Message;
				return null;
			}
			finally { SuppressSaveHooks = prev; }
		}

		/// <summary>主线程：把房主原生 Board 快照载入客户端真实 Board；不触发 MOD 读档钩子。</summary>
		public static bool ApplySnapshot(object theBoard, string theSnapshot, out int theRawBytes, out string theError)
		{
			theRawBytes = 0;
			theError = null;
			Board board = theBoard as Board;
			if (board == null) { theError = "no_board"; return false; }
			if (string.IsNullOrEmpty(theSnapshot) || !theSnapshot.StartsWith(SnapshotPrefix, StringComparison.Ordinal))
			{
				theError = "snapshot_prefix";
				return false;
			}
			byte[] raw;
			try { raw = Convert.FromBase64String(theSnapshot.Substring(SnapshotPrefix.Length)); }
			catch (Exception ex) { theError = "snapshot_base64: " + ex.Message; return false; }
			theRawBytes = raw.Length;
			bool prev = SuppressLoadHooks;
			SuppressLoadHooks = true;
			try
			{
				Sexy.Buffer b = new Sexy.Buffer();
				b.Data = raw;
				b.SeekFront();
				if (!board.LoadFromFile(b)) { theError = "board_load_failed"; return false; }
				// 镜像端必须保持冻结；快照不保存这两个字段。
				board.mAdvancedPause = true;
				board.mPaused = false;
				board.mIgnoreMouseUp = false;
				ApplyLocalCursor(board);
				return true;
			}
			catch (Exception ex)
			{
				theError = ex.GetType().Name + ": " + ex.Message;
				return false;
			}
			finally { SuppressLoadHooks = prev; }
		}

		// ================= 客户端输入拦截与语义转换 =================
		private static void ApplyLocalCursor(Board theBoard)
		{
			if (theBoard == null || theBoard.mCursorObject == null) return;
			if (sShovelSelected)
			{
				theBoard.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_SHOVEL;
				theBoard.mCursorObject.mType = SeedType.SEED_NONE;
				theBoard.mCursorObject.mSeedBankIndex = -1;
				return;
			}
			if (sSelectedBank >= 0 && theBoard.mSeedBank != null && sSelectedBank < theBoard.mSeedBank.mNumPackets)
			{
				SeedPacket packet = theBoard.mSeedBank.mSeedPackets[sSelectedBank];
				if (packet != null && packet.mPacketType != SeedType.SEED_NONE && packet.mActive)
				{
					theBoard.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_PLANT_FROM_BANK;
					theBoard.mCursorObject.mType = packet.mPacketType;
					theBoard.mCursorObject.mImitaterType = packet.mImitaterType;
					theBoard.mCursorObject.mSeedBankIndex = sSelectedBank;
					return;
				}
				sSelectedBank = -1;
			}
			theBoard.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_NORMAL;
			theBoard.mCursorObject.mType = SeedType.SEED_NONE;
			theBoard.mCursorObject.mImitaterType = SeedType.SEED_NONE;
			theBoard.mCursorObject.mSeedBankIndex = -1;
		}

		private static void SetSelection(int theBank, bool theShovel)
		{
			sSelectedBank = theBank;
			sShovelSelected = theShovel;
		}

		private static void EmitAction(string theType, string thePayload)
		{
			Action<string, string> handler = ClientAction;
			if (handler == null) return;
			try { handler(theType, thePayload); } catch { }
		}

		/// <summary>由 Board.MouseDown 在镜像端调用；把点击翻译为本地选卡或语义命令（plant/shovel/collect）。</summary>
		internal static bool TryHandleClientMouseDown(Board theBoard, int theX, int theY, int theClickCount)
		{
			if (!sMirror || theBoard == null) return false;
			try
			{
				theBoard.mLastToolX = theX;
				theBoard.mLastToolY = theY;
				if (theBoard.mCursorObject != null)
				{
					theBoard.mCursorObject.mX = theX;
					theBoard.mCursorObject.mY = theY;
				}
				if (theClickCount < 0) return true;
				if (theBoard.mApp == null || theBoard.mApp.mGameScene != GameScenes.SCENE_PLAYING) return true;
				if (theBoard.mLevelComplete || theBoard.mBoardFadeOutCounter >= 0) return true;

				// 1) 种子卡槽点击（直接命中，避免 Board.MouseHitTest 改动本地光标）。
				HitResult hit;
				if (theBoard.mSeedBank != null && theBoard.mSeedBank.MouseHitTest(theX, theY, out hit)
					&& hit.mObjectType == GameObjectType.OBJECT_TYPE_SEEDPACKET && hit.mObject is SeedPacket)
				{
					SeedPacket packet = (SeedPacket)hit.mObject;
					if (sSelectedBank == packet.mIndex && !sShovelSelected) SetSelection(-1, false);
					else SetSelection(packet.mIndex, false);
					ApplyLocalCursor(theBoard);
					return true;
				}

				// 2) 其余命中：Board.MouseHitTest 在未点中卡槽时不会改动光标。
				bool hasHit = theBoard.MouseHitTest(theX, theY, out hit, false);
				GameObjectType hitType = hasHit ? hit.mObjectType : GameObjectType.OBJECT_TYPE_NONE;

				if (hitType == GameObjectType.OBJECT_TYPE_SHOVEL)
				{
					if (sShovelSelected) SetSelection(-1, false);
					else SetSelection(-1, true);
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
	}
}
