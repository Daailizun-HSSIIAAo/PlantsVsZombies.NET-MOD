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

namespace NativeStressBench
{
	/// <summary>
	/// 原版源码千僵尸压测：直接加载真实 LAWN.dll，构造 1000 只真实 Lawn.Zombie 夹具并调用未修改的原始目标搜索/碰撞/
	/// 状态邻近扫描/范围查询方法。构图只做反射字段填充；每个被测方法都以强类型委托直接调用，不计反射开销。
	/// </summary>
	internal static class Program
	{
		private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
		private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
		private const int WarmupRounds = 8;
		private const int MeasuredRounds = 31;
		private static StreamWriter sCsv;
		private static string sLabel;
		private static long sChecksum;
		private static Assembly sLawn;
		private static Type sBoard, sZombie, sPlant, sProjectile, sApp, sTRect, sGridItem, sModGridItem, sWeaponType, sModGridInteractionType;
		private static object sPlantWeaponPrimary;
		private static object sCombatTeamZombie, sCombatTeamPlant;
		private static object sZombieInteractionNone;
		private static Func<object, object> sFindCollisionTarget;
		private static Func<object, object> sFindZombieTarget;
		private static Func<object, object> sFindBlockingObstacle;
		private static Func<object, int, object, object> sPlantFindTargetZombie;
		private static Func<object, object> sTryHitStraight;
		private static Func<object, object> sTryHitLob;
		private static Func<object, object> sTryHitCharmedPlant;
		private static Func<object, object> sCheckIfPreyCaught;
		private static Func<object, object, object> sCollectEnemyGridItems;
		private static Func<object, object> sCollectZombies;

		private static void Main(string[] args)
		{
			string outPath = null;
			sLabel = "stress";
			for (int i = 0; i < args.Length - 1; i++)
			{
				if (args[i] == "--out") outPath = args[i + 1];
				else if (args[i] == "--label") sLabel = args[i + 1];
			}
			if (string.IsNullOrEmpty(outPath)) outPath = Path.Combine(AppContext.BaseDirectory, "native_stress_samples.csv");
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
			File.WriteAllText(outPath, "label,scenario,unit,round,ops_per_round,units_per_op,elapsed_ns,ns_per_unit,bytes_per_unit,checksum\n");
			sCsv = new StreamWriter(outPath, true, new UTF8Encoding(false)) { AutoFlush = true };
			try
			{
				Initialize();
				WriteMetadata(outPath + ".meta.txt");
				RunScenarios();
				Console.WriteLine("[stress] done checksum=" + sChecksum.ToString(Inv));
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine("[stress] FATAL " + ex);
				Environment.ExitCode = 2;
			}
			finally { sCsv.Dispose(); }
		}

