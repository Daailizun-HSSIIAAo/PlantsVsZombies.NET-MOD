// ============================================================================
// 联机合作（真实 Board / 原版关卡）：mp_coop_demo:coop_board
// * 2-4 名玩家共同操作同一局真实《植物大战僵尸》关卡，不是 HUD 抽象棋盘。
// * 房主在真实 Board 上运行原版模拟；主线程周期抓取 Board 原生快照（Deflate 压缩 + Base64），
//   由 HostAuthoritative 同步模型下发给所有客户端。
// * 所有人的操作统一走同一条命令流：房主点击被捕获并翻译为语义命令提交会话（与客户端一样
//   在 InputDelay 个 tick 后应用），所有玩家按全局序号在同一 tick 应用到真实 Board；
//   棋盘层应用失败时房主回报 command_result，所有端收到提示。
//   命令：plant {bank,seed,row,col} / shovel {row,col} / collect {i,type,x,y} /
//         cobcannon {plant,x,y} / hammer {x,y} / glove {plant,fromCol,fromRow,toCol,toRow} /
//         form_bank {bank,to}（长按多形态卡槽）/ form_plant {plant,to}（长按多形态植物）。
// * 表现层存在感（presence，不参与模拟/哈希）：各端 ~20Hz 上报指针/选卡/铲子，房主中继，
//   用于在棋盘上显示队友指针与手持卡。
// * 房间发现：房主创建房间后在局域网 UDP 广播信标；加入方可浏览“局域网房间”或设置
//   地址/端口（保存在游戏目录 mp_coop_demo.json）。客户端支持断线自动重连与快照重同步。
// * 开局约定：所有玩家先进入同一关卡并等待开场结束；房主在 MOD 菜单点击“开始对局”。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using Lawn.Modding;
using Sexy;
using Sexy.TodLib;

namespace MpCoopDemo
{
	public static class CoopDemoMod
	{
		public const string ModId = "mp_coop_demo";
		public const string ModeId = "mp_coop_demo:coop_board";
		/// <summary>棋盘锁步模式：确定性锁步跑真实 Board，快照只用于开局/重连/中途加入/失配重同步。</summary>
		public const string LockstepModeId = "mp_coop_demo:coop_board_lockstep";
		public const string ModeVersion = "2.2.0";
		public const int DefaultPort = 27017;
		public const string HostAuthoritativeSyncModelId = "host_authoritative";
		public const string LockstepSyncModelId = "board_lockstep";

		private const int TickRate = 20;
		private const int LockstepTickRate = 100;
		private const int LockstepInputDelay = 4;
		private const int LockstepHashInterval = 25;
		private const int CaptureIntervalMs = 25;
		private const int PresenceIntervalMs = 50;
		private const int PresenceTtlMs = 2500;
		private const int ToastMs = 2500;
		private const int LanDialogRows = 5;

		private static bool sLoaded;
		private static readonly object sGate = new object();
		private static volatile MultiplayerSession sSession;
		private static Thread sPump;
		private static volatile bool sPumping;
		private static volatile bool sStartRequested;
		private static volatile string sPendingEndResult;
		private static volatile string sHostSnapshot = string.Empty;
		private static volatile int sHostSnapshotRaw;
		private static long sLastCaptureMs;
		private static volatile string sClientSnapshot = string.Empty;
		private static long sClientSnapshotTick = -1;
		private static long sAppliedClientTick = -1;
		private static volatile string sHashState = string.Empty;
		private static volatile string sLastError = string.Empty;
		private static volatile string sLastEvent = string.Empty;
		private static long sLastTick;
		private static int sCaptureCount;
		private static int sApplyCount;
		private static long sLastMirrorCatchUpMs;
		private static long sMirrorCatchUpAccumMs;
		private static int sApplyFailCount;
		private static int sRejectedCommands;
		private static int sAppliedCommands;
		private static int sOutcomeReported;
		private static int sOutcomeRejected;
		private static string sMirrorBoardKey = string.Empty;

		// ---- 锁步模式（主线程驱动会话 + 按 tick 步进真实 Board） ----
		private static volatile bool sMainThreadDriven;
		private static volatile bool sLockstepMode;
		private static long sLastMainUpdateMs;
		private static volatile string sPendingRestore;
		private static long sPendingRestoreTick = -1;
		private static int sBoardSteps;

		// ---- 房间地址设置（游戏目录 mp_coop_demo.json） ----
		private static bool sSettingsLoaded;
		private static volatile string sServerAddress = "127.0.0.1";
		private static volatile int sServerPort = DefaultPort;
		private static volatile string sDisplayName = string.Empty;

		// ---- 局域网发现 ----
		private static MultiplayerLanBeacon sBeacon;
		private static MultiplayerLanBrowser sBrowser;
		private static int sLanDialogHandle;
		private static long sLastBeaconUpdateMs;
		private static readonly List<MultiplayerLanRoom> sLanRows = new List<MultiplayerLanRoom>();

		// ---- 地址设置面板（叠加控件） ----
		private static bool sCfgOpen;
		private static int sCfgAddrInput, sCfgPortInput, sCfgSaveBtn, sCfgCancelBtn;
		private static string sCfgAddrText = string.Empty;
		private static string sCfgPortText = string.Empty;
		private static Action sUnsubHud;

		// ---- 存在感（远端指针 / 手持卡） ----
		private sealed class PresenceState
		{
			public int X;
			public int Y;
			public int Bank = -1;
			public bool Shovel;
			public long LastMs;
		}
		private static readonly object sPresenceGate = new object();
		private static readonly Dictionary<string, PresenceState> sRemotePresence = new Dictionary<string, PresenceState>(StringComparer.Ordinal);
		private static volatile string sLocalPresenceJson;
		private static string sLastSentPresenceJson;
		private static long sLastPresenceSampleMs;
		private static Action<MultiplayerSession, string, string> sPresenceHandler;

		// ---- 屏幕提示条 ----
		private static volatile string sToastText = string.Empty;
		private static long sToastUntilMs;

		private sealed class HostCommand
		{
			public string Type;
			public string ParticipantId;
			public string Payload;
			public long Tick;
			public long GlobalSeq;
		}

		private sealed class PendingCommand
		{
			public string Type;
			public string Payload;
		}

		private sealed class PendingResult
		{
			public long GlobalSeq;
			public bool Accepted;
			public string Reason;
		}

		private static readonly object sHostCommandGate = new object();
		private static readonly Queue<HostCommand> sHostCommands = new Queue<HostCommand>();
		private static readonly object sPendingCommandGate = new object();
		private static readonly Queue<PendingCommand> sPendingCommands = new Queue<PendingCommand>();
		private static readonly object sPendingResultGate = new object();
		private static readonly Queue<PendingResult> sPendingResults = new Queue<PendingResult>();
		private static Action<string, string> sClientActionHandler;
		private static EventHandler<ModFrameEventArgs> sUpdateFrameHandler;

		private static readonly object sLogGate = new object();
		private static readonly string sPid = System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
		private static void Log(string theText)
		{
			try { Console.WriteLine(theText); } catch { }
			try
			{
				lock (sLogGate)
				{
					File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mp_coop_board.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " #" + sPid + " " + (theText ?? string.Empty) + Environment.NewLine);
				}
			}
			catch { }
		}

