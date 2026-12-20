// ============================================================================
// 示例 MOD「植物僵尸加强」(id: plant_zombie_plus)
// 仅使用游戏公开 API，不修改/不补丁任何游戏源码：
//   · 为全部植物僵尸（原版 6 种植物头僵尸 + 新 6 种）各新增 3 种精英：
//       手持铁门 = 1 点；手持铁桶 = 2 点；铁门 + 铁桶 = 4 点。
//   · 新增六种可发射子弹的植物僵尸：寒冰射手、双发射手、卷心菜投手、玉米投手、
//     西瓜投手、冰西瓜投手；通过 ModEntityAnimationApi / Animations 使用原版普通僵尸身体重动画，
//     再把原版对应植物重动画（REANIM_SNOWPEA 等）作为头部附件挂到 anim_head1，并使用原版轨道动画。
//   · 图鉴：精英使用默认 Auto（默认隐藏）；新增普通僵尸显式 Hide（本 MOD 不加入图鉴）；
//     若想展示，可改为 ModAlmanacVisibility.Show，标题/描述可用自动生成或注册自写 ModAlmanacEntry。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using Lawn;
using Lawn.Modding;
using Sexy.TodLib;

namespace PlantZombiePlus
{
	public static class PlantZombiePlusMod
	{
		private const string ModId = "plant_zombie_plus";
		public const string MiniGame3LevelId = "plant_zombie_plus.plant_zombies_3";
		private static bool sLoaded;
		private static string sLogPath;
		private static object sCurrentBoard;
		private static readonly List<string> sEliteIds = new List<string>();
		private static readonly Dictionary<string, int> sSpawnIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<int> sNewBaseZombieIds = new List<int>();

		private sealed class PlantBase
		{
			public string Key, Name;
			public ZombieType AnimationBase;
			public string CustomBaseId;
			public int TintR = 255, TintG = 255, TintB = 255;
		}