		private static void Initialize()
		{
			sLawn = typeof(ModStatusRegistry).Assembly;
			sBoard = sLawn.GetType("Lawn.Board", true);
			sZombie = sLawn.GetType("Lawn.Zombie", true);
			sPlant = sLawn.GetType("Lawn.Plant", true);
			sProjectile = sLawn.GetType("Lawn.Projectile", true);
			sApp = sLawn.GetType("Lawn.LawnApp", true);
			sTRect = sLawn.GetType("Sexy.TRects") ?? sLawn.GetType("Sexy.TRect", true);
			sGridItem = sLawn.GetType("Lawn.GridItem", true);
			sModGridItem = sLawn.GetType("Lawn.Modding.ModGridItem", true);
			Type combatTarget = sLawn.GetType("Lawn.CombatTarget", true);
			Type plantGridCombat = sLawn.GetType("Lawn.PlantGridItemCombat", true);
			Type charm = sLawn.GetType("Lawn.PlantCharmSystem", true);
			sWeaponType = sLawn.GetType("Lawn.PlantWeapon", true);
			sPlantWeaponPrimary = Enum.Parse(sWeaponType, "WEAPON_PRIMARY");
			Type combatTeam = sLawn.GetType("Lawn.CombatTeam", true);
			sCombatTeamZombie = Enum.Parse(combatTeam, "Zombie");
			sCombatTeamPlant = Enum.Parse(combatTeam, "Plant");
			sModGridInteractionType = sLawn.GetType("Lawn.Modding.ModGridZombieInteraction", true);
			sZombieInteractionNone = Enum.Parse(sModGridInteractionType, "None");

			// 原始逻辑需要的全局尺寸常量。不初始化图形/资源。
			try { sLawn.GetType("Sexy.Constants", true).GetMethod("LoadVirtual_480x800", AnyStatic)?.Invoke(null, null); } catch { }
			try { if ((int)GetStatic(sLawn.GetType("Sexy.Constants", true), "WIDE_BOARD_WIDTH") < 900) SetStatic(sLawn.GetType("Sexy.Constants", true), "WIDE_BOARD_WIDTH", 900); } catch { }
			try { sLawn.GetType("Lawn.GameConstants", true).GetMethod("Init", AnyStatic)?.Invoke(null, null); } catch { }

			sFindCollisionTarget = ExprFunc(sProjectile.GetMethod("FindCollisionTarget", AnyInstance), sProjectile);
			sFindZombieTarget = ExprFunc(sZombie.GetMethod("FindZombieTarget", AnyInstance), sZombie);
			sFindBlockingObstacle = ExprStaticObject(combatTarget.GetMethod("FindBlockingGridObstacle", AnyStatic), sZombie);
			sPlantFindTargetZombie = ExprPlantFindTarget(sPlant.GetMethod("FindTargetZombie", AnyInstance));
			sTryHitStraight = ExprStaticObject(plantGridCombat.GetMethod("TryHitStraight", AnyStatic), sProjectile);
			sTryHitLob = ExprStaticObject(plantGridCombat.GetMethod("TryHitLob", AnyStatic), sProjectile);
			sTryHitCharmedPlant = ExprStaticObject(charm.GetMethod("TryHitCharmedPlant", AnyStatic), sProjectile);
			sCheckIfPreyCaught = ExprActionAsObject(sZombie.GetMethod("CheckIfPreyCaught", AnyInstance), sZombie);
			sCollectEnemyGridItems = ExprCollect(combatTarget.GetMethod("CollectEnemyGridItems", AnyStatic));
			sCollectZombies = ExprStaticObject(combatTarget.GetMethod("CollectZombies", AnyStatic), sBoard);
			Console.WriteLine("[stress] LAWN=" + sLawn.Location + " TRect=" + sTRect.FullName);
		}

		private static Func<object, object> ExprFunc(MethodInfo method, Type argType)
		{
			ParameterExpression p = Expression.Parameter(typeof(object), "x");
			Expression call = Expression.Call(Expression.Convert(p, argType), method);
			return Expression.Lambda<Func<object, object>>(Expression.Convert(call, typeof(object)), p).Compile();
		}
		private static Func<object, object> ExprStaticObject(MethodInfo method, params Type[] argTypes)
		{
			if (method == null) throw new MissingMethodException();
			ParameterExpression p = Expression.Parameter(typeof(object), "x");
			Expression call = Expression.Call(method, Expression.Convert(p, argTypes[0]));
			return Expression.Lambda<Func<object, object>>(Expression.Convert(call, typeof(object)), p).Compile();
		}
		private static Func<object, object> ExprActionAsObject(MethodInfo method, Type argType)
		{
			ParameterExpression p = Expression.Parameter(typeof(object), "x");
			Expression call = Expression.Call(Expression.Convert(p, method.DeclaringType), method);
			Expression body = Expression.Block(call, Expression.Constant(null, typeof(object)));
			return Expression.Lambda<Func<object, object>>(body, p).Compile();
		}
		private static Func<object, int, object, object> ExprPlantFindTarget(MethodInfo method)
		{
			ParameterExpression p = Expression.Parameter(typeof(object), "plant");
			ParameterExpression row = Expression.Parameter(typeof(int), "row");
			ParameterExpression weapon = Expression.Parameter(typeof(object), "weapon");
			Expression call = Expression.Call(Expression.Convert(p, sPlant), method, row, Expression.Convert(weapon, sWeaponType));
			Expression body = Expression.Convert(call, typeof(object));
			return Expression.Lambda<Func<object, int, object, object>>(body, p, row, weapon).Compile();
		}
		private static Func<object, object, object> ExprCollect(MethodInfo method)
		{
			ParameterExpression b = Expression.Parameter(typeof(object), "b");
			ParameterExpression team = Expression.Parameter(typeof(object), "team");
			Expression call = Expression.Call(method, Expression.Convert(b, sBoard), Expression.Convert(team, sLawn.GetType("Lawn.CombatTeam", true)), Expression.Constant(true));
			return Expression.Lambda<Func<object, object, object>>(Expression.Convert(call, typeof(object)), b, team).Compile();
		}