		private static void SetToast(string theText)
		{
			sToastText = theText ?? string.Empty;
			sToastUntilMs = Environment.TickCount64 + ToastMs;
		}

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			try
			{
				LoadSettings();
				ModMultiplayer.RegisterMode(DefineMode(), CreateCallbacks());
				ModMultiplayer.RegisterMode(DefineLockstepMode(), CreateLockstepCallbacks());
				ModMenuRegistry.RegisterItem(ModId + ".host", "联机合作：创建房间（真实 Board，TCP " + sServerPort + "，2-4 人）", HostSession, ModMenuScope.Menu);
				RegisterJoinItem();
				ModMenuRegistry.RegisterItem(ModId + ".host_ls", "联机合作·锁步：创建房间（确定性锁步 + 快照兜底，2-4 人）", HostSessionLockstep, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".join_ls", "联机合作·锁步：加入房间（支持中途加入/断线重连）", JoinSessionLockstep, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".lan", "联机合作：局域网房间列表（自动发现房主）", OpenLanRooms, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".addr", "联机合作：设置房间地址（当前 " + sServerAddress + ":" + sServerPort + "）", OpenSettingsUi, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".start", "联机合作：开始对局（真实 Board，2-4 人）", StartMatchNow, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".end", "联机合作：房主结束当前对局", EndMatchNow, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".leave", "联机合作：离开/关闭当前联机会话", LeaveSession, ModMenuScope.Menu);
				sClientActionHandler = OnClientAction;
				ModBoardCoopRuntime.ClientAction += sClientActionHandler;
				sUpdateFrameHandler = OnUpdateFrame;
				ModEvents.UpdateFrame += sUpdateFrameHandler;
				if (sUnsubHud == null) sUnsubHud = ModEvents.SubscribeUIDraw(OnHudDraw, false);
				Log("[mp_coop_demo] 已注册真实 Board 联机模式 " + ModeId + "（房主权威 + 压缩快照）与 " + LockstepModeId + "（棋盘确定性锁步 + 快照兜底）");
			}
			catch (Exception ex)
			{
				sLoaded = false;
				Log("[mp_coop_demo] 初始化失败: " + ex.Message);
			}
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			Action unsub = sUnsubHud;
			sUnsubHud = null;
			try { if (unsub != null) unsub(); } catch { }
			try { if (sUpdateFrameHandler != null) ModEvents.UpdateFrame -= sUpdateFrameHandler; } catch { }
			sUpdateFrameHandler = null;
			try { if (sClientActionHandler != null) ModBoardCoopRuntime.ClientAction -= sClientActionHandler; } catch { }
			sClientActionHandler = null;
			try { CloseSettingsUi(); } catch { }
			try { CloseLanDialog(); } catch { }
			try { StopBrowser(); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".leave"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".end"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".start"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".addr"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".lan"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".join_ls"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".host_ls"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".join"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".host"); } catch { }
			StopSession();
			sLoaded = false;
		}

		private static void RegisterJoinItem()
		{
			try
			{
				ModMenuRegistry.RegisterItem(ModId + ".join", "联机合作：加入房间（" + sServerAddress + ":" + sServerPort + "，支持断线重连）", JoinSession, ModMenuScope.Menu);
			}
			catch { }
		}

		private static void RefreshJoinMenuLabel()
		{
			if (!sLoaded) return;
			RegisterJoinItem();
		}

		// ---------------------------------------------------------------------
		// 设置文件（游戏目录 mp_coop_demo.json）
		// ---------------------------------------------------------------------
		private static string SettingsPath()
		{
			return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mp_coop_demo.json");
		}

		private static void LoadSettings()
		{
			if (sSettingsLoaded) return;
			sSettingsLoaded = true;
			try
			{
				string path = SettingsPath();
				if (!File.Exists(path)) return;
				JObject o = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
				string addr = (string)o["address"];
				if (!string.IsNullOrEmpty(addr) && IsValidHost(addr.Trim())) sServerAddress = addr.Trim();
				int port = IntOf(o, "port", 0);
				if (port >= 1 && port <= 65535) sServerPort = port;
				string dn = (string)o["displayName"];
				if (!string.IsNullOrEmpty(dn)) sDisplayName = dn.Trim();
			}
			catch (Exception ex)
			{
				Log("[mp_coop_demo] 读取设置失败（使用默认地址）: " + ex.Message);
			}
		}

		private static void SaveSettings()
		{
			try
			{
				JObject o = new JObject();
				o["address"] = sServerAddress;
				o["port"] = sServerPort;
				if (!string.IsNullOrEmpty(sDisplayName)) o["displayName"] = sDisplayName;
				File.WriteAllText(SettingsPath(), o.ToString(), Encoding.UTF8);
			}
			catch (Exception ex)
			{
				Log("[mp_coop_demo] 保存设置失败: " + ex.Message);
			}
		}

		private static bool IsValidHost(string theHost)
		{
			if (string.IsNullOrEmpty(theHost) || theHost.Length > 64) return false;
			for (int i = 0; i < theHost.Length; i++)
			{
				char c = theHost[i];
				if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '.' || c == '-' || c == '_') continue;
				return false;
			}
			return true;
		}

		// ---------------------------------------------------------------------
		// 地址设置面板（旧式叠加控件：文本框 + 按钮；背景与文字在 UIDraw 中自绘）
		// ---------------------------------------------------------------------
		private static void CfgBounds(out int x, out int y, out int w, out int h)
		{
			w = 480;
			h = 236;
			x = Math.Max(8, (ModDrawApi.ScreenWidth - w) / 2);
			y = Math.Max(8, (ModDrawApi.ScreenHeight - h) / 2);
		}

		private static void OpenSettingsUi()
		{
			try
			{
				LoadSettings();
				CloseSettingsUi();
				int x, y, w, h;
				CfgBounds(out x, out y, out w, out h);
				sCfgAddrText = sServerAddress;
				sCfgPortText = sServerPort.ToString();
				sCfgAddrInput = ModUIApi.AddTextInput(new ModTextInputSpec
				{
					X = x + 150, Y = y + 62, Width = w - 174, Height = 34,
					Placeholder = "127.0.0.1 或 192.168.1.10", InitialText = sCfgAddrText, FocusOnOpen = true, MaxLength = 64,
					OnChanged = delegate(string t) { sCfgAddrText = t ?? string.Empty; }
				});
				sCfgPortInput = ModUIApi.AddTextInput(new ModTextInputSpec
				{
					X = x + 150, Y = y + 108, Width = 120, Height = 34,
					Placeholder = "27017", InitialText = sCfgPortText, MaxLength = 6,
					OnChanged = delegate(string t) { sCfgPortText = t ?? string.Empty; }
				});
				sCfgSaveBtn = ModUIApi.AddButton(new ModButtonSpec { X = x + 150, Y = y + 158, Width = 110, Height = 36, Text = "保存", OnClick = SaveSettingsUi });
				sCfgCancelBtn = ModUIApi.AddButton(new ModButtonSpec { X = x + 276, Y = y + 158, Width = 110, Height = 36, Text = "取消", OnClick = CloseSettingsUi });
				sCfgOpen = true;
			}
			catch (Exception ex)
			{
				Log("[mp_coop_demo] 打开地址设置失败: " + ex.Message);
			}
		}

		private static void CloseSettingsUi()
		{
			sCfgOpen = false;
			RemoveLegacyWidget(ref sCfgAddrInput);
			RemoveLegacyWidget(ref sCfgPortInput);
			RemoveLegacyWidget(ref sCfgSaveBtn);
			RemoveLegacyWidget(ref sCfgCancelBtn);
		}

		private static void RemoveLegacyWidget(ref int theHandle)
		{
			int h = theHandle;
			theHandle = 0;
			if (h <= 0) return;
			try { ModUIApi.RemoveWidget(h); } catch { }
		}

		private static void SaveSettingsUi()
		{
			string addr = (sCfgAddrText ?? string.Empty).Trim();
			string portText = (sCfgPortText ?? string.Empty).Trim();
			int port = sServerPort;
			if (portText.Length > 0)
			{
				if (!int.TryParse(portText, out port) || port < 1 || port > 65535) { SetToast("端口无效（1-65535）"); return; }
			}
			string host = addr;
			int colon = addr.LastIndexOf(':');
			if (colon > 0)
			{
				string maybePort = addr.Substring(colon + 1);
				int p;
				if (int.TryParse(maybePort, out p) && p >= 1 && p <= 65535) { port = p; host = addr.Substring(0, colon).Trim(); }
			}
			if (host.Length == 0 || !IsValidHost(host)) { SetToast("地址无效：请输入 IP 或主机名"); return; }
			sServerAddress = host;
			sServerPort = port;
			SaveSettings();
			RefreshJoinMenuLabel();
			CloseSettingsUi();
			SetToast("已保存房间地址: " + sServerAddress + ":" + sServerPort);
			Log("[mp_coop_demo] 房间地址已更新为 " + sServerAddress + ":" + sServerPort);
		}

		// ---------------------------------------------------------------------
		// 局域网房间列表（UDP 广播发现）
		// ---------------------------------------------------------------------
		private static void EnsureBrowser()
		{
			if (sBrowser != null) return;
			try
			{
				MultiplayerLanBrowser b = new MultiplayerLanBrowser(MultiplayerLanDiscovery.DefaultPort);
				b.Start();
				if (b.IsRunning) sBrowser = b;
				else b.Dispose();
			}
			catch (Exception ex) { Log("[mp_coop_demo] 局域网监听启动失败: " + ex.Message); }
		}

		private static void StopBrowser()
		{
			MultiplayerLanBrowser b = sBrowser;
			sBrowser = null;
			if (b != null) { try { b.Dispose(); } catch { } }
		}

		private static bool IsCoopBeacon(string thePayload)
		{
			if (string.IsNullOrEmpty(thePayload)) return false;
			try
			{
				JObject o = JObject.Parse(thePayload);
				string mode = (string)o["mode"] ?? string.Empty;
				return string.Equals((string)o["tag"], "mp_coop_demo", StringComparison.Ordinal)
					&& (string.Equals(mode, ModeId, StringComparison.Ordinal) || string.Equals(mode, LockstepModeId, StringComparison.Ordinal));
			}
			catch { return false; }
		}

		private static void OpenLanRooms()
		{
			try
			{
				EnsureBrowser();
				sLanRows.Clear();
				sLanDialogHandle = ModDialogApi.OpenDialog(new ModDialogSpec
				{
					Title = "局域网房间（单击一行加入）",
					Width = 560, Height = 320,
					ButtonLabels = new string[] { "关闭" },
					OnDraw = DrawLanDialog,
					OnPointerDown = LanDialogPointerDown,
					OnClose = delegate(ModDialogContext c) { sLanDialogHandle = 0; StopBrowser(); }
				});
				if (sLanDialogHandle <= 0) SetToast("无法打开局域网房间列表");
			}
			catch (Exception ex) { Log("[mp_coop_demo] 打开局域网列表失败: " + ex.Message); }
		}

		private static void CloseLanDialog()
		{
			int h = sLanDialogHandle;
			sLanDialogHandle = 0;
			if (h > 0) { try { ModDialogApi.CloseDialog(h); } catch { } }
		}

		private static void DrawLanDialog(ModDialogContext c)
		{
			MultiplayerLanBrowser browser = sBrowser;
			MultiplayerLanRoom[] rooms = browser != null ? browser.Rooms : new MultiplayerLanRoom[0];
			sLanRows.Clear();
			for (int i = 0; i < rooms.Length; i++)
			{
				if (rooms[i] != null && IsCoopBeacon(rooms[i].Payload)) sLanRows.Add(rooms[i]);
			}
			ModDrawApi.DrawText("当前地址: " + sServerAddress + ":" + sServerPort + "   同一局域网（或同一台电脑）内已创建房间的房主会出现在这里", c.X, c.Y - 8, new SexyColor(170, 184, 198), DrawStringJustification.DS_ALIGN_LEFT);
			int rowH = 36, top = c.Y + 18;
			if (sLanRows.Count == 0)
			{
				ModDrawApi.DrawText("正在搜索局域网房间…（请确认房主已点击“创建房间”，且双方在同一局域网/同一台电脑）", c.X, top + 26, new SexyColor(220, 226, 232), DrawStringJustification.DS_ALIGN_LEFT);
				return;
			}
			int rows = Math.Min(LanDialogRows, sLanRows.Count);
			for (int i = 0; i < rows; i++)
			{
				MultiplayerLanRoom room = sLanRows[i];
				string name = "房间";
				int port = 0, players = 0, maxPlayers = 0;
				try
				{
					JObject o = JObject.Parse(room.Payload);
					name = (string)o["name"] ?? "房间";
					port = IntOf(o, "port", 0);
					players = IntOf(o, "players", 0);
					maxPlayers = IntOf(o, "maxPlayers", 0);
				}
				catch { }
				int ry = top + i * rowH;
				string modeTag = string.Empty;
				try { if (string.Equals((string)JObject.Parse(room.Payload)["mode"], LockstepModeId, StringComparison.Ordinal)) modeTag = " [锁步]"; } catch { }
				ModDrawApi.FillRect(c.X, ry, c.Width, rowH - 4, new SexyColor(36, 48, 64, 236));
				ModDrawApi.DrawOutlineRect(c.X, ry, c.Width, rowH - 4, new SexyColor(110, 132, 156), 1);
				ModDrawApi.DrawText((i + 1) + ". " + name + modeTag + "  (" + room.Address + ":" + port + ")  玩家 " + players + "/" + maxPlayers, c.X + 10, ry + 8, new SexyColor(236, 240, 244), DrawStringJustification.DS_ALIGN_LEFT);
			}
		}

		private static void LanDialogPointerDown(ModDialogContext c, ModUIPointerEvent e)
		{
			int rowH = 36, top = c.Y + 18;
			if (e.Y < top) return;
			int index = (e.Y - top) / rowH;
			if (index < 0 || index >= sLanRows.Count || index >= LanDialogRows) return;
			MultiplayerLanRoom room = sLanRows[index];
			e.Handled = true;
			string address = room.Address;
			int port = 0;
			bool lockstepRoom = false;
			try
			{
				JObject o = JObject.Parse(room.Payload);
				port = IntOf(o, "port", 0);
				string advertised = (string)o["address"];
				if (!string.IsNullOrEmpty(advertised) && IsValidHost(advertised)) address = advertised;
				lockstepRoom = string.Equals((string)o["mode"], LockstepModeId, StringComparison.Ordinal);
			}
			catch { }
			if (port < 1 || port > 65535) port = sServerPort;
			sServerAddress = address;
			sServerPort = port;
			SaveSettings();
			RefreshJoinMenuLabel();
			CloseLanDialog();
			StopBrowser();
			Log("[mp_coop_demo] 从局域网列表加入 " + address + ":" + port + (lockstepRoom ? "（锁步房间）" : ""));
			if (lockstepRoom) JoinSessionLockstep(); else JoinSession();
		}

		private static string BuildBeaconPayload(MultiplayerSession s)
		{
			JObject o = new JObject();
			o["tag"] = "mp_coop_demo";
			o["mode"] = s.Mode != null ? s.Mode.Id : ModeId;
			o["name"] = s.Config.DisplayName ?? "房主";
			o["port"] = s.LocalPort;
			int players = 0;
			int maxPlayers = s.Mode != null ? s.Mode.MaxPlayers : 4;
			MultiplayerParticipant[] parts = s.Participants;
			for (int i = 0; i < parts.Length; i++)
			{
				if (parts[i] != null && parts[i].Active && !parts[i].IsSpectator) players++;
			}
			o["players"] = players;
			o["maxPlayers"] = maxPlayers;
			o["state"] = s.State.ToString();
			return o.ToString(Newtonsoft.Json.Formatting.None);
		}

		private static void EnsureBeacon(MultiplayerSession theSession)
		{
			if (sBeacon != null) return;
			try
			{
				MultiplayerLanBeacon beacon = new MultiplayerLanBeacon(MultiplayerLanDiscovery.DefaultPort, BuildBeaconPayload(theSession));
				beacon.Start();
				sBeacon = beacon;
				sLastBeaconUpdateMs = Environment.TickCount64;
			}
			catch (Exception ex) { Log("[mp_coop_demo] 局域网信标启动失败: " + ex.Message); }
		}

		private static void UpdateBeacon(MultiplayerSession theSession)
		{
			MultiplayerLanBeacon beacon = sBeacon;
			if (beacon == null || theSession == null) return;
			long now = Environment.TickCount64;
			if (now - sLastBeaconUpdateMs < 500) return;
			sLastBeaconUpdateMs = now;
			beacon.Payload = BuildBeaconPayload(theSession);
		}

		private static void StopBeacon()
		{
			MultiplayerLanBeacon b = sBeacon;
			sBeacon = null;
			if (b != null) { try { b.Dispose(); } catch { } }
		}

		// ---------------------------------------------------------------------
		// 模式定义与回调（回调都可能运行在会话 pump 线程，绝不能触碰 Board）
		// ---------------------------------------------------------------------
		private static MultiplayerSlotDefinition[] CreateCoopSlots()
		{
			return new MultiplayerSlotDefinition[]
			{
				new MultiplayerSlotDefinition("p1", "plants", "plants_a", "植物玩家 1"),
				new MultiplayerSlotDefinition("p2", "plants", "plants_b", "植物玩家 2"),
				new MultiplayerSlotDefinition("p3", "plants", "plants_c", "植物玩家 3"),
				new MultiplayerSlotDefinition("p4", "plants", "plants_d", "植物玩家 4"),
				new MultiplayerSlotDefinition("spec", "", "", "观战者", true)
			};
		}

		private static MultiplayerModeDefinition DefineMode()
		{
			return new MultiplayerModeDefinition
			{
				Id = ModeId,
				DisplayName = "合作关卡（真实 Board，2-4 人）",
				Version = ModeVersion,
				Description = "2-4 名玩家共同操作同一局真实 PvZ 关卡：房主运行原版 Board 并同步压缩后的完整原生棋盘快照；所有玩家的种植/铲除/收金币统一走命令流；客户端显示同一真实 Board 并回报指针/手持卡存在感。",
				MinPlayers = 2,
				MaxPlayers = 4,
				Slots = CreateCoopSlots(),
				Commands = new string[] { "plant", "shovel", "collect", "cobcannon", "hammer", "glove", "form_bank", "form_plant", "ping" },
				RequiresDeterministicSimulation = false,
				SupportedSyncModels = new string[] { HostAuthoritativeSyncModelId }
			};
		}

		/// <summary>
		/// 棋盘锁步模式：确定性锁步（board_lockstep）。所有端从房主初始快照 + 同一随机种子出发，
		/// 每个 tick 本地执行同一命令序列并推进一帧真实 Board；哈希按周期校验，分歧用快照重同步；
		/// 全量快照只在开局、重连、中途加入与失配修复时下发（不再逐 tick 广播）。
		/// </summary>
		private static MultiplayerModeDefinition DefineLockstepMode()
		{
			return new MultiplayerModeDefinition
			{
				Id = LockstepModeId,
				DisplayName = "合作关卡·锁步（真实 Board，2-4 人）",
				Version = ModeVersion,
				Description = "2-4 名玩家共同操作同一局真实 PvZ 关卡，采用棋盘确定性锁步：开局/重连/中途加入/失配时用快照同步真实 Board，之后各端按 tick 本地执行同一命令序列与模拟，周期性比对状态哈希。",
				MinPlayers = 2,
				MaxPlayers = 4,
				Slots = CreateCoopSlots(),
				Commands = new string[] { "plant", "shovel", "collect", "cobcannon", "hammer", "glove", "form_bank", "form_plant", "ping" },
				RequiresDeterministicSimulation = true,
				SupportedSyncModels = new string[] { LockstepSyncModelId }
			};
		}

		private static MultiplayerModeCallbacks CreateLockstepCallbacks()
		{
			MultiplayerModeCallbacks cb = new MultiplayerModeCallbacks();
			cb.OnSessionStart = OnSessionStartLockstep;
			cb.OnTick = OnTickLockstep;
			cb.OnCommand = OnCommandLockstep;
			cb.ValidateCommand = ValidateCommand;
			cb.CaptureState = CaptureStateLockstep;
			cb.RestoreState = RestoreStateLockstep;
			cb.ComputeStateHash = ComputeStateHashLockstep;
			cb.OnEphemeralEvent = delegate(MultiplayerModeContext ctx, string type, string payload)
			{
				try { sLastEvent = type + " " + payload; } catch { }
			};
			cb.OnMatchEnded = delegate(MultiplayerModeContext ctx, MultiplayerMatchResult result)
			{
				Log("[mp_coop_demo] 锁步对局结束: " + (result != null ? result.ResultJson : "(null)") + " hash=" + (result != null ? result.FinalHash : string.Empty));
			};
			return cb;
		}

		// ---------------------------------------------------------------------
		// 棋盘锁步回调（全部运行在主线程：会话由 OnUpdateFrame 驱动 s.Update）
		// ---------------------------------------------------------------------
		private static void OnSessionStartLockstep(MultiplayerModeContext ctx)
		{
			MultiplayerParticipant[] parts = ctx.Participants;
			for (int i = 0; i < parts.Length; i++)
			{
				MultiplayerParticipant p = parts[i];
				if (p == null) continue;
				MultiplayerPlayerState st = ctx.GetPlayer(p.PlayerId);
				st.SetString("slot", p.SlotId ?? string.Empty);
			}
			sPendingEndResult = null;
			sPendingRestore = null;
			sPendingRestoreTick = -1;
			sAppliedClientTick = -1;
			sBoardSteps = 0;
			sHashState = string.Empty;
			ModBoardCoopRuntime.SeedBoardRandom(ctx.Seed);
			Log("[mp_coop_demo] 锁步会话开始：本地=" + (ctx.IsHost ? "房主" : "客户端") + " 玩家数=" + parts.Length + " seed=" + ctx.Seed);
		}

		private static void OnCommandLockstep(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload)
		{
			if (ctx == null) return;
			long seq = ctx.CurrentCommandGlobalSeq;
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			string err = null;
			bool ok = false;
			if (type == "ping") ok = true;
			else
			{
				JObject obj = null;
				try { obj = JObject.Parse(payload ?? "{}"); } catch { err = "invalid_json"; }
				if (obj != null)
				{
					if (type == "plant")
					{
						ok = ModBoardCoopRuntime.ApplyPlantCommand(board, IntOf(obj, "bank", -1), IntOf(obj, "seed", -1), IntOf(obj, "row", -1), IntOf(obj, "col", -1), out err);
					}
					else if (type == "shovel")
					{
						ok = ModBoardCoopRuntime.ApplyShovelCommand(board, IntOf(obj, "row", -1), IntOf(obj, "col", -1), out err);
					}
					else if (type == "collect")
					{
						ok = ModBoardCoopRuntime.ApplyCollectCommand(board, IntOf(obj, "i", -1), IntOf(obj, "type", -1), IntOf(obj, "x", 0), IntOf(obj, "y", 0), out err);
					}
					else if (type == "cobcannon")
					{
						ok = ModBoardCoopRuntime.ApplyCobCannonCommand(board, IntOf(obj, "plant", -1), IntOf(obj, "x", 0), IntOf(obj, "y", 0), out err);
					}
					else if (type == "hammer")
					{
						ok = ModBoardCoopRuntime.ApplyHammerCommand(board, IntOf(obj, "x", 0), IntOf(obj, "y", 0), out err);
					}
					else if (type == "glove")
					{
						ok = ModBoardCoopRuntime.ApplyGloveCommand(board, IntOf(obj, "plant", -1), IntOf(obj, "fromCol", -1), IntOf(obj, "fromRow", -1),
							IntOf(obj, "toCol", -1), IntOf(obj, "toRow", -1), out err);
					}
					else if (type == "form_bank")
					{
						ok = ModBoardCoopRuntime.ApplyFormBankCommand(board, IntOf(obj, "bank", -1), IntOf(obj, "to", -1), out err);
					}
					else if (type == "form_plant")
					{
						ok = ModBoardCoopRuntime.ApplyFormPlantCommand(board, IntOf(obj, "plant", -1), IntOf(obj, "to", -1), out err);
					}
					else err = "unknown_command";
				}
			}
			if (ok) sAppliedCommands++;
			else
			{
				sRejectedCommands++;
				Log("[mp_coop_demo] 锁步应用失败 " + type + " @" + (ctx != null ? ctx.Tick : -1) + " g=" + seq + ": " + (err ?? "failed"));
			}
			if (ctx.IsHost && seq > 0) ctx.ReportCommandResult(seq, ok, ok ? null : (err ?? "failed"));
		}

		private static void OnTickLockstep(MultiplayerModeContext ctx, long tick)
		{
			sLastTick = tick;
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			if (board == null) return;
			if (!ModBoardCoopRuntime.IsLockstep(board)) ModBoardCoopRuntime.EnableLockstep(board);
			int steps = ModBoardCoopRuntime.StepLockstep(board, 1);
			sBoardSteps += steps;
			if (ctx != null && ctx.IsHost)
			{
				bool won;
				string reason;
				if (ModBoardCoopRuntime.IsFinished(board, out won, out reason))
				{
					string result = "{\"winner\":\"" + (won ? "plants" : "zombies") + "\",\"reason\":\"" + reason + "\"}";
					ctx.EndMatch(result);
					Log("[mp_coop_demo] 锁步房主检测到关卡结束：" + reason + " tick=" + tick);
				}
			}
		}

		private static string CaptureStateLockstep(MultiplayerModeContext ctx)
		{
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			if (board == null) return string.Empty;
			// 抓取初始/重同步快照时即冻结房主原生更新，此后模拟只由联机 tick 步进。
			if (!ModBoardCoopRuntime.IsLockstep(board)) ModBoardCoopRuntime.EnableLockstep(board);
			int raw;
			string err;
			// 锁步快照必须携带 MOD 存档段（v2 全状态载荷）：MOD 在关卡内产生的持久运行态（如波次槽位编排、绑定附件）
			// 不随原生棋盘快照下发时，客户端会沿用本地独立编排，造成两端模拟分歧。
			string snap = ModBoardCoopRuntime.CaptureFullSnapshot(board, out raw, out err);
			if (string.IsNullOrEmpty(snap))
			{
				Log("[mp_coop_demo] 锁步抓取快照失败: " + err);
				return string.Empty;
			}
			Log("[mp_coop_demo] 锁步快照 tick=" + (ctx != null ? ctx.Tick : -1) + " 原生字节=" + raw + " 压缩编码=" + snap.Length + " 字符 " + ModBoardCoopRuntime.DescribeBoard(board));
			return snap;
		}

		private static void RestoreStateLockstep(MultiplayerModeContext ctx, string theState)
		{
			// 运行在主线程（锁步会话由主线程驱动），直接应用到当前真实 Board。
			if (string.IsNullOrEmpty(theState)) return;
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			long tick = ctx != null ? ctx.Tick : -1;
			if (!ApplyLockstepRestore(board, theState, tick))
			{
				sPendingRestore = theState;
				sPendingRestoreTick = tick;
			}
		}

		private static bool ApplyLockstepRestore(object board, string theSnapshot, long theTick)
		{
			if (board == null) return false;
			int raw;
			string err;
			if (!ModBoardCoopRuntime.ApplySnapshot(board, theSnapshot, false, 1, out raw, out err))
			{
				Log("[mp_coop_demo] 锁步载入快照失败 tick=" + theTick + " err=" + err);
				return false;
			}
			ModBoardCoopRuntime.EnableLockstep(board);
			if (!ModBoardCoopRuntime.IsInputCaptured(board)) ModBoardCoopRuntime.EnableInputCapture(board);
			sAppliedClientTick = theTick;
			sApplyCount++;
			if (sApplyCount <= 3 || (sApplyCount % 20) == 0)
			{
				Log("[mp_coop_demo] 锁步载入快照 tick=" + theTick + " 原生字节=" + raw + "（累计 " + sApplyCount + "） " + ModBoardCoopRuntime.DescribeBoard(board));
			}
			return true;
		}

		private static string ComputeStateHashLockstep(MultiplayerModeContext ctx)
		{
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			return ModBoardCoopRuntime.ComputeBoardStateHash(board);
		}

		private static MultiplayerModeCallbacks CreateCallbacks()
		{
			MultiplayerModeCallbacks cb = new MultiplayerModeCallbacks();
			cb.OnSessionStart = OnSessionStart;
			cb.OnTick = OnTick;
			cb.OnCommand = OnCommand;
			cb.ValidateCommand = ValidateCommand;
			cb.CaptureState = CaptureState;
			cb.RestoreState = RestoreState;
			cb.ComputeStateHash = ComputeStateHash;
			cb.OnEphemeralEvent = delegate(MultiplayerModeContext ctx, string type, string payload)
			{
				try { sLastEvent = type + " " + payload; } catch { }
			};
			cb.OnMatchEnded = delegate(MultiplayerModeContext ctx, MultiplayerMatchResult result)
			{
				Log("[mp_coop_demo] 对局结束: " + (result != null ? result.ResultJson : "(null)"));
			};
			return cb;
		}

		private static void OnSessionStart(MultiplayerModeContext ctx)
		{
			// 仅设置两端一致的 MatchState（slot 文本），真实棋盘状态全部在原生 Board 快照中。
			MultiplayerParticipant[] parts = ctx.Participants;
			for (int i = 0; i < parts.Length; i++)
			{
				MultiplayerParticipant p = parts[i];
				if (p == null) continue;
				MultiplayerPlayerState st = ctx.GetPlayer(p.PlayerId);
				st.SetString("slot", p.SlotId ?? string.Empty);
			}
			lock (sHostCommandGate) sHostCommands.Clear();
			lock (sPendingResultGate) sPendingResults.Clear();
			sPendingEndResult = null;
			sHashState = sHostSnapshot ?? string.Empty;
			Log("[mp_coop_demo] 会话开始：本地=" + (ctx.IsHost ? "房主" : "客户端") + " 玩家数=" + parts.Length + " 初始快照压缩长度=" + (sHostSnapshot != null ? sHostSnapshot.Length : 0));
		}

		private static bool ValidateCommand(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload, out string reason)
		{
			reason = null;
			if (p == null || p.IsSpectator) { reason = "spectator_no_command"; return false; }
			if (type == "ping") return true;
			JObject obj;
			try { obj = JObject.Parse(payload ?? "{}"); }
			catch { reason = "invalid_json"; return false; }
			if (type == "plant")
			{
				if (!InRange(obj, "bank", 0, 15) || !InRange(obj, "seed", 0, 1023) || !InRange(obj, "row", 0, 5) || !InRange(obj, "col", 0, 8)) { reason = "plant_args"; return false; }
				return true;
			}
			if (type == "shovel")
			{
				if (!InRange(obj, "row", 0, 5) || !InRange(obj, "col", 0, 8)) { reason = "shovel_args"; return false; }
				return true;
			}
			if (type == "collect")
			{
				if (!InRange(obj, "i", -1, 100000) || !InRange(obj, "type", 0, 1000)) { reason = "collect_args"; return false; }
				return true;
			}
			if (type == "cobcannon")
			{
				if (!InRange(obj, "plant", 0, 4096) || !InRange(obj, "x", -100000, 100000) || !InRange(obj, "y", -100000, 100000)) { reason = "cobcannon_args"; return false; }
				return true;
			}
			if (type == "hammer")
			{
				if (!InRange(obj, "x", -100000, 100000) || !InRange(obj, "y", -100000, 100000)) { reason = "hammer_args"; return false; }
				return true;
			}
			if (type == "glove")
			{
				if (!InRange(obj, "plant", 0, 4096) || !InRange(obj, "fromCol", 0, 63) || !InRange(obj, "fromRow", 0, 63)
					|| !InRange(obj, "toCol", 0, 63) || !InRange(obj, "toRow", 0, 63)) { reason = "glove_args"; return false; }
				return true;
			}
			if (type == "form_bank")
			{
				if (!InRange(obj, "bank", 0, 15) || !InRange(obj, "to", 0, 1023)) { reason = "form_bank_args"; return false; }
				return true;
			}
			if (type == "form_plant")
			{
				if (!InRange(obj, "plant", 0, 4096) || !InRange(obj, "to", 0, 1023)) { reason = "form_plant_args"; return false; }
				return true;
			}
			reason = "unknown_command";
			return false;
		}

		private static bool InRange(JObject obj, string key, int min, int max)
		{
			JToken t = obj != null ? obj[key] : null;
			if (t == null || (t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) return false;
			int v;
			try { v = t.Value<int>(); } catch { return false; }
			return v >= min && v <= max;
		}

		private static int IntOf(JObject obj, string key, int def)
		{
			JToken t = obj != null ? obj[key] : null;
			if (t == null) return def;
			try { return t.Value<int>(); } catch { return def; }
		}

		private static void OnCommand(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload)
		{
			// pump 线程：只入队，由主线程在下一逻辑帧应用到真实 Board（HostAuthoritative 的 OnCommand 在房主执行）。
			if (ctx == null || !ctx.IsHost) return;
			JObject obj;
			try { obj = JObject.Parse(payload ?? "{}"); } catch { return; }
			HostCommand cmd = new HostCommand();
			cmd.Type = type;
			cmd.ParticipantId = p != null ? p.PlayerId : "?";
			cmd.Payload = payload ?? "{}";
			cmd.Tick = ctx.Tick;
			cmd.GlobalSeq = ctx.CurrentCommandGlobalSeq;
			lock (sHostCommandGate) sHostCommands.Enqueue(cmd);
		}

		private static void OnTick(MultiplayerModeContext ctx, long tick)
		{
			sLastTick = tick;
		}

		// ---------------------------------------------------------------------
		// 快照回调（pump 线程）：返回主线程预先抓好的真实 Board 原生快照（已压缩编码）
		// ---------------------------------------------------------------------
		private static string CaptureState(MultiplayerModeContext ctx)
		{
			string s = sHostSnapshot ?? string.Empty;
			sHashState = s;
			return s;
		}

		private static void RestoreState(MultiplayerModeContext ctx, string theState)
		{
			// 客户端：只缓存最新快照与 tick，主线程 UpdateFrame 再应用到真实 Board。
			sClientSnapshot = theState ?? string.Empty;
			sClientSnapshotTick = ctx != null ? ctx.Tick : -1;
			sHashState = theState ?? string.Empty;
		}

		private static string ComputeStateHash(MultiplayerModeContext ctx)
		{
			return MultiplayerProtocol.Sha256Hex(sHashState ?? string.Empty);
		}

		// ---------------------------------------------------------------------
		// 菜单与会话生命周期
		// ---------------------------------------------------------------------
		private static string HostDisplayName()
		{
			if (!string.IsNullOrEmpty(sDisplayName)) return sDisplayName;
			return "植物玩家-房主";
		}

		private static void HostSession()
		{
			LoadSettings();
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = HostDisplayName();
			cfg.ModeId = ModeId;
			cfg.SyncModelId = HostAuthoritativeSyncModelId;
			cfg.TransportId = "tcp";
			cfg.Port = sServerPort;
			cfg.TickRate = TickRate;
			cfg.InputDelayTicks = 2;
			cfg.HashIntervalTicks = 10;
			cfg.MaxCommandPayloadBytes = 1024;
			cfg.ReconnectGraceMs = 30000;
			string err;
			MultiplayerSession s = ModMultiplayer.StartHost(cfg, out err);
			if (s == null)
			{
				Log("[mp_coop_demo] 创建房间失败(" + sServerPort + "): " + err);
				SetToast("创建房间失败: " + err);
				return;
			}
			Log("[mp_coop_demo] 房间已创建，TCP 端口 " + s.LocalPort + "（局域网广播已开启；请先让所有人进入同一真实关卡）");
			StartPump(s);
			EnsureBeacon(s);
		}

		private static void JoinSession()
		{
			LoadSettings();
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = string.IsNullOrEmpty(sDisplayName) ? "植物玩家-队友" : sDisplayName;
			cfg.ModeId = ModeId;
			cfg.SyncModelId = HostAuthoritativeSyncModelId;
			cfg.TransportId = "tcp";
			cfg.Address = sServerAddress;
			cfg.Port = sServerPort;
			cfg.MaxCommandPayloadBytes = 1024;
			cfg.AutoReconnect = true;
			cfg.ReconnectGraceMs = 30000;
			string err;
			MultiplayerSession s = ModMultiplayer.Connect(cfg, out err);
			if (s == null)
			{
				Log("[mp_coop_demo] 加入房间失败(" + sServerAddress + ":" + sServerPort + "): " + err);
				SetToast("加入房间失败: " + err);
				return;
			}
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			if (board == null) Log("[mp_coop_demo] 警告：加入时尚未进入关卡；请在房主开始前进入真实关卡，否则无法显示房主棋盘");
			Log("[mp_coop_demo] 正在连接 " + sServerAddress + ":" + sServerPort + " ...（断线后自动重连）");
			StartPump(s);
		}

		private static void HostSessionLockstep()
		{
			LoadSettings();
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = HostDisplayName();
			cfg.ModeId = LockstepModeId;
			cfg.SyncModelId = LockstepSyncModelId;
			cfg.TransportId = "tcp";
			cfg.Port = sServerPort;
			cfg.TickRate = LockstepTickRate;
			cfg.InputDelayTicks = LockstepInputDelay;
			cfg.HashIntervalTicks = LockstepHashInterval;
			cfg.MaxCommandPayloadBytes = 1024;
			cfg.ReconnectGraceMs = 30000;
			cfg.AllowMidGameJoin = true;
			string err;
			MultiplayerSession s = ModMultiplayer.StartHost(cfg, out err);
			if (s == null)
			{
				Log("[mp_coop_demo] 创建锁步房间失败(" + sServerPort + "): " + err);
				SetToast("创建锁步房间失败: " + err);
				return;
			}
			Log("[mp_coop_demo] 锁步房间已创建，TCP 端口 " + s.LocalPort + "，tick=" + LockstepTickRate + "/s，输入延迟=" + LockstepInputDelay + " tick（允许中途加入；请先让所有人进入同一真实关卡）");
			StartMainThreadSession(s);
			EnsureBeacon(s);
		}

		private static void JoinSessionLockstep()
		{
			LoadSettings();
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = string.IsNullOrEmpty(sDisplayName) ? "植物玩家-队友" : sDisplayName;
			cfg.ModeId = LockstepModeId;
			cfg.SyncModelId = LockstepSyncModelId;
			cfg.TransportId = "tcp";
			cfg.Address = sServerAddress;
			cfg.Port = sServerPort;
			cfg.MaxCommandPayloadBytes = 1024;
			cfg.AutoReconnect = true;
			cfg.ReconnectGraceMs = 30000;
			string err;
			MultiplayerSession s = ModMultiplayer.Connect(cfg, out err);
			if (s == null)
			{
				Log("[mp_coop_demo] 加入锁步房间失败(" + sServerAddress + ":" + sServerPort + "): " + err);
				SetToast("加入锁步房间失败: " + err);
				return;
			}
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			if (board == null) Log("[mp_coop_demo] 警告：加入时尚未进入关卡；锁步对局需要真实 Board（可在对局进行中进入关卡后加入）");
			Log("[mp_coop_demo] 正在连接锁步房间 " + sServerAddress + ":" + sServerPort + " ...（支持中途加入与断线重连）");
			StartMainThreadSession(s);
		}

		private static void LeaveSession()
		{
			StopSession();
			sPendingEndResult = null;
			Log("[mp_coop_demo] 已离开联机会话");
		}

		private static void EndMatchNow()
		{
			MultiplayerSession s = sSession;
			if (s == null) { Log("[mp_coop_demo] 结束对局失败：当前没有联机会话"); return; }
			if (!s.IsHost) { Log("[mp_coop_demo] 只有房主可以结束对局"); return; }
			if (s.State != MultiplayerSessionState.Running) { Log("[mp_coop_demo] 结束对局失败：当前对局未在进行中"); return; }
			sPendingEndResult = "{\"winner\":\"aborted\",\"reason\":\"host_end\"}";
			Log("[mp_coop_demo] 房主请求结束当前联机对局");
		}

		private static void StartMatchNow()
		{
			MultiplayerSession s = sSession;
			if (s == null) { Log("[mp_coop_demo] 开始对局失败：当前没有联机会话"); return; }
			if (!s.IsHost) { Log("[mp_coop_demo] 开始对局失败：只有房主可以开始对局"); return; }
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			string reason;
			if (!ModBoardCoopRuntime.CanStartHost(board, out reason))
			{
				Log("[mp_coop_demo] 开始对局失败：" + reason);
				SetToast("开始对局失败: " + reason);
				return;
			}
			if (sLockstepMode)
			{
				// 锁步模式：初始快照在房主进入 Running（HostBeginRunning）时由 CaptureStateLockstep 抓取并下发给所有客户端。
				sStartRequested = true;
				Log("[mp_coop_demo] 锁步对局请求开始；当前棋盘 " + ModBoardCoopRuntime.DescribeBoard(board));
				return;
			}
			int raw;
			string capErr;
			string snap = ModBoardCoopRuntime.CaptureSnapshot(board, out raw, out capErr);
			if (string.IsNullOrEmpty(snap))
			{
				Log("[mp_coop_demo] 开始对局失败：无法抓取房主真实棋盘快照: " + capErr);
				SetToast("开始对局失败: " + capErr);
				return;
			}
			sHostSnapshot = snap;
			sHostSnapshotRaw = raw;
			sCaptureCount = 0;
			sStartRequested = true;
			Log("[mp_coop_demo] 已抓取房主真实棋盘初始快照：" + raw + " 原生字节（压缩后 " + snap.Length + " 字符），请求开始；当前棋盘 " + ModBoardCoopRuntime.DescribeBoard(board));
		}

		private static void ResetRuntimeState()
		{
			sStartRequested = false;
			sPendingEndResult = null;
			sHostSnapshot = string.Empty;
			sClientSnapshot = string.Empty;
			sClientSnapshotTick = -1;
			sAppliedClientTick = -1;
			sLastMirrorCatchUpMs = 0;
			sMirrorCatchUpAccumMs = 0;
			sHostSnapshotRaw = 0;
			sCaptureCount = 0; sApplyCount = 0; sApplyFailCount = 0; sRejectedCommands = 0; sAppliedCommands = 0;
			sOutcomeReported = 0; sOutcomeRejected = 0;
			sLastError = string.Empty;
			sLastEvent = string.Empty;
			sLastTick = 0;
			sMirrorBoardKey = string.Empty;
			sPendingRestore = null;
			sPendingRestoreTick = -1;
			sBoardSteps = 0;
			sLastMainUpdateMs = 0;
			sToastText = string.Empty;
			sToastUntilMs = 0;
			sLocalPresenceJson = null;
			sLastSentPresenceJson = null;
			sLastPresenceSampleMs = 0;
			lock (sPresenceGate) sRemotePresence.Clear();
			lock (sHostCommandGate) sHostCommands.Clear();
			lock (sPendingCommandGate) sPendingCommands.Clear();
			lock (sPendingResultGate) sPendingResults.Clear();
		}

		private static void StartPump(MultiplayerSession theSession)
		{
			lock (sGate)
			{
				sSession = theSession;
				sPumping = true;
				sMainThreadDriven = false;
				sLockstepMode = false;
				ResetRuntimeState();
				sPump = new Thread(delegate() { PumpLoop(theSession); });
				sPump.IsBackground = true;
				sPump.Name = "mp_coop_board_pump";
				sPump.Start();
			}
			AttachSessionEvents(theSession);
		}

		/// <summary>锁步模式：不启后台泵线程，由主线程 OnUpdateFrame 每帧调用 session.Update 驱动（回调可直接操作真实 Board）。</summary>
		private static void StartMainThreadSession(MultiplayerSession theSession)
		{
			lock (sGate)
			{
				sSession = theSession;
				sPumping = false;
				sMainThreadDriven = true;
				sLockstepMode = true;
				ResetRuntimeState();
				sLastMainUpdateMs = 0;
			}
			AttachSessionEvents(theSession);
		}

		private static void AttachSessionEvents(MultiplayerSession theSession)
		{
			theSession.StateChanged += delegate(MultiplayerSession ss)
			{
				Log("[mp_coop_demo] 状态 -> " + ss.State + (string.IsNullOrEmpty(ss.LastError) ? string.Empty : " (" + ss.LastError + ")"));
			};
			theSession.CommandRejected += delegate(MultiplayerSession ss, MultiplayerCommandFeedback fb)
			{
				Log("[mp_coop_demo] 命令被拒绝 " + fb.TypeId + " #" + fb.ClientSeq + ": " + fb.Code + " " + fb.Reason);
				SetToast("操作被拒绝：" + fb.Reason);
			};
			theSession.CommandResult += delegate(MultiplayerSession ss, MultiplayerCommandFeedback fb)
			{
				if (fb == null) return;
				if (fb.Accepted) { sOutcomeReported++; return; }
				sOutcomeReported++;
				sOutcomeRejected++;
				string who = fb.ParticipantId;
				try
				{
					MultiplayerParticipant[] parts = ss.Participants;
					for (int i = 0; i < parts.Length; i++)
					{
						if (parts[i] != null && parts[i].PlayerId == fb.ParticipantId) { who = parts[i].DisplayName; break; }
					}
				}
				catch { }
				Log("[mp_coop_demo] 命令未生效 " + fb.ParticipantId + " " + fb.TypeId + " g=" + fb.GlobalSeq + ": " + fb.Reason);
				SetToast(who + " 的 " + fb.TypeId + " 未生效：" + fb.Reason);
			};
			theSession.Diverged += delegate(MultiplayerSession ss, MultiplayerDivergenceInfo info)
			{
				object db = null;
				try { db = ModSceneQuery.CurrentBoard(); } catch { }
				Log("[mp_coop_demo] 检测到分歧 tick=" + (info != null ? info.Tick : -1) + " -> 请求重同步 期望=" + (info != null ? info.ExpectedHash : string.Empty)
					+ " 实际=" + (info != null ? info.ActualHash : string.Empty) + " 说明=" + (info != null ? info.Detail : string.Empty)
					+ " 分量=[" + ModBoardCoopRuntime.DescribeStateComponents(db) + "]");
				// 分歧诊断：完整输出易漂移分量（投掷物/僵尸/植物）原文，便于定位差异对象。
				Log("[mp_coop_demo] 分歧原文 pj=" + ModBoardCoopRuntime.DescribeStateSection(db, "pj"));
				Log("[mp_coop_demo] 分歧原文 zb=" + ModBoardCoopRuntime.DescribeStateSection(db, "zb"));
				Log("[mp_coop_demo] 分歧原文 pl=" + ModBoardCoopRuntime.DescribeStateSection(db, "pl"));
			};
			theSession.Resynced += delegate(MultiplayerSession ss, MultiplayerDivergenceInfo info)
			{
				Log("[mp_coop_demo] 重同步完成 tick=" + (info != null ? info.Tick : -1));
			};
			theSession.Ended += delegate(MultiplayerSession ss, MultiplayerMatchResult result)
			{
				Log("[mp_coop_demo] 对局结束 tick=" + (result != null ? result.FinalTick : 0) + " 结果=" + (result != null ? result.ResultJson : "(null)") + " 哈希=" + (result != null ? result.FinalHash : string.Empty));
			};
			theSession.Closed += delegate(MultiplayerSession ss, MultiplayerDisconnectReason reason, string detail)
			{
				Log("[mp_coop_demo] 会话关闭: " + reason + " " + detail);
			};
			theSession.Disconnected += delegate(MultiplayerSession ss, MultiplayerDisconnectReason reason, string detail)
			{
				Log("[mp_coop_demo] 连接断开: " + reason + " " + detail + "（将自动重连）");
				SetToast("连接断开，正在重连…");
			};
			if (sPresenceHandler == null) sPresenceHandler = OnPresenceReceived;
			theSession.PresenceReceived += sPresenceHandler;
		}

		private static void StopSession()
		{
			MultiplayerSession s;
			Thread t;
			lock (sGate)
			{
				s = sSession; sSession = null; sPumping = false; t = sPump; sPump = null;
				sMainThreadDriven = false;
				sLockstepMode = false;
			}
			StopBeacon();
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			try { ModBoardCoopRuntime.DisableMirror(board); } catch { }
			try { ModBoardCoopRuntime.DisableHostInputCapture(board); } catch { }
			try { ModBoardCoopRuntime.DisableLockstep(board); } catch { }
			ResetRuntimeState();
			if (s != null)
			{
				try { s.Close(); } catch { }
			}
			if (t != null && t != Thread.CurrentThread)
			{
				try { t.Join(600); } catch { }
			}
		}

		private static void PumpLoop(MultiplayerSession theSession)
		{
			while (sPumping && theSession != null)
			{
				try
				{
					theSession.Update(0.02);
					DrainPendingCommands(theSession);
					DrainPresence(theSession);
					DrainCommandResults(theSession);
					if (theSession.IsHost) UpdateBeacon(theSession);
					MultiplayerSessionState st = theSession.State;
					if (st == MultiplayerSessionState.Lobby)
					{
						MultiplayerParticipant local = theSession.LocalParticipant;
						if (local != null && !local.Ready) theSession.SetReady(true);
						if (theSession.IsHost && sStartRequested)
						{
							sStartRequested = false;
							string reason;
							if (theSession.CanStartMatch(out reason))
							{
								string startReason;
								if (!theSession.StartMatch(out startReason)) Log("[mp_coop_demo] 开始对局失败: " + startReason);
								else Log("[mp_coop_demo] 对局已开始（真实 Board 房主权威 + 压缩快照流）");
							}
							else
							{
								Log("[mp_coop_demo] 开始对局失败: " + reason);
								SetToast("开始对局失败: " + reason);
							}
						}
					}
					else if (st == MultiplayerSessionState.Running)
					{
						string end = sPendingEndResult;
						if (theSession.IsHost && end != null)
						{
							// 在主线程 UpdateFrame 检测关卡结束/房主结束请求后，由 pump 线程在 tick 之外调用会话 API。
							sPendingEndResult = null;
							try { theSession.HostEndMatch(end, "host_end"); }
							catch (Exception ex) { Log("[mp_coop_demo] 结束对局失败: " + ex.Message); }
						}
					}
					else if (st == MultiplayerSessionState.Ended || st == MultiplayerSessionState.Closed)
					{
						break;
					}
				}
				catch (Exception ex)
				{
					Log("[mp_coop_demo] 驱动异常: " + ex.Message);
				}
				Thread.Sleep(20);
			}
		}

		private static void DrainPendingCommands(MultiplayerSession theSession)
		{
			while (true)
			{
				PendingCommand cmd;
				lock (sPendingCommandGate)
				{
					if (sPendingCommands.Count == 0) break;
					cmd = sPendingCommands.Dequeue();
				}
				if (theSession.State != MultiplayerSessionState.Running) continue;
				string err;
				long seq = theSession.SubmitCommand(cmd.Type, cmd.Payload, out err);
				if (seq <= 0) Log("[mp_coop_demo] 提交命令失败 " + cmd.Type + ": " + err);
			}
		}

		private static void DrainPresence(MultiplayerSession theSession)
		{
			string json = sLocalPresenceJson;
			if (json == null || json == sLastSentPresenceJson) return;
			if (theSession.State != MultiplayerSessionState.Running && theSession.State != MultiplayerSessionState.Paused) return;
			if (theSession.SendPresence(json)) sLastSentPresenceJson = json;
		}

		private static void DrainCommandResults(MultiplayerSession theSession)
		{
			for (int i = 0; i < 64; i++)
			{
				PendingResult r;
				lock (sPendingResultGate)
				{
					if (sPendingResults.Count == 0) break;
					r = sPendingResults.Dequeue();
				}
				if (!theSession.IsHost || r == null) continue;
				theSession.ReportCommandResult(r.GlobalSeq, r.Accepted, r.Reason);
			}
		}

		private static void OnClientAction(string theType, string thePayload)
		{
			// 房主（命令捕获模式）与客户端（镜像模式）都通过同一队列提交语义命令。
			MultiplayerSession s = sSession;
			if (s == null) return;
			if (s.State != MultiplayerSessionState.Running) return;
			PendingCommand cmd = new PendingCommand();
			cmd.Type = theType;
			cmd.Payload = thePayload;
			lock (sPendingCommandGate) sPendingCommands.Enqueue(cmd);
		}

		private static void OnPresenceReceived(MultiplayerSession s, string theParticipantId, string thePayload)
		{
			if (s == null || string.IsNullOrEmpty(theParticipantId)) return;
			if (theParticipantId == s.LocalPlayerId) return;
			JObject o;
			try { o = JObject.Parse(thePayload ?? "{}"); } catch { return; }
			PresenceState st = new PresenceState();
			st.X = IntOf(o, "x", -1);
			st.Y = IntOf(o, "y", -1);
			st.Bank = IntOf(o, "b", -1);
			st.Shovel = IntOf(o, "s", 0) != 0;
			st.LastMs = Environment.TickCount64;
			lock (sPresenceGate) sRemotePresence[theParticipantId] = st;
		}

		private static void SampleLocalPresence(MultiplayerSession theSession)
		{
			if (theSession.State != MultiplayerSessionState.Running && theSession.State != MultiplayerSessionState.Paused) return;
			long now = Environment.TickCount64;
			if (now - sLastPresenceSampleMs < PresenceIntervalMs) return;
			sLastPresenceSampleMs = now;
			int px = -1, py = -1;
			try { if (!ModUIApi.TryGetPointerPosition(out px, out py)) { px = -1; py = -1; } }
			catch { px = -1; py = -1; }
			int bank;
			bool shovel;
			ModBoardCoopRuntime.GetSelection(out bank, out shovel);
			sLocalPresenceJson = "{\"x\":" + px + ",\"y\":" + py + ",\"b\":" + bank + ",\"s\":" + (shovel ? 1 : 0) + "}";
		}

		// ---------------------------------------------------------------------
		// 主线程：应用队列中的命令、抓取房主真实 Board 快照、应用客户端快照
		// ---------------------------------------------------------------------
		private static void OnUpdateFrame(object theSender, ModFrameEventArgs theArgs)
		{
			MultiplayerSession s = sSession;
			if (s != null && sMainThreadDriven)
			{
				DriveLockstepSession(s);
				return;
			}
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			if (s == null)
			{
				// 没有会话时确保真实 Board 不处于镜像冻结/输入捕获状态。
				if (board != null)
				{
					if (ModBoardCoopRuntime.IsMirror(board)) ModBoardCoopRuntime.DisableMirror(board);
					if (ModBoardCoopRuntime.IsHostInputCaptured(board)) ModBoardCoopRuntime.DisableHostInputCapture(board);
				}
				return;
			}
			MultiplayerSessionState st = s.State;
			if (st == MultiplayerSessionState.Running || st == MultiplayerSessionState.Paused)
			{
				SampleLocalPresence(s);
				if (st == MultiplayerSessionState.Running)
				{
					if (s.IsHost) OnHostFrame(s, board);
					else OnClientFrame(s, board);
				}
				else if (board != null && ModBoardCoopRuntime.IsHostInputCaptured(board))
				{
					ModBoardCoopRuntime.RefreshLocalCursor(board);
				}
			}
			else if (st == MultiplayerSessionState.Ended)
			{
				if (board != null && ModBoardCoopRuntime.IsHostInputCaptured(board)) ModBoardCoopRuntime.DisableHostInputCapture(board);
				// 结束后冻结在最终真实棋盘画面，直到玩家主动离开会话。
				if (board != null && !s.IsHost)
				{
					// 先应用可能随 MatchEnded 同批到达的最后一张快照，再保持镜像冻结。
					OnClientFrame(s, board);
					if (!ModBoardCoopRuntime.IsMirror(board))
					{
						try { ModBoardCoopRuntime.EnableMirror(board); } catch { }
					}
				}
			}
			else if (board != null && ModBoardCoopRuntime.IsHostInputCaptured(board))
			{
				ModBoardCoopRuntime.DisableHostInputCapture(board);
			}
		}

		/// <summary>
		/// 锁步会话主线程驱动：每帧推进 session.Update（由此在主线程内触发 OnCommand/OnTick/CaptureState/RestoreState），
		/// 再处理大厅准备/开始、提交排队命令、存在感与真实 Board 的锁步冻结状态。
		/// </summary>
		private static void DriveLockstepSession(MultiplayerSession s)
		{
			if (s == null) return;
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			long now = Environment.TickCount64;
			long last = sLastMainUpdateMs;
			sLastMainUpdateMs = now;
			double dt = last == 0 ? 0.016 : (now - last) / 1000.0;
			if (dt < 0) dt = 0;
			if (dt > 0.05) dt = 0.05;
			try { s.Update(dt); }
			catch (Exception ex) { Log("[mp_coop_demo] 锁步会话 Update 异常: " + ex.Message); }

			MultiplayerSessionState st = s.State;
			if (st == MultiplayerSessionState.Lobby)
			{
				MultiplayerParticipant local = s.LocalParticipant;
				if (local != null && !local.Ready) s.SetReady(true);
				if (s.IsHost && sStartRequested)
				{
					sStartRequested = false;
					string reason;
					if (s.CanStartMatch(out reason))
					{
						string startErr;
						if (!s.StartMatch(out startErr))
						{
							Log("[mp_coop_demo] 锁步开始对局失败: " + startErr);
							SetToast("开始对局失败: " + startErr);
						}
						else Log("[mp_coop_demo] 锁步对局开始（种子=" + s.Seed + "，初始快照由房主下发）");
					}
					else
					{
						Log("[mp_coop_demo] 锁步开始对局失败: " + reason);
						SetToast("开始对局失败: " + reason);
					}
				}
			}

			if (s.IsHost && (st == MultiplayerSessionState.Running || st == MultiplayerSessionState.Paused))
			{
				string end = sPendingEndResult;
				if (end != null)
				{
					sPendingEndResult = null;
					try { s.HostEndMatch(end, "host_end"); }
					catch (Exception ex) { Log("[mp_coop_demo] 锁步结束对局失败: " + ex.Message); }
				}
			}

			DrainPendingCommands(s);
			SampleLocalPresence(s);
			DrainPresence(s);

			if (board == null) return;
			if (st == MultiplayerSessionState.Running || st == MultiplayerSessionState.Paused || st == MultiplayerSessionState.Frozen)
			{
				if (!ModBoardCoopRuntime.IsLockstep(board)) ModBoardCoopRuntime.EnableLockstep(board);
				if (!ModBoardCoopRuntime.IsInputCaptured(board)) ModBoardCoopRuntime.EnableInputCapture(board);
				else ModBoardCoopRuntime.RefreshLocalCursor(board);
				string pending = sPendingRestore;
				if (pending != null)
				{
					long pendingTick = sPendingRestoreTick;
					sPendingRestore = null;
					sPendingRestoreTick = -1;
					if (!ApplyLockstepRestore(board, pending, pendingTick)) { sPendingRestore = pending; sPendingRestoreTick = pendingTick; }
				}
			}
			else if (st == MultiplayerSessionState.Ended)
			{
				// 对局结束后释放锁步冻结，让玩家可以继续操作/离开关卡。
				if (ModBoardCoopRuntime.IsLockstep(board)) ModBoardCoopRuntime.DisableLockstep(board);
				if (ModBoardCoopRuntime.IsInputCaptured(board)) ModBoardCoopRuntime.DisableInputCapture(board);
				sPendingRestore = null;
			}
			else if (st == MultiplayerSessionState.Closed || st == MultiplayerSessionState.Disconnected)
			{
				// 断线等待重连期间保持棋盘冻结；会话彻底关闭时解冻。
				if (st == MultiplayerSessionState.Closed)
				{
					if (ModBoardCoopRuntime.IsLockstep(board)) ModBoardCoopRuntime.DisableLockstep(board);
					if (ModBoardCoopRuntime.IsInputCaptured(board)) ModBoardCoopRuntime.DisableInputCapture(board);
				}
			}
		}

		private static void OnHostFrame(MultiplayerSession s, object board)
		{
			if (board == null) return;
			if (!ModBoardCoopRuntime.IsHostInputCaptured(board)) ModBoardCoopRuntime.EnableHostInputCapture(board);
			else ModBoardCoopRuntime.RefreshLocalCursor(board);
			// 房主权威模式按真实时间推进本地长按（锁步模式由 StepLockstep 每逻辑 tick 推进）。
			ModBoardCoopRuntime.AdvanceLocalInput(board);
			ApplyQueuedHostCommands(s, board);
			if (sPendingEndResult != null) return;
			bool won;
			string reason;
			if (ModBoardCoopRuntime.IsFinished(board, out won, out reason))
			{
				string result = "{\"winner\":\"" + (won ? "plants" : "zombies") + "\",\"reason\":\"" + reason + "\"}";
				sPendingEndResult = result;
				// 结束前再抓一张最终快照，确保客户端停在终局画面。
				CaptureHostBoard(board, true);
				Log("[mp_coop_demo] 房主检测到关卡结束：" + reason + "，请求结束联机对局");
				return;
			}
			long now = Environment.TickCount64;
			if (now - sLastCaptureMs >= CaptureIntervalMs) CaptureHostBoard(board, false);
		}

		private static void CaptureHostBoard(object board, bool force)
		{
			sLastCaptureMs = Environment.TickCount64;
			int raw;
			string err;
			string snap = ModBoardCoopRuntime.CaptureSnapshot(board, out raw, out err);
			if (string.IsNullOrEmpty(snap))
			{
				if (sCaptureCount == 0 || (sCaptureCount % 50) == 0) Log("[mp_coop_demo] 房主抓取快照失败: " + err);
				return;
			}
			sHostSnapshot = snap;
			sHostSnapshotRaw = raw;
			sCaptureCount++;
			if (sCaptureCount == 1 || (sCaptureCount % 100) == 0)
			{
				Log("[mp_coop_demo] 房主快照 #" + sCaptureCount + " 原生字节=" + raw + " 压缩编码=" + snap.Length + " 字符 " + ModBoardCoopRuntime.DescribeBoard(board));
			}
		}

		private static void QueueCommandResult(long theGlobalSeq, bool theAccepted, string theReason)
		{
			// 主线程不直接触碰会话：统一由 pump 线程调用 ReportCommandResult。
			PendingResult r = new PendingResult();
			r.GlobalSeq = theGlobalSeq;
			r.Accepted = theAccepted;
			r.Reason = theReason;
			lock (sPendingResultGate) sPendingResults.Enqueue(r);
		}

		private static void ApplyQueuedHostCommands(MultiplayerSession s, object board)
		{
			for (int n = 0; n < 32; n++)
			{
				HostCommand cmd;
				lock (sHostCommandGate)
				{
					if (sHostCommands.Count == 0) break;
					cmd = sHostCommands.Dequeue();
				}
				string err = null;
				bool ok = false;
				JObject obj;
				try { obj = JObject.Parse(cmd.Payload ?? "{}"); } catch { err = "invalid_json"; obj = new JObject(); }
				if (cmd.Type == "ping") { ok = true; }
				else if (cmd.Type == "plant")
				{
					ok = ModBoardCoopRuntime.ApplyPlantCommand(board, IntOf(obj, "bank", -1), IntOf(obj, "seed", -1), IntOf(obj, "row", -1), IntOf(obj, "col", -1), out err);
				}
				else if (cmd.Type == "shovel")
				{
					ok = ModBoardCoopRuntime.ApplyShovelCommand(board, IntOf(obj, "row", -1), IntOf(obj, "col", -1), out err);
				}
				else if (cmd.Type == "collect")
				{
					ok = ModBoardCoopRuntime.ApplyCollectCommand(board, IntOf(obj, "i", -1), IntOf(obj, "type", -1), IntOf(obj, "x", 0), IntOf(obj, "y", 0), out err);
				}
				else if (cmd.Type == "cobcannon")
				{
					ok = ModBoardCoopRuntime.ApplyCobCannonCommand(board, IntOf(obj, "plant", -1), IntOf(obj, "x", 0), IntOf(obj, "y", 0), out err);
				}
				else if (cmd.Type == "hammer")
				{
					ok = ModBoardCoopRuntime.ApplyHammerCommand(board, IntOf(obj, "x", 0), IntOf(obj, "y", 0), out err);
				}
				else if (cmd.Type == "glove")
				{
					ok = ModBoardCoopRuntime.ApplyGloveCommand(board, IntOf(obj, "plant", -1), IntOf(obj, "fromCol", -1), IntOf(obj, "fromRow", -1),
						IntOf(obj, "toCol", -1), IntOf(obj, "toRow", -1), out err);
				}
				else if (cmd.Type == "form_bank")
				{
					ok = ModBoardCoopRuntime.ApplyFormBankCommand(board, IntOf(obj, "bank", -1), IntOf(obj, "to", -1), out err);
				}
				else if (cmd.Type == "form_plant")
				{
					ok = ModBoardCoopRuntime.ApplyFormPlantCommand(board, IntOf(obj, "plant", -1), IntOf(obj, "to", -1), out err);
				}
				else err = "unknown_command";
				if (ok)
				{
					sAppliedCommands++;
					if (sAppliedCommands <= 5 || (sAppliedCommands % 20) == 0)
					{
						Log("[mp_coop_demo] 房主应用 " + cmd.ParticipantId + " 的 " + cmd.Type + " @" + cmd.Tick + " g=" + cmd.GlobalSeq + "（累计 " + sAppliedCommands + "） " + ModBoardCoopRuntime.DescribeBoard(board));
					}
					if (s != null && cmd.GlobalSeq > 0) QueueCommandResult(cmd.GlobalSeq, true, null);
				}
				else
				{
					sRejectedCommands++;
					Log("[mp_coop_demo] 房主拒绝 " + cmd.ParticipantId + " 的 " + cmd.Type + " @" + cmd.Tick + " g=" + cmd.GlobalSeq + ": " + (err ?? "failed") + " payload=" + cmd.Payload);
					if (s != null && cmd.GlobalSeq > 0) QueueCommandResult(cmd.GlobalSeq, false, err ?? "failed");
				}
			}
		}

		private static void OnClientFrame(MultiplayerSession s, object board)
		{
			if (board == null)
			{
				if (sApplyFailCount == 0 || (sApplyFailCount % 200) == 0)
				{
					sApplyFailCount++;
					Log("[mp_coop_demo] 客户端等待真实关卡：当前没有 Board，无法载入房主快照");
				}
				return;
			}
			try
			{
				if (!ModBoardCoopRuntime.IsMirror(board)) ModBoardCoopRuntime.EnableMirror(board);
			}
			catch (Exception ex) { Log("[mp_coop_demo] 冻结客户端真实 Board 失败: " + ex.Message); }
			long tick = sClientSnapshotTick;
			string snap = sClientSnapshot;
			if (string.IsNullOrEmpty(snap) || tick == sAppliedClientTick) return;
			int raw;
			string err;
			// 镜像冻结端：Board.Update 不推进 EffectSystem，按距上次应用快照的真实时间补算表现帧（约 60fps，1..6 帧），
			// 让粒子/独立重动画/拖尾在两次快照之间继续播放；只推进表现层，不影响房主权威模拟。
			long nowMs = Environment.TickCount64;
			if (sLastMirrorCatchUpMs > 0)
			{
				long delta = nowMs - sLastMirrorCatchUpMs;
				if (delta > 0 && delta < 2000) sMirrorCatchUpAccumMs += delta;
			}
			sLastMirrorCatchUpMs = nowMs;
			int catchUpFrames = (int)(sMirrorCatchUpAccumMs / 16);
			if (catchUpFrames < 1) catchUpFrames = 1;
			if (catchUpFrames > 6) catchUpFrames = 6;
			sMirrorCatchUpAccumMs -= (long)catchUpFrames * 16;
			if (sMirrorCatchUpAccumMs < 0) sMirrorCatchUpAccumMs = 0;
			bool ok = ModBoardCoopRuntime.ApplySnapshot(board, snap, true, catchUpFrames, out raw, out err);
			if (!ok)
			{
				sApplyFailCount++;
				if (sApplyFailCount <= 5 || (sApplyFailCount % 100) == 0) Log("[mp_coop_demo] 客户端载入快照失败 tick=" + tick + " raw=" + raw + " err=" + err);
				return;
			}
			sAppliedClientTick = tick;
			sApplyCount++;
			if (sApplyCount <= 3 || (sApplyCount % 50) == 0)
			{
				Log("[mp_coop_demo] 客户端载入真实 Board 快照 tick=" + tick + " 原生字节=" + raw + "（累计 " + sApplyCount + "） " + ModBoardCoopRuntime.DescribeBoard(board));
			}
		}

		// ---------------------------------------------------------------------
		// 表现层：远端指针/手持卡 + 提示条 + 设置面板背景（UIDraw）
		// ---------------------------------------------------------------------
		private static void OnHudDraw(object theSender, ModDrawEventArgs theArgs)
		{
			try
			{
				if (sCfgOpen) DrawSettingsOverlay();
				MultiplayerSession s = sSession;
				if (s != null)
				{
					MultiplayerSessionState st = s.State;
					if (st == MultiplayerSessionState.Running || st == MultiplayerSessionState.Paused) DrawPresence(s);
				}
				DrawToast();
			}
			catch { }
		}

		private static SexyColor PresenceColor(int theIndex)
		{
			switch (((theIndex % 5) + 5) % 5)
			{
				case 0: return new SexyColor(235, 96, 96);
				case 1: return new SexyColor(96, 160, 245);
				case 2: return new SexyColor(110, 214, 128);
				case 3: return new SexyColor(245, 206, 92);
				default: return new SexyColor(206, 160, 245);
			}
		}

		private static void DrawPresence(MultiplayerSession theSession)
		{
			if (theSession == null) return;
			string[] ids = null;
			PresenceState[] states = null;
			long now = Environment.TickCount64;
			lock (sPresenceGate)
			{
				if (sRemotePresence.Count == 0) return;
				List<string> expired = null;
				List<string> idList = new List<string>();
				List<PresenceState> stateList = new List<PresenceState>();
				foreach (KeyValuePair<string, PresenceState> kv in sRemotePresence)
				{
					if (kv.Value == null) continue;
					if (now - kv.Value.LastMs > PresenceTtlMs)
					{
						if (expired == null) expired = new List<string>();
						expired.Add(kv.Key);
						continue;
					}
					idList.Add(kv.Key);
					stateList.Add(kv.Value);
				}
				if (expired != null) for (int i = 0; i < expired.Count; i++) sRemotePresence.Remove(expired[i]);
				if (idList.Count == 0) return;
				ids = idList.ToArray();
				states = stateList.ToArray();
			}
			MultiplayerParticipant[] parts = theSession.Participants;
			for (int i = 0; i < ids.Length; i++)
			{
				PresenceState st = states[i];
				if (st == null || st.X < 0 || st.Y < 0) continue;
				string name = ids[i];
				int colorIndex = i;
				for (int k = 0; k < parts.Length; k++)
				{
					if (parts[k] == null) continue;
					if (parts[k].PlayerId == ids[i])
					{
						if (!string.IsNullOrEmpty(parts[k].DisplayName)) name = parts[k].DisplayName;
						colorIndex = k;
						break;
					}
				}
				SexyColor color = PresenceColor(colorIndex);
				int x = st.X, y = st.Y;
				ModDrawApi.FillRect(x - 4, y - 4, 9, 9, new SexyColor(10, 14, 24, 200));
				ModDrawApi.FillRect(x - 3, y - 3, 7, 7, color);
				ModDrawApi.FillRect(x - 1, y - 1, 3, 3, new SexyColor(255, 255, 255, 235));
				string label = name;
				if (st.Shovel) label += " [铲子]";
				else if (st.Bank >= 0) label += " [选卡 " + (st.Bank + 1) + "]";
				int tw = ModDrawApi.MeasureTextWidth(label);
				int lx = x + 10;
				if (lx + tw > ModDrawApi.ScreenWidth - 4) lx = Math.Max(4, x - 10 - tw);
				int ly = y - 18;
				if (ly < 2) ly = y + 10;
				int th = ModDrawApi.MeasureTextHeight();
				ModDrawApi.FillRect(lx - 3, ly - 2, tw + 6, th + 4, new SexyColor(8, 12, 20, 190));
				ModDrawApi.DrawText(label, lx, ly, color, DrawStringJustification.DS_ALIGN_LEFT);
			}
		}

		private static void DrawToast()
		{
			string text = sToastText;
			if (string.IsNullOrEmpty(text) || Environment.TickCount64 > sToastUntilMs) return;
			int tw = ModDrawApi.MeasureTextWidth(text);
			int th = ModDrawApi.MeasureTextHeight();
			int x = Math.Max(8, (ModDrawApi.ScreenWidth - tw) / 2);
			int y = Math.Max(8, ModDrawApi.ScreenHeight - 64);
			ModDrawApi.FillRect(x - 10, y - 5, tw + 20, th + 10, new SexyColor(24, 16, 16, 220));
			ModDrawApi.DrawOutlineRect(x - 10, y - 5, tw + 20, th + 10, new SexyColor(220, 120, 100), 1);
			ModDrawApi.DrawText(text, x, y, new SexyColor(255, 226, 214));
		}

		private static void DrawSettingsOverlay()
		{
			int x, y, w, h;
			CfgBounds(out x, out y, out w, out h);
			ModDrawApi.FillRect(x, y, w, h, new SexyColor(24, 32, 44, 244));
			ModDrawApi.DrawOutlineRect(x, y, w, h, new SexyColor(210, 188, 120), 2);
			ModDrawApi.DrawText("联机合作：房间地址设置", x + w / 2, y + 16, new SexyColor(255, 224, 140), DrawStringJustification.DS_ALIGN_CENTER);
			ModDrawApi.DrawText("房主地址（IP 或主机名，可带 :端口）", x + 24, y + 72, new SexyColor(200, 214, 226), DrawStringJustification.DS_ALIGN_LEFT);
			ModDrawApi.DrawText("端口", x + 24, y + 118, new SexyColor(200, 214, 226), DrawStringJustification.DS_ALIGN_LEFT);
			ModDrawApi.DrawText("加入房间与创建房间均使用此地址/端口；保存后写入游戏目录 mp_coop_demo.json。", x + 24, y + 206, new SexyColor(150, 164, 178), DrawStringJustification.DS_ALIGN_LEFT);
		}
	}
}
