// ============================================================================
// P1 数据驱动内容包（add_all_kit）：schemaVersion=1 声明植物/子弹/僵尸原型 + 白名单参数化行为配方；
// schemaVersion=2 另外声明 art / particles / sounds（白名单字段；reanim 不属于内容包）。
// 加载前完整校验并预留引用；注册失败仅回滚本次已注册项。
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
		public int Art;
		public int Particles;
		public int Sounds;
		public string Summary { get { return (this.Ok ? "PASS" : "FAIL") + (this.DryRun ? " [dry-run]" : "") + " (projectiles=" + this.Projectiles + ", plants=" + this.Plants + ", zombies=" + this.Zombies + ", errors=" + this.Errors.Count + ", warnings=" + this.Warnings.Count + ", art=" + this.Art + ", particles=" + this.Particles + ", sounds=" + this.Sounds + ")"; } }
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

		// 白名单字段（与 C# 定义/公共注册规则一一对应；art 不在此列 reanim）。
		private static readonly string[] ArtFields = { "id", "name", "path", "frameWidth", "frameHeight", "frameCount", "premultiplyAlpha" };
		private static readonly string[] ParticleFields = { "id", "name", "emitters" };
		private static readonly string[] ParticleEmitterFields = {
			"name", "imageId", "imageRow", "imageCol", "imageFrames", "animated", "emitterType",
			"spawnMinActive", "spawnMaxActive", "spawnMaxLaunched",
			"emitterOffsetX", "emitterOffsetY", "emitterBoxX", "emitterBoxY", "launchSpeed", "launchAngle",
			"systemDuration", "crossFadeDuration", "spawnRate", "emitterRadius", "particleDuration",
			"systemRed", "systemGreen", "systemBlue", "systemAlpha", "systemBrightness"
		};
		private static readonly string[] SoundFields = { "id", "name", "path", "defaultVolume" };
		// 仅 P0 自检通过反射注入，用于验证“注册期失败只回滚本次 done 项”；正常加载始终为 null。
		private static Action<string> sTestBeforeRegister;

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
				int schema = ReadInt(root, "schemaVersion", -1, "schemaVersion", r, true);
				bool v2 = schema == 2;
				if (schema != 1 && schema != 2) r.Errors.Add("不支持的 schemaVersion: " + schema + "（支持 1 和 2）");
				foreach (string k in root.Keys)
				{
					bool known = k == "schemaVersion" || k == "projectiles" || k == "plants" || k == "zombies"
						|| (v2 && (k == "art" || k == "particles" || k == "sounds"));
					if (!known && !k.StartsWith("_", StringComparison.Ordinal))
						r.Errors.Add("未知顶层字段: " + k);
				}
				List<Dictionary<string, object>> projectiles = ReadObjectArray(root, "projectiles", r);
				List<Dictionary<string, object>> plants = ReadObjectArray(root, "plants", r);
				List<Dictionary<string, object>> zombies = ReadObjectArray(root, "zombies", r);
				List<Dictionary<string, object>> art = ReadObjectArray(root, "art", r);
				List<Dictionary<string, object>> particles = ReadObjectArray(root, "particles", r);
				List<Dictionary<string, object>> sounds = ReadObjectArray(root, "sounds", r);
				if (!r.Ok) return r;

				// ---- 预校验与模型构建（不触碰全局注册表） ----
				HashSet<string> packProjectiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				HashSet<string> packIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				ValidateIds(projectiles, "projectiles", packIds, "projectile", r);
				ValidateIds(plants, "plants", packIds, "plant", r);
				ValidateIds(zombies, "zombies", packIds, "zombie", r);
				ValidateIds(art, "art", packIds, "art", r);
				ValidateIds(particles, "particles", packIds, "particle", r);
				ValidateIds(sounds, "sounds", packIds, "sound", r);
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

				// ---- v2：art / particles / sounds（公共纯校验与注册共用同一套规则；全部在所属 owner 上下文内执行） ----
				HashSet<string> packArt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				using (ModContext.Activate(owner))
				{
					for (int i = 0; i < art.Count; i++)
					{
						string at = "art[" + i + "]"; Dictionary<string, object> d = art[i]; string id = GetStr(d, "id"); string name = ReadString(d, "name", id, at + ".name", r);
						foreach (string k in d.Keys) if (Array.IndexOf(ArtFields, k) < 0) r.Errors.Add(at + ": 未知字段 " + k);
						string artPath = ReadString(d, "path", null, at + ".path", r, true);
						int fw = ReadInt(d, "frameWidth", 0, at + ".frameWidth", r, false);
						int fh = ReadInt(d, "frameHeight", 0, at + ".frameHeight", r, false);
						int fc = ReadInt(d, "frameCount", 1, at + ".frameCount", r, false);
						bool premul = ReadBool(d, "premultiplyAlpha", true, at + ".premultiplyAlpha", r);
						ModArtDefinition adef = new ModArtDefinition { Id = Namespaced(owner, id), Name = name, Path = artPath, FrameWidth = fw, FrameHeight = fh, FrameCount = fc, PremultiplyAlpha = premul };
						bool valid = true;
						try { ModArtRegistry.ValidateArtDefinition(adef); }
						catch (Exception ex) { valid = false; r.Errors.Add(at + ": " + ex.Message); }
						if (valid) packArt.Add(id);
						registrations.Add(delegate { ModArtRegistry.RegisterArt(adef); });
						rollbackKinds.Add("art"); rollbackIds.Add(Namespaced(owner, id)); r.Art++;
					}

					for (int i = 0; i < particles.Count; i++)
					{
						string at = "particles[" + i + "]"; Dictionary<string, object> d = particles[i]; string id = GetStr(d, "id"); string name = ReadString(d, "name", id, at + ".name", r);
						foreach (string k in d.Keys) if (Array.IndexOf(ParticleFields, k) < 0) r.Errors.Add(at + ": 未知字段 " + k);
						ModParticleDefinition pdef = new ModParticleDefinition { Id = Namespaced(owner, id), Name = name, Emitters = new List<ModParticleEmitter>() };
						object rawEmitters;
						if (!d.TryGetValue("emitters", out rawEmitters) || rawEmitters == null) r.Errors.Add(at + ".emitters 必填");
						else
						{
							List<object> elist = rawEmitters as List<object>;
							if (elist == null) r.Errors.Add(at + ".emitters 必须为数组");
							else
							{
								if (elist.Count == 0) r.Errors.Add(at + ".emitters 至少需要 1 个 emitter");
								for (int j = 0; j < elist.Count; j++)
								{
									string eat = at + ".emitters[" + j + "]";
									Dictionary<string, object> ed = elist[j] as Dictionary<string, object>;
									if (ed == null) { r.Errors.Add(eat + " 必须为对象"); continue; }
									pdef.Emitters.Add(ReadEmitter(ed, eat, owner, packArt, r));
								}
							}
						}
						try { ModParticleRegistry.ValidateParticleDefinition(pdef); }
						catch (Exception ex) { r.Errors.Add(at + ": " + ex.Message); }
						registrations.Add(delegate { ModParticleRegistry.RegisterParticle(pdef); });
						rollbackKinds.Add("particle"); rollbackIds.Add(Namespaced(owner, id)); r.Particles++;
					}

					for (int i = 0; i < sounds.Count; i++)
					{
						string at = "sounds[" + i + "]"; Dictionary<string, object> d = sounds[i]; string id = GetStr(d, "id"); string name = ReadString(d, "name", id, at + ".name", r);
						foreach (string k in d.Keys) if (Array.IndexOf(SoundFields, k) < 0) r.Errors.Add(at + ": 未知字段 " + k);
						string sndPath = ReadString(d, "path", null, at + ".path", r, true);
						float vol = ReadFloat(d, "defaultVolume", 1f, at + ".defaultVolume", r);
						ModSoundDefinition sdef = new ModSoundDefinition { Id = Namespaced(owner, id), Name = name, Path = sndPath, DefaultVolume = vol };
						try { ModSoundRegistry.ValidateSoundDefinition(sdef); }
						catch (Exception ex) { r.Errors.Add(at + ": " + ex.Message); }
						registrations.Add(delegate { ModSoundRegistry.RegisterSound(sdef); });
						rollbackKinds.Add("sound"); rollbackIds.Add(Namespaced(owner, id)); r.Sounds++;
					}
				}

				// 已存在活跃 Id 拒绝（保证回滚不会误伤旧内容）
				for (int i = 0; i < projectiles.Count; i++) { string id = GetStr(projectiles[i], "id"); if (ModContentRegistry.TryGetProjectileTypeById(id, out int tmp) && ModContentRegistry.IsProjectileActive(tmp)) r.Errors.Add("projectiles[" + i + "].id 已存在活跃注册: " + id); }
				for (int i = 0; i < plants.Count; i++) { string id = GetStr(plants[i], "id"); if (ModContentRegistry.TryGetPlantSeedTypeById(id, out int tmp) && ModContentRegistry.IsPlantActive(tmp)) r.Errors.Add("plants[" + i + "].id 已存在活跃注册: " + id); }
				for (int i = 0; i < zombies.Count; i++) { string id = GetStr(zombies[i], "id"); if (ModContentRegistry.TryGetZombieArchetypeId(id, out int tmp) && ModContentRegistry.IsZombieArchetypeActive(tmp)) r.Errors.Add("zombies[" + i + "].id 已存在活跃注册: " + id); }
				for (int i = 0; i < art.Count; i++)
				{
					string id = GetStr(art[i], "id"); ModArtDefinition existing;
					if (ModArtRegistry.TryGetArtById(Namespaced(owner, id), out existing) && existing.IsActive) r.Errors.Add("art[" + i + "].id 已存在活跃注册: " + id);
				}
				for (int i = 0; i < particles.Count; i++)
				{
					string id = GetStr(particles[i], "id"); ModParticleDefinition existing = ModParticleRegistry.GetParticleById(Namespaced(owner, id));
					if (existing != null && existing.IsActive) r.Errors.Add("particles[" + i + "].id 已存在活跃注册: " + id);
				}
				for (int i = 0; i < sounds.Count; i++)
				{
					string id = GetStr(sounds[i], "id"); ModSoundDefinition existing;
					if (ModSoundRegistry.TryGetSoundById(Namespaced(owner, id), out existing) && existing.IsActive) r.Errors.Add("sounds[" + i + "].id 已存在活跃注册: " + id);
				}
				if (!r.Ok) { r.Projectiles = r.Plants = r.Zombies = r.Art = r.Particles = r.Sounds = 0; return r; }
				if (dryRun) return r;

				int done = 0;
				try
				{
					using (ModContext.Activate(owner))
					{
						for (int i = 0; i < registrations.Count; i++)
						{
							if (sTestBeforeRegister != null) sTestBeforeRegister(rollbackKinds[i]);
							registrations[i](); done++;
						}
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
							else if (rollbackKinds[i] == "art") ModArtRegistry.UnregisterArt(rollbackIds[i]);
							else if (rollbackKinds[i] == "particle") ModParticleRegistry.UnregisterParticle(rollbackIds[i]);
							else if (rollbackKinds[i] == "sound") ModSoundRegistry.UnregisterSound(rollbackIds[i]);
						}
						catch { }
					}
					r.Projectiles = r.Plants = r.Zombies = r.Art = r.Particles = r.Sounds = 0;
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
		private static string Namespaced(ModOwner owner, string id)
		{
			string ownerId = owner == null ? null : owner.Id;
			return (string.IsNullOrEmpty(ownerId) ? "unknown" : ownerId) + ":" + (id ?? string.Empty);
		}
		private static string ReadString(Dictionary<string, object> d, string key, string fallback, string path, ContentPackResult r, bool required = false)
		{
			object v;
			if (!d.TryGetValue(key, out v) || v == null)
			{
				if (required) r.Errors.Add(path + " 必填");
				return fallback;
			}
			string s = v as string;
			if (s == null) { r.Errors.Add(path + " 必须为字符串"); return fallback; }
			if (required && s.Trim().Length == 0) { r.Errors.Add(path + " 不能为空"); return s; }
			return s;
		}
		private static bool ReadRequiredFloat(Dictionary<string, object> d, string key, string path, ContentPackResult r, out float value)
		{
			value = 0f;
			object v;
			if (!d.TryGetValue(key, out v) || v == null) { r.Errors.Add(path + " 必填"); return false; }
			int before = r.Errors.Count;
			value = ReadFloat(d, key, 0f, path, r);
			return r.Errors.Count == before;
		}
		/// <summary>emitter 键值轨：[{time,value}]；缺省/空数组为空轨，time/value 均必填且为有限数字。</summary>
		private static List<ModKeyframe> ReadTrack(Dictionary<string, object> d, string key, string at, ContentPackResult r)
		{
			List<ModKeyframe> track = new List<ModKeyframe>();
			object raw;
			if (!d.TryGetValue(key, out raw) || raw == null) return track;
			List<object> arr = raw as List<object>;
			if (arr == null) { r.Errors.Add(at + " 必须为 [{time,value}] 数组"); return track; }
			for (int i = 0; i < arr.Count; i++)
			{
				string kat = at + "[" + i + "]";
				Dictionary<string, object> kd = arr[i] as Dictionary<string, object>;
				if (kd == null) { r.Errors.Add(kat + " 必须为对象"); continue; }
				foreach (string k in kd.Keys) if (k != "time" && k != "value") r.Errors.Add(kat + ": 未知字段 " + k);
				ModKeyframe kf = new ModKeyframe();
				bool okTime = ReadRequiredFloat(kd, "time", kat + ".time", r, out kf.Time);
				bool okValue = ReadRequiredFloat(kd, "value", kat + ".value", r, out kf.Value);
				if (okTime && okValue) track.Add(kf);
			}
			return track;
		}
		/// <summary>把 JSON emitter 解析为与代码注册等价的 ModParticleEmitter（默认值来自 C# 定义）。</summary>
		private static ModParticleEmitter ReadEmitter(Dictionary<string, object> d, string at, ModOwner owner, HashSet<string> packArt, ContentPackResult r)
		{
			foreach (string k in d.Keys) if (Array.IndexOf(ParticleEmitterFields, k) < 0) r.Errors.Add(at + ": 未知字段 " + k);
			ModParticleEmitter e = new ModParticleEmitter();
			e.Name = ReadString(d, "name", string.Empty, at + ".name", r);
			string imageId = ReadString(d, "imageId", null, at + ".imageId", r, true);
			if (imageId != null)
			{
				imageId = imageId.Trim();
				e.ImageId = imageId;
				ModArtDefinition resolved = imageId.Length == 0 ? null : ModArtRegistry.GetArtById(imageId);
				if (resolved != null && !string.Equals(resolved.OwnerId, owner.Id, StringComparison.OrdinalIgnoreCase) && !packArt.Contains(imageId))
					r.Errors.Add(at + ".imageId 不能引用其它 owner 的 art: " + imageId);
			}
			e.ImageRow = ReadInt(d, "imageRow", e.ImageRow, at + ".imageRow", r, false);
			e.ImageCol = ReadInt(d, "imageCol", e.ImageCol, at + ".imageCol", r, false);
			e.ImageFrames = ReadInt(d, "imageFrames", e.ImageFrames, at + ".imageFrames", r, false);
			e.Animated = ReadBool(d, "animated", e.Animated, at + ".animated", r);
			string emitterType = ReadString(d, "emitterType", "box", at + ".emitterType", r);
			switch (emitterType)
			{
				case "box": e.EmitterType = ModParticleEmitterType.Box; break;
				case "circle": e.EmitterType = ModParticleEmitterType.Circle; break;
				case "boxPath": e.EmitterType = ModParticleEmitterType.BoxPath; break;
				case "circlePath": e.EmitterType = ModParticleEmitterType.CirclePath; break;
				case "circleEvenSpacing": e.EmitterType = ModParticleEmitterType.CircleEvenSpacing; break;
				default: r.Errors.Add(at + ".emitterType 不支持: " + emitterType + "（白名单: box, circle, boxPath, circlePath, circleEvenSpacing）"); break;
			}
			e.SpawnMinActive = ReadInt(d, "spawnMinActive", e.SpawnMinActive, at + ".spawnMinActive", r, false);
			e.SpawnMaxActive = ReadInt(d, "spawnMaxActive", e.SpawnMaxActive, at + ".spawnMaxActive", r, false);
			e.SpawnMaxLaunched = ReadInt(d, "spawnMaxLaunched", e.SpawnMaxLaunched, at + ".spawnMaxLaunched", r, false);
			e.EmitterOffsetX = ReadFloat(d, "emitterOffsetX", e.EmitterOffsetX, at + ".emitterOffsetX", r);
			e.EmitterOffsetY = ReadFloat(d, "emitterOffsetY", e.EmitterOffsetY, at + ".emitterOffsetY", r);
			e.EmitterBoxX = ReadFloat(d, "emitterBoxX", e.EmitterBoxX, at + ".emitterBoxX", r);
			e.EmitterBoxY = ReadFloat(d, "emitterBoxY", e.EmitterBoxY, at + ".emitterBoxY", r);
			e.LaunchSpeed = ReadFloat(d, "launchSpeed", e.LaunchSpeed, at + ".launchSpeed", r);
			e.LaunchAngle = ReadFloat(d, "launchAngle", e.LaunchAngle, at + ".launchAngle", r);
			e.SystemDuration = ReadTrack(d, "systemDuration", at + ".systemDuration", r);
			e.CrossFadeDuration = ReadTrack(d, "crossFadeDuration", at + ".crossFadeDuration", r);
			e.SpawnRate = ReadTrack(d, "spawnRate", at + ".spawnRate", r);
			e.EmitterRadius = ReadTrack(d, "emitterRadius", at + ".emitterRadius", r);
			e.ParticleDuration = ReadTrack(d, "particleDuration", at + ".particleDuration", r);
			e.SystemRed = ReadTrack(d, "systemRed", at + ".systemRed", r);
			e.SystemGreen = ReadTrack(d, "systemGreen", at + ".systemGreen", r);
			e.SystemBlue = ReadTrack(d, "systemBlue", at + ".systemBlue", r);
			e.SystemAlpha = ReadTrack(d, "systemAlpha", at + ".systemAlpha", r);
			e.SystemBrightness = ReadTrack(d, "systemBrightness", at + ".systemBrightness", r);
			return e;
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