		private static void WriteMetadata(string path)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("timestamp=" + DateTimeOffset.Now.ToString("o", Inv));
			sb.AppendLine("label=" + sLabel);
			sb.AppendLine("runtime=" + Environment.Version);
			sb.AppendLine("os=" + Environment.OSVersion.VersionString);
			sb.AppendLine("arch=" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
			sb.AppendLine("processors=" + Environment.ProcessorCount);
			sb.AppendLine("gc_server=" + System.Runtime.GCSettings.IsServerGC);
			string cfg = Path.Combine(AppContext.BaseDirectory, "NativeStressBench.runtimeconfig.json");
			sb.AppendLine("tiered_compilation_off=" + (File.Exists(cfg) && File.ReadAllText(cfg).Contains("\"System.Runtime.TieredCompilation\": false")));
			string lawn = Path.Combine(AppContext.BaseDirectory, "LAWN.dll");
			if (File.Exists(lawn)) sb.AppendLine("LAWN.dll size=" + new FileInfo(lawn).Length + " sha256=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(lawn))));
			File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
		}

		private static void Measure(string scenario, string unit, int opsPerRound, int unitsPerOp, Action<int> body)
		{
			long totalUnits = (long)opsPerRound * unitsPerOp;
			GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
			for (int i = 0; i < WarmupRounds; i++) for (int k = 0; k < opsPerRound; k++) body(k);
			double[] ns = new double[MeasuredRounds]; long[] alloc = new long[MeasuredRounds];
			long freq = Stopwatch.Frequency;
			for (int r = 0; r < MeasuredRounds; r++)
			{
				long a0 = GC.GetAllocatedBytesForCurrentThread(), t0 = Stopwatch.GetTimestamp();
				for (int k = 0; k < opsPerRound; k++) body(k);
				long t1 = Stopwatch.GetTimestamp(), a1 = GC.GetAllocatedBytesForCurrentThread();
				ns[r] = (t1 - t0) * 1e9 / freq / totalUnits; alloc[r] = (a1 - a0) / totalUnits;
				sCsv.WriteLine(string.Join(",", new[] { sLabel, scenario, unit, r.ToString(Inv), opsPerRound.ToString(Inv), unitsPerOp.ToString(Inv), ((t1 - t0) * 1e9 / freq).ToString("F1", Inv), ns[r].ToString("F4", Inv), alloc[r].ToString(Inv), sChecksum.ToString(Inv) }));
			}
			double[] sorted = (double[])ns.Clone(); Array.Sort(sorted); long[] sa = (long[])alloc.Clone(); Array.Sort(sa);
			Console.WriteLine(string.Format(Inv, "[stress] {0} unit={1} median={2:F2}ns p05={3:F2} p95={4:F2} alloc(med)={5}B checksum={6}", scenario, unit, sorted[MeasuredRounds / 2], sorted[(int)(MeasuredRounds * 0.05)], sorted[(int)Math.Ceiling(MeasuredRounds * 0.95) - 1], sa[MeasuredRounds / 2], sChecksum));
		}

		private static void RunScenarios()
		{
			Fixture fixture = BuildFixture(1000, 0, 6, plants: 100);
			Console.WriteLine("[stress] fixture: zombies=" + fixture.Zombies.Count + " plants=" + fixture.Plants.Count + " rows=6");
			string indexedCount = FindField(sBoard, "mZombieRowIndexedCount") != null ? Get(fixture.Board, "mZombieRowIndexedCount").ToString() : "not-present(baseline)";
			Console.WriteLine("[stress] row counts: " + ((IList)Get(fixture.Board, "mZombiesRow1")).Count + "," + ((IList)Get(fixture.Board, "mZombiesRow2")).Count + "," + ((IList)Get(fixture.Board, "mZombiesRow3")).Count + "," + ((IList)Get(fixture.Board, "mZombiesRow4")).Count + "," + ((IList)Get(fixture.Board, "mZombiesRow5")).Count + "," + ((IList)Get(fixture.Board, "mZombiesRow6")).Count + " indexed=" + indexedCount);
			ProjectileCollision(fixture);
			PlantTargeting(fixture);
			GridItemAndCharm(fixture);
		}

		private static void ProjectileCollision(Fixture f)
		{
			object projectile = NewProjectile(f, 0, 500);
			object hit = sFindCollisionTarget(projectile);
			Console.WriteLine("[stress] FindCollisionTarget sample hit=" + (hit != null) + " x=" + (hit != null ? Get(hit, "mX") : "-"));
			Require(hit != null, "projectile collision should find an overlapping zombie");
			Measure("projectile_find_collision_target_1000z", "projectile-scan", 4, 1, _ => { if (sFindCollisionTarget(projectile) != null) sChecksum++; });
			// 最坏形态：全部 1000 只同一行，验证不因行索引退化。
			Fixture sameRow = BuildFixture(1000, 0, 1, plants: 0);
			object p2 = NewProjectile(sameRow, 0, 500);
			object hit2 = sFindCollisionTarget(p2); Require(hit2 != null, "same-row hit");
			Measure("projectile_find_collision_target_1000z_same_row", "projectile-scan", 2, 1, _ => { if (sFindCollisionTarget(p2) != null) sChecksum++; });

			// 每 4 tick 一次的同阵营互殴搜索：纯普通僵尸场理应 O(1) 无目标返回。
			object meleeZombie = f.Zombies[0];
			Require(sFindZombieTarget(meleeZombie) == null, "no hostile zombie in pure normal crowd");
			Measure("zombie_find_hostile_target_same_faction_1000z", "melee-target-query", 32, 1, _ => { if (sFindZombieTarget(meleeZombie) != null) sChecksum++; });
		}

		private static void PlantTargeting(Fixture f)
		{
			object plant = f.Plants[0];
			object target = sPlantFindTargetZombie(plant, 0, sPlantWeaponPrimary);
			Console.WriteLine("[stress] Plant.FindTargetZombie sample hit=" + (target != null) + " x=" + (target != null ? Get(target, "mX") : "-"));
			Require(target != null, "plant targeting should find a zombie");
			Measure("plant_find_target_zombie_1000z_peashooter_row0", "plant-target-query", 4, 1, _ => { if (sPlantFindTargetZombie(plant, 0, sPlantWeaponPrimary) != null) sChecksum++; });
			// 50 株不同行植物各查询一次，模拟一整帧植物索敌压力。
			var plants = f.Plants.Take(50).ToArray();
			Measure("plant_find_target_zombie_1000z_50_plants_pass", "pass(50 plants)", 4, 1, _ =>
			{
				for (int i = 0; i < plants.Length; i++)
					if (sPlantFindTargetZombie(plants[i], i % 6, sPlantWeaponPrimary) != null) sChecksum++;
			});

			// 组合压力：按“一整逻辑 tick 的源码查询工作量”汇总（非完整 Board.Update，不含移动/动画/绘制/RNG）。
			// 1000 只僵尸逐个格位障碍检查 + 50 株植物各索敌一行 + 200 枚弹道目标扫描 + 平均每 tick 250 次进食节拍敌对搜索。
			object workloadProjectile = NewProjectile(f, 0, 500);
			Measure("native_1000z_tick_query_workload", "synthetic-tick", 2, 1, _ =>
			{
				for (int i = 0; i < f.Zombies.Count; i++) if (sFindBlockingObstacle(f.Zombies[i]) != null) sChecksum++;
				for (int i = 0; i < 50; i++) if (sPlantFindTargetZombie(f.Plants[i], i % 6, sPlantWeaponPrimary) != null) sChecksum++;
				for (int i = 0; i < 200; i++) if (sFindCollisionTarget(workloadProjectile) != null) sChecksum++;
				for (int i = 0; i < 250; i++) if (sFindZombieTarget(f.Zombies[i]) != null) sChecksum++;
			});
			RunCorrectnessProbes();
		}

		private static void RunCorrectnessProbes()
		{
			// 1) 同 X 并列：主列表先出现者优先；故意反转行列表顺序模拟绘制重排，验证行索引仍按主表插入顺序选目标。
			Fixture tie = BuildFixture(9, 0, 3, plants: 0);
			int[] tieRow0 = new[] { 0, 3, 6 };
			for (int k = 0; k < tieRow0.Length; k++)
			{
				object z = tie.Zombies[tieRow0[k]];
				Set(z, "mX", 400); Set(z, "mPosX", 400f); Set(z, "mRow", 0);
				Set(z, "cachedZombieRect", NewRect(400, 150, 60, 100));
			}
			IList row = (IList)Get(tie.Board, "mZombiesRow1");
			var reversed = new List<object>(); for (int i = row.Count - 1; i >= 0; i--) reversed.Add(row[i]);
			row.Clear(); foreach (object z in reversed) row.Add(z);
			object tieProj = NewProjectile(tie, 0, 420);
			object tieHit = sFindCollisionTarget(tieProj);
			Require(ReferenceEquals(tieHit, tie.Zombies[0]), "same-X tie must pick first spawned zombie (row list reversed)");
			// 同 X 但第一个已经死亡：仍应跳过死亡者，选后续主顺序首个存活者。
			Set(tie.Zombies[0], "mDead", true);
			object nextHit = sFindCollisionTarget(tieProj);
			Require(ReferenceEquals(nextHit, tie.Zombies[3]), "dead first tied candidate skipped");
			Console.WriteLine("[stress] correctness probe 1/3: same-X spawn order preserved under reversed row list");

			// 2) 混合阵营：出现被魅惑僵尸后，普通僵尸同行近战搜索必须命中它（提示 true 后的行桶路径）。
			Fixture mixed = BuildFixture(12, 0, 3, plants: 0);
			object me = mixed.Zombies[0], hostile = mixed.Zombies[3];
			Set(me, "mZombieAttackRect", NewRect(50, 0, 20, 115));
			Set(me, "cachedZombieRect", NewRect(160, 150, 60, 100));
			Set(hostile, "mZombieAttackRect", NewRect(50, 0, 20, 115));
			Set(hostile, "mRow", 0); Set(hostile, "mX", 120); Set(hostile, "mPosX", 120f); Set(hostile, "mMindControlled", true);
			Set(hostile, "cachedZombieRect", NewRect(100, 150, 60, 100));
			if (FindField(sBoard, "mEverHadMindControlledZombie") != null) Set(mixed.Board, "mEverHadMindControlledZombie", true);
			object hostileHit = sFindZombieTarget(me);
			Require(ReferenceEquals(hostileHit, hostile), "mind-controlled neighbor must be found by normal zombie melee search");
			// 反方向：被魅惑者应找到普通同类。
			object backHit = sFindZombieTarget(hostile);
			Require(backHit != null && !ReferenceEquals(backHit, hostile), "mind-controlled zombie must find a normal hostile");
			Console.WriteLine("[stress] correctness probe 2/3: mixed-faction ranked targeting returns hostile zombie");

			// 3) 植物选择最小 rect.X，且并列取主表先出现者；反转行列表不应改变结果。
			Fixture plantFx = BuildFixture(8, 0, 3, plants: 1);
			// 行 0 的成员：主顺序下标 0,3,6。把 z6 放最左，z0/z3 同 X=300。
			foreach (int index in new[] { 0, 3, 6 })
			{
				object z = plantFx.Zombies[index];
				int x = index == 6 ? 280 : 300;
				Set(z, "mX", x); Set(z, "mPosX", (float)x); Set(z, "mRow", 0);
				Set(z, "cachedZombieRect", NewRect(x, 150, 60, 100));
			}
			object ptarget = sPlantFindTargetZombie(plantFx.Plants[0], 0, sPlantWeaponPrimary);
			Require(ReferenceEquals(ptarget, plantFx.Zombies[6]), "plant targeting must choose leftmost rect.X regardless of spawn order");
			Console.WriteLine("[stress] correctness probe 3/3: plant leftmost-target choice preserved");
		}

		private static void GridItemAndCharm(Fixture f)
		{
			object projectile = NewProjectile(f, 0, 500);
			// 逐只僵尸的格位障碍检测：1000 只全部过一遍（先直接调用真实入口）。
			var zs = f.Zombies;
			try
			{
				object r = sFindBlockingObstacle(zs[0]);
				Console.WriteLine("[stress] FindBlockingGridObstacle sample=" + (r != null));
				Measure("zombie_find_blocking_grid_obstacle_1000z", "zombie-scan", 2, 1000, _ =>
				{
					for (int i = 0; i < zs.Count; i++) if (sFindBlockingObstacle(zs[i]) != null) sChecksum++;
				});
			}
			catch (Exception ex) { Console.WriteLine("[stress] FindBlockingGridObstacle unavailable: " + ex.GetType().Name + ": " + ex.Message); }
			try
			{
				Measure("combat_collect_enemy_grid_items_empty", "call", 2048, 1, _ => { if (((IList)sCollectEnemyGridItems(f.Board, sCombatTeamZombie)).Count != 0) sChecksum++; });
			}
			catch (Exception ex) { Console.WriteLine("[stress] CollectEnemyGridItems unavailable: " + ex.GetType().Name + ": " + ex.Message); }
			try
			{
				Measure("projectile_try_hit_straight_empty_griditems", "call", 2048, 1, _ => { if ((bool)sTryHitStraight(projectile)) sChecksum++; });
				Measure("projectile_try_hit_lob_empty_griditems", "call", 2048, 1, _ => { if ((bool)sTryHitLob(projectile)) sChecksum++; });
				Measure("projectile_try_hit_charmed_plant_100plants", "call", 2048, 1, _ => { if ((bool)sTryHitCharmedPlant(projectile)) sChecksum++; });
				Measure("combat_collect_zombies_1000z", "call", 64, 1, _ => { if (((IList)sCollectZombies(f.Board)).Count != 1000) sChecksum++; });
			}
			catch (Exception ex) { Console.WriteLine("[stress] magic extension helper unavailable: " + ex.GetType().Name + ": " + ex.Message); }
		}

		// ================= 最小真实对象夹具（仅字段填充，不启动图形） =================
		private sealed class Fixture { public object Board, App; public List<object> Zombies = new List<object>(), Plants = new List<object>(); }

		private static object NewUninit(Type t) { return RuntimeHelpers.GetUninitializedObject(t); }
		private static object NewList(Type element)
		{
			Type lt = typeof(List<>).MakeGenericType(element);
			return Activator.CreateInstance(lt);
		}
		private static void Require(bool ok, string msg) { if (!ok) throw new InvalidOperationException(msg); }
		private static FieldInfo FindField(Type t, string name)
		{
			for (Type c = t; c != null; c = c.BaseType) { FieldInfo f = c.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); if (f != null) return f; }
			return null;
		}
		private static void Set(object o, string name, object v)
		{
			FieldInfo f = FindField(o.GetType(), name);
			if (f != null) { f.SetValue(o, v); return; }
			FieldInfo backing = FindField(o.GetType(), "<" + name + ">k__BackingField");
			if (backing != null) { backing.SetValue(o, v); return; }
			PropertyInfo p = o.GetType().GetProperty(name, AnyInstance);
			if (p != null && p.CanWrite) { p.SetValue(o, v); return; }
			throw new MissingFieldException(o.GetType().FullName, name);
		}
		private static object Get(object o, string name) { FieldInfo f = FindField(o.GetType(), name); if (f != null) return f.GetValue(o); PropertyInfo p = o.GetType().GetProperty(name, AnyInstance); if (p != null) return p.GetValue(o); throw new MissingFieldException(o.GetType().FullName, name); }
		private static object GetStatic(Type t, string name) { return t.GetField(name, AnyStatic).GetValue(null); }
		private static void SetStatic(Type t, string name, object v) { t.GetField(name, AnyStatic).SetValue(null, v); }