		private sealed class NewZombieSpec
		{
			public string Key, Name, Description;
			public ZombieType AnimationBase;
			public int ProjectileType, IntervalTicks, ShotsPerAttack, BurstSpacingTicks;
			public int TintR = 255, TintG = 255, TintB = 255;
			// ---- 头部与颈部适配调节项（每个新植物僵尸可单独调） ----
			// HeadOffsetX: 挂点水平偏移（像素，正值向右）；HeadOffsetY: 垂直偏移（正值向下，负值向上）
			// HeadRotationDegrees: 头部倾斜角度（度，默认 11.46 ≈ 原版植物头 0.2 弧度）；HeadScaleX/Y: 缩放（负值镜像；原版植物头普遍 -1,1）
			// PlantHeadPlayTrack: 头部初始播放轨道（射手 anim_head_idle；投手 anim_idle）
			public string PlantHeadReanimation, PlantHeadPlayTrack;
			public int HeadOffsetX, HeadOffsetY;
			public float HeadRotationDegrees = 11.46f;
			public float HeadScaleX = -1f, HeadScaleY = 1f;
			public string ThrowAnimationTrack;
			public int ThrowWindupTicks;
			public float IdleAnimationRate = 12f;
			// 子弹发射点：植物头重动画自身坐标系的局部发射口/投掷篮偏移（像素）；会随头部 Offset/Rotation/Scale 变换到实际位置。
			public float FireLocalX, FireLocalY;
			/// <summary>射手类为 true：在 FireLocalX/Y 上再叠加植物头 anim_stem/anim_idle 当前帧偏移（对应原版 GetPeaHeadOffset）。投手保持 false。</summary>
			public bool UsePeaHeadStemOffset;
			/// <summary>可选副投射物（玉米投手为黄油）；AlternateChanceDenominator&gt;0 时每次攻击以 1/N 概率使用。</summary>
			public int AlternateProjectileType = -1, AlternateChanceDenominator;
		}

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			string modsRoot = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsRoot)) modsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			sLogPath = Path.Combine(modsRoot, ModId, "plant_zombie_plus_log.txt");

			try
			{
				// ---------- 1) 六种植物僵尸专属子弹（仅用公开 ModProjectileDefinition） ----------
				// 全部使用原版对应植物子弹外观（VisualType：0豌豆/1冰豌豆/2卷心菜/3西瓜/5冰西瓜/10玉米粒），白色不额外染色。
				int snowShot = RegisterProjectile("shot.snow_pea", "寒冰豌豆弹", 1, 20, true, 255, 255, 255, true, plantChillTicks: 300, plantChillSpeedMultiplier: 0.5f);
				int repeaterShot = RegisterProjectile("shot.repeater_pea", "双发豌豆弹", 0, 20, true, 255, 255, 255, false);
				int cabbageShot = RegisterProjectile("shot.cabbage", "卷心菜子弹", 2, 40, true, 255, 255, 255, false, true, 30f, -1.5f);
				int kernelShot = RegisterProjectile("shot.kernel", "玉米粒子弹", 10, 20, true, 255, 255, 255, false, true, 0f, -2f);
				int butterShot = RegisterProjectile("shot.butter", "黄油子弹", 12, 40, true, 255, 255, 255, false, true, 0f, -3f, plantButterTicks: 400);
				int melonShot = RegisterProjectile("shot.melon", "西瓜子弹", 3, 80, true, 255, 255, 255, false, true, 20f, -1f, splashRadius: 100f, splashDamage: 26);
				int winterMelonShot = RegisterProjectile("shot.winter_melon", "冰西瓜子弹", 5, 80, true, 255, 255, 255, true, true, 20f, -1f, plantChillTicks: 300, plantChillSpeedMultiplier: 0.5f, splashRadius: 100f, splashDamage: 26);

				// ---------- 2) 手持防具（Hand 槽；铁门/铁桶/组合均使用原版门的轨道或桶的桶轨道） ----------
				ModArmorDefinition door = ModArmorRegistry.RegisterArmor(new ModArmorDefinition
				{
					Id = "armor.hand_door", Name = "手持铁门", Slot = ModArmorSlot.Hand, Health = 1100, Stealable = false,
					Description = "1 点精英手持防具：使用原版铁门/持门手臂轨道。",
					Behaviour = new PlantZombieHandArmorBehaviour(true, false)
				});
				ModArmorDefinition bucket = ModArmorRegistry.RegisterArmor(new ModArmorDefinition
				{
					Id = "armor.hand_bucket", Name = "手持铁桶", Slot = ModArmorSlot.Hand, Health = 1100, Stealable = false,
					Description = "2 点精英手持防具：使用原版铁桶轨道。",
					Behaviour = new PlantZombieHandArmorBehaviour(false, true)
				});
				ModArmorDefinition both = ModArmorRegistry.RegisterArmor(new ModArmorDefinition
				{
					Id = "armor.hand_door_bucket", Name = "铁门铁桶", Slot = ModArmorSlot.Hand, Health = 2200, Stealable = false,
					Description = "4 点精英组合防具：同时显示原版铁门与铁桶轨道。",
					Behaviour = new PlantZombieHandArmorBehaviour(true, true)
				});

				// ---------- 3) 六种新增植物僵尸：默认图鉴隐藏，使用原版僵尸动画 + 自定义子弹 ----------
				NewZombieSpec[] newSpecs =
				{
					new NewZombieSpec { Key = "snow_pea", Name = "寒冰射手僵尸", AnimationBase = ZombieType.ZOMBIE_NORMAL, PlantHeadReanimation = "REANIM_SNOWPEA", PlantHeadPlayTrack = "anim_head_idle", HeadOffsetX = 65, HeadOffsetY = -8, ProjectileType = snowShot, IntervalTicks = 150, ShotsPerAttack = 1, TintR = 255, TintG = 255, TintB = 255, FireLocalX = 24, FireLocalY = -33, UsePeaHeadStemOffset = true,
						Description = "每约 2.5 秒发射一颗寒冰豌豆；原版普通僵尸身体重动画 + 原版 REANIM_SNOWPEA 头部动画挂件；不加入图鉴。" },
					new NewZombieSpec { Key = "repeater", Name = "双发射手僵尸", AnimationBase = ZombieType.ZOMBIE_NORMAL, PlantHeadReanimation = "REANIM_REPEATER", PlantHeadPlayTrack = "anim_head_idle", HeadOffsetX = 65, HeadOffsetY = -8, ProjectileType = repeaterShot, IntervalTicks = 150, ShotsPerAttack = 2, BurstSpacingTicks = 10, TintR = 255, TintG = 255, TintB = 255, FireLocalX = 24, FireLocalY = -33, UsePeaHeadStemOffset = true,
						Description = "每次攻击连续发射两颗豌豆；原版普通僵尸身体重动画 + 原版 REANIM_REPEATER 头部动画挂件；不加入图鉴。" },
					new NewZombieSpec { Key = "cabbage_pult", Name = "卷心菜投手僵尸", AnimationBase = ZombieType.ZOMBIE_NORMAL, PlantHeadReanimation = "REANIM_CABBAGEPULT", PlantHeadPlayTrack = "anim_idle", HeadOffsetX = 55, HeadOffsetY = -5, ProjectileType = cabbageShot, IntervalTicks = 180, ShotsPerAttack = 1, TintR = 255, TintG = 255, TintB = 255, FireLocalX = 5, FireLocalY = -12, ThrowAnimationTrack = "anim_shooting", ThrowWindupTicks = 31,
						Description = "发射 40 伤害卷心菜子弹；原版普通僵尸身体 + 原版 REANIM_CABBAGEPULT 头部挂件；每次攻击播放原版 anim_shooting 投掷动画并在出手帧发射；不加入图鉴。" },
					new NewZombieSpec { Key = "kernel_pult", Name = "玉米投手僵尸", AnimationBase = ZombieType.ZOMBIE_NORMAL, PlantHeadReanimation = "REANIM_KERNELPULT", PlantHeadPlayTrack = "anim_idle", HeadOffsetX = 55, HeadOffsetY = -5, ProjectileType = kernelShot, IntervalTicks = 150, ShotsPerAttack = 1, TintR = 255, TintG = 255, TintB = 255, FireLocalX = 19, FireLocalY = -37, ThrowAnimationTrack = "anim_shooting", ThrowWindupTicks = 29, AlternateProjectileType = butterShot, AlternateChanceDenominator = 4,
						Description = "每次攻击约 1/4 概率改投黄油（40伤害并定身植物400 tick，覆盖原版黄油贴图），否则投玉米粒子弹；原版投手挂件随本次投掷物切换玉米粒/黄油显示；原版 REANIM_KERNELPULT 头部挂件；不加入图鉴。" },
					new NewZombieSpec { Key = "melon_pult", Name = "西瓜投手僵尸", AnimationBase = ZombieType.ZOMBIE_NORMAL, PlantHeadReanimation = "REANIM_MELONPULT", PlantHeadPlayTrack = "anim_idle", HeadOffsetX = 55, HeadOffsetY = -5, ProjectileType = melonShot, IntervalTicks = 180, ShotsPerAttack = 1, TintR = 255, TintG = 255, TintB = 255, FireLocalX = 25, FireLocalY = -46, ThrowAnimationTrack = "anim_shooting", ThrowWindupTicks = 35,
						Description = "发射 80 伤害西瓜子弹；原版普通僵尸身体 + 原版 REANIM_MELONPULT 头部挂件；每次攻击播放原版 anim_shooting 投掷动画并在出手帧发射；不加入图鉴。" },
					new NewZombieSpec { Key = "winter_melon_pult", Name = "冰西瓜投手僵尸", AnimationBase = ZombieType.ZOMBIE_NORMAL, PlantHeadReanimation = "REANIM_WINTER_MELON", PlantHeadPlayTrack = "anim_idle", HeadOffsetX = 55, HeadOffsetY = -5, ProjectileType = winterMelonShot, IntervalTicks = 180, ShotsPerAttack = 1, TintR = 255, TintG = 255, TintB = 255, FireLocalX = 25, FireLocalY = -46, ThrowAnimationTrack = "anim_shooting", ThrowWindupTicks = 35,
						Description = "发射 80 伤害冰西瓜子弹；原版普通僵尸身体 + 原版 REANIM_WINTER_MELON 头部挂件；每次攻击播放原版 anim_shooting 投掷动画并在出手帧发射；不加入图鉴。" }
				};

				List<PlantBase> bases = new List<PlantBase>
				{
					new PlantBase { Key = "pea_head", Name = "豌豆射手僵尸", AnimationBase = ZombieType.ZOMBIE_PEA_HEAD },
					new PlantBase { Key = "wallnut_head", Name = "坚果墙僵尸", AnimationBase = ZombieType.ZOMBIE_WALLNUT_HEAD },
					new PlantBase { Key = "jalapeno_head", Name = "火爆辣椒僵尸", AnimationBase = ZombieType.ZOMBIE_JALAPENO_HEAD },
					new PlantBase { Key = "gatling_head", Name = "机枪射手僵尸", AnimationBase = ZombieType.ZOMBIE_GATLING_HEAD },
					new PlantBase { Key = "squash_head", Name = "窝瓜僵尸", AnimationBase = ZombieType.ZOMBIE_SQUASH_HEAD },
					new PlantBase { Key = "tallnut_head", Name = "高坚果僵尸", AnimationBase = ZombieType.ZOMBIE_TALLNUT_HEAD }
				};

				foreach (NewZombieSpec spec in newSpecs)
				{
					string localId = "new." + spec.Key;
					ModZombieArchetypeDefinition def = new ModZombieArchetypeDefinition
					{
						Id = localId, Name = spec.Name, BaseZombieType = (int)spec.AnimationBase, ElitePoints = 0,
						HealthScale = 1f, BonusHealth = 0, SpeedScale = 1f,
						TintR = spec.TintR, TintG = spec.TintG, TintB = spec.TintB,
						ProjectileType = spec.ProjectileType, ShootInterval = spec.IntervalTicks,
						Behaviour = new PlantZombieRangedBehaviour(spec.ProjectileType, spec.IntervalTicks, spec.ShotsPerAttack, spec.BurstSpacingTicks, -42, 34,
							"anim_head1", spec.ThrowAnimationTrack, string.IsNullOrEmpty(spec.ThrowAnimationTrack) ? null : "anim_idle", spec.ThrowWindupTicks, 35f, spec.IdleAnimationRate, spec.FireLocalX, spec.FireLocalY, spec.UsePeaHeadStemOffset, spec.AlternateProjectileType, spec.AlternateChanceDenominator),
						Description = spec.Description, AlmanacVisibility = ModAlmanacVisibility.Hide,
						Animations = new List<ModEntityAnimationBinding>
						{
							new ModEntityAnimationBinding { ReanimationId = "REANIM_ZOMBIE", PlayTrack = "anim_idle" },
							new ModEntityAnimationBinding { ParentTrack = "anim_head1", ReanimationId = spec.PlantHeadReanimation, OffsetX = spec.HeadOffsetX, OffsetY = spec.HeadOffsetY, PlayTrack = spec.PlantHeadPlayTrack, LoopType = ReanimLoopType.REANIM_LOOP, ScaleX = spec.HeadScaleX, ScaleY = spec.HeadScaleY, RotationDegrees = spec.HeadRotationDegrees }
						},
						TrackRules = new List<ModTrackRule>
						{
							new ModTrackRule { TrackName = "anim_head1", ImageOverrideId = "IMAGE_BLANK" },
							new ModTrackRule { TrackName = "anim_head2", Hide = true },
							new ModTrackRule { TrackName = "anim_hair", Hide = true },
							new ModTrackRule { TrackPrefix = "Cornpult_butter", Hide = true }
						}
					};
					int id = ModContentRegistry.RegisterZombieArchetype(def);
					sSpawnIds["new." + spec.Key] = id;
					sNewBaseZombieIds.Add(id);
					bases.Add(new PlantBase { Key = spec.Key, Name = spec.Name, AnimationBase = spec.AnimationBase, CustomBaseId = localId, TintR = spec.TintR, TintG = spec.TintG, TintB = spec.TintB });
				}

				// ---------- 4) 每种植物僵尸（12 种）× 3 种手持精英 = 36 个精英原型 ----------
				foreach (PlantBase plant in bases)
				{
					// 精英不染色：固定白色 TintR/G/B=255,255,255（仅新增基础僵尸保留各自识别色）。
					RegisterElite(plant, "door", "·铁门", "手持铁门", 1, door, 255, 255, 255);
					RegisterElite(plant, "bucket", "·铁桶", "手持铁桶", 2, bucket, 255, 255, 255);
					RegisterElite(plant, "door_bucket", "·铁门铁桶", "手持铁门与铁桶", 4, both, 255, 255, 255);
				}

				// ---------- 5) 现有精英出怪 API：通过全局兜底允许，供无规则命中的自定义关卡/模式出现；具体关卡可由其它 MOD 用 EliteWavesApi.RegisterAllowed 或 ModLevelSpawnApi.SetEliteTypes 编排 ----------
				string[] eliteArray = sEliteIds.ToArray();
				EliteWavesApi.RegisterDefaultAllowed(eliteArray);

				// ---------- 6) 新增小游戏「植物僵尸3」：植物僵尸加强主题；僵尸点数×4、精英点数×4（精英总点数倍率=16） ----------
				string[] previewIds = new string[newSpecs.Length];
				for (int pi = 0; pi < newSpecs.Length; pi++) previewIds[pi] = ModId + ":new." + newSpecs[pi].Key;
				ModLevelRegistry.Register(new ModLevelDefinition
				{
					Id = MiniGame3LevelId, Name = "植物僵尸3", Category = ModLevelCategory.MiniGame,
					TemplateGameMode = (int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2,
					Description = "植物僵尸加强小游戏：原版植物头僵尸大军 + 本 MOD 新增的六种植物僵尸；僵尸点数×4、精英点数×4，精英点数总倍率=4×4=16。",
					ZombiePointsMultiplier = 4f, ElitePointsMultiplier = 4f, AllowedEliteIds = eliteArray,
					PreviewZombieArchetypeIds = previewIds
				});

				// ---------- 7) MOD 菜单演示入口 ----------
				ModEvents.LevelStarted += OnLevelStarted;
				ModEvents.LevelLoaded += OnLevelStarted;
				ModEvents.LevelWon += OnLevelEnded;
				ModEvents.LevelLost += OnLevelEnded;
				ModEvents.WaveStarted += OnWaveStarted;
				ModMenuRegistry.RegisterItem("plant_zombie_plus.launch_plant_zombies_3", "进入小游戏：植物僵尸3", delegate { ModLevelRegistry.LaunchCustomLevel(MiniGame3LevelId); }, ModMenuScope.Menu);
				RegisterSpawnItem("new.snow_pea", "召唤：寒冰射手僵尸");
				RegisterSpawnItem("new.repeater", "召唤：双发射手僵尸");
				RegisterSpawnItem("new.cabbage_pult", "召唤：卷心菜投手僵尸");
				RegisterSpawnItem("new.kernel_pult", "召唤：玉米投手僵尸");
				RegisterSpawnItem("new.melon_pult", "召唤：西瓜投手僵尸");
				RegisterSpawnItem("new.winter_melon_pult", "召唤：冰西瓜投手僵尸");
				RegisterSpawnItem("elite.snow_pea.door", "召唤：寒冰射手僵尸·铁门(1点)");
				RegisterSpawnItem("elite.snow_pea.bucket", "召唤：寒冰射手僵尸·铁桶(2点)");
				RegisterSpawnItem("elite.snow_pea.door_bucket", "召唤：寒冰射手僵尸·铁门铁桶(4点)");

				RunSelfCheck(newSpecs, new[] { door, bucket, both });
				WriteLog("已加载：12 种植物僵尸 × 3 种手持精英（铁门1点/铁桶2点/铁门铁桶4点）=" + sEliteIds.Count + " 个精英；新增 6 种可射击植物僵尸（图鉴隐藏）；3 件手持防具；6 种僵尸阵营子弹。");
			}
			catch (Exception ex)
			{
				WriteLog("初始化失败: " + ex);
				Console.WriteLine("[plant_zombie_plus] 初始化失败: " + ex);
			}
		}

		private static int RegisterProjectile(string theId, string theName, int theVisualType, int theDamage, bool theFromZombie, int theR, int theG, int theB, bool theChill, bool theLobbed = false, float theInitialRotationDegrees = 0f, float theSpinDegreesPerTick = 0f,
			int plantChillTicks = 0, float plantChillSpeedMultiplier = 0.5f, float splashRadius = 0f, int splashDamage = 0, int plantButterTicks = 0)
		{
			ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
			{
				Id = theId, Name = theName, VisualType = theVisualType, Damage = theDamage, FromZombie = theFromZombie,
				TintR = theR, TintG = theG, TintB = theB, Chill = theChill,
				Lobbed = theLobbed, InitialRotationDegrees = theInitialRotationDegrees, SpinDegreesPerTick = theSpinDegreesPerTick,
				PlantChillTicks = plantChillTicks, PlantChillSpeedMultiplier = plantChillSpeedMultiplier, SplashRadius = splashRadius, SplashDamage = splashDamage, PlantButterTicks = plantButterTicks
			});
			int id;
			if (!ModContentRegistry.TryGetProjectileTypeById(ModId + ":" + theId, out id)) throw new InvalidOperationException("子弹注册查找失败: " + theId);
			return id;
		}

		private static void RegisterElite(PlantBase theBase, string theSuffix, string theArmorLabel, string theArmorName, int thePoints, ModArmorDefinition theArmor, int theTintR, int theTintG, int theTintB)
		{
			string localId = "elite." + theBase.Key + "." + theSuffix;
			ModZombieArchetypeDefinition def = new ModZombieArchetypeDefinition
			{
				Id = localId,
				Name = theBase.Name + theArmorLabel,
				BaseZombieType = (int)theBase.AnimationBase,
				ParentArchetypeId = string.IsNullOrEmpty(theBase.CustomBaseId) ? string.Empty : theBase.CustomBaseId,
				ElitePoints = thePoints,
				ArmorHandId = theArmor.Id,
				HealthScale = 1f, BonusHealth = 0, SpeedScale = 1f,
				TintR = theTintR, TintG = theTintG, TintB = theTintB,
				Description = thePoints + " 点精英植物僵尸：携带" + theArmorName + "（原版手持轨道动画）；原版动画基础=" + theBase.AnimationBase + "。",
				AlmanacVisibility = ModAlmanacVisibility.Auto // 精英默认 Auto=隐藏；需要展示可用 Show
			};
			if (!string.IsNullOrEmpty(theBase.CustomBaseId))
			{
				// 新增植物僵尸的精英继承父级 Animations；轨道隐藏规则不继承，这里同样盖上原版头轨避免双头。
				def.TrackRules = new List<ModTrackRule>
				{
					new ModTrackRule { TrackName = "anim_head1", ImageOverrideId = "IMAGE_BLANK" },
							new ModTrackRule { TrackName = "anim_head2", Hide = true },
							new ModTrackRule { TrackName = "anim_hair", Hide = true },
							new ModTrackRule { TrackPrefix = "Cornpult_butter", Hide = true }
				};
			}
			int id = ModContentRegistry.RegisterZombieArchetype(def);
			sSpawnIds[localId] = id;
			sEliteIds.Add(def.NamespacedId);
			WriteLog("精英注册: " + def.NamespacedId + " 点数=" + def.ElitePoints + " 基础动画=" + def.BaseZombieType + " 父原型=" + (string.IsNullOrEmpty(def.ParentNamespacedId) ? "-" : def.ParentNamespacedId) + " 防具=" + theArmor.NamespacedId + " 图鉴=" + def.AlmanacVisibility);
		}

		private static void RegisterSpawnItem(string theLocalId, string theLabel)
		{
			string key = theLocalId;
			ModMenuRegistry.RegisterItem("plant_zombie_plus.spawn." + key.Replace('.', '_'), theLabel, delegate
			{
				int archetypeId;
				if (!sSpawnIds.TryGetValue(key, out archetypeId)) return;
				SpawnArchetype(archetypeId, theLabel);
			}, ModMenuScope.InGame);
		}

		private static void SpawnArchetype(int theArchetypeId, string theLabel)
		{
			if (sCurrentBoard == null) { WriteLog("召唤失败（不在关卡中）: " + theLabel); return; }
			try
			{
				object z = ModContentRegistry.SpawnZombie(sCurrentBoard, 2, theArchetypeId);
				WriteLog("召唤 " + theLabel + " row=2: " + (z != null ? "成功" : "失败"));
			}
			catch (Exception ex) { WriteLog("召唤失败 " + theLabel + ": " + ex.Message); }
		}

		private static void OnLevelStarted(object sender, ModBoardEventArgs e) { sCurrentBoard = e != null ? e.Board : null; }
		private static void OnLevelEnded(object sender, ModBoardEventArgs e) { sCurrentBoard = null; }

		/// <summary>小游戏「植物僵尸3」每波开始时，把本 MOD 六种新增植物僵尸作为额外波次成员加入出怪。</summary>
		private static void OnWaveStarted(object sender, ModBoardEventArgs e)
		{
			if (e == null || e.Board == null) return;
			if (!string.Equals(ModLevelRegistry.CurrentLevelId, MiniGame3LevelId, StringComparison.OrdinalIgnoreCase)) return;
			if (sNewBaseZombieIds.Count == 0 || e.Level < 0) return;
			int wave = e.Level;
			int count = Math.Min(10, 3 + wave / 4);
			for (int i = 0; i < count; i++)
			{
				int archetypeId = sNewBaseZombieIds[(wave * 2 + i) % sNewBaseZombieIds.Count];
				int row = (wave + i * 2 + i / sNewBaseZombieIds.Count) % 5;
				try { ModContentRegistry.SpawnZombie(e.Board, row, archetypeId); } catch { }
			}
		}

		private static ModZombieArchetypeDefinition FindZombie(string theLocalId)
		{
			string full = theLocalId.IndexOf(':') >= 0 ? theLocalId : ModId + ":" + theLocalId;
			int id = ModContentRegistry.GetZombieArchetypeId(full);
			return id > 0 ? ModContentRegistry.GetZombieArchetype(id) : null;
		}

		private static void RunSelfCheck(NewZombieSpec[] theNewSpecs, ModArmorDefinition[] theArmors)
		{
			int passed = 0, failed = 0; string firstFail = null;
			Action<bool, string> check = delegate(bool ok, string name)
			{
				if (ok) passed++; else { failed++; if (firstFail == null) firstFail = name; }
			};
			check(sEliteIds.Count == 36, "36 elite registrations");
			check(theArmors.Length == 3 && theArmors[0].Slot == ModArmorSlot.Hand && theArmors[1].Slot == ModArmorSlot.Hand && theArmors[2].Slot == ModArmorSlot.Hand && theArmors[2].Health == 2200, "three hand armor definitions");
			string[] allBase = { "pea_head", "wallnut_head", "jalapeno_head", "gatling_head", "squash_head", "tallnut_head", "snow_pea", "repeater", "cabbage_pult", "kernel_pult", "melon_pult", "winter_melon_pult" };
			foreach (string baseKey in allBase)
			{
				check(FindZombie("elite." + baseKey + ".door") != null && FindZombie("elite." + baseKey + ".door").ElitePoints == 1 && FindZombie("elite." + baseKey + ".door").ArmorHandId.EndsWith("armor.hand_door", StringComparison.OrdinalIgnoreCase), baseKey + " door elite=1pt");
				check(FindZombie("elite." + baseKey + ".bucket") != null && FindZombie("elite." + baseKey + ".bucket").ElitePoints == 2 && FindZombie("elite." + baseKey + ".bucket").ArmorHandId.EndsWith("armor.hand_bucket", StringComparison.OrdinalIgnoreCase), baseKey + " bucket elite=2pt");
				check(FindZombie("elite." + baseKey + ".door_bucket") != null && FindZombie("elite." + baseKey + ".door_bucket").ElitePoints == 4 && FindZombie("elite." + baseKey + ".door_bucket").ArmorHandId.EndsWith("armor.hand_door_bucket", StringComparison.OrdinalIgnoreCase), baseKey + " door+bucket elite=4pt");
				foreach (string suffix in new[] { "door", "bucket", "door_bucket" })
				{
					ModZombieArchetypeDefinition elite = FindZombie("elite." + baseKey + "." + suffix);
					check(elite != null && ModAlmanacRegistry.IsZombieVisibleInAlmanac(elite) == false && ModAlmanacRegistry.IsEliteZombieArchetype(elite) && elite.TintR == 255 && elite.TintG == 255 && elite.TintB == 255, baseKey + "." + suffix + " hidden by default (Auto elite) and untinted white");
				}
			}
			foreach (NewZombieSpec spec in theNewSpecs)
			{
				ModZombieArchetypeDefinition def = FindZombie("new." + spec.Key);
				check(def != null && def.ElitePoints == 0 && def.TintR == 255 && def.TintG == 255 && def.TintB == 255 && def.AlmanacVisibility == ModAlmanacVisibility.Hide && !ModAlmanacRegistry.IsZombieVisibleInAlmanac(def), spec.Key + " new zombie untinted white and hidden from almanac");
				check(def != null && def.Behaviour is PlantZombieRangedBehaviour && def.ProjectileType >= 200 && def.ShootInterval > 0, spec.Key + " ranged behaviour/projectile configured");
			}
			ModZombieArchetypeDefinition snow = FindZombie("new.snow_pea");
			ModZombieArchetypeDefinition repeater = FindZombie("new.repeater");
			check(snow != null && snow.BaseZombieType == (int)ZombieType.ZOMBIE_NORMAL && repeater != null && repeater.BaseZombieType == (int)ZombieType.ZOMBIE_NORMAL, "new zombies use normal zombie body as original animation base");
				ModLevelDefinition mini = null;
				foreach (ModLevelDefinition lv in ModLevelRegistry.AllLevels) if (lv != null && string.Equals(lv.Id, MiniGame3LevelId, StringComparison.OrdinalIgnoreCase)) { mini = lv; break; }
				check(mini != null && mini.Name == "植物僵尸3" && mini.Category == ModLevelCategory.MiniGame && mini.TemplateGameMode == (int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2 && mini.ZombiePointsMultiplier == 4f && mini.ElitePointsMultiplier == 4f, "mini game 植物僵尸3 registered with 4x zombie points and 4x elite points");
				float mz, me, meff; string mowner;
				bool mhit = ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, 1, MiniGame3LevelId, out mz, out me, out meff, out mowner);
				check(mhit && mowner == ModId && mz == 4f && me == 4f && meff == 16f && ModLevelRegistry.ScaleZombiePoints(1, mz) == 4, "植物僵尸3 multipliers: zombiePoints 4x, elitePoints 4x, elite budget total 16x (elite costs stay base 1/2/4)");
				string[] mAllowed; bool mAllowedOk = ModLevelRegistry.TryGetAllowedEliteIdsForLevel(MiniGame3LevelId, out mAllowed) && mAllowed != null && mAllowed.Length == 36;
				if (mAllowedOk) foreach (string id in mAllowed) { if (!sEliteIds.Contains(id)) { mAllowedOk = false; break; } }
				string[] mPreviewIds = ModLevelRegistry.GetPreviewZombieArchetypeIdsForContext((int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, 1, MiniGame3LevelId);
				check(mAllowedOk && sNewBaseZombieIds.Count == 6 && mPreviewIds != null && mPreviewIds.Length == 6, "植物僵尸3 allowed elite pool = all 36 plant zombie elites; six new plant zombie wave additions registered in seed preview");
			string[] expectedHeads = { "REANIM_SNOWPEA", "REANIM_REPEATER", "REANIM_CABBAGEPULT", "REANIM_KERNELPULT", "REANIM_MELONPULT", "REANIM_WINTER_MELON" };
			for (int hi = 0; hi < theNewSpecs.Length; hi++)
			{
				ModZombieArchetypeDefinition nd = FindZombie("new." + theNewSpecs[hi].Key);
				bool hasHeadBinding = nd != null && nd.Animations != null && nd.Animations.Count == 2 && nd.Animations[1].ParentTrack == "anim_head1" && nd.Animations[1].ReanimationId == expectedHeads[hi];
				ReanimationType parsedType;
				bool originalTypeValid = Enum.TryParse<ReanimationType>(expectedHeads[hi], false, out parsedType) && parsedType != ReanimationType.REANIM_NONE;
				check(hasHeadBinding && originalTypeValid && nd.TrackRules != null && nd.TrackRules.Count == 4 && nd.Animations[1].ScaleX < 0f, theNewSpecs[hi].Key + " has original plant reanim head binding and hides default zombie head plus kernel-pult butter layer");
				if (hi >= 2)
				{
					check(theNewSpecs[hi].ThrowAnimationTrack == "anim_shooting" && theNewSpecs[hi].ThrowWindupTicks >= 29 && theNewSpecs[hi].PlantHeadPlayTrack == "anim_idle", theNewSpecs[hi].Key + " plays original pult throw (anim_shooting) then returns to anim_idle");
					ModProjectileDefinition pdef = theNewSpecs[hi].ProjectileType >= 0 ? ModContentRegistry.GetProjectileDefinition(theNewSpecs[hi].ProjectileType) : null;
					check(pdef != null && pdef.Lobbed && pdef.FromZombie && Math.Abs(pdef.SpinDegreesPerTick) > 0.001f && pdef.LobFlightTicks > 0f, theNewSpecs[hi].Key + " projectile uses lobbed arc + self spin");
				}
			}
			WriteLog("示例自检: " + (failed == 0 ? "PASS" : "FAIL") + " (" + passed + " passed, " + failed + " failed)" + (firstFail != null ? " firstFail=" + firstFail : ""));
			Console.WriteLine("[plant_zombie_plus] 示例自检: " + (failed == 0 ? "PASS" : "FAIL") + " (" + passed + " passed, " + failed + " failed)");
		}

		private static void WriteLog(string theLine)
		{
			try
			{
				if (!string.IsNullOrEmpty(sLogPath))
				{
					Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
					File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theLine + "\r\n");
				}
			}
			catch { }
			try { Console.WriteLine("[plant_zombie_plus] " + theLine); } catch { }
		}
	}
}
