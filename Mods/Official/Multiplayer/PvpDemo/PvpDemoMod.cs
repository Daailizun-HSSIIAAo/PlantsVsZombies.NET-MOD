// ============================================================================
// 联机框架官方示例 MOD：植物对植物 PvP（mp_pvp_demo:pvp_plants）
// * 规则完全由本 MOD 定义：两个植物玩家（红/蓝两队、各自独立阳光与基地耐久）、
//   观战槽位、命令 deploy / strike / ping、固定 tick 自然增长与胜负判定。
// * 宿主只提供联机会话框架；本文件不修改宿主任何规则代码。
// * 主菜单「MOD 菜单」提供创建/加入/离开房间入口（TCP 直连，默认端口 27015），
//   后台线程驱动会话 Update，双开两进程即可体验完整链路。
// * MP-15：棋盘内 HUD（ModEvents.SubscribeUIDraw + ModDrawApi）只读展示本机/远端/
//   卡组费用/简化战场/状态与结果；纯客户端表现，不进入模拟状态与哈希，可随时开关。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using Lawn.Modding;
using Sexy;
using Sexy.TodLib;

namespace MpPvpDemo
{
	public static class PvpDemoMod
	{
		public const string ModId = "mp_pvp_demo";
		public const string ModeId = "mp_pvp_demo:pvp_plants";
		public const string ModeVersion = "1.0.0";
		public const int DefaultPort = 27015;
		private const int InitialSun = 100;
		private const int MaxSun = 300;
		private const int SunGrant = 25;
		private const int SunIntervalTicks = 20;
		private const int DeployCost = 50;
		private const int StrikeCost = 25;
		private const int StrikeDamage = 15;
		private const int BaseHp = 100;
		private const int TimeoutTicks = 3000;
		private const int Rows = 5;
		private const int Cols = 9;