		private static object NewRect(int x, int y, int w, int h)
		{
			object r = Activator.CreateInstance(sTRect, new object[] { x, y, w, h });
			return r;
		}

		private static Fixture BuildFixture(int zombieCount, int startIndex, int rows, int plants)
		{
			var f = new Fixture();
			object app = NewUninit(sApp);
			object b = NewUninit(sBoard);
			f.App = app; f.Board = b;
			// Board 基础列表/几何。
			Set(b, "mApp", app); Set(app, "mBoard", b);
			Set(b, "mX", 80); Set(b, "mY", 40); Set(b, "mWidth", 800); Set(b, "mHeight", 480);
			Set(b, "mPlants", NewList(sPlant)); Set(b, "mZombies", NewList(sZombie)); Set(b, "mProjectiles", NewList(sProjectile));
			Set(b, "mGridItems", NewList(sGridItem)); Set(b, "mModGridItems", NewList(sModGridItem));
			Set(b, "mModGridCellAttributes", new Dictionary<int, int[,]>()); Set(b, "mModGridRowAttributes", new Dictionary<int, int[]>());
			Set(b, "mModData", new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal));
			for (int r = 1; r <= 8; r++) Set(b, "mZombiesRow" + r, NewList(sZombie));
			Set(b, "mLevel", 1); Set(b, "mCurrentWave", 1); Set(b, "mMainCounter", 100);
			Set(app, "mGameScene", Enum.Parse(sLawn.GetType("Lawn.GameScenes", true), "SCENE_PLAYING"));
			Set(app, "mGameMode", Enum.Parse(sLawn.GetType("Lawn.GameMode", true), "GAMEMODE_CHALLENGE_LAST_STAND"));
			try { sLawn.GetType("Lawn.GameConstants", true).GetMethod("Init", AnyStatic)?.Invoke(null, null); } catch { }

