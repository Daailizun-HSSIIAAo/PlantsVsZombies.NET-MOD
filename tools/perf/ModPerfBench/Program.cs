using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Lawn.Modding;
using MagicEdition.Gameplay;
using MagicEdition.Spells;

namespace ModPerfBench
{
	/// <summary>
	/// 非渲染热路径性能基准：直接加载真实 LAWN/Magic 程序集与完整魔法内容，使用真实状态定义、
	/// 法术绑定、资源再生和事件总线。每轮记录独立耗时与线程分配量；原始数据写入 CSV。
	/// 这是可重复的离线实测工具，不参与游戏运行，也不修改游戏存档（Magic 档案重定向到临时目录）。
	/// </summary>
	internal static class Program
	{
		private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
		private static long sChecksum;
		private static StreamWriter sCsv;
		private static string sLabel;
		private const int WarmupRounds = 12;
		private const int MeasuredRounds = 41;

		// 强类型委托避免反射 Invoke 的装箱/参数数组开销混入被测方法。
		// Lawn.Zombie/Plant/Board 是程序集内部类型；用表达式树生成强类型包装，避免 MethodInfo.Invoke 的数组/装箱开销。
		private delegate ModLevelFlowContext RaiseZombieFn(object board, object zombie, ModLevelEventKind kind);
		private delegate object AddPlantFn(object board, int hp, int row, int col, float x, float y, int saveId);
		private static RaiseZombieFn sRaiseZombie;
		private static Func<object, int> sBeforeZombieUpdate;
		private static Func<object, int> sBeforePlantUpdate;
		private static Func<object, float> sMovementMultiplier;
		private static AddPlantFn sAddPlant;
		private static Action<object> sSyncDeclarativeAutoCasts;
		private static Action<ModUpdateGameObjectsArgs> sRunUpdateGameObjectsPostfix;

		private static void Main(string[] args)
		{
			string outPath = null;
			sLabel = "current";
			for (int i = 0; i < args.Length - 1; i++)
			{
				if (args[i] == "--out") outPath = args[i + 1];
				else if (args[i] == "--label") sLabel = args[i + 1];
			}
			if (string.IsNullOrEmpty(outPath)) outPath = Path.Combine(AppContext.BaseDirectory, "mod_perf_samples.csv");
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
			File.WriteAllText(outPath, "label,suite,scenario,unit,round,ops_per_round,units_per_op,elapsed_ns,ns_per_unit,bytes_per_unit,checksum" + Environment.NewLine);
			sCsv = new StreamWriter(outPath, true, new UTF8Encoding(false)) { AutoFlush = true };
			try
			{
				InitializeRuntime();
				WriteMetadata(outPath + ".meta.txt");
				RunHostMicro();
				RunMagicAndIntegration();
				Console.WriteLine("[bench] done checksum=" + sChecksum.ToString(Inv));
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine("[bench] FATAL " + ex);
				Environment.ExitCode = 2;
			}
			finally { sCsv.Dispose(); }
		}

