using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Lawn.Modding;
using PvZ.Modding.AddAll;
using PvZ.Modding.AddAllKit;

[assembly: AddAllRequiresApi(2, 1)]

namespace P0SelfTest
{
	public static class P0SelfTestMod
	{
		private static ModLogger sLog;
		private static int sChecks;
		public static void OnModLoaded(ModInfo theInfo)
		{
			sLog = AddAllKit.Log.Create("p0_selftest");
			try
			{
				Run();
				sLog.Info("P0 自检结果: PASS (" + sChecks + " checks)");
			}
			catch (Exception ex)
			{
				sLog.Error("P0 自检结果: FAIL " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
			}
		}

		private static void Expect(bool cond, string name)
		{
			sChecks++;
			if (!cond) throw new Exception("断言失败: " + name);
		}

		private static bool HasError(ContentPackResult r, string fragment)
		{
			foreach (string e in r.Errors) if (e.IndexOf(fragment, StringComparison.Ordinal) >= 0) return true;
			return false;
		}

		private static string F(float v) { return v.ToString("R", CultureInfo.InvariantCulture); }

		private static string TrackSig(List<ModKeyframe> t)
		{
			StringBuilder sb = new StringBuilder("[");
			if (t != null) for (int i = 0; i < t.Count; i++) { if (i > 0) sb.Append(','); sb.Append(F(t[i].Time)).Append(':').Append(F(t[i].Value)); }
			return sb.Append(']').ToString();
		}

		private static string EmitterSig(ModParticleEmitter e)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append(e.Name).Append('|').Append(e.ImageId).Append('|').Append(e.ImageRow).Append('|').Append(e.ImageCol).Append('|').Append(e.ImageFrames).Append('|').Append(e.Animated).Append('|').Append((int)e.EmitterType).Append('|');
			sb.Append(e.SpawnMinActive).Append('|').Append(e.SpawnMaxActive).Append('|').Append(e.SpawnMaxLaunched).Append('|');
			sb.Append(F(e.EmitterOffsetX)).Append('|').Append(F(e.EmitterOffsetY)).Append('|').Append(F(e.EmitterBoxX)).Append('|').Append(F(e.EmitterBoxY)).Append('|').Append(F(e.LaunchSpeed)).Append('|').Append(F(e.LaunchAngle)).Append('|');
			sb.Append(TrackSig(e.SystemDuration)).Append('|').Append(TrackSig(e.CrossFadeDuration)).Append('|').Append(TrackSig(e.SpawnRate)).Append('|').Append(TrackSig(e.EmitterRadius)).Append('|').Append(TrackSig(e.ParticleDuration)).Append('|');
			sb.Append(TrackSig(e.SystemRed)).Append('|').Append(TrackSig(e.SystemGreen)).Append('|').Append(TrackSig(e.SystemBlue)).Append('|').Append(TrackSig(e.SystemAlpha)).Append('|').Append(TrackSig(e.SystemBrightness));
			return sb.ToString();
		}

		private static string ParticleSig(ModParticleDefinition d)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append(d.Name).Append('|').Append(d.Emitters == null ? -1 : d.Emitters.Count);
			if (d.Emitters != null) for (int i = 0; i < d.Emitters.Count; i++) sb.Append("||").Append(EmitterSig(d.Emitters[i]));
			return sb.ToString();
		}