			Type zt = sLawn.GetType("Lawn.ZombieType", true), zp = sLawn.GetType("Lawn.ZombiePhase", true);
			object znormal = Enum.Parse(zt, "ZOMBIE_NORMAL"), pnormal = Enum.Parse(zp, "PHASE_ZOMBIE_NORMAL");
			MethodInfo addToZombieList = sBoard.GetMethod("AddToZombieList", new[] { sZombie });
			for (int i = 0; i < zombieCount; i++)
			{
				object z = NewUninit(sZombie);
				int row = rows == 1 ? 0 : i % rows;
				int colSlot = rows == 1 ? i : i / rows;
				// 均匀铺满整屏宽度，行内彼此坐标不同；1000 只时每行约 167 只，列间距压缩到 4 像素。
				int x = 90 + (colSlot % 170) * 4;
				int y = 110 + row * 60;
				Set(z, "mBoard", b); Set(z, "mApp", app); Set(z, "mDead", false); Set(z, "mBodyHealth", 1000); Set(z, "mBodyMaxHealth", 1000);
				Set(z, "mRow", row); Set(z, "mPosX", (float)x); Set(z, "mPosY", (float)y); Set(z, "mX", x); Set(z, "mY", y);
				Set(z, "mWidth", 120); Set(z, "mHeight", 120); Set(z, "mVelX", 0f);
				Set(z, "mZombieType", znormal); Set(z, "mZombiePhase", pnormal); Set(z, "mZombieHeight", Enum.Parse(sLawn.GetType("Lawn.ZombieHeight", true), "HEIGHT_ZOMBIE_NORMAL"));
				Set(z, "mHasHead", true); Set(z, "mHasArm", true); Set(z, "mMindControlled", false);
				Set(z, "mBodyReanimID", null); Set(z, "mZombieAge", 1); Set(z, "mPhaseCounter", 0); Set(z, "mAltitude", 0f);
				Set(z, "mModZombieDefId", 0); Set(z, "mModProjectileType", -1); Set(z, "mModData", new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)); Set(z, "ModSaveId", startIndex + i + 1);
				Set(z, "cachedZombieRectUpToDate", true); Set(z, "cachedZombieRect", NewRect(x - 20, y + 10, 60, 100)); Set(z, "mZombieRect", NewRect(0, 0, 60, 100));
				addToZombieList.Invoke(b, new object[] { z }); f.Zombies.Add(z);
			}
			Type st = sLawn.GetType("Lawn.SeedType", true);
			for (int i = 0; i < plants; i++)
			{
				object p = NewUninit(sPlant);
				int col = i % 8, row = i / 8 % 6;
				int x = 100 + col * 80, y = 140 + row * 60;
				Set(p, "mBoard", b); Set(p, "mApp", app); Set(p, "mDead", false); Set(p, "mSeedType", Enum.Parse(st, "SEED_PEASHOOTER"));
				Set(p, "mRow", row); Set(p, "mPlantCol", col); Set(p, "mX", x); Set(p, "mY", y); Set(p, "mWidth", 80); Set(p, "mHeight", 80);
				Set(p, "mPlantHealth", 300); Set(p, "mPlantMaxHealth", 300); Set(p, "mMindControlled", false);
				Set(p, "mModFormIndex", 0); Set(p, "mModData", new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)); Set(p, "ModSaveId", 10000 + i + 1);
				((IList)Get(b, "mPlants")).Add(p); f.Plants.Add(p);
			}
			return f;
		}

		private static object NewProjectile(Fixture f, int row, int x)
		{
			object p = NewUninit(sProjectile);
			Type pt = sLawn.GetType("Lawn.ProjectileType", true), mt = sLawn.GetType("Lawn.ProjectileMotion", true);
			int y = 145 + row * 60;
			Set(p, "mBoard", f.Board); Set(p, "mApp", f.App); Set(p, "mDead", false); Set(p, "mProjectileType", Enum.Parse(pt, "PROJECTILE_PEA"));
			Set(p, "mMotionType", Enum.Parse(mt, "MOTION_STRAIGHT")); Set(p, "mRow", row); Set(p, "mX", x); Set(p, "mY", y); Set(p, "mWidth", 20); Set(p, "mHeight", 20);
			Set(p, "mPosX", (float)x); Set(p, "mPosY", (float)y); Set(p, "mProjectileAge", 100); Set(p, "mDamageRangeFlags", 1); Set(p, "mFromCharmedPlant", false);
			Set(p, "mHitTorchwoodGridX", -1); Set(p, "mModData", new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)); Set(p, "ModSaveId", 1);
			return p;
		}
	}
}