		private static void InitializeRuntime()
		{
			Console.WriteLine("[bench] runtime=" + Environment.Version + " process=" + Environment.ProcessId);
			MethodInfo initTypes = typeof(MagicSelfTest).GetMethod("InitTypes", AnyStatic) ?? throw new MissingMethodException("MagicSelfTest.InitTypes");
			initTypes.Invoke(null, null);
			MagicProfileStore.UsePathForTests(Path.Combine(Path.GetTempPath(), "modperf_profile_" + Environment.ProcessId + ".json"));
			MagicContent.Initialize(AppContext.BaseDirectory);
			if (MagicContent.LoadReport == null) throw new InvalidOperationException("Magic content report missing");
			Console.WriteLine("[bench] content: resources=" + MagicContent.LoadReport.Resources + " statuses=" + MagicContent.LoadReport.Statuses + " reactions=" + MagicContent.LoadReport.Reactions + " spells=" + MagicContent.LoadReport.Spells + " errors=" + MagicContent.LoadReport.Errors.Count);
			// 基准测量的是实际安装内容；若输出目录未携带完整 spells.json 则拒绝给出失真的数据。
			if (MagicContent.LoadReport.Spells < 15) throw new InvalidOperationException("完整 magic spells.json 未放入基准输出目录，spells=" + MagicContent.LoadReport.Spells);

			Type status = typeof(ModStatusRegistry);
			Assembly lawn = status.Assembly;
			Type zombieType = lawn.GetType("Lawn.Zombie", true);
			Type plantType = lawn.GetType("Lawn.Plant", true);
			Type boardType = lawn.GetType("Lawn.Board", true);
			sBeforeZombieUpdate = ExprFunc<int>(status.GetMethod("BeforeZombieUpdate", AnyStatic), zombieType);
			sBeforePlantUpdate = ExprFunc<int>(status.GetMethod("BeforePlantUpdate", AnyStatic), plantType);
			sMovementMultiplier = ExprFunc<float>(status.GetMethod("GetZombieMovementSpeedMultiplier", AnyStatic), zombieType);
			sRaiseZombie = ExprRaiseZombie(typeof(ModLevelEventApi).GetMethod("RaiseZombie", AnyStatic), boardType, zombieType);
			Type gameplay = typeof(MagicGameplay);
			sSyncDeclarativeAutoCasts = Bind<Action<object>>(gameplay, "SyncDeclarativeAutoCasts");
			Type mst = typeof(MagicSelfTest);
			sAddPlant = Bind<AddPlantFn>(mst, "AddPlant");
			MethodInfo runGoPostfix = typeof(ModHooks).GetMethod("RunUpdateGameObjectsPostfix", AnyStatic);
			ParameterExpression goArg = Expression.Parameter(typeof(ModUpdateGameObjectsArgs), "args");
			sRunUpdateGameObjectsPostfix = Expression.Lambda<Action<ModUpdateGameObjectsArgs>>(Expression.Call(runGoPostfix, goArg), goArg).Compile();
		}

		private static Func<object, T> ExprFunc<T>(MethodInfo method, Type argumentType)
		{
			ParameterExpression p = System.Linq.Expressions.Expression.Parameter(typeof(object), "arg");
			Expression call = System.Linq.Expressions.Expression.Call(method, System.Linq.Expressions.Expression.Convert(p, argumentType));
			return System.Linq.Expressions.Expression.Lambda<Func<object, T>>(call, p).Compile();
		}

		private static RaiseZombieFn ExprRaiseZombie(MethodInfo method, Type boardType, Type zombieType)
		{
			ParameterExpression b = System.Linq.Expressions.Expression.Parameter(typeof(object), "board");
			ParameterExpression z = System.Linq.Expressions.Expression.Parameter(typeof(object), "zombie");
			ParameterExpression k = System.Linq.Expressions.Expression.Parameter(typeof(ModLevelEventKind), "kind");
			Expression call = System.Linq.Expressions.Expression.Call(method,
				System.Linq.Expressions.Expression.Convert(b, boardType), System.Linq.Expressions.Expression.Convert(z, zombieType), k);
			return System.Linq.Expressions.Expression.Lambda<RaiseZombieFn>(call, b, z, k).Compile();
		}

		private static T Bind<T>(Type type, string method) where T : Delegate
		{
			MethodInfo mi = type.GetMethod(method, AnyStatic) ?? throw new MissingMethodException(type.FullName, method);
			Delegate d = Delegate.CreateDelegate(typeof(T), mi);
			return (T)d;
		}