		private static void Run()
		{
			Expect(AddAll.EnsureApi(2, 2) && AddAll.EnsureApi(2, 1), "EnsureApi(2,2)/(2,1)");
			Expect(AddAllApi.HasCapability("content.handles") && AddAllApi.HasCapability("api.precheck"), "version capabilities");
			Expect(AddAll.Scene.CurrentBoard() == null && AddAll.Scene.CardSlots(null) == 0, "Scene basic null-safe");

			// ---- storage JSON 往返/持久化 ----
			ModStorage st = AddAllKit.Storage.Open("selftest");
			string tricky = "中文\"引号\\反斜杠\n换行\tTab";
			st.Set("tricky", tricky); st.SetInt("num", 123456); st.SetBool("flag", true);
			ModStorage st2 = AddAllKit.Storage.Open("selftest");
			Expect(st2.Get("tricky", null) == tricky, "Storage string roundtrip/escape");
			Expect(st2.GetInt("num", -1) == 123456 && st2.GetBool("flag", false), "Storage typed roundtrip");
			Expect(st2.Remove("tricky") && st2.Get("tricky", "fallback") == "fallback", "Storage remove");
			Expect(st2.LastError == null && File.Exists(st2.FilePath), "Storage atomic save file");
			ModStorage bad = AddAllKit.Storage.Open("selftest_bad");
			File.WriteAllText(bad.FilePath, "{broken json!!");
			ModStorage st3 = AddAllKit.Storage.Open("selftest_bad");
			Expect(st3.LastError != null && st3.Keys.Length == 0, "Storage corrupt file degraded without crash");
			st3.Set("recovered", "yes");
			Expect(st3.Get("recovered", null) == "yes" && AddAllKit.Storage.Open("selftest_bad").Get("recovered", null) == "yes", "Storage recover rewrite");

			// ---- config binding ----
			bool toggleSeen = false; int choiceSeen = -1;
			BoolBinding tb = AddAllKit.Config.BindToggle("p0_selftest.toggle", "自检开关", false, delegate(bool v) { toggleSeen = v; });
			tb.Value = true; Expect(toggleSeen && tb.Value, "Config BindToggle callback/value");
			tb.Value = false; Expect(!toggleSeen && !tb.Value, "Config BindToggle restore");
			ChoiceBinding cb = AddAllKit.Config.BindChoice("p0_selftest.choice", "自检选择", new string[] { "A", "B", "C" }, 0, delegate(int v) { choiceSeen = v; });
			cb.Index = 1; Expect(choiceSeen == 1 && cb.Index == 1, "Config BindChoice callback/value");
			cb.Index = 0;
			Expect(tb.Item.OwnerId == "p0_selftest" && cb.Item.OwnerId == "p0_selftest", "Config owner attribution via facade");
			Expect(File.Exists(Path.Combine(ModLoader.ModsDirectory, "p0_selftest", "mod_config.ini")), "Config persisted");

			// ---- delegates full callbacks ----
			int plantHits = 0; int fireProj = 0, fireShots = 0;
			ModPlantBehaviour pb = AddAllContentApi.PlantBehaviour(
				delegate(ModPlantContext c) { plantHits++; }, delegate(ModPlantContext c) { plantHits++; }, delegate(ModPlantContext c) { plantHits++; }, delegate(ModPlantContext c) { plantHits++; },
				delegate(ModPlantContext c, ref int t, ref int s) { fireProj = t + 1; fireShots = s + 2; t = 77; s = 9; },
				delegate(ModPlantContext c, int o, int n) { plantHits += 10; }, delegate(ModPlantContext c, int o, int n) { plantHits += 100; });
			pb.OnInitialize(null); pb.OnTick(null); pb.OnDie(null); pb.OnClick(null); pb.OnFormEnter(null, 0, 1); pb.OnFormExit(null, 1, 0);
			int ft = 5, fs = 1; pb.OnFire(null, ref ft, ref fs);
			Expect(plantHits == 114 && ft == 77 && fs == 9 && fireProj == 6 && fireShots == 3, "DelegatePlantBehaviour full callbacks incl ref OnFire");
			int zdmg = 20; uint zflags = 3; bool ztaken = false;
			ModZombieBehaviour zb = AddAllContentApi.ZombieBehaviour(delegate(ModZombieContext c) { }, null, null, delegate(ModZombieContext c, ref int d, ref uint f) { d = 3; f = 4; ztaken = true; return true; });
			zb.OnSpawn(null); zb.OnUpdate(null); zb.OnDeath(null); bool zc = zb.OnTakeDamage(null, ref zdmg, ref zflags);
			Expect(zc && zdmg == 3 && zflags == 4 && ztaken, "DelegateZombieBehaviour OnTakeDamage ref/cancel");
			int pdmg = 10;
			ModProjectileBehaviour prb = AddAllContentApi.ProjectileBehaviour(delegate(ModProjectileContext c) { }, null,
				delegate(ModProjectileContext c, ModZombieContext t, ref int d) { d = 7; }, delegate(ModProjectileContext c, ModPlantContext p, ref int d) { d = 5; }, delegate(ModProjectileContext c) { });
			prb.OnInitialize(null); prb.OnUpdate(null); prb.OnImpact(null, null, ref pdmg); Expect(pdmg == 7, "DelegateProjectileBehaviour OnImpact ref");
			prb.OnPlantHit(null, null, ref pdmg); Expect(pdmg == 5, "DelegateProjectileBehaviour OnPlantHit ref");
			prb.OnDie(null);

			// ---- content ids/handles/builders/recipes/ownership/unregister/stability ----
			ProjectileHandle bolt = AddAll.Content.Projectile("p0_selftest.bolt").Name("自检弹").Visual(0).Damage(11).Register();
			ProjectileHandle bolt2 = AddAll.Content.Projectile("p0_selftest.bolt2").Name("自检弹2").Visual(0).Damage(12).Register();
			Expect(bolt.IsValid && bolt2.IsValid && bolt.Value >= 200 && bolt.Value != bolt2.Value, "Projectile builder/handles");
			PlantBuilder pBuilder = AddAll.Content.Plant("p0_selftest.plant").Name("自检植物").Visual(7).Cost(50).Health(300).Refresh(500).Attack(60, 1, "p0_selftest.bolt")
				.Behaviour(AddAllKit.Behaviors.PeriodicFire(60, ctx => ctx.HasZombieInRow(), "p0_selftest.bolt"));
			PlantHandle ph = pBuilder.Register();
			Expect(ph.IsValid && ph.Value >= 100 && ph.SeedType == ph.Value, "Plant builder with string projectile ref");
			ProjectileHandle resolved; PlantHandle rp;
			Expect(AddAll.Content.TryResolveProjectile("p0_selftest.bolt", out resolved) && resolved == bolt, "ResolveProjectile");
			Expect(AddAll.Content.TryResolvePlant("p0_selftest.plant", out rp) && rp == ph, "ResolvePlant");
			Expect(ModContentRegistry.GetPlantSeedTypeById("p0_selftest.plant") == ph.Value && ModContentRegistry.GetProjectileTypeById("p0_selftest.bolt") == bolt.Value, "Engine public Id lookup");
			Expect(AddAll.Content.IsPlantActive(ph) && AddAll.Content.IsProjectileActive(bolt), "Active flags");
			ZombieHandle zh = AddAll.Content.Zombie("p0_selftest.zombie").Name("自检僵尸").ElitePoints(2).HealthScale(1.5f).Throws("p0_selftest.bolt2", 99)
				.Behaviour(AddAllKit.Behaviors.Compose(AddAllKit.Behaviors.PeriodicProjectile(99, null, bolt2.Value), AddAllKit.Behaviors.DamageCap(77), AddAllKit.Behaviors.Deathrattle(null)))
				.Register();
			Expect(zh.IsValid && zh.ArchetypeId >= 1, "Zombie builder/string throws/composite recipes");
			ZombieHandle rz; Expect(AddAll.Content.TryResolveZombie("p0_selftest.zombie", out rz) && rz == zh, "ResolveZombie");
			Expect(ModContentRegistry.GetZombieArchetypeOwner(zh.Value) == "p0_selftest" && ModContentRegistry.GetPlantOwner(ph.Value) == "p0_selftest", "Owner attribution on engine defs");
			var summary = AddAll.Content.Summary();
			bool foundPlant = false, foundProj = false, foundZombie = false;
			foreach (ContentInfo ci in summary) { if (ci.Id == "p0_selftest.plant" && ci.IsActive) foundPlant = true; if (ci.Id == "p0_selftest.bolt" && ci.IsActive) foundProj = true; if (ci.Id == "p0_selftest.zombie" && ci.IsActive) foundZombie = true; }
			Expect(foundPlant && foundProj && foundZombie, "Content summary includes owned active entries");
			VerifyResult vr = AddAllKit.Verify.Check();
			Expect(vr.Ok, "AddAllKit.Verify PASS for selftest content: " + vr.ToString());

			// 跨 owner 同名本地 Id 隔离（引擎命名空间语义：稳定键 owner:local，同名互不覆盖；未限定查询歧义失败）
			PlantHandle bcA = AddAll.Content.Plant("p0_selftest.conflict").Name("同名 A").Visual(0).Health(300).Register();
			PlantHandle bcB = default(PlantHandle);
			using (ModContext.Activate(new ModOwner("other_mod", "Other", Assembly.GetExecutingAssembly())))
			{
				bcB = AddAll.Content.Plant("p0_selftest.conflict").Name("同名 B").Visual(0).Health(300).Register();
			}
			PlantHandle bcResolvedA, bcResolvedB, bcAmbiguous;
			bool isolatedConflict = bcA.IsValid && bcB.IsValid && bcA.Value != bcB.Value
				&& ModContentRegistry.GetPlantOwner(bcA.Value) == "p0_selftest" && ModContentRegistry.GetPlantOwner(bcB.Value) == "other_mod"
				&& AddAll.Content.TryResolvePlant("p0_selftest:p0_selftest.conflict", out bcResolvedA) && bcResolvedA.Value == bcA.Value
				&& AddAll.Content.TryResolvePlant("other_mod:p0_selftest.conflict", out bcResolvedB) && bcResolvedB.Value == bcB.Value
				&& !AddAll.Content.TryResolvePlant("p0_selftest.conflict", out bcAmbiguous);
			Expect(isolatedConflict, "Cross-owner same local Id isolated with namespaced lookup");
			Expect(ModContentRegistry.GetPlantOwner(ph.Value) == "p0_selftest" && AddAll.Content.IsPlantActive(ph) && AddAll.Content.IsPlantActive(bcA), "Cross-owner isolation did not alter existing content");
			Expect(ModContentRegistry.UnregisterPlant("p0_selftest:p0_selftest.conflict") && ModContentRegistry.UnregisterPlant("other_mod:p0_selftest.conflict") && !AddAll.Content.IsPlantActive(bcA) && !AddAll.Content.IsPlantActive(bcB), "Cleanup isolated cross-owner plants");

			// 数字 Id 跨加载稳定（上一轮留在 storage 里的数值）
			int prevSeed = st.GetInt("stable_seed", -1), prevProj = st.GetInt("stable_proj", -1), prevZ = st.GetInt("stable_zombie", -1);
			string baselineSig = ModContentRegistry.GetAllPlantDefinitions().Length + "/" + ModContentRegistry.GetAllProjectileDefinitions().Length + "/" + ModContentRegistry.GetAllZombieDefinitions().Length;
			if (prevSeed >= 0 && st.Get("baseline_sig", null) == baselineSig) Expect(prevSeed == ph.Value && prevProj == bolt.Value && prevZ == zh.Value, "Numeric Id stable across hot reload");
			st.Set("baseline_sig", baselineSig);
			st.SetInt("stable_seed", ph.Value); st.SetInt("stable_proj", bolt.Value); st.SetInt("stable_zombie", zh.Value);

			// 软停用 → 同 Id 重注册复用数字 Id
			Expect(ModContentRegistry.UnregisterPlant("p0_selftest.plant") && !ModContentRegistry.IsPlantActive(ph.Value), "UnregisterPlant deactivates");
			Expect(!AddAll.Content.IsPlantActive(ph), "Content handle reflects disabled state");
			PlantHandle ph2 = pBuilder.Register();
			Expect(ph2.Value == ph.Value && ModContentRegistry.IsPlantActive(ph2.Value), "Re-register same Id reuses numeric id and reactivates");
			Expect(ModContentRegistry.UnregisterPlant("p0_selftest.plant"), "Cleanup plant");
			Expect(ModContentRegistry.UnregisterProjectile("p0_selftest.bolt") && ModContentRegistry.UnregisterProjectile("p0_selftest.bolt2"), "Cleanup projectiles");
			Expect(ModContentRegistry.UnregisterZombieArchetype("p0_selftest.zombie"), "Cleanup zombie");
			Expect(!AddAll.Content.IsPlantActive(ph2) && !AddAll.Content.IsProjectileActive(bolt) && !AddAll.Content.IsZombieActive(zh), "Selftest content disabled and not left in game");
			Expect(ModContentRegistry.GetPlantSeedTypeById("p0_selftest.plant") == ph.Value, "Numeric Id tombstone preserved");

			// ================= P1 / P2 契约自检 =================
			// P1 Scene 视图：空棋盘安全返回空集合
			Expect(AddAll.Scene.Plants(null).Length == 0 && AddAll.Scene.Zombies(null).Length == 0 && AddAll.Scene.Projectiles(null).Length == 0, "Scene views null-safe empty");
			Expect(AddAll.Scene.PlantsInRow(0, null).Length == 0 && AddAll.Scene.ZombiesInRow(0, null).Length == 0 && AddAll.Scene.ZombiesNear(0f, 50f, -1, null).Length == 0 && !AddAll.Scene.PlantAt(0, 0, null).IsValid, "Scene query filters null-safe");
			Expect(AddAll.Scene.ForEachPlant(delegate(ModPlantView v) { }, null) == 0 && AddAll.Scene.ForEachZombie(delegate(ModZombieView v) { }, null) == 0 && AddAll.Scene.ForEachProjectile(delegate(ModProjectileView v) { }, null) == 0, "Scene ForEach null-safe");
			// P1 DamageZombie / P2 TransformZombie invalid target safe
			Expect(ModZombieDamageApi.Damage(null, 10) == 0 && !ModZombieDamageApi.CanDamage(null), "DamageZombie null-safe");
			Expect(!ModContentRegistry.TransformZombie(null, zh.Value) && !AddAllContentApi.TransformZombie(null, zh, true, false), "TransformZombie invalid/null-safe");
			// P1 SetForm 查询（使用临时形态注册验证名称/数量）
			PlantHandle formPlant = AddAll.Content.Plant("p0_selftest.formplant").Name("自检形态植物").Visual(0).Health(300).Register();
			ModPlantFormDefinition f1 = AddAll.Content.Form("形态A").Sun(25, 100).Build();
			// 重新注册子弹供形态引用校验
			ProjectileHandle tempProj = AddAll.Content.Projectile("p0_selftest.formproj").Name("形态弹").Visual(0).Damage(5).Register();
			ModPlantFormDefinition f2 = AddAll.Content.Form("形态B").Attack(60, 2, tempProj).Build();
			PlantFormApi.Register(formPlant, f1, f2);
			// 自定义植物会自动保留定义本身作为 0 号基础形态，再追加显式注册的形态。
			Expect(ModContentRegistry.GetFormCount(formPlant.Value) == 3 && ModContentRegistry.GetFormCount((object)null) == 0, "GetFormCount");
			string[] formNames = ModContentRegistry.GetFormNames(formPlant.Value);
			Expect(formNames.Length == 3 && formNames[0] == "自检形态植物" && formNames[1] == "形态A" && formNames[2] == "形态B", "GetFormNames");
			Expect(!ModContentRegistry.SetForm(null, 0) && !ModContentRegistry.SetForm(new object(), 0), "SetForm invalid target false");

			// P2 状态定义/构建器/冲突与空目标安全
			ModStatusDefinition stDef = AddAll.Content.Status("p0_selftest.status").Name("自检状态").Duration(90).MaxStacks(3).StackMode(ModStatusStackMode.Stack).Speed(0.5f).DamagePerTick(4, 15).Chill().Tint(120, 200, 255).Register();
			ModStatusDefinition gotSt;
			Expect(ModStatusRegistry.TryGetStatusDefinition("p0_selftest.status", out gotSt) && gotSt.OwnerId == "p0_selftest" && gotSt.DurationTicks == 90 && gotSt.MaxStacks == 3 && gotSt.DamagePerTick == 4 && gotSt.TickIntervalTicks == 15 && gotSt.ApplyChill && gotSt.HasTint, "Status definition register/lookup");
			Expect(!ModStatusRegistry.ApplyStatus(null, "p0_selftest.status") && !ModStatusRegistry.HasStatus(null, "p0_selftest.status") && ModStatusRegistry.GetStatusStacks(null, "p0_selftest.status") == 0, "Status null-safe");
			bool statusConflict = false;
			using (ModContext.Activate(new ModOwner("other_mod", "Other", Assembly.GetExecutingAssembly())))
			{
				try { ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "p0_selftest.status", DurationTicks = 10 }); }
				catch (InvalidOperationException) { statusConflict = true; }
			}
			Expect(statusConflict, "Status cross-owner conflict rejected");
			Expect(ModStatusRegistry.UnregisterStatus("p0_selftest.status") && !ModStatusRegistry.TryGetStatusDefinition("p0_selftest.status", out gotSt), "Status unregister");

			// P2-16 子弹数据字段构建（Splash/Pierce/Lifetime/Status）
			ModProjectileDefinition gotBolt;
			Expect(ModContentRegistry.TryGetProjectileTypeById("p0_selftest.bolt2", out int bolt2Id) && ModContentRegistry.GetProjectileDefinition(bolt2Id) != null, "Lookup projectile for data field test");
			ProjectileHandle rich = AddAll.Content.Projectile("p0_selftest.rich_bolt").Name("数据弹").Visual(0).Damage(12).Splash(80f, 6).Pierce(2).Lifetime(300).AppliesStatus("some.status", 50).Register();
			gotBolt = ModContentRegistry.GetProjectileDefinition(rich.Value);
			Expect(gotBolt != null && gotBolt.SplashRadius == 80f && gotBolt.SplashDamage == 6 && gotBolt.PierceCount == 2 && gotBolt.LifetimeTicks == 300 && gotBolt.StatusEffectId == "some.status" && gotBolt.StatusDurationTicks == 50, "Projectile data fields builder");

			// P1-14 ModSpawnApi 订阅/释放（空事件源不触发）
			IDisposable spawnSub = ModSpawnApi.OnSpawning(delegate(ModZombieSpawningEventArgs e) { });
			Expect(spawnSub != null, "ModSpawnApi.OnSpawning returns handle"); spawnSub.Dispose(); spawnSub.Dispose();
			// P1 内容包 loader：先 dry-run 再实际注册（含植物 sun+shoots 组合、僵尸 throws+damageCap 组合）
			string packJson = "{\"schemaVersion\":1," +
				"\"projectiles\":[{\"id\":\"p0_selftest.pack_bolt\",\"name\":\"包弹\",\"visual\":0,\"damage\":9,\"tint\":[110,255,210],\"chill\":true}]," +
				"\"plants\":[{\"id\":\"p0_selftest.pack_plant\",\"name\":\"包植物\",\"visual\":1,\"cost\":80,\"maxHealth\":260,\"refreshTime\":400,\"sun\":{\"amount\":25,\"every\":900},\"shoots\":{\"projectile\":\"p0_selftest.pack_bolt\",\"every\":150,\"shots\":2,\"behavior\":\"periodic_fire\"}}]," +
				"\"zombies\":[{\"id\":\"p0_selftest.pack_zombie\",\"name\":\"包僵尸\",\"base\":0,\"elitePoints\":1,\"healthScale\":1.2,\"speedScale\":0.8,\"bonusHealth\":25,\"tint\":[255,200,180],\"description\":\"数据包自检\",\"throws\":{\"projectile\":\"p0_selftest.pack_bolt\",\"every\":180},\"damageCap\":15}]}";
			ContentPackResult dry = AddAllKit.ContentPacks.LoadFromString(packJson, true, "selftest_pack");
			int dryExistingProj;
			Expect(dry.Ok && dry.Projectiles == 1 && dry.Plants == 1 && dry.Zombies == 1 && dry.Art == 0 && dry.Particles == 0 && dry.Sounds == 0 && dry.Summary.Contains("projectiles=1, plants=1, zombies=1, errors=0, warnings=0") && (!ModContentRegistry.TryGetProjectileTypeById("p0_selftest.pack_bolt", out dryExistingProj) || !ModContentRegistry.IsProjectileActive(dryExistingProj)), "ContentPack v1 dry-run validates without registering and keeps legacy summary prefix");
			ContentPackResult loaded = AddAllKit.ContentPacks.LoadFromString(packJson, false, "selftest_pack");
			Expect(loaded.Ok && loaded.Projectiles == 1 && loaded.Plants == 1 && loaded.Zombies == 1, "ContentPack load: " + loaded.ToString());
			PlantHandle pp = PlantHandle.None; ProjectileHandle pprj = ProjectileHandle.None; ZombieHandle pz = ZombieHandle.None;
			Expect(AddAll.Content.TryResolveProjectile("p0_selftest.pack_bolt", out pprj) && ModContentRegistry.GetProjectileDefinition(pprj.Value).Chill && ModContentRegistry.GetProjectileDefinition(pprj.Value).Damage == 9, "Pack projectile registered values");
			Expect(AddAll.Content.TryResolvePlant("p0_selftest.pack_plant", out pp) && AddAll.Content.TryResolveZombie("p0_selftest.pack_zombie", out pz), "Pack plant/zombie registered");
			ModPlantDefinition packPlantDef = ModContentRegistry.GetPlantDefinition(pp.Value);
			ModZombieArchetypeDefinition packZombieDef = ModContentRegistry.GetZombieArchetype(pz.Value);
			Expect(packPlantDef != null && packPlantDef.Behaviour != null && packPlantDef.SunPerCycle == 25 && packPlantDef.ProjectileType == pprj.Value && packPlantDef.Cost == 80 && packZombieDef != null && packZombieDef.Behaviour != null && packZombieDef.BonusHealth == 25 && packZombieDef.ProjectileType == pprj.Value && ModContentRegistry.GetPlantOwner(pp.Value) == "p0_selftest", "Pack behaviours/values/owner");
			// P2-18 图鉴条目：自定义植物/僵尸自动进入原版图鉴画廊，可注册标题/描述覆盖
			ModAlmanacEntry pe = AddAllContentApi.RegisterAlmanacEntry(new ModAlmanacEntry { Id = "p0_selftest.almanac_plant", Kind = "plant", TargetContentId = "p0_selftest.pack_plant", Title = "包植物图鉴标题", Description = "包植物图鉴描述" });
			ModAlmanacEntry ze = AddAllContentApi.RegisterAlmanacEntry(new ModAlmanacEntry { Id = "p0_selftest.almanac_zombie", Kind = "zombie", TargetContentId = "p0_selftest.pack_zombie", Title = "包僵尸图鉴标题", Description = "包僵尸图鉴描述" });
			Expect(pe.OwnerId == "p0_selftest" && ze.OwnerId == "p0_selftest" && ModAlmanacRegistry.GetPlantTitle(pp.Value) == "包植物图鉴标题" && ModAlmanacRegistry.GetPlantDescription(pp.Value).Contains("包植物图鉴描述") && ModAlmanacRegistry.GetZombieTitle(pz.Value) == "包僵尸图鉴标题" && ModAlmanacRegistry.GetZombieDescription(pz.Value).Contains("包僵尸图鉴描述"), "Almanac custom entries title/description");
			// 重复加载活跃内容必须整包拒绝且不影响已注册内容
			ContentPackResult dup = AddAllKit.ContentPacks.LoadFromString(packJson, false, "selftest_pack");
			Expect(!dup.Ok && dup.Errors.Count > 0 && AddAll.Content.IsPlantActive(pp) && AddAll.Content.IsProjectileActive(pprj) && AddAll.Content.IsZombieActive(pz), "ContentPack duplicate active rejected atomically");
			// 各类非法包校验
			Expect(!AddAllKit.ContentPacks.LoadFromString("{bad json", true).Ok, "Pack malformed JSON rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":3,\"plants\":[]}", true).Ok, "Pack unknown schema rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"art\":[{\"id\":\"p0_selftest.v1_art\",\"path\":\"fx/pack_fx.png\"}]}", true).Ok, "Pack v1 rejects v2 art section");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"plants\":[{\"id\":\"p0_selftest.bad_ref\",\"visual\":0,\"shoots\":{\"projectile\":\"missing.proj\",\"every\":10}}]}", true).Ok, "Pack missing projectile ref rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"plants\":[{\"id\":\"p0_selftest.bad_field\",\"visual\":0,\"unknown\":1}]}", true).Ok, "Pack unknown field rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"plants\":[{\"id\":\"p0_selftest.bad_num\",\"visual\":0,\"cost\":-1}]}", true).Ok, "Pack negative cost rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"projectiles\":[{\"id\":\"p0_selftest.dupp\",\"visual\":0,\"damage\":1},{\"id\":\"p0_selftest.dupp\",\"visual\":0,\"damage\":2}]}", true).Ok, "Pack duplicate id rejected");
			ContentPackResult traversal = AddAllKit.ContentPacks.LoadFromFile("../outside.json", true);
			Expect(!traversal.Ok, "ContentPack path traversal rejected");
			// 清理自检内容（软停用；数字 Id 留墓碑）
			Expect(ModContentRegistry.UnregisterZombieArchetype("p0_selftest.pack_zombie") && ModContentRegistry.UnregisterPlant("p0_selftest.pack_plant") && ModContentRegistry.UnregisterPlant("p0_selftest.formplant"), "Cleanup pack/form plants");
			Expect(ModContentRegistry.UnregisterProjectile("p0_selftest.pack_bolt") && ModContentRegistry.UnregisterProjectile("p0_selftest.rich_bolt") && ModContentRegistry.UnregisterProjectile("p0_selftest.formproj"), "Cleanup pack/form projectiles");

			// ================= v2 内容包：art / particles / sounds =================
			// 公共纯校验：与注册共用同一套规则，但不得写入注册表。
			string pureValidErr = "";
			bool pureValid = true;
			string pureRejectErr = "";
			bool pureArtRejected = false, pureSoundRejected = false, pureParticleRejected = false;
			try
			{
				ModArtRegistry.ValidateArtDefinition(new ModArtDefinition { Id = "p0_selftest.pure_art", Name = "纯校验图", Path = "fx/pack_fx.png", FrameWidth = 16, FrameHeight = 8, FrameCount = 2, PremultiplyAlpha = false });
				ModSoundRegistry.ValidateSoundDefinition(new ModSoundDefinition { Id = "p0_selftest.pure_sound", Name = "纯校验音", Path = "pack_beep.wav", DefaultVolume = 0.5f });
				ModParticleRegistry.ValidateParticleDefinition(new ModParticleDefinition { Id = "p0_selftest.pure_particle", Name = "纯校验粒子", Emitters = new List<ModParticleEmitter> { new ModParticleEmitter { Name = "e", ImageId = "p0_selftest.pack_art" } } });
			}
			catch (Exception ex) { pureValid = false; pureValidErr = ex.Message; }
			try { ModArtRegistry.ValidateArtDefinition(new ModArtDefinition { Id = "p0_selftest.pure_bad_art", Path = "../outside.png" }); } catch (ArgumentException) { pureArtRejected = true; } catch (Exception ex) { pureRejectErr += "art:" + ex.GetType().Name + " "; }
			try { ModSoundRegistry.ValidateSoundDefinition(new ModSoundDefinition { Id = "p0_selftest.pure_bad_sound", Path = "missing.wav" }); } catch (ArgumentException) { pureSoundRejected = true; } catch (Exception ex) { pureRejectErr += "sound:" + ex.GetType().Name + " "; }
			try { ModParticleRegistry.ValidateParticleDefinition(new ModParticleDefinition { Id = "p0_selftest.pure_bad_particle", Name = "空粒子", Emitters = new List<ModParticleEmitter>() }); } catch (ArgumentException) { pureParticleRejected = true; } catch (Exception ex) { pureRejectErr += "particle:" + ex.GetType().Name + " "; }
			Expect(pureValid && ModArtRegistry.GetArtById("p0_selftest.pure_art") == null && ModSoundRegistry.GetSoundById("p0_selftest.pure_sound") == null && ModParticleRegistry.GetParticleById("p0_selftest.pure_particle") == null, "Public Validate* accept valid defs without registering: " + pureValidErr);
			Expect(pureArtRejected && pureSoundRejected && pureParticleRejected, "Public Validate* reject invalid defs: " + pureRejectErr);

			string packV2 = "{\"schemaVersion\":2," +
				"\"projectiles\":[{\"id\":\"p0_selftest.pack_v2_bolt\",\"name\":\"v2包弹\",\"visual\":0,\"damage\":7}]," +
				"\"art\":[{\"id\":\"p0_selftest.pack_art\",\"name\":\"包特效图\",\"path\":\"fx/pack_fx.png\",\"frameWidth\":16,\"frameHeight\":8,\"frameCount\":2,\"premultiplyAlpha\":false}]," +
				"\"particles\":[{\"id\":\"p0_selftest.pack_particle\",\"name\":\"包粒子\",\"emitters\":[" +
				"{\"name\":\"主发射器\",\"imageId\":\"p0_selftest.pack_art\",\"imageRow\":0,\"imageCol\":0,\"imageFrames\":1,\"animated\":false,\"emitterType\":\"circle\",\"spawnMinActive\":2,\"spawnMaxActive\":32,\"spawnMaxLaunched\":8,\"emitterOffsetX\":1.5,\"emitterOffsetY\":-2.5,\"emitterBoxX\":12,\"emitterBoxY\":9,\"launchSpeed\":3.5,\"launchAngle\":45,\"systemDuration\":[{\"time\":0,\"value\":1.2},{\"time\":2.5,\"value\":0}],\"crossFadeDuration\":[{\"time\":0,\"value\":0.25}],\"spawnRate\":[{\"time\":0,\"value\":5},{\"time\":1.2,\"value\":0}],\"emitterRadius\":[{\"time\":0,\"value\":28}],\"particleDuration\":[{\"time\":0,\"value\":0.8}],\"systemRed\":[{\"time\":0,\"value\":0.5}],\"systemGreen\":[{\"time\":0,\"value\":0.75}],\"systemBlue\":[{\"time\":0,\"value\":1}],\"systemAlpha\":[{\"time\":0,\"value\":0.5},{\"time\":1,\"value\":0}],\"systemBrightness\":[{\"time\":0,\"value\":0.9}]}," +
				"{\"name\":\"原版图集发射器\",\"imageId\":\"IMAGE_REANIM_CRAZYDAVE_BODY1\"}" +
				"]}]," +
				"\"sounds\":[{\"id\":\"p0_selftest.pack_sound\",\"name\":\"包音效\",\"path\":\"pack_beep.wav\",\"defaultVolume\":0.5}]}";

			ContentPackResult v2dry = AddAllKit.ContentPacks.LoadFromString(packV2, true, "selftest_pack_v2");
			int v2DryProj;
			Expect(v2dry.Ok && v2dry.DryRun && v2dry.Projectiles == 1 && v2dry.Plants == 0 && v2dry.Zombies == 0 && v2dry.Art == 1 && v2dry.Particles == 1 && v2dry.Sounds == 1, "Pack v2 dry-run counts: " + v2dry.ToString());
			Expect(v2dry.Summary.Contains("projectiles=1, plants=0, zombies=0, errors=0, warnings=0") && v2dry.Summary.Contains("art=1, particles=1, sounds=1"), "Pack v2 summary keeps legacy prefix and appends new counts: " + v2dry.Summary);
			Expect(ModArtRegistry.GetArtById("p0_selftest.pack_art") == null && ModParticleRegistry.GetParticleById("p0_selftest.pack_particle") == null && ModSoundRegistry.GetSoundById("p0_selftest.pack_sound") == null && (!ModContentRegistry.TryGetProjectileTypeById("p0_selftest.pack_v2_bolt", out v2DryProj) || !ModContentRegistry.IsProjectileActive(v2DryProj)), "Pack v2 dry-run has no registry side effects");

			ContentPackResult v2loaded = AddAllKit.ContentPacks.LoadFromString(packV2, false, "selftest_pack_v2");
			Expect(v2loaded.Ok && v2loaded.Projectiles == 1 && v2loaded.Art == 1 && v2loaded.Particles == 1 && v2loaded.Sounds == 1, "Pack v2 load: " + v2loaded.ToString());
			ModArtDefinition packArt = ModArtRegistry.GetArtById("p0_selftest.pack_art");
			Expect(packArt != null && packArt.IsActive && packArt.OwnerId == "p0_selftest" && packArt.Name == "包特效图" && packArt.Path == "fx/pack_fx.png" && packArt.FrameWidth == 16 && packArt.FrameHeight == 8 && packArt.FrameCount == 2 && !packArt.PremultiplyAlpha, "Pack v2 art registered values");
			ModSoundDefinition packSound = ModSoundRegistry.GetSoundById("p0_selftest.pack_sound");
			Expect(packSound != null && packSound.IsActive && packSound.OwnerId == "p0_selftest" && packSound.Name == "包音效" && packSound.Path == "pack_beep.wav" && Math.Abs(packSound.DefaultVolume - 0.5f) < 0.001f, "Pack v2 sound registered values");
			ModParticleDefinition packParticle = ModParticleRegistry.GetParticleById("p0_selftest.pack_particle");
			Expect(packParticle != null && packParticle.IsActive && packParticle.OwnerId == "p0_selftest" && packParticle.Name == "包粒子" && packParticle.Emitters != null && packParticle.Emitters.Count == 2, "Pack v2 particle registered");
			bool ownedArt = false, ownedParticle = false, ownedSound = false;
			foreach (string aid in ModArtRegistry.GetArtIdsByOwner("p0_selftest")) if (aid == "p0_selftest.pack_art") ownedArt = true;
			foreach (string pid in ModParticleRegistry.GetParticleIdsByOwner("p0_selftest")) if (pid == "p0_selftest.pack_particle") ownedParticle = true;
			foreach (string sid in ModSoundRegistry.GetSoundIdsByOwner("p0_selftest")) if (sid == "p0_selftest.pack_sound") ownedSound = true;
			Expect(ownedArt && ownedParticle && ownedSound, "v2 resources enumerable by owner");
			Expect(packParticle != null && packParticle.Emitters != null && packParticle.Emitters.Count == 2 && packParticle.Emitters[0].EmitterType == ModParticleEmitterType.Circle && packParticle.Emitters[0].SpawnMinActive == 2 && packParticle.Emitters[0].SpawnMaxActive == 32 && packParticle.Emitters[0].SpawnMaxLaunched == 8 && Math.Abs(packParticle.Emitters[0].EmitterOffsetX - 1.5f) < 0.0001f && Math.Abs(packParticle.Emitters[0].EmitterOffsetY + 2.5f) < 0.0001f && Math.Abs(packParticle.Emitters[0].LaunchSpeed - 3.5f) < 0.0001f && Math.Abs(packParticle.Emitters[0].LaunchAngle - 45f) < 0.0001f && packParticle.Emitters[0].SystemDuration.Count == 2 && Math.Abs(packParticle.Emitters[0].SystemDuration[1].Time - 2.5f) < 0.0001f && packParticle.Emitters[0].SystemDuration[1].Value == 0f && packParticle.Emitters[0].SystemAlpha.Count == 2 && Math.Abs(packParticle.Emitters[0].SystemAlpha[1].Value) < 0.0001f && packParticle.Emitters[1].EmitterType == ModParticleEmitterType.Box && packParticle.Emitters[1].ImageId == "IMAGE_REANIM_CRAZYDAVE_BODY1", "Pack v2 particle key fields and defaults");

			ModParticleDefinition codeParticle = new ModParticleDefinition
			{
				Id = "p0_selftest.eq_particle", Name = "包粒子",
				Emitters = new List<ModParticleEmitter>
				{
					new ModParticleEmitter
					{
						Name = "主发射器", ImageId = "p0_selftest.pack_art", ImageRow = 0, ImageCol = 0, ImageFrames = 1, Animated = false,
						EmitterType = ModParticleEmitterType.Circle, SpawnMinActive = 2, SpawnMaxActive = 32, SpawnMaxLaunched = 8,
						EmitterOffsetX = 1.5f, EmitterOffsetY = -2.5f, EmitterBoxX = 12f, EmitterBoxY = 9f, LaunchSpeed = 3.5f, LaunchAngle = 45f,
						SystemDuration = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 1.2f }, new ModKeyframe { Time = 2.5f, Value = 0f } },
						CrossFadeDuration = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 0.25f } },
						SpawnRate = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 5f }, new ModKeyframe { Time = 1.2f, Value = 0f } },
						EmitterRadius = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 28f } },
						ParticleDuration = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 0.8f } },
						SystemRed = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 0.5f } },
						SystemGreen = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 0.75f } },
						SystemBlue = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 1f } },
						SystemAlpha = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 0.5f }, new ModKeyframe { Time = 1f, Value = 0f } },
						SystemBrightness = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 0.9f } }
					},
					new ModParticleEmitter { Name = "原版图集发射器", ImageId = "IMAGE_REANIM_CRAZYDAVE_BODY1" }
				}
			};
			ModParticleDefinition codeParticleDef = ModParticleRegistry.RegisterParticle(codeParticle);
			Expect(ReferenceEquals(codeParticleDef, codeParticle) && codeParticle.IsActive && ParticleSig(packParticle) == ParticleSig(codeParticle), "Particle JSON definition equals directly registered code definition");
			VerifyResult vr2 = AddAllKit.Verify.Check();
			Expect(vr2.Ok, "AddAllKit.Verify v2 PASS for art/particle/sound: " + vr2.ToString());

			// 活跃重复 Id：art/particle/sound 三类均拒绝且不影响已有注册。
			ContentPackResult v2dup = AddAllKit.ContentPacks.LoadFromString(packV2, false, "selftest_pack_v2");
			Expect(!v2dup.Ok && HasError(v2dup, "art[0].id 已存在活跃注册") && HasError(v2dup, "particles[0].id 已存在活跃注册") && HasError(v2dup, "sounds[0].id 已存在活跃注册") && v2dup.Art == 0 && v2dup.Particles == 0 && v2dup.Sounds == 0, "Pack v2 duplicate active art/particle/sound rejected");
			Expect(ModArtRegistry.GetArtById("p0_selftest.pack_art").IsActive && ModParticleRegistry.GetParticleById("p0_selftest.pack_particle").IsActive && ModSoundRegistry.GetSoundById("p0_selftest.pack_sound").IsActive, "Existing v2 resources survive duplicate rejection");

			// 白名单/字段/引用/枚举校验。
			ContentPackResult badArtField = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"art\":[{\"id\":\"p0_selftest.bad_art_field\",\"path\":\"fx/pack_fx.png\",\"frameWidth\":16,\"frameHeight\":8,\"frameCount\":2,\"tint\":[1,2,3]}]}", true);
			Expect(!badArtField.Ok && HasError(badArtField, "art[0]: 未知字段 tint"), "Pack v2 art unknown field rejected");
			ContentPackResult badArtSlice = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"art\":[{\"id\":\"p0_selftest.bad_art_slice\",\"path\":\"fx/pack_fx.png\",\"frameWidth\":16,\"frameHeight\":8,\"frameCount\":3}]}", true);
			Expect(!badArtSlice.Ok && HasError(badArtSlice, "FrameCount exceeds the atlas cells"), "Pack v2 art invalid frame slice rejected by shared validator");
			ContentPackResult badArtPath = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"art\":[{\"id\":\"p0_selftest.bad_art_path\",\"path\":\"../outside.png\"}]}", true);
			Expect(!badArtPath.Ok, "Pack v2 art path traversal rejected");
			ContentPackResult badSoundPath = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"sounds\":[{\"id\":\"p0_selftest.bad_sound\",\"path\":\"missing.wav\"}]}", true);
			Expect(!badSoundPath.Ok && HasError(badSoundPath, "Sound file not found"), "Pack v2 missing sound file rejected by shared validator");
			ContentPackResult badEmitterType = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"particles\":[{\"id\":\"p0_selftest.bad_emitter_type\",\"emitters\":[{\"name\":\"e\",\"imageId\":\"IMAGE_REANIM_CRAZYDAVE_BODY1\",\"emitterType\":\"hex\"}]}]}", true);
			Expect(!badEmitterType.Ok && HasError(badEmitterType, "emitterType 不支持"), "Pack v2 emitterType whitelist rejected");
			ContentPackResult badEmitterField = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"particles\":[{\"id\":\"p0_selftest.bad_emitter_field\",\"emitters\":[{\"name\":\"e\",\"imageId\":\"IMAGE_REANIM_CRAZYDAVE_BODY1\",\"gravity\":1}]}]}", true);
			Expect(!badEmitterField.Ok && HasError(badEmitterField, "未知字段 gravity"), "Pack v2 emitter unknown field rejected");
			ContentPackResult badEmitterEmpty = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"particles\":[{\"id\":\"p0_selftest.bad_emitter_empty\",\"emitters\":[]}]}", true);
			Expect(!badEmitterEmpty.Ok && HasError(badEmitterEmpty, "至少需要 1 个 emitter"), "Pack v2 empty emitters rejected");
			ContentPackResult badEmitterImage = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"particles\":[{\"id\":\"p0_selftest.bad_emitter_image\",\"emitters\":[{\"name\":\"e\"}]}]}", true);
			Expect(!badEmitterImage.Ok && HasError(badEmitterImage, "imageId 必填"), "Pack v2 missing emitter imageId rejected");
			ContentPackResult badTrack = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"particles\":[{\"id\":\"p0_selftest.bad_track\",\"emitters\":[{\"name\":\"e\",\"imageId\":\"IMAGE_REANIM_CRAZYDAVE_BODY1\",\"spawnRate\":[{\"time\":0}]}]}]}", true);
			Expect(!badTrack.Ok, "Pack v2 malformed keyframe track rejected");
			ContentPackResult crossKindDup = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"art\":[{\"id\":\"p0_selftest.same_id\",\"path\":\"fx/pack_fx.png\",\"frameWidth\":16,\"frameHeight\":8,\"frameCount\":2}],\"sounds\":[{\"id\":\"p0_selftest.same_id\",\"path\":\"pack_beep.wav\"}]}", true);
			Expect(!crossKindDup.Ok && HasError(crossKindDup, "重复"), "Pack v2 duplicate id across art/sound rejected");

			// 粒子 imageId 不允许引用其它 owner 的 art（外键引用）。
			string foreignRoot = Path.Combine(ModLoader.ModsDirectory, "p0_selftest_foreign");
			string foreignImgDir = Path.Combine(foreignRoot, "art", "images");
			string ownImg = Path.Combine(ModLoader.ModsDirectory, "p0_selftest", "art", "images", "fx", "pack_fx.png");
			Directory.CreateDirectory(foreignImgDir);
			File.Copy(ownImg, Path.Combine(foreignImgDir, "foreign.png"), true);
			try
			{
				using (ModContext.Activate(new ModOwner("p0_selftest_foreign", "P0 Foreign", Assembly.GetExecutingAssembly())))
				{
					ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "shared", Name = "Foreign shared art", Path = "foreign.png", FrameWidth = 16, FrameHeight = 8, FrameCount = 2 });
				}
				ContentPackResult foreignRef = AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"particles\":[{\"id\":\"p0_selftest.bad_foreign_ref\",\"emitters\":[{\"name\":\"e\",\"imageId\":\"p0_selftest_foreign:shared\"}]}]}", true);
				Expect(!foreignRef.Ok && HasError(foreignRef, "imageId 不能引用其它 owner 的 art") && ModParticleRegistry.GetParticleById("p0_selftest.bad_foreign_ref") == null, "Pack v2 particle imageId rejects another owner's art");
			}
			finally
			{
				ModArtRegistry.RemoveArtsByOwner("p0_selftest_foreign");
				try { Directory.Delete(foreignRoot, true); } catch { }
			}

			// 注册期失败：仅回滚本次已注册(done)项，既有活跃资源不受影响。
			string rollbackJson = "{\"schemaVersion\":2," +
				"\"projectiles\":[{\"id\":\"p0_selftest.rb_bolt\",\"name\":\"回滚弹\",\"visual\":0,\"damage\":1}]," +
				"\"art\":[{\"id\":\"p0_selftest.rb_art\",\"name\":\"回滚图\",\"path\":\"fx/pack_fx.png\",\"frameWidth\":16,\"frameHeight\":8,\"frameCount\":2}]," +
				"\"particles\":[{\"id\":\"p0_selftest.rb_particle\",\"name\":\"回滚粒子\",\"emitters\":[{\"name\":\"e\",\"imageId\":\"p0_selftest.rb_art\"}]}]," +
				"\"sounds\":[{\"id\":\"p0_selftest.rb_sound\",\"name\":\"回滚音\",\"path\":\"pack_beep.wav\"}]}";
			FieldInfo hookField = typeof(KitContentPacks).GetField("sTestBeforeRegister", BindingFlags.Static | BindingFlags.NonPublic);
			Expect(hookField != null, "P0 harness can reach rollback injection hook");
			try
			{
				hookField.SetValue(null, (Action<string>)delegate(string kind) { if (kind == "sound") throw new InvalidOperationException("injected rollback"); });
				ContentPackResult rb = AddAllKit.ContentPacks.LoadFromString(rollbackJson, false, "selftest_rollback");
				int rbProjId;
				Expect(!rb.Ok && HasError(rb, "注册失败并回滚") && HasError(rb, "injected rollback") && rb.Projectiles == 0 && rb.Art == 0 && rb.Particles == 0 && rb.Sounds == 0, "Pack v2 registration failure reports and zeroes counts: " + rb.ToString());
				Expect(ModArtRegistry.GetArtById("p0_selftest.rb_art") == null && ModParticleRegistry.GetParticleById("p0_selftest.rb_particle") == null && ModSoundRegistry.GetSoundById("p0_selftest.rb_sound") == null && (!ModContentRegistry.TryGetProjectileTypeById("p0_selftest.rb_bolt", out rbProjId) || !ModContentRegistry.IsProjectileActive(rbProjId)), "Pack v2 rollback removes exactly newly registered done items");
				Expect(ModArtRegistry.GetArtById("p0_selftest.pack_art").IsActive && ModParticleRegistry.GetParticleById("p0_selftest.pack_particle").IsActive && ModSoundRegistry.GetSoundById("p0_selftest.pack_sound").IsActive && ModContentRegistry.IsProjectileActive(ModContentRegistry.GetProjectileTypeById("p0_selftest.pack_v2_bolt")), "Pack v2 rollback leaves pre-existing active resources intact");
			}
			finally
			{
				hookField.SetValue(null, null);
			}

			// 清理 v2 资源（软停用/移除；owner 清理钩子仍由 ModLoader 负责）。
			Expect(ModParticleRegistry.UnregisterParticle("p0_selftest.pack_particle") && ModParticleRegistry.UnregisterParticle("p0_selftest.eq_particle"), "Cleanup v2 particles");
			Expect(ModArtRegistry.UnregisterArt("p0_selftest.pack_art") && ModSoundRegistry.UnregisterSound("p0_selftest.pack_sound") && ModContentRegistry.UnregisterProjectile("p0_selftest.pack_v2_bolt"), "Cleanup v2 art/sound/projectile");
			Expect(ModArtRegistry.GetArtById("p0_selftest.pack_art") == null && ModParticleRegistry.GetParticleById("p0_selftest.pack_particle") == null && ModParticleRegistry.GetParticleById("p0_selftest.eq_particle") == null && ModSoundRegistry.GetSoundById("p0_selftest.pack_sound") == null, "v2 resources cleaned up");

			// 自定义关卡入口：自动注册为 MOD 功能项，随 owner 注销清理
			AddAll.Levels.RegisterMiniGame("p0_selftest.entry_level", "自检自定义入口关卡", 16);
			ModLevelEntryDefinition entry = AddAll.Levels.RegisterCustomEntry("p0_selftest.entry", "自检自定义入口", "p0_selftest.entry_level", "仅用于 P0/P1 契约测试");
			bool entryFound = false, entryInMenu = false;
			foreach (ModLevelEntryDefinition en in AddAll.Levels.Entries) if (ReferenceEquals(en, entry)) entryFound = true;
			foreach (ModMenuItem mi in ModMenuRegistry.Items) if (mi.Id == "modlevel.entry.p0_selftest.p0_selftest.entry" && mi.OwnerId == "p0_selftest" && mi.Label == "自检自定义入口") entryInMenu = true;
			Expect(entryFound && entryInMenu && entry.OwnerId == "p0_selftest", "Custom level entry registered in menu with real owner");
			ModLevelRegistry.UnregisterByOwner("p0_selftest");
			entryInMenu = false;
			foreach (ModMenuItem mi in ModMenuRegistry.Items) if (mi.Id == "modlevel.entry.p0_selftest.p0_selftest.entry") entryInMenu = true;
			bool ourEntryLeft = false;
			foreach (ModLevelEntryDefinition en in AddAll.Levels.Entries) if (en.Id == "p0_selftest.entry") ourEntryLeft = true;
			Expect(!ourEntryLeft && !entryInMenu, "Custom level entry cleaned with owner");
			Expect(ModAlmanacRegistry.UnregisterByOwner("p0_selftest") == 2 && ModAlmanacRegistry.GetEntries("zombie").Length == 0, "Almanac entries cleaned with owner");

			// Lifecycle 卸载清理钩子：写入临时标记，热重载旧实例卸载后文件出现。
			string marker = Path.Combine(ModLoader.ModsDirectory, "p0_selftest", "unload_marker.txt");
			AddAllKit.Lifecycle.OnUnload(delegate
			{
				try { Directory.CreateDirectory(Path.GetDirectoryName(marker)); File.AppendAllText(marker, DateTime.Now.Ticks + "\n"); } catch { }
			});
		}
	}
}
