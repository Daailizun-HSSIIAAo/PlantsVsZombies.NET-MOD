// ============================================================================
// P1 数据驱动内容包（add_all_kit）：schemaVersion=1，纯 JSON 声明植物/子弹/僵尸原型
// + 白名单参数化行为配方。加载前完整校验并预留引用；注册失败自动回滚本次已注册项。
// 数据包文件由具体内容 MOD 自己拥有（不得放入纯 API 的 add_all 目录）。
// 示例：
// {"schemaVersion":1,
//  "projectiles":[{"id":"my_mod.bolt","name":"弹","visual":0,"damage":20,"tint":[110,255,210]}],
//  "plants":[{"id":"my_mod.shooter","name":"射手","visual":7,"cost":100,"maxHealth":300,
//             "shoots":{"projectile":"my_mod.bolt","every":120,"shots":1,"behavior":"periodic_fire"}}],
//  "zombies":[{"id":"my_mod.thrower","name":"投手","base":0,"healthScale":1,"speedScale":1,
//              "throws":{"projectile":"my_mod.bolt","every":240},"damageCap":120}]}
// 支持配方：projectile 无行为（纯数据）；plant: sun_producer(由 sun 字段驱动) / periodic_fire(由 shoots 驱动)；
// zombie: periodic_projectile(由 throws 驱动) + 可选 damageCap 整数组合。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Lawn.Modding;
using PvZ.Modding.AddAll;

namespace PvZ.Modding.AddAllKit
{
	public sealed class ContentPackResult
	{
		public bool Ok { get { return this.Errors.Count == 0; } }
		public bool DryRun;
		public readonly List<string> Errors = new List<string>();
		public readonly List<string> Warnings = new List<string>();
		public int Projectiles;
		public int Plants;
		public int Zombies;
		public string Summary { get { return (this.Ok ? "PASS" : "FAIL") + (this.DryRun ? " [dry-run]" : "") + " (projectiles=" + this.Projectiles + ", plants=" + this.Plants + ", zombies=" + this.Zombies + ", errors=" + this.Errors.Count + ", warnings=" + this.Warnings.Count + ")"; } }
		public override string ToString()
		{
			StringBuilder sb = new StringBuilder(this.Summary);
			foreach (string e in this.Errors) sb.Append("\n[ERROR] ").Append(e);
			foreach (string w in this.Warnings) sb.Append("\n[WARN] ").Append(w);
			return sb.ToString();
		}
	}

	public sealed class KitContentPacks
	{
		internal KitContentPacks() { }

		public ContentPackResult LoadFromFile(string thePath, bool dryRun = false)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			ContentPackResult r = new ContentPackResult(); r.DryRun = dryRun;
			try
			{
				if (string.IsNullOrEmpty(thePath)) { r.Errors.Add("路径为空"); return r; }
				if (thePath.Split('/', '\\').Any(seg => seg == "..")) { r.Errors.Add("拒绝路径穿越(..): " + thePath); return r; }
				string full = Path.GetFullPath(thePath);
				if (!string.IsNullOrEmpty(owner.Id) && owner.Id != "unknown")
				{
					string ownerRoot = Path.GetFullPath(Path.Combine(KitPaths.ModsRoot, KitPaths.SafeName(owner.Id)));
					if (!full.StartsWith(ownerRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && !string.Equals(full, ownerRoot, StringComparison.OrdinalIgnoreCase))
					{ r.Errors.Add("数据包必须位于所属 MOD 目录内: " + owner.Id); return r; }
				}
				FileInfo fi = new FileInfo(full);
				if (!fi.Exists) { r.Errors.Add("文件不存在: " + thePath); return r; }
				if (fi.Length > 1024 * 1024) { r.Errors.Add("数据包超过 1MB 上限: " + fi.Length); return r; }
				return LoadCore(File.ReadAllText(full, Encoding.UTF8), owner, dryRun, thePath, r);
			}
			catch (Exception ex) { r.Errors.Add("读取/解析数据包异常: " + ex.Message); return r; }
		}

