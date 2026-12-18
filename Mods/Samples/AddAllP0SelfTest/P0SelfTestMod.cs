using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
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

			// 跨 owner Id 冲突必须被拒绝
			bool conflict = false;
			using (ModContext.Activate(new ModOwner("other_mod", "Other", Assembly.GetExecutingAssembly())))
			{
				try { AddAll.Content.Plant("p0_selftest.plant").Name("冲突").Register(); }
				catch (InvalidOperationException) { conflict = true; }
			}
			Expect(conflict, "Cross-owner Id collision rejected");
			Expect(ModContentRegistry.GetPlantOwner(ph.Value) == "p0_selftest" && AddAll.Content.IsPlantActive(ph), "Conflict did not alter existing content");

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
			Expect(ModContentRegistry.GetFormCount(formPlant.Value) == 2 && ModContentRegistry.GetFormCount((object)null) == 0, "GetFormCount");
			string[] formNames = ModContentRegistry.GetFormNames(formPlant.Value);
			Expect(formNames.Length == 2 && formNames[0] == "形态A" && formNames[1] == "形态B", "GetFormNames");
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
			Expect(dry.Ok && dry.Projectiles == 1 && dry.Plants == 1 && dry.Zombies == 1 && (!ModContentRegistry.TryGetProjectileTypeById("p0_selftest.pack_bolt", out dryExistingProj) || !ModContentRegistry.IsProjectileActive(dryExistingProj)), "ContentPack dry-run validates without registering");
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
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":2,\"plants\":[]}", true).Ok, "Pack unknown schema rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"plants\":[{\"id\":\"p0_selftest.bad_ref\",\"visual\":0,\"shoots\":{\"projectile\":\"missing.proj\",\"every\":10}}]}", true).Ok, "Pack missing projectile ref rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"plants\":[{\"id\":\"p0_selftest.bad_field\",\"visual\":0,\"unknown\":1}]}", true).Ok, "Pack unknown field rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"plants\":[{\"id\":\"p0_selftest.bad_num\",\"visual\":0,\"cost\":-1}]}", true).Ok, "Pack negative cost rejected");
			Expect(!AddAllKit.ContentPacks.LoadFromString("{\"schemaVersion\":1,\"projectiles\":[{\"id\":\"p0_selftest.dupp\",\"visual\":0,\"damage\":1},{\"id\":\"p0_selftest.dupp\",\"visual\":0,\"damage\":2}]}", true).Ok, "Pack duplicate id rejected");
			ContentPackResult traversal = AddAllKit.ContentPacks.LoadFromFile("../outside.json", true);
			Expect(!traversal.Ok, "ContentPack path traversal rejected");
			// 清理自检内容（软停用；数字 Id 留墓碑）
			Expect(ModContentRegistry.UnregisterZombieArchetype("p0_selftest.pack_zombie") && ModContentRegistry.UnregisterPlant("p0_selftest.pack_plant") && ModContentRegistry.UnregisterPlant("p0_selftest.formplant"), "Cleanup pack/form plants");
			Expect(ModContentRegistry.UnregisterProjectile("p0_selftest.pack_bolt") && ModContentRegistry.UnregisterProjectile("p0_selftest.rich_bolt") && ModContentRegistry.UnregisterProjectile("p0_selftest.formproj"), "Cleanup pack/form projectiles");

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