		private static bool sLoaded;
		private static readonly object sGate = new object();
		private static volatile MultiplayerSession sSession;
		private static Thread sPump;
		private static volatile bool sPumping;
		private static volatile bool sHudEnabled = true;
		private static volatile HudSnapshot sHud;
		private static volatile string sLastEvent = string.Empty;
		private static Action sUnsubHud;
		private static int sHudErrors;
		private static ModCustomWidget sHudCloseWidget;
		private const int HudCloseW = 24;
		private const int HudCloseH = 20;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			try
			{
				ModMultiplayer.RegisterMode(DefineMode(), CreateCallbacks());
				ModMenuRegistry.RegisterItem(ModId + ".host", "联机 PvP：创建房间（TCP " + DefaultPort + "，等待对手）", HostSession, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".join", "联机 PvP：加入房间（127.0.0.1:" + DefaultPort + "）", JoinSession, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".leave", "联机 PvP：离开/关闭当前联机会话", LeaveSession, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".hud", HudToggleLabel(), ToggleHud, ModMenuScope.Menu);
				if (sUnsubHud == null) sUnsubHud = ModEvents.SubscribeUIDraw(OnHudDraw, false);
				EnsureHudCloseButton();
				Console.WriteLine("[mp_pvp_demo] 已注册模式 " + ModeId + "、联机菜单入口与棋盘 HUD");
			}
			catch (Exception ex)
			{
				sLoaded = false;
				Console.WriteLine("[mp_pvp_demo] 初始化失败: " + ex.Message);
			}
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			Action unsub = sUnsubHud;
			sUnsubHud = null;
			try { if (unsub != null) unsub(); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".hud"); } catch { }
			ModCustomWidget closeWidget = sHudCloseWidget;
			sHudCloseWidget = null;
			if (closeWidget != null) { try { ModUIApi.RemoveWidgetByHandle(closeWidget.Handle); } catch { } }
			sHud = null;
			sLastEvent = string.Empty;
			StopSession();
			sLoaded = false;
		}

		// ---------------------------------------------------------------------
		// 模式定义与回调
		// ---------------------------------------------------------------------
		private static MultiplayerModeDefinition DefineMode()
		{
			return new MultiplayerModeDefinition
			{
				Id = ModeId,
				DisplayName = "植物 PvP（示例）",
				Version = ModeVersion,
				Description = "两位植物玩家各自拥有独立阳光与基地耐久：deploy 放置植物，strike 消耗阳光轰击对手基地；基地归零或超时判负。",
				MinPlayers = 2,
				MaxPlayers = 2,
				Slots = new MultiplayerSlotDefinition[]
				{
					new MultiplayerSlotDefinition("p1", "red", "plants_a", "植物玩家 A（红队）"),
					new MultiplayerSlotDefinition("p2", "blue", "plants_b", "植物玩家 B（蓝队）"),
					new MultiplayerSlotDefinition("spec", "", "", "观战者", true)
				},
				Commands = new string[] { "deploy", "strike", "ping" }
			};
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
				Console.WriteLine("[mp_pvp_demo] 表现事件 " + type + " " + payload);
			};
			cb.OnMatchEnded = delegate(MultiplayerModeContext ctx, MultiplayerMatchResult result)
			{
				Console.WriteLine("[mp_pvp_demo] 对局结束: " + (result != null ? result.ResultJson : "(null)"));
			};
			return cb;
		}

		private static void OnSessionStart(MultiplayerModeContext ctx)
		{
			MultiplayerParticipant[] parts = ctx.Participants;
			for (int i = 0; i < parts.Length; i++)
			{
				MultiplayerParticipant p = parts[i];
				if (p == null || p.IsSpectator) continue;
				MultiplayerPlayerState st = ctx.GetPlayer(p.PlayerId);
				st.SetInt("sun", InitialSun);
				st.SetInt("base", BaseHp);
				st.SetInt("deploys", 0);
				st.SetInt("strikes", 0);
				st.SetInt("pings", 0);
				st.SetString("slot", p.SlotId ?? string.Empty);
			}
			ctx.Entities.ClearCustomRelations();
			// 两队默认互为敌对（不同 TeamId）；显式声明一遍便于阅读与扩展。
			ctx.Entities.SetTeamRelation("red", "blue", MultiplayerTeamRelation.Hostile);
		}

		private static bool ValidateCommand(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload, out string reason)
		{
			reason = null;
			if (p == null || p.IsSpectator) { reason = "spectator_no_command"; return false; }
			if (type == "ping") return true;
			JToken token;
			string perr;
			if (!MultiplayerJson.TryParse(payload ?? "{}", 2048, 12, out token, out perr) || !(token is JObject))
			{
				reason = "invalid_payload"; return false;
			}
			JObject obj = (JObject)token;
			if (type == "deploy")
			{
				int row = MultiplayerJson.GetInt(obj, "row", -1);
				int col = MultiplayerJson.GetInt(obj, "col", -1);
				if (row < 0 || row >= Rows || col < 0 || col >= Cols) { reason = "cell_out_of_range"; return false; }
				return true;
			}
			if (type == "strike")
			{
				string targetSlot = MultiplayerJson.GetString(obj, "targetSlot", string.Empty);
				MultiplayerParticipant target = FindBySlot(ctx, targetSlot);
				if (target == null || target.IsSpectator || target.PlayerId == p.PlayerId) { reason = "invalid_target"; return false; }
				return true;
			}
			reason = "unknown_command";
			return false;
		}

		private static void OnCommand(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload)
		{
			if (p == null || p.IsSpectator) return;
			MultiplayerPlayerState st = ctx.GetPlayer(p.PlayerId);
			if (type == "ping")
			{
				st.AddInt("pings", 1);
				if (ctx.IsHost) ctx.SendEvent("pvp.ping", "{\"from\":\"" + p.PlayerId + "\"}");
				return;
			}
			JObject obj = null;
			try { JObject parsed = JObject.Parse(payload ?? "{}"); obj = parsed; } catch { obj = null; }
			if (obj == null) return;
			if (type == "deploy")
			{
				if (!st.TrySpend("sun", DeployCost))
				{
					if (ctx.IsHost) ctx.SendEvent("pvp.reject", "{\"from\":\"" + p.PlayerId + "\",\"code\":\"not_enough_sun\"}");
					return;
				}
				int row = MultiplayerJson.GetInt(obj, "row", 0);
				int col = MultiplayerJson.GetInt(obj, "col", 0);
				MultiplayerEntity e = ctx.Entities.Spawn(p.PlayerId, "plant", col, row, 20, type);
				st.AddInt("deploys", 1);
				if (ctx.IsHost) ctx.SendEvent("pvp.deploy", "{\"from\":\"" + p.PlayerId + "\",\"entity\":" + (e != null ? e.Id : 0) + ",\"row\":" + row + ",\"col\":" + col + "}");
				return;
			}
			if (type == "strike")
			{
				MultiplayerParticipant target = FindBySlot(ctx, MultiplayerJson.GetString(obj, "targetSlot", string.Empty));
				if (target == null || target.IsSpectator || target.PlayerId == p.PlayerId) return;
				if (!st.TrySpend("sun", StrikeCost))
				{
					if (ctx.IsHost) ctx.SendEvent("pvp.reject", "{\"from\":\"" + p.PlayerId + "\",\"code\":\"not_enough_sun\"}");
					return;
				}
				MultiplayerPlayerState tst = ctx.GetPlayer(target.PlayerId);
				int remaining = tst.AddInt("base", -StrikeDamage);
				st.AddInt("strikes", 1);
				// 同时摧毁目标的一株植物（按实体 Id 最小优先，保证各端一致）。
				MultiplayerEntity victim = null;
				MultiplayerEntity[] all = ctx.Entities.All();
				for (int i = 0; i < all.Length; i++)
				{
					MultiplayerEntity e = all[i];
					if (e == null || e.OwnerId != target.PlayerId || !e.IsAlive) continue;
					if (victim == null || e.Id < victim.Id) victim = e;
				}
				if (victim != null) victim.Kill();
				if (ctx.IsHost)
				{
					ctx.SendEvent("pvp.strike", "{\"from\":\"" + p.PlayerId + "\",\"target\":\"" + target.PlayerId + "\",\"base\":" + remaining + "}");
					if (remaining <= 0)
					{
						ctx.EndMatch("{\"winner\":\"" + p.PlayerId + "\",\"loser\":\"" + target.PlayerId + "\",\"reason\":\"base_destroyed\"}");
					}
				}
			}
		}

		private static void OnTick(MultiplayerModeContext ctx, long tick)
		{
			if (tick > 0 && tick % SunIntervalTicks == 0)
			{
				MultiplayerParticipant[] parts = ctx.Participants;
				for (int i = 0; i < parts.Length; i++)
				{
					MultiplayerParticipant p = parts[i];
					if (p == null || p.IsSpectator) continue;
					MultiplayerPlayerState st = ctx.GetPlayer(p.PlayerId);
					int sun = st.GetInt("sun", 0);
					if (sun < MaxSun) st.SetInt("sun", Math.Min(MaxSun, sun + SunGrant));
				}
			}
			if (ctx.IsHost && tick >= TimeoutTicks)
			{
				// 超时判定：比较双方基地耐久；同耐久为平局。
				MultiplayerParticipant[] parts = ctx.Participants;
				MultiplayerParticipant best = null, second = null;
				int bestBase = int.MinValue, secondBase = int.MinValue;
				for (int i = 0; i < parts.Length; i++)
				{
					MultiplayerParticipant p = parts[i];
					if (p == null || p.IsSpectator) continue;
					int b = ctx.GetPlayer(p.PlayerId).GetInt("base", 0);
					if (b > bestBase) { second = best; secondBase = bestBase; best = p; bestBase = b; }
					else if (b > secondBase) { second = p; secondBase = b; }
				}
				if (best != null && second != null && bestBase > secondBase)
					ctx.EndMatch("{\"winner\":\"" + best.PlayerId + "\",\"loser\":\"" + second.PlayerId + "\",\"reason\":\"timeout\"}");
				else
					ctx.EndMatch("{\"winner\":\"\",\"reason\":\"timeout_draw\"}");
			}
		}

		private static MultiplayerParticipant FindBySlot(MultiplayerModeContext ctx, string slotId)
		{
			if (string.IsNullOrEmpty(slotId)) return null;
			MultiplayerParticipant[] parts = ctx.Participants;
			for (int i = 0; i < parts.Length; i++)
			{
				MultiplayerParticipant p = parts[i];
				if (p != null && string.Equals(p.SlotId, slotId, StringComparison.OrdinalIgnoreCase)) return p;
			}
			return null;
		}

		// ---------------------------------------------------------------------
		// 快照 / 哈希（规范化：按参与者 PlayerId 排序、实体按 Id 排序）
		// ---------------------------------------------------------------------
		private static readonly string[] sStateKeys = new string[] { "sun", "base", "deploys", "strikes", "pings" };

		private static string CaptureState(MultiplayerModeContext ctx)
		{
			JObject root = new JObject();
			JObject players = new JObject();
			MultiplayerParticipant[] parts = ctx.Participants;
			List<string> ids = new List<string>();
			for (int i = 0; i < parts.Length; i++)
			{
				if (parts[i] == null || parts[i].IsSpectator) continue;
				ids.Add(parts[i].PlayerId);
			}
			ids.Sort(StringComparer.Ordinal);
			for (int i = 0; i < ids.Count; i++)
			{
				MultiplayerPlayerState st = ctx.GetPlayer(ids[i]);
				JObject po = new JObject();
				for (int k = 0; k < sStateKeys.Length; k++) po[sStateKeys[k]] = st.GetInt(sStateKeys[k], 0);
				players[ids[i]] = po;
			}
			root["players"] = players;
			JArray entities = new JArray();
			MultiplayerEntity[] all = ctx.Entities.All();
			List<MultiplayerEntity> sorted = new List<MultiplayerEntity>();
			for (int i = 0; i < all.Length; i++) if (all[i] != null) sorted.Add(all[i]);
			sorted.Sort(delegate(MultiplayerEntity a, MultiplayerEntity b) { return a.Id.CompareTo(b.Id); });
			for (int i = 0; i < sorted.Count; i++)
			{
				MultiplayerEntity e = sorted[i];
				JObject eo = new JObject();
				eo["id"] = e.Id; eo["owner"] = e.OwnerId ?? string.Empty; eo["kind"] = e.Kind ?? string.Empty;
				eo["x"] = e.X; eo["y"] = e.Y; eo["hp"] = e.Hp; eo["max"] = e.MaxHp; eo["alive"] = e.IsAlive;
				entities.Add(eo);
			}
			root["entities"] = entities;
			return root.ToString(Newtonsoft.Json.Formatting.None);
		}

		private static void RestoreState(MultiplayerModeContext ctx, string json)
		{
			if (string.IsNullOrEmpty(json)) return;
			JObject root;
			try { root = JObject.Parse(json); } catch { return; }
			JObject players = root["players"] as JObject;
			if (players != null)
			{
				foreach (JProperty prop in players.Properties())
				{
					MultiplayerPlayerState st = ctx.GetPlayer(prop.Name);
					JObject po = prop.Value as JObject;
					if (po == null) continue;
					for (int k = 0; k < sStateKeys.Length; k++) st.SetInt(sStateKeys[k], MultiplayerJson.GetInt(po, sStateKeys[k], 0));
				}
			}
			JArray entities = root["entities"] as JArray;
			ctx.Entities.RemoveAll(delegate(MultiplayerEntity e) { return true; });
			if (entities == null) return;
			for (int i = 0; i < entities.Count; i++)
			{
				JObject eo = entities[i] as JObject;
				if (eo == null) continue;
				MultiplayerEntity spawned = ctx.Entities.Spawn(
					MultiplayerJson.GetString(eo, "owner", string.Empty),
					MultiplayerJson.GetString(eo, "kind", string.Empty),
					MultiplayerJson.GetInt(eo, "x", 0),
					MultiplayerJson.GetInt(eo, "y", 0),
					MultiplayerJson.GetInt(eo, "max", 1),
					null);
				if (spawned == null) continue;
				int hp = MultiplayerJson.GetInt(eo, "hp", spawned.Hp);
				spawned.Hp = Math.Max(0, Math.Min(spawned.MaxHp, hp));
				if (!MultiplayerJson.GetBool(eo, "alive", true) || spawned.Hp <= 0) spawned.Kill();
			}
		}

		private static string ComputeStateHash(MultiplayerModeContext ctx)
		{
			return MultiplayerProtocol.Sha256Hex(CaptureState(ctx));
		}

		// ---------------------------------------------------------------------
		// 主菜单入口：创建 / 加入 / 离开（TCP 直连演示）
		// ---------------------------------------------------------------------
		private static void HostSession()
		{
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = "植物玩家-房主";
			cfg.ModeId = ModeId;
			cfg.TransportId = "tcp";
			cfg.Port = DefaultPort;
			cfg.TickRate = 50;
			string err;
			MultiplayerSession s = ModMultiplayer.StartHost(cfg, out err);
			if (s == null) { Console.WriteLine("[mp_pvp_demo] 创建房间失败: " + err); return; }
			Console.WriteLine("[mp_pvp_demo] 房间已创建，TCP 端口 " + s.LocalPort + "，等待对手加入");
			StartPump(s);
		}

		private static void JoinSession()
		{
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = "植物玩家-挑战者";
			cfg.ModeId = ModeId;
			cfg.TransportId = "tcp";
			cfg.Address = "127.0.0.1";
			cfg.Port = DefaultPort;
			cfg.AutoReconnect = true;
			string err;
			MultiplayerSession s = ModMultiplayer.Connect(cfg, out err);
			if (s == null) { Console.WriteLine("[mp_pvp_demo] 加入房间失败: " + err); return; }
			Console.WriteLine("[mp_pvp_demo] 正在连接 127.0.0.1:" + DefaultPort + " ...");
			StartPump(s);
		}

		private static void LeaveSession()
		{
			MultiplayerSession s = sSession;
			StopSession();
			if (s != null) Console.WriteLine("[mp_pvp_demo] 已离开联机会话");
		}

		// ---------------------------------------------------------------------
		// 后台驱动：Update 轮询 + 自动准备/开局/演示命令
		// ---------------------------------------------------------------------
		private static void StartPump(MultiplayerSession theSession)
		{
			lock (sGate)
			{
				sSession = theSession;
				sPumping = true;
				sHud = null;
				sLastEvent = string.Empty;
				sHudErrors = 0;
				sPump = new Thread(delegate() { PumpLoop(theSession); });
				sPump.IsBackground = true;
				sPump.Name = "mp_pvp_demo_pump";
				sPump.Start();
			}
			theSession.StateChanged += delegate(MultiplayerSession s) { Console.WriteLine("[mp_pvp_demo] 状态 -> " + s.State + (string.IsNullOrEmpty(s.LastError) ? string.Empty : " (" + s.LastError + ")")); };
			theSession.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { Console.WriteLine("[mp_pvp_demo] 命令被拒绝 " + fb.TypeId + " #" + fb.ClientSeq + ": " + fb.Code + " " + fb.Reason); };
			theSession.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Console.WriteLine("[mp_pvp_demo] 检测到分歧 tick=" + info.Tick + " 期望=" + info.ExpectedHash + " 实际=" + info.ActualHash + " -> 请求重同步"); };
			theSession.Resynced += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Console.WriteLine("[mp_pvp_demo] 重同步完成 tick=" + info.Tick); };
			theSession.EphemeralEvent += delegate(MultiplayerSession s, string type, string payload)
			{
				try { sLastEvent = (type ?? string.Empty) + " " + (payload ?? string.Empty); } catch { }
			};
			theSession.Ended += delegate(MultiplayerSession s, MultiplayerMatchResult result)
			{
				Console.WriteLine("[mp_pvp_demo] 对局结束 tick=" + (result != null ? result.FinalTick : 0) + " 结果=" + (result != null ? result.ResultJson : "(null)") + " 哈希=" + (result != null ? result.FinalHash : string.Empty));
			};
			theSession.Closed += delegate(MultiplayerSession s, MultiplayerDisconnectReason reason, string detail) { Console.WriteLine("[mp_pvp_demo] 会话关闭: " + reason + " " + detail); };
			theSession.Disconnected += delegate(MultiplayerSession s, MultiplayerDisconnectReason reason, string detail) { Console.WriteLine("[mp_pvp_demo] 连接断开: " + reason + " " + detail); };
		}

		private static void StopSession()
		{
			MultiplayerSession s;
			Thread t;
			lock (sGate)
			{
				s = sSession; sSession = null; sPumping = false; t = sPump; sPump = null;
			}
			sHud = null;
			sLastEvent = string.Empty;
			if (s != null)
			{
				try { s.Close(); } catch { }
			}
			if (t != null && t != Thread.CurrentThread)
			{
				try { t.Join(500); } catch { }
			}
		}

		private static void PumpLoop(MultiplayerSession theSession)
		{
			long lastBucket = -1;
			while (sPumping && theSession != null)
			{
				try
				{
					theSession.Update(0.02);
					MultiplayerSessionState st = theSession.State;
					PublishHud(theSession);
					if (st == MultiplayerSessionState.Closed) { PublishHud(theSession); break; }
					if (st == MultiplayerSessionState.Lobby)
					{
						MultiplayerParticipant local = theSession.LocalParticipant;
						if (local != null && !local.Ready) theSession.SetReady(true);
						if (theSession.IsHost)
						{
							string reason;
							if (theSession.CanStartMatch(out reason)) theSession.StartMatch();
						}
						PublishHud(theSession);
					}
					else if (st == MultiplayerSessionState.Running)
					{
						long bucket = theSession.CurrentTick / 40;
						if (bucket != lastBucket)
						{
							lastBucket = bucket;
							SubmitDemoCommand(theSession);
						}
					}
					else if (st == MultiplayerSessionState.Ended)
					{
						PublishHud(theSession);
						break;
					}
				}
				catch (Exception ex)
				{
					Console.WriteLine("[mp_pvp_demo] 驱动异常: " + ex.Message);
				}
				Thread.Sleep(20);
			}
		}

		private static void SubmitDemoCommand(MultiplayerSession theSession)
		{
			MultiplayerParticipant local = theSession.LocalParticipant;
			if (local == null || local.IsSpectator) return;
			string err;
			long n = theSession.CurrentTick / 40;
			if (n % 3 == 0)
			{
				theSession.SubmitCommand("ping", "{}", out err);
				return;
			}
			if (n % 3 == 1)
			{
				int row = (int)((n / 3) % Rows);
				int col = (int)((n / 3) % Cols);
				theSession.SubmitCommand("deploy", "{\"row\":" + row + ",\"col\":" + col + "}", out err);
				return;
			}
			MultiplayerParticipant[] parts = theSession.Participants;
			for (int i = 0; i < parts.Length; i++)
			{
				MultiplayerParticipant p = parts[i];
				if (p == null || p.IsSpectator || p.PlayerId == local.PlayerId) continue;
				if (p.TeamId == local.TeamId) continue;
				theSession.SubmitCommand("strike", "{\"targetSlot\":\"" + (p.SlotId ?? string.Empty) + "\"}", out err);
				return;
			}
		}

		// =====================================================================
		// MP-15 棋盘 HUD（纯客户端表现）
		// * pump 线程在 Update 后生成不可变快照；UI 线程只读快照，完全不触碰
		//   MultiplayerSession / 模拟状态，也不参与 CaptureState / ComputeStateHash。
		// * 所有文本经 ModDrawApi 默认字体绘制，并按运行期 MeasureTextHeight 自适应缩放
		//   （资源包字体 24px / 原版字体都能稳定落在约 19px 行高），面板宽高、行距与
		//   截断宽度均按实际度量计算，兼容 800×480 与宽屏。
		// * 开关只决定是否绘制；绘制/快照异常全部隔离，不影响对局推进与结果。
		// =====================================================================
		private sealed class HudPlayer
		{
			public string PlayerId = string.Empty;
			public string Name = string.Empty;
			public string SlotId = string.Empty;
			public string TeamId = string.Empty;
			public bool IsLocal;
			public bool IsHost;
			public bool Connected;
			public bool Ready;
			public bool Active;
			public bool IsSpectator;
			public int Resource;
			public int Base;
			public int Units;
			public int Deploys;
			public int Strikes;
			public int Pings;
			public SexyColor Color;
		}

		private sealed class HudEntity
		{
			public int Id;
			public string Owner = string.Empty;
			public string Kind = string.Empty;
			public int X;
			public int Y;
			public int Hp;
			public int MaxHp;
			public bool Alive;
		}

		private sealed class HudSnapshot
		{
			public MultiplayerSessionState State;
			public long Tick;
			public long FinalTick;
			public int TickRate;
			public bool IsHost;
			public bool HasResult;
			public string LocalId = string.Empty;
			public HudPlayer Local;
			public HudPlayer[] Players = new HudPlayer[0];
			public HudPlayer[] Spectators = new HudPlayer[0];
			public HudEntity[] Entities = new HudEntity[0];
			public string Winner = string.Empty;
			public string Loser = string.Empty;
			public string Reason = string.Empty;
			public string LastEvent = string.Empty;
			public string LastError = string.Empty;
		}

		private struct HudCommand
		{
			public string Name;
			public int Cost;
			public string Desc;
		}

		private static readonly HudCommand[] sCommands = new HudCommand[]
		{
			new HudCommand { Name = "deploy", Cost = DeployCost, Desc = "放置植物" },
			new HudCommand { Name = "strike", Cost = StrikeCost, Desc = "轰击对手" },
			new HudCommand { Name = "ping", Cost = 0, Desc = "标记/问候" }
		};

		private static readonly SexyColor ColText = new SexyColor(235, 240, 248);
		private static readonly SexyColor ColMuted = new SexyColor(158, 172, 192);
		private static readonly SexyColor ColGold = new SexyColor(255, 224, 120);
		private static readonly SexyColor ColGood = new SexyColor(130, 235, 150);
		private static readonly SexyColor ColBad = new SexyColor(255, 110, 110);
		private static readonly SexyColor ColWarn = new SexyColor(255, 205, 90);

		// 默认字体经本地化渲染路径绘制（Font.DrawStringToBatch 不采用显式 theScale），
		// 实际宽度约为 24px 字号的 0.88 倍（Arial≈0.88 / Yahei≈0.87，这里取 0.88 保守值）；
		// 行高仍按 MeasureTextHeight 自适应，资源包字体下稳定为 lineH=20 / step=23。
		private const float RenderingFontScale = 0.88f;
		private static int sHudLineH = 19;
		private static int sHudLineStep = 22;

		private static string HudToggleLabel()
		{
			return "联机 PvP：" + (sHudEnabled ? "关闭" : "开启") + "棋盘 HUD";
		}

		private static void ToggleHud()
		{
			sHudEnabled = !sHudEnabled;
			if (!sHudEnabled) HideHudCloseButton();
			try { ModMenuRegistry.RegisterItem(ModId + ".hud", HudToggleLabel(), ToggleHud, ModMenuScope.Menu); } catch { }
			Console.WriteLine("[mp_pvp_demo] 棋盘 HUD 已" + (sHudEnabled ? "开启" : "关闭") + "（仅影响绘制，不影响模拟/哈希）");
		}

		private static void EnsureHudCloseButton()
		{
			if (sHudCloseWidget != null) return;
			try
			{
				sHudCloseWidget = ModUIApi.AddCustomWidget(new ModCustomWidget
				{
					Id = ModId + ".hud_close",
					Rect = new ModUIRect(0, 0, HudCloseW, HudCloseH),
					Visible = false,
					Enabled = true,
					Focusable = false,
					Draggable = false,
					ClipToPanel = false,
					DrawInNonLevelScenes = false,
					ZOrder = 6000,
					Tooltip = "关闭",
					OnDraw = DrawHudCloseButton,
					OnClick = OnHudCloseClick
				});
			}
			catch (Exception ex)
			{
				Console.WriteLine("[mp_pvp_demo] HUD 关闭按钮创建失败: " + ex.Message);
			}
		}

		private static void ShowHudCloseButton(int panelX, int panelY, int panelW)
		{
			ModCustomWidget widget = sHudCloseWidget;
			if (widget == null) return;
			widget.Rect = new ModUIRect(panelX + panelW - HudCloseW - 6, panelY + 4, HudCloseW, HudCloseH);
			widget.Visible = true;
		}

		private static void HideHudCloseButton()
		{
			ModCustomWidget widget = sHudCloseWidget;
			if (widget != null && widget.Visible) widget.SetVisible(false);
		}

		private static void DrawHudCloseButton(ModCustomWidget widget, ModDrawContext draw)
		{
			ModUIRect r = widget.Rect;
			SexyColor bg = widget.IsPressed ? new SexyColor(170, 58, 62, 242) : (widget.IsHovered ? new SexyColor(122, 44, 50, 236) : new SexyColor(48, 32, 38, 228));
			SexyColor border = widget.IsHovered || widget.IsPressed ? new SexyColor(255, 170, 170, 255) : new SexyColor(190, 105, 110, 235);
			ModDrawApi.FillRect(r.X, r.Y, r.Width, r.Height, bg);
			ModDrawApi.DrawOutlineRect(r.X, r.Y, r.Width, r.Height, border, 1);
			ModDrawApi.DrawText("×", r.X + r.Width / 2, r.Y - 1, new SexyColor(255, 238, 238), DrawStringJustification.DS_ALIGN_CENTER);
		}

		private static void OnHudCloseClick(ModCustomWidget widget, ModUIPointerEvent e)
		{
			if (!sHudEnabled) return;
			ToggleHud();
		}

		private static void PublishHud(MultiplayerSession theSession)
		{
			try
			{
				if (!sPumping || theSession == null || !ReferenceEquals(theSession, sSession)) return;
				MultiplayerSessionState state = theSession.State;
				long tick = theSession.CurrentTick;
				MultiplayerParticipant[] parts = theSession.Participants ?? new MultiplayerParticipant[0];
				MultiplayerParticipant local = theSession.LocalParticipant;
				MultiplayerMatchResult res = theSession.Result;
				MultiplayerMatchState ms = theSession.MatchState;
				List<HudPlayer> players = new List<HudPlayer>();
				List<HudPlayer> specs = new List<HudPlayer>();
				HudPlayer localHud = null;
				string localId = theSession.LocalPlayerId ?? string.Empty;
				for (int i = 0; i < parts.Length; i++)
				{
					MultiplayerParticipant p = parts[i];
					if (p == null) continue;
					HudPlayer hp = new HudPlayer();
					hp.PlayerId = p.PlayerId ?? string.Empty;
					hp.Name = string.IsNullOrEmpty(p.DisplayName) ? hp.PlayerId : p.DisplayName;
					hp.SlotId = p.SlotId ?? string.Empty;
					hp.TeamId = p.TeamId ?? string.Empty;
					hp.IsLocal = p.PlayerId == localId;
					hp.IsHost = p.IsHost;
					hp.Connected = p.Connected;
					hp.Ready = p.Ready;
					hp.Active = p.Active;
					hp.IsSpectator = p.IsSpectator;
					hp.Color = PlayerColor(p);
					if (hp.IsLocal) localHud = hp;
					if (p.IsSpectator) { specs.Add(hp); continue; }
					MultiplayerPlayerState st = ms != null ? ms.Players.Get(p.PlayerId) : null;
					if (st != null)
					{
						hp.Resource = st.GetInt("sun", 0);
						hp.Base = st.GetInt("base", 0);
						hp.Deploys = st.GetInt("deploys", 0);
						hp.Strikes = st.GetInt("strikes", 0);
						hp.Pings = st.GetInt("pings", 0);
					}
					players.Add(hp);
				}
				players.Sort(delegate(HudPlayer a, HudPlayer b) { return string.CompareOrdinal(a.PlayerId, b.PlayerId); });
				specs.Sort(delegate(HudPlayer a, HudPlayer b) { return string.CompareOrdinal(a.PlayerId, b.PlayerId); });
				if (localHud == null && local != null)
				{
					localHud = new HudPlayer();
					localHud.PlayerId = local.PlayerId ?? string.Empty;
					localHud.Name = string.IsNullOrEmpty(local.DisplayName) ? localHud.PlayerId : local.DisplayName;
					localHud.SlotId = local.SlotId ?? string.Empty;
					localHud.TeamId = local.TeamId ?? string.Empty;
					localHud.IsLocal = true; localHud.IsHost = local.IsHost; localHud.Connected = local.Connected;
					localHud.Ready = local.Ready; localHud.Active = local.Active; localHud.IsSpectator = local.IsSpectator;
					localHud.Color = PlayerColor(local);
				}
				List<HudEntity> ents = new List<HudEntity>();
				MultiplayerEntity[] all = ms != null ? ms.Entities.All() : new MultiplayerEntity[0];
				for (int i = 0; i < all.Length; i++)
				{
					MultiplayerEntity e = all[i];
					if (e == null) continue;
					HudEntity he = new HudEntity();
					he.Id = e.Id; he.Owner = e.OwnerId ?? string.Empty; he.Kind = e.Kind ?? string.Empty;
					he.X = e.X; he.Y = e.Y; he.Hp = e.Hp; he.MaxHp = e.MaxHp; he.Alive = e.IsAlive;
					ents.Add(he);
				}
				for (int i = 0; i < players.Count; i++)
				{
					HudPlayer hp = players[i];
					int units = 0;
					for (int k = 0; k < ents.Count; k++)
					{
						HudEntity he = ents[k];
						if (he.Alive && he.Kind == "plant" && he.Owner == hp.PlayerId) units++;
					}
					hp.Units = units;
				}
				string winner = string.Empty, loser = string.Empty, reason = string.Empty;
				long finalTick = 0;
				bool hasResult = res != null;
				if (res != null)
				{
					finalTick = res.FinalTick;
					try
					{
						JObject ro = JObject.Parse(string.IsNullOrEmpty(res.ResultJson) ? "{}" : res.ResultJson);
						winner = MultiplayerJson.GetString(ro, "winner", string.Empty);
						loser = MultiplayerJson.GetString(ro, "loser", string.Empty);
						reason = MultiplayerJson.GetString(ro, "reason", string.Empty);
					}
					catch { }
					if (string.IsNullOrEmpty(reason)) reason = res.Reason ?? string.Empty;
				}
				HudSnapshot snap = new HudSnapshot();
				snap.State = state; snap.Tick = tick; snap.FinalTick = finalTick; snap.TickRate = theSession.TickRate;
				snap.IsHost = theSession.IsHost; snap.HasResult = hasResult; snap.LocalId = localId;
				snap.Local = localHud; snap.Players = players.ToArray(); snap.Spectators = specs.ToArray(); snap.Entities = ents.ToArray();
				snap.Winner = winner; snap.Loser = loser; snap.Reason = reason;
				snap.LastEvent = TrimEvent(sLastEvent);
				snap.LastError = theSession.LastError ?? string.Empty;
				if (sPumping && ReferenceEquals(theSession, sSession)) sHud = snap;
			}
			catch (Exception ex)
			{
				if (sHudErrors++ < 3) { try { Console.WriteLine("[mp_pvp_demo] HUD 快照异常(已隔离): " + ex.Message); } catch { } }
			}
		}

		private static string TrimEvent(string text)
		{
			if (string.IsNullOrEmpty(text)) return string.Empty;
			string s = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
			if (s.Length > 56) s = s.Substring(0, 56) + "..";
			return s;
		}

		private static SexyColor PlayerColor(MultiplayerParticipant p)
		{
			if (p == null) return new SexyColor(160, 170, 185);
			string team = p.TeamId ?? string.Empty;
			if (string.Equals(team, "red", StringComparison.OrdinalIgnoreCase)) return new SexyColor(240, 96, 88);
			if (string.Equals(team, "blue", StringComparison.OrdinalIgnoreCase)) return new SexyColor(96, 160, 250);
			string slot = p.SlotId ?? string.Empty;
			if (slot.EndsWith("_a", StringComparison.OrdinalIgnoreCase)) return new SexyColor(240, 96, 88);
			if (slot.EndsWith("_b", StringComparison.OrdinalIgnoreCase)) return new SexyColor(96, 160, 250);
			return new SexyColor(170, 180, 200);
		}

		private static string TeamText(string team)
		{
			if (string.Equals(team, "red", StringComparison.OrdinalIgnoreCase)) return "红队";
			if (string.Equals(team, "blue", StringComparison.OrdinalIgnoreCase)) return "蓝队";
			return string.IsNullOrEmpty(team) ? "无队伍" : team;
		}

		private static string ConnectionText(HudPlayer p)
		{
			if (p == null) return string.Empty;
			if (!p.Active) return "已离开对局";
			if (!p.Connected) return "未连接 · 重连宽限中";
			return p.Ready ? "已连接 · 已准备" : "已连接 · 未准备";
		}

		// ---------------- 文本度量与绘制辅助（按运行期字体自适应） ----------------
		private static void UpdateHudMetrics()
		{
			int raw = 0;
			try { raw = ModDrawApi.MeasureTextHeight(); } catch { }
			if (raw <= 0) raw = 35;
			float sc = 19f / raw;
			if (sc < 0.55f) sc = 0.55f;
			if (sc > 1f) sc = 1f;
			sHudLineH = Math.Max(14, (int)Math.Ceiling(raw * sc));
			sHudLineStep = sHudLineH + 3;
		}

		private static int ScaledTextWidth(string text)
		{
			if (string.IsNullOrEmpty(text)) return 0;
			try { return (int)Math.Ceiling(ModDrawApi.MeasureTextWidth(text) * RenderingFontScale); } catch { return 0; }
		}

		private static string FitText(string text, int maxWidth)
		{
			if (string.IsNullOrEmpty(text) || maxWidth <= 0) return string.Empty;
			if (ScaledTextWidth(text) <= maxWidth) return text;
			int len = text.Length;
			while (len > 1 && ScaledTextWidth(text.Substring(0, len) + "..") > maxWidth) len--;
			return text.Substring(0, len) + "..";
		}

		private static void DrawTextL(string text, int x, int y, SexyColor color, int maxWidth)
		{
			ModDrawApi.DrawText(FitText(text, maxWidth), x, y, color, DrawStringJustification.DS_ALIGN_LEFT);
		}

		private static void DrawTextR(string text, int rightX, int y, SexyColor color, int maxWidth)
		{
			ModDrawApi.DrawText(FitText(text, maxWidth), rightX, y, color, DrawStringJustification.DS_ALIGN_RIGHT);
		}

		private static void DrawTextC(string text, int centerX, int y, SexyColor color, int maxWidth)
		{
			ModDrawApi.DrawText(FitText(text, maxWidth), centerX, y, color, DrawStringJustification.DS_ALIGN_CENTER);
		}

		private static void DrawPanel(int x, int y, int w, int h, SexyColor border)
		{
			ModDrawApi.FillRect(x, y, w, h, new SexyColor(10, 14, 24, 214));
			ModDrawApi.DrawOutlineRect(x, y, w, h, border, 1);
			ModDrawApi.FillRect(x, y, w, 2, border);
		}

		private static void OnHudDraw(object theSender, ModDrawEventArgs theArgs)
		{
			if (!sHudEnabled) { HideHudCloseButton(); return; }
			HudSnapshot snap = sHud;
			if (snap == null) { HideHudCloseButton(); return; }
			try { DrawHud(snap); }
			catch (Exception ex)
			{
				HideHudCloseButton();
				if (sHudErrors++ < 3) { try { Console.WriteLine("[mp_pvp_demo] HUD 绘制异常(已隔离): " + ex.Message); } catch { } }
			}
		}

		private static void DrawHud(HudSnapshot snap)
		{
			UpdateHudMetrics();
			int W = ModDrawApi.ScreenWidth, H = ModDrawApi.ScreenHeight;
			if (W <= 0) W = 800;
			if (H <= 0) H = 480;
			int m = 6, panelW = 300, miniW = 212;
			int lineH = sHudLineH, step = sHudLineStep, rowStep = lineH + 4;
			int localX = m, localY = m, localH = 6 + 3 * step + lineH + 8;
			int actionX = localX, actionY = localY + localH + 6;
			int actionH = 6 + lineH + 4 + sCommands.Length * rowStep + 2 + lineH + 6;
			int remoteX = W - m - panelW, remoteY = m;
			int miniH = 5 + lineH + 6 + 80 + 3 + lineH + 6;
			int miniX = W - m - miniW, miniY = H - m - miniH;
			int statusX = localX + panelW + 6, statusY = m, statusH = 2 * lineH + 14;
			int statusW = remoteX - 6 - statusX;
			if (statusW < 100) statusW = 0;
			if (snap.State == MultiplayerSessionState.Ended) ModDrawApi.FillRect(0, 0, W, H, new SexyColor(4, 6, 10, 120));
			ShowHudCloseButton(remoteX, remoteY, panelW);
			DrawLocalPanel(localX, localY, panelW, localH, snap);
			DrawRemotePanel(remoteX, remoteY, panelW, snap);
			DrawActionPanel(actionX, actionY, panelW, actionH, snap);
			if (statusW > 0)
			{
				DrawStatus(statusX, statusY, statusW, statusH, snap);
				DrawBanner(statusX, statusY + statusH + 4, statusW, snap);
			}
			DrawMinimap(miniX, miniY, miniW, miniH, snap);
			if (snap.State == MultiplayerSessionState.Ended) DrawResultPanel(W, H, snap);
		}

		private static string RoleText(HudSnapshot snap)
		{
			HudPlayer lp = snap.Local;
			if (lp == null) return "连接中";
			if (lp.IsSpectator) return "观战";
			string role = lp.IsHost ? "房主" : "客户端";
			if (snap.State == MultiplayerSessionState.Lobby) role += lp.Ready ? " · 已准备" : " · 未准备";
			return role;
		}

		private static void DrawLocalPanel(int x, int y, int w, int h, HudSnapshot snap)
		{
			int step = sHudLineStep;
			HudPlayer lp = snap.Local;
			SexyColor accent = lp != null && !lp.IsSpectator ? lp.Color : new SexyColor(150, 165, 185);
			DrawPanel(x, y, w, h, accent);
			DrawTextL("植物 PvP · " + RoleText(snap), x + 8, y + 6, ColGold, w - 16);
			if (lp == null)
			{
				DrawTextL("正在连接会话…", x + 8, y + 6 + step, ColText, w - 16);
				DrawTextL("等待握手与大厅同步", x + 8, y + 6 + 2 * step, ColMuted, w - 16);
				DrawTextL("连接成功后显示本机资源与基地", x + 8, y + 6 + 3 * step, ColMuted, w - 16);
				return;
			}
			int yName = y + 6 + step, yRes = y + 6 + 2 * step, yBase = y + 6 + 3 * step;
			ModDrawApi.FillRect(x + 8, yName + 4, 10, 10, lp.Color);
			if (lp.IsSpectator)
			{
				DrawTextL("观战者 " + lp.Name, x + 24, yName, ColText, w - 33);
				DrawTextL("只读观战 · 不参与资源与行动", x + 8, yRes, ColMuted, w - 16);
				DrawTextL("双方行动与结果将同步显示", x + 8, yBase, ColMuted, w - 16);
				return;
			}
			DrawTextL(lp.Name + "[" + lp.SlotId + "]", x + 24, yName, ColText, w - 33);
			bool lowBase = lp.Base <= BaseHp / 3;
			DrawTextL(TeamText(lp.TeamId) + " · 阳光 " + lp.Resource + "/" + MaxSun, x + 8, yRes, ColText, w - 16);
			DrawTextL("基地 " + lp.Base + "/" + BaseHp + " · 植物 " + lp.Units + " 株", x + 8, yBase, lowBase ? ColBad : ColText, w - 16);
		}

		private static void DrawRemotePanel(int x, int y, int w, HudSnapshot snap)
		{
			int lineH = sHudLineH, step = sHudLineStep;
			bool localSpectator = snap.Local != null && snap.Local.IsSpectator;
			int rowCount = 0;
			for (int i = 0; i < snap.Players.Length; i++)
			{
				HudPlayer p = snap.Players[i];
				if (p == null) continue;
				if (snap.Local != null && !localSpectator && p.IsLocal) continue;
				rowCount++;
			}
			int specCount = snap.Spectators != null ? snap.Spectators.Length : 0;
			int rowBlock = 2 * step + lineH + 7;
			int h = 6 + lineH + 6 + rowCount * rowBlock + lineH + 6;
			DrawPanel(x, y, w, h, new SexyColor(150, 165, 195));
			DrawTextL(localSpectator ? "对局玩家" : "对手", x + 8, y + 6, ColGold, w - 16);
			int ry = y + 6 + lineH + 6;
			for (int i = 0; i < snap.Players.Length; i++)
			{
				HudPlayer p = snap.Players[i];
				if (p == null) continue;
				if (snap.Local != null && !localSpectator && p.IsLocal) continue;
				ModDrawApi.FillRect(x + 8, ry + 4, 10, 10, p.Color);
				DrawTextL(p.Name + "[" + p.SlotId + "]", x + 24, ry, ColText, w - 33);
				DrawTextL(TeamText(p.TeamId) + " · 阳光" + p.Resource + " · 基地" + p.Base, x + 8, ry + step, ColMuted, w - 16);
				SexyColor sc = !p.Active ? ColBad : (!p.Connected ? ColWarn : (p.Ready ? ColGood : ColWarn));
				DrawTextL(ConnectionText(p), x + 8, ry + 2 * step, sc, w - 16);
				ry += rowBlock;
			}
			string specLine = "观战 " + specCount + " 人";
			if (specCount > 0)
			{
				List<string> names = new List<string>();
				for (int i = 0; i < specCount && i < 3; i++) if (snap.Spectators[i] != null) names.Add(snap.Spectators[i].Name);
				if (names.Count > 0) specLine += "：" + string.Join("、", names.ToArray());
				if (specCount > 3) specLine += " 等";
			}
			DrawTextL(specLine, x + 8, ry, ColMuted, w - 16);
		}

		private static void DrawActionPanel(int x, int y, int w, int h, HudSnapshot snap)
		{
			int lineH = sHudLineH, rowStep = lineH + 4;
			HudPlayer lp = snap.Local;
			bool spect = lp != null && lp.IsSpectator;
			int resource = lp != null && !spect ? lp.Resource : 0;
			DrawPanel(x, y, w, h, new SexyColor(120, 150, 200));
			DrawTextL("行动 · 阳光 " + resource + "/" + MaxSun, x + 8, y + 6, ColGold, w - 16);
			int rowY = y + 6 + lineH + 4;
			for (int i = 0; i < sCommands.Length; i++)
			{
				HudCommand cmd = sCommands[i];
				bool free = cmd.Cost <= 0;
				bool canPay = free || resource >= cmd.Cost;
				bool usable = lp != null && !spect && canPay;
				string status; SexyColor stc;
				if (lp == null) { status = "--"; stc = ColMuted; }
				else if (spect) { status = "只读"; stc = ColMuted; }
				else if (canPay) { status = "可用"; stc = ColGood; }
				else { status = "不足"; stc = ColBad; }
				SexyColor badgeColor = (lp == null || spect) ? ColMuted : (free ? ColGood : (canPay ? ColText : ColBad));
				int badgeW = 36;
				ModDrawApi.FillRect(x + 8, rowY - 1, badgeW, lineH + 2, new SexyColor(30, 40, 58, 230));
				ModDrawApi.DrawText(free ? "免" : cmd.Cost.ToString(), x + 8 + badgeW / 2, rowY, badgeColor, DrawStringJustification.DS_ALIGN_CENTER);
				DrawTextL(cmd.Name + " " + cmd.Desc, x + 50, rowY, usable ? ColText : ColMuted, w - 50 - 58);
				DrawTextR(status, x + w - 8, rowY, stc, 48);
				rowY += rowStep;
			}
			string hint;
			if (lp == null) hint = "等待连接会话";
			else if (spect) hint = "观战中：命令只读";
			else if (snap.State == MultiplayerSessionState.Running) hint = "演示线程自动提交命令";
			else if (snap.State == MultiplayerSessionState.Ended) hint = "对局已结束 · 查看结果面板";
			else if (snap.State == MultiplayerSessionState.Closed) hint = "会话已关闭";
			else if (snap.State == MultiplayerSessionState.Paused) hint = "对局已暂停";
			else if (snap.State == MultiplayerSessionState.Frozen) hint = "正在重同步…";
			else if (snap.State == MultiplayerSessionState.Disconnected) hint = "正在重连…";
			else hint = "等待对局开始";
			DrawTextL(hint, x + 8, rowY + 2, ColMuted, w - 16);
		}

		private static void DrawStatus(int x, int y, int w, int h, HudSnapshot snap)
		{
			int lineH = sHudLineH;
			bool narrow = w < 240;
			string stText; SexyColor sc;
			switch (snap.State)
			{
				case MultiplayerSessionState.Lobby: stText = "大厅等待"; sc = ColWarn; break;
				case MultiplayerSessionState.Loading: stText = narrow ? "载入中" : "载入同步"; sc = new SexyColor(150, 200, 255); break;
				case MultiplayerSessionState.Running: stText = narrow ? "进行中" : "对局进行中"; sc = ColGood; break;
				case MultiplayerSessionState.Paused: stText = "已暂停"; sc = ColWarn; break;
				case MultiplayerSessionState.Frozen: stText = narrow ? "分歧" : "状态分歧"; sc = ColBad; break;
				case MultiplayerSessionState.Disconnected: stText = narrow ? "断开" : "连接断开"; sc = new SexyColor(255, 150, 90); break;
				case MultiplayerSessionState.Ended: stText = narrow ? "结束" : "对局结束"; sc = ColGold; break;
				case MultiplayerSessionState.Closed: stText = "会话已关闭"; sc = ColMuted; break;
				default: stText = "准备会话"; sc = ColMuted; break;
			}
			long tickShown = snap.State == MultiplayerSessionState.Ended && snap.FinalTick > 0 ? snap.FinalTick : snap.Tick;
			if (snap.State == MultiplayerSessionState.Running || snap.State == MultiplayerSessionState.Paused
				|| snap.State == MultiplayerSessionState.Frozen || snap.State == MultiplayerSessionState.Disconnected
				|| (snap.State == MultiplayerSessionState.Ended && tickShown > 0))
				stText += narrow ? (" tick" + tickShown) : (" · tick " + tickShown);
			ModDrawApi.FillRect(x, y, w, h, new SexyColor(10, 14, 24, 224));
			ModDrawApi.DrawOutlineRect(x, y, w, h, sc, 1);
			DrawTextC(stText, x + w / 2, y + 5, sc, w - 12);
			DrawTextC(StatusLine2(snap, narrow), x + w / 2, y + 5 + lineH + 2, ColMuted, w - 12);
		}

		private static string StatusLine2(HudSnapshot snap, bool narrow)
		{
			HudPlayer lp = snap.Local;
			bool spec = lp != null && lp.IsSpectator;
			switch (snap.State)
			{
				case MultiplayerSessionState.Lobby:
				{
					if (lp == null) return narrow ? "等待连接…" : "等待连接房主…";
					int ready = 0;
					for (int i = 0; i < snap.Players.Length; i++) if (snap.Players[i] != null && snap.Players[i].Ready) ready++;
					string s = "准备 " + ready + "/" + snap.Players.Length;
					if (spec) s += narrow ? " · 观战" : " · 你正在观战";
					else if (!narrow) s += snap.IsHost ? " · 人齐后自动开局" : " · 等待房主开始";
					return s;
				}
				case MultiplayerSessionState.Loading: return narrow ? "正在同步…" : "正在同步对局状态…";
				case MultiplayerSessionState.Running:
					if (lp == null) return "固定 " + snap.TickRate + "Hz";
					if (narrow) return "固定 " + snap.TickRate + "Hz" + (spec ? " · 观战" : string.Empty);
					if (spec) return "固定 " + snap.TickRate + "Hz · 你正在观战";
					return "固定 " + snap.TickRate + "Hz · 本机：" + (lp.IsHost ? "房主" : "客户端");
				case MultiplayerSessionState.Paused: return narrow ? "等待恢复" : "等待房主恢复对局";
				case MultiplayerSessionState.Frozen: return narrow ? "正在重同步…" : "正在请求重同步并修复状态…";
				case MultiplayerSessionState.Disconnected: return narrow ? "自动重连中…" : "自动重连中 · 保持会话状态";
				case MultiplayerSessionState.Ended: return narrow ? ("结果已出" + (spec ? " · 观战" : string.Empty)) : (spec ? "结果已出 · 观战视角" : "结果已出 · 查看结果面板");
				case MultiplayerSessionState.Closed: return narrow ? "请重开会话" : "会话已关闭 · 请从 MOD 菜单重开";
				default: return narrow ? "等待连接…" : "等待连接房主…";
			}
		}

		private static void DrawBanner(int x, int y, int w, HudSnapshot snap)
		{
			bool narrow = w < 240;
			string text = null;
			SexyColor c = ColWarn;
			switch (snap.State)
			{
				case MultiplayerSessionState.Paused: text = narrow ? "对局已暂停" : "对局已暂停 — 等待房主恢复"; break;
				case MultiplayerSessionState.Frozen: text = narrow ? "分歧 · 重同步中" : "检测到状态分歧 — 正在请求重同步…"; c = ColBad; break;
				case MultiplayerSessionState.Disconnected: text = narrow ? "断开 · 重连中" : "与房主连接中断 — 正在自动重连…"; c = new SexyColor(255, 150, 90); break;
				case MultiplayerSessionState.Loading: text = narrow ? "正在同步…" : "正在同步对局状态…"; c = new SexyColor(150, 200, 255); break;
			}
			if (text == null || w < 100) return;
			int bh = sHudLineH + 10;
			ModDrawApi.FillRect(x, y, w, bh, new SexyColor(20, 24, 34, 230));
			ModDrawApi.DrawOutlineRect(x, y, w, bh, c, 1);
			DrawTextC(text, x + w / 2, y + 5, c, w - 12);
		}

		private static int DrawLegend(int x, int y, SexyColor color, string label)
		{
			ModDrawApi.FillRect(x, y + 4, 9, 9, color);
			ModDrawApi.DrawText(label, x + 12, y, ColMuted, DrawStringJustification.DS_ALIGN_LEFT);
			return x + 12 + ScaledTextWidth(label) + 8;
		}

		private static void DrawLegendFor(int x, int y, HudSnapshot snap)
		{
			bool localPlaying = snap.Local != null && !snap.Local.IsSpectator;
			int lx = x;
			if (localPlaying)
			{
				lx = DrawLegend(lx, y, snap.Local.Color, "本机");
				HudPlayer other = null;
				for (int i = 0; i < snap.Players.Length; i++)
				{
					HudPlayer p = snap.Players[i];
					if (p != null && !p.IsLocal) { other = p; break; }
				}
				if (other != null) lx = DrawLegend(lx, y, other.Color, "对手");
			}
			else
			{
				for (int i = 0; i < snap.Players.Length && i < 2; i++)
				{
					HudPlayer p = snap.Players[i];
					if (p != null) lx = DrawLegend(lx, y, p.Color, p.PlayerId);
				}
			}
		}

		private static SexyColor OwnerColor(HudSnapshot snap, string owner)
		{
			for (int i = 0; i < snap.Players.Length; i++)
			{
				HudPlayer p = snap.Players[i];
				if (p != null && p.PlayerId == owner) return p.Color;
			}
			return new SexyColor(225, 130, 105);
		}

		private static void DrawMinimap(int x, int y, int w, int h, HudSnapshot snap)
		{
			int lineH = sHudLineH;
			DrawPanel(x, y, w, h, new SexyColor(110, 130, 160));
			DrawTextL("战场", x + 8, y + 5, ColGold, 44);
			DrawLegendFor(x + 56, y + 5, snap);
			int cell = 16, gw = Cols * cell, gh = Rows * cell;
			int gx = x + (w - gw) / 2, gy = y + 5 + lineH + 6;
			ModDrawApi.FillRect(gx, gy, gw, gh, new SexyColor(8, 12, 20, 190));
			for (int r = 0; r < Rows; r++)
				if ((r & 1) == 0) ModDrawApi.FillRect(gx, gy + r * cell, gw, cell, new SexyColor(255, 255, 255, 8));
			for (int c = 0; c <= Cols; c++) ModDrawApi.FillRect(gx + c * cell, gy, 1, gh, new SexyColor(80, 100, 130, 80));
			for (int r = 0; r <= Rows; r++) ModDrawApi.FillRect(gx, gy + r * cell, gw, 1, new SexyColor(80, 100, 130, 80));
			for (int i = 0; i < snap.Players.Length && i < 2; i++)
			{
				HudPlayer p = snap.Players[i];
				if (p == null) continue;
				int bx = (i == 0) ? gx - 14 : gx + gw + 8;
				int fill = BaseHp > 0 ? (int)Math.Round(gh * Math.Max(0, Math.Min(BaseHp, p.Base)) / (double)BaseHp) : 0;
				ModDrawApi.FillRect(bx, gy, 6, gh, new SexyColor(25, 32, 46, 220));
				if (fill > 0) ModDrawApi.FillRect(bx, gy + gh - fill, 6, fill, p.Color);
				ModDrawApi.DrawOutlineRect(bx, gy, 6, gh, new SexyColor(160, 175, 200, 120), 1);
				if (p.IsLocal) ModDrawApi.FillRect(bx - 1, gy - 3, 8, 3, new SexyColor(255, 255, 255, 230));
			}
			for (int i = 0; i < snap.Entities.Length; i++)
			{
				HudEntity e = snap.Entities[i];
				if (e == null || !e.Alive) continue;
				int col = Math.Max(0, Math.Min(Cols - 1, e.X));
				int row = Math.Max(0, Math.Min(Rows - 1, e.Y));
				int cx = gx + col * cell, cy = gy + row * cell;
				SexyColor c = OwnerColor(snap, e.Owner);
				if (e.Kind == "plant")
				{
					ModDrawApi.FillRect(cx + 4, cy + 3, 9, 9, new SexyColor(8, 12, 20, 230));
					ModDrawApi.FillRect(cx + 5, cy + 4, 7, 7, c);
					ModDrawApi.FillRect(cx + 7, cy + 6, 3, 3, new SexyColor(255, 255, 255, 110));
					if (e.Owner == snap.LocalId) ModDrawApi.DrawOutlineRect(cx + 3, cy + 2, 11, 11, new SexyColor(255, 255, 255, 230), 1);
				}
				else
				{
					ModDrawApi.FillRect(cx + 2, cy + 3, 12, 9, new SexyColor(8, 12, 20, 230));
					ModDrawApi.FillRect(cx + 3, cy + 4, 10, 7, c);
					ModDrawApi.FillRect(cx + 5, cy + 6, 2, 2, new SexyColor(20, 20, 20, 220));
					ModDrawApi.FillRect(cx + 9, cy + 6, 2, 2, new SexyColor(20, 20, 20, 220));
					if (e.Owner == snap.LocalId) ModDrawApi.DrawOutlineRect(cx + 1, cy + 2, 14, 11, new SexyColor(255, 255, 255, 230), 1);
				}
				if (e.MaxHp > 0 && e.Hp < e.MaxHp)
				{
					int bw = 12;
					int fw = Math.Max(0, Math.Min(bw, (int)Math.Round(bw * Math.Max(0, e.Hp) / (double)e.MaxHp)));
					ModDrawApi.FillRect(cx + 2, cy + 13, bw, 2, new SexyColor(20, 26, 36, 230));
					if (fw > 0) ModDrawApi.FillRect(cx + 2, cy + 13, fw, 2, c);
				}
			}
			string ev = string.IsNullOrEmpty(snap.LastEvent) ? "等待行动事件…" : snap.LastEvent;
			DrawTextL("最近: " + ev, x + 8, gy + gh + 3, ColMuted, w - 16);
		}

		private static HudPlayer FindPlayer(HudSnapshot snap, string id)
		{
			if (snap == null || snap.Players == null || string.IsNullOrEmpty(id)) return null;
			for (int i = 0; i < snap.Players.Length; i++)
				if (snap.Players[i] != null && snap.Players[i].PlayerId == id) return snap.Players[i];
			return null;
		}

		private static string ReasonText(string reason)
		{
			switch (reason ?? string.Empty)
			{
				case "base_destroyed": return "一方基地耐久归零";
				case "timeout": return "超时判定 · 按剩余基地耐久";
				case "timeout_draw": return "超时判定 · 双方基地耐久相同";
				case "host_end":
				case "mode_end": return "房主结束了对局";
				case "": return "对局结束";
				default: return reason;
			}
		}

		private static void DrawResultPanel(int W, int H, HudSnapshot snap)
		{
			int lineH = sHudLineH, rstep = lineH + 6;
			int rows = snap.Players != null ? snap.Players.Length : 0;
			int nLines = 7 + rows;
			int pw = Math.Min(700, W - 24);
			int ph = 10 + (nLines - 1) * rstep + lineH + 8;
			int px = (W - pw) / 2, py = (H - ph) / 2;
			if (py < 4) py = 4;
			SexyColor gold = ColGold;
			ModDrawApi.FillRect(px, py, pw, ph, new SexyColor(14, 18, 28, 242));
			ModDrawApi.DrawOutlineRect(px, py, pw, ph, gold, 2);
			ModDrawApi.FillRect(px, py, pw, 3, gold);
			int cx = px + pw / 2;
			int y = py + 10;
			DrawTextC("对局结束", cx, y, gold, pw - 24);
			y += rstep;
			HudPlayer winner = FindPlayer(snap, snap.Winner);
			HudPlayer local = snap.Local;
			bool localPlaying = local != null && !local.IsSpectator;
			bool localWin = localPlaying && !string.IsNullOrEmpty(snap.Winner) && snap.Winner == local.PlayerId;
			bool localLose = localPlaying && !string.IsNullOrEmpty(snap.Loser) && snap.Loser == local.PlayerId;
			string head; SexyColor hc = gold;
			if (string.IsNullOrEmpty(snap.Winner))
			{
				head = snap.Reason == "timeout_draw" ? "平局 · 超时且基地耐久相同" : "平局";
			}
			else if (localWin)
			{
				head = "胜利！" + (winner != null ? winner.Name : snap.Winner) + " 获胜"; hc = ColGood;
			}
			else if (localLose)
			{
				head = "失败 · " + (winner != null ? winner.Name : snap.Winner) + " 获胜"; hc = ColBad;
			}
			else if (local != null && local.IsSpectator)
			{
				head = "观战结果：" + (winner != null ? winner.Name : snap.Winner) + " 获胜";
			}
			else if (winner != null)
			{
				head = winner.Name + " 获胜";
			}
			else
			{
				head = snap.Winner + " 获胜";
			}
			DrawTextC(head, cx, y, hc, pw - 24);
			y += rstep;
			DrawTextC("原因：" + ReasonText(snap.Reason), cx, y, ColText, pw - 24);
			y += rstep;
			DrawTextC("结束 tick " + snap.FinalTick + (snap.HasResult ? string.Empty : "（结果同步中）"), cx, y, ColMuted, pw - 24);
			y += rstep;
			for (int i = 0; i < snap.Players.Length; i++)
			{
				HudPlayer p = snap.Players[i];
				if (p == null) continue;
				string line = p.Name + " [" + p.SlotId + "] · " + TeamText(p.TeamId) + " · 阳光" + p.Resource + " · 基地" + p.Base + "/" + BaseHp + " · 植物 " + p.Units + " 株";
				DrawTextC(line, cx, y, p.Color, pw - 28);
				y += rstep;
			}
			string view = local == null ? "本地视角：连接中" : (local.IsSpectator ? "观战视角 · " + local.Name : "你的视角 · " + local.Name + (local.IsHost ? "（房主）" : "（客户端）"));
			DrawTextC(view, cx, y, ColMuted, pw - 24);
			y += rstep;
			DrawTextC("按 MOD 菜单：离开/关闭当前联机会话 可关闭本局", cx, y, ColMuted, pw - 24);
		}
	}
}