		public ContentPackResult LoadFromString(string theJson, bool dryRun = false, string sourceName = "<string>")
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			ContentPackResult r = new ContentPackResult(); r.DryRun = dryRun;
			return LoadCore(theJson, owner, dryRun, sourceName, r);
		}

		private static ContentPackResult LoadCore(string json, ModOwner owner, bool dryRun, string sourceName, ContentPackResult r)
		{
			try
			{
				if (string.IsNullOrEmpty(json) || json.Length > 1024 * 1024) { r.Errors.Add(sourceName + ": 内容为空或超过 1MB"); return r; }
				object rootObj;
				try { rootObj = MiniJson.Parse(json); }
				catch (Exception ex) { r.Errors.Add(sourceName + ": JSON 语法错误: " + ex.Message); return r; }
				Dictionary<string, object> root = rootObj as Dictionary<string, object>;
				if (root == null) { r.Errors.Add(sourceName + ": 根必须是 JSON 对象"); return r; }
				foreach (string k in root.Keys)
				{
					if (k != "schemaVersion" && k != "projectiles" && k != "plants" && k != "zombies" && !k.StartsWith("_", StringComparison.Ordinal))
						r.Errors.Add("未知顶层字段: " + k);
				}
				int schema = ReadInt(root, "schemaVersion", -1, "schemaVersion", r, true);
				if (schema != 1) r.Errors.Add("不支持的 schemaVersion: " + schema + "（当前仅支持 1）");
				List<Dictionary<string, object>> projectiles = ReadObjectArray(root, "projectiles", r);
				List<Dictionary<string, object>> plants = ReadObjectArray(root, "plants", r);
				List<Dictionary<string, object>> zombies = ReadObjectArray(root, "zombies", r);
				if (!r.Ok) return r;

				// ---- 预校验与模型构建（不触碰全局注册表） ----
				HashSet<string> packProjectiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				HashSet<string> packIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				ValidateIds(projectiles, "projectiles", packIds, "projectile", r);
				ValidateIds(plants, "plants", packIds, "plant", r);
				ValidateIds(zombies, "zombies", packIds, "zombie", r);
				List<Action> registrations = new List<Action>();
				List<string> rollbackKinds = new List<string>(); List<string> rollbackIds = new List<string>();

				for (int i = 0; i < projectiles.Count; i++)
				{
					string at = "projectiles[" + i + "]"; Dictionary<string, object> d = projectiles[i]; string id = GetStr(d, "id"); string name = GetStr(d, "name") ?? id;
					foreach (string k in d.Keys) if (k != "id" && k != "name" && k != "visual" && k != "damage" && k != "fromZombie" && k != "chill" && k != "tint") r.Errors.Add(at + ": 未知字段 " + k);
					int visual = ReadInt(d, "visual", 0, at + ".visual", r, true);
					int damage = ReadInt(d, "damage", 20, at + ".damage", r, true);
					if (visual < 0 || visual > 100) r.Errors.Add(at + ".visual 超出范围 0..100");
					if (damage < 0) r.Errors.Add(at + ".damage 不能为负");
					bool fromZombie = ReadBool(d, "fromZombie", false, at + ".fromZombie", r);
					bool chill = ReadBool(d, "chill", false, at + ".chill", r);
					int tr = 255, tg = 255, tb = 255; ReadTint(d, at, r, out tr, out tg, out tb);
					packProjectiles.Add(id);
					int captureVisual = visual, captureDamage = damage, captureR = tr, captureG = tg, captureB = tb; bool captureFZ = fromZombie, captureChill = chill;
					registrations.Add(delegate
					{
						global::PvZ.Modding.AddAll.AddAll.Content.Projectile(id).Name(name).Visual(captureVisual).Damage(captureDamage).FromZombie(captureFZ).Chill(captureChill).Tint(captureR, captureG, captureB).Register();
					});
					rollbackKinds.Add("projectile"); rollbackIds.Add(id); r.Projectiles++;
				}

				for (int i = 0; i < plants.Count; i++)
				{
					string at = "plants[" + i + "]"; Dictionary<string, object> d = plants[i]; string id = GetStr(d, "id"); string name = GetStr(d, "name") ?? id;
					foreach (string k in d.Keys) if (k != "id" && k != "name" && k != "visual" && k != "cost" && k != "maxHealth" && k != "refreshTime" && k != "alwaysAvailable" && k != "sun" && k != "shoots") r.Errors.Add(at + ": 未知字段 " + k);
					int visual = ReadInt(d, "visual", 0, at + ".visual", r, true);
					int cost = ReadInt(d, "cost", 100, at + ".cost", r, false);
					int health = ReadInt(d, "maxHealth", 300, at + ".maxHealth", r, false);
					int refresh = ReadInt(d, "refreshTime", 750, at + ".refreshTime", r, false);
					bool always = ReadBool(d, "alwaysAvailable", true, at + ".alwaysAvailable", r);
					if (visual < 0 || visual > 52) r.Errors.Add(at + ".visual 超出原版 0..52");
					if (cost < 0) r.Errors.Add(at + ".cost 不能为负");
					if (health <= 0) r.Errors.Add(at + ".maxHealth 必须 >0");
					if (refresh < 0) r.Errors.Add(at + ".refreshTime 不能为负");
					int sunAmount = 0, sunEvery = 0, shootEvery = 0, shots = 0; string projectileRef = null, shootBehavior = null;
					if (d.ContainsKey("sun"))
					{
						Dictionary<string, object> sun = d["sun"] as Dictionary<string, object>;
						if (sun == null) r.Errors.Add(at + ".sun 必须为对象");
						else
						{
							foreach (string k in sun.Keys) if (k != "amount" && k != "every") r.Errors.Add(at + ".sun: 未知字段 " + k);
							sunAmount = ReadInt(sun, "amount", 0, at + ".sun.amount", r, true); sunEvery = ReadInt(sun, "every", 0, at + ".sun.every", r, true);
							if (sunAmount <= 0 || sunEvery <= 0) r.Errors.Add(at + ".sun 需要正数 amount/every");
						}
					}
					if (d.ContainsKey("shoots"))
					{
						Dictionary<string, object> sh = d["shoots"] as Dictionary<string, object>;
						if (sh == null) r.Errors.Add(at + ".shoots 必须为对象");
						else
						{
							foreach (string k in sh.Keys) if (k != "projectile" && k != "every" && k != "shots" && k != "behavior") r.Errors.Add(at + ".shoots: 未知字段 " + k);
							projectileRef = GetStr(sh, "projectile"); shootEvery = ReadInt(sh, "every", 0, at + ".shoots.every", r, true); shots = ReadInt(sh, "shots", 1, at + ".shoots.shots", r, false);
							shootBehavior = GetStr(sh, "behavior") ?? "periodic_fire";
							if (string.IsNullOrEmpty(projectileRef)) r.Errors.Add(at + ".shoots.projectile 必填");
							if (shootEvery <= 0) r.Errors.Add(at + ".shoots.every 必须 >0");
							if (shots < 1 || shots > 8) r.Errors.Add(at + ".shoots.shots 必须在 1..8");
							if (shootBehavior != "periodic_fire") r.Errors.Add(at + ".shoots.behavior 不支持: " + shootBehavior + "（白名单: periodic_fire）");
							if (!string.IsNullOrEmpty(projectileRef)) ValidateProjectileRef(projectileRef, packProjectiles, at + ".shoots.projectile", r);
						}
					}
					string capId = id, capName = name, capProj = projectileRef, capBeh = shootBehavior;
					int capVisual = visual, capCost = cost, capHealth = health, capRefresh = refresh, capSunAmt = sunAmount, capSunEvery = sunEvery, capShootEvery = shootEvery, capShots = shots; bool capAlways = always;
					registrations.Add(delegate
					{
						PlantBuilder pb = global::PvZ.Modding.AddAll.AddAll.Content.Plant(capId).Name(capName).Visual(capVisual).Cost(capCost).Health(capHealth).Refresh(capRefresh).AlwaysAvailable(capAlways);
						bool hasShoot = capProj != null;
						if (hasShoot) pb.Attack(capShootEvery, capShots, capProj);
						ModPlantBehaviour behaviour = null;
						if (capSunAmt > 0)
						{
							pb.Sun(capSunAmt, capSunEvery);
							behaviour = global::PvZ.Modding.AddAllKit.AddAllKit.Behaviors.SunProducer(capSunAmt, capSunEvery);
						}
						if (hasShoot)
						{
							ModPlantBehaviour fire = global::PvZ.Modding.AddAllKit.AddAllKit.Behaviors.PeriodicFire(capShootEvery, c => c.HasZombieInRow(), capProj, -1, capShots);
							behaviour = behaviour == null ? fire : global::PvZ.Modding.AddAllKit.AddAllKit.Behaviors.ComposePlant(behaviour, fire);
						}
						if (!hasShoot && capSunAmt <= 0 && capBeh != null) { }
						pb.Behaviour(behaviour);
						pb.Register();
					});
					rollbackKinds.Add("plant"); rollbackIds.Add(id); r.Plants++;
				}

				for (int i = 0; i < zombies.Count; i++)
				{
					string at = "zombies[" + i + "]"; Dictionary<string, object> d = zombies[i]; string id = GetStr(d, "id"); string name = GetStr(d, "name") ?? id;
					foreach (string k in d.Keys) if (k != "id" && k != "name" && k != "base" && k != "elitePoints" && k != "healthScale" && k != "speedScale" && k != "bonusHealth" && k != "tint" && k != "description" && k != "throws" && k != "damageCap") r.Errors.Add(at + ": 未知字段 " + k);
					int baseType = ReadInt(d, "base", 0, at + ".base", r, false);
					int elite = ReadInt(d, "elitePoints", 0, at + ".elitePoints", r, false);
					float hScale = ReadFloat(d, "healthScale", 1f, at + ".healthScale", r); float sScale = ReadFloat(d, "speedScale", 1f, at + ".speedScale", r);
					int bonus = ReadInt(d, "bonusHealth", 0, at + ".bonusHealth", r, false); int dmgCap = ReadInt(d, "damageCap", 0, at + ".damageCap", r, false);
					string desc = GetStr(d, "description") ?? string.Empty; int tr = 255, tg = 255, tb = 255; ReadTint(d, at, r, out tr, out tg, out tb);
					if (baseType < 0) r.Errors.Add(at + ".base 不能为负");
					if (elite < 0) r.Errors.Add(at + ".elitePoints 不能为负");
					if (bonus < 0) r.Errors.Add(at + ".bonusHealth 不能为负");
					if (dmgCap < 0) r.Errors.Add(at + ".damageCap 不能为负");
					if (float.IsNaN(hScale) || float.IsInfinity(hScale) || hScale <= 0f) r.Errors.Add(at + ".healthScale 必须为有限正数");
					if (float.IsNaN(sScale) || float.IsInfinity(sScale) || sScale <= 0f) r.Errors.Add(at + ".speedScale 必须为有限正数");
					string projRef = null; int throwEvery = 0;
					if (d.ContainsKey("throws"))
					{
						Dictionary<string, object> th = d["throws"] as Dictionary<string, object>;
						if (th == null) r.Errors.Add(at + ".throws 必须为对象");
						else
						{
							foreach (string k in th.Keys) if (k != "projectile" && k != "every") r.Errors.Add(at + ".throws: 未知字段 " + k);
							projRef = GetStr(th, "projectile"); throwEvery = ReadInt(th, "every", 0, at + ".throws.every", r, true);
							if (string.IsNullOrEmpty(projRef)) r.Errors.Add(at + ".throws.projectile 必填");
							if (throwEvery <= 0) r.Errors.Add(at + ".throws.every 必须 >0");
							if (!string.IsNullOrEmpty(projRef)) ValidateProjectileRef(projRef, packProjectiles, at + ".throws.projectile", r);
						}
					}
					string capId = id, capName = name, capDesc = (string)desc, capProj = projRef; int capBase = baseType, capElite = elite, capBonus = bonus, capDmgCap = dmgCap, capThrowEvery = throwEvery, capR = tr, capG = tg, capB = tb; float capHS = hScale, capSS = sScale;
					registrations.Add(delegate
					{
						ZombieBuilder zb = global::PvZ.Modding.AddAll.AddAll.Content.Zombie(capId).Name(capName).Base(capBase).ElitePoints(capElite).HealthScale(capHS).Speed(capSS).BonusHealth(capBonus).Tint(capR, capG, capB).Description(capDesc);
						ModZombieBehaviour behaviour = null;
						if (capProj != null)
						{
							zb.Throws(capProj, capThrowEvery);
							behaviour = global::PvZ.Modding.AddAllKit.AddAllKit.Behaviors.PeriodicProjectile(capThrowEvery, c => c.HasPlantToLeft(), ModContentRegistry.GetProjectileTypeById(capProj), -10, 18);
						}
						if (capDmgCap > 0)
						{
							ModZombieBehaviour cap = global::PvZ.Modding.AddAllKit.AddAllKit.Behaviors.DamageCap(capDmgCap);
							behaviour = behaviour == null ? cap : global::PvZ.Modding.AddAllKit.AddAllKit.Behaviors.Compose(behaviour, cap);
						}
						zb.Behaviour(behaviour).Register();
					});
					rollbackKinds.Add("zombie"); rollbackIds.Add(id); r.Zombies++;
				}

				// 已存在活跃 Id 拒绝（保证回滚不会误伤旧内容）
				for (int i = 0; i < projectiles.Count; i++) { string id = GetStr(projectiles[i], "id"); if (ModContentRegistry.TryGetProjectileTypeById(id, out int tmp) && ModContentRegistry.IsProjectileActive(tmp)) r.Errors.Add("projectiles[" + i + "].id 已存在活跃注册: " + id); }
				for (int i = 0; i < plants.Count; i++) { string id = GetStr(plants[i], "id"); if (ModContentRegistry.TryGetPlantSeedTypeById(id, out int tmp) && ModContentRegistry.IsPlantActive(tmp)) r.Errors.Add("plants[" + i + "].id 已存在活跃注册: " + id); }
				for (int i = 0; i < zombies.Count; i++) { string id = GetStr(zombies[i], "id"); if (ModContentRegistry.TryGetZombieArchetypeId(id, out int tmp) && ModContentRegistry.IsZombieArchetypeActive(tmp)) r.Errors.Add("zombies[" + i + "].id 已存在活跃注册: " + id); }
				if (!r.Ok) { r.Projectiles = r.Plants = r.Zombies = 0; return r; }
				if (dryRun) return r;

				int done = 0;
				try
				{
					using (ModContext.Activate(owner))
					{
						for (int i = 0; i < registrations.Count; i++) { registrations[i](); done++; }
					}
				}
				catch (Exception ex)
				{
					r.Errors.Add("注册失败并回滚: " + ex.Message);
					for (int i = 0; i < done; i++)
					{
						try
						{
							if (rollbackKinds[i] == "projectile") ModContentRegistry.UnregisterProjectile(rollbackIds[i]);
							else if (rollbackKinds[i] == "plant") ModContentRegistry.UnregisterPlant(rollbackIds[i]);
							else if (rollbackKinds[i] == "zombie") ModContentRegistry.UnregisterZombieArchetype(rollbackIds[i]);
						}
						catch { }
					}
					r.Projectiles = r.Plants = r.Zombies = 0;
				}
				return r;
			}
			catch (Exception ex)
			{
				r.Errors.Add("数据包处理异常: " + ex.Message);
				return r;
			}
		}

