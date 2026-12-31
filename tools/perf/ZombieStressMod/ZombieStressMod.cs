using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using Lawn.Modding;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ZombieStressMod
{
	/// <summary>
	/// 真实 LAWN.exe 进程内的僵尸压力探针。仅在命令行含 --zombie-stress=N 时启用；
	/// 通过 ModHooks 包围真实 Board.UpdateGameObjects（完整原版更新 + 已加载 MOD 的 Hook），
	/// 通过 ModEvents.UpdateFrame 采样实际渲染主循环的帧间隔。无渲染替代、无伪造：僵尸由正式
	/// ModContentRegistry.SpawnVanillaZombieAt → Board.AddZombieInRow 创建。
	/// </summary>
	public static class ZombieStressProbe
	{
		private const string Owner = "zombie_stress_probe";
		private static readonly object sGate = new object();
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
		private static Stopwatch sClock;
		private static string sOutPath;
		private static int sTargetCount = 1000;
		private static int sWarmupZeroTicks = 15;
		private static int sMeasureZeroTicks = 30;
		private static int sWarmupLoadedTicks = 5;
		private static int sMeasureLoadedTicks = 30;
		private static int sTimeoutSeconds = 180;
		private static bool sEnabled;
		private static string sPoleMode = string.Empty;
		private static string sPoleStyle = string.Empty;
		private static string sPoleCols = string.Empty;
		private static int sPolePlantHp;
		private static bool sPoleShotOnFire;
		private static bool sFocusTest;
		private static bool sFocusTested;
		private static bool sReloadAppearance;
		private static string sWeatherStyle = string.Empty;
		private static string sLobberMode = string.Empty;
		private static readonly List<object> sLobberPlants = new List<object>();
		private static object sLobberTarget;
		private static string sLobberLastSignature = string.Empty;
		private static int sLobberMaxProjectiles;
		private static int sWeatherTtlTicks;
		private static int sWeatherTtlRemaining;
		private static object sWeatherBoard;
		private static int sLastWeatherAudio = -1;
		private static string sPlantFlashMode = string.Empty;
		private static int sPlantFlashLogged = -1;
		private static string sSprayFxMode = string.Empty;
		private static int sSprayFxCount;
		private static bool sPoleSprayTest, sPoleArsonTest, sSprayArmed, sSprayPrevStanding;
		private static string sBloodMistMode = string.Empty;
		private static object sBloodCaster, sBloodHealTarget, sBloodFullTarget, sBloodOtherRow;
		private static int sBloodLastCastTick = -1000000, sBloodCasts;
		private static int sSprayLastNext = -1, sSprayPrevTargets = -1, sSprayStandStartTick = -1, sSprayLastHoldTick = -1, sSprayResumeCheckTick = -1;
		private static float sSprayStandStartX, sSprayEndX;
		private static int sPoleShotFireTick = -1;
		private static Type sPoleContentType;
		private static MethodInfo sPoleStateOf, sPoleSprayTargets;
		private static string sPoleShotPath = string.Empty;
		private static bool sPoleShotDone;
		private static readonly List<object> sPoleTracked = new List<object>();
		private static readonly List<object> sPolePlants = new List<object>();
		private static readonly Dictionary<object,string> sPoleSignatures = new Dictionary<object,string>();
		private static bool sStartedGameplay;
		private static bool sAutoStartRequested;
		private static bool sStartPlayingRequested;
		private static bool sLoadingAdvanceRequested;
		private static int sWaitLogs;
		private static bool sFinished;
		private static int sTicks;
		private static bool sBoardMenuProbe, sBoardMenuProbeDone;
		private static int sBoardMenuProbeClicks;
		private static ModBoardMenuEntry sBoardMenuProbeEntry;
		private static int sPhase = -1;
		private static long sTickStart;
		private static long sTickAllocStart;
		private static long sDrawStart;
		private static long sDrawAllocStart;
		private static int sDrawCalls;
		private static readonly int[] sDrawPhaseCalls = new int[4];
		private static readonly List<double> sZeroDrawMs = new List<double>();
		private static readonly List<double> sLoadedDrawMs = new List<double>();
		private static long sLastFrameStamp;
		private static long sWallStart;
		private static int sZombiesAtStart;
		private static int sZombiesAfterSpawn;
		private static int sSpawnFailures;
		private static double sSpawnMs;
		private static double sSpawnAllocKB;
		private static string sError = string.Empty;
		private static object sBoard;
		private static Type sBoardType, sZombieType, sLawnAppType;
		private static FieldInfo sBoardZombies, sBoardRows, sBoardApp, sAppScene, sAppPaused;
		private static PropertyInfo sGlobalLawnApp;
		private static PropertyInfo sAppPlayerInfo;
		private static FieldInfo sAppProfileMgr;
		private static FieldInfo sLoadingCompletedField, sLoadingFailedField, sLoadingTasksField, sTitleScreenField, sGameSelectorField;
		private static MethodInfo sProfileAdd;
		private static MethodInfo sPreNewGame, sStartPlaying, sSkipLevelIntro, sLoadingCompletedMethod;
		private static object sAdventureMode;
		private static readonly List<double> sZeroUpdateMs = new List<double>();
		private static readonly List<double> sLoadedUpdateMs = new List<double>();
		private static readonly List<double> sZeroAlloc = new List<double>();
		private static readonly List<double> sLoadedAlloc = new List<double>();
		private static readonly List<double> sZeroFrameGaps = new List<double>();
		private static readonly List<double> sLoadedFrameGaps = new List<double>();
		private static readonly List<string> sEvents = new List<string>();
		private static IDisposable sPrefix, sPostfix;
		private static Timer sWatchdog;

		private static void Log(string msg)
		{
			lock (sGate)
			{
				string line = (sClock != null ? sClock.Elapsed.TotalSeconds.ToString("F3", Inv) : "0.000") + " " + msg;
				sEvents.Add(line);
				if (!string.IsNullOrEmpty(sOutPath))
				{
					try { File.AppendAllText(Path.ChangeExtension(sOutPath, ".progress.txt"), line + Environment.NewLine, new UTF8Encoding(false)); } catch { }
				}
			}
		}

		public static void OnModLoaded(ModInfo info)
		{
			string[] args = Environment.GetCommandLineArgs();
			for (int i = 0; i < args.Length; i++)
			{
				string a = args[i];
				if (a == "--zombie-stress") sEnabled = true;
				else if (a.StartsWith("--zombie-stress=", StringComparison.Ordinal)) { sEnabled = true; int.TryParse(a.Substring("--zombie-stress=".Length), out sTargetCount); }
				else if (a.StartsWith("--stress-out=", StringComparison.Ordinal)) sOutPath = a.Substring("--stress-out=".Length);
				else if (a.StartsWith("--stress-zero-warmup=", StringComparison.Ordinal)) int.TryParse(a.Substring("--stress-zero-warmup=".Length), out sWarmupZeroTicks);
				else if (a.StartsWith("--stress-zero-measure=", StringComparison.Ordinal)) int.TryParse(a.Substring("--stress-zero-measure=".Length), out sMeasureZeroTicks);
				else if (a.StartsWith("--stress-warmup=", StringComparison.Ordinal)) int.TryParse(a.Substring("--stress-warmup=".Length), out sWarmupLoadedTicks);
				else if (a.StartsWith("--stress-measure=", StringComparison.Ordinal)) int.TryParse(a.Substring("--stress-measure=".Length), out sMeasureLoadedTicks);
				else if (a.StartsWith("--stress-timeout=", StringComparison.Ordinal)) int.TryParse(a.Substring("--stress-timeout=".Length), out sTimeoutSeconds);
				else if (a.StartsWith("--pole-smoke=", StringComparison.Ordinal)) { sEnabled = true; sPoleMode = a.Substring("--pole-smoke=".Length); }
				else if (a.StartsWith("--pole-shot=", StringComparison.Ordinal)) sPoleShotPath = a.Substring("--pole-shot=".Length);
				else if (a.StartsWith("--pole-style=", StringComparison.Ordinal)) sPoleStyle = a.Substring("--pole-style=".Length);
				else if (a.StartsWith("--pole-cols=", StringComparison.Ordinal)) sPoleCols = a.Substring("--pole-cols=".Length);
				else if (a.StartsWith("--pole-plant-hp=", StringComparison.Ordinal)) int.TryParse(a.Substring("--pole-plant-hp=".Length), out sPolePlantHp);
				else if (a.StartsWith("--pole-shot-fire=", StringComparison.Ordinal)) sPoleShotOnFire = string.Equals(a.Substring("--pole-shot-fire=".Length), "on", StringComparison.OrdinalIgnoreCase);
				else if (a == "--focus-regression") sFocusTest = true;
				else if (a == "--reload-appearance") sReloadAppearance = true;
				else if (a.StartsWith("--weather-style=", StringComparison.Ordinal)) sWeatherStyle = a.Substring("--weather-style=".Length);
				else if (a.StartsWith("--weather-ttl=", StringComparison.Ordinal)) int.TryParse(a.Substring("--weather-ttl=".Length), out sWeatherTtlTicks);
				else if (a.StartsWith("--plant-flash=", StringComparison.Ordinal)) sPlantFlashMode = a.Substring("--plant-flash=".Length);
				else if (a.StartsWith("--spray-fx=", StringComparison.Ordinal)) sSprayFxMode = a.Substring("--spray-fx=".Length);
				else if (a.StartsWith("--pole-spray=", StringComparison.Ordinal)) sPoleSprayTest = string.Equals(a.Substring("--pole-spray=".Length), "on", StringComparison.OrdinalIgnoreCase);
				else if (a.StartsWith("--pole-arson=", StringComparison.Ordinal)) sPoleArsonTest = string.Equals(a.Substring("--pole-arson=".Length), "on", StringComparison.OrdinalIgnoreCase);
				else if (a.StartsWith("--bloodmist-smoke=", StringComparison.Ordinal)) { sEnabled = true; sTargetCount = 0; sBloodMistMode = a.Substring("--bloodmist-smoke=".Length); }
				else if (a.StartsWith("--lobber-smoke=", StringComparison.Ordinal)) { sEnabled = true; sTargetCount = 0; sLobberMode = a.Substring("--lobber-smoke=".Length); }
				else if (a.StartsWith("--board-menu-probe=", StringComparison.Ordinal)) { sBoardMenuProbe = string.Equals(a.Substring("--board-menu-probe=".Length), "on", StringComparison.OrdinalIgnoreCase); if (sBoardMenuProbe) { sEnabled = true; sTargetCount = 0; } }
			}
			if (!sEnabled) return;
			sClock = Stopwatch.StartNew();
			if (string.IsNullOrEmpty(sOutPath)) sOutPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "zombie_stress_report.json");
			sTargetCount = Math.Max(0, Math.Min(1024, sTargetCount));
			Log("enabled target=" + sTargetCount + " ticks zero(warmup=" + sWarmupZeroTicks + ",measure=" + sMeasureZeroTicks + ") loaded(warmup=" + sWarmupLoadedTicks + ",measure=" + sMeasureLoadedTicks + ") timeout=" + sTimeoutSeconds);
			Assembly lawn = typeof(ModDebugApi).Assembly;
			sBoardType = lawn.GetType("Lawn.Board", true);
			sZombieType = lawn.GetType("Lawn.Zombie", true);
			sLawnAppType = lawn.GetType("Lawn.LawnApp", true);
			sBoardZombies = sBoardType.GetField("mZombies", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sBoardRows = sBoardType.GetField("ActiveGridRows", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sBoardApp = sBoardType.GetField("mApp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sAppScene = sLawnAppType.GetField("mGameScene", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sAppPaused = sLawnAppType.GetField("mPaused", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sAppPlayerInfo = sLawnAppType.GetProperty("mPlayerInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sAppProfileMgr = sLawnAppType.GetField("mProfileMgr", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sProfileAdd = lawn.GetType("Lawn.ProfileMgr", true).GetMethod("AddProfile", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sLoadingCompletedField = lawn.GetType("Sexy.SexyAppBase", true).GetField("mLoadingThreadCompleted", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sLoadingFailedField = sLawnAppType.GetField("mLoadingFailed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sLoadingTasksField = lawn.GetType("Sexy.SexyAppBase", true).GetField("mNumLoadingThreadTasks", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sTitleScreenField = sLawnAppType.GetField("mTitleScreen", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sGameSelectorField = sLawnAppType.GetField("mGameSelector", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			sGlobalLawnApp = lawn.GetType("Sexy.GlobalStaticVars", true).GetProperty("gLawnApp", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			sPreNewGame = sLawnAppType.GetMethod("PreNewGame", new[] { lawn.GetType("Lawn.GameMode", true), typeof(bool), typeof(bool) });
			sStartPlaying = sLawnAppType.GetMethod("StartPlaying", Type.EmptyTypes);
			sSkipLevelIntro = lawn.GetType("Lawn.CutScene", true).GetMethod("SkipLevelIntro", Type.EmptyTypes);
			sLoadingCompletedMethod = sLawnAppType.GetMethod("LoadingCompleted", Type.EmptyTypes);
			sAdventureMode = Enum.Parse(lawn.GetType("Lawn.GameMode", true), "GAMEMODE_ADVENTURE");
			using (ModContext.Activate(new ModOwner(Owner, Owner, typeof(ZombieStressProbe).Assembly)))
			{
				sPrefix = ModHooks.AddPrefix<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects, OnUpdatePrefix);
				sPostfix = ModHooks.AddPostfix<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects, OnUpdatePostfix);
				ModEvents.UpdateFrame += OnUpdateFrame;
				if (sBoardMenuProbe)
					sBoardMenuProbeEntry = ModBoardMenuApi.RegisterAction("zombie_stress.menu_probe", "压测探针菜单", delegate { sBoardMenuProbeClicks++; Log("board-menu probe entry clicked"); }, "P", -2000);
			}
			sWatchdog = new Timer(OnWatchdog, null, 1000, 1000);
		}

		public static void OnModUnloading(ModInfo info)
		{
			if (!sEnabled) return;
			try { sPrefix?.Dispose(); sPostfix?.Dispose(); } catch { }
			try { ModEvents.UpdateFrame -= OnUpdateFrame; } catch { }
			try { ModBoardMenuApi.Close(); ModBoardMenuApi.Unregister("zombie_stress.menu_probe", Owner); } catch { }
			sWatchdog?.Dispose();
		}

		private static bool IsPlaying(object board)
		{
			if (board == null) return false;
			try
			{
				object app = sBoardApp.GetValue(board);
				if (app == null || sAppPaused.GetValue(app) is true) return false;
				object scene = sAppScene.GetValue(app);
				return scene != null && scene.ToString() == "SCENE_PLAYING";
			}
			catch { return false; }
		}

		private static int CountZombies(object board)
		{
			try { return ((IList)sBoardZombies.GetValue(board)).Count; } catch { return -1; }
		}

		private static int ActiveRows(object board)
		{
			try { object v = sBoardRows.GetValue(board); return v is int ? Math.Max(1, (int)v) : 6; } catch { return 6; }
		}

		private static void OnUpdateFrame(object sender, ModFrameEventArgs e)
		{
			if (!sEnabled || sFinished) return;
			long now = Stopwatch.GetTimestamp();
			try
			{
				object app = sGlobalLawnApp != null ? sGlobalLawnApp.GetValue(null) : null;
				if (app == null) return;
				if (!sAutoStartRequested)
				{
					object playerProfile = sAppPlayerInfo.GetValue(app);
					object currentScene = sAppScene.GetValue(app);
					string sceneName = currentScene != null ? currentScene.ToString() : string.Empty;
					if (playerProfile == null)
					{
						try
						{
							object profileMgr = sAppProfileMgr.GetValue(app);
							if (profileMgr != null)
							{
								playerProfile = sProfileAdd.Invoke(profileMgr, new object[] { "StressProbe" });
								if (playerProfile != null) { sAppPlayerInfo.SetValue(app, playerProfile); Log("bootstrap profile assigned"); }
							}
						}
						catch (Exception ex) { Log("bootstrap profile failed: " + ex); }
					}
					if (!sLoadingAdvanceRequested && sLoadingCompletedField.GetValue(app) is bool && (bool)sLoadingCompletedField.GetValue(app))
					{
						sLoadingAdvanceRequested = true;
						try { sLoadingCompletedMethod.Invoke(app, null); Log("LoadingCompleted invoked"); }
						catch (Exception ex) { Log("LoadingCompleted failed: " + ex); }
					}
					if (playerProfile == null || sceneName == "SCENE_LOADING")
					{
					if (sWaitLogs++ % 120 == 0) Log("waiting before auto-start: profile=" + (playerProfile != null) + " scene=" + sceneName + " completed=" + sLoadingCompletedField.GetValue(app) + " failed=" + sLoadingFailedField.GetValue(app) + " tasks=" + sLoadingTasksField.GetValue(app) + " title=" + (sTitleScreenField.GetValue(app) != null) + " selector=" + (sGameSelectorField.GetValue(app) != null));
						return;
					}
					sAutoStartRequested = true;
					Log("auto-start request: app=" + app.GetType().Name + " playerInfo=" + (playerProfile != null) + " scene=" + sceneName);
					try { sPreNewGame.Invoke(app, new object[] { sAdventureMode, false, false }); Log("PreNewGame invoked"); }
					catch (Exception ex) { sError = "PreNewGame: " + ex; Log("auto-start PreNewGame failed: " + ex); }
				}
				object board = ModDebugApi.CurrentBoard;
				if (board != null && !sStartPlayingRequested)
				{
					sStartPlayingRequested = true;
					try
					{
						object cutscene = sBoardType.GetField("mCutScene", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(board);
						if (cutscene != null) sSkipLevelIntro.Invoke(cutscene, null);
						sStartPlaying.Invoke(app, null);
						Log("StartPlaying invoked; scene=" + sAppScene.GetValue(app));
					}
					catch (Exception ex) { sError = "StartPlaying: " + ex; Log("auto-start StartPlaying failed: " + ex); }
				}
				if (!IsPlaying(board))
				{
					if (sWaitLogs++ % 120 == 0) Log("waiting for playing board; current=" + (board == null ? "null" : "non-null") + " scene=" + Convert.ToString(sAppScene.GetValue(app)));
					return;
				}
				sBoard = board;
				if (!sStartedGameplay)
				{
					sStartedGameplay = true;
					sWallStart = now;
					ModDebugApi.SetPreventPause(true);
					ModDebugApi.SpeedMultiplier = 1;
					int before = CountZombies(board);
					int killed = ModDebugApi.KillAllZombies(board);
					Log("playing board detected; rows=" + ActiveRows(board) + " zombiesBeforeKill=" + before + " killed=" + killed);
					if (sFocusTest && !sFocusTested) { sFocusTested = true; RunFocusRegression(board, app); }
					if (!string.IsNullOrEmpty(sLobberMode)) SpawnLobberScenario(board);
					TransitionTo(0, now);
				}
				if (sBoardMenuProbe && !sBoardMenuProbeDone && sTicks >= 140)
				{
					sBoardMenuProbeDone = true;
					RunBoardMenuProbe(board);
				}
			}
			catch (Exception ex)
			{
				sError = ex.ToString();
				Log("frame exception " + sError);
				Finish("exception");
			}
		}

		private static void RunBoardMenuProbe(object board)
		{
			try
			{
				ModBoardMenuEntry[] entries = ModBoardMenuApi.GetEntries();
				StringBuilder ids = new StringBuilder();
				for (int i = 0; i < entries.Length; i++)
				{
					if (i > 0) ids.Append(',');
					ids.Append(entries[i].Id).Append('#').Append(entries[i].Order);
				}
				ModUIRect trigger = ModBoardMenuApi.GetTriggerRect(board);
				bool triggerVisible = ModBoardMenuApi.IsTriggerVisible;
				bool levelScene = ModUIApi.IsLevelScene();
				bool canInteract = false;
				try
				{
					MethodInfo ci = board.GetType().GetMethod("CanInteractWithBoardButtons", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
					if (ci != null) { object r = ci.Invoke(board, null); canInteract = r is bool && (bool)r; }
				}
				catch { }
				Log("board-menu probe entries=" + ids + " trigger=" + trigger.X + "," + trigger.Y + "," + trigger.Width + "," + trigger.Height + " current=" + (board != null) + " triggerVisible=" + triggerVisible + " levelScene=" + levelScene + " canInteract=" + canInteract);
				ModUIApi.HandlePointerMove(trigger.X + trigger.Width / 2f, trigger.Y + trigger.Height / 2f);
				ModUIApi.HandlePointerDown(trigger.X + trigger.Width / 2f, trigger.Y + trigger.Height / 2f);
				ModUIApi.HandlePointerUp(trigger.X + trigger.Width / 2f, trigger.Y + trigger.Height / 2f);
				bool openedByTrigger = ModBoardMenuApi.IsOpen;
				ModUIRect list = ModBoardMenuApi.GetListRect();
				Log("board-menu probe triggerClick opened=" + openedByTrigger + " list=" + list.X + "," + list.Y + "," + list.Width + "," + list.Height);
				bool opened = openedByTrigger;
				if (!opened)
				{
					opened = ModBoardMenuApi.Open(board);
					list = ModBoardMenuApi.GetListRect();
					Log("board-menu probe programmaticOpen opened=" + opened + " list=" + list.X + "," + list.Y + "," + list.Width + "," + list.Height);
				}
				if (opened && list.Width > 0)
				{
					ModUIApi.HandlePointerMove(list.X + 80, list.Y + 4 + 17);
					ModUIApi.HandlePointerDown(list.X + 80, list.Y + 4 + 17);
					ModUIApi.HandlePointerUp(list.X + 80, list.Y + 4 + 17);
					Log("board-menu probe itemClick clicks=" + sBoardMenuProbeClicks + " stillOpen=" + ModBoardMenuApi.IsOpen);
				}
				// 再打开一次，点击第二个可见条目；示例 MOD graph_service_demo 应通过共享行为图服务加 50 阳光。
				if (opened && ModBoardMenuApi.Open(board))
				{
					list = ModBoardMenuApi.GetListRect();
					int rows = Math.Max(0, (list.Height - 8) / 34);
					if (rows >= 2)
					{
						int idx = rows >= 3 ? 2 : 1;
						int sunBefore = ModSceneQuery.Sun(board);
						ModUIApi.HandlePointerMove(list.X + 80, list.Y + 4 + idx * 34 + 17);
						ModUIApi.HandlePointerDown(list.X + 80, list.Y + 4 + idx * 34 + 17);
						ModUIApi.HandlePointerUp(list.X + 80, list.Y + 4 + idx * 34 + 17);
						int sunAfter = ModSceneQuery.Sun(board);
						Log("board-menu probe consumer row=" + idx + " rows=" + rows + " sunBefore=" + sunBefore + " sunAfter=" + sunAfter + " stillOpen=" + ModBoardMenuApi.IsOpen);
					}
					else Log("board-menu probe consumer skipped rows=" + rows);
				}
				if (ModBoardMenuApi.IsOpen) ModBoardMenuApi.Close();
			}
			catch (Exception ex) { Log("board-menu probe exception: " + ex.Message); }
		}

		private static void SpawnLobberScenario(object board)
		{
			sLobberPlants.Clear(); sLobberTarget = null; sLobberLastSignature = string.Empty; sLobberMaxProjectiles = 0;
			try
			{
				BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
				Type seedType = typeof(ModDebugApi).Assembly.GetType("Lawn.SeedType", true);
				object none = Enum.Parse(seedType, "SEED_NONE");
				MethodInfo add = sBoardType.GetMethod("AddPlant", flags, null, new[] { typeof(int), typeof(int), seedType, seedType, typeof(int) }, null);
				string[] names = sLobberMode == "all" ? new[] { "SEED_CABBAGEPULT", "SEED_KERNELPULT", "SEED_MELONPULT", "SEED_WINTERMELON" }
					: (sLobberMode == "pea" ? new[] { "SEED_PEASHOOTER" } : (sLobberMode == "winter" ? new[] { "SEED_WINTERMELON" } : new[] { "SEED_" + sLobberMode.ToUpperInvariant() + "PULT" }));
				for (int i = 0; i < names.Length; i++)
				{
					object seed = Enum.Parse(seedType, names[i]);
					object p = add.Invoke(board, new object[] { i, 2, seed, none, -1 });
					if (p != null) sLobberPlants.Add(p);
				}
				Type zt = typeof(ModDebugApi).Assembly.GetType("Lawn.ZombieType", true);
				object normal = Enum.Parse(zt, "ZOMBIE_NORMAL");
				sLobberTarget = ModContentRegistry.SpawnVanillaZombieAt(board, 2, 520, Convert.ToInt32(normal, Inv), ModZombieElitePolicy.MustNotBeElite);
				Log("lobber-smoke plants=" + sLobberPlants.Count + " mode=" + sLobberMode + " target=" + (sLobberTarget != null ? "ok" : "null"));
			}
			catch (Exception ex) { Log("lobber-smoke spawn failed: " + ex); }
		}

		private static void LobberObserve(object board)
		{
			if (string.IsNullOrEmpty(sLobberMode) || sFinished || board == null) return;
			try
			{
				BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
				IList projs = (IList)sBoardType.GetField("mProjectiles", flags).GetValue(board);
				int total = projs != null ? projs.Count : 0;
				if (total > sLobberMaxProjectiles) sLobberMaxProjectiles = total;
				StringBuilder sb = new StringBuilder();
				for (int i = 0; i < sLobberPlants.Count; i++)
				{
					object p = sLobberPlants[i];
					sb.Append("P").Append(i).Append(":seed=").Append(p.GetType().GetField("mSeedType", flags).GetValue(p));
					sb.Append(",sc=").Append(p.GetType().GetField("mShootingCounter", flags).GetValue(p));
					sb.Append(",lc=").Append(p.GetType().GetField("mLaunchCounter", flags).GetValue(p));
					sb.Append(",state=").Append(p.GetType().GetField("mState", flags).GetValue(p));
					sb.Append(",sub=").Append(p.GetType().GetField("mSubclass", flags).GetValue(p));
					sb.Append(" | ");
				}
				sb.Append("projectiles=").Append(total).Append(" max=").Append(sLobberMaxProjectiles);
				if (sLobberTarget != null)
				{
					sb.Append(" targetX=").Append(Convert.ToSingle(sLobberTarget.GetType().GetField("mPosX", flags).GetValue(sLobberTarget)).ToString("F1", Inv));
					sb.Append(" targetHP=").Append(sLobberTarget.GetType().GetField("mBodyHealth", flags).GetValue(sLobberTarget));
					sb.Append(" targetDead=").Append(sLobberTarget.GetType().GetField("mDead", flags).GetValue(sLobberTarget));
				}
				string sig = sb.ToString();
				// 记录发射/目标血量变化的关键点，避免每tick刷屏；每30tick记录一次完整状态便于观察。
				bool changed = sig != sLobberLastSignature;
				if (changed) sLobberLastSignature = sig;
				if (sTicks % 25 == 0 || sig.Contains("projectiles=0 max=0") == false && sLastLobberProjectileLog != total)
				{
					sLastLobberProjectileLog = total;
					Log("lobber T" + sTicks + " " + sig);
				}
			}
			catch (Exception ex) { Log("lobber observe failed: " + ex.Message); }
		}
		private static int sLastLobberProjectileLog;

		private static void RunFocusRegression(object board, object app)
		{
			try
			{
				BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
				object cursor = sBoardType.GetField("mCursorObject", flags).GetValue(board);
				object bank = sBoardType.GetField("mSeedBank", flags).GetValue(board);
				Array packets = (Array)bank.GetType().GetField("mSeedPackets", flags).GetValue(bank);
				object packet = null;
				for (int i = 0; i < packets.Length; i++)
				{
					object p = packets.GetValue(i); if (p == null) continue;
					bool active = (bool)p.GetType().GetField("mActive", flags).GetValue(p);
					int ptype = Convert.ToInt32(p.GetType().GetField("mPacketType", flags).GetValue(p));
					if (active && ptype >= 0) { packet = p; break; }
				}
				if (packet == null) { Log("focus-test no active packet"); return; }
				int packetIndex = Convert.ToInt32(packet.GetType().GetField("mIndex", flags).GetValue(packet));
				ModSeedBankInfo bankQuery = ModSeedBankApi.GetBank(board);
				int nonEmptySlots = 0, readySlots = 0, coolingSlots = 0;
				foreach (ModCardSlotInfo s in bankQuery.Slots) { if (s.IsEmpty) continue; nonEmptySlots++; if (s.IsReady) readySlots++; if (s.IsCoolingDown) coolingSlots++; }
				Log("card-query bank valid=" + bankQuery.IsValid + " slots=" + bankQuery.SlotCount + " capacity=" + bankQuery.Capacity + " page=" + bankQuery.PageIndex + "/" + bankQuery.PageCount + " pageRange=" + bankQuery.PageStartIndex + "-" + bankQuery.PageEndIndex + " nonEmpty=" + nonEmptySlots + " ready=" + readySlots + " cooling=" + coolingSlots + " visible=" + bankQuery.VisibleSlots.Length);
				bool activeBefore = (bool)packet.GetType().GetField("mActive", flags).GetValue(packet);
				int packetTypeBefore = Convert.ToInt32(packet.GetType().GetField("mPacketType", flags).GetValue(packet));
				int cursorBefore = Convert.ToInt32(cursor.GetType().GetField("mCursorType", flags).GetValue(cursor));
				// 直接调用短按释放后的原版拿卡入口（真实鼠标在此前按下/松开阶段已由 WidgetManager 消费）。
				packet.GetType().GetMethod("SelectPacketOnClick", flags).Invoke(packet, null);
				bool activeAfter = (bool)packet.GetType().GetField("mActive", flags).GetValue(packet);
				int cursorAfter = Convert.ToInt32(cursor.GetType().GetField("mCursorType", flags).GetValue(cursor));
				bool selected = activeAfter == false && cursorAfter != 0;
				Log("focus-test select probe activeBefore=" + activeBefore + " packetType=" + packetTypeBefore + " cursorBefore=" + cursorBefore + " activeAfter=" + activeAfter + " cursorAfter=" + cursorAfter + " boardPaused=" + btPaused(board));
				ModCardSlotInfo held = ModSeedBankApi.GetSelectedSlot(board);
				ModCardSlotInfo heldBySlot = ModSeedBankApi.GetSlot(board, packetIndex);
				Log("card-query afterSelect selectedIndex=" + ModSeedBankApi.GetSelectedSlotIndex(board) + " heldIndex=" + held.Index + " heldSeed=" + held.SeedType + " heldActive=" + held.IsActive + " heldSelected=" + held.IsSelected + " heldCooling=" + held.IsCoolingDown + " heldReady=" + held.IsReady + " slotSelected=" + heldBySlot.IsSelected + " slotCooling=" + heldBySlot.IsCoolingDown + " slotRemaining=" + heldBySlot.CooldownTicksRemaining);
				app.GetType().GetMethod("LostFocus", BindingFlags.Instance | BindingFlags.Public).Invoke(app, null);
				bool restored = (bool)packet.GetType().GetField("mActive", flags).GetValue(packet) && Convert.ToInt32(cursor.GetType().GetField("mCursorType", flags).GetValue(cursor)) == 0;
				ModCardSlotInfo restoredQuery = ModSeedBankApi.GetSlot(board, packetIndex);
				Log("card-query afterLostFocus selectedIndex=" + ModSeedBankApi.GetSelectedSlotIndex(board) + " restoredIndex=" + restoredQuery.Index + " active=" + restoredQuery.IsActive + " selected=" + restoredQuery.IsSelected + " cooling=" + restoredQuery.IsCoolingDown + " ready=" + restoredQuery.IsReady);
				app.GetType().GetMethod("GotFocus", BindingFlags.Instance | BindingFlags.Public).Invoke(app, null);
				object mgr = app.GetType().GetField("mWidgetManager", flags).GetValue(app);
				int downButtons = Convert.ToInt32(mgr.GetType().GetField("mDownButtons", flags).GetValue(mgr));
				int actualDown = Convert.ToInt32(mgr.GetType().GetField("mActualDownButtons", flags).GetValue(mgr));
				Log("focus-test selectedWhileHeld=" + selected + " restoredAfterLostFocus=" + restored + " widgetDownButtons=" + downButtons + " actualDownButtons=" + actualDown);
			}
			catch (Exception ex) { Log("focus-test exception: " + ex); }
			try
			{
				Type bt = board.GetType(); FieldInfo paused = bt.GetField("mPaused", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				MethodInfo pause = bt.GetMethod("Pause", BindingFlags.Instance | BindingFlags.Public);
				bool prevent = ModDebugApi.PreventPause;
				pause.Invoke(board, new object[] { true }); bool afterPause = (bool)paused.GetValue(board);
				pause.Invoke(board, new object[] { false }); bool afterResume = (bool)paused.GetValue(board);
				Log("background-semantics PreventPause=" + prevent + " manualPauseApplied=" + afterPause + " explicitResumeApplied=" + !afterResume);
			}
			catch (Exception ex) { Log("pause-test exception: " + ex); }
		}
		private static string btPaused(object board) { try { return Convert.ToString(board.GetType().GetField("mPaused", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(board)); } catch { return "?"; } }

		private static void TransitionTo(int phase, long now)
		{
			lock (sGate) { sPhase = phase; sLastFrameStamp = now; }
			Log("phase=" + phase + " ticks=" + sTicks);
			try { File.WriteAllText(Path.ChangeExtension(sOutPath, ".progress.txt"), "phase=" + phase + "\r\nticks=" + sTicks + "\r\n" + string.Join("\r\n", sEvents), new UTF8Encoding(false)); } catch { }
		}

		private static void SpawnCrowd(object board, long now)
		{
			if (!string.IsNullOrEmpty(sBloodMistMode)) { SpawnBloodMistScenario(board); return; }
			if (!string.IsNullOrEmpty(sPoleMode)) { SpawnPoleScenario(board); return; }
			int rows = ActiveRows(board);
			long a0 = GC.GetAllocatedBytesForCurrentThread();
			long t0 = Stopwatch.GetTimestamp();
			sZombiesAtStart = CountZombies(board);
			int success = 0, failure = 0;
			for (int i = 0; i < sTargetCount; i++)
			{
				int row = i % rows;
				int slot = rows <= 1 ? i : i / rows;
				int x = 90 + (slot % 170) * 4;
				object z = ModContentRegistry.SpawnVanillaZombieAt(board, row, x, 0, ModZombieElitePolicy.MustNotBeElite);
				if (z == null) failure++; else success++;
			}
			long t1 = Stopwatch.GetTimestamp(), a1 = GC.GetAllocatedBytesForCurrentThread();
			sSpawnMs = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
			sSpawnAllocKB = (a1 - a0) / 1024.0;
			sSpawnFailures = failure;
			sZombiesAfterSpawn = CountZombies(board);
			Log("spawned requested=" + sTargetCount + " success=" + success + " failure=" + failure + " countAfter=" + sZombiesAfterSpawn + " spawnMs=" + sSpawnMs.ToString("F3", Inv) + " allocKB=" + sSpawnAllocKB.ToString("F2", Inv));
		}

		private static void BloodSetHealth(object zombie, int hp, int max)
		{
			if (zombie == null) return;
			BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			zombie.GetType().GetField("mBodyHealth", f).SetValue(zombie, hp);
			zombie.GetType().GetField("mBodyMaxHealth", f).SetValue(zombie, max);
		}

		private static string BloodRecord(object zombie)
		{
			if (zombie == null) return "null";
			BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			return "r" + Convert.ToInt32(zombie.GetType().GetField("mRow", f).GetValue(zombie)) + " " + Convert.ToInt32(zombie.GetType().GetField("mBodyHealth", f).GetValue(zombie)) + "/" + Convert.ToInt32(zombie.GetType().GetField("mBodyMaxHealth", f).GetValue(zombie)) + " dead=" + (bool)zombie.GetType().GetField("mDead", f).GetValue(zombie);
		}

		private static void SpawnBloodMistScenario(object board)
		{
			sBloodCaster = sBloodHealTarget = sBloodFullTarget = sBloodOtherRow = null;
			sBloodCasts = 0; sBloodLastCastTick = sTicks - 100;
			try
			{
				sBloodCaster = ModContentRegistry.SpawnVanillaZombieAt(board, 2, 560, (int)Lawn.ZombieType.ZOMBIE_FLAG, ModZombieElitePolicy.MustNotBeElite);
				int elite1 = ModContentRegistry.GetZombieArchetypeId("magic_edition:flag_zombie_elite1");
				if (sBloodCaster != null && elite1 > 0) ModContentRegistry.ApplyZombieArchetype(sBloodCaster, elite1);
				sBloodHealTarget = ModContentRegistry.SpawnVanillaZombieAt(board, 2, 500, (int)Lawn.ZombieType.ZOMBIE_NORMAL, ModZombieElitePolicy.MustNotBeElite);
				sBloodFullTarget = ModContentRegistry.SpawnVanillaZombieAt(board, 2, 440, (int)Lawn.ZombieType.ZOMBIE_NORMAL, ModZombieElitePolicy.MustNotBeElite);
				sBloodOtherRow = ModContentRegistry.SpawnVanillaZombieAt(board, 0, 500, (int)Lawn.ZombieType.ZOMBIE_NORMAL, ModZombieElitePolicy.MustNotBeElite);
				BloodSetHealth(sBloodCaster, 3000, 3000);
				BloodSetHealth(sBloodHealTarget, 800, 1000);
				BloodSetHealth(sBloodFullTarget, 1000, 1000);
				BloodSetHealth(sBloodOtherRow, 500, 1000);
				Log("bloodmist spawned tick=" + sTicks + " elite1=" + elite1 + " caster=" + BloodRecord(sBloodCaster) + " heal=" + BloodRecord(sBloodHealTarget) + " full=" + BloodRecord(sBloodFullTarget) + " otherRow=" + BloodRecord(sBloodOtherRow));
			}
			catch (Exception ex) { Log("bloodmist spawn failed: " + ex); }
		}

		private static void BloodMistObserve(object board)
		{
			if (string.IsNullOrEmpty(sBloodMistMode) || sFinished || sBloodCaster == null || sBloodCasts >= 4) return;
			if (sTicks - sBloodLastCastTick < 100) return;
			sBloodLastCastTick = sTicks;
			try
			{
				Type content = null;
				foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies()) { content = loaded.GetType("MagicEdition.Gameplay.MagicFlagZombieContent", false); if (content != null) break; }
				MethodInfo cast = content != null ? content.GetMethod("CastBloodMistForTest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) : null;
				if (cast == null) { Log("bloodmist cast helper missing"); sBloodCasts = 4; return; }
				object ok = cast.Invoke(null, new[] { board, sBloodCaster });
				sBloodCasts++;
				Log("bloodmist cast=" + sBloodCasts + " tick=" + sTicks + " ok=" + ok + " caster=" + BloodRecord(sBloodCaster) + " heal=" + BloodRecord(sBloodHealTarget) + " full=" + BloodRecord(sBloodFullTarget) + " otherRow=" + BloodRecord(sBloodOtherRow));
			}
			catch (Exception ex) { Log("bloodmist cast failed: " + ex); sBloodCasts = 4; }
		}

		private static void SpawnPoleScenario(object board)
		{
			sPoleTracked.Clear(); sPolePlants.Clear(); sPoleSignatures.Clear();
			sSprayArmed = false; sSprayPrevStanding = false; sSprayLastNext = -1; sSprayPrevTargets = -1; sSprayStandStartTick = -1; sSprayLastHoldTick = -1; sSprayResumeCheckTick = -1;
			sPoleShotFireTick = -1;
			try
			{
				Type seedType = typeof(ModDebugApi).Assembly.GetType("Lawn.SeedType", true);
				object wallnut = Enum.Parse(seedType, "SEED_WALLNUT"), none = Enum.Parse(seedType, "SEED_NONE");
				MethodInfo add = sBoardType.GetMethod("AddPlant", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int), typeof(int), seedType, seedType, typeof(int) }, null);
				int[] cols = { 6, 4, 2 };
				if (!string.IsNullOrEmpty(sPoleCols))
				{
					List<int> parsed = new List<int>();
					foreach (string part in sPoleCols.Split(','))
					{
						int col;
						if (int.TryParse(part.Trim(), out col) && col >= 0 && col <= 8) parsed.Add(col);
					}
					if (parsed.Count > 0) cols = parsed.ToArray();
				}
				for (int i = 0; i < cols.Length; i++)
				{
					object p = add.Invoke(board, new object[] { cols[i], 2, wallnut, none, -1 });
					if (p != null)
					{
						if (sPolePlantHp > 0)
						{
							BindingFlags pf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
							p.GetType().GetField("mPlantHealth", pf).SetValue(p, sPolePlantHp);
							p.GetType().GetField("mPlantMaxHealth", pf).SetValue(p, sPolePlantHp);
						}
						sPolePlants.Add(p);
					}
				}
				Log("pole plants=" + sPolePlants.Count + " cols=" + string.Join(",", cols) + " row=2");
			}
			catch (Exception ex) { Log("pole plant add failed: " + ex); }
			object z = null;
			try
			{
				if (sPoleMode == "base") z = ModContentRegistry.SpawnVanillaZombieAt(board, 2, 720, (int)Lawn.ZombieType.ZOMBIE_POLEVAULTER, ModZombieElitePolicy.MustNotBeElite);
				else
				{
					string id = "magic_edition:pole_vault_zombie_elite" + sPoleMode.Substring(1);
					int arch = ModContentRegistry.GetZombieArchetypeId(id);
					Log("pole archetype " + id + "=" + arch);
					if (arch > 0)
					{
						// 先以 MustNotBeElite 生成原版撑杆，再确定性套用指定精英原型，避免随机精英波次抢先转化为另一只精英。
						z = ModContentRegistry.SpawnVanillaZombieAt(board, 2, 720, (int)Lawn.ZombieType.ZOMBIE_POLEVAULTER, ModZombieElitePolicy.MustNotBeElite);
						if (z != null) ModContentRegistry.ApplyZombieArchetype(z, arch);
					}
				}
			}
			catch (Exception ex) { Log("pole spawn failed: " + ex); }
			if (z != null) { sPoleTracked.Add(z); sZombiesAfterSpawn = CountZombies(board); Log("pole spawned mode=" + sPoleMode + " count=" + sZombiesAfterSpawn + " record=" + PoleRecord(board, z)); ApplyPoleStyle(z); if (sReloadAppearance) ReloadAppearanceRegression(board); if (!string.IsNullOrEmpty(sWeatherStyle)) InjectWeatherAura(board, sPoleTracked.Count > 0 ? sPoleTracked[0] : z); }
			else { sSpawnFailures = 1; sZombiesAfterSpawn = CountZombies(board); Log("pole spawn returned null mode=" + sPoleMode); }
		}

		private static void InjectWeatherAura(object board, object caster)
		{
			try
			{
				Type content = null;
				foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
				{
					content = loaded.GetType("MagicEdition.Gameplay.MagicFlagZombieContent", false);
					if (content != null) break;
				}
				if (content == null) { Log("weather-style inject failed: MagicFlagZombieContent not loaded"); return; }
				Type auraType = content.GetNestedType("AuraSource", BindingFlags.NonPublic);
				FieldInfo listField = content.GetField("sAuraSources", BindingFlags.Static | BindingFlags.NonPublic);
				System.Collections.IList list = (System.Collections.IList)listField.GetValue(null);
				object aura = Activator.CreateInstance(auraType, true);
				BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
				auraType.GetField("Board", flags).SetValue(aura, board);
				auraType.GetField("Caster", flags).SetValue(aura, caster);
				auraType.GetField("EntityId", flags).SetValue(aura, -777);
				int now = 0;
				try
				{
					Type spellSystem = null;
					foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies()) { spellSystem = loaded.GetType("MagicEdition.Spells.SpellSystem", false); if (spellSystem != null) break; }
					if (spellSystem != null) now = Convert.ToInt32(spellSystem.GetMethod("GetCurrentTick", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, new[] { board }), Inv);
				}
				catch { }
				int expire = sWeatherTtlTicks > 0 ? now + sWeatherTtlTicks : int.MaxValue;
				sWeatherTtlRemaining = sWeatherTtlTicks;
				sWeatherBoard = board; sLastWeatherAudio = -1;
				auraType.GetField("AcidExpireTick", flags).SetValue(aura, sWeatherStyle == "blood" ? 0 : expire);
				auraType.GetField("BloodExpireTick", flags).SetValue(aura, sWeatherStyle == "acid" ? 0 : expire);
				auraType.GetField("BloodAcidExpireTick", flags).SetValue(aura, sWeatherStyle == "bloodacid" ? expire : 0);
				auraType.GetField("JueFaExpireTick", flags).SetValue(aura, 0);
				list.Add(aura);
				Log("weather-style injected=" + sWeatherStyle + " ttl=" + sWeatherTtlTicks + " now=" + now + " auraCount=" + list.Count);
			}
			catch (Exception ex) { Log("weather-style inject failed: " + ex); }
		}

		private static void ReloadAppearanceRegression(object board)
		{
			try
			{
				Assembly asm = typeof(ModDebugApi).Assembly;
				Type saveType = asm.GetType("Lawn.GlobalMembersSaveGame", true);
				MethodInfo save = saveType.GetMethod("LawnSaveGame", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
				MethodInfo load = saveType.GetMethod("LawnLoadGame", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
				string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods", "render-reload-regression.sav");
				bool saved = (bool)save.Invoke(null, new object[] { board, path });
				bool loaded = saved && (bool)load.Invoke(null, new object[] { board, path });
				BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
				System.Collections.IEnumerable zs = (System.Collections.IEnumerable)sBoardType.GetField("mZombies", flags).GetValue(board);
				System.Collections.IEnumerable ps = (System.Collections.IEnumerable)sBoardType.GetField("mPlants", flags).GetValue(board);
				List<object> liveZ = new List<object>(); List<object> liveP = new List<object>();
				foreach (object z in zs) if (z != null && !(bool)z.GetType().GetField("mDead", flags).GetValue(z)) liveZ.Add(z);
				foreach (object p in ps) if (p != null && !(bool)p.GetType().GetField("mDead", flags).GetValue(p)) liveP.Add(p);
				object target = liveZ.Count > 0 ? liveZ[0] : null;
				Sexy.SexyColor wc = default(Sexy.SexyColor), hc = default(Sexy.SexyColor), pc = default(Sexy.SexyColor); float ws = 0f, hs = 0f, psVal = 0f; bool wo = false, ho = false;
				if (target != null)
				{
					wo = ModAnimationRenderApi.TryGetColorOverlay(target, out wc, out ws);
					ho = ModAnimationRenderApi.TryGetTrackColorOverlay(target, "anim_head1", out bool trackEnabled, out hc, out hs);
					if (!ho) { wc = default(Sexy.SexyColor); hc = default(Sexy.SexyColor); }
				}
				bool plantOn = liveP.Count > 0 && ModAnimationRenderApi.TryGetColorOverlay(liveP[0], out pc, out psVal);
				Log("reload-appearance saved=" + saved + " loaded=" + loaded + " zombies=" + liveZ.Count + " plants=" + liveP.Count + " zombieWhole=" + (wo ? wc.mRed + "," + wc.mGreen + "," + wc.mBlue + "@" + ws.ToString("F2", Inv) : "none") + " zombieHead=" + (ho ? hc.mRed + "," + hc.mGreen + "," + hc.mBlue + "@" + hs.ToString("F2", Inv) : "none") + " plantWhole=" + (plantOn ? pc.mRed + "," + pc.mGreen + "," + pc.mBlue + "@" + psVal.ToString("F2", Inv) : "none"));
				if (loaded)
				{
					sPoleTracked.Clear(); sPoleTracked.AddRange(liveZ); sPoleSignatures.Clear();
					sPolePlants.Clear(); sPolePlants.AddRange(liveP);
				}
			}
			catch (Exception ex) { Log("reload-appearance exception: " + ex); }
		}

		private static void ApplyPoleStyle(object z)
		{
			if (string.IsNullOrEmpty(sPoleStyle)) return;
			try
			{
				if (sPoleStyle == "red") { ModAnimationRenderApi.SetColorOverlay(z, new Sexy.SexyColor(255, 72, 40, 255), 1f); Log("style=whole red 255,72,40@1.0"); }
				else if (sPoleStyle == "track")
				{
					// 整只半透明蓝，再把名称包含 pole 的轨道改为不透明橙、头轨改红：验证分轨道优先级与轮廓保留。
					ModAnimationRenderApi.SetColorOverlay(z, new Sexy.SexyColor(70, 150, 255, 255), 1f);
					bool pole = ModAnimationRenderApi.SetColorOverlayByPrefix(z, "zombie_polevaulter_", new Sexy.SexyColor(255, 160, 32, 255), 1f);
					bool head = ModAnimationRenderApi.SetColorOverlay(z, "anim_head1", new Sexy.SexyColor(255, 56, 72, 255), 1f);
					string names = string.Join(",", ModAnimTrackApi.GetTrackNames(z));
					Log("style=track whole blue polePrefix=" + pole + " head=" + head + " tracks=" + names);
				}
				else if (sPoleStyle == "plant")
				{
					ModAnimationRenderApi.SetColorOverlay(z, new Sexy.SexyColor(255, 72, 40, 255), 1f);
					for (int i = 0; i < sPolePlants.Count; i++)
					{
						bool ok = ModAnimationRenderApi.SetColorOverlay(sPolePlants[i], new Sexy.SexyColor(64, 160, 255, 255), 1f);
						if (i == 0) Log("style=plant overlay ok=" + ok + " anims=" + ModAnimationRenderApi.GetAnimationCount(sPolePlants[i]));
					}
				}
				else if (sPoleStyle == "tint")
				{
					// 原版乘法染色通用对象 + 分轨道：整只红色调，尝试将头轨改绿色；结果应保留贴图明暗。
					bool plantOk = ModAnimationRenderApi.SetMultiplyTint(sPolePlants[0], new Sexy.SexyColor(255, 80, 80, 255));
					bool wholeOk = ModAnimationRenderApi.SetMultiplyTint(z, new Sexy.SexyColor(110, 220, 255, 255));
					bool trackOk = ModAnimationRenderApi.SetTrackMultiplyTint(z, "anim_head1", new Sexy.SexyColor(255, 160, 64, 255));
					Log("style=tint plantMultiply=" + plantOk + " wholeMultiply=" + wholeOk + " trackHeadMultiply=" + trackOk);
				}
			}
			catch (Exception ex) { Log("style apply failed: " + ex); }
		}

		private static string PoleRecord(object board, object z)
		{
			try
			{
				Type t = z.GetType();
				Func<string,object> f = n => t.GetField(n, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(z);
				object last = f("mModLastPoleVaultedPlant"); string lp = "null";
				if (last != null) lp = "col" + Convert.ToString(last.GetType().GetField("mPlantCol", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(last)) + "/hp" + Convert.ToString(last.GetType().GetField("mPlantHealth", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(last));
				string pr = "?";
				try
				{
					foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies()) if (asm.GetName().Name == "MagicEdition")
					{
						Type ct = asm.GetType("MagicEdition.Gameplay.MagicPoleVaultZombieContent", true);
						MethodInfo so = ct.GetMethod("StateOf", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
						object pst = so.Invoke(null, new[] { z }); if (pst != null) { object rv = pst.GetType().GetField("Role").GetValue(pst); pr = rv + ":" + (pst.GetType().GetField("FeiyueApplied").GetValue(pst) is bool fb && fb); }
						break;
					}
				}
				catch (Exception rex) { pr = "err:" + rex.InnerException?.Message; }
				Sexy.SexyColor oc; float os; bool recolor = ModAnimationRenderApi.TryGetColorOverlay(z, out oc, out os);
				string overlay = (recolor ? oc.mRed + "," + oc.mGreen + "," + oc.mBlue + "@" + os.ToString("F2", Inv) : "none") + " shader=" + ModAnimationRenderApi.IsColorOverlaySupported + " [" + ModAnimationRenderApi.ColorOverlayBackendDiagnostic + "]";
				return "row=" + f("mRow") + " posX=" + Convert.ToSingle(f("mPosX")).ToString("F1", Inv) + " hp=" + f("mBodyHealth") + "/" + f("mBodyMaxHealth") + " phase=" + f("mZombiePhase") + " height=" + f("mZombieHeight") + " hasObject=" + f("mHasObject") + " vel=" + Convert.ToSingle(f("mVelX")).ToString("F3", Inv) + " biteMul=" + Convert.ToSingle(f("mModBiteRateMultiplier")).ToString("F2", Inv) + " completed=" + f("mModPoleVaultCompletedCount") + " last=" + lp + " overlay=" + overlay + " magicRole=" + pr + " eating=" + f("mIsEating") + " extraRemain=" + f("mModExtraPoleVaultsRemaining") + " bonus=" + Convert.ToSingle(f("mModNextPoleVaultBonusDistance")).ToString("F0", Inv);
			}
			catch (Exception ex) { return "record-error=" + ex.Message; }
		}

		private static void PoleSprayObserve(object board)
		{
			if (sPoleTracked.Count == 0) return;
			try
			{
				if (sPoleContentType == null)
				{
					foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
					{
						sPoleContentType = loaded.GetType("MagicEdition.Gameplay.MagicPoleVaultZombieContent", false);
						if (sPoleContentType != null) break;
					}
				}
				if (sPoleContentType == null) return;
				if (sPoleStateOf == null) sPoleStateOf = sPoleContentType.GetMethod("StateOf", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
				if (sPoleStateOf == null) return;
				object z = sPoleTracked[0];
				object st = sPoleStateOf.Invoke(null, new[] { z });
				if (st == null) return;
				if (!sSprayArmed)
				{
					if (sPoleSprayTest) st.GetType().GetField("HasSpray", BindingFlags.Instance | BindingFlags.Public).SetValue(st, true);
					if (sPoleArsonTest) st.GetType().GetField("HasArson", BindingFlags.Instance | BindingFlags.Public).SetValue(st, true);
					sSprayArmed = true; sSprayLastNext = 0;
					Log("pole-spray-test armed tick=" + sTicks + " spray=" + sPoleSprayTest + " arson=" + sPoleArsonTest + " record=" + PoleRecord(board, z));
				}
				BindingFlags zf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
				bool standing = (bool)st.GetType().GetField("SprayStanding", BindingFlags.Instance | BindingFlags.Public).GetValue(st);
				int next = (int)st.GetType().GetField("NextSprayTick", BindingFlags.Instance | BindingFlags.Public).GetValue(st);
				int vault = (int)st.GetType().GetField("VaultCount", BindingFlags.Instance | BindingFlags.Public).GetValue(st);
				float posX = Convert.ToSingle(z.GetType().GetField("mPosX", zf).GetValue(z));
				float vel = Convert.ToSingle(z.GetType().GetField("mVelX", zf).GetValue(z));
				int completed = Convert.ToInt32(z.GetType().GetField("mModPoleVaultCompletedCount", zf).GetValue(z));
				string phase = Convert.ToString(z.GetType().GetField("mZombiePhase", zf).GetValue(z));
				int targets = -1;
				string targetCols = string.Empty;
				try
				{
					if (sPoleSprayTargets == null) sPoleSprayTargets = sPoleContentType.GetMethod("SprayTargets", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
					if (sPoleSprayTargets != null)
					{
						object list = sPoleSprayTargets.Invoke(null, new[] { board, z });
						if (list != null)
						{
							targets = Convert.ToInt32(list.GetType().GetProperty("Count").GetValue(list));
							List<string> tc = new List<string>();
							foreach (object tp in (System.Collections.IEnumerable)list)
							{
								if (tp != null) tc.Add(Convert.ToString(tp.GetType().GetField("mPlantCol", zf).GetValue(tp)));
							}
							targetCols = string.Join(",", tc);
						}
					}
				}
				catch { }
				if (targets != sSprayPrevTargets)
				{
					sSprayPrevTargets = targets;
					Log("pole-spray targets=" + targets + " cols=" + targetCols + " tick=" + sTicks + " phase=" + phase + " completed=" + completed + " vault=" + vault + " standing=" + standing + " posX=" + posX.ToString("F1", Inv));
				}
				if (next != sSprayLastNext)
				{
					sSprayLastNext = next;
					Log("pole-spray fire tick=" + sTicks + " next=" + next + " phase=" + phase + " completed=" + completed + " vault=" + vault + " targets=" + targets + " cols=" + targetCols + " standing=" + standing + " posX=" + posX.ToString("F1", Inv));
					if (sPoleShotOnFire && sPoleShotFireTick < 0) sPoleShotFireTick = sTicks + 12;
				}
				if (standing && !sSprayPrevStanding)
				{
					sSprayStandStartTick = sTicks; sSprayStandStartX = posX; sSprayLastHoldTick = sTicks;
					Log("pole-spray stance begin tick=" + sTicks + " phase=" + phase + " completed=" + completed + " vault=" + vault + " targets=" + targets + " posX=" + posX.ToString("F1", Inv) + " vel=" + vel.ToString("F3", Inv));
					MethodInfo getTrack = z.GetType().GetMethod("GetTrackPosition", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
					if (getTrack != null)
					{
						foreach (string track in new[] { "anim_head1", "zombie_polevaulter_body1", "zombie_polevaulter_body2", "zombie_polevaulter_outerarm_lower", "zombie_polevaulter_innerarm_lower", "zombie_polevaulter_pole" })
						{
							try
							{
								object[] ta = new object[] { track, 0f, 0f };
								getTrack.Invoke(z, ta);
								Log("pole-spray track " + track + " x=" + Convert.ToSingle(ta[1]).ToString("F1", Inv) + " y=" + Convert.ToSingle(ta[2]).ToString("F1", Inv));
							}
							catch { }
						}
					}
				}
				else if (!standing && sSprayPrevStanding)
				{
					sSprayEndX = posX; sSprayResumeCheckTick = sTicks + 20;
					Log("pole-spray stance end tick=" + sTicks + " lasted=" + (sTicks - sSprayStandStartTick) + " deltaX=" + (posX - sSprayStandStartX).ToString("F3", Inv) + " phase=" + phase + " completed=" + completed + " posX=" + posX.ToString("F1", Inv) + " vel=" + vel.ToString("F3", Inv));
				}
				else if (standing && sTicks - sSprayLastHoldTick >= 40)
				{
					sSprayLastHoldTick = sTicks;
					Log("pole-spray stance hold tick=" + sTicks + " elapsed=" + (sTicks - sSprayStandStartTick) + " deltaX=" + (posX - sSprayStandStartX).ToString("F3", Inv) + " posX=" + posX.ToString("F1", Inv) + " vel=" + vel.ToString("F3", Inv) + " targets=" + targets + " completed=" + completed);
				}
				if (!standing && sSprayResumeCheckTick > 0 && sTicks >= sSprayResumeCheckTick)
				{
					sSprayResumeCheckTick = -1;
					Log("pole-spray resume tick=" + sTicks + " movedX=" + (posX - sSprayEndX).ToString("F3", Inv) + " posX=" + posX.ToString("F1", Inv) + " vel=" + vel.ToString("F3", Inv) + " phase=" + phase + " completed=" + completed);
				}
				sSprayPrevStanding = standing;
			}
			catch (Exception ex) { Log("pole-spray observe failed: " + ex.Message); }
		}

		private static void PoleObserve(object board)
		{
			if (string.IsNullOrEmpty(sPoleMode)) return;
			if (sPoleSprayTest || sPoleArsonTest) PoleSprayObserve(board);
			for (int i = 0; i < sPoleTracked.Count; i++)
			{
				string sig = PoleRecord(board, sPoleTracked[i]); string prev; sPoleSignatures.TryGetValue(sPoleTracked[i], out prev);
				// 粗粒度变化过滤：仅状态、目标、属性变化才记，位置每tick移动不逐条刷日志。
				string coarse = System.Text.RegularExpressions.Regex.Replace(sig, "posX=[^ ]+ |vel=[^ ]+ ", "");
				string prevCoarse; sPoleSignatures.TryGetValue("__coarse", out prevCoarse);
				if (coarse != prevCoarse) { sPoleSignatures["__coarse"] = coarse; Log("pole[" + i + "] " + sig); }
			}
			for (int i = 0; i < sPolePlants.Count; i++)
			{
				object p = sPolePlants[i]; string sig;
				try { sig = "plant col" + p.GetType().GetField("mPlantCol", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(p) + " hp=" + p.GetType().GetField("mPlantHealth", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(p) + " dead=" + p.GetType().GetField("mDead", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(p); } catch { sig = "error"; }
				string prev; sPoleSignatures.TryGetValue(p, out prev); if (sig != prev) { sPoleSignatures[p] = sig; Log("poleF[" + i + "] " + sig); }
			}
		}

		private static void OnUpdatePrefix(ModUpdateGameObjectsArgs args)
		{
			if (!sEnabled || sFinished) return;
			if (sPhase == 1 || sPhase == 3)
			{
				sTickStart = Stopwatch.GetTimestamp();
				sTickAllocStart = GC.GetAllocatedBytesForCurrentThread();
			}
		}

		// 由 Harmony 补丁包围 SexyAppBase.DrawGame：只读计时真实绘制回调（含棋盘/僵尸/UI 的完整绘制）。
		internal static void OnDrawPrefix()
		{
			sDrawCalls++;
			if (sPhase >= 0 && sPhase <= 3) sDrawPhaseCalls[sPhase]++;
			long now = Stopwatch.GetTimestamp();
			if (sPhase == 1) sZeroFrameGaps.Add((now - sLastFrameStamp) * 1000.0 / Stopwatch.Frequency);
			else if (sPhase == 3) sLoadedFrameGaps.Add((now - sLastFrameStamp) * 1000.0 / Stopwatch.Frequency);
			sLastFrameStamp = now;
			if (!sEnabled || sFinished) return;
			if (sPhase == 1 || sPhase == 3)
			{
				sDrawStart = Stopwatch.GetTimestamp();
				sDrawAllocStart = GC.GetAllocatedBytesForCurrentThread();
			}
		}

		internal static void OnDrawPostfix()
		{
			if (!sEnabled || sFinished) return;
			if (sPoleShotOnFire && sPoleShotFireTick > 0 && sTicks >= sPoleShotFireTick)
			{
				sPoleShotFireTick = -1;
				TryCapturePoleShot();
			}
			int phase = sPhase;
			if (phase == 1) sZeroDrawMs.Add((Stopwatch.GetTimestamp() - sDrawStart) * 1000.0 / Stopwatch.Frequency);
			else if (phase == 3) sLoadedDrawMs.Add((Stopwatch.GetTimestamp() - sDrawStart) * 1000.0 / Stopwatch.Frequency);
			// 只在真实完成一次绘制后切换阶段，避免 MonoGame 追赶逻辑时同帧连续 Update 提前耗尽采样窗口。
			if (phase == 0 && sDrawPhaseCalls[0] >= sWarmupZeroTicks) TransitionTo(1, Stopwatch.GetTimestamp());
			else if (phase == 1 && sDrawPhaseCalls[1] >= sMeasureZeroTicks)
			{
				Log("zero phase done draws=" + sDrawPhaseCalls[1] + " ticks=" + sZeroUpdateMs.Count);
				SpawnCrowd(sBoard, Stopwatch.GetTimestamp());
				TransitionTo(2, Stopwatch.GetTimestamp());
			}
			else if (phase == 2 && sDrawPhaseCalls[2] >= sWarmupLoadedTicks) TransitionTo(3, Stopwatch.GetTimestamp());
			else if (phase == 3 && sDrawPhaseCalls[3] >= sMeasureLoadedTicks)
			{
				Log("loaded phase done draws=" + sDrawPhaseCalls[3] + " ticks=" + sLoadedUpdateMs.Count);
				TryCapturePoleShot();
				Finish("ok");
			}
		}

		private static void TryCapturePoleShot()
		{
			if (string.IsNullOrEmpty(sPoleShotPath) || sPoleShotDone) return;
			sPoleShotDone = true;
			try
			{
				Assembly lawn = typeof(ModDebugApi).Assembly;
				object pb = lawn.GetType("Sexy.Graphics", true).GetField("gPrimitiveBatch", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
				GraphicsDevice device = (GraphicsDevice)pb.GetType().GetField("device", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(pb);
				int w = device.PresentationParameters.BackBufferWidth, h = device.PresentationParameters.BackBufferHeight;
				Color[] data = new Color[w * h];
				device.GetBackBufferData<Color>(data);
				using (Texture2D tex = new Texture2D(device, w, h, false, SurfaceFormat.Color))
				using (System.IO.FileStream fs = System.IO.File.Create(sPoleShotPath))
				{
					tex.SetData<Color>(data);
					tex.SaveAsPng(fs, w, h);
				}
				Log("pole screenshot saved " + w + "x" + h + " " + sPoleShotPath);
			}
			catch (Exception ex) { Log("pole screenshot failed: " + ex); }
		}

		private static void WeatherAudioObserve()
		{
			if (string.IsNullOrEmpty(sWeatherStyle) || sWeatherBoard == null || sFinished) return;
			try
			{
				BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
				object app = sBoardType.GetField("mApp", flags).GetValue(sWeatherBoard);
				object sound = app != null ? app.GetType().GetField("mSoundSystem", flags).GetValue(app) : null;
				if (sound == null) return;
				Type foleyType = typeof(ModDebugApi).Assembly.GetType("Sexy.TodLib.FoleyType", true);
				object rain = Enum.Parse(foleyType, "FOLEY_RAIN", false);
				MethodInfo isPlaying = sound.GetType().GetMethod("IsFoleyPlaying", flags, null, new[] { foleyType }, null);
				int playing = isPlaying != null && (bool)isPlaying.Invoke(sound, new[] { rain }) ? 1 : 0;
				if (playing != sLastWeatherAudio) { sLastWeatherAudio = playing; Log("weather-audio FOLEY_RAIN.playing=" + playing + " tick=" + sTicks + " phase=" + sPhase); }
			}
			catch (Exception ex) { Log("weather-audio observe failed: " + ex.Message); sLastWeatherAudio = -2; }
		}

		private static void PlantFlashProbe()
		{
			if (string.IsNullOrEmpty(sPlantFlashMode) || sFinished || sPolePlants.Count == 0 || sTicks % 10 != 0) return;
			try
			{
				bool show = !string.Equals(sPlantFlashMode, "off", StringComparison.OrdinalIgnoreCase);
				int dealt = ModPlantDamageApi.Damage(sPolePlants[0], 1, ModPlantDamageKind.Projectile, null, 0U, show);
				if (sPlantFlashLogged != dealt)
				{
					sPlantFlashLogged = dealt;
					object plant = sPolePlants[0];
					BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
					Log("plant-flash mode=" + sPlantFlashMode + " dealt=" + dealt + " hp=" + plant.GetType().GetField("mPlantHealth", flags).GetValue(plant) + " flash=" + plant.GetType().GetField("mEatenFlashCountdown", flags).GetValue(plant));
				}
			}
			catch (Exception ex) { Log("plant-flash failed: " + ex.Message); }
		}

		private static void SprayFxProbe()
		{
			if (string.IsNullOrEmpty(sSprayFxMode) || sFinished || sPoleTracked.Count == 0 || sBoard == null || sTicks % 55 != 0) return;
			try
			{
				Type content = null;
				foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies()) { content = loaded.GetType("MagicEdition.Gameplay.MagicPoleVaultZombieContent", false); if (content != null) break; }
				if (content == null) return;
				MethodInfo play = content.GetMethod("PlaySprayFx", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
				if (play == null) return;
				play.Invoke(null, new[] { sBoard, sPoleTracked[0] });
				if (sSprayFxCount++ < 2) Log("spray-fx invoked mode=" + sSprayFxMode + " tick=" + sTicks);
			}
			catch (Exception ex) { Log("spray-fx failed: " + ex.Message); }
		}

		private static void OnUpdatePostfix(ModUpdateGameObjectsArgs args)
		{
			if (!sEnabled || sFinished) return;
			WeatherAudioObserve();
			PlantFlashProbe();
			SprayFxProbe();
			int phase = sPhase;
			if (phase == 1 || phase == 3)
			{
				long now = Stopwatch.GetTimestamp();
				double ms = (now - sTickStart) * 1000.0 / Stopwatch.Frequency;
				long alloc = GC.GetAllocatedBytesForCurrentThread() - sTickAllocStart;
				if (phase == 1)
				{
					sZeroUpdateMs.Add(ms);
					sZeroAlloc.Add(alloc);
				}
				else
				{
					sLoadedUpdateMs.Add(ms);
					sLoadedAlloc.Add(alloc);
				}
			}
			// 一次 UpdateGameObjects 对应一次原版逻辑 tick；即使一帧 catch-up 多次也会分别调用 Prefix/Postfix。
			if (phase >= 0 && phase <= 3) sTicks++;
			BloodMistObserve(args != null ? args.Instance : null);
			PoleObserve(args != null ? args.Instance : null);
			LobberObserve(args != null ? args.Instance : null);
		}

		private static void OnWatchdog(object state)
		{
			if (!sEnabled || sFinished) return;
			try
			{
				if (sClock.Elapsed.TotalSeconds >= sTimeoutSeconds)
				{
					sError = "watchdog timeout after " + sTimeoutSeconds + "s";
					Finish("timeout");
				}
			}
			catch { }
		}

		private static void Finish(string status)
		{
			lock (sGate)
			{
				if (sFinished) return;
				sFinished = true;
				try
				{
					List<string> csv = new List<string>();
					csv.Add("phase,tick,update_ms,alloc_bytes");
					for (int i = 0; i < sZeroUpdateMs.Count; i++) csv.Add("zero," + i + "," + sZeroUpdateMs[i].ToString("F4", Inv) + "," + (long)sZeroAlloc[i]);
					for (int i = 0; i < sLoadedUpdateMs.Count; i++) csv.Add("loaded," + i + "," + sLoadedUpdateMs[i].ToString("F4", Inv) + "," + (long)sLoadedAlloc[i]);
					string csvPath = Path.ChangeExtension(sOutPath, ".ticks.csv");
					File.WriteAllLines(csvPath, csv, new UTF8Encoding(false));
					StringBuilder sb = new StringBuilder();
					sb.AppendLine("{");
					sb.AppendLine("  \"status\": \"" + status + "\",");
					sb.AppendLine("  \"error\": \"" + Escape(sError) + "\",");
					sb.AppendLine("  \"timestamp\": \"" + DateTimeOffset.Now.ToString("o", Inv) + "\",");
					sb.AppendLine("  \"processId\": " + Environment.ProcessId + ",");
					sb.AppendLine("  \"runtime\": \"" + Environment.Version + "\",");
					sb.AppendLine("  \"targetCount\": " + sTargetCount + ",");
					sb.AppendLine("  \"activeRows\": " + (sBoard != null ? ActiveRows(sBoard) : 0) + ",");
					sb.AppendLine("  \"zombiesBeforeSpawn\": " + sZombiesAtStart + ",");
					sb.AppendLine("  \"zombiesAfterSpawn\": " + sZombiesAfterSpawn + ",");
					sb.AppendLine("  \"spawnFailures\": " + sSpawnFailures + ",");
					sb.AppendLine("  \"spawnMs\": " + sSpawnMs.ToString("F4", Inv) + ",");
					sb.AppendLine("  \"spawnAllocKB\": " + sSpawnAllocKB.ToString("F3", Inv) + ",");
					sb.AppendLine("  \"wallSeconds\": " + sClock.Elapsed.TotalSeconds.ToString("F4", Inv) + ",");
					sb.AppendLine("  \"zeroUpdateMs\": " + JsonStats(sZeroUpdateMs) + ",");
					sb.AppendLine("  \"loadedUpdateMs\": " + JsonStats(sLoadedUpdateMs) + ",");
					sb.AppendLine("  \"zeroAllocBytes\": " + JsonStats(sZeroAlloc) + ",");
					sb.AppendLine("  \"loadedAllocBytes\": " + JsonStats(sLoadedAlloc) + ",");
					sb.AppendLine("  \"zeroFrameGapMs\": " + JsonStats(sZeroFrameGaps) + ",");
					sb.AppendLine("  \"loadedFrameGapMs\": " + JsonStats(sLoadedFrameGaps) + ",");
					sb.AppendLine("  \"zeroDrawMs\": " + JsonStats(sZeroDrawMs) + ",");
					sb.AppendLine("  \"loadedDrawMs\": " + JsonStats(sLoadedDrawMs) + ",");
					sb.AppendLine("  \"drawCalls\": " + sDrawCalls + ",");
					sb.AppendLine("  \"drawPhaseCalls\": [" + sDrawPhaseCalls[0] + "," + sDrawPhaseCalls[1] + "," + sDrawPhaseCalls[2] + "," + sDrawPhaseCalls[3] + "],");
					sb.AppendLine("  \"events\": [" + string.Join(",", sEvents.ConvertAll(x => "\"" + Escape(x) + "\"")) + "]");
					sb.AppendLine("}");
					File.WriteAllText(sOutPath, sb.ToString(), new UTF8Encoding(false));
				}
				catch (Exception ex)
				{
					try { File.WriteAllText(sOutPath + ".failed.txt", ex.ToString()); } catch { }
				}
			}
			try { sWatchdog?.Dispose(); } catch { }
			Thread.Sleep(100);
			Environment.Exit(status == "ok" ? 0 : 3);
		}

		private static string Escape(string s)
		{
			if (s == null) return string.Empty;
			return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
		}

		private static string JsonStats(List<double> values)
		{
			if (values == null || values.Count == 0) return "{\"count\":0}";
			double[] a = values.ToArray();
			Array.Sort(a);
			double sum = 0; for (int i = 0; i < a.Length; i++) sum += a[i];
			int p95 = Math.Min(a.Length - 1, (int)Math.Ceiling(a.Length * 0.95) - 1);
			return string.Format(Inv, "{{\"count\":{0},\"min\":{1:F4},\"median\":{2:F4},\"mean\":{3:F4},\"p95\":{4:F4},\"max\":{5:F4}}}",
				a.Length, a[0], a[a.Length / 2], sum / a.Length, a[p95], a[a.Length - 1]);
		}
	}

	[HarmonyLib.HarmonyPatch]
	public static class RealDrawTimingPatch
	{
		private static MethodBase TargetMethod()
		{
			Assembly lawn = typeof(ModDebugApi).Assembly;
			// 虚拟分派实际进入 LawnApp 的 override；SexyAppBase 基类实现不会被调用，必须补在 LawnApp 上。
			Type lawnApp = lawn.GetType("Lawn.LawnApp", true);
			return lawnApp.GetMethod("DrawGame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		}

		private static void Prefix() { ZombieStressProbe.OnDrawPrefix(); }
		private static void Postfix() { ZombieStressProbe.OnDrawPostfix(); }
	}

}