		private static void WriteMetadata(string path)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("timestamp=" + DateTimeOffset.Now.ToString("o", Inv));
			sb.AppendLine("label=" + sLabel);
			sb.AppendLine("runtime=" + Environment.Version);
			sb.AppendLine("os=" + Environment.OSVersion.VersionString);
			sb.AppendLine("process_arch=" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
			sb.AppendLine("processor_count=" + Environment.ProcessorCount);
			sb.AppendLine("gc_server=" + System.Runtime.GCSettings.IsServerGC);
			string runtimeConfig = Path.Combine(AppContext.BaseDirectory, "ModPerfBench.runtimeconfig.json");
			sb.AppendLine("tiered_compilation_off=" + (File.Exists(runtimeConfig) && File.ReadAllText(runtimeConfig).Contains("\"System.Runtime.TieredCompilation\": false")));
			foreach (string dir in new[] { AppContext.BaseDirectory })
				foreach (string name in new[] { "LAWN.dll", "MagicLib.dll", "MagicEdition.dll", "spells.json" })
				{
					string file = Path.Combine(dir, name);
					if (!File.Exists(file)) { sb.AppendLine("file " + name + "=missing"); continue; }
					sb.AppendLine("file " + name + " size=" + new FileInfo(file).Length + " sha256=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
				}
			if (File.Exists("/proc/cpuinfo"))
			{
				try
				{
					foreach (string line in File.ReadLines("/proc/cpuinfo"))
						if (line.StartsWith("model name", StringComparison.Ordinal)) { sb.AppendLine("cpu=" + line.Split(':', 2)[1].Trim()); break; }
				}
				catch { }
			}
			File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
		}

		/// <summary>进程单线程测量：先预热，再每轮独立计时并读取本线程分配字节数，原始样本直接落入 CSV。</summary>
		private static void Measure(string suite, string scenario, string unit, int opsPerRound, int unitsPerOp, Action<int> body)
		{
			if (opsPerRound <= 0 || unitsPerOp <= 0) throw new ArgumentOutOfRangeException();
			long totalUnits = (long)opsPerRound * unitsPerOp;
			// 清空上一场景的垃圾，避免回收成本偏置到本场景首轮。预热轮不采样。
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();
			for (int i = 0; i < WarmupRounds; i++)
				for (int k = 0; k < opsPerRound; k++) body(k);
			double[] ns = new double[MeasuredRounds];
			long[] alloc = new long[MeasuredRounds];
			long freq = Stopwatch.Frequency;
			for (int r = 0; r < MeasuredRounds; r++)
			{
				long a0 = GC.GetAllocatedBytesForCurrentThread();
				long t0 = Stopwatch.GetTimestamp();
				for (int k = 0; k < opsPerRound; k++) body(k);
				long t1 = Stopwatch.GetTimestamp();
				long a1 = GC.GetAllocatedBytesForCurrentThread();
				ns[r] = (t1 - t0) * 1e9 / freq / totalUnits;
				alloc[r] = (a1 - a0) / totalUnits;
				sCsv.WriteLine(string.Join(",", new[] {
					sLabel, suite, scenario, unit, r.ToString(Inv), opsPerRound.ToString(Inv), unitsPerOp.ToString(Inv),
					((t1 - t0) * 1e9 / freq).ToString("F1", Inv), ns[r].ToString("F4", Inv), alloc[r].ToString(Inv), sChecksum.ToString(Inv)
				}));
			}
			double[] sortedNs = (double[])ns.Clone(); Array.Sort(sortedNs);
			long[] sortedAlloc = (long[])alloc.Clone(); Array.Sort(sortedAlloc);
			double mean = ns.Average();
			double median = sortedNs[MeasuredRounds / 2];
			double p95 = sortedNs[(int)Math.Ceiling(MeasuredRounds * 0.95) - 1];
			double p05 = sortedNs[(int)Math.Floor(MeasuredRounds * 0.05)];
			string line = string.Format(Inv, "[bench] {0}/{1} unit={2} median={3:F2}ns mean={4:F2} p05={5:F2} p95={6:F2} alloc(med)={7}B checksum={8}",
				suite, scenario, unit, median, mean, p05, p95, sortedAlloc[MeasuredRounds / 2], sChecksum);
			Console.WriteLine(line);
		}

		// ================= 宿主状态注册表微基准 =================
		private static List<object> MakeZombies(int count, int hp = 1000000000)
		{
			object board = MagicSelfTest.NewBoard(100);
			var list = new List<object>(count);
			for (int i = 0; i < count; i++)
				list.Add(MagicSelfTest.AddZombie(board, hp, i % 5, 420 + (i % 8) * 45, 110 + (i % 5) * 60, i + 1));
			return list;
		}

		private static List<object> MakePlants(int count)
		{
			object board = MagicSelfTest.NewBoard(100);
			var list = new List<object>(count);
			for (int i = 0; i < count; i++)
			{
				object p = sAddPlant(board, 1200, i % 5, i % 7, 120 + (i % 7) * 80, 130 + (i % 5) * 60, i + 1);
				list.Add(p);
			}
			return list;
		}

		private static void Require(bool ok, string what) { if (!ok) throw new InvalidOperationException("setup failed: " + what); }

		private static void RunHostMicro()
		{
			// --- 无状态时每只僵尸的状态钩子快速路径 ---
			List<object> empty = MakeZombies(100);
			Measure("host-status", "tick_empty_100z", "zombie-tick", 16, 100, _ =>
			{
				for (int i = 0; i < empty.Count; i++) sChecksum += sBeforeZombieUpdate(empty[i]);
			});

			// --- 仅速度状态（真实魔法状态 frostbite）---
			List<object> speed = MakeZombies(100);
			for (int i = 0; i < speed.Count; i++) Require(ModStatusRegistry.ApplyStatus(speed[i], "magic_edition:frostbite", 100000000, 1), "apply frostbite");
			Measure("host-status", "tick_frostbite_100z", "zombie-tick", 8, 100, _ =>
			{
				for (int i = 0; i < speed.Count; i++) sChecksum += sBeforeZombieUpdate(speed[i]);
			});
			Measure("host-status", "movement_frostbite_100z", "zombie-call", 8, 100, _ =>
			{
				for (int i = 0; i < speed.Count; i++) sChecksum += (long)(sMovementMultiplier(speed[i]) * 1000f);
			});

			// --- 周期伤害 + 速度：burn + poisoned（真实状态定义，触发真实伤害事件管线）---
			List<object> dots = MakeZombies(100);
			for (int i = 0; i < dots.Count; i++)
			{
				Require(ModStatusRegistry.ApplyStatus(dots[i], "magic_edition:burn", 100000000, 1), "apply burn");
				Require(ModStatusRegistry.ApplyStatus(dots[i], "magic_edition:poisoned", 100000000, 1), "apply poisoned");
			}
			Measure("host-status", "tick_burn_poison_100z", "zombie-tick", 4, 100, _ =>
			{
				for (int i = 0; i < dots.Count; i++) sChecksum += sBeforeZombieUpdate(dots[i]);
			});
			Measure("host-status", "queries_burn_poison_100z", "query", 4, 300, _ =>
			{
				for (int i = 0; i < dots.Count; i++)
				{
					if (ModStatusRegistry.HasStatus(dots[i], "magic_edition:burn")) sChecksum++;
					if (ModStatusRegistry.HasStatus(dots[i], "magic_edition:frostbite")) sChecksum += 100;
					sChecksum += ModStatusRegistry.GetStatusStacks(dots[i], "magic_edition:poisoned");
				}
			});
			Measure("host-status", "apply_refresh_100z", "apply", 4, 100, _ =>
			{
				for (int i = 0; i < dots.Count; i++) if (ModStatusRegistry.ApplyStatus(dots[i], "magic_edition:poisoned", 100000000, 1)) sChecksum++;
			});

			// --- 植物：内置减速 + 真实 ward 治疗/减伤 ---
			List<object> plants = MakePlants(50);
			for (int i = 0; i < plants.Count; i++)
			{
				Require(ModStatusRegistry.ApplyPlantChill(plants[i], 100000000, 0.5f), "apply plant chill");
				Require(ModStatusRegistry.ApplyStatus(plants[i], "magic_edition:ward", 100000000, 1), "apply ward plant");
			}
			Measure("host-status", "tick_plant_chill_ward_50p", "plant-tick", 8, 50, _ =>
			{
				for (int i = 0; i < plants.Count; i++) sChecksum += sBeforePlantUpdate(plants[i]);
			});

			// --- 局内事件总线。此段在 MagicFlagZombieContent.Initialize 之前，故无全局订阅。---
			object rawBoard = MagicSelfTest.NewBoard(100);
			object ez = MagicSelfTest.AddZombie(rawBoard, 1000, 2, 500, 170, 1);
			Measure("host-event", "zombie_updated_unobserved", "event", 4096, 1, _ =>
			{
				ModLevelFlowContext c = sRaiseZombie(rawBoard, ez, ModLevelEventKind.ZombieUpdated);
				if (c != null) sChecksum += c.Frame;
			});
			using (ModContext.Activate(new ModOwner("perf_probe", "Perf Probe", typeof(Program).Assembly)))
			{
				int regularCalls = 0;
				IDisposable regular = ModLevelEventApi.On(ModLevelEventKind.ZombieUpdated, ctx => { regularCalls++; }, 0);
				Measure("host-event", "zombie_updated_regular_one", "event", 2048, 1, _ =>
				{
					ModLevelFlowContext c = sRaiseZombie(rawBoard, ez, ModLevelEventKind.ZombieUpdated);
					if (c != null) sChecksum += c.Frame;
				});
				regular.Dispose();
				sChecksum += regularCalls;

				int typedCalls = 0;
				EventHandler<ModZombieEventArgs> typedHandler = (sender, e) => { typedCalls++; };
				ModLevelEventApi.ZombieUpdated += typedHandler;
				Measure("host-event", "zombie_updated_typed_one", "event", 2048, 1, _ =>
				{
					ModLevelFlowContext c = sRaiseZombie(rawBoard, ez, ModLevelEventKind.ZombieUpdated);
					if (c != null) sChecksum += c.Frame;
				});
				ModLevelEventApi.ZombieUpdated -= typedHandler;
				sChecksum += typedCalls;

				// --- 手动 Hook 派发（部署时每 tick 2 个 UpdateGameObjects Postfix；含异常回滚快照成本）---
				ModUpdateGameObjectsArgs hookArgs = new ModUpdateGameObjectsArgs { HookName = ModHookNames.UpdateGameObjects, Instance = rawBoard, Level = 7 };
				int hookCalls = 0;
				IDisposable hook1 = ModHooks.AddPostfix<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects, a => { hookCalls++; sChecksum += a.Level; });
				IDisposable hook2 = ModHooks.AddPostfix<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects, a => { hookCalls++; sChecksum += a.Level; });
				Require(ModHooks.GetHandlerCount(ModHookNames.UpdateGameObjects, false) == 2, "two UpdateGameObjects postfix registered");
				Measure("host-hooks", "update_gameobjects_postfix_2", "dispatch(2 handlers)", 2048, 1, _ =>
				{
					sRunUpdateGameObjectsPostfix(hookArgs);
				});
				Require(hookCalls > 0, "hook probes invoked");
				VerifyHookRollback(rawBoard);
			}
		}