		private static void ValidateProjectileRef(string id, HashSet<string> packIds, string path, ContentPackResult r)
		{
			if (packIds.Contains(id)) return;
			int t;
			if (!ModContentRegistry.TryGetProjectileTypeById(id, out t) || !ModContentRegistry.IsProjectileActive(t)) r.Errors.Add(path + " 引用不存在/已停用的子弹: " + id);
		}
		private static void ValidateIds(List<Dictionary<string, object>> arr, string arrName, HashSet<string> ids, string kind, ContentPackResult r)
		{
			for (int i = 0; i < arr.Count; i++)
			{
				string at = arrName + "[" + i + "]"; string id = GetStr(arr[i], "id");
				if (string.IsNullOrEmpty(id)) { r.Errors.Add(at + ".id 必填"); continue; }
				if (id.Length > 96) { r.Errors.Add(at + ".id 过长"); continue; }
				foreach (char c in id) if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-')) { r.Errors.Add(at + ".id 含非法字符: " + id); break; }
				if (!ids.Add(id)) r.Errors.Add(at + ".id 重复: " + id);
			}
		}
		private static List<Dictionary<string, object>> ReadObjectArray(Dictionary<string, object> root, string key, ContentPackResult r)
		{
			List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
			object raw;
			if (!root.TryGetValue(key, out raw) || raw == null) return list;
			List<object> arr = raw as List<object>;
			if (arr == null) { r.Errors.Add(key + " 必须为数组"); return list; }
			for (int i = 0; i < arr.Count; i++)
			{
				Dictionary<string, object> d = arr[i] as Dictionary<string, object>;
				if (d == null) r.Errors.Add(key + "[" + i + "] 必须为对象"); else list.Add(d);
			}
			return list;
		}
		private static string GetStr(Dictionary<string, object> d, string key)
		{
			object v; if (!d.TryGetValue(key, out v) || v == null) return null; string s = v as string; return s;
		}
		private static int ReadInt(Dictionary<string, object> d, string key, int fallback, string path, ContentPackResult r, bool required = false)
		{
			object v;
			if (!d.TryGetValue(key, out v) || v == null) { if (required) r.Errors.Add(path + " 必填"); return fallback; }
			if (!(v is double)) { r.Errors.Add(path + " 必须为整数"); return fallback; }
			double n = (double)v;
			if (double.IsNaN(n) || double.IsInfinity(n) || n != Math.Truncate(n) || n < int.MinValue || n > int.MaxValue) { r.Errors.Add(path + " 必须为 32 位整数"); return fallback; }
			return (int)n;
		}
		private static float ReadFloat(Dictionary<string, object> d, string key, float fallback, string path, ContentPackResult r)
		{
			object v;
			if (!d.TryGetValue(key, out v) || v == null) return fallback;
			if (!(v is double)) { r.Errors.Add(path + " 必须为数字"); return fallback; }
			double n = (double)v;
			if (double.IsNaN(n) || double.IsInfinity(n) || Math.Abs(n) > 1e9) { r.Errors.Add(path + " 非有限/过大数字"); return fallback; }
			return (float)n;
		}
		private static bool ReadBool(Dictionary<string, object> d, string key, bool fallback, string path, ContentPackResult r)
		{
			object v;
			if (!d.TryGetValue(key, out v) || v == null) return fallback;
			if (!(v is bool)) { r.Errors.Add(path + " 必须为布尔值"); return fallback; }
			return (bool)v;
		}
		private static void ReadTint(Dictionary<string, object> d, string at, ContentPackResult r, out int tr, out int tg, out int tb)
		{
			tr = tg = tb = 255;
			object v;
			if (!d.TryGetValue("tint", out v) || v == null) return;
			List<object> arr = v as List<object>;
			if (arr == null || arr.Count != 3) { r.Errors.Add(at + ".tint 必须为 [r,g,b] 三个整数"); return; }
			int[] vals = new int[3];
			for (int i = 0; i < 3; i++)
			{
				if (!(arr[i] is double) || (double)arr[i] != Math.Truncate((double)arr[i]) || (double)arr[i] < 0 || (double)arr[i] > 255) { r.Errors.Add(at + ".tint[" + i + "] 必须为 0..255 整数"); return; }
				vals[i] = (int)(double)arr[i];
			}
			tr = vals[0]; tg = vals[1]; tb = vals[2];
		}
	}

	/// <summary>受限递归 descent JSON 解析（只产出 Dictionary/List/string/double/bool/null；深度上限 64）。</summary>
	internal static class MiniJson
	{
		internal static object Parse(string s)
		{
			int i = 0;
			object v = ParseValue(s, ref i, 0);
			Ws(s, ref i);
			if (i != s.Length) throw new FormatException("末尾存在多余内容 pos=" + i);
			return v;
		}
		private static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
		private static object ParseValue(string s, ref int i, int depth)
		{
			if (depth > 64) throw new FormatException("嵌套层数过深");
			Ws(s, ref i);
			if (i >= s.Length) throw new FormatException("意外结束");
			char c = s[i];
			if (c == '{')
			{
				i++; Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal); Ws(s, ref i);
				if (i < s.Length && s[i] == '}') { i++; return d; }
				while (true)
				{
					Ws(s, ref i); string key = ParseTokenString(s, ref i); Ws(s, ref i);
					if (i >= s.Length || s[i] != ':') throw new FormatException("缺少 ':' pos=" + i);
					i++; object val = ParseValue(s, ref i, depth + 1); d[key] = val; Ws(s, ref i);
					if (i < s.Length && s[i] == ',') { i++; continue; }
					if (i < s.Length && s[i] == '}') { i++; return d; }
					throw new FormatException("对象分隔符错误 pos=" + i);
				}
			}
			if (c == '[')
			{
				i++; List<object> list = new List<object>(); Ws(s, ref i);
				if (i < s.Length && s[i] == ']') { i++; return list; }
				while (true)
				{
					list.Add(ParseValue(s, ref i, depth + 1)); Ws(s, ref i);
					if (i < s.Length && s[i] == ',') { i++; continue; }
					if (i < s.Length && s[i] == ']') { i++; return list; }
					throw new FormatException("数组分隔符错误 pos=" + i);
				}
			}
			if (c == '"') return ParseTokenString(s, ref i);
			if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
			if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
			if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
			int start = i;
			if (s[i] == '-') i++;
			while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-')) i++;
			if (i == start) throw new FormatException("非法值 pos=" + start);
			double num;
			if (!double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out num) || double.IsNaN(num) || double.IsInfinity(num)) throw new FormatException("非法数字 pos=" + start);
			return num;
		}
		private static string ParseTokenString(string s, ref int i)
		{
			if (i >= s.Length || s[i] != '"') throw new FormatException("期望字符串 pos=" + i);
			i++; StringBuilder sb = new StringBuilder();
			while (i < s.Length)
			{
				char c = s[i++];
				if (c == '"') return sb.ToString();
				if (c < 0x20) throw new FormatException("字符串含未转义控制字符");
				if (c != '\\') { sb.Append(c); continue; }
				if (i >= s.Length) throw new FormatException("转义不完整");
				char e = s[i++];
				switch (e)
				{
					case '"': sb.Append('"'); break;
					case '\\': sb.Append('\\'); break;
					case '/': sb.Append('/'); break;
					case 'b': sb.Append('\b'); break;
					case 'f': sb.Append('\f'); break;
					case 'n': sb.Append('\n'); break;
					case 'r': sb.Append('\r'); break;
					case 't': sb.Append('\t'); break;
					case 'u':
						if (i + 4 > s.Length) throw new FormatException("\\u 转义不完整");
						int code; if (!int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) throw new FormatException("\\u 转义非法");
						sb.Append((char)code); i += 4; break;
					default: throw new FormatException("不支持的转义");
				}
			}
			throw new FormatException("字符串未闭合");
		}
	}
}