		// 验证替代反射快照后的栈式回滚覆盖所有内置参数类型：抛异常处理器之前对字段的修改不得泄漏给下一处理器。
		private static void VerifyHookRollback(object rawBoard)
		{
			ModUpdateGameObjectsArgs up = new ModUpdateGameObjectsArgs { HookName = "h", Instance = rawBoard, Level = 9 };
			using (ModHooks.AddPostfix<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects, a => { a.Level = 99; a.Canceled = true; a.Instance = null; a.HookName = "bad"; throw new InvalidOperationException("probe rollback up"); }))
				sRunUpdateGameObjectsPostfix(up);
			Require(up.Level == 9 && !up.Canceled && ReferenceEquals(up.Instance, rawBoard) && up.HookName == "h", "UpdateGameObjects rollback");

			ModTakeDamageArgs td = new ModTakeDamageArgs { HookName = "t", Zombie = rawBoard, ZombieType = 5, Damage = 10, DamageFlags = 0x12 };
			using (ModHooks.AddPrefix<ModTakeDamageArgs>(ModHookNames.ZombieTakeDamage, a => { a.Damage = -1; a.ZombieType = 99; a.DamageFlags = 0; a.Zombie = null; a.Canceled = true; throw new InvalidOperationException("probe rollback td"); }))
				RunTakeDamagePrefixProbe(td);
			Require(td.Damage == 10 && td.ZombieType == 5 && td.DamageFlags == 0x12 && ReferenceEquals(td.Zombie, rawBoard) && !td.Canceled, "TakeDamage rollback");

			ModAddPlantArgs ap = new ModAddPlantArgs { HookName = "p", Instance = rawBoard, GridX = 1, GridY = 2, SeedType = 3, ImitaterType = 4, Plant = rawBoard };
			using (ModHooks.AddPostfix<ModAddPlantArgs>(ModHookNames.AddPlant, a => { a.GridX = 99; a.GridY = 99; a.SeedType = 99; a.ImitaterType = 99; a.Plant = null; throw new InvalidOperationException("probe rollback ap"); }))
				RunAddPlantPostfixProbe(ap);
			Require(ap.GridX == 1 && ap.GridY == 2 && ap.SeedType == 3 && ap.ImitaterType == 4 && ReferenceEquals(ap.Plant, rawBoard), "AddPlant rollback");

			ModAddCoinArgs ac = new ModAddCoinArgs { HookName = "c", Instance = rawBoard, X = 11, Y = 12, CoinType = 13, CoinMotion = 14, Coin = rawBoard };
			using (ModHooks.AddPostfix<ModAddCoinArgs>(ModHookNames.AddCoin, a => { a.X = 99; a.Y = 98; a.CoinType = 97; a.CoinMotion = 96; a.Coin = null; throw new InvalidOperationException("probe rollback ac"); }))
				RunAddCoinPostfixProbe(ac);
			Require(ac.X == 11 && ac.Y == 12 && ac.CoinType == 13 && ac.CoinMotion == 14 && ReferenceEquals(ac.Coin, rawBoard), "AddCoin rollback");

			ModAddProjectileArgs aj = new ModAddProjectileArgs { HookName = "j", Instance = rawBoard, X = 21, Y = 22, RenderOrder = 23, Row = 24, ProjectileType = 25, Projectile = rawBoard };
			using (ModHooks.AddPostfix<ModAddProjectileArgs>(ModHookNames.AddProjectile, a => { a.X = 99; a.Y = 99; a.RenderOrder = 99; a.Row = 99; a.ProjectileType = 99; a.Projectile = null; throw new InvalidOperationException("probe rollback aj"); }))
				RunAddProjectilePostfixProbe(aj);
			Require(aj.X == 21 && aj.Y == 22 && aj.RenderOrder == 23 && aj.Row == 24 && aj.ProjectileType == 25 && ReferenceEquals(aj.Projectile, rawBoard), "AddProjectile rollback");
			Console.WriteLine("[bench] hook rollback probe: 5/5 argument types restored");
		}

		private static void RunTakeDamagePrefixProbe(ModTakeDamageArgs a) { typeof(ModHooks).GetMethod("RunTakeDamagePrefix", AnyStatic)?.Invoke(null, new object[] { a }); }
		private static void RunAddPlantPostfixProbe(ModAddPlantArgs a) { typeof(ModHooks).GetMethod("RunAddPlantPostfix", AnyStatic)?.Invoke(null, new object[] { a }); }
		private static void RunAddCoinPostfixProbe(ModAddCoinArgs a) { typeof(ModHooks).GetMethod("RunAddCoinPostfix", AnyStatic)?.Invoke(null, new object[] { a }); }
		private static void RunAddProjectilePostfixProbe(ModAddProjectileArgs a) { typeof(ModHooks).GetMethod("RunAddProjectilePostfix", AnyStatic)?.Invoke(null, new object[] { a }); }

		// ================= 魔法内容 + 集成压测 =================
		private static SpellDefinition sNoopDef;
		private static SpellAimPoint NoopAimFactory(SpellBindingContext ctx)
		{
			return new SpellAimPoint { Valid = true, Row = ctx.Bound.Row, Col = ctx.Bound.Col, X = ctx.Bound.X, Y = ctx.Bound.Y };
		}
		private static SpellBindingOptions NewIntervalOptions(bool withAimFactory)
		{
			return new SpellBindingOptions { AimFactory = withAimFactory ? (Func<SpellBindingContext, SpellAimPoint>)NoopAimFactory : null };
		}

		private static void RunMagicAndIntegration()
		{
			// 完整注册实际内容，使 MagicFlag 订阅、资源、法术目录与真实游戏一致。
			using (ModContext.Activate(new ModOwner(MagicContent.Owner, "Magic Edition Perf Probe", typeof(MagicContent).Assembly)))
			{
				MagicSchools.RegisterAll();
				MagicNormalZombieContent.Initialize();
				MagicRoadblockZombieContent.Initialize();
				MagicFlagZombieContent.Initialize();
				MagicBucketZombieContent.Initialize();
				MagicFactionEnergy.Initialize();
			}
			Console.WriteLine("[bench] magic content initialized: statuses registered=" + ModStatusRegistry.GetStatusDefinitions().Length + " spells=" + MagicSpellCatalog.All().Length);

			// --- MagicFlag 实际订阅状态下的 ZombieUpdated 派发（驱使之类未启动时每只僵尸仍会经过桥接）---
			object eb = MagicSelfTest.NewBoard(100);
			object ez = MagicSelfTest.AddZombie(eb, 1000, 2, 500, 170, 1);
			Measure("host-event", "zombie_updated_flag_subscribed", "event", 1024, 1, _ =>
			{
				ModLevelFlowContext c = sRaiseZombie(eb, ez, ModLevelEventKind.ZombieUpdated);
				if (c != null) sChecksum += c.Frame;
			});

			// --- 纯法术系统空载推进（真实 SpellSystem.Tick：含自动施法/策略/锁内快照）---
			object idleBoard = MagicSelfTest.NewBoard(100);
			SpellSystem.Tick(idleBoard, 0);
			int idleClock = 0;
			Measure("host-magic", "spell_system_tick_idle", "tick", 2048, 1, _ => sChecksum += SpellSystem.Tick(idleBoard, ++idleClock));

			// --- 资源每 tick 再生（真实 mana 定义：每5tick+1，封顶100）---
			object resBoard = MagicSelfTest.NewBoard(100);
			ResourceRegistry.Tick(resBoard, 0);
			int resClock = 0;
			Measure("host-magic", "resource_registry_tick_mana", "tick", 2048, 1, _ => sChecksum += ResourceRegistry.Tick(resBoard, ++resClock));
			sChecksum += ResourceRegistry.Get(resBoard, "magic_edition:mana");

			// --- 300 个对象的真实间隔绑定；全部未到期。验证每 tick 对全表的扫描/快照开销。---
			sNoopDef = new SpellDefinition
			{
				Id = "perf:noop_pulse", OwnerId = "magic_edition", StartsUnlocked = true,
				Targeting = SpellTargetingMode.None, Activation = SpellActivationMode.Passive,
				Lifecycle = new SpellLifecycle { Mode = SpellLifecycleMode.Instant },
				Effect = new ActionEffect(ctx => { })
			};
			MagicSpellCatalog.Register(sNoopDef);
			int tickNow = 0;
			object bindingBoard = MagicSelfTest.NewBoard(100);
			var zombies = new List<object>();
			for (int i = 0; i < 100; i++) zombies.Add(MagicSelfTest.AddZombie(bindingBoard, 1000000, i % 5, 450 + (i % 8) * 35, 120 + (i % 5) * 60, i + 1));
			SpellSystem.Tick(bindingBoard, tickNow);
			SpellTarget[] targets = new SpellBoard(bindingBoard).GetZombies().ToArray();
			Require(targets.Length == 100, "binding targets=100 got " + targets.Length);
			for (int i = 0; i < 300; i++)
			{
				IDisposable h = SpellBindings.BindInterval(bindingBoard, targets[i % targets.Length], sNoopDef, 1000000, NewIntervalOptions(true));
				Require(h != null, "BindInterval #" + i);
			}
			Require(SpellBindings.GetAll(bindingBoard).Length == 300, "binding count=300");
			Measure("host-magic", "spell_bindings_tick_300_aimfactory_not_due", "binding-tick", 32, 300, _ =>
			{
				SpellSystem.Tick(bindingBoard, ++tickNow);
				SpellBindings.Tick(bindingBoard);
				sChecksum += tickNow;
			});
			// 未到期期间不应有任何施法。
			Require(SpellBindings.GetAll(bindingBoard).All(b => b.CastsDone == 0), "no binding should fire");

			// --- 对照：无 AimFactory 的旧/第三方绑定每 tick 仍须跟踪位置（优化不跳过该语义）。---
			object legacyBoard = MagicSelfTest.NewBoard(100);
			var legacyZombies = new List<object>();
			for (int i = 0; i < 100; i++) legacyZombies.Add(MagicSelfTest.AddZombie(legacyBoard, 1000000, i % 5, 450 + (i % 8) * 35, 120 + (i % 5) * 60, i + 1));
			int legacyNow = 0;
			SpellSystem.Tick(legacyBoard, legacyNow);
			SpellTarget[] legacyTargets = new SpellBoard(legacyBoard).GetZombies().ToArray();
			for (int i = 0; i < 300; i++)
			{
				IDisposable h = SpellBindings.BindInterval(legacyBoard, legacyTargets[i % legacyTargets.Length], sNoopDef, 1000000, NewIntervalOptions(false));
				Require(h != null, "legacy BindInterval #" + i);
			}
			Measure("host-magic", "spell_bindings_tick_300_legacy_no_aimfactory", "binding-tick", 32, 300, _ =>
			{
				SpellSystem.Tick(legacyBoard, ++legacyNow);
				SpellBindings.Tick(legacyBoard);
				sChecksum += legacyNow;
			});

			// --- 实际各子系统逐 tick 管线（空载棋盘）---
			object pipeIdle = MagicSelfTest.NewBoard(100);
			int pipeClock = 0;
			Measure("host-magic", "magic_pipeline_idle", "tick", 1024, 1, _ => sChecksum += RunBoardTick(pipeIdle, null, null, null, ref pipeClock));

			// --- 重负载整合：100 僵尸×3 真实状态 + 50 植物×2 状态 + 300 绑定 + MagicFlag 事件 + 全部逐tick管线 ---
			object heavy = MagicSelfTest.NewBoard(100);
			var hz = new List<object>(100);
			for (int i = 0; i < 100; i++)
			{
				object z = MagicSelfTest.AddZombie(heavy, 1000000000, i % 5, 420 + (i % 8) * 45, 110 + (i % 5) * 60, i + 1);
				Require(ModStatusRegistry.ApplyStatus(z, "magic_edition:burn", 100000000, 1), "heavy burn");
				Require(ModStatusRegistry.ApplyStatus(z, "magic_edition:poisoned", 100000000, 1), "heavy poisoned");
				Require(ModStatusRegistry.ApplyStatus(z, "magic_edition:frostbite", 100000000, 1), "heavy frostbite");
				hz.Add(z);
			}
			var hp = new List<object>(50);
			for (int i = 0; i < 50; i++)
			{
				object p = sAddPlant(heavy, 1200, i % 5, i % 7, 120 + (i % 7) * 80, 130 + (i % 5) * 60, 1000 + i);
				Require(ModStatusRegistry.ApplyPlantChill(p, 100000000, 0.5f), "heavy chill");
				Require(ModStatusRegistry.ApplyStatus(p, "magic_edition:ward", 100000000, 1), "heavy ward");
				hp.Add(p);
			}
			SpellSystem.Tick(heavy, tickNow);
			SpellTarget[] heavyTargets = new SpellBoard(heavy).GetZombies().ToArray();
			for (int i = 0; i < 300; i++)
			{
				IDisposable h = SpellBindings.BindInterval(heavy, heavyTargets[i % heavyTargets.Length], sNoopDef, 1000000, NewIntervalOptions(true));
				Require(h != null, "heavy BindInterval #" + i);
			}
			int heavyClock = tickNow;
			// 预热会推进时钟，但绑定仍未到期（间隔 1,000,000）。DoT 伤害始终保持极低占比且永不死亡。
			Measure("integration", "combat_100z_50p_300bindings_magic", "board-tick", 3, 1, _ => sChecksum += RunBoardTick(heavy, hz, hp, heavy, ref heavyClock));
			Require(SpellBindings.GetAll(heavy).All(b => b.CastsDone == 0), "heavy no binding should fire");
			Require(new SpellBoard(heavy).GetZombies().All(t => t.Health > 0), "heavy zombies alive");
		}

		/// <summary>按 MagicGameplay.OnBoardStep 的真实顺序驱动全部非渲染子系统，并模拟 Board.UpdateGameObjects 的状态/事件入口。</summary>
		private static long RunBoardTick(object board, List<object> zombies, List<object> plants, object concrete, ref int clock)
		{
			long local = 0;
			ModUpdateGameObjectsArgs hookArgs = new ModUpdateGameObjectsArgs { HookName = ModHookNames.UpdateGameObjects, Instance = board, Level = 1 };
			if (plants != null)
				for (int i = 0; i < plants.Count; i++) local += sBeforePlantUpdate(plants[i]);
			if (zombies != null)
			{
				for (int i = 0; i < zombies.Count; i++)
				{
					local += sBeforeZombieUpdate(zombies[i]);
					if (concrete != null)
					{
						ModLevelFlowContext ctx = sRaiseZombie(concrete, zombies[i], ModLevelEventKind.ZombieUpdated);
						if (ctx != null) local += ctx.Frame;
					}
				}
			}
			int now = ++clock;
			local += ResourceRegistry.Tick(board, now);
			sSyncDeclarativeAutoCasts(board);
			local += SpellSystem.Tick(board, now);
			SpellBindings.Tick(board);
			SpellFusion.Tick(board);
			ZombieSpellRollModule.Tick(board);
			local += SpellSystem.FlushDeferred(board);
			sRunUpdateGameObjectsPostfix(hookArgs);
			return local;
		}
	}
}
